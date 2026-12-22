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
    /// 사다리차 규칙(2026-12-20 · 브랜치 claude/ladder-truck · 2단계). 판을 돌리지 않고 몇 분짜리 장면만 3시드로 본다.
    ///   ① 상점 — 가격이 일반 소방차의 2배 · 사면 다음 판부터 1대 · 물 2,000L.
    ///   ② 펴기 — 건물 불에 보내면 멈춘 뒤 펴는 시간(애셋 10초 × 재생 배율) 뒤에 첫 분사, 그동안 안 움직인다.
    ///   ③ 펴는 중 이동 명령 — 그 자리에서 접기가 끝난 뒤(편 만큼 × 6초) 출발한다.
    ///   ④ 높은 불 — 불 난 층 높이가 12m를 넘으면 일반 소방차는 안 쏘고(자동 목표로도 안 고름) 사다리차는 30m까지 쏜다.
    ///   ⑤ 섞어 세우기 — 일반 소방차 4 + 사다리차 2를 한 건물에 보내 정차 뒤 어떤 두 대도 차체가 겹치지 않는다.
    ///   ⑥ 저장 — 사다리차를 산 저장 · 타는 건물의 불 층이 왕복한다(형식 10).
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Ladder Truck Rules")]
        public static void RunLadderRules() => Run("사다리차 규칙", CheckLadderRules);

        /// <param name="stationStorage">참이면 게임처럼 기지 보관(빈 탱크는 기지로 돌아가 충전 · 불을 끄면 150m 안 다음 불 아니면 기지로). 거짓이면 옛 검사 그대로(급수 지점).</param>
        private static GameSession NewLadderSession(SimConfig config, ShopCatalog catalog, int seed, int trucks, int ladders, bool stationStorage = false)
        {
            var session = new GameSession(config, catalog, seed, stationStorage: stationStorage, cityFires: true);
            session.Grid.Quiet = true;
            session.Buildings.ScheduleFirstFire(-1f);
            session.Buildings.RandomFiresEnabled = false;
            session.Profile.Earn(50_000_000f);
            for (int guard = 0; guard < 8 && session.Profile.TruckCountFor(config) < trucks; guard++) session.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);
            for (int guard = 0; guard < 8 && session.Profile.LadderTruckCount < ladders; guard++) session.Profile.TryBuy(UpgradeKind.LadderTruck, out _);
            session.RebuildForNewFire();
            return session;
        }

        /// <summary>차체 길이를 차마다 쓰는 겹침 검사(일반 9m · 사다리차 11m · 폭 2.5m).</summary>
        private static bool BodiesOverlap(FireTruck a, FireTruck b, SimConfig config)
        {
            float la = a.BodyLengthCells(config), lb = b.BodyLengthCells(config);
            Vector2[] axes = { a.Heading, new(-a.Heading.y, a.Heading.x), b.Heading, new(-b.Heading.y, b.Heading.x) };
            Vector2 d = b.Position - a.Position;
            foreach (Vector2 axis in axes)
            {
                float ra = Extent(a, axis, la), rb = Extent(b, axis, lb);
                if (Mathf.Abs(Vector2.Dot(d, axis)) > ra + rb) return false;
            }
            return true;

            static float Extent(FireTruck t, Vector2 axis, float length)
            {
                Vector2 side = new(-t.Heading.y, t.Heading.x);
                return Mathf.Abs(Vector2.Dot(t.Heading, axis)) * length * .5f + Mathf.Abs(Vector2.Dot(side, axis)) * TruckWidthCells * .5f;
            }
        }

        private static List<Building> NearBuildings(BuildingFires fires, Vector2Int hq, int seed, int count, System.Func<Building, bool> extra = null) =>
            fires.All.Where(b => b.State == BuildingState.Intact && !b.NoFire && Vector2.Distance(b.Center, hq) is > 12f and < 55f && (extra == null || extra(b)))
                .OrderBy(b => ((uint)b.Id * 2654435761u ^ (uint)seed * 40503u) % 9973).Take(count).ToList();

        private static bool CheckLadderRules(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            float deployReal = config.LadderDeploySimSeconds / config.PlaybackRate, stowReal = config.LadderStowSimSeconds / config.PlaybackRate;
            report.AppendLine($"  설정: 펴기 {deployReal:F1}초 · 접기 {stowReal:F1}초(1배속 실시간 · 시뮬 {config.LadderDeploySimSeconds:F2} · {config.LadderStowSimSeconds:F2}초) · " +
                              $"물 닿는 높이 일반 {config.TruckWaterReachHeightMeters:F0}m · 사다리차 {config.LadderWaterReachHeightMeters:F0}m · 사다리차 물 {config.LadderWaterCapacity:F0}L");

            // ── ① 상점 ───────────────────────────────────────────────
            {
                var profile = new PlayerProfile(catalog);
                profile.Earn(10_000_000f);
                int truckPrice = profile.PriceOf(UpgradeKind.ExtraTruck), ladderPrice = profile.PriceOf(UpgradeKind.LadderTruck);
                ShopItem item = catalog.Items.First(i => i.kind == UpgradeKind.LadderTruck);
                ShopItem truck = catalog.Items.First(i => i.kind == UpgradeKind.ExtraTruck);
                ok &= Expect(report, Mathf.Approximately(item.basePrice, truck.basePrice * 2f) && ladderPrice > 0,
                    $"가격 — 사다리차 첫 대 {ladderPrice:N0} = 일반 소방차 첫 증차 기본값 {truck.basePrice:N0} × 2 (지금 소방차 다음 대 {truckPrice:N0})");
                using GameSession session = NewLadderSession(config, catalog, 501, 3, 0);
                int before = session.Units.LadderTrucks.Count;
                session.Profile.TryBuy(UpgradeKind.LadderTruck, out _);
                int afterBuy = session.Units.LadderTrucks.Count;
                session.RebuildForNewFire();
                LadderTruck ladder = session.Units.LadderTrucks.FirstOrDefault();
                ok &= Expect(report, before == 0 && afterBuy == 0 && session.Units.LadderTrucks.Count == 1 && ladder != null &&
                                     Mathf.Approximately(ladder.WaterCapacity, config.LadderWaterCapacity + 0f) && ladder.Ladder == LadderState.Stowed,
                    $"구매 — 사기 전 {before}대 · 산 직후 판 안 {afterBuy}대 · 다음 판 {session.Units.LadderTrucks.Count}대 · 물 {ladder?.WaterCapacity:F0}L · 사다리 {ladder?.Ladder}");
            }

            // ── ② 펴기 · ③ 펴는 중 이동 · ④ 높은 불 ─────────────────────
            float firstSpraySum = 0f; int firstSprayCount = 0;
            foreach (int seed in new[] { 101, 202, 303 })
            {
                using GameSession session = NewLadderSession(config, catalog, seed, 1, 1);
                FireGrid grid = session.Grid;
                BuildingFires fires = session.Buildings;
                UnitManager units = session.Units;
                LadderTruck ladder = units.LadderTrucks[0];
                Vector2Int hq = units.Station.Cell;
                List<Building> picked = NearBuildings(fires, hq, seed, 3);
                if (picked.Count < 3) { ok &= Expect(report, false, $"시드 {seed}: 가까운 건물이 모자라다({picked.Count})"); continue; }

                // ② 7층 불(19.5m)에 사다리차 — 섰을 때부터 첫 분사까지.
                Building high = picked[0];
                fires.IgniteForTest(high, 7);
                fires.SetIntensityForTest(high, 30f);
                units.SelectOnly(ladder);
                units.CommandAt(grid, high.Footprint.position, useRoads: true);
                float t = 0f, deployStartAt = -1f, sprayAt = -1f;
                Vector2 parked = default;
                float movedWhileDeploying = 0f;
                for (int i = 0; i < 9000 && sprayAt < 0f; i++)
                {
                    int sprays = ladder.BuildingSprayTicks;
                    session.Advance(dt);
                    t += dt;
                    if (deployStartAt < 0f && ladder.Activity == TruckActivity.Deploying) { deployStartAt = t; parked = ladder.Position; }
                    if (deployStartAt >= 0f) movedWhileDeploying = Mathf.Max(movedWhileDeploying, Vector2.Distance(parked, ladder.Position));
                    if (ladder.BuildingSprayTicks > sprays) sprayAt = t;
                }
                float waitSim = sprayAt - deployStartAt;
                float waitReal = waitSim / config.PlaybackRate;
                if (sprayAt >= 0f) { firstSpraySum += waitReal; firstSprayCount++; }
                float fireHeight = high.FireHeightMeters(config);
                ok &= Expect(report, sprayAt >= 0f && deployStartAt >= 0f && Mathf.Abs(waitSim - config.LadderDeploySimSeconds) <= 2f * dt + 1e-3f &&
                                     movedWhileDeploying < 1e-4f && ladder.Ladder == LadderState.Deployed,
                    $"시드 {seed} ② 7층 불({fireHeight:F1}m) — 멈춤→첫 분사 {waitReal:F1}초(1배속 · 시뮬 {waitSim:F2}) · 펴는 동안 움직인 거리 {movedWhileDeploying * 20f:F2}m · " +
                    $"출동~첫 분사 {sprayAt / config.PlaybackRate:F1}초");

                // ③ 펴는 중(절반쯤) 이동 명령 → 그 자리에서 접기 끝난 뒤 출발. 같은 건물에서 다시 펴기 시작한다.
                fires.SetIntensityForTest(high, 0f);
                for (int i = 0; i < 400 && ladder.Ladder != LadderState.Stowed; i++) session.Advance(dt);
                Building next = picked[1];
                fires.IgniteForTest(next, 6);
                fires.SetIntensityForTest(next, 30f);
                units.SelectOnly(ladder);
                units.CommandAt(grid, next.Footprint.position, useRoads: true);
                for (int i = 0; i < 9000 && !(ladder.Activity == TruckActivity.Deploying && ladder.DeployProgress >= .5f); i++) session.Advance(dt);
                float progressAtOrder = ladder.DeployProgress;
                Vector2 at = ladder.Position;
                Vector2Int away = units.Station.Cell;
                units.SelectOnly(ladder);
                units.CommandAt(grid, away, useRoads: true);
                float stowT = 0f, moved = 0f;
                for (int i = 0; i < 2000 && ladder.Ladder != LadderState.Stowed; i++)
                {
                    session.Advance(dt);
                    stowT += dt;
                    moved = Mathf.Max(moved, Vector2.Distance(at, ladder.Position));
                }
                float departT = 0f;
                for (int i = 0; i < 400 && Vector2.Distance(at, ladder.Position) < .02f; i++) { session.Advance(dt); departT += dt; }
                float expectStow = progressAtOrder * config.LadderStowSimSeconds;
                ok &= Expect(report, progressAtOrder >= .5f && moved < 1e-4f && Mathf.Abs(stowT - expectStow) <= 2f * dt + 1e-3f &&
                                     Vector2.Distance(at, ladder.Position) >= .02f && departT <= 1f,
                    $"시드 {seed} ③ 펴는 중({progressAtOrder * 100f:F0}%) 이동 명령 — 접기 {stowT / config.PlaybackRate:F1}초(기대 {expectStow / config.PlaybackRate:F1}) 동안 움직인 거리 {moved * 20f:F2}m · " +
                    $"접은 뒤 {departT / config.PlaybackRate:F1}초에 출발");
                fires.SetIntensityForTest(next, 0f);

                fires.SetIntensityForTest(high, 0f);
            }

            // ── ④ 높은 불 — 일반 소방차만 있는 장면(사다리차가 대신 끄지 않게). 그 건물에 뿌린 틱만 센다(옆으로 번진 1층 불은 끈다). ──
            foreach (int seed in new[] { 101, 202, 303 })
            {
                using GameSession session = NewLadderSession(config, catalog, seed, 1, 0);
                FireGrid grid = session.Grid;
                BuildingFires fires = session.Buildings;
                UnitManager units = session.Units;
                FireTruck pumper = units.Trucks[0];
                Building third = NearBuildings(fires, units.Station.Cell, seed, 3)[2];
                fires.IgniteForTest(third, 8);
                fires.SetIntensityForTest(third, 30f);
                units.SelectOnly(pumper);
                units.CommandAt(grid, third.Footprint.position, useRoads: true);
                int highSprays = 0, otherSprays = 0;
                bool tooHighSeen = false;
                for (int i = 0; i < 3000; i++)
                {
                    int before = pumper.BuildingSprayTicks;
                    fires.SetIntensityForTest(third, 30f);   // 세기를 붙잡아 둔다 — 오래 타 무너지면 4층 검사를 못 한다
                    session.Advance(dt);
                    int d = pumper.BuildingSprayTicks - before;
                    if (pumper.LastSprayBuildingId == third.Id) highSprays += d; else otherSprays += d;
                    tooHighSeen |= pumper.WaterTooHigh;
                }
                float afterHigh = third.Intensity;
                fires.SetIntensityForTest(third, 0f);
                fires.IgniteForTest(third, 4);
                fires.SetIntensityForTest(third, 30f);
                units.SelectOnly(pumper);
                units.CommandAt(grid, third.Footprint.position, useRoads: true);
                int lowSprays = 0;
                for (int i = 0; i < 6000 && lowSprays == 0; i++)
                {
                    int before = pumper.BuildingSprayTicks;
                    session.Advance(dt);
                    if (pumper.LastSprayBuildingId == third.Id) lowSprays += pumper.BuildingSprayTicks - before;
                }
                ok &= Expect(report, highSprays == 0 && tooHighSeen && third.State != BuildingState.Collapsed && lowSprays > 0,
                    $"시드 {seed} ④ 일반 소방차 — 8층 불({config.FireHeightOfFloor(8):F1}m)에 분사 {highSprays}틱 · 「물이 안 닿음」 {tooHighSeen} · 끝 세기 {afterHigh:F1}(30으로 붙잡음) · " +
                    $"(번진 다른 건물 분사 {otherSprays}틱) | 4층 불({config.FireHeightOfFloor(4):F1}m) 분사 {(lowSprays > 0 ? "함" : "안 함")}");
                fires.SetIntensityForTest(third, 0f);
            }
            report.AppendLine($"  ② 평균 멈춤→첫 분사 {(firstSprayCount > 0 ? firstSpraySum / firstSprayCount : 0f):F1}초 ({firstSprayCount}/3시드)");

            // ── ⑤ 섞어 세우기(일반 4 + 사다리차 2) ─────────────────────
            var quietConfig = Object.Instantiate(config);
            try
            {
                var quiet = new SerializedObject(quietConfig);
                quiet.FindProperty("buildingFireSummerIntervalSeconds").floatValue = 1e7f;
                quiet.FindProperty("buildingFireWinterIntervalSeconds").floatValue = 1e7f;
                quiet.ApplyModifiedPropertiesWithoutUndo();
                foreach (int seed in new[] { 11, 22, 33 })
                {
                    using GameSession session = NewLadderSession(quietConfig, catalog, seed, 4, 2);
                    FireGrid grid = session.Grid;
                    BuildingFires fires = session.Buildings;
                    UnitManager units = session.Units;
                    Building target = NearBuildings(fires, units.Station.Cell, seed, 1)[0];
                    fires.IgniteForTest(target, 6);
                    fires.SetIntensityForTest(target, 40f);
                    var six = units.AllGroundTrucks.ToList();
                    units.SelectInBox(u => six.Contains(u as FireTruck));
                    units.CommandAt(grid, target.Footprint.position, useRoads: true);
                    int movingOverlapFrames = 0, still = 0;
                    for (int i = 0; i < 12000 && still < 120; i++)
                    {
                        session.Advance(quietConfig.TickInterval);
                        bool anyMoving = six.Any(tr => tr.Velocity.sqrMagnitude > 1e-6f);
                        if (anyMoving && Pairs(six, quietConfig) > 0) movingOverlapFrames++;
                        still = anyMoving ? 0 : still + 1;
                    }
                    bool settled = still >= 120 && six.All(tr => tr.Activity != TruckActivity.Moving);
                    int pairs = Pairs(six, quietConfig);
                    if (pairs > 0 || !settled)
                        report.AppendLine("      자리: " + string.Join(" | ", six.Select(tr => $"{tr.Name} ({tr.Position.x:F2},{tr.Position.y:F2}) 방향 ({tr.Heading.x:F2},{tr.Heading.y:F2}) {tr.Activity} 길이 {tr.BodyLengthCells(quietConfig) * 20f:F0}m")));
                    int ladderNearWall = units.LadderTrucks.Count(l => BuildingFires.DistanceTo(target, l.Position) * 20f <= quietConfig.LadderPreferWallCells * 20f + .01f);
                    ok &= Expect(report, pairs == 0 && settled,
                        $"시드 {seed} ⑤ 섰다 {settled} · 한 건물에 일반 {units.Trucks.Count} + 사다리차 {units.LadderTrucks.Count} — 정차 뒤 겹침 {pairs}쌍 · 이동 중 겹친 표본 {movingOverlapFrames} · " +
                        $"사다리차 벽 {quietConfig.LadderPreferWallCells * 20f:F0}m 안 {ladderNearWall}/{units.LadderTrucks.Count} · " +
                        $"사다리차 거리 {string.Join(" · ", units.LadderTrucks.Select(l => (BuildingFires.DistanceTo(target, l.Position) * 20f).ToString("F1") + "m"))}");
                }
            }
            finally { Object.DestroyImmediate(quietConfig); }

            // ── ⑥ 저장 ─────────────────────────────────────────────────
            {
                float tick = config.TickInterval;
                using var source = new GameSession(config, catalog, 7171, stationStorage: true, airBases: true, cityFires: true);
                source.Grid.Quiet = true;
                source.Profile.Earn(10_000_000f);
                source.Profile.TryBuy(UpgradeKind.LadderTruck, out _);
                source.RebuildForNewFire();
                source.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
                source.Advance(tick, publishReceipt: () => { });
                foreach (FireTruck truck in source.Units.AllGroundTrucks) truck.DrainForTest();
                Building burn = NearBuildings(source.Buildings, source.Units.Station.Cell, 7171, 1, b => Vector2.Distance(b.Center, source.Units.Station.Cell) > 40f).FirstOrDefault()
                                ?? NearBuildings(source.Buildings, source.Units.Station.Cell, 7171, 1)[0];
                source.Buildings.IgniteForTest(burn, 7);
                source.Buildings.SetIntensityForTest(burn, 30f);
                for (int i = 0, n = TicksForMinutes(config, 30f); i < n && source.Mission.Phase != MissionPhase.OffSeason; i++) source.Advance(tick, publishReceipt: () => { });
                bool canSave = source.CanCapture && burn.IsBurning;
                ok &= Expect(report, canSave, $"⑥ 저장 고정 상황 — 계절 {source.Mission.Phase} · 7층 불 {(burn.IsBurning ? "타는 중" : "꺼짐")} · 저장 가능 {source.CanCapture}");
                if (canSave)
                {
                    string json = JsonUtility.ToJson(source.Capture());
                    LoadResult read = SaveService.Parse(json);
                    using var target = new GameSession(config, catalog, 1, stationStorage: true, airBases: true, cityFires: true);
                    target.Grid.Quiet = true;
                    target.Apply(read.Snapshot, 1);
                    Building loaded = target.Buildings.All[burn.Id];
                    var a = SessionSignature.Of(source);
                    var b = SessionSignature.Of(target);
                    var diffs = SessionSignature.Diff(a, b);
                    ok &= Expect(report, read.Ok && read.Snapshot.version == GameSnapshot.CurrentVersion && target.Profile.LadderTruckCount == 1 && target.Units.LadderTrucks.Count == 1 &&
                                         loaded.IsBurning && loaded.FireFloor == 7 && diffs.Count == 0,
                        $"⑥ 왕복 — 형식 {read.Snapshot.version} · 사다리차 {target.Units.LadderTrucks.Count}대 · 불 층 {loaded.FireFloor} · 서명 차이 {diffs.Count}" +
                        (diffs.Count > 0 ? " (" + string.Join(", ", diffs.Take(4)) + ")" : ""));
                }
            }
            return ok;

            static int Pairs(IList<FireTruck> list, SimConfig cfg)
            {
                int n = 0;
                for (int i = 0; i < list.Count; i++)
                    for (int j = i + 1; j < list.Count; j++)
                        if (!list[i].IsStored && !list[j].IsStored && BodiesOverlap(list[i], list[j], cfg)) n++;
                return n;
            }
        }
    }
}
