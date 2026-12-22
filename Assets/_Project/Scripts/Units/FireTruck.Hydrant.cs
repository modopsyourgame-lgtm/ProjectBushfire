using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 소화전 급수(2026-12-23 · 사람 결정 · 브랜치 claude/hydrant · 일반 소방차 + 사다리차 · 도시 지도).
    ///   · 자동 연결 — 정차한(움직임 0 · 기지 아님) 차의 30m 안에 비어 있는 소화전이 있으면 호스를 대고, 쏘거나 대주는 중에도 초당 600L씩 찬다(설정 hydrantRefillPerSecond).
    ///     움직이면 끊긴다. 소화전 하나에 3대까지(가는 중 포함 · 2026-12-23 claude/supply-click) · 불타는 칸의 소화전은 못 쓴다.
    ///   · 물이 0이 되면 — 비어 있는 가장 가까운 소화전이 자기 기지보다 도로로 가까우면 그리로 가서 가득 채우고 맡던 불로, 아니면 지금처럼 기지로.
    ///   · 연결은 저장하지 않는다(불러온 뒤 다시 고른다).
    /// </summary>
    public partial class FireTruck
    {
        /// <summary>지금 호스를 댄 소화전. 없으면 null.</summary>
        public WaterPoint HydrantPoint { get; private set; }

        /// <summary>호스를 대고 물이 차는 중인가.</summary>
        public bool IsHydrantFilling => HydrantPoint != null && Water < WaterCapacity - .5f;

        /// <summary>계기 — 물이 0이 되어 소화전으로 간 횟수 · 소화전에서 받은 물(L).</summary>
        public int HydrantTrips { get; private set; }
        public float HydrantLitres { get; private set; }

        private WaterPoint hydrantStandFor;
        private Vector2 hydrantStand;
        private Vector2Int hydrantStandCell;
        private float hydrantStuckSeconds;

        private bool RefillMode => mode is Mode.PlayerRefill or Mode.AutoRefill or Mode.HydrantRefill;

        /// <summary>이 차가 잡고 있는 소화전(호스를 댔거나 급수하러 가는 중) — 다른 차는 못 쓴다.</summary>
        internal WaterPoint HydrantClaim => HydrantPoint ?? (RefillMode && refillPoint is { IsHydrant: true } ? refillPoint : null);

        private readonly int hydrantLimit;

        /// <summary>그 소화전에 이 차 자리가 있나(불타지 않고 다른 차가 3대보다 적게 잡음).</summary>
        internal bool HydrantFree(FireGrid grid, WaterPoint point)
        {
            if (point is not { IsHydrant: true } || UnitManager.IsOnFire(grid, point.Cell)) return false;
            int others = 0;
            if (Peers != null)
                foreach (FireTruck q in Peers)
                    if (q != this && !q.Lost && !q.IsTraining && q.HydrantClaim == point) others++;
            return others < hydrantLimit;
        }

        /// <summary>이 차의 소화전 호스(이어졌거나 그리로 가는 중이면 설 자리 → 소화전). 다른 차가 그 위에 안 선다.</summary>
        internal bool TryHydrantHose(out Vector2 from, out Vector2 to)
        {
            if (HydrantPoint != null) { from = Position; to = HydrantPoint.Center; return true; }
            if (RefillMode && refillPoint is { IsHydrant: true } && hydrantStandFor == refillPoint) { from = hydrantStand; to = refillPoint.Center; return true; }
            from = to = default;
            return false;
        }

        private List<WaterPoint> HydrantsNear(FireGrid grid, Vector2 at, float radius)
        {
            var list = new List<WaterPoint>();
            if (!grid.CityControls) return list;
            foreach (WaterPoint p in waterPoints)
                if (p.IsHydrant && Vector2.Distance(at, p.Center) <= radius) list.Add(p);
            return list;
        }

        /// <summary>at에 서면 자리가 남은 소화전에 호스를 댈 수 있나.</summary>
        private bool ReachesHydrant(Vector2 at, List<WaterPoint> near, FireGrid grid, SimConfig config)
        {
            float range = config.HydrantConnectCells;
            foreach (WaterPoint p in near)
                if (Vector2.Distance(at, p.Center) <= range && HydrantFree(grid, p) && HydrantHoseClear(at, p, grid, config)) return true;
            return false;
        }

        /// <summary>from에 가장 가까운 비어 있는 소화전(없으면 null).</summary>
        internal WaterPoint NearestFreeHydrant(FireGrid grid, Vector2 from)
        {
            WaterPoint best = null;
            float bestDistance = float.MaxValue;
            foreach (WaterPoint p in waterPoints)
            {
                if (!p.IsHydrant) continue;
                float d = (p.Center - from).sqrMagnitude;
                if (d >= bestDistance || !HydrantFree(grid, p)) continue;
                best = p;
                bestDistance = d;
            }
            return best;
        }

        /// <summary>자동으로 소화전에 연결하려 하나 — 사다리차는 대주는 차에게서 물을 받는 동안 소화전을 양보한다(자기 탱크는 안 쓰인다).</summary>
        protected virtual bool WantsHydrant => true;

        /// <summary>틱 끝 — 연결을 확인 · 새로 연결하고, 연결돼 있으면 물을 채운다(물은 여기서만 찬다).</summary>
        private void UpdateHydrant(float dt, FireGrid grid, SimConfig config)
        {
            if (!grid.CityControls || !WantsHydrant) { HydrantPoint = null; return; }
            float range = config.HydrantConnectCells;
            bool stopped = Velocity.sqrMagnitude <= 1e-8f;
            bool atBase = StorageStation != null && CurrentCell == StorageStation.EntranceCell;
            if (HydrantPoint != null && (!stopped || atBase || Vector2.Distance(Position, HydrantPoint.Center) > range + 1e-3f ||
                                         UnitManager.IsOnFire(grid, HydrantPoint.Cell) || (RefillMode && refillPoint is { IsHydrant: true } && HydrantPoint != refillPoint)))
                HydrantPoint = null;
            if (HydrantPoint == null && stopped && !atBase && Water < WaterCapacity - .5f)
            {
                if (RefillMode && refillPoint is { IsHydrant: true } goal)
                {
                    if (Vector2.Distance(Position, goal.Center) <= range && HydrantFree(grid, goal) && HydrantHoseClear(Position, goal, grid, config)) HydrantPoint = goal;
                }
                else
                {
                    float best = float.MaxValue;
                    foreach (WaterPoint p in waterPoints)
                    {
                        if (!p.IsHydrant) continue;
                        float d = Vector2.Distance(Position, p.Center);
                        if (d > range || d >= best || !HydrantFree(grid, p) || !HydrantHoseClear(Position, p, grid, config)) continue;
                        HydrantPoint = p;
                        best = d;
                    }
                }
            }
            if (HydrantPoint != null && Water < WaterCapacity)
            {
                float add = Mathf.Min(WaterCapacity - Water, config.HydrantRefillPerSecond * dt);
                Water += add;
                HydrantLitres += add;
            }
            // 가득 차고 쓰지도 않으면 푼다(다음 차가 쓰게) — 쏘거나 대주는 중에는 잡아 둔다(쓰는 양이 채우는 속도보다 느려 틱마다 가득 찬다).
            if (HydrantPoint != null && stopped && Water >= WaterCapacity - .5f && !WaterFlowThisTick && !IsSupplyingWater) HydrantPoint = null;
        }

        /// <summary>at에 선 차에서 소화전까지 호스가 건물 · 다른 차 몸을 안 뚫나.</summary>
        private bool HydrantHoseClear(Vector2 at, WaterPoint point, FireGrid grid, SimConfig config)
        {
            if (!grid.SightClear(at, point.Center, null)) return false;
            if (Peers == null) return true;
            float margin = SimConfig.CityTruckWidthCells * .5f;
            foreach (FireTruck q in Peers)
            {
                if (q == this || q.Lost || q.IsStored || q.IsTraining) continue;
                Vector2 where = q.ParkTarget;
                float half = Mathf.Max(0f, q.BodyLengthCells(config) - SimConfig.CityTruckWidthCells) * .5f;
                if (SegmentDistance(at, point.Center, where - q.Heading * half, where + q.Heading * half) < margin) return false;
            }
            return true;
        }

        /// <summary>
        /// 물이 0 — 비어 있는 소화전 중 도로로 가장 가까운 곳이 기지보다 가까우면 그리로 간다(참). 아니면 거짓(지금처럼 기지로).
        /// </summary>
        private bool TryHydrantTrip(FireGrid grid, SimConfig config)
        {
            if (!grid.CityControls || config.HydrantConnectCells <= 0f) return false;
            Vector2Int home = (homeGarage ?? StorageStation).EntranceCell;
            float bestLength = RoadDistance(grid, config, home);
            var candidates = new List<WaterPoint>();
            foreach (WaterPoint p in waterPoints)
                if (p.IsHydrant && Vector2.Distance(Position, p.Center) < bestLength && HydrantFree(grid, p)) candidates.Add(p);
            candidates.Sort((a, b) => (a.Center - Position).sqrMagnitude.CompareTo((b.Center - Position).sqrMagnitude));
            WaterPoint best = null;
            for (int i = 0; i < candidates.Count && i < 12; i++)
            {
                if (Vector2.Distance(Position, candidates[i].Center) >= bestLength) break;   // 직선이 이미 더 멀다
                float length = RoadDistance(grid, config, candidates[i].Cell);
                if (length >= bestLength) continue;
                best = candidates[i];
                bestLength = length;
            }
            if (best == null) return false;
            supportBuilding = null;
            SupplyLadder = null;
            TenderSource = null;
            hasSupplyStand = false;
            workedBuilding = null;
            workedFire = false;
            focusBuilding = null;
            refillPoint = best;
            hydrantStandFor = null;
            mode = Mode.HydrantRefill;
            Activity = TruckActivity.Refilling;
            HydrantTrips++;
            return true;
        }

        /// <summary>도로 경로 길이(칸). 길이 없으면 무한대.</summary>
        private float RoadDistance(FireGrid grid, SimConfig config, Vector2Int cell)
        {
            if (cell == RouteStart) return Vector2.Distance(Position, CellCenter(cell));
            var route = pathfinder.FindPath(grid, config, RouteStart, cell);
            if (route == null || route.Count == 0) return float.PositiveInfinity;
            float total = 0f;
            Vector2 last = Position;
            foreach (Vector2Int c in route)
            {
                Vector2 next = CellCenter(c);
                total += Vector2.Distance(last, next);
                last = next;
            }
            return total;
        }

        /// <summary>급수할 소화전 30m 안 연석 자리(호스가 안 뚫리는 곳)로 간다. 거기 섰으면 참.</summary>
        private bool DriveToHydrant(float dt, FireGrid grid, SimConfig config)
        {
            float range = config.HydrantConnectCells;
            if (hydrantStandFor != refillPoint)
            {
                var taken = new List<Vector2>();
                if (Peers != null)
                    foreach (FireTruck q in Peers)
                        if (q != this && !q.Lost && !q.IsStored && !q.IsTraining) taken.Add(q.ParkTarget);
                var cands = ParkSpotPlanner.Candidates(grid, config, null, refillPoint.Center, 0f, range * .9f);
                // 소화전 바로 위에는 안 선다 — 첫 차가 호스 끝을 몸으로 덮으면 2 · 3번째 차가 호스를 못 댄다(2026-12-23 검사에서 찾음).
                float clear = BodyLengthCells(config) * .5f + SimConfig.CityTruckWidthCells * .5f;
                for (int i = cands.Count - 1; i >= 0; i--)
                    if (!cands[i].InRange || Vector2.Distance(cands[i].Point, refillPoint.Center) < clear ||
                        !HydrantHoseClear(cands[i].Point, refillPoint, grid, config) ||
                        StandsOnHose(cands[i].Point, ParkSpotPlanner.RoadAxis(grid, cands[i].Cell), config)) cands.RemoveAt(i);
                if (ParkSpotPlanner.TryPick(cands, taken, Position, ParkSpacingCells(config), false, out ParkSpotPlanner.Candidate spot))
                {
                    hydrantStand = spot.Point;
                    hydrantStandCell = spot.Cell;
                }
                else
                {
                    hydrantStandCell = refillPoint.Cell;
                    hydrantStand = refillPoint.Center;
                }
                hydrantStandFor = refillPoint;
                hydrantStuckSeconds = 0f;
                SetPath(pathfinder.FindPath(grid, config, RouteStart, hydrantStandCell));
            }
            bool near = Vector2.Distance(Position, refillPoint.Center) <= range;
            if (Vector2.Distance(Position, hydrantStand) <= .05f) return true;
            // 자리 앞에서 다른 차에 막혔는데 이미 30m 안이면 거기서 채운다.
            if (near && Velocity.sqrMagnitude <= 1e-8f) hydrantStuckSeconds += dt; else hydrantStuckSeconds = 0f;
            if (near && hydrantStuckSeconds > 2f && HydrantHoseClear(Position, refillPoint, grid, config)) return true;   // 호스가 막혔으면 계속 간다
            if (TraverseGarageExit(dt, grid, config)) return false;
            if (pathIndex >= path.Count || path[path.Count - 1] != hydrantStandCell) SetPath(pathfinder.FindPath(grid, config, RouteStart, hydrantStandCell));
            if (FollowRoute(hydrantStand, .05f, dt, grid, config))
            {
                path.Clear();
                // 길이 거기까지만 닿는다 — 30m 밖이면 이 소화전은 못 쓴다.
                if (!near && Vector2.Distance(Position, refillPoint.Center) > range) { refillPoint = null; mode = Mode.Auto; workedFire = true; }
                return true;
            }
            return false;
        }

        /// <summary>물이 0이 되어 소화전으로 간 차 — 가득 차면 맡던 불로(없으면 지금 규칙대로: 150m 안 다른 불 · 아니면 기지).</summary>
        private void TickHydrantRefill(float dt, FireGrid grid, SimConfig config)
        {
            if (refillPoint == null || UnitManager.IsOnFire(grid, refillPoint.Cell)) { refillPoint = null; mode = Mode.Auto; workedFire = true; return; }
            Activity = TruckActivity.Refilling;
            IdleReason = "소화전 급수 중";
            if (Water >= WaterCapacity - .5f)
            {
                refillPoint = null;
                mode = Mode.Auto;
                workedFire = true;
                if (returnBuildingId >= 0) TakeUpReturnFire(grid);
                return;
            }
            if (!DriveToHydrant(dt, grid, config)) { Activity = TruckActivity.Refilling; return; }
            path.Clear();
            Activity = TruckActivity.Refilling;
        }
    }
}
