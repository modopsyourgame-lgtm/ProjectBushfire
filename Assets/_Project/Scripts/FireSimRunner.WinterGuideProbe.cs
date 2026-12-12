using System;
using System.Collections;
using System.Linq;
using Bushfire.Game;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyWinterGuide(Action<bool, string> check)
        {
            UserSettings.Current.tutorialFinished = true;
            UserSettings.Current.seenTipMask = 0;
            SetSituationTipsDisabled(false);
            ResetWinterTutorial();
            StartNewGame();
            paused = true;
            profile.Earn(40000f - profile.Points);
            mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            bool enteredWinter = TickOnce(config.TickInterval) == CalendarStep.EnterOffSeason &&
                InWinter && mission.Season.Year == 1 && winterTutorialStep == WinterTutorialStep.Welcome &&
                profile.Points == 40000f;
            check(enteredWinter, "첫 겨울 달력 전환에서 40,000점 안내가 시작된다");
            if (!enteredWinter) yield break;

            var cells = from y in Enumerable.Range(0, grid.Height)
                        from x in Enumerable.Range(0, grid.Width)
                        select new Vector2Int(x, y);
            Vector2Int headquarters = unitManager.Station.Cell;
            Vector2Int crewCell = cells.Where(cell => grid.CanPrescribedBurn(cell) &&
                    (cell - headquarters).sqrMagnitude >= 144 && cell.x > 8 && cell.y > 8 &&
                    cell.x < grid.Width - 8 && cell.y < grid.Height - 8)
                .OrderBy(cell => (cell - headquarters).sqrMagnitude).First();
            CrewSquad crew = unitManager.Crews[0];
            crew.Position = (Vector2)crewCell + Vector2.one * .5f;
            zoomVisibleCells = 16f;
            CenterCameraOn(crewCell);
            yield return new WaitForEndOfFrame();

            Rect opened = GuidancePanelRect();
            check(GuidanceLocksInput && GuidanceCanConfirm && !guidanceCollapsed &&
                opened.yMin >= HudScoreRect.yMax && opened.yMax <= HudBottomRect.yMin &&
                hudWrappedLabel != null && hudWrappedLabel.wordWrap && hudWrappedLabel.fontSize >= 14 &&
                WinterTutorialText.Skip(1).All(row =>
                    hudWrappedLabel.CalcHeight(new GUIContent(row), GuidanceTextWidth) < opened.height - 2f * GuidanceHeaderHeight),
                $"안내가 성과 상자 아래에 펼쳐지고 14px 이상으로 줄바꿈한다 · {Screen.width}×{Screen.height}");
            check((GuidanceTipMask & (1 << (int)SituationTip.Winter)) != 0, "첫 겨울 상황 팁도 안내에 남는다");
            yield return CaptureM3Frame("guide-winter-expanded", check);

            ToggleGuidancePanel();
            check(guidanceCollapsed && GuidancePanelRect().height < opened.height &&
                GuidancePanelRect().height >= GuidanceHeaderHeight, "접으면 입력 가능한 안내 머리글만 남는다");
            yield return CaptureM3Frame("guide-collapsed", check);
            ToggleGuidancePanel();
            check(!guidanceCollapsed && GuidancePanelRect().height == opened.height, "안내를 다시 펼친다");
            ConfirmActiveGuidance();
            check(winterTutorialStep == WinterTutorialStep.SelectCrew && !GuidanceLocksInput,
                "첫 확인 뒤 지도에서 대원을 고를 수 있다");

            var mouse = InputSystem.AddDevice<Mouse>();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            var previousBackground = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            try
            {
                ToggleGuidancePanel();
                bool crewVisible = TryUnitScreenPoint(crew, out Vector2 crewPoint);
                check(crewVisible, "지도에서 대원의 클릭 위치를 읽을 수 있다");
                if (!crewVisible) yield break;
                yield return GarageClick(mouse, crewPoint);
                ObserveWinterTutorial();
                bool selectedCrew = unitManager.IsSelected(crew) && winterTutorialStep == WinterTutorialStep.BurnTool;
                check(selectedCrew && !guidanceCollapsed, "대원 지도 클릭으로 다음 안내가 자동 펼쳐진다");
                if (!selectedCrew) yield break;
                yield return new WaitForEndOfFrame();

                bool Registered(GuidanceTarget target) => GuidanceLocksInput &&
                    registeredGuidanceTarget == target && guidanceTargetRect.width > 0f && guidanceTargetRect.height > 0f;
                bool Allowed(EventType type, Vector2 position, int button = 0)
                {
                    var input = new Event { type = type, mousePosition = position, button = button, keyCode = KeyCode.Space };
                    FilterGuidanceInput(input);
                    return input.type == type;
                }
                Vector2 ScreenAt(Vector2Int cell) =>
                    viewCamera.WorldToScreenPoint(CameraProbeGround((Vector2)cell + Vector2.one * .5f));
                void PressKey(Key key)
                {
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState(key));
                    InputSystem.Update();
                    keyboard.MakeCurrent();
                    HandleKeys();
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                    InputSystem.Update();
                }

                bool burnTarget = Registered(GuidanceTarget.BurnTool);
                check(burnTarget, "실제 그려진 계획 소각 버튼을 강조 대상으로 등록한다");
                if (!burnTarget) yield break;
                Rect guideBody = HudInset(GuidancePanelRect(), GuidancePanelPadding);
                Vector2 skip = new(guideBody.xMax - 115f, guideBody.y + HudLine * .5f);
                Vector2 other = new(Screen.width * .62f, Screen.height * .44f);
                check(Allowed(EventType.MouseDown, guidanceTargetRect.center) &&
                    Allowed(EventType.MouseUp, guidanceTargetRect.center) &&
                    Allowed(EventType.MouseDown, skip) && Allowed(EventType.MouseUp, skip) &&
                    !Allowed(EventType.MouseDown, other) && !Allowed(EventType.MouseUp, other) &&
                    !Allowed(EventType.MouseDrag, other) && !Allowed(EventType.MouseDown, guidanceTargetRect.center, 1) &&
                    !Allowed(EventType.KeyDown, other),
                    "강조 버튼과 안내 건너뛰기만 클릭을 받고 다른 버튼·드래그·키는 차단한다");
                yield return CaptureM3Frame("guide-button-spotlight", check);

                PressKey(Key.Escape);
                PressKey(Key.Digit5);
                check(paused && shellMode == ShellMode.Playing, "강조 단계에서 Esc와 16배속 입력이 무시된다");
                yield return GarageClick(mouse, ScreenAt(crewCell + Vector2Int.right * 4));
                check(unitManager.IsSelected(crew) && winterTutorialStep == WinterTutorialStep.BurnTool,
                    "강조 단계에서 지도 클릭이 기존 선택을 바꾸지 않는다");
                float previousZoom = zoomVisibleCells;
                yield return GarageMouseFrame(mouse, crewPoint, scroll: 120f);
                check(!Mathf.Approximately(previousZoom, zoomVisibleCells), "강조 중에도 실제 카메라 휠은 허용된다");
                yield return GarageMouseFrame(mouse, crewPoint);

                BeginPrescribedBurnOrder();
                check(winterTutorialStep == WinterTutorialStep.PlanBurn && !GuidanceLocksInput,
                    "계획 소각 버튼을 누르면 지도에서 칠할 수 있다");
                Vector2Int burnCell = cells.Where(grid.CanPrescribedBurn)
                    .OrderBy(cell => (cell - crewCell - Vector2Int.right * 2).sqrMagnitude).First();
                CenterCameraOn(burnCell);
                Vector2 start = ScreenAt(burnCell);
                yield return GarageMouseFrame(mouse, start, MouseButton.Left);
                yield return GarageMouseFrame(mouse, start + Vector2.right * 6f, MouseButton.Left);
                yield return GarageMouseFrame(mouse, start + Vector2.right * 6f);
                bool madePlan = winterTutorialStep == WinterTutorialStep.BurnResult && crew.HasPrescribedBurnPlan;
                check(madePlan, "실제 지도 브러시 입력으로 계획 칸을 만들면 소각 진행 안내로 간다");
                if (!madePlan) yield break;

                ConfirmActiveGuidance();
                yield return new WaitForEndOfFrame();
                check(winterTutorialStep == WinterTutorialStep.Headquarters && Registered(GuidanceTarget.Upgrade),
                    "소각 확인 뒤 위쪽 「업그레이드」 버튼을 강조한다");
                OpenUpgradeWindow(0);   // 강조된 버튼을 누른 것과 같은 동작(위쪽 바 버튼이 부르는 함수)
                yield return new WaitForEndOfFrame();
                yield return new WaitForEndOfFrame();
                check(winterTutorialStep == WinterTutorialStep.Train && shopOpen && upgradeWindow &&
                    Registered(GuidanceTarget.Training) && GuidanceCanSkipStep, "업그레이드 창을 열면 실제 「훈련」 버튼과 이 단계 건너뛰기가 표시된다");
                FireTruck truck = unitManager.Trucks[0];
                float beforeTraining = profile.Points;
                bool trained = TryTrainFromStation(truck);
                check(trained && truck.IsTraining && winterTutorialStep == WinterTutorialStep.Shop &&
                    profile.Points == beforeTraining - config.WinterTrainingCost(0),
                    "실제 훈련 동작으로 비용을 지불하면 상점 안내로 간다");
                if (!trained) yield break;

                yield return new WaitForEndOfFrame();
                check(Registered(GuidanceTarget.Shop), "위쪽 「상점」 버튼이 강조된다");
                OpenShop();
                paused = true;
                yield return new WaitForEndOfFrame();
                check(winterTutorialStep == WinterTutorialStep.FacilitiesTab && Registered(GuidanceTarget.Facilities),
                    "상점을 열면 실제 시설 탭을 강조한다");
                ClickEquipmentTab(EquipmentTab.Facilities);
                check(equipmentTab == EquipmentTab.Facilities && winterTutorialStep == WinterTutorialStep.PlaceFacility &&
                    !GuidanceLocksInput && GuidanceCanSkipStep &&
                    UserSettings.Load().winterTutorialStep == (int)WinterTutorialStep.PlaceFacility,
                    "시설 탭을 열면 설치와 건너뛰기가 가능하고 진행이 저장된다");

                const VillageFacilityKind sprinkler = VillageFacilityKind.Sprinkler;
                Vector2Int site = cells.OrderBy(cell => (cell - unitManager.Station.Cell).sqrMagnitude)
                    .First(cell => session.VillageFacilityRefusal(sprinkler, cell) == null);
                int installedBefore = session.VillageFacilityCount(sprinkler);
                float beforeInstallation = profile.Points;
                int cost = session.VillageFacilityCost(sprinkler);
                BeginVillageFacilityPlacement(sprinkler);
                CenterCameraOn(site);
                yield return GarageClick(mouse, ScreenAt(site));
                check(session.VillageFacilityCount(sprinkler) == installedBefore + 1 &&
                    profile.Points == beforeInstallation - cost && !villageFacilityPlacement.HasValue &&
                    winterTutorialStep == WinterTutorialStep.None && UserSettings.Load().winterTutorialFinished,
                    "지도에서 시설을 설치하면 한 번만 결제되고 첫 겨울 안내 완료가 저장된다");

                ResetWinterTutorial();
                BeginWinterTutorial();
                SetWinterTutorialStep(WinterTutorialStep.Train);
                float beforeSkipping = profile.Points;
                SkipActiveGuidanceStep();
                check(winterTutorialStep == WinterTutorialStep.Shop && profile.Points == beforeSkipping,
                    "훈련 이 단계 건너뛰기는 장비를 결제하지 않는다");
                SetWinterTutorialStep(WinterTutorialStep.PlaceFacility);
                SkipActiveGuidanceStep();
                check(winterTutorialStep == WinterTutorialStep.None && profile.Points == beforeSkipping &&
                    UserSettings.Load().winterTutorialFinished, "시설 이 단계 건너뛰기로도 안내를 마칠 수 있다");

                ResetWinterTutorial();
                BeginWinterTutorial();
                check(winterTutorialStep == WinterTutorialStep.Welcome, "다시 보기로 첫 겨울 안내를 재시작한다");
                SkipActiveGuidance();
                BeginWinterTutorial();
                check(winterTutorialStep == WinterTutorialStep.None && UserSettings.Load().winterTutorialFinished,
                    "전체 건너뛰기 완료가 재시작 뒤에도 유지된다");
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.RemoveDevice(keyboard);
                InputSystem.settings.backgroundBehavior = previousBackground;
            }
        }
    }
}
