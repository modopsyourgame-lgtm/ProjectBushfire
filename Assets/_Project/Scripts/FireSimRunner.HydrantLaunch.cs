using System;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 실행기 14-Hydrant-All(2026-12-23 · 브랜치 claude/hydrant) — 테스트 모드 켬 · 여름 연차 4 · 사다리차 1 + 일반 소방차 5 ·
    /// 고층 불 1 + 소화전 옆 낮은 건물 불 1(그 옆 소방차는 소화전에 이어진 채 물 1,000L) · 카메라는 둘 다 보이는 자리.
    /// </summary>
    public partial class FireSimRunner
    {
        private void PrepareHydrantAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            PrepareLadderFleet(5, 1);
            UserSettings.Current.testMode = true;   // StartNewGame이 끈 뒤에 켠다 — 건물 더블클릭으로 불 내기
            CityLayout city = session.City ?? throw new InvalidOperationException("도시 지도가 아닙니다.");
            Vector2 hq = unitManager.Station.Cell + new Vector2(.5f, .5f);
            float far = config.RedeployRangeCells + 3f;   // 기지 대기 차가 저절로 출동하지 않는 거리
            bool NearHydrant(Building b) => city.Hydrants.Any(h => BuildingFires.DistanceTo(b, h + Vector2.one * .5f) <= .8f);

            var houses = fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low &&
                                              Vector2.Distance(b.Center, hq) > far && NearHydrant(b))
                .OrderBy(b => Vector2.Distance(b.Center, hq)).Take(40).ToList();
            Building tower = null, house = null;
            foreach (Building h in houses)
            {
                tower = fires.All.Where(b => b.HighRise && b.CanIgnite && b.Floors(config) >= 7 && Vector2.Distance(b.Center, hq) > far &&
                                             Vector2.Distance(b.Center, h.Center) is > 8f and < 24f)
                    .OrderBy(b => Vector2.Distance(b.Center, h.Center)).FirstOrDefault();
                if (tower != null) { house = h; break; }
            }
            if (tower == null) throw new InvalidOperationException("소화전 옆 건물 가까이에 고층이 없습니다.");

            if (!fires.IgniteForTest(house)) throw new InvalidOperationException("소화전 옆 건물에 불을 놓지 못했습니다.");
            FireTruck beside = unitManager.Trucks[0];
            unitManager.SelectOnly(beside);
            unitManager.CommandAt(grid, house.Footprint.position, useRoads: true);
            unitManager.SelectOnly(null);
            for (int i = 0; i < 6000 && !(beside.HydrantPoint != null && beside.BuildingSprayTicks > 10); i++)
            {
                if (house.IsBurning) fires.SetIntensityForTest(house, 30f);
                TickOnce(config.TickInterval);
                if (beside.HydrantPoint == null && beside.BuildingSprayTicks > 5) ConnectNearestHydrant(beside);   // 2026-12-23 — 직접 잇는다
            }
            if (beside.HydrantPoint == null) throw new InvalidOperationException($"소방차가 소화전에 이어지지 않았습니다({beside.StatusText}).");
            beside.SetStateForTest(1000f, beside.Activity);
            fires.SetIntensityForTest(house, 30f);
            if (!fires.IgniteForTest(tower, Mathf.Min(7, tower.Floors(config)))) throw new InvalidOperationException("고층 불을 놓지 못했습니다.");
            fires.SetIntensityForTest(tower, 30f);

            float apart = Vector2.Distance(house.Center, tower.Center);
            zoomVisibleCells = Mathf.Clamp(apart * 1.6f, 14f, 40f);
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt((house.Center + tower.Center) * .5f));
        }

        private bool HydrantAllReady(BuildingFires cityFires) =>
            mission.Season.IsFireSeason && !paused && UserSettings.Current.testMode && unitManager.Trucks.Count == 5 &&
            unitManager.LadderTrucks.Count == 1 && cityFires is { BurningCount: >= 2 } &&
            cityFires.All.Any(b => b.IsBurning && b.HighRise) && session.City?.GeneratorVersion >= 4 && zoomVisibleCells <= 40.5f &&
            unitManager.Trucks.Any(t => t.HydrantPoint != null && t.Water <= 1000.5f);
    }
}
