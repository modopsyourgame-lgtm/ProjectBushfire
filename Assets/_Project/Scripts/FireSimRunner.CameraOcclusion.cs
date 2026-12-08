using System.Collections.Generic;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        // 측정 실행기에서만 생성한다. 일반 플레이와 성능을 재는 프레임에서는 광선을 검사하지 않는다.
        private TreeOcclusionSurvey treeOcclusionSurvey;

        private void MeasureSurveyOcclusion(out int fireTotal, out int fireTerrain, out int fireTrees, out int fireBoth,
                                            out int unitTotal, out int unitTerrain, out int unitTrees, out int unitBoth,
                                            out int unitIcons)
        {
            treeOcclusionSurvey ??= new TreeOcclusionSurvey();
            treeOcclusionSurvey.samples.Clear();
            unitIcons = 0;
            for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                if (grid.GetCell(x, y).state is not (CellState.Igniting or CellState.Burning)) continue;
                TakeSample(CameraProbeSurface(x + .5f, y + .5f), isUnit: false);
            }
            foreach (Unit unit in unitManager.Units)
            {
                if (unit.Lost || unit is FireTruck { IsStored: true }) continue;
                if (gridRenderer.TryBodyWorldCenter(unit, out Vector3 center) && TakeSample(center, isUnit: true)
                    && TryUnitIconRect(unit, out _)) unitIcons++;
            }

            gridRenderer.Trees.VisitDrawnTreeGroups(treeOcclusionSurvey.IntersectGroup);
            fireTotal = fireTerrain = fireTrees = fireBoth = unitTotal = unitTerrain = unitTrees = unitBoth = 0;
            foreach (SurveySample sample in treeOcclusionSurvey.samples)
            {
                if (sample.unit)
                {
                    unitTotal++;
                    if (sample.terrain) unitTerrain++;
                    if (sample.tree) unitTrees++;
                    if (sample.terrain && sample.tree) unitBoth++;
                }
                else
                {
                    fireTotal++;
                    if (sample.terrain) fireTerrain++;
                    if (sample.tree) fireTrees++;
                    if (sample.terrain && sample.tree) fireBoth++;
                }
            }

            bool TakeSample(Vector3 world, bool isUnit)
            {
                Vector3 pixel = viewCamera.WorldToScreenPoint(world);
                if (pixel.z < viewCamera.nearClipPlane || pixel.z > viewCamera.farClipPlane ||
                    !viewCamera.pixelRect.Contains((Vector2)pixel)) return false;
                Ray ray = viewCamera.ScreenPointToRay(pixel);
                // 끝의 5cm는 수치 허용치. 불셀 자체가 놓인 삼각형을 가림으로 세지 않는다.
                float length = Vector3.Dot(world - ray.origin, ray.direction) - .05f;
                if (length <= 0f) return false;
                bool terrain = false;
                if (gridRenderer.TryRayToGridPoint(ray, out Vector2 hit))
                {
                    Vector3 surface = CameraProbeSurface(hit.x, hit.y);
                    terrain = Vector3.Dot(surface - ray.origin, ray.direction) < length;
                }
                treeOcclusionSurvey.samples.Add(new SurveySample { ray = ray, length = length, unit = isUnit, terrain = terrain });
                return true;
            }
        }

        private Vector3 CameraProbeSurface(float x, float y) => gridRenderer.transform.TransformPoint(
            new Vector3(x * config.CellSizeMeters, gridRenderer.SurfaceHeightAtGrid(x, y), y * config.CellSizeMeters));

        private struct SurveySample
        {
            public Ray ray;
            public float length;
            public bool unit, terrain, tree;
        }

        private sealed class TreeOcclusionSurvey
        {
            internal readonly List<SurveySample> samples = new();
            private readonly Dictionary<Mesh, (Bounds bounds, Vector3[] vertices, int[] indices)> geometry = new();

            internal void IntersectGroup(Bounds chunkBounds, Mesh mesh, Matrix4x4[] matrices, int count)
            {
                for (int i = 0; i < samples.Count; i++)
                {
                    SurveySample sample = samples[i];
                    if (sample.tree) continue;
                    if (!chunkBounds.Contains(sample.ray.origin) &&
                        (!chunkBounds.IntersectRay(sample.ray, out float entry) || entry >= sample.length)) continue;
                    if (!geometry.TryGetValue(mesh, out var shape))
                        geometry.Add(mesh, shape = (mesh.bounds, mesh.vertices, mesh.GetTriangles(0)));

                    for (int m = 0; m < count; m++)
                    {
                        ref Matrix4x4 placement = ref matrices[m];
                        // TreeScatter.Push의 직교하는 세 축으로 감싸는 구. 삼각형 검사에서만 가림을 확정한다.
                        Vector3 ext = shape.bounds.extents;
                        float radius2 = ext.x * ext.x * (placement.m00 * placement.m00 + placement.m20 * placement.m20)
                                      + ext.y * ext.y * placement.m11 * placement.m11
                                      + ext.z * ext.z * (placement.m02 * placement.m02 + placement.m22 * placement.m22);
                        Vector3 delta = placement.MultiplyPoint3x4(shape.bounds.center) - sample.ray.origin;
                        float nearest = Mathf.Clamp(Vector3.Dot(delta, sample.ray.direction), 0f, sample.length);
                        if ((delta - sample.ray.direction * nearest).sqrMagnitude > radius2) continue;

                        Matrix4x4 inverse = placement.inverse;
                        Vector3 origin = inverse.MultiplyPoint3x4(sample.ray.origin);
                        Vector3 segment = inverse.MultiplyVector(sample.ray.direction * sample.length);
                        if (!HitsTriangles(origin, segment, shape.vertices, shape.indices)) continue;
                        sample.tree = true;
                        samples[i] = sample;
                        break;
                    }
                }
            }

            // Möller–Trumbore. 로컬 구간의 t는 0..1이므로 비균등 스케일에도 표본 뒤의 나무가 세어지지 않는다.
            private static bool HitsTriangles(Vector3 origin, Vector3 segment, Vector3[] vertices, int[] indices)
            {
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Vector3 a = vertices[indices[i]];
                    Vector3 ab = vertices[indices[i + 1]] - a, ac = vertices[indices[i + 2]] - a;
                    Vector3 p = Vector3.Cross(segment, ac);
                    float det = Vector3.Dot(ab, p);
                    if (det <= .0000001f) continue;  // 나무 재질의 뒷면 컬링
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
        }
    }
}
