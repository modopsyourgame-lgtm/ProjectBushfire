using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    // ══ 검토되지 않은 코드 ══════════════════════════════════════
    //
    // <b>이 파일은 하위 에이전트가 만들었고 사람이 검토한 적이 없다.</b>
    // 이동 몫 3.3배 격차(사람 5.0게임분 대 벤치 1.5)를 가르려고 조사 중에
    // 나온 것이고, 그 진단은 아직 안 끝났다. 쓸 때 그것을 알고 쓸 것.
    //
    // 여기서 나온 수치를 인용하기 전에 <b>이 파일부터 읽어라.</b>
    // 검토 안 된 코드가 검토된 것처럼 섞이는 것이 이 프로젝트에서
    // 되풀이된 자리다 — 계기가 틀리면 그 위의 결론이 전부 틀린다.
    //
    // ── 2026-09-15 검토 (사람 지시로 읽었다) ──
    //   쓸 수 있는 것: 정책별 「이동몫」(첫 직접 살수 − 명령) 비교. 두 벤치와 정의가 같다.
    //   조심할 것: 「A*예상/실제」의 실제(actualSeconds)는 경로 주파가 아니라 명령→첫 살수라서
    //   standoff 정지·살수 시작 지연까지 든다. 「실효속도」도 그 시간으로 나눈 값이다.
    //   그래서 두 열의 차이를 전부 「도로 배율이 실현되지 않는다」로 읽으면 안 된다 — 그 사실은
    //   FollowRoute(틱당 웨이포인트 하나)를 직접 읽어 확인했고, 정확한 크기는 도착 셀까지의
    //   틱을 센 별도 실측(직행 중앙 4.56게임분 대 A* 환산 2.36, 2026-09-15 조사 보고)이 답한다.
    //   HumanStandoff는 UnitManager.OrderTruck의 식을 복제한 것이라 그쪽이 바뀌면 같이 낡는다.
    //   distanceAtOrder는 Trucks[0] 기준인데 sprayer는 다른 차일 수 있다. roadFraction의 분모는
    //   「명령 뒤 전체 틱」이지 이동 틱이 아니다.
    //
    // ═══════════════════════════════════════════════════════════

    /// <summary>
    /// 사람의 이동 몫(5.0게임분)과 벤치의 이동 몫(1.5)이 갈리는 원인을
    /// <b>경로(가)·목표(나)·재명령(다)·대수(라)</b>로 갈라 잰다.
    ///
    /// 같은 시드·같은 발화·같은 격자에서 명령 경로만 바꾼 짝 비교다.
    /// 「이동 몫」의 정의는 두 벤치와 같다 — 명령이 나간 시각부터
    /// 소방차가 처음으로 직접 살수(Activity=Suppressing, IndirectMode=false)를
    /// 시작한 시각까지의 게임분이다.
    ///
    /// <b>A* 모델 시간과 실제 시간을 같이 찍는다.</b> RoadPathfinder는 진입 비용을
    /// 「거리 ÷ 그 셀의 속도 배율」로 두어 도로 우회를 고르는데, 그 배율이 실제
    /// 이동에서 실현되는지는 아무도 안 쟀다. 두 값을 나란히 놓는 것이 이 프로브의 요점이다.
    ///
    ///   Unity.exe -batchmode -quit -projectPath . -executeMethod Bushfire.EditorTools.DispatchPathProbe.Run
    /// </summary>
    public static class DispatchPathProbe
    {
        private const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";

        private static readonly int[] Seeds =
            { 555, 5, 42, 49, 41, 19, 20, 33, 52, 17, 56, 57 };

        private enum Policy
        {
            /// <summary>벤치 그대로. OrderMove(nearest fire, null, sprayRange*0.9), 10분마다.</summary>
            Bench,
            /// <summary>벤치인데 재명령 없음. (다)를 가른다.</summary>
            BenchOnce,
            /// <summary>벤치인데 standoff만 사람 식. (나)의 접근거리 항.</summary>
            BenchHumanStandoff,
            /// <summary>사람. SelectInBox → CommandAt(발화셀, useRoads:true).</summary>
            Human,
            /// <summary>사람인데 직선(더블 우클릭). (가)의 경로 항.</summary>
            HumanNoRoads,
            /// <summary>사람인데 소방차 한 대만 선택. (라).</summary>
            HumanOneTruck,
            /// <summary>사람인데 발화셀이 아니라 <b>제일 가까운 불</b>을 찍는다. (나)의 목표 항.</summary>
            HumanNearest,
        }

        private struct Row
        {
            public bool ok;
            public float moveShare;
            public float distanceAtOrder;
            public float travelled;
            public float standoff;
            public int routeCells;
            public float effSpeed;
            public float roadFraction;   // 이동 중 도로 셀 위에 있던 틱 비율
            public float modelSeconds;   // A*가 예상한 경로 주파 시간(시뮬초)
            public float actualSeconds;  // 실제 걸린 시뮬초
        }

        [MenuItem("Tools/ProjectBushfire/Probe Dispatch Path")]
        public static void Run()
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.None);

            var source = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            if (source == null) { Debug.LogError("SimConfig missing"); return; }

            var report = new StringBuilder();
            report.AppendLine("[출동 경로 프로브] 12시드 · 표준 편성(소방차 3 · 대원 1 · 항공 0) · 명령은 발화 즉시");
            report.AppendLine("  이동 몫 = 첫 직접 살수 − 명령. 두 벤치와 같은 정의다.");
            report.AppendLine();

            var policies = new (Policy p, string label)[]
            {
                (Policy.Bench,              "벤치 (null경로·standoff9·10분재명령)"),
                (Policy.BenchOnce,          "벤치 (재명령 없음)"),
                (Policy.BenchHumanStandoff, "벤치 (standoff만 사람 식)"),
                (Policy.HumanNoRoads,       "사람 (직선경로 = 더블 우클릭)"),
                (Policy.Human,              "사람 (도로경로 = 단일 우클릭)"),
                (Policy.HumanNearest,       "사람 (도로경로·제일 가까운 불을 찍음)"),
                (Policy.HumanOneTruck,      "사람 (도로경로·1대만 선택)"),
            };

            int[] missions = { 1, 3, 6, 9 };

            foreach (int mission in missions)
            {
                report.AppendLine($"  ── 미션 {mission} ──────────────────────────────────────────────");
                report.AppendLine("  조건                                          n   이동몫 최소/중앙/최대   명령시거리 이동거리 standoff 경로셀 실효속도 도로틱 A*예상/실제(초)");

                foreach ((Policy p, string label) in policies)
                {
                    var rows = new List<Row>();
                    foreach (int seed in Seeds) rows.Add(Measure(source, seed, p, mission));
                    report.AppendLine(Summarise(label, rows));
                }
                report.AppendLine();
            }

            Debug.Log(report.ToString());
        }

        private static string Summarise(string label, List<Row> rows)
        {
            var moves = new List<float>();
            float dist = 0f, travel = 0f, so = 0f, route = 0f, eff = 0f;
            float road = 0f, model = 0f, actual = 0f;
            int n = 0;
            foreach (Row r in rows)
            {
                if (!r.ok) continue;
                n++;
                moves.Add(r.moveShare);
                dist += r.distanceAtOrder;
                travel += r.travelled;
                so += r.standoff;
                route += r.routeCells;
                eff += r.effSpeed;
                road += r.roadFraction;
                model += r.modelSeconds;
                actual += r.actualSeconds;
            }
            if (n == 0)
                return string.Format(CultureInfo.InvariantCulture, "  {0,-44} {1,3}   (전부 미도달)", label, 0);

            moves.Sort();
            float med = moves[moves.Count / 2];
            return string.Format(CultureInfo.InvariantCulture,
                "  {0,-44} {1,3}   {2,5:F2} /{3,6:F2} /{4,6:F2}      {5,7:F1}  {6,7:F1}  {7,6:F1} {8,6:F1}  {9,6:F2} {10,6:P0} {11,6:F1}/{12,5:F1}",
                label, n, moves[0], med, moves[moves.Count - 1],
                dist / n, travel / n, so / n, route / n, eff / n, road / n, model / n, actual / n);
        }

        private static Row Measure(SimConfig source, int seed, Policy policy, int missionNumber)
        {
            SimConfig config = Object.Instantiate(source);
            var so = new SerializedObject(config);
            so.FindProperty("seed").intValue = seed;
            so.FindProperty("intensitySampleLogCount").intValue = 0;
            so.FindProperty("macroSpreadLogInterval").floatValue = 0f;
            so.ApplyModifiedPropertiesWithoutUndo();

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            for (int i = 0; i < missionNumber - 1; i++) mission.BeginNextFire();

            float step = config.TickInterval;

            var trucks = new List<Units.FireTruck>(units.Trucks);
            var lastPos = new Vector2[trucks.Count];
            var travelled = new float[trucks.Count];
            var roadTicks = new int[trucks.Count];
            var modelSeconds = new float[trucks.Count];
            for (int i = 0; i < trucks.Count; i++) lastPos[i] = trucks[i].Position;

            bool ordered = false;
            float orderGameMin = -1f, orderSimSeconds = 0f;
            float distanceAtOrder = 0f, standoff = 0f;
            int routeCells = 0;
            int movingTicks = 0;
            float nextTruckOrder = 0f;

            var row = new Row { ok = false };
            float simSeconds = 0f;

            for (int tick = 0; tick < 300000; tick++)
            {
                if (mission.Phase == Game.MissionPhase.Active)
                {
                    bool repeat = policy == Policy.Bench && ordered &&
                                  mission.ElapsedGameMinutes >= nextTruckOrder;

                    if (!ordered || repeat)
                    {
                        if (policy == Policy.Bench) nextTruckOrder = mission.ElapsedGameMinutes + 10f;

                        bool first = !ordered;
                        if (first)
                        {
                            orderGameMin = mission.ElapsedGameMinutes;
                            orderSimSeconds = simSeconds;
                            distanceAtOrder = Vector2.Distance(
                                trucks[0].Position, Centre(mission.IgnitionCell));
                            for (int i = 0; i < trucks.Count; i++)
                            {
                                lastPos[i] = trucks[i].Position;
                                travelled[i] = 0f;
                                roadTicks[i] = 0;
                            }
                        }

                        Issue(policy, grid, units, config, mission.IgnitionCell,
                              first, ref standoff, ref routeCells);

                        if (first)
                        {
                            // A*가 예상한 주파 시간. 비용 = Σ 거리 ÷ 진입 셀 배율,
                            // 시간 = 비용 ÷ 기본 속도. 경로가 없으면(null) 직선 거리로 낸다.
                            for (int i = 0; i < trucks.Count; i++)
                                modelSeconds[i] = ModelSeconds(grid, config, trucks[i]);
                        }
                        ordered = true;
                    }
                }

                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);
                simSeconds += step;

                if (ordered)
                {
                    movingTicks++;
                    for (int i = 0; i < trucks.Count; i++)
                    {
                        travelled[i] += Vector2.Distance(trucks[i].Position, lastPos[i]);
                        lastPos[i] = trucks[i].Position;
                        Vector2Int c = trucks[i].CurrentCell;
                        if (grid.VehicleSpeedMultiplierAt(c.x, c.y) > 1f) roadTicks[i]++;
                    }
                }
                else
                {
                    for (int i = 0; i < trucks.Count; i++) lastPos[i] = trucks[i].Position;
                }

                if (ordered)
                {
                    int sprayer = -1;
                    for (int i = 0; i < trucks.Count; i++)
                    {
                        if (trucks[i].Lost) continue;
                        if (trucks[i].Activity == Units.TruckActivity.Suppressing &&
                            !trucks[i].IndirectMode) { sprayer = i; break; }
                    }

                    if (sprayer >= 0)
                    {
                        float dt = simSeconds - orderSimSeconds;
                        row.ok = true;
                        row.moveShare = mission.ElapsedGameMinutes - orderGameMin;
                        row.distanceAtOrder = distanceAtOrder;
                        row.travelled = travelled[sprayer];
                        row.standoff = standoff;
                        row.routeCells = routeCells;
                        row.effSpeed = dt > 0.01f ? travelled[sprayer] / dt : 0f;
                        row.roadFraction = movingTicks > 0 ? (float)roadTicks[sprayer] / movingTicks : 0f;
                        row.modelSeconds = modelSeconds[sprayer];
                        row.actualSeconds = dt;
                        return row;
                    }
                }

                if (ordered && mission.ElapsedGameMinutes - orderGameMin > 90f) break;
                if (mission.Phase == Game.MissionPhase.Report) break;
            }

            return row;
        }

        /// <summary>
        /// RoadPathfinder가 이 경로에 매긴 비용을 시간으로 환산한다.
        /// 경로가 null이면 목표까지 직선 거리를 기본 속도로 나눈 값이다.
        /// </summary>
        private static float ModelSeconds(FireGrid grid, SimConfig config, Units.FireTruck truck)
        {
            float speed = config.TruckSpeedCellsPerSecond;
            IReadOnlyList<Vector2Int> path = truck.Path;
            if (path == null || path.Count == 0)
                return Vector2.Distance(truck.Position, Centre(truck.OrderTarget)) / speed;

            float cost = 0f;
            Vector2 prev = truck.Position;
            foreach (Vector2Int cell in path)
            {
                Vector2 c = Centre(cell);
                float d = Vector2.Distance(prev, c);
                float mult = Mathf.Max(0.01f, grid.VehicleSpeedMultiplierAt(cell.x, cell.y));
                cost += d / mult;
                prev = c;
            }
            return cost / speed;
        }

        private static Vector2 Centre(Vector2Int cell) => new Vector2(cell.x + 0.5f, cell.y + 0.5f);

        private static void Issue(Policy policy, FireGrid grid, Units.UnitManager units,
                                  SimConfig config, Vector2Int ignitionCell, bool first,
                                  ref float standoff, ref int routeCells)
        {
            switch (policy)
            {
                case Policy.Bench:
                case Policy.BenchOnce:
                case Policy.BenchHumanStandoff:
                {
                    float humanStandoff = HumanStandoff(grid, config, ignitionCell);
                    foreach (Units.FireTruck truck in units.Trucks)
                    {
                        if (truck.Lost) continue;
                        if (truck.Activity == Units.TruckActivity.Suppressing) continue;
                        if (!grid.TryFindSuppressibleCell(truck.Position, 400f, out Vector2Int fire))
                            continue;

                        float s = policy == Policy.BenchHumanStandoff
                            ? humanStandoff
                            : config.SprayRangeCells * 0.9f;

                        truck.OrderMove(fire, null, s);
                        if (first) { standoff = s; routeCells = 0; }
                    }
                    break;
                }

                default:
                {
                    Vector2Int click = ignitionCell;
                    if (policy == Policy.HumanNearest &&
                        grid.TryFindSuppressibleCell(units.Trucks[0].Position, 400f,
                                                     out Vector2Int nearest))
                        click = nearest;

                    Vector2 start = units.Station.Center;
                    if (policy == Policy.HumanOneTruck)
                    {
                        Vector2 one = units.Trucks[0].Position;
                        units.SelectInBox(one - Vector2.one * 1.5f, one + Vector2.one * 1.5f);
                    }
                    else
                    {
                        units.SelectInBox(start - Vector2.one * 8f, start + Vector2.one * 8f);
                    }

                    units.CommandAt(grid, click, policy != Policy.HumanNoRoads);

                    if (first)
                    {
                        standoff = HumanStandoff(grid, config, click);
                        int longest = 0;
                        foreach (Units.FireTruck t in units.Trucks)
                            longest = Mathf.Max(longest, t.Path.Count);
                        routeCells = longest;
                    }
                    break;
                }
            }
        }

        /// <summary>UnitManager.OrderTruck과 같은 식. 그쪽이 private이라 여기 복제한다.</summary>
        private static float HumanStandoff(FireGrid grid, SimConfig config, Vector2Int cell)
        {
            CellState state = grid.InBounds(cell.x, cell.y)
                ? grid.GetCell(cell.x, cell.y).state : CellState.Burnt;
            bool onFire = state == CellState.Burning || state == CellState.Igniting ||
                          state == CellState.Smouldering;
            if (!onFire) return 0.6f;

            Vector2 target = Centre(cell);
            float dangerRadius = grid.MaxDangerRadiusWithin(target, config.SprayRangeCells);
            return Mathf.Clamp(dangerRadius + config.ApproachMarginCells,
                               config.MinApproachCells, config.SprayRangeCells);
        }
    }
}
