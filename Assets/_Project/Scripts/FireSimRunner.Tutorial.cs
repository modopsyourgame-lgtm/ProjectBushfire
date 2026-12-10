using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private enum TutorialStep { None, Map, FireLocation, Headquarters, Dispatch, Suppress, Firebreak, Extreme, Receipt }
        private enum SituationTip { Extreme, Winter, SpotFire, UnitLost, VillageFire, AircraftPurchase, CanAffordHelipad }

        private static readonly string[] TutorialText =
        {
            "",
            "휠로 확대·축소하고, 화면 가장자리에 마우스를 대면 지도가 움직여요.",
            "불이 났어요! 오른쪽 위 알림을 눌러 불 위치로 가 보세요.",
            "아래 '내 소방서'에서 본부를 누르면 대기 중인 소방차가 선택돼요.",
            "불 가장자리 근처 땅을 우클릭해 소방차를 보내세요.",
            "소방차는 도착하면 알아서 물을 뿌려요. 불꽃이 줄어드는 걸 지켜보세요.",
            "대원을 고르고 우클릭한 채 끌면 방화선을 그을 수 있어요. 불이 넘어오지 못하게 막아요.",
            "아주 센 불(가장 높이 치솟는 불)은 소방차로 끄기 어렵고 위험해요. 항공기로 물을 붓거나 방화선으로 막는 게 효과적이에요.",
            "불을 다 잡으면 오른쪽 위에 영수증이 떠요. 금액이 '계산 중'이면 잠시 뒤 확정돼요. 번 돈으로 위 '장비 상점'에서 장비를 사요.",
        };

        private static readonly string[] FirstFireChecklist =
        {
            "", "지도 살펴보기", "불 위치 확인", "본부에서 소방차 선택", "불 가장자리로 출동",
            "첫 진화 확인", "대원으로 방화선 긋기", "아주 센 불 대응", "정산과 장비 상점",
        };

        private static readonly string[] SituationTipText =
        {
            "이 불은 너무 세서 소방차로 끄기 어려워요. 항공기로 물을 붓거나 방화선으로 번지는 길을 막으세요.",
            "겨울엔 불이 나지 않아요. 소각·훈련·시설로 대비하고, 5 키로 빨리 넘길 수 있어요.",
            "불똥이 새 불을 냈어요. 바람이 향하는 쪽을 조심하세요.",
            "장비를 잃었어요. 위험하면 X로 긴급 이탈하세요.",
            "마을이 타고 있어요. 방화선을 긋거나 겨울에 스프링클러를 설치하세요.",
            "헬기는 헬기장, 비행기는 활주로가 필요해요. 상점 '기지' 탭에서 인수하세요.",
            "포인트가 모였어요. 상점 '기지' 탭에서 소방서를 인수해 출동 기지를 늘리세요.",
        };

        private TutorialStep tutorialStep;
        private bool tutorialFirstReceipt;
        private bool tutorialSuppressedCell;
        private bool TutorialSystemsEnabled => selfTestMode == null || selfTestMode is "m3-tutorial" or "m3-shots" or "winter-guide";
        private bool TutorialIgnitionAlert => tutorialStep == TutorialStep.FireLocation && mission.MissionIndex == 0;
        private bool GuidanceVisible => UsesFieldHud && !ShellBlocksGame &&
            (selfTestMode == "region-unlocks" || (TutorialSystemsEnabled && selfTestMode != "m3-shots"));
        private bool TutorialStepVisible => tutorialStep switch
        {
            TutorialStep.FireLocation => mission.Phase == MissionPhase.Active && mission.MissionIndex == 0,
            TutorialStep.Receipt => tutorialFirstReceipt,
            _ => true,
        };

        private void BeginTutorial()
        {
            tutorialFirstReceipt = false;
            tutorialSuppressedCell = false;
            tutorialStep = TutorialStep.None;
            winterTutorialStep = WinterTutorialStep.None;
            ClearGuidanceTarget();
            if (!TutorialSystemsEnabled || UserSettings.Current.tutorialFinished) return;
            SetTutorialStep(TutorialStep.Map);
        }

        private void RestoreTutorial()
        {
            var settings = UserSettings.Current;
            tutorialStep = TutorialStep.None;
            tutorialFirstReceipt = false;
            tutorialSuppressedCell = false;
            if (!TutorialSystemsEnabled || settings.tutorialFinished || settings.tutorialStep == 0 ||
                settings.tutorialSeed != IgnitionSeed || mission.Season.Year != 1) return;
            if (mission.MissionIndex == 0 && !InWinter)
            {
                // A Standby checkpoint is before ignition even if the previous session reached the fire.
                tutorialStep = (TutorialStep)Mathf.Min(settings.tutorialStep, (int)TutorialStep.FireLocation);
            }
            else if (mission.MissionIndex == 1 && settings.tutorialStep == (int)TutorialStep.Receipt)
            {
                tutorialStep = TutorialStep.Receipt;
                tutorialFirstReceipt = true;
            }
            if (tutorialStep != TutorialStep.None) GuideChanged();
        }

        private void SetTutorialStep(TutorialStep step)
        {
            tutorialStep = step;
            var settings = UserSettings.Current;
            settings.tutorialStep = (int)step;
            settings.tutorialSeed = IgnitionSeed;
            UserSettings.Save();
            if (step != TutorialStep.None) GuideChanged();
            else ClearGuidanceTarget();
        }

        private void FinishTutorial()
        {
            UserSettings.Current.tutorialFinished = true;
            SetTutorialStep(TutorialStep.None);
        }

        private void RestartTutorial()
        {
            UserSettings.Current.tutorialFinished = false;
            ResetWinterTutorial();
            if (InWinter)
            {
                SetTutorialStep(TutorialStep.None);
                BeginWinterTutorial();
            }
            else if (shellMode == ShellMode.Paused && mission.Season.Year == 1 && mission.MissionIndex == 0)
                BeginTutorial();
            else SetTutorialStep(TutorialStep.None);
        }

        private void SetSituationTipsDisabled(bool disabled)
        {
            UserSettings.Current.disableTips = disabled;
            UserSettings.Save();
        }

        private void AdvanceTutorial(TutorialStep expected)
        {
            if (tutorialStep == expected) SetTutorialStep(expected + 1);
        }

        private void ConfirmTutorialStep()
        {
            if (tutorialStep == TutorialStep.Receipt && tutorialFirstReceipt) FinishTutorial();
            else AdvanceTutorial(TutorialStep.Extreme);
        }

        private void ObserveTutorialCameraMovement()
        {
            if (tutorialStep == TutorialStep.Map)
                AdvanceTutorial(TutorialStep.Map);
        }

        private void ObserveTutorialFire()
        {
            if (!TutorialSystemsEnabled) return;
            if (tutorialStep != TutorialStep.None && mission.Phase == MissionPhase.Active && mission.MissionIndex != 0)
                SetTutorialStep(TutorialStep.None);
            if (tutorialStep != TutorialStep.None && mission.MissionIndex == 0 && grid.SuppressedCount > 0)
                tutorialSuppressedCell = true;
            if (tutorialSuppressedCell) AdvanceTutorial(TutorialStep.Suppress);

            if (UserSettings.Current.disableTips || UserSettings.Current.seenTipMask == 0x7f) return;
            if (grid.GradeCount(FireIntensityGrade.Extreme) > 0) PublishSituationTip(SituationTip.Extreme);
            if (grid.SpotFireCount > 0) PublishSituationTip(SituationTip.SpotFire);
            if (grid.AssetIgnitedByGround + grid.AssetIgnitedBySpotLineage + grid.AssetIgnitedBySpotLanding > 0)
                PublishSituationTip(SituationTip.VillageFire);
            if (!SituationTipSeen(SituationTip.UnitLost))
                foreach (var unit in unitManager.Units)
                    if (unit.Lost) { PublishSituationTip(SituationTip.UnitLost); break; }
            if (!SituationTipSeen(SituationTip.CanAffordHelipad))
            {
                ShopItem helipad = session.Catalog.Find(UpgradeKind.HelipadStation);
                if (helipad != null && profile.Points >= ShopCatalog.PriceAt(helipad, 0))
                    PublishSituationTip(SituationTip.CanAffordHelipad);
            }
        }

        private static bool SituationTipSeen(SituationTip tip) =>
            (UserSettings.Current.seenTipMask & (1 << (int)tip)) != 0;

        private void PublishSituationTip(SituationTip tip)
        {
            if (!TutorialSystemsEnabled || UserSettings.Current.disableTips || SituationTipSeen(tip)) return;
            UserSettings.Current.seenTipMask |= 1 << (int)tip;
            placementNotices.Add(new PlacementNotice
            {
                Text = SituationTipText[(int)tip],
                Station = -1,
                VisibleUntil = Time.realtimeSinceStartupAsDouble + ReceiptToastSeconds,
            });
            unreadNotices++;
            UserSettings.Save();
            GuideChanged();
        }

        private void DrawTutorialHighlight()
        {
            if (Event.current.type != EventType.Repaint || !GuidanceVisible || GuidanceLocksInput) return;
            if (winterTutorialStep == WinterTutorialStep.PlanBurn)
            {
                Rect panel = GuidancePanelRect();
                float right = openedStation >= 0 && !messageArchiveOpen ? HudStationRect.xMin : Screen.width;
                DrawFrame(Rect.MinMaxRect(panel.xMax + 4f, HudTopRect.yMax + 4f,
                    right - 4f, HudBottomRect.yMin - 4f), HudPlacedFrameColor, 2f);
                return;
            }
            switch (tutorialStep)
            {
                case TutorialStep.Map:
                    DrawFrame(new Rect(2f, HudTopHeight, Screen.width - 4f, HudBottomRect.yMin - HudTopHeight),
                        HudPlacedFrameColor, 2f);
                    break;
                case TutorialStep.Dispatch:
                case TutorialStep.Suppress:
                    HighlightTutorialFire();
                    break;
                case TutorialStep.Firebreak:
                    HudBarSections(out _, out _, out Rect tactics);
                    DrawFrame(tactics, HudPlacedFrameColor, 2f);
                    break;
                case TutorialStep.Receipt:
                    if (VisibleReceiptCount(Time.realtimeSinceStartupAsDouble) > 0)
                        DrawFrame(ReceiptToastRect(0), HudPlacedFrameColor, 3f);
                    DrawFrame(new Rect(Screen.width - 258f, 8f, 122f, 26f), HudPlacedFrameColor, 3f);
                    break;
            }
        }

        private void HighlightTutorialFire()
        {
            if (viewCamera == null || mission.MissionIndex != 0) return;
            Vector2Int cell = mission.IgnitionCell;
            if (tutorialStep == TutorialStep.Dispatch && grid.InBounds(cell.x + 1, cell.y)) cell.x++;
            float size = config.CellSizeMeters;
            float x = cell.x + .5f, z = cell.y + .5f;
            Vector3 world = gridRenderer.transform.TransformPoint(new Vector3(x * size,
                gridRenderer.SurfaceHeightAtGrid(x, z), z * size));
            Vector3 pixel = viewCamera.WorldToScreenPoint(world);
            if (pixel.z <= 0f || !viewCamera.pixelRect.Contains(pixel)) return;
            DrawFrame(new Rect(pixel.x - 19f, Screen.height - pixel.y - 19f, 38f, 38f), HudPlacedFrameColor, 3f);
        }
    }
}
