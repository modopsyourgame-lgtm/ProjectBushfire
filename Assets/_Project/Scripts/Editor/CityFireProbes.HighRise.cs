using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 고층 건물 판정(2026-12-23 · 브랜치 claude/hydrant · 1단계).
    ///   ① 시뮬의 높이 어림(<see cref="BuildingTypes.EstimatedHeightMeters"/>)과 화면에 그려지는 높이가 모든 건물에서 24m 기준을 같은 쪽으로 가르는가.
    ///   ② 고층(24m 이상 · 주차 타워 제외)이 종류별로 몇 채인가.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe High Rise Buildings")]
        public static void RunHighRiseBuildings() => Run("고층 건물 판정", CheckHighRiseBuildings);

        private static bool CheckHighRiseBuildings(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float min = config.HighRiseMinMeters;
            foreach (int seed in new[] { 101, 202, 303 })
            {
                using var session = new GameSession(config, catalog, seed, cityFires: true);
                CityLayout city = session.City;
                BuildingFires fires = session.Buildings;
                var byType = new SortedDictionary<string, (int total, int high, float low, float top)>();
                var wrong = new List<string>();
                int high = 0, towers = 0;
                foreach (Building b in fires.All)
                {
                    BuildingPlan plan = city.Buildings[b.Id];
                    if (plan.Type == BuildingType.ParkingTower) { towers++; if (b.HighRise) wrong.Add($"주차 타워 #{b.Id}가 고층"); continue; }
                    float drawn = DrawnHeight(b, plan, city, config);
                    bool drawnHigh = drawn >= min - .01f;
                    if (drawnHigh != b.HighRise && wrong.Count < 20)
                        wrong.Add($"#{b.Id} {plan.Type} 어림 {b.HeightMeters:F1}m · 그림 {drawn:F1}m · OSM {plan.HeightMeters:F1}m");
                    string key = plan.Type.ToString();
                    if (!byType.TryGetValue(key, out var v)) v = (0, 0, float.MaxValue, 0f);
                    v.total++;
                    if (b.HighRise) { v.high++; high++; v.low = Mathf.Min(v.low, drawn); v.top = Mathf.Max(v.top, drawn); }
                    byType[key] = v;
                }
                report.AppendLine($"    시드 {seed} · 생성기 v{city.GeneratorVersion} · 건물 {fires.All.Count}채(주차 타워 {towers}) · 고층 {high}채");
                foreach (var pair in byType.Where(p => p.Value.high > 0))
                    report.AppendLine($"      {pair.Key,-16} 고층 {pair.Value.high,4}/{pair.Value.total,-4} · 그려지는 높이 {pair.Value.low:F1}~{pair.Value.top:F1}m");
                ok &= Expect(report, wrong.Count == 0 && high > 1,
                    $"시드 {seed} — 시뮬 판정과 그려지는 높이(24m 기준) 어긋남 {wrong.Count}건" + (wrong.Count > 0 ? " · " + string.Join(" / ", wrong.Take(6)) : ""));
            }
            return ok;
        }

        /// <summary>화면에 그려지는 지붕 높이(m) — 그리기 코드의 배치 결정을 그대로 부른다. 공장 모델은 굴뚝(30m)이 아니라 지붕(12m)을 센다.</summary>
        private static float DrawnHeight(Building b, BuildingPlan plan, CityLayout city, SimConfig config)
        {
            if (BuildingBoxes.IsBig(b, city))
            {
                BuildingBoxes.BigLook look = BuildingBoxes.BigDecision(b, city, config, (x, y) => 0f, out MeshyModel big, out Matrix4x4 m, out _, out _);
                if (look == BuildingBoxes.BigLook.SingleModel && big != null) return RoofMeters(big, big.sizeMeters.y * m.GetColumn(1).magnitude);
                return ExtrudedBuildings.HeightMetersOf(plan, b, config);
            }
            if (BuildingBoxes.TryStaticModelPlacement(b, city, config, (x, y) => 0f, out MeshyModel model, out _, out float height)) return RoofMeters(model, height);
            return config.BuildingBoxHeightMeters(b.Height);
        }

        private static float RoofMeters(MeshyModel model, float drawn) =>
            model != null && model.id == "factory" ? drawn * BuildingTypes.ModelHeightMeters("factory") / model.sizeMeters.y : drawn;
    }
}
