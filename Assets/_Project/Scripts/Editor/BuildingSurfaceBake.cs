using System;
using System.Collections.Generic;
using System.IO;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 건물 모델의 네 면 표면 지도 굽기(2026-12-25 claude/spray-aim) — <see cref="SurfaceModel"/>. 면마다 「가로 × 높이」 칸 가운데로 바깥 → 안 광선을 쏴
    /// 처음 닿은 좌표를 <c>Resources/FireLook/surfaces.bytes</c>에 담는다(물줄기가 겉면에 닿게). 모델을 바꾸면 불 자리(anchors.json)와 함께 다시 굽는다.
    /// </summary>
    public static class BuildingSurfaceBake
    {
        public const string OutputPath = "Assets/_Project/Resources/FireLook/surfaces.bytes";

        [MenuItem("Tools/ProjectBushfire/Fire Look/Bake Building Surfaces")]
        public static void Bake()
        {
            var ids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (BuildingType type in Enum.GetValues(typeof(BuildingType)))
            {
                string[] list = BuildingTypes.ModelIds(type);
                if (list != null) foreach (string id in list) ids.Add(id);
            }
            var models = new List<SurfaceModel>();
            foreach (string id in ids)
            {
                MeshyModel model = MeshyLibrary.Get(id);
                if (model == null) { Debug.LogWarning($"[겉면 굽기] 모델 없음: {id}"); continue; }
                SurfaceModel baked = BakeModel(model);
                models.Add(baked);
                Debug.Log($"[겉면 굽기] {id} {baked.Max.x - baked.Min.x:F1}×{baked.Max.z - baked.Min.z:F1}×{baked.Max.y:F1}m · 칸 {baked.StepU:F2}×{baked.StepY:F2}m · " +
                          $"{baked.Cols[0]}+{baked.Cols[2]}열 × {baked.Rows}행");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(OutputPath)!);
            using (var w = new BinaryWriter(File.Create(OutputPath))) SurfaceModel.Write(w, models);
            AssetDatabase.ImportAsset(OutputPath);
            BuildingSurfaces.Reload();
            Debug.Log($"[겉면 굽기] {models.Count}개 모델 → {OutputPath} ({new FileInfo(OutputPath).Length / 1024}KB)");
        }

        public static void BakeBatch()
        {
            try { Bake(); EditorApplication.Exit(0); }
            catch (Exception e) { Debug.LogError(e); EditorApplication.Exit(1); }
        }

        public static SurfaceModel BakeModel(MeshyModel model)
        {
            FireLookAnchorBake.ReadTriangles(model, out Vector3[] tri, out Bounds bounds);
            var surface = new SurfaceModel { Id = model.id, Min = bounds.min, Max = bounds.max };
            surface.Allocate(SurfaceModel.StepFor(bounds.size), SurfaceModel.StepYFor(bounds.size.y));
            for (int face = 0; face < 4; face++)
            {
                int across = SurfaceModel.AcrossAxis(face), depth = SurfaceModel.DepthAxis(face);
                int cols = surface.Cols[face], rows = surface.Rows;
                // 삼각형을 (가로, 높이) 칸에 나눠 담아 광선마다 그 칸 것만 본다.
                var buckets = new List<int>[cols * rows];
                for (int i = 0; i + 2 < tri.Length; i += 3)
                {
                    Vector3 a = tri[i], b = tri[i + 1], c = tri[i + 2];
                    int c0 = Mathf.Clamp(surface.ColOf(face, Mathf.Min(a[across], b[across], c[across])), 0, cols - 1);
                    int c1 = Mathf.Clamp(surface.ColOf(face, Mathf.Max(a[across], b[across], c[across])), 0, cols - 1);
                    int r0 = Mathf.Clamp(surface.RowOf(Mathf.Min(a.y, b.y, c.y)), 0, rows - 1);
                    int r1 = Mathf.Clamp(surface.RowOf(Mathf.Max(a.y, b.y, c.y)), 0, rows - 1);
                    for (int r = r0; r <= r1; r++)
                        for (int k = c0; k <= c1; k++)
                            (buckets[r * cols + k] ??= new List<int>()).Add(i);
                }
                Vector3 normal = SurfaceModel.Normals[face];
                float start = face % 2 == 0 ? surface.Max[depth] + 1f : surface.Min[depth] - 1f;
                for (int r = 0; r < rows; r++)
                    for (int k = 0; k < cols; k++)
                    {
                        List<int> list = buckets[r * cols + k];
                        if (list == null) continue;
                        var local = new Vector3[list.Count * 3];
                        for (int n = 0; n < list.Count; n++)
                            for (int v = 0; v < 3; v++) local[n * 3 + v] = tri[list[n] + v];
                        var origin = new Vector3(0f, surface.HeightAt(r), 0f);
                        origin[across] = surface.AcrossAt(face, k);
                        origin[depth] = start;
                        if (FireLookAnchorBake.Cast(local, origin, -normal, out float distance, out _))
                            surface.Depth[face][r * cols + k] = surface.Quantize(face, start - normal[depth] * distance);
                        // 바깥 껍질 — 칸 안의 여러 높이 가운데 가장 먼저 닿는 것(얇은 처마 · 현관 지붕)
                        float nearest = float.MaxValue;
                        for (int sub = 0; sub < 18; sub++)
                        {
                            origin.y = surface.Min.y + (r + (sub / 3 + .5f) / 6f) * surface.StepY;
                            origin[across] = surface.AcrossAt(face, k) + (sub % 3 - 1) * surface.StepU * .34f;
                            if (FireLookAnchorBake.Cast(local, origin, -normal, out float d, out _)) nearest = Mathf.Min(nearest, d);
                        }
                        if (nearest < float.MaxValue) surface.Outer[face][r * cols + k] = surface.Quantize(face, start - normal[depth] * nearest);
                    }
            }
            return surface;
        }
    }
}
