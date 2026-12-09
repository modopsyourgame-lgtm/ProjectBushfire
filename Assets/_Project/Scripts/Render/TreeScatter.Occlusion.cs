using System;
using System.Collections.Generic;
using Bushfire.Sim;
using Unity.Profiling;
using UnityEngine;

namespace Bushfire.Render
{
    public partial class TreeScatter
    {
        private const float OccludedOpacity = .125f;
        private const float BurningOccludedOpacity = .375f;
        private static readonly ProfilerMarker occlusionMarker = new("Bushfire.TreeScatter.OcclusionFade");

        private Material fadeTemplate;
        private Material[,] fadeMaterials;
        private readonly List<OcclusionRay> occlusionRays = new();
        private readonly Dictionary<(Vector2Int cell, int treeIndex), float> fadedTrees = new();
        private readonly Dictionary<Mesh, (Bounds bounds, Vector3[] vertices, int[] indices)> occlusionGeometry = new();
        private Matrix4x4[] opaqueBuffer = Array.Empty<Matrix4x4>();
        private Matrix4x4[] fadedBuffer = Array.Empty<Matrix4x4>();
        private Matrix4x4[] burningBuffer = Array.Empty<Matrix4x4>();

        public bool OcclusionFadeEnabled { get; set; } = true;
        public int FadedTrees => fadedTrees.Count;
        public int FadedBurningTrees { get; private set; }

        // Entries describe the last draw and are valid until the next draw.
        public IEnumerable<(Vector2Int cell, int treeIndex, float opacity)> FadedTreeEntries()
        {
            foreach (var tree in fadedTrees)
                yield return (tree.Key.cell, tree.Key.treeIndex, tree.Value);
        }

        // Return true for a faded tree. All other trees use the opaque path.
        public bool TryGetTreeOpacity(int cellX, int cellY, int treeIndex, out float opacity)
        {
            if (fadedTrees.TryGetValue((new Vector2Int(cellX, cellY), treeIndex), out opacity))
                return true;
            opacity = 1f;
            return false;
        }

        private readonly struct TreePlacement
        {
            public readonly int treeIndex, trunkIndex, canopyGroup, canopyIndex;

            public TreePlacement(int treeIndex, int trunkIndex, int canopyGroup, int canopyIndex)
            {
                this.treeIndex = treeIndex;
                this.trunkIndex = trunkIndex;
                this.canopyGroup = canopyGroup;
                this.canopyIndex = canopyIndex;
            }
        }

        private readonly struct CellTreeRange
        {
            public readonly int start, end;

            public CellTreeRange(int start, int end)
            {
                this.start = start;
                this.end = end;
            }
        }

        private readonly struct OcclusionRay
        {
            public readonly Ray ray;
            public readonly float length;
            public readonly Vector3 gridOrigin, gridDirection;

            public OcclusionRay(Ray ray, float length, Vector3 gridOrigin, Vector3 gridDirection)
            {
                this.ray = ray;
                this.length = length;
                this.gridOrigin = gridOrigin;
                this.gridDirection = gridDirection;
            }
        }

        private void ClearOcclusion()
        {
            occlusionRays.Clear();
            fadedTrees.Clear();
            FadedBurningTrees = 0;
        }

        private void DisposeOcclusion()
        {
            ClearOcclusion();
            if (fadeMaterials != null)
                foreach (Material material in fadeMaterials) Release(material);
            fadeMaterials = null;
            fadeTemplate = null;
            occlusionGeometry.Clear();
        }

        private void PrepareOcclusionRays(Camera camera, IReadOnlyList<Vector3> targets)
        {
            float inverseCellSize = 1f / config.CellSizeMeters;
            Matrix4x4 worldToLocal = terrain != null ? terrain.worldToLocalMatrix : Matrix4x4.identity;

            for (int i = 0; i < targets.Count; i++)
            {
                Vector3 target = targets[i];
                Vector3 viewport = camera.WorldToViewportPoint(target);
                if (viewport.z < camera.nearClipPlane || viewport.z > camera.farClipPlane ||
                    viewport.x < 0f || viewport.x > 1f || viewport.y < 0f || viewport.y > 1f) continue;

                Ray ray = camera.ViewportPointToRay(viewport);
                float length = Vector3.Dot(target - ray.origin, ray.direction) - .05f;
                if (length <= 0f) continue;

                occlusionRays.Add(new OcclusionRay(ray, length,
                    worldToLocal.MultiplyPoint3x4(ray.origin) * inverseCellSize,
                    worldToLocal.MultiplyVector(ray.direction) * inverseCellSize));
            }
        }

