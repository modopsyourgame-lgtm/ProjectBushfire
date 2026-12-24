using System;
using System.Collections.Generic;
using UnityEngine;
using Bushfire.Diagnostics;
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
        /// <summary>판 사이에 소방차의 출동 기지를 바꿨다.</summary>
        StationAssignment,
        WinterPreparation,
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
    public sealed partial class GameSession : IDisposable
    {
        public SimConfig Config { get; private set; }
        public ShopCatalog Catalog { get; }
        public FireGrid Grid { get; private set; }
        private bool ownsRuntimeConfig;
        private readonly bool stationStorage;
        public bool UsesAirBases { get; }
        public PlayerProfile Profile { get; }
        public Mission Mission { get; private set; }

        public IReadOnlyList<FireStation> GarageSites => Units.GetGarageSites(Grid);
        public IReadOnlyList<FireStation> AirSites => Units.GetAirSites(Grid);
        public IReadOnlyList<FireStation> StationSites => Units.GetStationSites(Grid);

        /// <summary>
        /// 이번 판의 유닛. 판마다 새로 만든다(<see cref="RebuildForNewFire"/>). setter가 열린 것은 개발 키(R · M)가
        /// 측정용으로 갈아 끼우기 때문이다 — 게임 규칙은 건드리지 않는다.
        /// </summary>
        public UnitManager Units { get; set; }

        /// <summary>이 세션의 발화 시드. 이어하기에서는 시드와 현재 난수 상태를 함께 유지한다.</summary>
        public int IgnitionSeed { get; private set; }

        /// <summary>
        /// 저장 가능한 순간이 왔다. 러너가 자동 저장을 걸고, 프로브가 같은 이벤트로 저장→불러오기를 시험한다.
        /// <b>세션은 파일을 모른다</b> — 저장할지 · 어디에 쓸지는 구독자가 정한다.
        /// </summary>
        public event Action<CheckpointReason> Checkpoint;

        public GameSession(SimConfig config, ShopCatalog catalog, int ignitionSeed, bool stationStorage = false,
            bool airBases = false, bool cityFires = false)
        {
            this.stationStorage = stationStorage;
            CityFires = cityFires;
            UsesAirBases = airBases;
            Config = config;
            Catalog = catalog;
            Grid = cityFires ? new FireGrid(config, MapKind.City, CityGeneratorForNewGames) : new FireGrid(config, MapKind.Forest);
            Profile = new PlayerProfile(catalog);
            Units = new UnitManager(Grid, config, Profile, stationStorage, UsesAirBases);
            IgnitionSeed = ignitionSeed;
            Mission = new Mission(config, ignitionSeed, Profile);
            RestoreWildfireGate(false);
            RebuildBuildingFires(newGame: true);
        }

        // ── 한 틱 ──────────────────────────────────────────────────

        /// <summary>
        /// 시뮬 한 틱: 격자 → 유닛 → 미션, 그다음 달력. 달력이 넘어가면 판을 새로 세운다(<see cref="RebuildForNewFire"/>).
        /// 러너의 <c>Update</c> 틱 본문과 같은 순서다 — 둘이 갈라지면 프로브가 게임을 못 잰다.
        /// </summary>
        public CalendarStep Advance(float step, Action<Unit, Unit> retainUnitPose = null, Action publishReceipt = null)
        {
            PollSettlements();
            UpdateWildfireGate();
            MissionPhase before = Mission.Phase;

            // 정산은 이미 끝난 판이다. 잔여 불/명령이 다음 체크포인트의 RNG나 방화선을 바꾸지 않게 한다.
            if (Mission.Phase != MissionPhase.Report)
            {
                using (LongFrameRecorder.Measure(LongFrameSection.GridTick))
                    Grid.Tick(step);
                using (LongFrameRecorder.Measure(LongFrameSection.UnitTick))
                    Units.Tick(step, Grid);
            }
            Mission.Tick(step, Grid, Units, Units.Station);
            // 건물 화재는 판 진행 뒤에 돈다 — 건물에서 초지로 번진 불이 판을 열면 다음 틱의 격자 계산이 먼저 그 불을 센다(자연 발화와 같은 순서).
            TickBuildingFires(step);
            UpdateTraining();

            if (before == MissionPhase.Active && Mission.Phase == MissionPhase.Report)
            {
                publishReceipt?.Invoke();
                NotifyCheckpoint(CheckpointReason.FireEnded);
            }

            // 발화 대기 중에 한 구매 · 재배정 · 기지 구매는 곧 붙을 불에 넣는다. 달력이 넘어갈 때와 같은 편성 재구성(위치 유지 포함)을
            // 부르되 지도는 건드리지 않는다 — 방금 붙은 불이 지워지면 안 된다. 편성이 바뀌지 않았으면 아무 일도 안 한다(대기 중 움직인
            // 유닛의 명령을 헛되이 끊지 않는다). 유예를 없앤 연속 진행(publishReceipt가 있는 호출)에서만 쓴다 — 벤치와 옛 정산 흐름은 그대로다.
            if (publishReceipt != null && before == MissionPhase.Standby && Mission.Phase == MissionPhase.Active &&
                Units.BuiltFleetRevision != Profile.FleetRevision)
            {
                using var sample = FrameProfile.IgnitionFleet.Auto();
                BuildUnits(retainUnitPose, announce: true);
            }

            return AdvanceCalendar(publishReceipt != null, retainUnitPose);
        }

        internal CalendarStep AdvanceCalendar(bool skipReportGrace, Action<Unit, Unit> retainUnitPose = null)
        {
            CalendarStep calendar = Mission.TryAdvanceCalendar(skipReportGrace);
            if (calendar == CalendarStep.None) return calendar;

            if (calendar == CalendarStep.EnterOffSeason) Grid.ClearPrescribedBurns();
            if (calendar == CalendarStep.EnterFireSeason) ActivateCompletedTraining();
            RebuildForNewFire(calendar == CalendarStep.NextFire ? retainUnitPose : null, announce: true);
            NotifyCheckpoint(CheckpointReason.Calendar);
            return calendar;
        }

        /// <summary>결과 화면의 「다음 화재로」 — 번호를 올리고 판을 새로 세운다.</summary>
        public void StartNextFire(Action<Unit, Unit> retainUnitPose = null)
        {
            bool betweenFires = Mission.Phase == MissionPhase.Report && Mission.Season.IsFireSeason && !Mission.Season.Expired;
            Mission.BeginNextFire();
            RebuildForNewFire(betweenFires ? retainUnitPose : null);
            NotifyCheckpoint(CheckpointReason.Calendar);
        }

        /// <summary>
        /// 판을 새로 세운다(미션 번호는 안 건드린다). 지형과 방화선은 남기고 화재 흔적만 지운다 — 비화재 계절에 판 방화선이
        /// 여름 첫 불에 지워지면 그 계절에 할 일이 없어진다. 유닛을 새로 배치하는 이 순간이 상점 구매가 반영되는 지점이다.
        /// 계절을 아는 것은 여기다 — 유닛 레이어는 결과값만 받는다(겨울에는 긴급 이탈이 없어 진동할 자리가 없으므로 계획을 접어 둔다).
        /// </summary>
        public void RebuildForNewFire() => RebuildForNewFire(null);

        public bool TryOrderPrescribedBurn(IReadOnlyList<Vector2Int> cells, out string message) =>
            TryEditPrescribedBurn(cells, remove: false, out message);

        public bool TryEditPrescribedBurn(IReadOnlyList<Vector2Int> cells, bool remove, out string message)
        {
            if (Mission.Phase != MissionPhase.OffSeason)
            {
                message = "계획 소각은 겨울에만 할 수 있습니다.";
                return false;
            }

            CrewSquad worker = null;
            foreach (Unit unit in Units.Selected)
                if (unit is CrewSquad { Lost: false, IsTraining: false } crew) { worker = crew; break; }
            if (worker == null)
            {
                message = "계획 소각을 맡길 대원 분대를 선택하세요.";
                return false;
            }

            if (remove)
            {
                int removed = worker.RemovePrescribedBurn(cells);
                message = removed > 0
                    ? $"{worker.Name} · 소각 계획 {removed}칸 제거"
                    : "선택한 대원의 소각 계획에 뺄 칸이 없습니다.";
                return removed > 0;
            }

            var assigned = new HashSet<Vector2Int>();
            foreach (CrewSquad crew in Units.Crews)
            {
                if (!crew.HasPrescribedBurnPlan) continue;
                for (int i = crew.PlanIndex; i < crew.PlannedCells.Count; i++)
                    assigned.Add(crew.PlannedCells[i]);
            }

            var eligible = new List<Vector2Int>();
            foreach (Vector2Int cell in cells)
                if (Grid.CanPrescribedBurn(cell) && assigned.Add(cell)) eligible.Add(cell);
            if (eligible.Count == 0)
            {
                message = "새로 소각할 수 있는 칸을 칠하세요.";
                return false;
            }

            worker.AppendPrescribedBurn(eligible);
            message = $"{worker.Name} · 소각 계획 {eligible.Count}칸 추가";
            return true;
        }

        private void RebuildForNewFire(Action<Unit, Unit> retainUnitPose, bool announce = false)
        {
            SyncSprinklerCoverage();
            Grid.ResetForNextFire();
            BuildUnits(retainUnitPose, announce);
        }

        /// <summary>
        /// 진행 중 편성이 다시 세워질 때 — 지난 편성 · 새 편성. 그 사이에 구매 · 재배정이 있었을 때만(= 어디에 새 장비가 놓였는지 알릴 일이
        /// 있을 때만) 불린다. 새 게임 · 불러오기 · 검사의 직접 재구성은 알리지 않는다.
        /// </summary>
        public event Action<UnitManager, UnitManager> FleetPlaced;

        /// <summary>편성(유닛)만 다시 세운다. 지도는 안 건드린다 — 다음 화재 · 겨울 · 여름 복귀는 <see cref="RebuildForNewFire"/>가, 발화 대기 중 변경의 반영은 발화 순간에 이 함수가 부른다.</summary>
        private void BuildUnits(Action<Unit, Unit> retainUnitPose, bool announce = false)
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.Roster);
            UnitManager previous = Units;
            bool changed = previous.BuiltFleetRevision != Profile.FleetRevision;
            Units = new UnitManager(Grid, Config, Profile, stationStorage, UsesAirBases);
            foreach (VillageFacility facility in villageFacilities)
                if (facility.Kind == VillageFacilityKind.WaterTank) Units.AddWaterTank(facility.Cell);
            if (retainUnitPose != null) Units.RetainSurvivorPositions(previous, retainUnitPose);
            Units.PlanHoldSeconds = Config.PlanHoldSecondsFor(Mission.Season.IsFireSeason);
            Units.CrewFirebreakWidth = Config.CrewFirebreakWidthFor(Mission.Season.IsFireSeason);
            RestoreFleetTraining();

            SyncShopYear();
            if (announce && changed) FleetPlaced?.Invoke(previous, Units);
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
            DiscardMission();
            IgnitionSeed = ignitionSeed;
            Mission = new Mission(Config, ignitionSeed, Profile) { DeferSettlement = deferSettlements };
        }

        /// <summary>
        /// 새 게임 — 판을 넘어 유지되는 것을 전부 처음으로 되돌린다(지형 재생성으로 방화선 삭제 · 포인트와 레벨 0 · 새 미션 ·
        /// 새 장부). 객체는 그대로 두고 안을 바꾼다(<see cref="Apply"/>와 같은 이유). 타이틀에서 개발용 시작 설정이 포인트를
        /// 미리 줬어도 새 게임은 깨끗하게 시작한다.
        /// </summary>
        /// <summary>
        /// 새 게임 도시의 생성기 판 — 늘 최신(<see cref="CityLayout.LatestGenerator"/>). 검사만 바꾼다(옛 도시 저장을 만들거나 옛 도시 규칙을 볼 때 1).
        /// </summary>
        public static int CityGeneratorForNewGames { get; set; } = CityLayout.LatestGenerator;

        /// <summary>도시 저장을 이 빌드의 생성기로 다시 만들 수 없을 때의 안내(2026-12-14 사용자 지시 문구).</summary>
        public const string OldCitySaveRefusal = "이전 버전 도시 저장은 불러올 수 없어요.";

        public void NewGame(int newIgnitionSeed)
        {
            if (Grid.MeasurementMode) Grid.SetMeasurementMode(false);
            // 도시 화재 규칙의 새 게임은 늘 도시 지도다 — 옛 숲 저장을 이어 하던 세션이면 격자를 새로 만든다(러너가 렌더러를 다시 묶는다).
            // 옛 도시 저장(생성기 v1)을 이어 하던 세션도 새 게임은 지금 생성기로 다시 만든다(2026-12-14).
            if (CityFires && (Grid.Kind != MapKind.City || Grid.CityGenerator != CityGeneratorForNewGames))
                Grid = new FireGrid(Config, MapKind.City, CityGeneratorForNewGames);
            Grid.ResetForNewGame();
            Profile.ImportState(new ProfileState());
            training.Clear();
            villageFacilities.Clear();

            DiscardMission();
            IgnitionSeed = newIgnitionSeed;
            Mission = new Mission(Config, newIgnitionSeed, Profile) { DeferSettlement = deferSettlements };
            RebuildForNewFire();
            RestoreWildfireGate(false);
            RebuildBuildingFires(newGame: true);
        }

        /// <summary>
        /// 구매 직후 · 새 게임 시작 등 러너가 직접 저장 시점을 알릴 때. <b>확정 못 한 정산이 있으면 미룬다</b> — 그 판의 포인트 · 장부가
        /// 아직 안 들어가 지금 저장하면 그 돈이 빠진다(저장 형식은 확정 전 값을 담지 않는다). 확정이 끝나고 저장할 수 있는
        /// 단계가 되면 <see cref="PollSettlements"/>가 미룬 저장 시점을 한 번 알린다.
        /// </summary>
        public void NotifyCheckpoint(CheckpointReason reason)
        {
            if (Mission.HasPendingSettlement)
            {
                if (!checkpointDeferred) deferredCheckpoint = reason;
                checkpointDeferred = true;
                return;
            }
            if (CanCapture) checkpointDeferred = false;
            Checkpoint?.Invoke(reason);
        }

        private bool checkpointDeferred;
        private CheckpointReason deferredCheckpoint;

        /// <summary>
        /// 참이면 정산이 방치 그림자를 기다리지 않는다(확정을 미룬다) — 게임 러너가 켠다. 거짓(기본)이면 옛 동작대로 정산 순간에
        /// 기다린다. 미션을 새로 만들 때마다(새 게임 · 불러오기 · 개발용 시작) 이 값을 넘긴다.
        /// </summary>
        public bool DeferSettlements
        {
            get => deferSettlements;
            set { deferSettlements = value; Mission.DeferSettlement = value; }
        }
        private bool deferSettlements;

        /// <summary>미룬 저장 시점이 있나(계기 · 프로브).</summary>
        public bool CheckpointDeferred => checkpointDeferred;

        /// <summary>확정을 기다리는 정산이 있나.</summary>
        public bool HasPendingSettlement => Mission.HasPendingSettlement;

        /// <summary>
        /// 방치 그림자가 끝난 정산을 확정하고(기다리지 않는다), 미뤄 둔 저장 시점이 있으면 지금 저장할 수 있을 때 알린다.
        /// <see cref="Advance"/>가 매 틱 부르고, 러너는 일시정지 · 메뉴 중에도 매 프레임 부른다 — 계산이 끝나는 순간 영수증과
        /// 포인트가 확정값으로 바뀌게. 확정한 건수를 돌려준다.
        /// </summary>
        public int PollSettlements()
        {
            int confirmed = Mission.ConfirmReadySettlements();
            if (checkpointDeferred && !Mission.HasPendingSettlement && CanCapture)
            {
                checkpointDeferred = false;
                Checkpoint?.Invoke(deferredCheckpoint);
            }
            return confirmed;
        }

        /// <summary>이 세션의 미션을 버리기 전에 — 확정 못 한 정산과 도는 방치 그림자를 취소한다(새 게임 · 불러오기 · 개발용 시작).</summary>
        private void DiscardMission()
        {
            Mission?.DiscardPendingSettlements();
            checkpointDeferred = false;
        }

        public bool TryBuyGarage(Vector2Int entrance, out string message, bool allowDuringSeason = false)
        {
            if (!CanManageStations(out message, allowDuringSeason)) return false;
            FireStation site = Units.GetGarageSites(Grid).Find(candidate => candidate.Cell == entrance);
            if (site == null)
            {
                message = "지도에 표시된 소방서를 선택해 주세요.";
                return false;
            }
            if (!site.HasGarageAccess)
            {
                message = "이 소방서는 차고 출입로를 확보할 수 없습니다.";
                return false;
            }

            if (!Profile.TryBuyGarage(entrance, out message)) return false;
            NotifyCheckpoint(CheckpointReason.Purchase);
            return true;
        }

        internal bool TryBuyTruckForStation(int station, out string message)
        {
            if (!CanManageStations(out message, allowDuringSeason: true) ||
                !Profile.TryBuyTruckForStation(station, Config, out message)) return false;
            NotifyCheckpoint(CheckpointReason.Purchase);
            return true;
        }

        internal bool TryBuyAirStation(int station, out string message)
        {
            if (!CanManageStations(out message, allowDuringSeason: true)) return false;
            FireStation site = Units.GetAirSites(Grid).Find(candidate => candidate.AirStationId == station);
            if (site == null)
            {
                message = "지도에 표시된 항공 기지를 선택해 주세요.";
                return false;
            }
            if (!Profile.TryBuyAirStation(site, out message)) return false;
            NotifyCheckpoint(CheckpointReason.Purchase);
            return true;
        }

        internal bool TryBuyAircraft(UpgradeKind kind, int station, out string message)
        {
            if (!CanManageStations(out message, allowDuringSeason: true) ||
                !Profile.TryBuyAircraft(kind, station, AirSites, out message)) return false;
            NotifyCheckpoint(CheckpointReason.Purchase);
            return true;
        }

        internal bool TryAssignAircraft(AircraftKind kind, int ordinal, int station, out string message)
        {
            if (!CanManageStations(out message, allowDuringSeason: true) ||
                !Profile.TryAssignAircraft(kind, ordinal, station, out message)) return false;
            NotifyCheckpoint(CheckpointReason.StationAssignment);
            return true;
        }

        public bool TryAssignTruck(int truck, int station, out string message)
        {
            if (!CanManageStations(out message)) return false;
            TruckAssignmentResult result = AssignTruck(truck, station);
            message = result switch
            {
                TruckAssignmentResult.SameStation => "이미 이 기지에 배정되어 있다.",
                TruckAssignmentResult.Full => "선택한 차고에 빈 자리가 없다.",
                TruckAssignmentResult.Assigned => "소방차 배정을 변경했다. 다음 화재부터 반영된다.",
                _ => "소방차와 보유 기지를 선택해 주세요.",
            };
            return result == TruckAssignmentResult.Assigned;
        }

        internal TruckAssignmentResult AssignTruck(int truck, int station, bool allowDuringSeason = false)
        {
            if (!CanManageStations(out _, allowDuringSeason)) return TruckAssignmentResult.Invalid;
            TruckAssignmentResult result = Profile.AssignTruck(truck, station, Config);
            if (result == TruckAssignmentResult.Assigned) NotifyCheckpoint(CheckpointReason.StationAssignment);
            return result;
        }

        private bool CanManageStations(out string message, bool allowDuringSeason = false)
        {
            bool canManage = Mission.Phase is MissionPhase.Report or MissionPhase.OffSeason ||
                             (allowDuringSeason && Mission.Phase is MissionPhase.Active or MissionPhase.Standby);
            message = canManage ? "" : "소방서 관리는 정산과 겨울에 할 수 있다.";
            return canManage;
        }

        public void AcknowledgeYearSummary()
        {
            Mission.AcknowledgeYearSummary();
            NotifyCheckpoint(CheckpointReason.Calendar);
        }

        // ── 저장 · 불러오기 ─────────────────────────────────────────

        /// <summary>
        /// 지금 저장할 수 있는가. <b>판 도중(Active)은 안 된다</b> — 40,000셀 화재 상태 · 유닛 · 방치 그림자 워커가 얽혀 있다.
        /// 개발용 측정 모드(M)도 안 된다(지도가 다르다).
        /// </summary>
        public bool CanCapture => Mission.Phase != MissionPhase.Active && !Grid.MeasurementMode;

        /// <summary>
        /// 스냅샷을 만든다. <see cref="CanCapture"/>가 거짓이면 <c>null</c>.
        /// Report의 결과와 남은 유예도 그대로 저장한다.
        /// </summary>
        public GameSnapshot Capture()
        {
            if (!CanCapture) return null;
            // 확정 못 한 정산이 있으면 확정을 기다린 뒤 저장한다 — 포인트 · 장부가 빠진 채 저장하지 않는다. 자동 저장은 여기 오기 전에
            // 미뤄지므로(NotifyCheckpoint) 기다리는 것은 「저장하고 타이틀로」 · 종료 같은 명시 저장뿐이다.
            if (Mission.HasPendingSettlement) Mission.ConfirmReadySettlements(wait: true);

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
                    mapKind = (int)Grid.Kind,
                    cityGenerator = Grid.CityGenerator,
                },
                calendar = new CalendarState
                {
                    season = (int)Mission.Season.Season,
                    year = Mission.Season.Year,
                    clockGameMinutes = Mission.Season.ElapsedGameMinutes,
                    missionIndex = Mission.MissionIndex,
                    phase = (int)Mission.Phase,
                    ignitionSeed = IgnitionSeed,
                    phaseClock = Mission.PhaseClockSeconds,
                    armed = Mission.IsArmed,
                    ignitionRandom = Mission.ExportRandomState(),
                },
                profile = Profile.ExportState(),
                ledger = Mission.Ledger.ExportState(),
                grid = new GridCheckpointState
                {
                    simulationSeconds = Grid.SimClock, fireScale = Grid.FireScale,
                    spotRandom = Grid.ExportSpotRandomState(),
                },
                mission = Mission.ExportDetails(),
                pendingYear = Mission.LastYearSummary,
                wildfireUnlocked = WildfireUnlocked,
                buildings = Buildings?.ExportState() ?? new BuildingFiresState(),
                returnFires = CaptureReturnFires(),
                supplyOrders = CaptureSupplyOrders(),
                hydrantHoses = Units?.CaptureHydrantHoses() ?? new List<HydrantHoseRecord>(),
                crews = Units?.CaptureCrews() ?? new List<CrewRecord>(),
                hoseBlocks = Units?.CaptureHoseBlocks() ?? new List<HoseBlockRecord>(),
                firebreaks = Grid.ExportFirebreaks(),
                winter = CaptureWinterPreparation(),
            };
        }

        private List<ReturnFireRecord> CaptureReturnFires()
        {
            var list = new List<ReturnFireRecord>();
            if (Units == null) return list;
            for (int i = 0; i < Units.Trucks.Count; i++)
                if (Units.Trucks[i].ReturnBuildingId >= 0) list.Add(new ReturnFireRecord { index = i, buildingId = Units.Trucks[i].ReturnBuildingId });
            for (int i = 0; i < Units.LadderTrucks.Count; i++)
                if (Units.LadderTrucks[i].ReturnBuildingId >= 0) list.Add(new ReturnFireRecord { ladder = true, index = i, buildingId = Units.LadderTrucks[i].ReturnBuildingId });
            for (int i = 0; i < Units.WaterTenders.Count; i++)
                if (Units.WaterTenders[i].ReturnBuildingId >= 0) list.Add(new ReturnFireRecord { tender = true, index = i, buildingId = Units.WaterTenders[i].ReturnBuildingId });
            return list;
        }

        private List<SupplyOrderRecord> CaptureSupplyOrders()
        {
            var list = new List<SupplyOrderRecord>();
            if (Units == null) return list;
            int IndexOf<T>(IReadOnlyList<T> all, FireTruck one) where T : FireTruck
            {
                for (int k = 0; k < all.Count; k++) if (all[k] == one) return k;
                return -1;
            }
            void Add(bool tender, int index, FireTruck truck)
            {
                if (truck.AssignedLadder is { } ladder && IndexOf(Units.LadderTrucks, ladder) is var k and >= 0)
                    list.Add(new SupplyOrderRecord { tender = tender, index = index, target = k });
                else if (truck.AssignedTruck is { } mate && IndexOf(Units.Trucks, mate) is var m and >= 0)
                    list.Add(new SupplyOrderRecord { tender = tender, index = index, toTruck = true, target = m });
                foreach (FireTruck extra in truck.ExtraHoseTargets)
                    if (IndexOf(Units.Trucks, extra) is var x and >= 0)
                        list.Add(new SupplyOrderRecord { tender = tender, index = index, toTruck = true, target = x, extra = true });
            }
            for (int i = 0; i < Units.Trucks.Count; i++) Add(false, i, Units.Trucks[i]);
            for (int i = 0; i < Units.WaterTenders.Count; i++) Add(true, i, Units.WaterTenders[i]);
            return list;
        }

        private void RestoreSupplyOrders(List<SupplyOrderRecord> records)
        {
            if (records == null || Units == null) return;
            foreach (SupplyOrderRecord record in records)
            {
                if (record == null || record.index < 0 || record.target < 0) continue;
                if (record.index >= (record.tender ? Units.WaterTenders.Count : Units.Trucks.Count)) continue;
                FireTruck truck = record.tender ? Units.WaterTenders[record.index] : Units.Trucks[record.index];
                if (record.extra)
                {
                    if (record.target < Units.Trucks.Count) Units.AddExtraHose(truck, Units.Trucks[record.target]);
                }
                else if (record.toTruck)
                {
                    if (record.target < Units.Trucks.Count) Units.AssignSupplyTruck(truck, Units.Trucks[record.target]);
                }
                else if (record.target < Units.LadderTrucks.Count) Units.AssignSupply(truck, Units.LadderTrucks[record.target]);
            }
        }

        private void RestoreReturnFires(List<ReturnFireRecord> records)
        {
            if (records == null || Units == null || Buildings == null) return;
            foreach (ReturnFireRecord record in records)
            {
                if (record == null || record.buildingId < 0 || record.buildingId >= Buildings.All.Count) continue;
                int count = record.tender ? Units.WaterTenders.Count : record.ladder ? Units.LadderTrucks.Count : Units.Trucks.Count;
                if (record.index < 0 || record.index >= count) continue;
                FireTruck truck = record.tender ? Units.WaterTenders[record.index] : record.ladder ? Units.LadderTrucks[record.index] : Units.Trucks[record.index];
                truck.RestoreReturnFire(record.buildingId);
            }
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
        /// 저장한 지도와 상태를 먼저 검증한 뒤 교체한다. 프로필 객체는 유지한다.
        /// 두 번째 인자는 이전 호출부 호환용이며 형식 2의 저장된 발화 시드를 덮어쓰지 않는다.
        /// </summary>
        public ApplyResult Apply(GameSnapshot snapshot, int newIgnitionSeed)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            // 먼저 별도 후보 지도를 재생성/검증한다. 실패한 이어하기가 지금 상태를 지우지 않게 한다.
            SimConfig candidateConfig = UnityEngine.Object.Instantiate(Config);
            FireGrid candidate;
            try
            {
                candidateConfig.RestoreWorldIdentity(snapshot.world.mapSeed, snapshot.world.gridWidth, snapshot.world.gridHeight);
                if (!Enum.IsDefined(typeof(MapKind), snapshot.world.mapKind))
                    throw new InvalidOperationException("저장한 지도 종류를 이 빌드에서 알 수 없다.");
                var kind = (MapKind)snapshot.world.mapKind;
                int generator = Mathf.Max(1, snapshot.world.cityGenerator);
                // 도시 생성기 판(2026-12-14 · 도시 다시 짓기 B1) — 옛 판은 그 판으로 다시 만든다. 이 빌드가 모르는 판이거나 다시 만든 지도가 안 맞으면 막는다.
                if (kind == MapKind.City && generator > CityLayout.LatestGenerator)
                    throw new InvalidOperationException(OldCitySaveRefusal + " (이 빌드보다 새 도시)");
                candidate = kind == MapKind.City
                    ? new FireGrid(candidateConfig, kind, generator)
                    : new FireGrid(candidateConfig, kind);
                if (candidate.MapSignature() != snapshot.world.mapSignature)
                    throw new InvalidOperationException(kind == MapKind.City
                        ? OldCitySaveRefusal + " 원래 저장은 보존했다."
                        : "저장한 지도를 이 빌드에서 재현할 수 없다. 원래 저장은 보존했다.");
                if (!CheckpointRandom.IsValid(snapshot.calendar.ignitionRandom) || !CheckpointRandom.IsValid(snapshot.grid.spotRandom))
                    throw new InvalidOperationException("저장한 난수 상태를 읽을 수 없다.");
                ValidateAirBases(snapshot.profile, candidate, candidateConfig);
                ValidateStations(snapshot.profile, candidate, candidateConfig);
                ValidateBuildingFires(snapshot.buildings, candidate, candidateConfig);
            }
            catch
            {
                ReleaseConfig(candidateConfig);
                throw;
            }

            if (ownsRuntimeConfig) ReleaseConfig(Config);
            Config = candidateConfig;
            ownsRuntimeConfig = true;
            DiscardMission();   // 검증을 통과한 뒤에만 — 실패한 이어하기는 지금 게임의 확정 대기를 건드리지 않는다
            Grid = candidate;
            Grid.ImportFirebreaks(snapshot.firebreaks);
            Profile.ImportState(snapshot.profile);
            training.Clear();
            villageFacilities.Clear();
            IgnitionSeed = snapshot.calendar.ignitionSeed;
            Mission = new Mission(Config, IgnitionSeed, Profile) { DeferSettlement = deferSettlements };
            Mission.ImportCheckpoint(snapshot.calendar);
            Mission.ImportDetails(snapshot.mission);
            Mission.Ledger.ImportState(snapshot.ledger);
            Mission.ImportPendingYearSummary(snapshot.pendingYear);
            RestoreWildfireGate(snapshot.wildfireUnlocked);

            string notice = "";
            if (snapshot.migratedFromVersion1)
            {
                notice = "이전 저장을 불러왔다. 이전 형식에 없던 난수 진행과 정산 세부값은 초기화했다.";
                if (Mission.Phase == MissionPhase.Report)
                {
                    snapshot.calendar.phaseClock = Config.ReportGraceSeconds;
                    Mission.ImportCheckpoint(snapshot.calendar);
                    if (Mission.TryAdvanceCalendar() == CalendarStep.None) Mission.BeginNextFire();
                }
            }
            RebuildForNewFire();
            RestoreWinterPreparation(snapshot.winter);
            Grid.RestoreCheckpoint(snapshot.grid.simulationSeconds, snapshot.grid.fireScale, snapshot.grid.spotRandom);
            RebuildBuildingFires(newGame: false);
            if (Buildings != null && snapshot.buildings is { present: true }) Buildings.ImportState(snapshot.buildings);
            RestoreReturnFires(snapshot.returnFires);
            RestoreSupplyOrders(snapshot.supplyOrders);
            Units?.RestoreHoses(snapshot.hydrantHoses, snapshot.hoseBlocks);
            Units?.RestoreCrews(snapshot.crews);
            if (UsesAirBases)
            {
                foreach (UpgradeKind facility in new[] { UpgradeKind.HelipadStation, UpgradeKind.RunwayStation })
                {
                    if (!Profile.HasWaitingAircraft(facility)) continue;
                    if (notice.Length > 0) notice += " ";
                    notice += $"배정할 {PlayerProfile.FacilityName(facility)} 자리가 없습니다. 항공기는 배정 대기 중입니다.";
                }
            }
            return new ApplyResult(false, notice);
        }

        private void ValidateAirBases(ProfileState state, FireGrid grid, SimConfig config)
        {
            if ((state.airStations?.Count ?? 0) == 0 && (state.aircraftHomes?.Count ?? 0) == 0) return;
            var validationUnits = new UnitManager(grid, config);
            var sites = validationUnits.GetAirSites(grid);
            var owned = new Dictionary<int, FireStation>();
            foreach (AirStationRecord record in state.airStations ?? new())
            {
                FireStation site = record == null ? null : sites.Find(candidate => candidate.AirStationId == record.id);
                if (site == null || (int)site.FacilityItem != record.kind || site.Cell != record.cell ||
                    !owned.TryAdd(site.AirStationId, site))
                    throw new InvalidOperationException("저장한 항공 기지 위치나 종류가 유효하지 않습니다.");
            }

            var roster = new PlayerProfile(Catalog);
            roster.ImportState(new ProfileState { levels = state.levels });
            var seen = new HashSet<(AircraftKind, int)>();
            var used = new Dictionary<int, int>();
            foreach (AircraftHomeRecord record in state.aircraftHomes ?? new())
            {
                if (record == null || !Enum.IsDefined(typeof(AircraftKind), record.kind))
                    throw new InvalidOperationException("저장한 항공기 종류가 유효하지 않습니다.");
                AircraftKind kind = (AircraftKind)record.kind;
                if (record.ordinal < 0 || record.ordinal >= roster.AircraftCount(kind) ||
                    !seen.Add((kind, record.ordinal)) || !owned.TryGetValue(record.station, out FireStation site) ||
                    site.FacilityItem != PlayerProfile.RequiredFacility(kind))
                    throw new InvalidOperationException("저장한 항공기 배정이 유효하지 않습니다.");
                used.TryGetValue(record.station, out int count);
                if (count >= roster.AirStationCapacity(site.FacilityItem))
                    throw new InvalidOperationException("저장한 항공 기지의 수용량을 초과합니다.");
                used[record.station] = count + 1;
            }
        }

        private void ValidateStations(ProfileState state, FireGrid grid, SimConfig config)
        {
            if ((state.garages == null || state.garages.Count == 0) &&
                (state.truckStations == null || state.truckStations.Length == 0)) return;

            var profile = new PlayerProfile(Catalog);
            profile.ImportState(state);
            var candidates = FireStation.FindGarageSites(grid, config, new FireStation(grid));
            if (profile.Garages.Count > candidates.Count)
                throw new InvalidOperationException("저장한 소방서 위치가 유효하지 않다.");

            var seen = new HashSet<Vector2Int>();
            foreach (Vector2Int entrance in profile.Garages)
                if (!seen.Add(entrance) || !candidates.Exists(site => site.Cell == entrance))
                    throw new InvalidOperationException("저장한 소방서 위치가 유효하지 않다.");

            foreach (int station in state.truckStations ?? Array.Empty<int>())
                if (station < 0 || station > seen.Count)
                    throw new InvalidOperationException("저장한 소방차의 소속 기지가 유효하지 않다.");

            for (int station = 1; station <= seen.Count; station++)
                if (profile.TrucksAtStation(station, config) > profile.GarageCapacity)
                    throw new InvalidOperationException("저장한 차고의 수용량을 초과한다.");
        }

        private static void ReleaseConfig(SimConfig config)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(config);
            else UnityEngine.Object.DestroyImmediate(config);
        }

        public void Dispose()
        {
            DiscardMission();
            if (!ownsRuntimeConfig) return;
            ReleaseConfig(Config);
            ownsRuntimeConfig = false;
        }
    }
}
