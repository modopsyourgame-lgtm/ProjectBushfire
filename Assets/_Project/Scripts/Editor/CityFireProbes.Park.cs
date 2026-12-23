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
    /// 소방차 근접 분사 · 겹치지 않게(2026-12-17 · 브랜치 claude/fire-pace) ② ③.
    ///   ② 건물 불 10건에 각각 소방차를 보내 「분사를 시작한 순간 소방차 ~ 건물 거리」를 재고(평균 · 최대 ≤ 25m), 가는 도중에는 안 뿌리는지 본다.
    ///      대조군 = 옛 값(사거리 40m · 칸 중심)으로 같은 열 건 — 이 검사가 거리 차이를 볼 수 있다는 증거다.
    ///   ③ 같은 건물에 4대 · 같은 땅 지점에 6대를 동시에 보냈을 때 정차한 뒤 어떤 두 대도 차체(9m × 2.5m 경계 상자)가 겹치지 않는지,
    ///      이동 중 겹친 프레임 수, 서 있는 차끼리 정차 간격(11m) 이상인지를 3시드로 본다.
    /// </summary>
    public static partial class CityFireProbes
    {
        private const float TruckLengthCells = 9f / 20f, TruckWidthCells = 2.5f / 20f;

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Truck Reach And Parking")]
        public static void RunTruckPark() => Run("소방차 근접 분사 · 정차 겹침", CheckTruckPark);

        private static GameSession NewParkSession(SimConfig config, ShopCatalog catalog, int seed, int trucks)
        {
            var session = new GameSession(config, catalog, seed, cityFires: true);
            session.Grid.Quiet = true;
            session.Buildings.ScheduleFirstFire(-1f);
            session.Buildings.RandomFiresEnabled = false;
            session.Profile.Earn(50_000_000f);
            for (int guard = 0; guard < 8 && session.Profile.TruckCountFor(config) < trucks; guard++) session.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);
            session.RebuildForNewFire();
            return session;
        }

        /// <summary>두 소방차의 경계 상자(9m × 2.5m · 몸 방향 = Heading)가 겹치나 — 분리축 검사.</summary>
        private static bool TrucksOverlap(FireTruck a, FireTruck b)
        {
            Vector2[] axes = { a.Heading, new(-a.Heading.y, a.Heading.x), b.Heading, new(-b.Heading.y, b.Heading.x) };
            Vector2 d = b.Position - a.Position;
            foreach (Vector2 axis in axes)
            {
                float ra = HalfExtent(a, axis), rb = HalfExtent(b, axis);
                if (Mathf.Abs(Vector2.Dot(d, axis)) > ra + rb) return false;
            }
            return true;
        }

        private static float HalfExtent(FireTruck t, Vector2 axis)
        {
            Vector2 side = new(-t.Heading.y, t.Heading.x);
            return Mathf.Abs(Vector2.Dot(t.Heading, axis)) * TruckLengthCells * .5f + Mathf.Abs(Vector2.Dot(side, axis)) * TruckWidthCells * .5f;
        }

        private static bool AnyOverlap(IList<FireTruck> trucks, out int pairs)
        {
            pairs = 0;
            for (int i = 0; i < trucks.Count; i++)
                for (int j = i + 1; j < trucks.Count; j++)
                    if (!trucks[i].IsStored && !trucks[j].IsStored && TrucksOverlap(trucks[i], trucks[j])) pairs++;
            return pairs > 0;
        }

        private static bool CheckTruckPark(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;

            // ── ② 근접 분사 ─────────────────────────────────────────────
            (int sprayed, int unreachable, float mean, float max, int drivingSprays, float atPointMax) Reach(SimConfig cfg, int seed)
            {
                using GameSession session = NewParkSession(cfg, catalog, seed, 3);
                FireGrid grid = session.Grid;
                BuildingFires fires = session.Buildings;
                UnitManager units = session.Units;
                Vector2Int hq = units.Station.Cell;
                var picked = new List<Building>();
                foreach (Building b in fires.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, hq) is > 12f and < 60f).OrderBy(b => ((uint)b.Id * 2654435761u ^ (uint)seed * 40503u) % 9973))
                {
                    if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 10f)) continue;
                    picked.Add(b);
                    if (picked.Count == 10) break;
                }
                int sprayed = 0, unreachable = 0, driving = 0;
                float sum = 0f, max = 0f, atPointMax = 0f;
                foreach (Building b in picked)
                {
                    fires.IgniteForTest(b);
                    fires.SetIntensityForTest(b, 30f);
                    FireTruck truck = units.Trucks[0];
                    units.SelectOnly(truck);
                    ParkSpot spot = units.AssignBuildingSpots(grid, b)[truck];
                    units.CommandAt(grid, b.Footprint.position, useRoads: true);
                    bool started = false;
                    for (int i = 0; i < 6000 && !started; i++)
                    {
                        int before = truck.BuildingSprayTicks;
                        session.Advance(dt);
                        if (truck.BuildingSprayTicks > before)
                        {
                            started = true;
                            float meters = BuildingFires.DistanceTo(b, truck.Position) * 20f;
                            sum += meters;
                            max = Mathf.Max(max, meters);
                            sprayed++;
                            float away = Vector2.Distance(truck.Position, spot.Point);
                            atPointMax = Mathf.Max(atPointMax, away);
                            if (spot.InRange && away > .15f) driving++;   // 정해진 점에 닿기 전에 뿌렸다
                        }
                    }
                    if (!started) unreachable++;
                    fires.SetIntensityForTest(b, 0f);
                }
                return (sprayed, unreachable, sprayed > 0 ? sum / sprayed : 0f, max, driving, atPointMax);
            }

            var oldConfig = UnityEngine.Object.Instantiate(config);
            try
            {
                var tweak = new SerializedObject(oldConfig);
                tweak.FindProperty("citySprayRangeCells").floatValue = 2f;
                tweak.FindProperty("cityCurbInsetCells").floatValue = .5f;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                report.AppendLine($"  ② 건물 불 10건에 소방차 1대를 보내 분사를 시작한 순간의 소방차~건물 거리 (3시드 · 사거리 {config.CitySprayRangeCells * 20f:F0}m):");
                float totalMean = 0f, totalMax = 0f;
                int totalSprayed = 0, totalUnreachable = 0, totalDriving = 0;
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    var r = Reach(config, seed);
                    var o = Reach(oldConfig, seed);
                    report.AppendLine($"    시드 {seed}: 새 값 — 분사 {r.sprayed}건 · 평균 {r.mean:F1}m · 최대 {r.max:F1}m · 닿는 도로 없음 {r.unreachable}건 · 가는 도중 분사 {r.drivingSprays}건 · 정해진 점과 최대 {r.atPointMax * 20f:F1}m   |   " +
                                      $"옛 값(40m · 칸 중심) — 분사 {o.sprayed}건 · 평균 {o.mean:F1}m · 최대 {o.max:F1}m");
                    totalMean += r.mean * r.sprayed;
                    totalMax = Mathf.Max(totalMax, r.max);
                    totalSprayed += r.sprayed;
                    totalUnreachable += r.unreachable;
                    totalDriving += r.drivingSprays;
                }
                float mean = totalSprayed > 0 ? totalMean / totalSprayed : 0f;
                report.AppendLine($"    합계 30건: 분사 {totalSprayed} · 평균 {mean:F1}m · 최대 {totalMax:F1}m · 닿는 도로 없음 {totalUnreachable}");
                ok &= Expect(report, totalSprayed >= 27 && totalMax <= config.CitySprayRangeCells * 20f + .01f && totalMax <= 25f + .01f,
                    $"분사를 시작한 순간의 거리 최대 {totalMax:F1}m ≤ 25m (분사 {totalSprayed}/30건)");
                ok &= Expect(report, totalDriving == 0, $"정해진 연석 점에 닿기 전에는 뿌리지 않는다(가는 도중 분사 {totalDriving}건)");
            }
            finally { UnityEngine.Object.DestroyImmediate(oldConfig); }

            // ── ③ 겹치지 않게 ───────────────────────────────────────────
            report.AppendLine($"  ③ 정차 간격 {config.CityTruckParkSpacingCells * 20f:F0}m · 경계 상자 {TruckLengthCells * 20f:F1}m × {TruckWidthCells * 20f:F1}m");
            int restOverlaps = 0, movingFrames = 0, spacingViolations = 0, valve = 0, scenarios = 0;
            // 장면마다 무작위 건물 불이 새로 붙으면 차들이 다른 불을 쫓아 자리를 떠난다 — 이 검사는 그 불을 끈다(지정한 불만 있다).
            var quietConfig = UnityEngine.Object.Instantiate(config);
            var quiet = new SerializedObject(quietConfig);
            quiet.FindProperty("buildingFireSummerIntervalSeconds").floatValue = 1e7f;
            quiet.FindProperty("buildingFireWinterIntervalSeconds").floatValue = 1e7f;
            quiet.ApplyModifiedPropertiesWithoutUndo();
            foreach (int seed in new[] { 11, 22, 33 })
            {
                using GameSession session = NewParkSession(quietConfig, catalog, seed, 6);
                FireGrid grid = session.Grid;
                BuildingFires fires = session.Buildings;
                fires.ScheduleFirstFire(-1f);
                UnitManager units = session.Units;
                Vector2Int hq = units.Station.Cell;
                ok &= Expect(report, units.Trucks.Count >= 6, $"시드 {seed}: 소방차 {units.Trucks.Count}대 보유");

                // 3-a) 같은 건물에 4대 — 건물이 길가에 길게 닿는 곳을 골라 연석에 나란히.
                var ordered = fires.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, hq) is > 14f and < 55f)
                    .OrderBy(b => ((uint)b.Id * 2654435761u ^ (uint)seed * 40503u) % 9973).ToList();
                Building target = ordered[0];
                fires.IgniteForTest(target);
                fires.SetIntensityForTest(target, 40f);
                var four = units.Trucks.Take(4).ToList();
                units.SelectInBox(u => four.Contains(u as FireTruck));
                var spots4 = units.AssignBuildingSpots(grid, target);
                units.CommandAt(grid, target.Footprint.position, useRoads: true);
                traceLog = seed == 33 ? report : null;
                RunUntilSettled(session, units, four, dt, ref movingFrames, out bool settled);
                traceLog = null;
                bool overlap = AnyOverlap(four, out int pairs);
                report.AppendLine("      4대 자리: " + Describe(four) + " · 정해진 점과 차이(m) " + Miss(four, spots4));
                report.AppendLine("      4대 정해진 자리: " + string.Join(" · ", four.Select(t => spots4.TryGetValue(t, out ParkSpot sp)
                    ? $"칸 {sp.Cell} 점 ({sp.Point.x:F2},{sp.Point.y:F2}) 닿음 {sp.InRange} 도로 {grid.IsRoad(sp.Cell.x, sp.Cell.y)} 도시 안 {grid.InCityCell(sp.Cell.x, sp.Cell.y)}" : "-")) +
                    $" · 건물 #{target.Id} 바닥 {target.Footprint} · 출발 {hq}");
                float minDistance = MinPairDistance(four, spots4);
                restOverlaps += pairs;
                if (minDistance < config.CityTruckParkSpacingCells - .02f) spacingViolations++;
                scenarios++;
                ok &= Expect(report, settled && !overlap && minDistance >= config.CityTruckParkSpacingCells - .02f,
                    $"시드 {seed}: 한 건물({target.Footprint.x},{target.Footprint.y}) 4대 — 정차 후 겹침 {pairs}쌍 · 최소 간격 {minDistance * 20f:F1}m · 서 있다 {settled} · " +
                    $"모두 물이 닿는 자리 {four.Count(t => grid.ReachesBuilding(t.Position, target, grid.SprayRangeCells(config)))}/4");
                valve += four.Sum(t => t.FollowValveUses);
                fires.SetIntensityForTest(target, 0f);

                // 3-c) 같은 다른 건물에 6대 — 한 면에 다 안 들어가면 그 건물에 붙은 다른 도로 · 건너편 연석까지 쓴다.
                Building big = ordered[1];
                fires.IgniteForTest(big);
                fires.SetIntensityForTest(big, 40f);
                var all = units.Trucks.Take(6).ToList();
                units.SelectInBox(u => all.Contains(u as FireTruck));
                var spotsAll = units.AssignBuildingSpots(grid, big);
                units.CommandAt(grid, big.Footprint.position, useRoads: true);
                RunUntilSettled(session, units, all, dt, ref movingFrames, out settled);
                overlap = AnyOverlap(all, out pairs);
                report.AppendLine("      6대(건물) 자리: " + Describe(all) + " · 정해진 점과 차이(m) " + Miss(all, spotsAll));
                minDistance = MinPairDistance(all, spotsAll);
                restOverlaps += pairs;
                if (minDistance < config.CityTruckParkSpacingCells - .02f) spacingViolations++;
                scenarios++;
                ok &= Expect(report, settled && !overlap && minDistance >= config.CityTruckParkSpacingCells - .02f,
                    $"시드 {seed}: 한 건물({big.Footprint.x},{big.Footprint.y}) 6대 — 정차 후 겹침 {pairs}쌍 · 최소 간격 {minDistance * 20f:F1}m · 서 있다 {settled} · " +
                    $"물이 닿는 자리 {all.Count(t => grid.ReachesBuilding(t.Position, big, grid.SprayRangeCells(config)))}/6 · 길 가장자리 쪽 점 {all.Count(t => BuildingFires.DistanceTo(big, t.Position) * 20f <= 5f)}/6");
                valve += all.Sum(t => t.FollowValveUses);
                fires.SetIntensityForTest(big, 0f);

                // 3-b) 같은 땅 지점에 6대 — 소방서에서 먼 곳의 도로 한가운데.
                Vector2Int ground = FindRoadCell(grid, hq, 24f + seed % 3 * 5f);
                var six = units.Trucks.Take(6).ToList();
                units.SelectInBox(u => six.Contains(u as FireTruck));
                var spots6 = units.AssignGroundSpots(grid, new Vector2(ground.x + .5f, ground.y + .5f), false);
                units.CommandAt(grid, ground, useRoads: true, out _, new Vector2(ground.x + .5f, ground.y + .5f));
                RunUntilSettled(session, units, six, dt, ref movingFrames, out settled);
                overlap = AnyOverlap(six, out pairs);
                report.AppendLine("      6대(땅) 자리: " + Describe(six) + " · 정해진 점과 차이(m) " + Miss(six, spots6));
                minDistance = MinPairDistance(six, spots6);
                restOverlaps += pairs;
                if (minDistance < config.CityTruckParkSpacingCells - .02f) spacingViolations++;
                scenarios++;
                ok &= Expect(report, settled && !overlap && minDistance >= config.CityTruckParkSpacingCells - .02f,
                    $"시드 {seed}: 같은 땅 지점 {ground} 6대 — 정차 후 겹침 {pairs}쌍 · 최소 간격 {minDistance * 20f:F1}m · 서 있다 {settled}");
                valve += six.Sum(t => t.FollowValveUses);
            }
            if (firstOverlapNote != null) report.AppendLine("    첫 이동 중 겹침: " + firstOverlapNote);
            report.AppendLine($"    이동 중 겹친 프레임(틱) 합계 {movingFrames} · 안전판(서 있는 차에 4초 막힘) 사용 {valve}회");
            UnityEngine.Object.DestroyImmediate(quietConfig);
            ok &= Expect(report, restOverlaps == 0 && spacingViolations == 0 && scenarios == 9, $"정차 후 경계 상자 겹침 0쌍 · 정차 간격 위반 0건 ({scenarios}개 장면)");
            report.AppendLine($"    (이동 중 겹침은 합류 · 막힌 자리에서 안전판이 풀린 걸음에서만 난다 — 보고용 수치이고 합격 기준은 정차 후 겹침 0)");
            ok &= Expect(report, valve <= 6, $"안전판 사용 {valve}회 ≤ 6");
            return ok;
        }

        private static string Miss(IList<FireTruck> trucks, Dictionary<FireTruck, ParkSpot> spots) =>
            string.Join("/", trucks.Select(t => spots.TryGetValue(t, out ParkSpot s) ? (Vector2.Distance(t.Position, s.Point) * 20f).ToString("F1") : "-"));

        private static string Describe(IList<FireTruck> trucks) =>
            string.Join(" · ", trucks.Select(t => $"({t.Position.x:F2},{t.Position.y:F2}) {t.Activity}/{t.ModeName}/{t.IdleReason}{(t.Activity == TruckActivity.Moving ? " [" + t.FollowDebug + " 목표 " + t.ParkTarget + "]" : "")}"));

        /// <summary>
        /// 서 있는 차 쌍의 최소 거리. 정해 준 정차 자리에 서 있는 차(자리에서 1m 안)끼리만 센다 — 불이 꺼져 옆 불로 옮기다 길 위에서 멈춘 차는
        /// 정차 자리 규칙의 대상이 아니라 몸이 안 겹치는지(경계 상자 검사)만 본다.
        /// </summary>
        private static float MinPairDistance(IList<FireTruck> trucks, Dictionary<FireTruck, ParkSpot> spots)
        {
            float min = float.MaxValue;
            bool AtSpot(FireTruck t) => spots.TryGetValue(t, out ParkSpot s) && Vector2.Distance(t.Position, s.Point) * 20f <= 1f;
            for (int i = 0; i < trucks.Count; i++)
                for (int j = i + 1; j < trucks.Count; j++)
                    if (AtSpot(trucks[i]) && AtSpot(trucks[j])) min = Mathf.Min(min, Vector2.Distance(trucks[i].Position, trucks[j].Position));
            return min == float.MaxValue ? 0f : min;   // 자리에 선 쌍이 없으면 통과가 아니다(2026-12-24 — 99를 돌려 헛통과했다)
        }

        private static Vector2Int FindRoadCell(FireGrid grid, Vector2Int hq, float distance)
        {
            Vector2Int best = hq;
            float bestError = float.MaxValue;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (!grid.VehicleCanStandAt(x, y) || !grid.InCityCell(x, y)) continue;
                    // 길게 이어진 도로(양쪽 이웃이 도로) 한가운데를 고른다.
                    if (!(grid.VehicleCanStandAt(x - 1, y) && grid.VehicleCanStandAt(x + 1, y)) && !(grid.VehicleCanStandAt(x, y - 1) && grid.VehicleCanStandAt(x, y + 1))) continue;
                    float error = Mathf.Abs(Vector2.Distance(new Vector2(x, y), hq) - distance);
                    if (error >= bestError) continue;
                    bestError = error;
                    best = new Vector2Int(x, y);
                }
            return best;
        }

        /// <summary>모두 설 때까지(속도 0이 12초(120틱) 이어질 때까지 — 서 있는 차에 막힌 차는 4초 뒤 안전판이 풀어 준다 · 최대 8,000틱) 돌리고, 움직이는 동안 겹친 프레임 수를 센다.</summary>
        private static string firstOverlapNote;

        private static StringBuilder traceLog;

        private static void RunUntilSettled(GameSession session, UnitManager units, IList<FireTruck> trucks, float dt, ref int movingFrames, out bool settled)
        {
            int still = 0;
            settled = false;
            for (int i = 0; i < 8000 && still < 120; i++)
            {
                session.Advance(dt);
                if (traceLog != null && i % 25 == 0) traceLog.AppendLine($"      t={i}: " + string.Join(" | ", trucks.Select(t => $"{t.Name} ({t.Position.x:F2},{t.Position.y:F2}) {t.Activity}/{t.ModeName} v={t.Velocity.magnitude:F2} {t.FollowDebug}")) + $" 같은 객체 {ReferenceEquals(units, session.Units)}");
                bool anyMoving = trucks.Any(t => t.Velocity.sqrMagnitude > 1e-6f);
                if (anyMoving && AnyOverlap(trucks, out _))
                {
                    movingFrames++;
                    firstOverlapNote ??= string.Join(" | ", trucks.Select(t => $"{t.Name} ({t.Position.x:F2},{t.Position.y:F2}) v={t.Velocity.magnitude:F3} {t.Activity}"));
                }
                still = anyMoving ? 0 : still + 1;
            }
            settled = still >= 120 && trucks.All(t => t.Activity != TruckActivity.Moving);
        }
    }
}
