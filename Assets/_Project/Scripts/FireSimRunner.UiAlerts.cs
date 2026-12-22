using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Units;

namespace Bushfire
{
    /// <summary>
    /// 3단계 오른쪽 위 「방금 일어난 일」 — 알림 카드 최대 3장. 왼쪽 색 띠(빨강 새 불 · 위험, 초록 영수증, 노랑 경고, 회색 안내), 제목 한 줄, 설명 한 줄.
    /// 누르면: 새 불 → 그 위치로 카메라, 영수증 → 영수증 창, 경고 → 그 장비 선택(카메라도 따라감), 안내 → 그 기지. 누른 알림은 사라진다.
    /// 영수증 · 배치 알림은 일정 시간(<see cref="ReceiptToastSeconds"/> = 8초) 뒤 저절로 사라지고 메시지 보관함에 남는다.
    /// 새 불 알림은 옛 발화 알림 창(<c>ignitionAlertGameMinutes</c> 10게임분) 동안, 위험 · 물 부족 경고는 그 상태가 이어지는 동안 보인다.
    /// 옛 오른쪽 위 흰 영수증 알림 · 상단 중앙 위험 상자 · 발화 알림 상자를 이것 하나로 합쳤다.
    /// </summary>
    public partial class FireSimRunner
    {
        private const int UiAlertMax = 3;
        private const float UiAlertWidth = 330f, UiAlertHeight = 60f, UiAlertGap = 6f;
        /// <summary>물 부족 경고가 뜨는 물 비율(탱크 대비). 소방차가 기지 밖에 있고 급수 중이 아닐 때만.</summary>
        private const float UiLowWaterFraction = .2f;

        private enum UiAlertKind { Fire, Danger, Warning, Receipt, Notice, BuildingFire }

        private sealed class UiAlert
        {
            public UiAlertKind Kind;
            public string Title, Description;
            public Color Strip;
            public Unit Unit;
            public Vector2Int Cell;
            public IncidentReceipt Receipt;
            public PlacementNotice Notice;
            public int BuildingIncident = -1;
        }

        private readonly List<UiAlert> uiAlerts = new();
        private int uiAlertsFrame = -1;
        private readonly HashSet<Unit> uiDismissedUnits = new();
        private (int mission, Vector2Int cell) uiFireDismissed = (-1, default);
        private bool uiSpotDismissed;
        private Vector2Int lastSpotFireCell;
        private Rect uiFireAlertRect;

        private static Rect UiAlertRect(int slot) => new(UiW - UiAlertWidth - 12f, HudTopHeight + 10f +
            slot * (UiAlertHeight + UiAlertGap), UiAlertWidth, UiAlertHeight);

        /// <summary>알림 카드가 있을 수 있는 칸 전체 — 이름표 배치가 피하는 자리.</summary>
        private static Rect UiAlertColumn() => new(UiW - UiAlertWidth - 12f, HudTopHeight + 10f, UiAlertWidth,
            UiAlertMax * UiAlertHeight + (UiAlertMax - 1) * UiAlertGap);

        /// <summary>그 종류의 첫 알림 카드 자리(없으면 빈 사각형) — 안내 강조 · 검사가 쓴다.</summary>
        private Rect UiAlertRectOf(UiAlertKind kind)
        {
            IReadOnlyList<UiAlert> alerts = RefreshUiAlerts();
            for (int slot = 0; slot < alerts.Count; slot++)
                if (alerts[slot].Kind == kind) return UiAlertRect(slot);
            return default;
        }

        private static string UiDangerAction(DangerLevel level) => level switch
        {
            DangerLevel.Emergency => "즉시 대피",
            DangerLevel.Warning => "후퇴할 것",
            _ => "위험 구역 진입",
        };

