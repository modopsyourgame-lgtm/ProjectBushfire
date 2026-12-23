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
    /// 사다리차 물 대주기 3대(2026-12-23 · claude/railway — 연결은 직접).
    ///   ① 일반 5대가 고층 불에 직접 쏘는 중에 사다리차가 와도 저절로 안 대주고, 3대로 사다리차를 누르면 그 3대가 대주고 2대는 계속 분사.
    ///   ② 세 호스(대주는 차 → 사다리차 직선)가 건물 · 다른 차 몸을 안 뚫고, 차끼리 안 겹친다. 세 대가 비슷하게 나눠 낸다.
    ///   ③ 대주는 차 하나를 비우면 쏘던 차가 저절로 안 채우고, 빈 차는 물 채우고 돌아와 다시 대준다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Ladder Three Suppliers")]
        public static void RunThreeSuppliers() => Run("대주기 3대", CheckThreeSuppliers);

        private static bool CheckThreeSuppliers(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            var quiet = QuietCityConfig(config);
            TurnHydrantsOff(quiet);   // 낸 물을 재려면 대주는 차가 소화전에서 다시 안 차야 한다
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    using GameSession s = NewLadderSession(quiet, catalog, seed, 5, 1, stationStorage: true);
                    FireGrid grid = s.Grid;
                    BuildingFires fires = s.Buildings;
                    UnitManager units = s.Units;
                    LadderTruck ladder = units.LadderTrucks[0];
                    var pumpers = units.Trucks.ToList();
                    Building tower = NearBuildings(fires, units.Station.Cell, seed, 1, x => x.HighRise).FirstOrDefault();
                    if (tower == null) { ok &= Expect(report, false, $"시드 {seed} 본부 둘레에 고층이 없다"); continue; }
                    fires.IgniteForTest(tower, Mathf.Min(7, tower.Floors(config)));
                    units.SelectInBox(u => u is FireTruck t && t is not LadderTruck);
                    units.CommandAt(grid, RoadNear(s, tower), useRoads: true);   // 땅을 찍어 보낸다 — 건물을 찍으면 직접 분사만(2026-12-23)
                    float[] levels = { 700f, 1500f, 2000f, 1000f, 1800f };
                    void Hold()
                    {
                        fires.SetIntensityForTest(tower, 40f);
                    }
                    for (int i = 0; i < 6000 && pumpers.Count(p => p.Activity == TruckActivity.Suppressing) < 5; i++)
                    {
                        Hold();
                        foreach (FireTruck p in pumpers) p.RefillForTest();
                        s.Advance(dt);
                    }
                    int spraying = pumpers.Count(p => p.Activity == TruckActivity.Suppressing);
                    units.SelectOnly(ladder);
                    units.CommandAt(grid, tower.Footprint.position, useRoads: true);
                    int autoMax = 0;
                    for (int i = 0; i < 9000 && !(ladder.Ladder == LadderState.Deployed && ladder.BuildingSprayTicks > 50); i++)
                    {
                        Hold();
                        foreach (FireTruck p in pumpers) p.RefillForTest();
                        ladder.RefillForTest();
                        s.Advance(dt);
                        autoMax = Mathf.Max(autoMax, ladder.AssignedSuppliers);
                    }
                    ClickLadder(s, ladder, Enumerable.Range(0, 5).OrderByDescending(k => levels[k]).Take(3).Select(k => pumpers[k]).ToArray());   // 물 많은 3대
                    var chosen = pumpers.Where(p => p.AssignedLadder == ladder).ToList();
                    bool byClick = spraying == 5 && autoMax == 0 && chosen.Count == 3;
                    for (int i = 0; i < 9000 && ladder.Suppliers.Count < 3; i++) { Hold(); foreach (FireTruck p in pumpers) p.RefillForTest(); ladder.RefillForTest(); s.Advance(dt); }
                    for (int i = 0; i < 100; i++) { Hold(); foreach (FireTruck p in pumpers) p.RefillForTest(); s.Advance(dt); }
                    var suppliers = ladder.Suppliers.ToList();
                    var direct = pumpers.Where(p => p.AssignedLadder == null).ToList();
                    int directSpraying = direct.Count(p => p.Activity == TruckActivity.Suppressing);
                    // 호스 — 직선이 건물 · 다른 차 몸을 안 뚫나(차 몸 = 방향 있는 상자 · 끝의 두 차 제외).
                    var pierced = new List<string>();
                    var all = units.AllGroundTrucks.Where(t => !t.Lost && !t.IsStored).ToList();
                    foreach (FireTruck q in suppliers)
                    {
                        if (!grid.SightClear(q.Position, ladder.Position, null)) pierced.Add($"{q.Name}→건물");
                        foreach (FireTruck o in all)
                        {
                            if (o == q || o == ladder) continue;
                            for (int k = 1; k < 200; k++)
                            {
                                Vector2 p = Vector2.Lerp(q.Position, ladder.Position, k / 200f), d = p - o.Position;
                                if (Mathf.Abs(Vector2.Dot(d, o.Heading)) < o.BodyLengthCells(config) * .5f &&
                                    Mathf.Abs(Vector2.Dot(d, new Vector2(-o.Heading.y, o.Heading.x))) < TruckWidthCells * .5f)
                                { pierced.Add($"{q.Name}→{o.Name}"); break; }
                            }
                        }
                    }
                    int overlaps = 0;
                    for (int a = 0; a < all.Count; a++)
                        for (int b = a + 1; b < all.Count; b++)
                            if (BodiesOverlap(all[a], all[b], config)) overlaps++;
                    float far = suppliers.Count > 0 ? suppliers.Max(q => Vector2.Distance(q.Position, ladder.Position)) : 0f;
                    // 세 대가 나눠 내는 물 — 가득 채운 뒤 200틱 동안 준 양.
                    foreach (FireTruck p in pumpers) p.RefillForTest();
                    var before = suppliers.Select(q => q.Water).ToList();
                    int power5 = 0, ticks = 40;   // 사다리차 1,000L/초 — 4,000L(세 대 + 자기 탱크 안)
                    for (int i = 0; i < ticks; i++) { Hold(); s.Advance(dt); if (Mathf.Approximately(tower.FirePower, config.HighRiseLadderPower + 2f)) power5++; }
                    var gave = suppliers.Select((q, i) => before[i] - q.Water).ToList();
                    bool shared = gave.Count == 3 && gave.Min() > 0f && gave.Max() - gave.Min() < 2f;
                    ok &= Expect(report, byClick,
                        $"시드 {seed} ① 직접 쏘던 {spraying}대 · 사다리차가 와도 저절로 대주는 차 {autoMax} → 누른 뒤 대주기 {chosen.Count} · {string.Join(" · ", chosen.Select(c => c.Name))}");
                    ok &= Expect(report, suppliers.Count == 3 && directSpraying == 2 && power5 == ticks && far <= config.LadderSupplyRangeCells + 1e-3f,
                        $"시드 {seed} ② 이어진 차 {suppliers.Count} · 직접 분사 {directSpraying} · 소방력 {config.HighRiseLadderPower + 2f:0}(=사다리차 {config.HighRiseLadderPower:0} + 직접 2) {power5}/{ticks}틱 · 가장 먼 대주는 차 {far * 20f:F1}m");
                    ok &= Expect(report, pierced.Count == 0 && overlaps == 0,
                        $"시드 {seed} ② 호스가 뚫는 것 {pierced.Count}{(pierced.Count > 0 ? "(" + string.Join(" ", pierced.Take(5)) + ")" : "")} · 겹친 차 쌍 {overlaps}");
                    ok &= Expect(report, shared, $"시드 {seed} ② {ticks}틱에 세 대가 낸 물 {string.Join(" · ", gave.Select(g => $"{g:F1}L"))}(똑같이)");

                    // ③ 하나를 비운다.
                    FireTruck drained = suppliers.FirstOrDefault();
                    if (drained == null) continue;
                    drained.SetStateForTest(1f, drained.Activity);
                    bool left = false, back = false;
                    int maxWhileAway = 0;
                    for (int i = 0; i < 20000 && !back; i++)
                    {
                        Hold();
                        foreach (FireTruck p in pumpers) if (p != drained) p.RefillForTest();
                        ladder.RefillForTest();
                        s.Advance(dt);
                        if (!ladder.Suppliers.Contains(drained)) { left = true; maxWhileAway = Mathf.Max(maxWhileAway, ladder.Suppliers.Count); }
                        else if (left) back = true;
                    }
                    ok &= Expect(report, left && back && maxWhileAway == 2 && drained.AssignedLadder == ladder,
                        $"시드 {seed} ③ {drained.Name} 비움 → 그동안 대주는 차 {maxWhileAway}(빈자리를 저절로 안 채움) · 채우고 돌아와 다시 대줌 {back} · {drained.StatusText} {drained.IdleReason}");
                }
            }
            finally { Object.DestroyImmediate(quiet); }
            return ok;
        }
    }
}
