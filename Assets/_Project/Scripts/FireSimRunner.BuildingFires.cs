using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 건물 화재의 러너 쪽(도시 화재 1단계 · 2026-12-12) — 지도 위 세기 막대 · 알림(「건물 화재 · 도심」) · 정산 영수증(끈 · 지킨 · 무너진 건물).
    /// 불꽃 · 연기는 렌더러가 산불과 같은 그리기로 상자 건물 지붕 위에, 건물은 상자(BuildingBoxes · 2026-12-14), 미니맵은 빨간 점으로 그린다.
    /// docs/CITY_FIRE.md
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>막대가 지붕 위로 뜨는 틈(m). 상자를 안 그릴 때(분석 화면)는 땅 위 이만큼.</summary>
        private const float BuildingBarGapMeters = 6f;

        /// <summary>먼 줌(장비 아이콘이 보일 때) 타는 건물 아이콘 크기(px).</summary>
        private const float BuildingFireIconSize = 22f;

        private Texture2D buildingFireIcon;

        /// <summary>지금 화면에 그린 세기 막대 수 · 불 아이콘 수 · 가장 좁은 막대 폭(검사용).</summary>
        internal int DrawnBuildingFireBars { get; private set; }
        internal int DrawnBuildingFireIcons { get; private set; }
        internal float NarrowestBuildingFireBar { get; private set; }

        /// <summary>세기 막대 글자 크기 · 칸 높이(UI 크기 100% 기준 · 2026-12-23 — 옛 14 · 20의 1.5배).</summary>
        private const int BuildingFireFont = 21;
        private const float BuildingFireLabelHeight = 30f;

        private GUIStyle buildingFireStyle;

        /// <summary>이번에 그릴 막대 하나 — 막대 · 글씨(가상 좌표)와 둘을 감싼 칸.</summary>
        private struct FireBarDraw
        {
            public Rect Back, Label, Group;
            public float Fill, Thickness;
            public string Text;
            public Color TextColor;
            public int Id;
        }

        private readonly List<FireBarDraw> fireBarDraws = new();
        private readonly List<Rect> unitLabelBlocks = new();
        private readonly List<Rect> alertCardBlocks = new();
        /// <summary>검사용 — 이번에 그린 불 글씨 칸 · 알림 카드 칸(화면 가상 좌표).</summary>
        internal IEnumerable<Rect> BuildingFireLabelRects => fireBarDraws.Select(d => d.Label);
        internal IReadOnlyList<Rect> FireAlertCardRects => alertCardBlocks;
        private readonly List<Rect> fireBarWanted = new();   // 비켜 가기 전 자리(자체 검사용)
        internal IEnumerable<Rect> BuildingFireBarWantedRects => fireBarWanted;

        /// <summary>검사용 — 지금 그린 막대 칸(가상 좌표).</summary>
        internal IEnumerable<Rect> BuildingFireBarRects => fireBarDraws.Select(d => d.Group);

        /// <summary>
        /// 타는 건물 위 세기 막대(2026-12-14) — 지붕 위에 건물 폭만큼(최소 90px) · 두께 12px · 빨강, 옆에 「불 세기 n」. UI 크기 설정을 따라 커지고
        /// 늘 카메라를 보고 다른 물체에 안 가린다. 서로 겹치거나 장비 이름표와 겹치면 위(자리가 없으면 아래)로 비켜 놓는다(2026-12-23) — 이름표는 늘 보인다.
        /// 먼 줌(장비 아이콘이 보이는 줌)에서는 빨간 불 아이콘 하나. 화면 밖 · 카메라 뒤는 건너뛴다.
        /// </summary>
        private void DrawBuildingFireBars()
        {
            if (Event.current.type == EventType.Repaint)
            {
                DrawnBuildingFireBars = 0;
                DrawnBuildingFireIcons = 0;
                NarrowestBuildingFireBar = 0f;
            }
            BuildingFires fires = session?.Buildings;
            if (fires == null || fires.BurningCount == 0 || viewCamera == null || gridRenderer == null ||
                Event.current.type != EventType.Repaint) return;

            float size = config.CellSizeMeters;
            bool boxes = gridRenderer.BuildingBoxesShown;
            float narrowest = float.PositiveInfinity;
            float scale = UiScale;
            using var scaled = new UiScaleScope(true);
            EnsureHudStyles();
            if (buildingFireStyle == null)
            {
                buildingFireStyle = new GUIStyle(UiStyle(BuildingFireFont, TextAnchor.MiddleCenter)) { fontStyle = FontStyle.Bold, richText = true };
                buildingFireStyle.normal.textColor = Color.white;   // contentColor가 곧 글자색이 되게
            }
            fireBarDraws.Clear();
            unitLabelBlocks.Clear();
            foreach (var entry in unitLabels)   // 이름표(화면 px) — 먼저 그려 둔 것. 불 글씨는 그 위를 안 덮는다
            {
                Rect r = entry.Value.Rect;
                Vector2 min = UiFromScreen(new Vector2(r.xMin, r.yMin)), max = UiFromScreen(new Vector2(r.xMax, r.yMax));
                unitLabelBlocks.Add(Rect.MinMaxRect(min.x - 2f, min.y - 2f, max.x + 2f, max.y + 2f));
            }
            foreach (Building building in fires.All)
            {
                if (!building.IsBurning) continue;
                Vector2 c = building.Center;
                float ground = gridRenderer.SurfaceHeightAtGrid(c.x, c.y);
                float roof = ground + (boxes ? BuildingBoxes.HeightMeters(building, config) : 0f);
                Vector3 top = viewCamera.WorldToScreenPoint(gridRenderer.transform.TransformPoint(
                    new Vector3(c.x * size, roof + BuildingBarGapMeters, c.y * size)));
                if (top.z <= 0f) continue;
                float x = top.x, y = Screen.height - top.y;

                if (UnitIconsVisible)
                {
                    var icon = new Rect(Mathf.Round(x - BuildingFireIconSize * .5f), Mathf.Round(y - BuildingFireIconSize),
                        BuildingFireIconSize, BuildingFireIconSize);
                    if (icon.xMax < 0f || icon.xMin > Screen.width || icon.yMax < 0f || icon.yMin > Screen.height) continue;
                    foreach (var entry in unitLabels)   // 먼 줌의 불 아이콘도 이름표 위로 비킨다(아이콘은 화면 px)
                        if (icon.Overlaps(entry.Value.Rect)) icon.y = entry.Value.Rect.yMin - icon.height - 2f;
                    Color saved = GUI.color;
                    GUI.color = HudBuildingFireBarFill;
                    GUI.DrawTexture(icon, BuildingFireIcon(), ScaleMode.ScaleToFit, true);
                    GUI.color = saved;
                    DrawnBuildingFireIcons++;
                    continue;
                }

                // 화면의 건물 폭 — 지붕 네 모서리를 투영한 가로 폭.
                RectInt f = building.Bounds;   // 큰 건물(v5)은 외곽선 전체
                float left = float.PositiveInfinity, right = float.NegativeInfinity;
                for (int k = 0; k < 4; k++)
                {
                    Vector3 corner = viewCamera.WorldToScreenPoint(gridRenderer.transform.TransformPoint(new Vector3(
                        ((k & 1) == 0 ? f.xMin : f.xMax) * size, roof, ((k & 2) == 0 ? f.yMin : f.yMax) * size)));
                    if (corner.z <= 0f) continue;
                    left = Mathf.Min(left, corner.x);
                    right = Mathf.Max(right, corner.x);
                }
                // 여기부터 가상 좌표(화면 ÷ UI 크기) — 막대 폭은 건물 폭을 따르고 두께 · 글씨는 UI 크기를 따른다.
                float width = Mathf.Round(BuildingBoxes.BarWidthPixels((right > left ? right - left : 0f) / scale));
                float height = BuildingBoxes.BarThicknessPixels;
                Vector2 at = UiFromScreen(new Vector2(x, y));
                if (at.x < -width || at.x > UiW + width || at.y < -height || at.y > UiH + height) continue;

                var back = new Rect(Mathf.Round(at.x - width * .5f) - 1f, Mathf.Round(at.y - height) - 1f, width + 2f, height + 2f);
                // 고층 불(2026-12-23) — 층 · 세기 · 소방력. 글자색 = 소방력 1 이하 빨강 · 2 노랑 · 3 이상 초록.
                Color textColor = building.HighRise ? FirePowerColor(building.FirePower) : Color.white;
                string text = Tinted(BuildingFireBarText(building), textColor) + " " + TrendMark(building, config);
                int working = unitManager.CrewTeamsWorking(building);
                if (working > 0)
                    text += Tinted($" · 진입 {working}/{config.CrewTeamsPerBuilding} · 효과 +{working * config.CrewTeamPowerTrucks:0.#}", textColor);
                else if (unitManager.CrewTeamsInside(building) > 0) text += Tinted(" · 진입 중", textColor);
                float labelWidth = Mathf.Ceil(buildingFireStyle.CalcSize(new GUIContent(text)).x) + 14f;
                var label = new Rect(back.xMax + 4f, Mathf.Round(back.center.y - BuildingFireLabelHeight * .5f), labelWidth, BuildingFireLabelHeight);
                fireBarDraws.Add(new FireBarDraw
                {
                    Back = back, Label = label, Text = text, Id = building.Id,
                    Group = Rect.MinMaxRect(back.xMin, label.yMin, label.xMax, label.yMax),
                    Fill = Mathf.Clamp01(building.Intensity / 100f) * width, Thickness = height,
                    TextColor = Color.white,   // 글자색은 칸 안의 색 표시가 정한다(화살표가 따로 색을 갖는다)
                });
                narrowest = Mathf.Min(narrowest, width * scale);
            }

            // 알림 카드 밑이나 화면 오른쪽 끝에 걸리는 글씨는 막대 왼쪽에(2026-12-25). 위아래로 비킨 뒤에 한 번 더 본다.
            alertCardBlocks.Clear();
            if (UsesFieldHud)
                for (int slot = 0, count = RefreshUiAlerts().Count; slot < count; slot++) alertCardBlocks.Add(UiAlertRect(slot));
            PlaceFireLabels(fireBarDraws, alertCardBlocks, UiW);
            fireBarWanted.Clear();
            foreach (FireBarDraw draw in fireBarDraws) fireBarWanted.Add(draw.Group);
            SpreadFireBars(fireBarDraws, HudTopHeight, unitLabelBlocks);
            PlaceFireLabels(fireBarDraws, alertCardBlocks, UiW);
            foreach (FireBarDraw draw in fireBarDraws)
            {
                DrawFlat(draw.Back, HudBuildingFireBarBack);
                if (draw.Fill >= .5f) DrawFlat(new Rect(draw.Back.x + 1f, draw.Back.y + 1f, Mathf.Max(1f, draw.Fill), draw.Thickness), HudBuildingFireBarFill);
                DrawFlat(draw.Label, HudBuildingFireBarBack);
                Color content = GUI.contentColor;
                GUI.contentColor = draw.TextColor;
                GUI.Label(draw.Label, FitHudText(draw.Label, draw.Text, buildingFireStyle), buildingFireStyle);
                GUI.contentColor = content;
                DrawnBuildingFireBars++;
            }
            if (DrawnBuildingFireBars > 0) NarrowestBuildingFireBar = narrowest;
        }

        /// <summary>
        /// 글씨 자리 — 평소에는 막대 오른쪽. 알림 카드와 겹치거나 화면 밖으로 나가면 막대 왼쪽(카드보다 왼쪽), 화면 가장자리에서는 안으로 들인다.
        /// </summary>
        private static void PlaceFireLabels(List<FireBarDraw> draws, List<Rect> cards, float screenWidth)
        {
            const float Gap = 4f, Edge = 4f;
            for (int i = 0; i < draws.Count; i++)
            {
                FireBarDraw draw = draws[i];
                Rect label = draw.Label;
                label.x = draw.Back.xMax + Gap;
                bool blocked = label.xMax > screenWidth - Edge;
                foreach (Rect card in cards) blocked |= label.Overlaps(card);
                if (blocked)
                {
                    label.x = draw.Back.xMin - Gap - label.width;
                    foreach (Rect card in cards)
                        if (label.Overlaps(card)) label.x = card.xMin - Gap - label.width;
                }
                label.x = Mathf.Max(Edge, Mathf.Min(label.x, screenWidth - Edge - label.width));
                draw.Label = label;
                draw.Group = Rect.MinMaxRect(Mathf.Min(draw.Back.xMin, label.xMin), draw.Group.yMin,
                                             Mathf.Max(draw.Back.xMax, label.xMax), draw.Group.yMax);
                draws[i] = draw;
            }
        }

        /// <summary>
        /// 겹치는 막대를 위아래로 비켜 놓는다 — 화면 아래쪽 것부터 제자리에 두고, 겹치면 위로 올린다(위 바에 닿으면 아래로 내린다).
        /// </summary>
        private static void SpreadFireBars(List<FireBarDraw> draws, float top, List<Rect> blocked)
        {
            draws.Sort((a, b) => a.Group.yMin != b.Group.yMin ? b.Group.yMin.CompareTo(a.Group.yMin) : a.Id.CompareTo(b.Id));
            for (int i = 0; i < draws.Count; i++)
            {
                FireBarDraw draw = draws[i];
                float dy = 0f;
                bool down = false;
                for (int guard = 0; guard <= (draws.Count + blocked.Count) * 2; guard++)
                {
                    Rect rect = draw.Group;
                    rect.y += dy;
                    Rect? hit = null;
                    for (int j = 0; j < i && hit == null; j++)
                        if (rect.Overlaps(draws[j].Group)) hit = draws[j].Group;
                    for (int j = 0; j < blocked.Count && hit == null; j++)
                        if (rect.Overlaps(blocked[j])) hit = blocked[j];
                    if (hit is not Rect other) break;
                    dy = down ? other.yMax + 2f - draw.Group.y : other.yMin - 2f - rect.height - draw.Group.y;
                    if (!down && draw.Group.y + dy < top) { down = true; dy = 0f; }
                }
                draw.Back.y += dy;
                draw.Label.y += dy;
                draw.Group.y += dy;
                draws[i] = draw;
            }
        }

        /// <summary>세기 막대 글자 — 고층은 「7층 · 불 세기 60 · 소방력 2/3」(2026-12-23), 그 밖은 옛 글자.</summary>
        internal static string BuildingFireBarText(Building building) => building.HighRise
            ? $"{building.FireFloor}층 · 불 세기 {building.Intensity:F0} · 소방력 {building.FirePower:0.#}/{SimConfig.HighRiseShrinkPower:0}"
            : building.FireFloor > 1 ? $"{building.FireFloor}층 · 불 세기 {building.Intensity:F0}" : $"불 세기 {building.Intensity:F0}";

        /// <summary>
        /// 불 세기 변화(2026-12-24) — 2 커지는 중(▲ 빨강 = +1) · 0 그대로(– 노랑) · −1 줄어듦(▼ 초록) · −2 빨리 줄어듦(▼▼ 초록).
        /// 값은 <see cref="Building.TrendPerGameMinute"/>(원인의 합을 짧게 평균), 문턱은 <see cref="SimConfig"/>.
        /// </summary>
        public static int TrendStep(Building building, SimConfig config)
        {
            float t = building.TrendPerGameMinute, steady = config.BuildingTrendSteadyPerGameMinute;
            if (t > steady) return 1;
            if (t >= -steady) return 0;
            float fast = building.HighRise ? config.BuildingTrendFastHighRisePerGameMinute : config.BuildingTrendFastPerGameMinute;
            return t <= -fast ? -2 : -1;
        }

        private static string TrendMark(Building building, SimConfig config) => TrendStep(building, config) switch
        {
            1 => Tinted("▲", HudFireTextRed),
            0 => Tinted("–", HudFireTextYellow),
            -1 => Tinted("▼", HudFireTextGreen),
            _ => Tinted("▼▼", HudFireTextGreen),
        };

        private static string Tinted(string text, Color color) => $"<color=#{ColorUtility.ToHtmlStringRGB(color)}>{text}</color>";

        /// <summary>고층 불 글자색 — 소방력 1 이하 빨강(커짐) · 2 노랑(그대로) · 3 이상 초록(줄어듦).</summary>
        internal static Color FirePowerColor(float power) =>
            power < 1.5f ? HudFireTextRed : power < SimConfig.HighRiseShrinkPower - .5f ? HudFireTextYellow : HudFireTextGreen;

        /// <summary>빨간 불 아이콘(가장 단순한 모양 — 물방울을 뒤집은 불꽃). 흰색으로 만들어 그릴 때 빨강을 입힌다.</summary>
        private Texture2D BuildingFireIcon()
        {
            if (buildingFireIcon != null) return buildingFireIcon;
            const int n = 32;
            var texture = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "BuildingFireIcon", hideFlags = HideFlags.HideAndDontSave };
            var pixels = new Color32[n * n];
            for (int py = 0; py < n; py++)
                for (int px = 0; px < n; px++)
                {
                    // 아래는 원(가운데 (16, 11) · 반지름 10), 위는 꼭짓점 (16, 31)로 좁아지는 끝.
                    float dx = px + .5f - 16f, dy = py + .5f - 11f;
                    bool inside = dx * dx + dy * dy <= 100f;
                    if (!inside && py + .5f > 11f)
                    {
                        float t = (py + .5f - 11f) / 20f;   // 0(원 가운데 높이) → 1(꼭짓점)
                        inside = t <= 1f && Mathf.Abs(dx) <= 10f * (1f - t);
                    }
                    pixels[py * n + px] = inside ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
                }
            texture.SetPixels32(pixels);
            texture.Apply(false);
            return buildingFireIcon = texture;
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
                Building origin = fires.All[incident.Origin];
                bool highRise = origin.HighRise;   // 고층 불(사다리차를 산 뒤부터 · 2026-12-23)
                alerts.Add(new UiAlert
                {
                    Kind = UiAlertKind.BuildingFire, Strip = UiRed, Cell = incident.OriginCell, BuildingIncident = incident.Id,
                    Title = highRise ? "고층 화재 · 소방차 3대 또는 사다리차 1대" : $"건물 화재 · {incident.AreaName}",
                    Description = highRise ? $"{incident.AreaName} · {origin.FireFloor}층 · 세기 {strongest:F0} · 누르면 그 자리로 이동"
                                           : $"세기 {strongest:F0} · 누르면 그 자리로 이동",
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
