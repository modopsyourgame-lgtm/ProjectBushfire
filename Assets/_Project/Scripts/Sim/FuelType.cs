using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 연료 종류별 밸런싱 수치. 코드에 박지 않고 전부 이 애셋에서 읽는다.
    /// </summary>
    [CreateAssetMenu(fileName = "Fuel_New", menuName = "Bushfire/Fuel Type")]
    public class FuelType : ScriptableObject
    {
        [SerializeField] private string displayName = "이름 없음";

        [Tooltip("끄면 절대 착화하지 않는다. 도로·수면용.")]
        [SerializeField] private bool flammable = true;

        [Tooltip("연료량. 연소중 시간에 비례해 소모된다.")]
        [SerializeField] private float fuelAmount = 4f;

        [Tooltip("발화에 필요한 축적 에너지 (kJ/㎡).\n" +
                 "면적당 값이라 셀 크기를 바꿔도 의미가 유지된다.\n" +
                 "참고: 마른 풀 100~300, 유칼립투스 낙엽층 500~1500")]
        [SerializeField] private float ignitionEnergyKjPerSqm = 200f;

        [Tooltip("연소 시간(초). 이 시간이 지나면 소진.")]
        [SerializeField] private float burnSeconds = 30f;

        [Tooltip("강도 계수. 이웃에 주는 열의 배율.")]
        [SerializeField] private float intensity = 0.4f;

        [Tooltip("자연 발화 상대 확률. 0이면 이 연료에서는 저절로 불이 나지 않는다.")]
        [Min(0f)]
        [SerializeField] private float naturalIgnitionWeight = 1f;

        [Tooltip("이 셀이 타 없어졌을 때의 감점 배수. 1이 기본, 건물은 마을 소실이므로 크게.\n" +
                 "0이면 타도 감점하지 않는다(도로·수면).")]
        [Min(0f)]
        [SerializeField] private float lossPenaltyMultiplier = 1f;

        [Header("점수")]
        [Header("점수")]
        [Header("점수")]
        [Header("점수")]
        [Tooltip("이 연료에서 시작된 화재를 통제 완료했을 때의 수익. 화면에는 안 뜬다.")]
        [Min(0f)]
        [SerializeField] private float ignitionRevenue = 1000f;

        public string DisplayName => displayName;
        public bool Flammable => flammable;
        public float FuelAmount => fuelAmount;
        /// <summary>발화 필요 에너지 (kJ/㎡).</summary>
        public float IgnitionEnergy => ignitionEnergyKjPerSqm;
        public float BurnSeconds => Mathf.Max(0.01f, burnSeconds);
        public float Intensity => intensity;
        public float NaturalIgnitionWeight => naturalIgnitionWeight;

        /// <summary>소진 감점 배수. 건물처럼 잃으면 안 되는 것일수록 크다.</summary>
        public float LossPenaltyMultiplier => lossPenaltyMultiplier;

        /// <summary>
        /// 이 연료에서 <b>시작된</b> 화재를 통제 완료했을 때의 수익.
        ///
        /// 옮겨붙은 곳의 연료가 아니라 발화 시점 연료가 값을 정한다.
        /// 비화로 생긴 화재는 이 값의 절반이다.
        ///
        /// 값의 근거 — 자연 발화 자리에서 방치 480분 소실 중앙값(표본 10~15판):
        ///   초지 4,677 · 농지 5,569 · 관목 5,923 · 유칼립투스림 10,443
        /// 앞의 셋은 1.00 / 1.19 / 1.27로 사실상 안 갈린다. 갈리지 않는 것을
        /// 갈린 것처럼 값을 매기면 유저가 없는 신호를 배우므로 셋을 묶었다.
        /// 실질적으로 갈리는 것은 유칼립투스림뿐이고 그 비가 2.23배다.
        /// </summary>
        public float IgnitionRevenue => Mathf.Max(0f, ignitionRevenue);




    }
}
