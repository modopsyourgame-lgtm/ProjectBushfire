namespace Bushfire.Sim
{
    /// <summary>
    /// 격자 한 칸의 데이터. 40,000개가 배열에 연속 배치되므로 struct.
    /// </summary>
    public struct Cell
    {
        /// <summary>연료 종류. 착화 임계·연소 시간·강도 계수의 출처.</summary>
        public FuelType fuel;

        /// <summary>남은 연료량. 연소중일 때 시간에 비례해 줄어든다.</summary>
        public float fuelAmount;

        /// <summary>수분 0~100. 높을수록 열이 덜 먹힌다.</summary>
        public float moisture;

        /// <summary>고도(m). 등고선과 경사 계산의 원본.</summary>
        public float elevation;

        /// <summary>
        /// 하천 셀. 도로와 연료 타입은 같지만 화면에서는 구분돼야 하고,
        /// 차량 속도 보너스도 도로에만 준다.
        /// </summary>
        public bool isWater;

        /// <summary>경사각(도). 고도에서 계산한다. 아직 확산식에는 반영하지 않는다(표시 전용).</summary>
        public float slope;

        /// <summary>현재 상태.</summary>
        public CellState state;

        /// <summary>축적 에너지 (kJ/㎡). 연료의 발화 필요 에너지를 넘으면 착화한다.</summary>
        public float heat;

        /// <summary>연소 잔여 시간(초). 0 이하가 되면 소진.</summary>
        public float burnTimer;

        /// <summary>
        /// 이 셀이 맞은 물의 누계. 단위는 <see cref="SimConfig.SprayWaterPerCell"/>(셀당 살수량)이다 —
        /// 200L를 맞았으면 1. 쌓일수록 강도가 사다리를 내려오고(<see cref="FireGrid.CurrentIntensity"/>),
        /// 그 불을 끄는 데 드는 물(<see cref="SimConfig.LadderUnitsFor"/>)에 닿으면 진화된다.
        /// 옛 규칙에서는 0~1 진행도였다(1 = 진화, 중간에 멈추면 잔불) — 뜻이 바뀌었다.
        /// </summary>
        public float suppression;

        /// <summary>잔불이 재발화하기까지 남은 시간(초).</summary>
        public float reigniteTimer;

        /// <summary>
        /// 이 셀이 속한 화재 번호(1부터). 0이면 아직 어느 화재에도 안 속한다.
        ///
        /// 수익이 <b>발화 시점의 연료</b>로 정해지므로, 옮겨붙은 셀도 어느 발화에서
        /// 온 것인지 끝까지 따라갈 수 있어야 한다. 확산으로 붙은 셀은 부모 셀의
        /// 번호를 물려받고, 비화로 떨어진 셀만 새 번호를 받는다.
        /// </summary>
        public int fireId;

        /// <summary>
        /// 비화로 시작됐거나 그 계보에서 번져온 셀.
        /// 불티는 확산 속도와 무관하게 수백 셀을 건너뛰므로 반경 측정에서 빼야 한다.
        /// </summary>
        public bool fromSpotFire;

        /// <summary>착화된 시뮬 시각(초). 이웃과 비교해 확산 속도를 낸다.</summary>
        public float ignitionTime;

        /// <summary>착화 시점의 국소 확산 속도(m/s, 실제 화재 기준).</summary>
        public float spreadRate;

        /// <summary>착화 시점의 Byram 화재선 강도(kW/m). 연소가 진행되면 곡선으로 감쇠한다.</summary>
        public float peakIntensity;

        /// <summary>
        /// 살수로 열 출력이 눌려 있는 남은 시간(시뮬 초).
        /// 매 틱 갱신되므로 물을 끊으면 곧바로 0이 되어 원래 출력으로 돌아간다.
        /// 물을 맞아 강도가 내려간 영구적인 효과(<see cref="suppression"/>)와는 별개로,
        /// 지금 물줄기가 닿고 있는 동안만 더해지는 눌림이다.
        /// </summary>
        public float sprayDampSeconds;

        /// <summary>
        /// 남은 지연제 효력(0~1). 착화 임계를 끌어올린다.
        /// 물과는 다른 것이다 — 물은 지금 타는 불을 끄고, 지연제는 아직 안 탄 곳을
        /// 못 타게 만든다. 시간이 지나며 약해지고, 한 번 타 버린 셀에는 의미가 없다.
        /// </summary>
        public float retardant;

        /// <summary>
        /// 흠뻑 젖어 착화가 막힌 남은 시간(시뮬 초).
        /// LAT 라인 살수가 깔아 놓는 물 띠다. 지연제와 축은 같고 지속만 짧다 —
        /// 물은 마르고 지연제는 남는다.
        /// </summary>
        public float wetBlockSeconds;
    }
}