        /// <summary>프레임마다 한 번 알림 목록을 만든다(그리기 · 클릭 막기 · 검사가 같은 목록을 본다). 우선순위: 새 불 → 위험 · 경고 → 영수증 → 안내.</summary>
        private IReadOnlyList<UiAlert> RefreshUiAlerts()
        {
            if (uiAlertsFrame == Time.frameCount) return uiAlerts;
            uiAlertsFrame = Time.frameCount;
            uiAlerts.Clear();
            if (!UsesFieldHud || mission == null) return uiAlerts;

            if (mission.Phase == MissionPhase.Active &&
                (mission.ElapsedGameMinutes <= ignitionAlertGameMinutes || TutorialIgnitionAlert) &&
                uiFireDismissed != (mission.MissionIndex, mission.IgnitionCell))
            {
                uiAlerts.Add(new UiAlert
                {
                    Kind = UiAlertKind.Fire, Strip = UiRed, Cell = mission.IgnitionCell,
                    Title = $"새 불이 났어요 ({mission.IgnitionCell.x},{mission.IgnitionCell.y})",
                    Description = $"경과 {mission.ElapsedGameMinutes:F0}분 · 누르면 그 자리로 이동",
                });
            }

            AddBuildingFireAlerts(uiAlerts);

            List<Unit> endangered = unitManager.EndangeredUnits();
            uiDismissedUnits.RemoveWhere(unit => !endangered.Contains(unit) && !LowWater(unit) && unit is not FireTruck { WaterOutOfReachFromRoad: true });
            foreach (Unit unit in endangered)
            {
                if (uiDismissedUnits.Contains(unit)) continue;
                DangerLevel level = unit.LevelOf(config);
                string margin = float.IsInfinity(unit.SecondsToCasualty) ? "안전해지는 중" : $"탈출 여유 {unit.SecondsToCasualty:F0}초";
                uiAlerts.Add(new UiAlert
                {
                    Kind = UiAlertKind.Danger, Unit = unit, Strip = level >= DangerLevel.Warning ? UiRed : UiYellow,
                    Title = $"{unit.Name} {UiDangerAction(level)}", Description = $"{margin} · 누르면 선택하고 이동",
                });
            }
            bool hasSpot = Time.unscaledTime - lastSpotFireTime < spotFireAlertSeconds && lastSpotFireMessage != null;
            if (!hasSpot) uiSpotDismissed = false;
            else if (!uiSpotDismissed)
                uiAlerts.Add(new UiAlert { Kind = UiAlertKind.Warning, Strip = UiYellow, Cell = lastSpotFireCell,
                    Title = "비화 발생", Description = lastSpotFireMessage });
            foreach (FireTruck truck in unitManager.AllGroundTrucks)
                if (LowWater(truck) && !uiDismissedUnits.Contains(truck))
                    uiAlerts.Add(new UiAlert { Kind = UiAlertKind.Warning, Unit = truck, Strip = UiYellow,
                        Title = $"{truck.Name} 물 부족", Description = $"물 {truck.Water:N0}/{truck.WaterCapacity:N0}L · 누르면 선택" });
            // 도시 안 도로에서 불에 물이 닿지 않아 가장 가까운 도로 칸에 멈춘 소방차(2026-12-14).
            foreach (FireTruck truck in unitManager.AllGroundTrucks)
                if (truck.WaterOutOfReachFromRoad && !truck.Lost && !uiDismissedUnits.Contains(truck))
                    uiAlerts.Add(new UiAlert { Kind = UiAlertKind.Warning, Unit = truck, Strip = UiYellow,
                        Title = "도로에서 물이 닿지 않아요", Description = $"{truck.Name} · 가장 가까운 도로 칸에서 멈췄어요 · 누르면 선택" });
            // 찍은 건물의 불 자리가 너무 높아 일반 소방차 물이 닿지 않는다(초고층 · 2026-12-20) — 쏘지 않고 서서 기다린다.
            foreach (FireTruck truck in unitManager.AllGroundTrucks)
                if (truck.WaterTooHigh && !truck.Lost && !uiDismissedUnits.Contains(truck))
                    uiAlerts.Add(new UiAlert { Kind = UiAlertKind.Warning, Unit = truck, Strip = UiYellow,
                        Title = "불이 높아 물이 닿지 않아요", Description = $"{truck.Name} · {truck.FocusBuilding?.FireFloor ?? 0}층 · 사다리차가 필요해요 · 누르면 선택" });

            double now = Time.realtimeSinceStartupAsDouble;
            for (int i = incidentReceipts.Count - 1; i >= 0 && incidentReceipts[i].VisibleUntil > now; i--)
            {
                IncidentReceipt entry = incidentReceipts[i];
                var lines = ReceiptLines(entry);
                uiAlerts.Add(new UiAlert
                {
                    Kind = UiAlertKind.Receipt, Receipt = entry, Strip = UiGreen,
                    Title = entry.Title,
                    Description = entry.Pending ? $"받은 포인트 {ReceiptPendingText}" : $"받은 포인트 {lines.net} · 누르면 영수증",
                });
            }
            for (int i = placementNotices.Count - 1; i >= 0 && placementNotices[i].VisibleUntil > now; i--)
            {
                PlacementNotice notice = placementNotices[i];
                if (notice.IsHidden) continue;
                uiAlerts.Add(new UiAlert { Kind = UiAlertKind.Notice, Notice = notice, Strip = UiMuted,
                    Title = notice.IsTip ? "알아 두세요" : "새 장비가 배치됐어요", Description = notice.Text });
            }
            if (uiAlerts.Count > UiAlertMax) uiAlerts.RemoveRange(UiAlertMax, uiAlerts.Count - UiAlertMax);
            return uiAlerts;
        }

