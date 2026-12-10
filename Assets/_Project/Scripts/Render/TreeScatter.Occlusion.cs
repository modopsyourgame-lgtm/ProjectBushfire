using System;
using System.Collections.Generic;
using Bushfire.Sim;
using Unity.Profiling;
using UnityEngine;

namespace Bushfire.Render
{
    public partial class TreeScatter
    {
        private const float OccludedOpacity = 1f / 16f;
        private const float BurningOccludedOpacity = 7f / 16f;
        private static readonly ProfilerMarker occlusionMarker = new("Bushfire.TreeScatter.OcclusionFade");
        private static readonly int CanopySnowId = Shader.PropertyToID("_TreeCanopySnow");

        private Material fadeTemplate;
        private Material[,] fadeMaterials;
        private readonly List<OcclusionVolume> occlusionVolumes = new();
        private readonly Dictionary<(Vector2Int cell, int treeIndex), float> fadedTrees = new();
        private Camera occlusionCamera;
        private Matrix4x4[] opaqueBuffer = Array.Empty<Matrix4x4>();
        private Matrix4x4[] fadedBuffer = Array.Empty<Matrix4x4>();
        private Matrix4x4[] burningBuffer = Array.Empty<Matrix4x4>();

        private MaterialPropertyBlock fireAppearanceBlock;
        private MaterialPropertyBlock fireAppearanceProperties;
        private Color canopySnow;

        /// <summary>수관에 쌓인 눈의 색과 양을 기존 가림 재질에 적용한다.</summary>
        public void SetWinterCanopy(float amount, Color snowColor)
        {
            snowColor.a = Mathf.Clamp01(amount);
            if (canopySnow.Equals(snowColor)) return;
            canopySnow = snowColor;
            if (fadeMaterials == null) return;

            for (int groupIndex = GroupBlob; groupIndex < fadeMaterials.GetLength(0); groupIndex++)
                for (int type = 0; type < fadeMaterials.GetLength(1); type++)
                {
                    Material material = fadeMaterials[groupIndex, type];
                    if (material != null) material.SetColor(CanopySnowId, canopySnow);
                }
        }

        internal void SetFireAppearance(Texture mask, Color charColor, Color edgeColor)
        {
            fireAppearanceProperties = null;
            if (mask == null || fadeTemplate == null) return;

            fireAppearanceBlock ??= new MaterialPropertyBlock();
            fireAppearanceBlock.SetTexture("_TreeFireMask", mask);
            fireAppearanceBlock.SetMatrix("_TreeWorldToGrid", terrain != null ? terrain.worldToLocalMatrix : Matrix4x4.identity);
            fireAppearanceBlock.SetVector("_TreeMapScale", new Vector4(
                1f / (grid.Width * config.CellSizeMeters), 1f / (grid.Height * config.CellSizeMeters), grid.Width, grid.Height));
            fireAppearanceBlock.SetColor("_TreeChar", charColor);
            fireAppearanceBlock.SetColor("_TreeEmber", edgeColor);
            fireAppearanceBlock.SetFloat("_TreeFireAppearance", 1f);
            fireAppearanceProperties = fireAppearanceBlock;
        }

        internal Vector3 CanopyAnchor(Vector2Int cell, Vector3 ground)
        {
            if (!Active || chunks == null || !grid.InBounds(cell.x, cell.y)) return ground;
            Chunk chunk = chunks[cell.y / chunkCells * chunksX + cell.x / chunkCells];
            var range = chunk.treeRanges[LocalCellIndex(chunk, cell.x, cell.y)];
            float nearest = float.PositiveInfinity;
            Vector3 anchor = ground;
            for (int i = range.start; i < range.end; i++)
            {
                TreePlacement placement = chunk.placements[i];
                ChunkGroup group = chunk.groups[placement.canopyGroup];
                Matrix4x4 model = group.matrices[placement.canopyIndex];
                Vector3 crown = model.MultiplyPoint3x4(group.mesh.bounds.max);
                crown.x = model.m03;
                crown.z = model.m23;
                float distance = (new Vector2(crown.x - ground.x, crown.z - ground.z)).sqrMagnitude;
                if (distance >= nearest) continue;
                nearest = distance;
                anchor = crown;
            }
            return anchor;
        }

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

        public readonly struct OcclusionTarget
        {
            public readonly Rect Pixels;
            public readonly float Depth;

            public OcclusionTarget(Rect pixels, float depth)
            {
                Pixels = pixels;
                Depth = depth;
            }
        }

