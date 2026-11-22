using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Game
{
    /// <summary>
    /// 계절. <b>직렬화되면 정수로 저장되므로 끝에만 추가할 것</b>(코딩 규칙 4).
    ///
    /// 봄·가을은 넣지 않았다. 그 계절이 만드는 판단이 아직 없고, 쓰지 않는
    /// 값을 미리 넣어 두면 조용히 잊힌다 — 계획 보존에서 한 번 겪었다.
    /// 나중에 붙일 때는 끝에 추가하면 되므로 지금 넣어 둘 이득이 없다.
    /// </summary>
    public enum Season
    {
        /// <summary>여름. 불이 난다.</summary>
        Fire,
        /// <summary>겨울. 발화가 없고 대원이 다음 화재철을 준비한다.</summary>
        OffSeason,
    }

    /// <summary>
    /// 판을 가로질러 흐르는 계절 시계.
    /// <b>"지금 무슨 계절인가"를 아는 곳은 여기 하나다.</b>
    ///
    /// HUD도 유닛도 벤치도 이 하나를 읽는다. 「같은 사실을 여러 곳에서 따로
    /// 알지 말 것」이다 — 계절을 두 곳에서 따로 판정하면 한쪽이 모르는 채로
    /// 오래 서 있다가 사고가 난다.
    ///
    /// ── 여름 길이의 뜻은 「발화 창」이다 ──────────────────────────
    /// 창이 닫혀도(<see cref="Expired"/>) 진행 중인 판은 끝까지 간다. 판 중간에
    /// 계절이 바뀌면 점수 정산이 이상해지기 때문이다. 그래서 시계는 창을 넘어서도
    /// 계속 흐르고, 넘긴 만큼이 <see cref="OverflowGameMinutes"/>다.
    ///
    /// 넘침은 최대 판제한(480게임분) + 유예다. 판 길이가 이봉분포라
    /// (4~10분 아니면 482분) 실제로 크게 넘치는 판은 드물다.
    ///
    /// ── 겨울은 안 넘친다 ────────────────────────────────────────
    /// 겨울 전체가 판 하나라 기다릴 판이 없다. 창이 닫히는 순간 여름으로 간다.
    ///
    /// <b>스스로 계절을 넘기지 않는다.</b> <see cref="Advance"/>를 부르는 것은
    /// 격자·유닛을 쥔 쪽이다 — Mission이 다음 판으로 스스로 안 넘어가는 것과
    /// 같은 이유이고, 같은 이유로 그 규칙을 여기서도 지킨다.
    /// </summary>
    public class SeasonClock
    {
        private readonly SimConfig config;
        private float clock;   // 지금 계절에서 흐른 게임 분

        public SeasonClock(SimConfig config)
        {
            this.config = config;
        }

        /// <summary>지금 계절.</summary>
        public Season Season { get; private set; } = Season.Fire;

        /// <summary>몇 년차인가(1부터). 여름이 시작될 때마다 오른다.</summary>
        public int Year { get; private set; } = 1;

        /// <summary>
        /// 여름인가. <b>UI(HUD 계절줄)와 러너·벤치가</b> 계절을 물을 때 쓰는 관문이다.
        /// <b>유닛은 안 쓰고 써서도 안 된다</b> — 레이어 규칙 3에서 <c>Units/</c>는
        /// <c>Mission</c>을 알면 안 되므로, 계절을 아는 쪽이 결과값만 내려 준다
        /// (<c>PlanHoldSecondsFor</c> · <c>CrewFirebreakWidthFor</c>).
        /// 실측 — <c>Units/</c> 안의 참조는 0건이다.
        /// </summary>
        public bool IsFireSeason => Season == Season.Fire;

        /// <summary>이 계절의 창 길이(게임 분).</summary>
        public float WindowGameMinutes =>
            IsFireSeason ? config.SummerGameMinutes : config.WinterGameMinutes;

        /// <summary>이 계절에서 흐른 게임 분. 창을 넘어도 계속 흐른다.</summary>
        public float ElapsedGameMinutes => clock;

        /// <summary>창이 닫히기까지 남은 게임 분. 이미 닫혔으면 0이다.</summary>
        public float RemainingGameMinutes => Mathf.Max(0f, WindowGameMinutes - clock);

        /// <summary>
        /// 창이 닫혔다. <b>계절이 끝났다는 뜻이 아니다</b> — 여름은 진행 중인
        /// 판이 끝날 때까지 이어진다.
        /// </summary>
        public bool Expired => clock >= WindowGameMinutes;

        /// <summary>창을 넘어 흐른 게임 분. 여름에서만 0보다 커진다.</summary>
        public float OverflowGameMinutes => Mathf.Max(0f, clock - WindowGameMinutes);

        /// <summary>시뮬 dt(초)를 게임 분으로 바꿔 더한다.</summary>
        public void Tick(float dt) => clock += dt * config.FireTimeScale / 60f;

        /// <summary>
        /// 다음 계절로. 겨울 → 여름일 때만 연차가 오른다 —
        /// 한 해는 여름에서 시작해 겨울로 끝난다.
        /// </summary>
        public void Advance()
        {
            if (IsFireSeason)
            {
                Season = Season.OffSeason;
            }
            else
            {
                Season = Season.Fire;
                Year++;
            }

            clock = 0f;
        }

        public string Name => IsFireSeason ? "여름" : "겨울";

        /// <summary>
        /// 상점 해금 게이트(<see cref="Game.ShopItem.unlockYear"/>)가 봐야 할 연차 — <b>이 규칙을 아는 곳은
        /// 여기 하나다.</b> 겨울에는 <paramref name="year"/> + 1이다. 겨울은 "다음 연차를 준비하는 자리"
        /// (위 클래스 주석)라서, 연차 y 시작 시점의 편성은 연차 y-1 겨울 동안 산 것이고 그때 이미 연차 y
        /// 게이트가 열려 있어야 앞뒤가 맞는다. 여름에는 그대로 <paramref name="year"/>다 — 게이트가 늦게
        /// 열리는 것도(겨울에도 Year를 썼을 때) 일찍 열리는 것도(연중 Year+1을 썼을 때) 아니어야 한다.
        ///
        /// 정적 함수로 올린 이유(2026-10-02) — 게임(<see cref="ShopUnlockYear"/> → 러너의 겨울 상점)과
        /// 벤치(<c>SeasonFleet.ProfileForYear</c>의 겨울 구매)가 같은 규칙을 <b>각자</b> 알고 있다가 한쪽만
        /// 고쳐져 어긋났다. 2026-09-30에 게임만 고쳐서(Year → Year+1) 벤치가 한 해 늦게 헬기를 사는 채로
        /// 남았다 — 그날 이 주석이 "SeasonFleet가 이미 그렇게 가정하고 있었다"고 적었는데 코드를 읽지 않고
        /// 추론으로 쓴 거짓이었다(Season Budget lap2 편성표가 연차4 = 경헬·중형 0, 연차5에야 3/2로 그 증거).
        /// 이제 둘 다 이 함수를 읽는다 — 어긋남은 <c>Probe Fleet Gate Alignment</c>가 잡는다.
        /// </summary>
        public static int ShopUnlockYearFor(bool fireSeason, int year) => fireSeason ? year : year + 1;

        /// <summary>지금 계절·연차에서 상점 해금 게이트가 봐야 할 연차. 규칙은 <see cref="ShopUnlockYearFor"/>.</summary>
        public int ShopUnlockYear => ShopUnlockYearFor(IsFireSeason, Year);

        /// <summary>
        /// 시작 화면 「시작 미션 번호」 전용. 연차 축(2026-09-22) 뒤에는 난이도가 Year를 읽으므로,
        /// 그 화면이 흉내 내려는 "미션 N부터 놀기"가 성립하려면 Year도 같이 옮겨야 한다 —
        /// 안 그러면 MissionIndex만 올라가고 Year는 1에 그대로 남아 화면 라벨과 실제 규모가 어긋난다.
        /// 실제 플레이 경로(겨울→여름 전환)는 <see cref="Advance"/> 하나만 쓴다 — 여기를 안 지난다.
        /// </summary>
        public void SetYearForTesting(int year) => Year = Mathf.Max(1, year);

        /// <summary>
        /// 불러오기 전용 — 저장한 시계를 그대로 되돌린다. <see cref="Advance"/>를 반복하거나 <see cref="SetYearForTesting"/>
        /// 으로 흉내 내면 계절 안의 경과 분(<see cref="ElapsedGameMinutes"/>)을 못 되돌려 해마다 여름이 처음부터 다시
        /// 시작한다(여름 2,160분이 판 사이에도 흘러 소모되므로 이 값이 빠지면 해가 끝나지 않는다).
        /// </summary>
        public void ImportState(Season season, int year, float elapsedGameMinutes)
        {
            Season = System.Enum.IsDefined(typeof(Season), season) ? season : Season.Fire;
            Year = Mathf.Max(1, year);

            // NaN은 Mathf.Max/Clamp를 그대로 통과한다 — 비유한 값은 명시적으로 0으로. 상한은 창의 4배(넘침은 창 + 판 제한 + 유예 정도다).
            clock = float.IsNaN(elapsedGameMinutes) || float.IsInfinity(elapsedGameMinutes)
                ? 0f
                : Mathf.Clamp(elapsedGameMinutes, 0f, WindowGameMinutes * 4f);
        }
    }
}
