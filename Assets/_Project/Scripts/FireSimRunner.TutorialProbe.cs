using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>
        /// ⑩ 첫 불(건물 화재) 안내 8단계와 첫 겨울 안내를 끝까지 — <c>-m1selftest city-tutorial</c>(도시 화재 규칙 · 1280×720 · 1920×1080).
        /// 버튼을 누른 것과 같은 함수(알림 카드 · 기지 탭 · 지점 명령 · 「급수」 · 영수증 · 「확인」)를 부른다.
        /// </summary>
        private IEnumerator VerifyTutorial(Action<bool, string> check)
        {
            UserSettings.Current.tutorialFinished = false;
            UserSettings.Current.seenTipMask = 0;
            SetSituationTipsDisabled(true);   // 상황 팁은 아래에서 따로 본다 — 안내 진행 중 팁 알림이 카드 자리를 밀지 않게
            ResetWinterTutorial();
            StartNewGame();
            paused = true;
            yield return new WaitForEndOfFrame();
            check(session.CityFires && tutorialStep == TutorialStep.FireLocation && !TutorialStepVisible,
                "① 새 게임에서 첫 불 안내 시작 · 첫 건물 불을 기다린다");
            yield return CaptureM3Frame("tutorial-1", check);

            for (int i = 0; i < 600 && !TutorialBuildingFireActive; i++) TickOnce(config.TickInterval);
            if (!TutorialBuildingFireActive) { check(false, "첫 건물 불(게임 2분)"); yield break; }
            BuildingIncident first = session.Buildings.ActiveIncidents.First();
            yield return null;   // 알림 목록은 프레임마다 한 번 만든다
            yield return new WaitForEndOfFrame();
            UiAlert fireAlert = RefreshUiAlerts().FirstOrDefault(a => a.Kind == UiAlertKind.BuildingFire);
            check(TutorialStepVisible && fireAlert != null && fireAlert.Title.StartsWith("건물 화재 · ") &&
                ignitionNoticeRect.xMin > UiW * .5f,
                $"첫 건물 불 알림이 오른쪽 위에 「{fireAlert?.Title}」 (칸 {ignitionNoticeRect})");
            Rect shopButton = UiTopLayout().Shop;
            var forbidden = new Event { type = EventType.MouseDown, button = 0, mousePosition = shopButton.center * UiScale };
            var allowed = new Event { type = EventType.MouseDown, button = 0, mousePosition = guidanceTargetRect.center * UiScale };
            FilterGuidanceInput(forbidden);
            FilterGuidanceInput(allowed);
            check(GuidanceLocksInput && registeredGuidanceTarget == GuidanceTarget.Ignition &&
                forbidden.type == EventType.Used && allowed.type == EventType.MouseDown,
                "첫 불 강조 단계가 상점 클릭을 막고 빨간 알림은 허용");
            if (fireAlert == null) yield break;
            ClickUiAlert(fireAlert);
            check(tutorialStep == TutorialStep.SelectTruck && tutorialFireCell == first.OriginCell, "② 알림을 누르면 그 자리로 가고 소방차 고르기 안내");

            ClickHudBaseTile(0);
            check(tutorialStep == TutorialStep.Dispatch && unitManager.HasTruckSelected, "③ 기지 탭(본부)을 누르면 소방차가 골라지고 출동 안내");
            zoomVisibleCells = 30f;
            CenterCameraOn(first.OriginCell);
            yield return new WaitForEndOfFrame();
            yield return CaptureM3Frame("tutorial-3", check);

            Building burning = session.Buildings.All[first.Origin];
            Vector2Int target = Vector2Int.FloorToInt(burning.Center);
            OrderGroundPoint(target, useRoads: true);
            check(tutorialStep == TutorialStep.Intensity && GuidanceCanConfirm, "④ 불난 건물을 우클릭(지점 명령)하면 세기 안내 · 확인");
            // 본부 소방차가 다 가면 첫 불(세기 10 남짓)은 1게임분 안에 꺼진다 — 멈춘 채로 막대를 본다.
            yield return null;
            yield return new WaitForEndOfFrame();
            check(DrawnBuildingFireBars >= 1, $"건물 위 세기 막대 ({DrawnBuildingFireBars}개)");
            yield return CaptureM3Frame("tutorial-4", check);
            ConfirmActiveGuidance();
            check(tutorialStep == TutorialStep.Spread && GuidanceCanConfirm, "⑤ 확인하면 번짐 · 무너짐 안내");
            ConfirmActiveGuidance();
            check(tutorialStep == TutorialStep.Refill && GuidanceCanConfirm && !GuidanceLocksInput,
                "⑥ 소화전 급수 안내 — 확인 단추가 있지만 명령 칸은 누를 수 있다");
            yield return new WaitForEndOfFrame();
            check(BuildUiCommands().Any(c => c.Name == "급수"), "명령 칸에 「급수」가 있다");
            yield return CaptureM3Frame("tutorial-6", check);
            RefillHudSelection();
            TickOnce(config.TickInterval);
            check(tutorialStep == TutorialStep.Receipt && !TutorialStepVisible &&
                unitManager.Trucks.Any(t => t.Activity is TruckActivity.Moving or TruckActivity.Refilling),
                "⑦ 「급수」를 누르면 가까운 급수 지점으로 가고 영수증 안내(불을 끌 때까지 기다림)");

            foreach (int id in first.Buildings.ToList())
                if (session.Buildings.All[id].IsBurning) session.Buildings.SetIntensityForTest(session.Buildings.All[id], 0f);
            yield return null;
            yield return new WaitForEndOfFrame();
            UiAlert receiptAlert = RefreshUiAlerts().FirstOrDefault(a => a.Kind == UiAlertKind.Receipt);
            check(TutorialStepVisible && tutorialFirstReceipt && receiptAlert != null && receiptAlert.Receipt.Building != null,
                $"불을 끄면 초록 영수증 알림 「{receiptAlert?.Title}」");
            if (receiptAlert == null) yield break;
            ClickUiAlert(receiptAlert);
            yield return new WaitForEndOfFrame();
            check(ReceiptWindowOpen && tutorialStep == TutorialStep.Wildfire, "⑧ 영수증을 열면 산불 예고 안내");
            yield return CaptureM3Frame("tutorial-receipt", check);
            CloseReceiptWindow();
            ConfirmActiveGuidance();
            check(tutorialStep == TutorialStep.None && UserSettings.Load().tutorialFinished, "확인하면 끝 · UserSettings에 기록");

            StartNewGame();
            check(tutorialStep == TutorialStep.None, "완료한 안내는 다시 안 뜬다");
            RestartTutorial();
            StartNewGame();
            check(tutorialStep == TutorialStep.FireLocation, "다시 보기 뒤 새 게임에서 시작");
            FinishTutorial();
            check(tutorialStep == TutorialStep.None && UserSettings.Load().tutorialFinished, "건너뛰기 유지");
            paused = true;

            // 첫 겨울 안내(도시) — 겨울에도 건물 불 · 16배속 문구 → 업그레이드 → 훈련. 소각 · 시설은 산불이 열린 뒤 첫 겨울에.
            ResetWinterTutorial();
            profile.Earn(40000f);
            mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            for (int i = 0; i < 40 && !InWinter; i++) TickOnce(config.TickInterval);
            yield return new WaitForEndOfFrame();
            check(InWinter && winterTutorialStep == WinterTutorialStep.Welcome &&
                GuidanceInstruction == CityWinterWelcome && GuidanceInstruction.Contains("겨울에도 건물 불은 나요. 불이 없을 때만 16배속을 쓸 수 있어요."),
                $"첫 겨울 안내 첫 줄 「{GuidanceInstruction}」");
            check(WinterGuideChecklist.Count(row => !string.IsNullOrEmpty(row)) == 3, "산불 전 첫 겨울 목록은 환영 · 업그레이드 · 훈련 셋");
            yield return CaptureM3Frame("tutorial-winter", check);
            ConfirmActiveGuidance();
            check(winterTutorialStep == WinterTutorialStep.Headquarters, "확인 → 업그레이드 안내(소각은 건너뜀)");
            OpenUpgradeWindow(0);
            check(winterTutorialStep == WinterTutorialStep.Train, "업그레이드 창 → 훈련 안내");
            // 겨울에도 건물 불이 나 소방차 하나가 나가 있을 수 있다 — 훈련을 받을 수 있는 차를 고른다(실제 훈련 동작 그대로).
            bool trained = false;
            foreach (FireTruck candidate in unitManager.Trucks)
                if (!trained) trained = TryTrainFromStation(candidate);
            check(trained && winterTutorialStep == WinterTutorialStep.None && UserSettings.Load().winterTutorialFinished &&
                !UserSettings.Load().wildfireWinterTutorialFinished, "훈련하면 첫 겨울 안내가 끝난다(시설 안내 없이)");
            CloseShop();

            // 산불이 열린 뒤 첫 겨울 — 계획 소각 · 시설 안내만(훈련 제외).
            typeof(GameSession).GetProperty(nameof(GameSession.WildfireUnlocked)).SetValue(session, true);
            BeginWinterTutorial();
            check(winterTutorialStep == WinterTutorialStep.Welcome && GuidanceInstruction == WildfireWinterWelcome &&
                WinterGuideChecklist.Count(row => !string.IsNullOrEmpty(row)) == 8, "산불이 열린 뒤 첫 겨울에 소각 · 시설 안내");
            ConfirmActiveGuidance();
            check(winterTutorialStep == WinterTutorialStep.SelectCrew, "확인 → 대원 고르기(계획 소각)");
            SkipActiveGuidance();
            check(winterTutorialStep == WinterTutorialStep.None && UserSettings.Load().wildfireWinterTutorialFinished,
                "건너뛰면 산불 겨울 안내 완료가 저장된다");

            // 상황 팁 — 산불 전용 팁(극한 · 비화 · 마을)은 산불이 열린 뒤에만. 건물 불 팁이 하나 늘었다.
            typeof(GameSession).GetProperty(nameof(GameSession.WildfireUnlocked)).SetValue(session, false);
            ClearIncidentMessages();
            UserSettings.Current.seenTipMask = 0;
            void ObserveTips()
            {
                int[] grades = (int[])typeof(FireGrid).GetField("gradeCounts", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(grid);
                grades[(int)FireIntensityGrade.Extreme] = 1;
                typeof(FireGrid).GetProperty(nameof(FireGrid.AssetIgnitedByGround)).SetValue(grid, 1);
                typeof(FireGrid).GetProperty(nameof(FireGrid.SpotFireCount)).SetValue(grid, 1);
                typeof(Unit).GetProperty(nameof(Unit.Lost)).SetValue(unitManager.Trucks[0], true);
                Building hot = session.Buildings.All.First(b => b.CanIgnite);
                session.Buildings.IgniteForTest(hot);
                session.Buildings.SetIntensityForTest(hot, 60f);
                profile.Earn(ShopCatalog.PriceAt(session.Catalog.Find(UpgradeKind.HelipadStation), 0));
                ObserveTutorialFire();
                OnCalendarStep(CalendarStep.EnterOffSeason);
                BuyItem(session.Catalog.Find(UpgradeKind.LightHeli));
            }
            SetSituationTipsDisabled(true);
            ObserveTips();
            check(placementNotices.Count == 0 && UserSettings.Load().disableTips, "팁 끄기 및 설정 저장");
            SetSituationTipsDisabled(false);
            ObserveTips();
            ObserveTips();
            SituationTip[] cityTips = { SituationTip.Winter, SituationTip.UnitLost, SituationTip.AircraftPurchase,
                SituationTip.CanAffordHelipad, SituationTip.BuildingFire };
            check(placementNotices.Count == cityTips.Length && placementNotices.All(n => n.IsTip) &&
                cityTips.All(t => placementNotices.Count(n => n.Text == SituationTipTextOf(t)) == 1) &&
                placementNotices.Any(n => n.Text == "불이 커지기 전에 끄세요. 세기가 높을수록 옆 건물로 잘 번져요.") &&
                placementNotices.Any(n => n.Text == CityWinterTipText),
                $"산불 전에는 팁 {cityTips.Length}개(건물 불 팁 포함 · 극한 · 비화 · 마을 팁 없음) — 실제 {placementNotices.Count}개");
            typeof(GameSession).GetProperty(nameof(GameSession.WildfireUnlocked)).SetValue(session, true);
            ObserveTips();
            check(placementNotices.Count == SituationTipText.Length && UserSettings.Load().seenTipMask == AllSituationTipsMask,
                $"산불이 열리면 산불 팁까지 {SituationTipText.Length}개가 한 번씩");
            yield return new WaitForEndOfFrame();
            yield return CaptureM3Frame("situation-tip", check);
            if (hudWrappedLabel == null) { check(false, "화면 글자 스타일 생성"); yield break; }
            float lessonTextHeight = TutorialText.Max(text => hudWrappedLabel.CalcHeight(new GUIContent(text), GuidanceTextWidth));
            float tipTextHeight = SituationTipText.Append(CityWinterTipText)
                .Max(text => hudWrappedLabel.CalcHeight(new GUIContent(text), 288f));
            check(hudWrappedLabel.fontSize >= 14 && hudWrappedLabel.wordWrap &&
                lessonTextHeight <= 128f && tipTextHeight <= TipToastHeight - 12f,
                $"줄바꿈과 최소 14px · {Screen.width}×{Screen.height} · 안내 {lessonTextHeight:F0}px · 팁 {tipTextHeight:F0}px");
        }

        private static IEnumerator CaptureM3Frame(string name, Action<bool, string> check)
        {
            yield return null;
            yield return new WaitForEndOfFrame();
            string path = Path.Combine(SaveService.Directory, $"{name}.png");
            ScreenCapture.CaptureScreenshot(path);
            for (int frames = 0; frames < 60 && !File.Exists(path); frames++) yield return null;
            check(File.Exists(path), $"{name}.png 캡처");
        }

        private IEnumerator CaptureWinterPreparation(Action<bool, string> check)
        {
            bool fixture = InWinter && mission.Season.Year == 1 && paused && profile.Points == 40000f &&
                unitManager.Crews.Count > 0 && unitManager.Dozers.Count > 0 && unitManager.Trucks.Count > 0;
            check(fixture, "겨울 실행기 시작 · 1년 차 · 40,000점 · 세 지상 장비");
            if (!fixture) yield break;
            SetSituationTipsDisabled(true);

            var cells = from y in Enumerable.Range(0, grid.Height)
                        from x in Enumerable.Range(0, grid.Width)
                        select new Vector2Int(x, y);
            CrewSquad crew = unitManager.Crews[0];
            Vector2Int burn = cells.Where(grid.CanPrescribedBurn)
                .Where(cell => (cell - crew.CurrentCell).sqrMagnitude >= 64)
                .OrderBy(cell => (cell - crew.CurrentCell).sqrMagnitude).First();
            unitManager.SelectOnly(crew);
            BeginPrescribedBurnOrder();
            PaintBurnBrush(burn);
            check(session.TryOrderPrescribedBurn(burnBrushCells, out _), "소각 붓으로 작업 지정");
            SetHudOrder(HudOrder.None);
            zoomVisibleCells = 12f;
            CenterCameraOn(burn);
            for (int i = 0; i < 240 && !crew.PrescribedBurnWorkCell.HasValue; i++) TickOnce(config.TickInterval);
            check(crew.PrescribedBurnWorkCell.HasValue, "소각 작업 중");
            for (int i = 0; i < 20; i++) TickOnce(config.TickInterval);
            yield return new WaitForSecondsRealtime(.7f);
            yield return CaptureM3Frame("prescribed-burn-active", check);
            for (int i = 0; i < 400 && crew.HasPrescribedBurnPlan; i++) TickOnce(config.TickInterval);
            check(!crew.HasPrescribedBurnPlan && grid.PrescribedBurnCells.Any(), "소각 작업 완료");
            yield return CaptureM3Frame("prescribed-burn-complete", check);

            ClickHudBaseTile(0);
            check(session.TryStartTraining(unitManager.Trucks[0], out stationNotice), "기지 카드 훈련 시작");
            yield return CaptureM3Frame("training-active", check);
            CloseHudStation();

            foreach (var (kind, name) in new[]
            {
                (VillageFacilityKind.Sprinkler, "sprinkler"),
                (VillageFacilityKind.WaterTank, "water-tank"),
            })
            {
                Vector2Int site = cells.First(cell => session.VillageFacilityRefusal(kind, cell) == null);
                zoomVisibleCells = 14f;
                CenterCameraOn(site);
                gridRenderer.VillageFacilityPreview = new VillageFacility(kind, site);
                gridRenderer.VillageFacilityPreviewAllowed = true;
                ShowShellToast($"{GameSession.VillageFacilityName(kind)} 설치 · 왼쪽 클릭");
                yield return CaptureM3Frame($"{name}-preview", check);
                gridRenderer.VillageFacilityPreview = null;
                check(session.TryInstallVillageFacility(kind, site, out string result), $"{name} 설치");
                ShowShellToast(result);
                yield return CaptureM3Frame($"{name}-installed", check);
            }
        }
    }
}
