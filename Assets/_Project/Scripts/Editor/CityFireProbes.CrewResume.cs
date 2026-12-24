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
    /// 대원 다시 들어가기 · 화살표(2026-12-24 · claude/crew-tune). 3시드.
    ///   ① 물 채우러 나간 팀이 돌아와 스스로 다시 들어간다(+ 나가 있는 동안 저장 왕복) ② 돌아왔을 때 60을 넘으면 밖에서 끄다가 60 이하에서 들어간다
    ///   ③ 버튼으로 뺀 팀 ④ 80 철수(안 다침) ⑤ 다친 팀 — 셋은 다시 안 들어간다 ⑥ 화살표 ▲ – ▼ ▼▼.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Crew Resume")]
        public static void RunCrewResume() => Run("대원 다시 들어가기 · 화살표", CheckCrewResume);

        private static bool CheckCrewResume(StringBuilder report)
        {
            var (config, catalog) = Assets();
            SimConfig quiet = QuietCityConfig(config);
            bool ok = true;
            float dt = config.TickInterval;
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    // ①② 물 채우러 나갔다 다시 — ① 40(저장 왕복 포함) · ② 70으로 올렸다가 55로.
                    foreach (bool hot in new[] { false, true })
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                        Building house = CrewHouse(s, seed);
                        s.Buildings.IgniteForTest(house, 1);
                        FireTruck q = s.Units.Trucks[0];
                        SendTo(s, q, house, dt, 40f);
                        bool inside = EnterAndWork(s, q, house, dt, 40f);
                        Vector2 parked = q.Position;
                        q.SetStateForTest(0f, q.Activity);
                        float away = 0f;
                        bool left = Until(s, dt, 600, () => q.Crew.Resume == house.Id && q.Crew.State == CrewState.Aboard && Vector2.Distance(q.Position, parked) > 1f,
                            () => { s.Buildings.SetIntensityForTest(house, 40f); });
                        string label = $"시드 {seed} {(hot ? "②" : "①")} 물 채우러 나감(대원 태우고 · 재진입 대기 {q.Crew.Resume == house.Id})";
                        if (!hot)
                        {
                            // 저장 왕복 — 나가 있는 동안 저장 · 불러온 쪽에서도 스스로 다시 들어간다.
                            LoadResult read = SaveService.Parse(JsonUtility.ToJson(s.Capture()));
                            using var target = new GameSession(quiet, catalog, 1, stationStorage: true, cityFires: true);
                            target.Grid.Quiet = true;
                            target.Apply(read.Snapshot, 1);
                            FireTruck q2 = target.Units.Trucks[0];
                            Building house2 = target.Buildings.All[house.Id];
                            bool kept = read.Ok && q2.Crew.Resume == house.Id;
                            bool again2 = Until(target, dt, 6000, () => q2.Crew.Working, () => target.Buildings.SetIntensityForTest(house2, 40f));
                            ok &= Expect(report, inside && left && kept && again2 && target.Units.CrewResumes == 1,
                                $"{label} · 저장 왕복 뒤 {(kept ? "기억함" : "잊음")} · 돌아와 자동 재진입 {again2}");
                        }
                        bool waited = true;
                        if (hot)
                        {
                            bool outside = Until(s, dt, 6000, () => q.Crew.State == CrewState.Spraying && q.WaterFlowThisTick, () => s.Buildings.SetIntensityForTest(house, 70f));
                            for (int i = 0; i < 100; i++) { s.Buildings.SetIntensityForTest(house, 70f); q.RefillForTest(); s.Advance(dt); waited &= !q.Crew.Committed; }
                            bool in55 = Until(s, dt, 600, () => q.Crew.Working, () => { s.Buildings.SetIntensityForTest(house, 55f); q.RefillForTest(); });
                            ok &= Expect(report, inside && left && outside && waited && in55 && s.Units.CrewResumes == 1,
                                $"{label} · 70에서는 밖에서 끔 {outside && waited} · 55로 내려가니 들어감 {in55}");
                        }
                        else
                        {
                            bool again = Until(s, dt, 6000, () => q.Crew.Working, () => s.Buildings.SetIntensityForTest(house, 40f));
                            ok &= Expect(report, inside && left && again && s.Units.CrewResumes == 1,
                                $"{label} · 돌아와 자동 재진입 {again}(버튼 안 누름)");
                        }
                    }

                    // ③ 버튼 — 물 채우는 동안 눌러 빼면 돌아와도 안 들어간다.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                        Building house = CrewHouse(s, seed);
                        s.Buildings.IgniteForTest(house, 1);
                        FireTruck q = s.Units.Trucks[0];
                        SendTo(s, q, house, dt, 40f);
                        bool inside = EnterAndWork(s, q, house, dt, 40f);
                        q.SetStateForTest(0f, q.Activity);
                        bool left = Until(s, dt, 600, () => q.Crew.Resume == house.Id && q.Crew.State == CrewState.Aboard, () => s.Buildings.SetIntensityForTest(house, 40f));
                        s.Units.CancelEntry(s.Grid, q);
                        bool back = Until(s, dt, 6000, () => q.WaterFlowThisTick && q.LastSprayBuildingId == house.Id, () => s.Buildings.SetIntensityForTest(house, 40f));
                        bool stayed = true;
                        for (int i = 0; i < 100; i++) { s.Buildings.SetIntensityForTest(house, 40f); q.RefillForTest(); s.Advance(dt); stayed &= !q.Crew.Committed && !q.Crew.Working; }
                        ok &= Expect(report, inside && left && back && stayed && s.Units.CrewResumes == 0, $"시드 {seed} ③ 버튼으로 뺀 팀 — 돌아와 뿌려도 안 들어감 {stayed}");
                    }

                    // ④⑤ 80 철수 — 안 다친 팀 · 다친 팀(회복 뒤에도) 둘 다 다시 안 들어간다.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                        Building house = CrewHouse(s, seed);
                        s.Buildings.IgniteForTest(house, 1);
                        FireTruck q = s.Units.Trucks[0];
                        void Hold40() { s.Buildings.SetIntensityForTest(house, 40f); q.RefillForTest(); }
                        bool sawFine = false, sawHurt = false, fineStayed = false, hurtStayed = false;
                        for (int attempt = 0; attempt < 40 && !(sawFine && sawHurt); attempt++)
                        {
                            if (!EnterAndWork(s, q, house, dt, 40f) && !(SendTo(s, q, house, dt, 40f) && EnterAndWork(s, q, house, dt, 40f))) continue;
                            s.Buildings.SetIntensityForTest(house, 85f);
                            s.Advance(dt);
                            bool hurt = q.Crew.Injured > 0f;
                            if (hurt) Until(s, dt, 3000, () => q.Crew.Injured <= 0f, Hold40);
                            Until(s, dt, 200, () => q.Crew.State == CrewState.Aboard || q.Crew.State == CrewState.Spraying, Hold40);
                            bool stayed = true;
                            for (int i = 0; i < 100; i++) { Hold40(); s.Advance(dt); stayed &= !q.Crew.Committed && !q.Crew.Working && q.Crew.Resume < 0; }
                            if (hurt && !sawHurt) { sawHurt = true; hurtStayed = stayed; }
                            if (!hurt && !sawFine) { sawFine = true; fineStayed = stayed; }
                        }
                        ok &= Expect(report, sawFine && fineStayed && s.Units.CrewResumes == 0, $"시드 {seed} ④ 80 철수(안 다침) — 다시 안 들어감 {fineStayed}");
                        ok &= Expect(report, sawHurt && hurtStayed, $"시드 {seed} ⑤ 다친 팀 — 회복 뒤에도 안 들어감 {hurtStayed}");
                    }

                    // ⑥ 화살표 — 낮은 건물: 아무도 없음 ▲ · 소방차 1대 ▼ · + 진입 ▼▼.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                        Building house = CrewHouse(s, seed);
                        s.Buildings.IgniteForTest(house, 1);
                        for (int i = 0; i < 20; i++) { s.Buildings.SetIntensityForTest(house, 40f); s.Advance(dt); }
                        int none = Bushfire.FireSimRunner.TrendStep(house, quiet);
                        FireTruck q = s.Units.Trucks[0];
                        SendTo(s, q, house, dt, 40f);
                        for (int i = 0; i < 20; i++) { s.Buildings.SetIntensityForTest(house, 40f); q.RefillForTest(); s.Advance(dt); }
                        int one = Bushfire.FireSimRunner.TrendStep(house, quiet);
                        float oneRate = house.TrendPerGameMinute;
                        bool inside = EnterAndWork(s, q, house, dt, 40f);
                        for (int i = 0; i < 20; i++) { s.Buildings.SetIntensityForTest(house, 40f); q.RefillForTest(); s.Advance(dt); }
                        int both = Bushfire.FireSimRunner.TrendStep(house, quiet);
                        ok &= Expect(report, none == 1 && one == -1 && inside && both == -2,
                            $"시드 {seed} ⑥ 낮은 건물 — 아무도 없음 {none}(▲) · 소방차 1대 {one}(▼ {oneRate:F1}/분) · + 진입 {both}(▼▼ {house.TrendPerGameMinute:F1}/분)");
                    }

                    // ⑥ 고층 — 1대 ▲ · 2대 – · 2대 + 진입 1팀 ▼.
                    {
                        using GameSession h = NewLadderSession(quiet, catalog, seed, 3, 0, stationStorage: true);
                        Building tower = FarHighRise(h, config, seed, config.HighRiseFireMinFloor);
                        h.Buildings.IgniteForTest(tower, config.HighRiseFireMinFloor);
                        FireTruck a = h.Units.Trucks[0], b = h.Units.Trucks[1];
                        SendTo(h, a, tower, dt, 40f);
                        for (int i = 0; i < 20; i++) { h.Buildings.SetIntensityForTest(tower, 40f); a.RefillForTest(); h.Advance(dt); }
                        int one = Bushfire.FireSimRunner.TrendStep(tower, quiet);
                        SendTo(h, b, tower, dt, 40f);
                        for (int i = 0; i < 20; i++) { h.Buildings.SetIntensityForTest(tower, 40f); a.RefillForTest(); b.RefillForTest(); h.Advance(dt); }
                        int two = Bushfire.FireSimRunner.TrendStep(tower, quiet);
                        bool inside = EnterAndWork(h, a, tower, dt, 40f);
                        for (int i = 0; i < 20; i++) { h.Buildings.SetIntensityForTest(tower, 40f); a.RefillForTest(); b.RefillForTest(); h.Advance(dt); }
                        int with = Bushfire.FireSimRunner.TrendStep(tower, quiet);
                        ok &= Expect(report, one == 1 && two == 0 && inside && with == -1,
                            $"시드 {seed} ⑥ 고층 — 1대 {one}(▲) · 2대 {two}(–) · 2대 + 진입 {with}(▼ {tower.TrendPerGameMinute:F1}/분 · 소방력 {tower.FirePower:0.#})");
                    }
                }
            }
            finally { Object.DestroyImmediate(quiet); }
            return ok;
        }
    }
}
