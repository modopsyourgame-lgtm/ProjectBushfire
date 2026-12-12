using System;
using Bushfire.Sim;

namespace Bushfire.Game
{
    /// <summary>
    /// 도시 화재 규칙(2026-12-12). 게임 러너와 도시 검사만 켠다 — 벤치와 기존 검사(이 값이 거짓)는 숲 지도 · 옛 규칙 그대로다.
    /// 켜면 새 게임이 도시 지도로 시작하고, 숲 산불(자연 발화 · 비화)은 헬기나 고정익을 한 대라도 가진 뒤에만 난다(여름만 —
    /// 겨울은 원래 발화 경로를 안 지난다). 한 번 열리면 장비를 잃어도 다시 닫히지 않는다. docs/CITY_FIRE.md
    /// </summary>
    public sealed partial class GameSession
    {
        /// <summary>도시 화재 규칙을 쓰는 세션인가(게임 · 도시 검사).</summary>
        public bool CityFires { get; }

        /// <summary>지금 지도의 도시 배치(숲 지도면 null).</summary>
        public CityLayout City => Grid.City;

        /// <summary>산불이 열렸나(도시 화재 규칙). 저장한다. 규칙을 안 쓰는 세션은 늘 열린 것과 같다(<see cref="WildfireAllowed"/>).</summary>
        public bool WildfireUnlocked { get; private set; }

        /// <summary>산불이 막 열렸다(처음 한 번). 러너가 알림 · 안내 패널 줄을 띄운다. 불러오기로 열린 상태를 되살릴 때는 안 울린다.</summary>
        public event Action WildfireStarted;

        /// <summary>숲 자연 발화와 비화를 허락하나 — 도시 화재 규칙이 아니면 늘 참.</summary>
        public bool WildfireAllowed => !CityFires || WildfireUnlocked;

        /// <summary>헬기(경 · 중형)나 고정익(SEAT · 대형 공중급수기 · 스쿠퍼)을 한 대라도 가졌나.</summary>
        public bool OwnsAerialEquipment =>
            Profile.LightHeliCount > 0 || Profile.MediumHeliCount > 0 ||
            Profile.SeatCount > 0 || Profile.LatCount > 0 || Profile.ScooperCount > 0;

        /// <summary>
        /// 매 틱 앞에서 산불 조건을 맞춘다. 상점 구매가 어느 경로(상점 · 기지 카드 · 검사)로 오든 다음 틱에 잡힌다.
        /// 미션(자연 발화)과 격자(비화)는 결과값만 받는다 — 둘 다 장비를 모른다.
        /// </summary>
        private void UpdateWildfireGate()
        {
            if (CityFires && !WildfireUnlocked && OwnsAerialEquipment)
            {
                WildfireUnlocked = true;
                WildfireStarted?.Invoke();
            }
            bool allowed = WildfireAllowed;
            Mission.NaturalIgnitionAllowed = allowed;
            if (Grid.SpotFiresAllowed != allowed) Grid.SpotFiresAllowed = allowed;
        }

        /// <summary>새 게임 · 불러오기 뒤 산불 상태를 정한다(알림 없음).</summary>
        private void RestoreWildfireGate(bool unlocked)
        {
            WildfireUnlocked = CityFires && unlocked;
            bool allowed = WildfireAllowed;
            Mission.NaturalIgnitionAllowed = allowed;
            Grid.SpotFiresAllowed = allowed;
        }
    }
}
