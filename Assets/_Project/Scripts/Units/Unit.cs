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
                DangerRisePerSecond = config.UnitDangerRisePerSecond * severity * exposure * shelter;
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

        /// <summary>
        /// 지금 자리에서 위험 구역을 벗어나는 데 걸리는 시간(초).
        ///
        /// 고정 리드 타임은 유닛마다 결과가 달라진다 — 같은 5초에 소방차는 빠져나오지만
        /// 불도저(0.9셀/s)는 1/3도 못 간다. 실측에서 대형 화재 12판 중 5판이 유닛을
        /// 잃었는데, 위험을 감지 못 한 게 아니라 감지하고도 물리적으로 못 빠져나온 것이었다.
        /// </summary>
        protected float EscapeSeconds(SimConfig config, float retreatSpeed)
        {
            if (!InDangerZone || retreatSpeed <= 0.01f) return 0f;

            // 실제 위협의 반경만 본다. 여기에 극한 반경을 하한으로 깔면 관목 화재에서도
            // 이탈 거리가 부풀어 접근 자체가 막힌다 — 예전에 고쳤던 문제로 되돌아간다.
            float needed = ThreatRadius + config.RetreatMarginCells;
            float distanceOut = needed - Vector2.Distance(Position, ThreatSource);
            return Mathf.Max(0f, distanceOut) / retreatSpeed;
        }

        /// <summary>
        /// 지금 물러나야 하는가. 사상까지 남은 시간이 이탈에 드는 시간보다 짧아지면 늦은 것이다.
        /// 안전한 자리에서는 상승률이 0이라 걸리지 않는다.
        /// </summary>
        protected bool NeedsRetreat(SimConfig config, float retreatSpeed, out string reason)
        {
            // 복귀 직후에는 예측 트리거를 쉬어 다가갔다 물러나기의 진동을 막는다.
            //
            // 다만 쿨다운이 안전망까지 가리면 안 된다. 위험도 임계(50) 후퇴만 남기면
            // 늦는다 — 실제 상승률은 기본값 × 강도계수 × 노출이라 극한 화선에서는
            // 초당 수십까지 오르고, 임계에서 사상까지 2초도 안 걸린다.
            // 실측에서 쿨다운만 넣었을 때 순직 시드가 0/12 → 5/12로 늘었다.
            // 그래서 사상이 코앞이면 쿨다운을 무시하고 즉시 뺀다.
            bool imminent = SecondsToCasualty <= config.RetreatHardFloorSeconds;

            if ((retreatCooldown <= 0f || imminent) && DangerRisePerSecond > 0.01f)
            {
                float escape = EscapeSeconds(config, retreatSpeed);
                float lead = Mathf.Max(config.RetreatLeadSeconds,
                                       escape + config.RetreatMarginSeconds);

                if (SecondsToCasualty <= lead)
                {
                    reason = $"사상까지 {SecondsToCasualty:F1}초 · 이탈에 {escape:F1}초 필요";
                    return true;
                }
            }

            reason = null;
            return false;
        }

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

            // 거리를 늘려 가며, 각 거리에서 방향을 벌려 가며 찾는다.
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
        protected bool MoveToward(Vector2 target, float speedCellsPerSecond, float dt,
                                  FireGrid grid, SimConfig config, bool useRoads)
        {
            Vector2 delta = target - Position;
            float distance = delta.magnitude;
            if (distance < 0.01f) return true;

            Vector2Int cell = CurrentCell;
            float terrain = useRoads ? grid.VehicleSpeedMultiplierAt(cell.x, cell.y) : 1f;
            float step = speedCellsPerSecond * terrain * dt;

            if (step >= distance) { Position = target; return true; }

            Position += delta / distance * step;
            return false;
        }

        /// <summary>셀 중심의 격자 좌표. 정수 셀에 0.5를 더한 값.</summary>
        protected static Vector2 CellCenter(Vector2Int cell) =>
            new Vector2(cell.x + 0.5f, cell.y + 0.5f);
    }
}