        private readonly struct OcclusionVolume
        {
            public readonly OcclusionTarget Target;
            // Grid positions at camera depth zero, and change per meter of forward depth.
            private readonly Vector3 origin, bottomLeft, bottomRight, topLeft, topRight;
            private readonly Vector4 left, right, bottom, top, near, far;

            public OcclusionVolume(OcclusionTarget target, Camera camera, Matrix4x4 worldToGrid,
                Matrix4x4 clip, Vector3 forward, float cameraDepth)
            {
                Target = target;
                Rect rect = target.Pixels;
                origin = worldToGrid.MultiplyPoint3x4(camera.transform.position);
                bottomLeft = Direction(rect.xMin, rect.yMin);
                bottomRight = Direction(rect.xMax, rect.yMin);
                topLeft = Direction(rect.xMin, rect.yMax);
                topRight = Direction(rect.xMax, rect.yMax);

                Rect viewport = camera.pixelRect;
                float xMin = 2f * (rect.xMin - viewport.xMin) / viewport.width - 1f;
                float xMax = 2f * (rect.xMax - viewport.xMin) / viewport.width - 1f;
                float yMin = 2f * (rect.yMin - viewport.yMin) / viewport.height - 1f;
                float yMax = 2f * (rect.yMax - viewport.yMin) / viewport.height - 1f;
                Vector4 clipX = clip.GetRow(0), clipY = clip.GetRow(1), clipW = clip.GetRow(3);
                left = clipX - clipW * xMin;
                right = clipW * xMax - clipX;
                bottom = clipY - clipW * yMin;
                top = clipW * yMax - clipY;
                near = new Vector4(forward.x, forward.y, forward.z, -cameraDepth - camera.nearClipPlane);
                far = new Vector4(-forward.x, -forward.y, -forward.z, cameraDepth + target.Depth);

                Vector3 Direction(float x, float y) => worldToGrid.MultiplyVector(
                    camera.ScreenToWorldPoint(new Vector3(x, y, 1f)) - camera.transform.position);
            }

            public bool Overlaps(Bounds bounds, in Matrix4x4 model)
            {
                Vector3 center = model.MultiplyPoint3x4(bounds.center);
                // Tree instances have only yaw rotation and scale. The sign of each plane's
                // support value says whether any corner reaches the unit's screen rectangle.
                Vector3 extent = bounds.extents;
                float xx = extent.x * model.m00, xz = extent.x * model.m20;
                float yy = extent.y * model.m11;
                float zx = extent.z * model.m02, zz = extent.z * model.m22;
                return Inside(far) && Inside(near) && Inside(left) && Inside(right) && Inside(bottom) && Inside(top);

                bool Inside(Vector4 plane)
                {
                    float support = Mathf.Abs(plane.x * xx + plane.z * xz) + Mathf.Abs(plane.y * yy) +
                        Mathf.Abs(plane.x * zx + plane.z * zz);
                    return plane.x * center.x + plane.y * center.y + plane.z * center.z + plane.w + support > 0f;
                }
            }

            public Bounds GridBounds(float front, float back)
            {
                var bounds = new Bounds(origin + bottomLeft * front, Vector3.zero);
                bounds.Encapsulate(origin + bottomRight * front);
                bounds.Encapsulate(origin + topLeft * front);
                bounds.Encapsulate(origin + topRight * front);
                bounds.Encapsulate(origin + bottomLeft * back);
                bounds.Encapsulate(origin + bottomRight * back);
                bounds.Encapsulate(origin + topLeft * back);
                bounds.Encapsulate(origin + topRight * back);
                return bounds;
            }
        }

        internal static bool TryProjectBounds(Camera camera, Bounds bounds, Matrix4x4 matrix,
            out Rect screen, out float nearest, out float farthest)
        {
            Vector2 min = new(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 max = new(float.NegativeInfinity, float.NegativeInfinity);
            nearest = float.PositiveInfinity;
            farthest = float.NegativeInfinity;
            Vector3 center = matrix.MultiplyPoint3x4(bounds.center);
            Vector3 x = matrix.MultiplyVector(new Vector3(bounds.extents.x, 0f, 0f));
            Vector3 y = matrix.MultiplyVector(new Vector3(0f, bounds.extents.y, 0f));
            Vector3 z = matrix.MultiplyVector(new Vector3(0f, 0f, bounds.extents.z));
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 pixel = camera.WorldToScreenPoint(center +
                    ((corner & 1) == 0 ? -x : x) + ((corner & 2) == 0 ? -y : y) + ((corner & 4) == 0 ? -z : z));
                nearest = Mathf.Min(nearest, pixel.z);
                farthest = Mathf.Max(farthest, pixel.z);
                if (pixel.z < camera.nearClipPlane) continue;
                min = Vector2.Min(min, pixel);
                max = Vector2.Max(max, pixel);
            }
            // A model crossing the near plane can extend outside its projected far corners.
            screen = nearest < camera.nearClipPlane
                ? camera.pixelRect
                : Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            return farthest >= camera.nearClipPlane && nearest <= camera.farClipPlane;
        }

