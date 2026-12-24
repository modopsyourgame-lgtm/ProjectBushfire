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
    /// 소방차 대원 · 건물 진입(2026-12-23 · claude/crew-entry) · 고층 10건은 <see cref="CheckCrewHighRise"/>. 3시드.
    ///   ① 4단계 전후(내리기 끔 · 켬) 같은 불을 끄는 시간 ② 60 초과 거절 · 2팀 제한 ③ 80 철수 · 부상 100번 · 2분 회복
    ///   ④ 진입 중 다른 명령 · 물 떨어짐 ⑤ 저장 왕복 ⑥ 낮은 건물 · 고층 비교(실제 물 규칙 · 수치는 보고만).
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Crew Entry")]
        public static void RunCrewEntry() => Run("소방차 대원 · 건물 진입", CheckCrewEntry);

        private static Building CrewHouse(GameSession s, int seed) =>
            NearBuildings(s.Buildings, s.Units.Station.Cell, seed, 1, x => !x.HighRise && x.Height == BuildingHeight.Low && x.NoFire == false).FirstOrDefault();

        /// <summary>그 건물 앞으로 보내 쏘기 시작할 때까지(세기 유지).</summary>
        private static bool SendTo(GameSession s, FireTruck truck, Building b, float dt, float intensity)
        {
            s.Units.SelectOnly(truck);
            s.Units.CommandAt(s.Grid, b.Footprint.position, useRoads: true);
            for (int i = 0; i < 6000; i++)
            {
                s.Buildings.SetIntensityForTest(b, intensity);
                truck.RefillForTest();
                s.Advance(dt);
                if (truck.WaterFlowThisTick && truck.LastSprayBuildingId == b.Id) return true;
            }
            return false;
        }

        /// <summary>진입 명령 뒤 안에서 일할 때까지.</summary>
        private static bool EnterAndWork(GameSession s, FireTruck truck, Building b, float dt, float intensity)
        {
            if (!s.Units.OrderEnter(s.Grid, truck, b, out _)) return false;
            return Until(s, dt, 6000, () => truck.Crew.Working, () => { s.Buildings.SetIntensityForTest(b, intensity); truck.RefillForTest(); });
        }

        /// <summary>본부로 보내고 차가 움직이기 시작할 때까지의 틱(세기는 40 유지).</summary>
        private static int LeaveTicks(GameSession s, FireTruck truck, Building b, float dt)
        {
            Vector2 parked = truck.Position;
            s.Units.SelectOnly(truck);
            s.Units.CommandAt(s.Grid, s.Units.Station.Cell, useRoads: true);
            int held = 0;
            while (Vector2.Distance(truck.Position, parked) < .05f && held < 200) { s.Buildings.SetIntensityForTest(b, 40f); s.Advance(dt); held++; }
            return held;
        }

        private static bool CheckCrewEntry(StringBuilder report)
        {
            var (config, catalog) = Assets();
            SimConfig quiet = QuietCityConfig(config);
            bool ok = true;
            float dt = config.TickInterval, rate = config.PlaybackRate;
            float Real(int ticks) => ticks * dt / rate;
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    // ① 4단계 전후 — 같은 불(세기 50) · 소방차 1대 · 도착해 쏘기 시작한 뒤 끌 때까지.
                    {
                        var times = new List<float>();
                        int drawn = 0;
                        foreach (bool deploy in new[] { false, true })
                        {
                            using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                            s.Units.CrewDeployEnabled = deploy;
                            Building house = CrewHouse(s, seed);
                            s.Buildings.IgniteForTest(house, 1);
                            FireTruck q = s.Units.Trucks[0];
                            SendTo(s, q, house, dt, 50f);
                            s.Buildings.SetIntensityForTest(house, 50f);
                            int n = 0;
                            bool spraying = false;
                            while (house.IsBurning && n < 12000) { q.RefillForTest(); s.Advance(dt); n++; spraying |= q.Crew.State == CrewState.Spraying; }
                            times.Add(n);
                            if (deploy && spraying) drawn = 1;
                        }
                        ok &= Expect(report, times[0] == times[1] && drawn == 1,
                            $"시드 {seed} ① 4단계 전후 같은 불 끄는 틱 {times[0]} → {times[1]} · 대원이 내려 분사 {drawn == 1}");
                    }

                    // ② 거절 · ③ 철수 · 회복.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                        Building house = CrewHouse(s, seed);
                        s.Buildings.IgniteForTest(house, 1);
                        var trucks = s.Units.Trucks.ToList();
                        for (int i = 0; i < 3; i++) SendTo(s, trucks[i], house, dt, 40f);
                        s.Buildings.SetIntensityForTest(house, 61f);
                        bool tooHot = !s.Units.OrderEnter(s.Grid, trucks[0], house, out string hot) && hot == "불이 너무 셈 (60 이하)";
                        s.Buildings.SetIntensityForTest(house, 60f);
                        bool first = s.Units.OrderEnter(s.Grid, trucks[0], house, out _);
                        bool second = s.Units.OrderEnter(s.Grid, trucks[1], house, out _);
                        bool third = !s.Units.OrderEnter(s.Grid, trucks[2], house, out string full) && full == "2팀 진입 중";
                        ok &= Expect(report, tooHot && first && second && third,
                            $"시드 {seed} ② 61 거절 「{hot}」 · 60 진입 · 셋째 팀 「{full}」");

                        bool working = Until(s, dt, 6000, () => trucks[0].Crew.Working && trucks[1].Crew.Working,
                            () => { s.Buildings.SetIntensityForTest(house, 40f); trucks[0].RefillForTest(); trucks[1].RefillForTest(); });
                        s.Units.CrewMessages.Clear();
                        s.Buildings.SetIntensityForTest(house, 80f);
                        s.Advance(dt);
                        bool left = trucks[0].Crew.State != CrewState.Inside && trucks[1].Crew.State != CrewState.Inside &&
                                    s.Units.CrewMessages.Contains("대원 철수 · 불이 너무 셈");
                        bool back = Until(s, dt, 200, () => trucks[0].Crew.State == CrewState.Aboard && trucks[1].Crew.State == CrewState.Aboard,
                            () => s.Buildings.SetIntensityForTest(house, 70f));
                        ok &= Expect(report, working && left && back, $"시드 {seed} ③ 80에서 스스로 철수 {left} · 차로 돌아옴 {back}");

                        // 부상 100번 · 2분 회복.
                        int injured = 0, tries = 0, recoveredTicks = 0;
                        void Hold() { s.Buildings.SetIntensityForTest(house, 40f); foreach (FireTruck w in trucks) w.RefillForTest(); }
                        foreach (FireTruck t in trucks) if (t.Crew.Injured > 0f) Until(s, dt, 2000, () => t.Crew.Injured <= 0f, Hold);
                        for (int k = 0; k < 100; k++)
                        {
                            FireTruck t = trucks[k % 3];
                            if (!house.IsBurning) s.Buildings.IgniteForTest(house, 1);
                            s.Buildings.SetIntensityForTest(house, 40f);
                            if (!EnterAndWork(s, t, house, dt, 40f) && !(SendTo(s, t, house, dt, 40f) && EnterAndWork(s, t, house, dt, 40f))) continue;
                            tries++;
                            s.Buildings.SetIntensityForTest(house, 85f);
                            s.Advance(dt);
                            s.Buildings.SetIntensityForTest(house, 40f);
                            if (t.Crew.Injured > 0f)
                            {
                                injured++;
                                bool refused = !s.Units.OrderEnter(s.Grid, t, house, out string why) && why.StartsWith("부상 · ");
                                if (recoveredTicks == 0 && refused)
                                {
                                    int n = 0;
                                    while (t.Crew.Injured > 0f && n < 2000) { Hold(); s.Advance(dt); n++; }
                                    recoveredTicks = n + 1;
                                }
                                else Until(s, dt, 2000, () => t.Crew.Injured <= 0f, Hold);
                            }
                            Until(s, dt, 200, () => t.Crew.State == CrewState.Aboard, Hold);
                        }
                        float recovery = Real(recoveredTicks);
                        ok &= Expect(report, tries == 100 && injured is >= 18 and <= 42 && recovery is > 118f and < 122f,
                            $"시드 {seed} ③ 부상 {injured}/{tries}번(설정 {config.CrewInjuryChance * 100f:F0}%) · 회복 1배속 {recovery:F1}초(설정 {config.CrewInjurySeconds:F0})");
                    }

                    // ④ 다른 명령 · 물 떨어짐 · ⑤ 저장 왕복.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                        Building house = CrewHouse(s, seed);
                        s.Buildings.IgniteForTest(house, 1);
                        FireTruck q = s.Units.Trucks[0];
                        // 밖에서 끄던 팀 — 떠날 때 1초 안(2026-12-24).
                        SendTo(s, q, house, dt, 40f);
                        bool outside = Until(s, dt, 600, () => q.Crew.State == CrewState.Spraying, () => { s.Buildings.SetIntensityForTest(house, 40f); q.RefillForTest(); });
                        float outWait = Real(LeaveTicks(s, q, house, dt));
                        ok &= Expect(report, outside && q.Crew.State == CrewState.Aboard && outWait <= config.CrewBoardMaxSeconds + .35f,
                            $"시드 {seed} ④ 밖에서 끄던 대원 — 태우고 출발 · 기다림 1배속 {outWait:F1}초(최대 {config.CrewBoardMaxSeconds:F0})");

                        // 낮은 건물 안에 있던 팀 — 나와 타기까지 3초 안.
                        SendTo(s, q, house, dt, 40f);
                        bool inside = EnterAndWork(s, q, house, dt, 40f);
                        float waited = Real(LeaveTicks(s, q, house, dt));
                        bool boarded = q.Crew.State == CrewState.Aboard;
                        ok &= Expect(report, inside && boarded && waited <= config.CrewExitBoardMaxSecondsLow + .35f,
                            $"시드 {seed} ④ 낮은 건물 안에서 — 나와 타고 출발 {boarded} · 기다림 1배속 {waited:F1}초(최대 {config.CrewExitBoardMaxSecondsLow:F0})");

                        // 고층 안에 있던 팀 — 5초 안.
                        {
                            using GameSession h = NewLadderSession(quiet, catalog, seed, 3, 0, stationStorage: true);
                            Building tower = FarHighRise(h, config, seed, config.HighRiseFireMinFloor);
                            h.Buildings.IgniteForTest(tower, config.HighRiseFireMinFloor);
                            FireTruck t = h.Units.Trucks[0];
                            bool towerInside = SendTo(h, t, tower, dt, 40f) && EnterAndWork(h, t, tower, dt, 40f);
                            float highWait = Real(LeaveTicks(h, t, tower, dt));
                            ok &= Expect(report, towerInside && t.Crew.State == CrewState.Aboard && highWait <= config.CrewExitBoardMaxSecondsHigh + .35f,
                                $"시드 {seed} ④ 고층 안에서 — 나와 타고 출발 · 기다림 1배속 {highWait:F1}초(최대 {config.CrewExitBoardMaxSecondsHigh:F0})");
                        }

                        SendTo(s, q, house, dt, 40f);
                        inside = EnterAndWork(s, q, house, dt, 40f);
                        Vector2 spot = q.Position;
                        q.SetStateForTest(0f, q.Activity);
                        bool wet = q.HydrantPoint != null || q.TenderSource != null;
                        int left = 0;
                        while (Vector2.Distance(q.Position, spot) < .05f && left < 300 && !wet) { s.Buildings.SetIntensityForTest(house, 40f); s.Advance(dt); left++; wet = q.HydrantPoint != null; }
                        ok &= Expect(report, inside && (wet ? q.Crew.State == CrewState.Inside : q.Crew.State == CrewState.Aboard),
                            $"시드 {seed} ④ 물 떨어짐 — {(wet ? "소화전에 이어져 안 나옴" : "대원이 먼저 나온 뒤 급수하러 감")} · 대원 {q.Crew.State}");

                        // ⑤ 저장 왕복 — 진입 중 · 부상 팀. ④에서 물이 떨어진 팀의 재진입 대기는 풀고 시작한다(안 풀면 혼자 들어가 80 철수 때 다칠 수 있다).
                        s.Units.CancelEntry(s.Grid, q);
                        q.RefillForTest();
                        Until(s, dt, 600, () => q.Crew.State == CrewState.Aboard, () => s.Buildings.SetIntensityForTest(house, 40f));
                        FireTruck r = s.Units.Trucks[1];
                        SendTo(s, r, house, dt, 40f);
                        for (int k = 0; k < 20 && r.Crew.Injured <= 0f; k++)
                        {
                            if (!EnterAndWork(s, r, house, dt, 40f)) break;
                            s.Buildings.SetIntensityForTest(house, 85f);
                            s.Advance(dt);
                            s.Buildings.SetIntensityForTest(house, 40f);
                            Until(s, dt, 200, () => r.Crew.State == CrewState.Aboard, () => s.Buildings.SetIntensityForTest(house, 40f));
                        }
                        SendTo(s, q, house, dt, 40f);
                        inside = EnterAndWork(s, q, house, dt, 40f);
                        float injuredBefore = r.Crew.Injured;
                        CrewState stateBefore = q.Crew.State;
                        LoadResult read = SaveService.Parse(JsonUtility.ToJson(s.Capture()));
                        using var target = new GameSession(quiet, catalog, 1, stationStorage: true, cityFires: true);
                        target.Grid.Quiet = true;
                        target.Apply(read.Snapshot, 1);
                        FireTruck q2 = target.Units.Trucks[0], r2 = target.Units.Trucks[1];
                        ok &= Expect(report, inside && read.Ok && q2.Crew.State == stateBefore && q2.Crew.BuildingId == house.Id &&
                                             injuredBefore > 0f && Mathf.Abs(r2.Crew.Injured - injuredBefore) < .01f,
                            $"시드 {seed} ⑤ 저장 왕복 — 진입 중 {stateBefore} → {q2.Crew.State} · 부상 {injuredBefore:F1} → {r2.Crew.Injured:F1}초");
                        JsonUtility.FromJsonOverwrite("{}", read.Snapshot);
                        read.Snapshot.crews = null;
                        using var old = new GameSession(quiet, catalog, 1, stationStorage: true, cityFires: true);
                        old.Grid.Quiet = true;
                        old.Apply(read.Snapshot, 1);
                        ok &= Expect(report, old.Units.Trucks.All(t => t.Crew.State == CrewState.Aboard), $"시드 {seed} ⑤ 대원 기록 없는 옛 저장 — 전부 탑승");
                    }

                    // ⑥ 낮은 건물 세기 50 — 소방차 1대 대 1대 + 진입.
                    {
                        var line = new List<string>();
                        foreach (bool enter in new[] { false, true })
                        {
                            using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                            Building house = CrewHouse(s, seed);
                            s.Buildings.IgniteForTest(house, 1);
                            FireTruck q = s.Units.Trucks[0];
                            SendTo(s, q, house, dt, 50f);
                            s.Buildings.SetIntensityForTest(house, 50f);
                            if (enter) s.Units.OrderEnter(s.Grid, q, house, out _);
                            int n = 0;
                            while (house.IsBurning && n < 12000) { q.RefillForTest(); s.Advance(dt); n++; }
                            line.Add($"{(enter ? "1대 + 진입" : "1대만")} {Real(n):F0}초({(house.State == BuildingState.Collapsed ? "무너짐" : house.IsBurning ? "못 끔" : "꺼짐")})");
                        }
                        report.AppendLine($"  · 시드 {seed} 낮은 건물 세기 50 (1배속) — {string.Join(" · ", line)}");
                    }
                }

            }
            finally { Object.DestroyImmediate(quiet); }
            return ok;
        }

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Crew High Rise")]
        public static void RunCrewHighRise() => Run("소방차 대원 · 고층 10건", CheckCrewHighRise);

        /// <summary>
        /// 고층 10건(시작 세기 40 · 실제 물 규칙 · 2026-12-24). 팀은 처음 쏘기 시작하면 한 번 누르고, 물 채우러 다녀오면 게임이 스스로 다시 넣는다.
        /// 80 철수 · 부상 뒤에는 사람이 다시 누르듯 다시 들여보낸다(자동 재진입은 물 때문에 나갔을 때만).
        /// </summary>
        private static bool CheckCrewHighRise(StringBuilder report)
        {
            var (config, catalog) = Assets();
            SimConfig quiet = QuietCityConfig(config);
            float dt = config.TickInterval, rate = config.PlaybackRate;
            float Real(int ticks) => ticks * dt / rate;
            int bestOfTwoPlusOne = 0;
            try
            {
                report.AppendLine("  · 고층 10건(시작 세기 40 · 실제 물 규칙 · 진입은 도착해 쏘기 시작한 뒤)");
                foreach (var (name, pumpers, teams) in new[] { ("소방차 2대만", 2, 0), ("소방차 2대 + 진입 1팀", 2, 1), ("소방차 2대 + 진입 2팀", 2, 2),
                             ("소방차 3대만", 3, 0), ("소방차 3대 + 진입 2팀", 3, 2) })
                {
                    int wins = 0, cases = 0, retreats = 0, hurt = 0, orders = 0, resumes = 0;
                    long workTicks = 0;
                    var notes = new Dictionary<string, int>();
                    var minutes = new List<float>();
                    var outcomes = new List<string>();
                    for (int k = 0; k < 10; k++)
                    {
                        int seed = new[] { 101, 202, 303 }[k % 3] + 1000 * (k / 3);
                        int floor = config.HighRiseFireMinFloor + k % (config.HighRiseFireMaxFloor - config.HighRiseFireMinFloor + 1);
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 3, 0, stationStorage: true);
                        Building tower = FarHighRise(s, config, seed, floor);
                        if (tower == null) continue;
                        cases++;
                        s.Buildings.IgniteForTest(tower, floor);
                        s.Buildings.SetIntensityForTest(tower, 40f);
                        var sent = s.Units.Trucks.Take(pumpers).ToList();
                        s.Units.SelectInBox(u => sent.Contains(u as FireTruck));
                        s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                        int n = 0;
                        float peak = 40f;
                        while (tower.IsBurning && n < 24000)
                        {
                            s.Advance(dt);
                            n++;
                            peak = Mathf.Max(peak, tower.Intensity);
                            foreach (FireTruck q in sent) if (q.Crew.Working) workTicks++;
                            foreach (string m in s.Units.CrewMessages) notes[m] = notes.GetValueOrDefault(m) + 1;
                            s.Units.CrewMessages.Clear();
                            if (teams == 0) continue;
                            int held = sent.Count(q => q.Crew.Committed || q.Crew.Resume >= 0);
                            foreach (FireTruck q in sent)
                                if (held < teams && !q.Crew.Committed && q.Crew.Resume < 0 && q.Crew.State != CrewState.Returning &&
                                    q.WaterFlowThisTick && q.LastSprayBuildingId == tower.Id && s.Units.OrderEnter(s.Grid, q, tower, out _)) { held++; orders++; }
                        }
                        retreats += s.Units.CrewRetreats;
                        hurt += s.Units.CrewInjuries;
                        resumes += s.Units.CrewResumes;
                        bool won = !tower.IsBurning && tower.State != BuildingState.Collapsed;
                        if (won) { wins++; minutes.Add(Real(n) / 60f); }
                        outcomes.Add($"{(won ? "○" : tower.State == BuildingState.Collapsed ? "×" : "△")}{Real(n) / 60f:F0}분/최대 {peak:F0}");
                    }
                    if (teams == 1 && pumpers == 2) bestOfTwoPlusOne = wins;
                    report.AppendLine($"    {name}: 진화 {wins}/{cases} · 걸린 시간(1배속) 평균 {(minutes.Count > 0 ? minutes.Average() : 0f):F1}분 · " +
                                      $"최대 {(minutes.Count > 0 ? minutes.Max() : 0f):F1}분 · 철수 {retreats} · 부상 {hurt}" +
                                      (teams > 0 ? $" · 진입 명령 {orders} · 자동 재진입 {resumes} · 팀이 안에서 일한 시간(1배속) 합 {workTicks * dt / rate:F0}초 · 알림 {string.Join(" / ", notes.Select(p => $"{p.Key}×{p.Value}"))}" : ""));
                    report.AppendLine($"      건별(○ 진화 × 무너짐 △ 시간 초과): {string.Join(" · ", outcomes)}");
                }
            }
            finally { Object.DestroyImmediate(quiet); }
            // 목표(8/10)는 보고만 — 못 미쳐도 다른 수치는 안 바꾼다(지시).
            report.AppendLine($"  · 목표: 2대 + 진입 1팀 8/10 이상 — 결과 {bestOfTwoPlusOne}/10");
            return true;
        }
    }
}
