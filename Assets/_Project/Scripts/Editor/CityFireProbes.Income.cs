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
    /// 돌아갈 불(2026-12-22) 전 · 후 1년 수입 — 같은 시드, 같은 편성(일반 4 + 사다리 1), 게임 그대로의 무작위 불.
    /// 사람 대신 두 정책: ㉠ 새 사건이 날 때 가까운 빈 차 2대(높이 닿지 않으면 사다리차도)를 한 번만 보낸다.
    /// ㉡ ㉠ + 30게임분마다 아직 타는 건물에 손 빈 차가 있으면 다시 보낸다(부지런한 사람).
    /// 「전」은 <see cref="FireTruck.DebugDisableReturnFire"/>로 기억만 끈다. 수치를 보고만 한다(검사 실패 없음).
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Report Return Income")]
        public static void RunReturnIncome() => Run("돌아갈 불 전·후 1년 수입", ReportReturnIncome);

        private sealed class IncomeRun
        {
            public float Points;
            public int Extinguished, Collapsed, Incidents, EmptyTrips;
            public readonly Dictionary<string, long> Share = new();   // 차-틱 분배(소방차)
            public long ShareTotal;
            public int Departures, Arrivals, MaxMemory;
            public float FirstCollapseBurst = -1f;
        }

        private static IncomeRun MeasureIncome(SimConfig config, ShopCatalog catalog, int seed, bool resend)
        {
            using GameSession s = NewLadderSession(config, catalog, seed, 4, 1, stationStorage: true);
            s.Buildings.RandomFiresEnabled = true;
            s.Buildings.ScheduleFirstFire(config.FirstBuildingFireGameMinutes);
            var run = new IncomeRun();
            float basePoints = s.Profile.LifetimePoints;
            var queue = new Queue<BuildingIncident>();
            s.BuildingIncidentStarted += i => { queue.Enqueue(i); run.Incidents++; };
            s.BuildingIncidentFinished += r => { run.Extinguished += r.Extinguished; run.Collapsed += r.Collapsed; };
            float dt = config.TickInterval;
            float nextResend = 30f;
            // 사람이 명령하면 기억은 지워진다 — 기지에서 채우는 · 기다리는 차도 부를 수 있다(전 · 후 같은 조건).
            bool Free(FireTruck t) => !t.Lost && (t.IsStored || t.Activity == TruckActivity.Idle);
            var lastMemory = new Dictionary<FireTruck, int>();
            var lastTrips = new Dictionary<FireTruck, int>();
            void Send(Building b)
            {
                var pumpers = s.Units.Trucks.Where(Free).OrderBy(t => Vector2.Distance(t.Position, b.Center)).Take(2).Cast<FireTruck>().ToList();
                if (pumpers.Count == 0 || !pumpers[0].ReachesFireHeight(b, config))
                    pumpers.AddRange(s.Units.LadderTrucks.Where(l => Free(l)).Take(1));
                if (pumpers.Count == 0) return;
                s.Units.SelectInBox(u => pumpers.Contains(u as FireTruck));
                s.Units.CommandAt(s.Grid, b.Footprint.position, useRoads: true);
                s.Units.SelectOnly(null);
            }
            for (int guard = 0; guard < 200000 && s.Mission.Season.Year == 1; guard++)
            {
                s.Advance(dt, publishReceipt: () => { });
                int memory = 0;
                foreach (FireTruck t in s.Units.AllGroundTrucks)
                {
                    int trips = lastTrips.TryGetValue(t, out int lt) ? lt : 0;
                    run.EmptyTrips += t.EmptyReturnTrips - trips;
                    lastTrips[t] = t.EmptyReturnTrips;
                    int was = lastMemory.TryGetValue(t, out int lm) ? lm : -1;
                    if (t.ReturnBuildingId >= 0) memory++;
                    if (was >= 0 && t.ReturnBuildingId < 0 && t.Activity is TruckActivity.Suppressing or TruckActivity.Deploying) run.Arrivals++;
                    if (was >= 0 && t.CurrentCell != s.Units.Station.EntranceCell && t.Activity == TruckActivity.Moving && t.ReturnBuildingId == was && t.Water >= t.WaterCapacity - 1f) run.Departures++;
                    lastMemory[t] = t.ReturnBuildingId;
                    if (t is LadderTruck) continue;
                    bool home = t.CurrentCell == s.Units.Station.EntranceCell;
                    string key = t.IsSupplyingWater ? "대주는 중" : t.IdleReason == "사다리차 출발 기다림" && t.Activity == TruckActivity.Idle ? "사다리차 기다림"
                        : home && t.Activity is TruckActivity.Idle or TruckActivity.Refilling ? "기지" : t.Activity == TruckActivity.Idle ? "길에서 대기(" + t.IdleReason + ")" : t.Activity.ToString();
                    run.Share[key] = (run.Share.TryGetValue(key, out long n) ? n : 0) + 1;
                    run.ShareTotal++;
                }
                run.MaxMemory = Mathf.Max(run.MaxMemory, memory);
                while (queue.Count > 0)
                {
                    BuildingIncident i = queue.Dequeue();
                    if (i.Origin >= 0 && i.Origin < s.Buildings.All.Count && s.Buildings.All[i.Origin].IsBurning) Send(s.Buildings.All[i.Origin]);
                }
                if (resend && s.Buildings.ElapsedGameMinutes >= nextResend)
                {
                    nextResend += 30f;
                    var taken = new HashSet<Building>(s.Units.AllGroundTrucks.Select(t => t.BuildingJob).Where(b => b != null));
                    foreach (Building b in s.Buildings.All.Where(b => b.IsBurning && !taken.Contains(b)).ToList()) Send(b);
                }
            }
            run.Points = s.Profile.LifetimePoints - basePoints;
            return run;
        }

        private static bool ReportReturnIncome(StringBuilder report)
        {
            var (config, catalog) = Assets();
            try
            {
                foreach (var (name, resend) in new[] { ("㉠ 발화 때 한 번만 보냄", false), ("㉡ 30게임분마다 다시 보냄", true) })
                {
                    float before = 0f, after = 0f;
                    report.AppendLine($"  {name}");
                    int[] seeds = System.Environment.GetEnvironmentVariable("INCOME_SEEDS") is string env && env.Length > 0
                        ? env.Split(',').Select(int.Parse).ToArray() : new[] { 11, 22, 33 };
                    foreach (int seed in seeds)
                    {
                        FireTruck.DebugDisableReturnFire = true;
                        IncomeRun a = MeasureIncome(config, catalog, seed, resend);
                        FireTruck.DebugDisableReturnFire = false;
                        IncomeRun b = MeasureIncome(config, catalog, seed, resend);
                        before += a.Points; after += b.Points;
                        string Shares(IncomeRun r) => string.Join(" · ", r.Share.OrderByDescending(p => p.Value).Take(7).Select(p => $"{p.Key} {p.Value * 100f / Mathf.Max(1, r.ShareTotal):F0}%"));
                        report.AppendLine($"      전 시간 분배: {Shares(a)}");
                        report.AppendLine($"      후 시간 분배: {Shares(b)} · 돌아가 도착 {b.Arrivals}회 · 동시에 기억 최대 {b.MaxMemory}대");
                        report.AppendLine($"    시드 {seed}: 전 {a.Points:N0}점(사건 {a.Incidents} · 끈 {a.Extinguished} · 무너짐 {a.Collapsed} · 빈 탱크 {a.EmptyTrips}) → " +
                                          $"후 {b.Points:N0}점(사건 {b.Incidents} · 끈 {b.Extinguished} · 무너짐 {b.Collapsed} · 빈 탱크 {b.EmptyTrips}) · {(a.Points > 0 ? (b.Points / a.Points - 1f) * 100f : 0f):+0;-0;0}%");
                    }
                    report.AppendLine($"    평균: 전 {before / seeds.Length:N0}점 → 후 {after / seeds.Length:N0}점 ({(before > 0 ? (after / before - 1f) * 100f : 0f):+0;-0;0}%)");
                }
            }
            finally { FireTruck.DebugDisableReturnFire = false; }
            return true;
        }
    }
}
