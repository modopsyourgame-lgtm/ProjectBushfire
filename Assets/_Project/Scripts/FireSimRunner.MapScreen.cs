using Bushfire.Diagnostics;
using System.Collections.Generic;
using Bushfire.Game;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private Rect? selectionScreenBox;

        private static Rect ScreenBox(Vector2 a, Vector2 b) =>
            Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));

        private bool TryUnitScreenPoint(Unit unit, out Vector2 screen)
        {
            screen = default;
            if (!gridRenderer.TryBodyWorldCenter(unit, out Vector3 world)) return false;
            Vector3 pixel = viewCamera.WorldToScreenPoint(world);
            screen = pixel;
            return pixel.z > viewCamera.nearClipPlane && pixel.z < viewCamera.farClipPlane && viewCamera.pixelRect.Contains(screen);
        }

        private bool TrySelectUnitAtScreen(Vector2 screen, bool additive = false)
        {
            // 먼 줌(몸통 대신 이름표)은 이름표가 먼저. 가까운 줌은 <b>몸통이 먼저</b>다 — 항상 떠 있는 이름표가 다른 장비 몸통을 덮어도 몸통을 누른 것이 이긴다(도시 다듬기 2026-12-16).
            if (UnitIconsVisible && TryPickUnitIcon(screen, trucksOnly: false, out Unit iconUnit))
            {
                if (additive) unitManager.ToggleSelection(iconUnit);
                else unitManager.SelectOnly(iconUnit);
                return true;
            }
            // Preserve the old pick radius and overlap cycling in units of cells, at the actual model depth.
            float DistanceInCells(Unit unit)
            {
                if (UnitIconsVisible && !TryUnitIconRect(unit, out _)) return float.PositiveInfinity;
                if (!gridRenderer.TryBodyWorldCenter(unit, out Vector3 world)) return float.PositiveInfinity;
                Vector3 pixel = viewCamera.WorldToScreenPoint(world);
                if (pixel.z <= viewCamera.nearClipPlane || pixel.z >= viewCamera.farClipPlane ||
                    !viewCamera.pixelRect.Contains(pixel)) return float.PositiveInfinity;
                Vector3 adjacent = viewCamera.WorldToScreenPoint(world + viewCamera.transform.right * config.CellSizeMeters);
                return Vector2.Distance(screen, pixel) / Mathf.Max(.001f, adjacent.x - pixel.x);
            }
            if (unitManager.SelectNearest(DistanceInCells, unitPickRadiusCells, additive)) return true;
            if (UnitIconsVisible || !TryPickUnitIcon(screen, trucksOnly: false, out Unit labelUnit)) return false;
            if (additive) unitManager.ToggleSelection(labelUnit);
            else unitManager.SelectOnly(labelUnit);
            return true;
        }

        private void SelectUnitsInScreenBox(Vector2 from, Vector2 to, bool additive)
        {
            Rect box = ScreenBox(from, to);
            if (UnitIconsVisible)
            {
                Rect guiBox = new(box.x, Screen.height - box.yMax, box.width, box.height);
                unitManager.SelectInBox(unit => TryUnitIconRect(unit, out Rect icon) && icon.Overlaps(guiBox), additive);
                return;
            }
            unitManager.SelectInBox(unit => TryUnitScreenPoint(unit, out Vector2 screen) &&
                screen.x >= box.xMin && screen.x <= box.xMax && screen.y >= box.yMin && screen.y <= box.yMax, additive);
        }

        // 같은 기지는 다음 화재 편성에서 새 FireStation 인스턴스로 만들어진다.
        private readonly Dictionary<(StationKind kind, Vector2Int cell), Rect> stationLabels = new();
        private readonly List<Rect> labelObstacles = new();
        private int labelFrame = -1;
        private Matrix4x4 labelProjection;
        private Rect dangerNoticeRect, ignitionNoticeRect;
        private (int panel, bool candidates, bool archive, bool debug, int fleetRevision, UnitManager units,
                 int visualRevision) labelState;

        private void LayoutStationLabels()
        {
            // 첫 OnGUI 전(마우스가 지면 밖 — 바다 · 하늘 — 에 있으면 Update의 HandleMouse가 먼저 부른다)에는 글자 크기를 못 잰다(GUI.skin) — 그려진 이름표가 없으니 누를 것도 없다.
            if (hudLabel == null && Event.current == null) return;
            bool candidates = ManagingStations;
            var state = (openedStation, candidates, messageArchiveOpen, showHudDebug, profile.FleetRevision, unitManager,
                         gridRenderer.UnitVisualRevision);
            Matrix4x4 projection = viewCamera.projectionMatrix * viewCamera.worldToCameraMatrix;
            if (labelFrame == Time.frameCount && labelState.Equals(state) && labelProjection == projection) return;
            using var timing = LongFrameRecorder.Measure(LongFrameSection.HudLabelsLayout);
            labelFrame = Time.frameCount;
            labelState = state;
            labelProjection = projection;
            stationLabels.Clear();
            labelObstacles.Clear();

            Rect area = new Rect(0, 0, Screen.width, Screen.height);
            if (UsesFieldHud)
            {
                // 이름표 배치는 화면 픽셀로 일한다 — HUD 사각형(가상 좌표)을 UI 크기로 키워 넘긴다.
                area.yMin = UiToScreen(HudTopRect).yMax;
                area.yMax = UiToScreen(HudBottomRect).yMin;
                labelObstacles.Add(UiToScreen(HudScoreRect));
                if (showHudDebug) labelObstacles.Add(UiToScreen(HudDebugRect));
                if (GuidanceVisible) labelObstacles.Add(UiToScreen(GuidancePanelRect()));
                if (messageArchiveOpen) labelObstacles.Add(UiToScreen(MessageArchiveRect()));
                if (Time.unscaledTime < toastUntil && !string.IsNullOrEmpty(toastText)) labelObstacles.Add(UiToScreen(HudShellNoticeRect));
            }
            if (ManagingStations) labelObstacles.Add(ShopPanelRect(true));
            if (ContinuousIncidentPlay && !messageArchiveOpen && UsesFieldHud) labelObstacles.Add(UiToScreen(UiAlertColumn()));
            else if (ContinuousIncidentPlay && !messageArchiveOpen)
            {
                double now = Time.realtimeSinceStartupAsDouble;
                int receipts = VisibleReceiptCount(now);
                int count = receipts + (UsesFieldHud ? VisibleNoticeCount(now) : 0);
                for (int i = 0; i < count; i++)
                {
                    Rect toast = FieldToastRect(i, receipts);
                    if (toast.yMax > area.yMax) break;
                    labelObstacles.Add(toast);
                }
            }

            if (UsesFieldHud) dangerNoticeRect = default;   // 위험 · 발화 알림은 알림 카드(UiAlerts)가 대신한다 — ignitionNoticeRect는 카드를 그릴 때 정한다
            else
            {
                int alerts = Time.unscaledTime - lastSpotFireTime < spotFireAlertSeconds && lastSpotFireMessage != null ? 1 : 0;
                foreach (Unit unit in unitManager.Units) if (unit.LevelOf(config) != DangerLevel.Safe) alerts++;
                dangerNoticeRect = alerts == 0 ? default : ReserveScreenRect(
                    new Rect((Screen.width - 520f) * .5f, 12f, 520f, 26f * alerts + 14f), area);
                ignitionNoticeRect = mission.Phase == MissionPhase.Active &&
                    (mission.ElapsedGameMinutes <= ignitionAlertGameMinutes || TutorialIgnitionAlert)
                    ? ReserveScreenRect(TutorialIgnitionAlert
                        ? new Rect(area.xMax - 312f, HudTopHeight + 8f, 300f, 52f)
                        : new Rect((Screen.width - 380f) * .5f, 92f, 380f, 52f), area) : default;
            }
            LayoutUnitIcons(area);
            AddStationLabel(unitManager.Station, StoredStationLabelWidth, area);
            if (ShowsExistingStationSites)
            {
                AddAcquisitionLabels(session.GarageSites, owned: true, area);
                if (session.UsesAirBases) AddAcquisitionLabels(session.AirSites, owned: true, area);
                AddAcquisitionLabels(session.GarageSites, owned: false, area);
                if (session.UsesAirBases) AddAcquisitionLabels(session.AirSites, owned: false, area);
                return;
            }
            if (candidates)
            {
                foreach (FireStation station in session.GarageSites)
                    AddStationLabel(station, StoredStationLabelWidth, area);
            }
            else
            {
                for (int i = 1; i < unitManager.Stations.Count; i++)
                    AddStationLabel(unitManager.Stations[i], StoredStationLabelWidth, area);
            }
            if (UsesFieldHud && profile.HasAirStations)
                foreach (FireStation site in session.AirSites)
                    if (profile.OwnsAirStation(site.AirStationId)) AddStationLabel(site, StoredStationLabelWidth, area);
        }

        private void AddAcquisitionLabels(IReadOnlyList<FireStation> sites, bool owned, Rect area)
        {
            foreach (FireStation site in sites)
                if (OwnsStationSite(site) == owned) AddStationLabel(site, StoredStationLabelWidth, area);
        }

        private void AddStationLabel(FireStation station, float width, Rect area)
        {
            const float height = 24f, gap = 2f;
            if (station == null || area.width < width || area.height < height) return;
            Vector3 point = viewCamera.WorldToScreenPoint(GarageWorldPosition(station) + Vector3.up * 6f);
            Vector2 anchor = new(point.x, Screen.height - point.y);
            if (point.z <= 0f || !viewCamera.pixelRect.Contains((Vector2)point)) return;
            Rect slot = ReserveScreenRect(new Rect(anchor.x - width * .5f, anchor.y - height - gap, width, height), area);
            if (slot.width > 0f) stationLabels[(station.Kind, station.Cell)] = slot;
        }

        private Rect ReserveScreenRect(Rect desired, Rect area)
        {
            const float gap = 2f;
            float width = Mathf.Min(desired.width, area.width), height = desired.height;
            if (width <= 0f || height > area.height) return default;
            Vector2 origin = new(Mathf.Clamp(desired.x, area.xMin, area.xMax - width),
                                 Mathf.Clamp(desired.y, area.yMin, area.yMax - height));
            // Keep the old position if free. Search neighboring screen rows and columns by distance to its anchor.
            Rect closest = default;
            float best = float.PositiveInfinity;
            int rows = Mathf.CeilToInt(area.height / (height + gap));
            for (int shift = 0; shift <= rows; shift++)
            {
                float dy = shift * (height + gap);
                if (dy * dy >= best) break;
                for (int side = -1; side <= 1; side++)
                {
                    float x = Mathf.Clamp(origin.x + side * (width + gap), area.xMin, area.xMax - width);
                    TryPlace(x, origin.y - dy);
                    if (shift != 0) TryPlace(x, origin.y + dy);
                }
            }
            if (float.IsPositiveInfinity(best)) return default;
            labelObstacles.Add(closest);
            return closest;

            void TryPlace(float x, float y)
            {
                if (y < area.yMin || y + height > area.yMax) return;
                Rect candidate = new(x, y, width, height);
                float distance = (candidate.position - origin).sqrMagnitude;
                if (distance >= best) return;
                foreach (Rect occupied in labelObstacles) if (candidate.Overlaps(occupied)) return;
                best = distance;
                closest = candidate;
            }
        }

        /// <summary>안내 한 줄 — 긴 글(고층 불 안내 등)은 그만큼 넓힌다(2026-12-25 · 전에는 360 고정이라 뒤가 잘렸다).</summary>
        private Rect HudShellNoticeRect => new(10f, HudBottomRect.yMin - HudLine - 12f, Mathf.Clamp((toastText?.Length ?? 0) * 16f + 24f, 360f, 760f), HudLine + 4f);
    }
}
