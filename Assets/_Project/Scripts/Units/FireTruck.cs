using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>HUD에 그대로 찍히는 소방차 활동 상태.</summary>
    public enum TruckActivity { Idle, Suppressing, Slowing, Moving, Refilling, Evacuating, Returning, Deploying, Stowing }   // 끝 둘 = 사다리차(2026-12-20 · 끝에만 덧붙인다)

    /// <summary>
    /// 소방차 1대. 대원의 이동 수단이자 진화 전력.
    ///
    /// 핵심 원칙: 항상 자동 살수 태세다. 명령이 없어도 사거리 안에 불이 있으면 뿌린다.
    /// 플레이어는 어디에 세울지만 정한다. 셀 하나씩 지시하는 방식은
    /// 차가 여러 대가 되는 순간 조작이 불가능해진다.
    /// </summary>
    public partial class FireTruck : Unit
    {
        // AutoRefill이 PlayerRefill과 따로 있는 이유: 급수 절차는 같지만 후퇴 판정이
        // 다르다. 플레이어가 직접 보낸 급수는 명령이 우선이라 자동 후퇴에 끼어들지
        // 않지만, 물이 떨어져 스스로 가는 급수는 자동 행동이므로 후퇴가 걸려야 한다.
        // 둘을 한 모드로 묶었더니 소방차 소실 10건이 전부 급수 이동 중에 났다.
        private enum Mode { Auto, PlayerMove, PlayerRefill, AutoRefill, PreventiveSpray, Evacuating, ReturningToGarage, HydrantRefill }

        private readonly IReadOnlyList<WaterPoint> waterPoints;
        private readonly RoadPathfinder pathfinder;
        private readonly List<Vector2Int> path = new();
        private readonly Game.FireStation homeGarage;
        private readonly Vector2 garageParking;
        private int garageExitIndex;

        public Game.FireStation StorageStation { get; }
        public bool IsStored => StorageStation != null && !Lost && mode == Mode.Auto &&
                                !returningFromRefill && (Activity == TruckActivity.Idle || chargingAtBase) &&
                                CurrentCell == StorageStation.EntranceCell;

        // 도시 지도 자동 행동(2026-12-17 · 브랜치 claude/unit-auto) — 불을 맡아 일한 적이 있고(아직 기지로 안 돌아갔다) · 기지에서 충전 중이다.
        private bool workedFire;
        // 도시 자동 이동: 지금 맡은 건물. 이 건물이 꺼지는 그 순간 한 번만 다음 불(꺼진 불 기준 150m)을 정한다 — 이동 중에 다시 안 정한다(2026-12-18).
        private Building workedBuilding;
        private bool chargingAtBase;

        /// <summary>도시 지도에서 기지(소방서)로 돌아가 물을 채우는 흐름을 쓰는 소방차인가.</summary>
        private bool UsesBaseFlow(FireGrid grid) => grid.CityControls && StorageStation != null;

        internal Vector2Int RouteStart => homeGarage != null && garageExitIndex < homeGarage.AccessPath.Count
            ? homeGarage.AccessPath[homeGarage.AccessPath.Count - 1] : CurrentCell;

        internal bool IsOwnGarage(Vector2Int cell) => homeGarage != null &&
            (cell == homeGarage.EntranceCell || homeGarage.GarageFootprint.Contains(cell));

        private Mode mode = Mode.Auto;
        private Vector2Int targetCell;
        // 플레이어 이동의 도착 지점. 옛 명령(OrderMove · 벤치)은 칸 중심, 지도를 찍은 이동(OrderMovePoint · 2026-12-14)은 찍은 정확한 점.
        private Vector2 movePoint;

        // 매끈한 이동(2026-12-14 · 도시 지도에서만). 숲 지도(벤치 · 옛 저장)는 옛 칸 따라가기 그대로.
        private readonly SmoothDrive smooth = new();
        private int pathVersion, smoothBuiltVersion = -1, tickCounter, smoothDrivenTick = -10;
        private Vector2 smoothBuiltGoal;
        private float smoothBuiltStop;

        /// <summary>지금 달리는 속도(칸/시뮬초 · 도시 지도의 매끈한 이동). 서 있거나 숲 지도면 0.</summary>
        public float DriveSpeed => smoothDrivenTick == tickCounter ? smooth.Speed : 0f;
        private float driveTopSpeed;

        // ── 정차 자리 · 앞차 간격(2026-12-17 · 도시 지도) ───────────────────────
        /// <summary>같은 지휘 아래 다른 소방차들(앞차 간격 · 정차 자리 계산용). 관리자가 정한다.</summary>
        internal IReadOnlyList<FireTruck> Peers;
        internal int PeerIndex;

        /// <summary>마지막으로 움직인 방향(단위 벡터) — 서 있는 차의 몸 방향. 검사의 경계 상자가 쓴다.</summary>
        public Vector2 Heading { get; private set; } = Vector2.up;

        /// <summary>직전 틱에 움직인 양(칸).</summary>
        public Vector2 Velocity { get; private set; }

        /// <summary>이 차가 서 있거나 서려고 가는 점 — 다른 차의 정차 자리를 비켜 가려고 읽는다.</summary>
        public Vector2 ParkTarget => mode == Mode.PlayerMove ? movePoint : mode == Mode.Auto && hasStand ? standPos
            : RefillMode && refillPoint is { IsHydrant: true } && hydrantStandFor == refillPoint ? hydrantStand : Position;

        // ── 물 대주기(2026-12-21 · 2026-12-23 최대 3대) ───────────────────
        // 사다리차가 사다리를 편 고층 불로 가는 · 쏘는 일반 소방차 가운데 최대 3대를 UnitManager가 대주기에 맡긴다(SupplyLadder).
        // 맡은 차는 사다리차 30m 안 정차 자리(호스가 건물 · 차를 안 뚫는 곳)로 가서 선다. 그 다음 차부터는 직접 쏜다. 저장하지 않는다.

        /// <summary>이 차가 대주기를 맡은 사다리차(가는 중 포함). 없으면 null.</summary>
        public LadderTruck SupplyLadder { get; internal set; }

        /// <summary>지금 이 차의 물을 쓰는 사다리차(그 사다리차가 쏘는 틱마다 정한다). 없으면 null.</summary>
        public LadderTruck SupplyingTo { get; internal set; }

        /// <summary>물을 대주는 중인가 — 카드 상태 줄 「물 대주는 중」.</summary>
        public virtual bool IsSupplyingWater => SupplyingTo != null && SupplyingTo.IsConnected(this);

        /// <summary>대주러 간 고층 불 건물. 없으면 null.</summary>
        public Building SupportBuilding => supportBuilding;
        private Building supportBuilding;
        private bool hasSupplyStand;
        private Vector2 supplyAnchor;   // 자리를 고를 때의 사다리차 정차 자리(검사 · 디버그용)
        private float supplyStuckSeconds;

        // ── 사람이 정한 대주기 · 분사(2026-12-23 · 사람 결정 · 브랜치 claude/supply-click) ──────
        // 소방차를 고르고 사다리차를 우클릭 = 그 사다리차에 대주기(AssignedLadder). 불난 건물을 우클릭 = 직접 분사(OrderedSprayBuilding — 자동으로 대주기로 안 바꾼다).
        // 다른 명령 · 그 사다리차의 기지 복귀 · 소실이면 풀린다. 물이 떨어져 채우러 다녀와도 남는다.

        /// <summary>사람이 「이 사다리차에 대줘라」고 정한 사다리차. 없으면 null.</summary>
        public LadderTruck AssignedLadder { get; private set; }
        private int assignedReturnMark;

        /// <summary>기지로 복귀하기 시작한 횟수 — 지정한 사다리차가 복귀했는지 본다.</summary>
        internal int BaseReturns { get; private set; }

        private Building orderedSpray;
        /// <summary>사람이 찍어 쏘라고 한 건물(타는 동안 자동 대주기를 안 맡는다). 없으면 null.</summary>
        public Building OrderedSprayBuilding => orderedSpray;

        /// <summary>대주기 지정 · 분사 지시를 모두 지운다(다른 명령).</summary>
        internal void ReleaseSupplyOrder()
        {
            AssignedLadder = null;
            AssignedTruck = null;
            orderedSpray = null;
        }

        /// <summary>「이 사다리차에 대줘라」 — 하던 명령을 접고 자동 태세로 그 사다리차를 따라간다. 사다리차 · 소실 · 훈련 중인 차는 안 받는다.</summary>
        internal bool AssignSupply(LadderTruck ladder)
        {
            if (this is LadderTruck || Lost || IsTraining || ladder == null || ladder.Lost) return false;
            EnterSupplyDuty();
            AssignedLadder = ladder;
            assignedReturnMark = ladder.BaseReturns;
            commandAnchor = ladder.Position;
            return true;
        }

        private float supplyRetrySeconds;

        /// <summary>지정한 차(사다리차 · 급수차의 소방차)가 기지로 돌아갔거나 없어졌으면 지정을 푼다.</summary>
        private void DropStaleAssignment()
        {
            FireTruck target = (FireTruck)AssignedLadder ?? AssignedTruck;
            if (target == null || (!target.Lost && !target.IsTraining && target.BaseReturns == assignedReturnMark)) return;
            AssignedLadder = null;
            AssignedTruck = null;
            SupplyLadder = null;
            supportBuilding = null;
            hasSupplyStand = false;
            hasStand = false;
        }

        /// <summary>자동 태세인가(급수 가는 · 명령 이동 중이 아니다) — 지정한 차에 호스를 잇는 조건.</summary>
        internal bool AtOwnDuty => mode == Mode.Auto && !returningFromRefill;

        // ── 돌아갈 불(2026-12-22 · 사람 결정) ─────────────────────────────
        // 물이 0이 되어 기지로 가는 차는 맡던 불(쏘던 불 · 대주던 사다리차의 불)을 기억하고, 기지에서 가득 채우면 거리 제한 없이 그 불로 다시 간다.
        // 잊는 때: 그 불에 도착 · 불이 꺼짐/건물이 무너짐 · 사람 명령 · 가서 할 일이 없음(일반 소방차: 물이 닿는 불도, 물을 대줄 사다리차도 없음).
        private int returnBuildingId = -1;

        /// <summary>기억한 돌아갈 불의 건물 번호(-1 = 없음). 저장 대상(<c>GameSnapshot.returnFires</c>).</summary>
        public int ReturnBuildingId => returnBuildingId;

        /// <summary>계기 — 물이 0이 되어 기지로 돌아간 횟수(검사가 센다).</summary>
        public int EmptyReturnTrips { get; private set; }

        /// <summary>검사 전용(1년 수입 전/후 비교) — 참이면 돌아갈 불을 안 기억한다. 게임은 늘 거짓.</summary>
        public static bool DebugDisableReturnFire;
        internal void RememberReturnFire(Building building) { if (building is { IsBurning: true } && !DebugDisableReturnFire) returnBuildingId = building.Id; }
        internal void RestoreReturnFire(int buildingId) => returnBuildingId = buildingId;
        internal void ForgetReturnFire() => returnBuildingId = -1;

        private Building ReturnFire(FireGrid grid)
        {
            if (returnBuildingId < 0 || grid.Buildings == null || returnBuildingId >= grid.Buildings.All.Count) return null;
            Building b = grid.Buildings.All[returnBuildingId];
            return b.IsBurning ? b : null;
        }

        /// <summary>
        /// 물이 가득 찼고 돌아갈 불이 있다 — 그 불을 맡는다(같은 틱에 평소 자동 태세가 그리로 보낸다). 2026-12-23 높이 제한이 없어져 기다리지 않고 바로 간다.
        /// </summary>
        private void TakeUpReturnFire(FireGrid grid)
        {
            Building b = ReturnFire(grid);
            if (b == null) { returnBuildingId = -1; return; }
            focusBuilding = null;
            workedFire = true;
            workedBuilding = b;
        }

        /// <summary>지금 맡은 타는 건물(찍은 건물 우선) — 없으면 null. 대주기 명단이 「이 차가 어느 불 일을 하나」를 볼 때 쓴다.</summary>
        public Building BuildingJob => focusBuilding is { IsBurning: true } ? focusBuilding : workedBuilding is { IsBurning: true } ? workedBuilding : null;
        /// <summary>이번 틱 자동 태세가 고른 건물(기지 흐름이 아닌 검사 세션에도 선다). 없으면 null.</summary>
        private Building engagedBuilding;

        /// <summary>대주기를 새로 맡을 순위 — 0 = 이 불에 쏘는 중 · 1 = 이 불로 가는 중 · 2 = 대주기 거리 안에 할 일 없이 섬 · −1 = 못 맡음.</summary>
        internal int SupplyRank(Building fire, LadderTruck ladder, float range)
        {
            if (this is LadderTruck || Lost || IsTraining || IsStored || (Water <= 0f && HydrantPoint == null) || mode != Mode.Auto || returningFromRefill) return -1;
            if (AssignedLadder != null || orderedSpray is { IsBurning: true }) return -1;   // 사람이 정한 일이 있다
            if (Activity is TruckActivity.Refilling or TruckActivity.Returning or TruckActivity.Evacuating) return -1;
            if (hoseRefusedAt == ladder.ParkTarget && hoseRefusedFire == fire.Id) return -1;   // 이 자리에서는 호스를 댈 정차 자리가 없었다
            Building job = BuildingJob ?? engagedBuilding;
            if (Activity == TruckActivity.Suppressing && LastSprayBuildingId == fire.Id) return 0;
            if (job == fire) return 1;
            if (job == null && Activity == TruckActivity.Idle && Velocity.sqrMagnitude <= 1e-8f && Vector2.Distance(Position, ladder.Position) <= range) return 2;
            return -1;
        }

        /// <summary>맡은 대주기를 이어 갈 수 있나 — 물이 있고 자동 태세이고 다른 불을 찍지 않았다.</summary>
        internal bool CanKeepSupplying(Building fire) =>
            !Lost && !IsTraining && !IsStored && (Water > 0f || HydrantPoint != null) && mode == Mode.Auto && !returningFromRefill &&
            Activity is not (TruckActivity.Refilling or TruckActivity.Returning or TruckActivity.Evacuating) &&
            orderedSpray is not { IsBurning: true } &&
            (focusBuilding is not { IsBurning: true } || focusBuilding == fire);

        private Vector2 hoseRefusedAt = new(float.NaN, float.NaN);
        private int hoseRefusedFire = -1;

        /// <summary>자기 탱크 말고 대주는 물이 있나(사다리차만) — 있으면 빈 탱크로도 기지에 안 간다.</summary>
        protected virtual bool HasWaterSupply => HydrantPoint != null || TenderSource is { Water: > 0f };

        /// <summary>사다리차에 물을 내준다 — 가진 만큼까지. 내준 양.</summary>
        internal float GiveWater(float amount)
        {
            float given = Mathf.Min(Water, Mathf.Max(0f, amount));
            Water -= given;
            return given;
        }

        /// <summary>건물에 뿌릴 물을 탱크에서 꺼낸다 — 사다리차는 대주는 차가 있으면 그 차 물부터(LadderTruck).</summary>
        protected virtual float DrawSprayWater(float wanted)
        {
            float used = Mathf.Min(Water, wanted);
            Water -= used;
            return used;
        }

        /// <summary>
        /// 자동 다음 불 — 자기가 닿는 불이 없을 때, origin에서 다음 불 반경(150m) 안에서 사다리차가 일하는 초고층 불이 있으면 그 불로 대주러 간다.
        /// </summary>
        private bool TryJoinLadder(Vector2 origin, SimConfig config)
        {
            if (this is LadderTruck || Peers == null) return false;
            Building best = null;
            float bestDistance = float.MaxValue;
            foreach (FireTruck q in Peers)
            {
                if (q is not LadderTruck l || l.Lost || l.IsTraining) continue;
                Building b = l.DeployedOn ?? l.BuildingJob;
                if (b is not { IsBurning: true, HighRise: true }) continue;
                float d = BuildingFires.DistanceTo(b, origin);
                if (d > config.CityTruckNextFireRadiusCells || d >= bestDistance) continue;
                best = b;
                bestDistance = d;
            }
            if (best == null) return false;
            workedBuilding = best;   // 다음 틱 명단(UpdateSupplyRosters)이 대주기를 맡기거나, 자리가 다 찼으면 직접 쏜다
            workedFire = true;
            return true;
        }

        /// <summary>
        /// 대주러 간다 — 사다리차가 설(또는 선) 자리에서 대주기 거리 안의 정차 자리(ParkSpotPlanner · 다른 차와 겹침 0)로 가서 선다.
        /// 사다리차가 옮겨 서면 자리를 다시 고른다.
        /// </summary>
        private bool TickSupply(FireTruck target, float dt, FireGrid grid, SimConfig config)
        {
            Vector2 anchor = target.ParkTarget;
            float range = config.LadderSupplyRangeCells;   // 차 중심끼리 30m
            float reach = range * .9f;                     // 새 자리는 조금 안쪽(0.9배)에서 고른다(사다리차 자리가 칸 안에서 조금 움직여도 안 넘게)
            // 사람이 정한 차는 움직이는 사다리차를 따라가므로 10m(0.5칸) 안의 흔들림은 같은 자리로 본다.
            bool sameAnchor = AssignedLadder == null && AssignedTruck == null ? supplyAnchor == anchor : Vector2.Distance(supplyAnchor, anchor) <= .5f;
            bool standOk = hasSupplyStand && sameAnchor && Vector2.Distance(standPos, anchor) <= range + 1e-3f;
            // 자리로 가다가 앞차에 막혀 2초(시뮬) 넘게 서 있는데 이미 30m 안이면 그 자리에서 대준다(교착 방지 · 2026-12-21 검사에서 찾음).
            if (standOk && Vector2.Distance(Position, standPos) > .05f && Velocity.sqrMagnitude < 1e-8f) supplyStuckSeconds += dt; else supplyStuckSeconds = 0f;
            if (standOk && supplyStuckSeconds > 2f && Vector2.Distance(Position, anchor) <= range)
            {
                standOk = false;
                hasSupplyStand = false;
            }
            // 30m 밖에서 6초(시뮬) 넘게 막혀 있으면(다른 차 몸에 걸림) 이 자리를 포기한다 — 명단에서 빠져 직접 쏘고, 빈 자리는 다른 차가 채운다.
            if (supplyStuckSeconds > 6f && Vector2.Distance(Position, anchor) > range)
            {
                supplyStuckSeconds = 0f;
                hasSupplyStand = false;
                hasStand = false;
                hoseRefusedAt = anchor;
                hoseRefusedFire = supportBuilding != null ? supportBuilding.Id : -1;
                return false;
            }
            if (!standOk)
            {
                var taken = new System.Collections.Generic.List<Vector2>();
                if (Peers != null)
                    foreach (FireTruck q in Peers)
                        if (q != this && !q.Lost && !q.IsStored && !q.IsTraining) taken.Add(q.ParkTarget);
                float spacing = ParkSpacingCells(config);
                bool newCell;
                // 30m 안 자리 중 소화전에도 닿는 자리를 먼저, 그다음 이 차에서 가장 가까운 곳 — 사다리차에 가장 가까운 자리를 고르면
                // 사다리차 몸을 지나가야 해서 막힌다(2026-12-21 검사에서 찾음).
                var reachable = HydrantsNear(grid, anchor, range + config.HydrantConnectCells);
                var cands = ParkSpotPlanner.Candidates(grid, config, null, anchor, 0f, reach);
                bool anyHydrant = false;
                for (int c = cands.Count - 1; c >= 0; c--)
                {
                    Vector2 axis = ParkSpotPlanner.RoadAxis(grid, cands[c].Cell);
                    if (!cands[c].InRange || !HoseClear(cands[c].Point, axis, anchor, target, grid, config) || StandsOnHose(cands[c].Point, axis, config))
                    {
                        cands.RemoveAt(c);
                        continue;
                    }
                    ParkSpotPlanner.Candidate near = cands[c];
                    near.Distance = Vector2.Distance(near.Point, Position);
                    near.Tier = ReachesHydrant(near.Point, reachable, grid, config) ? 0 : 1;
                    anyHydrant |= near.Tier == 0 && ParkSpotPlanner.IsFree(near.Point, taken, spacing);
                    cands[c] = near;
                }
                if (Velocity.sqrMagnitude < 1e-8f && Vector2.Distance(Position, anchor) <= range && (supplyStuckSeconds > 2f || ParkSpotPlanner.IsFree(Position, taken, spacing)) &&
                    HoseClear(Position, Heading, anchor, target, grid, config) && (supplyStuckSeconds > 2f || !anyHydrant || ReachesHydrant(Position, reachable, grid, config)))
                {
                    // 이미 사다리차 30m 안에 서 있다(명령으로 받은 정차 자리 · 겹침 0) — 그 자리에서 대준다(다른 차 사이로 다시 끼어들지 않는다).
                    newCell = false;
                    standCell = CurrentCell;
                    standPos = Position;
                    supplyStuckSeconds = 0f;
                    path.Clear();
                }
                else
                {
                    if (!ParkSpotPlanner.TryPick(cands, taken, Position, spacing, false, out ParkSpotPlanner.Candidate spot))
                    {
                        hasSupplyStand = false;
                        hoseRefusedAt = anchor;
                        hoseRefusedFire = supportBuilding != null ? supportBuilding.Id : -1;
                        return false;
                    }
                    newCell = !hasStand || spot.Cell != standCell;
                    standCell = spot.Cell;
                    standPos = spot.Point;
                }
                hasSupplyStand = true;
                supplyAnchor = anchor;
                hasStand = true;
                standInRange = true;
                standPoint = true;
                standRange = -1f;   // 대주기 자리 표시 — DriveToStand가 다른 목표면 다시 고른다
                standTarget = new RectInt(-1, -1, 0, 0);
                if (newCell) SetPath(pathfinder.FindPath(grid, config, RouteStart, standCell));
            }
            if (Vector2.Distance(Position, standPos) <= .05f)
            {
                path.Clear();
                if (supportBuilding != null && supportBuilding.Id == returnBuildingId) returnBuildingId = -1;   // 돌아왔다
                Activity = TruckActivity.Idle;
                IdleReason = target is not LadderTruck l ? $"{target.Name}에 물 대주기" : l.SupplyFire != null ? "사다리차에 물 대주기" : "사다리차 분사 대기";
                return true;
            }
            Activity = TruckActivity.Moving;
            if (TraverseGarageExit(dt, grid, config)) return true;
            if (pathIndex >= path.Count || path[path.Count - 1] != standCell) SetPath(pathfinder.FindPath(grid, config, RouteStart, standCell));
            if (FollowRoute(standPos, .05f, dt, grid, config)) path.Clear();
            return true;
        }

        private Vector2 standPos;
        private float followStuckSeconds, followIgnoreSeconds;

        /// <summary>서 있는 차에 막혀 4초를 기다린 끝에 앞차 간격 규칙을 3초 접고 지나간 횟수(교착 안전판 · 검사가 센다).</summary>
        public int FollowValveUses { get; private set; }

        /// <summary>마지막으로 앞차에 막힌 이유(검사 진단용 · 시뮬은 안 읽는다).</summary>
        public string FollowDebug { get; private set; } = "";

        /// <summary>검사 진단용 — 지금 모드 이름.</summary>
        public string ModeName => mode.ToString();

        // ── 사다리차가 덮어쓰는 자리(2026-12-20) — 일반 소방차는 옛 값 그대로 ─────────────
        /// <summary>고층 불에 보태는 소방력 — 일반 소방차 1 · 사다리차 <see cref="SimConfig.HighRiseLadderPower"/>(5).</summary>
        public virtual float HighRisePower(SimConfig config) => 1f;
        /// <summary>건물에 뿌리는 물의 배수 — 일반 소방차 1 · 사다리차는 고층 불에서 <see cref="SimConfig.LadderSprayMultiplier"/>(2) · 낮은 건물 1.</summary>
        public virtual float SprayMultiplier(SimConfig config, Building building) => 1f;
        /// <summary>물이 모자라 일부만 뿌리면 소방력도 그 비율만(사다리차 · 2026-12-23).</summary>
        protected virtual bool PowerFollowsWater => false;
        /// <summary>몸 길이(칸) — 겹침 · 앞차 간격.</summary>
        public virtual float BodyLengthCells(SimConfig config) => config.CityTruckLengthCells;
        /// <summary>정차 간격(칸) — 이 차가 자리를 고를 때 다른 차 자리와 둘 거리.</summary>
        public virtual float ParkSpacingCells(SimConfig config) => config.CityTruckParkSpacingCells;
        /// <summary>정차 자리를 고를 때 건물 벽에서 이 거리(칸) 안을 먼저(0 = 안 따진다 · 사다리차만 10m).</summary>
        public virtual float PreferWallCells(SimConfig config) => 0f;
        /// <summary>건물에 물을 뿌리기 직전 — 거짓이면 이번 틱은 안 뿌린다(사다리차: 다 펴기 전). 활동 표시는 덮어쓴 쪽이 정한다.</summary>
        protected virtual bool ReadyToSprayBuilding(Building building, float dt, FireGrid grid, SimConfig config) => true;
        /// <summary>모드별 행동 전 — 참이면 이번 틱은 그 자리에 선다(사다리차: 접는 중 · 편 채 떠나려 할 때).</summary>
        protected virtual bool HoldInPlace(float dt, FireGrid grid, SimConfig config) => false;
        /// <summary>자동 태세(사람 명령 · 급수 복귀 없음)인가.</summary>
        protected bool InAutoStance => mode == Mode.Auto && !returningFromRefill;
        private const float FollowLaneCells = .18f;
        private const float FollowLaneParkedCells = .12f;

        /// <summary>at에 몸 방향 heading으로 섰을 때 다른 소방차의 몸(경계 상자)과 겹치나. stationaryPeer는 겹친 상대가 서 있는 차인지.</summary>
        private bool OverlapsPeer(Vector2 at, Vector2 heading, SimConfig config, out bool stationaryPeer)
        {
            stationaryPeer = false;
            if (Peers == null) return false;
            float length = BodyLengthCells(config), width = SimConfig.CityTruckWidthCells;
            foreach (FireTruck q in Peers)
            {
                if (q == this || q.Lost || q.IsTraining || q.IsStored) continue;
                float qLength = q.BodyLengthCells(config);
                float reachLength = Mathf.Max(length, qLength);
                if ((q.Position - at).sqrMagnitude > reachLength * reachLength * 4f) continue;
                if (!BoxesOverlap(at, heading, q.Position, q.Heading, length, qLength, width)) continue;
                stationaryPeer = q.Velocity.sqrMagnitude <= 1e-6f;
                return true;
            }
            return false;
        }

        private static bool BoxesOverlap(Vector2 a, Vector2 headingA, Vector2 b, Vector2 headingB, float length, float width) =>
            BoxesOverlap(a, headingA, b, headingB, length, length, width);

        /// <summary>몸 길이가 다른 두 차(사다리차 11m · 소방차 9m · 2026-12-20)의 경계 상자 겹침. 길이가 같으면 옛 판정과 같다.</summary>
        private static bool BoxesOverlap(Vector2 a, Vector2 headingA, Vector2 b, Vector2 headingB, float lengthA, float lengthB, float width)
        {
            Vector2 sideA = new(-headingA.y, headingA.x), sideB = new(-headingB.y, headingB.x);
            Vector2 d = b - a;
            foreach (Vector2 axis in new[] { headingA, sideA, headingB, sideB })
            {
                float ra = Mathf.Abs(Vector2.Dot(headingA, axis)) * lengthA * .5f + Mathf.Abs(Vector2.Dot(sideA, axis)) * width * .5f;
                float rb = Mathf.Abs(Vector2.Dot(headingB, axis)) * lengthB * .5f + Mathf.Abs(Vector2.Dot(sideB, axis)) * width * .5f;
                if (Mathf.Abs(Vector2.Dot(d, axis)) > ra + rb) return false;
            }
            return true;
        }

        /// <summary>
        /// 앞차 간격 — 내 선(둥근 경로) 앞쪽에 다른 소방차가 정차 간격 안으로 있으면 거기서 딱 서도록 선 위 상한 거리를 준다(무한대 = 막힘 없음).
        /// 마주 오는 차 · 옆에 선 차(연석 정차 = 선에서 0.4칸 떨어짐)는 안 막는다. 선 한가운데 서 있는 차에 막혀 4초를 못 가면 3초 접는다.
        /// </summary>
        private float FollowCap(FireGrid grid, SimConfig config, float dt)
        {
            if (Peers == null || !grid.CityControls || !smooth.HasLine) return float.PositiveInfinity;
            if (followIgnoreSeconds > 0f) { followIgnoreSeconds -= dt; return float.PositiveInfinity; }
            float spacing = ParkSpacingCells(config);
            float look = spacing + config.CityTruckFollowBrakeCells;
            float s0 = smooth.Travelled;
            Vector2 forward = smooth.DirectionAt(s0);
            float cap = float.PositiveInfinity;
            bool parkedBlock = false;
            foreach (FireTruck q in Peers)
            {
                if (q == this || q.Lost || q.IsTraining || q.IsStored) continue;
                Vector2 qp = q.Position;
                if ((qp - Position).sqrMagnitude > (look + 1f) * (look + 1f)) continue;
                float along = Vector2.Dot(qp - Position, forward);
                if (along < -.02f || (along <= .02f && q.PeerIndex > PeerIndex)) continue;   // 뒤에 있다(같은 자리면 번호 큰 차가 뒤)
                // 서 있는 차는 연석에 붙어 있어 달리는 차선(길 가운데에서 0.25칸)과 몸이 안 겹친다 — 옆으로 비켜 지나갈 수 있으니 좁게 본다.
                float lane = q.Velocity.sqrMagnitude > 1e-6f ? FollowLaneCells : FollowLaneParkedCells;
                float bestSqr = lane * lane, hit = -1f;
                for (float s = s0; s <= s0 + look; s += .1f)
                {
                    float d = (smooth.PointAt(s) - qp).sqrMagnitude;
                    if (d < bestSqr) { bestSqr = d; hit = s; }
                }
                if (hit < 0f) continue;
                Vector2 qv = q.Velocity;
                bool moving = qv.sqrMagnitude > 1e-6f;
                if (moving && Vector2.Dot(qv.normalized, smooth.DirectionAt(hit)) < -.2f) continue;   // 마주 오는 차
                float limit = hit - Mathf.Sqrt(Mathf.Max(0f, spacing * spacing - bestSqr));   // 중심 사이 직선거리가 정차 간격 이상이 되게
                if (limit < cap) { cap = limit; parkedBlock = !moving; FollowDebug = $"cap {q.Name}@({qp.x:F2},{qp.y:F2}) 선 위 {hit:F2}/내 {s0:F2} 직선 {Mathf.Sqrt(bestSqr):F2} 서 있다 {!moving}"; }
            }
            if (parkedBlock && cap - s0 < .02f)
            {
                followStuckSeconds += dt;
                if (followStuckSeconds > 4f) { followStuckSeconds = 0f; followIgnoreSeconds = 3f; FollowValveUses++; return float.PositiveInfinity; }
            }
            else followStuckSeconds = 0f;
            return cap;
        }

        /// <summary>이번 틱에 둥근 선 위를 달렸나(도시 지도의 매끈한 이동).</summary>
        public bool SmoothDriving => smoothDrivenTick == tickCounter;

        /// <summary>그리기 차선 비율(0~1) — 달리는 속도의 제곱근 비율. 서면 0이라 목표 지점에 정확히 선다.</summary>
        public float DriveSpeedFraction => driveTopSpeed > 0f && SmoothDriving ? Mathf.Sqrt(Mathf.Clamp01(smooth.Speed / driveTopSpeed)) : 0f;

        /// <summary>이번 틱 동안 둥근 선 위를 달렸으면 틱 사이 그리기 자리(alpha 0 = 틱 시작 · 1 = 지금).</summary>
        public bool TryInterpolateDrive(float alpha, out Vector2 point)
        {
            point = Position;
            return smoothDrivenTick == tickCounter && smooth.TryInterpolate(alpha, out point);
        }

        /// <summary>지금 깔린 둥근 선(진단 · 그리기). 숲 지도면 비어 있다.</summary>
        public IReadOnlyList<Vector2> DriveLine => smooth.Points;
        private WaterPoint refillPoint;
        private int pathIndex;
        private float stopDistance = 0.6f;

        // commandAnchor는 플레이어가 세운 자리다. 자동 행동으로는 갱신되지 않는다.
        // 소방차는 이 지점에서 추격 반경 안에서만 움직인다 — 다른 구역의 불에 가려면
        // 플레이어가 다시 배치해야 한다. 여러 대를 나눠 배치하는 것이 그래야 의미를 갖는다.
        //
        // 자동으로 돌아오는 "복귀 지점"은 따로 두지 않는다. 진화하러 움직였으면 그 자리가
        // 새 위치다. 구역 판정만 이 기준점을 쓴다 — 기준점이 따라 움직이면 60셀씩
        // 누적되는 드리프트가 그대로 돌아온다.
        private Vector2 commandAnchor;

        /// <summary>긴급 이탈 목표. 플레이어가 명령했을 때만 쓰인다.</summary>
        private Vector2 evacTarget;

        // 급수하러 떠나기 전 서 있던 자리. 채우고 나면 여기로 돌아온다.
        //
        // "진화하며 이동한 자리는 새 위치"와는 성격이 다르다. 급수는 잠깐 자리를
        // 비우는 것이지 재배치가 아니다. 돌아오지 않으면 급수 지점 근처에서 다시
        // 붙을 불을 찾게 되어, 플레이어가 세운 자리가 매번 무너진다.
        private Vector2 refillReturnPoint;
        private bool returningFromRefill;

        // 도시 안에서 물을 뿌리려고 서는 도로 칸(2026-12-14). 목표가 바뀌어도 그 칸이 새 목표에 물이 닿으면 그대로 둔다 —
        // 매 틱 경로를 다시 찾지 않게.
        private bool hasStand;
        private Vector2Int standCell;
        private RectInt standTarget;
        private bool standPoint;
        private float standRange;
        private bool standInRange;

        // 플레이어가 우클릭으로 찍은 건물(2026-12-14 · 도시 지도). 그 건물 앞 도로에 서고, 타고 있으면 그 건물부터 뿌린다.
        // 다른 명령을 받으면 지운다. 불이 꺼지거나 무너지면 평소대로(담당 구역 안 가장 가까운 타는 건물).
        private Building focusBuilding;

        /// <summary>플레이어가 찍은 건물(없으면 null).</summary>
        public Building FocusBuilding => focusBuilding;

        /// <summary>도시 안 도로에서 목표에 물이 닿지 않아 가장 가까운 도로 칸에 멈췄다 — 알림(노랑) 「도로에서 물이 닿지 않아요」.</summary>
        public bool WaterOutOfReachFromRoad { get; private set; }


        // 상점 업그레이드는 생성 시점에 한 번만 읽어 박아 둔다. 매 틱 조회하지 않는 이유는
        // 화재 도중 능력치가 바뀌면 안 되기 때문 — 구매 효과는 다음 화재부터다.
        private readonly float speedMultiplier;
        private readonly float sprayRateMultiplier;

        public float Water { get; protected set; }
        public float WaterCapacity { get; protected set; }

        /// <summary>이번 판에 실제로 뿌린 물(L). 정산에서 비용으로 차감된다.</summary>
        public float TotalWaterUsed { get; private set; }

        /// <summary>HUD 표시용 현재 활동.</summary>
        public TruckActivity Activity { get; protected set; } = TruckActivity.Idle;

        /// <summary>대기 중이라면 그 이유. 아니면 빈 문자열.</summary>
        public string IdleReason { get; private set; } = "불 없음";

        /// <summary>지금 뿌리는 대상이 미착화 셀(예방 살수)인지.</summary>
        public bool IndirectMode { get; private set; }

        /// <summary>차체를 적셔 화염을 견디는 중인지. 위험 구역 안에서 물이 있을 때만.</summary>
        public bool DefensiveSpray { get; private set; }

        /// <summary>
        /// 실행 커버리지용 누계. 급수 왕복 횟수와 방어 살수가 돈 시뮬 초.
        /// 방어 살수는 <b>소방차 전용</b>이다 — 대원·불도저에는 이 경로가 없다.
        /// </summary>
        public int RefillTrips { get; private set; }
        public float DefensiveSpraySeconds { get; private set; }

        /// <summary>
        /// 방어 살수에만 쓴 물(L). 진화용 물과 성격이 달라 따로 센다 —
        /// 진화용은 성과를 만드는 지출이고 이쪽은 안 죽으려고 쓰는 것이다.
        /// 값을 매길지가 미결이라 가르는 계수기가 필요하다.
        /// </summary>
        public float DefensiveWaterLitres { get; private set; }

        /// <summary>지금 물로 버틸 수 있는 남은 시간(시뮬 초). 방어 살수 중이 아니면 0.</summary>
        public float DefensiveSecondsLeft { get; private set; }

        /// <summary>이번 틱에 불에 물을 뿌렸는지. 방어 살수와 물을 공유하는지 가른다.</summary>
        private bool sprayedThisTick;

        /// <summary>
        /// 렌더 전용(B3 물줄기 · 2026-12-17) — 이번 틱에 물을 뿌렸나(예방 살수 · 건물 살수 포함) · 뿌린 곳(격자 좌표 · 연속) · 건물이면 id(아니면 −1).
        /// 시뮬은 이 값을 읽지 않는다 — 쓰기만 한다(셀 동일성에 닿지 않는다).
        /// </summary>
        public bool WaterFlowThisTick { get; private set; }
        public Vector2 LastSprayPoint { get; private set; }
        public int LastSprayBuildingId { get; private set; } = -1;

        /// <summary>이번 틱에 물을 뿌렸고, 물을 맞기 전 목표의 강도 등급이 극한이었다.</summary>
        public bool SprayingExtremeTarget => SprayedThisTick && LastSprayGrade == FireIntensityGrade.Extreme;

        /// <summary>
        /// 계기 — 이번 틱에 불(직접공격)에 물을 뿌렸나. 판정은 <see cref="Tick"/>이 다음 틱 시작에 지우므로
        /// 틱이 끝난 뒤 읽으면 「방금 틱」의 값이다. 시뮬을 안 바꾼다.
        /// </summary>
        public bool SprayedThisTick => sprayedThisTick;

        /// <summary>계기 — 직전 직접공격이 겨눈 셀의 <b>물이 닿기 전</b> 강도 등급. 「살수 시간 중 극한 목표 비율」을 규칙과 무관하게 잰다.</summary>
        public FireIntensityGrade LastSprayGrade { get; private set; }

        /// <summary>통제 후 잔불정리 중인지. 화면에 "진화 중"과 구분해 적는다.</summary>
        public bool MoppingUp { get; private set; }

        /// <summary>
        /// 이 소방차의 직전 목표 선택 내역. 격자에 하나만 두면 소방차 3대가 매 틱
        /// 서로 덮어써서, 화면에 남의 값이 뜨거나 빈 값이 뜬다. 유닛마다 들고 있어야 한다.
        /// </summary>
        public FireGrid.TargetPick LastPick { get; private set; }

        /// <summary>담당 구역의 중심. 화면에 후보를 그릴 때 같은 조건을 쓰기 위함이다.</summary>
        public Vector2 CommandAnchor => commandAnchor;

        public IReadOnlyList<Vector2Int> Path => path;
        public int PathIndex => pathIndex;
        internal IReadOnlyList<Vector2Int> PendingGarageExit =>
            homeGarage != null && mode != Mode.ReturningToGarage && garageExitIndex < homeGarage.AccessPath.Count &&
            (Activity is TruckActivity.Moving or TruckActivity.Refilling or TruckActivity.Evacuating || path.Count > pathIndex)
                ? homeGarage.AccessPath : null;
        internal int GarageExitIndex => garageExitIndex;

        public FireTruck(Vector2 startPosition, SimConfig config, System.Random rng,
                         IReadOnlyList<WaterPoint> waterPoints, RoadPathfinder pathfinder,
                         Game.PlayerProfile profile = null, Game.FireStation homeGarage = null,
                         Game.FireStation storageStation = null)
        {
            Name = AussieNames.NextTanker(rng);
            Position = startPosition;
            commandAnchor = startPosition;

            speedMultiplier = profile != null ? profile.MoveSpeedMultiplier : 1f;
            sprayRateMultiplier = profile != null ? profile.SprayRateMultiplier : 1f;

            WaterCapacity = config.TruckWaterCapacity +
                            (profile != null ? profile.WaterCapacityBonus : 0f);
            Water = WaterCapacity;

            hydrantLimit = config.HydrantTruckLimit;
            this.waterPoints = waterPoints;
            this.pathfinder = pathfinder;
            this.homeGarage = homeGarage;
            StorageStation = storageStation;
            garageParking = startPosition;
        }

        /// <summary>
        /// 다른 소방차와 호출부호(「Tanker 번호」)가 겹치면 아직 안 쓰는 가장 작은 번호로 바꾼다. 이름은 저장하지 않고 시드로 다시 뽑으므로
        /// 새 게임 · 구매 · 불러오기 모두 이 길을 지나 겹침이 안 생긴다(2026-12-17).
        /// </summary>
        internal void MakeNameUnique(IReadOnlyList<FireTruck> others)
        {
            bool Taken(string name) { foreach (FireTruck other in others) if (other != this && other.Name == name) return true; return false; }
            if (!Taken(Name)) return;
            for (int number = 1; ; number++)
            {
                string candidate = $"Tanker {number}";
                if (!Taken(candidate)) { Name = candidate; return; }
            }
        }

        /// <summary>벤치 전용. 생존 시간을 통제된 조건에서 재기 위해 위치를 강제한다.</summary>
        public void TeleportForTest(Vector2 position) => Position = position;

        internal void ParkForTraining()
        {
            Position = commandAnchor = garageParking;
            targetCell = CurrentCell;
            path.Clear();
            pathIndex = garageExitIndex = 0;
            returningFromRefill = false;
            refillPoint = null;
            mode = Mode.Auto;
            Activity = TruckActivity.Idle;
            ForgetReturnFire();
            ReleaseSupplyOrder();
        }

        internal void RestoreFieldPosition(Vector2 position)
        {
            Position = commandAnchor = position;
            if (homeGarage == null) return;
            int accessIndex = GarageAccessIndex(CurrentCell);
            garageExitIndex = accessIndex >= 0 ? accessIndex : homeGarage.AccessPath.Count;
        }

        /// <summary>
        /// 벤치 전용. 담당 구역 기준점을 옮긴다.
        /// TeleportForTest로 위치만 바꾸면 기준점은 소방서에 남아 InAssignedZone이
        /// 실패하고, 소방차가 눈앞의 불을 목표로 삼지 못한다.
        /// </summary>
        public void SetAnchorForTest(Vector2 anchor) => commandAnchor = anchor;

        /// <summary>벤치 전용. 탱크를 가득 채운다.</summary>
        public void RefillForTest() => Water = WaterCapacity;

        /// <summary>검사 전용 — 물 양과 활동 표시를 강제한다(카드 글자 검사).</summary>
        public void SetStateForTest(float water, TruckActivity activity)
        {
            Water = Mathf.Clamp(water, 0f, WaterCapacity);
            Activity = activity;
        }

        /// <summary>벤치 전용. 물이 없을 때의 생존 시간을 재기 위해 탱크를 비운다.</summary>
        public void DrainForTest() => Water = 0f;

        /// <summary>업그레이드가 반영된 실제 이동 속도(셀/시뮬초).</summary>
        private float SpeedOf(SimConfig config) =>
            config.TruckSpeedCellsPerSecond * speedMultiplier;

        public override bool HasOrderTarget => Activity != TruckActivity.Idle;
        public override Vector2Int OrderTarget => targetCell;

        public override string StatusText
        {
            get
            {
                if (Lost) return "소실됨";

                return Activity switch
                {
                    TruckActivity.Suppressing => IndirectMode
                        ? $"예방 살수 ({targetCell.x},{targetCell.y})"
                        : MoppingUp
                            ? $"잔불정리 중 ({targetCell.x},{targetCell.y})"
                            : $"진화 중 ({targetCell.x},{targetCell.y})" +
                              (DefensiveSpray ? $" · 약 {DefensiveSecondsLeft:F0}초" : ""),
                    TruckActivity.Slowing => $"확산 억제 중 ({targetCell.x},{targetCell.y})",
                    TruckActivity.Moving => $"이동 중 → ({targetCell.x},{targetCell.y})",
                    TruckActivity.Refilling => $"급수 중 {Water:F0}L",
                    TruckActivity.Evacuating => "긴급 이탈 중",
                    _ => $"구역 대기 — {IdleReason}",
                };
            }
        }

        protected override void OnCasualty(SimConfig config)
        {
            Lost = true;
            // 자동 후퇴가 없으므로 소방차는 뺄 때까지 그 자리에 있다. 어느 상태에서
            // 죽었는지는 여전히 원인을 가르는 단서다 — 급수 왕복 중이면 배치가 아니라
            // 급수 지점 위치가 문제다.
            Debug.Log($"[소실] {Name} 화재에 갇혀 소실. " +
                           $"모드={mode} 활동={Activity} 위험도={Danger:F0} " +
                           $"위협반경={ThreatRadius:F1} 물={Water:F0}L");
            Activity = TruckActivity.Idle;
        }

        // ── 플레이어 명령 (절대 우선) ──────────────────────────────
        /// <summary>
        /// 이동. 살수·급수 중이라도 즉시 중단한다.
        /// 목표가 불이면 사거리만큼 떨어진 지점에서 멈춰 자동 살수로 넘어간다.
        /// </summary>
        public void OrderMove(Vector2Int cell, IReadOnlyList<Vector2Int> route, float standoff)
        {
            // 플레이어가 세운 자리가 곧 담당 구역의 중심이 된다.
            commandAnchor = CellCenter(cell);
            returningFromRefill = false;
            workedBuilding = null;
            workedFire = false;    // 플레이어가 세운 자리 — 일한 적이 있어야 기지로 자동 복귀한다(2026-12-17)
            ForgetReturnFire();
            ReleaseSupplyOrder();
            focusBuilding = null;
            ClearStand();
            targetCell = cell;
            stopDistance = standoff;
            refillPoint = null;
            SetPath(route);
            movePoint = CellCenter(cell);
            mode = Mode.PlayerMove;
        }

        /// <summary>
        /// 찍은 정확한 점으로 이동(2026-12-14) — 칸 중심에 맞추지 않는다. 같은 칸 안(1칸 안)으로 옮기는 명령도 그 점으로 바로 간다.
        /// 도착하면 그 점이 담당 구역의 중심이다.
        /// </summary>
        public void OrderMovePoint(Vector2Int cell, Vector2 point, IReadOnlyList<Vector2Int> route, float standoff)
        {
            if (route != null && route.Count == 1 && route[0] == CurrentCell) route = null;   // 같은 칸 — 칸 중심을 들르지 않는다
            OrderMove(cell, route, standoff);
            movePoint = point;
            commandAnchor = point;
        }

        /// <summary>
        /// 건물을 찍은 이동(2026-12-14) — 그 건물에 물이 닿는 도로 지점 stand로 가서 선다. 도착하면 그 건물이 타고 있으면 자동으로 뿌린다.
        /// outOfReach면 물이 닿는 도로 지점이 없어 가장 가까운 도로에 서는 것이다(노란 알림이 바로 뜬다).
        /// </summary>
        public void OrderToBuilding(Building building, Vector2Int stand, IReadOnlyList<Vector2Int> route, bool outOfReach)
        {
            OrderMove(stand, route, .05f);
            focusBuilding = building;
            orderedSpray = this is WaterTender ? null : building;   // 급수차는 안 쏜다
            WaterOutOfReachFromRoad = outOfReach;
        }

        /// <summary>
        /// 건물을 찍은 이동 — 그 건물 앞 도로의 정해진 점(연석 쪽)에 정확히 서서, 도착한 뒤에만 뿌린다(2026-12-17).
        /// 가는 도중에는 이동 모드라 물을 안 뿌린다.
        /// </summary>
        public void OrderToBuildingPoint(Building building, Vector2Int stand, Vector2 point, IReadOnlyList<Vector2Int> route, bool outOfReach)
        {
            OrderMovePoint(stand, point, route, .05f);
            focusBuilding = building;
            orderedSpray = this is WaterTender ? null : building;
            WaterOutOfReachFromRoad = outOfReach;
        }

        internal void OrderReturnToStation(FireGrid grid, SimConfig config)
        {
            BaseReturns++;
            focusBuilding = null;
            targetCell = (homeGarage ?? StorageStation).EntranceCell;
            if (homeGarage == null)
                SetPath(pathfinder.FindPath(grid, config, CurrentCell, targetCell));
            else
            {
                var access = homeGarage.AccessPath;
                int entry = GarageAccessIndex(CurrentCell);
                garageExitIndex = entry >= 0 ? entry : access.Count;
                List<Vector2Int> route;
                if (entry < 0)
                {
                    entry = access.Count - 1;
                    route = pathfinder.FindPath(grid, config, CurrentCell, access[entry]);
                }
                else route = new List<Vector2Int> { access[entry] };
                while (--entry >= 0) route.Add(access[entry]);
                SetPath(route);
            }
            commandAnchor = garageParking;
            returningFromRefill = false;
            refillPoint = null;
            mode = Mode.ReturningToGarage;
        }

        private void TickReturnToGarage(float dt, FireGrid grid, SimConfig config)
        {
            Activity = TruckActivity.Returning;
            while (pathIndex < path.Count)
            {
                Vector2Int next = path[pathIndex];
                float terrain = pathfinder.VehicleSpeedMultiplierAt(grid, config, next);
                if (!AdvanceToward(CellCenter(next), SpeedOf(config), terrain, ref dt, config)) return;
                pathIndex++;
                if (homeGarage != null)
                {
                    int accessIndex = GarageAccessIndex(next);
                    if (accessIndex >= 0) garageExitIndex = accessIndex;
                }
            }
            float parkingSpeed = pathfinder.VehicleSpeedMultiplierAt(grid, config, targetCell);
            if (!AdvanceToward(garageParking, SpeedOf(config), parkingSpeed, ref dt, config)) return;
            garageExitIndex = 0;
            path.Clear();
            mode = Mode.Auto;
            if (StorageStation != null) Activity = TruckActivity.Idle;
        }

        private int GarageAccessIndex(Vector2Int cell)
        {
            for (int i = 0; i < homeGarage.AccessPath.Count; i++)
                if (homeGarage.AccessPath[i] == cell) return i;
            return -1;
        }

        private bool TraverseGarageExit(float dt, FireGrid grid, SimConfig config)
        {
            if (homeGarage == null || garageExitIndex >= homeGarage.AccessPath.Count) return false;
            var access = homeGarage.AccessPath;
            while (garageExitIndex < access.Count)
            {
                Vector2Int next = access[garageExitIndex];
                float terrain = pathfinder.VehicleSpeedMultiplierAt(grid, config, next);
                if (!AdvanceToward(CellCenter(next), SpeedOf(config), terrain, ref dt, config)) break;
                garageExitIndex++;
            }
            return true;
        }

        /// <summary>
        /// 긴급 이탈. 하던 일을 즉시 중단하고 안전 지점으로 뺀다.
        /// 도착하면 그 자리가 새 담당 구역이 된다 — 불 쪽으로 저절로 돌아가면
        /// 뺀 의미가 없다.
        /// </summary>
        public override void OrderEmergencyRetreat(FireGrid grid, SimConfig config)
        {
            if (Lost) return;

            evacTarget = ChooseEscapeTarget(grid, config);
            returningFromRefill = false;
            ForgetReturnFire();
            ReleaseSupplyOrder();
            focusBuilding = null;
            ClearStand();
            refillPoint = null;
            path.Clear();
            // 도시 안이면 빠질 자리를 가장 가까운 도로 칸으로 옮기고 도로로 간다(2026-12-14).
            Vector2Int evacCell = Vector2Int.FloorToInt(evacTarget);
            if (CityRoadRules(grid, evacCell) &&
                grid.TryVehicleStandCell(new RectInt(evacCell.x, evacCell.y, 1, 1), true, 0f, Position, out Vector2Int road, out _))
            {
                evacTarget = CellCenter(road);
                SetPath(pathfinder.FindPath(grid, config, RouteStart, road));
            }
            commandAnchor = evacTarget;
            mode = Mode.Evacuating;
            Activity = TruckActivity.Evacuating;
        }

        private void TickEvacuate(float dt, FireGrid grid, SimConfig config)
        {
            Activity = TruckActivity.Evacuating;

            if (Vector2.Distance(Position, evacTarget) > 1f)
            {
                if (TraverseGarageExit(dt, grid, config)) return;
                if (path.Count > 0)
                {
                    if (!FollowRoute(evacTarget, 1f, dt, grid, config, config.RetreatSpeedMultiplier)) return;
                }
                else
                {
                    MoveToward(evacTarget, SpeedOf(config) * config.RetreatSpeedMultiplier,
                               dt, grid, config, true);
                    return;
                }
            }

            // 도착했다. 그 자리에서 대기한다 — 자동 복귀는 없다.
            path.Clear();
            mode = Mode.Auto;
        }

        /// <summary>명시적 예방 살수. 미착화 셀에 수분을 넣는다.</summary>
        public void OrderPreventiveSpray(Vector2Int cell, IReadOnlyList<Vector2Int> route)
        {
            if (this is WaterTender) return;   // 급수차는 안 쏜다
            ForgetReturnFire();
            ReleaseSupplyOrder();
            SupplyLadder = null;
            focusBuilding = null;
            targetCell = cell;
            refillPoint = null;
            SetPath(route);
            mode = Mode.PreventiveSpray;
        }

        public void OrderRefill(WaterPoint point, IReadOnlyList<Vector2Int> route)
        {
            ForgetReturnFire();
            ReleaseSupplyOrder();
            SupplyLadder = null;
            focusBuilding = null;
            refillPoint = point;
            targetCell = point.Cell;
            SetPath(route);
            mode = Mode.PlayerRefill;
        }

        private void SetPath(IReadOnlyList<Vector2Int> route)
        {
            hasStand = false;   // 도로 칸 경로가 아닌 다른 경로로 바뀌었다(DriveToStand가 다시 잡는다)
            path.Clear();
            pathIndex = 0;
            pathVersion++;
            if (route != null) path.AddRange(route);
        }

        // ── 실행 ────────────────────────────────────────────────────
        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost || IsTraining) return;
            tickCounter++;
            if (returnBuildingId >= 0 && ReturnFire(grid) == null) returnBuildingId = -1;   // 그 불이 꺼졌거나 건물이 무너졌다
            DropStaleAssignment();
            smooth.MarkTickStart();

            // 자체 방어 살수. 위험 구역 안이면 물을 써서 위험도 상승을 늦춘다.
            // InDangerZone은 직전 틱 값이지만 틱이 0.1초라 판정에 영향이 없다.
            //
            // 물탱크가 곧 생존 시간이다. 물이 떨어지면 보호가 사라지고 정상 속도로
            // 차오르므로, "물이 바닥나기 전에 빼야 한다"는 판단이 생긴다.
            float shelter = 1f;
            DefensiveSpray = false;
            DefensiveSecondsLeft = 0f;

            // 같은 물줄기가 두 가지를 동시에 한다 — 차체를 적셔 스스로를 지키고,
            // 앞 셀의 열 출력을 눌러 확산을 늦춘다. 이미 살수 중이면 추가로 물을 더
            // 쓰지 않는다. 둘로 나눠 쓰면 어느 쪽도 못 한다.
            //
            // sprayedThisTick은 직전 틱 값이지만 틱이 0.1초라 판정에 영향이 없다.
            float drainPerSecond = config.DefensiveSprayLitresPerSecond;
            if (InDangerZone && Water > 0f)
            {
                if (!sprayedThisTick && drainPerSecond > 0f)
                {
                    float used = Mathf.Min(Water, drainPerSecond * dt);
                    Water -= used;
                    TotalWaterUsed += used;
                    DefensiveWaterLitres += used;
                }

                shelter = config.DefensiveSprayDangerMultiplier;
                DefensiveSpray = true;
                DefensiveSpraySeconds += dt;

                float burn = sprayedThisTick
                    ? config.SprayWaterPerCell / config.SprayDurationSeconds * sprayRateMultiplier * SprayMultiplier(config, null)
                    : drainPerSecond;
                DefensiveSecondsLeft = Water / Mathf.Max(1f, burn);
            }

            sprayedThisTick = false;
            WaterFlowThisTick = false;
            UpdateDanger(dt, grid, config, shelter);

            // 자동 후퇴는 없다. 소방차는 명령받은 자리에서 계속 일한다.
            //
            // 여러 번 손봤지만 매번 같은 결론이었다 — 안전장치가 게임을 막는다.
            // 후퇴가 걸리면 살수를 시작조차 못 하고, 완화하면 이번엔 못 빠져나와 죽는다.
            // 위험을 감수할지는 플레이어가 정한다. 기획서 원칙대로 UI가 막는 게 아니라
            // 결과가 가르친다 — 위험도가 100에 닿으면 소방차는 그대로 소실된다.
            // 경고(HUD 깜빡임, 탈출 여유 N초)는 그대로 뜨므로 위험은 계속 보인다.

            if (HoldInPlace(dt, grid, config))
            {
                Velocity = Vector2.zero;
                UpdateHydrant(dt, grid, config);
                return;
            }

            switch (mode)
            {
                case Mode.Evacuating: TickEvacuate(dt, grid, config); break;
                case Mode.ReturningToGarage: TickReturnToGarage(dt, grid, config); break;
                case Mode.PlayerMove: TickPlayerMove(dt, grid, config); break;
                case Mode.PlayerRefill:
                case Mode.AutoRefill: TickPlayerRefill(dt, grid, config); break;
                case Mode.PreventiveSpray: TickPreventive(dt, grid, config); break;
                case Mode.HydrantRefill: TickHydrantRefill(dt, grid, config); break;
                default: TickAuto(dt, grid, config); break;
            }

            Velocity = Position - PreviousPosition;
            if (Velocity.sqrMagnitude > 1e-6f) Heading = Velocity.normalized;
            UpdateHydrant(dt, grid, config);
        }

        /// <summary>
        /// 기본 태세. 사거리 안의 불을 알아서 잡고, 조금 벗어난 불은 다가가서 잡는다.
        /// 추격 반경 밖이면 움직이지 않는다 — 멋대로 돌아다니면 배치가 무의미해진다.
        /// </summary>
        private void TickAuto(float dt, FireGrid grid, SimConfig config)
        {
            IndirectMode = false;
            MoppingUp = false;
            WaterOutOfReachFromRoad = false;   // 이번 틱에 도로 칸에서 못 닿으면 DriveToStand가 다시 세운다
            chargingAtBase = false;

            if (UsesBaseFlow(grid))
            {
                // 기지에 선 채 물이 덜 찼으면 가득 찰 때까지 충전한다(기존 급수 속도 그대로 · 사람 명령이 오면 모드가 바뀌어 이 줄을 안 타고 그때까지 찬 물로 출발).
                if (CurrentCell == StorageStation.EntranceCell && Water < WaterCapacity && !returningFromRefill)
                {
                    Water = Mathf.Min(WaterCapacity, Water + config.WaterPointRefillPerSecond * dt);
                    chargingAtBase = true;
                    Activity = TruckActivity.Refilling;
                    IdleReason = "기지에서 충전 중";
                    path.Clear();
                    return;
                }
                // 물이 떨어졌다 — 가까운 급수 지점이 아니라 자기 기지로 돌아가 채운다(2026-12-17).
                if (Water <= 0f && !HasWaterSupply && !(CurrentCell == StorageStation.EntranceCell))
                {
                    // 맡던 불을 기억한다(대주다 비웠으면 사다리차가 이미 적어 뒀다).
                    if (returnBuildingId < 0) RememberReturnFire(supportBuilding is { IsBurning: true } ? supportBuilding : BuildingJob);
                    if (TryHydrantTrip(grid, config)) return;   // 비어 있는 소화전이 기지보다 가까우면 소화전으로
                    EmptyReturnTrips++;
                    BeginReturnToBase(grid, config);
                    return;
                }
                if (returnBuildingId >= 0 && CurrentCell == StorageStation.EntranceCell && Water >= WaterCapacity - .5f)
                    TakeUpReturnFire(grid);
            }
            else if (Water <= 0f && !HasWaterSupply)
            {
                BeginAutoRefill(grid, config);
                return;
            }

            // 급수를 마치고 원래 자리로 돌아오는 중. 도착하면 평소대로 불을 찾는다.
            if (returningFromRefill)
            {
                if (Vector2.Distance(Position, refillReturnPoint) > 0.6f)
                {
                    Activity = TruckActivity.Moving;
                    if (!FollowRoute(refillReturnPoint, 0.6f, dt, grid, config)) return;
                }

                returningFromRefill = false;
                path.Clear();
            }

            // 도시 지도(게임)는 실제 비율 사거리(2칸 = 40m) · 다른 건물이 가로막으면 못 뿌린다(2026-12-14). 숲 지도(벤치)는 옛 값 그대로.
            // 찾는 반경(추격)은 옛 사거리 기준 그대로 — 물줄기가 짧아져도 담당 구역 안 불은 찾아 다가간다.
            float sprayRange = grid.SprayRangeCells(config);
            float chaseRange = config.SprayRangeCells * config.ChaseRangeMultiplier;

            // 건물 화재(도시 화재 규칙) — 담당 구역 안에 타는 건물이 있으면 그것부터 맡는다. 사거리 안이면 뿌리고 밖이면 다가간다.
            // 벤치 · 기존 검사는 격자에 건물 화재가 없어(null) 이 가지를 안 탄다.
            // 플레이어가 찍은 건물이 타고 있으면 그것부터(2026-12-14).
            Building building = null;
            Vector2Int aim = default;
            // 물 대주기(2026-12-23) — 명단에 올랐으면 그 사다리차 옆으로 가서 선다. 호스를 댈 자리가 없으면 직접 쏜다.
            engagedBuilding = null;
            if (this is not LadderTruck && grid.CityControls)
            {
                // 급수차가 사람이 정한 일반 소방차 — 그 차 곁으로 가서 선다(2026-12-23).
                if (AssignedTruck is { } mate)
                {
                    returnBuildingId = -1;
                    supportBuilding = mate.BuildingJob;
                    if (supportBuilding != null && UsesBaseFlow(grid)) { workedFire = true; workedBuilding = supportBuilding; }
                    if (supplyRetrySeconds > 0f) supplyRetrySeconds -= dt;
                    else if (TickSupply(mate, dt, grid, config)) return;
                    else supplyRetrySeconds = 1f;
                    Activity = TruckActivity.Idle;
                    IdleReason = $"{mate.Name} 대기(호스 댈 자리 없음)";
                    return;
                }
                // 사람이 정한 사다리차 — 사다리차가 아직 안 쏘거나 맡은 불이 없어도 30m 안에 가서 기다리고, 옮기면 따라간다.
                if (AssignedLadder is { } chosen)
                {
                    returnBuildingId = -1;
                    supportBuilding = chosen.SupplyFire;
                    engagedBuilding = supportBuilding;
                    if (supportBuilding != null && UsesBaseFlow(grid)) { workedFire = true; workedBuilding = supportBuilding; }
                    if (supplyRetrySeconds > 0f) supplyRetrySeconds -= dt;
                    else if (TickSupply(chosen, dt, grid, config)) return;
                    else supplyRetrySeconds = 1f;   // 호스를 댈 자리가 없었다 — 1초 뒤 다시 고른다
                    Activity = TruckActivity.Idle;
                    IdleReason = "사다리차 대기(호스 댈 자리 없음)";
                    return;
                }
                if (SupplyLadder is { } ladder && ladder.SupplyFire is { } support)
                {
                    supportBuilding = support;
                    engagedBuilding = support;
                    if (UsesBaseFlow(grid)) { workedFire = true; workedBuilding = support; }
                    if (TickSupply(ladder, dt, grid, config)) return;
                    SupplyLadder = null;
                }
                if (supportBuilding != null) { supportBuilding = null; hasSupplyStand = false; hasStand = false; }
            }
            if (this is WaterTender) { TickTender(dt, grid, config); return; }   // 급수차는 아래 살수 규칙을 안 탄다
            if (focusBuilding is { IsBurning: true })
            {
                building = focusBuilding;
                RectInt f = building.NearestPart(Position);
                aim = new Vector2Int(Mathf.Clamp(Mathf.FloorToInt(Position.x), f.xMin, f.xMax - 1),
                                     Mathf.Clamp(Mathf.FloorToInt(Position.y), f.yMin, f.yMax - 1));
            }
            // 불을 맡아 일한 적이 있는 소방차(도시)는 자기 위치에서 150m 안의 불로만 옮겨 간다 — 없으면 아래에서 기지로 돌아간다(2026-12-17).
            // 아직 일한 적이 없는 소방차(기지 · 플레이어가 세운 자리)는 담당 구역(추격 반경 · 세운 자리 기준)을 그대로 쓴다.
            bool nextFireMode = UsesBaseFlow(grid) && workedFire;
            if (building == null && nextFireMode && grid.Buildings != null && workedBuilding != null)
            {
                if (workedBuilding.IsBurning) { building = workedBuilding; RectInt wf = building.NearestPart(Position); aim = new Vector2Int(Mathf.Clamp(Mathf.FloorToInt(Position.x), wf.xMin, wf.xMax - 1), Mathf.Clamp(Mathf.FloorToInt(Position.y), wf.yMin, wf.yMax - 1)); }
                else
                {
                    // 맡은 불이 방금 꺼졌다 — 꺼진 불의 위치에서 150m 안 불을 한 번만 정한다. 없으면 기지로.
                    Building gone = workedBuilding;
                    workedBuilding = null;
                    Vector2 origin = new Vector2(gone.Footprint.center.x, gone.Footprint.center.y);
                    if (grid.Buildings.TryFindForTruck(Position, origin, config.CityTruckNextFireRadiusCells, out Building next, out Vector2Int nextAim))
                    { building = next; aim = nextAim; workedBuilding = next; }
                    else if (TryJoinLadder(origin, config)) return;   // 다음 틱에 대주러 간다(2026-12-21)
                    else if (!(CurrentCell == StorageStation.EntranceCell)) { BeginReturnToBase(grid, config); return; }
                }
            }
            if (building != null || (grid.Buildings != null && (nextFireMode
                    ? grid.Buildings.TryFindForTruck(Position, Position, config.CityTruckNextFireRadiusCells, out building, out aim)
                    : grid.Buildings.TryFindForTruck(Position, commandAnchor, config.RedeployRangeCells, out building, out aim))))
            {
                if (UsesBaseFlow(grid)) { workedFire = true; workedBuilding = building; }
                engagedBuilding = building;
                targetCell = aim;
                // 도시: 정해 둔 연석 자리로 가는 중이면 사거리에 먼저 들어와도 마저 가서 선 뒤에 뿌린다 — 길 한가운데에 서서 뒤차를 막지 않게(2026-12-17).
                bool drivingToStand = grid.CityControls && hasStand && standTarget.Equals(building.Footprint) && !standPoint && standInRange &&
                                      Vector2.Distance(Position, standPos) > .06f && !WaterOutOfReachFromRoad;
                if (!drivingToStand && grid.ReachesBuilding(Position, building, sprayRange))
                {
                    path.Clear();
                    if (building.Id == returnBuildingId) returnBuildingId = -1;   // 돌아왔다
                    if (!ReadyToSprayBuilding(building, dt, grid, config)) return;   // 사다리차 — 받침다리 · 사다리를 펴는 중
                    Activity = TruckActivity.Suppressing;
                    SprayBuilding(building, dt, grid, config);
                    return;
                }
                Activity = TruckActivity.Moving;
                if (TraverseGarageExit(dt, grid, config)) return;
                if (CityRoadRules(grid, aim))
                {
                    if (!DriveToStand(grid, config, building.Footprint, false, sprayRange, dt, building)) StandIdle();
                    return;
                }
                MoveToward(CellCenter(aim), SpeedOf(config), dt, grid, config, true);
                return;
            }

            // 목표는 담당 구역 안의 활성 화선 중 가장 가까운 셀 하나다. 등급은 보지 않는다.
            // 구역 조건을 검색에 넘기는 이유: 바깥에서 판정하면 더 가까운 구역 밖 셀
            // 하나가 구역 안 셀 전부를 가려 소방차가 놀게 된다.
            //
            // 화선에 닿는 불이 없으면 확산 억제로 넘어간다 — 그것도 없으면 대기다.
            //
            // 활성 화선이 0이면 통제가 끝난 것이다. 그때부터는 활성 화선 한정을 풀고
            // 안쪽에 남은 연소·잔불을 정리한다. 미션 단계를 물어볼 필요 없이 격자
            // 상태만으로 갈리므로, 소방차가 Mission을 알 필요가 없다.
            bool moppingUp = grid.ActiveFrontCells == 0;

            bool foundFire = grid.TryFindSuppressibleCell(
                Position, chaseRange, out Vector2Int fire,
                commandAnchor, config.RedeployRangeCells, moppingUp);

            // 내 호출 직후에 읽어 둔다. 다음 소방차가 Tick하면 격자 값은 덮인다.
            LastPick = grid.LastTargetPick;

            if (!foundFire)
            {
                // 맡은 불이 다 꺼졌고 150m 안에 다른 불이 없다 — 기지로 돌아간다(일한 적 있는 소방차만 · 플레이어가 세워 둔 차는 그대로 둔다).
                if (UsesBaseFlow(grid) && workedFire && !(CurrentCell == StorageStation.EntranceCell))
                {
                    if (TryJoinLadder(Position, config)) return;   // 사다리차가 일하는 초고층 불이 150m 안이면 대주러(2026-12-21)
                    BeginReturnToBase(grid, config);
                    return;
                }
                TickSlowSpread(dt, grid, config);
                return;
            }

            targetCell = fire;
            if (UsesBaseFlow(grid)) workedFire = true;

            // 사거리 안이면 선 자리가 어디든 뿌린다. 위험하면 후퇴 판정이 따로 뺀다.
            if (grid.ReachesCell(Position, fire, sprayRange))
            {
                Activity = TruckActivity.Suppressing;
                MoppingUp = moppingUp;

                path.Clear();
                SprayAt(fire, dt, grid, config, false);
                return;
            }

            // 위험 구역 안이라도 계속 다가간다. 자동 후퇴가 없으니 서 있어도 되고,
            // 막으면 극한 셀에는 영원히 못 붙는다 — 극한 위험 반경 10셀과 살수 사거리
            // 10셀이 같아서, 위험 구역 밖에 서면 사거리에 절대 안 들어온다.
            // 극한 옆에 서면 위험도가 빠르게 차고 결국 죽는다. 그게 플레이어가 치를 대가다.
            Activity = TruckActivity.Moving;
            if (TraverseGarageExit(dt, grid, config)) return;
            if (CityRoadRules(grid, fire))
            {
                if (!DriveToStand(grid, config, new RectInt(fire.x, fire.y, 1, 1), true, sprayRange, dt)) StandIdle();
                return;
            }
            MoveToward(CellCenter(fire), SpeedOf(config), dt, grid, config, true);
            return;
        }

        /// <summary>
        /// 배치 지점에서 추격 반경 안인가. 자기 구역 밖의 불은 쫓지 않는다.
        /// </summary>
        /// <summary>
        /// 배치 구역 안인가. 구역이 비어 있어도 벗어나지 않는다 — 그냥 대기한다.
        /// 다른 구역의 불은 플레이어가 명령해야만 간다.
        /// </summary>
        private bool InAssignedZone(Vector2 point, SimConfig config) =>
            Vector2.Distance(point, commandAnchor) <= config.RedeployRangeCells;

        /// <summary>
        /// 확산 억제. 진화할 수 있는 불이 없을 때 앞쪽 미착화 셀에 물을 뿌려
        /// 착화를 늦춘다. 기획서의 간접공격이다.
        /// </summary>
        private void TickSlowSpread(float dt, FireGrid grid, SimConfig config)
        {
            // 사거리보다 훨씬 넓게 찾는다. 화선이 풍하로 달아나면 소방차가 뒤에 남는데,
            // 여기서 사거리만 보면 "불 없음"으로 놀게 된다. 착화 직전 셀은 정의상
            // 화선 바로 앞이므로, 그쪽으로 붙이면 직접공격도 사거리에 들어오는 순간 재개된다.
            // 배치 지점 기준이므로 반경이 곧 담당 구역의 크기다.
            float searchRange = Mathf.Max(config.IndirectRangeCells, config.RedeployRangeCells);

            if (!grid.TryFindPreIgnitionCell(commandAnchor, searchRange,
                                             config.IndirectWetTargetMoisture, out Vector2Int ahead))
            {
                Activity = TruckActivity.Idle;
                IdleReason = grid.HasAnyFireWithin(Position, searchRange)
                    ? "극한 — 억제할 자리 없음"
                    : "불 없음";
                return;
            }

            targetCell = ahead;
            float indirectRange = grid.IndirectRangeCells(config);

            if (!grid.ReachesCell(Position, ahead, indirectRange))
            {
                Activity = TruckActivity.Moving;
                if (TraverseGarageExit(dt, grid, config)) return;
                if (CityRoadRules(grid, ahead))
                {
                    if (!DriveToStand(grid, config, new RectInt(ahead.x, ahead.y, 1, 1), true, indirectRange, dt)) StandIdle();
                    return;
                }
                MoveToward(CellCenter(ahead), SpeedOf(config), dt, grid, config, true);
                return;
            }

            Activity = TruckActivity.Slowing;
            IndirectMode = true;
            path.Clear();
            SprayAt(ahead, dt, grid, config, true);
        }

        /// <summary>도시 자동 복귀 — 하던 일을 접고 자기 기지로 간다. 도착하면 Auto 모드에서 자동 충전이 이어진다.</summary>
        private void BeginReturnToBase(FireGrid grid, SimConfig config)
        {
            supportBuilding = null;
            hasSupplyStand = false;
            workedBuilding = null;
            workedFire = false;
            OrderReturnToStation(grid, config);
            Activity = TruckActivity.Returning;
        }

        private void BeginAutoRefill(FireGrid grid, SimConfig config)
        {
            refillPoint = NearestWaterPoint(grid);
            if (refillPoint == null)
            {
                Activity = TruckActivity.Idle;
                IdleReason = "물 없음 · 급수 지점 없음";
                return;
            }

            refillReturnPoint = Position;   // 채우고 돌아올 자리
            SetPath(pathfinder.FindPath(grid, config, RouteStart, refillPoint.Cell));
            mode = Mode.AutoRefill;         // 급수 절차는 동일하되 후퇴 판정은 받는다
            Activity = TruckActivity.Refilling;
            RefillTrips++;                  // 왕복 시작. 커버리지 계수기다
        }

        /// <summary>정확한 지점 이동의 멈춤 거리(칸) 이하면 도착 때 그 점에 맞춰 선다.</summary>
        private const float ExactStopCells = .06f;

        private void TickPlayerMove(float dt, FireGrid grid, SimConfig config)
        {
            Activity = TruckActivity.Moving;

            if (Vector2.Distance(Position, movePoint) <= stopDistance)
            {
                // 정확한 지점 이동(지도 우클릭 · 멈춤 거리 0.05칸)은 남은 몇 cm를 마저 가 찍은 점에 선다(2026-12-14 — 감속 중 한 틱 걸음이
                // 멈춤 거리 안에 먼저 들면 그 자리에 섰다). 큰 멈춤 거리(사거리 배치 등)는 그대로.
                if (stopDistance <= ExactStopCells) Position = movePoint;
                path.Clear();
                mode = Mode.Auto;           // 도착하면 다시 자동 살수 태세
                return;
            }

            // 도시 안에서 목표 칸이 도로가 아니면 경로 끝(가장 가까운 도로 칸)에서 멈춘다 — 거기가 도착이다.
            if (FollowRoute(movePoint, stopDistance, dt, grid, config))
            {
                path.Clear();
                mode = Mode.Auto;
            }
        }

        private void TickPlayerRefill(float dt, FireGrid grid, SimConfig config)
        {
            if (refillPoint == null) { mode = Mode.Auto; return; }

            if (refillPoint.IsHydrant && grid.CityControls)
            {
                if (UnitManager.IsOnFire(grid, refillPoint.Cell)) { refillPoint = null; mode = Mode.Auto; return; }
                Activity = TruckActivity.Refilling;
                if (!DriveToHydrant(dt, grid, config)) { Activity = TruckActivity.Refilling; return; }
                if (refillPoint == null) return;
                path.Clear();
                if (Water < WaterCapacity - .5f) return;
            }
            else if (Vector2.Distance(Position, refillPoint.Center) > config.WaterPointRadiusCells)
            {
                Activity = TruckActivity.Refilling;
                if (!FollowRoute(refillPoint.Center, config.WaterPointRadiusCells, dt, grid, config)) return;
                // 도시 안 도로에서 급수 지점 반경에 못 들어간다(물가 급수 지점 · 도로가 끊김) — 급수를 접는다.
                path.Clear();
                refillPoint = null;
                mode = Mode.Auto;
                Activity = TruckActivity.Idle;
                IdleReason = "도로에서 급수 지점에 닿지 않음";
                return;
            }

            path.Clear();
            Activity = TruckActivity.Refilling;
            if (!(refillPoint.IsHydrant && grid.CityControls))
            {
                Water = Mathf.Min(WaterCapacity, Water + config.WaterPointRefillPerSecond * dt);
                if (Water < WaterCapacity) return;
            }

            // 자동 급수였다면 떠나기 전 자리로 돌아간다. 플레이어가 직접 보낸 급수는
            // 그 자리에 있으라는 뜻이므로 복귀하지 않는다.
            if (mode == Mode.AutoRefill)
            {
                // 떠나기 전 자리가 그새 불에 잠겼을 수 있다. 그대로 돌아가면 급수하러
                // 갔다가 불 속으로 되돌아가 타 죽는다.
                // 위험하면 급수 지점에 남아 평소대로 불을 찾는다. 여기는 안전한 자리다.
                grid.SampleThreat(refillReturnPoint, out _, out float exposure);
                bool safeToReturn = exposure <= 0f &&
                                    grid.IsPathClearOfFire(Position, refillReturnPoint);

                if (safeToReturn)
                {
                    if (homeGarage != null && refillReturnPoint == garageParking)
                    {
                        OrderReturnToStation(grid, config);
                        return;
                    }
                    SetPath(pathfinder.FindPath(grid, config, CurrentCell,
                        new Vector2Int((int)refillReturnPoint.x, (int)refillReturnPoint.y)));
                    returningFromRefill = true;
                }
                else
                {
                    path.Clear();
                }
            }
            else
            {
                path.Clear();
            }

            mode = Mode.Auto;
        }

        private void TickPreventive(float dt, FireGrid grid, SimConfig config)
        {
            IndirectMode = true;

            if (Water <= 0f) { BeginAutoRefill(grid, config); return; }

            float preventiveRange = grid.IndirectRangeCells(config);
            if (!grid.ReachesCell(Position, targetCell, preventiveRange))
            {
                Activity = TruckActivity.Moving;
                if (FollowRoute(CellCenter(targetCell), preventiveRange, dt, grid, config)) { path.Clear(); mode = Mode.Auto; }
                return;
            }

            path.Clear();
            Activity = TruckActivity.Suppressing;
            SprayAt(targetCell, dt, grid, config, true);

            // 충분히 적셨으면 자동 태세로 돌아간다.
            if (grid.GetCell(targetCell.x, targetCell.y).moisture >= 95f)
            {
                mode = Mode.Auto;
            }
        }

        private void SprayAt(Vector2Int cell, float dt, FireGrid grid, SimConfig config, bool preventive)
        {
            // 살수 속도 개선은 '유량'을 올린다. 셀당 필요 물량은 그대로이므로
            // 걸리는 시간만 줄고 물이 싸지지는 않는다.
            float perSecond = config.SprayWaterPerCell / config.SprayDurationSeconds
                              * sprayRateMultiplier;

            // 위험 구역 안에서는 유량이 낮아진다. 같은 물줄기를 차체 보호와 화선 쪽으로
            // 나눠 쓰기 때문이다 — 방어용 물을 따로 빼지 않는 것과 짝을 이룬다.
            //
            // 이 값이 "마을 앞을 몇 초 지키나"를 정한다. 진화용 유량(약 180L/s)을 그대로
            // 쓰면 5,000L가 45초에 바닥나 버티는 플레이가 성립하지 않는다.
            //
            // 단계 진압(2026-11) 전에는 못 끄는 등급(극한)에 뿌릴 때도 이 유량을 썼다. 이제 극한도 물이
            // 쌓이면 내려가지만, 극한 옆은 위험 구역이라 어차피 이 유량이다 — 안 건드렸다.
            if (InDangerZone)
                perSecond = config.HoldingSprayLitresPerSecond * sprayRateMultiplier;
            if (!preventive) perSecond *= TrainingWorkMultiplier;
            float used = Mathf.Min(Water, perSecond * dt);
            Water -= used;
            TotalWaterUsed += used;

            float fraction = used / Mathf.Max(0.01f, config.SprayWaterPerCell);

            if (used > 0f)
            {
                WaterFlowThisTick = true;
                LastSprayPoint = new Vector2(cell.x + .5f, cell.y + .5f);
                LastSprayBuildingId = -1;
            }
            if (preventive)
            {
                grid.ApplyWater(cell.x, cell.y, config.IndirectMoistureGain * fraction, 0f);
                return;
            }

            FireIntensityGrade grade = grid.GradeAt(cell.x, cell.y);
            LastSprayGrade = grade;
            grid.ApplySuppressionWater(cell.x, cell.y, used);
            grid.ApplyWater(cell.x, cell.y,
                            config.SprayMoistureGain * fraction,
                            config.SprayHeatReduction * fraction
                                * config.SuppressionEffectiveness(grade));

            // 물이 닿고 있는 동안 그 셀은 이웃으로 열을 덜 보낸다. 쌓인 물로 강도가 내려간 몫
            // (FireGrid.AccumulateHeat의 강도 비율)과는 별개로 더해지는, 지금 맞고 있는 동안만의 눌림이다.
            grid.ApplySprayDamping(cell.x, cell.y, config.SprayDampRefreshSeconds,
                                   config.SprayDampRadiusCells);
            sprayedThisTick = true;
        }

        /// <summary>
        /// 타는 건물에 뿌린다 — 물은 진화 살수(<see cref="SprayAt"/>)와 같은 유량으로 쓰고, 세기를 게임분당 −6 내린다
        /// (훈련 「불 끄는 속도」 · 살수 속도 업그레이드 배수를 곱한다). 물이 모자라면 그만큼 덜 내린다. 고층 건물은 세기를 직접 안 내리고 소방력만 보탠다
        /// (업그레이드 · 훈련은 물 쓰는 양만 늘린다).
        /// </summary>
        private void SprayBuilding(Building building, float dt, FireGrid grid, SimConfig config)
        {
            float perSecond = config.SprayWaterPerCell / config.SprayDurationSeconds * sprayRateMultiplier;
            if (InDangerZone) perSecond = config.HoldingSprayLitresPerSecond * sprayRateMultiplier;
            float multiplier = SprayMultiplier(config, building);
            perSecond *= TrainingWorkMultiplier * multiplier;
            float wanted = perSecond * dt;
            float used = DrawSprayWater(wanted);   // 사다리차 — 대주는 차가 있으면 그 차 물(2026-12-21)
            TotalWaterUsed += used;
            float share = wanted > 0f ? used / wanted : 0f;
            if (building.HighRise)
            {
                // 고층(2026-12-23) — 물을 실제로 뿌린 차만 소방력을 보탠다(물이 떨어진 차 · 가는 차 · 대주기만 하는 차는 여기 안 온다).
                if (used > 0f) grid.Buildings.AddFirePower(building, HighRisePower(config) * (PowerFollowsWater ? share : 1f));
            }
            else
            {
                float gameMinutes = dt * config.FireTimeScale / 60f;
                grid.Buildings.ApplyTruckSpray(building, config.TruckBuildingSuppressionPerGameMinute * gameMinutes *
                                                          TrainingWorkMultiplier * sprayRateMultiplier * multiplier * share);
            }
            BuildingSprayTicks++;
            sprayedThisTick = true;
            if (used > 0f)
            {
                WaterFlowThisTick = true;
                LastSprayPoint = building.Center;
                LastSprayBuildingId = building.Id;
            }
        }

        /// <summary>건물에 뿌린 틱 수(검사용 계기).</summary>
        public int BuildingSprayTicks { get; private set; }

        private WaterPoint NearestWaterPoint(FireGrid grid)
        {
            WaterPoint best = null;
            float bestDistance = float.MaxValue;

            foreach (WaterPoint point in waterPoints)
            {
                float distance = Vector2.Distance(Position, point.Center);
                if (distance >= bestDistance || (grid.CityControls && point.IsHydrant && !HydrantFree(grid, point))) continue;   // 남이 잡은 소화전은 건너뛴다
                bestDistance = distance;
                best = point;
            }

            return best;
        }

        /// <summary>
        /// 경로를 따라 한 틱 이동한다. 웨이포인트에 닿으면 <b>남은 시간으로 다음 구간을 이어 간다.</b>
        ///
        /// 전에는 웨이포인트 하나에 닿으면 남은 걸음을 버리고 돌아갔다. 경로 셀은 인접(1 또는
        /// 1.414셀)이라 도로 위에서도 틱당 최대 1.414셀이었고, 도로 배율 2.5는 경로 추종 중
        /// 한 번도 실현되지 않았다 — A*는 도로를 2.5배 싸다고 보고 우회를 고르는데 실제로는
        /// 그만큼 빠르지 않아 「도로로 도는 것이 시간상 손해」인 경로가 있었다.
        /// 실측(12시드 × 발화 후보 40): 직행 중앙 4.56게임분 → 2.36(−48%), 최대 8.64 → 4.72.
        ///
        /// <b>구간의 속도 배율은 진입 셀(웨이포인트 셀)에서 읽는다.</b> RoadPathfinder가 비용을
        /// 매기는 규칙(거리 ÷ 진입 셀의 VehicleSpeedMultiplierAt, RoadPathfinder.cs FindPath)과
        /// 같다. 그래서 「A*가 예상한 시간 = 실제 이동 시간」이 항등식이 되고, Probe Route Timing이
        /// 그것을 검사한다 — 계획과 이동 중 한쪽만 바뀌면 그 계기가 잡는다.
        ///
        /// 규칙이 둘이 되는 대가를 안다: 직선 이동(MoveToward — 자동 추격·긴급 이탈·억제 접근·
        /// 경로 끝의 직진)은 「현재 셀」 배율이다. <b>여기만 진입 셀인 이유는 여기만 계획(A*)이
        /// 있어서다</b> — 직선 이동에는 예상한 계획이 없으므로 맞출 항등식도 없다. 직선 이동까지
        /// 진입 셀로 바꾸면 경계를 넘는 걸음마다 「다음 셀」을 정해야 하는데 직선에는 그것이
        /// 없다(대각이면 모서리 셀이 둘).
        ///
        /// 웨이포인트마다 stopDistance를 본다. 한 틱에 2.5셀까지 가므로 틱 시작에만 보면
        /// standoff 고리(게임 사거리 10셀 · 벤치 ①②는 9셀)를 지나쳐 안쪽까지 들어간다. 경로 끝의 직진은
        /// 예전 그대로다(한 구간이라 이어 쓸 것이 없다).
        /// </summary>
        /// <returns>참이면 경로를 다 왔는데 마지막 직진이 도시 안 도로 밖 칸이라 더 못 간다(2026-12-14) — 부른 쪽이 거기를 도착으로 본다.</returns>
        private bool FollowRoute(Vector2 finalTarget, float stopDistance, float dt,
                                 FireGrid grid, SimConfig config, float speedScale = 1f)
        {
            if (TraverseGarageExit(dt, grid, config)) return false;
            if (grid.CityControls) return FollowSmooth(finalTarget, stopDistance, dt, grid, config, speedScale);
            float budget = dt;
            float speed = SpeedOf(config) * speedScale;

            while (pathIndex < path.Count && budget > 0f)
            {
                Vector2Int next = path[pathIndex];
                float terrain = Mathf.Max(1f, pathfinder.VehicleSpeedMultiplierAt(grid, config, next));
                if (!AdvanceToward(CellCenter(next), speed, terrain, ref budget, config))
                    return false;           // 예산을 다 썼다. 다음 틱에 이 구간부터 이어 간다

                pathIndex++;
                if (Vector2.Distance(Position, finalTarget) <= stopDistance) return false;
            }

            if (budget > 0f)
            {
                Vector2Int tail = Vector2Int.FloorToInt(finalTarget);
                if (grid.VehicleBlockedAt(tail.x, tail.y) && tail != CurrentCell) return true;
                MoveToward(finalTarget, speed, budget, grid, config, true);
            }
            return false;
        }

        /// <summary>
        /// 도시 지도의 경로 따라가기(2026-12-14) — 칸 중심을 잇는 꺾은선 대신 모퉁이를 둥글린 선을 따라 가속 · 감속하고, 목표 지점에 정확히 선다.
        /// 최고 속도는 옛 값(칸마다 도로 배율) 그대로다. 돌려주는 값은 옛 <see cref="FollowRoute"/>와 같다(도로가 아닌 목표 칸이라 경로 끝에 섰으면 참).
        /// </summary>
        private bool FollowSmooth(Vector2 finalTarget, float stopDistance, float dt, FireGrid grid, SimConfig config, float speedScale)
        {
            if (smoothDrivenTick < tickCounter - 1) { smooth.Clear(); smoothBuiltVersion = -1; }   // 한 틱이라도 쉬었으면 서 있던 것이다
            smoothDrivenTick = tickCounter;

            Vector2Int tail = Vector2Int.FloorToInt(finalTarget);
            bool blockedTail = grid.VehicleBlockedAt(tail.x, tail.y) && tail != CurrentCell;
            Vector2 goal = finalTarget;
            // 1칸 안쪽의 여유(도착 판정용 0.05 · 도로 칸 0.6)는 「그 지점에 선다」는 뜻 — 매끈한 이동은 목표 점에 정확히 선다.
            // 사거리만큼 떨어져 서는 것(불 · 급수 지점)은 그대로.
            float stop = stopDistance < 1f ? 0f : stopDistance;
            if (blockedTail)
            {
                goal = path.Count > 0 ? CellCenter(path[path.Count - 1]) : Position;
                if (Vector2Int.FloorToInt(goal) == tail) goal = Position;
                stop = 0f;
            }
            if (smoothBuiltVersion != pathVersion || (smoothBuiltGoal - goal).sqrMagnitude > 1e-6f || !Mathf.Approximately(smoothBuiltStop, stop))
            {
                smooth.Build(Position, path, pathIndex, goal, stop, config.VehicleCornerRadiusCells, config.VehicleCornerSpeedFraction);
                smoothBuiltVersion = pathVersion;
                smoothBuiltGoal = goal;
                smoothBuiltStop = stop;
            }

            float baseSpeed = SpeedOf(config) * speedScale;
            float SpeedAt(Vector2 p) => baseSpeed * Mathf.Max(1f, pathfinder.VehicleSpeedMultiplierAt(grid, config, Vector2Int.FloorToInt(p)));
            driveTopSpeed = SpeedAt(Position);
            float accel = driveTopSpeed / config.VehicleAccelSeconds;
            smooth.TravelCap = FollowCap(grid, config, dt);
            Vector2 position = Position;
            Vector2 before = Position;
            float travelledBefore = smooth.Travelled;
            bool arrived = smooth.Advance(ref position, SpeedAt, accel, dt);

            // 걸음이 다른 소방차 몸과 겹치게 되면 그 걸음을 물린다(합류 · 교차에서 먼저 들어간 차가 이긴다). 이미 겹쳐 있으면 빠져나가게 둔다.
            // 서 있는 차에 4초 막히면 안전판이 3초 접는다.
            if (Peers != null && followIgnoreSeconds <= 0f && (position - before).sqrMagnitude > 1e-8f)
            {
                Vector2 heading = (position - before).normalized;
                if (OverlapsPeer(position, heading, config, out bool stationary) && !OverlapsPeer(before, Heading, config, out _))
                {
                    smooth.Rewind(travelledBefore);
                    FollowDebug = $"몸 겹침으로 걸음을 물림 (정지 {stationary})";
                    position = before;
                    arrived = false;
                    if (stationary)
                    {
                        followStuckSeconds += dt;
                        if (followStuckSeconds > 4f) { followStuckSeconds = 0f; followIgnoreSeconds = 3f; FollowValveUses++; }
                    }
                }
            }
            Position = position;

            // 지나온 경로 칸은 넘긴다(RouteStart · 남은 경로 표시가 쓴다). 한 틱에 2칸 넘게 달리므로 바로 다음 칸만 보면
            // 지나쳐 버린 칸에서 멈춘다 — 앞으로 몇 칸을 훑어 지금 자리(칸 · 0.75칸 안)에 닿은 마지막 칸 다음으로 옮긴다.
            if (arrived) pathIndex = path.Count;
            else
            {
                int reached = -1;
                for (int k = pathIndex; k < path.Count && k < pathIndex + 12; k++)
                    if (path[k] == CurrentCell || Vector2.Distance(Position, CellCenter(path[k])) < .75f) reached = k;
                if (reached >= 0) pathIndex = reached + 1;
            }
            return arrived && blockedTail;
        }

        // ── 도시 안 도로 전용(2026-12-14) ─────────────────────────────

        /// <summary>도시 지도이고 차나 목표가 도시 안이면 도로 규칙(바퀴 달린 지상 장비는 도로 칸만). 숲 지도는 늘 거짓.</summary>
        private bool CityRoadRules(FireGrid grid, Vector2Int target) =>
            grid.City != null && (grid.InCityCell(CurrentCell.x, CurrentCell.y) || grid.InCityCell(target.x, target.y));

        /// <summary>
        /// from(대주는 차가 설 점 · 몸 방향 heading)에서 사다리차까지 호스가 건물 · 다른 차 몸을 안 뚫고, 그 자리에 선 차가 이 사다리차의 다른 호스를 안 밟나.
        /// </summary>
        private bool HoseClear(Vector2 from, Vector2 heading, Vector2 anchor, FireTruck ladder, FireGrid grid, SimConfig config)
        {
            if (!grid.SightClear(from, anchor, null)) return false;
            if (Peers == null) return true;
            float margin = SimConfig.CityTruckWidthCells * .5f + config.LadderHoseClearCells;
            foreach (FireTruck q in Peers)
            {
                if (q == this || q == ladder || q.Lost || q.IsStored || q.IsTraining) continue;
                Vector2 at = q.ParkTarget;
                float half = Mathf.Max(0f, q.BodyLengthCells(config) - SimConfig.CityTruckWidthCells) * .5f;
                if (SegmentDistance(from, anchor, at - q.Heading * half, at + q.Heading * half) < margin) return false;
                if ((q.SupplyLadder != ladder && q.AssignedTruck != ladder) || !q.hasSupplyStand) continue;
                float mine = Mathf.Max(0f, BodyLengthCells(config) - SimConfig.CityTruckWidthCells) * .5f;
                if (SegmentDistance(q.standPos, q.supplyAnchor, from - heading * mine, from + heading * mine) < margin) return false;
            }
            return true;
        }

        /// <summary>p(몸 방향 heading)에 서면 다른 차의 대주기 · 소화전 호스를 밟나.</summary>
        private bool StandsOnHose(Vector2 p, Vector2 heading, SimConfig config)
        {
            if (Peers == null) return false;
            float margin = SimConfig.CityTruckWidthCells * .5f + config.LadderHoseClearCells;
            float half = Mathf.Max(0f, BodyLengthCells(config) - SimConfig.CityTruckWidthCells) * .5f;
            foreach (FireTruck q in Peers)
            {
                if (q == this || q.Lost) continue;
                if (q.SupplyLadder != null && q.hasSupplyStand &&
                    SegmentDistance(q.standPos, q.supplyAnchor, p - heading * half, p + heading * half) < margin) return true;
                if (q.TryHydrantHose(out Vector2 from, out Vector2 to) && SegmentDistance(from, to, p - heading * half, p + heading * half) < margin) return true;
            }
            return false;
        }

        /// <summary>두 선분 사이 가장 가까운 거리(2D).</summary>
        private static float SegmentDistance(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;
            Vector2 r = b - a, s = d - c;
            float denom = Cross(r, s);
            if (Mathf.Abs(denom) > 1e-9f)
            {
                float t = Cross(c - a, s) / denom, u = Cross(c - a, r) / denom;
                if (t >= 0f && t <= 1f && u >= 0f && u <= 1f) return 0f;
            }
            float Point(Vector2 p, Vector2 x, Vector2 y)
            {
                Vector2 e = y - x;
                float k = e.sqrMagnitude > 1e-9f ? Mathf.Clamp01(Vector2.Dot(p - x, e) / e.sqrMagnitude) : 0f;
                return Vector2.Distance(p, x + e * k);
            }
            return Mathf.Min(Mathf.Min(Point(a, c, d), Point(b, c, d)), Mathf.Min(Point(c, a, b), Point(d, a, b)));
        }

        private void ClearStand()
        {
            supportBuilding = null;   // 사람 명령 — 대주기도 그만(찍은 건물이 고층이면 명단이 다시 맡길 수 있다)
            SupplyLadder = null;
            engagedBuilding = null;
            hasSupplyStand = false;
            hasStand = false;
            WaterOutOfReachFromRoad = false;
        }

        /// <summary>
        /// 목표에 물이 닿는(range 안) 도로 칸으로 간다. 지금 잡아 둔 칸이 새 목표에도 닿으면 그대로 쓴다(경로를 다시 안 찾는다).
        /// 가는 중이면 참, 그 칸에 와 있으면 거짓(그런데도 못 닿으면 <see cref="WaterOutOfReachFromRoad"/>).
        /// </summary>
        private bool DriveToStand(FireGrid grid, SimConfig config, RectInt target, bool pointTarget, float range, float dt,
                                  Building building = null)
        {
            bool sameTarget = hasStand && standTarget.Equals(target) && standPoint == pointTarget && Mathf.Approximately(standRange, range);
            bool stillReaches = hasStand && standInRange && StandReaches(grid, target, pointTarget, range, standCell, building, config.CityCurbInsetCells);
            if (!sameTarget && !stillReaches)
            {
                if (!grid.TryVehicleStandCell(target, pointTarget, range, Position, out Vector2Int cell, out bool inRange, building, config.CityCurbInsetCells))
                {
                    hasStand = false;
                    WaterOutOfReachFromRoad = true;
                    return false;
                }
                RectInt part = !pointTarget && building != null && building.IsMultiPart ? building.NearestPart(new Vector2(cell.x + .5f, cell.y + .5f)) : target;
                Vector2 chosen = grid.StandPointIn(cell, part, pointTarget, config.CityCurbInsetCells);   // 칸 중심이 아니라 목표 쪽 연석 점(2026-12-17)
                // 다른 소방차가 이미 서 있거나 그 점으로 가는 중이면 겹치지 않게 정차 간격 이상 떨어진 다음 자리로(같은 규칙: ParkSpotPlanner).
                var taken = new System.Collections.Generic.List<Vector2>();
                if (Peers != null)
                    foreach (FireTruck q in Peers)
                        if (q != this && !q.Lost && !q.IsStored && !q.IsTraining) taken.Add(q.ParkTarget);
                float spacing = ParkSpacingCells(config);
                // 명령으로 보낸 차와 같은 규칙(ParkSpotPlanner)으로 연석 쪽 자리를 고른다 — 길 가운데에 서서 뒤차를 막지 않고, 여러 대가 같은 불로 가도 서로 다른 자리(2026-12-17).
                {
                    var cands = ParkSpotPlanner.Candidates(grid, config, building, target.center, 0f, range);
                    for (int c = cands.Count - 1; c >= 0; c--)
                        if (StandsOnHose(cands[c].Point, ParkSpotPlanner.RoadAxis(grid, cands[c].Cell), config)) cands.RemoveAt(c);
                    // 연석 쪽 후보에 물이 닿는 자리가 없는데 옛 방식(칸 중심에 가까운 점)은 닿으면 옛 자리를 그대로 쓴다 — 닿는 자리를 잃지 않게.
                    // 그 옛 자리에 다른 차가 이미 서 있거나 가는 중이면(정차 간격 안) 겹쳐 서지 않고 고른 자리(닿지 않더라도)로 간다(2026-12-20 — 전에는 여러 대가 옛 자리 한 점에 겹쳤다).
                    if (ParkSpotPlanner.TryPick(cands, taken, Position, spacing, building != null, out ParkSpotPlanner.Candidate alt, PreferWallCells(config)) &&
                        (alt.InRange || !inRange || !ParkSpotPlanner.IsFree(chosen, taken, spacing)))
                    {
                        cell = alt.Cell;
                        inRange = alt.InRange;
                        chosen = alt.Point;
                    }
                }
                bool newCell = !hasStand || cell != standCell;
                standCell = cell;
                standInRange = inRange;
                standPos = chosen;
                if (newCell) SetPath(pathfinder.FindPath(grid, config, RouteStart, cell));
                hasStand = true;
            }
            standTarget = target;
            standPoint = pointTarget;
            standRange = range;
            WaterOutOfReachFromRoad = !standInRange;
            Vector2 goal = standPos;
            if (Vector2.Distance(Position, goal) <= .05f) { path.Clear(); return false; }
            // 경로가 비었는데(살수하느라 지웠다 · 다른 일이 경로를 바꿨다) 칸에 아직 없다 — 다시 찾는다.
            if (pathIndex >= path.Count || path[path.Count - 1] != standCell)
            {
                SetPath(pathfinder.FindPath(grid, config, RouteStart, standCell));
                hasStand = true;
            }
            if (FollowRoute(goal, .05f, dt, grid, config)) { path.Clear(); return false; }
            return true;
        }

        private static bool StandReaches(FireGrid grid, RectInt target, bool pointTarget, float range, Vector2Int cell, Building building, float curbInset)
        {
            if (!pointTarget && building != null && building.IsMultiPart) target = building.NearestPart(new Vector2(cell.x + .5f, cell.y + .5f));   // 큰 건물 — 가장 가까운 사각형
            Vector2 c = grid.StandPointIn(cell, target, pointTarget, curbInset);
            bool near;
            if (pointTarget) near = Vector2.Distance(c, target.center) <= range;
            else
            {
                float dx = Mathf.Max(target.xMin - c.x, 0f, c.x - target.xMax);
                float dy = Mathf.Max(target.yMin - c.y, 0f, c.y - target.yMax);
                near = dx * dx + dy * dy <= range * range;
            }
            return near && grid.StandSees(target, pointTarget, c, building);
        }

        /// <summary>도로 칸에 와 있는데 물이 안 닿는다 — 거기서 기다린다.</summary>
        private void StandIdle()
        {
            Activity = TruckActivity.Idle;
            IdleReason = WaterOutOfReachFromRoad ? "도로에서 물이 닿지 않음" : "도로로 가는 중";
        }
    }
}
