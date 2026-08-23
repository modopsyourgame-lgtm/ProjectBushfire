using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>기체가 곧 전술이다. 헬기는 물만, 고정익 SEAT는 지연제만 싣는다.</summary>
    public enum AircraftKind { LightHeli, MediumHeli, Seat }

    /// <summary>HUD에 그대로 찍히는 항공기 상태.</summary>
    public enum AircraftActivity { Idle, Outbound, Dropping, Returning, Loading }

    /// <summary>
    /// 항공 유닛 1기.
    ///
    /// 지상 유닛과 결정적으로 다른 점은 <b>왕복</b>이다. 탱크를 한 번에 비우고 돌아가
    /// 다시 채운다. 화력이 아니라 재적재 시간이 실제 제약이고, 출격 1회당 비용이 붙으므로
    /// "언제 부를까"가 판단이 된다.
    ///
    /// 물과 지연제는 다른 것이다(기획서 4장).
    ///   헬기  — 지금 타는 불에 붓는다. 즉시 효과, 지속 없음.
    ///   SEAT  — 아직 안 탄 곳에 뿌린다. 착화 임계를 올리고 몇 시간 지속.
    /// 그래서 헬기는 점 목표, SEAT는 선 목표를 받는다.
    /// </summary>
    public class Aircraft : Unit
    {
        private readonly AircraftKind kind;
        private readonly Vector2 basePosition;   // 헬리패드·격납고. 여기서 채운다.

        private readonly List<Vector2Int> plannedLine = new();
        private int planIndex;

        private Vector2Int dropTarget;
        private bool hasTarget;
        private float reloadTimer;

        /// <summary>남은 적재량(L). 물이거나 지연제다.</summary>
        public float Load { get; private set; }

        public float Capacity { get; }

        /// <summary>이번 판의 출격 횟수. 왕복마다 는다 — 정산에서 비용이 된다.</summary>
        public int Sorties { get; private set; }

        public AircraftActivity Activity { get; private set; } = AircraftActivity.Idle;

        /// <summary>지금 강풍으로 이륙이 막혀 있는지. 정비는 그대로 진행된다.</summary>
        public bool WindGrounded { get; private set; }

        /// <summary>대기 중이라면 그 이유.</summary>
        public string IdleReason { get; private set; } = "명령 없음";

        public AircraftKind Kind => kind;

        /// <summary>
        /// 다음 출격까지 남은 게임 분. 0이면 지금 부를 수 있다.
        /// "지금 쓸까 아껴둘까"를 고르려면 이 숫자가 보여야 한다.
        /// </summary>
        public float ReadyInGameMinutes { get; private set; }

        /// <summary>지연제를 싣는 기체인지. 물 투하와 살포는 목표 형태부터 다르다.</summary>
        public bool CarriesRetardant => kind == AircraftKind.Seat;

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
                _ => config.SeatRetardant,
            };
            Load = Capacity;

            Name = label ?? kind switch
            {
                AircraftKind.LightHeli => "경헬기",
                AircraftKind.MediumHeli => "중형 헬기",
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
                        : $"물 투하 ({OrderTarget.x},{OrderTarget.y})",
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
        /// 헬기 물 투하 목표. 한 지점에 붓고 돌아간다.
        ///
        /// 재정비 중이면 목표만 받아 두고 끝나는 대로 뜬다. 바로 Outbound로 바꾸면
        /// 빈 탱크로 나갔다가 즉시 돌아와 재정비가 처음부터 다시 돌아, 정비 중인
        /// 기체를 클릭한 것만으로 대기 시간이 초기화된다.
        /// </summary>
        public void OrderDrop(Vector2Int cell)
        {
            if (Lost || CarriesRetardant) return;

            plannedLine.Clear();
            planIndex = 0;
            dropTarget = cell;
            hasTarget = true;
            if (Activity != AircraftActivity.Loading) Activity = AircraftActivity.Outbound;
        }

        /// <summary>
        /// SEAT 살포 선. 하늘에서 방화선을 긋는 것이므로 점이 아니라 경로를 받는다.
        /// 적재량이 모자라면 앞쪽부터 뿌리다 떨어진다 — 어디까지 그을지가 판단이다.
        /// </summary>
        public void OrderRetardantLine(IReadOnlyList<Vector2Int> cells)
        {
            if (Lost || !CarriesRetardant) return;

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
            Activity = AircraftActivity.Returning;
        }

        // ── 실행 ────────────────────────────────────────────────────
        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost) return;

            // 강풍은 이륙을 막는 것이지 지상 정비를 멈추는 게 아니다.
            // 예전에는 여기서 통째로 return해 재적재 상태가 지워졌고, 바람이 잦아들면
            // 탱크가 빈 채로 대기 상태가 돼 그 판 내내 못 쓰는 기체가 됐다.
            // 그래서 아래 Outbound 분기에서 "아직 기지에 있을 때"만 붙잡는다.
            WindGrounded = grid.EffectiveWindSpeed > config.AircraftMaxWindSpeed;

            switch (Activity)
            {
                case AircraftActivity.Outbound: TickOutbound(dt, grid, config); break;
                case AircraftActivity.Dropping: TickDrop(dt, grid, config); break;
                case AircraftActivity.Returning: TickReturn(dt, grid, config); break;
                case AircraftActivity.Loading: TickLoad(dt, config); break;
                default:
                    Activity = AircraftActivity.Idle;
                    IdleReason = WindGrounded ? $"강풍 {grid.EffectiveWindSpeed:F0}"
                                              : hasTarget ? "" : "명령 없음";
                    break;
            }
        }

        private float SpeedOf(SimConfig config) => config.AircraftSpeedCellsPerSecond;

        private void TickOutbound(float dt, FireGrid grid, SimConfig config)
        {
            if (!hasTarget) { Activity = AircraftActivity.Idle; return; }

            // 적재가 없으면 가 봐야 소용이 없다. 채우고 다시 나간다.
            if (Load <= 0f) { Activity = AircraftActivity.Returning; return; }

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
            if (CarriesRetardant) { TickSpray(dt, grid, config); return; }

            // 헬기는 탱크를 한 번에 비운다. 나눠 뿌리면 어느 셀도 못 끈다.
            grid.DropWater(Position, config.AerialDropRadiusCells, Load);
            Load = 0f;
            hasTarget = false;
            Activity = AircraftActivity.Returning;
        }

        private void TickSpray(float dt, FireGrid grid, SimConfig config)
        {
            if (planIndex >= plannedLine.Count || Load <= 0f)
            {
                hasTarget = false;
                Activity = AircraftActivity.Returning;
                return;
            }

            // 선을 따라가며 폭만큼 뿌린다. 한 셀당 정해진 양을 쓰므로 적재량이
            // 곧 그을 수 있는 선의 길이다.
            Vector2Int cell = plannedLine[planIndex];
            if (!MoveToward(CellCenter(cell), SpeedOf(config), dt, grid, config, false)) return;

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
            planIndex++;
        }

        /// <summary>계획 목록에서 지금 셀이 뻗어 가는 방향. 폭을 직각으로 주기 위함이다.</summary>
        private Vector2 PlanDirection()
        {
            if (plannedLine.Count < 2) return Vector2.right;

            int a = Mathf.Clamp(planIndex, 0, plannedLine.Count - 2);
            Vector2 d = plannedLine[a + 1] - plannedLine[a];
            return d.sqrMagnitude < 0.01f ? Vector2.right : d.normalized;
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
            Sorties++;                     // 왕복 한 번이 출격 한 번이다

            // 정비 중에 받아 둔 목표가 있으면 바로 나간다.
            Activity = hasTarget ? AircraftActivity.Outbound : AircraftActivity.Idle;
            IdleReason = hasTarget ? "" : "명령 없음";
        }
    }
}
