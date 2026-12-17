using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// B3 불 자리 검사(2026-12-17) — ② 구워 둔 불 자리가 모델 표면 위(0.12m 안)에 있고, 사방(동 · 서 · 남 · 북)에 퍼져 있으며,
    /// 키가 큰 건물일수록 자리가 많다. 대조군: 자리를 법선 쪽으로 1.5m 띄우면 같은 판정이 ✘를 낸다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/Fire Look/Probe Fire Anchors (2)")]
        public static void RunFireAnchors() => Run("불 자리", CheckFireAnchors);

        private static bool CheckFireAnchors(StringBuilder report)
        {
            bool ok = true;
            FireLookAnchors.Reload();
            var ids = new SortedSet<string>(System.StringComparer.Ordinal);
            foreach (BuildingType type in System.Enum.GetValues(typeof(BuildingType)))
            {
                string[] list = BuildingTypes.ModelIds(type);
                if (list != null) foreach (string id in list) ids.Add(id);
            }
            int models = 0, surfaceBad = 0, shiftedBad = 0, sideBad = 0, anchors = 0;
            var byHeight = new List<(float height, int walls, int roofs)>();
            foreach (string id in ids)
            {
                MeshyModel model = MeshyLibrary.Get(id);
                if (model == null) { report.AppendLine($"    모델 없음 {id}"); ok = false; continue; }
                FireAnchorModel baked = FireLookAnchors.For(id, model.sizeMeters);
                FireLookAnchorBake.ReadTriangles(model, out Vector3[] tri, out Bounds bounds);
                models++;
                bool onSurface(FireAnchor a, float lift)
                {
                    Vector3 origin = a.p + a.n * (.4f + lift);
                    return FireLookAnchorBake.Cast(tri, origin, -a.n, out float d, out _) && Mathf.Abs(d - (.4f + lift) + .05f) < .12f;
                }
                int bad = 0, shiftedHit = 0;
                var sides = new HashSet<int>();
                foreach (FireAnchor a in baked.walls.Concat(baked.roofs))
                {
                    anchors++;
                    if (!onSurface(a, 0f)) bad++;
                    // 대조 — 1.5m 띄운 자리는 표면 판정을 통과하면 안 된다
                    if (onSurface(new FireAnchor { p = a.p + a.n * 1.5f, n = a.n, f = a.f }, 0f)) shiftedHit++;
                }
                foreach (FireAnchor a in baked.walls)
                    sides.Add(Mathf.Abs(a.n.x) > Mathf.Abs(a.n.z) ? (a.n.x > 0 ? 0 : 1) : (a.n.z > 0 ? 2 : 3));
                surfaceBad += bad;
                shiftedBad += shiftedHit;
                int sideCount = sides.Count;
                // 벽이 있는 모델은 되도록 사방에 — 한쪽만 마주 보는 모델(붙은 건물 등)은 예외로 세지 않고 보고만 한다.
                if (baked.walls.Length >= 4 && sideCount < 3) sideBad++;
                byHeight.Add((baked.height, baked.walls.Length, baked.roofs.Length));
                report.AppendLine($"    {id,-28} 높이 {baked.height,5:F1}m · 벽 {baked.walls.Length,2} · 지붕 {baked.roofs.Length} · 방향 {sideCount}/4 · 표면 밖 {bad} · 띄운 대조 통과 {shiftedHit}");
            }
            ok &= Expect(report, models > 0 && anchors > 0, $"구운 불 자리 {anchors}개(모델 {models}개)");
            ok &= Expect(report, surfaceBad == 0, $"② 모든 불 자리가 모델 표면 위 0.12m 안이다(밖 {surfaceBad}개)");
            ok &= Expect(report, shiftedBad < anchors * .1f, $"② 대조 — 법선으로 1.5m 띄운 자리는 같은 판정에서 대부분 ✘(통과 {shiftedBad}/{anchors})");
            ok &= Expect(report, sideBad == 0, $"② 벽 4개 이상인 모델은 3방향 이상에 퍼져 있다(모자란 모델 {sideBad}개)");
            var low = byHeight.Where(h => h.height < 12f).ToList();
            var high = byHeight.Where(h => h.height >= 30f).ToList();
            if (low.Count > 0 && high.Count > 0)
                ok &= Expect(report, high.Average(h => h.walls) > low.Average(h => h.walls), $"② 키가 큰 건물일수록 불 자리가 많다 — 낮은 건물 평균 {low.Average(h => h.walls):F1}개 · 높은 건물 평균 {high.Average(h => h.walls):F1}개");
            else report.AppendLine($"    높이 대조 모델 부족(낮은 {low.Count} · 높은 {high.Count})");
            return ok;
        }
    }
}