        private static bool LowWater(Unit unit) => unit is FireTruck { Lost: false, IsStored: false, IsTraining: false } truck &&
            truck.WaterCapacity > 0f && truck.Water < truck.WaterCapacity * UiLowWaterFraction &&
            truck.Activity != TruckActivity.Refilling;

        private void DrawUiAlerts()
        {
            IReadOnlyList<UiAlert> alerts = RefreshUiAlerts();
            uiFireAlertRect = default;
            for (int slot = 0; slot < alerts.Count; slot++)
            {
                UiAlert alert = alerts[slot];
                Rect rect = UiAlertRect(slot);
                DrawFlat(rect, UiPanelSolid);
                DrawFrame(rect, UiLine, 1f);
                DrawFlat(new Rect(rect.x, rect.y, 6f, rect.height), alert.Strip);
                Rect text = new(rect.x + 14f, rect.y + 6f, rect.width - 22f, rect.height - 12f);
                UiLabel(new Rect(text.x, text.y, text.width, 24f), alert.Title, UiText, UiFontMid);
                UiLabel(new Rect(text.x, text.y + 26f, text.width, 20f), alert.Description, UiMuted);
                if (alert.Kind is UiAlertKind.Fire or UiAlertKind.BuildingFire)
                {
                    uiFireAlertRect = rect;
                    ignitionNoticeRect = rect;
                    RegisterGuidanceTarget(GuidanceTarget.Ignition, rect);
                }
                if (GUI.Button(rect, GUIContent.none, GUIStyle.none)) ClickUiAlert(alert);
            }
        }

        private void ClickUiAlert(UiAlert alert)
        {
            switch (alert.Kind)
            {
                case UiAlertKind.Fire:
                    uiFireDismissed = (mission.MissionIndex, mission.IgnitionCell);
                    ClickIgnitionAlert();
                    break;
                case UiAlertKind.Danger:
                case UiAlertKind.Warning when alert.Unit != null:
                    uiDismissedUnits.Add(alert.Unit);
                    unitManager.SelectOnly(alert.Unit);
                    FollowSelection();
                    CenterCameraOn(alert.Unit.CurrentCell);
                    break;
                case UiAlertKind.Warning:
                    uiSpotDismissed = true;
                    CenterCameraOn(alert.Cell);
                    break;
                case UiAlertKind.Receipt:
                    alert.Receipt.Dismissed = true;
                    receiptFromList = false;
                    CloseShop();
                    OpenIncidentReceipt(incidentReceipts.IndexOf(alert.Receipt));
                    break;
                case UiAlertKind.Notice:
                    alert.Notice.VisibleUntil = 0d;
                    OpenPlacementNotice(alert.Notice);
                    break;
                case UiAlertKind.BuildingFire:
                    ClickBuildingFireAlert(alert);
                    break;
            }
        }
    }
}
