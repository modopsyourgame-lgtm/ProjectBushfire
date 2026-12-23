using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 소화전 급수(2026-12-23 · claude/railway — 호스는 직접). 각 3시드.
    ///   ㉠ 소화전 옆 불 — 저절로 안 붙고, 누르면 붙어 쏘면서 차고 · 기지에 안 간다.
    ///   ㉡ 소화전이 먼 불 — 물이 떨어지면 소화전을 안 찾고 기지에서 채워 그 불로 돌아온다.
    ///   ㉢ 두 대를 직접 이음. ㉤ 두 대를 한 소화전에 우클릭 — 둘 다 차고 ㉥ 가득 차도 직접 연결은 남는다.
    ///   ㉣ 대주는 차가 소화전에 직접 연결 — 「물 대주는 중」 + 「급수」, 비어도 안 떠난다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Hydrant Water")]
        public static void RunHydrantWater() => Run("소화전 급수", CheckHydrantWater);

        /// <summary>기지 흐름만 재는 검사용 — 소화전 연결 거리 0(연결 · 소화전 급수 없음).</summary>
        private static void TurnHydrantsOff(SimConfig config)
        {
            var so = new SerializedObject(config);
            so.FindProperty("hydrantConnectMeters").floatValue = 0f;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>그 차가 지금 선 자리에서 이을 수 있는(30m · 건물 · 자리) 가장 가까운 소화전. 없으면 null.</summary>
        private static WaterPoint NearestHoseHydrant(GameSession s, FireTruck truck) =>
            s.Units.WaterPoints.Where(p => p.IsHydrant && s.Units.CheckHydrantHose(s.Grid, truck, p) == HoseReason.Ok)
                .OrderBy(p => (p.Center - truck.Position).sqrMagnitude).FirstOrDefault();

        private static float HydrantDistance(Building b, CityLayout city) =>
            city.Hydrants.Count == 0 ? float.MaxValue : city.Hydrants.Min(h => BuildingFires.DistanceTo(b, (Vector2)h + Vector2.one * .5f));

        private static bool CheckHydrantWater(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            var quiet = QuietCityConfig(config);
            string Minutes(int ticks) => $"{ticks * dt * config.FireTimeScale / 60f:F1}게임분";
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    // ㉠ · ㉡ 소방차 한 대 · 낮은 건물 불.
                    foreach (bool near in new[] { true, false })
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 1, 0, stationStorage: true);
                        FireTruck t = s.Units.Trucks[0];
                        Vector2Int hq = s.Units.Station.Cell;
                        Building b = s.Buildings.All.Where(x => x.CanIgnite && !x.HighRise && Vector2.Distance(x.Center, hq) is > 25f and < 50f &&
                                (near ? HydrantDistance(x, s.City) <= 1f : HydrantDistance(x, s.City) >= 3f))
                            .OrderBy(x => ((uint)x.Id * 2654435761u ^ (uint)seed) % 9973).FirstOrDefault();
                        string label = near ? "㉠ 소화전 옆 불" : "㉡ 소화전이 먼 불";
                        if (b == null) { report.AppendLine($"    시드 {seed} {label} — 해당 건물 없음"); continue; }
                        s.Buildings.IgniteForTest(b);
                        s.Units.SelectOnly(t);
                        s.Units.CommandAt(s.Grid, b.Footprint.position, useRoads: true);
                        int connectedSpray = 0, sprayTicks = 0, minSeen = int.MaxValue, autoTicks = 0;
                        WaterPoint linked = null;
                        bool drained = false;
                        float waterAtStart = -1f;
                        int i = 0, firstEmptyAt = -1, backAt = -1;
                        for (; i < 12000; i++)
                        {
                            s.Buildings.SetIntensityForTest(b, 30f);
                            if (!drained && t.BuildingSprayTicks > 0) { t.SetStateForTest(near ? 600f : 60f, t.Activity); drained = true; waterAtStart = t.Water; }
                            if (linked == null && t.HydrantPoint != null) autoTicks++;
                            if (near && linked == null && t.BuildingSprayTicks > 3)
                            {
                                linked = NearestHoseHydrant(s, t);
                                if (linked != null) s.Units.ToggleHydrantHose(s.Grid, t, linked, out _);
                            }
                            int before = t.BuildingSprayTicks;
                            s.Advance(dt);
                            if (t.BuildingSprayTicks > before) { sprayTicks++; if (t.HydrantPoint != null) connectedSpray++; }
                            if (drained) minSeen = Mathf.Min(minSeen, Mathf.RoundToInt(t.Water));
                            if (firstEmptyAt < 0 && t.EmptyReturnTrips > 0) firstEmptyAt = i;
                            if (firstEmptyAt >= 0 && backAt < 0 && t.BuildingSprayTicks > before) backAt = i;
                            if (!near && backAt >= 0 && i > backAt + 600) break;
                            if (near && drained && sprayTicks > 1500) break;
                        }
                        if (near)
                        {
                            if (linked == null) { report.AppendLine($"    시드 {seed} {label} #{b.Id} — 쏘는 자리 30m 안에 이을 소화전이 없음"); ok &= Expect(report, autoTicks == 0, $"시드 {seed} {label} 저절로 이은 틱 {autoTicks}"); continue; }
                            ok &= Expect(report, autoTicks == 0 && connectedSpray > 500 && t.EmptyReturnTrips == 0 && t.ManualHydrant == linked,
                                $"시드 {seed} {label} #{b.Id}(소화전 {HydrantDistance(b, s.City) * 20f:F0}m) — 누르기 전 저절로 이은 틱 {autoTicks} · 연결된 채 분사 {connectedSpray}/{sprayTicks}틱 · 가장 적었던 물 {minSeen}L · 끝 물 {t.Water:F0}L · 기지 {t.EmptyReturnTrips}번 · 소화전에서 받음 {t.HydrantLitres:F0}L");
                        }
                        else
                            ok &= Expect(report, autoTicks == 0 && t.EmptyReturnTrips >= 1 && backAt >= 0 && t.HydrantLitres <= 0f,
                                $"시드 {seed} {label} #{b.Id}(본부 {Vector2.Distance(b.Center, hq) * 20f:F0}m) — 저절로 이은 틱 {autoTicks} · 기지 {t.EmptyReturnTrips}번 · " +
                                $"비운 뒤 {(backAt >= 0 ? Minutes(backAt - firstEmptyAt) : "-")} 만에 다시 분사 · 소화전에서 받음 {t.HydrantLitres:F0}L · 상태 {t.StatusText}");
                    }

                    // ㉢ 두 대가 같은 불 — 소화전 하나를 같이 써도 된다.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 2, 0, stationStorage: true);
                        var trucks = s.Units.Trucks.ToList();
                        Vector2Int hq = s.Units.Station.Cell;
                        Building b = s.Buildings.All.Where(x => x.CanIgnite && !x.HighRise && Vector2.Distance(x.Center, hq) is > 25f and < 50f && HydrantDistance(x, s.City) <= 1f)
                            .OrderBy(x => ((uint)x.Id * 2654435761u ^ (uint)seed * 7u) % 9973).FirstOrDefault();
                        s.Buildings.IgniteForTest(b);
                        s.Units.SelectInBox(u => trucks.Contains(u as FireTruck));
                        s.Units.CommandAt(s.Grid, b.Footprint.position, useRoads: true);
                        int shared = 0, both = 0, one = 0;
                        for (int i = 0; i < 6000; i++)
                        {
                            s.Buildings.SetIntensityForTest(b, 30f);
                            if (i % 50 == 0) foreach (FireTruck t in trucks) if (t.Water > 500f) t.SetStateForTest(500f, t.Activity);
                            s.Advance(dt);
                            foreach (FireTruck t in trucks)
                                if (t.ManualHydrant == null && t.BuildingSprayTicks > 3 && NearestHoseHydrant(s, t) is { } near2) s.Units.ToggleHydrantHose(s.Grid, t, near2, out _);
                            var h = trucks.Select(t => t.HydrantPoint).Where(p => p != null).ToList();
                            if (h.Count == 2) { both++; if (h[0] == h[1]) shared++; }
                            else if (h.Count == 1) one++;
                        }
                        ok &= Expect(report, one + both > 0,
                            $"시드 {seed} ㉢ 두 대 — 같은 소화전 {shared}틱 · 서로 다른 소화전 두 대 {both - shared}틱 · 한 대만 {one}틱");
                    }

                    // ㉤ 두 대를 함께 같은 소화전에 보낸다(우클릭) — 서로 다른 소화전에서 둘 다 찬다. ㉥ 가득 차면 소화전을 푼다.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 2, 0, stationStorage: true);
                        var trucks = s.Units.Trucks.ToList();
                        Vector2Int hq = s.Units.Station.Cell;
                        WaterPoint target = s.Units.WaterPoints.Where(p => p.IsHydrant && Vector2.Distance(p.Center, hq) is > 12f and < 40f)
                            .OrderBy(p => ((uint)(p.Cell.x * 997 + p.Cell.y) * 2654435761u ^ (uint)seed) % 9973).FirstOrDefault();
                        if (target == null) { ok &= Expect(report, false, $"시드 {seed} ㉤ 소화전 없음"); continue; }
                        foreach (FireTruck t in trucks) t.SetStateForTest(100f, t.Activity);
                        s.Units.SelectInBox(u => trucks.Contains(u as FireTruck));
                        s.Units.CommandAt(s.Grid, target.Cell, useRoads: true);
                        bool distinct = false;
                        for (int i = 0; i < 9000 && trucks.Any(t => t.Water < t.WaterCapacity - .5f); i++)
                        {
                            s.Advance(dt);
                            var h = trucks.Select(t => t.HydrantPoint).Where(p => p != null).ToList();
                            distinct |= h.Count == 2 && h[0] != h[1];
                        }
                        for (int i = 0; i < 5; i++) s.Advance(dt);
                        ok &= Expect(report, trucks.All(t => t.Water >= t.WaterCapacity - .5f),
                            $"시드 {seed} ㉤ 두 대를 한 소화전에 — 물 {string.Join(" · ", trucks.Select(t => $"{t.Water:F0}L"))} · 서로 다른 소화전에 함께 연결 {distinct} · 상태 {string.Join(" · ", trucks.Select(t => t.StatusText))}");
                        ok &= Expect(report, trucks.All(t => t.ManualHydrant != null), $"시드 {seed} ㉥ 가득 차도 직접 연결은 남는다 — 연결 {trucks.Count(t => t.ManualHydrant != null)}대");
                    }

                    // ㉣ 대주는 차가 소화전에 — 사다리차 1 + 일반 1. 대주는 자리가 소화전 30m 안이 되는 고층 건물을 차례로 찾는다.
                    {
                        using GameSession probe = NewLadderSession(quiet, catalog, seed, 1, 1, stationStorage: true);
                        var towers = probe.Buildings.All.Where(x => x.CanIgnite && x.HighRise && Vector2.Distance(x.Center, probe.Units.Station.Cell) < 55f)
                            .OrderBy(x => HydrantDistance(x, probe.City)).ThenBy(x => ((uint)x.Id * 2654435761u ^ (uint)seed) % 9973).Select(x => x.Id).ToList();
                        bool done = false;
                        int tried = 0;
                        foreach (int id in towers.Skip(seed % 3).Take(12))
                        {
                            using GameSession s = NewLadderSession(quiet, catalog, seed, 1, 1, stationStorage: true);
                            FireTruck a = s.Units.Trucks[0];
                            LadderTruck ladder = s.Units.LadderTrucks[0];
                            Building b = s.Buildings.All[id];
                            tried++;
                            s.Buildings.IgniteForTest(b, Mathf.Min(7, b.Floors(config)));
                            if (!DeployLadderOn(s, ladder, b, dt)) continue;
                            ClickLadder(s, ladder, a);
                            for (int i = 0; i < 9000 && !(ladder.Supplier == a && a.Velocity.sqrMagnitude < 1e-8f); i++) { s.Buildings.SetIntensityForTest(b, 30f); a.RefillForTest(); ladder.RefillForTest(); s.Advance(dt); }
                            if (ladder.Supplier != a) continue;
                            a.SetStateForTest(4000f, a.Activity);
                            if (NearestHoseHydrant(s, a) is not { } feed || !s.Units.ToggleHydrantHose(s.Grid, a, feed, out _)) continue;   // 이 자리에는 30m 안 소화전이 없음
                            int heldFull = 0;   // ㉦ 가득 찬 채 대주는 중에도 호스를 안 놓는다(쓰는 양이 채우는 속도보다 느려 가득 찬다)
                            for (int i = 0; i < 50; i++) { s.Buildings.SetIntensityForTest(b, 30f); a.RefillForTest(); s.Advance(dt); if (a.HydrantPoint != null && a.IsSupplyingWater) heldFull++; }
                            ok &= Expect(report, heldFull == 50, $"시드 {seed} ㉦ 가득 찬 채 대주는 중 — 연결 유지 {heldFull}/50틱");
                            a.SetStateForTest(100f, a.Activity);
                            int both = 0, ticks = 1500;
                            string card = null, warn = null;
                            for (int i = 0; i < ticks; i++)
                            {
                                s.Buildings.SetIntensityForTest(b, 30f);
                                s.Advance(dt);
                                if (a.IsSupplyingWater && a.HydrantPoint != null) { both++; var texts = FireSimRunner.TruckCardTexts(a); card = texts.status; warn = texts.waterWarning; }
                            }
                            ok &= Expect(report, both > ticks * 9 / 10 && a.EmptyReturnTrips == 0 && card == "물 대주는 중" && warn == "급수",
                                $"시드 {seed} ㉣ 고층 #{b.Id}(소화전 {HydrantDistance(b, s.City) * 20f:F0}m · {tried}번째 후보) · 대주며 급수 {both}/{ticks}틱 · 카드 「{card}」 + 「{warn}」 · " +
                                $"기지 {a.EmptyReturnTrips}번 · 끝 물 {a.Water:F0}L · 사다리차 마른 틱 {ladder.DryTicks}");
                            done = true;
                            break;
                        }
                        if (!done) ok &= Expect(report, false, $"시드 {seed} ㉣ 대주는 자리가 소화전 30m 안인 고층을 {tried}채에서 못 찾음");
                    }
                }
            }
            finally { Object.DestroyImmediate(quiet); }
            return ok;
        }
    }
}
