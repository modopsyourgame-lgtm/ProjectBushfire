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
    /// 돌아갈 불(2026-12-22 · 사람 결정 · 브랜치 claude/ladder-truck). 물이 0이 되어 기지로 간 차는 맡던 불을 기억하고, 가득 채우면 다시 간다.
    ///   ⑬-1 낮은 건물 불(사다리차 없음) — 기지(300m 넘게 먼 불)에서 채우고 돌아와 끈다.
    ///   ⑬-2 불이 먼저 꺼짐 → 안 돌아간다. ⑬-3 사람이 다른 명령 → 안 돌아간다. ⑬-4 사다리차가 없어도 고층 불로 돌아간다(2026-12-23).
    ///   ⑬-5 가는 도중 불이 꺼짐 → 기존 규칙(다음 불 150m, 없으면 기지).
    ///   ⑬-6 저장 · 불러오기 — 기억이 왕복하고 불러온 뒤 다시 출발한다. 형식 10(기억 없는 옛 저장)도 열린다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Return To Fire")]
        public static void RunReturnToFire() => Run("돌아갈 불", CheckReturnToFire);

        /// <summary>기지에서 300m 넘게 떨어진 낮은 건물(불 자리 1층) — 「거리 제한 없음」을 보이게.</summary>
        private static Building FarLowBuilding(GameSession s, int seed) =>
            s.Buildings.All.Where(b => b.State == BuildingState.Intact && b.CanIgnite && b.Height == BuildingHeight.Low &&
                                       Vector2.Distance(b.Center, s.Units.Station.Cell) is > 18f and < 45f)
                .OrderBy(b => ((uint)b.Id * 2654435761u ^ (uint)seed * 40503u) % 9973).FirstOrDefault();

        private static bool AtBase(GameSession s, FireTruck t) => t.CurrentCell == s.Units.Station.EntranceCell;

        /// <summary>차를 그 건물에 보내 분사를 시작시킨 뒤, 남은 물을 적게 해 빈 탱크로 기지로 돌려보낸다. 기지에 도착하지 않은 채(돌아가는 중) 참을 돌려준다.</summary>
        private static bool SendAndDrain(GameSession s, FireTruck truck, Building building, float dt)
        {
            s.Buildings.IgniteForTest(building);
            s.Units.SelectOnly(truck);
            s.Units.CommandAt(s.Grid, building.Footprint.position, useRoads: true);
            for (int i = 0; i < 9000 && truck.BuildingSprayTicks == 0; i++) { s.Buildings.SetIntensityForTest(building, 30f); s.Advance(dt); }
            if (truck.BuildingSprayTicks == 0) return false;
            truck.SetStateForTest(20f, truck.Activity);
            for (int i = 0; i < 600 && truck.ReturnBuildingId < 0; i++) { s.Buildings.SetIntensityForTest(building, 30f); s.Advance(dt); }
            return truck.ReturnBuildingId == building.Id && truck.EmptyReturnTrips >= 1;
        }

        private static bool CheckReturnToFire(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            SimConfig quiet = QuietCityConfig(config);
            TurnHydrantsOff(quiet);   // 이 검사는 기지 흐름을 잰다(소화전 흐름은 Probe Hydrant Water)
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    // ⑬-1 채우고 돌아와 끈다
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 1, 0, stationStorage: true);
                        FireTruck t = s.Units.Trucks[0];
                        Building b = FarLowBuilding(s, seed);
                        if (b == null || !SendAndDrain(s, t, b, dt)) { ok &= Expect(report, false, $"시드 {seed} ⑬-1 준비 실패({t.StatusText})"); continue; }
                        float farthest = Vector2.Distance(b.Center, s.Units.Station.Cell) * 20f;
                        int before = t.BuildingSprayTicks;
                        bool filled = false;
                        for (int i = 0; i < 18000 && b.IsBurning; i++)
                        {
                            if (t.BuildingSprayTicks == before) s.Buildings.SetIntensityForTest(b, 30f);   // 돌아올 때까지만 붙잡는다
                            s.Advance(dt);
                            filled |= AtBase(s, t) && t.Water >= t.WaterCapacity - 1f;
                        }
                        ok &= Expect(report, filled && !b.IsBurning && b.State != BuildingState.Collapsed && t.BuildingSprayTicks > before && t.ReturnBuildingId < 0,
                            $"시드 {seed} ⑬-1 낮은 불 #{b.Id}(기지에서 {farthest:F0}m) — 빈 탱크 {t.EmptyReturnTrips}회 · 가득 채움 {filled} · 돌아와 분사 {t.BuildingSprayTicks - before}틱 · 불 {(b.IsBurning ? "타는 중" : b.State == BuildingState.Collapsed ? "무너짐" : "꺼짐")} · 기억 {t.ReturnBuildingId}");
                    }

                    // ⑬-2 불이 먼저 꺼짐 · ⑬-3 사람 명령 · ⑬-5 가는 도중 꺼짐
                    foreach (string mode in new[] { "⑬-2 불이 먼저 꺼짐", "⑬-3 사람이 다른 명령", "⑬-5 가는 도중 꺼짐" })
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 1, 0, stationStorage: true);
                        FireTruck t = s.Units.Trucks[0];
                        Building b = FarLowBuilding(s, seed);
                        if (b == null || !SendAndDrain(s, t, b, dt)) { ok &= Expect(report, false, $"시드 {seed} {mode} 준비 실패"); continue; }
                        if (mode.StartsWith("⑬-2")) s.Buildings.SetIntensityForTest(b, 0f);
                        if (mode.StartsWith("⑬-3")) { s.Units.SelectOnly(t); s.Units.CommandAt(s.Grid, s.Units.Station.Cell, useRoads: true); }
                        bool ok1 = true;
                        int spray = t.BuildingSprayTicks;
                        if (mode.StartsWith("⑬-5"))
                        {
                            // 기지에서 채우고 떠날 때까지 붙잡은 뒤, 가는 길에서 불을 끈다.
                            bool left = false;
                            for (int i = 0; i < 18000 && !left; i++)
                            {
                                s.Buildings.SetIntensityForTest(b, 30f);
                                s.Advance(dt);
                                left = !AtBase(s, t) && t.Water >= t.WaterCapacity - 1f && t.Activity == TruckActivity.Moving;
                            }
                            ok1 = left;
                            for (int i = 0; i < 40; i++) { s.Buildings.SetIntensityForTest(b, 30f); s.Advance(dt); }
                            s.Buildings.SetIntensityForTest(b, 0f);
                            spray = t.BuildingSprayTicks;
                        }
                        for (int i = 0; i < 6000; i++)
                        {
                            if (mode.StartsWith("⑬-3") && b.IsBurning) s.Buildings.SetIntensityForTest(b, 30f);   // 불은 계속 타는데도 안 돌아가야 한다
                            s.Advance(dt);
                        }
                        ok &= Expect(report, ok1 && t.ReturnBuildingId < 0 && t.BuildingSprayTicks == spray && AtBase(s, t) && t.Water >= t.WaterCapacity - 1f,
                            $"시드 {seed} {mode} — 다시 분사 {t.BuildingSprayTicks - spray}틱 · 기지에 있음 {AtBase(s, t)} · 물 {t.Water:F0}L · 기억 {t.ReturnBuildingId}" + (mode.StartsWith("⑬-5") ? $" · 출발했었음 {ok1}" : ""));
                    }

                    // ⑬-4 사다리차 없음 — 높은 불(7층)에 대주던 차가 비었는데 사다리차가 딴 데로 갔다 → 일반 소방차도 돌아간다(2026-12-23 높이 제한 없음)
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 1, 1, stationStorage: true);
                        FireTruck a = s.Units.Trucks[0];
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        Building tower = NearestTower(s);
                        s.Buildings.IgniteForTest(tower, 7);
                        if (!DeployLadderOn(s, ladder, tower, dt)) { ok &= Expect(report, false, $"시드 {seed} ⑬-4 사다리차를 못 폈다"); continue; }
                        s.Units.SelectOnly(a);
                        s.Units.CommandAt(s.Grid, RoadNear(s, tower), useRoads: true);   // 땅을 찍어 보낸다 — 자동 대주기
                        for (int i = 0; i < 9000 && ladder.Supplier != a; i++) { s.Buildings.SetIntensityForTest(tower, 30f); if (ladder.Supplier == null) ladder.RefillForTest(); s.Advance(dt); }
                        if (ladder.Supplier != a) { ok &= Expect(report, false, $"시드 {seed} ⑬-4 대주기 준비 실패({a.StatusText})"); continue; }
                        a.SetStateForTest(10f, a.Activity);
                        for (int i = 0; i < 600 && a.ReturnBuildingId < 0; i++) { s.Buildings.SetIntensityForTest(tower, 30f); s.Advance(dt); }
                        bool remembered = a.ReturnBuildingId == tower.Id;
                        // 사다리차를 불에서 뺀다 — 그 불에서 400m 넘는 도로로 보낸다(「소방서로 복귀」 명령은 기존 규칙상 충전 뒤 맡던 불로 다시 가므로 안 쓴다).
                        Vector2Int away = default;
                        for (int r = 25; r <= 60 && away == default; r += 5)
                            for (int dx = -r; dx <= r && away == default; dx++)
                            {
                                var c = new Vector2Int(Mathf.FloorToInt(tower.Center.x) + dx, Mathf.FloorToInt(tower.Center.y) + r);
                                if (s.Grid.VehicleCanStandAt(c.x, c.y)) away = c;
                            }
                        s.Units.SelectOnly(ladder);
                        s.Units.CommandAt(s.Grid, away, useRoads: true);
                        bool wentBack = false;
                        for (int i = 0; i < 9000; i++)
                        {
                            s.Buildings.SetIntensityForTest(tower, 30f);
                            s.Advance(dt);
                            wentBack |= a.SupportBuilding == tower || a.BuildingJob == tower;   // 번진 다른 불을 맡는 것은 기존 규칙이라 상관없다
                        }
                        ok &= Expect(report, remembered && a.ReturnBuildingId < 0 && wentBack,
                            $"시드 {seed} ⑬-4 사다리차 없음(7층) — 비운 뒤 기억 {remembered} · 다시 그 불로 감 {wentBack} · 기억 {a.ReturnBuildingId} · 사다리차 {Vector2.Distance(ladder.Position, tower.Center) * 20f:F0}m");
                    }

                    // ⑬-6 저장 · 불러오기
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 1, 0, stationStorage: true);
                        FireTruck t = s.Units.Trucks[0];
                        Building b = FarLowBuilding(s, seed);
                        if (b == null || !SendAndDrain(s, t, b, dt)) { ok &= Expect(report, false, $"시드 {seed} ⑬-6 준비 실패"); continue; }
                        GameSnapshot save = s.Capture();
                        string json = JsonUtility.ToJson(save);
                        var parsed = SaveService.Parse(json);
                        string oldJson = json.Replace("\"version\":" + GameSnapshot.CurrentVersion, "\"version\":10");
                        int at = oldJson.IndexOf("\"returnFires\":", System.StringComparison.Ordinal);
                        int end = oldJson.IndexOf(']', at);
                        oldJson = oldJson.Remove(at, end - at + 2);   // 배열과 뒤의 쉼표
                        var old = SaveService.Parse(oldJson);
                        using GameSession loaded = NewLadderSession(quiet, catalog, seed, 1, 0, stationStorage: true);
                        loaded.Apply(parsed.Snapshot, 7);
                        FireTruck lt = loaded.Units.Trucks[0];
                        bool restored = lt.ReturnBuildingId == b.Id;
                        Building lb = loaded.Buildings.All[b.Id];
                        for (int i = 0; i < 18000 && lb.IsBurning; i++) { if (lt.BuildingSprayTicks == 0) loaded.Buildings.SetIntensityForTest(lb, 30f); loaded.Advance(dt); }
                        ok &= Expect(report, save.version == GameSnapshot.CurrentVersion && save.returnFires.Count == 1 && restored && lt.BuildingSprayTicks > 0 && !lb.IsBurning &&
                                             old.Snapshot != null && old.Snapshot.returnFires.Count == 0,
                            $"시드 {seed} ⑬-6 저장 형식 {save.version} · 기억 {save.returnFires.Count}건 → 불러온 차에 복원 {restored} → 돌아가 분사 {lt.BuildingSprayTicks}틱 · 불 {(lb.IsBurning ? "타는 중" : "꺼짐")} · 형식 10 저장 열기 {(old.Snapshot != null ? "성공" : "실패")}");
                    }
                }
            }
            finally { Object.DestroyImmediate(quiet); }
            return ok;
        }
    }
}
