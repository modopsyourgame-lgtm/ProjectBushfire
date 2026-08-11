using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 바람 규약 변환. 사람이 읽는 바람 표기는 전부 이 클래스를 거친다.
    ///
    /// 내부 계산 = 바람이 불어'가는' 방향. 0°=격자 +y(화면 위), 시계방향.
    ///             확산 벡터와 부호가 같아야 계산이 단순하므로 이렇게 둔다.
    /// 표시·기획 = 기상학 규약 = 바람이 불어'오는' 방향.
    ///             "북풍"은 북쪽에서 불어와 남쪽으로 간다 → 내부 180°.
    ///
    /// 두 규약은 정확히 180° 차이다. 직접 ±180 하지 말고 여기 함수를 쓸 것.
    /// </summary>
    public static class WindConvention
    {
        private const float FullCircle = 360f;

        /// <summary>기상학 각도 기준 16방위. 인덱스 0이 북, 시계방향.</summary>
        private static readonly string[] CompassNames =
        {
            "북", "북북동", "북동", "동북동",
            "동", "동남동", "남동", "남남동",
            "남", "남남서", "남서", "서남서",
            "서", "서북서", "북서", "북북서",
        };

        /// <summary>내부(불어가는) 각도 → 기상학(불어오는) 각도.</summary>
        public static float ToMeteorological(float internalDegrees) =>
            Mathf.Repeat(internalDegrees + 180f, FullCircle);

        /// <summary>기상학(불어오는) 각도 → 내부(불어가는) 각도. 기획서 수치를 넣을 때 쓴다.</summary>
        public static float ToInternal(float meteorologicalDegrees) =>
            Mathf.Repeat(meteorologicalDegrees + 180f, FullCircle);

        /// <summary>기상학 각도 → 16방위 이름. 예: 0° → "북"</summary>
        public static string CompassName(float meteorologicalDegrees)
        {
            float step = FullCircle / CompassNames.Length;
            int index = Mathf.RoundToInt(Mathf.Repeat(meteorologicalDegrees, FullCircle) / step);
            return CompassNames[index % CompassNames.Length];
        }

        /// <summary>내부 각도 → 바람 이름. 예: 내부 180° → "북풍"</summary>
        public static string WindName(float internalDegrees) =>
            CompassName(ToMeteorological(internalDegrees)) + "풍";

        /// <summary>내부 각도 → 두 규약을 함께 보여주는 각도 문자열. 예: "기상 0° / 내부 180°"</summary>
        public static string DescribeAngles(float internalDegrees) =>
            $"기상 {ToMeteorological(internalDegrees):F0}° / 내부 {internalDegrees:F0}°";

        /// <summary>로그 한 줄용 요약. 예: "북풍 40 (기상 0° / 내부 180°)"</summary>
        public static string Describe(float internalDegrees, float speed) =>
            $"{WindName(internalDegrees)} {speed:F0} ({DescribeAngles(internalDegrees)})";

        /// <summary>로그 앞머리에 붙이는 짧은 형태. 예: "북풍 40"</summary>
        public static string DescribeShort(float internalDegrees, float speed) =>
            $"{WindName(internalDegrees)} {speed:F0}";
    }
}
