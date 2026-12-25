using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 도시 지도의 헬기(2026-12-25 · claude/aircraft-check) — 맡은 불이 꺼지면 그 불에서 <c>cityHeliNextFireRadiusMeters</c>(300m) 안의 끌 수 있는 불(고층이 아닌
    /// 건물 불 · 산불)로 스스로 옮겨 가고, 없으면 <c>cityHeliHomeWaitSeconds</c>(5초) 떠서 기다렸다가 자기 헬기장으로 돌아간다. 사람 명령이 오면 이 상태는 지워진다.
    /// 불이 없는 땅에 보낸 헬기는 그 자리에 떠 있는다(근처 300m에 불이 있으면 그리로). 숲 지도(벤치)는 이 코드를 안 지난다.
    /// </summary>
    public partial class Aircraft
    {
        private bool cityAssigned;       // 불을 맡았나(빈 땅으로 보낸 이동이 아니라)
        private int cityBuilding = -1;   // 맡은 건물. 산불이면 -1
        private Vector2 citySeekFrom;    // 다음 불을 찾는 가운데 = 끈 불의 자리
        private float cityWait;          // 헬기장으로 돌아가기까지 남은 시뮬 초

        /// <summary>맡은 불을 다 끄고 다음 불을 찾으며 떠 있나.</summary>
        public bool IsAwaitingNextFire => cityWait > 0f;
        /// <summary>맡은 건물(없거나 산불이면 -1).</summary>
        public int TargetBuildingId => cityAssigned ? cityBuilding : -1;

        private void ForgetCityFire()
        {
            cityAssigned = false;
            cityBuilding = -1;
            cityWait = 0f;
        }

        /// <summary>방금 내린 <see cref="OrderDrop"/>이 이 불(건물 또는 산불 칸)을 맡긴 것이다.</summary>
        internal void AssignCityFire(Building building)
        {
            cityAssigned = true;
            cityBuilding = building?.Id ?? -1;
        }

        private void TickCityHeli(float dt, FireGrid grid, SimConfig config)
        {
            if (cityWait > 0f)
            {
                if (TryTakeNextFire(grid, config)) return;
                cityWait -= dt;
                if (cityWait > 0f) return;
                cityWait = 0f;
                Activity = AircraftActivity.Returning;
                return;
            }
            if (!hasTarget || !cityAssigned || CityFireAlive(grid, config)) return;

            citySeekFrom = cityBuilding >= 0 ? grid.Buildings.All[cityBuilding].Center : CellCenter(dropTarget);
            if (TryTakeNextFire(grid, config)) return;
            hasTarget = standingOrder = cityAssigned = false;
            if (Activity == AircraftActivity.Loading) return;   // 기지에서 재정비 중이면 그대로
            cityWait = Mathf.Max(1e-4f, config.CityHeliHomeWaitSimSeconds);
            if (Activity != AircraftActivity.Scooping) Activity = AircraftActivity.Idle;
        }

        private bool CityFireAlive(FireGrid grid, SimConfig config) => cityBuilding >= 0
            ? grid.Buildings.All[cityBuilding].IsBurning
            : grid.TryFindBurningNear(CellCenter(dropTarget), config.AerialDropRadiusCells, out _);

        private bool TryTakeNextFire(FireGrid grid, SimConfig config)
        {
            float radius = config.CityHeliNextFireRadiusCells;
            Building building = grid.Buildings?.NearestForAircraft(citySeekFrom, radius);
            float best = building != null ? BuildingFires.DistanceTo(building, citySeekFrom) : float.PositiveInfinity;
            if (grid.TryFindBurningNear(citySeekFrom, radius, out Vector2Int wild) && Vector2.Distance(CellCenter(wild), citySeekFrom) < best)
            {
                building = null;
                dropTarget = wild;
            }
            else if (building != null)
            {
                RectInt part = building.NearestPart(citySeekFrom);
                dropTarget = new Vector2Int(Mathf.Clamp(Mathf.FloorToInt(citySeekFrom.x), part.xMin, part.xMax - 1), Mathf.Clamp(Mathf.FloorToInt(citySeekFrom.y), part.yMin, part.yMax - 1));
            }
            else return false;

            AssignCityFire(building);
            cityWait = 0f;
            hasTarget = standingOrder = true;
            if (Activity is not (AircraftActivity.Scooping or AircraftActivity.Loading)) Activity = AircraftActivity.Outbound;
            return true;
        }

        /// <summary>도착했는데 물이 닿는 불이 없다 — 근처 불로, 없으면 그 자리에 떠서 기다린다(물은 안 버린다).</summary>
        private void CityDropMissed(FireGrid grid, SimConfig config)
        {
            citySeekFrom = Position;
            if (TryTakeNextFire(grid, config)) return;
            hasTarget = standingOrder = cityAssigned = false;
            Activity = AircraftActivity.Idle;
        }

        /// <summary>
        /// 산불 한 판이 끝나 편성을 다시 세울 때 — 하던 일을 그대로 잇는다(2026-12-25). 전에는 자리만 옮겨 명령을 잃고 공중에 멈췄다. 출격 수는 판마다 새로 센다.
        /// </summary>
        internal void ContinueFrom(Aircraft old)
        {
            // 재정비 중이던 헬기가 남아 있을 일은 없다(도시 헬기는 재정비를 안 한다).
            // 기지에 서 있던 기체는 새 편성의 자기 자리에(기체가 늘면 주기 자리가 바뀐다).
            Position = old.AtBase ? HomePosition : old.Position;
            PreviousPosition = old.AtBase ? HomePosition : old.PreviousPosition;
            Load = Mathf.Min(Capacity, old.Load);
            Activity = old.Activity;
            IdleReason = old.IdleReason;
            ReadyInGameMinutes = old.ReadyInGameMinutes;
            plannedLine.Clear();
            plannedLine.AddRange(old.plannedLine);
            planIndex = old.planIndex;
            dropTarget = old.dropTarget;
            hasTarget = old.hasTarget;
            standingOrder = old.standingOrder;
            waterTarget = old.waterTarget;
            reloadTimer = old.reloadTimer;
            orbitCenter = old.orbitCenter;
            orbitRadius = old.orbitRadius;
            orbitAngle = old.orbitAngle;
            scoopRun = old.scoopRun;
            skimming = old.skimming;
            sprayedThisPass = old.sprayedThisPass;
            cityAssigned = old.cityAssigned;
            cityBuilding = old.cityBuilding;
            citySeekFrom = old.citySeekFrom;
            cityWait = old.cityWait;
            WildfireCellsOut = old.WildfireCellsOut;
            wildfireOver = old.wildfireOver;
            LastAirResult = old.LastAirResult;
            passHit = old.passHit;
            passOut = old.passOut;
            passSum = old.passSum;
        }
    }
}
