using System;
using System.Collections;
using System.IO;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private const int M3WinterPoints = 40000;
        private static bool openedM3Launch;

        private bool OpenM3Launch()
        {
            string[] arguments = Environment.GetCommandLineArgs();
            int option = Array.IndexOf(arguments, "-m3launch");
            if (option < 0 || openedM3Launch) return false;
            openedM3Launch = true;

            string scenario = option + 1 < arguments.Length ? arguments[option + 1] : "";
            string checkPath = CommandLineValue("-m3launchcheck");
            try
            {
                if (scenario is not ("tutorial" or "winter" or "summer2" or "summer6" or "uicheck" or "city-fires3" or "city-heli" or "city-winter1" or "city-mixed3" or "city-tour" or "city-river" or "fire-look-all" or "fire-pace-all" or "unit-auto-all" or "osm-city-all" or "perf-pass-all" or "ladder-all" or "hydrant-all" or "supply-click-all" or "railway-all" or "crew-all" or "crew-tune-all" or "spray-aim-all" or "aircraft-all" or "aircraft-power-all"))
                    throw new ArgumentException("실행 모드는 tutorial, winter, summer2, summer6, uicheck, city-fires3, city-heli, city-winter1, city-mixed3, city-tour, city-river, fire-look-all, fire-pace-all, unit-auto-all, osm-city-all, perf-pass-all, ladder-all, hydrant-all, supply-click-all, railway-all, crew-all, crew-tune-all, spray-aim-all, aircraft-all, aircraft-power-all 중 하나여야 합니다.");
                if (selfTestMode != null || performanceLabel != null)
                    throw new ArgumentException("플레이 확인 실행기와 자동 검사 모드를 함께 사용할 수 없습니다.");
                if (string.IsNullOrWhiteSpace(SaveService.DirectoryOverride) ||
                    SaveService.DirectoryOverride.StartsWith("-", StringComparison.Ordinal) ||
                    string.Equals(FullDirectory(SaveService.DirectoryOverride), FullDirectory(Application.persistentDataPath),
                        StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("플레이 확인 실행기는 별도 -m1savedir 폴더가 필요합니다.");

                if (!string.IsNullOrWhiteSpace(checkPath)) Application.runInBackground = true;

                UserSettings settings = UserSettings.Current;
                settings.tutorialFinished = scenario != "tutorial";
                settings.tutorialStep = settings.tutorialSeed = 0;
                settings.winterTutorialFinished = scenario is "summer2" or "summer6" or "uicheck" or "city-fires3" or "city-heli" or "city-mixed3" or "city-tour" or "city-river" or "fire-look-all" or "fire-pace-all" or "unit-auto-all" or "osm-city-all" or "perf-pass-all" or "ladder-all" or "hydrant-all" or "supply-click-all" or "railway-all" or "crew-all" or "crew-tune-all" or "spray-aim-all" or "aircraft-all" or "aircraft-power-all";
                settings.winterTutorialStep = settings.winterTutorialSeed = 0;
                settings.disableTips = false;
                settings.seenTipMask = 0;
                settings.defaultTimeScaleIndex = 0;

                StartNewGame(saveOnStart: false);
                // 실행기 카메라(2026-12-21) — 준비 단계가 카메라를 맞추면 그 자리를 기억한다. 준비는 Start의 InitShell 안에서 돌고, 그 뒤 Start가
                // FitCameraToGrid로 지도 전체를 다시 맞추므로 FinishM3Launch 첫 프레임 뒤에 이 자리로 되돌린다(13에서 찾은 원인이 06~12에도 있었다).
                Vector3 focusBefore = cameraFocus;
                float zoomBefore = zoomVisibleCells, yawBefore = cameraYaw;
                if (scenario == "winter") PrepareM3Winter();
                else if (scenario == "summer2") PrepareM3SecondSummer();
                else if (scenario == "summer6") PrepareM3SixthSummer();
                else if (scenario == "uicheck") PrepareUiSummerScenario();
                else if (scenario == "city-fires3") PrepareCityFires(3);
                else if (scenario == "city-heli") PrepareCityHeli();
                else if (scenario == "city-winter1") PrepareCityWinter();
                else if (scenario == "city-mixed3") PrepareCityMixed();
                else if (scenario == "city-tour") PrepareCityTour();
                else if (scenario == "city-river") PrepareCityRiver();
                else if (scenario == "fire-look-all") PrepareFireLookAll();
                else if (scenario == "fire-pace-all") PrepareFirePaceAll();
                else if (scenario == "unit-auto-all") PrepareUnitAutoAll();
                else if (scenario == "osm-city-all") PrepareOsmCityAll();
                else if (scenario == "perf-pass-all") PreparePerfPassAll();
                else if (scenario == "ladder-all") PrepareLadderAll();
                else if (scenario == "hydrant-all") PrepareHydrantAll();
                else if (scenario == "supply-click-all") PrepareSupplyClickAll();
                else if (scenario == "railway-all") PrepareRailwayAll();
                else if (scenario == "crew-all") PrepareCrewAll();
                else if (scenario == "crew-tune-all") PrepareCrewTuneAll();
                else if (scenario == "spray-aim-all") PrepareSprayAimAll();
                else if (scenario == "aircraft-all") PrepareAircraftAll();
                else if (scenario == "aircraft-power-all") PrepareAircraftPowerAll();
                bool cameraSet = (cameraFocus - focusBefore).sqrMagnitude > 1e-4f || !Mathf.Approximately(zoomVisibleCells, zoomBefore) || !Mathf.Approximately(cameraYaw, yawBefore);
                m3LaunchCameraIntent = cameraSet ? (CameraCenterCell(), zoomVisibleCells, cameraYaw) : null;
                if (cameraSet)
                {
                    Vector3 focus = cameraFocus;
                    float zoom = zoomVisibleCells, yaw = cameraYaw;
                    m3LaunchCamera = () => { cameraFocus = focus; zoomVisibleCells = zoom; cameraYaw = yaw; ApplyCamera(); };
                }
                paused = scenario is "winter";

                if (!UserSettings.Save()) throw new IOException("플레이 확인 설정을 저장하지 못했습니다.");
                autoSaver.Enabled = true;
                // 산불이 붙어 판이 진행 중이면(fire-look-all · perf-pass-all) 저장은 설계상 다음 체크포인트까지 미뤄진다 — 그때는 시작 저장을 건너뛴다(2026-12-20).
                bool startSave = session.CanCapture;
                if (startSave && !autoSaver.SaveNow()) throw new IOException("플레이 확인 시작 상태를 저장하지 못했습니다.");
                toastUntil = 0f;
                StartCoroutine(FinishM3Launch(scenario, checkPath));
            }
            catch (Exception e)
            {
                autoSaver.Enabled = false;
                shellMode = ShellMode.Title;
                titleMessage = e.Message;
                ReportM3Launch(scenario, checkPath, passed: false, e.Message);
            }
            return true;
        }

        // ── 도시 화재 1단계 확인용 실행기(2026-12-12) ───────────────────────
        // ① 새 게임(튜토리얼 켜짐)은 「tutorial」이 그대로 맡는다(게임 러너는 도시 화재 규칙이다). ②~④는 새 게임의 첫 불 예약(게임 2분)을 지우고 정해 둔 불만 놓는다.

        /// <summary>
        /// ② 1년 차 여름 발화 대기 · 건물 불 count곳 동시 — 본부 소방차가 저절로 달려가지 않는 거리(본부에서 22~50칸)의 낮은 · 고층 건물,
        /// 서로 15칸 이상 떨어진 것. 가까우면 본부 차가 명령 없이 바로 꺼 버린다.
        /// </summary>
        private void PrepareCityFires(int count)
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            var picked = new System.Collections.Generic.List<Building>();
            foreach (Building b in fires.All.Where(b => b.CanIgnite).OrderBy(b => Vector2.Distance(b.Center, hq)))
            {
                float d = Vector2.Distance(b.Center, hq);
                if (d < 22f || d > 50f || picked.Any(p => Vector2.Distance(p.Center, b.Center) < 15f)) continue;
                picked.Add(b);
                if (picked.Count == count) break;
            }
            if (picked.Count < count) throw new InvalidOperationException($"불을 놓을 건물을 {count}곳 찾지 못했습니다.");
            foreach (Building b in picked) fires.IgniteForTest(b);
        }

        /// <summary>
        /// ⑤ 1년 차 여름 발화 대기 · 도심 고층 건물 불 1 + 주택가 건물 불 2(2026-12-14). 본부에서 22~60칸, 서로 15칸 이상 — 본부 차가 저절로 안 간다.
        /// </summary>
        private void PrepareCityMixed()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            CityLayout city = session.City;
            fires.ScheduleFirstFire(-1f);
            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            bool Far(Building b) => Vector2.Distance(b.Center, hq) is >= 22f and <= 60f;
            var picked = new System.Collections.Generic.List<Building>();
            Building tower = fires.All.Where(b => b.CanIgnite && b.Height != BuildingHeight.Low && Far(b) &&
                    city.ZoneAt(b.Footprint.x, b.Footprint.y) == CityZone.Downtown)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault() ?? throw new InvalidOperationException("불을 놓을 도심 고층 건물이 없습니다.");
            picked.Add(tower);
            foreach (Building b in fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Far(b) &&
                         city.ZoneAt(b.Footprint.x, b.Footprint.y) == CityZone.Residential).OrderBy(b => Vector2.Distance(b.Center, hq)))
            {
                if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 15f)) continue;
                picked.Add(b);
                if (picked.Count == 3) break;
            }
            if (picked.Count < 3) throw new InvalidOperationException("불을 놓을 주택가 건물을 두 곳 찾지 못했습니다.");
            foreach (Building b in picked) fires.IgniteForTest(b);
        }

        /// <summary>
        /// ⑥ 도시 둘러보기(도시 다시 짓기 B1 · 2026-12-14) — 1년 차 여름 · 불 없음(첫 불 예약을 지우고 새 건물 불도 끈다) · 1배속 · 카메라는 자유.
        /// 산불은 항공 장비가 없어 안 난다. 상황 팁도 끈다.
        /// </summary>
        private void PrepareCityTour()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            SetSituationTipsDisabled(true);
            timeScaleIndex = 0;
            zoomVisibleCells = 60f;
            CenterCameraOn(Vector2Int.FloorToInt(session.City.Center));
        }

        /// <summary>
        /// ⑦ 강과 숲 가장자리 둘러보기(도시 풍경 B2 · 2026-12-15) — ⑥과 같되 숲 가장자리에 가장 가까운 다리와 그 숲이 함께 보이는 자리에서 시작한다(불 없음 · 1배속).
        /// </summary>
        private void PrepareCityRiver()
        {
            PrepareCityTour();
            CityLayout city = session.City;
            var bridges = new System.Collections.Generic.List<Vector2Int>();
            var edges = new System.Collections.Generic.List<Vector2Int>();
            for (int y = 1; y < grid.Height - 1; y++)
                for (int x = 1; x < grid.Width - 1; x++)
                {
                    if (city.IsBridge(x, y)) bridges.Add(new Vector2Int(x, y));
                    else if (!grid.InCityCell(x, y) && grid.GetCell(x, y).fuel == config.ForestFuel && grid.GetCell(x + 1, y).fuel != config.ForestFuel)
                        edges.Add(new Vector2Int(x, y));
                }
            if (bridges.Count == 0 || edges.Count == 0) throw new InvalidOperationException("다리나 숲 가장자리를 찾지 못했습니다.");
            Vector2Int bridge = bridges.OrderBy(b => edges.Min(e => (e - b).sqrMagnitude)).First();
            Vector2Int edge = edges.OrderBy(e => (e - bridge).sqrMagnitude).First();
            float apart = Vector2Int.Distance(bridge, edge);
            zoomVisibleCells = Mathf.Clamp(apart * 1.6f, 30f, 90f);   // 다리와 숲이 함께 보이는 높이
            CenterCameraOn((bridge + edge) / 2);
            Debug.Log($"[M3 실행기] city-river 다리 {bridge} · 숲 가장자리 {edge} · 거리 {apart:F0}칸 · 확대 {zoomVisibleCells:F0}칸");
        }

        /// <summary>③ 4년 차 여름 발화 대기 — 경헬기와 헬기장 하나를 산 직후(산불 시작 알림 · 안내가 뜬 상태).</summary>
        private void PrepareCityHeli()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(300000f);
            if (!session.TryBuyAirStation(FireStation.FirstAirStation, out string air)) throw new InvalidOperationException(air);
            ShopItem heli = shopCatalog.Find(UpgradeKind.LightHeli);
            if (heli == null || !BuyItem(heli)) throw new InvalidOperationException("경헬기를 사지 못했습니다.");
            if (TickOnce(config.TickInterval) != CalendarStep.None || !session.WildfireUnlocked)
                throw new InvalidOperationException("헬기를 산 뒤 산불이 열리지 않았습니다.");
        }

        /// <summary>④ 1년 차 첫 겨울(안내 켜짐 · 40,000점) · 본부에서 22~35칸 낮은 건물 하나에 불(본부 차가 저절로 안 간다).</summary>
        private void PrepareCityWinter()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            profile.Earn(M3WinterPoints);
            mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            if (TickOnce(config.TickInterval) != CalendarStep.EnterOffSeason)
                throw new InvalidOperationException("1년 차 겨울로 전환하지 못했습니다.");
            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            Building house = fires.All.FirstOrDefault(b => b.CanIgnite && b.Height == BuildingHeight.Low &&
                Vector2.Distance(b.Center, hq) is >= 22f and <= 35f) ?? throw new InvalidOperationException("불을 놓을 집이 없습니다.");
            fires.IgniteForTest(house);
        }

        private static string FullDirectory(string path) => Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        private void PrepareM3Winter()
        {
            int dozerPrice = profile.PriceOf(UpgradeKind.ExtraDozer);
            if (dozerPrice <= 0) throw new InvalidOperationException("첫 겨울 확인에 쓸 불도저가 상점에 없습니다.");
            profile.Earn(M3WinterPoints + dozerPrice);
            if (!profile.TryBuy(UpgradeKind.ExtraDozer, out string purchase))
                throw new InvalidOperationException(purchase);
            mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            if (TickOnce(config.TickInterval) != CalendarStep.EnterOffSeason)
                throw new InvalidOperationException("1년 차 겨울로 전환하지 못했습니다.");
        }

        /// <summary>출입로가 있는 첫 차고 후보를 인수한다(옛 구역 확인 실행기의 준비 — 2026-12-12 구역 잠금을 없애며 차고 인수만 남겼다).</summary>
        private void PrepareM3Garage()
        {
            FireStation site = session.GarageSites.FirstOrDefault(candidate => candidate.HasGarageAccess);
            int price = profile.PriceOf(UpgradeKind.GarageStation);
            if (site == null || price <= 0) throw new InvalidOperationException("인수할 소방서가 없습니다.");
            profile.Earn(price);
            if (!session.TryBuyGarage(site.Cell, out string purchase, allowDuringSeason: true))
                throw new InvalidOperationException(purchase);
        }

        /// <summary>
        /// 2026-12-11 M3 정리 확인용 — 2년 차 여름 첫 발화 대기, 차고 하나 인수, 8배속으로 바로 흐른다. 8배속 장시간 플레이의 순간 멈칫을
        /// 보려는 것이라 불이 여러 곳에서 나야 한다: 이 실행에 한해 매 화재의 동시 발화를 <b>2년 차에 나올 수 있는 최대</b>
        /// (<see cref="SimConfig.MaxSimultaneousIgnitionsAtYear"/> = 2)로 고정한다(<see cref="SimConfig.DebugForceSimultaneous"/>).
        /// 메모리 안에서만이라 저장에 안 남는다 — 이 저장을 나중에 다른 실행으로 이어하면 평소 확률표로 돌아간다.
        /// </summary>
        private void PrepareM3SecondSummer()
        {
            PrepareM3Garage();
            mission.Season.ImportState(Season.Fire, 2, 0f);
            SimConfig.DebugForceSimultaneous = config.MaxSimultaneousIgnitionsAtYear(2);
            timeScaleIndex = 3;   // 1·2·4·8배 중 8배
        }

        /// <summary>
        /// 2026-12-11 확인용 — 6년 차 여름 발화 대기, 8배속. 헬기(경헬기) · 비행기(대형 공중급수기)를 1대씩 사고(기지 배정 대기로 보유)
        /// 차고 하나를 인수한다(2026-12-12 — 옛 구역 해금은 없앴다. 항공 장비를 사면 산불이 열린다). 「자동 저장이 곧 일어나는 상황」은 첫 불의 방치 계산이 끝나자마자 실행기가 그 불을
        /// 꺼서 만든다 — 그 판이 정산되는 프레임에 자동 저장이 돈다(<see cref="FinishM3Launch"/>). 그 뒤는 평소 플레이다.
        /// </summary>
        private void PrepareM3SixthSummer()
        {
            mission.Season.ImportState(Season.Fire, 6, 0f);
            session.SyncShopYear();
            profile.Earn(500000f);
            foreach (UpgradeKind kind in new[] { UpgradeKind.LightHeli, UpgradeKind.Lat })
                if (!profile.TryBuy(kind, out string bought)) throw new InvalidOperationException(bought);
            PrepareM3Garage();
            timeScaleIndex = 3;   // 1·2·4·8배 중 8배
        }

        /// <summary>
        /// summer6 — 첫 불의 방치 계산이 끝나는 순간 그 불을 끈다. 그러면 그 판이 정산 프레임에 바로 확정되고 자동 저장이 그 자리에서 돈다
        /// (계산이 안 끝난 불을 끄면 확정이 다음 불 뒤로 밀려 판 사이 저장이 미뤄진다). 끈 뒤 저장까지 걸린 실시간(초)을 돌려준다(못 하면 −1).
        /// </summary>
        private IEnumerator DouseFirstFireForAutosave(Action<float, int> done)
        {
            float deadline = Time.realtimeSinceStartup + 120f;
            while ((mission.Phase != MissionPhase.Active || !mission.RevenueShadowDone) && Time.realtimeSinceStartup < deadline) yield return null;
            int saves = autoSaver.SaveCount, ignitions = mission.IgnitionCount;
            float doused = Time.realtimeSinceStartup;
            while (mission.Phase == MissionPhase.Active && Time.realtimeSinceStartup < deadline)
            {
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        CellState state = grid.GetCell(x, y).state;
                        if (state == CellState.Burning || state == CellState.Igniting || state == CellState.Smouldering)
                            grid.ApplySuppressionWater(x, y, 1_000_000f);
                    }
                yield return null;
            }
            while (autoSaver.SaveCount == saves && Time.realtimeSinceStartup < deadline) yield return null;
            done(autoSaver.SaveCount > saves ? Time.realtimeSinceStartup - doused : -1f, ignitions);
        }

        private IEnumerator FinishM3Launch(string scenario, string checkPath)
        {
            yield return null;
            m3LaunchCamera?.Invoke();
            m3LaunchCamera = null;
            if (scenario == "winter") { FocusOnGarage(unitManager.Station); m3LaunchCameraIntent = (CameraCenterCell(), zoomVisibleCells, cameraYaw); }
            StartCoroutine(LogM3LaunchCamera(scenario));
            yield return null;

            bool guide = GuidanceVisible && !guidanceCollapsed && GuidancePanelRect().height > GuidanceHeaderHeight;
            bool summer = mission.Season.IsFireSeason && mission.Phase == MissionPhase.Standby;
            bool winter = InWinter && profile.Points == M3WinterPoints && unitManager.Crews.Count > 0 &&
                unitManager.Dozers.Count > 0 && unitManager.Trucks.Count > 0;
            float autosaveAfter = -1f; int ignitions = 0;
            if (scenario == "summer6") yield return DouseFirstFireForAutosave((seconds, count) => { autosaveAfter = seconds; ignitions = count; });
            int expectedYear = scenario switch { "summer2" or "uicheck" => 2, "summer6" => 6, "aircraft-all" or "aircraft-power-all" => 5, "city-heli" or "fire-pace-all" or "unit-auto-all" or "osm-city-all" or "perf-pass-all" or "ladder-all" or "hydrant-all" or "supply-click-all" or "railway-all" or "crew-all" or "crew-tune-all" or "spray-aim-all" or "fire-look-all" => 4, _ => 1 };
            BuildingFires cityFires = session.Buildings;
            bool ready = mission.Season.Year == expectedYear && (guide || scenario is "summer2" or "summer6" or "uicheck" or "city-fires3" or "city-mixed3" or "city-tour" or "city-river" or "fire-pace-all" or "unit-auto-all" or "osm-city-all" or "perf-pass-all" or "ladder-all" or "hydrant-all" or "supply-click-all" or "railway-all" or "crew-all" or "crew-tune-all" or "spray-aim-all" or "aircraft-all" or "aircraft-power-all" or "fire-look-all") && (scenario switch
            {
                "tutorial" => summer && !paused && tutorialStep == TutorialStep.FireLocation,
                "winter" => paused && winter && tutorialStep == TutorialStep.None && winterTutorialStep == WinterTutorialStep.Welcome,
                "summer2" => summer && !paused && profile.Garages.Count == 1 && timeScaleIndex == 3 &&
                    SimConfig.DebugForceSimultaneous == 2,
                "summer6" => mission.Season.IsFireSeason && !paused && timeScaleIndex == 3 && autosaveAfter >= 0f,
                "uicheck" => summer && !paused && profile.Garages.Count == 1 && profile.HasAirStations &&
                    profile.Points > 100000f && SimConfig.DebugForceSimultaneous == 2,
                "city-fires3" => summer && !paused && cityFires is { ActiveIncidentCount: 3, BurningCount: >= 3 } && tutorialStep == TutorialStep.None,
                "city-heli" => summer && !paused && session.WildfireUnlocked && profile.LightHeliCount == 1 && wildfireGuidance,
                "city-winter1" => InWinter && cityFires is { BurningCount: 1 } && winterTutorialStep == WinterTutorialStep.Welcome,
                "city-mixed3" => summer && !paused && cityFires is { ActiveIncidentCount: 3, BurningCount: >= 3 } && tutorialStep == TutorialStep.None &&
                    cityFires.All.Count(b => b.IsBurning && b.Height != BuildingHeight.Low) >= 1,
                "fire-pace-all" => mission.Season.IsFireSeason && !paused && unitManager.Trucks.Count >= 6 && cityFires is { BurningCount: >= 2 } &&
                    unitManager.Trucks.Count(t => t.FocusBuilding != null) >= 4,
                "unit-auto-all" => mission.Season.IsFireSeason && !paused && unitManager.Trucks.Count >= 6 && cityFires is { BurningCount: >= 2 } &&
                    unitManager.Trucks.Any(t => t.WaterCapacity > 0f && t.Water <= t.WaterCapacity * .2f),
                "osm-city-all" => mission.Season.IsFireSeason && !paused && unitManager.Trucks.Count >= 6 && cityFires is { BurningCount: >= 2 } &&
                    session.City?.GeneratorVersion >= 4 && session.City.Bounds != null,
                "perf-pass-all" => mission.Season.IsFireSeason && !paused && unitManager.Trucks.Count >= 6 && cityFires is { BurningCount: >= 4 } &&
                    grid.BurningCount > 0 && session.City?.GeneratorVersion >= 4 && zoomVisibleCells >= config.ZoomMaxCellsVisible * .95f,
                "ladder-all" => LadderAllReady(cityFires),
                "hydrant-all" => HydrantAllReady(cityFires),
                "supply-click-all" => SupplyClickAllReady(cityFires),
                "railway-all" => RailwayAllReady(cityFires),
                "crew-all" => CrewAllReady(cityFires),
                "crew-tune-all" => CrewTuneAllReady(cityFires),
                "spray-aim-all" => SprayAimAllReady(cityFires),
                "aircraft-all" => AircraftAllReady(cityFires),
                "aircraft-power-all" => AircraftPowerReady(cityFires),
                // 08 — 4년 차 여름 · 산불 열림 · 경헬기 1대 · 소방차 3대 · 건물 불 셋 이상 · 숲 산불(PrepareFireLookAll).
                "fire-look-all" => mission.Season.IsFireSeason && !paused && session.WildfireUnlocked && profile.LightHeliCount == 1 &&
                    unitManager.Trucks.Count == 3 && cityFires is { BurningCount: >= 3 } && grid.BurningCount > 0,
                "city-river" => summer && !paused && timeScaleIndex == 0 && cityFires is { BurningCount: 0, RandomFiresEnabled: false, FirstFirePending: false } &&
                    session.City?.GeneratorVersion >= 2 && tutorialStep == TutorialStep.None,
                "city-tour" => summer && !paused && timeScaleIndex == 0 && cityFires is { BurningCount: 0, RandomFiresEnabled: false, FirstFirePending: false } &&
                    session.City?.GeneratorVersion >= 2 && tutorialStep == TutorialStep.None,
                _ => false,
            });
            LoadResult saved = SaveService.TryLoad();
            bool saveReady = saved.Ok && saved.Snapshot.version == GameSnapshot.CurrentVersion &&
                saved.Snapshot.calendar.year == mission.Season.Year && saved.Snapshot.calendar.phase == (int)mission.Phase &&
                saved.Snapshot.profile.points == profile.Points;
            if (scenario is "fire-look-all" or "perf-pass-all" or "ladder-all" or "hydrant-all" or "supply-click-all" or "railway-all" or "crew-all" or "crew-tune-all" or "spray-aim-all" or "aircraft-all" or "aircraft-power-all" && mission.Phase == MissionPhase.Active) saveReady = true;   // 판 도중 — 시작 저장을 안 했다(위)
            string details = $"year={mission.Season.Year} phase={mission.Phase} paused={paused} speed={CurrentTimeScale} zoom={zoomVisibleCells:F0} " +
                $"simultaneous={SimConfig.DebugForceSimultaneous?.ToString() ?? "table"} points={profile.Points:F0} " +
                $"crews={unitManager.Crews.Count} dozers={unitManager.Dozers.Count} trucks={unitManager.Trucks.Count} " +
                $"guide={guide} tutorial={tutorialStep} winterGuide={winterTutorialStep} " +
                $"buildingFires={cityFires?.BurningCount.ToString() ?? "-"} wildfire={session.WildfireUnlocked} " +
                $"saved={saveReady} savePath={SaveService.SavePath}" +
                (scenario == "summer6" ? $" firstIgnitions={ignitions} autosaveAfterDouse={autosaveAfter:F2}s saves={autoSaver.SaveCount}" : "");
            ReportM3Launch(scenario, checkPath, ready && saveReady, details);
        }

        /// <summary>실행기가 의도한 카메라(준비 단계가 맞춘 중심 칸 · 확대 칸 · 방위). 준비가 카메라를 안 건드렸으면 null(지도 전체).</summary>
        private (Vector2 center, float zoom, float yaw)? m3LaunchCameraIntent;

        /// <summary>실행기 카메라 자리 — Start가 카메라를 지도 전체로 되돌린 뒤 FinishM3Launch가 한 번 부른다(없으면 null).</summary>
        private Action m3LaunchCamera;

        /// <summary>카메라 초점이 가리키는 격자 칸(x · y).</summary>
        private Vector2 CameraCenterCell()
        {
            Vector3 local = gridRenderer.transform.InverseTransformPoint(cameraFocus);
            return new Vector2(local.x, local.z) / config.CellSizeMeters;
        }

        /// <summary>실행기 시작 5초 뒤 카메라 자리를 로그로 남긴다(의도와 맞는지 — 실행기 종료 검사가 이 줄을 모은다).</summary>
        private IEnumerator LogM3LaunchCamera(string scenario)
        {
            yield return new WaitForSecondsRealtime(5f);
            Vector2 center = CameraCenterCell();
            var full = (center: new Vector2(config.GridWidth, config.GridHeight) * .5f, zoom: config.ZoomMaxCellsVisible * cameraMargin, yaw: 0f);
            var want = m3LaunchCameraIntent ?? full;
            bool match = Vector2.Distance(center, want.center) <= 1.5f && Mathf.Abs(zoomVisibleCells - want.zoom) <= Mathf.Max(1f, want.zoom * .02f) &&
                         Mathf.Abs(Mathf.DeltaAngle(cameraYaw, want.yaw)) <= 1f;
            Debug.Log($"[M3 실행기 카메라] {scenario} 5초 뒤 중심 ({center.x:F1},{center.y:F1})칸 · 확대 {zoomVisibleCells:F0}칸 · 방위 {cameraYaw:F0}° · " +
                      $"의도 {(m3LaunchCameraIntent == null ? "지도 전체" : "준비 단계")} ({want.center.x:F1},{want.center.y:F1})칸 · 확대 {want.zoom:F0}칸 · 방위 {want.yaw:F0}° · {(match ? "MATCH" : "DIFF")}");
        }

        private void ReportM3Launch(string scenario, string checkPath, bool passed, string details)
        {
            string report = $"[M3 실행기] {(passed ? "PASS" : "FAIL")} {scenario} {details}";
            if (passed) Debug.Log(report);
            else Debug.LogError(report);
            if (string.IsNullOrWhiteSpace(checkPath)) return;

            try
            {
                string fullPath = Path.GetFullPath(checkPath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
                File.WriteAllText(fullPath, report + Environment.NewLine);
            }
            catch (Exception e)
            {
                passed = false;
                Debug.LogError($"[M3 실행기] 결과 파일을 쓰지 못했습니다. {e.Message}");
            }
            quitCheckpointSaved = true;
            Application.Quit(passed ? 0 : 1);
        }
    }
}