        private static int LocalCellIndex(Chunk chunk, int x, int y)
            => (y - chunk.minY) * (chunk.maxX - chunk.minX + 1) + x - chunk.minX;

        private void FindOccludedTrees(Chunk chunk)
        {
            float reach = canopyReach / config.CellSizeMeters;
            foreach (OcclusionRay sample in occlusionRays)
            {
                float entry = 0f;
                if (!chunk.bounds.Contains(sample.ray.origin) &&
                    (!chunk.bounds.IntersectRay(sample.ray, out entry) || entry >= sample.length))
                    continue;

                float exit = sample.length;
                Vector3 end = sample.ray.GetPoint(exit);
                if (!chunk.bounds.Contains(end))
                {
                    var reverse = new Ray(end, -sample.ray.direction);
                    if (!chunk.bounds.IntersectRay(reverse, out float fromEnd)) continue;
                    exit -= fromEnd;
                }
                if (entry > exit) continue;

                // Restrict testing to cells the clipped ray can reach, with room for overhanging canopies.
                Vector3 first = sample.gridOrigin + sample.gridDirection * entry;
                Vector3 last = sample.gridOrigin + sample.gridDirection * exit;
                int x0 = Mathf.Max(chunk.minX, Mathf.FloorToInt(Mathf.Min(first.x, last.x) - reach));
                int x1 = Mathf.Min(chunk.maxX, Mathf.FloorToInt(Mathf.Max(first.x, last.x) + reach));
                int y0 = Mathf.Max(chunk.minY, Mathf.FloorToInt(Mathf.Min(first.z, last.z) - reach));
                int y1 = Mathf.Min(chunk.maxY, Mathf.FloorToInt(Mathf.Max(first.z, last.z) + reach));

                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    CellTreeRange range = chunk.treeRanges[LocalCellIndex(chunk, x, y)];
                    for (int i = range.start; i < range.end; i++)
                        FadeIfOccluding(chunk, chunk.placements[i], x, y, sample);
                }
            }
        }

        private void FadeIfOccluding(Chunk chunk, TreePlacement tree, int x, int y, in OcclusionRay sample)
        {
            ChunkGroup canopy = chunk.groups[tree.canopyGroup];
            ChunkGroup trunk = chunk.groups[GroupTrunk];
            if (!HitsTree(canopy, tree.canopyIndex, sample) &&
                (tree.trunkIndex < 0 || !HitsTree(trunk, tree.trunkIndex, sample))) return;

            bool burning = grid.GetCell(x, y).state is CellState.Igniting or CellState.Burning;
            float opacity = burning ? BurningOccludedOpacity : OccludedOpacity;
            if (!fadedTrees.TryAdd((new Vector2Int(x, y), tree.treeIndex), opacity)) return;

            AddOccludedInstance(canopy, tree.canopyIndex, burning);
            if (tree.trunkIndex >= 0) AddOccludedInstance(trunk, tree.trunkIndex, burning);
            if (burning) FadedBurningTrees++;
        }

        private static void AddOccludedInstance(ChunkGroup group, int index, bool burning)
        {
            group.occludedInstances ??= new List<int>();
            // Keep the burning bit next to the instance index so the list sorts by matrix position.
            group.occludedInstances.Add(index * 2 + (burning ? 1 : 0));
        }

        private bool HitsTree(ChunkGroup group, int index, in OcclusionRay sample)
        {
            if (!occlusionGeometry.TryGetValue(group.mesh, out var shape))
                occlusionGeometry.Add(group.mesh, shape = (group.mesh.bounds, group.mesh.vertices, group.mesh.GetTriangles(0)));

            ref Matrix4x4 placement = ref group.matrices[index];
            Vector3 ext = shape.bounds.extents;
            float radius2 = ext.x * ext.x * (placement.m00 * placement.m00 + placement.m20 * placement.m20)
                          + ext.y * ext.y * placement.m11 * placement.m11
                          + ext.z * ext.z * (placement.m02 * placement.m02 + placement.m22 * placement.m22);
            Vector3 delta = placement.MultiplyPoint3x4(shape.bounds.center) - sample.ray.origin;
            float nearest = Mathf.Clamp(Vector3.Dot(delta, sample.ray.direction), 0f, sample.length);
            if ((delta - sample.ray.direction * nearest).sqrMagnitude > radius2) return false;

            Matrix4x4 inverse = placement.inverse;
            Vector3 origin = inverse.MultiplyPoint3x4(sample.ray.origin);
            Vector3 segment = inverse.MultiplyVector(sample.ray.direction * sample.length);
            return HitsTreeTriangles(origin, segment, shape.vertices, shape.indices);
        }

