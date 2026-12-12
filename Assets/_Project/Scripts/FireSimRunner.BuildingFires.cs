using System;
using System.Collections.Generic;
using System.Globalization;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 건물 화재의 러너 쪽(도시 화재 1단계 · 2026-12-12) — 지도 위 세기 막대 · 알림(「건물 화재 · 도심」) · 정산 영수증(끈 · 지킨 · 무너진 건물).
    /// 불꽃 · 연기는 렌더러가 산불과 같은 그리기로, 무너진 건물은 탄 색으로, 미니맵은 빨간 점으로 그린다. 새 모델 · 이펙트는 2단계다.
    /// docs/CITY_FIRE.md
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>건물 위 막대가 뜨는 높이(m) — 낮은 건물 · 고층. 초고층은 1단계에서 불이 안 난다.</summary>
        private const float BuildingBarLiftLow = 14f, BuildingBarLiftHigh = 34f;

        /// <summary>지금 화면에 그린 세기 막대 수(검사용).</summary>
        internal int DrawnBuildingFireBars { get; private set; }

        /// <summary>
        /// 타는 건물 위에 작은 빨간 막대 — 채운 길이가 불 세기(0~100)다. 화면 픽셀 그대로 그린다(지도 위 이름표와 같다).
        /// 화면 밖 · 카메라 뒤는 건너뛴다.
        /// </summary>
        private void DrawBuildingFireBars()
        {
            if (Event.current.type == EventType.Repaint) DrawnBuildingFireBars = 0;
            BuildingFires fires = session?.Buildings;
            if (fires == null || fires.BurningCount == 0 || viewCamera == null || gridRenderer == null ||
                Event.current.type != EventType.Repaint) return;

            float width = Mathf.Round(Mathf.Clamp(Screen.height * .03f, 22f, 48f));
            float height = Mathf.Round(Mathf.Clamp(Screen.height * .0055f, 4f, 8f));
            float size = config.CellSizeMeters;
            foreach (Building building in fires.All)
            {
                if (!building.IsBurning) continue;
                Vector2 c = building.Center;
                float lift = building.Height == BuildingHeight.Low ? BuildingBarLiftLow : BuildingBarLiftHigh;
                Vector3 world = gridRenderer.transform.TransformPoint(
                    new Vector3(c.x * size, gridRenderer.SurfaceHeightAtGrid(c.x, c.y) + lift, c.y * size));
                Vector3 screen = viewCamera.WorldToScreenPoint(world);
                if (screen.z <= 0f) continue;
                float x = screen.x, y = Screen.height - screen.y;
                if (x < -width || x > Screen.width + width || y < -height || y > Screen.height + height) continue;

                var back = new Rect(Mathf.Round(x - width * .5f) - 1f, Mathf.Round(y - height) - 1f, width + 2f, height + 2f);
                DrawFlat(back, HudBuildingFireBarBack);
                float fill = Mathf.Clamp01(building.Intensity / 100f) * width;
                if (fill >= .5f) DrawFlat(new Rect(back.x + 1f, back.y + 1f, Mathf.Max(1f, fill), height), HudBuildingFireBarFill);
                DrawnBuildingFireBars++;
            }
        }

        // ── 알림 ──────────────────────────────────────────────────

        /// <summary>누른(치운) 건물 화재 알림의 사건 번호. 건물 화재 객체가 바뀌면(새 게임 · 불러오기) 비운다 — 번호가 다시 1부터다.</summary>
        private readonly HashSet<int> uiDismissedBuildingIncidents = new();
        private BuildingFires uiDismissedBuildingOwner;

        private const string WinterFastForwardBlockedText = "불이 타는 동안은 쓸 수 없어요";
        private const string WinterFastForwardStoppedText = "건물에 불이 나서 1배속으로 돌아왔어요.";

        /// <summary>겨울 16배속을 못 쓴다 — 건물이나 숲이 타는 중(도시 화재 규칙). 숲 지도(옛 규칙)는 그대로 쓴다.</summary>
        private bool WinterFastForwardBlocked =>
            session?.Buildings != null && (session.Buildings.BurningCount > 0 || grid.BurningCount > 0);

        /// <summary>16배속 중에 불이 났다 — 1배속으로 돌리고 알린다(겨울에도 건물 불은 난다).</summary>
        private void StopWinterFastForwardForFire()
        {
            if (!winterFastForwardSelected || !InWinter) return;
            winterFastForwardSelected = false;
            timeScaleIndex = 0;
            placementNotices.Add(new PlacementNotice
            {
                Text = WinterFastForwardStoppedText,
                Station = -1,
                Essential = true,
                VisibleUntil = Time.realtimeSinceStartupAsDouble + ReceiptToastSeconds,
            });
            unreadNotices++;
            Debug.Log("[배속] 겨울 16배속 중 건물 화재 — 1배속으로");
        }

        private void OnBuildingIncidentStarted(BuildingIncident incident)
        {
            StopWinterFastForwardForFire();
            Debug.Log($"[건물 화재] {incident.Id}번 · {incident.AreaName} ({incident.OriginCell.x},{incident.OriginCell.y})" +
                      (incident.FromWildfire ? " · 산불에서 붙음" : ""));
        }

        private void OnBuildingIncidentFinished(BuildingSettlement settlement)
        {
            using var timing = Bushfire.Diagnostics.LongFrameRecorder.Measure(Bushfire.Diagnostics.LongFrameSection.Notifications);
            incidentReceipts.Add(new IncidentReceipt(settlement, Time.realtimeSinceStartupAsDouble + ReceiptToastSeconds));
            unreadReceipts++;
            TrimArchivedReceipts();
            ObserveTutorialReceipt();
        }

        /// <summary>건물 화재 알림 — 막 난 사건(알림 창 10게임분 안)마다 한 장. 「건물 화재 · 도심」 · 세기 · 누르면 그 자리로.</summary>
        private void AddBuildingFireAlerts(List<UiAlert> alerts)
        {
            BuildingFires fires = session?.Buildings;
            if (!ReferenceEquals(fires, uiDismissedBuildingOwner))
            {
                uiDismissedBuildingIncidents.Clear();
                uiDismissedBuildingOwner = fires;
            }
            if (fires == null || fires.ActiveIncidentCount == 0) return;
            foreach (BuildingIncident incident in fires.ActiveIncidents)
            {
                // 알림 창(10게임분) 안 — 첫 불 안내가 이 알림을 누르라고 하는 동안은 창이 지나도 남긴다.
                if (fires.ElapsedGameMinutes - incident.StartedGameMinute > ignitionAlertGameMinutes &&
                    tutorialStep != TutorialStep.FireLocation) continue;
                if (uiDismissedBuildingIncidents.Contains(incident.Id)) continue;
                float strongest = 0f;
                foreach (int id in incident.Buildings)
                    if (fires.All[id].IsBurning) strongest = Mathf.Max(strongest, fires.All[id].Intensity);
                alerts.Add(new UiAlert
                {
                    Kind = UiAlertKind.BuildingFire, Strip = UiRed, Cell = incident.OriginCell, BuildingIncident = incident.Id,
                    Title = $"건물 화재 · {incident.AreaName}",
                    Description = $"세기 {strongest:F0} · 누르면 그 자리로 이동",
                });
            }
        }

        private void ClickBuildingFireAlert(UiAlert alert)
        {
            uiDismissedBuildingIncidents.Add(alert.BuildingIncident);
            CenterCameraOn(alert.Cell);
            ObserveTutorialFireAlert(alert.Cell);
        }

        // ── 상황 상자 ─────────────────────────────────────────────

        /// <summary>도시 화재 상황 상자의 세 칸 — 타는 불(타는 건물 + 못 잡은 산불) · 끈 불(끈 건물) · 무너진 건물.</summary>
        private (int burning, int extinguished, int collapsed) UiCitySituation()
        {
            BuildingFires fires = session?.Buildings;
            int wildfires = UiBurningFires();
            return fires == null ? (wildfires, 0, 0) : (fires.BurningCount + wildfires, fires.TotalExtinguished, fires.TotalCollapsed);
        }

        // ── 영수증 ────────────────────────────────────────────────

        private sealed partial class IncidentReceipt
        {
            /// <summary>건물 화재 정산(산불 판 영수증이면 null).</summary>
            public readonly BuildingSettlement Building;

            public IncidentReceipt(BuildingSettlement building, double visibleUntil)
            {
                Building = building;
                Settlement = null;
                publishedScore = default;
                Number = building.Number;
                Arrival = -1f;
                publishedLifetimePoints = building.LifetimePointsAfter;
                Contained = building.Collapsed == 0;
                Difficulty = "";
                Year = building.Year;
                SeasonName = building.SeasonName;
                publishedVisibleUntil = visibleUntil;
            }

            /// <summary>알림 · 영수증 창 제목.</summary>
            public string Title => Building != null ? Building.Title
                : Pending ? $"{Number}번 불 정산 중" : Contained ? $"{Number}번 불 진화 완료" : $"{Number}번 불 정산";

            /// <summary>알림 보관함 한 줄의 이름.</summary>
            public string ArchiveLabel => Building != null ? $"건물 화재 {Number} · {Building.AreaName}" : $"{Number}번 불";
        }

        private static string BuildingPoints(float value) => value.ToString("N0", CultureInfo.InvariantCulture);
        private static string BuildingNetText(float net) => (net < 0f ? "−" : "") + BuildingPoints(Mathf.Abs(net));

        /// <summary>건물 화재 영수증의 세부 줄 — 끈 · 지킨 · 무너진 건물과 포인트.</summary>
        private static void DrawBuildingReceiptDetails(BuildingSettlement b, Action<string, string> row, Action<string> note, Action rule)
        {
            note(b.FromWildfire ? "산불이 번져 붙은 건물 불" : "건물에서 난 불");
            row($"끈 건물 {b.Extinguished:N0}채", "+ " + BuildingPoints(b.Earned));
            row($"무너진 건물 {b.Collapsed:N0}채", "− " + BuildingPoints(b.Penalty));
            row($"지킨 건물 {b.Protected:N0}채", "");
            note("지킨 건물: 불난 건물 바로 옆에서 끝까지 안 탄 건물");
            note($"걸린 시간 {b.DurationGameMinutes:F0}분");
            rule();
            row("받은 포인트", BuildingNetText(b.Net));
            if (b.Net < 0f) note("보유 포인트에는 0으로 반영");
            row("누적 포인트", BuildingPoints(b.LifetimePointsAfter));
        }
    }
}
