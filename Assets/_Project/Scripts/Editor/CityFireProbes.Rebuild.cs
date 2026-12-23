using System.Linq;
using System.Text;
using Bushfire.Render;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 도시 다시 짓기 B1(2026-12-14) 검사 — docs/CITY_REBUILD.md. 번호는 지시서의 새 검사 ①~⑪.
    /// </summary>
    public static partial class CityFireProbes
    {
        // ── ⑦ 단계 전환 · 인스턴싱 묶음 / ⑧ 모델 크기 ─────────────────

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe Meshy Models (7 · 8)")]
        public static void RunMeshyModels() => Run("Meshy 모델", CheckMeshyModels);

        private static bool CheckMeshyModels(StringBuilder report)
        {
            bool ok = true;
            var manifest = MeshyModelImport.ReadManifest();
            int found = 0, sized = 0, grounded = 0, lodGroups = 0;
            foreach ((string id, string realSize) in manifest)
            {
                MeshyModel model = MeshyLibrary.Get(id);
                if (model == null) { report.AppendLine($"  ✘ {id}: Resources/Meshy 프리팹 없음"); continue; }
                found++;
                // 실제로 그려지는 경계 = 단계 0 메시 경계 × 메시 → 모델 행렬(여덟 꼭짓점).
                Bounds b = model.Lod(0).bounds;
                Matrix4x4 m = model.MeshToModel(0);
                Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 p = m.MultiplyPoint3x4(new Vector3((corner & 1) == 0 ? b.min.x : b.max.x,
                        (corner & 2) == 0 ? b.min.y : b.max.y, (corner & 4) == 0 ? b.min.z : b.max.z));
                    lo = Vector3.Min(lo, p);
                    hi = Vector3.Max(hi, p);
                }
                Vector3 size = hi - lo;
                Vector3 target = MeshyModelImport.TargetSize(id, realSize);
                bool fits = true;
                string detail = "";
                for (int axis = 0; axis < 3; axis++)
                {
                    if (float.IsNaN(target[axis])) continue;
                    float ratio = size[axis] / target[axis];
                    detail += $" {"xyz"[axis]} {size[axis]:F1}/{target[axis]:F1}m({ratio:P0})";
                    if (ratio < .9f || ratio > 1.1f) fits = false;
                }
                bool ground = Mathf.Abs(lo.y) <= .02f * Mathf.Max(1f, size.y) && Mathf.Abs((lo.x + hi.x) * .5f) <= .02f * size.x &&
                              Mathf.Abs((lo.z + hi.z) * .5f) <= .02f * size.z;
                bool group = model.GetComponent<LODGroup>() is LODGroup g && g.lodCount == 3 && model.Lod(1) != null && model.Lod(2) != null;
                if (fits) sized++;
                if (ground) grounded++;
                if (group) lodGroups++;
                if (!fits || !ground || !group)
                    report.AppendLine($"  ✘ {id}: 「{realSize}」{detail} · 바닥 y {lo.y:F2} · 가운데 ({(lo.x + hi.x) * .5f:F2}, {(lo.z + hi.z) * .5f:F2}) · 단계 {group}");
                else report.AppendLine($"    {id,-24}{detail}");
            }
            ok &= Expect(report, found == manifest.Count && manifest.Count == 31, $"manifest 31개 모두 프리팹이 있다({found}/{manifest.Count})");
            ok &= Expect(report, sized == manifest.Count, $"그려지는 크기가 real_size와 ±10% 안({sized}/{manifest.Count})");
            ok &= Expect(report, grounded == manifest.Count, $"바닥이 y=0 · 가로 가운데가 원점({grounded}/{manifest.Count})");
            ok &= Expect(report, lodGroups == manifest.Count, $"단계 셋(LODGroup · 단계 1 · 2 메시)이 있다({lodGroups}/{manifest.Count})");

            // ⑦ 단계 전환 — 1080p · 세로 시야각 45°에서 14m 집을 100 · 500 · 2,000m에서 본다.
            MeshyModel house = MeshyLibrary.Get("house_1storey");
            if (house == null) return false;
            float size14 = house.sizeMeters.magnitude;
            int Level(MeshyModel m, float distance) => MeshyLibrary.LodFor(m, MeshyLibrary.ProjectedPixels(Vector3.zero, 45f, 1080f, new Vector3(0f, 0f, distance), m.sizeMeters.magnitude));
            int near = Level(house, 100f), middle = Level(house, 800f), far = Level(house, 2000f), tiny = Level(house, 5000f);   // 중간 거리 500 → 800m(보통의 전환 크기가 60 → 40px가 되며 500m 집은 50px라 원본이다 · 2026-12-17)
            report.AppendLine($"  단계 전환(집 {size14:F1}m · 1080p · 45°) — 100m {near} · 800m {middle} · 2,000m {far} · 5,000m {tiny} " +
                              $"(원본 문턱 건물 {MeshyLibrary.DetailPixels}px · 차 {MeshyLibrary.VehicleDetailPixels}px · 나무 {MeshyLibrary.TreeDetailPixels}px)");
            ok &= Expect(report, near == 0 && middle == 1 && far == 1 && tiny == 2 && house.impostor,
                "건물은 가까이 원본 v2(0) → 중간 · 멀리 임포스터(1) → 아주 작으면 상자(2) — 면을 줄인 중간 모델은 없다");
            MeshyModel sedan = MeshyLibrary.Get("car_sedan"), tree = MeshyLibrary.Get("street_tree");
            ok &= Expect(report, sedan != null && Level(sedan, 500f) == 0 && tree != null && Level(tree, 500f) == 1 && Level(tree, 20f) == 0,
                $"차는 500m에서도 원본({Level(sedan, 500f)}) · 나무는 500m 빌보드({Level(tree, 500f)}) · 20m 원본({Level(tree, 20f)})");

            MeshyModel tender = MeshyLibrary.Get("water_tender");
            ok &= Expect(report, tender != null && tender.impostor && Level(tender, 100f) == 0 && Level(tender, 5000f) == 1,
                $"급수차는 가까이 원본 v2(0) · 아주 멀리 임포스터(1)");

            // ⑦ 인스턴싱 묶음 — 같은 모델 · 같은 단계는 1,023개씩 한 번. 집 단계 1 1,500채 + 단계 0 10채 + 다른 모델 3대.
            var batcher = new MeshyBatcher();
            batcher.Clear();
            for (int i = 0; i < 1500; i++) batcher.Add(house, 1, Matrix4x4.Translate(new Vector3(i * 20f, 0f, 0f)));
            for (int i = 0; i < 10; i++) batcher.Add(house, 0, Matrix4x4.Translate(new Vector3(i * 20f, 0f, 50f)));
            MeshyModel truck = MeshyLibrary.Get("fire_engine");
            for (int i = 0; i < 3; i++) batcher.Add(truck, 0, Matrix4x4.Translate(new Vector3(i * 10f, 0f, 90f)));
            int calls = batcher.Flush(0);
            report.AppendLine($"  묶음 — 1,513개 → 묶음 종류 {batcher.Groups} · 그리기 호출 {calls} · 단계별 {batcher.InstancesByLod[0]}/{batcher.InstancesByLod[1]}/{batcher.InstancesByLod[2]}");
            ok &= Expect(report, batcher.Groups == 3 && calls == 4, "같은 모델 · 단계끼리 묶여 4번에 그린다(1,500 = 1,023 + 477)");
            return ok;
        }
    }
}
