using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 연차별 표준 편성. <b>벤치 전용 모델이고 실제 게임 편성이 아니다.</b>
    ///
    /// ── 축 이관 (2026-09-22 · 웹 클로드 결정) ──────────────────────
    /// 예산 축을 미션 번호에서 <b>연차(Year)</b>로 옮겼다 — 「구매표 초과」 문제(계단이 낮은 연차를 오래
    /// 유지하면 그 한 해 안에서 미션 번호가 표 범위 1~11을 넘길 수 있었다) 때문이다. 난이도가 연차의
    /// 함수가 되면 판당 획득도 한 해 안에서 안 바뀌고, 한 해에 몇 판을 도는지도 연차의 함수라 — 예산은
    /// "미션 N까지 벌었다"가 아니라 "연차 N을 마쳤다"로 재는 것이 자연스럽다. 계단 후보는 (B) 6단
    /// (연차1=미션1 · 연차2=미션3 · 연차3=미션5 · 연차4=미션7 · 연차5=미션9 · 연차6=미션11=상한).
    ///
    /// <b>외부 호출부 40여 곳은 안 건드렸다.</b> 전부 <see cref="ProfileFor"/>(미션 번호)를 그대로 부른다 —
    /// grep으로 확인한 실제 인자는 리터럴 1·5·9, `const int Mission = 5`/`= 9`(13곳), 배열
    /// `{1,5,9,11}`·`{1,5,9}`뿐이었고 전부 (B)의 연차 경계와 정확히 겹친다. 그래서 <see cref="ProfileFor"/>를
    /// 지우지 않고 <see cref="YearForMission"/>로 미션→연차를 변환하는 얇은 호환 계층으로 남겼다 — 40여 곳을
    /// 다시 쓰는 대신 이 계층 하나만 옳으면 된다. 진짜 축을 바꾼 자리는 이 파일과, <c>SimBench.cs</c>의
    /// `Measure Season Budget`(예산표를 실측하는 바로 그 벤치)과 `CumulativeEarned`(사람-벤치 돈 비교) 둘뿐이다.
    ///
    /// <b><see cref="GamesPerYear"/>는 이제 실측이다(2026-09-30).</b> `Measure Summer Length`를
    /// candidate B 연차 축(1~6)으로 직접 돌렸다 — 옛 보간(미션 1·5·9·11 실측 + 미션 3·7 선형 보간,
    /// FollowRoute·T20 반영 전)을 대체한다. 연차2·3이 옛 보간값(24.7·15.1)보다 훨씬 높다(35.1·35.1) —
    /// 옛 보간은 미션 축의 되먹임(잘할수록 미션 번호가 빨리 올라 규모가 더 빨리 세진다)이 낀 값이었고,
    /// 연차 축은 그 되먹임이 없어서 다르게 나오는 게 정상이다. <see cref="EarnedPerYear"/>도 이제 이
    /// 실측 위에 선다.
    ///
    /// ── 이 표에 없는 것과 그 이유 ────────────────────────────────
    /// <b>불도저·SEAT·LAT은 일부러 뺐다.</b> 벤치가 그것들을 명령할 줄 모른다.
    ///   불도저  방화선을 어디에 그을지 정하는 코드가 벤치에 없다. 그런데
    ///           불도저는 <b>시간당 임차</b>라 놀려도 과금된다 — 실측으로 판당
    ///           1,186~1,517점이 순손실로 빠졌다.
    ///   SEAT·LAT 선 살포는 드래그 경로가 필요한데 벤치에 그게 없다.
    ///           OrderHelisByPhase가 <c>craft.UsesLine</c>이면 건너뛴다.
    ///           사 놓고 한 번도 못 띄운다.
    /// 그래서 이 표는 "실제 플레이어의 편성"이 아니라 <b>"벤치가 명령할 수 있는
    /// 유닛만 모은 편성"</b>이다. 벤치 결과를 실제 시즌 성적으로 읽으면 안 된다.
    /// 불도저·고정익을 벤치가 쓰게 만드는 것은 별건으로 남겨 뒀다.
    ///
    /// ── 왜 이 파일인가 ──────────────────────────────────────────
    /// Editor 폴더라 게임 어셈블리에서 안 보인다 — 실수로 게임 규칙이 될 수 없다.
    /// SimBench.cs에 두지 않은 것은 그 파일이 1만 줄이 넘어 표가 묻히기 때문이다.
    ///
    /// ── 표가 어떻게 나왔나 (연차 축) ───────────────────────────
    /// 넷을 곱한다.
    ///   1. 그 연차 경계 미션에서의 판당 획득 — Measure Season Budget 실측 <b>평균</b>(옛 EarnedPerMission에서
    ///      경계 여섯만 뽑음. 실측 그 자체는 그대로 유효 — 미션 축이 안 바뀌었다)
    ///   2. 그 연차의 판수 — GamesPerYear. <b>지금은 자리표시자다(위 경고 참조)</b>
    ///   3. 가격 — ShopCatalog.asset (PriceAt = basePrice × priceGrowth^Lv)
    ///   4. 구매 순서 — <b>정책 선택이다. 유일한 답이 아니다.</b>
    /// 1·2가 EarnedPerYear를 곱해서 낸다. 3·4는 미션 축 시절과 안 바뀌었다(SpendAll 그대로).
    /// 1·4는 서로를 문다(편성이 커지면 더 벌고, 더 벌면 더 일찍 산다) — 그래서 재고 → 표를 고치고 →
    /// 다시 재는 식으로 순환을 풀었다(미션 축 시절의 다섯 바퀴 기록 그대로 유효, 축만 바뀐다).
    ///
    /// 평균을 쓰는 이유: 시즌 예산은 판마다 번 돈의 <b>합계</b>다. 합계의 추정량은
    /// 평균이지 중앙값이 아니다. 결과가 이봉분포(0을 맞은 판이 절반 가까이)라
    /// 중앙값은 그 판들을 통째로 지운다.
    /// </summary>
    internal static class SeasonFleet
    {
        /// <summary>
        /// 연차 경계가 되는 미션 번호(candidate B, 6단). 배열 i번이 연차 i+1의 경계다.
        /// 「계단 후보 셋(값 포함)」 절(2026-09-22) 그대로 — 연차1=미션1 · 연차2=미션3 · 연차3=미션5 ·
        /// 연차4=미션7(경헬·중형 2기째 값하는 문턱) · 연차5=미션9(미션9 상당과 정확히 일치) · 연차6=미션11(상한).
        /// </summary>
        private static readonly int[] YearBoundaryMission = { 1, 3, 5, 7, 9, 11 };

        /// <summary>
        /// 연차 경계 미션에서의 판당 획득 평균(실측). Measure Season Budget lap1 값 —
        /// ShopCatalog 배열 순서 버그(DefaultItems()가 kind 순이 아니어서 물탱크·살수의
        /// unlockYear가 헬기 쪽 4를 물려받던 것, 2026-09-28 수정) 이후 다시 잰 첫 바퀴다.
        /// 옛(버그 있던 세계) T20 3바퀴 수렴값 17943,17951,23353,20973,11635,15437과 비교하면
        /// 연차2·3·4만 달라졌다(18171·18177·14443) — 물탱크·살수가 이제 연차2부터 정상적으로
        /// 팔리면서 편성이 나아진 몫이다. lap2를 돌려 수렴을 확인할 차례.
        ///
        /// ⚠ <b>연차4 칸(14,443)은 낡았다 — 헬기 없는 편성으로 쟀다.</b> 이 파일이 겨울 게이트를 게임보다 한 해
        /// 늦게 읽던 때(2026-10-02 정렬 전)의 값이라 연차4 편성이 경헬·중형 0이었다. 정렬 뒤 연차4 편성은
        /// 헬기가 있으므로 판당 획득이 달라질 것이다 — <c>Measure Season Budget</c>을 다시 돌려야 채워진다
        /// (웹 클로드 순서: 램프·큰 표본이 정해진 뒤 한 번만). 연차1~3·5·6은 안 바뀐다(게이트 품목이 헬기뿐).
        /// </summary>
        private static readonly float[] EarnedPerMissionAtBoundary = { 16418f, 17274f, 17479f, 22332f, 24956f, 26215f };

        // ── 2026-10-04 갱신: 판당 획득을 게임 지도(12345) 끝점 칸으로 다시 쟀다 ─────────────────────────────
        // 위 주석의 값(17943 …)은 큰 불 12시드 · 옛 편성(연차4 헬기 없음) 위의 것이었다. 지금 값은 `Measure Year Endpoint Sample`
        // (game · 빠름15 · 방치 그림자 켬 · 시드 20001~ · 연차1~6 편성 = 정렬 뒤)의 `[끝점 수익 원자료]` 획득(= Max(0, NetTotal),
        // 상점이 받는 포인트)을 T3 확률표(yearTwo {0,.10,.20,.69,1,1} · yearThree {0,0,0,0,.14,1})의 건수 혼합으로 평균한 E[R]이다.
        // 칸 n은 64(동시1) · 128(그 밖)이라 연차별 E[R]의 불확실성은 ±10% 안팎이다.
        // 한 해 총액 = (불이 난 판 수의 기대) × E[R]이 정확히 선다(Wald — 판 i를 시작할지는 앞선 판에만 달려 있다).
        // 연차4 칸이 14,443 → 22,332로 크게 오른 것은 헬기 편성(연차4부터)이 이제 반영돼서다.

        /// <summary>
        /// 연차별 판수(연차1~6) — Measure Summer Length v4 실측(candidate B 연차 축 직접 측정,
        /// 2026-09-30 · 재동기화 뒤 재확인, v3와 자리 하나까지 일치). 옛 자리표시자
        /// {34.3, 24.7, 15.1, 10.5, 5.9, 5.5}는 미션 축 되먹임이 낀 보간값이었다 — 특히 연차2·3이
        /// 크게 다르다(24.7·15.1 → 35.1·35.1). 연차3→4 절벽(35.1→7.0)은 규모가 아니라 동시 발화
        /// 1→2건 전환이 전부다(Probe Year Cliff Decomposition 실측 — 규모만 올리면 35.1 그대로,
        /// 동시 발화만 올리면 7.0 그대로).
        ///
        /// ⚠ <b>연차4 = 8.4(옛 7.0)</b> — 이 파일의 게이트를 게임에 맞춘 뒤의 값이다(2026-10-02). v4의 7.0은 헬기
        /// 없는 편성으로 쟀다. 8.4는 같은 추정량(여름 ÷ 평균 주기)을 연차4 규모·동시2건에 <b>헬기 편성</b>
        /// (연차5의 것 = 정렬 뒤 연차4의 것)으로 돌린 what-if 실측(<c>RAMP_YEARS=4 RAMP_FLEET_SHIFT=1</c>,
        /// 주기 257.2게임분)이다 — 시드 12개 부트스트랩 구간은 7.0의 [5.1, 11.3]과 같은 폭이다. 큰 표본·램프 확정
        /// (웹 클로드 순서)이 끝나면 이 줄 전체가 램프 혼합 곡선으로 바뀐다.
        /// </summary>
        private static readonly float[] GamesPerYear = { 62.5f, 52.3f, 44.0f, 41.6f, 27.1f, 15.2f };

        // ── 2026-10-04 갱신: 한 해 러너(Measure Season Length · SEASONLEN_MAP=game · N=40 · 시드 30001~ · 빠름15 · 제때)의
        // 「정산」 열 평균 = 실제로 불이 난 판 수 — T3 확률표(위) 위에서 연차1~6 시작 한 해씩. 칸 평균 SE ±1.2~2.6.
        // 위 주석의 숫자(34.5 …)는 12시드 + 램프 없음 위의 값이라 더는 게임의 값이 아니다.
        // 같은 한 해 러너의 [판 주기] 풀로 재생 시뮬을 다시 돌리면 이 값을 61.8 · 52.5 · 43.3 · 41.6 · 27.1 · 15.4로 재현한다(자기 일관).
        // 선형 목표(60.4 → 12.6)와의 차이는 연차4(31.8 대 41.6)가 가장 크다 — 연차4부터 헬기가 있어 동시 2건 판이 연차3의 128게임분에서
        // 66게임분으로 짧아져서다(CLAUDE.md 「연차4 동시2건 풀」).

        /// <summary>
        /// 연차별 한 해 총 획득 = 그 연차 경계 미션의 판당 획득 × 그 연차의 판수.
        /// 배열 i번이 연차 i+1의 한 해 예산이다. ⚠ GamesPerYear가 자리표시자라 이 값도 자리표시자다.
        /// </summary>
        internal static readonly float[] EarnedPerYear = BuildEarnedPerYear();

        private static float[] BuildEarnedPerYear()
        {
            var arr = new float[YearBoundaryMission.Length];
            for (int i = 0; i < arr.Length; i++) arr[i] = GamesPerYear[i] * EarnedPerMissionAtBoundary[i];
            return arr;
        }

        /// <summary>
        /// 구매 순서 정책 — 앞부분은 손으로 정한 순서, 그 뒤는 "가장 싼 다음 레벨".
        ///
        /// 앞 순서를 고른 근거
        ///   소방차 먼저   애셋 설명이 "전선을 둘로 나눌 수 있게 되는 가장 큰 변화"
        ///   중형 헬기 2기 기존 점수 벤치가 미션 5부터 헬기 2기를 가정해 왔다
        /// 다른 순서도 얼마든지 가능하다. 축이 연차로 바뀌어도 이 정책 자체는 안 바뀐다 —
        /// "무엇을 먼저 사나"는 예산이 미션 단위로 쪼개지든 연차 단위로 쪼개지든 같은 물음이다.
        /// </summary>
        private static readonly UpgradeKind[] Prefix =
        {
            UpgradeKind.ExtraTruck,
            UpgradeKind.MediumHeli,
            UpgradeKind.ExtraCrew,
            UpgradeKind.MediumHeli,
            UpgradeKind.TankCapacity,
            UpgradeKind.TankCapacity,
            UpgradeKind.ExtraTruck,
            UpgradeKind.LightHeli,
            UpgradeKind.ExtraCrew,
        };

        /// <summary>
        /// 사지 않는 품목.
        ///
        /// 앞 셋은 벤치가 명령할 줄 모르는 유닛이다(위 설명 참조). 스쿠퍼도 같다 —
        /// 선을 받아야 움직이는 기체인데 벤치에 선을 긋는 코드가 없다(2026-11-03 추가).
        /// 방화선 작업 속도는 벤치가 방화선을 아예 안 파므로 효과가 0이다 —
        /// 돈만 쓰고 아무것도 안 바뀌면 그 판의 예산만 줄인다.
        ///
        /// <b>이 목록이 「벤치 편성에 안 넣는다」의 유일한 자리다.</b> 스쿠퍼는 시간당 임차라 놀려도
        /// 과금되므로 사 놓고 못 띄우면 순손실이다 — 여기 한 줄로 막고 다른 곳에 같은 사실을 다시 적지 않는다.
        /// </summary>
        private static readonly HashSet<UpgradeKind> Excluded = new()
        {
            UpgradeKind.ExtraDozer,
            UpgradeKind.Seat,
            UpgradeKind.Lat,
            UpgradeKind.Scooper,
            UpgradeKind.FirebreakSpeed,
            UpgradeKind.LadderTruck,   // 2026-12-20 — 벤치(숲 지도)에는 건물 불이 없어 사다리차가 할 일이 없다. 벤치 편성 · 셀 SHA가 전과 같게
            UpgradeKind.WaterTender,   // 2026-12-23 — 급수차는 도시 지도에서만 일한다
        };

        /// <summary>
        /// 벤치가 명령할 줄 모르는 품목인가 — 위 <see cref="Excluded"/>를 그대로 읽는다.
        /// SimBench.cs의 「돈 분해」가 같은 목록을 독립적으로 다시 선언하고 있었다(「같은 사실 두 곳」 패턴,
        /// 2026-09-22에 잡힘) — 이제 이 접근자 하나로 합쳤다.
        /// </summary>
        public static bool IsExcludedFromBench(UpgradeKind kind) => Excluded.Contains(kind) || FireStation.IsFacilityItem(kind);

        /// <summary>이 표가 다루는 마지막 연차.</summary>
        public static int MaxYear => EarnedPerYear.Length;

        /// <summary>연차가 상당하는 미션 번호(candidate B 경계) — 벤치가 그 연차의 난이도를 시뮬레이션할 때 쓴다.
        /// FireScaleAt이 아직 미션 번호를 읽으므로(연차 축 2단계 전) 난이도 자체는 이 미션 번호로 낸다.</summary>
        public static int MissionEquivalentOf(int year) => YearBoundaryMission[Mathf.Clamp(year, 1, MaxYear) - 1];

        /// <summary>연차 하나의 판수(0-index 아님, 1부터). 보간 자리표시자 — 위 경고 참조.</summary>
        public static float GamesInYear(int year) => GamesPerYear[Mathf.Clamp(year, 1, MaxYear) - 1];

        /// <summary>그 연차의 판 하나당 평균 획득(자리표시자 GamesPerYear로 나눈 값).</summary>
        public static float EarnedPerGameInYear(int year)
        {
            int i = Mathf.Clamp(year, 1, MaxYear) - 1;
            return GamesPerYear[i] > 0f ? EarnedPerYear[i] / GamesPerYear[i] : 0f;
        }

        /// <summary>
        /// 미션 번호 → 그 미션이 속하는 연차(candidate B 경계, 계단형이라 구간 안은 전부 같은 연차).
        /// 예: 미션 2·3 → 연차2, 미션 6·7 → 연차4. 11을 넘는 미션은 연차6(상한)에 눌린다.
        /// </summary>
        private static int YearForMission(int mission)
        {
            for (int i = 0; i < YearBoundaryMission.Length; i++)
                if (mission <= YearBoundaryMission[i]) return i + 1;
            return YearBoundaryMission.Length;
        }

        /// <summary>
        /// 연차 <paramref name="year"/>를 시작할 때의 프로필 — <b>1차 API(연차 축)</b>.
        ///
        /// 연차 1부터 그 앞 연차까지 벌고, 매 연차가 끝날 때마다 살 수 있는 만큼
        /// 산다. 실제 상점 경로(<see cref="PlayerProfile.TryBuy"/>)를 그대로 지나므로
        /// 가격·최대 레벨·품목 유무를 전부 검사받는다.
        /// </summary>
        public static PlayerProfile ProfileForYear(ShopCatalog catalog, int year)
        {
            return BuildFleet(catalog, year,
                done => SeasonClock.ShopUnlockYearFor(fireSeason: false, done));
        }

        /// <summary>
        /// <see cref="ProfileForYear"/>의 몸통. 겨울 구매가 어느 연차 게이트를 보는지(<paramref name="winterGateYear"/>)만
        /// 바깥에서 받는다 — <b>실제 경로는 <see cref="SeasonClock.ShopUnlockYearFor"/>뿐이다.</b> 인자로 뺀 것은
        /// <c>Probe Fleet Gate Alignment</c>가 「일부러 한 해 늦은 규칙」 대조군을 같은 몸통에 태워, 그 프로브가
        /// 어긋남을 실제로 잡는지 보이게 하려는 것이다(통과만 보면 계기가 도는지 모른다).
        ///
        /// 2026-10-02 정정 — 옛 코드는 겨울 구매에 <c>profile.CurrentYear = done</c>을 넣었다. 게임
        /// (<see cref="SeasonClock.ShopUnlockYear"/>)은 2026-09-30에 겨울 게이트를 <c>Year + 1</c>로 고쳤는데
        /// 여기는 안 따라가서, 벤치가 게임보다 <b>한 해 늦게</b> 헬기를 샀다(연차4 편성 = 경헬·중형 0,
        /// 연차5에야 3/2 — Season Budget lap2). 그 사이 문서가 「이미 같은 가정」이라고 적었던 것은 코드를
        /// 읽지 않고 추론으로 쓴 거짓이었다.
        /// </summary>
        internal static PlayerProfile BuildFleet(ShopCatalog catalog, int year, System.Func<int, int> winterGateYear)
        {
            var profile = new PlayerProfile(catalog);
            if (catalog == null) return profile;

            int upTo = Mathf.Clamp(year, 1, MaxYear);
            int prefixIndex = 0;

            for (int done = 1; done < upTo; done++)
            {
                // 연차 done이 끝난 뒤의 겨울에 산다. 해금 게이트(ShopItem.unlockYear)가 SpendAll 중에
                // "지금 연차에서 이게 열렸나"를 이 값으로 본다 — 겨울이라 done이 아니라 다음 연차다.
                profile.CurrentYear = winterGateYear(done);
                profile.Earn(EarnedPerYear[done - 1]);
                SpendAll(profile, ref prefixIndex);
            }

            // 연차 upTo 여름이 막 시작한 시점 — 게이트 연차는 연차 자체다.
            profile.CurrentYear = SeasonClock.ShopUnlockYearFor(fireSeason: true, upTo);
            return profile;
        }

        /// <summary>
        /// 미션 번호를 받는 <b>옛 API — 하위 호환 계층</b>. 외부 호출부 40여 곳이 이 시그니처를 쓴다.
        /// 미션 번호를 <see cref="YearForMission"/>로 연차로 바꿔 <see cref="ProfileForYear"/>를 부를 뿐이다.
        /// 이 파일 머리의 「축 이관」 절 참조 — 새로 무언가를 부를 땐 <see cref="ProfileForYear"/>를 쓸 것.
        /// </summary>
        public static PlayerProfile ProfileFor(ShopCatalog catalog, int mission)
        {
            return ProfileForYear(catalog, YearForMission(mission));
        }

        /// <summary>
        /// 살 수 있는 만큼 산다. 앞 순서를 먼저 훑고, 그 뒤로는 가장 싼 다음
        /// 레벨을 계속 집는다 — 남은 점수를 놀리지 않기 위한 규칙이다.
        /// </summary>
        internal static void SpendAll(PlayerProfile profile, ref int prefixIndex)
        {
            // 1) 정해 둔 순서. 앞엣것을 못 사면 뒤로 안 넘어간다 — 순서가 정책이다.
            while (prefixIndex < Prefix.Length)
            {
                UpgradeKind kind = Prefix[prefixIndex];

                if (IsExcludedFromBench(kind) || profile.IsMaxed(kind)) { prefixIndex++; continue; }

                int price = profile.PriceOf(kind);
                if (price < 0) { prefixIndex++; continue; }
                if (profile.Points < price) return;   // 돈이 모일 때까지 기다린다

                profile.TryBuy(kind, out _);
                prefixIndex++;
            }

            // 2) 순서가 다 끝난 뒤(포화). 가장 싼 다음 레벨을 계속 산다.
            while (true)
            {
                UpgradeKind? cheapest = null;
                int best = int.MaxValue;

                foreach (UpgradeKind kind in System.Enum.GetValues(typeof(UpgradeKind)))
                {
                    if (IsExcludedFromBench(kind) || profile.IsMaxed(kind)) continue;

                    int price = profile.PriceOf(kind);
                    if (price < 0 || price > profile.Points || price >= best) continue;

                    best = price;
                    cheapest = kind;
                }

                if (cheapest == null) return;
                profile.TryBuy(cheapest.Value, out _);
            }
        }

        /// <summary>표를 사람이 읽을 수 있게. 벤치가 머리말에 찍는다. 연차 축(1차 API) 기준.</summary>
        public static string Describe(ShopCatalog catalog, int baseTruckCount)
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine("  연차 미션상당 시작예산 소방차 대원 경헬 중형 물탱크 살수 이동  남은점수  (불도저·SEAT·LAT 제외 · ⚠판수 자리표시자)");

            float earned = 0f;

            for (int year = 1; year <= MaxYear; year++)
            {
                PlayerProfile profile = ProfileForYear(catalog, year);

                text.AppendLine(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "  {0,4} {1,6}    {2,9:N0} {3,6} {4,4} {5,4} {6,4} {7,6} {8,4} {9,4} {10,9:N0}",
                    year, YearBoundaryMission[year - 1], earned,
                    baseTruckCount + profile.LevelOf(UpgradeKind.ExtraTruck),
                    profile.CrewSquadCount,
                    profile.LightHeliCount, profile.MediumHeliCount,
                    profile.LevelOf(UpgradeKind.TankCapacity),
                    profile.LevelOf(UpgradeKind.SprayRate),
                    profile.LevelOf(UpgradeKind.MoveSpeed),
                    profile.Points));

                if (year <= EarnedPerYear.Length) earned += EarnedPerYear[year - 1];
            }

            return text.ToString();
        }
    }
}
