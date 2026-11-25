using System.Globalization;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 단계 진압(물 → 강도 사다리) 검사 — <b>판을 안 돌린다.</b> 격자 한 장에 불 한 셀이면 몇 초에 끝난다.
    ///
    /// 규칙을 바꿀 때 벤치 숫자만 보면 「규칙이 도는지」와 「밸런스가 어떤지」가 섞인다. 이 프로브는 앞쪽만 본다.
    ///   A 수식   — 물 0이면 자연 강도 그대로(비트까지) · 물이 늘수록 줄기만 한다 · 등급이 극한 → 높음 → 중간 → 낮음 → 꺼짐
    ///              순으로 내려간다 · 한 칸의 물이 표(낮음 1.25 · 중간 2.5 · 높음 6 · 극한 12)와 같다
    ///   B 격자   — 실제 셀에 물을 부으면 식과 같은 자리에서 등급이 내려가고 마지막에 꺼진다 · 남은 물 질의가 식과 맞는다
    ///   C 열 출력 — 내려간 만큼 이웃으로 덜 번진다(등급만 내려가고 번지는 힘이 그대로이면 안 된다)
    ///   D 자연 감쇠 — 물이 더 안 와도 쌓인 물이 마지막 칸을 채워 꺼진다(강도 0인 채 타는 셀을 안 남긴다)
    ///   E 결정성  — 물 안 맞은 불은 자연 강도와 비트까지 같고, 같은 격자를 두 번 돌리면 셀이 전부 같다
    /// </summary>
    public static partial class SimBench
    {
        [MenuItem("Tools/ProjectBushfire/Probe Water Ladder")]
        public static void RunWaterLadderProbe()
        {
            var report = new StringBuilder();
            int failures = 0;

            void Check(bool ok, string what)
            {
                report.AppendLine((ok ? "    ✔ " : "    ✘ ") + what);
                if (!ok) failures++;
            }

            SimConfig config = BuildScoringConfig(-1);
            var so = new SerializedObject(config);
            SerializedProperty spot = so.FindProperty("spotFireEnabled");
            if (spot != null) spot.boolValue = false;   // 비화가 난수를 써서 두 격자를 갈라놓는다 — 끈다
            so.ApplyModifiedPropertiesWithoutUndo();

            report.AppendLine("[물 사다리] 단계 진압 검사 — 판을 안 돌린다");
            report.AppendLine($"  한 칸의 물(단위 = 셀당 살수량 {config.SprayWaterPerCell:F0}L): 낮음 {config.StepWaterUnits(FireIntensityGrade.Low):G} · " +
                              $"중간 {config.StepWaterUnits(FireIntensityGrade.Moderate):G} · 높음 {config.StepWaterUnits(FireIntensityGrade.High):G} · " +
                              $"극한 {config.StepWaterUnits(FireIntensityGrade.Extreme):G}");
            report.AppendLine();

            LadderMath(config, report, Check);
            LadderOnGrid(config, report, Check);
            LadderHeatOutput(config, report, Check);
            LadderNaturalDecay(config, report, Check);
            LadderDeterminism(config, report, Check);
            LadderDropWetting(config, report, Check);
            LadderFixedWing(config, report, Check);

            Object.DestroyImmediate(config);

            report.AppendLine();
            report.AppendLine(failures == 0 ? "[물 사다리] ▶ 통과" : $"[물 사다리] ✘ {failures}건 실패");
            if (failures == 0) Debug.Log(report.ToString());
            else Debug.LogError(report.ToString());

            if (failures > 0 && Application.isBatchMode) EditorApplication.Exit(1);
        }

        // ── A 수식 ────────────────────────────────────────────────────────────────────────
        private static void LadderMath(SimConfig config, StringBuilder report, System.Action<bool, string> check)
        {
            report.AppendLine("── A 수식 — 자연 강도별 사다리 ──");
            report.AppendLine("  자연 강도   등급        끄는 데 총(L)   한 단계 내리는 데(L)   물 600L 뒤              물 1200L 뒤             물 2400L 뒤");

            float unit = config.SprayWaterPerCell;
            float[] naturals = { 100f, 450f, 1000f, 2900f, 3500f, 6900f, 7001f, 8000f, 12000f, 20000f, 40000f };

            foreach (float natural in naturals)
            {
                FireIntensityGrade grade = config.GradeOf(natural);
                float total = config.LadderUnitsFor(natural);
                float stepLitres = LitresToLeaveGrade(config, natural, grade) ;
                string Row(float litres)
                {
                    float i = config.WaterLoweredIntensity(natural, litres / unit);
                    return $"{i,7:F0} ({FireIntensityNames.Of(config.GradeOf(i))})";
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,8:F0}   {1,-8}   {2,12:F0}   {3,18:F0}     {4,-20} {5,-20} {6,-20}",
                    natural, FireIntensityNames.Of(grade), total * unit, stepLitres, Row(600f), Row(1200f), Row(2400f)));
            }

            report.AppendLine();
            bool identity = true, monotone = true, endsAtZero = true, gradeNeverRises = true, visitsAll = true;

            foreach (float natural in naturals)
            {
                identity &= config.WaterLoweredIntensity(natural, 0f) == natural;

                float total = config.LadderUnitsFor(natural);
                float previous = natural;
                FireIntensityGrade previousGrade = config.GradeOf(natural);
                var seen = new bool[4];
                seen[(int)previousGrade] = true;

                for (float s = 0f; s <= total + 2f; s += 0.01f)
                {
                    float i = config.WaterLoweredIntensity(natural, s);
                    if (i > previous + 1e-3f) monotone = false;
                    previous = i;

                    if (i > 0f)
                    {
                        FireIntensityGrade g = config.GradeOf(i);
                        if (g > previousGrade) gradeNeverRises = false;
                        previousGrade = g;
                        seen[(int)g] = true;
                    }

                    if (s >= total && i != 0f) endsAtZero = false;
                    if (s < total - 1e-3f && i <= 0f) endsAtZero = false;
                }

                // 극한 칸 꼭대기(자연 강도 14,000 이상)에서 시작하면 네 등급을 다 지난다.
                if (natural >= 2f * config.GradeThresholdExtreme)
                    for (int g = 0; g < 4; g++) visitsAll &= seen[g];
            }

            check(identity, "물 0이면 자연 강도 그대로 — 비트까지 같다");
            check(monotone, "물이 늘수록 강도는 줄기만 한다(오르는 곳이 없다)");
            check(gradeNeverRises, "물이 늘수록 등급은 내려가기만 한다 — 등급은 GradeOf 하나로 읽었다");
            check(endsAtZero, "사다리 총량에 닿는 순간 강도 0(꺼짐), 그 전에는 0이 아니다");
            check(visitsAll, "자연 강도 14,000 이상은 극한 → 높음 → 중간 → 낮음을 차례로 지난다");

            // 칸 비용이 표와 같은가 — 자연 강도 20,000(극한 칸 전액)에서 첫 도달 물을 센다.
            float natural0 = 20000f;
            float total0 = config.LadderUnitsFor(natural0);
            float StepAt(float threshold)
            {
                for (float s = 0f; s <= total0 + 1f; s += 0.001f)
                {
                    float i = config.WaterLoweredIntensity(natural0, s);
                    if (i < threshold) return s;
                }

                return -1f;
            }

            float low = config.StepWaterUnits(FireIntensityGrade.Low);
            float moderate = config.StepWaterUnits(FireIntensityGrade.Moderate);
            float high = config.StepWaterUnits(FireIntensityGrade.High);
            float extreme = config.StepWaterUnits(FireIntensityGrade.Extreme);

            float toHigh = StepAt(config.GradeThresholdExtreme);
            float toModerate = StepAt(config.GradeThresholdHigh);
            float toLow = StepAt(config.GradeThresholdModerate);

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  자연 강도 20,000에서 첫 도달(단위): 높음 {0:F3} · 중간 {1:F3} · 낮음 {2:F3} · 꺼짐 {3:F3}   (식: {4:F2} · {5:F2} · {6:F2} · {7:F2})",
                toHigh, toModerate, toLow, total0, extreme, extreme + high, extreme + high + moderate, extreme + high + moderate + low));

            check(Mathf.Abs(toHigh - extreme) < 0.01f, $"극한 → 높음 한 칸 = {extreme:G}단위({extreme * unit:F0}L)");
            check(Mathf.Abs((toModerate - toHigh) - high) < 0.01f, $"높음 → 중간 한 칸 = {high:G}단위({high * unit:F0}L)");
            check(Mathf.Abs((toLow - toModerate) - moderate) < 0.01f, $"중간 → 낮음 한 칸 = {moderate:G}단위({moderate * unit:F0}L)");
            check(Mathf.Abs((total0 - toLow) - low) < 0.01f, $"낮음 → 꺼짐 한 칸 = {low:G}단위({low * unit:F0}L)");
            check(extreme > high && high > moderate && moderate > low, "극한의 칸이 가장 크다");
            report.AppendLine();
        }

        /// <summary>자연 강도 natural의 불이 현재 등급 grade를 벗어나는(그 아래로 내려가는) 데 드는 물(L).</summary>
        private static float LitresToLeaveGrade(SimConfig config, float natural, FireIntensityGrade grade)
        {
            float threshold = grade switch
            {
                FireIntensityGrade.Extreme => config.GradeThresholdExtreme,
                FireIntensityGrade.High => config.GradeThresholdHigh,
                FireIntensityGrade.Moderate => config.GradeThresholdModerate,
                _ => 0f,
            };

            float total = config.LadderUnitsFor(natural);
            if (threshold <= 0f) return total * config.SprayWaterPerCell;   // 낮음을 벗어나는 것이 곧 꺼짐

            for (float s = 0f; s <= total + 0.5f; s += 0.005f)
                if (config.WaterLoweredIntensity(natural, s) < threshold) return s * config.SprayWaterPerCell;

            return total * config.SprayWaterPerCell;
        }

        // ── 격자 도우미 ───────────────────────────────────────────────────────────────────
        /// <summary>주변 3x3이 전부 안 탄 가연지인 셀 하나를 지도 가운데 근처에서 찾는다.</summary>
        private static bool FindLadderCell(FireGrid grid, out int fx, out int fy)
        {
            int cx = grid.Width / 2, cy = grid.Height / 2;
            for (int radius = 0; radius < grid.Width / 2 - 3; radius++)
            {
                for (int oy = -radius; oy <= radius; oy++)
                {
                    for (int ox = -radius; ox <= radius; ox++)
                    {
                        if (Mathf.Max(Mathf.Abs(ox), Mathf.Abs(oy)) != radius) continue;

                        int x = cx + ox, y = cy + oy;
                        bool ok = true;
                        for (int ny = -1; ny <= 1 && ok; ny++)
                        {
                            for (int nx = -1; nx <= 1 && ok; nx++)
                            {
                                Cell c = grid.GetCell(x + nx, y + ny);
                                ok = c.state == CellState.Unburnt && !c.isWater && FireGrid.IsCellFlammable(c);
                            }
                        }

                        if (!ok) continue;
                        fx = x; fy = y;
                        return true;
                    }
                }
            }

            fx = fy = -1;
            return false;
        }

        /// <summary>한 셀을 착화시켜 Burning으로 만들고 최대 강도를 정해 둔 값으로 바꾼다. 그 한 틱 뒤 상태다.</summary>
        private static FireGrid MakeLadderGrid(SimConfig config, float peak, out int x, out int y)
        {
            FireGrid grid = NewGrid(config);
            if (!FindLadderCell(grid, out x, out y)) return null;
            if (!grid.TryIgnite(x, y)) return null;

            grid.Tick(config.TickInterval);   // 착화 → 연소(진행도 0)
            grid.SetPeakIntensityForTest(x, y, peak);
            return grid;
        }

        // ── B 격자 ────────────────────────────────────────────────────────────────────────
        private static void LadderOnGrid(SimConfig config, StringBuilder report, System.Action<bool, string> check)
        {
            report.AppendLine("── B 격자 — 셀 하나에 100L씩 붓는다 (물 안 부은 사이에는 시간이 안 간다) ──");
            report.AppendLine("  최대 강도   시작 등급    첫 도달 물(L): 높음 / 중간 / 낮음 / 꺼짐      식에서 나온 값                         남은 물 질의 오차");

            const float Increment = 50f;
            float unit = config.SprayWaterPerCell;

            foreach (float peak in new[] { 20000f, 5000f, 1500f, 300f })
            {
                FireGrid grid = MakeLadderGrid(config, peak, out int x, out int y);
                if (grid == null) { check(false, $"최대 강도 {peak:F0}: 셀을 못 만들었다"); continue; }

                Cell start = grid.GetCell(x, y);
                float natural = grid.NaturalIntensity(start);
                float total = config.LadderUnitsFor(natural);
                FireIntensityGrade startGrade = config.GradeOf(grid.CurrentIntensity(start));

                float[] first = { -1f, -1f, -1f, -1f };   // 높음 / 중간 / 낮음 / 꺼짐
                float poured = 0f;
                float worstQueryError = 0f;
                FireIntensityGrade last = startGrade;
                bool gradeRose = false;

                for (int step = 0; step < 400 && grid.GetCell(x, y).state != CellState.Suppressed; step++)
                {
                    grid.ApplySuppressionWater(x, y, Increment);
                    poured += Increment;

                    Cell c = grid.GetCell(x, y);
                    float expectedRemaining = Mathf.Max(0f, total * unit - poured);
                    worstQueryError = Mathf.Max(worstQueryError, Mathf.Abs(grid.RemainingWaterLitresAt(x, y) - expectedRemaining));

                    if (c.state == CellState.Suppressed)
                    {
                        first[3] = poured;
                        break;
                    }

                    FireIntensityGrade g = config.GradeOf(grid.CurrentIntensity(c));
                    if (g > last) gradeRose = true;
                    if (g < last)
                    {
                        for (int level = (int)last - 1; level >= (int)g; level--)
                        {
                            int slot = level == 2 ? 0 : level == 1 ? 1 : 2;
                            if (first[slot] < 0f) first[slot] = poured;
                        }
                    }

                    last = g;
                }

                // 식에서 나온 기대값: 그 등급 경계를 처음 밑도는 물.
                float Expected(float threshold)
                {
                    for (float s = 0f; s <= total + 0.5f; s += 0.001f)
                        if (config.WaterLoweredIntensity(natural, s) < threshold) return s * unit;
                    return -1f;
                }

                float eHigh = natural >= config.GradeThresholdExtreme ? Expected(config.GradeThresholdExtreme) : -1f;
                float eModerate = natural >= config.GradeThresholdHigh ? Expected(config.GradeThresholdHigh) : -1f;
                float eLow = natural >= config.GradeThresholdModerate ? Expected(config.GradeThresholdModerate) : -1f;
                float eOut = total * unit;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,8:F0}   {1,-8}      {2,6:F0} / {3,6:F0} / {4,6:F0} / {5,6:F0}                {6,6:F0} / {7,6:F0} / {8,6:F0} / {9,6:F0}                {10:F2}L",
                    peak, FireIntensityNames.Of(startGrade), first[0], first[1], first[2], first[3],
                    eHigh, eModerate, eLow, eOut, worstQueryError));

                bool landed(float observed, float expected) =>
                    expected < 0f ? observed < 0f : observed >= expected - 1f && observed <= expected + Increment + 1f;

                check(landed(first[0], eHigh) && landed(first[1], eModerate) && landed(first[2], eLow) && landed(first[3], eOut),
                      $"최대 강도 {peak:F0}: 등급이 식과 같은 자리에서 내려가고 마지막에 꺼진다(오차 {Increment:F0}L 안)");
                check(!gradeRose, $"최대 강도 {peak:F0}: 붓는 동안 등급이 오른 적이 없다");
                check(worstQueryError < 1f, $"최대 강도 {peak:F0}: 남은 물 질의(RemainingWaterLitres)가 식과 같다 — HUD · 명령 문구 · 투하 계기가 읽는 값");

                Cell end = grid.GetCell(x, y);
                check(end.state == CellState.Suppressed && grid.CurrentIntensity(end) == 0f && grid.RemainingWaterLitresAt(x, y) == 0f,
                      $"최대 강도 {peak:F0}: 꺼진 셀은 강도 0 · 남은 물 0");
                check(grid.WaterHitCellsTotal == 1 && grid.GradeStepDownsTotal >= 1,
                      $"최대 강도 {peak:F0}: 커버리지 계기(물 맞은 셀 {grid.WaterHitCellsTotal} · 등급 내림 {grid.GradeStepDownsTotal})가 돈다");
            }

            report.AppendLine();
        }

        // ── C 열 출력 ─────────────────────────────────────────────────────────────────────
        private static void LadderHeatOutput(SimConfig config, StringBuilder report, System.Action<bool, string> check)
        {
            report.AppendLine("── C 열 출력 — 물 맞은 셀과 안 맞은 셀이 한 틱에 이웃으로 준 열 ──");

            const float Peak = 20000f;
            float unit = config.SprayWaterPerCell;

            foreach (float litres in new[] { 1000f, 3000f, 4000f })
            {
                FireGrid dry = MakeLadderGrid(config, Peak, out int x, out int y);
                FireGrid wet = MakeLadderGrid(config, Peak, out int x2, out int y2);
                if (dry == null || wet == null || x != x2 || y != y2) { check(false, "두 격자를 같은 자리에 못 만들었다"); continue; }

                wet.ApplySuppressionWater(x, y, litres);
                float natural = wet.NaturalIntensity(wet.GetCell(x, y));
                float lowered = wet.CurrentIntensity(wet.GetCell(x, y));
                float expectedRatio = natural > 0f ? lowered / natural : 0f;

                double dryBefore = dry.HeatDeliveredTotal, wetBefore = wet.HeatDeliveredTotal;
                dry.Tick(config.TickInterval);
                wet.Tick(config.TickInterval);
                double dryDelta = dry.HeatDeliveredTotal - dryBefore;
                double wetDelta = wet.HeatDeliveredTotal - wetBefore;
                double ratio = dryDelta > 0.0 ? wetDelta / dryDelta : -1.0;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  물 {0,5:F0}L → 강도 {1,6:F0} → {2,6:F0} kW/m ({3}) · 이웃에 준 열 {4:F3} 대 {5:F3} = {6:P1}  (기대 {7:P1})",
                    litres, natural, lowered, FireIntensityNames.Of(config.GradeOf(lowered)), dryDelta, wetDelta, ratio, expectedRatio));

                check(dryDelta > 0.0 && Mathf.Abs((float)ratio - expectedRatio) < 0.01f,
                      $"물 {litres:F0}L: 이웃에 주는 열이 강도 비율({expectedRatio:P0})만큼 줄었다 — 등급만 내려가고 번지는 힘이 그대로가 아니다");
            }

            // 물 0은 비율 1 — 결과가 안 바뀐다.
            FireGrid a = MakeLadderGrid(config, Peak, out int ax, out int ay);
            FireGrid b = MakeLadderGrid(config, Peak, out _, out _);
            if (a != null && b != null)
            {
                a.Tick(config.TickInterval);
                b.Tick(config.TickInterval);
                check(a.HeatDeliveredTotal == b.HeatDeliveredTotal, "물을 안 맞은 두 셀이 이웃에 준 열이 비트까지 같다");
            }

            report.AppendLine();
        }

        // ── D 자연 감쇠 ───────────────────────────────────────────────────────────────────
        private static void LadderNaturalDecay(SimConfig config, StringBuilder report, System.Action<bool, string> check)
        {
            report.AppendLine("── D 자연 감쇠 — 물을 거의 다 채운 뒤 더 안 부어도 꺼지나 ──");

            const float Peak = 6000f;
            FireGrid grid = MakeLadderGrid(config, Peak, out int x, out int y);
            if (grid == null) { check(false, "셀을 못 만들었다"); return; }

            float unit = config.SprayWaterPerCell;
            float natural = grid.NaturalIntensity(grid.GetCell(x, y));
            float total = config.LadderUnitsFor(natural);
            float litres = total * unit * 0.97f;
            grid.ApplySuppressionWater(x, y, litres);

            Cell afterWater = grid.GetCell(x, y);
            bool burningAfterWater = afterWater.state == CellState.Burning;
            float intensityAfterWater = grid.CurrentIntensity(afterWater);

            float step = config.TickInterval;
            float seconds = 0f;
            bool zombie = false;
            CellState state = afterWater.state;
            for (int tick = 0; tick < 6000 && state == CellState.Burning; tick++)
            {
                grid.Tick(step);
                seconds += step;

                Cell c = grid.GetCell(x, y);
                state = c.state;
                if (state == CellState.Burning && grid.CurrentIntensity(c) <= 0f) zombie = true;
            }

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  최대 강도 {0:F0} · 총 {1:F0}L의 {2:P0}({3:F0}L)를 붓고 멈춤 → 강도 {4:F0} kW/m ({5}) · 이후 {6:F1}초 뒤 상태 {7}",
                Peak, total * unit, 0.97f, litres, intensityAfterWater, FireIntensityNames.Of(config.GradeOf(intensityAfterWater)), seconds, state));

            check(burningAfterWater, "총량의 97%에서는 아직 안 꺼졌다(연소 그대로)");
            check(state == CellState.Suppressed, "물이 더 안 와도 불이 스스로 약해지면 쌓인 물이 마지막 칸을 채워 진화됨이 된다");
            check(!zombie, "강도 0인 채 타는 셀이 한 틱도 없었다");
            report.AppendLine();
        }

        // ── F 항공 투하 둘레 적심 ─────────────────────────────────────────────────────────
        private static void LadderDropWetting(SimConfig config, StringBuilder report, System.Action<bool, string> check)
        {
            report.AppendLine("── F 항공 투하 — 불에 물을 붓고 둘레 안 탄 셀을 적신다 ──");

            FireGrid grid = MakeLadderGrid(config, 20000f, out int x, out int y);
            if (grid == null) { check(false, "셀을 못 만들었다"); return; }

            float radius = config.AerialDropRadiusCells;
            float gain = config.SprayMoistureGain;
            int box = Mathf.CeilToInt(radius) + 1;

            float[,] before = new float[2 * box + 1, 2 * box + 1];
            for (int dy = -box; dy <= box; dy++)
                for (int dx = -box; dx <= box; dx++)
                    before[dx + box, dy + box] = grid.MoistureAt(x + dx, y + dy);

            int workBefore = grid.WettedCount;
            int returned = grid.DropWater(new Vector2(x + 0.5f, y + 0.5f), radius, 900f);

            int inside = 0, insideWet = 0, outside = 0, outsideChanged = 0, wrongAmount = 0;
            for (int dy = -box; dy <= box; dy++)
            {
                for (int dx = -box; dx <= box; dx++)
                {
                    if (dx == 0 && dy == 0) continue;

                    Cell c = grid.GetCell(x + dx, y + dy);
                    float delta = grid.MoistureAt(x + dx, y + dy) - before[dx + box, dy + box];
                    bool inDisc = dx * dx + dy * dy <= radius * radius;
                    bool dry = c.state == CellState.Unburnt && FireGrid.IsCellFlammable(c);

                    if (inDisc && dry)
                    {
                        inside++;
                        float expected = Mathf.Min(gain, 100f - before[dx + box, dy + box]);
                        if (delta > 0f) insideWet++;
                        if (Mathf.Abs(delta - expected) > 0.01f) wrongAmount++;
                    }
                    else if (!inDisc)
                    {
                        outside++;
                        if (Mathf.Abs(delta) > 1e-6f) outsideChanged++;
                    }
                }
            }

            report.AppendLine($"  900L를 반경 {radius:F0}셀에 투하 → 반환 {returned} · 반경 안 안 탄 가연 셀 {inside}개 중 {insideWet}개가 젖음 (수분 +{gain:F0}) · 반경 밖 {outside}칸 중 변한 것 {outsideChanged}");

            check(returned > 0 && grid.GetCell(x, y).suppression > 0f, "불 셀이 단계 진압의 물을 받았다");
            check(inside > 0 && insideWet == inside && wrongAmount == 0, "반경 안 안 탄 가연 셀이 전부 기존 살수 수분 값만큼 젖었다");
            check(outsideChanged == 0, "반경 밖은 안 젖었다");
            check(grid.WettedCount == workBefore, "예방 살수 작업량(WettedCount)은 안 올랐다 — 점수 기여도 규칙은 안 바꾼다");

            // 불이 없는 곳에 떨어지면 붓지 않고 0을 돌려준다(항공기가 다시 겨누는 약속).
            FireGrid quiet = NewGrid(config);
            float quietBefore = quiet.MoistureAt(10, 10);
            int none = quiet.DropWater(new Vector2(10.5f, 10.5f), radius, 900f);
            check(none == 0 && Mathf.Abs(quiet.MoistureAt(10, 10) - quietBefore) < 1e-6f, "불이 없는 곳 투하는 0을 돌려주고 아무것도 안 적신다");
            report.AppendLine();
        }

        private static void LadderFixedWing(SimConfig config, StringBuilder report, System.Action<bool, string> check)
        {
            report.AppendLine("── G 대형 공중급수기 — 물 띠 방향과 선회 대기 ──");
            FireGrid grid = MakeLadderGrid(config, 20000f, out int x, out int y);
            if (grid == null) { check(false, "셀을 못 만들었다"); return; }

            grid.ApplyWater(x, y, 100f, config.SprayHeatReduction);
            float needed = grid.RemainingWaterLitresAt(x, y);
            var basePosition = new Vector2(10.5f, 10.5f);
            var tanker = new Aircraft(AircraftKind.Lat, basePosition, config);

            void FlyLine(Aircraft craft, Vector2Int[] line)
            {
                craft.OrderLine(line);
                for (int tick = 0; tick < 300 &&
                     craft.Activity is AircraftActivity.Outbound or AircraftActivity.Dropping; tick++)
                    craft.Tick(config.TickInterval, grid, config);
            }

            // 세로선 바로 왼쪽에 있는 불은 투하 방향이 동서로 고정되면 물을 못 받는다.
            FlyLine(tanker, new[] { new Vector2Int(x + 1, y - 1), new Vector2Int(x + 1, y) });
            Cell fire = grid.GetCell(x, y);
            float after = grid.RemainingWaterLitres(fire);
            float delivered = config.LatLitresPerCell / config.LatLineWidth;
            check(Mathf.Abs(needed - after - delivered) < 0.01f &&
                  Mathf.Abs(fire.suppression * config.SprayWaterPerCell - delivered) < 0.01f,
                  $"세로선 옆 연소 셀에 {delivered:F1}L가 실제 반영됨 ({needed:F1} → {after:F1}L 남음)");
            check(fire.moisture == 100f && fire.state == CellState.Burning && after > 0f,
                  "수분이 100이어도 진화에 필요한 물이 남으면 연소 중이다");
            check(grid.GetCell(x, y - 1).wetBlockSeconds > 0f && grid.GetCell(x - 1, y).wetBlockSeconds == 0f,
                  "예방 살수도 진행 방향 옆에 깔리고 띠 밖에는 깔리지 않는다");

            float load = tanker.Load;
            Vector2 dropEnd = tanker.Position;
            for (int tick = 0; tick < 20; tick++) tanker.Tick(config.TickInterval, grid, config);
            check(tanker.Activity == AircraftActivity.Loitering && !tanker.HasOrderTarget &&
                  tanker.Load == load && tanker.Position != dropEnd &&
                  grid.RemainingWaterLitresAt(x, y) == after,
                  "짧은 선 뒤 선회하면서 새 명령을 기다리고 추가 투하하지 않는다");

            int halfTankSteps = Mathf.FloorToInt(config.LatWater / (2f * config.LatLitresPerCell));
            var halfLine = new Vector2Int[halfTankSteps];
            for (int i = 0; i < halfLine.Length; i++) halfLine[i] = new Vector2Int(40 + i, 40);

            var halfTanker = new Aircraft(AircraftKind.Lat, basePosition, config);
            FlyLine(halfTanker, halfLine);
            check(halfTanker.Activity == AircraftActivity.Loitering && halfTanker.LoadFraction == 0.5f,
                  "정확히 절반이 남으면 선회한다");
            FlyLine(halfTanker, new[] { halfLine[0] });
            check(halfTanker.Activity == AircraftActivity.Returning &&
                  Mathf.Abs(halfTanker.Load - (0.5f * halfTanker.Capacity - config.LatLitresPerCell)) < 0.01f,
                  "선회 중 새 선을 받아 남은 물로 투하하고 절반 미만이면 복귀한다");

            tanker.OrderEmergencyRetreat(grid, config);
            check(tanker.Activity == AircraftActivity.Returning && !tanker.HasOrderTarget,
                  "선회 중 긴급 이탈 명령으로 즉시 기지에 복귀한다");
        }

        // ── E 결정성 ──────────────────────────────────────────────────────────────────────
        private static void LadderDeterminism(SimConfig config, StringBuilder report, System.Action<bool, string> check)
        {
            report.AppendLine("── E 결정성 — 물을 안 맞은 불 ──");

            FireGrid a = NewGrid(config), b = NewGrid(config);
            if (!FindLadderCell(a, out int x, out int y) || !a.TryIgnite(x, y) || !b.TryIgnite(x, y))
            {
                check(false, "셀을 못 만들었다");
                return;
            }

            float step = config.TickInterval;
            bool identicalAggregates = true, intensityEqualsNatural = true;
            long burningTicks = 0;

            for (int tick = 0; tick < 3000; tick++)
            {
                a.Tick(step);
                b.Tick(step);

                if (a.BurningCount != b.BurningCount || a.BurntCount != b.BurntCount ||
                    a.HeatDeliveredTotal != b.HeatDeliveredTotal) identicalAggregates = false;

                if (tick % 10 != 0 || a.BurningCount == 0) continue;
                for (int cy = 0; cy < a.Height; cy++)
                {
                    for (int cx = 0; cx < a.Width; cx++)
                    {
                        Cell c = a.GetCell(cx, cy);
                        if (c.state != CellState.Burning && c.state != CellState.Igniting) continue;
                        burningTicks++;
                        if (a.CurrentIntensity(c) != a.NaturalIntensity(c)) intensityEqualsNatural = false;
                    }
                }
            }

            bool cellsEqual = true;
            for (int cy = 0; cy < a.Height && cellsEqual; cy++)
            {
                for (int cx = 0; cx < a.Width; cx++)
                {
                    Cell p = a.GetCell(cx, cy), q = b.GetCell(cx, cy);
                    if (p.state != q.state || p.heat != q.heat || p.burnTimer != q.burnTimer || p.suppression != q.suppression ||
                        p.peakIntensity != q.peakIntensity || p.fuelAmount != q.fuelAmount || p.moisture != q.moisture)
                    {
                        cellsEqual = false;
                        break;
                    }
                }
            }

            report.AppendLine($"  3,000틱 · 끝에 연소 {a.BurningCount} · 소진 {a.BurntCount} · 연소 셀 읽기 {burningTicks:N0}회");
            check(intensityEqualsNatural, "물 안 맞은 연소 셀의 현재 강도는 자연 강도와 비트까지 같다 — 물 없는 불은 옛 규칙과 같다");
            check(identicalAggregates, "같은 격자 두 개를 3,000틱 돌린 집계(연소 · 소진 · 전달 열)가 매 틱 같다");
            check(cellsEqual, "끝난 뒤 40,000셀(상태 · 열 · 연소 타이머 · 물 · 강도 · 연료 · 수분)이 전부 같다");
            report.AppendLine();
        }
    }
}
