using System;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 실행기 15-SupplyClick-All(2026-12-23 · 브랜치 claude/supply-click) — 테스트 모드 켬 · 여름 연차 4 ·
    /// 사다리차 1대가 고층 불에 쏘는 중(소화전 옆) · 일반 소방차 5 + 급수차 2가 그 근처에서 대기(담당 구역 밖이라 저절로 출동하지 않는다).
    /// 사람이 소방차 · 급수차를 골라 사다리차를 눌러 보고, 건물을 눌러 분사시켜 본다.
    /// </summary>
    public partial class FireSimRunner
    {
        private void PrepareSupplyClickAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            PrepareLadderFleet(5, 1, 2);
            UserSettings.Current.testMode = true;   // StartNewGame이 끈 뒤에 켠다
            CityLayout city = session.City ?? throw new InvalidOperationException("도시 지도가 아닙니다.");
            Vector2 hq = unitManager.Station.Cell + new Vector2(.5f, .5f);
            // 소화전 옆 고층 — 사다리차가 혼자서도 물을 받으며 계속 쏜다(없으면 몇 초 만에 빈다).
            Building tower = fires.All.Where(b => b.HighRise && b.CanIgnite && b.Floors(config) >= 7 &&
                                                  Vector2.Distance(b.Center, hq) is > 22f and < 60f &&
                                                  city.Hydrants.Any(h => BuildingFires.DistanceTo(b, h + Vector2.one * .5f) <= .8f))
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault()
                ?? throw new InvalidOperationException("소화전 옆 고층 건물이 없습니다.");
            if (!fires.IgniteForTest(tower, Mathf.Min(7, tower.Floors(config)))) throw new InvalidOperationException("고층 불을 놓지 못했습니다.");

            LadderTruck ladder = unitManager.LadderTrucks[0];
            unitManager.SelectOnly(ladder);
            unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);

            // 대기 자리 — 불에서 담당 구역(300m)보다 먼 도로 가운데 본부에 가장 가까운 곳. 그 안이면 차가 저절로 불에 붙는다.
            float wait = config.RedeployRangeCells + 6f;
            Vector2Int park = default;
            float best = float.MaxValue;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (!grid.VehicleCanStandAt(x, y)) continue;
                    float d = BuildingFires.DistanceTo(tower, new Vector2(x + .5f, y + .5f));
                    if (d < wait || d > wait + 3f) continue;
                    float fromHq = Vector2.Distance(new Vector2(x + .5f, y + .5f), hq);
                    if (fromHq < best) { best = fromHq; park = new Vector2Int(x, y); }
                }
            if (park == default) throw new InvalidOperationException("대기 자리 도로가 없습니다.");
            var waiting = unitManager.Trucks.Concat<FireTruck>(unitManager.WaterTenders).ToList();
            unitManager.SelectInBox(u => waiting.Contains(u as FireTruck));
            unitManager.CommandAt(grid, park, useRoads: true);
            unitManager.SelectOnly(null);

            bool Settled() => ladder.Ladder == LadderState.Deployed && ladder.BuildingSprayTicks > 10 &&
                              waiting.All(q => !q.IsStored && q.Velocity.sqrMagnitude < 1e-8f && q.Activity == TruckActivity.Idle);
            for (int i = 0; i < 9000 && !Settled(); i++)
            {
                if (tower.IsBurning) fires.SetIntensityForTest(tower, 30f);
                ladder.RefillForTest();
                TickOnce(config.TickInterval);
            }
            if (!Settled()) throw new InvalidOperationException($"장면을 못 만들었습니다(사다리차 {ladder.StatusText} · 대기 {waiting.Count(q => q.Activity == TruckActivity.Idle)}/{waiting.Count}).");
            ladder.RefillForTest();
            fires.SetIntensityForTest(tower, 30f);

            Vector2 middle = (tower.Center + (Vector2)park + Vector2.one * .5f) * .5f;
            zoomVisibleCells = Mathf.Clamp(Vector2.Distance(tower.Center, park) * 1.5f, 20f, 40f);
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(middle));
        }

        private bool SupplyClickAllReady(BuildingFires cityFires) =>
            mission.Season.IsFireSeason && !paused && UserSettings.Current.testMode && unitManager.Trucks.Count == 5 &&
            unitManager.LadderTrucks.Count == 1 && unitManager.WaterTenders.Count == 2 &&
            cityFires is { BurningCount: >= 1 } && cityFires.All.Any(b => b.IsBurning && b.HighRise) && session.City?.GeneratorVersion >= 4 &&
            unitManager.LadderTrucks[0].Ladder == LadderState.Deployed &&
            unitManager.Trucks.Concat<FireTruck>(unitManager.WaterTenders).All(q => q.AssignedLadder == null && q.SupplyLadder == null);
    }
}
