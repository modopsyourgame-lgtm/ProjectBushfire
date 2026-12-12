using Bushfire.Game;
using Bushfire.Sim;

namespace Bushfire
{
    /// <summary>
    /// 도시 화재 1단계(2026-12-12)의 러너 쪽 — 어떤 실행이 도시 규칙(도시 지도 · 건물 화재 · 산불 조건)을 쓰나.
    /// 보통 실행과 도시 검사(<c>city-</c>로 시작하는 자체 검사)만 켠다. 기존 자체 검사는 숲 지도 · 옛 규칙 그대로다
    /// (명세: 「기존 생성기는 지우지 말고 벤치 · 기존 검사용으로 남긴다」). docs/CITY_FIRE.md
    /// </summary>
    public partial class FireSimRunner
    {
        private bool CityFiresMode => performanceLabel == null && (selfTestMode == null || IsCitySelfTest);

        /// <summary>도시 화재 자체 검사(<c>-m1selftest city-…</c>) — 보통 실행과 같은 규칙 · 화면으로 돈다.</summary>
        private bool IsCitySelfTest => selfTestMode != null && selfTestMode.StartsWith("city-", System.StringComparison.Ordinal);
    }
}
