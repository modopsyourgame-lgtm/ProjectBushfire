using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Bushfire.Game;
using Bushfire.Units;

namespace Bushfire
{
    /// <summary>
    /// <b>빌드한 플레이어의 자체 검사</b> — 명령행에 <c>-m1selftest &lt;모드&gt;</c>가 있을 때만 돈다(평소 실행에는 인자가 없어 아무 일도
    /// 안 한다). 에디터 프로브(<c>Probe Shell Flow</c>)가 못 재는 것을 잰다: <b>씬에 박힌 참조 · 러너의 버튼이 부르는 함수 ·
    /// 플레이어에서의 JSON/파일 입출력 · 프로세스 경계</b>.
    ///
    /// <b>버튼이 부르는 함수를 그대로 부른다</b>(<c>StartNewGame</c> · <c>ContinueGame</c> · <c>HandleEscape</c> · <c>BuyItem</c> ·
    /// <c>SaveAndReturnToTitle</c> · <c>TickOnce</c>) — 러너에만 있는 배선이 검사되는 유일한 길이다. IMGUI 버튼이 그 함수를 정확히
    /// 부르는지(레이아웃 · 클릭)는 못 잰다 — 사람이 한 바퀴 돈다.
    ///
    /// 두 프로세스로 돈다 (같은 <c>-m1savedir</c>):
    /// <list type="bullet">
    /// <item><b>write</b> — 타이틀 → 새 게임 → 짧은 계절로 한 해+ (구매 · 방화선 · 일시정지 메뉴 · 한 해 결과) → 저장 → 「저장하고 타이틀로」(씬 다시 불러옴)
    /// → 타이틀에서 이어하기 → 종료 직전 상태와 항목별 비교. 마지막 상태를 <c>selftest_expected.txt</c>로 남긴다.</item>
    /// <item><b>read</b> — 새 프로세스의 타이틀에서 이어하기 → <c>selftest_expected.txt</c>와 비교(프로세스 경계를 넘은 이어하기).</item>
    /// </list>
    /// 결과는 <c>selftest_result.txt</c>와 <c>Player.log</c>에 남기고 <c>Application.Quit(0|1)</c>로 끝낸다.
    /// 계절은 메모리의 <c>SimConfig</c> 사본에서만 줄인다(애셋 파일은 안 건드린다).
    /// </summary>
    public partial class FireSimRunner
    {
        private string selfTestMode;

        /// <summary>씬을 다시 불러와도 프로세스 안에서는 산다 — 0 = 처음, 1 = 「저장하고 타이틀로」 뒤.</summary>
        private static int selfTestStage;

        private static string CommandLineValue(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == key) return args[i + 1];
            return null;
        }

        /// <summary>세션을 만들기 전에: 검사 모드를 읽고 계절 · 판을 짧게 줄인다(메모리 안에서만).</summary>
        private void SelfTestPrepare()
        {
            selfTestMode = CommandLineValue("-m1selftest");
            if (selfTestMode == null) return;

            // 저장 폴더가 따로 지정되지 않으면 실제 save.json이 덮인다 — 검사는 거부한다.
            if (string.IsNullOrEmpty(SaveService.DirectoryOverride))
            {
                Debug.LogError("[자체 검사] -m1savedir <폴더>가 없다 — 실제 저장을 덮어쓰지 않도록 검사를 거부한다.");
                selfTestMode = null;
                Application.Quit(2);
                return;
            }

            Application.runInBackground = true;   // 창에 포커스가 없어도 시간이 흐르게

            // -citygen N — 새 게임의 도시 생성기 판을 고정한다(2026-12-18). v3 배치를 전제로 장면을 고르는 검사(city-boxes · city-control · city-blocks)는
            // 새 게임이 v4(OSM)가 된 뒤에도 tools/run_windows_selftests.ps1이 -citygen 3으로 돌린다.
            string[] genArgs = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < genArgs.Length; i++)
                if (genArgs[i] == "-citygen" && int.TryParse(genArgs[i + 1], out int forcedGenerator) && forcedGenerator >= 1 && forcedGenerator <= Bushfire.Sim.CityLayout.LatestGenerator)
                    GameSession.CityGeneratorForNewGames = forcedGenerator;

