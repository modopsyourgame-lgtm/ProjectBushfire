using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>유닛 경고 단계.</summary>
    public enum DangerLevel
    {
        Safe = 0,
        /// <summary>위험 구역에 들어섰다. 아직 위험도는 낮다.</summary>
        Caution = 1,
        Warning = 2,
        Emergency = 3,
    }

    public static class DangerLevelNames
    {
        public static string Of(DangerLevel level) => level switch
        {
            DangerLevel.Caution => "주의",
            DangerLevel.Warning => "위험",
            DangerLevel.Emergency => "긴급",
            _ => "안전",
        };
    }

    /// <summary>
    /// 유닛 공통. 위치는 격자 좌표(셀 단위, 소수 허용)로 들고 있고 월드 좌표를 모른다.
    /// 렌더 레이어가 격자 좌표를 화면으로 옮긴다.
    /// </summary>
    public abstract class Unit
    {
        /// <summary>격자 좌표. (0,0)이 왼쪽 아래 셀의 중심.</summary>
        public Vector2 Position;

        /// <summary>직전 틱이 시작할 때의 자리(2026-12-14) — 그리기가 틱 사이를 메운다(시뮬은 안 읽는다).</summary>
        public Vector2 PreviousPosition;

        public string Name { get; protected set; }

        /// <summary>HUD에 그대로 찍히는 현재 작업 설명.</summary>
        public abstract string StatusText { get; }

        /// <summary>명령 목표 표식을 그릴지. 없으면 렌더러가 생략한다.</summary>
        public virtual bool HasOrderTarget => false;
        public virtual Vector2Int OrderTarget => CurrentCell;

        public Vector2Int CurrentCell =>
            new Vector2Int(Mathf.FloorToInt(Position.x), Mathf.FloorToInt(Position.y));

        /// <summary>0~100. 주변 화재 강도에 따라 오르고, 안전해지면 내려간다.</summary>
        public float Danger { get; private set; }

        /// <summary>지금 위험 구역 안에 서 있는지. 위험도가 아직 낮아도 참일 수 있다.</summary>
        public bool InDangerZone { get; private set; }

        /// <summary>가장 가까운 위협의 강도(kW/m). HUD 표시용.</summary>
        public float ThreatIntensity { get; private set; }

        /// <summary>위협을 내는 셀의 중심(격자 좌표). 후퇴 방향의 기준.</summary>
        public Vector2 ThreatSource { get; private set; }

        /// <summary>그 위협의 위험 반경(셀). 이만큼만 벗어나면 안전하다.</summary>
        public float ThreatRadius { get; private set; }

        /// <summary>전멸·파괴된 유닛. 더 이상 명령을 받지 않는다.</summary>
        public bool Lost { get; protected set; }
        public bool IsTraining { get; internal set; }
        public float TrainingWorkMultiplier { get; internal set; } = 1f;

        public abstract void Tick(float dt, FireGrid grid, SimConfig config);

        /// <summary>
        /// 위험도 갱신. 버튼을 잠그는 대신 여기서 결과로 가르친다 —
        /// 강한 불 옆에 머무르면 위험도가 차오르고, 임계를 넘으면 사상자가 난다.
        /// </summary>
        /// <summary>현재 초당 위험도 상승치. 0이면 안전해지는 중이다.</summary>
        public float DangerRisePerSecond { get; private set; }

        /// <summary>이 속도라면 사상까지 남은 시뮬 시간(초). 안전하면 무한대.</summary>
        public float SecondsToCasualty =>
            DangerRisePerSecond > 0.01f ? (100f - Danger) / DangerRisePerSecond : float.PositiveInfinity;

        /// <summary>복귀 직후 예측 트리거를 쉬는 남은 시간(시뮬 초).</summary>
        private float retreatCooldown;

        /// <summary>후퇴에서 복귀할 때 부른다. 곧바로 또 물러나는 진동을 막는다.</summary>
        protected void BeginRetreatCooldown(SimConfig config) =>
            retreatCooldown = config.RetreatCooldownSeconds;

        protected void UpdateDanger(float dt, FireGrid grid, SimConfig config, float shelter = 1f)
        {
            if (retreatCooldown > 0f) retreatCooldown -= dt;

            grid.SampleThreat(Position, out float intensity, out float exposure,
                              out Vector2 source, out float radius);

            InDangerZone = exposure > 0f;
            ThreatIntensity = intensity;
            ThreatSource = source;
            ThreatRadius = radius;

            if (exposure > 0f)
            {
                // 강도가 셀수록, 그리고 가까울수록(exposure가 1에 가까울수록) 빨리 찬다.
                float severity = intensity / config.UnitDangerIntensityThreshold;
                float raw = config.UnitDangerRisePerSecond * severity * exposure;

                // 상한을 먼저 걸고 그다음 보호 계수를 곱한다. 순서를 바꾸면 보호가
                // 상한에 먹혀 방어 살수가 극한에서 아무 효과가 없어진다.
                DangerRisePerSecond = Mathf.Min(raw, config.MaxDangerRisePerSecond) * shelter;
                Danger = Mathf.Min(100f, Danger + DangerRisePerSecond * dt);
            }
            else
            {
                DangerRisePerSecond = 0f;
                Danger = Mathf.Max(0f, Danger - config.UnitDangerFallPerSecond * dt);
            }

            LogLevelChange(config);
            if (Danger >= 100f) OnCasualty(config);
        }

        // 자동 후퇴 판정(NeedsRetreat / EscapeSeconds)은 제거했다. 유닛은 스스로
        // 물러나지 않는다. 아래 ChooseEscapeTarget은 플레이어가 긴급 이탈을 명령했을 때
        // 어디로 뺄지 고르는 용도로만 남는다 — 판단은 사람이 하고 경로만 자동이다.

        /// <summary>
        /// 이탈 지점을 고른다. 목표가 안전해도 가는 길이 불을 관통하면 소용이 없으므로
        /// 도착점의 안전과 경로의 안전을 함께 본다.
        ///
        /// 위협 반대 방향부터 좌우로 벌려 가며 훑는다. 정면이 막혀 있어도
        /// 옆으로 빠지는 길이 있으면 그쪽을 쓴다.
        /// </summary>
        protected Vector2 ChooseEscapeTarget(FireGrid grid, SimConfig config)
        {
            Vector2 away = Position - ThreatSource;
            if (away.sqrMagnitude < 0.01f) away = Vector2.up;
            away.Normalize();

            float needed = Mathf.Max(ThreatRadius, config.DangerRadiusFor(FireIntensityGrade.Extreme))
                           + config.RetreatMarginCells;

            int samples = config.RetreatDirectionSamples;

            for (float distance = needed; distance <= needed * 2f; distance += needed * 0.5f)
            {
                for (int i = 0; i < samples; i++)
                {
                    // 0, +1, -1, +2, -2 … 순으로 정면에서 좌우로 벌린다.
                    int step = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1);
                    float angle = step * (360f / samples) * Mathf.Deg2Rad;

                    var direction = new Vector2(
                        away.x * Mathf.Cos(angle) - away.y * Mathf.Sin(angle),
                        away.x * Mathf.Sin(angle) + away.y * Mathf.Cos(angle));

                    Vector2 candidate = Position + direction * distance;
                    if (!grid.InBounds((int)candidate.x, (int)candidate.y)) continue;

                    grid.SampleThreat(candidate, out _, out float exposure);
                    if (exposure > 0f) continue;                       // 아직 위험 구역 안
                    if (!grid.IsPathClearOfFire(Position, candidate)) continue;

                    return candidate;
                }
            }

            return Position + away * needed;   // 사방이 막혔다. 그래도 최대한 뺀다.
        }

        /// <summary>
        /// 플레이어의 긴급 이탈 명령. 하던 일을 중단하고 안전 지점으로 뺀다.
        /// 도착하면 그 자리에서 대기한다 — 자동 복귀는 없다.
        /// </summary>
        public abstract void OrderEmergencyRetreat(FireGrid grid, SimConfig config);

        private DangerLevel loggedLevel = DangerLevel.Safe;

        /// <summary>단계가 바뀔 때만 찍는다. 매 틱 찍으면 로그가 도배된다.</summary>
        private void LogLevelChange(SimConfig config)
        {
            DangerLevel level = LevelOf(config);
            if (level == loggedLevel) return;

            // 위험도가 0인데 단계만 바뀐 경우는 찍지 않는다. 실제로 차오르는 중일 때만
            // 경고할 값어치가 있고, 안 그러면 진동할 때마다 로그가 폭주한다.
            if (level > loggedLevel && Danger > 0.5f)
                Debug.LogWarning($"[위험] {Name} → {DangerLevelNames.Of(level)} " +
                                 $"(위험도 {Danger:F0}, 주변 {ThreatIntensity:F0} kW/m, " +
                                 $"초당 +{DangerRisePerSecond:F1})");
            loggedLevel = level;
        }

        /// <summary>경고 단계. 부상 직전에야 알게 되면 늦으므로 구역 진입부터 알린다.</summary>
        public DangerLevel LevelOf(SimConfig config)
        {
            if (Lost) return DangerLevel.Safe;
            if (Danger >= config.UnitDangerCriticalLevel) return DangerLevel.Emergency;
            if (Danger >= config.UnitDangerWarnLevel) return DangerLevel.Warning;
            return InDangerZone ? DangerLevel.Caution : DangerLevel.Safe;
        }

        /// <summary>위험도가 한계에 닿았을 때. 유닛 종류마다 다르게 처리한다.</summary>
        protected virtual void OnCasualty(SimConfig config) { }

        /// <summary>사상자 처리 후 위험도를 되돌린다. 한 번에 연속으로 죽지 않게.</summary>
        protected void ResetDangerAfterCasualty() => Danger = 55f;

        /// <summary>목표로 한 걸음 이동한다. 도착했으면 true.</summary>
        /// <param name="roadMultiplier">
        /// 도로 위 배율을 유닛마다 다르게 줄 때 쓴다. 0 이하면 격자 기본값(소방차 기준).
        /// 불도저는 트레일러로 운반하는 개념이라 소방차보다 낮은 값을 넘긴다.
        /// </param>
        protected bool MoveToward(Vector2 target, float speedCellsPerSecond, float dt,
                                  FireGrid grid, SimConfig config, bool useRoads,
                                  float roadMultiplier = 0f)
        {
            Vector2 delta = target - Position;
            float distance = delta.magnitude;
            if (distance < 0.01f) return true;

            Vector2Int cell = CurrentCell;

            float terrain = 1f;
            if (useRoads)
            {
                float onRoad = grid.VehicleSpeedMultiplierAt(cell.x, cell.y);
                // 도로가 아니면 보너스가 없다. 도로면 유닛별 배율을 우선한다.
                if (onRoad > 1f) terrain = roadMultiplier > 0f ? roadMultiplier : onRoad;
            }
            // 속도 배율은 이 함수와 AdvanceToward 두 곳에만 건다. 소방차·불도저·대원·항공기·스쿠퍼가
            // 전부 둘 중 하나를 지나므로 여기서 곱하면 전부에 정확히 한 번 걸린다.
            // 곱하는 값은 전역 배율 × 개발 키 배율(SimConfig.EffectiveUnitSpeedScale)이다. 유닛별 SpeedOf나
            // 접근자에 또 곱하면 이중 적용이다.
            float step = speedCellsPerSecond * terrain * config.EffectiveUnitSpeedScale * dt;

            if (step >= distance) { Position = target; return true; }

            Position += delta / distance * step;
            return false;
        }

        /// <summary>
        /// 시간 예산으로 한 걸음. <see cref="MoveToward"/>와 두 가지가 다르다 — 배율을 밖에서
        /// 받고, 닿으면 <b>실제로 쓴 시간만</b> 예산에서 빼서 남은 예산을 다음 구간에 이어 쓴다.
        ///
        /// 경로 추종(FireTruck.FollowRoute)이 쓴다. 웨이포인트에 닿을 때마다 남은 걸음을
        /// 버리면 도로 위에서도 틱당 최대 1.414셀(경로 셀은 인접)이라 도로 배율 2.5가 한 번도
        /// 실현되지 않았다 — 실측 소방서→발화 후보 직행 중앙 4.56게임분이 이어쓰기로 2.36이다.
        /// 예산이 거리가 아니라 시간인 이유: 한 틱에 여러 셀을 지나면 셀마다 배율이 다른데,
        /// 거리로 넘기면 배율이 바뀔 때마다 환산해야 하고 그 자리가 곧 버그 자리다.
        /// </summary>
        protected bool AdvanceToward(Vector2 target, float speedCellsPerSecond, float terrain,
                                     ref float budgetSeconds, SimConfig config)
        {
            Vector2 delta = target - Position;
            float distance = delta.magnitude;
            if (distance < 0.01f) return true;

            float rate = speedCellsPerSecond * terrain * config.EffectiveUnitSpeedScale;
            float step = rate * budgetSeconds;

            if (step >= distance)
            {
                Position = target;
                budgetSeconds -= distance / rate;
                return true;
            }

            Position += delta / distance * step;
            budgetSeconds = 0f;
            return false;
        }

        /// <summary>셀 중심의 격자 좌표. 정수 셀에 0.5를 더한 값.</summary>
        protected static Vector2 CellCenter(Vector2Int cell) =>
            new Vector2(cell.x + 0.5f, cell.y + 0.5f);
    }
}
