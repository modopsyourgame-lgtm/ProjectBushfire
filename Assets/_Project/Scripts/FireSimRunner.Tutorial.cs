using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>
        /// 첫 불 안내 8단계(도시 화재 1단계 · 2026-12-12 — 건물 화재로 다시 썼다. 동작 구조는 옛 안내 그대로: 단계 · 패널 · 강조 · 입력 잠금).
        /// 값은 <c>UserSettings.tutorialStep</c>에 정수로 저장한다 — 옛 단계(지도 · 본부 · 방화선 …)와 번호가 같아도 뜻이 다르다(가정 목록).
        /// </summary>
        private enum TutorialStep { None, FireLocation, SelectTruck, Dispatch, Intensity, Spread, Refill, Receipt, Wildfire }

        /// <summary>상황 팁. 저장은 비트 마스크라 끝에만 더한다.</summary>
        private enum SituationTip { Extreme, Winter, SpotFire, UnitLost, VillageFire, AircraftPurchase, CanAffordHelipad, BuildingFire }

        private static readonly string[] TutorialText =
        {
            "",
            "건물에 불이 났어요. 오른쪽 위 빨간 알림을 누르면 그곳으로 가요.",
            "아래 기지 탭에서 소방차를 고르세요.",
            "불난 건물을 우클릭하면 소방차가 가서 물을 뿌려요.",
            "건물 위 빨간 막대가 불 세기예요. 0이 되면 꺼져요.",
            "불을 오래 두면 옆 건물로 번지고, 다 타면 무너져요. 여러 대를 보내면 더 빨리 꺼요.",
            "물이 떨어지면 기지에서 채워요. 소화전(파란 점)을 누르고 초록 차를 누르면 호스로 이어져요.",
            "불을 다 끄면 초록 알림이 떠요. 눌러서 영수증을 열어 보세요.",
            "잘했어요. 헬기나 비행기를 사면 도시 밖 숲에서 산불도 나기 시작해요. 산불은 훨씬 어려워요.",
        };

        private static readonly string[] FirstFireChecklist =
        {
            "", "불 위치로 가기", "소방차 고르기", "불난 건물로 출동", "불 세기 보기",
            "번짐과 무너짐", "소화전에서 급수", "영수증 열기", "산불 예고",
        };

        private static readonly string[] SituationTipText =
        {
            "이 불은 너무 세서 소방차로 끄기 어려워요. 항공기로 물을 붓거나 방화선으로 번지는 길을 막으세요.",
            "겨울엔 불이 나지 않아요. 소각·훈련·시설로 대비하고, 5 키로 빨리 넘길 수 있어요.",
            "불똥이 새 불을 냈어요. 바람이 향하는 쪽을 조심하세요.",
            "장비를 잃었어요. 위험하면 X로 긴급 이탈하세요.",
            "마을이 타고 있어요. 방화선을 긋거나 겨울에 스프링클러를 설치하세요.",
            "헬기는 헬기장, 비행기는 활주로가 필요해요. 상점 '기지 인수' 탭에서 인수하세요.",
            "포인트가 모였어요. 상점 '기지 인수' 탭에서 소방서를 인수해 출동 기지를 늘리세요.",
            "불이 커지기 전에 끄세요. 세기가 높을수록 옆 건물로 잘 번져요.",
        };

        /// <summary>도시 화재 규칙의 겨울 팁 — 겨울에도 건물 불은 나고, 소각 · 시설은 산불이 열린 뒤의 이야기라 빼고 적는다.</summary>
        private const string CityWinterTipText = "겨울에도 건물 불은 나요. 불이 없을 때만 5 키로 16배속을 쓸 수 있어요.";

        /// <summary>건물 불 팁이 뜨는 세기 — 불이 커지기 시작했다(절반).</summary>
        private const float BuildingFireTipIntensity = 50f;

        private static int AllSituationTipsMask => (1 << System.Enum.GetValues(typeof(SituationTip)).Length) - 1;

        private TutorialStep tutorialStep;
        private bool tutorialFirstReceipt;
        /// <summary>안내가 가리키는 첫 건물 불의 칸(알림을 누를 때 · 첫 사건이 날 때 정한다). 없으면 -1.</summary>
        private Vector2Int tutorialFireCell = new(-1, -1);
        private bool TutorialSystemsEnabled => selfTestMode == null || selfTestMode is "city-tutorial" or "m3-shots" or "winter-guide";
        private bool TutorialIgnitionAlert => tutorialStep == TutorialStep.FireLocation && mission.MissionIndex == 0;
        private bool GuidanceVisible => UsesFieldHud && !ShellBlocksGame &&
            (selfTestMode is "ui-shots" or "ui-layout" || IsCitySelfTest || (TutorialSystemsEnabled && selfTestMode != "m3-shots"));

        /// <summary>건물 불이 지금 하나라도 탄다(도시 화재 규칙).</summary>
        private bool TutorialBuildingFireActive => session?.Buildings != null && session.Buildings.ActiveIncidentCount > 0;

        private bool TutorialStepVisible => tutorialStep switch
        {
            TutorialStep.FireLocation => session?.Buildings != null ? TutorialBuildingFireActive
                : mission.Phase == MissionPhase.Active && mission.MissionIndex == 0,
            TutorialStep.Receipt => tutorialFirstReceipt,
            _ => true,
        };

        private void BeginTutorial()
        {
            tutorialFirstReceipt = false;
            tutorialFireCell = new Vector2Int(-1, -1);
            tutorialStep = TutorialStep.None;
            winterTutorialStep = WinterTutorialStep.None;
            ClearGuidanceTarget();
            if (!TutorialSystemsEnabled || UserSettings.Current.tutorialFinished) return;
            SetTutorialStep(TutorialStep.FireLocation);
        }

        private void RestoreTutorial()
        {
            var settings = UserSettings.Current;
            tutorialStep = TutorialStep.None;
            tutorialFirstReceipt = false;
            tutorialFireCell = new Vector2Int(-1, -1);
            if (!TutorialSystemsEnabled || settings.tutorialFinished || settings.tutorialStep == 0 ||
                settings.tutorialSeed != IgnitionSeed || mission.Season.Year != 1 || InWinter) return;
            // 이어하기에서는 선택 · 출동이 풀리므로 첫 불 위치부터 다시 — 영수증을 본 뒤였으면 마지막 확인만 남긴다.
            tutorialStep = settings.tutorialStep >= (int)TutorialStep.Wildfire ? TutorialStep.Wildfire : TutorialStep.FireLocation;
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
            if (tutorialStep != expected || expected == TutorialStep.None) return;
            if (expected == TutorialStep.Wildfire) FinishTutorial();
            else SetTutorialStep(expected + 1);
        }

        /// <summary>패널의 「확인」 — 세기 · 번짐 · 급수(확인으로도 넘어감) · 영수증 · 마지막 산불 예고.</summary>
        private void ConfirmTutorialStep()
        {
            if (tutorialStep is TutorialStep.Intensity or TutorialStep.Spread or TutorialStep.Refill or TutorialStep.Wildfire)
                AdvanceTutorial(tutorialStep);
            else if (tutorialStep == TutorialStep.Receipt && tutorialFirstReceipt) AdvanceTutorial(TutorialStep.Receipt);
        }

        /// <summary>첫 불 알림을 눌렀다(산불 알림 · 건물 화재 알림 둘 다).</summary>
        private void ObserveTutorialFireAlert(Vector2Int cell)
        {
            if (tutorialStep != TutorialStep.FireLocation) return;
            tutorialFireCell = cell;
            AdvanceTutorial(TutorialStep.FireLocation);
        }

        /// <summary>첫 정산 영수증이 나왔다(건물 화재 · 산불 판 둘 다).</summary>
        private void ObserveTutorialReceipt()
        {
            if (tutorialStep != TutorialStep.None) tutorialFirstReceipt = true;
        }

        /// <summary>영수증을 열었다 — 영수증 단계면 마지막 단계로.</summary>
        private void ObserveTutorialReceiptOpened()
        {
            if (tutorialStep == TutorialStep.Receipt && tutorialFirstReceipt) AdvanceTutorial(TutorialStep.Receipt);
        }

        private void ObserveTutorialFire()
        {
            if (!TutorialSystemsEnabled) return;
            BuildingFires fires = session?.Buildings;
            if (tutorialStep != TutorialStep.None)
            {
                // 첫 건물 불 자리 — 알림을 누르기 전에도 강조할 수 있게 가장 먼저 난 사건으로 정해 둔다.
                if (tutorialFireCell.x < 0 && fires != null)
                    foreach (BuildingIncident incident in fires.ActiveIncidents) { tutorialFireCell = incident.OriginCell; break; }
                if (tutorialStep == TutorialStep.SelectTruck && unitManager.HasTruckSelected) AdvanceTutorial(TutorialStep.SelectTruck);
                if (tutorialStep == TutorialStep.Refill)
                    foreach (var truck in unitManager.Trucks)
                        if (truck.Activity == Bushfire.Units.TruckActivity.Refilling || truck.HydrantPoint != null) { AdvanceTutorial(TutorialStep.Refill); break; }
                // 숲 지도(옛 규칙)에서는 첫 판이 지나면 안내를 접는다 — 도시는 건물 불이 이어지므로 그대로 둔다.
                if (fires == null && mission.Phase == MissionPhase.Active && mission.MissionIndex != 0) SetTutorialStep(TutorialStep.None);
            }

            UserSettings settings = UserSettings.Current;
            if (settings.disableTips || settings.seenTipMask == AllSituationTipsMask) return;
            // 산불 전용 팁(극한 불 · 비화 · 마을)은 산불이 열린 뒤에만(도시 화재 규칙). 숲 지도는 늘 열려 있다.
            bool wildfire = session == null || session.WildfireAllowed;
            if (wildfire && grid.GradeCount(FireIntensityGrade.Extreme) > 0) PublishSituationTip(SituationTip.Extreme);
            if (wildfire && grid.SpotFireCount > 0) PublishSituationTip(SituationTip.SpotFire);
            if (wildfire && grid.AssetIgnitedByGround + grid.AssetIgnitedBySpotLineage + grid.AssetIgnitedBySpotLanding > 0)
                PublishSituationTip(SituationTip.VillageFire);
            if (fires != null && !SituationTipSeen(SituationTip.BuildingFire))
                foreach (Building b in fires.All)
                    if (b.IsBurning && b.Intensity >= BuildingFireTipIntensity) { PublishSituationTip(SituationTip.BuildingFire); break; }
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

        /// <summary>팁 글 — 도시 화재 규칙의 겨울 팁만 따로 적는다.</summary>
        private string SituationTipTextOf(SituationTip tip) =>
            tip == SituationTip.Winter && session?.Buildings != null ? CityWinterTipText : SituationTipText[(int)tip];

        private void PublishSituationTip(SituationTip tip)
        {
            if (!TutorialSystemsEnabled || UserSettings.Current.disableTips || SituationTipSeen(tip)) return;
            UserSettings.Current.seenTipMask |= 1 << (int)tip;
            placementNotices.Add(new PlacementNotice
            {
                Text = SituationTipTextOf(tip),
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
                float right = UiW;
                DrawFrame(Rect.MinMaxRect(panel.xMax + 4f, HudTopRect.yMax + 4f,
                    right - 4f, HudBottomRect.yMin - 4f), HudPlacedFrameColor, 2f);
                return;
            }
            switch (tutorialStep)
            {
                case TutorialStep.SelectTruck:
                    DrawFrame(UiCardZoneRect(), HudPlacedFrameColor, 2f);
                    break;
                case TutorialStep.Dispatch:
                case TutorialStep.Intensity:
                    HighlightTutorialFire();
                    break;
                case TutorialStep.Refill:
                    DrawFrame(UiCommandPanelRect(), HudPlacedFrameColor, 2f);
                    break;
                case TutorialStep.Receipt:
                    Rect receiptCard = UiAlertRectOf(UiAlertKind.Receipt);
                    if (receiptCard.width > 0f) DrawFrame(receiptCard, HudPlacedFrameColor, 3f);
                    DrawFrame(MessageButtonRect(), HudPlacedFrameColor, 3f);
                    break;
            }
        }

        /// <summary>첫 불 자리에 노란 테두리 — 도시는 첫 건물 불, 숲 지도는 첫 발화 칸.</summary>
        private void HighlightTutorialFire()
        {
            if (viewCamera == null) return;
            Vector2Int cell = tutorialFireCell;
            if (cell.x < 0)
            {
                if (session?.Buildings != null || mission.MissionIndex != 0) return;
                cell = mission.IgnitionCell;
            }
            float size = config.CellSizeMeters;
            float x = cell.x + .5f, z = cell.y + .5f;
            Vector3 world = gridRenderer.transform.TransformPoint(new Vector3(x * size,
                gridRenderer.SurfaceHeightAtGrid(x, z), z * size));
            Vector3 pixel = viewCamera.WorldToScreenPoint(world);
            if (pixel.z <= 0f || !viewCamera.pixelRect.Contains(pixel)) return;
            Vector2 spot = UiFromScreen(new Vector2(pixel.x, Screen.height - pixel.y));   // 화면 픽셀 → HUD 가상 좌표
            DrawFrame(new Rect(spot.x - 19f, spot.y - 19f, 38f, 38f), HudPlacedFrameColor, 3f);
        }
    }
}