            SetPrivate(config, "intensitySampleLogCount", 0);
            SetPrivate(config, "macroSpreadLogInterval", 0f);
            SetPrivate(config, "spotFireEnabled", false);
            if (selfTestMode is "city-ladder-shots" or "city-ladder-perf" or "city-hydrant-shots" or "city-supply-shots" or "city-railway-shots" or "city-crew-shots" or "city-crew-perf" or "city-crewtune-shots" or "city-sprayaim-shots" or "city-aircraft-shots" or "city-aircraftpower-shots" or "city-perf-zoom" or "city-perf-steady" or "city-perf-shots" or "settle-freeze" or "winter-speed" or "winter-look" or "winter-guide" or "city-tutorial" or "city-shots" or "city-boxes" or "city-control" or "city-rebuild" or "city-look" or "city-polish" or "city-blocks" or "city-firelook" or "city-firelook-perf" or "city-firepace-perf" or "city-osm-perf" or "city-osm-shots" or "city-osm-fill-shots" or "city-osm-fill2-shots" or "city-osm-entrance-shots" or "city-osm-access-shots" or "city-osm-spots" or "city-firelook-rules" or "m3-shots" or "ui-shots" or "ui-layout" or "receipt-ui" or "village-traffic" or "village-traffic-identity") return;
            SetPrivate(config, "revenueTimeScaleFraction", 0f);   // 방치 그림자 끔 — 안 끄면 판마다 수 초~십수 초 대기
            SetPrivate(config, "spotFireEnabled", false);
            SetPrivate(config, "summerGameMinutes", 60f);
            SetPrivate(config, "winterGameMinutes", 30f);
            SetPrivate(config, "missionLimitGameHours", 0.1f);
        }

        /// <summary>
        /// 자체 검사가 <c>-screen-width</c> · <c>-screen-height</c>를 받았으면 그 크기의 창으로 띄운다. 설정 파일(<c>settings.json</c>)이
        /// 없으면 기본이 전체 화면이라 명령행 해상도가 조용히 무시되고, 검사가 의도와 다른 해상도로 돈다(2026-12-11 M3 정리에서 겪음).
        /// 평소 실행(검사 아님)은 여전히 사용자 설정을 따른다.
        /// </summary>
        private void SelfTestApplyCommandLineScreen()
        {
            if (selfTestMode == null || Application.isEditor || Application.isBatchMode) return;
            if (!int.TryParse(CommandLineValue("-screen-width"), out int width) ||
                !int.TryParse(CommandLineValue("-screen-height"), out int height) ||
                width < 320 || height < 240) return;
            Screen.SetResolution(width, height, FullScreenMode.Windowed);
            Debug.Log($"[자체 검사] 명령행 해상도 {width}x{height} 창 — 설정 파일의 화면 모드보다 우선");
        }

        private static void SetPrivate(object target, string field, object value)
        {
            FieldInfo info = target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (info == null) throw new InvalidOperationException($"자체 검사: {target.GetType().Name}.{field} 필드를 못 찾았다.");
            info.SetValue(target, value);
        }

        private IEnumerator VerifyWinterSpeed(Action<bool, string> check)
        {
            const float maximumSeconds = 100f;
            bool winterLengthMatches = Mathf.Approximately(config.WinterGameMinutes, 160f);
            check(winterLengthMatches, $"겨울 설정 {config.WinterGameMinutes:F0}게임분 (기대 160게임분)");
            if (!winterLengthMatches) yield break;

            StartNewGame();
            timeScaleIndex = 3;
            paused = false;
            var keyboard = InputSystem.AddDevice<Keyboard>();
            try
            {
                void PressFive()
                {
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Digit5));
                    InputSystem.Update();
                    HandleKeys();
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                    InputSystem.Update();
                }

                PressFive();
                check(CurrentTimeScale == 8f, "여름에 5 키를 눌러도 최고 배속은 8배");

                mission.BeginOffSeason();
                RebuildForNewFire();
                OpenShop();
                PressFive();
                CloseShop();
                check(CurrentTimeScale == 8f, "열린 상점의 배속 잠금");

                OpenShop(manageStations: true);
                PressFive();
                CloseShop();
                check(CurrentTimeScale == 8f, "열린 기지 관리의 배속 잠금");

                PressFive();
                check(CurrentTimeScale == 16f, "겨울에 5 키로 16배속");
                if (CurrentTimeScale != 16f) yield break;

                OpenShop();
                check(CurrentTimeScale == 1f, "16배속에서 상점을 열면 1배속");
                CloseShop();
                check(CurrentTimeScale == 16f, "상점을 닫으면 겨울 배속 복원");
            }
            finally
            {
                InputSystem.RemoveDevice(keyboard);
            }

            float start = Time.realtimeSinceStartup;
            while (mission.Phase == MissionPhase.OffSeason && Time.realtimeSinceStartup - start <= maximumSeconds)
                yield return null;
            float elapsed = Time.realtimeSinceStartup - start;
            check(mission.Season.Year == 2 && mission.Season.IsFireSeason && elapsed <= maximumSeconds,
                $"겨울 {config.WinterGameMinutes:F0}게임분 벽시계 {elapsed:F2}초 (최대 {maximumSeconds:F0}초)");
            check(shellMode == ShellMode.YearResult && CurrentTimeScale == 8f,
                "겨울을 마치면 한 해 결과와 기존 여름 배속으로 복귀");
        }

        private void SelfTestStart()
        {
            if (selfTestMode == null) return;

            // 처음 단계에서 옛 결과 파일을 지운다 — 이번 실행이 끝나지 않았는데 지난 통과 결과가 남아 있으면 안 된다.
            if (selfTestStage == 0)
            {
                foreach (string name in new[] { "selftest_result.txt", "selftest_partial.txt" })
                {
                    try { File.Delete(Path.Combine(SaveService.Directory, name)); } catch { /* 없으면 그만 */ }
                }
            }

            StartCoroutine(SelfTestRoutine());
            StartCoroutine(SelfTestWatchdog());
        }

        /// <summary>
        /// 코루틴이 예외로 죽거나 어딘가에서 안 끝나면 검사가 영영 안 끝난다 — 시간 제한 뒤에 실패로 끝낸다
        /// (종료 코드 1 · 결과 파일에 이유).
        /// </summary>
        private IEnumerator SelfTestWatchdog()
        {
            float timeout = selfTestMode == "wargame-survey" ? 1800f : selfTestMode == "settle-freeze" ? 900f :
                            selfTestMode == "city-osm-spots" ? OsmSpotShotsTimeoutSeconds() : selfTestMode is "city-perf-zoom" or "city-perf-steady" or "city-perf-shots" ? 1500f : selfTestMode is "city-ladder-shots" or "city-ladder-perf" or "city-hydrant-shots" or "city-supply-shots" or "city-railway-shots" or "city-crew-shots" or "city-crew-perf" or "city-crewtune-shots" or "city-sprayaim-shots" or "city-aircraft-shots" or "city-aircraftpower-shots" ? 600f : 330f;   // 자리 목록 캡처는 자리 수만큼 늘린다(80곳까지)
            float limit = Time.realtimeSinceStartup + timeout;
            while (Time.realtimeSinceStartup < limit) yield return null;
            SelfTestFinish(new StringBuilder($"[자체 검사] ✘ 시간 제한({timeout:0}초) 안에 끝나지 않았다 — 코루틴이 예외로 죽었거나 막혔다. Player.log를 볼 것.\n"), false);
        }

        private IEnumerator SelfTestRoutine()
        {
            var log = new StringBuilder($"[자체 검사 {selfTestMode} · 단계 {selfTestStage}] 저장 폴더 {SaveService.Directory}\n");
            bool ok = true;
            void Check(bool condition, string what)
            {
                log.AppendLine((condition ? "  ✔ " : "  ✘ ") + what);
                if (!condition) ok = false;
            }

            float deadline = Time.realtimeSinceStartup + 300f;
            string expectedPath = Path.Combine(SaveService.Directory, "selftest_expected.txt");

            yield return null;
            yield return null;   // 첫 프레임들이 오류 없이 지나는지(렌더러 · 입력)

            if (selfTestMode == "autosave-frame")
            {
                yield return VerifyAutosaveFrame(Check, log);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "save-interrupt")
            {
                yield return VerifySaveInterrupt(Check, log);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "title-ready")
            {
                yield return VerifyTitleReady(Check, log);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "settle-freeze")
            {
                yield return VerifySettleFreeze(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "winter-speed")
            {
                yield return VerifyWinterSpeed(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "city-winter")
            {
                yield return VerifyCityWinter(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-control")
            {
                yield return VerifyCityControl(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-boxes")
            {
                yield return VerifyCityBoxes(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-look")
            {
                yield return VerifyCityLook(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-firelook-rules")
            {
                yield return VerifyFireLookCollapse(Check);
                yield return VerifyFireLookRules(Check);
                yield return VerifyFireLookSimIdentity(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode is "city-perf-zoom" or "city-perf-steady" or "city-perf-shots")
            {
                yield return selfTestMode switch { "city-perf-zoom" => VerifyPerfZoom(Check), "city-perf-steady" => VerifyPerfSteady(Check), _ => VerifyPerfShots(Check) };
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-railway-shots")
            {
                yield return VerifyRailwayShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-crew-shots")
            {
                yield return VerifyCrewShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-aircraftpower-shots")
            {
                yield return VerifyAircraftPowerShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-aircraft-shots")
            {
                yield return VerifyAircraftShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-sprayaim-shots")
            {
                yield return VerifySprayAimShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-crewtune-shots")
            {
                yield return VerifyCrewTuneShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-crew-perf")
            {
                yield return VerifyCrewPerf(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-supply-shots")
            {
                yield return VerifySupplyShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-hydrant-shots")
            {
                yield return VerifyHydrantShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode is "city-ladder-shots" or "city-ladder-perf")
            {
                yield return selfTestMode == "city-ladder-shots" ? VerifyLadderShots(Check) : VerifyLadderPerf(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-osm-perf")
            {
                yield return VerifyOsmPerf(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-osm-access-shots")
            {
                yield return VerifyOsmAccessShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-osm-spots")
            {
                yield return VerifyOsmSpotShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-osm-entrance-shots")
            {
                yield return VerifyOsmEntranceShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-osm-fill2-shots")
            {
                yield return VerifyOsmFill2Shots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-osm-fill-shots")
            {
                yield return VerifyOsmFillShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-osm-shots")
            {
                yield return VerifyOsmShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-firepace-perf")
            {
                yield return VerifyFirePacePerf(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-firelook-perf")
            {
                yield return VerifyFireLookPerf(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-firelook")
            {
                yield return VerifyFireLook(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-blocks")
            {
                yield return VerifyCityBlocks(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-polish")
            {
                yield return VerifyCityPolish(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "city-rebuild")
            {
                yield return VerifyCityRebuild(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "city-shots")
            {
                yield return VerifyCityShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "winter-look")
            {
                yield return VerifyWinterLook(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "city-tutorial")
            {
                yield return VerifyTutorial(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "winter-guide")
            {
                yield return VerifyWinterGuide(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "burn-tools")
            {
                yield return VerifyBurnTools(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "ui-shots")
            {
                yield return VerifyUiShots(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "ui-layout")
            {
                yield return VerifyUiLayout(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "m3-shots")
            {
                yield return CaptureWinterPreparation(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "long-frame-log")
            {
                yield return VerifyLongFrameLog(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "fire-appearance")
            {
                yield return VerifyFireAppearance(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "fire-transitions")
            {
                yield return VerifyFireTransitions(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "unit-readability")
            {
                yield return VerifyUnitReadability(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "wargame-survey")
            {
                yield return VerifyWargameSurvey(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "wargame-icons")
            {
                yield return VerifyWargameIcons(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "wargame-height")
            {
                yield return VerifyWargameHeight(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "wargame-camera")
            {
                yield return VerifyWargameCamera(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "field-hud")
            {
                yield return VerifyFieldHud(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "field-flow")
            {
                yield return VerifyFieldFlow(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "air-bases")
            {
                yield return VerifyAirStationHud(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "village-traffic")
            {
                yield return VerifyVillageTraffic(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "village-traffic-identity")
            {
                yield return VerifyVillageTrafficIdentity(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "station-acquisition")
            {
                yield return VerifyStationAcquisition(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "station-card-orders")
            {
                yield return VerifyStationCardOrders(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "continuous-flow")
            {
                VerifyContinuousFlow(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "terrain-look")
            {
                yield return VerifyTerrainLook(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "receipt-ui")
            {
                yield return VerifyReceiptUi(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode == "shots")
            {
                yield return ShotsRoutine(log);
                yield break;
            }
            if (selfTestMode == "garage-reopen")
            {
                VerifyGarageReopen(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "garage-camera")
            {
                yield return VerifyGarageCamera(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "fire-transition")
            {
                VerifyFireTransition(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "garage-storage")
            {
                yield return VerifyGarageStorage(Check);
                SelfTestFinish(log, ok);
                yield break;
            }
            if (selfTestMode == "garage-live-shop")
            {
                yield return VerifyLiveShop(Check);
                SelfTestFinish(log, ok);
                yield break;
            }

            if (selfTestMode is not ("write" or "read"))
            {
                Check(false, $"지원하지 않는 자체 검사 모드: {selfTestMode}");
                SelfTestFinish(log, ok);
                yield break;
            }

            // ═══ 처음 단계(write): 타이틀 → 새 게임 → 한 해+ → 저장 → 타이틀로 ═══
            if (selfTestMode == "write" && selfTestStage == 0)
            {
                Check(shellMode == ShellMode.Title, "타이틀로 시작한다");
                Check(titleSave.Status == LoadStatus.Missing, "저장이 없으면 이어하기가 잠긴다(Missing)");
                Check(!autoSaver.Enabled, "타이틀에서는 자동 저장이 꺼져 있다");

                StartNewGame();
                Check(shellMode == ShellMode.Playing && autoSaver.Enabled, "새 게임 → 플레이 중, 자동 저장 켜짐");
                Check(SaveService.Exists, "새 게임이 첫 저장을 만들었다");
                yield return VerifyEscapeInputPipeline(Check);

                // 몇 판: 짧은 계절로 새 해(결과 화면)까지. 겨울에 방화선 · 구매.
                bool bought = false;
                bool checkedReportResume = false;
                int fireEnded = 0;
                session.Checkpoint += r => { if (r == CheckpointReason.FireEnded) fireEnded++; };
                session.Profile.Earn(700000f);   // 구매를 시험하려고 쥐어 준다(개발용 지급)

                while (shellMode != ShellMode.YearResult && Time.realtimeSinceStartup < deadline)
                {
                    bool inspectReport = false;
                    for (int i = 0; i < 400 && shellMode == ShellMode.Playing; i++)
                    {
                        CalendarStep step = TickOnce(config.TickInterval);
                        if (!checkedReportResume && mission.Phase == MissionPhase.Report)
                        {
                            inspectReport = true;
                            break;
                        }
                        if (step != CalendarStep.EnterOffSeason) continue;

                        for (int y = 0; y < 3; y++)
                            for (int x = 0; x < 30; x++)
                                grid.BuildFirebreak(40 + x, 40 + y);   // 겨울에 판 방화선 — 새 해 체크포인트에 들어 있어야 한다

                        session.SyncShopYear();
                        ShopItem item = shopCatalog.Find(UpgradeKind.ExtraTruck);
                        bought = item != null && BuyItem(item);
                    }
                    if (inspectReport)
                    {
                        checkedReportResume = true;
                        yield return VerifyReportPauseResume(Check);
                    }
                    yield return null;
                }

                Check(checkedReportResume, "정산 중 이어하기의 정지·재개를 검사했다");
                Check(shellMode == ShellMode.YearResult && yearSummary != null, "한 해가 끝나 결과 화면이 열렸다");
                if (yearSummary != null)
                {
                    log.AppendLine($"     {yearSummary.Year}년차: 판 {yearSummary.Fires} · 잃은 땅 {yearSummary.LostCells} · 순직 {yearSummary.CrewDeaths} · " +
                                   $"번 돈 {yearSummary.EarnedPoints:N0} · 산 것 {yearSummary.Purchases.Count}종");
                    Check(yearSummary.Year == 1 && yearSummary.Fires == fireEnded, "결과의 연차 · 판 수가 실제와 같다");
                    Check(!bought || yearSummary.Purchases.Count == 1, "산 것이 결과에 나온다");
                }
                Check(bought, "겨울 상점에서 구매했다");
                Check(grid.FirebreakCount >= 90, $"방화선이 깔려 있다({grid.FirebreakCount}셀)");

                if (yearSummary != null && autoSaver.SaveNow())
                {
                    int finishedYear = yearSummary.Year;
                    ContinueGame();
                    Check(shellMode == ShellMode.YearResult && yearSummary != null && yearSummary.Year == finishedYear && paused,
                        "미확인 한 해 결과를 저장하고 이어하면 결과 화면과 정지가 복원된다");
                }
                else Check(false, "미확인 한 해 결과를 저장했다");

                DismissYearResult();
                Check(shellMode == ShellMode.Playing && !paused && CurrentTimeScale > 0f,
                    "저장한 한 해 결과의 다음 해 시작은 실제로 시뮬을 재개한다");

                // Esc 메뉴
                bool consumed = HandleEscape();
                Check(consumed && shellMode == ShellMode.Paused, "Esc → 일시정지 메뉴");
                float frozenAt = session.Mission.Season.ElapsedGameMinutes;
                yield return null; yield return null;
                Check(Mathf.Approximately(frozenAt, session.Mission.Season.ElapsedGameMinutes), "메뉴가 떠 있는 동안 시뮬이 멈춰 있다");
                ResumeFromPause();
                Check(shellMode == ShellMode.Playing && !paused && CurrentTimeScale > 0f, "메뉴 「계속」 → 실제 플레이 재개");

                // 마지막 상태를 저장하고 기억한다 — 코루틴이 양보하는 사이 Update가 시뮬을 돌리지 않게 멈춘 채로.
                paused = true;
                bool saved = autoSaver.SaveNow();
                Check(saved, "지금 상태를 저장했다");
                File.WriteAllLines(expectedPath, ToLines(SessionSignature.Of(session)));
                log.AppendLine("     종료 직전 상태를 selftest_expected.txt에 남겼다");

                selfTestStage = 1;
                Check(ok, "(첫 단계 소계)");
                log.AppendLine("     → 저장하고 타이틀로(씬 다시 불러옴)");
                File.WriteAllText(Path.Combine(SaveService.Directory, "selftest_partial.txt"), log.ToString());
                SaveAndReturnToTitle();
                yield break;   // 씬이 다시 불러와지면 새 러너가 이어서 한다
            }

            // ═══ 이어하기 단계: 새로 뜬 타이틀에서 이어하기 → 직전 상태와 비교 ═══
            // write 모드의 둘째 단계(씬 다시 불러온 뒤)와 read 모드(새 프로세스)가 같은 길이다.
            string partial = Path.Combine(SaveService.Directory, "selftest_partial.txt");
            if (selfTestMode == "write" && File.Exists(partial))
            {
                string first = File.ReadAllText(partial);
                log.Insert(0, first);
                if (first.Contains("✘")) ok = false;   // 첫 단계의 실패가 둘째 단계의 통과에 묻히지 않게
            }

            Check(shellMode == ShellMode.Title, "타이틀로 돌아왔다(또는 새로 떴다)");
            Check(titleSave.Ok, "이어하기가 켜져 있다(저장을 읽었다)");
            Check(File.Exists(expectedPath), "비교할 selftest_expected.txt가 있다");
            if (!titleSave.Ok || !File.Exists(expectedPath)) { SelfTestFinish(log, false); yield break; }

            ContinueGame();
            Check(shellMode == ShellMode.Playing && paused, "이어하기 → 플레이(일시정지 상태로 시작)");
            Check(autoSaver.Enabled, "이어한 게임은 자동 저장이 켜져 있다");

            var want = FromLines(File.ReadAllLines(expectedPath));
            var got = SessionSignature.Of(session);
            var diffs = SessionSignature.Diff(want, got);
            Check(diffs.Count == 0, $"이어한 상태가 종료 직전과 {got.Count}개 항목 전부 같다" + (diffs.Count > 0 ? " — " + string.Join(" | ", diffs) : ""));
            Check(SessionSignature.UnitsMatchProfile(session) == null, "이어한 유닛 편성이 프로필 능력치와 같다");
            Check(grid.FirebreakCount > 0, "방화선이 살아 있다");

            // 이어한 게임이 굴러간다: 일시정지를 풀고 판 하나를 지나 자동 저장이 이어진다.
            // 굴리는 동안 자동 저장이 save.json을 덮어쓰므로, write 모드는 그 전의 저장을 따로 보관했다가 되돌려 놓는다 —
            // 안 그러면 다음 프로세스(read)가 selftest_expected.txt와 다른 시점의 저장을 읽어 가짜 실패가 난다.
            string keep = SaveService.SavePath + ".keep";
            if (selfTestMode == "write") File.Copy(SaveService.SavePath, keep, true);
            int savesBefore = autoSaver.SaveCount;
            HandleEscape();
            Check(shellMode == ShellMode.Paused, "이어하기 뒤 Esc로 메뉴를 연다");
            ResumeFromPause();
            Check(shellMode == ShellMode.Playing && !paused && CurrentTimeScale > 0f,
                "이어하기 뒤 메뉴의 계속으로 실제 시뮬을 재개한다");
            bool sawActive = false;
            while (Time.realtimeSinceStartup < deadline && (autoSaver.SaveCount == savesBefore || !sawActive))
            {
                for (int i = 0; i < 400 && shellMode == ShellMode.Playing; i++)
                {
                    TickOnce(config.TickInterval);
                    if (session.Mission.Phase == MissionPhase.Active) sawActive = true;
                }
                if (shellMode != ShellMode.Playing) DismissYearResult();   // 결과 화면이 뜨면 닫고 계속
                yield return null;
            }
            Check(sawActive, "이어한 뒤 불이 났다");
            Check(autoSaver.SaveCount > savesBefore, "이어한 뒤에도 자동 저장이 이어진다");
            if (selfTestMode == "write" && File.Exists(keep)) File.Copy(keep, SaveService.SavePath, true);

            SelfTestFinish(log, ok);
        }

        private void VerifyContinuousFlow(Action<bool, string> check)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            void EnterFirstFire()
            {
                session.ReplaceMission(20261126);
                for (int i = 0; i < 500 && mission.Phase == MissionPhase.Standby; i++)
                    TickOnce(config.TickInterval);
            }

            void TryBothPanels(MissionPhase expected)
            {
                foreach (bool management in new[] { false, true })
                {
                    paused = true;
                    timeScaleIndex = 2;
                    OpenShop(management);
                    float clock = mission.PhaseClockSeconds;
                    AdvanceSimulation(0.4f);
                    check(mission.Phase == expected && shopOpen && ManagingStations == management &&
                          !paused && SpeedLocked && CurrentTimeScale == 1f &&
                          mission.PhaseClockSeconds > clock, $"{expected}에서 패널 열림·시계 진행·1배속 잠금 ({management})");
                    CloseShop();
                    check(paused && timeScaleIndex == 2 && !SpeedLocked, $"{expected}에서 원래 배속과 정지 상태 복귀 ({management})");
                    paused = false;
                }
            }

            StartNewGame();
            TryBothPanels(MissionPhase.Standby);
            profile.Earn(60000f);
            BuyGarageFromPanel(session.GarageSites[0].Cell);
            check(profile.Garages.Count == 1 && unitManager.Stations.Count == 1 &&
                  AssignStationTruck(0, 1), "발화 대기 중 구매·재배정은 다음 편성에 반영");
            EnterFirstFire();
            check(mission.Phase == MissionPhase.Active, "실제 발화에 도달");
            TryBothPanels(MissionPhase.Active);

            grid.ResetForNextFire();
            int previous = mission.MissionIndex;
            check(TickOnce(config.TickInterval) == CalendarStep.NextFire &&
                  mission.Phase == MissionPhase.Standby && mission.PhaseClockSeconds == 0f &&
                  mission.MinutesUntilIgnition == config.IgnitionIntervalGameMinutes &&
                  mission.MissionIndex == previous + 1 && !SpeedLocked && CurrentTimeScale > 1f,
                  "정산한 틱에 기존 길이의 발화 대기로 전환하고 배속 잠금을 풀어 둔다");
            check(session.Capture()?.version == GameSnapshot.CurrentVersion && unitManager.Stations.Count == 2 &&
                  unitManager.Trucks[0].StorageStation == unitManager.Stations[1], "저장 형식 유지 및 다음 편성 적용");

            var messages = GetType().GetField("incidentReceipts", flags)?.GetValue(this) as System.Collections.IList;
            var visibleCount = GetType().GetMethod("VisibleReceiptCount", flags);
            var openReceipt = GetType().GetMethod("OpenIncidentReceipt", flags);
            bool visible = false, expired = false, opened = false, lifetime = false;
            if (messages?.Count == 1 && visibleCount != null && openReceipt != null)
            {
                object receipt = messages[0];
                double until = (double)receipt.GetType().GetProperty("VisibleUntil").GetValue(receipt);   // 확정 뒤 값(위 Capture가 확정을 기다렸다)
                lifetime = (double)GetType().GetField("ReceiptToastSeconds", flags | BindingFlags.Static)
                    .GetRawConstantValue() == 8d;
                visible = (int)visibleCount.Invoke(this, new object[] { until - 0.001 }) == 1;
                expired = (int)visibleCount.Invoke(this, new object[] { until }) == 0;
                openReceipt.Invoke(this, new object[] { 0 });
                opened = (int)GetType().GetField("selectedReceipt", flags).GetValue(this) == 0;
            }
            check(lifetime && visible && expired && opened && messages.Count == 1, "8초 뒤 알림만 사라지고 보관함에서 영수증을 연다");

            // 보관함 상한(2026-12-11 결정 · 200개): 201번째가 들어오면 가장 오래된 것(위에서 연 영수증)이 빠진다.
            object oldest = incidentReceipts.Count > 0 ? incidentReceipts[0] : null;
            while (incidentReceipts.Count < 200) PublishIncidentReceipt();
            object secondOldest = incidentReceipts[1];
            int unreadAt200 = unreadReceipts;
            bool fullAt200 = incidentReceipts.Count == 200 && ReferenceEquals(incidentReceipts[0], oldest);
            PublishIncidentReceipt();   // 201번째
            int unreadCounted = 0;
            foreach (IncidentReceipt entry in incidentReceipts) if (!entry.Read) unreadCounted++;
            check(fullAt200 && incidentReceipts.Count == 200 && !incidentReceipts.Contains((IncidentReceipt)oldest) &&
                  ReferenceEquals(incidentReceipts[0], secondOldest) && selectedReceipt == -1 && unreadReceipts == unreadAt200 + 1 &&
                  unreadReceipts == unreadCounted,
                  $"보관함은 영수증 200개까지 — 201번째가 들어오면 가장 오래된 것이 빠진다 (보관 {incidentReceipts.Count} · 안 읽음 {unreadReceipts})");

            StartNewGame();
            EnterFirstFire();
            mission.Season.ImportState(Season.Fire, 1, mission.Season.WindowGameMinutes);
            grid.ResetForNextFire();
            previous = mission.MissionIndex;
            check(TickOnce(config.TickInterval) == CalendarStep.EnterOffSeason &&
                  mission.Phase == MissionPhase.OffSeason && mission.MissionIndex == previous && !SpeedLocked,
                  "여름 종료 후 통제 시 겨울 진입이 다음 화재보다 먼저다");
            TryBothPanels(MissionPhase.OffSeason);

            StartNewGame();
            GameSnapshot oldReport = session.Capture();
            oldReport.calendar.phase = (int)MissionPhase.Report;
            oldReport.calendar.phaseClock = 2f;
            SaveService.Save(oldReport);
            ContinueGame();
            check(mission.Phase == MissionPhase.Standby && mission.MissionIndex == oldReport.calendar.missionIndex + 1 &&
                  messages?.Count == 0 && !SpeedLocked, "이전 정산 저장을 유예 없이 발화 대기로 열며 메시지는 저장하지 않는다");
        }

        private void VerifyFireTransition(Action<bool, string> check)
        {
            StartNewGame();
            // SEAT는 현재 판매하지 않으므로 이 검사 프로세스에서만 한 대를 편성한다.
            session.Catalog.Find(UpgradeKind.Seat).maxLevel = 1;
            var state = session.Profile.ExportState();
            foreach (var kind in new[] { UpgradeKind.ExtraDozer, UpgradeKind.LightHeli, UpgradeKind.MediumHeli,
                                         UpgradeKind.Seat, UpgradeKind.Lat, UpgradeKind.Scooper })
                state.levels.Add(new LevelEntry { kind = (int)kind, level = 1 });
            state.points = state.lifetimePoints = 60000;
            session.Profile.ImportState(state);
            RebuildForNewFire();

            void SetPhase(MissionPhase phase, float elapsed)
            {
                CalendarState calendar = session.Capture().calendar;
                calendar.phase = (int)phase;
                calendar.phaseClock = phase == MissionPhase.Report ? config.ReportGraceSeconds : 0f;
                calendar.clockGameMinutes = elapsed;
                calendar.armed = false;
                mission.ImportCheckpoint(calendar);
            }

            var previous = unitManager;
            var initial = new System.Collections.Generic.Dictionary<Unit, Vector2>();
            foreach (Unit unit in previous.Units)
            {
                initial.Add(unit, unit.Position);
                if (unit is FireTruck { IsStored: true }) unit.Position += Vector2.one * 2f;
            }
            gridRenderer.Refresh();
            foreach (Unit unit in previous.Units)
            {
                unit.Position += new Vector2(12f, 6f);
            }
            gridRenderer.Refresh();
            previous.Truck.DrainForTest();
            previous.Truck.OrderMove(previous.Truck.CurrentCell + Vector2Int.right, null, 0f);
            typeof(Unit).GetProperty(nameof(Unit.Lost)).SetValue(previous.Trucks[1], true);
            // 연속 진행: 정산 화면 · 유예가 없다. 발화 대기 중의 구매 · 재배정은 곧 발화로 편성에 들어가지만, 이 검사는 불이
            // 끝나는 전환 경로(통제 → 영수증 → 같은 틱 다음 화재)를 보므로 구매 뒤 불을 바로 끝낸다.
            check(session.TryBuyGarage(session.GarageSites[0].Cell, out _, allowDuringSeason: true) &&
                  AssignStationTruck(2, 1) && profile.TryBuy(UpgradeKind.ExtraTruck, out _),
                  "화재 사이에 차고 구매·재배정·차량 증차");

            check(FinishFireNow() == CalendarStep.NextFire && previous != unitManager,
                  "불 통제 → 같은 틱에 다음 불의 편성을 새로 생성한다 (정산 유예 없음)");
            check(unitManager.Trucks[0].Position == previous.Trucks[0].Position &&
                  unitManager.Crew.Position == previous.Crew.Position &&
                  unitManager.Dozers.Count > 0 && unitManager.Dozers[0].Position == previous.Dozers[0].Position &&
                  unitManager.Aircraft.Count == 5, "소방차·대원·불도저의 위치를 유지하고 항공기 전 기종이 존재한다");
            for (int i = 0; i < unitManager.Aircraft.Count; i++)
                check(unitManager.Aircraft[i].Position == previous.Aircraft[i].Position &&
                      unitManager.Aircraft[i].Kind == previous.Aircraft[i].Kind &&
                      gridRenderer.UnitModels.TryLastDraw(unitManager.Aircraft[i], out _, out _, out Vector2 travel) &&
                      Vector2.Dot(travel, new Vector2(12f, 6f).normalized) > 0.99f,
                      $"{unitManager.Aircraft[i].Kind} 위치·방향 유지");
            check(gridRenderer.UnitModels.TryLastDraw(unitManager.Truck, out _, out _, out Vector2 direction) &&
                  Vector2.Dot(direction, new Vector2(12f, 6f).normalized) > 0.99f, "살아남은 소방차가 보던 방향 유지");
            check(unitManager.Truck.Water == unitManager.Truck.WaterCapacity && !unitManager.Truck.HasOrderTarget &&
                  unitManager.Truck.Path.Count == 0, "살아남은 소방차도 물·명령·경로는 초기화");
            check(!unitManager.Trucks[1].Lost && unitManager.Trucks[1].Position == initial[previous.Trucks[1]],
                  "소실 소방차는 기지에서 충원");
            check(unitManager.Trucks[2].CurrentCell == unitManager.Stations[1].EntranceCell &&
                  unitManager.Trucks.Count == previous.Trucks.Count + 1 &&
                  unitManager.Trucks[3].Position != previous.Trucks[2].Position,
                  "재배정 및 새 차량은 배정 기지에서 시작");

            Vector2 field = new(32.5f, 34.5f);
            unitManager.Trucks[2].Position = field;
            check(FinishFireNow() == CalendarStep.NextFire &&
                  unitManager.Trucks[2].Position == field && unitManager.Trucks[2].RouteStart == unitManager.Trucks[2].CurrentCell,
                  "연달아 이어지는 다음 불도 현장 좌표와 현장 출발 경로를 유지한다");

            GameSnapshot save = session.Capture();
            using (var benchmark = new GameSession(config, session.Catalog, session.IgnitionSeed))
            {
                benchmark.Apply(save, session.IgnitionSeed);
                Vector2 home = benchmark.Units.Truck.Position;
                benchmark.Units.Truck.Position += Vector2.right * 12f;
                CalendarState calendar = benchmark.Capture().calendar;
                calendar.phase = (int)MissionPhase.Report;
                calendar.phaseClock = config.ReportGraceSeconds;
                benchmark.Mission.ImportCheckpoint(calendar);
                check(benchmark.Advance(config.TickInterval) == CalendarStep.NextFire &&
                      benchmark.Units.Truck.Position == home, "러너 밖 세션의 기본 틱은 기존 기지 배치를 유지한다");
                session.Apply(save, session.IgnitionSeed);
                SyncRenderAfterRebuild();
                check(unitManager.Truck.Position == initial[previous.Trucks[0]] && save.version == GameSnapshot.CurrentVersion,
                      "이어하기는 위치를 저장하지 않고 기지에서 시작한다");
            }

            Vector2 stationPosition = unitManager.Truck.Position;
            unitManager.Truck.Position += Vector2.right * 12f;
            check(FinishFireNow(summerWindowClosed: true) == CalendarStep.EnterOffSeason &&
                  unitManager.Truck.Position == stationPosition, "여름 창이 닫힌 뒤 불이 끝나면 겨울 진입은 기지 재배치");
            unitManager.Truck.Position += Vector2.right * 12f;
            SetPhase(MissionPhase.OffSeason, mission.Season.WindowGameMinutes);
            check(TickOnce(config.TickInterval) == CalendarStep.EnterFireSeason &&
                  unitManager.Truck.Position == stationPosition, "여름 진입은 기지 재배치");
        }

        private IEnumerator VerifyGarageStorage(Action<bool, string> check)
        {
            StartNewGame();
            profile.Earn(60000f);
            var site = session.GarageSites[0];
            var other = session.GarageSites[1];
            bool ready = session.TryBuyGarage(site.Cell, out _, allowDuringSeason: true) &&
                         session.TryBuyGarage(other.Cell, out _, allowDuringSeason: true) &&
                         AssignStationTruck(0, 1) && AssignStationTruck(1, 1);
            check(ready, "차고 2곳과 구매 차고 소속 차량 2대를 준비했다");
            if (!ready) yield break;
            RebuildForNewFire();
            HoldMission();
            paused = true;
            FocusOnGarage(site);

            var truck = unitManager.Trucks[0];
            var wing = unitManager.Trucks[1];
            var headquartersTruck = unitManager.Trucks[2];
            bool IsStored(FireTruck vehicle) => vehicle.IsStored;
            Vector2 ScreenAt(Vector3 world) => viewCamera.WorldToScreenPoint(world);
            Vector2 LabelAt(FireStation station)
            {
                // 실제 그려지는 이름표 자리 — 월드 위치를 거꾸로 추정하지 않는다.
                if (!TryGetStationLabel(station, out Rect rect, StoredStationLabelWidth))
                    throw new InvalidOperationException($"{station.Cell} 기지의 화면 이름표가 없습니다.");
                return new Vector2(rect.center.x, Screen.height - rect.center.y);
            }
            Vector2 MapAt(Vector2 position) => ScreenAt(gridRenderer.transform.TransformPoint(new Vector3(
                position.x * config.CellSizeMeters, gridRenderer.SurfaceHeightAtGrid(position.x, position.y),
                position.y * config.CellSizeMeters)));
            string Label(int station) => StoredStationLabel(station);

            unitManager.SelectAt(truck.Position, 0.15f);
            check(IsStored(truck) && IsStored(wing) && IsStored(headquartersTruck) &&
                  truck.CurrentCell == site.EntranceCell && headquartersTruck.CurrentCell == unitManager.Station.EntranceCell &&
                  !unitManager.IsSelected(truck) &&
                  !gridRenderer.UnitModels.TryLastDraw(truck, out _, out _, out _),
                  "기지에서 시작한 차량은 입구 칸에 있고 화면과 클릭 대상에서 빠진다");
            check(Label(1) == "소방서 1 · 대기 2대" && Label(2) == "소방서 2 · 대기 0대" &&
                  Label(0) == "본부 · 대기 1대", "기지 이름표가 실제 보관 대수를 표시한다");

            Mouse mouse = InputSystem.AddDevice<Mouse>();
            var previousBackground = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            try
            {
                yield return GarageMouseFrame(mouse, new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
                FocusOnGarage(site);
                yield return null;
                yield return null;
                // 현재 화면: 이름표 클릭 = 오른쪽 기지 패널 + 그 기지 보관 차량 전부 선택(옛 이름 목록 팝업은 없다).
                yield return GarageClick(mouse, LabelAt(site));
                check(openedStation == 1 && unitManager.Selected.Count == 2 && unitManager.IsSelected(truck) && unitManager.IsSelected(wing),
                    $"기지 이름표 클릭으로 기지 패널이 열리고 보관 차량 전부 선택 (패널 {openedStation} · 선택 {unitManager.Selected.Count})");

                unitManager.SelectOnly(truck);
                Vector2 entrance = truck.Position;
                Vector2 command = MapAt(site.Center + Vector2.right * 5f);
                yield return GarageClick(mouse, command, MouseButton.Right);
                gridRenderer.Refresh();
                check(!IsStored(truck) && IsStored(wing) && truck.Position == entrance &&
                      gridRenderer.UnitModels.TryLastDraw(truck, out _, out _, out _) && Label(1) == "소방서 1 · 대기 1대",
                    "출동 명령 직후 입구에서 모델이 다시 보이고 대기 대수가 내려간다");
                for (int i = 0; i < 80; i++) unitManager.Tick(config.TickInterval, grid);
                check(truck.Position != entrance, "출동 차량이 입구에서 실제로 이동한다");
                for (int i = 0; i < 800 && truck.HasOrderTarget; i++) unitManager.Tick(config.TickInterval, grid);

                // 연속 진행: 불이 끝나면(통제 → 같은 틱 다음 화재) 현장 차는 현장에, 보관 차는 숨겨진 채 이어진다.
                Vector2 field = truck.Position;
                check(FinishFireNow() == CalendarStep.NextFire, "불이 끝나면 같은 틱에 다음 화재 편성으로 넘어간다");
                HoldMission();
                truck = unitManager.Trucks[0];
                wing = unitManager.Trucks[1];
                check(truck.Position == field && !IsStored(truck) && IsStored(wing),
                    "다음 불에서도 현장 차는 현장에 있고 보관 차량은 숨겨져 있다");

                unitManager.SelectOnly(truck);
                FocusOnGarage(other);
                yield return null;
                yield return null;
                yield return GarageClick(mouse, LabelAt(other), MouseButton.Right);
                check(truck.Position == field && !truck.HasOrderTarget && !IsStored(truck) &&
                      toastText == $"{truck.Name}는 소방서 1 소속입니다. 소속 기지만 들어갈 수 있습니다",
                    "다른 기지의 이름표를 우클릭해도 이동하지 않는다");
                FocusOnGarage(site);
                yield return null;
                yield return null;
                yield return GarageClick(mouse, LabelAt(site), MouseButton.Right);
                for (int i = 0; i < 1200 && !IsStored(truck); i++) unitManager.Tick(config.TickInterval, grid);
                gridRenderer.Refresh();
                check(IsStored(truck) && truck.CurrentCell == site.EntranceCell && Label(1) == "소방서 1 · 대기 2대" &&
                      !gridRenderer.UnitModels.TryLastDraw(truck, out _, out _, out _),
                    "소속 기지 이름표로 도로 복귀한 뒤 다시 숨는다");
                HandleEscape();
                check(!ShellBlocksGame, "Esc는 게임을 막는 화면을 열지 않는다");
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = previousBackground;
            }
        }

        private IEnumerator VerifyLiveShop(Action<bool, string> check)
        {
            StartNewGame();
            session.ReplaceMission(20261126);
            profile.Earn(60000f);
            var sites = session.GarageSites;
            bool ready = session.TryBuyGarage(sites[0].Cell, out _, allowDuringSeason: true) &&
                         session.TryBuyGarage(sites[1].Cell, out _, allowDuringSeason: true) &&
                         profile.TryBuy(UpgradeKind.ExtraTruck, out _);
            for (int i = 0; i < profile.GarageCapacity; i++) ready &= AssignStationTruck(i, 1);
            RebuildForNewFire();
            for (int i = 0; i < 500 && mission.Phase == MissionPhase.Standby; i++) TickOnce(config.TickInterval);
            ready &= mission.Phase == MissionPhase.Active;
            check(ready, "구매 차고 두 곳 중 한 곳을 채우고 실제 발화에 도달한다");
            if (!ready) yield break;

            // 표본 화점이 차고와 가까우면 자동 살수로 검증 도중 불이 끝날 수 있다.
            Vector2Int fire = mission.IgnitionCell;
            Vector2 distant = new(fire.x < grid.Width / 2 ? grid.Width - 12.5f : 12.5f,
                                  fire.y < grid.Height / 2 ? grid.Height - 12.5f : 12.5f);
            foreach (FireTruck vehicle in unitManager.Trucks)
            {
                vehicle.TeleportForTest(distant);
                vehicle.SetAnchorForTest(distant);
            }

            timeScaleIndex = 2;
            paused = true;
            OpenShop();
            check(SpeedLocked && CurrentTimeScale == 1f && !paused, "열면 기존 배속 잠금으로 1배속 진행한다");
            float time = mission.ElapsedGameMinutes;
            AdvanceSimulation(1f);
            check(mission.Phase == MissionPhase.Active && mission.ElapsedGameMinutes > time, "진행 중 상점을 열어도 화재 시간이 흐른다");

            Keyboard keyboard = InputSystem.AddDevice<Keyboard>();
            Mouse mouse = InputSystem.AddDevice<Mouse>();
            var previousBackground = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            void KeyFrame(params Key[] keys)
            {
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys));
                InputSystem.Update();
                keyboard.MakeCurrent();
                HandleKeys();
            }
            try
            {
                KeyFrame(Key.Space, Key.Digit4);
                check(!paused && timeScaleIndex == 2 && CurrentTimeScale == 1f, "상점을 열어 둔 채 일시정지와 배속 바꾸기를 막는다");
                KeyFrame();
                var truck = unitManager.Trucks[0];
                unitManager.SelectOnly(truck);
                FocusOnGarage(unitManager.Stations[1]);
                Vector2 map = new(Screen.width * 0.7f, Screen.height * 0.5f);
                yield return GarageClick(mouse, map, MouseButton.Right);
                check(!truck.HasOrderTarget && truck.Path.Count == 0, "장비 상점 뒤 지도에 출동 명령을 내리지 않는다");

                CloseShop();
                check(paused && timeScaleIndex == 2, "닫으면 열기 전의 일시정지와 선택 배속을 복원한다");
                paused = false;
                float original = CurrentTimeScale;
                OpenShop(manageStations: true);
                time = mission.ElapsedGameMinutes;
                AdvanceSimulation(1f);
                check(SpeedLocked && mission.ElapsedGameMinutes > time, "진행 중 기지 관리에서도 화재 시간이 흐른다");

                // 화재 중 재배정: 만차 · 같은 기지는 거부하고, 성공은 「다음 화재부터」다.
                int openTruck = profile.GarageCapacity;
                string name = unitManager.Trucks[openTruck].Name;
                check(!AssignStationTruck(openTruck, 1) && profile.TruckStationOf(openTruck) == 0 &&
                      shopMessage == "소방서 1은 자리가 없습니다 (3/3대). 다른 소방서를 누르세요", "만차 안내와 변경 거부");
                check(!AssignStationTruck(openTruck, 0) && profile.TruckStationOf(openTruck) == 0 &&
                      shopMessage == $"{name}는 이미 본부 소속입니다", "같은 곳 안내와 변경 거부");
                check(AssignStationTruck(openTruck, 2) && profile.TruckStationOf(openTruck) == 2 &&
                      shopMessage == $"{name} → 소방서 2 (다음 화재부터)", "성공 안내와 다음 화재 배정");

                float points = profile.Points;
                int price = profile.PriceOf(UpgradeKind.GarageStation);
                int stationsBefore = unitManager.Stations.Count;
                BuyGarageFromPanel(sites[2].Cell);
                check(profile.Points == points - price && profile.Garages.Count == stationsBefore &&
                      unitManager.Stations.Count == stationsBefore &&
                      shopMessage.Contains("인수") && shopMessage.Contains("다음 화재부터 사용할 수 있습니다"),
                      "차고 인수는 즉시 결제하고 장비 편성은 다음 불부터");
                ShopItem tank = session.Catalog.Find(UpgradeKind.TankCapacity);
                float beforeCapacity = truck.WaterCapacity;
                points = profile.Points;
                price = profile.PriceOf(tank.kind);
                check(BuyItem(tank) && profile.Points == points - price && truck.WaterCapacity == beforeCapacity,
                    "장비 구매도 즉시 포인트 차감하고 성능은 유지");
                CloseShop();
                check(!SpeedLocked && CurrentTimeScale == original, "진행 중 기지 관리를 닫으면 이전 배속으로 복원한다");

                check(FinishFireNow() == CalendarStep.NextFire &&
                      unitManager.Stations.Count == stationsBefore + 1 && unitManager.Truck.WaterCapacity > beforeCapacity &&
                      unitManager.Trucks[openTruck].CurrentCell == unitManager.Stations[2].EntranceCell,
                      "불이 끝난 다음 불에 차고·장비 효과·새 배정이 반영된다");
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.RemoveDevice(keyboard);
                InputSystem.settings.backgroundBehavior = previousBackground;
            }
        }

        private IEnumerator VerifyGarageCamera(Action<bool, string> check)
        {
            ContinueGame();
            bool ready = mission.Phase == MissionPhase.Report && session.GarageSites.Count > 0;
            check(ready, "정산 단계의 차고 확인 저장을 열었다");
            if (!ready) yield break;
            OpenShop(manageStations: true);
            yield return null;
            yield return null;
            FocusOnGarage(session.GarageSites[0]);
            float before = zoomVisibleCells;
            check(Mathf.Approximately(before, Mathf.Clamp(24f, config.ZoomMinCellsVisible, config.ZoomMaxCellsVisible)),
                "위치 보기의 확대 배율을 유지한다");
            Vector2 map = new(Screen.width * 0.7f, Screen.height * 0.5f);
            Vector2 panel = new(32f, Screen.height * 0.5f);

            Mouse mouse = InputSystem.AddDevice<Mouse>();
            var previousBackground = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            try
            {
                yield return GarageMouseFrame(mouse, map, scroll: 120f);
                check(zoomVisibleCells < before, "기지 관리 중 지도 위 휠이 확대한다");
                float zoom = zoomVisibleCells;
                Vector3 focus = cameraFocus;
                yield return GarageMouseFrame(mouse, panel, scroll: 120f);
                check(Mathf.Approximately(zoomVisibleCells, zoom) && cameraFocus == focus,
                    "왼쪽 패널 위 휠은 카메라를 움직이지 않는다");

                float yaw = viewCamera.transform.eulerAngles.y;
                yield return GarageMouseFrame(mouse, map, button: MouseButton.Middle);
                yield return GarageMouseFrame(mouse, map + Vector2.right * 70f, button: MouseButton.Middle);
                yield return GarageMouseFrame(mouse, map + Vector2.right * 70f);
                check(cameraFocus == focus && Mathf.Abs(Mathf.DeltaAngle(yaw, viewCamera.transform.eulerAngles.y)) > 1f,
                    "기지 관리 중 중클릭 드래그는 초점을 유지하고 카메라를 회전한다");
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = previousBackground;
            }
        }

        private IEnumerator GarageMouseFrame(Mouse mouse, Vector2 position, MouseButton? button = null, float scroll = 0f)
        {
            yield return null;
            var state = new MouseState { position = position, scroll = new Vector2(0f, scroll) };
            if (button.HasValue) state = state.WithButton(button.Value);
            InputSystem.QueueStateEvent(mouse, state);
            InputSystem.Update();
            mouse.MakeCurrent();
            HandleMouse();
        }

        private IEnumerator GarageClick(Mouse mouse, Vector2 position, MouseButton button = MouseButton.Left)
        {
            yield return GarageMouseFrame(mouse, position, button);
            yield return GarageMouseFrame(mouse, position);
        }

        private void VerifyGarageReopen(Action<bool, string> check)
        {
            ContinueGame();
            bool ready = shellMode == ShellMode.Playing && mission.Phase == MissionPhase.Report;
            check(ready, "기존 정산 단계의 상점 재진입 확인 저장을 열었다");
            if (!ready) return;

            OpenShop();
            ToggleStationManagement();
            check(ManagingStations, "기지 관리를 열었다");
            CloseShop();
            OpenShop();
            check(shopOpen && !stationManagementOpen, "기지 관리 열기 → 닫기 → 상점 열기: 장비 상점이 열린다");
        }

        private static void CaptureGarageCheck(string fileName)
        {
            Texture2D frame = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(Path.Combine(SaveService.Directory, fileName), frame.EncodeToPNG());
            Destroy(frame);
        }

        /// <summary>
        /// <c>-m1selftest shots</c> — 화면을 PNG로 남긴다(그래픽이 있는 실행에서만; <c>-nographics</c>면 빈 이미지).
        /// 사람이 빌드를 켜지 않아도 한글 글리프 · 레이아웃 · 해상도 스케일을 눈으로 볼 수 있게 한다.
        /// 화면별로 한 장씩: 타이틀 · 설정 · 플레이 · 정산 · 상점 · 겨울 · 한 해 결과 · 일시정지 · 이어하기가 켜진 타이틀 · 덮어쓰기 확인.
        /// </summary>
        private IEnumerator ShotsRoutine(StringBuilder log)
        {
            string dir = Path.Combine(SaveService.Directory, "shots");
            Directory.CreateDirectory(dir);
            float deadline = Time.realtimeSinceStartup + 300f;

            IEnumerator Shot(string name)
            {
                yield return null; yield return null;
                yield return new WaitForEndOfFrame();
                Texture2D texture = ScreenCapture.CaptureScreenshotAsTexture();
                File.WriteAllBytes(Path.Combine(dir, name + ".png"), texture.EncodeToPNG());
                Destroy(texture);
                log.AppendLine($"  · {name}.png ({Screen.width}x{Screen.height})");
            }

            if (selfTestStage == 0)
            {
                yield return Shot("01_title_nosave");
                settingsOpen = true;
                yield return Shot("02_settings");
                settingsOpen = false;

                StartNewGame();
                yield return VerifyEscapeInputPipeline((condition, what) =>
                    log.AppendLine((condition ? "  ✔ " : "  ✘ ") + what));
                paused = true;
                yield return Shot("03_playing");
                paused = false;

                session.Profile.Earn(900000f);   // 상점 화면에 살 수 있는 것이 보이게
                // 첫 판 정산까지
                while (session.Mission.Phase != MissionPhase.Report && Time.realtimeSinceStartup < deadline)
                {
                    for (int i = 0; i < 400; i++) { TickOnce(config.TickInterval); if (session.Mission.Phase == MissionPhase.Report) break; }
                    yield return null;
                }
                paused = true;
                yield return Shot("04_report");
                if (selfTestMode == "receipt-ui")
                {
                    // 바깥 클릭 도구(tools/click_receipt_ui.ps1)가 읽는다: 「단계 x y 폭 높이」(창 안 픽셀 · 왼쪽 위 원점).
                    string ready = Path.Combine(SaveService.Directory, "receipt_ui_ready.txt");
                    string ToggleLine(string step) => string.Format(CultureInfo.InvariantCulture, "{0} {1:F0} {2:F0} {3:F0} {4:F0}", step,
                        receiptToggleScreenRect.x, receiptToggleScreenRect.y, receiptToggleScreenRect.width, receiptToggleScreenRect.height);
                    File.WriteAllText(ready, ToggleLine("expand"));
                    while (!receiptDetails && Time.realtimeSinceStartup < deadline) yield return null;
                    log.AppendLine(receiptDetails ? "  ✔ 실제 버튼으로 영수증 펼침" : "  ✘ 영수증 펼침 대기 시간 초과");
                    yield return null; yield return null;   // 펼친 영수증의 버튼 자리가 그려진 뒤
                    File.WriteAllText(ready, ToggleLine("collapse"));
                    while (receiptDetails && Time.realtimeSinceStartup < deadline) yield return null;
                    log.AppendLine(!receiptDetails ? "  ✔ 실제 버튼으로 영수증 접음" : "  ✘ 영수증 접기 대기 시간 초과");
                }
                receiptDetails = true;
                yield return Shot("04a_report_details");
                reportScroll = new Vector2(0f, 10000f);
                yield return Shot("04b_report_details_bottom");
                autoSaver.SaveNow();
                var beforeReceipt = new ScoreReceipt(mission.Score);
                ContinueGame();
                var afterReceipt = new ScoreReceipt(mission.Score);
                bool receiptRestored = !receiptDetails && beforeReceipt.EarnedText == afterReceipt.EarnedText && beforeReceipt.ExpenseText == afterReceipt.ExpenseText && beforeReceipt.NetText == afterReceipt.NetText;
                log.AppendLine(receiptRestored ? "  ✔ 정산 이어하기: 같은 영수증 · 접힌 상태" : "  ✘ 정산 영수증 복원 불일치");
                yield return Shot("04c_report_restored");
                var originalReport = mission.ExportDetails();
                var negativeReport = mission.ExportDetails();
                float extra = Mathf.Max(0f, negativeReport.score.NetTotal) + 1000f;
                negativeReport.score.CrewDeathPenalty += extra;
                negativeReport.score.NetTotal -= extra;
                negativeReport.score.Total = 0f;
                mission.ImportDetails(negativeReport);
                ResetReceipt();
                yield return Shot("04d_report_negative");
                mission.ImportDetails(originalReport);
                ResetReceipt();
                shopOpen = true;
                yield return Shot("05_shop");
                shopOpen = false;
                paused = false;

                // 겨울까지
                while (session.Mission.Phase != MissionPhase.OffSeason && Time.realtimeSinceStartup < deadline)
                {
                    for (int i = 0; i < 400; i++) { TickOnce(config.TickInterval); if (session.Mission.Phase == MissionPhase.OffSeason) break; }
                    yield return null;
                }
                paused = true;
                yield return Shot("06_winter");
                paused = false;

                // 새 해 — 한 해 결과 화면
                while (shellMode != ShellMode.YearResult && Time.realtimeSinceStartup < deadline)
                {
                    for (int i = 0; i < 400 && shellMode == ShellMode.Playing; i++) TickOnce(config.TickInterval);
                    yield return null;
                }
                yield return Shot("07_yearresult");
                DismissYearResult();
                paused = true;

                HandleEscape();
                yield return Shot("08_pause");
                settingsOpen = true;
                yield return Shot("09_pause_settings");
                settingsOpen = false;
                ResumeFromPause();

                selfTestStage = 1;
                File.WriteAllText(Path.Combine(dir, "log.txt"), log.ToString());
                SaveAndReturnToTitle();
                yield break;
            }

            // 씬을 다시 불러온 뒤: 저장이 있는 타이틀
            yield return Shot("10_title_with_save");
            confirmNewGame = true;
            yield return Shot("11_title_confirm");
            confirmNewGame = false;
            ContinueGame();
            yield return Shot("12_continued");

            string previous = File.Exists(Path.Combine(dir, "log.txt")) ? File.ReadAllText(Path.Combine(dir, "log.txt")) : "";
            string completeLog = previous + log;
            File.WriteAllText(Path.Combine(dir, "log.txt"), completeLog);
            SelfTestFinish(new StringBuilder("[자체 검사 shots] 영수증 펼침/복원/음수 포함" + System.Environment.NewLine + completeLog), !completeLog.Contains("✘"));
        }

        /// <summary>
        /// 실제 InputSystem 상태 이벤트 → 정상 프레임의 HandleKeys → HandleEscape 배선을 확인한다.
        /// HandleKeys/HandleEscape를 직접 부르지 않는다. 메뉴가 열려 있을 때의 정지와 닫은 뒤 실제 재개를 각각 확인한다.
        /// </summary>
        private IEnumerator VerifyEscapeInputPipeline(Action<bool, string> check)
        {
            Keyboard keyboard = Keyboard.current;
            check(keyboard != null, "입력 배선: InputSystem 키보드가 있다");
            if (keyboard == null) yield break;

            check(shellMode == ShellMode.Playing, "입력 배선: 새 게임의 플레이 상태에서 검사한다");
            if (shellMode != ShellMode.Playing) yield break;

            var pressedKeys = new System.Collections.Generic.List<Key>();
            foreach (var key in keyboard.allKeys)
                if (key.isPressed) pressedKeys.Add(key.keyCode);
            var originalKeys = new KeyboardState(keyboard.imeSelected.isPressed, pressedKeys.ToArray());
            bool originalPaused = paused;
            bool originalAim = sprayAimMode;
            ShellMode originalMode = shellMode;
            float clockBefore = session.Mission.Season.ElapsedGameMinutes;

            paused = true;
            sprayAimMode = false;
            try
            {
                // 이전 키 상태를 놓고 정상 프레임을 진행해야 다음 Esc가 새 눌림으로 처리된다.
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                yield return null; yield return null;

                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Escape));
                yield return null; yield return null;
                check(keyboard.escapeKey.isPressed && shellMode == ShellMode.Paused,
                    "입력 배선: Esc 이벤트가 정상 프레임을 거쳐 일시정지 메뉴를 연다");

                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                yield return null; yield return null;
                check(!keyboard.escapeKey.isPressed && shellMode == ShellMode.Paused,
                    "입력 배선: Esc 해제 뒤에도 일시정지 메뉴가 유지된다");
                check(Mathf.Approximately(clockBefore, session.Mission.Season.ElapsedGameMinutes),
                    "입력 배선: 일시정지 메뉴가 열린 동안 계절 시계가 변하지 않는다");

                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Escape));
                yield return null; yield return null;
                check(keyboard.escapeKey.isPressed && shellMode == ShellMode.Playing && !paused && CurrentTimeScale > 0f,
                    "입력 배선: 두 번째 Esc가 메뉴를 닫고 실제 시뮬을 재개한다");

                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                yield return null; yield return null;
                check(!keyboard.escapeKey.isPressed && shellMode == ShellMode.Playing,
                    "입력 배선: 키 해제 뒤 플레이 상태가 유지된다");
            }
            finally
            {
                if (keyboard.added) InputSystem.QueueStateEvent(keyboard, originalKeys);
                paused = originalPaused;
                sprayAimMode = originalAim;
                shellMode = originalMode;
            }
        }

        /// <summary>정산 체크포인트도 이어하기 직후에는 정지하고, 메뉴에서 재개하면 유예가 1배로 흐른다.</summary>
        private IEnumerator VerifyReportPauseResume(Action<bool, string> check)
        {
            bool saved = autoSaver.SaveNow();
            check(saved, "정산 재개: 정산 체크포인트를 저장했다");
            if (!saved) yield break;

            ContinueGame();
            check(mission.Phase == MissionPhase.Report && paused && CurrentTimeScale == 0f,
                "정산 재개: 이어하기 직후 정산 유예도 정지한다");
            float seasonBefore = mission.Season.ElapsedGameMinutes;
            float phaseBefore = mission.PhaseClockSeconds;
            yield return null; yield return null;
            check(Mathf.Approximately(seasonBefore, mission.Season.ElapsedGameMinutes)
                  && Mathf.Approximately(phaseBefore, mission.PhaseClockSeconds),
                "정산 재개: 실제 프레임이 지나도 계절·정산 시계가 멈춰 있다");

            HandleEscape();
            check(shellMode == ShellMode.Paused, "정산 재개: Esc 메뉴를 연다");
            ResumeFromPause();
            check(shellMode == ShellMode.Playing && !paused && Mathf.Approximately(CurrentTimeScale, 1f),
                "정산 재개: 메뉴의 계속으로 1배속 유예를 재개한다");
            TickOnce(config.TickInterval);
            check(mission.Phase != MissionPhase.Report || mission.PhaseClockSeconds > phaseBefore,
                "정산 재개: 재개 뒤 정산 시계가 전진한다");
        }

        private void SelfTestFinish(StringBuilder log, bool ok)
        {
            log.AppendLine(ok ? "▶ 통과" : "▶ 실패");
            string text = log.ToString();
            try { File.WriteAllText(Path.Combine(SaveService.Directory, "selftest_result.txt"), text); } catch { /* 결과 파일 실패는 로그로 */ }
            if (ok) Debug.Log(text); else Debug.LogError(text);
            Application.Quit(ok ? 0 : 1);
        }

        private static string[] ToLines(System.Collections.Generic.SortedDictionary<string, string> signature)
        {
            var lines = new string[signature.Count];
            int index = 0;
            foreach (var pair in signature) lines[index++] = pair.Key + "\t" + pair.Value;
            return lines;
        }

        private static System.Collections.Generic.SortedDictionary<string, string> FromLines(string[] lines)
        {
            var result = new System.Collections.Generic.SortedDictionary<string, string>();
            foreach (string line in lines)
            {
                int tab = line.IndexOf('\t');
                if (tab > 0) result[line.Substring(0, tab)] = line.Substring(tab + 1);
            }
            return result;
        }
    }
}
