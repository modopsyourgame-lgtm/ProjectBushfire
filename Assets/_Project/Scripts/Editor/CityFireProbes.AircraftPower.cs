using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static partial class CityFireProbes
    {
        /// <summary>항공 물 효과(2026-12-25 · claude/aircraft-power) — 기종별 1회 투하가 등급마다 끄는 칸 · 낮추는 칸(배율 1 = 전 / 지금 = 후).</summary>
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Aircraft Drop Table")]
        public static void RunAircraftDropTable() => Run("항공기 1회 투하 표", CheckAircraftDropTable);

        /// <summary>같은 산불을 60게임분 — 아무도 없음 / 소방차 2 / 소방차 2 + 기종별 1대. 시드 5개의 탄 칸 가운데 값.</summary>
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Aircraft Wildfire Compare")]
        public static void RunAircraftWildfireCompare() => Run("산불 비교", CheckAircraftWildfireCompare);

        private static readonly FireIntensityGrade[] AllGrades = { FireIntensityGrade.Low, FireIntensityGrade.Moderate, FireIntensityGrade.High, FireIntensityGrade.Extreme };

        private struct DropTally { public int Cells, Out, Down; }

        /// <summary>등급 안에서 고르게 퍼진 세기의 불 위에 한 번(passes번) 투하한다. 헬기는 반경 2칸(13칸), 비행기는 곧은 20칸 × 폭 3.</summary>
        private static DropTally DropOnce(FireGrid grid, SimConfig config, AircraftKind kind, FireIntensityGrade grade, float multiplier, Vector2Int at, int passes)
        {
            const int Length = 20;
            grid.ResetForNextFire();
            bool heli = kind is AircraftKind.LightHeli or AircraftKind.MediumHeli;
            var cells = new List<Vector2Int>();
            if (heli)
            {
                for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) if (x * x + y * y <= 4) cells.Add(at + new Vector2Int(x, y));
            }
            else for (int x = 0; x < Length; x++) for (int y = -1; y <= 1; y++) cells.Add(at + new Vector2Int(x, y));

            (float lo, float hi) = grade switch
            {
                FireIntensityGrade.Low => (0f, config.GradeThresholdModerate),
                FireIntensityGrade.Moderate => (config.GradeThresholdModerate, config.GradeThresholdHigh),
                FireIntensityGrade.High => (config.GradeThresholdHigh, config.GradeThresholdExtreme),
                _ => (config.GradeThresholdExtreme, config.GradeThresholdExtreme * 2f),
            };
            foreach (Vector2Int c in cells) grid.TryIgnite(c.x, c.y);
            var order = Enumerable.Range(0, cells.Count).OrderBy(i => (i * 7) % cells.Count).ToList();   // 세기를 자리에 섞는다
            for (int i = 0; i < cells.Count; i++) grid.SetPeakIntensityForTest(cells[i].x, cells[i].y, lo + (hi - lo) * (order[i] + .5f) / cells.Count);

            float tank = kind switch { AircraftKind.LightHeli => config.LightHeliWater, AircraftKind.MediumHeli => config.MediumHeliWater, _ => config.LatLitresPerCell };
            for (int p = 0; p < passes; p++)
            {
                if (heli) grid.DropWater(at + Vector2.one * .5f, config.AerialDropRadiusCells, tank, multiplier);
                else for (int x = 0; x < Length; x++)
                    grid.DropWaterLineCell(at + new Vector2Int(x, 0), Vector2.right, config.LatLineWidth, tank, config.LatMoistureGain, config.LatWetBlockSeconds, multiplier);
            }
            var tally = new DropTally { Cells = cells.Count };
            for (int i = 0; i < cells.Count; i++)
            {
                Cell cell = grid.GetCell(cells[i].x, cells[i].y);
                float natural = lo + (hi - lo) * (order[i] + .5f) / cells.Count;
                if (cell.state == CellState.Suppressed) tally.Out++;
                else if (config.GradeOf(config.WaterLoweredIntensity(natural, cell.suppression)) < grade) tally.Down++;
            }
            return tally;
        }

        private static Vector2Int ForestStrip(FireGrid grid, SimConfig config)
        {
            for (int y = 6; y < grid.Height - 6; y++)
                for (int x = 6; x < grid.Width - 30; x++)
                {
                    bool ok = true;
                    for (int oy = -2; oy <= 2 && ok; oy++)
                        for (int ox = -2; ox <= 22 && ok; ox++)
                            ok = grid.GetCell(x + ox, y + oy).fuel is { Flammable: true } && grid.Buildings.AtCell(x + ox, y + oy) == null && !grid.IsRoad(x + ox, y + oy) && !grid.IsWater(x + ox, y + oy);
                    if (ok) return new Vector2Int(x, y);
                }
            throw new InvalidOperationException("숲 띠를 찾지 못했다");
        }

        private static bool CheckAircraftDropTable(StringBuilder report)
        {
            using var h = new AircraftHarness();
            SimConfig config = h.Config;
            Vector2Int at = ForestStrip(h.Grid, config) + new Vector2Int(2, 0);
            var after = new Dictionary<(AircraftKind, FireIntensityGrade), DropTally>();
            report.AppendLine("  기종 | 배율 | 등급 | 물 맞은 칸 | 전: 끔 / 한 단계 이상 낮춤 | 후: 끔 / 한 단계 이상 낮춤   (비행기는 그은 선 20칸 × 폭 3 — 탱크 하나로 대형 공중급수기 60칸 · 스쿠퍼 24칸을 긋는다)");
            foreach (AircraftKind kind in SoldAircraft)
                foreach (FireIntensityGrade grade in AllGrades)
                {
                    DropTally was = DropOnce(h.Grid, config, kind, grade, 1f, at, 1), now = DropOnce(h.Grid, config, kind, grade, config.AirFireWaterMultiplier(kind), at, 1);
                    after[(kind, grade)] = now;
                    report.AppendLine($"  {AirName(kind)} | ×{config.AirFireWaterMultiplier(kind):0.##} | {FireIntensityNames.Of(grade)} | {now.Cells} | {was.Out} / {was.Down} | {now.Out} / {now.Down}");
                }
            DropTally twice = DropOnce(h.Grid, config, AircraftKind.Lat, FireIntensityGrade.Extreme, config.AirFireWaterMultiplier(AircraftKind.Lat), at, 2);
            report.AppendLine($"  대형 공중급수기 두 번 · 극한 {twice.Cells}칸 — 끔 {twice.Out} · 낮춤 {twice.Down}");
            h.Grid.ResetForNextFire();

            bool ok = true;
            DropTally T(AircraftKind k, FireIntensityGrade g) => after[(k, g)];
            const FireIntensityGrade M = FireIntensityGrade.Moderate, H = FireIntensityGrade.High, L = FireIntensityGrade.Low;
            ok &= Expect(report, T(AircraftKind.LightHeli, M).Out is >= 4 and <= 7, $"경헬기 1회 — 중간 불 약 5칸 끔(지금 {T(AircraftKind.LightHeli, M).Out})");
            ok &= Expect(report, T(AircraftKind.MediumHeli, M).Out >= 10, $"중형 헬기 1회 — 중간 불 10칸 이상 끔(지금 {T(AircraftKind.MediumHeli, M).Out})");
            ok &= Expect(report, T(AircraftKind.Lat, L).Out == 60 && T(AircraftKind.Lat, M).Out == 60, "대형 공중급수기 1회 — 선 위의 중간 이하 불을 모두 끔");
            ok &= Expect(report, T(AircraftKind.Lat, H).Out + T(AircraftKind.Lat, H).Down == 60, $"대형 공중급수기 1회 — 높음 불을 한 단계 낮춤(지금 {T(AircraftKind.Lat, H).Out + T(AircraftKind.Lat, H).Down}/60)");
            ok &= Expect(report, twice.Out + twice.Down == 60, $"대형 공중급수기 2회 — 극한 불을 한 단계 낮춤(지금 {twice.Out + twice.Down}/60)");
            ok &= Expect(report, T(AircraftKind.Scooper, L).Out + T(AircraftKind.Scooper, M).Out >= 108, $"스쿠퍼 1회 — 선 위의 중간 이하 불을 거의 끔(지금 {T(AircraftKind.Scooper, L).Out + T(AircraftKind.Scooper, M).Out}/120)");

            // 낮은 건물 불
            Building low = h.Fires.All.First(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low);
            foreach ((AircraftKind kind, float want) in new[] { (AircraftKind.LightHeli, 25f), (AircraftKind.MediumHeli, 50f) })
            {
                h.Fires.IgniteForTest(low);
                h.Fires.SetIntensityForTest(low, 90f);
                h.Grid.DropWater(low.Center, config.AerialDropRadiusCells, 900f, config.AirFireWaterMultiplier(kind), config.AirBuildingDropReduction(kind));
                ok &= Expect(report, Mathf.Abs(90f - low.Intensity - want) < .01f, $"{AirName(kind)} 1회 — 낮은 건물 불 −{90f - low.Intensity:F0}");
            }
            h.Fires.SetIntensityForTest(low, 0f);

            // 속도 — 도로 위 소방차(업그레이드 없음)보다 느리지 않다
            float toReal = config.CellSizeMeters * config.PlaybackRate, truck = config.TruckSpeedCellsPerSecond * 2.5f;
            foreach (AircraftKind kind in SoldAircraft)
                ok &= Expect(report, config.AircraftSpeedFor(kind) >= truck, $"{AirName(kind)} 1배속 초속 {config.AircraftSpeedFor(kind) * toReal:F0}m ≥ 도로 위 소방차 {truck * toReal:F0}m");
            return ok;
        }

        private sealed class WildfireRun { public int Burned, StillBurning, FirstPassBefore, FirstPassOut, CellsOut, Passes; public float OutMinute = -1f, FirstPassMinute = -1f; public string Grades; }

        private static WildfireRun FightWildfire(int seed, bool trucks, AircraftKind? kind, float multiplier = -1f, bool attended = true)
        {
            using var h = new AircraftHarness(seed);
            SimConfig config = h.Config;
            if (multiplier >= 0f && kind is AircraftKind tuned) SetMultiplier(config, tuned, multiplier);
            FireGrid grid = h.Grid;
            Aircraft craft = kind is AircraftKind k ? h.Buy(k) : null;
            var rng = new System.Random(seed * 31 + 5);
            Vector2Int fire = WildfireNearRoad(h, rng);
            for (int dx = -2; dx <= 2; dx++) for (int dy = -1; dy <= 1; dy++) grid.TryIgnite(fire.x + dx, fire.y + dy);

            var run = new WildfireRun();
            float dt = config.TickInterval, minutesPerTick = dt * config.FireTimeScale / 60f;
            int ticks = Mathf.RoundToInt(60f / minutesPerTick), warm = Mathf.RoundToInt(5f / minutesPerTick), every = Mathf.RoundToInt(5f / minutesPerTick);
            int serial = 0, aimed = -1;
            for (int i = 0; i < ticks; i++)
            {
                grid.Tick(dt);
                if (i < warm) continue;                                   // 처음 5게임분은 신고 · 출동 전 — 모든 조건이 같다
                if (i == warm) run.Grades = GradeCounts(grid, config);
                if ((i - warm) % every == 0 && grid.BurningCount > 0)     // 5게임분(1배속 약 38초)마다 다시 본다
                {
                    if (trucks)
                        for (int t = 0; t < 2; t++)
                        {
                            FireTruck truck = h.Units.Trucks[t];
                            if (grid.TryFindBurningNear(truck.Position, 400f, out Vector2Int near)) { h.Units.SelectOnly(truck); h.Units.CommandAt(grid, near, true); }
                        }
                    if (craft is { UsesLine: false } && !craft.HasOrderTarget && grid.TryFindBurningNear(craft.Position, 400f, out Vector2Int target)) { h.Units.SelectOnly(craft); h.Units.CommandAt(grid, target, true); }
                    if (craft is { UsesLine: true } && (craft.IsScooper || craft.Activity is AircraftActivity.Idle or AircraftActivity.Loitering) && !(craft.IsScooper && craft.Activity == AircraftActivity.Dropping) &&
                        BestLine(grid, craft.IsScooper ? 24 : 60) is { Count: > 1 } line) { h.Units.SelectOnly(craft); h.Units.CommandAerialLine(grid, line, out _); }
                }
                // 사람이 봐 주는 헬기 — 물을 채워 떠날 때마다 불이 번지는 가장자리로 다시 찍는다(급수 중에 찍으면 덜 채우고 떠난다).
                if (attended && craft is { UsesLine: false, Activity: AircraftActivity.Outbound } && aimed != craft.DropSerial && BestFrontCell(grid, config) is Vector2Int front)
                {
                    aimed = craft.DropSerial;
                    h.Units.SelectOnly(craft);
                    h.Units.CommandAt(grid, front, true);
                }
                int before = grid.BurningCount;
                h.Units.Tick(dt, grid);
                if (craft != null && craft.LastAirResult.Serial != serial)
                {
                    serial = craft.LastAirResult.Serial;
                    run.Passes++;
                    if (run.Passes == 1) { run.FirstPassBefore = before; run.FirstPassOut = craft.LastAirResult.Out; run.FirstPassMinute = i * minutesPerTick; }
                }
                if (grid.BurningCount == 0 && run.OutMinute < 0f) { run.OutMinute = i * minutesPerTick; break; }
            }
            grid.Tick(dt);
            for (int y = 0; y < grid.Height; y++) for (int x = 0; x < grid.Width; x++)
            {
                CellState s = grid.GetCell(x, y).state;
                if (s != CellState.Unburnt) run.Burned++;
                if (s is CellState.Burning or CellState.Igniting) run.StillBurning++;
            }
            run.CellsOut = craft?.WildfireCellsOut ?? 0;
            return run;
        }

        private static string GradeCounts(FireGrid grid, SimConfig config)
        {
            var n = new int[4];
            for (int y = 0; y < grid.Height; y++) for (int x = 0; x < grid.Width; x++)
                if (grid.GetCell(x, y).state is CellState.Burning or CellState.Igniting) n[(int)grid.GradeAt(x, y)]++;
            return $"낮음 {n[0]} · 중간 {n[1]} · 높음 {n[2]} · 극한 {n[3]}";
        }

        /// <summary>도시 밖 숲 · 도로에서 4~8칸(소방차 물이 닿는다).</summary>
        private static Vector2Int WildfireNearRoad(AircraftHarness h, System.Random rng)
        {
            for (int guard = 0; guard < 200000; guard++)
            {
                int x = rng.Next(16, h.Grid.Width - 16), y = rng.Next(16, h.Grid.Height - 16);
                if (h.City.NearCity(x, y, 12f)) continue;
                bool forest = true;
                for (int k = -4; k <= 4 && forest; k++) forest = h.Grid.GetCell(x + k, y).fuel is { Flammable: true, FuelAmount: >= 8f };
                if (!forest) continue;
                float road = float.MaxValue;
                for (int oy = -9; oy <= 9; oy++) for (int ox = -9; ox <= 9; ox++) if (h.Grid.IsRoad(x + ox, y + oy)) road = Mathf.Min(road, Mathf.Sqrt(ox * ox + oy * oy));
                if (road is >= 4f and <= 8f) return new Vector2Int(x, y);
            }
            throw new InvalidOperationException("산불 자리를 찾지 못했다");
        }

        /// <summary>투하 반경 안에 「안 탄 숲과 맞닿은 불」이 가장 많은 타는 칸.</summary>
        private static Vector2Int? BestFrontCell(FireGrid grid, SimConfig config)
        {
            var front = new HashSet<Vector2Int>();
            for (int y = 1; y < grid.Height - 1; y++) for (int x = 1; x < grid.Width - 1; x++)
            {
                if (grid.GetCell(x, y).state is not (CellState.Burning or CellState.Igniting)) continue;
                for (int k = 0; k < 9; k++)
                    if (grid.GetCell(x + k % 3 - 1, y + k / 3 - 1) is { state: CellState.Unburnt, fuel: { Flammable: true } }) { front.Add(new Vector2Int(x, y)); break; }
            }
            Vector2Int? best = null;
            int bestScore = 0, r = Mathf.CeilToInt(config.AerialDropRadiusCells);
            foreach (Vector2Int c in front)
            {
                int score = 0;
                for (int oy = -r; oy <= r; oy++) for (int ox = -r; ox <= r; ox++)
                    if (ox * ox + oy * oy <= r * r && front.Contains(c + new Vector2Int(ox, oy))) score++;
                if (score > bestScore) { bestScore = score; best = c; }
            }
            return best;
        }

        /// <summary>사람이 긋듯 — 여덟 방향 가운데 폭 3 안에 타는 칸이 가장 많이 드는 선. 불이 있는 구간만 남긴다(앞뒤 1칸).</summary>
        private static List<Vector2Int> BestLine(FireGrid grid, int length)
        {
            var burning = new List<Vector2Int>();
            for (int y = 0; y < grid.Height; y++) for (int x = 0; x < grid.Width; x++)
                if (grid.GetCell(x, y).state is CellState.Burning or CellState.Igniting) burning.Add(new Vector2Int(x, y));
            if (burning.Count == 0) return null;
            bool Hot(int x, int y) => grid.InBounds(x, y) && grid.GetCell(x, y).state is CellState.Burning or CellState.Igniting;
            List<Vector2Int> best = null;
            int bestScore = 0, step = Mathf.Max(1, burning.Count / 60);
            for (int d = 0; d < 8; d++)
            {
                float a = d * Mathf.PI / 8f;
                Vector2 dir = new(Mathf.Cos(a), Mathf.Sin(a)), side = new(-dir.y, dir.x);
                for (int b = 0; b < burning.Count; b += step)
                {
                    var line = new List<Vector2Int>();
                    int score = 0, first = -1, last = -1;
                    for (float s = -length * .5f; s <= length * .5f; s += .5f)
                    {
                        Vector2Int c = Vector2Int.FloorToInt(burning[b] + Vector2.one * .5f + dir * s);
                        if (!grid.InBounds(c.x, c.y) || line.Count > 0 && line[^1] == c) continue;
                        if (line.Count >= length) break;
                        line.Add(c);
                        int hot = 0;
                        for (int w = -1; w <= 1; w++) if (Hot(c.x + Mathf.RoundToInt(side.x * w), c.y + Mathf.RoundToInt(side.y * w))) hot++;
                        if (hot > 0) { if (first < 0) first = line.Count - 1; last = line.Count - 1; }
                        score += hot;
                    }
                    if (score <= bestScore) continue;
                    bestScore = score;
                    first = Mathf.Max(0, first - 1);
                    best = line.GetRange(first, Mathf.Min(line.Count, last + 2) - first);
                }
            }
            return best;
        }

        private static void SetMultiplier(SimConfig config, AircraftKind kind, float value)
        {
            string field = kind switch { AircraftKind.LightHeli => "lightHeli", AircraftKind.MediumHeli => "mediumHeli", AircraftKind.Lat => "lat", _ => "scooper" } + "FireWaterMultiplier";
            typeof(SimConfig).GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(config, value);
        }

        /// <summary>배율 고르기 — 환경변수 AIR_SWEEP=「LightHeli:6,8;MediumHeli:6,8」. 판정은 없다. 끝나면 애셋 값으로 되돌린다.</summary>
        public static void RunAircraftMultiplierSweep() => Run("항공 배율 훑기", report =>
        {
            SimConfig asset = Assets().config;
            foreach (string part in (Environment.GetEnvironmentVariable("AIR_SWEEP") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = part.Split(':');
                var kind = (AircraftKind)Enum.Parse(typeof(AircraftKind), kv[0]);
                float saved = asset.AirFireWaterMultiplier(kind);
                foreach (string v in kv[1].Split(','))
                {
                    float m = float.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
                    var runs = CompareSeeds.Select(s => FightWildfire(s, true, kind, m)).ToList();
                    report.AppendLine($"  {AirName(kind)} ×{m:0.##} — 탄 칸 가운데 {runs.Select(r => r.Burned).OrderBy(n => n).ElementAt(2)}({string.Join(" · ", runs.Select(r => r.Burned))}) · 끈 칸 {string.Join(" · ", runs.Select(r => r.CellsOut))}");
                }
                SetMultiplier(asset, kind, saved);
            }
            return true;
        });

        private static readonly int[] CompareSeeds = { 12345, 101, 202, 303, 404 };

        private static bool CheckAircraftWildfireCompare(StringBuilder report)
        {
            int[] seeds = CompareSeeds;
            var arms = new List<(string name, bool trucks, AircraftKind? kind, bool attended)> { ("아무도 없음", false, null, true), ("소방차 2대", true, null, true) };
            string pick = Environment.GetEnvironmentVariable("AIR_ARM");   // 나눠 돌릴 때 한 기종만
            foreach (AircraftKind kind in SoldAircraft) if (string.IsNullOrEmpty(pick) || pick == kind.ToString()) arms.Add(($"소방차 2대 + {AirName(kind)}", true, kind, true));
            foreach (AircraftKind kind in new[] { AircraftKind.LightHeli, AircraftKind.MediumHeli }) if (string.IsNullOrEmpty(pick)) arms.Add(($"소방차 2대 + {AirName(kind)}(처음 한 번만 찍고 놔둠 · 참고)", true, kind, false));
            var median = new List<float>();
            bool ok = true;
            foreach (var arm in arms)
            {
                var runs = seeds.Select(s => FightWildfire(s, arm.trucks, arm.kind, attended: arm.attended)).ToList();
                float mid = runs.Select(r => (float)r.Burned).OrderBy(v => v).ElementAt(2);
                median.Add(mid);
                report.AppendLine($"  {arm.name} — 탄 칸 가운데 {mid:F0}(시드별 {string.Join(" · ", runs.Select(r => r.Burned))}) · 60분 뒤 타는 칸 {string.Join(" · ", runs.Select(r => r.StillBurning))} · 다 꺼진 때(분) {string.Join(" · ", runs.Select(r => r.OutMinute < 0f ? "-" : r.OutMinute.ToString("F0")))}");
                if (arm.name == "아무도 없음") report.AppendLine($"      출동 때 불: {string.Join(" / ", runs.Select(r => r.Grades))}");
                if (arm.kind == null) continue;
                report.AppendLine($"      항공기가 끈 칸 {string.Join(" · ", runs.Select(r => r.CellsOut))} · 투하 {string.Join(" · ", runs.Select(r => r.Passes))}회 · 첫 투하 {string.Join(" · ", runs.Select(r => $"{r.FirstPassMinute:F0}분에 {r.FirstPassBefore}칸 중 {r.FirstPassOut}칸 끔"))}");
                if (arm.kind == AircraftKind.Lat)
                    ok &= Expect(report, runs.All(r => r.FirstPassOut < r.FirstPassBefore * .8f), "대형 공중급수기 1회로 산불이 통째로 꺼지지 않는다(첫 투하에 80% 미만)");
                float less = 1f - mid / Mathf.Max(1f, median[1]);
                if (!arm.attended) report.AppendLine($"      소방차 2대만보다 {less * 100f:F0}% 적다");
                else ok &= Expect(report, less >= .3f, $"{arm.name} — 소방차 2대만보다 탄 칸 {less * 100f:F0}% 적다(목표 30% 이상)");
            }
            return ok;
        }
    }
}
