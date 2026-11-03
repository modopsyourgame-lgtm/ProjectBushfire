using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 기체가 곧 전술이다.
    ///
    ///   헬기(경·중형) — 물. 가까운 수면에서 퍼 올려 계속 왕복한다. 지속 유닛.
    ///   SEAT          — 지연제. 선으로 뿌려 안 탄 곳을 못 타게 한다.
    ///   LAT           — 물. 선으로 대량 살수해 화선을 적신다. 판당 두세 번의 결정타.
    ///
    /// 새 기종은 반드시 끝에 추가할 것.
    /// </summary>
    public enum AircraftKind { LightHeli, MediumHeli, Seat, Lat }

    /// <summary>HUD에 그대로 찍히는 항공기 상태.</summary>
    public enum AircraftActivity { Idle, Outbound, Dropping, Returning, Loading, Scooping }

    /// <summary>
    /// 항공 유닛 1기.
    ///
    /// 헬기와 고정익은 제약의 종류가 다르다.
    ///   헬기   — 재출격 대기가 없다. 수면에서 퍼 올려 바로 되돌아가므로
    ///            <b>왕복 거리</b>가 유일한 제약이고, 명령을 한 번 주면 계속 일한다.
    ///   고정익 — 기지로 돌아가 재적재해야 한다. <b>재출격 대기</b>가 제약이라
    ///            "언제 쓸 것인가"가 판단이 된다.
    ///
    /// 그래서 헬기는 점 목표, 고정익은 선 목표를 받는다.
    /// </summary>
    public class Aircraft : Unit
    {
        private readonly AircraftKind kind;
        private readonly Vector2 basePosition;   // 헬리패드·격납고. 고정익은 여기서 채운다.

        private readonly List<Vector2Int> plannedLine = new();
        private int planIndex;

        private Vector2Int dropTarget;
        private bool hasTarget;
        private float reloadTimer;

        // 헬기는 명령을 한 번 받으면 물을 채워 가며 계속 그 자리를 때린다.
        // 플레이어가 새 목표를 주거나 그 일대에 불이 없어질 때까지 유지된다.
        private bool standingOrder;
        private Vector2Int waterTarget;

        /// <summary>남은 적재량(L). 물이거나 지연제다.</summary>
        public float Load { get; private set; }

        public float Capacity { get; }

        /// <summary>탱크 채움 비율 0~1. 급수 게이지가 그대로 읽는다.</summary>
        public float LoadFraction => Capacity > 0f ? Mathf.Clamp01(Load / Capacity) : 0f;

        /// <summary>이번 판의 출격 횟수. 정산에서 비용이 된다.</summary>
        public int Sorties { get; private set; }

        public AircraftActivity Activity { get; private set; } = AircraftActivity.Idle;

        /// <summary>지금 강풍으로 이륙이 막혀 있는지. 정비·급수는 그대로 진행된다.</summary>
        public bool WindGrounded { get; private set; }

        /// <summary>대기 중이라면 그 이유.</summary>
        public string IdleReason { get; private set; } = "명령 없음";

        public AircraftKind Kind => kind;

        /// <summary>
        /// 다음 출격까지 남은 게임 분. 0이면 지금 부를 수 있다.
        /// "지금 쓸까 아껴둘까"를 고르려면 이 숫자가 보여야 한다.
        /// </summary>
        public float ReadyInGameMinutes { get; private set; }

        /// <summary>지연제를 싣는 기체인지. 물과는 효과 축이 다르다.</summary>
        public bool CarriesRetardant => kind == AircraftKind.Seat;

        /// <summary>선으로 뿌리는 기체인지. 우드래그를 받는 쪽이다.</summary>
        public bool UsesLine => kind is AircraftKind.Seat or AircraftKind.Lat;

        /// <summary>수면에서 퍼 올리는 기체인지. 기지로 안 돌아간다.</summary>
        public bool ScoopsWater => kind is AircraftKind.LightHeli or AircraftKind.MediumHeli;

        public Aircraft(AircraftKind kind, Vector2 basePosition, SimConfig config,
                        string label = null)
        {
            this.kind = kind;
            this.basePosition = basePosition;
            Position = basePosition;

            Capacity = kind switch
            {
                AircraftKind.LightHeli => config.LightHeliWater,
                AircraftKind.MediumHeli => config.MediumHeliWater,
                AircraftKind.Lat => config.LatWater,
                _ => config.SeatRetardant,
            };
            Load = Capacity;

            Name = label ?? kind switch
            {
                AircraftKind.LightHeli => "경헬기",
                AircraftKind.MediumHeli => "중형 헬기",
                AircraftKind.Lat => "대형 공중급수기",
                _ => "SEAT",
            };
        }

        public override bool HasOrderTarget => hasTarget || plannedLine.Count > planIndex;

        public override Vector2Int OrderTarget =>
            plannedLine.Count > planIndex ? plannedLine[planIndex] : dropTarget;

        /// <summary>살포 계획의 남은 셀. 렌더러가 미리보기로 그린다.</summary>
        public IReadOnlyList<Vector2Int> PlannedLine => plannedLine;

        public int PlanIndex => planIndex;

        public override string StatusText
        {
            get
            {
                if (Lost) return "소실됨";

                string load = CarriesRetardant
                    ? $"지연제 {Load:F0}L" : $"물 {Load:F0}L";

                if (WindGrounded && Activity is AircraftActivity.Idle or AircraftActivity.Outbound)
                    return $"이륙 불가 — {IdleReason} · {load}";

                return Activity switch
                {
                    AircraftActivity.Outbound => $"출격 중 → ({OrderTarget.x},{OrderTarget.y}) · {load}",
                    AircraftActivity.Dropping => CarriesRetardant
                        ? $"지연제 살포 중 ({OrderTarget.x},{OrderTarget.y}) · {load}"
                        : UsesLine
                            ? $"라인 살수 중 ({OrderTarget.x},{OrderTarget.y}) · {load}"
                            : $"물 투하 ({OrderTarget.x},{OrderTarget.y})",
                    AircraftActivity.Scooping =>
                        $"급수 중 ({waterTarget.x},{waterTarget.y}) · " +
                        $"물 {Load:F0}/{Capacity:F0}L",
                    AircraftActivity.Returning => $"기지 복귀 중 · {load}",
                    AircraftActivity.Loading => hasTarget
                        ? $"재정비 중 — {ReadyInGameMinutes:F0}분 뒤 " +
                          $"({OrderTarget.x},{OrderTarget.y})로 출격"
                        : $"재정비 중 — 다음 출격까지 {ReadyInGameMinutes:F0}분",
                    _ => $"대기 — {IdleReason} · {load}",
                };
            }
        }

        protected override void OnCasualty(SimConfig config)
        {
            // 항공기는 상공에 있으므로 지상 화재로 잃지 않는다. 안전장치로만 둔다.
            Lost = true;
            Activity = AircraftActivity.Idle;
        }

        // ── 명령 ────────────────────────────────────────────────────
        /// <summary>
        /// 헬기 물 투하 목표. 한 번 주면 물을 채워 가며 계속 그 일대를 때린다.
        ///
        /// 재정비 중이면 목표만 받아 두고 끝나는 대로 뜬다. 바로 Outbound로 바꾸면
        /// 빈 탱크로 나갔다가 즉시 돌아와 재정비가 처음부터 다시 돈다.
        ///
        /// 급수 중이라면 그 자리에서 끊고 지금까지 채운 물만 들고 나간다 — 명령이
        /// 최우선이다. 단 아직 한 방울도 못 채웠으면(수면으로 가는 중) 목표만 받아
        /// 두고 채운 뒤에 뜬다. TickOutbound가 적재 0을 보고 되돌려 보낸다.
        /// </summary>
        public void OrderDrop(Vector2Int cell)
        {
            if (Lost || UsesLine) return;

            plannedLine.Clear();
            planIndex = 0;
            dropTarget = cell;
            hasTarget = true;
            standingOrder = true;
            if (Activity != AircraftActivity.Loading) Activity = AircraftActivity.Outbound;
        }

        /// <summary>
        /// 고정익 살포 선. 점이 아니라 경로를 받는다.
        /// 적재량이 모자라면 앞쪽부터 뿌리다 떨어진다 — 어디까지 그을지가 판단이다.
        /// </summary>
        public void OrderLine(IReadOnlyList<Vector2Int> cells)
        {
            if (Lost || !UsesLine) return;

            plannedLine.Clear();
            plannedLine.AddRange(cells);
            planIndex = 0;
            hasTarget = plannedLine.Count > 0;

            // 재정비 중이면 예약만 해 둔다. 이유는 OrderDrop 주석 참조.
            if (Activity != AircraftActivity.Loading)
                Activity = hasTarget ? AircraftActivity.Outbound : AircraftActivity.Idle;
        }

        /// <summary>플레이어의 긴급 이탈. 항공기는 기지로 돌아간다.</summary>
        public override void OrderEmergencyRetreat(FireGrid grid, SimConfig config)
        {
            if (Lost) return;

            plannedLine.Clear();
            planIndex = 0;
            hasTarget = false;
            standingOrder = false;
            Activity = AircraftActivity.Returning;
        }

        // ── 실행 ────────────────────────────────────────────────────
        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost) return;

            // 강풍은 이륙을 막는 것이지 지상 정비를 멈추는 게 아니다.
            // 여기서 통째로 return하면 재적재 상태가 지워져, 바람이 잦아들 때
            // 탱크가 빈 채로 대기 상태가 된다. 그래서 Outbound에서만 붙잡는다.
            WindGrounded = grid.EffectiveWindSpeed > config.AircraftMaxWindSpeed;

            switch (Activity)
            {
                case AircraftActivity.Outbound: TickOutbound(dt, grid, config); break;
                case AircraftActivity.Dropping: TickDrop(dt, grid, config); break;
                case AircraftActivity.Scooping: TickScoop(dt, grid, config); break;
                case AircraftActivity.Returning: TickReturn(dt, grid, config); break;
                case AircraftActivity.Loading: TickLoad(dt, config); break;
                default:
                    Activity = AircraftActivity.Idle;
                    IdleReason = WindGrounded ? $"강풍 {grid.EffectiveWindSpeed:F0}"
                                              : hasTarget ? "" : "명령 없음";
                    break;
            }
        }

        /// <summary>기종별 속도. 기종 값이 없으면 공통 기본값 — <c>SimConfig.AircraftSpeedFor</c> 하나가 규칙의 주인이다.</summary>
        private float SpeedOf(SimConfig config) => config.AircraftSpeedFor(kind);

        private void TickOutbound(float dt, FireGrid grid, SimConfig config)
        {
            if (!hasTarget) { Activity = AircraftActivity.Idle; return; }

            // 적재가 없으면 가 봐야 소용이 없다. 채우고 다시 나간다.
            if (Load <= 0f) { BeginRefill(grid, config); return; }

            // 아직 안 떴는데 강풍이면 못 뜬다. 이미 떠 있으면 임무를 마치고 온다 —
            // 공중에서 멈춰 세우면 그림도 이상하고 판단할 것도 없다.
            if (WindGrounded && Vector2.Distance(Position, basePosition) < 1f)
            {
                IdleReason = $"강풍 {grid.EffectiveWindSpeed:F0}";
                return;
            }

            Vector2 target = CellCenter(OrderTarget);
            if (MoveToward(target, SpeedOf(config), dt, grid, config, false))
                Activity = AircraftActivity.Dropping;
        }

        private void TickDrop(float dt, FireGrid grid, SimConfig config)
        {
            if (UsesLine) { TickLineSpray(dt, grid, config); return; }

            // 도착했는데 불이 옮겨갔으면 근처를 다시 겨눈다. 예전에는 그대로 부어
            // 탱크만 비우고 돌아왔다 — 나갔다가 그냥 오는 것처럼 보인 원인이다.
            int wetted = grid.DropWater(Position, config.AerialDropRadiusCells, Load);

            if (wetted == 0)
            {
                if (grid.TryFindBurningNear(Position, config.AircraftRetargetRadiusCells,
                                            out Vector2Int again))
                {
                    dropTarget = again;
                    Activity = AircraftActivity.Outbound;
                    return;
                }

                // 이 일대에 불이 없다. 물을 안 버리고 대기한다.
                hasTarget = false;
                standingOrder = false;
                Activity = AircraftActivity.Idle;
                IdleReason = "목표 일대에 불이 없다";
                return;
            }

            Load = 0f;
            Sorties++;                     // 한 번 붓는 것이 출격 한 번이다

            // 지속 명령이면 물을 채워 같은 자리로 돌아간다. 소방차와 같은 방식이다.
            if (standingOrder) BeginRefill(grid, config);
            else { hasTarget = false; Activity = AircraftActivity.Returning; }
        }

        /// <summary>
        /// 선을 따라가며 폭만큼 뿌린다. 한 칸당 정해진 양을 쓰므로 적재량이 곧 그을 수 있는 선의 길이다.
        ///
        /// <b>시간 예산으로 한 틱에 여러 칸을 잇는다(2026-09-21).</b> 전에는 틱마다 한 칸 — 칸에 닿으면 뿌리고
        /// 반환해 남은 걸음을 버렸다. 계획 셀은 인접(1셀)이라 실효 살포 속도가 틱당 한 칸 = 10셀/초로
        /// 비행 속도(22 · 실제값이면 100~200)보다 느렸고, 속도를 올려도 선은 안 빨라졌다 — 옛
        /// <c>FireTruck.FollowRoute</c>(틱당 웨이포인트 하나)와 같은 모양. 지금은 <see cref="Unit.AdvanceToward"/>가
        /// 칸에 닿으면 쓴 시간만 빼고 남은 예산으로 다음 칸을 잇는다. 「실제」 속도 LAT(200셀/초)은 한 틱에
        /// 20칸을 긋는다. 실측은 <c>Probe Unit Speeds (measured)</c>의 「선 살포」 행.
        /// </summary>
        private void TickLineSpray(float dt, FireGrid grid, SimConfig config)
        {
            float budget = dt;
            while (budget > 0f)
            {
                if (planIndex >= plannedLine.Count || Load <= 0f)
                {
                    hasTarget = false;
                    Activity = AircraftActivity.Returning;
                    return;
                }

                Vector2Int cell = plannedLine[planIndex];
                if (!AdvanceToward(CellCenter(cell), SpeedOf(config), 1f, ref budget, config)) return;

                SprayLineCell(cell, grid, config);
                planIndex++;
            }
        }

        /// <summary>선의 한 칸에 뿌린다 — 지연제는 폭만큼 <c>ApplyRetardant</c>, LAT는 <c>DropWaterLine</c>.</summary>
        private void SprayLineCell(Vector2Int cell, FireGrid grid, SimConfig config)
        {
            if (CarriesRetardant)
            {
                Vector2 along = PlanDirection();
                var across = new Vector2(-along.y, along.x);
                int half = config.RetardantLineWidth / 2;

                for (int w = -half; w <= half; w++)
                {
                    int nx = cell.x + Mathf.RoundToInt(across.x * w);
                    int ny = cell.y + Mathf.RoundToInt(across.y * w);
                    grid.ApplyRetardant(nx, ny);
                }

                Load = Mathf.Max(0f, Load - config.RetardantLitresPerCell);
            }
            else
            {
                // LAT는 물이다. 지금 타는 셀에는 진화 진행도를, 안 탄 셀에는 수분을 준다.
                oneCell[0] = cell;
                grid.DropWaterLine(oneCell, config.LatLineWidth,
                                   config.LatLitresPerCell, config.LatMoistureGain,
                                   config.LatWetBlockSeconds);
                Load = Mathf.Max(0f, Load - config.LatLitresPerCell);
            }
        }

        // 한 칸씩 뿌리므로 매 틱 리스트를 새로 만들지 않는다.
        private readonly Vector2Int[] oneCell = new Vector2Int[1];

        /// <summary>계획 목록에서 지금 셀이 뻗어 가는 방향. 폭을 직각으로 주기 위함이다.</summary>
        private Vector2 PlanDirection()
        {
            if (plannedLine.Count < 2) return Vector2.right;

            int a = Mathf.Clamp(planIndex, 0, plannedLine.Count - 2);
            Vector2 d = plannedLine[a + 1] - plannedLine[a];
            return d.sqrMagnitude < 0.01f ? Vector2.right : d.normalized;
        }

        /// <summary>물을 채우러 간다. 헬기는 가까운 수면, 고정익은 기지다.</summary>
        private void BeginRefill(FireGrid grid, SimConfig config)
        {
            if (ScoopsWater && grid.TryFindNearestWater(Position, out Vector2Int water))
            {
                waterTarget = water;
                Activity = AircraftActivity.Scooping;
                return;
            }

            Activity = AircraftActivity.Returning;
        }

        private void TickScoop(float dt, FireGrid grid, SimConfig config)
        {
            // 수면까지 날아가서 퍼 올린다. 이 왕복이 헬기의 유일한 제약이다.
            if (!MoveToward(CellCenter(waterTarget), SpeedOf(config), dt, grid, config, false))
                return;

            // 소방차 급수와 같은 방식으로 초당 일정량씩 차오르고, 다 채우는 동안
            // 수면 위에 머문다. 도착 즉시 만재로 채우던 예전 방식은 탱크 크기가
            // 왕복 시간에 실리지 않았고, 화면에서도 급수가 일어난 것처럼 안 보였다.
            float rate = config.ScoopLitresPerSecondFor(kind);
            Load = Mathf.Min(Capacity, Load + rate * dt);

            // 남은 물량을 시간으로 환산해 둔다. HUD가 "언제 다시 뜨나"로 읽는다.
            ReadyInGameMinutes = (Capacity - Load) / rate * config.FireTimeScale / 60f;

            if (Load < Capacity) return;

            ReadyInGameMinutes = 0f;
            Activity = hasTarget ? AircraftActivity.Outbound : AircraftActivity.Idle;
            IdleReason = hasTarget ? "" : "명령 없음";
        }

        private void TickReturn(float dt, FireGrid grid, SimConfig config)
        {
            if (MoveToward(basePosition, SpeedOf(config), dt, grid, config, false))
            {
                Activity = AircraftActivity.Loading;
                reloadTimer = config.TurnaroundSecondsFor(kind);
            }
        }

        private void TickLoad(float dt, SimConfig config)
        {
            reloadTimer -= dt;

            // 남은 시간을 게임 분으로 환산해 둔다. HUD가 그대로 읽는다.
            ReadyInGameMinutes = Mathf.Max(0f, reloadTimer) * config.FireTimeScale / 60f;
            if (reloadTimer > 0f) return;

            Load = Capacity;
            if (UsesLine) Sorties++;       // 고정익은 한 번 나갔다 오는 것이 출격이다

            // 정비 중에 받아 둔 목표가 있으면 바로 나간다.
            Activity = hasTarget ? AircraftActivity.Outbound : AircraftActivity.Idle;
            IdleReason = hasTarget ? "" : "명령 없음";
        }
    }
}
