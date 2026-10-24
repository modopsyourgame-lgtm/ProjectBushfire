using System;
using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Game
{
    /// <summary>체크포인트가 선 이유. 자동 저장이 이 이름으로 로그를 남긴다.</summary>
    public enum CheckpointReason
    {
        /// <summary>판이 끝났다(정산 진입 직후) — 방금 판의 소득이 마지막 저장 뒤에 생겼다.</summary>
        FireEnded,
        /// <summary>달력이 넘어가 판을 새로 세웠다(다음 화재 · 겨울 진입 · 여름 복귀 · 새 게임).</summary>
        Calendar,
        /// <summary>상점에서 샀다 — 정산 중 · 겨울 구매가 마지막 저장 뒤에 생겼다.</summary>
        Purchase,
    }

    /// <summary>
    /// 한 판을 넘어 이어지는 게임 상태를 한 덩어리로 쥔 순수 C# 세션(MonoBehaviour 아님). <b>격자 · 프로필 · 미션 · 유닛과
    /// 「틱 하나 + 달력 + 판 재구성」을 한 곳에 둔다</b> — <c>FireSimRunner</c>(화면)와 프로브(씬 없이)가 같은 코드를 지나게 하려는 것이다.
    /// 전에는 같은 루프가 러너와 여러 프로브에 손으로 복사돼 있어 러너가 바뀌면 프로브가 조용히 낡았다.
    ///
    /// 렌더러 · 카메라 · UI는 모른다. 판을 새로 세운 뒤 렌더러를 다시 묶는 것은 러너의 몫이다
    /// (<see cref="Advance"/>가 <see cref="CalendarStep"/>을 돌려주는 이유).
    ///
    /// <b>저장은 두 함수가 전부다</b>: <see cref="Capture"/>(스냅샷 만들기) · <see cref="Apply"/>(되돌리기). 저장 대상 목록은
    /// <see cref="GameSnapshot"/> 한 곳에 있고 여기는 그것을 채우고 비우기만 한다. <b>판 도중(Active)에는 저장하지 않는다</b>.
    /// </summary>
    public sealed class GameSession
    {
        public SimConfig Config { get; }
        public ShopCatalog Catalog { get; }
        public FireGrid Grid { get; }
        public PlayerProfile Profile { get; }
        public Mission Mission { get; private set; }

        /// <summary>
        /// 이번 판의 유닛. 판마다 새로 만든다(<see cref="RebuildForNewFire"/>). setter가 열린 것은 개발 키(R · M)가
        /// 측정용으로 갈아 끼우기 때문이다 — 게임 규칙은 건드리지 않는다.
        /// </summary>
        public UnitManager Units { get; set; }

        /// <summary>이 세션의 발화 시드(Mission의 난수). 이어하기 때 새로 뽑는다.</summary>
        public int IgnitionSeed { get; private set; }

        /// <summary>
        /// 저장 가능한 순간이 왔다. 러너가 자동 저장을 걸고, 프로브가 같은 이벤트로 저장→불러오기를 시험한다.
        /// <b>세션은 파일을 모른다</b> — 저장할지 · 어디에 쓸지는 구독자가 정한다.
        /// </summary>
        public event Action<CheckpointReason> Checkpoint;

        public GameSession(SimConfig config, ShopCatalog catalog, int ignitionSeed)
        {
            Config = config;
            Catalog = catalog;
            Grid = new FireGrid(config);
            Profile = new PlayerProfile(catalog);
            Units = new UnitManager(Grid, config, Profile);
            IgnitionSeed = ignitionSeed;
            Mission = new Mission(config, ignitionSeed, Profile);
        }

        // ── 한 틱 ──────────────────────────────────────────────────

        /// <summary>
        /// 시뮬 한 틱: 격자 → 유닛 → 미션, 그다음 달력. 달력이 넘어가면 판을 새로 세운다(<see cref="RebuildForNewFire"/>).
        /// 러너의 <c>Update</c> 틱 본문과 같은 순서다 — 둘이 갈라지면 프로브가 게임을 못 잰다.
        /// </summary>
        public CalendarStep Advance(float step)
        {
            MissionPhase before = Mission.Phase;

            Grid.Tick(step);
            Units.Tick(step, Grid);
            Mission.Tick(step, Grid, Units, Units.Station);

            if (before == MissionPhase.Active && Mission.Phase == MissionPhase.Report)
                NotifyCheckpoint(CheckpointReason.FireEnded);

            // 다음 화재 · 겨울 진입 · 여름 복귀 셋이 같은 관문을 지난다. 판단은 TryAdvanceCalendar 하나에 있다.
            CalendarStep calendar = Mission.TryAdvanceCalendar();
            if (calendar == CalendarStep.None) return calendar;

            RebuildForNewFire();
            NotifyCheckpoint(CheckpointReason.Calendar);
            return calendar;
        }

        /// <summary>결과 화면의 「다음 화재로」 — 번호를 올리고 판을 새로 세운다.</summary>
        public void StartNextFire()
        {
            Mission.BeginNextFire();
            RebuildForNewFire();
            NotifyCheckpoint(CheckpointReason.Calendar);
        }

        /// <summary>
        /// 판을 새로 세운다(미션 번호는 안 건드린다). 지형과 방화선은 남기고 화재 흔적만 지운다 — 비화재 계절에 판 방화선이
        /// 여름 첫 불에 지워지면 그 계절에 할 일이 없어진다. 유닛을 새로 배치하는 이 순간이 상점 구매가 반영되는 지점이다.
        /// 계절을 아는 것은 여기다 — 유닛 레이어는 결과값만 받는다(겨울에는 긴급 이탈이 없어 진동할 자리가 없으므로 계획을 접어 둔다).
        /// </summary>
        public void RebuildForNewFire()
        {
            Grid.ResetForNextFire();

            Units = new UnitManager(Grid, Config, Profile);
            Units.PlanHoldSeconds = Config.PlanHoldSecondsFor(Mission.Season.IsFireSeason);
            Units.CrewFirebreakWidth = Config.CrewFirebreakWidthFor(Mission.Season.IsFireSeason);

            SyncShopYear();
        }

        /// <summary>
        /// 상점 해금 게이트가 볼 연차를 계절 시계에서 채운다(규칙은 <see cref="SeasonClock.ShopUnlockYearFor"/> 하나).
        /// <c>PlayerProfile</c>은 계절을 모르므로 아는 쪽이 채운다. 전에는 상점을 그릴 때만 채워서 UI가 그려져야 게임 상태가
        /// 갱신되는 구조였다 — 판을 세울 때도 채우면 불러오기 · 자동 저장이 상점 없이도 맞는 값을 본다.
        /// </summary>
        public void SyncShopYear() => Profile.CurrentYear = Mission.Season.ShopUnlockYear;

        /// <summary>개발용 시작 화면이 발화 시드를 고정할 때 — 미션을 새 시드로 다시 만든다(시작 화면 동안은 틱이 안 돌아 잃는 상태가 없다).</summary>
        public void ReplaceMission(int ignitionSeed)
        {
            IgnitionSeed = ignitionSeed;
            Mission = new Mission(Config, ignitionSeed, Profile);
        }

        /// <summary>
        /// 새 게임 — 판을 넘어 유지되는 것을 전부 처음으로 되돌린다(지형 재생성으로 방화선 삭제 · 포인트와 레벨 0 · 새 미션 ·
        /// 새 장부). 객체는 그대로 두고 안을 바꾼다(<see cref="Apply"/>와 같은 이유). 타이틀에서 개발용 시작 설정이 포인트를
        /// 미리 줬어도 새 게임은 깨끗하게 시작한다.
        /// </summary>
        public void NewGame(int newIgnitionSeed)
        {
            if (Grid.MeasurementMode) Grid.SetMeasurementMode(false);
            Grid.Reset();
            Profile.ImportState(new ProfileState());

            IgnitionSeed = newIgnitionSeed;
            Mission = new Mission(Config, newIgnitionSeed, Profile);
            RebuildForNewFire();
        }

        /// <summary>구매 직후 · 새 게임 시작 등 러너가 직접 저장 시점을 알릴 때.</summary>
        public void NotifyCheckpoint(CheckpointReason reason) => Checkpoint?.Invoke(reason);

        // ── 저장 · 불러오기 ─────────────────────────────────────────

        /// <summary>
        /// 지금 저장할 수 있는가. <b>판 도중(Active)은 안 된다</b> — 40,000셀 화재 상태 · 유닛 · 방치 그림자 워커가 얽혀 있다.
        /// 개발용 측정 모드(M)도 안 된다(지도가 다르다).
        /// </summary>
        public bool CanCapture => Mission.Phase != MissionPhase.Active && !Grid.MeasurementMode;

        /// <summary>
        /// 스냅샷을 만든다. <see cref="CanCapture"/>가 거짓이면 <c>null</c>. Report(정산 중)에서도 뜬다 — 점수 내역은 저장하지 않고
        /// 불러올 때 「유예가 끝난 정산」으로 되돌려 다음 단계로 넘긴다(<see cref="Mission.ImportCheckpoint"/>).
        /// </summary>
        public GameSnapshot Capture()
        {
            if (!CanCapture) return null;

            return new GameSnapshot
            {
                version = GameSnapshot.CurrentVersion,
                savedAtUtc = DateTime.UtcNow.ToString("o"),
                appVersion = Application.version,
                world = new WorldState
                {
                    mapSeed = Config.Seed,
                    gridWidth = Grid.Width,
                    gridHeight = Grid.Height,
                    mapSignature = Grid.MapSignature(),
                },
                calendar = new CalendarState
                {
                    season = (int)Mission.Season.Season,
                    year = Mission.Season.Year,
                    clockGameMinutes = Mission.Season.ElapsedGameMinutes,
                    missionIndex = Mission.MissionIndex,
                    phase = (int)Mission.Phase,
                    ignitionSeed = IgnitionSeed,
                },
                profile = Profile.ExportState(),
                ledger = Mission.Ledger.ExportState(),
                firebreaks = Grid.ExportFirebreaks(),
            };
        }

        /// <summary>불러오기 결과. <see cref="Notice"/>가 있으면 화면에 한 줄 알린다(불러오기 자체는 성공이다).</summary>
        public readonly struct ApplyResult
        {
            public readonly bool FirebreaksDropped;
            public readonly string Notice;

            public ApplyResult(bool firebreaksDropped, string notice)
            {
                FirebreaksDropped = firebreaksDropped; Notice = notice;
            }
        }

        /// <summary>
        /// 스냅샷으로 되돌린다. <b>같은 객체들을 제자리에서 바꾼다</b>(격자 · 프로필은 렌더러 · 유닛이 쥐고 있다). 미션만 새로
        /// 만든다 — 난수(<c>System.Random</c>)를 이어받을 수 없으므로 <paramref name="newIgnitionSeed"/>로 다시 시작한다.
        /// 마지막에 <see cref="RebuildForNewFire"/>를 지난다: 계절별 대원 설정 · 유닛 재배치 · 상점 연차가 거기서 선다.
        ///
        /// 지도가 저장 때와 다르면(시드 · 크기 · 연료 분포) 방화선 좌표가 뜻을 잃으므로 <b>방화선만 버리고</b> 나머지는 불러온다.
        /// </summary>
        public ApplyResult Apply(GameSnapshot snapshot, int newIgnitionSeed)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            // 개발용 측정 모드가 켜져 있었다면 일반 지형으로 되돌린다(SetMeasurementMode가 지형을 다시 만든다).
            if (Grid.MeasurementMode) Grid.SetMeasurementMode(false);
            Grid.Reset();   // 같은 시드로 지형을 다시 만들고 방화선 · 화재 흔적을 비운다

            bool sameMap = snapshot.world.mapSeed == Config.Seed
                           && snapshot.world.gridWidth == Grid.Width
                           && snapshot.world.gridHeight == Grid.Height
                           && snapshot.world.mapSignature == Grid.MapSignature();

            string notice = "";
            bool dropped = false;
            if (sameMap)
            {
                Grid.ImportFirebreaks(snapshot.firebreaks);
            }
            else if (snapshot.firebreaks != null && snapshot.firebreaks.Length > 0)
            {
                dropped = true;
                notice = "지도가 저장 때와 달라 방화선은 불러오지 못했다.";
            }

            Profile.ImportState(snapshot.profile);

            IgnitionSeed = newIgnitionSeed;
            Mission = new Mission(Config, newIgnitionSeed, Profile);
            Mission.ImportCheckpoint(snapshot.calendar);
            Mission.Ledger.ImportState(snapshot.ledger);

            // 정산 중에 저장했다면 다음 단계(다음 화재 · 겨울 진입)로 넘긴다 — 겨울 진입이 먼저라는 순서는 TryAdvanceCalendar가 쥔다.
            if (Mission.Phase == MissionPhase.Report && Mission.TryAdvanceCalendar() == CalendarStep.None)
                Mission.BeginNextFire();   // 닿지 않는 방어선: Score 없는 Report가 화면에 남으면 정산 화면이 터진다

            RebuildForNewFire();
            return new ApplyResult(dropped, notice);
        }
    }
}