        private void ClearOcclusion()
        {
            occlusionVolumes.Clear();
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
            occlusionCamera = null;
        }

        private void PrepareOcclusion(Camera camera, IReadOnlyList<OcclusionTarget> targets)
        {
            occlusionCamera = camera;
            float inverseCellSize = 1f / config.CellSizeMeters;
            Matrix4x4 worldToGrid = Matrix4x4.Scale(Vector3.one * inverseCellSize) *
                (terrain != null ? terrain.worldToLocalMatrix : Matrix4x4.identity);
            Matrix4x4 clip = camera.projectionMatrix * camera.worldToCameraMatrix;
            Vector3 forward = camera.transform.forward;
            float cameraDepth = Vector3.Dot(camera.transform.position, forward);
            foreach (OcclusionTarget target in targets)
                occlusionVolumes.Add(new OcclusionVolume(target, camera, worldToGrid, clip, forward, cameraDepth));
        }

        private static int LocalCellIndex(Chunk chunk, int x, int y)
            => (y - chunk.minY) * (chunk.maxX - chunk.minX + 1) + x - chunk.minX;

        private void FindOccludedTrees(Chunk chunk)
        {
            float reach = canopyReach / config.CellSizeMeters;
            Transform view = occlusionCamera.transform;
            Vector3 forward = view.forward;
            float middle = Vector3.Dot(chunk.bounds.center - view.position, forward);
            Vector3 extents = chunk.bounds.extents;
            float extent = Mathf.Abs(forward.x) * extents.x + Mathf.Abs(forward.y) * extents.y + Mathf.Abs(forward.z) * extents.z;
            float front = Mathf.Max(occlusionCamera.nearClipPlane, middle - extent);
            float back = middle + extent;

            foreach (OcclusionVolume volume in occlusionVolumes)
            {
                float end = Mathf.Min(volume.Target.Depth, back);
                if (end <= front) continue;

                // Clip the unit's screen rectangle to this chunk's depth slab first.
                Bounds slice = volume.GridBounds(front, end);
                Vector3 min = slice.min, max = slice.max;
                int x0 = Mathf.Max(chunk.minX, Mathf.FloorToInt(min.x - reach));
                int x1 = Mathf.Min(chunk.maxX, Mathf.FloorToInt(max.x + reach));
                int y0 = Mathf.Max(chunk.minY, Mathf.FloorToInt(min.z - reach));
                int y1 = Mathf.Min(chunk.maxY, Mathf.FloorToInt(max.z + reach));
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    CellTreeRange range = chunk.treeRanges[LocalCellIndex(chunk, x, y)];
                    for (int i = range.start; i < range.end; i++)
                        FadeIfOccluding(chunk, chunk.placements[i], new Vector2Int(x, y), volume);
                }
            }
        }

        private void FadeIfOccluding(Chunk chunk, TreePlacement tree, Vector2Int cell, in OcclusionVolume volume)
        {
            var key = (cell, tree.treeIndex);
            if (fadedTrees.ContainsKey(key)) return;
            ChunkGroup canopy = chunk.groups[tree.canopyGroup];
            ChunkGroup trunk = chunk.groups[GroupTrunk];
            if (!volume.Overlaps(canopy.meshBounds, canopy.matrices[tree.canopyIndex]) &&
                (tree.trunkIndex < 0 || !volume.Overlaps(trunk.meshBounds, trunk.matrices[tree.trunkIndex]))) return;

            bool burning = grid.GetCell(cell.x, cell.y).state is CellState.Igniting or CellState.Burning;
            fadedTrees.Add(key, burning ? BurningOccludedOpacity : OccludedOpacity);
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
                parameters.material = FadeMaterial(group.material, groupIndex, 0);
                SubmitInstances(parameters, group.mesh, fadedBuffer, clear);
            }
            if (burning > 0)
            {
                parameters.material = FadeMaterial(group.material, groupIndex, 1);
                SubmitInstances(parameters, group.mesh, burningBuffer, burning);
            }
        }

        private Material FadeMaterial(Material original, int groupIndex, int type)
        {
            fadeMaterials ??= new Material[groupCount, 3];
            Material material = fadeMaterials[groupIndex, type];
            if (material != null) return material;

            Color color = original.GetColor("_BaseColor");
            color.a = type == 2 ? 1f : type == 1 ? BurningOccludedOpacity : OccludedOpacity;
            material = new Material(fadeTemplate) { name = original.name + " Fade", enableInstancing = true };
            material.SetColor("_BaseColor", color);
            material.SetFloat("_Smoothness", original.GetFloat("_Smoothness"));
            if (groupIndex != GroupTrunk) material.SetColor(CanopySnowId, canopySnow);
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
