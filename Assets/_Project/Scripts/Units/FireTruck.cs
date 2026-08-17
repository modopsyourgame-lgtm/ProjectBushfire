using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>HUD에 그대로 찍히는 소방차 활동 상태.</summary>
    public enum TruckActivity { Idle, Suppressing, Slowing, Moving, Refilling, Retreating }

    /// <summary>
    /// 소방차 1대. 대원의 이동 수단이자 진화 전력.
    ///
    /// 핵심 원칙: 항상 자동 살수 태세다. 명령이 없어도 사거리 안에 불이 있으면 뿌린다.
    /// 플레이어는 어디에 세울지만 정한다. 셀 하나씩 지시하는 방식은
    /// 차가 여러 대가 되는 순간 조작이 불가능해진다.
    /// </summary>
    public class FireTruck : Unit
    {
        // AutoRefill이 PlayerRefill과 따로 있는 이유: 급수 절차는 같지만 후퇴 판정이
        // 다르다. 플레이어가 직접 보낸 급수는 명령이 우선이라 자동 후퇴에 끼어들지
        // 않지만, 물이 떨어져 스스로 가는 급수는 자동 행동이므로 후퇴가 걸려야 한다.
        // 둘을 한 모드로 묶었더니 소방차 소실 10건이 전부 급수 이동 중에 났다.
        private enum Mode { Auto, PlayerMove, PlayerRefill, AutoRefill, PreventiveSpray, Retreating }

        private readonly IReadOnlyList<WaterPoint> waterPoints;
        private readonly RoadPathfinder pathfinder;
        private readonly List<Vector2Int> path = new();

        private Mode mode = Mode.Auto;
        private Vector2Int targetCell;
        private WaterPoint refillPoint;
        private int pathIndex;
        private float stopDistance = 0.6f;

        // 자동 급수를 떠나기 전 서 있던 자리. 채우고 나면 여기로 돌아온다.
        // autoAnchor는 "급수 갔다 돌아올 자리"라 소방차가 움직일 때마다 갱신된다.
        // 그걸 추격 기준점으로 쓰면 60셀 이동 → 거기서 다시 60셀 → 또 60셀로 누적되어
        // 맵 끝까지 흘러간다. 배치가 무의미해지고, 화면에서는 소방차가 제멋대로
        // 돌아다니는 것으로 보인다.
        //
        // commandAnchor는 플레이어가 세운 자리다. 자동 행동으로는 갱신되지 않는다.
        // 소방차는 이 지점에서 추격 반경 안에서만 움직인다 — 다른 구역의 불에 가려면
        // 플레이어가 다시 배치해야 한다. 여러 대를 나눠 배치하는 것이 그래야 의미를 갖는다.
        private Vector2 commandAnchor;

        // 구역에 불이 없는 채로 흐른 시간. 일정 시간을 넘기면 자유 추격으로 푼다.
        // 안 그러면 수동적으로 플레이할 때 소방차가 빈 구역을 지키며 판이 그냥 진다.
        private float zoneIdleSeconds;
        private Vector2 autoAnchor;
        private bool returningToAnchor;
        private Vector2 retreatTarget, retreatOrigin;
        private float retargetTimer;

        // 상점 업그레이드는 생성 시점에 한 번만 읽어 박아 둔다. 매 틱 조회하지 않는 이유는
        // 화재 도중 능력치가 바뀌면 안 되기 때문 — 구매 효과는 다음 화재부터다.
        private readonly float speedMultiplier;
        private readonly float sprayRateMultiplier;

        public float Water { get; private set; }
        public float WaterCapacity { get; private set; }

        /// <summary>이번 판에 실제로 뿌린 물(L). 정산에서 비용으로 차감된다.</summary>
        public float TotalWaterUsed { get; private set; }

        /// <summary>HUD 표시용 현재 활동.</summary>
        public TruckActivity Activity { get; private set; } = TruckActivity.Idle;

        /// <summary>대기 중이라면 그 이유. 아니면 빈 문자열.</summary>
        public string IdleReason { get; private set; } = "불 없음";

        /// <summary>지금 뿌리는 대상이 미착화 셀(예방 살수)인지.</summary>
        public bool IndirectMode { get; private set; }

        /// <summary>
        /// 배치 구역을 벗어나 자유롭게 불을 찾는 중인지. 구역이 오래 비어 있을 때만 참이다.
        /// HUD에서 "구역 대기"와 "자유 추격 중"을 가르는 값이다.
        /// </summary>
        public bool FreeChasing { get; private set; }

        public IReadOnlyList<Vector2Int> Path => path;
        public int PathIndex => pathIndex;

        public FireTruck(Vector2 startPosition, SimConfig config, System.Random rng,
                         IReadOnlyList<WaterPoint> waterPoints, RoadPathfinder pathfinder,
                         Game.PlayerProfile profile = null)
        {
            Name = AussieNames.NextTanker(rng);
            Position = startPosition;
            autoAnchor = startPosition;
            commandAnchor = startPosition;

            speedMultiplier = profile != null ? profile.MoveSpeedMultiplier : 1f;
            sprayRateMultiplier = profile != null ? profile.SprayRateMultiplier : 1f;

            WaterCapacity = config.TruckWaterCapacity +
                            (profile != null ? profile.WaterCapacityBonus : 0f);
            Water = WaterCapacity;

            this.waterPoints = waterPoints;
            this.pathfinder = pathfinder;
        }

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
                        : $"진화 중 ({targetCell.x},{targetCell.y})",
                    TruckActivity.Slowing => FreeChasing
                        ? $"확산 억제 중 · 자유 추격 ({targetCell.x},{targetCell.y})"
                        : $"확산 억제 중 ({targetCell.x},{targetCell.y})",
                    TruckActivity.Moving => $"이동 중 → ({targetCell.x},{targetCell.y})",
                    TruckActivity.Refilling => $"급수 중 {Water:F0}L",
                    TruckActivity.Retreating => "후퇴 중 (위험)",
                    _ => FreeChasing ? $"자유 추격 중 — {IdleReason}" : $"구역 대기 — {IdleReason}",
                };
            }
        }

        protected override void OnCasualty(SimConfig config)
        {
            Lost = true;
            // 어느 상태에서 죽었는지가 원인을 가른다. 플레이어 명령 중이면 후퇴 판정이
            // 아예 걸리지 않는 구간이고(Mode.Auto일 때만 본다), Retreating이면
            // 도망은 쳤는데 못 빠져나온 것이다. 둘은 고칠 곳이 완전히 다르다.
            Debug.LogError($"[소실] {Name} 화재에 갇혀 소실. " +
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
            targetCell = cell;
            stopDistance = standoff;
            refillPoint = null;
            returningToAnchor = false;
            SetPath(route);
            mode = Mode.PlayerMove;
        }

        /// <summary>명시적 예방 살수. 미착화 셀에 수분을 넣는다.</summary>
        public void OrderPreventiveSpray(Vector2Int cell, IReadOnlyList<Vector2Int> route)
        {
            targetCell = cell;
            refillPoint = null;
            returningToAnchor = false;
            SetPath(route);
            mode = Mode.PreventiveSpray;
        }

        public void OrderRefill(WaterPoint point, IReadOnlyList<Vector2Int> route)
        {
            refillPoint = point;
            targetCell = point.Cell;
            returningToAnchor = false;
            SetPath(route);
            mode = Mode.PlayerRefill;
        }

        private void SetPath(IReadOnlyList<Vector2Int> route)
        {
            path.Clear();
            pathIndex = 0;
            if (route != null) path.AddRange(route);
        }

        // ── 실행 ────────────────────────────────────────────────────
        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost) return;
            UpdateDanger(dt, grid, config);

            // 자동 후퇴는 스스로 일하는 중(Auto)일 때만 건다.
            //
            // 예전에는 명령보다도 우선했는데, 그러면 관목 화재에 접근하는 도중
            // 계속 발동해 살수를 시작조차 못 한다. 안전 장치가 게임을 막는 셈이다.
            // 플레이어가 위험을 감수하고 보내겠다면 그 판단을 존중한다 —
            // 기획서 원칙대로 UI가 막는 게 아니라 결과가 가르친다.
            // 경고는 HUD에 그대로 뜨므로 위험은 계속 보인다.
            // 자동 급수도 자동 행동이다. 여기서 빼면 물 떨어진 소방차가 후퇴 판정
            // 없이 불 속을 가로질러 급수하러 간다 — 실측 소실 10건이 전부 이 경로였다.
            bool autoControlled = mode == Mode.Auto || mode == Mode.AutoRefill;
            if (autoControlled && ShouldRetreat(grid, config, out string reason))
            {
                retreatOrigin = Position;   // 안전해지면 돌아올 자리
                retreatTarget = ChooseEscapeTarget(grid, config);
                retargetTimer = config.RetreatRetargetSeconds;
                path.Clear();
                mode = Mode.Retreating;
                Debug.LogWarning($"[{Name}] {reason} — " +
                                 $"({retreatTarget.x:F0},{retreatTarget.y:F0})로 긴급 이탈.");
            }

            switch (mode)
            {
                case Mode.Retreating: TickRetreat(dt, grid, config); break;
                case Mode.PlayerMove: TickPlayerMove(dt, grid, config); break;
                case Mode.PlayerRefill:
                case Mode.AutoRefill: TickPlayerRefill(dt, grid, config); break;
                case Mode.PreventiveSpray: TickPreventive(dt, grid, config); break;
                default: TickAuto(dt, grid, config); break;
            }
        }

        /// <summary>
        /// 기본 태세. 사거리 안의 불을 알아서 잡고, 조금 벗어난 불은 다가가서 잡는다.
        /// 추격 반경 밖이면 움직이지 않는다 — 멋대로 돌아다니면 배치가 무의미해진다.
        /// </summary>
        private void TickAuto(float dt, FireGrid grid, SimConfig config)
        {
            IndirectMode = false;
            UpdateZoneMode(dt, grid, config);

            if (Water <= 0f)
            {
                BeginAutoRefill(grid, config);
                return;
            }

            // 급수를 마치고 원래 자리로 돌아오는 중.
            if (returningToAnchor)
            {
                Activity = TruckActivity.Moving;
                if (Vector2.Distance(Position, autoAnchor) > 0.6f)
                {
                    FollowRoute(autoAnchor, dt, grid, config);
                    return;
                }
                returningToAnchor = false;
                path.Clear();
            }

            float sprayRange = config.SprayRangeCells;
            float chaseRange = sprayRange * config.ChaseRangeMultiplier;

            // 자동 살수의 우선순위:
            //   1. 진화 가능한 연소 셀 (직접공격)
            //   2. 없으면 곧 착화될 미착화 셀 (간접공격 — 확산 억제)
            //   3. 둘 다 없으면 대기
            //
            // 2번이 없으면 극한 화재 앞에서 아무것도 안 하고 서 있게 된다.
            // 극한 화선은 못 끄지만 앞쪽에 물을 뿌려 착화를 늦출 수는 있다.
            if (!grid.TryFindSuppressibleCell(Position, chaseRange, out Vector2Int fire) ||
                !InAssignedZone(CellCenter(fire), config))
            {
                TickSlowSpread(dt, grid, config);
                return;
            }

            targetCell = fire;
            float distance = Vector2.Distance(Position, CellCenter(fire));

            // 사거리 안이면 선 자리가 어디든 뿌린다. 위험하면 후퇴 판정이 따로 뺀다.
            if (distance <= sprayRange)
            {
                Activity = TruckActivity.Suppressing;
                path.Clear();
                SprayAt(fire, dt, grid, config, false);
                return;
            }

            // 아직 멀다. 다만 이미 위험 구역 안이라면 더 들어가지 않는다 —
            // 목표 셀은 높음이어도 바로 옆 극한 셀의 반경(10셀) 안으로 들어가게 되고,
            // 그러면 위험도가 차올라 후퇴 → 복귀를 반복하며 물을 한 방울도 못 뿌린다.
            //
            // 전면 차단(주변에 극한이 있으면 아예 접근 금지)으로 해 봤다가 되돌렸다.
            // 대형 화재에는 15셀 안에 극한이 거의 항상 있어서 진화 중앙값이 426 → 83으로
            // 무너졌다. 막아야 하는 것은 '접근' 자체가 아니라 '위험 구역 안으로의 전진'이다.
            if (InDangerZone)
            {
                TickSlowSpread(dt, grid, config);
                return;
            }

            Activity = TruckActivity.Moving;
            MoveToward(CellCenter(fire), SpeedOf(config), dt, grid, config, true);
            autoAnchor = Position;
            return;
        }

        /// <summary>
        /// 배치 지점에서 추격 반경 안인가. 자기 구역 밖의 불은 쫓지 않는다.
        /// </summary>
        private bool InAssignedZone(Vector2 point, SimConfig config) =>
            FreeChasing ||
            Vector2.Distance(point, commandAnchor) <= config.RedeployRangeCells;

        /// <summary>
        /// 구역이 비어 있는 시간을 세어 자유 추격 여부를 정한다.
        /// 구역에 불이 다시 생기면 즉시 구역 모드로 돌아온다 — 플레이어가 세운
        /// 자리를 지키는 것이 기본이고, 자유 추격은 방치됐을 때의 예외다.
        /// </summary>
        private void UpdateZoneMode(float dt, FireGrid grid, SimConfig config)
        {
            if (grid.HasAnyFireWithin(commandAnchor, config.RedeployRangeCells))
            {
                zoneIdleSeconds = 0f;
                FreeChasing = false;
                return;
            }

            zoneIdleSeconds += dt;
            if (zoneIdleSeconds >= config.ZoneFreeChaseAfterSeconds) FreeChasing = true;
        }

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

            Vector2 searchOrigin = FreeChasing ? Position : commandAnchor;

            if (!grid.TryFindPreIgnitionCell(searchOrigin, searchRange,
                                             config.IndirectWetTargetMoisture, out Vector2Int ahead))
            {
                Activity = TruckActivity.Idle;
                IdleReason = grid.HasAnyFireWithin(Position, searchRange)
                    ? "극한 — 억제할 자리 없음"
                    : "불 없음";
                return;
            }

            targetCell = ahead;
            float distance = Vector2.Distance(Position, CellCenter(ahead));

            if (distance > config.IndirectRangeCells)
            {
                Activity = TruckActivity.Moving;
                MoveToward(CellCenter(ahead), SpeedOf(config), dt, grid, config, true);
                autoAnchor = Position;
                return;
            }

            Activity = TruckActivity.Slowing;
            IndirectMode = true;
            path.Clear();
            SprayAt(ahead, dt, grid, config, true);
        }

        private void BeginAutoRefill(FireGrid grid, SimConfig config)
        {
            refillPoint = NearestWaterPoint();
            if (refillPoint == null)
            {
                Activity = TruckActivity.Idle;
                IdleReason = "물 없음 · 급수 지점 없음";
                return;
            }

            autoAnchor = Position;          // 채우고 여기로 돌아온다
            returningToAnchor = true;
            SetPath(pathfinder.FindPath(grid, config, CurrentCell, refillPoint.Cell));
            mode = Mode.AutoRefill;         // 급수 절차는 동일하되 후퇴 판정은 받는다
            Activity = TruckActivity.Refilling;
        }

        private void TickPlayerMove(float dt, FireGrid grid, SimConfig config)
        {
            Activity = TruckActivity.Moving;

            if (Vector2.Distance(Position, CellCenter(targetCell)) <= stopDistance)
            {
                path.Clear();
                autoAnchor = Position;
                mode = Mode.Auto;           // 도착하면 다시 자동 살수 태세
                return;
            }

            FollowRoute(CellCenter(targetCell), dt, grid, config);
        }

        private void TickPlayerRefill(float dt, FireGrid grid, SimConfig config)
        {
            if (refillPoint == null) { mode = Mode.Auto; return; }

            if (Vector2.Distance(Position, refillPoint.Center) > config.WaterPointRadiusCells)
            {
                Activity = TruckActivity.Refilling;
                FollowRoute(refillPoint.Center, dt, grid, config);
                return;
            }

            path.Clear();
            Activity = TruckActivity.Refilling;
            Water = Mathf.Min(WaterCapacity, Water + config.WaterPointRefillPerSecond * dt);
            if (Water < WaterCapacity) return;

            SetPath(pathfinder.FindPath(grid, config,
                                        CurrentCell, new Vector2Int((int)autoAnchor.x, (int)autoAnchor.y)));
            mode = Mode.Auto;
        }

        private void TickPreventive(float dt, FireGrid grid, SimConfig config)
        {
            IndirectMode = true;

            if (Water <= 0f) { BeginAutoRefill(grid, config); return; }

            if (Vector2.Distance(Position, CellCenter(targetCell)) > config.IndirectRangeCells)
            {
                Activity = TruckActivity.Moving;
                FollowRoute(CellCenter(targetCell), dt, grid, config);
                return;
            }

            path.Clear();
            Activity = TruckActivity.Suppressing;
            SprayAt(targetCell, dt, grid, config, true);

            // 충분히 적셨으면 자동 태세로 돌아간다.
            if (grid.GetCell(targetCell.x, targetCell.y).moisture >= 95f)
            {
                autoAnchor = Position;
                mode = Mode.Auto;
            }
        }

        private void SprayAt(Vector2Int cell, float dt, FireGrid grid, SimConfig config, bool preventive)
        {
            // 살수 속도 개선은 '유량'을 올린다. 셀당 필요 물량은 그대로이므로
            // 걸리는 시간만 줄고 물이 싸지지는 않는다.
            float perSecond = config.SprayWaterPerCell / config.SprayDurationSeconds
                              * sprayRateMultiplier;
            float used = Mathf.Min(Water, perSecond * dt);
            Water -= used;
            TotalWaterUsed += used;

            float fraction = used / Mathf.Max(0.01f, config.SprayWaterPerCell);

            if (preventive)
            {
                grid.ApplyWater(cell.x, cell.y, config.IndirectMoistureGain * fraction, 0f);
                return;
            }

            FireIntensityGrade grade = grid.GradeAt(cell.x, cell.y);
            grid.ApplySuppressionWater(cell.x, cell.y, used);
            grid.ApplyWater(cell.x, cell.y,
                            config.SprayMoistureGain * fraction,
                            config.SprayHeatReduction * fraction
                                * config.SuppressionEffectiveness(grade));
        }

        /// <summary>
        /// 후퇴 발동 판정. 위험도 절대값만 보면 극한 화재에서 늦는다 —
        /// 강도 40,000 kW/m에서는 초당 100 넘게 차올라 위험도 50 시점에 남은 시간이
        /// 0.5초뿐이고, 그 사이 갈 수 있는 거리는 5셀인데 위험 반경은 10셀이다.
        /// 그래서 '남은 시간'과 '극한 근접'을 함께 본다.
        /// </summary>
        private bool ShouldRetreat(FireGrid grid, SimConfig config, out string reason)
        {
            // "극한이 반경 안에 있으면 즉시 후퇴"는 뺐다. 접근을 원천 차단해서
            // 진화가 아예 불가능해졌다. 강도가 아니라 위험이 실제로 차오르는지로 본다.
            if (NeedsRetreat(config, SpeedOf(config) * config.RetreatSpeedMultiplier,
                             out reason))
                return true;

            // 마지막 안전장치. 위 두 조건이 놓친 느린 축적을 잡는다.
            if (Danger >= config.TruckRetreatDanger)
            {
                reason = $"위험도 {Danger:F0}";
                return true;
            }

            reason = null;
            return false;
        }

        /// <summary>
        /// 위험 구역 밖으로만 물러난다. 물이 남아 있으면 급수 지점으로 가지 않는다 —
        /// 전선에서 이탈하면 위험이 사라진 뒤 복귀하는 데 시간이 다 든다.
        /// </summary>
        private void TickRetreat(float dt, FireGrid grid, SimConfig config)
        {
            Activity = TruckActivity.Retreating;

            // 불이 쫓아오면 목표가 낡는다. 위험 구역 안이면 주기적으로 다시 고른다.
            retargetTimer -= dt;
            if (InDangerZone && retargetTimer <= 0f)
            {
                retreatTarget = ChooseEscapeTarget(grid, config);
                retargetTimer = config.RetreatRetargetSeconds;
            }

            // InDangerZone을 조건에 걸면 노출이 잠깐 0이 된 순간 멈춰 서서 다시 휩쓸린다.
            // 고른 목표는 안전한 자리이므로 도착까지 간다.
            if (Vector2.Distance(Position, retreatTarget) > 1f)
            {
                MoveToward(retreatTarget, SpeedOf(config) * config.RetreatSpeedMultiplier,
                           dt, grid, config, true);
                return;
            }

            if (Danger > config.TruckResumeDanger) return;

            // 안전해졌다. 물이 없으면 급수부터, 있으면 원래 자리로.
            //
            // "원래 자리가 위험하면 제자리에서 재교전"으로 바꿔 봤으나 더 나빠졌다 —
            // 순직 시드 4/12 → 7/12, 점수 중앙값 3,670 → 0. 후퇴 횟수는 7,138 → 1,488로
            // 줄었으니 왕복 자체는 사라졌는데 사망은 늘었다. 물러났다 돌아가기를 반복하는
            // 편이 화선 앞에 남아 있는 것보다 안전했다는 뜻이다. 되돌린다.
            autoAnchor = retreatOrigin;
            if (Water <= 0f) { BeginAutoRefill(grid, config); return; }

            SetPath(pathfinder.FindPath(grid, config, CurrentCell,
                                        new Vector2Int((int)retreatOrigin.x, (int)retreatOrigin.y)));
            returningToAnchor = true;
            mode = Mode.Auto;
        }

        private WaterPoint NearestWaterPoint()
        {
            WaterPoint best = null;
            float bestDistance = float.MaxValue;

            foreach (WaterPoint point in waterPoints)
            {
                float distance = Vector2.Distance(Position, point.Center);
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = point;
            }

            return best;
        }

        private void FollowRoute(Vector2 finalTarget, float dt, FireGrid grid, SimConfig config)
        {
            if (pathIndex < path.Count)
            {
                if (MoveToward(CellCenter(path[pathIndex]), SpeedOf(config),
                               dt, grid, config, true))
                    pathIndex++;
                return;
            }

            MoveToward(finalTarget, SpeedOf(config), dt, grid, config, true);
        }
    }
}
