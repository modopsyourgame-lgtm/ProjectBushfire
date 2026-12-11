using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyTutorial(Action<bool, string> check)
        {
            UserSettings.Current.tutorialFinished = false;
            StartNewGame();
            paused = true;
            yield return new WaitForEndOfFrame();
            check(tutorialStep == TutorialStep.Map, "① 새 게임 첫 불 안내 시작");
            yield return CaptureM3Frame("tutorial-1", check);

            var input = InputSystem.AddDevice<Mouse>();
            try
            {
                InputSystem.QueueStateEvent(input, new MouseState
                {
                    position = new Vector2(Screen.width * .5f, Screen.height * .5f),
                    scroll = new Vector2(0f, 120f),
                });
                InputSystem.Update();
                HandleZoom(input);
            }
            finally { InputSystem.RemoveDevice(input); }

            check(tutorialStep == TutorialStep.FireLocation && !TutorialStepVisible, "② 휠을 움직이면 첫 발화 대기");
            for (int i = 0; i < 500 && mission.Phase != MissionPhase.Active; i++) TickOnce(config.TickInterval);
            if (mission.Phase != MissionPhase.Active) { check(false, "첫 발화"); yield break; }
            yield return null;   // 알림 목록은 프레임마다 한 번 만든다 — 발화 뒤 새 프레임에서 그려져야 카드 자리가 정해진다
            yield return new WaitForEndOfFrame();
            check(TutorialStepVisible && ignitionNoticeRect.xMin > Screen.width * .5f, $"첫 발화 알림 오른쪽 위 (카드 {RefreshUiAlerts().Count}장 · 칸 {ignitionNoticeRect} · 단계 {tutorialStep} · 보임 {TutorialStepVisible})");
            Rect shopButton = UiTopLayout().Shop;
            var forbidden = new Event { type = EventType.MouseDown, button = 0, mousePosition = shopButton.center };
            var allowed = new Event { type = EventType.MouseDown, button = 0, mousePosition = guidanceTargetRect.center };
            FilterGuidanceInput(forbidden);
            FilterGuidanceInput(allowed);
            check(GuidanceLocksInput && registeredGuidanceTarget == GuidanceTarget.Ignition &&
                forbidden.type == EventType.Used && allowed.type == EventType.MouseDown,
                "첫 불 강조 단계가 상점 클릭을 막고 발화 버튼은 허용");
            ClickIgnitionAlert();
            check(tutorialStep == TutorialStep.Headquarters, "③ 발화 알림을 누르면 본부 안내");
            ClickHudBaseTile(0);
            check(tutorialStep == TutorialStep.Dispatch && unitManager.HasTruckSelected, "④ 본부를 누르면 대기 소방차 선택");
            zoomVisibleCells = 34f;
            CenterCameraOn(mission.IgnitionCell);
            yield return new WaitForEndOfFrame();
            yield return CaptureM3Frame("tutorial-4", check);

            Vector2Int fire = mission.IgnitionCell;
            Vector2Int approach = new(Mathf.Clamp(fire.x + 1, 0, grid.Width - 1), fire.y);
            OrderGroundPoint(approach, useRoads: true);
            check(tutorialStep == TutorialStep.Suppress, "⑤ 소방차 출동 명령을 내리면 진화 안내");
            for (int i = 0; i < 200 && tutorialStep == TutorialStep.Suppress; i++)
            {
                grid.ApplySuppressionWater(fire.x, fire.y, 1_000_000f);
                TickOnce(config.TickInterval);
                ObserveTutorialFire();
            }
            check(tutorialStep == TutorialStep.Firebreak, "⑥ 첫 진화 셀 뒤 방화선 안내");
            unitManager.SelectOnly(unitManager.Crews[0]);
            OrderFieldLine(HudOrder.Firebreak, approach, approach + Vector2.right);
            check(tutorialStep == TutorialStep.Extreme, "⑦ 방화선 명령으로 극한 불 안내");
            yield return new WaitForEndOfFrame();
            yield return CaptureM3Frame("tutorial-7", check);
            ConfirmTutorialStep();
            for (int i = 0; i < 500 && !tutorialFirstReceipt; i++) TickOnce(config.TickInterval);
            check(tutorialStep == TutorialStep.Receipt && TutorialStepVisible && incidentReceipts.Count > 0, "⑧ 첫 정산 영수증 안내");
            ConfirmTutorialStep();
            check(tutorialStep == TutorialStep.None && UserSettings.Load().tutorialFinished, "완료 후 UserSettings에 기록");
            StartNewGame();
            check(tutorialStep == TutorialStep.None, "완료한 튜토리얼 재노출 없음");
            RestartTutorial();
            StartNewGame();
            check(tutorialStep == TutorialStep.Map, "다시 보기 후 새 게임에서 시작");
            FinishTutorial();
            check(tutorialStep == TutorialStep.None && UserSettings.Load().tutorialFinished, "건너뛰기 유지");
            paused = true;

            ClearIncidentMessages();
            UserSettings.Current.seenTipMask = 0;
            void ObserveSevenTips()
            {
                int[] grades = (int[])typeof(FireGrid).GetField("gradeCounts", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(grid);
                grades[(int)FireIntensityGrade.Extreme] = 1;
                typeof(FireGrid).GetProperty(nameof(FireGrid.AssetIgnitedByGround)).SetValue(grid, 1);
                typeof(FireGrid).GetProperty(nameof(FireGrid.SpotFireCount)).SetValue(grid, 1);
                typeof(Unit).GetProperty(nameof(Unit.Lost)).SetValue(unitManager.Trucks[0], true);
                profile.Earn(ShopCatalog.PriceAt(session.Catalog.Find(UpgradeKind.HelipadStation), 0));
                ObserveTutorialFire();
                OnCalendarStep(CalendarStep.EnterOffSeason);
                BuyItem(session.Catalog.Find(UpgradeKind.LightHeli));
            }

            SetSituationTipsDisabled(true);
            ObserveSevenTips();
            check(placementNotices.Count == 0 && UserSettings.Load().disableTips, "팁 끄기 및 설정 저장");
            SetSituationTipsDisabled(false);
            ObserveSevenTips();
            ObserveSevenTips();
            check(placementNotices.Count == 7 && placementNotices.All(notice => notice.IsTip) &&
                SituationTipText.All(text => placementNotices.Count(notice => notice.Text == text) == 1) &&
                UserSettings.Load().seenTipMask == 0x7f, "상황 팁 7개가 각각 한 번 표시되고 UserSettings에 기록");
            yield return new WaitForEndOfFrame();
            yield return CaptureM3Frame("situation-tip", check);
            foreach (PlacementNotice notice in placementNotices) notice.VisibleUntil = 0d;
            OpenPlacementNotice(placementNotices[0]);
            check(messageArchiveOpen && placementNotices.Count == 7 && unreadNotices == 6, "알림 만료 뒤 메시지 보관함에 유지");
            yield return new WaitForEndOfFrame();
            if (hudWrappedLabel == null) { check(false, "화면 글자 스타일 생성"); yield break; }
            float lessonTextHeight = TutorialText.Max(text => hudWrappedLabel.CalcHeight(new GUIContent(text), GuidanceTextWidth));
            float tipTextHeight = SituationTipText.Max(text => hudWrappedLabel.CalcHeight(new GUIContent(text), 288f));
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
