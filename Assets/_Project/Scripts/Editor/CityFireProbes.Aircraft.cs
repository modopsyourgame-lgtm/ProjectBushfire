using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 항공기 점검(2026-12-25 · claude/aircraft-check) — 스포캔 도시 지도(시드 12345)에서 기지 · 물 푸기 · 투하 · 비행 높이를 잰다.
    /// 「점검」은 값만 적고(고치기 전 · 뒤를 같은 도구로 대 본다), 「무작위 출동」이 통과 · 실패를 낸다.
    /// </summary>
    public static partial class CityFireProbes
    {
        private static readonly AircraftKind[] SoldAircraft = { AircraftKind.LightHeli, AircraftKind.MediumHeli, AircraftKind.Lat, AircraftKind.Scooper };

        private static string AirName(AircraftKind kind) => kind switch
        {
            AircraftKind.LightHeli => "경헬기", AircraftKind.MediumHeli => "중형 헬기", AircraftKind.Lat => "대형 공중급수기", AircraftKind.Scooper => "스쿠퍼", _ => "SEAT",
        };

        [MenuItem("Tools/ProjectBushfire/City Fire/Audit Aircraft (OSM)")]
        public static void RunAircraftAudit() => Run("항공기 점검", CheckAircraftAudit);

        private static bool CheckAircraftAudit(StringBuilder report)
        {
            using var h = new AircraftHarness();
            float cell = h.Config.CellSizeMeters;

            // ── A 기지 ──
            report.AppendLine("  [A] 기지 — 이름 | 자리 | 산 것 | 건물 겹침 | 도로 · 물 | 철길 최단(m) | 주차장 | 나무 칸 | 둘레 60m 최고 지붕(m)");
            foreach (FireStation site in h.Session.AirSites)
            {
                int buildings = 0, wet = 0, lots = 0, trees = 0;
                float rail = float.PositiveInfinity;
                foreach (Vector2Int c in site.AirFootprint.allPositionsWithin)
                {
                    if (h.Fires.AtCell(c.x, c.y) != null) buildings++;
                    if (h.Grid.IsRoad(c.x, c.y) || h.Grid.IsWater(c.x, c.y)) wet++;
                    if (h.City.InParkingLot(new Vector2(c.x + .5f, c.y + .5f))) lots++;
                    if (!float.IsNegativeInfinity(h.TreeTopAt(c.x, c.y))) trees++;
                    for (int k = 0; k < 9; k++) rail = Mathf.Min(rail, h.City.RailDistanceMeters(new Vector2(c.x + k % 3 * .5f, c.y + k / 3 * .5f), cell));
                }
                // 겉면이 자리 안으로 넘어온 건물
                var rect = Rect.MinMaxRect(site.AirFootprint.xMin * cell, site.AirFootprint.yMin * cell, site.AirFootprint.xMax * cell, site.AirFootprint.yMax * cell);
                int over = 0;
                for (int y = site.AirFootprint.yMin - 3; y < site.AirFootprint.yMax + 3; y++)
                    for (int x = site.AirFootprint.xMin - 3; x < site.AirFootprint.xMax + 3; x++)
                        if (h.Fires.AtCell(x, y) is Building b)
                        {
                            Bounds s = h.ShapeOf(b.Id).Bounds;
                            if (s.max.x > rect.xMin && s.min.x < rect.xMax && s.max.z > rect.yMin && s.min.z < rect.yMax) over++;
                        }
                Vector3 at = new(site.SiteCenter.x * cell, 0f, site.SiteCenter.y * cell);
                report.AppendLine($"    {site.AirStationName} | {site.Cell} {(site.AirAxisIsHorizontal ? "가로" : "세로")} {site.AirAxisGrade:P1} | {(h.Session.Profile.OwnsAirStation(site.AirStationId) ? "예" : "아니오")} | 칸 {buildings} · 겉면 {over} | {wet} | {rail:F0} | {lots} | {trees} | {h.HighestRoof(at, 60f):F0}");
            }

            // ── B 기종별 배정 · 출발 자리 ──
            foreach (AircraftKind kind in SoldAircraft)
            {
                Aircraft craft = h.Buy(kind);
                report.AppendLine($"  [B] {AirName(kind)} — 소속 {craft?.HomeStation?.AirStationName ?? "없음"} · 자리 {craft?.Position} · 기지에 있음 {craft?.AtBase} · 상태 「{craft?.StatusText}」");
            }

            // ── C 물 · 급수 구간 ──
            IReadOnlyList<ScoopRun> runs = h.Grid.ScoopRuns(h.Config.ScooperMinRunCells);
            report.AppendLine($"  [C] 급수 구간 {runs.Count}개(최소 {h.Config.ScooperMinRunCells:F1}칸) · 가장 긴 곧은 수면 {h.Grid.LongestStraightWater():F1}칸");
            foreach (ScoopRun run in runs) report.AppendLine($"      {run} · {RunClearance(h, run)}");

            // ── D 투하 효과 ──
            AuditDrops(h, report);
            return true;
        }

        /// <summary>급수 구간에서 날개 폭(반 14m) 안에 걸리는 것 — 물가까지 · 건물 · 다리 · 나무까지 가장 가까운 거리(m).</summary>
        private static string RunClearance(AircraftHarness h, ScoopRun run)
        {
            float cell = h.Config.CellSizeMeters, bank = 999f, building = 999f, bridge = 999f, tree = 999f;
            int n = Mathf.CeilToInt(run.Length * 4f);
            for (int i = 0; i <= n; i++)
            {
                Vector2 p = Vector2.Lerp(run.start, run.end, i / (float)n);
                for (int y = Mathf.FloorToInt(p.y) - 4; y <= Mathf.FloorToInt(p.y) + 4; y++)
                    for (int x = Mathf.FloorToInt(p.x) - 4; x <= Mathf.FloorToInt(p.x) + 4; x++)
                    {
                        if (!h.Grid.InBounds(x, y)) continue;
                        float dx = Mathf.Max(0f, Mathf.Max(x - p.x, p.x - x - 1f)), dy = Mathf.Max(0f, Mathf.Max(y - p.y, p.y - y - 1f));
                        float d = Mathf.Sqrt(dx * dx + dy * dy) * cell;
                        if (!h.Grid.IsWater(x, y)) bank = Mathf.Min(bank, d);
                        if (h.Fires.AtCell(x, y) != null) building = Mathf.Min(building, d);
                        if (h.HasDeck(x, y)) bridge = Mathf.Min(bridge, d);
                        if (!float.IsNegativeInfinity(h.TreeTopAt(x, y)) && h.TreeTopAt(x, y) - h.Surface(x + .5f, y + .5f) > 3f) tree = Mathf.Min(tree, d);
                    }
            }
            return $"물가 {bank:F0} · 건물 {building:F0} · 다리 {bridge:F0} · 나무 {tree:F0}m";
        }

        private static void AuditDrops(AircraftHarness h, StringBuilder report)
        {
            Building low = h.Fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, h.City.Center) < 40f).Skip(5).First();
            Building high = h.Fires.All.Where(b => b.CanIgnite && b.HighRise).OrderBy(b => Vector2.Distance(b.Center, h.City.Center)).First();
            foreach (AircraftKind kind in new[] { AircraftKind.LightHeli, AircraftKind.MediumHeli })
            {
                Aircraft heli = h.Units.Aircraft.First(a => a.Kind == kind);
                if (low.State == BuildingState.Intact) h.Fires.IgniteForTest(low);
                h.Fires.SetIntensityForTest(low, 90f);
                h.Units.SelectOnly(heli);
                string said = h.Units.CommandAt(h.Grid, low.Footprint.position, true);
                int serial = heli.DropSerial;
                float seconds = 0f;
                var log = new List<string>();
                AircraftActivity last = heli.Activity;
                for (int i = 0; i < 2000 && heli.DropSerial < serial + 2; i++)
                {
                    float before = low.Intensity;
                    int s = heli.DropSerial;
                    h.Tick(false);
                    seconds += h.Config.TickInterval / h.Config.PlaybackRate;
                    if (heli.Activity != last) { log.Add($"{seconds:F0}s {heli.Activity}"); last = heli.Activity; }
                    if (heli.DropSerial != s) log.Add($"{seconds:F0}s 투하(건물까지 {BuildingFires.DistanceTo(low, heli.LastDropPoint) * h.Config.CellSizeMeters:F0}m) 세기 {before:F0}→{low.Intensity:F0}");
                }
                report.AppendLine($"  [D] {AirName(kind)} → 낮은 건물 불: 「{said}」 {string.Join(" · ", log)}");

                // 고층 불
                if (!high.IsBurning) h.Fires.IgniteForTest(high, 6);
                h.Fires.SetIntensityForTest(high, 60f);
                h.Fires.SetIntensityForTest(low, 0f);
                said = h.Units.CommandAt(h.Grid, high.Footprint.position, true);
                serial = heli.DropSerial;
                for (int i = 0; i < 300; i++) h.Tick(false);
                report.AppendLine($"  [D] {AirName(kind)} → 고층 불: 「{said}」 · 100초 뒤 투하 {heli.DropSerial - serial}번 · 세기 {high.Intensity:F0} · 상태 「{heli.StatusText}」 · 자리 {heli.Position}");
                h.DrawOnly(.1f);
                h.TryBottom(heli, out Vector3 bottom, out _);
                report.AppendLine($"      그려진 높이 {bottom.y - h.Surface(heli.Position.x, heli.Position.y):F0}m (기지 아님 · {heli.Activity})");
                low = h.Fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, h.City.Center) < 40f).Skip(40).First();
            }

            // 헬기 둘을 한 건물 불에
            Building shared = h.Fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, h.City.Center) < 40f).Skip(90).First();
            h.Fires.IgniteForTest(shared);
            var helis = h.Units.Aircraft.Where(a => a.ScoopsWater).ToList();
            h.Units.SelectInBox(u => helis.Contains(u as Aircraft));
            h.Units.CommandAt(h.Grid, shared.Footprint.position, true);
            var serials = helis.Select(a => a.DropSerial).ToArray();
            for (int i = 0; i < 400; i++) { h.Fires.SetIntensityForTest(shared, 90f); h.Tick(false); }
            report.AppendLine($"  [D] 헬기 2대 → 한 건물 불(130초): {string.Join(" · ", helis.Select((a, i) => $"{a.Name} 투하 {a.DropSerial - serials[i]}번 「{a.StatusText}」"))}");
            h.Fires.SetIntensityForTest(shared, 0f);

            // 산불 — 도시 밖 숲 한 줄
            Vector2Int wild = WildCell(h, new System.Random(3));
            for (int k = -6; k <= 6; k++) h.Grid.TryIgnite(wild.x + k, wild.y);
            for (int i = 0; i < 40; i++) h.Grid.Tick(h.Config.TickInterval);
            float Heat() { float sum = 0f; for (int y = wild.y - 3; y <= wild.y + 3; y++) for (int x = wild.x - 9; x <= wild.x + 9; x++) if (h.Grid.InBounds(x, y)) sum += h.Grid.CurrentIntensity(h.Grid.GetCell(x, y)); return sum; }
            foreach (AircraftKind kind in SoldAircraft)
            {
                Aircraft craft = h.Units.Aircraft.First(a => a.Kind == kind);
                h.Units.SelectOnly(craft);
                float before = Heat();
                int serial = craft.DropSerial;
                string said, refusal = null;
                if (craft.UsesLine) said = h.Units.CommandAerialLine(h.Grid, Enumerable.Range(-8, 17).Select(k => new Vector2Int(wild.x + k, wild.y)).ToList(), out refusal);
                else said = h.Units.CommandAt(h.Grid, wild, true);
                int shown = 0, seen = craft.DropSerial;
                h.RealFrames(6000, false, () => craft.DropSerial > serial && craft.Activity != AircraftActivity.Dropping, () => { if (craft.DropSerial != seen) { shown++; seen = craft.DropSerial; } });
                report.AppendLine($"  [D] {AirName(kind)} → 산불: 「{said ?? refusal}」 · 투하 기록 {craft.DropSerial - serial}번 중 화면이 보는 것 {shown}번 · 불 세기 합 {before:F0}→{Heat():F0} kW/m · 상태 「{craft.StatusText}」");
            }
        }

        private static Vector2Int WildCell(AircraftHarness h, System.Random rng)
        {
            for (int guard = 0; guard < 20000; guard++)
            {
                int x = rng.Next(12, h.Grid.Width - 12), y = rng.Next(12, h.Grid.Height - 12);
                if (h.City.NearCity(x, y, 6f)) continue;
                bool ok = true;
                for (int k = -8; k <= 8 && ok; k++) ok = FireGrid.IsCellFlammable(h.Grid.GetCell(x + k, y)) && h.Grid.GetCell(x + k, y).fuel != h.Config.BuildingFuel;
                if (ok) return new Vector2Int(x, y);
            }
            throw new InvalidOperationException("숲 칸을 못 찾음");
        }

        // ── 무작위 출동 — 건물 · 다리를 뚫는가 ─────────────────────────────

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Aircraft Sorties (300 each)")]
        public static void RunAircraftSorties() => Run("항공기 무작위 출동", CheckAircraftSorties);

        private sealed class SortieTally
        {
            public int WaterFrames, HighWaterFrames, SteepFrames;
            public int Sorties, Drops, Frames, PierceSorties, BridgeSorties, TreeSorties, LowSorties, GroundSorties;
            public float MinClearance = float.MaxValue, WorstDropToFire, WorstDropToCraft, MaxHeight, MaxClimb, HighestAtWater, LowestAtWater = float.MaxValue;
            public readonly HashSet<int> Pierced = new();
            public readonly List<string> Examples = new();
        }

        private static bool CheckAircraftSorties(StringBuilder report)
        {
            int wanted = int.TryParse(Environment.GetEnvironmentVariable("AIR_SORTIES"), out int n) && n > 0 ? n : 300;
            bool ok = true;
            string only = Environment.GetEnvironmentVariable("AIR_KIND");   // 다시 볼 때 한 기종만(예: LightHeli)
            foreach (AircraftKind kind in SoldAircraft)
            {
                if (!string.IsNullOrEmpty(only) && kind.ToString() != only) continue;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                SortieTally t = FlySorties(kind, wanted);
                report.AppendLine($"  {AirName(kind)} — 출동 {t.Sorties} · 투하 {t.Drops} · 그린 프레임 {t.Frames:N0} · 건물 뚫은 출동 {t.PierceSorties}(건물 {t.Pierced.Count}채) · 다리 {t.BridgeSorties} · 나무 {t.TreeSorties} · 땅속 {t.GroundSorties} · " +
                                  $"둘레 60m 지붕 위 여유 최소 {t.MinClearance:F1}m(15m 미만 출동 {t.LowSorties}) · 최고 높이 {t.MaxHeight:F0}m · 물 위 높이 {(t.WaterFrames > 0 ? $"{t.LowestAtWater:F1}~{t.HighestAtWater:F1}m(14m 넘는 프레임 {100f * t.HighWaterFrames / t.WaterFrames:F0}%)" : "-")} · 가장 가파른 오르내림 {t.MaxClimb:F2}(0.6 넘는 프레임 {t.SteepFrames}) · 투하↔불 최대 {t.WorstDropToFire:F0}m · 투하↔기체 최대 {t.WorstDropToCraft:F0}m · {watch.Elapsed.TotalSeconds:F0}초");
                foreach (string line in t.Examples.OrderBy(e => e.Contains("물 위인데") || e.Contains("가파름")).Take(16)) report.AppendLine("      · " + line);
                ok &= Expect(report, t.Sorties >= wanted, $"{AirName(kind)} 출동 {t.Sorties}회");
                ok &= Expect(report, t.PierceSorties == 0, $"{AirName(kind)} 건물을 뚫은 출동 0(지금 {t.PierceSorties})");
                ok &= Expect(report, t.BridgeSorties == 0, $"{AirName(kind)} 다리를 뚫은 출동 0(지금 {t.BridgeSorties})");
                ok &= Expect(report, t.TreeSorties == 0, $"{AirName(kind)} 나무를 스친 출동 0(지금 {t.TreeSorties})");
                ok &= Expect(report, t.GroundSorties == 0, $"{AirName(kind)} 땅에 닿은 출동 0(지금 {t.GroundSorties})");
                ok &= Expect(report, t.LowSorties == 0, $"{AirName(kind)} 순항 중 둘레 지붕보다 15m 이상 위(모자란 출동 {t.LowSorties})");
                ok &= Expect(report, t.WorstDropToFire <= h2(kind), $"{AirName(kind)} 투하 자리와 불 자리 차이 {t.WorstDropToFire:F0}m ≤ {h2(kind):F0}m");
            }
            return ok;
            // 헬기 투하 반경 2칸 = 40m 안 · 선 투하는 그은 칸 위
            static float h2(AircraftKind kind) => kind is AircraftKind.LightHeli or AircraftKind.MediumHeli ? 40f : 1f;
        }

        private static SortieTally FlySorties(AircraftKind kind, int wanted)
        {
            using var h = new AircraftHarness();
            Aircraft craft = h.Buy(kind);
            var rng = new System.Random(7300 + (int)kind);
            var t = new SortieTally();
            float cell = h.Config.CellSizeMeters;
            var towers = h.Fires.All.Where(b => b.HeightMeters >= 30f).ToList();
            var low = h.Fires.All.Where(b => b.CanIgnite && !b.HighRise).ToList();
            Vector3 lastBottom = default;
            bool hasLast = false;

            for (int s = 0; s < wanted; s++)
            {
                bool pierced = false, bridge = false, tree = false, lowPass = false, ground = false;
                // 목표 — 절반은 높은 건물 가까이
                Building target = null;
                List<Vector2Int> line = null;
                Vector2Int wild = default;
                bool downtown = rng.NextDouble() < .5;
                Vector2 near = downtown ? towers[rng.Next(towers.Count)].Center : new Vector2(rng.Next(8, h.Grid.Width - 8), rng.Next(8, h.Grid.Height - 8));
                if (craft.UsesLine)
                {
                    float angle = (float)rng.NextDouble() * Mathf.PI * 2f, length = Mathf.Lerp(12f, 55f, (float)rng.NextDouble());
                    Vector2 dir = new(Mathf.Cos(angle), Mathf.Sin(angle)), from = near - dir * length * .5f;
                    line = new List<Vector2Int>();
                    for (float k = 0f; k <= length; k += .5f)
                    {
                        Vector2Int c = Vector2Int.FloorToInt(from + dir * k);
                        if (h.Grid.InBounds(c.x, c.y) && (line.Count == 0 || line[^1] != c)) line.Add(c);
                    }
                }
                else if (!downtown && rng.NextDouble() < .5)
                {
                    wild = WildCell(h, rng);
                    if (!h.Grid.TryIgnite(wild.x, wild.y)) { s--; continue; }
                }
                else
                {
                    target = low.Where(b => b.CanIgnite).OrderBy(b => Vector2.Distance(b.Center, near)).ElementAt(rng.Next(12));
                    h.Fires.IgniteForTest(target);
                }
                h.Units.SelectOnly(craft);
                string said = line != null ? h.Units.CommandAerialLine(h.Grid, line, out _)
                    : h.Units.CommandAt(h.Grid, target != null ? Vector2Int.FloorToInt(target.Center) : wild, true);
                if (string.IsNullOrEmpty(said)) { s--; continue; }

                int serial = craft.DropSerial, seen = serial, flights = craft.Sorties;
                bool fromBase = rng.NextDouble() < .3;   // 끝나고 기지까지 돌아간다(아니면 하던 중에 다음 명령)
                bool returning = false;
                int guard = 0, docked = 0;
                bool Done()
                {
                    if (returning) return craft.AtBase && craft.Activity is AircraftActivity.Loading or AircraftActivity.Idle;
                    bool main = kind switch
                    {
                        AircraftKind.Lat => craft.DropSerial > serial && craft.Activity != AircraftActivity.Dropping,
                        AircraftKind.Scooper => craft.DropSerial > serial && craft.Sorties > flights && craft.Activity == AircraftActivity.Outbound,
                        _ => craft.DropSerial > serial && craft.Activity == AircraftActivity.Outbound,   // 물을 다시 채우고 돌아가는 중
                    };
                    main |= craft.Activity == AircraftActivity.Idle;   // 가는 동안 산불이 저절로 꺼졌다
                    if (!main) return false;
                    if (!fromBase) return true;
                    craft.OrderEmergencyRetreat(h.Grid, h.Config);
                    returning = true;
                    return false;
                }

                while (!Done() && guard++ < 12000)
                {
                    docked = craft.Activity == AircraftActivity.Loading ? docked + 1 : 0;
                    if (docked > 60) { for (int k = 0; k < 6000 && craft.Activity == AircraftActivity.Loading; k++) h.Tick(false); }   // 재적재는 건너뛴다(마지막 한 틱을 이어 그려 기지에 닿은 뒤에)
                    if (target is { IsBurning: true }) h.Fires.SetIntensityForTest(target, 95f);
                    h.Frame();
                    t.Frames++;
                    if (!h.TryBottom(craft, out Vector3 bottom, out Vector3 half)) continue;
                    float height = bottom.y - h.Surface(bottom.x / cell, bottom.z / cell);
                    t.MaxHeight = Mathf.Max(t.MaxHeight, height);
                    if (craft.IsSkimming || craft.ScoopsWater && craft.Activity == AircraftActivity.Scooping && Vector2.Distance(new Vector2(bottom.x / cell, bottom.z / cell), craft.WaterPoint) < 2.1f && Vector2.Distance(craft.Position, craft.WaterPoint) < .1f)
                    {
                        t.HighestAtWater = Mathf.Max(t.HighestAtWater, height);
                        t.LowestAtWater = Mathf.Min(t.LowestAtWater, height);
                        t.WaterFrames++;
                        if (height > 14f) { if (t.HighWaterFrames++ % 400 == 0) t.Examples.Add($"#{s} 물 위인데 높이 {height:F0}m · 물 자리 {craft.WaterPoint} · 자리 {bottom.x / cell:F1},{bottom.z / cell:F1} · 둘레 60m 지붕 {h.HighestRoof(bottom, 60f) - h.Surface(bottom.x / cell, bottom.z / cell):F0}m"); }
                    }
                    // 프레임 사이도 4m 간격으로 본다
                    Vector3 step = hasLast ? lastBottom - bottom : Vector3.zero;
                    int parts = Mathf.Clamp(Mathf.CeilToInt(step.magnitude / 4f), 1, 200);
                    for (int k = 0; k < parts; k++)
                    {
                        AircraftHarness.Hit hit = h.Pierce(craft, step * (k / (float)parts));
                        if (hit.Building >= 0)
                        {
                            if (!pierced) t.Examples.Add($"#{s} 건물 {hit.Building}(지붕 {h.ShapeOf(hit.Building).Bounds.max.y:F0}m) 뚫음 · 높이 {height:F0}m · {craft.Activity} · 자리 {hit.At.x / cell:F1},{hit.At.z / cell:F1}");
                            pierced = true; t.Pierced.Add(hit.Building);
                        }
                        if (hit.Bridge && !bridge) { bridge = true; t.Examples.Add($"#{s} 다리 뚫음 · 높이 {height:F1}m · {craft.Activity} · 자리 {hit.At.x / cell:F1},{hit.At.z / cell:F1}"); }
                        if (hit.Tree && !tree) { tree = true; t.Examples.Add($"#{s} 나무 칸 스침(이번 프레임 {step.magnitude:F0}m) · 높이 {height:F1}m · {craft.Activity} · 자리 {hit.At.x / cell:F1},{hit.At.z / cell:F1}"); }
                        // 활주로에 선 대형 공중급수기는 날개 폭이 활주로보다 넓어, 감싼 상자의 바닥 모서리가 옆 비탈에 0.6~0.9m 걸린다(실제 날개는 바닥보다 높다) — 자기 기지 60m 밖에서만 본다.
                        if (hit.Ground && !ground && Vector2.Distance(new Vector2(bottom.x / cell, bottom.z / cell), craft.HomePosition) * cell > 60f) { ground = true; t.Examples.Add($"#{s} 땅에 닿음 · 높이 {height:F1}m · {craft.Activity} · 자리 {hit.At.x / cell:F2},{hit.At.z / cell:F2} · 땅보다 {h.Surface(hit.At.x / cell, hit.At.z / cell) - hit.At.y:F1}m 아래 · 물 {h.Grid.IsWater(Mathf.FloorToInt(hit.At.x / cell), Mathf.FloorToInt(hit.At.z / cell))}"); }
                    }
                    // 순항 — 기지 · 물에서 250m 넘게 떨어져 있을 때 둘레 60m 지붕보다 얼마나 위인가
                    bool cruising = craft.Activity is AircraftActivity.Outbound or AircraftActivity.Dropping or AircraftActivity.Loitering or AircraftActivity.Returning && FarFromLow(h, craft, bottom);
                    if (cruising)
                    {
                        float roof = h.HighestRoof(bottom, 60f);
                        if (!float.IsNegativeInfinity(roof))
                        {
                            float clearance = bottom.y - roof;
                            t.MinClearance = Mathf.Min(t.MinClearance, clearance);
                            if (clearance < 14.9f && !lowPass) { lowPass = true; t.Examples.Add($"#{s} 지붕 위 {clearance:F1}m(이번 프레임 {step.magnitude:F0}m · 순항 {h.Models.Heights?.Cruise(new Vector2(bottom.x / cell, bottom.z / cell)) - roof:F1}) · 높이 {height:F0}m · {craft.Activity} · 자리 {bottom.x / cell:F1},{bottom.z / cell:F1}"); }
                        }
                    }
                    if (craft.DropSerial != seen)
                    {
                        seen = craft.DropSerial;
                        t.Drops++;
                        Vector2 at = craft.LastDropPoint;
                        float toFire = target != null ? BuildingFires.DistanceTo(target, at) * cell
                            : line != null ? line.Min(c => Vector2.Distance(at, c + Vector2.one * .5f)) * cell
                            : Vector2.Distance(at, wild + Vector2.one * .5f) * cell;
                        t.WorstDropToFire = Mathf.Max(t.WorstDropToFire, toFire);
                        if (line == null) t.WorstDropToCraft = Mathf.Max(t.WorstDropToCraft, new Vector2(bottom.x / cell - at.x, bottom.z / cell - at.y).magnitude * cell);
                    }
                    if (hasLast && step.sqrMagnitude > .01f) t.MaxClimb = Mathf.Max(t.MaxClimb, Mathf.Abs(step.y) / Mathf.Max(.5f, new Vector2(step.x, step.z).magnitude));
                    if (hasLast && step.sqrMagnitude > 4f && Mathf.Abs(step.y) / Mathf.Max(.5f, new Vector2(step.x, step.z).magnitude) > .6f && t.SteepFrames++ % 40 == 0)
                        t.Examples.Add($"#{s} 가파름 {step.y:F0}m / {new Vector2(step.x, step.z).magnitude:F0}m · 높이 {height:F0}m · {craft.Activity} · 자리 {bottom.x / cell:F1},{bottom.z / cell:F1}");
                    lastBottom = bottom;
                    hasLast = true;
                }
                if (guard >= 12000) t.Examples.Insert(0, $"#{s} 끝나지 않음 — {craft.Activity} 「{craft.StatusText}」");
                t.Sorties++;
                if (pierced) t.PierceSorties++;
                if (bridge) t.BridgeSorties++;
                if (tree) t.TreeSorties++;
                if (ground) t.GroundSorties++;
                if (lowPass) t.LowSorties++;
                if (target is { IsBurning: true }) h.Fires.SetIntensityForTest(target, 0f);
            }
            return t;
        }

        private static bool FarFromLow(AircraftHarness h, Aircraft craft, Vector3 at)
        {
            float cell = h.Config.CellSizeMeters;
            var p = new Vector2(at.x / cell, at.z / cell);
            if (Vector2.Distance(p, craft.HomePosition) * cell < 250f) return false;
            int r = Mathf.CeilToInt(250f / cell);
            if (craft.LoadFraction > .99f || craft.Activity != AircraftActivity.Outbound || !craft.ScoopsWater && !craft.IsScooper)
                if (!craft.ScoopsWater && !craft.IsScooper) return true;
            for (int y = Mathf.FloorToInt(p.y) - r; y <= Mathf.FloorToInt(p.y) + r; y++)
                for (int x = Mathf.FloorToInt(p.x) - r; x <= Mathf.FloorToInt(p.x) + r; x++)
                    if (h.Grid.InBounds(x, y) && h.Grid.IsWater(x, y)) return false;
            return true;
        }
    }
}
