using Bushfire.Sim;

namespace Bushfire.Game
{
    /// <summary>
    /// 도시 화재 규칙(2026-12-12). 게임 러너와 도시 검사만 켠다 — 벤치와 기존 검사(이 값이 거짓)는 숲 지도 · 옛 규칙 그대로다.
    /// 켜면 새 게임이 도시 지도로 시작한다. 건물 화재 · 산불 조건은 다음 단계에서 이 자리에 붙는다. docs/CITY_FIRE.md
    /// </summary>
    public sealed partial class GameSession
    {
        /// <summary>도시 화재 규칙을 쓰는 세션인가(게임 · 도시 검사).</summary>
        public bool CityFires { get; }

        /// <summary>지금 지도의 도시 배치(숲 지도면 null).</summary>
        public CityLayout City => Grid.City;
    }
}
