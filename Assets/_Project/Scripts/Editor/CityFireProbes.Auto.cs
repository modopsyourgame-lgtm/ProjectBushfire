using System;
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
    /// 불 몰림 · 자동 행동(2026-12-17 · 브랜치 claude/unit-auto) 검사 공용 + 1단계 진단.
    /// 09 실행기 시나리오(4년 차 여름 · 소방차 6대 · 미리 넣은 불 · 4대가 같은 건물로)를 GameSession 위에 그대로 만들어 돌린다.
    /// </summary>
    public static partial class CityFireProbes
    {
        /// <summary>실행기 09 · 10 시나리오가 미리 넣는 불 수(2026-12-17 · 6곳 → 2곳).</summary>
        internal const int Scenario09PreFires = 2;

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Fire Clumping Diagnosis")]
        public static void RunFireClumpingDiagnosis() => Run("건물 불 몰림 진단", CheckFireClumping);

        /// <summary>실행기 시나리오(미리 넣는 불 preFires곳 · 소방차 6대 중 4대가 첫 불로)를 세션 위에 만든다. 무작위 발화는 켜 둔다.</summary>
        internal static GameSession NewScenarioSession(SimConfig config, ShopCatalog catalog, int seed, int preFires, out List<Building> picked)
        {
            var session = new GameSession(config, catalog, seed, stationStorage: true, cityFires: true);
            session.Grid.Quiet = true;
            BuildingFires fires = session.Buildings;
            fires.ScheduleFirstFire(-1f);
            session.Mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            session.Profile.Earn(900_000f);
            for (int guard = 0; guard < 8 && session.Profile.TruckCountFor(config) < 6; guard++) session.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);
            session.RebuildForNewFire();
            UnitManager units = session.Units;
            Vector2 hq = (Vector2)units.Station.Cell + Vector2.one * .5f;
            picked = new List<Building>();
            foreach (Building b in fires.All.Where(b => b.CanIgnite && b.Height != BuildingHeight.SuperTall &&
                         Vector2.Distance(b.Center, hq) is >= 14f and <= 50f).OrderBy(b => Vector2.Distance(b.Center, hq)))
            {
                if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 16f || fires.BlockOf(p.Id) == fires.BlockOf(b.Id))) continue;
                picked.Add(b);
                if (picked.Count == preFires) break;
            }
            float[] stages = { 40f, 25f, 55f, 18f, 35f, 8f };
            for (int i = 0; i < picked.Count; i++)
            {
                fires.IgniteForTest(picked[i]);
                fires.SetIntensityForTest(picked[i], stages[i]);
            }
            if (picked.Count > 0)
            {
                var four = units.Trucks.Take(4).ToList();
                units.SelectInBox(u => four.Contains(u as FireTruck));
                units.CommandAt(session.Grid, picked[0].Footprint.position, useRoads: true);
            }
            return session;
        }

        private static bool CheckFireClumping(StringBuilder report)
        {
            var (config, catalog) = Assets();
            float minuteGame = 60f * config.PlaybackRate * config.FireTimeScale / 60f;   // 1배속 실제 1분 = 게임분
            int minutes = 10;
            bool ok = true;
            report.AppendLine($"  09 실행기 시나리오(미리 넣은 불 {Scenario09PreFires}곳 · 소방차 6대 · 무작위 발화 켬) 3시드 × 1배속 10분. 분 | 무작위 발화 | 번짐 | 평균 타는 건물 | 최대 | 보류 틱(예정 지남 + 상한)");
            foreach (int seed in new[] { 11, 22, 33 })
            {
                using GameSession session = NewScenarioSession(config, catalog, seed, Scenario09PreFires, out var picked);
                BuildingFires fires = session.Buildings;
                float tickMinutes = config.TickInterval * config.FireTimeScale / 60f;
                int ticksPerMinute = Mathf.RoundToInt(minuteGame / tickMinutes);
                var times = new List<float>();
                int lastRandom = fires.RandomIgnitions, lastSpread = fires.SpreadIgnitions, maxBurning = 0, maxPerMinute = 0;
                report.AppendLine($"  시드 {seed} · 미리 넣은 불 {picked.Count}곳");
                for (int m = 1; m <= minutes; m++)
                {
                    long burnSum = 0; int max = 0, held = 0;
                    for (int t = 0; t < ticksPerMinute; t++)
                    {
                        session.Advance(config.TickInterval, publishReceipt: () => { });
                        burnSum += fires.BurningCount;
                        max = Mathf.Max(max, fires.BurningCount);
                        if (fires.RandomIgnitions > times.Count) times.Add(RealSecondsOf(config, fires.ElapsedGameMinutes));
                        if (fires.NextRandomDueMinutes >= 0f && fires.ElapsedGameMinutes >= fires.NextRandomDueMinutes && fires.RandomBurningCount >= config.BuildingFireMaxBurning) held++;
                    }
                    int now = fires.RandomIgnitions - lastRandom;
                    maxPerMinute = Mathf.Max(maxPerMinute, now);
                    maxBurning = Mathf.Max(maxBurning, max);
                    report.AppendLine($"    {m,2} | {now,3} | {fires.SpreadIgnitions - lastSpread,3} | {burnSum / (float)ticksPerMinute,5:F1} | {max,2} | {held}");
                    lastRandom = fires.RandomIgnitions; lastSpread = fires.SpreadIgnitions;
                }
                float minGap = float.MaxValue;
                for (int i = 1; i < times.Count; i++) minGap = Mathf.Min(minGap, times[i] - times[i - 1]);
                int sliding = 0;
                for (int i = 0; i < times.Count; i++) sliding = Mathf.Max(sliding, times.Skip(i).TakeWhile(x => x < times[i] + 60f - 1e-3f).Count());
                report.AppendLine($"    → 무작위 발화 {times.Count}건 · 최소 간격 {(times.Count > 1 ? minGap.ToString("F1") : "-")}초 · 고정 1분 칸 최대 {maxPerMinute}건 · 어느 60초든 최대 {sliding}건 · 최대 동시 {maxBurning}채(번짐 포함)");
                ok &= Expect(report, maxPerMinute < 4 && sliding < 4, $"시드 {seed}: 어느 1분에도 4건 이상 나지 않는다");
                ok &= Expect(report, times.Count < 2 || minGap >= config.BuildingFireMinGapSeconds - .2f, $"시드 {seed}: 발화 사이 최소 간격 {config.BuildingFireMinGapSeconds:F0}초 이상");
            }
            return ok;
        }

        // ── 2단계: 불이 꺼진 뒤 다음 불로 자동 이동 ─────────────────────────────────

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Auto Next Fire")]
        public static void RunAutoNextFire() => Run("다음 불 자동 이동", CheckAutoNextFire);

        /// <summary>소방차 n대 세션(무작위 발화 끔 · 4년 차 여름).</summary>
        private static GameSession NewTrucksSession(SimConfig config, ShopCatalog catalog, int seed)
        {
            var session = new GameSession(config, catalog, seed, stationStorage: true, cityFires: true);
            session.Grid.Quiet = true;
            session.Buildings.ScheduleFirstFire(-1f);
            session.Buildings.RandomFiresEnabled = false;
            session.Mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            return session;
        }

        private static SimConfig CloneWithTruckCount(SimConfig config, int count)
        {
            SimConfig clone = UnityEngine.Object.Instantiate(config);
            var so = new SerializedObject(clone);
            so.FindProperty("truckCount").intValue = count;
            so.ApplyModifiedPropertiesWithoutUndo();
            return clone;
        }

        /// <summary>A 불을 고르고(낮은 건물 · 세기 12) 소방차들을 보낸다. B 불은 A 근처에 미리 붙여 둔다(near면 반경 안 · 아니면 밖) — A가 꺼질 때 이미 타고 있다.</summary>
        private static bool StartTwoFires(GameSession session, int seed, int sent, bool near, SimConfig config, out Building a, out Building bB)
        {
            BuildingFires fires = session.Buildings;
            UnitManager units = session.Units;
            Vector2 hq = (Vector2)units.Station.Cell + Vector2.one * .5f;
            float radius = config.CityTruckNextFireRadiusCells;
            bB = null;
            a = null;
            var candidates = fires.All.Where(x => x.CanIgnite && x.Height == BuildingHeight.Low && Vector2.Distance(x.Center, hq) is > 14f and < 40f)
                .OrderBy(x => ((uint)x.Id * 2654435761u ^ (uint)seed * 40503u) % 9973);
            foreach (Building cand in candidates)
            {
                float lo = near ? 3f : radius + 3f, hi = near ? radius - 1.5f : radius + 7f;
                bB = fires.All.Where(x => x != cand && x.CanIgnite && x.Height == BuildingHeight.Low &&
                        BuildingFires.DistanceTo(x, cand.Center) >= lo && BuildingFires.DistanceTo(x, cand.Center) <= hi)
                    .OrderBy(x => ((uint)x.Id * 2246822519u ^ (uint)seed * 3266489917u) % 9973).FirstOrDefault();
                if (bB != null) { a = cand; break; }
            }
            if (a == null) return false;
            fires.IgniteForTest(a);
            fires.SetIntensityForTest(a, 12f);
            fires.IgniteForTest(bB);
            fires.SetIntensityForTest(bB, 60f);
            var group = units.Trucks.Take(sent).ToList();
            units.SelectInBox(u => group.Contains(u as FireTruck));
            units.CommandAt(session.Grid, a.Footprint.position, useRoads: true);
            return true;
        }

        private static bool CheckAutoNextFire(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            bool ok = true;
            report.AppendLine($"  반경 {baseConfig.CityTruckNextFireRadiusMeters:F0}m(= {baseConfig.CityTruckNextFireRadiusCells:F1}칸). 장면 = 소방차 n대를 A 불로 보내고, A 근처에 B 불이 이미 타고 있다(반경 안 = A에서 3~6칸 · 반경 밖 = 10.5~14.5칸). 시간은 A가 꺼진 순간부터, 시뮬 초(1배속 실시간의 3배).");
            foreach (int n in new[] { 1, 4 })
            {
                SimConfig config = CloneWithTruckCount(baseConfig, n);
                try
                {
                    int inside = 0, insideOk = 0, outside = 0, outsideOk = 0;
                    var starts = new List<float>(); var sprays = new List<float>(); var returns = new List<float>();
                    foreach (bool near in new[] { true, false })
                        foreach (int seed in new[] { 11, 22, 33 })
                        {
                            using GameSession session = NewTrucksSession(config, catalog, seed);
                            BuildingFires fires = session.Buildings;
                            var trucks = session.Units.Trucks.Take(n).ToList();
                            if (!StartTwoFires(session, seed, n, near, config, out Building a, out Building bB)) { report.AppendLine($"    소방차 {n}대 {(near ? "안" : "밖")} 시드 {seed}: 후보 건물 없음 — 건너뜀"); continue; }
                            int outTick = -1;
                            for (int i = 0; i < 6000 && outTick < 0; i++)
                            {
                                session.Advance(config.TickInterval, publishReceipt: () => { });
                                if (bB.IsBurning) fires.SetIntensityForTest(bB, Mathf.Max(bB.Intensity, 60f));
                                if (!a.IsBurning) outTick = i;
                            }
                            if (outTick < 0) { ok &= Expect(report, false, $"소방차 {n}대 시드 {seed}: A 불이 안 꺼졌다"); continue; }
                            Vector2[] stop = trucks.Select(t => t.Position).ToArray();
                            float distB = trucks.Average(t => BuildingFires.DistanceTo(bB, t.Position)) * 20f;
                            string waterAtOut = string.Join("/", trucks.Select(t => t.Water.ToString("F0")));
                            // 정보: 차마다 A가 꺼진 순간 B까지 거리. 판정 기준점은 소방차 위치가 아니라 꺼진 불(A)이다(2026-12-18 결정 — 예전엔 v4 시드 33 · 4대에서 104 · 127m에 있던 두 대가
                            // 도로를 달리던 중이라 다음 틱 154m가 되어 기지로 갔다).
                            float[] dB = trucks.Select(t => BuildingFires.DistanceTo(bB, t.Position)).ToArray();
                            bool[] inRadius = dB.Select(d => d <= config.CityTruckNextFireRadiusCells).ToArray();
                            int[] startTick = Enumerable.Repeat(-1, n).ToArray(), sprayTick = Enumerable.Repeat(-1, n).ToArray(), returnTick = Enumerable.Repeat(-1, n).ToArray();
                            for (int i = 0; i < 1800; i++)
                            {
                                session.Advance(config.TickInterval, publishReceipt: () => { });
                                if (bB.IsBurning && near) fires.SetIntensityForTest(bB, Mathf.Max(bB.Intensity, 60f));
                                for (int k = 0; k < n; k++)
                                {
                                    FireTruck t = trucks[k];
                                    if (startTick[k] < 0 && t.Activity is TruckActivity.Moving or TruckActivity.Returning && Vector2.Distance(t.Position, stop[k]) > .1f) startTick[k] = i;
                                    if (sprayTick[k] < 0 && t.Activity == TruckActivity.Suppressing) sprayTick[k] = i;
                                    if (returnTick[k] < 0 && t.Activity == TruckActivity.Returning) returnTick[k] = i;
                                }
                            }
                            string Sec(int tick) => tick >= 0 ? (tick * config.TickInterval).ToString("F1") : "-";
                            // 반경 안: B에서 분사한 차(분사 시작이 있다) — 반경 밖: 전원 B로 안 가고 복귀.
                            bool success = near ? sprayTick.All(x => x >= 0) : returnTick.All(x => x >= 0) && sprayTick.All(x => x < 0 || returnTick[Array.IndexOf(sprayTick, x)] >= 0);
                            string states = string.Join(" ", trucks.Select(t => $"[{t.Name} {t.Activity}/{t.ModeName} 물{t.Water:F0}]"));
                            report.AppendLine($"    소방차 {n}대 {(near ? "안" : "밖")} 시드 {seed}: B까지 평균 {distB:F0}m(차마다 {string.Join("/", dB.Select(d => (d * 20f).ToString("F0")))}m · 반경 안 {inRadius.Count(x => x)}/{n}대 · A가 꺼질 때 물 {waterAtOut}L) · 이동 시작 {string.Join("/", startTick.Select(Sec))}초 · 분사 시작 {string.Join("/", sprayTick.Select(Sec))}초 · 복귀 시작 {string.Join("/", returnTick.Select(Sec))}초 · {(success ? "성공" : "실패 " + states)}");
                            if (near) { inside++; if (success) insideOk++; starts.AddRange(startTick.Where(x => x >= 0).Select(x => x * config.TickInterval)); sprays.AddRange(sprayTick.Where(x => x >= 0).Select(x => x * config.TickInterval)); }
                            else { outside++; if (success) outsideOk++; returns.AddRange(returnTick.Where(x => x >= 0).Select(x => x * config.TickInterval)); }
                        }
                    report.AppendLine($"  소방차 {n}대 결과: 반경 안 성공 {insideOk}/{inside}(꺼진 뒤 이동 시작 평균 {(starts.Count > 0 ? starts.Average() : float.NaN):F1}초 · 분사 시작 평균 {(sprays.Count > 0 ? sprays.Average() : float.NaN):F1}초 · 최대 {(sprays.Count > 0 ? sprays.Max() : float.NaN):F1}초) · 반경 밖 복귀 {outsideOk}/{outside}(복귀 시작 평균 {(returns.Count > 0 ? returns.Average() : float.NaN):F1}초)");
                    ok &= Expect(report, inside > 0 && insideOk == inside, $"소방차 {n}대: 반경 안에 다음 불이 있으면 성공률 100% ({insideOk}/{inside})");
                    ok &= Expect(report, outside > 0 && outsideOk == outside, $"소방차 {n}대: 반경 안에 불이 없으면 기지로 복귀 ({outsideOk}/{outside})");
                }
                finally { UnityEngine.Object.DestroyImmediate(config); }
            }
            return ok;
        }

        // ── 3단계: 자동 복귀 + 기지 충전 ─────────────────────────────────────────────

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Auto Return And Recharge")]
        public static void RunAutoReturnRecharge() => Run("자동 복귀 · 기지 충전", CheckAutoReturnRecharge);

        private static bool CheckAutoReturnRecharge(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            SimConfig config = CloneWithTruckCount(baseConfig, 1);
            TurnHydrantsOff(config);   // 기지 복귀 · 충전을 재는 검사
            bool ok = true;
            try
            {
                report.AppendLine($"  소방차 1대 · 충전 속도 {config.WaterPointRefillPerSecond:F0}L/초(기존 급수 속도) · 탱크 {config.TruckWaterCapacity:F0}L. 시간은 시뮬 초.");
                foreach (bool dry in new[] { false, true })
                {
                    int arrived = 0, full = 0, total = 0, sawCharging = 0;
                    var returnSec = new List<float>(); var chargeSec = new List<float>();
                    foreach (int seed in new[] { 11, 22, 33 })
                    {
                        using GameSession session = NewTrucksSession(config, catalog, seed);
                        BuildingFires fires = session.Buildings;
                        FireTruck truck = session.Units.Trucks[0];
                        Vector2 hq = (Vector2)session.Units.Station.Cell + Vector2.one * .5f;
                        Building a = fires.All.Where(x => x.CanIgnite && x.Height == BuildingHeight.Low && Vector2.Distance(x.Center, hq) is > 14f and < 40f)
                            .OrderBy(x => ((uint)x.Id * 2654435761u ^ (uint)seed * 40503u) % 9973).First();
                        fires.IgniteForTest(a);
                        fires.SetIntensityForTest(a, dry ? 100f : 12f);
                        session.Units.SelectOnly(truck);
                        session.Units.CommandAt(session.Grid, a.Footprint.position, useRoads: true);
                        total++;
                        bool drained = false;
                        int returnTick = -1, arrivedTick = -1, fullTick = -1;
                        float waterAtArrival = -1f;
                        bool charging = false;
                        for (int i = 0; i < 9000; i++)
                        {
                            session.Advance(config.TickInterval, publishReceipt: () => { });
                            if (dry && !drained && truck.Activity == TruckActivity.Suppressing) { truck.DrainForTest(); drained = true; }
                            if (dry && a.IsBurning && returnTick < 0) fires.SetIntensityForTest(a, Mathf.Max(a.Intensity, 100f));
                            if (returnTick < 0 && truck.Activity == TruckActivity.Returning) returnTick = i;
                            if (returnTick >= 0 && arrivedTick < 0 && truck.IsStored) { arrivedTick = i; waterAtArrival = truck.Water; }
                            if (arrivedTick >= 0 && truck.Activity == TruckActivity.Refilling) charging = true;
                            if (arrivedTick >= 0 && fullTick < 0 && truck.Water >= truck.WaterCapacity - .5f) { fullTick = i; break; }
                        }
                        if (arrivedTick >= 0) arrived++;
                        if (fullTick >= 0) { full++; chargeSec.Add((fullTick - arrivedTick) * config.TickInterval); }
                        if (charging) sawCharging++;
                        if (returnTick >= 0) returnSec.Add(returnTick * config.TickInterval);
                        report.AppendLine($"    {(dry ? "물 0" : "불 끔")} 시드 {seed}: 복귀 시작 {(returnTick >= 0 ? (returnTick * config.TickInterval).ToString("F1") : "-")}초 · 기지 도착 {(arrivedTick >= 0 ? (arrivedTick * config.TickInterval).ToString("F1") : "-")}초(물 {waterAtArrival:F0}L) · 충전 완료 {(fullTick >= 0 ? (fullTick * config.TickInterval).ToString("F1") : "-")}초 · 충전 중 표시 {(charging ? "O" : "X")} · 최종 물 {truck.Water:F0}/{truck.WaterCapacity:F0}L");
                    }
                    report.AppendLine($"  {(dry ? "물 0 → 복귀 → 충전" : "불 끔 → 복귀 → 충전")}: 기지 도착 {arrived}/{total} · 가득 {full}/{total}(충전에 평균 {(chargeSec.Count > 0 ? chargeSec.Average() : float.NaN):F1}초) · 충전 중 상태 {sawCharging}/{total}");
                    ok &= Expect(report, arrived == total && full == total && sawCharging == total, $"{(dry ? "물 0" : "불 끔")}: 기지 도착 {arrived}/{total} · 충전 후 가득 {full}/{total}");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(config); }

            // 복귀 중 · 충전 중에 사람이 명령하면 즉시 따른다(충전 중이면 그때까지 찬 물로 출발).
            SimConfig cfg2 = CloneWithTruckCount(baseConfig, 1);
            try
            {
                foreach (bool whileCharging in new[] { false, true })
                {
                    using GameSession session = NewTrucksSession(cfg2, catalog, 11);
                    BuildingFires fires = session.Buildings;
                    FireTruck truck = session.Units.Trucks[0];
                    Vector2 hq = (Vector2)session.Units.Station.Cell + Vector2.one * .5f;
                    Building a = fires.All.Where(x => x.CanIgnite && x.Height == BuildingHeight.Low && Vector2.Distance(x.Center, hq) is > 14f and < 40f).OrderBy(x => x.Id).First();
                    fires.IgniteForTest(a);
                    fires.SetIntensityForTest(a, 100f);
                    session.Units.SelectOnly(truck);
                    session.Units.CommandAt(session.Grid, a.Footprint.position, useRoads: true);
                    bool drained = false;
                    for (int i = 0; i < 4000; i++)
                    {
                        session.Advance(cfg2.TickInterval, publishReceipt: () => { });
                        if (!drained && truck.Activity == TruckActivity.Suppressing) { truck.DrainForTest(); drained = true; }
                        if (a.IsBurning) fires.SetIntensityForTest(a, 100f);
                        if (!whileCharging && truck.Activity == TruckActivity.Returning) break;
                        if (whileCharging && truck.IsStored && truck.Activity == TruckActivity.Refilling && truck.Water > 800f) break;
                    }
                    float waterBefore = truck.Water;
                    Vector2Int roadCell = FindRoadCell(session.Grid, session.Units.Station.Cell, 12f);
                    session.Units.SelectOnly(truck);
                    session.Units.CommandAt(session.Grid, roadCell, useRoads: true);
                    session.Advance(cfg2.TickInterval, publishReceipt: () => { });
                    bool obeyed = truck.Activity == TruckActivity.Moving && !truck.IsStored;
                    for (int i = 0; i < 60; i++) session.Advance(cfg2.TickInterval, publishReceipt: () => { });
                    float waterAfter = truck.Water;
                    bool keptWater = !whileCharging || (waterAfter <= waterBefore + config2Rate(cfg2) * cfg2.TickInterval * 3f);
                    report.AppendLine($"    {(whileCharging ? "충전 중" : "복귀 중")} 사람 명령: 즉시 이동 {(obeyed ? "O" : "X")} · 물 {waterBefore:F0} → {waterAfter:F0}L(충전 {(whileCharging ? "끊김" : "해당 없음")})");
                    ok &= Expect(report, obeyed && keptWater, $"{(whileCharging ? "충전" : "복귀")} 중 사람 명령을 즉시 따른다" + (whileCharging ? " (그때까지 찬 물로 출발)" : ""));
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(cfg2); }
            return ok;
        }

        private static float config2Rate(SimConfig c) => c.WaterPointRefillPerSecond;
    }
}