        // Möller–Trumbore on a finite segment in mesh space, with the same back-face culling as the tree material.
        internal static bool HitsTreeTriangles(Vector3 origin, Vector3 segment, Vector3[] vertices, int[] indices)
        {
            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 a = vertices[indices[i]];
                Vector3 ab = vertices[indices[i + 1]] - a, ac = vertices[indices[i + 2]] - a;
                Vector3 p = Vector3.Cross(segment, ac);
                float det = Vector3.Dot(ab, p);
                if (det <= .0000001f) continue;
                Vector3 offset = origin - a;
                float u = Vector3.Dot(offset, p);
                if (u < 0f || u > det) continue;
                Vector3 q = Vector3.Cross(offset, ab);
                float v = Vector3.Dot(segment, q);
                if (v < 0f || u + v > det) continue;
                float t = Vector3.Dot(ac, q);
                if (t >= 0f && t < det) return true;
            }
            return false;
        }

        private void SubmitOcclusionGroup(RenderParams parameters, ChunkGroup group, int groupIndex)
        {
            List<int> faded = group.occludedInstances;
            faded.Sort();

            int opaqueCount = group.count - faded.Count;
            if (opaqueBuffer.Length < opaqueCount) Array.Resize(ref opaqueBuffer, Mathf.NextPowerOfTwo(opaqueCount));
            if (fadedBuffer.Length < faded.Count) Array.Resize(ref fadedBuffer, Mathf.NextPowerOfTwo(faded.Count));
            if (burningBuffer.Length < faded.Count) Array.Resize(ref burningBuffer, Mathf.NextPowerOfTwo(faded.Count));

            int source = 0, opaque = 0, clear = 0, burning = 0;
            foreach (int entry in faded)
            {
                int index = entry / 2;
                int count = index - source;
                if (count > 0) Array.Copy(group.matrices, source, opaqueBuffer, opaque, count);
                opaque += count;
                source = index + 1;

                if (entry % 2 == 0) fadedBuffer[clear++] = group.matrices[index];
                else burningBuffer[burning++] = group.matrices[index];
            }
            if (source < group.count)
                Array.Copy(group.matrices, source, opaqueBuffer, opaque, group.count - source);
            faded.Clear();

            SubmitInstances(parameters, group.mesh, opaqueBuffer, opaqueCount);
            if (clear > 0)
            {
                parameters.material = FadeMaterial(group.material, groupIndex, false);
                SubmitInstances(parameters, group.mesh, fadedBuffer, clear);
            }
            if (burning > 0)
            {
                parameters.material = FadeMaterial(group.material, groupIndex, true);
                SubmitInstances(parameters, group.mesh, burningBuffer, burning);
            }
        }

        private Material FadeMaterial(Material original, int groupIndex, bool burning)
        {
            fadeMaterials ??= new Material[groupCount, 2];
            int type = burning ? 1 : 0;
            Material material = fadeMaterials[groupIndex, type];
            if (material != null) return material;

            Color color = original.GetColor("_BaseColor");
            color.a = burning ? BurningOccludedOpacity : OccludedOpacity;
            material = new Material(fadeTemplate) { name = original.name + " Fade", enableInstancing = true };
            material.SetColor("_BaseColor", color);
            material.SetFloat("_Smoothness", original.GetFloat("_Smoothness"));
            fadeMaterials[groupIndex, type] = material;
            return material;
        }

        private void SubmitInstances(RenderParams parameters, Mesh mesh, Matrix4x4[] matrices, int count)
        {
            for (int offset = 0; offset < count; offset += BatchSize)
            {
                int slice = Mathf.Min(BatchSize, count - offset);
                Graphics.RenderMeshInstanced(parameters, mesh, 0, matrices, slice, offset);
                DrawCalls++;
            }
        }
    }
}
