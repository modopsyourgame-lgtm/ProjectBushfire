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
    /// 고층 화재 소방력 표(2026-12-23 · 브랜치 claude/hydrant · 8단계).
    ///   ① 물 무한 — 소방차 1 · 2 · 3대, 사다리차 1, 사다리차 1 + 직접 쏘는 소방차 1 → 1배속 1분(게임 8분) 뒤 세기.
    ///   ② 실제 물 규칙 10건 — 소방차 3대만 / 사다리차 1 + 대주는 차 1 / 사다리차 1 + 대주는 차 3 → 진화 · 시간 · 사다리차가 마른 시간(보고).
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe High Rise Power Table")]
        public static void RunHighRisePowerTable() => Run("고층 소방력 표", CheckHighRisePowerTable);

        private static Building FarHighRise(GameSession s, SimConfig config, int seed, int floor) =>
            NearBuildings(s.Buildings, s.Units.Station.Cell, seed, 1, x => x.HighRise && x.Floors(config) >= floor &&
                Vector2.Distance(x.Center, s.Units.Station.Cell) > config.RedeployRangeCells + 3f).FirstOrDefault();

        private static bool CheckHighRisePowerTable(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            var quiet = QuietCityConfig(config);
            var direct = QuietCityConfig(config);
            var noHydrant = QuietCityConfig(config);
            TurnHydrantsOff(noHydrant);   // 비교용 — 빈 차가 기지로만 간다
            var serialized = new SerializedObject(direct);
            serialized.FindProperty("ladderSupplierSlots").intValue = 0;   // 사다리차 + 직접 쏘는 차
            serialized.ApplyModifiedPropertiesWithoutUndo();
            int minute = Mathf.RoundToInt(60f * config.PlaybackRate / dt);   // 1배속 1분
            try
            {
                report.AppendLine($"  ① 물 무한 — 시작 세기 50 → 1배속 1분(게임 {minute * dt * config.FireTimeScale / 60f:F0}분) 뒤 세기");
                var rows = new (string name, int pumpers, bool ladder, SimConfig cfg, float power)[]
                {
                    ("소방차 1대", 1, false, quiet, 1f), ("소방차 2대", 2, false, quiet, 2f), ("소방차 3대", 3, false, quiet, 3f),
                    ("사다리차 1대", 0, true, quiet, 5f), ("사다리차 1 + 직접 1", 1, true, direct, 6f),   // 사다리차 소방력 5(2026-12-23)
                };
                var table = new Dictionary<string, List<float>>();
                foreach (var row in rows)
                {
                    table[row.name] = new List<float>();
                    foreach (int seed in new[] { 101, 202, 303 })
                    {
                        using GameSession s = NewLadderSession(row.cfg, catalog, seed, 3, 1);
                        Building tower = FarHighRise(s, config, seed, 7);
                        if (tower == null) { ok &= Expect(report, false, $"시드 {seed} 고층이 없다"); continue; }
                        s.Buildings.IgniteForTest(tower, 7);
                        var sent = s.Units.Trucks.Take(row.pumpers).ToList();
                        if (row.ladder) sent.Add(s.Units.LadderTrucks[0]);
                        s.Units.SelectInBox(u => sent.Contains(u as FireTruck));
                        s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                        bool All() => sent.All(q => q.WaterFlowThisTick && q.LastSprayBuildingId == tower.Id);
                        for (int i = 0; i < 9000 && !All(); i++)
                        {
                            s.Buildings.SetIntensityForTest(tower, 50f);
                            foreach (FireTruck q in sent) q.RefillForTest();
                            s.Advance(dt);
                        }
                        bool ready = All();
                        s.Buildings.SetIntensityForTest(tower, 50f);
                        int right = 0;
                        for (int i = 0; i < minute; i++)
                        {
                            foreach (FireTruck q in sent) q.RefillForTest();
                            s.Advance(dt);
                            if (Mathf.Approximately(tower.FirePower, row.power)) right++;
                        }
                        table[row.name].Add(tower.Intensity);
                        ok &= Expect(report, ready && right >= minute * 9 / 10, $"{row.name} · 시드 {seed} — 소방력 {row.power:F0}: {right}/{minute}틱 · 1분 뒤 {tower.Intensity:F1}");
                    }
                }
                report.AppendLine("  | 조합 | 시드 101 | 202 | 303 | 평균 |");
                foreach (var row in rows)
                    report.AppendLine($"  | {row.name}(소방력 {row.power:F0}) | {string.Join(" | ", table[row.name].Select(v => v.ToString("F1")))} | {(table[row.name].Count > 0 ? table[row.name].Average() : 0f):F1} |");
                float Avg(string name) => table[name].Count > 0 ? table[name].Average() : 50f;
                ok &= Expect(report, Avg("소방차 1대") > 51f && Mathf.Abs(Avg("소방차 2대") - 50f) <= 1f && Avg("소방차 3대") < 49f &&
                                     Avg("사다리차 1대") < 49f && Avg("사다리차 1 + 직접 1") < Avg("사다리차 1대") - .5f,
                    "1대 오름 · 2대 유지(±1) · 3대 내림 · 사다리차 내림 · 사다리차 + 직접 1 더 빨리 내림");

                report.AppendLine("  ② 실제 물 규칙 — 고층 10건(3시드 · 5~10층) · 시작 세기 30");
                var variants = new (string name, int pumpers, bool ladder, SimConfig cfg)[] { ("소방차 3대만", 3, false, quiet), ("사다리차 1 + 대주는 차 1", 1, true, quiet), ("사다리차 1 + 대주는 차 3", 3, true, quiet),
                    ("(비교) 소방차 3대만 · 소화전 끔", 3, false, noHydrant), ("(비교) 사다리차 1 + 대주는 차 1 · 소화전 끔", 1, true, noHydrant) };
                int[] seeds = { 101, 202, 303 };
                foreach (var v in variants)
                {
                    int wins = 0, cases = 0;
                    var minutes = new List<float>();
                    var dry = new List<float>();
                    var power = new List<float>();
                    int trips = 0, hydrants = 0;
                    var line = new StringBuilder();
                    for (int k = 0; k < 10; k++)
                    {
                        int seed = seeds[k % 3] + 1000 * (k / 3);
                        int floor = config.HighRiseFireMinFloor + k % (config.HighRiseFireMaxFloor - config.HighRiseFireMinFloor + 1);
                        using GameSession s = NewLadderSession(v.cfg, catalog, seed, v.pumpers, 1, stationStorage: true);
                        Building tower = FarHighRise(s, config, seed, floor);
                        if (tower == null) { line.Append($" {k + 1}) 고층 없음"); continue; }
                        cases++;
                        s.Buildings.IgniteForTest(tower, floor);
                        s.Buildings.SetIntensityForTest(tower, 30f);
                        var sent = s.Units.Trucks.Take(v.pumpers).ToList();
                        if (v.ladder) sent.Add(s.Units.LadderTrucks[0]);
                        s.Units.SelectInBox(u => sent.Contains(u as FireTruck));
                        s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                        if (v.ladder) ClickLadder(s, s.Units.LadderTrucks[0], s.Units.Trucks.Take(v.pumpers).ToArray());   // 대주는 차 = 사다리차를 누른다
                        float t = 0f, powerSum = 0f;
                        LadderTruck lt = v.ladder ? s.Units.LadderTrucks[0] : null;
                        int ticks = 0, afterFirst = 0, stopped = 0;
                        bool sprayed = false;
                        for (int i = 0; i < 12000 && tower.IsBurning; i++)
                        {
                            s.Advance(dt);
                            t += dt;
                            ticks++;
                            powerSum += tower.FirePower;
                            if (lt == null) continue;
                            bool flowing = lt.WaterFlowThisTick && lt.LastSprayBuildingId == tower.Id;
                            sprayed |= flowing;
                            if (sprayed) { afterFirst++; if (!flowing) stopped++; }
                        }
                        power.Add(ticks > 0 ? powerSum / ticks : 0f);
                        bool won = !tower.IsBurning && tower.State != BuildingState.Collapsed;
                        float real = t / config.PlaybackRate / 60f;
                        if (won) { wins++; minutes.Add(real); }
                        float dryMinutes = stopped * dt / config.PlaybackRate / 60f;
                        dry.Add(dryMinutes);
                        trips += sent.Sum(q => q.EmptyReturnTrips);
                        hydrants += sent.Sum(q => q.HydrantTrips);
                        line.Append($" {k + 1}){(won ? "꺼짐" : tower.State == BuildingState.Collapsed ? "무너짐" : "못 끔")} {real:F1}분{(v.ladder ? $"/멈춤 {dryMinutes:F1}" : "")}");
                    }
                    report.AppendLine($"  {v.name}: 진화 {wins}/{cases} · 걸린 시간(1배속) 평균 {(minutes.Count > 0 ? minutes.Average() : 0f):F1}분 · 최대 {(minutes.Count > 0 ? minutes.Max() : 0f):F1}분 · " +
                                      $"{(v.ladder ? $"첫 분사 뒤 사다리차 멈춘 시간 평균 {dry.DefaultIfEmpty(0f).Average():F1}분 · 최대 {dry.DefaultIfEmpty(0f).Max():F1}분 · " : "")}평균 소방력 {power.DefaultIfEmpty(0f).Average():F1} · 기지 왕복 {trips} · 소화전 왕복 {hydrants}");
                    report.AppendLine("    " + line);
                }
            }
            finally { Object.DestroyImmediate(quiet); Object.DestroyImmediate(direct); Object.DestroyImmediate(noHydrant); }
            return ok;
        }
    }
}
