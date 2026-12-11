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
                if (scenario is not ("tutorial" or "winter" or "region" or "summer2" or "summer6" or "uicheck"))
                    throw new ArgumentException("실행 모드는 tutorial, winter, region, summer2, summer6, uicheck 중 하나여야 합니다.");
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
                settings.winterTutorialFinished = scenario is "region" or "summer2" or "summer6" or "uicheck";
                settings.winterTutorialStep = settings.winterTutorialSeed = 0;
                settings.disableTips = false;
                settings.seenTipMask = 0;
                settings.defaultTimeScaleIndex = 0;

                StartNewGame(saveOnStart: false);
                if (scenario == "winter") PrepareM3Winter();
                else if (scenario == "region") PrepareM3Region();
                else if (scenario == "summer2") PrepareM3SecondSummer();
                else if (scenario == "summer6") PrepareM3SixthSummer();
                else if (scenario == "uicheck") PrepareUiSummerScenario();
                paused = scenario is "winter" or "region";

                if (!UserSettings.Save()) throw new IOException("플레이 확인 설정을 저장하지 못했습니다.");
                autoSaver.Enabled = true;
                if (!autoSaver.SaveNow()) throw new IOException("플레이 확인 시작 상태를 저장하지 못했습니다.");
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

        private void PrepareM3Region()
        {
            FireStation site = session.GarageSites.FirstOrDefault(candidate => candidate.HasGarageAccess &&
                !session.IsStationRegionLocked(candidate));
            int price = profile.PriceOf(UpgradeKind.GarageStation);
            if (site == null || price <= 0) throw new InvalidOperationException("구역 1에서 인수할 소방서가 없습니다.");
            profile.Earn(price);
            if (!session.TryBuyGarage(site.Cell, out string purchase, allowDuringSeason: true))
                throw new InvalidOperationException(purchase);
        }

        /// <summary>
        /// 2026-12-11 M3 정리 확인용 — 2년 차 여름 첫 발화 대기, 구역 2 열림, 8배속으로 바로 흐른다. 8배속 장시간 플레이의 순간 멈칫을
        /// 보려는 것이라 불이 여러 곳에서 나야 한다: 이 실행에 한해 매 화재의 동시 발화를 <b>2년 차에 나올 수 있는 최대</b>
        /// (<see cref="SimConfig.MaxSimultaneousIgnitionsAtYear"/> = 2)로 고정한다(<see cref="SimConfig.DebugForceSimultaneous"/>).
        /// 메모리 안에서만이라 저장에 안 남는다 — 이 저장을 나중에 다른 실행으로 이어하면 평소 확률표로 돌아간다.
        /// </summary>
        private void PrepareM3SecondSummer()
        {
            PrepareM3Region();
            mission.Season.ImportState(Season.Fire, 2, 0f);
            SimConfig.DebugForceSimultaneous = config.MaxSimultaneousIgnitionsAtYear(2);
            timeScaleIndex = 3;   // 1·2·4·8배 중 8배
        }

        /// <summary>
        /// 2026-12-11 확인용 — 6년 차 여름 발화 대기, 구역 1~4 전부 열림, 8배속. 구역은 실제 해금 규칙대로 연다: 헬기(경헬기) · 비행기
        /// (대형 공중급수기)를 1대씩 사고(기지 배정 대기로 보유) 구역 1 차고를 인수한다. 「자동 저장이 곧 일어나는 상황」은 첫 불의 방치 계산이 끝나자마자 실행기가 그 불을
        /// 꺼서 만든다 — 그 판이 정산되는 프레임에 자동 저장이 돈다(<see cref="FinishM3Launch"/>). 그 뒤는 평소 플레이다.
        /// </summary>
        private void PrepareM3SixthSummer()
        {
            mission.Season.ImportState(Season.Fire, 6, 0f);
            session.SyncShopYear();
            profile.Earn(500000f);
            foreach (UpgradeKind kind in new[] { UpgradeKind.LightHeli, UpgradeKind.Lat })
                if (!profile.TryBuy(kind, out string bought)) throw new InvalidOperationException(bought);
            PrepareM3Region();   // 차고 인수 → 구역 해금을 다시 센다(헬기 · 비행기 보유로 3 · 4도 열린다)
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
            if (scenario == "winter") FocusOnGarage(unitManager.Station);
            else if (scenario == "region")
            {
                zoomVisibleCells = Mathf.Clamp(72f, config.ZoomMinCellsVisible, config.ZoomMaxCellsVisible);
                CenterCameraOn(Vector2Int.FloorToInt(session.Regions.Bounds[1].center));
            }
            yield return null;

            bool guide = GuidanceVisible && !guidanceCollapsed && GuidancePanelRect().height > GuidanceHeaderHeight;
            bool summer = mission.Season.IsFireSeason && mission.Phase == MissionPhase.Standby;
            bool winter = InWinter && profile.Points == M3WinterPoints && unitManager.Crews.Count > 0 &&
                unitManager.Dozers.Count > 0 && unitManager.Trucks.Count > 0;
            bool regionNotice = regionGuidance.Contains(2) && placementNotices.Any(notice => notice.RegionUnlocked &&
                notice.Text == RegionUnlockGuidance);
            float autosaveAfter = -1f; int ignitions = 0;
            if (scenario == "summer6") yield return DouseFirstFireForAutosave((seconds, count) => { autosaveAfter = seconds; ignitions = count; });
            int expectedYear = scenario switch { "summer2" or "uicheck" => 2, "summer6" => 6, _ => 1 };
            bool ready = mission.Season.Year == expectedYear && (guide || scenario is "summer2" or "summer6" or "uicheck") && (scenario switch
            {
                "tutorial" => summer && !paused && tutorialStep == TutorialStep.Map,
                "winter" => paused && winter && tutorialStep == TutorialStep.None && winterTutorialStep == WinterTutorialStep.Welcome,
                "region" => summer && paused && session.OpenRegionMask == 3 && profile.Garages.Count == 1 && regionNotice,
                "summer2" => summer && !paused && session.OpenRegionMask == 3 && profile.Garages.Count == 1 && timeScaleIndex == 3 &&
                    SimConfig.DebugForceSimultaneous == 2,
                "summer6" => mission.Season.IsFireSeason && !paused && session.OpenRegionMask == 15 && timeScaleIndex == 3 && autosaveAfter >= 0f,
                "uicheck" => summer && !paused && (session.OpenRegionMask & 7) == 7 && profile.Garages.Count == 1 && profile.HasAirStations &&
                    profile.Points > 100000f && SimConfig.DebugForceSimultaneous == 2,
                _ => false,
            });
            LoadResult saved = SaveService.TryLoad();
            bool saveReady = saved.Ok && saved.Snapshot.version == GameSnapshot.CurrentVersion &&
                saved.Snapshot.calendar.year == mission.Season.Year && saved.Snapshot.calendar.phase == (int)mission.Phase &&
                saved.Snapshot.profile.points == profile.Points && saved.Snapshot.openedRegionMask == session.OpenRegionMask;
            string details = $"year={mission.Season.Year} phase={mission.Phase} paused={paused} speed={CurrentTimeScale} " +
                $"simultaneous={SimConfig.DebugForceSimultaneous?.ToString() ?? "table"} points={profile.Points:F0} " +
                $"crews={unitManager.Crews.Count} dozers={unitManager.Dozers.Count} trucks={unitManager.Trucks.Count} " +
                $"guide={guide} tutorial={tutorialStep} winterGuide={winterTutorialStep} regions={session.OpenRegionMask} " +
                $"regionNotice={regionNotice} saved={saveReady} savePath={SaveService.SavePath}" +
                (scenario == "summer6" ? $" firstIgnitions={ignitions} autosaveAfterDouse={autosaveAfter:F2}s saves={autoSaver.SaveCount}" : "");
            ReportM3Launch(scenario, checkPath, ready && saveReady, details);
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
