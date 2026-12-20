using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    public partial class UnitManager
    {
        /// <summary>
        /// 소방차들의 정차 자리를 나눈다(도시 지도 · 2026-12-17) — 규칙은 <see cref="ParkSpotPlanner"/>. 목표에 가까운 차부터 배분하고,
        /// 차마다 같은 거리 구간 안에서는 자기에게 가까운 점을 먼저 쓴다. 이미 서 있거나 가는 다른 소방차의 자리는 피한다.
        /// </summary>
        /// <param name="approach">0보다 크면 그 거리(칸) 안 점을 사거리 안 점보다 먼저 쓴다(땅의 불 — 15m).</param>
        /// <param name="reach">사거리(칸). 무한대면 닿음을 안 따진다(그냥 이동).</param>
        /// <param name="preferred">차가 한 대일 때만 — 있으면 가장 먼저 쓰는 점(찍은 정확한 점 · 도로 위일 때만). 여러 대면 길 가운데를 막지 않게 전부 길가에 선다.</param>
        internal Dictionary<FireTruck, ParkSpot> AllocateParkSpots(FireGrid grid, List<FireTruck> movers, Building building,
            Vector2 aimPoint, float approach, float reach, Vector2? preferred)
        {
            var result = new Dictionary<FireTruck, ParkSpot>();
            if (movers.Count == 0) return result;

            float DistanceOf(Vector2 p) => building != null ? BuildingFires.DistanceTo(building, p) : Vector2.Distance(p, aimPoint);
            List<ParkSpotPlanner.Candidate> candidates = ParkSpotPlanner.Candidates(grid, config, building, aimPoint, approach, reach);

            // 이미 서 있거나 가는 중인 다른 소방차의 자리 — 겹치지 않게 피한다.
            var taken = new List<Vector2>();
            foreach (FireTruck other in AllGroundTrucks)
                if (!other.Lost && !other.IsStored && !movers.Contains(other)) taken.Add(other.ParkTarget);

            movers.Sort((a, b) => DistanceOf(a.Position).CompareTo(DistanceOf(b.Position)));
            foreach (FireTruck truck in movers)
            {
                float spacing = truck.ParkSpacingCells(config);   // 사다리차가 끼면 그 차 길이로(2026-12-20) — 일반 소방차끼리는 옛 값
                ParkSpotPlanner.Candidate best = default;
                bool found = false;
                if (movers.Count == 1 && preferred is Vector2 exact && grid.VehicleCanStandAt(Mathf.FloorToInt(exact.x), Mathf.FloorToInt(exact.y)) &&
                    ParkSpotPlanner.IsFree(exact, taken, spacing))
                {
                    best = new ParkSpotPlanner.Candidate { Cell = Vector2Int.FloorToInt(exact), Point = exact, Distance = 0f, Tier = 0, InRange = true };
                    found = true;
                }
                if (!found) found = ParkSpotPlanner.TryPick(candidates, taken, truck.Position, spacing, building != null, out best, building != null ? truck.PreferWallCells(config) : 0f);
                if (!found)
                    best = new ParkSpotPlanner.Candidate { Cell = Vector2Int.FloorToInt(truck.Position), Point = truck.Position, Distance = DistanceOf(truck.Position), Tier = 2, InRange = false };
                taken.Add(best.Point);
                result[truck] = new ParkSpot(best.Cell, best.Point, best.InRange);
            }
            return result;
        }

        /// <summary>땅(건물 아닌 곳)을 찍은 소방차들의 정차 자리(검사 · 실행기용).</summary>
        public Dictionary<FireTruck, ParkSpot> AssignGroundSpots(FireGrid grid, Vector2 aimPoint, bool onFire) =>
            AllocateParkSpots(grid, SelectedTrucks(), null, aimPoint, onFire ? config.CityTruckApproachFireCells : 0f,
                onFire ? grid.SprayRangeCells(config) : float.PositiveInfinity, onFire ? null : aimPoint);

        private List<FireTruck> SelectedTrucks()
        {
            var movers = new List<FireTruck>();
            foreach (Unit unit in selected)
                if (unit is FireTruck { Lost: false } truck) movers.Add(truck);
            return movers;
        }

        /// <summary>
        /// 건물을 찍은 소방차들의 정차 자리(검사 · 실행기용) — 그 건물에 가장 가까운 도로 가장자리(연석)부터 차 간격을 두고 나란히,
        /// 그 면이 다 차면 그 건물에 붙은 다른 도로 · 도로 건너편 연석 순서다.
        /// </summary>
        public Dictionary<FireTruck, ParkSpot> AssignBuildingSpots(FireGrid grid, Building building) =>
            AllocateParkSpots(grid, SelectedTrucks(), building, default, 0f, grid.SprayRangeCells(config), null);
    }
}
