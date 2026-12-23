using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 소화전 급수(2026-12-23 · 도시 지도) — 호스를 대면 쏘거나 대주는 중에도 초당 600L씩 찬다(설정 hydrantRefillPerSecond).
    /// 2026-12-23(claude/railway · 사람 결정) — <b>호스는 직접 잇는다.</b> 플레이어가 소화전이나 「급수」로 잇거나, 소화전을 우클릭해 가서 채운 차만 잇는다(<see cref="ManualHydrant"/>).
    /// 급수차만 지금처럼 정차하면 30m 안의 빈 소화전에 저절로 붙는다. 움직이면 끊긴다. 소화전 하나에 3대까지 · 불타는 칸은 못 쓴다. 직접 이은 연결은 저장한다.
    /// 물이 0이 된 차는 소화전을 찾아가지 않고 자기 기지로 돌아간다.
    /// </summary>
    public partial class FireTruck
    {
        /// <summary>지금 호스를 댄 소화전. 없으면 null.</summary>
        public WaterPoint HydrantPoint { get; private set; }

        /// <summary>호스를 대고 물이 차는 중인가.</summary>
        public bool IsHydrantFilling => HydrantPoint != null && Water < WaterCapacity - .5f;

        /// <summary>플레이어가 직접 이은 소화전(없으면 null). 움직이거나 다시 누르면 끊긴다.</summary>
        public WaterPoint ManualHydrant { get; private set; }

        /// <summary>계기 — 소화전에서 받은 물(L).</summary>
        public float HydrantLitres { get; private set; }

        private WaterPoint hydrantStandFor;
        private Vector2 hydrantStand;
        private Vector2Int hydrantStandCell;
        private float hydrantStuckSeconds;

        private bool RefillMode => mode is Mode.PlayerRefill or Mode.AutoRefill;

        /// <summary>이 차가 잡고 있는 소화전(호스를 댔거나 급수하러 가는 중) — 다른 차는 못 쓴다.</summary>
        internal WaterPoint HydrantClaim => ManualHydrant ?? HydrantPoint ?? (RefillMode && refillPoint is { IsHydrant: true } ? refillPoint : null);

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

        /// <summary>틱 끝 — 연결을 확인하고, 연결돼 있으면 물을 채운다(물은 여기서만 찬다). 자동 연결은 급수차만.</summary>
        private void UpdateHydrant(float dt, FireGrid grid, SimConfig config)
        {
            if (!grid.CityControls) { HydrantPoint = ManualHydrant = null; return; }
            float range = config.HydrantConnectCells;
            bool stopped = Velocity.sqrMagnitude <= 1e-8f;
            if (ManualHydrant != null && (!stopped || Vector2.Distance(Position, ManualHydrant.Center) > range + 1e-3f || UnitManager.IsOnFire(grid, ManualHydrant.Cell)))
                ManualHydrant = HydrantPoint = null;
            if (ManualHydrant != null) HydrantPoint = ManualHydrant;
            else UpdateAutoHydrant(grid, config, stopped);
            if (HydrantPoint != null && Water < WaterCapacity)
            {
                float add = Mathf.Min(WaterCapacity - Water, config.HydrantRefillPerSecond * dt);
                Water += add;
                HydrantLitres += add;
            }
            // 자동으로 붙은 호스는 가득 차고 쓰지도 않으면 푼다(다음 차가 쓰게).
            if (ManualHydrant == null && HydrantPoint != null && stopped && Water >= WaterCapacity - .5f && !WaterFlowThisTick && !IsSupplyingWater) HydrantPoint = null;
        }

        /// <summary>급수차의 자동 소화전 연결 — 직접 끊은 소화전에는 다시 움직일 때까지 안 붙는다.</summary>
        private void UpdateAutoHydrant(FireGrid grid, SimConfig config, bool stopped)
        {
            if (this is not WaterTender) { HydrantPoint = null; return; }
            float range = config.HydrantConnectCells;
            bool atBase = StorageStation != null && CurrentCell == StorageStation.EntranceCell;
            if (HydrantPoint != null && (!stopped || atBase || HoseBlocked.Contains(HydrantPoint) || Vector2.Distance(Position, HydrantPoint.Center) > range + 1e-3f ||
                                         UnitManager.IsOnFire(grid, HydrantPoint.Cell)))
                HydrantPoint = null;
            if (HydrantPoint != null || !stopped || atBase || RefillMode || Water >= WaterCapacity - .5f) return;
            float best = float.MaxValue;
            foreach (WaterPoint p in waterPoints)
            {
                if (!p.IsHydrant || HoseBlocked.Contains(p)) continue;
                float d = Vector2.Distance(Position, p.Center);
                if (d > range || d >= best || !HydrantFree(grid, p) || !HydrantHoseClear(Position, p, grid, config)) continue;
                HydrantPoint = p;
                best = d;
            }
        }

        /// <summary>직접 잇는다(자리 · 거리 검사는 부른 쪽). 급수하러 가던 중이었으면 여기서 그친다.</summary>
        internal void ConnectHydrant(WaterPoint point)
        {
            if (RefillMode) { mode = Mode.Auto; refillPoint = null; path.Clear(); returningFromRefill = false; }
            HoseBlocked.Remove(point);
            ManualHydrant = HydrantPoint = point;
        }

        /// <summary>직접 끊는다. 급수차는 다시 움직이거나 다시 이을 때까지 이 소화전에 저절로 안 붙는다.</summary>
        internal void DisconnectHydrant(WaterPoint point)
        {
            if (this is WaterTender) HoseBlocked.Add(point);
            if (RefillMode && refillPoint == point) { mode = Mode.Auto; refillPoint = null; path.Clear(); }
            if (ManualHydrant == point) ManualHydrant = null;
            if (HydrantPoint == point) HydrantPoint = null;
        }

        /// <summary>불러오기 — 저장 전에 직접 이었던 소화전을 되살린다.</summary>
        internal void RestoreHydrant(WaterPoint point) => ManualHydrant = HydrantPoint = point;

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
                if (!near && Vector2.Distance(Position, refillPoint.Center) > range) { refillPoint = null; mode = Mode.Auto; }
                return true;
            }
            return false;
        }
    }
}
