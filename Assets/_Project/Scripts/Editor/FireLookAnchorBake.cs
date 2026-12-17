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
    /// B3 건물 불 자리 굽기(2026-12-17) — 건물 모델마다 메시에 광선을 쏴 「층 높이(3.2m) 간격으로 사방 벽면」과 「지붕」의 표면 점 · 법선을 골라
    /// <c>Resources/FireLook/anchors.json</c>에 담는다. 광선은 경계 상자 밖에서 안쪽(벽) · 위에서 아래(지붕)로 쏘고 첫 삼각형에 맞은 점을 쓴다.
    /// 모델 좌표(바닥 가운데 원점 · 앞 +Z)이며 모델의 <c>meshToModel[0]</c>을 이미 곱한 값이다.
    /// 자리 순서는 <see cref="FireLookAnchors.SpreadOrder"/> — 앞에서부터 n개를 쓰면 사방에 퍼진다.
    /// </summary>
    public static class FireLookAnchorBake
    {
        public const string OutputPath = "Assets/_Project/Resources/FireLook/anchors.json";

        [MenuItem("Tools/ProjectBushfire/Fire Look/Bake Fire Anchors")]
        public static void Bake()
        {
            var ids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (BuildingType type in Enum.GetValues(typeof(BuildingType)))
            {
                string[] list = BuildingTypes.ModelIds(type);
                if (list != null) foreach (string id in list) ids.Add(id);
            }
            var models = new List<FireAnchorModel>();
            foreach (string id in ids)
            {
                MeshyModel model = MeshyLibrary.Get(id);
                if (model == null) { Debug.LogWarning($"[불 자리 굽기] 모델 없음: {id}"); continue; }
                FireAnchorModel baked = BakeModel(model);
                models.Add(baked);
                Debug.Log($"[불 자리 굽기] {id} 높이 {baked.height:F1}m · 벽 {baked.walls.Length} · 지붕 {baked.roofs.Length}");
            }
            var file = new FireAnchorFile { models = models.ToArray() };
            Directory.CreateDirectory(Path.GetDirectoryName(OutputPath)!);
            File.WriteAllText(OutputPath, JsonUtility.ToJson(file, false));
            AssetDatabase.ImportAsset(OutputPath);
            FireLookAnchors.Reload();
            Debug.Log($"[불 자리 굽기] {models.Count}개 모델 → {OutputPath}");
        }

        public static void BakeBatch()
        {
            try { Bake(); EditorApplication.Exit(0); }
            catch (Exception e) { Debug.LogError(e); EditorApplication.Exit(1); }
        }

        /// <summary>모델 좌표의 삼각형(경계 상자 · 광선 맞춤)을 꺼낸다.</summary>
        internal static void ReadTriangles(MeshyModel model, out Vector3[] tri, out Bounds bounds)
        {
            Mesh mesh = model.Lod(0);
            Matrix4x4 toModel = model.MeshToModel(0);
            Vector3[] vertices = mesh.vertices;
            var list = new List<Vector3>(mesh.triangles.Length);
            bounds = new Bounds(toModel.MultiplyPoint3x4(vertices[0]), Vector3.zero);
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                int[] indices = mesh.GetTriangles(s);
                foreach (int index in indices) list.Add(toModel.MultiplyPoint3x4(vertices[index]));
            }
            foreach (Vector3 v in list) bounds.Encapsulate(v);
            tri = list.ToArray();
        }

        /// <summary>광선과 삼각형 목록의 가장 가까운 교점(Möller–Trumbore · 양면). 맞으면 거리 · 바깥 쪽 법선.</summary>
        internal static bool Cast(Vector3[] tri, Vector3 origin, Vector3 direction, out float distance, out Vector3 normal)
        {
            distance = float.MaxValue;
            normal = Vector3.up;
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                Vector3 a = tri[i], e1 = tri[i + 1] - a, e2 = tri[i + 2] - a;
                Vector3 pvec = Vector3.Cross(direction, e2);
                float det = Vector3.Dot(e1, pvec);
                if (Mathf.Abs(det) < 1e-9f) continue;
                float inv = 1f / det;
                Vector3 tvec = origin - a;
                float u = Vector3.Dot(tvec, pvec) * inv;
                if (u < 0f || u > 1f) continue;
                Vector3 qvec = Vector3.Cross(tvec, e1);
                float v = Vector3.Dot(direction, qvec) * inv;
                if (v < 0f || u + v > 1f) continue;
                float t = Vector3.Dot(e2, qvec) * inv;
                if (t <= 1e-4f || t >= distance) continue;
                distance = t;
                Vector3 n = Vector3.Cross(e1, e2).normalized;
                normal = Vector3.Dot(n, direction) > 0f ? -n : n;   // 광선이 오는 쪽(바깥)을 향하게
            }
            return distance < float.MaxValue;
        }

        public static FireAnchorModel BakeModel(MeshyModel model)
        {
            ReadTriangles(model, out Vector3[] tri, out Bounds bounds);
            float top = bounds.max.y;
            float height = Mathf.Max(2f, top);
            int floors = Mathf.Clamp(Mathf.FloorToInt(height / FireLookAnchors.FloorHeightMeters), 1, 20);
            var walls = new List<FireAnchor>();
            Vector3 min = bounds.min, max = bounds.max;
            float margin = 1f;
            for (int f = 0; f < floors; f++)
            {
                float y = Mathf.Min(top * .95f, (f + .55f) * FireLookAnchors.FloorHeightMeters);
                foreach (float u in new[] { .25f, .75f })
                {
                    float z = Mathf.Lerp(min.z, max.z, u), x = Mathf.Lerp(min.x, max.x, u);
                    TryWall(tri, new Vector3(max.x + margin, y, z), Vector3.left, f, walls);
                    TryWall(tri, new Vector3(min.x - margin, y, z), Vector3.right, f, walls);
                    TryWall(tri, new Vector3(x, y, max.z + margin), Vector3.back, f, walls);
                    TryWall(tri, new Vector3(x, y, min.z - margin), Vector3.forward, f, walls);
                }
            }
            var roofs = new List<FireAnchor>();
            var candidates = new List<FireAnchor>();
            foreach (var (u, v) in new[] { (.5f, .5f), (.25f, .25f), (.75f, .75f), (.25f, .75f), (.75f, .25f), (.5f, .25f), (.5f, .75f), (.25f, .5f), (.75f, .5f) })
            {
                Vector3 origin = new(Mathf.Lerp(min.x, max.x, u), top + margin, Mathf.Lerp(min.z, max.z, v));
                if (!Cast(tri, origin, Vector3.down, out float d, out Vector3 n) || n.y < .5f) continue;
                Vector3 p = origin + Vector3.down * d;
                var anchor = new FireAnchor { p = p + n * .05f, n = n, f = -1 };
                // 법선 방향으로 다시 쏴도 같은 면에 닿는 점만(경사 지붕 가장자리 · 모서리 점 제외)
                if (!Cast(tri, anchor.p + n * .4f, -n, out float back, out _) || Mathf.Abs(back - .45f) > .08f) continue;
                candidates.Add(anchor);
            }
            if (candidates.Count > 0)
            {
                // 굴뚝 · 탑처럼 한 점만 높은 모델이 있어 「가장 높은 점 근처」가 아니라 가장 흔한 지붕 높이(중앙값) 근처를 지붕으로 쓴다.
                var ys = new List<float>();
                foreach (FireAnchor c in candidates) ys.Add(c.p.y);
                ys.Sort();
                float median = ys[ys.Count / 2];
                foreach (FireAnchor c in candidates) if (Mathf.Abs(c.p.y - median) <= Mathf.Max(1.5f, top * .08f)) roofs.Add(c);
            }
            int wallCap = Mathf.Min(FireLookAnchors.MaxWalls, FireLookAnchors.HeightClassWalls(height));
            int roofCap = Mathf.Min(FireLookAnchors.MaxRoofs, FireLookAnchors.HeightClassRoofs(height));
            return new FireAnchorModel
            {
                id = model.id, height = height, size = bounds.size,
                walls = FireLookAnchors.SpreadOrder(walls, wallCap),
                roofs = FireLookAnchors.SpreadOrder(roofs, roofCap),
            };
        }

        private static void TryWall(Vector3[] tri, Vector3 origin, Vector3 direction, int floor, List<FireAnchor> into)
        {
            if (!Cast(tri, origin, direction, out float distance, out Vector3 normal)) return;
            if (Mathf.Abs(normal.y) > .6f) return;   // 거의 수평인 면(처마 · 발코니 윗면)은 벽이 아니다
            into.Add(new FireAnchor { p = origin + direction * distance + normal * .05f, n = new Vector3(normal.x, 0f, normal.z).normalized, f = floor });
        }
    }
}
