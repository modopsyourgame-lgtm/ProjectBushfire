using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 방위·고도각으로 태양을 돌린다. Transform 회전값을 직접 만지는 것보다
    /// "북서 45도"를 그대로 입력할 수 있어 편하다.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Light))]
    public class SunController : MonoBehaviour
    {
        [Tooltip("광원이 있는 방위(도). 0=북, 시계방향. 315=북서.")]
        [Range(0f, 360f)]
        [SerializeField] private float azimuthDegrees = 315f;

        [Tooltip("지평선 위 고도각(도). 낮출수록 그림자가 길고 능선 대비가 세다.\n" +
                 "45도는 사면 명암이 약하다. 20~25도가 지형 판독에 좋다.")]
        [Range(5f, 89f)]
        [SerializeField] private float altitudeDegrees = 22f;

        [SerializeField] private float intensity = 1.4f;

        [Tooltip("그림자를 켤지. 4km 맵에서는 해상도 한계로 다소 거칠게 나온다.")]
        [SerializeField] private bool castShadows = true;

        private void OnEnable()
        {
            Apply();

            // 씬에 직렬화된 값이 코드 기본값을 덮어쓰므로, 실제로 뭐가 적용됐는지 찍어 둔다.
            // 코드만 고치고 씬을 재생성하지 않으면 옛 값이 그대로 남는다.
            if (Application.isPlaying)
                Debug.Log($"[태양] 방위 {azimuthDegrees:F0}° 고도각 {altitudeDegrees:F0}° " +
                          $"강도 {intensity:F1} 그림자 {(castShadows ? "켜짐" : "꺼짐")}" +
                          (altitudeDegrees > 30f ? "  ← 고도각이 높아 사면 대비가 약하다. 20~25 권장." : ""));
        }

        private void OnValidate() => Apply();

        public void Apply()
        {
            var light = GetComponent<Light>();
            if (light == null) return;

            light.type = LightType.Directional;
            light.intensity = intensity;
            light.shadows = castShadows ? LightShadows.Soft : LightShadows.None;

            // 광원이 북서(315)에 있으면 빛은 그 반대인 남동(135)으로 진행한다.
            transform.rotation = Quaternion.Euler(altitudeDegrees, azimuthDegrees + 180f, 0f);
        }

#if UNITY_EDITOR
        /// <summary>씬 생성 전용.</summary>
        public void EditorConfigure(float azimuth, float altitude, float lightIntensity)
        {
            azimuthDegrees = azimuth;
            altitudeDegrees = altitude;
            intensity = lightIntensity;
            Apply();
        }
#endif
    }
}
