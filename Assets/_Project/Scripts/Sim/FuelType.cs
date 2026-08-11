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

        [Tooltip("착화 임계. 열축적이 이 값을 넘으면 착화.")]
        [SerializeField] private float ignitionThreshold = 20f;

        [Tooltip("연소 시간(초). 이 시간이 지나면 소진.")]
        [SerializeField] private float burnSeconds = 30f;

        [Tooltip("강도 계수. 이웃에 주는 열의 배율.")]
        [SerializeField] private float intensity = 0.4f;

        public string DisplayName => displayName;
        public bool Flammable => flammable;
        public float FuelAmount => fuelAmount;
        public float IgnitionThreshold => ignitionThreshold;
        public float BurnSeconds => Mathf.Max(0.01f, burnSeconds);
        public float Intensity => intensity;
    }
}
