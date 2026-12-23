using System;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 실행기 16-Railway-All(2026-12-23 · 브랜치 claude/railway) — 테스트 모드 켬 · 여름 연차 4 · 도심 철길 가까운 고층 불 1곳에
    /// 사다리차 1대가 쏘는 중. 소방차 3 + 급수차 2는 멀리서 대기(사람이 골라 눌러 본다). 낮은 건물 불 1곳을 따로 놓고
    /// 소방차 2대를 그 불에서 200m(10칸)쯤, 되도록 철길 건너편에 세워 둔다(고층 불 근처에 두면 직접 안 끄고 사다리차에 물을 댄다).
    /// 일시정지로 열리고 재생(1×)을 누르면 두 대가 스스로 건널목을 건너 다가가 끈다.
    /// </summary>
    public partial class FireSimRunner
    {
        private Building railwayTower, railwayHouse;
        private FireTruck[] railwayRunners = Array.Empty<FireTruck>();

        private void PrepareRailwayAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            PrepareLadderFleet(5, 1, 2);
            UserSettings.Current.testMode = true;   // StartNewGame이 끈 뒤에 켠다
            CityLayout city = session.City ?? throw new InvalidOperationException("도시 지도가 아닙니다.");
            if (city.RailTracks.Count == 0) throw new InvalidOperationException("철길이 있는 도시(생성기 v9)가 아닙니다.");
            float cell = config.CellSizeMeters;
            float RailMeters(Vector2 p) => city.RailDistanceMeters(p, cell);
            // 철길 가까운(중심선 30m 안에 닿는 자리가 있는) 도심 고층 — 소화전 옆이라 사다리차가 물을 받으며 계속 쏜다.
            float NearRailCells(Building b)
            {
                float best = float.PositiveInfinity;
                foreach (Vector2[] line in city.RailTracks)
                    foreach (Vector2 p in line) best = Mathf.Min(best, Vector2.Distance(p, b.Center));
                return best;
            }
            Vector2 hq = unitManager.Station.Cell + new Vector2(.5f, .5f);
            Building tower = fires.All.Where(b => b.HighRise && b.CanIgnite && b.Floors(config) >= 7 &&
                                                  Vector2.Distance(b.Center, hq) > 18f && NearRailCells(b) < 10f &&
                                                  city.Hydrants.Any(h => BuildingFires.DistanceTo(b, h + Vector2.one * .5f) <= .8f))
                .OrderBy(NearRailCells).FirstOrDefault()
                ?? throw new InvalidOperationException("철길 가까운 소화전 옆 고층 건물이 없습니다.");
            if (!fires.IgniteForTest(tower, Mathf.Min(7, tower.Floors(config)))) throw new InvalidOperationException("고층 불을 놓지 못했습니다.");
            railwayTower = tower;

            LadderTruck ladder = unitManager.LadderTrucks[0];
            unitManager.SelectOnly(ladder);
            unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);

            // 뛰어드는 두 대 — 낮은 건물 불에서 10칸(200m)쯤, 되도록 철길 건너편 도로. 고층 불에서는 담당 구역(300m)보다 멀게.
            // 낮은 건물 불은 고층 불 · 대기 자리에서도 담당 구역보다 멀리 둘 필요는 없고, 두 대가 가장 가까운 불이면 된다.
            var runners = unitManager.Trucks.Skip(3).Take(2).Cast<FireTruck>().ToArray();
            (float score, Building house, Vector2Int first, Vector2Int second) pick = (float.MaxValue, null, default, default);
            foreach (Building house in fires.All.Where(b => !b.HighRise && b.CanIgnite && NearRailCells(b) < 8f &&
                                                            Vector2.Distance(b.Center, tower.Center) is > 7f and < 26f)
                                             .OrderBy(b => Vector2.Distance(b.Center, tower.Center)).Take(80))
            {
                bool houseNorth = RailSide(city, house.Center) > 0f;
                var spots = new System.Collections.Generic.List<(float score, Vector2Int at)>();
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        if (!grid.VehicleCanStandAt(x, y) || city.RoadClassAt(x, y) == RoadClass.None || !city.InCity(x, y)) continue;
                        var p = new Vector2(x + .5f, y + .5f);
                        float d = BuildingFires.DistanceTo(house, p);
                        if (d < 9f || d > 11f || RailMeters(p) < 30f || BuildingFires.DistanceTo(tower, p) < config.RedeployRangeCells + 2f) continue;
                        bool across = (RailSide(city, p) > 0f) != houseNorth;
                        spots.Add(((across ? 0f : 100f) + Mathf.Abs(d - 10f), new Vector2Int(x, y)));
                    }
                if (spots.Count == 0) continue;
                var ordered = spots.OrderBy(s => s.score).ThenBy(s => s.at.y).ThenBy(s => s.at.x).Select(s => s.at).ToList();
                Vector2Int first = ordered[0];
                Vector2Int second = ordered.FirstOrDefault(c => Vector2Int.Distance(c, first) > 1.5f);
                if (second == default) continue;
                float score = spots.Min(s => s.score) + NearRailCells(house) * .1f + Vector2.Distance(house.Center, tower.Center) * .1f;
                if (score < pick.score) pick = (score, house, first, second);
            }
            if (pick.house == null) throw new InvalidOperationException("낮은 건물 불과 200m 도로 자리를 못 찾았습니다.");

            // 대기 자리 — 불에서 담당 구역(300m)보다 먼 도로 가운데 본부에 가장 가까운 곳.
            float wait = config.RedeployRangeCells + 6f;
            Vector2Int park = default;
            float best = float.MaxValue;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (!grid.VehicleCanStandAt(x, y) || city.RoadClassAt(x, y) == RoadClass.None || !city.InCity(x, y)) continue;
                    var p = new Vector2(x + .5f, y + .5f);
                    float d = BuildingFires.DistanceTo(tower, p);
                    if (d < wait || d > wait + 12f || RailMeters(p) < 20f || BuildingFires.DistanceTo(pick.house, p) <= config.RedeployRangeCells + 3f) continue;
                    float fromHq = Vector2.Distance(p, hq);
                    if (fromHq < best) { best = fromHq; park = new Vector2Int(x, y); }
                }
            if (park == default) throw new InvalidOperationException("대기 자리 도로가 없습니다.");
            var waiting = unitManager.Trucks.Concat<FireTruck>(unitManager.WaterTenders).ToList();   // 뛰어들 두 대도 처음엔 같이 멀리(대주기에 안 붙게)
            unitManager.SelectInBox(u => waiting.Contains(u as FireTruck));
            unitManager.CommandAt(grid, park, useRoads: true);
            unitManager.SelectOnly(null);

            bool Settled() => ladder.Ladder == LadderState.Deployed && ladder.BuildingSprayTicks > 10 &&
                              waiting.All(q => !q.IsStored && q.Velocity.sqrMagnitude < 1e-8f && q.Activity == TruckActivity.Idle);
            fires.RandomFiresEnabled = false;   // 장면을 만드는 동안 다른 불이 안 섞이게(끝나면 다시 켠다)
            for (int i = 0; i < 9000 && !Settled(); i++)
            {
                if (tower.IsBurning) fires.SetIntensityForTest(tower, 30f);
                ladder.RefillForTest();
                TickOnce(config.TickInterval);
            }
            fires.RandomFiresEnabled = true;
            if (!Settled()) throw new InvalidOperationException($"장면을 못 만들었습니다(사다리차 {ladder.StatusText} · 대기 {waiting.Count(q => q.Activity == TruckActivity.Idle)}/{waiting.Count}).");
            ladder.RefillForTest();
            fires.SetIntensityForTest(tower, 30f);

            if (!fires.IgniteForTest(pick.house)) throw new InvalidOperationException("낮은 건물 불을 놓지 못했습니다.");
            fires.SetIntensityForTest(pick.house, 40f);
            railwayHouse = pick.house;
            runners[0].TeleportForTest(pick.first + new Vector2(.5f, .5f));
            runners[1].TeleportForTest(pick.second + new Vector2(.5f, .5f));
            foreach (FireTruck q in runners) q.SetAnchorForTest(q.Position);
            railwayRunners = runners;

            // 카메라 — 고층 불 · 낮은 불 · 뛰어들 두 대가 한 화면에.
            Vector2 runnerAt = pick.first + Vector2.one * .5f;
            Vector2 lo = Vector2.Min(Vector2.Min(tower.Center, pick.house.Center), runnerAt), hi = Vector2.Max(Vector2.Max(tower.Center, pick.house.Center), runnerAt);
            zoomVisibleCells = Mathf.Clamp(Mathf.Max(hi.y - lo.y, (hi.x - lo.x) * .6f) * 1.4f + 5f, 24f, 44f);
            Vector2 middle = (lo + hi) * .5f + new Vector2(0f, -zoomVisibleCells * .1f);   // 아래 장비 바가 화면 2할을 가린다
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(middle));
        }

        /// <summary>점이 가장 가까운 선로의 북쪽(+)인가 남쪽(−)인가.</summary>
        private static float RailSide(CityLayout city, Vector2 p)
        {
            float best = float.PositiveInfinity, side = 0f;
            foreach (Vector2[] line in city.RailTracks)
                foreach (Vector2 q in line)
                {
                    float d = (q - p).sqrMagnitude;
                    if (d < best) { best = d; side = Mathf.Sign(p.y - q.y); }
                }
            return side;
        }

        private bool RailwayAllReady(BuildingFires cityFires) =>
            mission.Season.IsFireSeason && UserSettings.Current.testMode && unitManager.Trucks.Count == 5 &&
            unitManager.LadderTrucks.Count == 1 && unitManager.WaterTenders.Count == 2 && session.City?.RailTracks.Count > 0 &&
            cityFires is { BurningCount: 2 } && railwayTower is { IsBurning: true, HighRise: true } &&
            unitManager.LadderTrucks[0].Ladder == LadderState.Deployed && railwayRunners.Length == 2 &&
            railwayHouse is { IsBurning: true } && railwayRunners.All(q => BuildingFires.DistanceTo(railwayHouse, q.Position) > 8f);
    }
}
