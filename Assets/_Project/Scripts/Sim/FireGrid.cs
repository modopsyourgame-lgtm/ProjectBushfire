using Bushfire.Diagnostics;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 확산 시뮬레이션 본체. 렌더링·3D·GameObject를 전혀 모른다.
    /// 1단계: 바람·경사 없이 기본 열전달만.
    /// </summary>
    public partial class FireGrid
    {
        private readonly SimConfig config;
        private readonly Cell[] cells;

        /// <summary>지킨 면적 BFS의 작업 버퍼. 정산 때만 쓰므로 재사용한다.</summary>
        private int[] bandDistance;

        /// <summary>예방 살수를 한 번이라도 받은 셀. 수분은 시간이 지나면 빠지므로
        /// 현재 수분으로 세면 뒤늦게 정산할 때 작업 이력이 사라진다.</summary>
        private bool[] wettedOnce;
        private bool dirty;

        private int originX, originY;

        // 이웃 8방향의 바람 배율. 셀마다 다시 계산할 필요가 없으므로 틱당 한 번만 채운다.
        // 인덱스 = (oy + 1) * 3 + (ox + 1)
        private readonly float[] windFactors = new float[9];
        private Vector2 windDirection = Vector2.up;

        // 셀×방향별 경사 배율. 고도는 지형 생성 때만 바뀌므로 미리 구워 둔다.
        // 매 틱 exp()를 32만 번 부르는 것보다 1.4MB를 쓰는 편이 훨씬 싸다.
        private float[] slopeFactors;
        private float cachedSlopeCoefficient = float.NaN;
        private float cachedSlopeMin, cachedSlopeMax;

        // 착화점의 오르막 방향. 경사 확산 측정의 기준축이다.
        private Vector2 uphillDirection = Vector2.up;

        // 최고 고도 셀이 착화점에서 얼마나 떨어져 있는지(제곱). 능선 넘음 판정에 쓴다.
        private float peakDistanceSqr;

        // 비화 판정용 난수. 지형 생성용과 분리해야 리셋해도 지형이 같게 나온다.
        private readonly CheckpointRandom spotRng = new(9137);

        public RandomState ExportSpotRandomState() => spotRng.ExportState();

        /// <summary>판 사이 저장의 시각·규모·비화 수열. 연료를 다시 곱하는 SetFireScale을 지나지 않는다.</summary>
        public void RestoreCheckpoint(float simulationSeconds, float fireScale, RandomState random)
        {
            SimClock = simulationSeconds;
            FireScale = fireScale;
            spotRng.ImportState(random);
        }

        public void ResetForNewGame()
        {
            Reset();
            FireScale = 1f;
            spotRng.Reset(9137);
            // 새 지형의 경사 배율을 지금(새 게임을 불러오는 순간) 굽는다 — 안 그러면 첫 틱이 40,000셀 × 9방향을 굽느라 30ms쯤 걸린다.
            // 값은 첫 틱에 굽는 것과 같다(같은 고도 · 같은 계수). 계수가 그 사이 바뀌면 EnsureSlopeFactors가 매 틱 비교해 다시 굽는다.
            EnsureSlopeFactors();
        }
        private readonly List<SpotFireEvent> pendingSpotFires = new();

        /// <summary>시뮬 경과 시간(초). 확산 속도 계산의 기준 시계.</summary>
        public float SimClock { get; private set; }

        private int intensitySamplesLogged;

        // 셀 단위 확산 추정은 이웃 열원이 1개냐 4개냐에 따라 4배씩 튄다.
        // 강도에는 지수이동평균을 쓴다 — 같은 화재 안에서 강도가 8배씩 요동치면 못 쓴다.
        private float smoothedSimSpreadRate;
        private float lastMacroLogTime;
        private float windowStartTime, windowStartRadius;
        private const float spreadRateSmoothing = 0.05f;

        /// <summary>
        /// 누적 평균 확산 속도(m/시뮬초). 초기값이 계속 끌고 다니므로 참고용이다.
        /// 튜닝 기준으로는 InstantSpreadSimPerSecond를 쓸 것.
        /// </summary>
        public float MacroSpreadSimPerSecond =>
            HasOrigin && SimClock > 0.5f
                ? MaxRadiusCells * config.CellSizeMeters / SimClock
                : 0f;

        /// <summary>
        /// 최근 구간의 순간 확산 속도(m/시뮬초). 반경 변화 ÷ 시간 변화라
        /// 과거값에 묶이지 않는다. 이게 튜닝 기준이다.
        /// </summary>
        public float InstantSpreadSimPerSecond { get; private set; }

        /// <summary>
        /// 측정 모드. 바람·경사·비화를 끄고 단일 연료 평지에서 확산만 잰다.
        /// 조건이 매번 달라지면 값을 비교할 수 없다.
        /// </summary>
        public bool MeasurementMode { get; private set; }

        /// <summary>
        /// 이번 화재의 규모 계수(1.0 = 첫 화재). 미션이 진행될수록 오른다.
        /// 연료량과 바람에 곱해져 같은 지형에서도 화재가 커진다 —
        /// 기획서의 시즌 진행(1시즌 소형 → 3시즌+ 대형)을 옮긴 것이다.
        /// </summary>
        public float FireScale { get; private set; } = 1f;

        /// <summary>
        /// 지금 하루 중 몇 시인지(0~24). 화재 발생 시각에서 시뮬 시계를 더한 값이다.
        /// 시뮬 레이어가 자기 시계로 계산하므로 Mission을 알 필요가 없다.
        /// </summary>
        public float HourOfDay
        {
            get
            {
                float hours = config.MissionStartHour + SimClock * config.FireTimeScale / 3600f;
                return Mathf.Repeat(hours, 24f);
            }
        }

        /// <summary>
        /// 이 시각의 실효 풍속. 예보를 뽑을 때 미래 시각을 넣어 본다.
        /// </summary>
        public float WindSpeedAtHour(float hourOfDay) =>
            (config.WindSpeed + (FireScale - 1f) * config.FireScaleWindGain)
            * config.WindDiurnalFactorAt(hourOfDay);

        /// <summary>
        /// 강풍으로 항공기가 묶이는 구간을 앞으로 훑어 찾는다.
        ///
        /// 갑자기 못 뜨면 사고지만 미리 알면 판단이다 — "2시 전에 한 번 더 부르자"가
        /// 나오려면 언제부터인지 보여야 한다.
        /// </summary>
        public bool TryFindWindWindow(float limit, out float startHour, out float endHour)
        {
            startHour = endHour = 0f;

            float now = HourOfDay;
            bool overNow = WindSpeedAtHour(now) > limit;
            bool found = false;

            // 5분 간격으로 하루를 훑는다. 곡선이 매끄러워 이 정도면 충분하다.
            for (int i = 1; i <= 288; i++)
            {
                float hour = Mathf.Repeat(now + i / 12f, 24f);
                bool over = WindSpeedAtHour(hour) > limit;

                if (!found && over != overNow)
                {
                    // 지금 부는 중이면 해제 시각을, 아니면 시작 시각을 잡는다.
                    startHour = overNow ? now : hour;
                    found = true;
                    overNow = over;
                    if (!over) { endHour = hour; return true; }
                    continue;
                }

                if (found && !over) { endHour = hour; return true; }
            }

            return false;
        }

        /// <summary>지금 강풍으로 묶여 있는지.</summary>
        public bool WindGroundsAircraft(float limit) => EffectiveWindSpeed > limit;

        /// <summary>
        /// 규모와 시간대가 반영된 실효 풍속. 확산·비화·항공기가 config 대신 이 값을 본다.
        /// 아침·저녁에는 내려가고 오후에 올라간다 — 같은 불도 시간대에 따라 다르다.
        /// </summary>
        public float EffectiveWindSpeed =>
            (config.WindSpeed + (FireScale - 1f) * config.FireScaleWindGain)
            * config.WindDiurnalFactorAt(HourOfDay);

        private float EffectiveWindStrength01 =>
            Mathf.Clamp01(EffectiveWindSpeed / 100f);

        private float EffectiveWindAnisotropy01 =>
            Mathf.Pow(EffectiveWindStrength01, 0.40f);

        /// <summary>
        /// 규모 계수를 적용한다. 발화 전에 불러야 한다 — 연료를 바꾸는 것이라
        /// 이미 타는 중에 부르면 진행 중인 화재의 조건이 바뀐다.
        /// </summary>
        public void SetFireScale(float scale)
        {
            using var sample = Diagnostics.FrameProfile.SetFireScale.Auto();
            FireScale = Mathf.Max(1f, scale);

            float fuelMultiplier = 1f + (FireScale - 1f) * config.FireScaleFuelGain;
            if (Mathf.Approximately(fuelMultiplier, 1f)) return;

            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].state != CellState.Unburnt || !IsCellFlammable(cells[i])) continue;
                cells[i].fuelAmount *= fuelMultiplier;
            }

            dirty = true;
        }

        public void SetMeasurementMode(bool on)
        {
            MeasurementMode = on;
            Reset();   // 지형을 조건에 맞게 다시 만든다
        }

        /// <summary>평활된 국소 확산 속도(m/시뮬초). 강도 계산에 실제로 쓰이는 값.</summary>
        public float SmoothedSimSpreadRate => smoothedSimSpreadRate;

        /// <summary>샘플 사이에 건너뛸 착화 수. 화재 전 구간을 고르게 뽑기 위함.</summary>
        private const int intensitySampleStride = 60;

        /// <summary>등급별 연소중 셀 수. 인덱스는 FireIntensityGrade.</summary>
        private readonly int[] gradeCounts = new int[4];

        public int GradeCount(FireIntensityGrade grade) => gradeCounts[(int)grade];

        /// <summary>
        /// 화재 한 건. 수익 정산의 단위다.
        ///
        /// 발화 셀과 <b>그때의 연료</b>를 박아 둔다. 그 셀이 나중에 타서 연료가
        /// 0이 되어도 값은 안 바뀐다 — "옮겨붙어도 발화 시점 연료가 값을 정한다".
        /// </summary>
        public class FireRecord
        {
            /// <summary>1부터. 셀의 fireId와 같다.</summary>
            public int Id;

            /// <summary>발화 셀.</summary>
            public Vector2Int Cell;

            /// <summary>발화 <b>시점</b>의 연료. 이후 셀이 타도 이 값은 안 바뀐다.</summary>
            public FuelType Fuel;

            /// <summary>이 화재에서 튄 불티가 만든 착지 수. 계보는 SpotOrigins에 남는다.</summary>
            public int SpotCount;

            /// <summary>착화 시각(시뮬 초).</summary>
            public float IgnitedAt;

            /// <summary>이 화재에서 아직 번질 수 있는 자리 수. 격자 전체가 아니라 이 화재만.</summary>
            public int ActiveFrontCells;

            /// <summary>한 번이라도 화선이 있었나. 착화 첫 틱의 0을 통제로 오인하지 않기 위함.</summary>
            public bool EverBurned;

            /// <summary>통제 완료됐나.</summary>
            public bool Controlled;

            /// <summary>통제 완료 시각(시뮬 초). 아직이면 -1.</summary>
            public float ControlledAt = -1f;

            /// <summary>정산이 끝났나. 수익을 두 번 주지 않기 위한 표시다.</summary>
            public bool Settled;
        }

        /// <summary>
        /// 불티가 떨어져 새로 붙은 자리. <b>화재를 새로 열지는 않는다</b> —
        /// 원 화재에 흡수된다. 계보만 남긴다.
        /// </summary>
        public struct SpotOrigin
        {
            /// <summary>불티가 떨어진 셀.</summary>
            public Vector2Int Cell;

            /// <summary>튄 원 화재의 Id.</summary>
            public int FireId;

            /// <summary>착지 시각(시뮬 초).</summary>
            public float SimTime;
        }

        private readonly List<SpotOrigin> spotOrigins = new();

        /// <summary>비화 착지 계보. 어느 화재에서 어디로 튀었는지.</summary>
        public IReadOnlyList<SpotOrigin> SpotOrigins => spotOrigins;

        private readonly List<FireRecord> fires = new();

        /// <summary>화재 대장. 수익 정산이 읽는다.</summary>
        public IReadOnlyList<FireRecord> Fires => fires;

        /// <summary>비화가 새 화재를 만들 때 그 부모를 RecordIgnition에 넘기는 통로.</summary>
        private int pendingSpotParent;

        /// <summary>지금까지 발생한 비화 횟수.</summary>
        public int SpotFireCount { get; private set; }

        /// <summary>가장 멀리 날아간 불티 거리(셀).</summary>
        public float MaxSpotDistanceCells { get; private set; }

        /// <summary>비화 알림. HUD가 하나씩 꺼내 간다.</summary>
        public struct SpotFireEvent
        {
            public Vector2Int cell;
            public float distanceCells;
            public float simTime;
        }

        public bool TryDequeueSpotFire(out SpotFireEvent spotFire)
        {
            if (pendingSpotFires.Count == 0) { spotFire = default; return false; }
            spotFire = pendingSpotFires[0];
            pendingSpotFires.RemoveAt(0);
            return true;
        }

        /// <summary>
        /// 물을 맞기 전의 화재선 강도(kW/m) — 연료가 타는 대로의 값이다. 연소중이 아니면 0.
        /// 등급·열 출력·사다리의 기준이고, 시간이 지나면 연소 진행도를 따라 줄기만 한다.
        /// </summary>
        public float NaturalIntensity(in Cell cell)
        {
            if (cell.fuel == null) return 0f;

            float scale = cell.state switch
            {
                CellState.Burning or CellState.Igniting => 1f,
                CellState.Smouldering => config.SmoulderHeatFraction,
                _ => 0f,
            };
            if (scale <= 0f) return 0f;

            float progress = 1f - Mathf.Clamp01(cell.burnTimer / cell.fuel.BurnSeconds);
            return cell.peakIntensity * config.BurnOutputFraction(progress) * scale;
        }

        /// <summary>
        /// 현재 화재선 강도(kW/m). 연소중이 아니면 0.
        ///
        /// <b>물이 낮춘 값이다.</b> 셀이 맞은 물(<see cref="Cell.suppression"/>)만큼 사다리를 내려온 강도라서,
        /// 등급은 이 값을 <see cref="SimConfig.GradeOf"/>에 넣어 읽는다 — 「물로 낮춘 등급」을 따로 계산하는
        /// 곳이 없다. 물을 안 맞은 셀은 <see cref="NaturalIntensity"/>와 같다(비트까지).
        /// </summary>
        public float CurrentIntensity(in Cell cell)
        {
            float natural = NaturalIntensity(cell);
            if (natural <= 0f || cell.suppression <= 0f) return natural;
            return config.WaterLoweredIntensity(natural, cell.suppression);
        }

        public float IntensityAt(int x, int y) =>
            InBounds(x, y) ? CurrentIntensity(cells[y * Width + x]) : 0f;

        public FireIntensityGrade GradeAt(int x, int y) => config.GradeOf(IntensityAt(x, y));

        /// <summary>셀의 수분(0~100). 범위 밖이면 0. 읽기만 하는 질의다 — 투하가 셀에 물을 실제로 넣었는지 프로브가 본다.</summary>
        public float MoistureAt(int x, int y) => InBounds(x, y) ? cells[y * Width + x].moisture : 0f;

        /// <summary>셀에 남은 물 띠(착화 차단)의 시뮬 초. 범위 밖이면 0. 읽기만 하는 질의다.</summary>
        public float WetBlockSecondsAt(int x, int y) => InBounds(x, y) ? cells[y * Width + x].wetBlockSeconds : 0f;

        /// <summary>
        /// 지점이 받는 위협을 잰다. 셀마다 자기 강도 등급에 맞는 위험 반경을 갖고,
        /// 그 반경 안이면 가까울수록 노출도가 1에 가까워진다.
        /// </summary>
        /// <param name="intensity">가장 위협적인 셀의 강도(kW/m).</param>
        /// <param name="exposure">0=반경 밖, 1=바로 그 셀 위.</param>
        public void SampleThreat(Vector2 gridPoint, out float intensity, out float exposure) =>
            SampleThreat(gridPoint, out intensity, out exposure, out _, out _);

        /// <param name="source">가장 위협적인 셀의 중심. 후퇴 방향을 정하는 데 쓴다.</param>
        /// <param name="dangerRadius">그 셀의 위험 반경(셀). 얼마나 물러나야 하는지 알려준다.</param>
        public void SampleThreat(Vector2 gridPoint, out float intensity, out float exposure,
                                 out Vector2 source, out float dangerRadius)
        {
            intensity = 0f;
            exposure = 0f;
            source = gridPoint;
            dangerRadius = 0f;

            float scan = config.MaxDangerRadiusCells;
            int minX = Mathf.Max(0, Mathf.FloorToInt(gridPoint.x - scan));
            int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt(gridPoint.x + scan));
            int minY = Mathf.Max(0, Mathf.FloorToInt(gridPoint.y - scan));
            int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt(gridPoint.y + scan));

            float worstThreat = 0f;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float cellIntensity = CurrentIntensity(cells[y * Width + x]);
                    if (cellIntensity <= 0f) continue;

                    float radius = config.DangerRadiusFor(config.GradeOf(cellIntensity));
                    if (radius <= 0f) continue;

                    float dx = x + 0.5f - gridPoint.x;
                    float dy = y + 0.5f - gridPoint.y;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    if (distance > radius) continue;

                    float cellExposure = 1f - distance / radius;
                    float threat = cellIntensity * cellExposure;
                    if (threat <= worstThreat) continue;

                    worstThreat = threat;
                    intensity = cellIntensity;
                    exposure = cellExposure;
                    source = new Vector2(x + 0.5f, y + 0.5f);
                    dangerRadius = radius;
                }
            }
        }

        /// <summary>
        /// 위험 구역 마스크를 채운다. 연소 셀마다 등급에 맞는 반경만큼 찍는다.
        /// 렌더러가 붉은 오버레이로 쓰지만 마스크 자체는 순수 데이터다.
        /// </summary>
        public void FillDangerMask(bool[] mask)
        {
            System.Array.Clear(mask, 0, mask.Length);

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    float intensity = CurrentIntensity(cells[y * Width + x]);
                    if (intensity <= 0f) continue;

                    float radius = config.DangerRadiusFor(config.GradeOf(intensity));
                    if (radius <= 0f) continue;

                    int span = Mathf.CeilToInt(radius);
                    float radiusSqr = radius * radius;

                    for (int oy = -span; oy <= span; oy++)
                    {
                        int ny = y + oy;
                        if (ny < 0 || ny >= Height) continue;

                        for (int ox = -span; ox <= span; ox++)
                        {
                            if (ox * ox + oy * oy > radiusSqr) continue;
                            int nx = x + ox;
                            if (nx < 0 || nx >= Width) continue;
                            mask[ny * Width + nx] = true;
                        }
                    }
                }
            }
        }

        public int Width { get; }
        public int Height { get; }

        // ── 측정용 통계. 매 틱 AdvanceStates에서 갱신된다 ──────────────
        /// <summary>착화 + 연소중 셀 수.</summary>
        public int BurningCount { get; private set; }

        /// <summary>소진 셀 수.</summary>
        public int BurntCount { get; private set; }

        /// <summary>완전히 진화한 셀 수. 플레이어가 실제로 이겨낸 양이다.</summary>
        public int SuppressedCount { get; private set; }

        /// <summary>누적 착화 횟수. 진화 속도와 비교해 이길 수 있는 싸움인지 판별한다.</summary>
        public int TotalIgnitions { get; private set; }

        /// <summary>
        /// 활성 화선 길이(셀). 미착화 가연 셀과 맞닿은 연소 셀의 수다.
        /// 이 값이 곧 "매 순간 새로 붙을 수 있는 자리"라 진압 가능 여부를 좌우한다.
        /// </summary>
        public int PerimeterCells { get; private set; }

        /// <summary>
        /// 아직 번질 수 있는 자리의 총수 = 화선 + 미착화 가연지에 맞닿은 잔불.
        /// 0이면 불이 더 나아갈 곳이 없다 — 이것이 '통제 완료'의 정의다.
        /// 다 꺼질 때까지 기다리면 유칼립투스림 한 셀이 1200 시뮬초를 타므로
        /// 판이 끝나지 않는다. 진화 작전의 종료는 완전 소화가 아니라 화선 통제다.
        /// </summary>
        public int ActiveFrontCells { get; private set; }

        /// <summary>
        /// <b>안쪽 셀</b> — 타고 있는데(연소·착화·잔불) 미착화 이웃이 없는 셀.
        ///
        /// 소방차가 못 보는 자리다. <c>TryFindSuppressibleCell</c>이 통제 전에는
        /// 활성 화선만 후보로 삼으므로(HasUnburntNeighbour 한정) 안쪽은
        /// 아무도 안 끈다. 통제 후에야 잔불정리로 넘어가 돌아온다.
        ///
        /// <b>동시 존재 수를 센다. 누계가 아니다.</b> 누계로 세면 "할 일이 많다"로
        /// 오독된다 — 화선이 지나간 자리는 잠깐 안쪽이 됐다가 소진되므로
        /// 누계는 크지만 어느 순간에도 몇 개 없을 수 있다.
        /// </summary>
        public int InnerCells { get; private set; }
        public int InnerCellsMax { get; private set; }
        public double InnerCellsSum { get; private set; }
        public int InnerSampleTicks { get; private set; }
        public int InnerNonZeroTicks { get; private set; }

        /// <summary>
        /// 마을(건물) 셀이 붙은 경로. 둘레 방화선으로 막히는 것과 아닌 것을 가른다.
        ///
        ///   지상 전파   이웃에서 번져 왔다 — <b>둘레 선이 막는다</b>
        ///   비화 계보   불티가 근처에 떨어져 거기서 번져 왔다 — 선 안쪽이면 못 막는다
        ///   직접 착지   불티가 그 셀에 바로 떨어졌다 — <b>선이 소용없다</b>
        ///
        /// 비화 쪽이 대부분이면 마을 방어의 답은 둘레가 아니라 불티 순찰이다.
        /// </summary>
        public int AssetIgnitedByGround { get; private set; }
        public int AssetIgnitedBySpotLineage { get; private set; }
        public int AssetIgnitedBySpotLanding { get; private set; }

        /// <summary>
        /// 화재 둘레 전체(셀). 불이 손댄 셀 중 미착화 셀과 맞닿은 것의 수다.
        /// 통제율의 분모 — 이 중 몇 %가 더 나아갈 수 없게 됐는지를 잰다.
        /// </summary>
        public int PerimeterTotalCells { get; private set; }

        /// <summary>
        /// 통제율(0~1) = 1 − 활성 화선 ÷ 둘레 전체.
        /// 실제 소방이 쓰는 "50% contained"와 같은 척도다. 방화선·도로·하천·진화로
        /// 막힌 둘레가 늘수록 오른다. 완전 통제는 이 값이 1이 된 상태일 뿐,
        /// 그 전까지도 막은 만큼은 성과다.
        /// </summary>
        /// <summary>발화점(격자 좌표). 머리 위치를 재는 기준이다.</summary>
        public Vector2 FireOrigin => new Vector2(originX + 0.5f, originY + 0.5f);

        /// <summary>연소 중인 셀의 무게중심(격자 좌표). 불의 몸통 한가운데다.</summary>
        public Vector2 BurningCentroid { get; private set; }

        /// <summary>불이 손댄 셀 전체의 무게중심. 몸통의 위치다.</summary>
        public Vector2 AffectedCentroid { get; private set; }

        /// <summary>
        /// 불이 나아가는 방향(단위 벡터). 몸통에서 머리로 향하는 벡터다.
        /// 바람만 보면 지형이 불을 꺾는 경우를 놓치므로 실제 분포에서 뽑는다.
        /// </summary>
        public Vector2 SpreadDirection { get; private set; } = Vector2.right;

        /// <summary>
        /// 불 머리가 실제로 전진한 속도(셀/시뮬초).
        /// 발화점에서 연소 무게중심까지의 거리를 경과 시간으로 나눈 값이다.
        ///
        /// SpreadCellsPerSimSecond(국소 순간 속도)로 외삽하면 30게임분에 3셀밖에
        /// 안 나와 예상 도달선이 불에 붙어 버린다. 그쪽은 화선 한 점의 속도이고,
        /// 머리가 앞으로 나아간 거리는 그보다 훨씬 크다.
        /// </summary>
        public float HeadCellsPerSimSecond
        {
            get
            {
                if (!HasOrigin || SimClock < 1f) return SpreadCellsPerSimSecond;

                // 무게중심까지의 거리로 재면 몸통 기준이라 머리보다 한참 느리게 나온다.
                // 풍하 최대 전진 거리가 곧 머리가 실제로 간 거리다.
                return Mathf.Max(SpreadCellsPerSimSecond, MaxDownwindCells / SimClock);
            }
        }

        /// <summary>현재 확산 속도(셀/시뮬초). 도달 시각 예측에 쓴다.</summary>
        public float SpreadCellsPerSimSecond =>
            Mathf.Max(0.0001f, SmoothedSimSpreadRate / config.CellSizeMeters);

        /// <summary>
        /// 방화선 양 끝을 걸 수 있는 셀인지. 도로·하천 같은 지형지물이거나
        /// 이미 판 방화선이면 앵커가 된다(DESIGN.md:227 — 있는 길을 넓히는 편이 빠르다).
        /// </summary>
        public bool IsAnchorCell(int x, int y)
        {
            if (!InBounds(x, y)) return false;
            if (IsLinearFeature(x, y)) return true;

            int i = y * Width + x;
            return cells[i].state == CellState.Unburnt && !IsCellFlammable(cells[i]);
        }

        /// <summary>한 점에서 가장 가까운 연소 셀까지의 거리(셀). 불이 없으면 -1.</summary>
        public float NearestFireDistanceCells(Vector2 point)
        {
            float best = float.MaxValue;

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    CellState state = cells[y * Width + x].state;
                    if (state is not (CellState.Igniting or CellState.Burning
                                      or CellState.Smouldering)) continue;

                    float dx = x + 0.5f - point.x;
                    float dy = y + 0.5f - point.y;
                    best = Mathf.Min(best, dx * dx + dy * dy);
                }
            }

            return best == float.MaxValue ? -1f : Mathf.Sqrt(best);
        }

        public float ContainmentFraction =>
            PerimeterTotalCells > 0
                ? 1f - ActiveFrontCells / (float)PerimeterTotalCells
                : 1f;

        /// <summary>대원이 파낸 방화선 셀 수.</summary>
        public int FirebreakCount { get; private set; }

        /// <summary>아직 타지 않은 가연 셀 수. 지켜낸 땅이다.</summary>
        public int UnburntFlammableCount { get; private set; }

        /// <summary>
        /// 잃은 셀 수 = 불이 손댔고 진화되지 않은 셀. 소진 + 연소중 + 착화 + 잔불.
        /// 소진(Burnt)만 세면 안 된다 — 통제가 끝난 시점에도 대부분의 셀은 아직 타는 중이고
        /// (유칼립투스림은 한 셀이 1200초 탄다) 그 셀들도 이미 잃은 땅이다.
        /// </summary>
        public int LostCount { get; private set; }

        /// <summary>
        /// 잃은 셀의 감점 가중치 합. 건물처럼 잃으면 안 되는 연료는 셀 하나가 여러 몫이다.
        /// 셀 수가 아니라 가중치로 세야 "초지 100셀"과 "마을 10셀"이 구분된다.
        /// </summary>
        public float LostLossWeight { get; private set; }

        /// <summary>
        /// 연료 가중치와 경사에 따라 자연 발화 지점을 고른다.
        /// 가파른 곳일수록 조금 더 잘 붙는다 — 마른 사면이 위험하다는 통념과 맞다.
        /// </summary>
        /// <summary>
        /// 발화점에서 바람 방향으로 맵 경계까지 남은 거리(셀).
        ///
        /// 이 값이 작으면 불이 곧장 맵 밖으로 나가 방어 폭 자체가 안 나온다.
        /// 실측에서 x=162에 발화한 판은 풍하 여유가 37셀뿐이라 방화선을 그을 자리가
        /// 없었다 — 어떤 전술로도 손쓸 수 없는 판이 뽑히는 것은 밸런스가 아니라
        /// 불공정한 맵 생성이다.
        /// </summary>
        public float DownwindHeadroom(int x, int y)
        {
            Vector2 wind = config.WindDirection;
            if (wind.sqrMagnitude < 0.0001f) return float.MaxValue;
            wind.Normalize();

            float headroom = float.MaxValue;

            if (Mathf.Abs(wind.x) > 0.01f)
            {
                float edge = wind.x > 0f ? Width - 1 - x : x;
                headroom = Mathf.Min(headroom, edge / Mathf.Abs(wind.x));
            }
            if (Mathf.Abs(wind.y) > 0.01f)
            {
                float edge = wind.y > 0f ? Height - 1 - y : y;
                headroom = Mathf.Min(headroom, edge / Mathf.Abs(wind.y));
            }

            return headroom;
        }

        public bool TryPickNaturalIgnition(System.Random rng, out Vector2Int cell)
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.IgnitionPick);
            using var sample = Diagnostics.FrameProfile.PickIgnition.Auto();
            cell = default;

            // 후보를 훑으며 가중치 누적. 한 번의 순회로 뽑는 저수지 표집이다.
            // 풍하 여유 조건은 행과 열 각각의 경계로 걸러진다. 좌표별 판정식과
            // 남은 후보의 방문 순서, 난수 호출은 유지하면서 같은 계산을 반복하지 않는다.
            RectInt candidateBounds = NaturalIgnitionBounds();
            float total = 0f;
            bool found = false;

            for (int y = candidateBounds.yMin; y < candidateBounds.yMax; y++)
            {
                for (int x = candidateBounds.xMin; x < candidateBounds.xMax; x++)
                {
                    int index = y * Width + x;
                    if (ExcludedFromNaturalIgnition(x, y)) continue;
                    ref readonly Cell candidate = ref cells[index];
                    if (candidate.state != CellState.Unburnt || !IsCellFlammable(candidate)) continue;

                    float weight = candidate.fuel.NaturalIgnitionWeight;
                    if (weight <= 0f) continue;
                    weight *= 1f + candidate.slope / 45f;

                    total += weight;
                    if (rng.NextDouble() * total > weight) continue;

                    cell = new Vector2Int(x, y);
                    found = true;
                }
            }

            return found;
        }

        internal RectInt NaturalIgnitionBounds()
        {
            Vector2 wind = config.WindDirection;
            if (wind.sqrMagnitude < 0.0001f) wind = Vector2.zero;
            else wind.Normalize();
            float minimumHeadroom = config.MinIgnitionHeadroomCells;
            var (firstX, endX) = IgnitionAxisRange(Width, wind.x, minimumHeadroom);
            var (firstY, endY) = IgnitionAxisRange(Height, wind.y, minimumHeadroom);
            return new RectInt(firstX, firstY, endX - firstX, endY - firstY);
        }

        private static (int first, int end) IgnitionAxisRange(int length, float wind, float minimumHeadroom)
        {
            float speed = Mathf.Abs(wind);
            if (speed <= 0.01f) return (0, length);

            int excluded = 0;
            while (excluded < length && excluded / speed < minimumHeadroom) excluded++;
            return wind > 0f ? (0, length - excluded) : (excluded, length);
        }

        /// <summary>
        /// 불이 손댄 자리에서 bandCells 걸음 이내에 있는, 아직 안 탄 가연 셀 수.
        /// 지켜낸 면적 채점에 쓴다.
        ///
        /// 착화점 기준 원으로 재면 안 된다 — 반경 212셀짜리 불에 ×1.5를 하면
        /// 판정 원이 318셀이 되어 200×200 맵을 통째로 덮고, 아무것도 안 한 땅까지
        /// 전부 '지킨 것'으로 계산된다. 실제로 지킨 것은 화선 바로 앞에서 멈춘 땅이므로
        /// 불의 가장자리에서 일정 폭의 띠만 센다. 띠 넓이는 화재 둘레에만 비례하므로
        /// 면적처럼 제곱으로 폭발하지 않는다.
        ///
        /// 거리는 8방향 걸음 수(체비셰프)다. 정확한 유클리드 거리보다 값이 조금 후하지만
        /// 판당 한 번만 도는 계산이라 이 편이 싸고 결과도 안정적이다.
        /// </summary>
        public int CountUnburntNearFire(int bandCells)
        {
            if (bandCells <= 0) return 0;

            if (bandDistance == null || bandDistance.Length != cells.Length)
                bandDistance = new int[cells.Length];
            System.Array.Fill(bandDistance, -1);

            // 다중 시작점 BFS. 불이 손댄 셀 전부에서 동시에 퍼져 나간다.
            var queue = new Queue<int>();
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].state == CellState.Unburnt) continue;
                bandDistance[i] = 0;
                queue.Enqueue(i);
            }

            int count = 0;
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                int step = bandDistance[i] + 1;
                if (step > bandCells) continue;

                int x = i % Width;
                int y = i / Width;

                for (int oy = -1; oy <= 1; oy++)
                {
                    int ny = y + oy;
                    if (ny < 0 || ny >= Height) continue;

                    for (int ox = -1; ox <= 1; ox++)
                    {
                        if (ox == 0 && oy == 0) continue;
                        int nx = x + ox;
                        if (nx < 0 || nx >= Width) continue;

                        int n = ny * Width + nx;
                        if (bandDistance[n] >= 0) continue;          // 이미 더 가까이서 닿았다
                        if (cells[n].state != CellState.Unburnt) continue;

                        bandDistance[n] = step;

                        // 도로·수면은 애초에 탈 수 없으므로 지킨 것이 아니다.
                        if (IsCellFlammable(cells[n])) count++;

                        queue.Enqueue(n);
                    }
                }
            }

            return count;
        }

        /// <summary>
        /// 발화점에서 반경 안에 있는, 잃은 셀의 수와 감점 가중치.
        ///
        /// 맵 반대편까지 번진 불은 더 이상 진화 작전의 실패가 아니라 지형 규모의 재난이다.
        /// 3대로 4km를 방어할 수 없으므로, 애초에 막을 수 있었던 범위 안에서만 책임을 묻는다.
        /// 지킨 면적을 화선 주변 띠로 한정한 것과 같은 이유다.
        /// </summary>
        /// <summary>
        /// <b>모든 발화점</b> 반경 안의 소실을 센다(원들의 합집합, 중복 없이).
        ///
        /// 예전에는 첫 발화점 하나만 기준으로 삼았다. 동시 발화가 2~3건이면
        /// 나머지 발화점 둘레의 소실은 감점 대상에서 통째로 빠졌다.
        /// 비화를 원 화재에 흡수시키면서 화재 하나가 지도 넓게 퍼지므로
        /// 이 구멍이 더 커졌다.
        ///
        /// 비화 착지점은 <b>포함하지 않는다.</b> 반경을 둔 이유가 "3대로 맵
        /// 전체를 방어할 수는 없다"인데, 불티는 수백 셀을 건너뛰므로 착지점까지
        /// 넣으면 결국 지도 전체를 세는 것이 된다.
        /// </summary>
        /// <param name="assetCount">그중 감점 배수가 1을 넘는 셀(건물) 수.</param>
        /// <param name="assetWeight">그 셀들의 배수 합.</param>
        /// <remarks>
        /// 자산을 따로 세는 데 <b>새 순회가 필요 없다.</b> 같은 루프에서 조건
        /// 하나만 더 본다. 일반 연료 배수가 전부 1.0이므로 항등식이 성립한다.
        ///
        ///   weight = (count − assetCount) + assetWeight
        ///
        /// 이 항등식은 검사로도 쓴다. 다만 <b>배수가 1 미만인 연료가 섞이면
        /// 깨진다</b> — 도로·수면이 0.0이다. 그것은 소실 상태(IsLostState)가
        /// 될 수 없어 실제로는 안 세어지지만, 검사에서 그 전제를 명시해야
        /// 나중에 "왜 안 맞지"로 시간을 안 쓴다.
        /// </remarks>
        public void CountLostWithinAny(IReadOnlyList<Vector2> centres, float radiusCells,
                                       out int count, out float weight,
                                       out int assetCount, out float assetWeight)
        {
            count = 0;
            weight = 0f;
            assetCount = 0;
            assetWeight = 0f;

            if (centres == null || centres.Count == 0) return;

            float radiusSqr = radiusCells * radiusCells;

            // 원이 겹치면 같은 셀을 두 번 세게 된다. 셀을 한 번씩만 훑고
            // 어느 원에든 들면 세는 방식으로 뒤집는다.
            int minX = Width, maxX = -1, minY = Height, maxY = -1;

            foreach (Vector2 centre in centres)
            {
                minX = Mathf.Min(minX, Mathf.Max(0, Mathf.FloorToInt(centre.x - radiusCells)));
                maxX = Mathf.Max(maxX, Mathf.Min(Width - 1, Mathf.CeilToInt(centre.x + radiusCells)));
                minY = Mathf.Min(minY, Mathf.Max(0, Mathf.FloorToInt(centre.y - radiusCells)));
                maxY = Mathf.Max(maxY, Mathf.Min(Height - 1, Mathf.CeilToInt(centre.y + radiusCells)));
            }

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    int i = y * Width + x;
                    if (!IsLostState(cells[i].state)) continue;

                    bool inside = false;
                    for (int c = 0; c < centres.Count && !inside; c++)
                    {
                        float dx = x + 0.5f - centres[c].x;
                        float dy = y + 0.5f - centres[c].y;
                        inside = dx * dx + dy * dy <= radiusSqr;
                    }

                    if (!inside) continue;

                    count++;
                    if (cells[i].fuel == null) continue;

                    float multiplier = cells[i].fuel.LossPenaltyMultiplier;
                    weight += multiplier;

                    if (multiplier <= 1f) continue;

                    assetCount++;
                    assetWeight += multiplier;
                }
            }
        }

        /// <summary>
        /// <b>지도 전체</b>의 잃은 자산(건물) 셀. 반경으로 안 자른다.
        ///
        /// 일반 소실과 규칙이 다른 이유 — 반경(<c>lostAssessRadiusCells</c>)은
        /// 일반 소실의 자릿수 폭발을 막으려고 넣은 것이다(실측 감점 166,457로
        /// 0점). 건물은 지도 전체로 세도 판당 79셀이라 감점이 성과의 5% 남짓이고
        /// 아무것도 안 터진다.
        ///
        /// 뜻도 다르다. 일반 소실은 "발화점 근처를 얼마나 지켰나"라서 거리로
        /// 자르는 것이 말이 되지만, <b>마을은 어디에 있든 지켜야 할 것</b>이라
        /// 발화점과의 거리로 자를 이유가 없다.
        /// </summary>
        public void CountLostAssets(out int count, out float weight)
        {
            count = 0;
            weight = 0f;

            for (int i = 0; i < cells.Length; i++)
            {
                if (!IsLostState(cells[i].state)) continue;
                if (cells[i].fuel == null || cells[i].fuel.LossPenaltyMultiplier <= 1f) continue;

                count++;
                weight += cells[i].fuel.LossPenaltyMultiplier;
            }
        }

        public void CountLostWithin(Vector2 center, float radiusCells,
                                    out int count, out float weight)
        {
            count = 0;
            weight = 0f;

            int minX = Mathf.Max(0, Mathf.FloorToInt(center.x - radiusCells));
            int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt(center.x + radiusCells));
            int minY = Mathf.Max(0, Mathf.FloorToInt(center.y - radiusCells));
            int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt(center.y + radiusCells));
            float radiusSqr = radiusCells * radiusCells;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    int i = y * Width + x;
                    if (!IsLostState(cells[i].state)) continue;

                    float dx = x + 0.5f - center.x;
                    float dy = y + 0.5f - center.y;
                    if (dx * dx + dy * dy > radiusSqr) continue;

                    count++;
                    if (cells[i].fuel != null) weight += cells[i].fuel.LossPenaltyMultiplier;
                }
            }
        }

        /// <summary>불이 손댔고 구하지 못한 상태인지. 진화(Suppressed)와 미착화는 제외.</summary>
        private static bool IsLostState(CellState state) =>
            state is CellState.Igniting or CellState.Burning
                  or CellState.Smouldering or CellState.Burnt;

        /// <summary>반경 안에서 아직 타지 않은 가연 셀 수.</summary>
        public int CountUnburntWithin(Vector2 center, float radiusCells)
        {
            int minX = Mathf.Max(0, Mathf.FloorToInt(center.x - radiusCells));
            int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt(center.x + radiusCells));
            int minY = Mathf.Max(0, Mathf.FloorToInt(center.y - radiusCells));
            int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt(center.y + radiusCells));
            float radiusSqr = radiusCells * radiusCells;
            int count = 0;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    int i = y * Width + x;
                    if (cells[i].state != CellState.Unburnt || !IsCellFlammable(cells[i])) continue;

                    float dx = x + 0.5f - center.x;
                    float dy = y + 0.5f - center.y;
                    if (dx * dx + dy * dy <= radiusSqr) count++;
                }
            }

            return count;
        }

        /// <summary>반경 안 연료의 평균 강도 계수와 평균 경사. 잠재 규모·지형 난이도 산출용.</summary>
        public void SampleTerrain(Vector2Int center, int radius,
                                  out float meanFuelIntensity, out float meanSlope)
        {
            float fuelSum = 0f, slopeSum = 0f;
            int count = 0;

            for (int y = Mathf.Max(0, center.y - radius); y <= Mathf.Min(Height - 1, center.y + radius); y++)
            {
                for (int x = Mathf.Max(0, center.x - radius); x <= Mathf.Min(Width - 1, center.x + radius); x++)
                {
                    int i = y * Width + x;
                    fuelSum += cells[i].fuel != null ? cells[i].fuel.Intensity : 0f;
                    slopeSum += cells[i].slope;
                    count++;
                }
            }

            meanFuelIntensity = count > 0 ? fuelSum / count : 0f;
            meanSlope = count > 0 ? slopeSum / count : 0f;
        }

        /// <summary>가장 가까운 도로·하천까지의 거리(셀). 접근성 난이도에 쓴다.</summary>
        public float DistanceToNearestLinearFeature(Vector2Int from, int maxRadius)
        {
            for (int r = 1; r <= maxRadius; r++)
            {
                for (int oy = -r; oy <= r; oy++)
                {
                    for (int ox = -r; ox <= r; ox++)
                    {
                        if (Mathf.Max(Mathf.Abs(ox), Mathf.Abs(oy)) != r) continue;
                        if (IsLinearFeature(from.x + ox, from.y + oy)) return r;
                    }
                }
            }

            return maxRadius;
        }

        /// <summary>반경 안에서 가장 센 화재 강도(kW/m). 없으면 0.</summary>
        public float MaxIntensityWithin(Vector2 from, float radiusCells)
        {
            int minX = Mathf.Max(0, Mathf.FloorToInt(from.x - radiusCells));
            int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt(from.x + radiusCells));
            int minY = Mathf.Max(0, Mathf.FloorToInt(from.y - radiusCells));
            int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt(from.y + radiusCells));
            float radiusSqr = radiusCells * radiusCells;
            float worst = 0f;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float dx = x + 0.5f - from.x;
                    float dy = y + 0.5f - from.y;
                    if (dx * dx + dy * dy > radiusSqr) continue;

                    float intensity = CurrentIntensity(cells[y * Width + x]);
                    if (intensity > worst) worst = intensity;
                }
            }

            return worst;
        }

        /// <summary>
        /// 두 점을 잇는 직선이 타는 셀을 지나지 않는지. 후퇴 경로 판정용이다.
        /// 목표가 안전해도 가는 길이 불을 관통하면 도착하기 전에 죽는다.
        /// </summary>
        public bool IsPathClearOfFire(Vector2 from, Vector2 to)
        {
            Vector2 delta = to - from;
            int steps = Mathf.CeilToInt(delta.magnitude);
            if (steps <= 0) return true;

            for (int i = 1; i <= steps; i++)
            {
                Vector2 point = from + delta * (i / (float)steps);
                int x = Mathf.FloorToInt(point.x);
                int y = Mathf.FloorToInt(point.y);
                if (!InBounds(x, y)) return false;

                CellState state = cells[y * Width + x].state;
                if (state is CellState.Igniting or CellState.Burning or CellState.Smouldering)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// 등급을 가리지 않고 반경 안에 불이 있는지. "불이 없다"와 "극한뿐이라 못 끈다"를
        /// 구분해서 대기 이유를 알려주기 위함이다.
        /// </summary>
        public bool HasAnyFireWithin(Vector2 from, float radiusCells)
        {
            int minX = Mathf.Max(0, Mathf.FloorToInt(from.x - radiusCells));
            int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt(from.x + radiusCells));
            int minY = Mathf.Max(0, Mathf.FloorToInt(from.y - radiusCells));
            int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt(from.y + radiusCells));
            float radiusSqr = radiusCells * radiusCells;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    CellState state = cells[y * Width + x].state;
                    if (state != CellState.Burning && state != CellState.Igniting &&
                        state != CellState.Smouldering) continue;

                    float dx = x + 0.5f - from.x;
                    float dy = y + 0.5f - from.y;
                    if (dx * dx + dy * dy <= radiusSqr) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 사거리 안에서 '곧 착화될' 미착화 셀을 찾는다. 간접공격(확산 억제) 목표다.
        ///
        /// 큰 불은 물을 부어도 한 칸 내려가는 데 오래 걸려 직접 끄는 것이 따라가지 못할 때가 있다. 그럴 때
        /// 실제 소방은 앞쪽 미착화 지역에 물을 뿌려 착화를 늦춘다. (단계 진압 이전에는 극한이 못 끄는 등급이라
        /// 소방차가 "극한이라 불가"로 대기만 하며 진화 3셀에 멈춘 적이 있어 이 자리가 생겼다.)
        ///
        /// 열 축적이 착화 임계에 가장 가까운 셀을 고른다. 거기가 다음에 붙을 자리이므로
        /// 수분을 넣어 가장 크게 벌 수 있는 지점이다.
        /// </summary>
        public bool TryFindPreIgnitionCell(Vector2 from, float radiusCells,
                                           float wetTargetMoisture, out Vector2Int found)
        {
            found = default;

            int minX = Mathf.Max(0, Mathf.FloorToInt(from.x - radiusCells));
            int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt(from.x + radiusCells));
            int minY = Mathf.Max(0, Mathf.FloorToInt(from.y - radiusCells));
            int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt(from.y + radiusCells));

            float radiusSqr = radiusCells * radiusCells;
            float bestReadiness = 0f;
            bool any = false;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    int i = y * Width + x;
                    if (cells[i].state != CellState.Unburnt || !IsCellFlammable(cells[i])) continue;

                    float dx = x + 0.5f - from.x;
                    float dy = y + 0.5f - from.y;
                    if (dx * dx + dy * dy > radiusSqr) continue;

                    // 착화까지 얼마나 남았나. 1에 가까울수록 곧 붙는다.
                    float needed = IgnitionEnergyOf(cells[i]);
                    if (needed <= 0f) continue;
                    float readiness = cells[i].heat / needed;

                    // 아직 데워지지도 않은 셀에 뿌리는 것은 물 낭비다.
                    if (readiness < 0.15f) continue;

                    // 목표 수분에 닿은 셀은 후보에서 뺀다. 이게 없으면 소방차가
                    // 가장 뜨거운 셀 하나에 고착돼 같은 자리에만 물을 붓는다 —
                    // 불이 다가올수록 readiness가 계속 올라 영원히 1등이기 때문이다.
                    // 빼주면 자연히 다음으로 뜨거운 옆 셀로 옮겨가며 화선을 따라 적신다.
                    if (cells[i].moisture >= wetTargetMoisture) continue;

                    if (readiness <= bestReadiness) continue;

                    bestReadiness = readiness;
                    found = new Vector2Int(x, y);
                    any = true;
                }
            }

            return any;
        }

        /// <summary>
        /// 진화할 셀을 고른다. 가까운 순이 아니라 '비용 대비 효과' 순이다.
        ///
        /// 셀마다 필요 물량이 250L ~ 3,000L로 12배 벌어지므로 거리만으로 고르면
        /// 소방차가 탱크를 비싼 셀 하나에 쏟아붓고 값싼 셀을 놓친다. 실측에서 극한을
        /// 진화 가능하게 하자 진화가 202 → 108셀로 떨어진 것이 그 결과였다.
        ///
        /// 비용 = 필요물량^물량가중 × 거리^거리가중 을 최소화한다.
        /// 기본값은 물량가중 0 — 즉 활성 화선 중 가장 가까운 셀이다.
        ///
        /// 후보는 활성 화선(미착화 가연지에 맞닿은 셀)으로 한정한다. 통제율이
        /// 1 − 활성화선 ÷ 둘레전체이므로, 이 한정이 목표 선택을 승리 조건과 일치시킨다 —
        /// 꺼도 통제율이 오르지 않는 셀은 애초에 목표가 되지 않는다.
        ///
        /// 등급(진화 가능 여부)은 선택에 관여하지 않는다. 도착해서 무엇을 하느냐만 정한다.
        ///
        /// 한정이 없으면 "가장 싼 셀"이 대개 화재 꼬리(저강도·잔불)가 된다. 물량이 가장
        /// 적게 드는 자리이기 때문이다. 그쪽을 끄는 동안 머리는 달아난다 — 실측에서
        /// 미션 3의 소실이 0 → 4,432셀, 판 길이가 76 → 302분으로 늘어난 원인이었다.
        /// </summary>
        /// <summary>
        /// 목표가 될 수 있는 셀을 전부 모은다. 화면에 후보를 보여주기 위한 것이다 —
        /// "왜 저기로 갔지?"를 눈으로 확인할 수 있어야 물어보는 왕복이 사라진다.
        /// 판정 조건은 TryFindSuppressibleCell과 같아야 한다.
        /// </summary>
        public void CollectTargetCandidates(Vector2 from, float radiusCells,
                                            Vector2 zoneCenter, float zoneRadius,
                                            List<Vector2Int> into)
        {
            into.Clear();

            int minX = Mathf.Max(0, Mathf.FloorToInt(from.x - radiusCells));
            int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt(from.x + radiusCells));
            int minY = Mathf.Max(0, Mathf.FloorToInt(from.y - radiusCells));
            int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt(from.y + radiusCells));

            float radiusSqr = radiusCells * radiusCells;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    CellState state = cells[y * Width + x].state;
                    if (state != CellState.Burning && state != CellState.Igniting &&
                        state != CellState.Smouldering) continue;

                    // 모드 0(화선만)일 때만 화선으로 거른다. 다른 모드는 모든 불이 후보다.
                    if (config.TargetSelectionMode == 0 && !HasUnburntNeighbour(x, y)) continue;

                    float dx = x + 0.5f - from.x;
                    float dy = y + 0.5f - from.y;
                    if (dx * dx + dy * dy > radiusSqr) continue;

                    if (zoneRadius >= 0f)
                    {
                        float zx = x + 0.5f - zoneCenter.x;
                        float zy = y + 0.5f - zoneCenter.y;
                        if (zx * zx + zy * zy > zoneRadius * zoneRadius) continue;
                    }

                    into.Add(new Vector2Int(x, y));
                }
            }
        }

        /// <summary>
        /// 직전 목표 선택의 내역. "왜 저기로 갔지?"를 로그로 확인하기 위한 것이다.
        /// 구역 밖까지 포함한 최근접 셀과 실제로 고른 셀을 함께 들고 있는다 —
        /// 둘이 다르면 담당 구역 필터가 가까운 후보를 걸러낸 것이다.
        /// </summary>
        public struct TargetPick
        {
            public Vector2Int chosen;
            public float chosenDistance;
            public Vector2Int nearestAnywhere;
            public float nearestDistance;
            public int candidatesInZone;
            public int candidatesTotal;

            /// <summary>
            /// 후보 자격과 무관한 최근접 연소·잔불 셀. 플레이어가 화면에서 보는
            /// "가장 가까운 불"은 이것이다 — 목표와 다르면 그 차이가 곧 사용자가
            /// 보는 "가까운 불을 지나친다"다.
            /// </summary>
            public Vector2Int nearestFire;
            public float nearestFireDistance;
        }

        /// <summary>직전 TryFindSuppressibleCell 호출의 내역.</summary>
        public TargetPick LastTargetPick { get; private set; }

        /// <summary>
        /// 살수 감쇠 계기 — 이웃으로 실제 전달된 열의 누계와, 감쇠(sprayHeatDampFactor)가 없었다면
        /// 더 갔을 열의 누계. 막은 열은 <b>열원 셀의 등급</b>으로 가른다 — 극한과
        /// 그 밖. 「극한 목표에 뿌린 물이 무엇을 하나」에 답하는 값이다(Probe Hold Water).
        /// 더하기만 하므로 시뮬 결과는 안 바뀐다 — emitted 식은 그대로 둔다.
        /// </summary>
        public double HeatDeliveredTotal { get; private set; }
        public double HeatBlockedByExtremeSpray { get; private set; }
        public double HeatBlockedByOtherSpray { get; private set; }

        /// <param name="moppingUp">
        /// 참이면 활성 화선 한정을 풀고 남은 연소·잔불 셀 전부를 목표로 삼는다.
        /// 통제가 끝나면 더 번질 곳이 없으므로 "번질 셀만 끈다"는 기준이 의미를 잃는다.
        /// 그때부터는 안쪽에 남은 불을 정리하는 것이 일이다.
        /// </param>
        public bool TryFindSuppressibleCell(Vector2 from, float radiusCells, out Vector2Int found,
                                            Vector2 zoneCenter = default, float zoneRadius = -1f,
                                            bool moppingUp = false)
        {
            found = default;
            var pick = new TargetPick
            {
                nearestDistance = float.MaxValue,
                nearestFireDistance = float.MaxValue,
            };

            int minX = Mathf.Max(0, Mathf.FloorToInt(from.x - radiusCells));
            int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt(from.x + radiusCells));
            int minY = Mathf.Max(0, Mathf.FloorToInt(from.y - radiusCells));
            int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt(from.y + radiusCells));

            float radiusSqr = radiusCells * radiusCells;
            float waterWeight = config.TargetWaterWeight;
            float distanceWeight = config.TargetDistanceWeight;

            // 모드: 0 화선만 / 1 모든 불 / 2 절충. 잔불정리는 모드와 무관하게 전부 끈다.
            int mode = moppingUp ? 1 : config.TargetSelectionMode;

            float frontBestCost = float.MaxValue, frontBestDistance = float.MaxValue;
            float allBestCost = float.MaxValue, allBestDistance = float.MaxValue;
            Vector2Int frontFound = default, allFound = default;
            bool hasFront = false, hasAll = false;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    CellState state = cells[y * Width + x].state;
                    if (state != CellState.Burning && state != CellState.Igniting &&
                        state != CellState.Smouldering) continue;

                    float dx = x + 0.5f - from.x;
                    float dy = y + 0.5f - from.y;
                    float distanceSqr = dx * dx + dy * dy;
                    if (distanceSqr > radiusSqr) continue;

                    float distance = Mathf.Sqrt(distanceSqr);

                    // 자격과 무관한 최근접 불. 목표가 이보다 멀면 사용자는
                    // "가까운 불을 지나친다"로 본다 — 진단의 사각지대를 막는 값이다.
                    if (distance < pick.nearestFireDistance)
                    {
                        pick.nearestFireDistance = distance;
                        pick.nearestFire = new Vector2Int(x, y);
                    }

                    // 활성 화선 여부. 통제율 계산과 같은 술어를 쓴다.
                    // 등급(진화 가능 여부)은 자격에 관여하지 않는다 — 도착 후 행동만 정한다.
                    bool onFront = HasUnburntNeighbour(x, y);
                    if (mode == 0 && !onFront) continue;

                    // 자격 있는 후보 중 최근접(구역 무시). 진단용이다.
                    pick.candidatesTotal++;
                    if (distance < pick.nearestDistance)
                    {
                        pick.nearestDistance = distance;
                        pick.nearestAnywhere = new Vector2Int(x, y);
                    }

                    // 담당 구역 밖은 애초에 후보가 아니다. 여기서 거르지 않고 바깥에서
                    // 판정하면, 더 가까운 구역 밖 셀 하나가 구역 안 셀 전부를 가린다.
                    if (zoneRadius >= 0f)
                    {
                        float zx = x + 0.5f - zoneCenter.x;
                        float zy = y + 0.5f - zoneCenter.y;
                        if (zx * zx + zy * zy > zoneRadius * zoneRadius) continue;
                    }

                    pick.candidatesInZone++;

                    float water = config.SuppressionWaterFor(GradeAt(x, y));

                    // 물량가중 0이면 물량 항이 1이 되어 순수 거리 비교가 된다(기본값).
                    float cost = Mathf.Pow(Mathf.Max(1f, water), waterWeight) *
                                 Mathf.Pow(distance, distanceWeight);

                    if (onFront && cost < frontBestCost)
                    {
                        frontBestCost = cost;
                        frontBestDistance = distance;
                        frontFound = new Vector2Int(x, y);
                        hasFront = true;
                    }

                    if (cost < allBestCost)
                    {
                        allBestCost = cost;
                        allBestDistance = distance;
                        allFound = new Vector2Int(x, y);
                        hasAll = true;
                    }
                }
            }

            // 모드별 최종 선택.
            //   0 화선만  — 화선 셀만 자격이 있었으므로 all이 곧 front다.
            //   1 모든 불 — 그냥 가장 가까운 불.
            //   2 절충    — 화선 우선. 안쪽 불이 화선 후보의 InnerTargetRatio배
            //               거리 이내일 때만 그쪽부터 끈다.
            bool any = hasAll;
            if (any)
            {
                if (mode == 2 && hasFront)
                {
                    bool innerCloser = hasAll &&
                                       allBestDistance < frontBestDistance * config.InnerTargetRatio;
                    found = innerCloser ? allFound : frontFound;
                }
                else
                {
                    found = allFound;
                }

                pick.chosen = found;
                pick.chosenDistance =
                    Vector2.Distance(from, new Vector2(found.x + 0.5f, found.y + 0.5f));
            }
            LastTargetPick = pick;

            return any;
        }

        /// <summary>잔불로 남은 셀 수. 방치하면 되살아난다.</summary>
        public int SmoulderingCount { get; private set; }

        /// <summary>
        /// 실행 커버리지용 누계. <b>현재값이 아니라 누계여야 한다</b> —
        /// 소멸하는 양은 끝값으로 재면 0으로 보인다.
        ///
        /// 잔불 재발화는 "0이면 문제"지만 <b>전제가 있다</b>. 판이 즉시
        /// 잡히면 잔불이 생긴 적이 없어 0이 정상이다. 그래서 둘을 짝으로
        /// 찍는다 — 잔불이 된 적이 있는데 재발화가 0이면 그때가 문제다.
        /// </summary>
        public int SmoulderedCellsTotal { get; private set; }
        public int ReignitionsTotal { get; private set; }

        /// <summary>불이 손댄 셀 총계.</summary>
        public int AffectedCount => BurningCount + BurntCount;

        /// <summary>최초 착화점에서 가장 멀리 번진 거리(셀).</summary>
        public float MaxRadiusCells { get; private set; }

        /// <summary>풍하 방향으로 가장 멀리 도달한 거리(셀).</summary>
        public float MaxDownwindCells { get; private set; }

        /// <summary>풍상 방향으로 가장 멀리 도달한 거리(셀).</summary>
        public float MaxUpwindCells { get; private set; }

        /// <summary>착화점의 오르막 방향으로 가장 멀리 도달한 거리(셀).</summary>
        public float MaxUphillCells { get; private set; }

        /// <summary>착화점의 내리막 방향으로 가장 멀리 도달한 거리(셀).</summary>
        public float MaxDownhillCells { get; private set; }

        /// <summary>착화점의 고도(m). 부호 검증용.</summary>
        public float OriginElevation { get; private set; }

        /// <summary>오르막 방향 최원거리 셀의 고도(m). 착화점보다 높아야 정상이다.</summary>
        public float UphillFrontElevation { get; private set; }

        /// <summary>내리막 방향 최원거리 셀의 고도(m). 착화점보다 낮아야 정상이다.</summary>
        public float DownhillFrontElevation { get; private set; }

        /// <summary>불이 닿은 가장 높은 고도(m).</summary>
        public float MaxElevationReached { get; private set; }

        /// <summary>불이 닿은 가장 낮은 고도(m).</summary>
        public float MinElevationReached { get; private set; }

        /// <summary>착화점에서 최고점까지의 고도 상승량(m).</summary>
        public float ElevationGain => MaxElevationReached - OriginElevation;

        /// <summary>
        /// 최고점보다 착화점에서 더 먼 셀들의 최저 고도와 최고점의 낙차(m).
        /// 0에 가까우면 능선을 못 넘고 한 사면에 갇혀 있다는 뜻이다.
        /// </summary>
        public float DescentBeyondPeak { get; private set; }

        /// <summary>오르막:내리막 도달 비. 평지면 1에 가깝고, 경사가 먹으면 커진다.</summary>
        public float SlopeSpreadRatio
        {
            get
            {
                if (MaxUphillCells < 1f) return 1f;
                return MaxUphillCells / Mathf.Max(1f, MaxDownhillCells);
            }
        }

        /// <summary>풍향 기준 왼쪽으로 도달한 거리(셀).</summary>
        public float LateralLeftCells { get; private set; }

        /// <summary>풍향 기준 오른쪽으로 도달한 거리(셀).</summary>
        public float LateralRightCells { get; private set; }

        /// <summary>
        /// 단축. 좌우를 각각 재서 더한다.
        /// 한쪽만 재서 2배 하면 지형으로 좌우가 비대칭일 때 폭이 과대평가되고,
        /// 그러면 바람이 없어도 LBR이 1 미만으로 찍힌다.
        /// </summary>
        public float BreadthCells => LateralLeftCells + LateralRightCells;

        /// <summary>장축. 풍하와 풍상을 각각 재서 더한다.</summary>
        public float LengthCells => MaxDownwindCells + MaxUpwindCells;

        /// <summary>
        /// 장축:단축 비(LBR). 실제 산불은 강풍에서 5:1~8:1.
        /// 장축·단축 모두 '양쪽 합'이라 바람이 없으면 정확히 1.0(원)이 나온다.
        /// </summary>
        public float LengthToBreadthRatio
        {
            get
            {
                if (LengthCells < 1f) return 1f;   // 아직 번지지 않았다
                return LengthCells / Mathf.Max(1f, BreadthCells);
            }
        }

        /// <summary>최초 착화가 일어났는지. 측정 타이머의 시작 조건.</summary>
        public bool HasOrigin { get; private set; }

        public FireGrid(SimConfig config) : this(config, null) { }

        private FireGrid(SimConfig config, FireGrid terrain, MapKind kind = MapKind.Forest, int cityGenerator = 0)
        {
            this.config = config;
            Kind = terrain != null ? terrain.Kind : kind;
            CityGenerator = terrain != null ? terrain.CityGenerator : Kind == MapKind.City ? Mathf.Max(1, cityGenerator) : 0;
            Width = config.GridWidth;
            Height = config.GridHeight;
            cells = new Cell[Width * Height];

            if (terrain == null) Generate();
            else
            {
                City = terrain.City;   // 불변 — 방치 그림자와 나눠 쓴다
                SpotFiresAllowed = terrain.SpotFiresAllowed;
                for (int i = 0; i < cells.Length; i++)
                {
                    ref readonly Cell source = ref terrain.cells[i];
                    cells[i] = new Cell
                    {
                        fuel = source.fuel,
                        fuelAmount = terrain.baseFuelAmount[i],
                        moisture = terrain.baseMoistureAt[i],
                        elevation = source.elevation,
                        isWater = source.isWater,
                        slope = source.slope,
                    };
                }
                SnapshotBaseline();
                if (terrain.prescribedBurns != null)
                {
                    prescribedBurns = new SortedSet<int>(terrain.prescribedBurns);
                    ApplyPrescribedBurnFuel();
                }
                sprinklerMoistureCells = terrain.sprinklerMoistureCells;
                MaintainSprinklerMoisture();
            }
            dirty = true;
        }

        internal FireGrid CreateShadowTerrain()
        {
            if (!MeasurementMode && baseFuelAmount != null)
                return new FireGrid(config, this) { Quiet = true };

            var grid = new FireGrid(config) { Quiet = true };
            if (MeasurementMode) grid.SetMeasurementMode(true);
            return grid;
        }

        public Cell GetCell(int x, int y) => cells[y * Width + x];

        public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

        /// <summary>
        /// 착화 가능 여부. 연료량 0이면 불가 — 방화선이 이 규칙을 쓴다.
        /// 렌더러도 같은 판정을 써야 방화선이 화면에 반영된다.
        /// </summary>
        public static bool IsCellFlammable(in Cell cell) =>
            cell.fuel != null && cell.fuel.Flammable && cell.fuelAmount > 0f;

        /// <summary>
        /// 착화 순간의 확산 속도와 Byram 강도를 기록한다.
        ///   강도 I = 발열량 H × 소모 연료량 w × 확산속도 r  (kW/m)
        /// 확산속도는 "나를 붙인 이웃이 언제 붙었는지"로 실측한다.
        /// </summary>
        /// <summary>
        /// 거시 확산 속도를 주기적으로, 조건 없이 찍는다.
        /// 착화 샘플링에 얹으면 조건이 안 걸릴 때 아무것도 안 나온다.
        /// </summary>
        /// <summary>최근 창(window) 동안의 반경 증가율. 창이 닫힐 때만 갱신한다.</summary>
        private void UpdateInstantSpread()
        {
            if (!HasOrigin) return;

            float window = config.SpreadWindowSeconds;
            float elapsed = SimClock - windowStartTime;
            if (elapsed < window) return;

            InstantSpreadSimPerSecond =
                (MaxRadiusCells - windowStartRadius) * config.CellSizeMeters / elapsed;

            windowStartTime = SimClock;
            windowStartRadius = MaxRadiusCells;
        }

        private void LogMacroSpread()
        {
            if (Quiet) return;
            float interval = config.MacroSpreadLogInterval;
            if (interval <= 0f || !HasOrigin) return;
            if (SimClock - lastMacroLogTime < interval) return;

            lastMacroLogTime = SimClock;
            Debug.Log($"[확산]{(MeasurementMode ? " ※측정모드" : "")} " +
                      $"순간 {InstantSpreadSimPerSecond:F2} m/시뮬초 (목표 0.94)  " +
                      $"| 누적 {MacroSpreadSimPerSecond:F2} · 국소평활 {smoothedSimSpreadRate:F2}\n" +
                      $"        반경 {MaxRadiusCells:F0}셀 · 경과 {SimClock:F0}시뮬초 · " +
                      $"r {smoothedSimSpreadRate / config.FireTimeScale:F4} m/s · " +
                      $"연소 {BurningCount} 비화 {SpotFireCount}");
        }

        private void RecordIgnition(int x, int y, int i)
        {
            TotalIgnitions++;
            cells[i].ignitionTime = SimClock;

            // 마을(건물) 셀이 어떻게 붙었나. 둘레 방화선으로 막을 수 있는 것과
            // 못 막는 것을 가른다 — 불티는 선을 넘는다.
            //
            // 실제 소방에서도 집을 태우는 것의 대부분이 불티다. 둘레를 둘렀는데
            // 마을이 비화로 타면 "둘레 방어는 안 된다"가 아니라 "불티 순찰이
            // 빠졌다"가 맞는 결론이다. 그걸 가르지 못하면 잘못 닫는다.
            if (cells[i].fuel != null && cells[i].fuel.LossPenaltyMultiplier > 1f)
            {
                if (pendingSpotParent != 0) AssetIgnitedBySpotLanding++;
                else if (cells[i].fromSpotFire) AssetIgnitedBySpotLineage++;
                else AssetIgnitedByGround++;
            }

            float rawRate = EstimateSpreadRate(x, y, out float distance, out float elapsed,
                                               out int parentIndex);

            // 비화 계보는 자식에게 물려준다. 불티가 떨어진 곳에서 번진 불도 반경 측정에서 뺀다.
            if (parentIndex >= 0) cells[i].fromSpotFire = cells[parentIndex].fromSpotFire;

            // 화재 번호. 확산으로 붙었으면 부모 셀의 번호를 물려받고, 부모가 없으면
            // (최초 발화·동시 발화·비화 착지) 새 화재를 연다.
            //
            // 동시 발화가 여러 건이어도 섞이지 않는다 — 각각 부모 없이 들어오므로
            // 서로 다른 번호를 받고, 이후 확산은 각자의 번호를 퍼뜨린다. 두 화재가
            // 맞닿아도 이미 탄 셀은 다시 착화되지 않아 번호가 뒤바뀌지 않는다.
            if (parentIndex >= 0 && cells[parentIndex].fireId > 0)
            {
                cells[i].fireId = cells[parentIndex].fireId;
            }
            else if (pendingSpotParent > 0 && pendingSpotParent <= fires.Count)
            {
                // 비화는 <원 화재에 흡수된다>. 새 화재를 열지 않는다.
                //
                // 예전에는 별개 화재로 열고 수익을 절반 줬다. 그 규칙은
                // "불똥이 드물게 멀리 튄다"를 상정한 것인데, 실제로는
                // 미션 3에서 화재 47건 중 46건이 비화라 상시 발동했다.
                // 그러면 불이 클수록 비화가 많아 수익이 늘고, "불을 키우면
                // 돈을 번다"가 되어 설계 목적이 뒤집힌다.
                //
                // 계보는 SpotOrigins에 남긴다 — 나중에 다시 볼 수 있어야 한다.
                cells[i].fireId = pendingSpotParent;
                fires[pendingSpotParent - 1].SpotCount++;

                spotOrigins.Add(new SpotOrigin
                {
                    Cell = new Vector2Int(x, y),
                    FireId = pendingSpotParent,
                    SimTime = SimClock,
                });
            }
            else
            {
                var record = new FireRecord
                {
                    Id = fires.Count + 1,
                    Cell = new Vector2Int(x, y),
                    Fuel = cells[i].fuel,
                    IgnitedAt = SimClock,
                };

                fires.Add(record);
                cells[i].fireId = record.Id;
            }

            pendingSpotParent = 0;

            // 첫 표본은 그대로 받고 이후로는 천천히 따라간다.
            smoothedSimSpreadRate = smoothedSimSpreadRate <= 0f
                ? rawRate
                : Mathf.Lerp(smoothedSimSpreadRate, rawRate, spreadRateSmoothing);

            cells[i].spreadRate = Mathf.Min(smoothedSimSpreadRate / config.FireTimeScale,
                                            config.MaxSpreadRate);

            FuelType fuel = cells[i].fuel;
            float load = fuel != null ? fuel.FuelAmount * config.FuelLoadKgPerUnit : 0f;
            cells[i].peakIntensity = config.HeatYieldKjPerKg * load * cells[i].spreadRate;

            // 앞 몇 개만 찍으면 전부 착화점 바로 옆이라 대표성이 없다.
            // 착화 횟수를 띄엄띄엄 건너뛰며 화재 전 구간을 표본으로 잡는다.
            bool sampleThis = !Quiet && intensitySamplesLogged < config.IntensitySampleLogCount &&
                              TotalIgnitions >= intensitySamplesLogged * intensitySampleStride + 1;

            if (!sampleThis) return;

            intensitySamplesLogged++;

            // 로그 문자열에서 예외가 나면 확산 계산까지 조용히 죽는다. 계측이 시뮬을 멈추면 안 된다.
            try
            {
                float simRate = elapsed > 0f ? distance / elapsed : 0f;
                Debug.Log(
                    $"[강도샘플 {intensitySamplesLogged}] ({x},{y}) {fuel?.DisplayName}  " +
                    $"이웃열원 {CountBurningNeighbours(x, y)}개\n" +
                    $"  국소: 부모까지 {distance:F1}m / {elapsed:F2}시뮬초 = {simRate:F2} m/시뮬초 (기하에 따라 요동)\n" +
                    $"  평활: {smoothedSimSpreadRate:F2} m/시뮬초   ← 강도 계산에 쓰는 값\n" +
                    $"  거시: {MacroSpreadSimPerSecond:F2} m/시뮬초   ← 보정 기준 (최대반경 ÷ 경과시간)\n" +
                    $"  ÷ FireTimeScale {config.FireTimeScale:F0} → r = {cells[i].spreadRate:F4} m/s\n" +
                    $"  I = H {config.HeatYieldKjPerKg:F0} × w {load:F2} × r = " +
                    $"{cells[i].peakIntensity:F0} kW/m " +
                    $"[{FireIntensityNames.Of(config.GradeOf(cells[i].peakIntensity))}]");
            }
            catch (System.Exception exception)
            {
                Debug.LogError($"[강도샘플] 로그 출력 실패: {exception.Message}");
            }
        }

        /// <summary>
        /// 국소 확산 속도(m/s, 실제 화재 기준).
        ///
        /// 이웃 중 "가장 최근에 붙은 것"을 부모로 잡으면 안 된다. 화선이 전진할 때
        /// 옆으로 나란히 붙는 셀은 나와 거의 동시에 착화하므로 시간차가 0에 수렴하고
        /// 속도가 무한대로 튄다. 실제로 나를 붙인 셀은 화선 법선 뒤쪽에 있고,
        /// 그 방향이 곧 '거리÷시간차'가 최소가 되는 방향이다.
        /// </summary>
        /// <summary>이웃 열원 수. 확산 추정이 왜 튀는지 진단하는 데 쓴다.</summary>
        private int CountBurningNeighbours(int x, int y)
        {
            int count = 0;
            for (int oy = -1; oy <= 1; oy++)
            {
                int ny = y + oy;
                if (ny < 0 || ny >= Height) continue;

                for (int ox = -1; ox <= 1; ox++)
                {
                    if (ox == 0 && oy == 0) continue;
                    int nx = x + ox;
                    if (nx < 0 || nx >= Width) continue;

                    CellState state = cells[ny * Width + nx].state;
                    if (state is CellState.Burning or CellState.Igniting) count++;
                }
            }
            return count;
        }

        /// <summary>미착화 가연 이웃이 하나라도 있으면 활성 화선이다.</summary>
        /// <summary>불이 손댔고 구하지 못한 셀 하나를 손실에 더한다.
        /// 연료 참조는 소진 후에도 남는다(연료량만 0이 된다).</summary>
        private void AddLoss(int i, ref int lost, ref float weight)
        {
            lost++;
            if (cells[i].fuel != null) weight += cells[i].fuel.LossPenaltyMultiplier;
        }

        /// <summary>
        /// 가연 여부를 가리지 않고 미착화 이웃이 있는지. 둘레 판정용이다.
        /// 도로·하천과 맞닿은 자리도 둘레이되, 그쪽은 더 나아갈 수 없으므로 '막힌 둘레'가 된다.
        /// </summary>
        private bool HasUnburntNeighbourAny(int x, int y)
        {
            for (int oy = -1; oy <= 1; oy++)
            {
                int ny = y + oy;
                if (ny < 0 || ny >= Height) continue;

                for (int ox = -1; ox <= 1; ox++)
                {
                    if (ox == 0 && oy == 0) continue;
                    int nx = x + ox;
                    if (nx < 0 || nx >= Width) continue;

                    if (cells[ny * Width + nx].state == CellState.Unburnt) return true;
                }
            }

            return false;
        }

        private bool HasUnburntNeighbour(int x, int y)
        {
            for (int oy = -1; oy <= 1; oy++)
            {
                int ny = y + oy;
                if (ny < 0 || ny >= Height) continue;

                for (int ox = -1; ox <= 1; ox++)
                {
                    if (ox == 0 && oy == 0) continue;
                    int nx = x + ox;
                    if (nx < 0 || nx >= Width) continue;

                    int n = ny * Width + nx;
                    if (cells[n].state == CellState.Unburnt && IsCellFlammable(cells[n])) return true;
                }
            }

            return false;
        }

        /// <summary>시뮬 초당 확산 거리(m). FireTimeScale로 나누기 전의 원시 값이다.</summary>
        private float EstimateSpreadRate(int x, int y, out float bestDistance, out float bestElapsed,
                                         out int parentIndex)
        {
            float cellSize = config.CellSizeMeters;
            float slowestRate = float.MaxValue;

            bestDistance = cellSize;
            bestElapsed = 0f;
            parentIndex = -1;

            for (int oy = -1; oy <= 1; oy++)
            {
                int ny = y + oy;
                if (ny < 0 || ny >= Height) continue;

                for (int ox = -1; ox <= 1; ox++)
                {
                    if (ox == 0 && oy == 0) continue;
                    int nx = x + ox;
                    if (nx < 0 || nx >= Width) continue;

                    int n = ny * Width + nx;
                    if (cells[n].state == CellState.Unburnt) continue;

                    float elapsed = SimClock - cells[n].ignitionTime;
                    if (elapsed <= 0f) continue;   // 같은 틱에 붙은 셀은 부모가 아니다

                    float distance = ((ox != 0 && oy != 0) ? 1.41421f : 1f) * cellSize;
                    float rate = distance / elapsed;
                    if (rate >= slowestRate) continue;

                    slowestRate = rate;
                    bestDistance = distance;
                    bestElapsed = elapsed;
                    parentIndex = n;
                }
            }

            // 이웃이 없으면 플레이어가 직접 놓은 불이거나 비화 착지점이다.
            if (slowestRate >= float.MaxValue)
                return config.DefaultSpreadRate * config.FireTimeScale;

            return slowestRate;
        }

        /// <summary>
        /// 강한 불이 풍하로 불티를 날린다. 거리는 강도와 풍속에 비례한다.
        /// 방화선 너머로 불이 건너뛰는 순간이라 알림이 반드시 필요하다.
        /// </summary>
        /// <summary>
        /// 부르기 전에 <see cref="spotGateOpen"/>을 봐야 한다. 틱 불변 조건
        /// (측정모드·비화 켜짐·풍속 임계)은 CacheSpotFireGate가 이미 봤다.
        /// </summary>
        private void TrySpotFire(int x, int y, int i, float dt, float intensity)
        {
            if (intensity < spotMinIntensity) return;
            if (spotRng.NextDouble() > config.SpotFireChancePerSecond * dt) return;

            float intensityFactor = intensity / config.SpotFireMinIntensity;
            float windFactor = 1f + EffectiveWindStrength01 * config.SpotFireWindFactor;
            float distance = Mathf.Min(
                config.SpotFireBaseDistanceCells * intensityFactor * windFactor
                    * (0.5f + (float)spotRng.NextDouble()),
                config.SpotFireMaxDistanceCells);

            float spread = ((float)spotRng.NextDouble() - 0.5f) * 2f * config.SpotFireSpreadDegrees;
            float radians = spread * Mathf.Deg2Rad;
            float cos = Mathf.Cos(radians), sin = Mathf.Sin(radians);
            var direction = new Vector2(
                windDirection.x * cos - windDirection.y * sin,
                windDirection.x * sin + windDirection.y * cos);

            int targetX = Mathf.RoundToInt(x + direction.x * distance);
            int targetY = Mathf.RoundToInt(y + direction.y * distance);

            // 불티가 떨어진 자리는 이웃에 불이 없어 부모를 자동으로 못 찾는다.
            // 튄 쪽 화재 번호를 넘겨 계보를 잇는다. 착화에 실패하면 되돌린다.
            pendingSpotParent = cells[i].fireId;

            if (!TryIgnite(targetX, targetY)) { pendingSpotParent = 0; return; }

            cells[targetY * Width + targetX].fromSpotFire = true;
            SpotFireCount++;
            if (distance > MaxSpotDistanceCells) MaxSpotDistanceCells = distance;
            pendingSpotFires.Add(new SpotFireEvent
            {
                cell = new Vector2Int(targetX, targetY),
                distanceCells = distance,
                simTime = SimClock,
            });
        }

        /// <summary>
        /// 연소중 셀에 물을 부어 강도를 한 칸씩 내린다 (단계 진압).
        ///   물이 쌓일수록 셀의 강도가 낮아지고, 강도를 읽은 등급이 극한 → 높음 → 중간 → 낮음으로 내려간다.
        ///   쌓인 물이 그 불을 끄는 데 드는 물(<see cref="SimConfig.LadderUnitsFor"/>)에 닿으면 진화됨
        ///   (연료 침수, 영구히 재발화 없음).
        /// 극한도 내려간다 — 칸 비용이 가장 클 뿐 못 끄는 등급은 없다. 잔불 상태는 더 만들지 않는다.
        ///
        /// 불을 안 맞은 셀(시간이 지나며 스스로 약해지는 것)이 사다리 바닥에 닿는 경우는
        /// <see cref="AdvanceStates"/>가 매 틱 본다 — 물이 안 와도 이미 쌓인 물이 마지막 칸을 채울 수 있다.
        /// </summary>
        /// <returns>물이 셀에 반영됐으면 true(연소 셀이고 물이 있었다). false면 불이 아니다.</returns>
        public bool ApplySuppressionWater(int x, int y, float liters)
        {
            if (!InBounds(x, y)) return false;

            int i = y * Width + x;
            CellState state = cells[i].state;
            if (state != CellState.Burning && state != CellState.Igniting &&
                state != CellState.Smouldering) return false;
            if (liters <= 0f) return false;

            // 착화 직후 한 틱은 진행도가 아직 안 서 강도가 0으로 읽힌다 — 그 셀은 곧 타오를 최대 강도로 센다.
            float natural = state == CellState.Igniting ? cells[i].peakIntensity : NaturalIntensity(cells[i]);

            // 계기(커버리지) — 등급이 실제로 내려갔는지를 세려고 물 맞기 전 등급을 읽어 둔다. 시뮬을 안 바꾼다.
            FireIntensityGrade gradeBefore = config.GradeOf(CurrentIntensity(cells[i]));
            if (cells[i].suppression <= 0f) WaterHitCellsTotal++;

            cells[i].suppression += liters / Mathf.Max(0.01f, config.SprayWaterPerCell);
            dirty = true;

            if (cells[i].suppression >= config.LadderUnitsFor(natural))
            {
                ExtinguishCell(i);
                GradeStepDownsTotal++;
            }
            else if (config.GradeOf(CurrentIntensity(cells[i])) < gradeBefore)
            {
                GradeStepDownsTotal++;
            }

            return true;
        }

        /// <summary>
        /// 이번 판에 물을 처음 맞은 연소 셀의 누계(셀당 한 번). 커버리지 계기 — 물이 불에 닿기는 했나.
        /// 판이 끝난 뒤의 상태가 아니라 누계라서 진화된 셀도 센다.
        /// </summary>
        public int WaterHitCellsTotal { get; private set; }

        /// <summary>
        /// 물 때문에 강도 등급이 한 칸 이상 내려갔거나(극한 → 높음 …) 꺼진 횟수의 누계. 한 번의 물이 여러 칸을
        /// 내려도 한 번으로 센다. 커버리지 계기 — 단계 진압이 실제로 등급을 내렸나.
        /// </summary>
        public int GradeStepDownsTotal { get; private set; }

        /// <summary>
        /// 벤치 전용. 연소 셀의 최대 강도(kW/m)를 정해 둔 값으로 바꾼다 — 단계 진압 사다리를 강도별로 재려고.
        /// 게임 코드는 부르지 않는다.
        /// </summary>
        public void SetPeakIntensityForTest(int x, int y, float kilowattsPerMeter)
        {
            if (InBounds(x, y)) cells[y * Width + x].peakIntensity = kilowattsPerMeter;
        }

        /// <summary>물이 사다리 바닥까지 닿은 셀을 끈다. 침수된 연료는 다시 안 붙는다.</summary>
        private void ExtinguishCell(int i)
        {
            cells[i].state = CellState.Suppressed;
            cells[i].fuelAmount = 0f;
            cells[i].heat = 0f;
            cells[i].peakIntensity = 0f;
        }

        /// <summary>
        /// 예방 살수를 받은 적 있는 미착화 셀 수. 확산 억제 작업량의 지표다.
        /// 극한 화선은 못 끄지만 앞쪽을 적셔 착화를 늦추는 것도 엄연한 일이므로,
        /// 이걸 세지 않으면 그 판의 기여도가 0이 된다.
        /// </summary>
        public int WettedCount { get; private set; }

        /// <summary>
        /// 지연제를 반영한 실제 착화 임계. 지연제가 남아 있으면 그만큼 안 붙는다.
        /// 물(수분)과 다른 축이다 — 수분은 열전달량을 깎고, 지연제는 임계 자체를 올린다.
        /// </summary>
        public float IgnitionEnergyOf(in Cell cell)
        {
            if (cell.fuel == null) return float.MaxValue;

            float baseEnergy = cell.fuel.IgnitionEnergy;
            if (cell.retardant <= 0f) return baseEnergy;

            float gain = (config.RetardantIgnitionMultiplier - 1f) * Mathf.Clamp01(cell.retardant);
            return baseEnergy * (1f + gain);
        }

        /// <summary>지연제가 남은 셀 수. 화면·벤치 표시용.</summary>
        public int RetardantCells { get; private set; }

        /// <summary>물 띠가 아직 안 마른 셀 수.</summary>
        public int WetBlockCells { get; private set; }

        /// <summary>이번 판에 물 띠를 깐 셀의 누계. 마르므로 끝값으로는 못 잰다.</summary>
        public int WetBlockCellsApplied { get; private set; }

        /// <summary>
        /// 이번 판에 지연제를 얹은 셀의 누계. 지연제는 몇 시간이면 사라지므로
        /// 판이 끝난 시점의 남은 수로는 "띠를 긋기는 했는가"를 알 수 없다.
        /// </summary>
        public int RetardantCellsApplied { get; private set; }

        /// <summary>
        /// 지연제가 없었으면 붙었을 셀의 수 — 띠가 실제로 막아낸 양이다.
        ///
        /// 소실 셀로 재면 화재 전개의 난수에 묻혀 몇 %p 차이가 의미를 잃는다.
        /// "열이 원래 임계는 넘었는데 올라간 임계는 못 넘은" 셀을 직접 세면
        /// 띠가 일을 했는지가 난수와 무관하게 나온다.
        /// </summary>
        public int RetardantHeldCells { get; private set; }

        private bool[] retardantHeldOnce;

        /// <summary>
        /// 지연제가 깔린 셀 중 <b>불이 실제로 옆까지 온</b> 셀의 누계(셀당 한 번).
        ///
        /// RetardantHeldCells는 "열이 원래 임계를 넘었는데 못 붙은" 셀만 센다.
        /// 그건 띠에 <b>압력이 걸린</b> 순간만 잡히므로, 띠가 일찍 막아 불이
        /// 그 앞에서 멎으면 수가 거의 안 오른다 — 잘 막을수록 작게 나온다.
        /// 이쪽은 "불이 띠에 닿기는 했나"를 센다. 더 무르지만 덜 역설적이다.
        /// </summary>
        public int RetardantTouchedCells { get; private set; }

        private bool[] retardantTouchedOnce;

        /// <summary>
        /// 지연제 셀 중 열이 <b>기본 임계의 절반</b>을 넘긴 적 있는 셀의 누계.
        /// 위 둘의 중간이다 — 압력이 걸리기 시작한 것까지 잡되, 스쳐 지나간
        /// 것은 뺀다.
        /// </summary>
        public int RetardantHeatedCells { get; private set; }

        private bool[] retardantHeatedOnce;

        /// <summary>확산 패스에서 셀마다 읽으면 비싸므로 틱 시작에 한 번 담아 둔다.</summary>
        private float retardantDamp;

        /// <summary>
        /// 여덟 이웃 중 타는 셀이 있나. 지연제 지표를 세는 데만 쓴다 —
        /// 지연제 셀은 많아야 수백이라 확산 패스의 뜨거운 고리 밖에서 돈다.
        /// </summary>
        private bool HasBurningNeighbour(int x, int y)
        {
            for (int oy = -1; oy <= 1; oy++)
            {
                for (int ox = -1; ox <= 1; ox++)
                {
                    if (ox == 0 && oy == 0) continue;
                    if (!InBounds(x + ox, y + oy)) continue;

                    CellState state = cells[(y + oy) * Width + x + ox].state;
                    if (state == CellState.Burning || state == CellState.Igniting) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 지연제 살포. 미착화 셀에만 얹는다 — 이미 타는 곳에 뿌려야 소용이 없다.
        /// 하늘에서 방화선을 긋는 것이라, 실제로는 선 형태로 여러 셀에 이어 뿌린다.
        /// </summary>
        public bool ApplyRetardant(int x, int y)
        {
            if (!InBounds(x, y)) return false;

            int i = y * Width + x;
            if (cells[i].state != CellState.Unburnt) return false;
            if (!IsCellFlammable(cells[i])) return false;

            // 이미 깔린 자리에 덧뿌린 것은 새로 그은 띠가 아니다.
            if (cells[i].retardant <= 0f) RetardantCellsApplied++;

            cells[i].retardant = 1f;
            dirty = true;
            return true;
        }

        // ── 계기: 항공 투하 기록 (더하기만 한다 — 시뮬 결과를 안 바꾼다) ─────────────────────────────
        //
        // 「투하 한 번이 몇 셀을 끄나 · 필요량의 몇 %를 채우나」를 재려는 것이다. 꺼 두면 비용은 분기 하나라
        // 게임은 안 켠다. 벤치(ExtinguishProbes)가 prepare에서 켜고 판이 끝난 뒤 읽는다.

        /// <summary>항공 투하 한 번(<see cref="DropWater"/> 호출 하나 / <see cref="DropWaterLine"/>은 선의 한 칸)의 결과.</summary>
        public struct AerialRecord
        {
            public float simTime;
            /// <summary>거짓 = 반경 투하(헬기), 참 = 선 살수 한 칸(대형 공중급수기 · 스쿠퍼).</summary>
            public bool line;
            /// <summary>물을 받은 연소 셀 수.</summary>
            public int targets;
            /// <summary>이 호출로 진화됨(Suppressed)이 된 셀.</summary>
            public int extinguished;
            /// <summary>진화는 안 됐지만 강도 등급이 한 단계 이상 내려간 셀.</summary>
            public int steppedDown;
            /// <summary>호출 직전에 극한 등급이던 셀.</summary>
            public int extremeTargets;
            /// <summary>연소 셀에 간 물(L).</summary>
            public float litres;
            /// <summary>호출 직전에 끌 수 있는 상태였던 셀이 가진 남은 필요 물(L)의 합 / 그 셀들에 간 물(L)의 합.
            /// 옛 규칙에서는 극한 셀이 빠졌다(필요 물 0). 단계 진압 뒤에는 모든 연소 셀이 들어간다.</summary>
            public float needLitres, litresOnNeed;
            /// <summary>위와 같되 호출 직전 <b>극한이 아니던</b> 셀만. 옛 규칙의 「필요량 대비」와 같은 모집단이라 전후 비교가 된다.</summary>
            public float needLitresNonExtreme, litresOnNonExtreme;
            /// <summary>이 투하가 적신 범위 안 안 탄 가연 셀 수(반경 투하만). 단계 진압 이전에는 늘 0이었다.</summary>
            public int dryCellsWetted;
            /// <summary>받은 셀의 강도(kW/m) 합 — 호출 직전 / 직후.</summary>
            public float intensityBefore, intensityAfter;
        }

        /// <summary>켜면 투하마다 <see cref="AerialLog"/>에 기록을 남긴다. 기본 꺼짐.</summary>
        public bool RecordAerial { get; set; }

        private readonly List<AerialRecord> aerialLog = new();

        public IReadOnlyList<AerialRecord> AerialLog => aerialLog;

        private struct AerialCellProbe
        {
            public FireIntensityGrade grade;
            public float intensity, needLitres;
        }

        private AerialCellProbe ProbeAerialCell(int i)
        {
            float intensity = CurrentIntensity(cells[i]);
            return new AerialCellProbe
            {
                grade = config.GradeOf(intensity),
                intensity = intensity,
                needLitres = RemainingWaterLitres(cells[i]),
            };
        }

        private void NoteAerialCell(int i, float litres, in AerialCellProbe before, ref AerialRecord record)
        {
            record.targets++;
            record.litres += litres;
            if (before.grade == FireIntensityGrade.Extreme) record.extremeTargets++;
            if (before.needLitres > 0f) { record.needLitres += before.needLitres; record.litresOnNeed += litres; }
            if (before.needLitres > 0f && before.grade != FireIntensityGrade.Extreme)
            {
                record.needLitresNonExtreme += before.needLitres;
                record.litresOnNonExtreme += litres;
            }

            float afterIntensity = CurrentIntensity(cells[i]);
            record.intensityBefore += before.intensity;
            record.intensityAfter += afterIntensity;

            if (cells[i].state == CellState.Suppressed) record.extinguished++;
            else if (config.GradeOf(afterIntensity) < before.grade) record.steppedDown++;
        }

        /// <summary>
        /// 이 셀을 <b>완전히 끄는 데</b> 남은 물(L). 연소중·잔불·착화 셀만 뜻이 있고, 불이 아니면 0이다.
        /// 한 칸이 아니라 바닥까지의 총량이다 — 한 칸은 <see cref="SimConfig.SuppressionWaterFor"/>다.
        /// HUD · 명령 문구 · 투하 계기가 같은 값을 읽는다.
        /// </summary>
        public float RemainingWaterLitres(in Cell cell)
        {
            if (cell.state != CellState.Burning && cell.state != CellState.Igniting &&
                cell.state != CellState.Smouldering) return 0f;

            float natural = cell.state == CellState.Igniting ? cell.peakIntensity : NaturalIntensity(cell);
            float units = Mathf.Max(0f, config.LadderUnitsFor(natural) - cell.suppression);
            return units * config.SprayWaterPerCell;
        }

        /// <summary>좌표판 <see cref="RemainingWaterLitres"/>. 범위 밖이면 0.</summary>
        public float RemainingWaterLitresAt(int x, int y) =>
            InBounds(x, y) ? RemainingWaterLitres(cells[y * Width + x]) : 0f;

        /// <summary>
        /// 항공 물 투하. 반경 안의 연소 셀에 물을 한꺼번에 붓는다 — 단계 진압 규칙 그대로(<see cref="ApplySuppressionWater"/>).
        /// 지상 살수와 달리 한 번에 끝나고 지속되지 않는다 — 왕복이 곧 제약이다.
        /// </summary>
        /// <returns>물에 맞은 연소 셀 수. 0이면 항공기는 다시 겨눈다.</returns>
        public int DropWater(Vector2 center, float radiusCells, float litres, float fireWaterMultiplier = 1f, float buildingReduction = -1f)
        {
            LastAirDrop = default;
            // 건물 화재 — 반경에 닿은 타는 건물마다 한 번 −25(중형 헬기 −50)(도시 화재 규칙 세션만). 맞은 건물도 「맞음」으로 센다.
            int buildingHits = Buildings != null ? Buildings.ApplyAerialDrop(center, radiusCells, buildingReduction >= 0f ? buildingReduction : config.AerialBuildingDropReduction) : 0;
            int r = Mathf.CeilToInt(radiusCells);
            float radiusSqr = radiusCells * radiusCells;

            // 반경 안 연소 셀을 먼저 세어 물을 고르게 나눈다. 한 셀에 다 부으면
            // 남는 물이 낭비되고, 나누면 넓게 퍼진다.
            var targets = new List<int>();
            List<int> dryCells = null;   // 반경 안 안 탄 가연 셀 — 투하가 불에 닿았을 때만 적신다
            int cx = Mathf.FloorToInt(center.x), cy = Mathf.FloorToInt(center.y);

            for (int oy = -r; oy <= r; oy++)
            {
                for (int ox = -r; ox <= r; ox++)
                {
                    if (ox * ox + oy * oy > radiusSqr) continue;

                    int nx = cx + ox, ny = cy + oy;
                    if (!InBounds(nx, ny)) continue;

                    int i = ny * Width + nx;
                    CellState st = cells[i].state;
                    if (st != CellState.Burning && st != CellState.Igniting &&
                        st != CellState.Smouldering)
                    {
                        if (st == CellState.Unburnt && IsCellFlammable(cells[i])) (dryCells ??= new List<int>()).Add(i);
                        continue;
                    }

                    targets.Add(i);
                }
            }

            // 불이 없으면 붓지 않고 돌아간다 — 항공기가 다시 겨누게 하는 약속이라 안 적신다.
            if (targets.Count == 0) return buildingHits;

            float perCell = litres * fireWaterMultiplier / targets.Count;
            int hitCells = 0;

            AerialRecord record = default;
            if (RecordAerial) record.simTime = SimClock;

            foreach (int i in targets)
            {
                int x = i % Width, y = i / Width;
                AerialCellProbe before = RecordAerial ? ProbeAerialCell(i) : default;

                if (ApplySuppressionWater(x, y, perCell)) hitCells++;
                NoteAirHit(i);

                // 투하는 수분도 함께 올린다. 젖은 셀은 열을 덜 받는다.
                ApplyWater(x, y, config.SprayMoistureGain, config.SprayHeatReduction);

                if (RecordAerial) NoteAerialCell(i, perCell, before, ref record);
            }

            // 투하 범위 둘레의 안 탄 셀도 젖는다 — 수분을 올려 한동안 열을 덜 받고 잘 안 붙는다. 마르면 원래대로
            // (살수 수분 값 · 수분이 마르는 속도 모두 기존 값이다). 예방 살수 작업량(WettedCount)에는 안 센다 —
            // 항공 투하가 점수 기여도를 올리는 규칙 변경은 이번 범위가 아니다.
            if (dryCells != null)
                foreach (int i in dryCells) WetUnburntCell(i, config.SprayMoistureGain);

            if (RecordAerial)
            {
                record.dryCellsWetted = dryCells != null ? dryCells.Count : 0;
                aerialLog.Add(record);
            }

            return hitCells + buildingHits;
        }

        /// <summary>마지막 항공 투하(<see cref="DropWater"/> · <see cref="DropWaterLineCell"/> 호출 하나)가 물을 준 타는 산불 칸 수와 그중 꺼진 칸 수. 화면 글씨 · 카드가 읽는다.</summary>
        public (int hit, int extinguished) LastAirDrop { get; private set; }

        private void NoteAirHit(int i) =>
            LastAirDrop = (LastAirDrop.hit + 1, LastAirDrop.extinguished + (cells[i].state == CellState.Suppressed ? 1 : 0));

        /// <summary>안 탄 셀의 수분만 올린다. 작업량 계수(WettedCount)를 안 건드린다.</summary>
        private void WetUnburntCell(int i, float moistureGain)
        {
            cells[i].moisture = Mathf.Clamp(cells[i].moisture + moistureGain, 0f, 100f);
            dirty = true;
        }

        /// <summary>
        /// 라인 살수의 한 지점. 비행 경로와 직각으로 폭만큼 물을 나눠 뿌린다.
        ///
        /// 대형 고정익(LAT)이 하는 일이다. 반경 투하와 달리 <b>길게</b> 적신다 —
        /// 실제 LAT 드롭도 불을 끄는 것이 아니라 1~2km 띠를 적셔 화선을 눌러 놓는다.
        /// 그래서 연소 셀에는 단계 진압의 물을, 미착화 셀에는 수분을 준다.
        /// </summary>
        public void DropWaterLineCell(Vector2Int cell, Vector2 along, int width,
                                      float litres, float moistureGain, float wetBlockSeconds, float fireWaterMultiplier = 1f)
        {
            LastAirDrop = default;
            var across = new Vector2(-along.y, along.x);
            int first = -width / 2;
            float perCell = litres / width * fireWaterMultiplier;   // 안 탄 칸은 수분만 받아 배율과 무관하다

            AerialRecord record = default;
            if (RecordAerial) { record.simTime = SimClock; record.line = true; }

            for (int w = first; w < first + width; w++)
            {
                int nx = cell.x + Mathf.RoundToInt(across.x * w);
                int ny = cell.y + Mathf.RoundToInt(across.y * w);
                if (!InBounds(nx, ny)) continue;

                int i = ny * Width + nx;
                if (Buildings != null) Buildings.ApplyLineDropCell(i, SimClock);
                if (!IsCellFlammable(cells[i])) continue;

                CellState st = cells[i].state;
                bool burning = st == CellState.Burning || st == CellState.Igniting ||
                               st == CellState.Smouldering;

                AerialCellProbe before = RecordAerial && burning ? ProbeAerialCell(i) : default;
                if (burning) { ApplySuppressionWater(nx, ny, perCell); NoteAirHit(i); }
                if (RecordAerial && burning) NoteAerialCell(i, perCell, before, ref record);

                if (burning || st == CellState.Unburnt)
                    ApplyWater(nx, ny, moistureGain, config.SprayHeatReduction);

                // 안 탄 셀에만 아직 불이 번지지 않도록 젖은 띠를 깐다.
                if (wetBlockSeconds > 0f && st == CellState.Unburnt)
                {
                    if (cells[i].wetBlockSeconds <= 0f) WetBlockCellsApplied++;
                    cells[i].wetBlockSeconds = Mathf.Max(cells[i].wetBlockSeconds, wetBlockSeconds);
                }
            }

            if (RecordAerial && record.targets > 0) aerialLog.Add(record);

            dirty = true;
        }

        /// <summary>
        /// 가장 가까운 물. 헬기가 퍼 올릴 자리다.
        /// 없으면 false — 그때는 기지(헬리패드)로 돌아가야 한다.
        /// </summary>
        public bool TryFindNearestWater(Vector2 from, out Vector2Int found)
        {
            found = default;
            float best = float.MaxValue;

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (!cells[y * Width + x].isWater) continue;

                    float dx = x + 0.5f - from.x, dy = y + 0.5f - from.y;
                    float distance = dx * dx + dy * dy;
                    if (distance >= best) continue;

                    best = distance;
                    found = new Vector2Int(x, y);
                }
            }

            return best < float.MaxValue;
        }

        /// <summary>
        /// 주변에서 가장 가까운 연소 셀. 도착했더니 불이 옮겨간 경우에 다시 겨눈다.
        /// 물을 실은 채 빈 자리에 붓고 돌아오는 것을 막는다.
        /// </summary>
        public bool TryFindBurningNear(Vector2 from, float radiusCells, out Vector2Int found)
        {
            found = default;
            int r = Mathf.CeilToInt(radiusCells);
            int cx = Mathf.FloorToInt(from.x), cy = Mathf.FloorToInt(from.y);
            float best = radiusCells * radiusCells;
            bool any = false;

            for (int oy = -r; oy <= r; oy++)
            {
                for (int ox = -r; ox <= r; ox++)
                {
                    int nx = cx + ox, ny = cy + oy;
                    if (!InBounds(nx, ny)) continue;

                    CellState st = cells[ny * Width + nx].state;
                    if (st != CellState.Burning && st != CellState.Igniting &&
                        st != CellState.Smouldering) continue;

                    float distance = ox * ox + oy * oy;
                    if (distance > best) continue;

                    best = distance;
                    found = new Vector2Int(nx, ny);
                    any = true;
                }
            }

            return any;
        }

        /// <summary>
        /// 살수 중인 셀의 열 출력을 일정 시간 눌러 둔다. 쌓인 물로 강도가 내려간 몫과는 별개로
        /// 물줄기가 닿고 있는 동안만 더해지는 눌림이다 — 큰 불도 이걸로 확산만은 늦출 수 있다.
        /// </summary>
        public void ApplySprayDamping(int x, int y, float seconds, float radiusCells)
        {
            int r = Mathf.CeilToInt(radiusCells);
            float radiusSqr = radiusCells * radiusCells;

            for (int oy = -r; oy <= r; oy++)
            {
                for (int ox = -r; ox <= r; ox++)
                {
                    if (ox * ox + oy * oy > radiusSqr) continue;

                    int nx = x + ox, ny = y + oy;
                    if (!InBounds(nx, ny)) continue;

                    int i = ny * Width + nx;
                    if (cells[i].sprayDampSeconds < seconds) cells[i].sprayDampSeconds = seconds;
                }
            }
        }

        /// <summary>살수. 수분을 올리고 쌓인 열을 깎는다.</summary>
        public bool ApplyWater(int x, int y, float moistureGain, float heatReduction)
        {
            if (!InBounds(x, y)) return false;

            int i = y * Width + x;

            // 착화 전 셀을 처음 적신 순간만 센다. 같은 셀에 계속 뿌린다고
            // 작업량이 늘어나는 것은 아니다.
            if (moistureGain > 0f && cells[i].state == CellState.Unburnt &&
                IsCellFlammable(cells[i]))
            {
                wettedOnce ??= new bool[cells.Length];
                if (!wettedOnce[i]) { wettedOnce[i] = true; WettedCount++; }
            }
            cells[i].moisture = Mathf.Clamp(cells[i].moisture + moistureGain, 0f, 100f);
            cells[i].heat = Mathf.Max(0f, cells[i].heat - heatReduction);
            dirty = true;
            return true;
        }

        /// <summary>
        /// 방화선 한 셀 구축. 연료량을 0으로 만들어 영구히 착화 불가로 바꾼다.
        ///
        /// <b>이미 깎인 셀이면 거짓을 돌려주고 아무것도 안 센다.</b>
        /// 예전에는 마스크가 켜져 있어도 <c>FirebreakCount++</c>가 또 돌아
        /// <b>같은 자리를 두 번 파면 두 셀로 셌다.</b> 실측 — 고리를 세 번
        /// 그은 프로브에서 FirebreakCount 246, 실제로 깎인 셀 155였다.
        /// 호출 수를 센 값이지 셀 수가 아니었다.
        ///
        /// 돌려주는 값도 같이 고쳤다. "이 호출이 무엇을 깎았나"가 뜻이므로
        /// 이미 깎인 셀에서 참을 돌려주면 <c>CellsCut</c>·<c>carved</c>가 같은
        /// 방식으로 부푼다. <b>계수기 둘이 서로 다른 것을 세면 안 된다.</b>
        /// </summary>
        public bool BuildFirebreak(int x, int y)
        {
            if (!InBounds(x, y)) return false;

            int i = y * Width + x;
            // 이미 타고 있는 셀은 깎아봐야 소용없다.
            if (cells[i].state != CellState.Unburnt) return false;

            // 판을 넘어 남는 유일한 지도 변경분이다. 마스크를 따로 들고 있어야
            // "연료가 0"인 이유가 방화선인지 다 타서인지 구분된다.
            firebreakMask ??= new bool[cells.Length];

            // 이미 깎여 있으면 새로 깎을 것이 없다. 세지도 않는다.
            if (firebreakMask[i]) return false;

            cells[i].fuelAmount = 0f;
            cells[i].heat = 0f;
            firebreakMask[i] = true;

            FirebreakCount++;
            dirty = true;
            return true;
        }

        /// <summary>
        /// 플레이어가 판 방화선. <see cref="ResetForNextFire"/>가 이것만 되살린다.
        /// 전체 <see cref="Reset"/>(새 지형)에서는 지워진다.
        /// </summary>
        private bool[] firebreakMask;
        private SortedSet<int> prescribedBurns;
        private int[] sprinklerMoistureCells;

        internal IEnumerable<int> PrescribedBurnCells =>
            prescribedBurns ?? (IEnumerable<int>)System.Array.Empty<int>();
        internal IReadOnlyList<int> SprinklerMoistureCells =>
            sprinklerMoistureCells ?? System.Array.Empty<int>();

        internal void SetSprinklerCoverage(IReadOnlyList<Vector2Int> sprinklers)
        {
            sprinklerMoistureCells = null;
            if (sprinklers == null || sprinklers.Count == 0) return;

            var covered = new SortedSet<int>();
            int radius = config.SprinklerRadius;
            foreach (Vector2Int sprinkler in sprinklers)
                for (int y = -radius; y <= radius; y++)
                for (int x = -radius; x <= radius; x++)
                {
                    Vector2Int cell = sprinkler + new Vector2Int(x, y);
                    if (x * x + y * y > radius * radius || !InBounds(cell.x, cell.y)) continue;
                    int index = cell.y * Width + cell.x;
                    if (cells[index].fuel?.Flammable == true) covered.Add(index);
                }
            sprinklerMoistureCells = new int[covered.Count];
            covered.CopyTo(sprinklerMoistureCells);
            MaintainSprinklerMoisture();
        }

        private void MaintainSprinklerMoisture()
        {
            if (sprinklerMoistureCells == null) return;
            float floor = config.SprinklerMoistureFloor;
            foreach (int index in sprinklerMoistureCells)
            {
                ref Cell cell = ref cells[index];
                if (cell.state == CellState.Unburnt && IsCellFlammable(cell))
                    cell.moisture = Mathf.Max(cell.moisture, floor);
            }
        }

        public bool CanPrescribedBurn(Vector2Int cell)
        {
            if (!InBounds(cell.x, cell.y) || IsFirebreak(cell.x, cell.y)) return false;
            int index = cell.y * Width + cell.x;
            ref readonly Cell target = ref cells[index];
            return target.state == CellState.Unburnt && target.fuelAmount > 0f &&
                target.fuel != null && target.fuel.Flammable && target.fuel != config.BuildingFuel &&
                !target.isWater && target.fuel != config.LinearFeatureFuel &&
                (prescribedBurns == null || !prescribedBurns.Contains(index));
        }

        internal bool ApplyPrescribedBurn(Vector2Int cell)
        {
            if (!CanPrescribedBurn(cell)) return false;
            int index = cell.y * Width + cell.x;
            (prescribedBurns ??= new SortedSet<int>()).Add(index);
            cells[index].fuelAmount = baseFuelAmount[index] * config.PrescribedBurnFuelFraction;
            dirty = true;
            return true;
        }

        internal void ClearPrescribedBurns() => prescribedBurns = null;

        internal void RestorePrescribedBurns(IEnumerable<int> indices)
        {
            if (indices == null) return;
            foreach (int index in indices)
            {
                if (index < 0 || index >= cells.Length) continue;
                Vector2Int cell = new(index % Width, index / Width);
                if (CanPrescribedBurn(cell)) ApplyPrescribedBurn(cell);
                else if (IsFirebreak(cell.x, cell.y))
                    (prescribedBurns ??= new SortedSet<int>()).Add(index);
            }
        }

        private void ApplyPrescribedBurnFuel()
        {
            if (prescribedBurns == null) return;
            foreach (int index in prescribedBurns)
                if (firebreakMask == null || !firebreakMask[index])
                    cells[index].fuelAmount = baseFuelAmount[index] * config.PrescribedBurnFuelFraction;
        }

        /// <summary>그 셀이 방화선인가. 방치 그림자(<see cref="NeglectShadow"/>)가 살아 있는 격자에서 마스크를 읽는 데 쓴다.</summary>
        public bool IsFirebreak(int x, int y) =>
            firebreakMask != null && InBounds(x, y) && firebreakMask[y * Width + x];

        /// <summary>
        /// 다른 격자의 방화선을 그대로 판다 — 새 격자에 판 위의 지도 상태를 옮길 때(방치 그림자). 셀마다
        /// <see cref="BuildFirebreak"/>를 지나므로 연료 0·계수기가 같은 규칙으로 선다.
        /// </summary>
        public void CopyFirebreaksFrom(FireGrid other)
        {
            if (other == null || other.firebreakMask == null) return;
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    if (other.IsFirebreak(x, y)) BuildFirebreak(x, y);
        }

        /// <summary>
        /// 저장용 — 방화선이 깔린 셀의 인덱스(<c>y × Width + x</c>)를 오름차순으로 낸다. <b>판을 넘어 남는 유일한 지도
        /// 변경분</b>(<see cref="firebreakMask"/>)이라 저장 대상은 이것 하나다. 마스크가 한 번도 안 쓰였으면 빈 배열.
        /// </summary>
        public int[] ExportFirebreaks()
        {
            if (firebreakMask == null) return System.Array.Empty<int>();

            var list = new List<int>();
            for (int i = 0; i < firebreakMask.Length; i++)
                if (firebreakMask[i]) list.Add(i);
            return list.ToArray();
        }

        /// <summary>
        /// 불러오기용 — <see cref="ExportFirebreaks"/>가 낸 인덱스를 다시 깐다. <b>셀마다 <see cref="BuildFirebreak"/>를
        /// 지나므로</b> 마스크 · 연료 0 · <see cref="FirebreakCount"/>가 같은 규칙으로 선다(마스크를 직접 쓰지 않는다).
        /// <c>BuildFirebreak</c>는 미착화 셀에서만 듣기 때문에 <see cref="Reset"/>한 직후나 새 격자에서 불러야 한다.
        /// 범위 밖 인덱스는 건너뛰고, 실제로 새로 깔린 셀 수를 돌려준다.
        /// </summary>
        public int ImportFirebreaks(IEnumerable<int> indices)
        {
            if (indices == null) return 0;

            int applied = 0;
            int total = Width * Height;
            foreach (int index in indices)
            {
                if (index < 0 || index >= total) continue;
                if (BuildFirebreak(index % Width, index / Width)) applied++;
            }
            return applied;
        }

        /// <summary>
        /// 지도 서명 — 연료 이름과 수면 여부를 셀마다 FNV-1a로 섞은 값. 저장 파일의 방화선 좌표는 <b>같은 지도에서만</b>
        /// 뜻이 있으므로(연료 밴드 · 마을 수 같은 밸런스가 바뀌면 같은 시드라도 지도가 달라진다) 불러올 때 대 본다.
        /// <c>string.GetHashCode()</c>는 실행 간에 안정적이지 않아 안 쓰고, 고도(float)는 플랫폼별 마지막 비트 차이로
        /// 오검출할 수 있어 뺐다.
        /// </summary>
        public int MapSignature()
        {
            unchecked
            {
                uint hash = 2166136261u;
                var nameHash = new Dictionary<FuelType, uint>();
                for (int i = 0; i < cells.Length; i++)
                {
                    FuelType fuel = cells[i].fuel;
                    uint fuelHash = 0u;
                    if (fuel != null && !nameHash.TryGetValue(fuel, out fuelHash))
                    {
                        fuelHash = 2166136261u;
                        foreach (char c in fuel.name) fuelHash = (fuelHash ^ c) * 16777619u;
                        nameHash[fuel] = fuelHash;
                    }

                    hash = (hash ^ fuelHash) * 16777619u;
                    hash = (hash ^ (cells[i].isWater ? 1u : 0u)) * 16777619u;
                }
                return (int)hash;
            }
        }

        /// <summary>
        /// 참이면 확산·강도 표본 로그를 안 찍는다. 방치 그림자가 켠다 — 실제 판의 로그와 섞이면
        /// 「[강도샘플]」이 두 벌 나와 어느 것이 실제인지 알 수 없다.
        /// </summary>
        public bool Quiet { get; set; }

        /// <summary>
        /// 지형 생성 직후의 연료량·수분. 판이 바뀔 때 여기서 되돌린다.
        ///
        /// Generate()를 다시 부르지 않는 이유: 지형은 같은 시드라 어차피 똑같이
        /// 나오는데, 매번 노이즈를 다시 굽는 것은 낭비이고 무엇보다 <b>지형 생성과
        /// 화재 상태 초기화가 한 덩어리로 묶여 있으면 하나만 하고 싶을 때 방법이
        /// 없다.</b> 그 둘을 가르는 것이 이 배열의 목적이다.
        /// </summary>
        private float[] baseFuelAmount, baseMoistureAt;

        /// <summary>
        /// 폭이 있는 방화선 구축. 진행 방향의 직각으로 width만큼 깎는다.
        ///
        /// 1셀 폭은 실측에서 불을 못 막았다 — 61셀을 완주해도 통제 실패였다.
        /// 실제로도 방화선은 폭이 있어야 복사열이 건너오지 못한다.
        /// </summary>
        /// <param name="along">선이 뻗어 가는 방향. 이것의 직각으로 폭을 준다.</param>
        /// <returns>실제로 깎인 셀 수.</returns>
        public int BuildFirebreak(int x, int y, int width, Vector2 along)
        {
            width = Mathf.Max(1, width);

            // 진행 방향이 없으면(단일 셀 계획) 세로로 깎는다. 방향은 임의여도
            // 폭이 생기는 것 자체가 목적이다.
            if (along.sqrMagnitude < 0.01f) along = Vector2.right;
            along.Normalize();

            var perpendicular = new Vector2(-along.y, along.x);
            int carved = 0;

            // 폭 3이면 -1, 0, +1. 짝수면 한쪽으로 한 칸 치우친다.
            int from = -(width - 1) / 2;
            for (int step = from; step < from + width; step++)
            {
                int cx = x + Mathf.RoundToInt(perpendicular.x * step);
                int cy = y + Mathf.RoundToInt(perpendicular.y * step);
                if (BuildFirebreak(cx, cy)) carved++;
            }

            return carved;
        }

        /// <summary>
        /// 한 지점 주변 지형의 요약. "이 시드는 왜 안 커지나"를 지형 탓으로 돌리기 전에
        /// 숫자로 확인하기 위한 것이다.
        /// </summary>
        public struct TerrainSample
        {
            public float flammableShare;   // 가연 셀 비율
            public float meanIntensity;    // 연료 강도 평균(가연 셀만)
            public float meanIgnition;     // 착화 임계 평균(가연 셀만)
            public float meanFuelAmount;   // 연료량 평균(가연 셀만) — 규모 계수가 곱하는 값
            public float meanMoisture;     // 수분 평균(가연 셀만)
            public int cells;
        }

        public TerrainSample SampleTerrain(Vector2 from, float radiusCells)
        {
            var result = new TerrainSample();

            int minX = Mathf.Max(0, Mathf.FloorToInt(from.x - radiusCells));
            int maxX = Mathf.Min(Width - 1, Mathf.CeilToInt(from.x + radiusCells));
            int minY = Mathf.Max(0, Mathf.FloorToInt(from.y - radiusCells));
            int maxY = Mathf.Min(Height - 1, Mathf.CeilToInt(from.y + radiusCells));

            float radiusSqr = radiusCells * radiusCells;
            int total = 0, flammable = 0;
            float intensity = 0f, ignition = 0f, amount = 0f, moisture = 0f;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float dx = x + 0.5f - from.x;
                    float dy = y + 0.5f - from.y;
                    if (dx * dx + dy * dy > radiusSqr) continue;

                    int i = y * Width + x;
                    total++;
                    if (!IsCellFlammable(cells[i])) continue;

                    flammable++;
                    intensity += cells[i].fuel.Intensity;
                    ignition += cells[i].fuel.IgnitionEnergy;
                    amount += cells[i].fuelAmount;
                    moisture += cells[i].moisture;
                }
            }

            result.cells = total;
            if (total > 0) result.flammableShare = flammable / (float)total;
            if (flammable > 0)
            {
                result.meanIntensity = intensity / flammable;
                result.meanIgnition = ignition / flammable;
                result.meanFuelAmount = amount / flammable;
                result.meanMoisture = moisture / flammable;
            }

            return result;
        }

        /// <summary>차량 이동 속도 배율. 도로에서만 빠르다. 하천은 보너스가 없다.</summary>
        public float VehicleSpeedMultiplierAt(int x, int y)
        {
            if (!InBounds(x, y)) return 1f;

            int i = y * Width + x;
            return cells[i].fuel == config.LinearFeatureFuel && !cells[i].isWater
                ? config.RoadSpeedMultiplier
                : 1f;
        }

        /// <summary>
        /// 해당 셀이 <b>도로</b>인지. 하천은 뺀다.
        ///
        /// 렌더가 좌측통행 차선을 낼 때 쓴다. 읽기만 하는 질의라 확산에는
        /// 아무 영향이 없다.
        /// </summary>
        public bool IsRoad(int x, int y)
        {
            if (!InBounds(x, y)) return false;

            int i = y * Width + x;
            return cells[i].fuel == config.LinearFeatureFuel && !cells[i].isWater;
        }

        /// <summary>해당 셀이 도로·하천인지. 급수 지점 배치에 쓴다.</summary>
        public bool IsLinearFeature(int x, int y) =>
            InBounds(x, y) && cells[y * Width + x].fuel == config.LinearFeatureFuel;

        /// <summary>
        /// 해당 셀이 수면(하천)인지. 도로가 하천을 가로지른 다리 셀은 수면이 아니다
        /// (<c>SetFuel</c>이 <c>isWater</c>를 내린다). 스쿠퍼 급수 구간 탐색이 쓴다.
        /// </summary>
        public bool IsWater(int x, int y) => InBounds(x, y) && cells[y * Width + x].isWater;

        // ── 스쿠퍼 급수 구간 ────────────────────────────────────────
        // 수면은 지도가 만들어질 때 정해지고 판이 바뀌어도 그대로다(ResetForNextFire가 지도를 보존한다).
        // 그래서 한 번 구하면 된다. 처음 필요할 때 구하고(벤치처럼 스쿠퍼가 없는 쪽은 비용이 0이다)
        // 지형을 새로 만들면 Generate가 지운다.
        private List<ScoopRun> scoopRunCache;
        private float scoopRunCacheMinLength = -1f;
        private float longestStraightWaterCache = -1f;

        /// <summary>
        /// 지도에서 가장 긴 곧은 수면의 길이(셀). 수면이 없으면 0. 급수 구간이 하나도 없을 때
        /// 「가장 긴 곧은 수면이 N셀뿐」을 거부 이유에 적으려고 쓴다.
        /// </summary>
        public float LongestStraightWater()
        {
            if (longestStraightWaterCache < 0f) longestStraightWaterCache = ScoopRunFinder.LongestLength(this);
            return longestStraightWaterCache;
        }

        /// <summary>
        /// 스쿠퍼가 수면을 스칠 수 있는 직선 구간 목록(길이 <paramref name="minLengthCells"/> 이상).
        /// 긴 것부터. 없으면 빈 목록 — 그때 스쿠퍼 명령은 거부된다(<c>UnitManager.CommandAerialLine</c>).
        /// 정의와 방법은 <see cref="ScoopRunFinder"/>.
        /// </summary>
        public IReadOnlyList<ScoopRun> ScoopRuns(float minLengthCells)
        {
            if (scoopRunCache == null || !Mathf.Approximately(scoopRunCacheMinLength, minLengthCells))
            {
                scoopRunCache = ScoopRunFinder.Find(this, minLengthCells);
                scoopRunCacheMinLength = minLengthCells;
            }

            return scoopRunCache;
        }

        /// <summary>
        /// <paramref name="from"/>에서 가장 가까운 쪽 끝으로 들어가는 급수 구간. 돌려주는 구간은
        /// 들어가는 끝이 <c>start</c>가 되도록 필요하면 뒤집어 놓았다. 구간이 없으면 false.
        /// </summary>
        public bool TryFindScoopRun(Vector2 from, float minLengthCells, out ScoopRun run)
        {
            run = default;
            IReadOnlyList<ScoopRun> runs = ScoopRuns(minLengthCells);

            float best = float.MaxValue;
            foreach (ScoopRun candidate in runs)
            {
                float toStart = (candidate.start - from).sqrMagnitude;
                float toEnd = (candidate.end - from).sqrMagnitude;

                if (toStart < best) { best = toStart; run = candidate; }
                if (toEnd < best) { best = toEnd; run = candidate.Reversed; }
            }

            return best < float.MaxValue;
        }

        /// <summary>마지막 조회 이후 격자가 바뀌었으면 true를 반환하고 플래그를 내린다.</summary>
        public bool ConsumeDirty()
        {
            if (!dirty) return false;
            dirty = false;
            return true;
        }

        /// <summary>같은 시드로 지형을 다시 만들고 불과 통계를 전부 지운다.</summary>
        /// <summary>
        /// 지형까지 새로 만든다. 게임을 처음 시작하거나 측정 모드를 켤 때만 쓴다.
        /// <b>방화선도 지워진다</b> — 새 지도이므로 남길 근거가 없다.
        /// </summary>
        public void Reset()
        {
            Generate();
            // 지형이 새로 생겼으니 경사 배율을 다시 굽는다. 판이 바뀔 때(ResetForNextFire)는 고도가 그대로라 다시 굽지 않는다 —
            // 예전에는 ResetFireState에 있어 판마다 첫 틱에 40,000셀 × 9방향을 다시 구워 26~29ms 멈췄다(2026-12-11 정산 틱 진단).
            // 배율은 고도와 설정 계수로만 정해지고 계수는 EnsureSlopeFactors가 매 틱 비교한다.
            cachedSlopeCoefficient = float.NaN;
            ClearPrescribedBurns();
            sprinklerMoistureCells = null;

            if (firebreakMask != null)
                System.Array.Clear(firebreakMask, 0, firebreakMask.Length);

            ResetFireState();
        }

        /// <summary>
        /// <b>판이 바뀔 때 쓴다.</b> 지형과 방화선은 그대로 두고 화재 흔적만 지운다.
        ///
        /// 무엇이 남고 무엇이 지워지는지는 <see cref="ResetFireState"/>에 적혀 있다.
        /// </summary>
        public void ResetForNextFire() => ResetFireState();

        /// <summary>
        /// 화재가 남긴 것을 지우고 지도를 다음 판 상태로 되돌린다.
        /// 지형(연료 종류·고도·하천·도로)과 방화선은 건드리지 않는다.
        ///
        /// ── 남는 것 ──────────────────────────────────────────────
        ///   지형 전부 · <b>방화선</b>(플레이어가 판 것. firebreakMask)
        ///
        /// ── 지워지는 것과 그 근거 ────────────────────────────────
        ///   <b>진화 셀</b> 되살아난다. "진화된 셀은 영구히 비가연"은 <b>한 판을
        ///     끝나게 하려고</b> 둔 성질이지 지도를 영구 불모지로 만들자는 것이
        ///     아니다. 판을 넘어 남기면 해가 갈수록 탈 곳이 줄어 뒤로 갈수록
        ///     쉬워진다 — 설계 의도의 반대다.
        ///   <b>연소 흔적</b> 연료가 되돌아온다. 남기면 몇 판 만에 지도에 탈 것이
        ///     없어져 무한 화재가 성립하지 않는다. 실제로 불탄 땅이 몇 해는
        ///     안 타는 것은 맞지만, 그건 <b>연차</b> 축에서 회복 속도와 함께
        ///     다뤄야 할 문제다. 회복 규칙 없이 남기기만 하면 지도가 죽는다.
        ///   <b>지연제·물 띠</b> 0으로 지운다. 지연제는 6게임시간, 물 띠는 45게임분에
        ///     마르는데 판 사이 유예는 그보다 짧을 수 있다. 경과 시간만큼 깎으면
        ///     "얼마나 쉬었나"에 따라 다음 판 조건이 달라져 재현성이 깨진다.
        ///     계절 시계가 들어오면 그때 경과분 감소로 바꿀 자리다.
        ///   수분·열·맞은 물(suppression)·잔불 타이머·화재 번호·비화 계보 — 전부 초기화
        /// </summary>
        private void ResetFireState()
        {
            if (baseFuelAmount != null && baseFuelAmount.Length == cells.Length)
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    bool cut = firebreakMask != null && firebreakMask[i];

                    cells[i].state = CellState.Unburnt;
                    cells[i].fuelAmount = cut ? 0f : baseFuelAmount[i];
                    cells[i].moisture = baseMoistureAt[i];
                    cells[i].heat = 0f;
                    cells[i].burnTimer = 0f;
                    cells[i].suppression = 0f;
                    cells[i].reigniteTimer = 0f;
                    cells[i].fireId = 0;
                    cells[i].fromSpotFire = false;
                    cells[i].ignitionTime = 0f;
                    cells[i].spreadRate = 0f;
                    cells[i].peakIntensity = 0f;
                    cells[i].sprayDampSeconds = 0f;
                    cells[i].retardant = 0f;
                    cells[i].wetBlockSeconds = 0f;
                }
                ApplyPrescribedBurnFuel();
                MaintainSprinklerMoisture();
            }

            HasOrigin = false;
            BurningCount = 0;
            BurntCount = 0;

            // 이 둘은 예전에 빠져 있었다. Tick이 매 틱 다시 세므로 게임에서는
            // 한 틱 만에 덮이지만, 리셋 직후~첫 틱 사이를 읽는 쪽(HUD·렌더러·
            // 벤치)은 지난 판 값을 본다. Probe Report Grace가 "진화 셀 2"로 잡았다.
            SuppressedCount = 0;
            SmoulderingCount = 0;
            SmoulderedCellsTotal = 0;
            ReignitionsTotal = 0;
            WaterHitCellsTotal = 0;
            GradeStepDownsTotal = 0;
            InnerCells = 0;
            InnerCellsMax = 0;
            InnerCellsSum = 0.0;
            InnerSampleTicks = 0;
            InnerNonZeroTicks = 0;
            AssetIgnitedByGround = 0;
            AssetIgnitedBySpotLineage = 0;
            AssetIgnitedBySpotLanding = 0;
            MaxRadiusCells = 0f;
            MaxDownwindCells = 0f;
            MaxUpwindCells = 0f;
            SimClock = 0f;
            TotalIgnitions = 0;
            PerimeterCells = 0;
            ActiveFrontCells = 0;
            PerimeterTotalCells = 0;
            LostCount = 0;
            LostLossWeight = 0f;
            RetardantCells = 0;
            RetardantCellsApplied = 0;
            WetBlockCells = 0;
            WetBlockCellsApplied = 0;
            RetardantHeldCells = 0;
            RetardantTouchedCells = 0;
            RetardantHeatedCells = 0;
            HeatDeliveredTotal = 0.0;
            HeatBlockedByExtremeSpray = 0.0;
            HeatBlockedByOtherSpray = 0.0;

            if (retardantHeldOnce == null || retardantHeldOnce.Length != cells.Length)
                retardantHeldOnce = new bool[cells.Length];
            else
                System.Array.Clear(retardantHeldOnce, 0, retardantHeldOnce.Length);

            if (retardantTouchedOnce == null || retardantTouchedOnce.Length != cells.Length)
                retardantTouchedOnce = new bool[cells.Length];
            else
                System.Array.Clear(retardantTouchedOnce, 0, retardantTouchedOnce.Length);

            if (retardantHeatedOnce == null || retardantHeatedOnce.Length != cells.Length)
                retardantHeatedOnce = new bool[cells.Length];
            else
                System.Array.Clear(retardantHeatedOnce, 0, retardantHeatedOnce.Length);
            WettedCount = 0;
            if (wettedOnce != null) System.Array.Clear(wettedOnce, 0, wettedOnce.Length);
            aerialLog.Clear();

            // 방화선은 마스크에서 다시 센다. 0으로 두면 남겨 놓고도 "판 적 없음"이 된다.
            FirebreakCount = 0;
            if (firebreakMask != null)
                foreach (bool cut in firebreakMask) if (cut) FirebreakCount++;
            smoothedSimSpreadRate = 0f;
            lastMacroLogTime = 0f;
            InstantSpreadSimPerSecond = 0f;
            windowStartTime = 0f;
            windowStartRadius = 0f;
            intensitySamplesLogged = 0;
            SpotFireCount = 0;
            MaxSpotDistanceCells = 0f;
            pendingSpotFires.Clear();
            System.Array.Clear(gradeCounts, 0, gradeCounts.Length);

            MaxUphillCells = 0f;
            MaxDownhillCells = 0f;
            OriginElevation = 0f;
            UphillFrontElevation = 0f;
            DownhillFrontElevation = 0f;
            MaxElevationReached = 0f;
            MinElevationReached = 0f;
            DescentBeyondPeak = 0f;
            peakDistanceSqr = 0f;
            fires.Clear();
            spotOrigins.Clear();
            pendingSpotParent = 0;
            LateralLeftCells = 0f;
            LateralRightCells = 0f;
            dirty = true;
        }

        /// <summary>확산 한 틱. dt는 이 틱이 대표하는 시간(초).</summary>
        /// <summary>
        /// 구간별 누적 시간(틱). 벤치가 어디가 느린지 볼 때만 켠다.
        /// 평소에는 <see cref="ProfileEnabled"/>가 false라 Stopwatch를 안 만진다.
        /// </summary>
        public static bool ProfileEnabled;

        public static readonly System.Diagnostics.Stopwatch ProfInstant = new();
        public static readonly System.Diagnostics.Stopwatch ProfLog = new();
        public static readonly System.Diagnostics.Stopwatch ProfSlope = new();
        public static readonly System.Diagnostics.Stopwatch ProfWind = new();
        public static readonly System.Diagnostics.Stopwatch ProfHeat = new();
        public static readonly System.Diagnostics.Stopwatch ProfStates = new();

        // AdvanceStates 안에서 의심되는 둘. 연소 셀마다 매 틱 부르는 것들이다.
        public static readonly System.Diagnostics.Stopwatch ProfSpot = new();
        public static readonly System.Diagnostics.Stopwatch ProfNeighbour = new();
        public static long ProfSpotCalls, ProfNeighbourCalls;

        // AdvanceStates의 '나머지'를 가지별로 가른다.
        public static readonly System.Diagnostics.Stopwatch ProfUnburnt = new();
        public static long ProfCellVisits, ProfUnburntVisits, ProfInertVisits;

        public static void ProfileReset()
        {
            ProfInstant.Reset(); ProfLog.Reset(); ProfSlope.Reset();
            ProfWind.Reset(); ProfHeat.Reset(); ProfStates.Reset();
            ProfSpot.Reset(); ProfNeighbour.Reset(); ProfUnburnt.Reset();
            ProfSpotCalls = 0; ProfNeighbourCalls = 0;
            ProfCellVisits = 0; ProfUnburntVisits = 0; ProfInertVisits = 0;
        }

        public void Tick(float dt)
        {
            using var frameSample = Bushfire.Diagnostics.FrameProfile.GridForThread.Auto();
            SimClock += dt;

            // 계측을 켜도 <호출 순서가 하나>여야 한다. 예전에는 프로파일용
            // 분기를 따로 두었다가 CacheSpotFireGate를 거기에만 빠뜨렸다.
            // 그러면 프로파일 중에만 비화가 통째로 꺼져 판이 작아지고,
            // 그 수치로 "TrySpotFire 0회"를 읽게 된다 — 계기가 대상을 바꾼 것이다.
            bool profile = ProfileEnabled;

            if (profile) ProfInstant.Start();
            UpdateInstantSpread();
            if (profile) ProfInstant.Stop();

            if (profile) ProfLog.Start();
            LogMacroSpread();
            if (profile) ProfLog.Stop();

            if (profile) ProfSlope.Start();
            EnsureSlopeFactors();  // 계수가 바뀌었을 때만 다시 굽는다
            if (profile) ProfSlope.Stop();

            if (profile) ProfWind.Start();
            UpdateWindFactors();   // 매 틱 다시 읽으므로 Play 중 인스펙터 변경이 바로 먹는다
            if (profile) ProfWind.Stop();

            retardantDamp = config.RetardantHeatDampFactor;  // 확산 패스에서 셀마다 읽지 않게
            CacheSpotFireGate();

            if (profile) ProfHeat.Start();
            AccumulateHeat(dt);
            if (profile) ProfHeat.Stop();

            if (profile) ProfStates.Start();
            AdvanceStates(dt);
            if (profile) ProfStates.Stop();
            MaintainSprinklerMoisture();

            dirty = true;
        }

        // ── 비화 관문 ───────────────────────────────────────────────
        //
        // TrySpotFire는 연소 셀마다 매 틱 불린다 — 실측 한 판에 1억 260만 회,
        // 판 전체 시간의 35.7%였다. 그중 대부분이 <틱 안에서 안 변하는> 조건을
        // 다시 계산하는 데 쓰였다. 특히 EffectiveWindSpeed는
        // config.WindDiurnalFactorAt(HourOfDay)를 부르고 HourOfDay는 SimClock에서
        // 나오는데, SimClock은 Tick 맨 위에서 한 번만 증가한다.
        //
        // 셋 다 <난수를 뽑기 전에> 반환하던 자리라 관문으로 빼도 난수 흐름이
        // 바뀌지 않는다. 그것이 결과 동일성의 근거다.
        private bool spotGateOpen;
        private float spotMinIntensity;

        private void CacheSpotFireGate()
        {
            spotGateOpen = !MeasurementMode
                           && SpotFiresAllowed
                           && config.SpotFireEnabled
                           && EffectiveWindSpeed >= config.SpotFireMinWindSpeed;

            spotMinIntensity = config.SpotFireMinIntensity;
        }

        /// <summary>
        /// 셀마다 8방향의 경사 배율을 구워 둔다. 배율 = exp(k × 이웃까지의 경사각).
        /// 오르막이면 각도가 양수라 배율이 1을 넘고, 내리막이면 1 미만이 된다.
        /// </summary>
        private void EnsureSlopeFactors()
        {
            // 측정 모드는 평지 취급. 고도가 0이라 어차피 1이지만 명시해 둔다.
            float coefficient = MeasurementMode ? 0f : config.SlopeCoefficient;
            float min = config.SlopeMultiplierMin;
            float max = config.SlopeMultiplierMax;

            if (slopeFactors != null &&
                Mathf.Approximately(coefficient, cachedSlopeCoefficient) &&
                Mathf.Approximately(min, cachedSlopeMin) &&
                Mathf.Approximately(max, cachedSlopeMax)) return;

            cachedSlopeCoefficient = coefficient;
            cachedSlopeMin = min;
            cachedSlopeMax = max;
            slopeFactors ??= new float[Width * Height * 9];

            float cellSize = config.CellSizeMeters;

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int i = y * Width + x;
                    float here = cells[i].elevation;

                    for (int oy = -1; oy <= 1; oy++)
                    {
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            int slot = i * 9 + (oy + 1) * 3 + (ox + 1);
                            int nx = x + ox, ny = y + oy;

                            if ((ox == 0 && oy == 0) || !InBounds(nx, ny))
                            {
                                slopeFactors[slot] = 1f;
                                continue;
                            }

                            float rise = cells[ny * Width + nx].elevation - here;
                            float run = ((ox != 0 && oy != 0) ? 1.41421f : 1f) * cellSize;
                            float degrees = Mathf.Atan2(rise, run) * Mathf.Rad2Deg;

                            slopeFactors[slot] =
                                Mathf.Clamp(Mathf.Exp(coefficient * degrees), min, max);
                        }
                    }
                }
            }
        }

        /// <summary>그 셀이 속한 화재의 화선 수를 하나 올린다.</summary>
        private void AddFireFront(int index)
        {
            int id = cells[index].fireId;
            if (id <= 0 || id > fires.Count) return;

            fires[id - 1].ActiveFrontCells++;
        }

        /// <summary>
        /// 화재별 통제 완료 판정.
        ///
        /// 격자 전체의 <see cref="ActiveFrontCells"/>는 동시 발화가 여러 건이면
        /// 합계라 개별 화재가 끝났는지 알려주지 못한다. 그래서 셀의 화재 번호로
        /// 나눠 센 값을 쓴다. 정의는 같다 — 그 화재에서 <b>더 번질 수 있는 자리가
        /// 하나도 없으면</b> 통제 완료다.
        ///
        /// 떨림 유예는 넣지 않았다. 실측에서 5시드 전부 화선이 0이 됐다가
        /// 되살아난 적이 <b>한 번도</b> 없었다(Probe Control Gap). 구조적으로도
        /// 진화 셀은 영구 비가연, 소진 셀은 연료 0이라 되살아날 자리가 없다.
        /// </summary>
        private void UpdateFireControl()
        {
            for (int f = 0; f < fires.Count; f++)
            {
                FireRecord fire = fires[f];

                if (fire.ActiveFrontCells > 0)
                {
                    fire.EverBurned = true;
                    continue;
                }

                // 착화 첫 틱은 아직 화선이 안 잡혀 0일 수 있다. 한 번이라도
                // 탄 뒤에만 통제로 인정한다.
                if (!fire.EverBurned || fire.Controlled) continue;

                fire.Controlled = true;
                fire.ControlledAt = SimClock;
            }
        }

        /// <summary>해당 셀에서 가장 가파르게 올라가는 방향(단위 벡터).</summary>
        private Vector2 UphillDirectionAt(int x, int y)
        {
            float left = cells[Mathf.Max(0, x - 1) + y * Width].elevation;
            float right = cells[Mathf.Min(Width - 1, x + 1) + y * Width].elevation;
            float down = cells[x + Mathf.Max(0, y - 1) * Width].elevation;
            float up = cells[x + Mathf.Min(Height - 1, y + 1) * Width].elevation;

            var gradient = new Vector2(right - left, up - down);
            return gradient.sqrMagnitude < 0.0001f ? Vector2.up : gradient.normalized;
        }

        /// <summary>
        /// 이웃 8방향 각각의 바람 배율을 계산한다.
        ///
        /// 배율은 타원의 극좌표 반지름이다:  r(θ) = 1 / √( (cosθ/a)² + (sinθ/b)² )
        /// a = 풍하(또는 풍상) 배율, b = 측면 배율, θ = 풍향과 이웃 방향의 각.
        /// 풍하 쪽과 풍상 쪽에 서로 다른 장축을 쓰므로 반타원 두 개를 이어붙인 달걀 모양이 된다.
        ///
        /// 내적을 지수로 감쇠시키는 방법도 검토했지만, 8이웃 격자에서 대각선 이웃을
        /// 충분히 죽이려면 지수가 8 이상 필요했고 그러면 풍향이 22.5° 같은 각도일 때
        /// 확산 속도가 뚝 떨어지는 각도 의존 아티팩트가 생긴다.
        /// 타원식은 대각선 감쇠가 자연스럽게 나오면서 모든 각도에서 매끄럽다.
        /// </summary>
        private void UpdateWindFactors()
        {
            windDirection = config.WindDirection;

            // 측정 모드에서는 바람을 끈다. 방향마다 속도가 다르면 단일 숫자로 비교할 수 없다.
            float anisotropy = MeasurementMode ? 0f : EffectiveWindAnisotropy01;
            float downwind = Mathf.Max(0.0001f, config.WindDownwindMultiplier);
            float crosswind = Mathf.Max(0.0001f, config.WindCrosswindMultiplier);
            float upwind = Mathf.Max(0.0001f, config.WindUpwindMultiplier);

            for (int oy = -1; oy <= 1; oy++)
            {
                for (int ox = -1; ox <= 1; ox++)
                {
                    int index = (oy + 1) * 3 + (ox + 1);
                    if (ox == 0 && oy == 0) { windFactors[index] = 0f; continue; }

                    Vector2 direction = new Vector2(ox, oy).normalized;

                    // 풍향축 성분(along)과 그에 수직인 성분(across). 단위벡터라 along²+across²=1.
                    float along = Vector2.Dot(direction, windDirection);
                    float across = direction.x * -windDirection.y + direction.y * windDirection.x;

                    float lengthAxis = along >= 0f ? downwind : upwind;
                    float a = along / lengthAxis;
                    float b = across / crosswind;
                    float factor = 1f / Mathf.Sqrt(a * a + b * b);

                    // 세기 0이면 배율 1.0 — 바람 없던 때와 완전히 동일한 대칭 확산.
                    // 배율은 곱셈 값이므로 선형이 아니라 거듭제곱으로 보간해야
                    // 풍하/측면 '비율'이 세기에 따라 매끄럽게 자란다.
                    windFactors[index] = Mathf.Pow(factor, anisotropy);
                }
            }
        }

        /// <summary>플레이어의 강제 착화. 착화 불가·이미 탄 셀이면 false.</summary>
        public bool TryIgnite(int x, int y)
        {
            if (!InBounds(x, y)) return false;

            int i = y * Width + x;
            if (cells[i].state != CellState.Unburnt) return false;
            if (!IsCellFlammable(cells[i])) return false;

            // 건물 칸은 건물 화재가 맡는다(비화 착지 · 직접 착화). 격자 칸으로는 안 태운다.
            if (Buildings != null && Buildings.IgniteFromWildfire(i)) return false;

            cells[i].heat = cells[i].fuel.IgnitionEnergy;
            cells[i].state = CellState.Igniting;
            RecordIgnition(x, y, i);

            if (!HasOrigin)
            {
                originX = x;
                originY = y;
                uphillDirection = UphillDirectionAt(x, y);
                OriginElevation = cells[i].elevation;
                UphillFrontElevation = OriginElevation;
                DownhillFrontElevation = OriginElevation;
                MaxElevationReached = OriginElevation;
                MinElevationReached = OriginElevation;
                peakDistanceSqr = 0f;
                DescentBeyondPeak = 0f;
                HasOrigin = true;
            }

            dirty = true;
            return true;
        }

        // ── 패스 1: 연소중인 셀이 이웃 8칸에 열을 전달 ──────────────────
        // 상태는 읽기만 하고 열만 쓰므로 순회 순서에 따른 편향이 없다.
        private void AccumulateHeat(float dt)
        {
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int i = y * Width + x;
                    bool smouldering = cells[i].state == CellState.Smouldering;
                    if (cells[i].state != CellState.Burning && !smouldering) continue;

                    // 잔불은 열을 거의 안 뿜는다. 그래서 옆으로 잘 안 번진다.
                    float outputScale = smouldering ? config.SmoulderHeatFraction : 1f;

                    // 살수 중이면 이웃으로 가는 열이 줄어든다. 쌓인 물로 강도가 내려간 몫(아래 강도 비율)과는
                    // 별개라 큰 불도 물줄기가 닿는 동안은 확산이 눌린다.
                    // 타이머는 매 틱 갱신되므로 물을 끊으면 곧바로 원래 출력으로 돌아간다.
                    //
                    // 계기: 감쇠가 막은 열 = 전달된 열 × (1/계수 − 1). 열원이 극한이면 따로 센다.
                    // emitted 식은 안 건드린다 — 계기가 결과를 바꾸면 그 수치는 못 쓴다.
                    float blockedPerDelivered = 0f;
                    bool sourceExtreme = false;
                    if (cells[i].sprayDampSeconds > 0f)
                    {
                        cells[i].sprayDampSeconds -= dt;
                        float damp = config.SprayHeatDampFactor;
                        outputScale *= damp;
                        if (damp > 0f && damp < 1f)
                        {
                            blockedPerDelivered = 1f / damp - 1f;
                            sourceExtreme = config.GradeOf(CurrentIntensity(cells[i])) == FireIntensityGrade.Extreme;
                        }
                    }

                    // 물로 강도가 내려간 셀은 그만큼 덜 뿜는다 — 등급만 내려가고 번지는 힘은 그대로이면
                    // 물이 화면 색만 바꾼 것이다. 내려간 강도 ÷ 자연 강도가 곧 남은 출력 비율이다.
                    // 물을 안 맞은 셀(suppression 0)은 이 가지를 안 타서 옛 결과와 비트까지 같다.
                    if (cells[i].suppression > 0f)
                    {
                        float natural = NaturalIntensity(cells[i]);
                        if (natural > 0f)
                            outputScale *= Mathf.Clamp01(CurrentIntensity(cells[i]) / natural);
                    }

                    // 열전달량 = 기본계수 × 강도곡선 × 바람계수 × 경사계수 × 연료계수 × (1 - 수분/100)
                    // 강도곡선: 착화 직후가 최대. 오래 탄 셀은 열원 역할이 거의 없어져
                    // 활성 화선이 얇아진다.
                    float progress = 1f - Mathf.Clamp01(cells[i].burnTimer / cells[i].fuel.BurnSeconds);
                    float output = config.BurnIntensityAt(progress);
                    float emitted =
                        config.BaseHeatTransfer * cells[i].fuel.Intensity * output * outputScale * dt;

                    for (int oy = -1; oy <= 1; oy++)
                    {
                        int ny = y + oy;
                        if (ny < 0 || ny >= Height) continue;

                        for (int ox = -1; ox <= 1; ox++)
                        {
                            if (ox == 0 && oy == 0) continue;
                            int nx = x + ox;
                            if (nx < 0 || nx >= Width) continue;

                            int n = ny * Width + nx;
                            if (cells[n].state != CellState.Unburnt) continue;
                            if (!IsCellFlammable(cells[n])) continue;

                            int direction = (oy + 1) * 3 + (ox + 1);
                            float distance = (ox != 0 && oy != 0) ? config.DiagonalFactor : 1f;
                            float wind = windFactors[direction];
                            float slope = slopeFactors[i * 9 + direction];
                            float moisture = Mathf.Clamp01(1f - cells[n].moisture * 0.01f);

                            // 지연제는 코팅이라 들어오는 열을 함께 깎는다.
                            // 임계만 올리면 시간이 해결해 버려 띠가 지연에 그친다.
                            float coat = cells[n].retardant > 0f
                                ? Mathf.Clamp01(1f - retardantDamp * cells[n].retardant)
                                : 1f;

                            float delivered = emitted * distance * wind * slope * moisture * coat;
                            cells[n].heat += delivered;

                            HeatDeliveredTotal += delivered;
                            if (blockedPerDelivered > 0f)
                            {
                                if (sourceExtreme) HeatBlockedByExtremeSpray += delivered * blockedPerDelivered;
                                else HeatBlockedByOtherSpray += delivered * blockedPerDelivered;
                            }
                        }
                    }
                }
            }
        }

        // ── 패스 2: 상태 전이 (한 틱에 한 단계씩만) + 통계 집계 ──────────
        private void AdvanceStates(float dt)
        {
            float blockConcentration = config.RetardantBlockConcentration;
            int retardantCount = 0;
            int wetBlockCount = 0;
            int heldCount = 0;
            int touchedCount = 0;
            int heatedCount = 0;
            // 화재별 화선은 매 틱 처음부터 다시 센다. ActiveFrontCells가 격자 전체
            // 값이라 그것만으로는 "이 화재가 끝났나"를 알 수 없기 때문이다.
            for (int f = 0; f < fires.Count; f++) fires[f].ActiveFrontCells = 0;

            int burning = 0;
            int burnt = 0;
            int suppressed = 0;
            int smouldering = 0;
            int perimeter = 0;
            int front = 0;
            int inner = 0;
            int boundary = 0;
            float burningSumX = 0f, burningSumY = 0f; int burningSamples = 0;
            float touchedSumX = 0f, touchedSumY = 0f; int touchedSamples = 0;
            int unburntFlammable = 0;
            int lost = 0;
            float lostLossWeight = 0f;
            float maxRadiusSqr = 0f;
            float maxDownwind = 0f;
            float maxUpwind = 0f;
            float maxUphill = 0f;
            float maxDownhill = 0f;
            float uphillFrontElevation = OriginElevation;
            float downhillFrontElevation = OriginElevation;

            float maxElevation = OriginElevation;
            float minElevation = OriginElevation;
            float minBeyondPeak = float.MaxValue;
            float newPeakDistanceSqr = 0f;
            float maxLateralLeft = 0f;
            float maxLateralRight = 0f;
            float dissipation = config.HeatDissipationRate;
            float baseMoisture = config.DefaultMoisture;
            float moistureDecay = config.WetMoistureDecayPerSecond;

            System.Array.Clear(gradeCounts, 0, gradeCounts.Length);

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int i = y * Width + x;
                    // Alias the existing array element: no copied state and no changed visit order.
                    ref Cell cell = ref cells[i];
                    FuelType fuel = cell.fuel;
                    if (fuel == null) continue;

                    if (ProfileEnabled) ProfCellVisits++;

                    switch (cell.state)
                    {
                        case CellState.Unburnt:
                            // ── 아무것도 안 바뀔 셀은 건너뛴다 ──────────────
                            //
                            // 실측: 한 판에 셀 방문 4억 8,212만 회 중 3억 7,051만
                            // (76.9%)이 여기 해당했다. 지도 대부분은 불이 닿은 적도
                            // 없는 채로 매 틱 훑히고 있었다.
                            //
                            // 아래 넷이면 이 가지의 모든 분기가 no-op이다.
                            //   열 0        → 냉각이 뺄 것이 없다(heat > 0 조건)
                            //   수분 = 기본  → 건조가 뺄 것이 없다(moisture > base 조건)
                            //   지연제 0     → 봉인도 held 집계도 안 걸린다
                            //   물 띠 0      → 봉인 없음
                            // 착화 임계가 양수인 것도 확인한다 — 0이면 열 0으로도
                            // 붙어야 하므로 건너뛰면 결과가 달라진다.
                            //
                            // 집계 스위치는 이 아래 따로 있으므로 지켜낸 땅 계산에는
                            // 영향이 없다. break는 이 전이 스위치만 빠져나간다.
                            if (cell.heat <= 0f && cell.moisture <= baseMoisture
                                && cell.retardant <= 0f && cell.wetBlockSeconds <= 0f
                                && fuel.IgnitionEnergy > 0f)
                            {
                                if (ProfileEnabled) ProfInertVisits++;
                                break;
                            }

                            if (ProfileEnabled) ProfUnburntVisits++;

                            // 뉴턴 냉각. 이게 없으면 아무리 느린 유입도 결국 임계치에 닿아
                            // 옆구리가 계속 번지고 화선이 두꺼워진다.
                            if (dissipation > 0f && cell.heat > 0f)
                                cell.heat -= cell.heat * dissipation * dt;

                            // 예방 살수로 올라간 수분은 시간이 지나면 마른다.
                            if (cell.moisture > baseMoisture)
                            {
                                float localFloor = sprinklerMoistureCells != null &&
                                    System.Array.BinarySearch(sprinklerMoistureCells, i) >= 0
                                    ? Mathf.Max(baseMoisture, config.SprinklerMoistureFloor) : baseMoisture;
                                cell.moisture = Mathf.Max(
                                    localFloor, cell.moisture - moistureDecay * dt);
                            }

                            // 농도가 충분하면 아예 안 붙는다 — 하늘에서 그은 방화선.
                            // 물 띠(LAT)도 같은 축이다. 마르기 전까지만 막는다.
                            bool sealed_ = (blockConcentration > 0f
                                            && cell.retardant >= blockConcentration)
                                           || cell.wetBlockSeconds > 0f;

                            // 건물 칸(도시 화재) — 타는 이웃에게서 열을 조금이라도 받았다 = 산불이 닿았다. 문턱을 안 기다리고 건물에 넘긴다.
                            // 칸은 안 태우고 열은 비운다. 벤치 · 숲 지도는 Buildings가 없어 이 줄을 안 지난다.
                            if (Buildings != null && !sealed_ && cell.heat > 0f && IsCellFlammable(cell) && Buildings.IgniteFromWildfire(i))
                                cell.heat = 0f;
                            else if (!sealed_ && IsCellFlammable(cell)
                                && cell.heat >= IgnitionEnergyOf(cell))
                            {
                                cell.state = CellState.Igniting;
                                RecordIgnition(x, y, i);
                            }
                            else if (cell.retardant > 0f && cell.fuel != null
                                     && IsCellFlammable(cell)
                                     && cell.heat >= cell.fuel.IgnitionEnergy)
                            {
                                // 지연제가 아니었으면 지금 붙었을 셀이다.
                                // 할당은 여기서 한다 — Reset()에만 두면 벤치처럼
                                // 새로 만들기만 하는 경로에서 배열이 없어 계기가 죽는다.
                                retardantHeldOnce ??= new bool[cells.Length];
                                if (!retardantHeldOnce[i])
                                {
                                    retardantHeldOnce[i] = true;
                                    heldCount++;
                                }
                            }

                            // 후보 지표 둘. 상태를 안 바꾸고 세기만 한다.
                            if (cell.retardant > 0f && cell.fuel != null)
                            {
                                retardantHeatedOnce ??= new bool[cells.Length];
                                if (!retardantHeatedOnce[i]
                                    && cell.heat >= cell.fuel.IgnitionEnergy * 0.5f)
                                {
                                    retardantHeatedOnce[i] = true;
                                    heatedCount++;
                                }

                                retardantTouchedOnce ??= new bool[cells.Length];
                                if (!retardantTouchedOnce[i] && HasBurningNeighbour(x, y))
                                {
                                    retardantTouchedOnce[i] = true;
                                    touchedCount++;
                                }
                            }

                            break;

                        case CellState.Igniting:
                            cell.state = CellState.Burning;
                            cell.burnTimer = fuel.BurnSeconds;
                            break;

                        case CellState.Burning:
                            cell.burnTimer -= dt;
                            cell.fuelAmount = Mathf.Max(
                                0f, cell.fuelAmount - fuel.FuelAmount * dt / fuel.BurnSeconds);

                            if (cell.burnTimer <= 0f)
                            {
                                cell.state = CellState.Burnt;
                                cell.fuelAmount = 0f;
                            }
                            else if (cell.suppression > 0f &&
                                     cell.suppression >= config.LadderUnitsFor(NaturalIntensity(cell)))
                            {
                                // 이미 쌓인 물이 사다리 바닥까지 닿았다. 물이 안 와도 불이 스스로 약해지면
                                // 필요한 물이 줄어 마지막 칸을 대신 채운다 — 강도 0인 채 타는 셀을 안 남긴다.
                                ExtinguishCell(i);
                            }
                            break;

                        case CellState.Smouldering:
                            // 잔불도 연료를 갉아먹는다. 다 타면 그냥 소진.
                            cell.burnTimer -= dt * config.SmoulderHeatFraction;
                            if (cell.burnTimer <= 0f)
                            {
                                cell.state = CellState.Burnt;
                                cell.fuelAmount = 0f;
                                break;
                            }

                            // 방치하면 되살아난다. 진행도를 잃으므로 처음부터 다시 꺼야 한다.
                            cell.reigniteTimer -= dt;
                            if (cell.reigniteTimer <= 0f)
                            {
                                cell.state = CellState.Burning;
                                cell.suppression = 0f;
                                ReignitionsTotal++;
                            }
                            break;
                    }

                    // 물 띠는 마른다. 지연제와 달리 몇십 분이면 끝난다.
                    if (cell.wetBlockSeconds > 0f)
                    {
                        cell.wetBlockSeconds -= dt;
                        if (cell.wetBlockSeconds < 0f) cell.wetBlockSeconds = 0f;
                        else wetBlockCount++;
                    }

                    // 지연제는 시간이 지나며 약해진다. 물이 마르는 것과 같다.
                    if (cell.retardant > 0f)
                    {
                        cell.retardant -= dt / config.RetardantSimSeconds;
                        if (cell.retardant <= 0f) cell.retardant = 0f;
                        else retardantCount++;
                    }

                    // 전이 후 상태로 집계한다.
                    switch (cell.state)
                    {
                        case CellState.Igniting:
                        case CellState.Burning:
                            burning++;
                            float intensity = CurrentIntensity(cell);
                            gradeCounts[(int)config.GradeOf(intensity)]++;
                            bool touchesUnburnt;

                            if (ProfileEnabled)
                            {
                                ProfNeighbour.Start();
                                touchesUnburnt = HasUnburntNeighbour(x, y);
                                ProfNeighbour.Stop();
                                ProfNeighbourCalls++;
                            }
                            else
                            {
                                touchesUnburnt = HasUnburntNeighbour(x, y);
                            }

                            if (!touchesUnburnt) inner++;

                            if (touchesUnburnt)
                            {
                                perimeter++;
                                front++;
                                AddFireFront(i);
                            }

                            if (spotGateOpen)
                            {
                                if (ProfileEnabled)
                                {
                                    ProfSpot.Start();
                                    TrySpotFire(x, y, i, dt, intensity);
                                    ProfSpot.Stop();
                                    ProfSpotCalls++;
                                }
                                else
                                {
                                    TrySpotFire(x, y, i, dt, intensity);
                                }
                            }
                            AddLoss(i, ref lost, ref lostLossWeight);
                            break;
                        case CellState.Smouldering:
                            smouldering++;
                            // 잔불도 미착화 가연지에 닿아 있으면 되살아나 번질 수 있다.
                            // 화선에는 넣지 않는다 — 지금 번지는 중은 아니므로.
                            if (HasUnburntNeighbour(x, y)) { front++; AddFireFront(i); }
                            else inner++;
                            AddLoss(i, ref lost, ref lostLossWeight);
                            break;
                        case CellState.Suppressed: suppressed++; break;
                        case CellState.Burnt:
                            burnt++;
                            AddLoss(i, ref lost, ref lostLossWeight);
                            break;
                        default:
                            // 미착화. 지켜낸 땅으로 세고, 반경 계산 대상에서는 뺀다.
                            if (IsCellFlammable(cell)) unburntFlammable++;
                            continue;
                    }

                    if (HasUnburntNeighbourAny(x, y)) boundary++;

                    touchedSumX += x; touchedSumY += y; touchedSamples++;
                    if (cell.state is CellState.Igniting or CellState.Burning)
                    {
                        burningSumX += x; burningSumY += y; burningSamples++;
                    }

                    if (!HasOrigin) continue;
                    float dx = x - originX;
                    float dy = y - originY;

                    // 비화 계보는 확산 속도와 무관하므로 반경에서 제외한다.
                    float radiusSqr = dx * dx + dy * dy;
                    if (!cell.fromSpotFire && radiusSqr > maxRadiusSqr) maxRadiusSqr = radiusSqr;

                    // 착화점에서의 변위를 풍향축에 투영한다. 양수면 풍하, 음수면 풍상.
                    float along = dx * windDirection.x + dy * windDirection.y;
                    if (along > maxDownwind) maxDownwind = along;
                    if (-along > maxUpwind) maxUpwind = -along;

                    // 풍향에 수직인 성분. 좌우를 따로 재야 폭이 정확하다.
                    float across = dx * -windDirection.y + dy * windDirection.x;
                    if (across > maxLateralRight) maxLateralRight = across;
                    if (-across > maxLateralLeft) maxLateralLeft = -across;

                    // 고도 지표. 비율만 보면 "내리막이 0이라 비율이 커진" 경우를 구분할 수 없다.
                    float elevation = cell.elevation;
                    if (elevation > maxElevation)
                    {
                        maxElevation = elevation;
                        newPeakDistanceSqr = radiusSqr;
                    }
                    if (elevation < minElevation) minElevation = elevation;

                    // 최고점보다 멀리 간 셀이 낮으면 능선을 넘어 반대 사면으로 내려간 것이다.
                    // 최고점 거리는 직전 틱 값을 쓴다 — 매 틱 갱신되므로 곧 수렴한다.
                    if (radiusSqr > peakDistanceSqr && elevation < minBeyondPeak)
                        minBeyondPeak = elevation;

                    // 착화점 기준 오르막축 투영. 바람과 같은 방식이다.
                    // 최원거리 셀의 고도도 같이 잡아 둔다 — 부호가 뒤집혔는지 숫자로 보려는 것.
                    float alongSlope = dx * uphillDirection.x + dy * uphillDirection.y;
                    if (alongSlope > maxUphill)
                    {
                        maxUphill = alongSlope;
                        uphillFrontElevation = cell.elevation;
                    }
                    if (-alongSlope > maxDownhill)
                    {
                        maxDownhill = -alongSlope;
                        downhillFrontElevation = cell.elevation;
                    }
                }
            }

            UpdateFireControl();

            BurningCount = burning;
            BurntCount = burnt;
            SuppressedCount = suppressed;
            SmoulderingCount = smouldering;
            PerimeterCells = perimeter;
            ActiveFrontCells = front;

            InnerCells = inner;
            InnerCellsMax = Mathf.Max(InnerCellsMax, inner);
            InnerCellsSum += inner;
            InnerSampleTicks++;
            if (inner > 0) InnerNonZeroTicks++;
            RetardantCells = retardantCount;
            WetBlockCells = wetBlockCount;
            RetardantHeldCells += heldCount;
            RetardantTouchedCells += touchedCount;
            RetardantHeatedCells += heatedCount;
            PerimeterTotalCells = boundary;

            if (burningSamples > 0)
                BurningCentroid = new Vector2(burningSumX / burningSamples,
                                              burningSumY / burningSamples);
            if (touchedSamples > 0)
                AffectedCentroid = new Vector2(touchedSumX / touchedSamples,
                                               touchedSumY / touchedSamples);

            Vector2 heading = BurningCentroid - AffectedCentroid;
            // 초기에는 몸통과 머리가 겹쳐 방향이 흔들린다. 그때는 바람을 쓴다.
            SpreadDirection = heading.sqrMagnitude > 0.25f
                ? heading.normalized
                : config.WindDirection.normalized;
            UnburntFlammableCount = unburntFlammable;
            LostCount = lost;
            LostLossWeight = lostLossWeight;
            MaxRadiusCells = Mathf.Sqrt(maxRadiusSqr);   // 제곱근은 틱당 한 번만
            MaxDownwindCells = maxDownwind;
            MaxUpwindCells = maxUpwind;
            MaxUphillCells = maxUphill;
            MaxDownhillCells = maxDownhill;
            UphillFrontElevation = uphillFrontElevation;
            DownhillFrontElevation = downhillFrontElevation;

            MaxElevationReached = maxElevation;
            MinElevationReached = minElevation;
            peakDistanceSqr = newPeakDistanceSqr;
            DescentBeyondPeak = minBeyondPeak < float.MaxValue
                ? Mathf.Max(0f, maxElevation - minBeyondPeak)
                : 0f;
            LateralLeftCells = maxLateralLeft;
            LateralRightCells = maxLateralRight;
        }

        // ── 초기 지형 생성 ──────────────────────────────────────────
        // 순서가 곧 우선순위다. 나중에 찍는 것이 앞의 것을 덮어쓴다.
        //   기본 연료 → 숲 덩어리 → 하천 → 도로
        // 도로를 마지막에 두어 숲과 하천을 가로지르게 한다(다리 취급).
        private void Generate()
        {
            scoopRunCache = null;   // 수면이 바뀐다 — 스쿠퍼 급수 구간을 다시 구해야 한다
            longestStraightWaterCache = -1f;
            var rng = new System.Random(config.Seed);

            // 측정 모드는 단일 연료 평지다. 지형이 매번 다르면 값을 비교할 수 없다.
            // 측정 모드도 스냅숏을 남겨야 한다. 안 그러면 baseFuelAmount가 비어
            // ResetFireState가 셀을 하나도 안 되돌린다 — 조용히 아무 일도 안 난다.
            if (MeasurementMode) { GenerateUniformField(); SnapshotBaseline(); return; }

            // 도시 지도(게임) — 숲 규칙 바탕 위에 도시를 찍는다(FireGrid.City.cs). 숲 지도는 아래 그대로다.
            City = null;
            if (Kind == MapKind.City) { GenerateCity(rng); SnapshotBaseline(); return; }

            if (!GenerateBaseFuel(rng)) return;   // 셀을 초기화하므로 고도보다 먼저다
            GenerateElevation(rng);
            ComputeSlopes();
            StampForestPatches(rng);
            StampRiver(rng);
            StampRoads(rng);
            StampVillages(rng);   // 도로 뒤다 — 길을 보고 자리를 고르고, 숲에 안 덮인다

            SnapshotBaseline();
        }

        /// <summary>지형이 만들어진 직후의 연료량·수분을 기억해 둔다.</summary>
        private void SnapshotBaseline()
        {
            if (baseFuelAmount == null || baseFuelAmount.Length != cells.Length)
            {
                baseFuelAmount = new float[cells.Length];
                baseMoistureAt = new float[cells.Length];
            }

            for (int i = 0; i < cells.Length; i++)
            {
                baseFuelAmount[i] = cells[i].fuelAmount;
                baseMoistureAt[i] = cells[i].moisture;
            }
        }

        /// <summary>측정용 균질 지형. 연료 하나, 고도 0, 도로·하천 없음.</summary>
        private void GenerateUniformField()
        {
            FuelType fuel = config.MeasurementFuel;
            if (fuel == null)
            {
                Debug.LogError("[FireGrid] SimConfig의 Measurement Fuel이 비어 있다.");
                return;
            }

            for (int i = 0; i < cells.Length; i++)
            {
                cells[i] = default;
                cells[i].fuel = fuel;
                cells[i].fuelAmount = fuel.FuelAmount;
                cells[i].moisture = config.DefaultMoisture;
            }
        }

        private bool GenerateBaseFuel(System.Random rng)
        {
            FuelBand[] bands = config.FuelBands;
            if (bands == null || bands.Length == 0)
            {
                Debug.LogError("[FireGrid] SimConfig의 Fuel Bands가 비어 있다. 맵을 만들 수 없다.");
                return false;
            }

            // 가중치 누적 테이블. 노이즈 값 0~1을 이 구간에 떨어뜨려 연료를 고른다.
            float[] cumulative = new float[bands.Length];
            float total = 0f;
            for (int b = 0; b < bands.Length; b++)
            {
                total += Mathf.Max(0f, bands[b].weight);
                cumulative[b] = total;
            }
            if (total <= 0f)
            {
                Debug.LogError("[FireGrid] Fuel Bands의 가중치 합이 0이다.");
                return false;
            }

            float offsetX = (float)rng.NextDouble() * 10000f;
            float offsetY = (float)rng.NextDouble() * 10000f;
            float scale = config.TerrainNoiseScale;

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    float noise = Mathf.Clamp01(
                        Mathf.PerlinNoise(offsetX + x * scale, offsetY + y * scale));

                    FuelType picked = bands[bands.Length - 1].fuel;
                    float target = noise * total;
                    for (int b = 0; b < bands.Length; b++)
                    {
                        if (target <= cumulative[b]) { picked = bands[b].fuel; break; }
                    }

                    int i = y * Width + x;
                    cells[i] = default;                 // 이전 화재 흔적까지 한 번에 지운다
                    cells[i].fuel = picked;
                    cells[i].fuelAmount = picked != null ? picked.FuelAmount : 0f;
                    cells[i].moisture = config.DefaultMoisture;
                }
            }

            return true;
        }

        /// <summary>
        /// 고도장. 여러 옥타브를 겹쳐서 큰 산세 위에 잔주름을 얹는다.
        /// 능선형 옵션을 켜면 마루가 날카로워져 완만한 구릉 대신 능선-계곡 구조가 나온다.
        /// </summary>
        private void GenerateElevation(System.Random rng)
        {
            float offsetX = (float)rng.NextDouble() * 10000f;
            float offsetY = (float)rng.NextDouble() * 10000f;
            float scale = config.ElevationNoiseScale;

            float min = float.MaxValue, max = float.MinValue;

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    float raw = FractalNoise(offsetX + x * scale, offsetY + y * scale);
                    cells[y * Width + x].elevation = raw;

                    if (raw < min) min = raw;
                    if (raw > max) max = raw;
                }
            }

            // 실제 분포에 맞춰 정규화한다. 능선형 노이즈는 값이 한쪽에 몰려서
            // 그냥 곱하면 설정한 기복이 나오지 않는다.
            float span = Mathf.Max(0.0001f, max - min);
            float maxHeight = config.ElevationMaxMeters;

            for (int i = 0; i < cells.Length; i++)
                cells[i].elevation = (cells[i].elevation - min) / span * maxHeight;
        }

        private float FractalNoise(float x, float y)
        {
            int octaves = config.ElevationOctaves;
            float persistence = config.ElevationPersistence;
            float lacunarity = config.ElevationLacunarity;
            bool ridged = config.ElevationRidged;

            float sum = 0f, amplitude = 1f, frequency = 1f, total = 0f;

            for (int octave = 0; octave < octaves; octave++)
            {
                float noise = Mathf.PerlinNoise(x * frequency, y * frequency);

                // |2n-1|을 뒤집으면 n=0.5 지점이 마루가 되어 능선이 선명해진다.
                if (ridged) noise = 1f - Mathf.Abs(noise * 2f - 1f);

                sum += noise * amplitude;
                total += amplitude;
                amplitude *= persistence;
                frequency *= lacunarity;
            }

            return sum / total;
        }

        /// <summary>이웃 고도차로 경사각을 낸다. 가장자리는 자기 자신을 이웃으로 쓴다.</summary>
        private void ComputeSlopes()
        {
            float cellSize = config.CellSizeMeters;

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    float left = cells[Mathf.Max(0, x - 1) + y * Width].elevation;
                    float right = cells[Mathf.Min(Width - 1, x + 1) + y * Width].elevation;
                    float down = cells[x + Mathf.Max(0, y - 1) * Width].elevation;
                    float up = cells[x + Mathf.Min(Height - 1, y + 1) * Width].elevation;

                    float gradientX = (right - left) / (2f * cellSize);
                    float gradientY = (up - down) / (2f * cellSize);
                    float gradient = Mathf.Sqrt(gradientX * gradientX + gradientY * gradientY);

                    cells[y * Width + x].slope = Mathf.Atan(gradient) * Mathf.Rad2Deg;
                }
            }
        }

        /// <summary>별도의 굵은 노이즈로 숲을 큰 덩어리로 덮어쓴다. "위험 구역"을 눈에 띄게 하려는 것.</summary>
        private void StampForestPatches(System.Random rng)
        {
            FuelType forest = config.ForestFuel;
            if (forest == null) return;

            float offsetX = (float)rng.NextDouble() * 10000f;
            float offsetY = (float)rng.NextDouble() * 10000f;
            float scale = config.ForestPatchScale;
            float threshold = config.ForestPatchThreshold;

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    float noise = Mathf.PerlinNoise(offsetX + x * scale, offsetY + y * scale);
                    if (noise >= threshold) SetFuel(x, y, forest);
                }
            }
        }

        /// <summary>사인파 + 랜덤 워크로 구불구불한 하천을 세로로 흘린다.</summary>
        private void StampRiver(System.Random rng)
        {
            FuelType water = config.LinearFeatureFuel;
            if (!config.GenerateRiver || water == null) return;

            int width = config.RiverWidth;
            int left = (width - 1) / 2;
            int right = width / 2;

            float baseX = Width * (0.3f + (float)rng.NextDouble() * 0.4f);
            float phase = (float)rng.NextDouble() * Mathf.PI * 2f;
            float wander = 0f;
            int previousCenter = -1;

            for (int y = 0; y < Height; y++)
            {
                wander += ((float)rng.NextDouble() - 0.5f) * 2f * config.RiverWanderPerRow;
                wander = Mathf.Clamp(wander, -config.RiverAmplitudeCells, config.RiverAmplitudeCells);

                float sine = Mathf.Sin(phase + y * config.RiverWaviness) * config.RiverAmplitudeCells;
                int center = Mathf.RoundToInt(baseX + sine + wander);

                // 굽이가 가파른 구간에서 줄이 끊기지 않도록 이전 행과의 간격을 메운다.
                int from = previousCenter < 0 ? center : Mathf.Min(previousCenter, center);
                int to = previousCenter < 0 ? center : Mathf.Max(previousCenter, center);
                previousCenter = center;

                for (int x = from - left; x <= to + right; x++)
                {
                    if (!SetFuel(x, y, water)) continue;
                    cells[y * Width + x].isWater = true;
                }
            }
        }

        /// <summary>도로를 가로·세로 번갈아 관통시킨다. 몰리면 방화선 역할을 못 하므로 균등 배치한다.</summary>
        private void StampRoads(System.Random rng)
        {
            FuelType road = config.LinearFeatureFuel;
            int count = config.RoadCount;
            if (count <= 0 || road == null) return;

            for (int r = 0; r < count; r++)
            {
                bool horizontal = (r % 2) == 0;
                int span = horizontal ? Height : Width;     // 도로가 놓일 축의 길이
                int length = horizontal ? Width : Height;   // 도로가 뻗는 축의 길이
                int width = rng.Next(config.RoadWidthMin, config.RoadWidthMax + 1);

                int jitterRange = Mathf.Max(1, span / 12);
                int line = span * (r + 1) / (count + 1) + rng.Next(-jitterRange, jitterRange + 1);
                line = Mathf.Clamp(line, 0, span - width);

                for (int offset = 0; offset < width; offset++)
                {
                    for (int i = 0; i < length; i++)
                    {
                        int x = horizontal ? i : line + offset;
                        int y = horizontal ? line + offset : i;
                        SetFuel(x, y, road);
                    }
                }
            }
        }

        /// <summary>
        /// 마을을 찍는다. <b>연료 밴드가 아니라 별도 스탬프인 이유가 있다.</b>
        ///
        /// 밴드는 Perlin 값 하나를 누적 가중치 구간에 떨어뜨리는데, Perlin은
        /// 균등분포가 아니라 0.5 근처에 몰린 종 모양이다(같은 사실이
        /// forestPatchThreshold 툴팁에 이미 적혀 있다). 건물은 가중치 0.4로
        /// 표의 맨 끝(노이즈 0.96~1.00)에 배정돼 있어 <b>사실상 안 뽑혔다</b> —
        /// 실측 40,000셀에 건물 0채였다. 밴드 가중치를 올려 고치는 방법도
        /// 있지만 그러면 마을이 노이즈 결을 따라 <b>흩뿌려진다.</b>
        /// 마을은 군집이다. 그래서 자리를 골라 찍는다.
        ///
        /// <b>도로 스탬프 뒤에 부른다.</b> 두 가지가 걸려 있다 —
        /// 숲 덮어쓰기에 지워지지 않아야 하고(그게 건물이 사라진 두 번째
        /// 이유였다), 길을 보고 자리를 골라야 한다. 다만 도로·하천 셀 자체는
        /// 덮지 않는다. 길이 마을을 관통하는 것이 실제 모습이고, 안 타는 길이
        /// 마을 안을 지나면 방어선이 하나 생긴다.
        /// </summary>
        private void StampVillages(System.Random rng)
        {
            FuelType building = config.BuildingFuel;
            int wanted = config.VillageCount;
            if (building == null || wanted <= 0) return;

            int spacing = config.VillageMinSpacingCells;
            int pull = config.VillageRoadPullCells;
            FuelType road = config.LinearFeatureFuel;

            var centres = new List<Vector2Int>();
            int margin = config.VillageRadiusMax + 2;

            // 자리 고르기. 후보를 뽑아 점수를 매기고 가장 좋은 것을 쓴다.
            // 무작정 다시 뽑는 방식은 간격 조건이 빡빡할 때 안 끝난다.
            for (int v = 0; v < wanted; v++)
            {
                Vector2Int best = default;
                float bestScore = float.MinValue;

                for (int attempt = 0; attempt < 160; attempt++)
                {
                    int x = margin + rng.Next(Width - margin * 2);
                    int y = margin + rng.Next(Height - margin * 2);

                    int i = y * Width + x;
                    if (cells[i].isWater) continue;

                    // 이미 놓인 마을과 너무 가까우면 버린다.
                    float nearest = float.MaxValue;
                    foreach (Vector2Int other in centres)
                        nearest = Mathf.Min(nearest, Vector2Int.Distance(new Vector2Int(x, y), other));

                    if (centres.Count > 0 && nearest < spacing) continue;

                    // 도로가 가까울수록 좋다. 없으면 0점이지만 탈락은 아니다 —
                    // 도로가 3개뿐이라 전부 길가에 붙이면 마을이 한 줄로 선다.
                    float roadScore = 0f;

                    if (road != null && pull > 0)
                    {
                        for (int d = 1; d <= pull && roadScore <= 0f; d++)
                        {
                            if (!HasFuelWithin(x, y, d, road)) continue;
                            roadScore = (pull - d + 1) / (float)pull;
                        }
                    }

                    // 서로 멀수록 좋다. 간격 조건을 넘긴 뒤에도 더 벌린다.
                    float spreadScore = centres.Count == 0
                        ? 0f : Mathf.Min(1f, nearest / Mathf.Max(1, spacing * 2));

                    float score = roadScore * 2f + spreadScore;
                    if (score <= bestScore) continue;

                    bestScore = score;
                    best = new Vector2Int(x, y);
                }

                if (bestScore == float.MinValue) break;   // 자리가 없다
                centres.Add(best);
            }

            // 찍기. 중심이 빽빽하고 가장자리가 성기다.
            foreach (Vector2Int centre in centres)
            {
                int radius = rng.Next(config.VillageRadiusMin, config.VillageRadiusMax + 1);
                float fill = config.VillageFillFraction;

                for (int dy = -radius; dy <= radius; dy++)
                {
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int x = centre.x + dx, y = centre.y + dy;
                        if (!InBounds(x, y)) continue;

                        float distance = Mathf.Sqrt(dx * dx + dy * dy);
                        if (distance > radius) continue;

                        int i = y * Width + x;

                        // 도로·하천은 남긴다. 길이 마을을 관통한다.
                        if (cells[i].isWater) continue;
                        if (road != null && ReferenceEquals(cells[i].fuel, road)) continue;

                        // 중심이 빽빽하고 가장자리가 성기다. 선형으로 떨어뜨리면
                        // 원 전체 평균이 fill의 1/3까지 내려가 마을이 마을로 안
                        // 보인다(실측 0.47%). 제곱으로 떨어뜨리면 중심부가 덩어리로
                        // 남고 가장자리만 흩어진다.
                        float edge = distance / radius;
                        float density = fill * (1f - 0.5f * edge * edge);
                        if (rng.NextDouble() > density) continue;

                        cells[i].fuel = building;
                        cells[i].fuelAmount = building.FuelAmount;
                    }
                }
            }
        }

        /// <summary>(x,y)에서 체비쇼프 거리 d인 테두리에 그 연료가 있나.</summary>
        private bool HasFuelWithin(int x, int y, int d, FuelType fuel)
        {
            for (int dx = -d; dx <= d; dx++)
            {
                for (int dy = -d; dy <= d; dy++)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) != d) continue;
                    if (!InBounds(x + dx, y + dy)) continue;
                    if (ReferenceEquals(cells[(y + dy) * Width + x + dx].fuel, fuel)) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// (x,y) 둘레 반경 r 안에서 <b>안 타는 셀</b>의 비율.
        ///
        /// 방화선만 세지 않는다 — 도로·하천·이미 소진된 셀·물 띠가 전부 안 타는
        /// 자리다. 대원이 도로 위에 서 있으면 그것도 안전지대인 것이 맞고,
        /// 방화선만 세면 그 사실이 빠진다. <b>이미 있는 사실을 다시 세지 않는다</b> —
        /// 셀의 연료량이 답을 갖고 있다.
        ///
        /// 폭 3짜리 선 한가운데가 5×5에서 15/25 = 0.6이고, 폭 1이면 5/25 = 0.2다.
        /// <b>폭이 보호로 번역되는 것이 자동으로 나온다</b> — 폭을 따로 안 읽어도 된다.
        /// </summary>
        public float NonFlammableFractionAround(int x, int y, int radius)
        {
            int total = 0, bare = 0;

            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    int cx = x + dx, cy = y + dy;
                    if (!InBounds(cx, cy)) continue;

                    total++;

                    Cell cell = cells[cy * Width + cx];
                    if (cell.fuel == null || !cell.fuel.Flammable || cell.fuelAmount <= 0f
                        || cell.isWater || cell.wetBlockSeconds > 0f) bare++;
                }
            }

            return total > 0 ? bare / (float)total : 0f;
        }

        /// <summary>지도에 놓인 마을 하나.</summary>
        public readonly struct AssetCluster
        {
            public readonly Vector2Int Centre;
            public readonly int Cells;
            public readonly float Radius;

            public AssetCluster(Vector2Int centre, int cells, float radius)
            {
                Centre = centre;
                Cells = cells;
                Radius = radius;
            }
        }

        /// <summary>
        /// 마을을 <b>전부</b> 찾는다. 벤치가 아니라 여기에 두는 이유 —
        /// 렌더·UI가 나중에 "지킬 곳"을 표시할 때 같은 것을 써야 한다.
        /// 벤치에 두면 그때 옮기게 되고, 옮기다 두 벌이 된다.
        ///
        /// 씨앗에서 이웃으로 번지는 단순 채우기다. 마을이 넷이고 서로
        /// 50셀 떨어져 있으므로(villageMinSpacingCells) 붙을 일이 없다.
        /// </summary>
        public List<AssetCluster> FindAssetClusters(int minCells = 8) => FindAssetClusters(minCells, null);

        internal List<AssetCluster> FindAssetClusters(int minCells, ISet<int> buildingMembers)
        {
            var found = new List<AssetCluster>();
            var seen = new bool[cells.Length];
            var queue = new Queue<int>();
            var members = new List<int>();

            bool IsAsset(int index) =>
                cells[index].fuel != null && cells[index].fuel.LossPenaltyMultiplier > 1f;

            for (int start = 0; start < cells.Length; start++)
            {
                if (seen[start] || !IsAsset(start)) continue;

                members.Clear();
                queue.Clear();
                queue.Enqueue(start);
                seen[start] = true;

                while (queue.Count > 0)
                {
                    int index = queue.Dequeue();
                    members.Add(index);

                    int cx = index % Width, cy = index / Width;

                    // 마을 안에 도로가 지나가므로 8방향 + 한 칸 건너뛰기까지 본다.
                    // 4방향만 보면 길 하나에 마을이 둘로 갈린다.
                    for (int dy = -2; dy <= 2; dy++)
                    {
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int nx = cx + dx, ny = cy + dy;
                            if (!InBounds(nx, ny)) continue;

                            int n = ny * Width + nx;
                            if (seen[n] || !IsAsset(n)) continue;

                            seen[n] = true;
                            queue.Enqueue(n);
                        }
                    }
                }

                if (members.Count < minCells) continue;
                if (buildingMembers != null)
                    foreach (int index in members)
                        if (cells[index].fuel == config.BuildingFuel) buildingMembers.Add(index);

                long sx = 0, sy = 0;
                foreach (int index in members) { sx += index % Width; sy += index / Width; }

                var centre = new Vector2Int((int)(sx / members.Count), (int)(sy / members.Count));

                float radius = 0f;
                foreach (int index in members)
                {
                    float dx = index % Width - centre.x;
                    float dy = index / Width - centre.y;
                    radius = Mathf.Max(radius, Mathf.Sqrt(dx * dx + dy * dy));
                }

                found.Add(new AssetCluster(centre, members.Count, radius));
            }

            return found;
        }

        /// <summary>연료를 덮어쓴다. 범위 밖이면 조용히 무시 — 선형 지형지물이 맵 밖으로 삐져나가도 된다.</summary>
        private bool SetFuel(int x, int y, FuelType fuel)
        {
            if (fuel == null || !InBounds(x, y)) return false;

            int i = y * Width + x;
            cells[i].fuel = fuel;
            cells[i].fuelAmount = fuel.FuelAmount;
            cells[i].isWater = false;   // 도로가 하천을 가로지르면 다리가 된다
            return true;
        }
    }
}
