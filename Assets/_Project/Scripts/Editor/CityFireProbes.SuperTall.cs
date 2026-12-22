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
    /// 초고층 화재(2026-12-20 · 브랜치 claude/ladder-truck · 3단계 · 5단계 자동 검사).
    ///   ⑦ 빈도 — 사다리차가 없으면 1배속 10분 동안 초고층 불 0건, 1대면 몇 건인지(3시드 · 불은 나자마자 꺼서 동시 상한에 안 막히게).
    ///   ⑧ 진압 — 초고층 불 10건(5~10층)에 일반 소방차 4대만 보내면 소방력 4로 세기가 내려간다,
    ///      일반 4 + 사다리차 1이면 끈 비율 · 끄는 데 걸린 시간 · 사다리차가 멈춘 뒤 첫 분사까지.
    ///   ⑨ 보상 — 초고층 끈 건물은 정산 점수 × 2.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Super Tall Fires")]
        public static void RunSuperTallFires() => Run("초고층 화재", CheckSuperTallFires);

        private static bool CheckSuperTallFires(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            float realToSim = config.PlaybackRate;
            int[] seeds = { 101, 202, 303 };

            // ── ⑦ 빈도 ───────────────────────────────────────────────
            int tenMinutesTicks = Mathf.RoundToInt(600f * realToSim / dt);
            int withoutTotal = 0, withTotal = 0, randomWith = 0;
            foreach (int seed in seeds)
            {
                foreach (int ladders in new[] { 0, 1 })
                {
                    using var session = new GameSession(config, catalog, seed, cityFires: true);
                    session.Grid.Quiet = true;
                    session.Profile.Earn(10_000_000f);
                    if (ladders > 0) session.Profile.TryBuy(UpgradeKind.LadderTruck, out _);
                    session.RebuildForNewFire();
                    session.Mission.Season.ImportState(Season.Fire, 1, 0f);
                    BuildingFires fires = session.Buildings;
                    int superTalls = fires.All.Count(b => b.Height == BuildingHeight.SuperTall && !b.NoFire);
                    int superTallBurned = 0;
                    var seen = new HashSet<int>();
                    for (int i = 0; i < tenMinutesTicks; i++)
                    {
                        session.Advance(dt, publishReceipt: () => { });
                        foreach (Building b in fires.All)
                        {
                            if (!b.IsBurning) continue;
                            if (b.Height == BuildingHeight.SuperTall && seen.Add(b.Incident)) superTallBurned++;
                            fires.SetIntensityForTest(b, 0f);
                        }
                    }
                    report.AppendLine($"    시드 {seed} · 사다리차 {ladders}대 — 1배속 10분: 무작위 발화 {fires.RandomIgnitions}건 · 초고층 {fires.SuperTallIgnitions}건(본 것 {superTallBurned}) · 지도 초고층 {superTalls}채");
                    if (ladders == 0) withoutTotal += fires.SuperTallIgnitions + superTallBurned;
                    else { withTotal += fires.SuperTallIgnitions; randomWith += fires.RandomIgnitions; }
                }
            }
            ok &= Expect(report, withoutTotal == 0, $"⑦ 사다리차 없음 — 초고층 불 {withoutTotal}건(3시드 · 1배속 10분씩)");
            ok &= Expect(report, withTotal > 0, $"⑦ 사다리차 1대 — 초고층 불 {withTotal}건 / 무작위 발화 {randomWith}건 ({(randomWith > 0 ? 100f * withTotal / randomWith : 0f):F1}% · 설정 {config.SuperTallFireChance * 100f:F0}%)");

            // ── ⑧ 진압 ───────────────────────────────────────────────
            var quietConfig = Object.Instantiate(config);
            try
            {
                var quiet = new SerializedObject(quietConfig);
                quiet.FindProperty("buildingFireSummerIntervalSeconds").floatValue = 1e7f;
                quiet.FindProperty("buildingFireWinterIntervalSeconds").floatValue = 1e7f;
                quiet.ApplyModifiedPropertiesWithoutUndo();
                int cases = 0, pumperSprays = 0, pumperReduced = 0;
                var wins = new Dictionary<int, int> { [1] = 0, [2] = 0, [3] = 0 };
                var reducedBy = new Dictionary<int, int> { [1] = 0, [2] = 0, [3] = 0 };
                var killMinutes = new Dictionary<int, List<float>> { [1] = new(), [2] = new(), [3] = new() };
                var firstSpray = new List<float>();
                Building tower;
                using (var probe = NewLadderSession(quietConfig, catalog, 101, 1, 0))
                {
                    Vector2Int hq = probe.Units.Station.Cell;
                    tower = probe.Buildings.All.Where(b => b.Height == BuildingHeight.SuperTall && !b.NoFire).OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault();
                    report.AppendLine($"    지도 초고층 {probe.Buildings.All.Count(b => b.Height == BuildingHeight.SuperTall && !b.NoFire)}채 — 그중 본부에서 가장 가까운 #{tower?.Id} " +
                                      $"({(tower != null ? Vector2.Distance(tower.Center, hq) * 20f : 0f):F0}m)에 시드 · 층을 바꿔 10건");
                }
                for (int k = 0; tower != null && k < 10; k++)
                {
                    int seed = 101 * (k + 1);
                    int floor = config.SuperTallFireMinFloor + k % (config.SuperTallFireMaxFloor - config.SuperTallFireMinFloor + 1);
                    cases++;

                    // A) 일반 소방차 4대만.
                    using (GameSession a = NewLadderSession(quietConfig, catalog, seed, 4, 0))
                    {
                        Building b = a.Buildings.All[tower.Id];
                        a.Buildings.IgniteForTest(b, floor);
                        a.Buildings.SetIntensityForTest(b, 30f);
                        var trucks = a.Units.AllGroundTrucks.ToList();
                        a.Units.SelectInBox(u => trucks.Contains(u as FireTruck));
                        a.Units.CommandAt(a.Grid, b.Footprint.position, useRoads: true);
                        int sprays = 0;
                        bool reduced = false;
                        float last = b.Intensity;
                        for (int i = 0; i < 1500 && b.IsBurning; i++)
                        {
                            a.Advance(dt);
                            foreach (FireTruck t in trucks)
                                if (t.LastSprayBuildingId == b.Id && t.Activity == TruckActivity.Suppressing) sprays++;
                            if (b.IsBurning && b.Intensity < last - 1e-4f) reduced = true;
                            last = b.Intensity;
                        }
                        pumperSprays += sprays;
                        if (reduced) pumperReduced++;
                        report.AppendLine($"    {k + 1}) 시드 {seed} · {floor}층({config.FireHeightOfFloor(floor):F1}m) · 일반 4대만 — 그 건물 분사 {sprays}틱 · 세기 내려감 {reduced} · 60게임분 뒤 세기 {b.Intensity:F0}");
                    }

                    // B) 일반 4 + 사다리차 1 · 2 · 3대(상점 최대).
                    foreach (int ladders in new[] { 1, 2, 3 })
                    {
                        using GameSession s = NewLadderSession(quietConfig, catalog, seed, 4, ladders);
                        Building b = s.Buildings.All[tower.Id];
                        s.Buildings.IgniteForTest(b, floor);
                        s.Buildings.SetIntensityForTest(b, 30f);
                        var trucks = s.Units.AllGroundTrucks.ToList();
                        var ladderList = s.Units.LadderTrucks.ToList();
                        s.Units.SelectInBox(u => trucks.Contains(u as FireTruck));
                        s.Units.CommandAt(s.Grid, b.Footprint.position, useRoads: true);
                        float t = 0f, deployAt = -1f, sprayAt = -1f, outAt = -1f, lowest = b.Intensity, last = b.Intensity;
                        int ladderSprays = 0, refills = 0;
                        bool wasRefilling = false, reduced = false;
                        for (int i = 0; i < 6000 && b.IsBurning; i++)
                        {
                            int before = ladderList.Sum(l => l.BuildingSprayTicks);
                            s.Advance(dt);
                            t += dt;
                            int after = ladderList.Sum(l => l.BuildingSprayTicks);
                            ladderSprays += after - before;
                            if (deployAt < 0f && ladderList[0].Activity == TruckActivity.Deploying) deployAt = t;
                            if (sprayAt < 0f && ladderList[0].BuildingSprayTicks > 0) sprayAt = t;
                            bool refilling = ladderList.Any(l => l.Activity == TruckActivity.Refilling);
                            if (refilling && !wasRefilling) refills++;
                            wasRefilling = refilling;
                            if (b.IsBurning && b.Intensity < last - 1e-4f) reduced = true;
                            last = b.Intensity;
                            if (b.IsBurning) lowest = Mathf.Min(lowest, b.Intensity);
                        }
                        if (reduced) reducedBy[ladders]++;
                        if (!b.IsBurning && b.State != BuildingState.Collapsed) { outAt = t; wins[ladders]++; killMinutes[ladders].Add(outAt / realToSim / 60f); }
                        if (ladders == 1 && sprayAt >= 0f && deployAt >= 0f) firstSpray.Add((sprayAt - deployAt) / realToSim);
                        report.AppendLine($"       일반 4 + 사다리차 {ladders} — {(outAt >= 0f ? $"꺼짐 {outAt / realToSim / 60f:F1}분" : b.State == BuildingState.Collapsed ? $"무너짐 {t / realToSim / 60f:F1}분" : "못 끔")} · " +
                                          $"사다리차 분사 {ladderSprays * dt:F0}시뮬초 · 물 채우러 {refills}번 · 가장 낮은 세기 {lowest:F0}" +
                                          (ladders == 1 ? $" · 출동~펴기 시작 {(deployAt >= 0f ? (deployAt / realToSim).ToString("F0") + "초" : "-")} · 멈춤→첫 분사 {(sprayAt >= 0f && deployAt >= 0f ? ((sprayAt - deployAt) / realToSim).ToString("F1") + "초" : "-")}" : ""));
                    }
                }
                string Median(List<float> v) => v.Count == 0 ? "-" : v.OrderBy(x => x).ElementAt(v.Count / 2).ToString("F1");
                ok &= Expect(report, cases >= 10, $"⑧ 초고층 불 {cases}건(5~10층)");
                ok &= Expect(report, pumperSprays > 0 && pumperReduced == cases, $"⑧ 일반 소방차 4대만(2026-12-23 — 고층에도 쏜다 · 소방력 1씩) — 뿌린 틱 {pumperSprays} · 세기를 내린 건 {pumperReduced}/{cases}");
                ok &= Expect(report, reducedBy[1] == cases && firstSpray.All(x => Mathf.Abs(x - config.LadderDeploySimSeconds / realToSim) < .5f),
                    $"⑧ 사다리차 1대 — 세기를 내린 건 {reducedBy[1]}/{cases} · 끈 비율 {wins[1]}/{cases} · 끄는 시간 중앙 {Median(killMinutes[1])}분 · 멈춤→첫 분사 중앙 {Median(firstSpray)}초");
                foreach (int n in new[] { 2, 3 })
                    report.AppendLine($"  ⑧ 사다리차 {n}대(참고 · 판정 안 함 — 균형은 임시값) — 끈 비율 {wins[n]}/{cases} · 끄는 시간(1배속) 중앙 {Median(killMinutes[n])}분");
            }
            finally { Object.DestroyImmediate(quietConfig); }

            // ── ⑨ 보상 ───────────────────────────────────────────────
            {
                using GameSession s = NewLadderSession(config, catalog, 404, 1, 1);
                Building tower = s.Buildings.All.FirstOrDefault(b => b.Height == BuildingHeight.SuperTall && !b.NoFire);
                Building low = NearBuildings(s.Buildings, s.Units.Station.Cell, 404, 1)[0];
                float towerPoints = -1f, lowPoints = -1f;
                if (tower != null)
                {
                    s.Buildings.IgniteForTest(tower, 6);
                    s.Buildings.SetIntensityForTest(tower, 0f);
                    s.Advance(dt);
                    towerPoints = s.LastBuildingSettlement?.Earned ?? -1f;
                }
                s.Buildings.IgniteForTest(low);
                s.Buildings.SetIntensityForTest(low, 0f);
                s.Advance(dt);
                lowPoints = s.LastBuildingSettlement?.Earned ?? -1f;
                ok &= Expect(report, tower != null && Mathf.Approximately(towerPoints, lowPoints * config.SuperTallExtinguishMultiplier),
                    $"⑨ 보상 — 초고층 끈 건물 {towerPoints:F0}점 · 일반 건물 {lowPoints:F0}점 (× {config.SuperTallExtinguishMultiplier:F0})");
            }
            return ok;
        }
    }
}
