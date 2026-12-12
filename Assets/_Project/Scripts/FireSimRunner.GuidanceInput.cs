using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private enum GuidanceTarget { None, PanelConfirm, Ignition, Headquarters, BurnTool, Training, Shop, Facilities, Upgrade }
        private GuidanceTarget registeredGuidanceTarget;
        private Rect guidanceTargetRect;

        private bool WinterGuidanceActive => winterTutorialStep != WinterTutorialStep.None;
        private int GuidanceCurrentStep => WinterGuidanceActive ? (int)winterTutorialStep : (int)tutorialStep;
        private string[] GuidanceChecklist => WinterGuidanceActive ? WinterGuideChecklist :
            tutorialStep != TutorialStep.None ? FirstFireChecklist : null;

        private string GuidanceInstruction
        {
            get
            {
                if (WinterGuidanceActive) return WinterTutorialTextOf(winterTutorialStep);
                if (tutorialStep == TutorialStep.None) return null;
                if (TutorialStepVisible) return TutorialText[(int)tutorialStep];
                return tutorialStep == TutorialStep.FireLocation ? "첫 불을 기다리고 있어요." : "불을 다 끌 때까지 기다리고 있어요.";
            }
        }

        private bool GuidanceCanConfirm => WinterGuidanceActive
            ? (winterTutorialStep is WinterTutorialStep.Welcome or WinterTutorialStep.BurnResult)
            : TutorialStepVisible && (tutorialStep is TutorialStep.Intensity or TutorialStep.Spread or TutorialStep.Refill or
                TutorialStep.Receipt or TutorialStep.Wildfire);

        /// <summary>「확인」이 입력을 잠그나 — 급수 단계는 「확인」 단추를 보이되 명령 칸의 「급수」도 누를 수 있게 잠그지 않는다.</summary>
        private bool GuidanceConfirmLocks => GuidanceCanConfirm && (WinterGuidanceActive || tutorialStep != TutorialStep.Refill);

        private bool GuidanceCanSkipStep => WinterGuidanceActive
            && (winterTutorialStep is WinterTutorialStep.Train or WinterTutorialStep.PlaceFacility);

        private void ConfirmActiveGuidance()
        {
            if (WinterGuidanceActive) AdvanceWinterTutorial(winterTutorialStep);
            else ConfirmTutorialStep();
        }

        private void SkipActiveGuidance()
        {
            if (WinterGuidanceActive) FinishWinterTutorial();
            else FinishTutorial();
        }

        private void SkipActiveGuidanceStep()
        {
            if (WinterGuidanceActive) AdvanceWinterTutorial(winterTutorialStep);
            else AdvanceTutorial(tutorialStep);
        }

        private GuidanceTarget ActiveGuidanceTarget => GuidanceConfirmLocks ? GuidanceTarget.PanelConfirm : WinterGuidanceActive
            ? winterTutorialStep switch
            {
                WinterTutorialStep.BurnTool => GuidanceTarget.BurnTool,
                WinterTutorialStep.Headquarters => GuidanceTarget.Upgrade,   // 2026-12-12: 첫 겨울 훈련 안내는 위쪽 「업그레이드」 버튼부터
                WinterTutorialStep.Train => GuidanceTarget.Training,
                WinterTutorialStep.Shop => GuidanceTarget.Shop,
                WinterTutorialStep.FacilitiesTab => GuidanceTarget.Facilities,
                _ => GuidanceTarget.None,
            }
            : tutorialStep switch
            {
                TutorialStep.FireLocation when TutorialStepVisible => GuidanceTarget.Ignition,
                TutorialStep.SelectTruck => GuidanceTarget.Headquarters,
                _ => GuidanceTarget.None,
            };

        private bool GuidanceLocksInput => GuidanceVisible && ActiveGuidanceTarget != GuidanceTarget.None;

        private void ClearGuidanceTarget()
        {
            registeredGuidanceTarget = GuidanceTarget.None;
            guidanceTargetRect = default;
        }

        private void RegisterGuidanceTarget(GuidanceTarget target, Rect button)
        {
            if (Event.current.type != EventType.Repaint || ActiveGuidanceTarget != target ||
                registeredGuidanceTarget != GuidanceTarget.None || button.width <= 0f || button.height <= 0f) return;
            registeredGuidanceTarget = target;
            guidanceTargetRect = button;
        }

        private void FilterGuidanceInput(Event input)
        {
            if (!GuidanceLocksInput) return;
            if (input.type is EventType.KeyDown or EventType.KeyUp or EventType.ScrollWheel)
            {
                input.Use();
                return;
            }

            if (input.type is not (EventType.MouseDown or EventType.MouseUp or EventType.MouseDrag)) return;
            Vector2 virtualMouse = UiFromScreen(input.mousePosition);   // 이 시점 이벤트 좌표는 화면 픽셀 — HUD 사각형은 가상 좌표
            bool onGuide = GuidancePanelRect().Contains(virtualMouse);
            bool onTarget = registeredGuidanceTarget == ActiveGuidanceTarget && guidanceTargetRect.Contains(virtualMouse);
            if (input.button == 0 && (onGuide || onTarget)) return;
            if (input.type == EventType.MouseUp) GUIUtility.hotControl = 0;
            input.Use();
        }

        private void DrawGuidanceSpotlight()
        {
            if (!GuidanceLocksInput || Event.current.type != EventType.Repaint) return;
            Rect target = guidanceTargetRect;
            if (registeredGuidanceTarget != ActiveGuidanceTarget)
            {
                HudBackground(new Rect(0f, 0f, UiW, UiH), .76f);
                return;
            }

            HudBackground(Rect.MinMaxRect(0f, 0f, UiW, target.yMin), .76f);
            HudBackground(Rect.MinMaxRect(0f, target.yMax, UiW, UiH), .76f);
            HudBackground(Rect.MinMaxRect(0f, target.yMin, target.xMin, target.yMax), .76f);
            HudBackground(Rect.MinMaxRect(target.xMax, target.yMin, UiW, target.yMax), .76f);
            DrawFrame(target, HudPlacedFrameColor, 3f);
        }
    }
}
