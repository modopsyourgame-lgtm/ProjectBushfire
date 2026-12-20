using System.Collections.Generic;
using System.Text;
using Bushfire.Render;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 사다리차 Meshy 모델을 차체와 사다리로 자른다(2026-12-20 · 사다리차 1단계).
    ///   원본: <c>Resources/Meshy/ladder_truck</c>(MeshyModelImport가 만든 단계 0 = Meshy v2 원본 · 면 58,818 · 깎지 않는다).
    ///   규칙: 모델 좌표에서 삼각형 무게중심이 <b>높이 78.3% 위</b>이고 <b>가로 가운데에서 폭 반의 45.6% 안</b>이면 사다리.
    ///   두 비율은 원본 메시를 옆 · 위에서 그려 본 값이다 — 사다리 바닥(정규화 y 0.205)이 차체 지붕(0.117) · 운전석 지붕(≈0.18)보다 위이고
    ///   사다리 폭(정규화 z ±0.13)이 차체 폭(±0.285) 안에 있다. 뒤쪽 회전대 · 들어 올림 팔 · 옆 난간은 이 상자 밖이라 차체에 남는다.
    ///   잘린 면은 새 면을 만들지 않고(모양을 꾸며 넣지 않는다) 재질을 양면으로 켜 구멍 안쪽이 비어 보이지 않게 한다.
    /// 결과: <c>Resources/Meshy/ladder_truck_parts.asset</c>(<see cref="LadderTruckParts"/>) + 메시 둘 · 재질 하나(<c>Assets/Art/Meshy/Baked</c> · <c>Materials</c>).
    /// 배치모드: -executeMethod Bushfire.EditorTools.LadderTruckSplit.RunBatch
    /// </summary>
    public static class LadderTruckSplit
    {
        public const float LadderBottomFraction = .783f;
        public const float LadderHalfWidthFraction = .456f;
        private const string BodyPath = MeshyModelImport.BakedFolder + "/ladder_truck_body.asset";
        private const string LadderPath = MeshyModelImport.BakedFolder + "/ladder_truck_ladder.asset";
        private const string MaterialPath = MeshyModelImport.MaterialFolder + "/ladder_truck_parts.mat";
        private const string PartsPath = MeshyModelImport.PrefabFolder + "/ladder_truck_parts.asset";

        [MenuItem("Tools/ProjectBushfire/Ladder Truck/Split Ladder From Model")]
        public static void Run() => Debug.Log(Split(out _));

        public static void RunBatch()
        {
            string report = Split(out bool ok);
            Debug.Log(report);
            EditorApplication.Exit(ok ? 0 : 1);
        }

        public static string Split(out bool ok)
        {
            var log = new StringBuilder("[사다리차 자르기] ladder_truck → 차체 + 사다리\n");
            ok = false;
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(MeshyModelImport.PrefabFolder + "/ladder_truck.prefab");
            MeshyModel model = prefab != null ? prefab.GetComponent<MeshyModel>() : null;
            Mesh source = model != null ? model.Lod(0) : null;
            if (source == null) return log.Append("  ✘ ladder_truck 프리팹 · 단계 0 메시가 없다(Import Meshy Models 먼저)").ToString();
            if (source.subMeshCount != 1) return log.Append($"  ✘ 서브메시 {source.subMeshCount}개 — 하나라고 가정했다").ToString();

            Matrix4x4 m = model.MeshToModel(0);
            Matrix4x4 n = m.inverse.transpose;
            Vector3[] v = source.vertices;
            Vector3[] nr = source.normals;
            Vector2[] uv = source.uv;
            int[] tri = source.triangles;
            var p = new Vector3[v.Length];
            var q = new Vector3[v.Length];
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            for (int i = 0; i < v.Length; i++)
            {
                p[i] = m.MultiplyPoint3x4(v[i]);
                q[i] = nr.Length == v.Length ? n.MultiplyVector(nr[i]).normalized : Vector3.up;
                min = Vector3.Min(min, p[i]); max = Vector3.Max(max, p[i]);
            }
            Vector3 size = max - min;
            float cutY = min.y + size.y * LadderBottomFraction;
            float halfW = size.x * .5f * LadderHalfWidthFraction;
            float midX = (min.x + max.x) * .5f;
            int triCount = tri.Length / 3;
            var isLadder = new bool[triCount];
            int ladderTris = 0;
            for (int t = 0; t < triCount; t++)
            {
                Vector3 c = (p[tri[3 * t]] + p[tri[3 * t + 1]] + p[tri[3 * t + 2]]) / 3f;
                isLadder[t] = c.y > cutY && Mathf.Abs(c.x - midX) < halfW;
                if (isLadder[t]) ladderTris++;
            }

            // 사다리 경계 → 회전 축 = 뒤 끝(z 최소) · 사다리 바닥 · 가로 가운데.
            Vector3 lmin = Vector3.positiveInfinity, lmax = Vector3.negativeInfinity;
            for (int t = 0; t < triCount; t++)
            {
                if (!isLadder[t]) continue;
                for (int k = 0; k < 3; k++) { Vector3 a = p[tri[3 * t + k]]; lmin = Vector3.Min(lmin, a); lmax = Vector3.Max(lmax, a); }
            }
            var pivot = new Vector3(midX, lmin.y, lmin.z);

            Mesh body = Build("ladder_truck_body", false, Vector3.zero);
            Mesh ladder = Build("ladder_truck_ladder", true, pivot);
            int bodyOpen = OpenEdges(false), ladderOpen = OpenEdges(true), origOpen = OpenEdges(null);

            Directory(MeshyModelImport.BakedFolder);
            body = Save(body, BodyPath);
            ladder = Save(ladder, LadderPath);
            Material baseMaterial = model.Material(0);
            var material = new Material(baseMaterial) { name = "ladder_truck_parts", enableInstancing = true };
            if (material.HasProperty("_Cull")) material.SetFloat("_Cull", 0f);
            if (material.HasProperty("_CullMode")) material.SetFloat("_CullMode", 0f);
            material.doubleSidedGI = true;
            material = SaveMaterial(material, MaterialPath);

            var parts = AssetDatabase.LoadAssetAtPath<LadderTruckParts>(PartsPath);
            bool fresh = parts == null;
            if (fresh) parts = ScriptableObject.CreateInstance<LadderTruckParts>();
            parts.body = body;
            parts.ladder = ladder;
            parts.pivot = pivot;
            parts.ladderLength = lmax.z - lmin.z;
            parts.ladderWidth = lmax.x - lmin.x;
            parts.ladderHeight = lmax.y - lmin.y;
            parts.bodyOpenEdges = bodyOpen;
            parts.ladderOpenEdges = ladderOpen;
            parts.material = material;
            if (fresh) AssetDatabase.CreateAsset(parts, PartsPath);
            EditorUtility.SetDirty(parts);
            AssetDatabase.SaveAssets();

            log.AppendLine($"  모델 크기 {size.x:F2} × {size.y:F2} × {size.z:F2} m · 원본 면 {triCount} · 원본 열린 모서리 {origOpen}");
            log.AppendLine($"  자르는 높이 {cutY:F2} m · 가로 ±{halfW:F2} m");
            log.AppendLine($"  사다리 면 {ladderTris} · 차체 면 {triCount - ladderTris} · 합 {triCount}(면을 줄이지 않았다)");
            log.AppendLine($"  사다리 한 마디 길이 {parts.ladderLength:F2} · 폭 {parts.ladderWidth:F2} · 높이 {parts.ladderHeight:F2} m · 회전 축 {pivot}");
            log.AppendLine($"  잘린 자리 열린 모서리 — 차체 {bodyOpen} · 사다리 {ladderOpen}(재질 양면 {material.GetFloat("_Cull"):F0}=끔)");
            ok = ladderTris > 0 && ladderTris < triCount && origOpen == 0 && parts.ladderLength > size.z * .8f;
            log.Append(ok ? "▶ 통과" : "▶ 실패");
            return log.ToString();

            Mesh Build(string name, bool wantLadder, Vector3 origin)
            {
                var map = new Dictionary<int, int>();
                var pv = new List<Vector3>(); var pn = new List<Vector3>(); var pu = new List<Vector2>(); var pt = new List<int>();
                for (int t = 0; t < triCount; t++)
                {
                    if (isLadder[t] != wantLadder) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int i = tri[3 * t + k];
                        if (!map.TryGetValue(i, out int j))
                        {
                            j = pv.Count; map[i] = j;
                            pv.Add(p[i] - origin); pn.Add(q[i]); pu.Add(uv.Length == v.Length ? uv[i] : Vector2.zero);
                        }
                        pt.Add(j);
                    }
                }
                var mesh = new Mesh { name = name, indexFormat = pv.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
                mesh.SetVertices(pv); mesh.SetNormals(pn); mesh.SetUVs(0, pu); mesh.SetTriangles(pt, 0);
                mesh.RecalculateBounds();
                return mesh;
            }

            // 같은 자리 정점을 하나로 보고(UV 이음매) 한 면에만 쓰인 모서리를 센다. part null = 원본 전체.
            int OpenEdges(bool? part)
            {
                var weld = new Dictionary<Vector3Int, int>();
                var id = new int[v.Length];
                for (int i = 0; i < v.Length; i++)
                {
                    var key = new Vector3Int(Mathf.RoundToInt(v[i].x * 1e5f), Mathf.RoundToInt(v[i].y * 1e5f), Mathf.RoundToInt(v[i].z * 1e5f));
                    if (!weld.TryGetValue(key, out int w)) { w = weld.Count; weld[key] = w; }
                    id[i] = w;
                }
                var count = new Dictionary<long, int>();
                for (int t = 0; t < triCount; t++)
                {
                    if (part.HasValue && isLadder[t] != part.Value) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int a = id[tri[3 * t + k]], b = id[tri[3 * t + (k + 1) % 3]];
                        long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                        count.TryGetValue(key, out int c); count[key] = c + 1;
                    }
                }
                int open = 0;
                foreach (int c in count.Values) if (c == 1) open++;
                return open;
            }
        }

        private static void Directory(string folder) => System.IO.Directory.CreateDirectory(folder);

        private static Mesh Save(Mesh mesh, string path)
        {
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing == null) { AssetDatabase.CreateAsset(mesh, path); return mesh; }
            EditorUtility.CopySerialized(mesh, existing);
            Object.DestroyImmediate(mesh);
            EditorUtility.SetDirty(existing);
            return existing;
        }

        private static Material SaveMaterial(Material material, string path)
        {
            Material existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing == null) { AssetDatabase.CreateAsset(material, path); return material; }
            existing.CopyPropertiesFromMaterial(material);
            existing.doubleSidedGI = true;
            existing.enableInstancing = true;
            Object.DestroyImmediate(material);
            EditorUtility.SetDirty(existing);
            return existing;
        }
    }
}
