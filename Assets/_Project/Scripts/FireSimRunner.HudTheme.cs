using Bushfire.Diagnostics;
using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Units;

namespace Bushfire
{
    /// <summary>
    /// 연속 진행 화면의 색(기지 패널 · 기능별 버튼 · 영수증 종이 · 기준 강조)과 새 안내(배치 알림).
    /// 12-07 플레이 확인 요청으로 들어온 값들이라 한 곳에 모았다 — 값과 근거는 docs/HANDOFF.md 6절 「12-07 플레이 확인 반영의 가정 목록」.
    /// (색은 팔레트 애셋이 아니라 여기 상수다 — 인게임 HUD 색은 IMGUI 한 벌뿐이고 애셋에 줄을 넣으면 직렬화 함정이 있어서다. 값을 바꾸려면 이 파일만 본다.)
    /// </summary>
    public partial class FireSimRunner
    {
        // 기지 패널 — 상점·보관함의 청록 청사진 배경(0.04, 0.11, 0.13)과 색상(hue)이 다른 짙은 보라 남색.
        internal static readonly Color HudPanelColor = new(.13f, .10f, .20f, 1f);
        internal static readonly Color HudPanelCardColor = new(.21f, .17f, .30f, 1f);

        // 기능별 버튼 — 휘도가 세 단계로 벌어져 흑백으로 봐도 갈린다(상대 휘도 ≈ 0.65 / 0.25 / 0.045).
        internal static readonly Color HudPurchaseColor = new(1f, .80f, .25f);      // ① 구매 — 금색
        internal static readonly Color HudAssignColor = new(.25f, .55f, .90f);      // ② 배정(보내기 · 가져오기) — 파랑
        internal static readonly Color HudCommandColor = new(.20f, .23f, .30f);     // ③ 명령·보기(위치 · 선택 · 귀소 · 닫기) — 짙은 청회색

        // 영수증 종이 — 흰 배경에 어두운 글자.
        internal static readonly Color HudPaperColor = Color.white;
        internal static readonly Color HudInkColor = new(.10f, .10f, .10f);
        internal static readonly Color HudNetGainColor = new(.04f, .42f, .14f);     // 순이익 +
        internal static readonly Color HudNetLossColor = new(.72f, .08f, .08f);     // 순이익 −

        // 기지 강조 — 연 기지(파랑 계열 · 고정)와 새 장비가 놓인 기지(노랑 · 깜빡임).
        internal static readonly Color HudOpenedFrameColor = new(.55f, .80f, 1f);
        internal static readonly Color HudPlacedFrameColor = new(1f, .88f, .20f);

        // 건물 화재 세기 막대(도시 화재 1단계) — 짙은 바탕에 빨강 채움. 흑백에서도 채운 길이가 읽히게 휘도 차를 둔다.
        internal static readonly Color HudBuildingFireBarBack = new(.04f, .03f, .06f, .94f);
        internal static readonly Color HudBuildingFireBarFill = new(.93f, .17f, .10f, 1f);
        // 불 글씨(2026-12-23) — 어두운 바탕에서 또렷하게 읽히는 밝은 빨강 · 노랑 · 초록.
        internal static readonly Color HudFireTextRed = new(1f, .62f, .54f, 1f);
        internal static readonly Color HudFireTextYellow = new(1f, .92f, .42f, 1f);
        internal static readonly Color HudFireTextGreen = new(.58f, 1f, .66f, 1f);

        internal enum HudFunction { Purchase, Assign, Command }

        internal static Color HudFunctionColor(HudFunction kind) => kind switch
        {
            HudFunction.Purchase => HudPurchaseColor,
            HudFunction.Assign => HudAssignColor,
            _ => HudCommandColor,
        };

        /// <summary>WCAG 상대 휘도.</summary>
        internal static float HudLuminance(Color color)
        {
            static float Linear(float c) => c <= .03928f ? c / 12.92f : Mathf.Pow((c + .055f) / 1.055f, 2.4f);
            return .2126f * Linear(color.r) + .7152f * Linear(color.g) + .0722f * Linear(color.b);
        }

        internal static float HudContrast(Color a, Color b)
        {
            float la = HudLuminance(a), lb = HudLuminance(b);
            return (Mathf.Max(la, lb) + .05f) / (Mathf.Min(la, lb) + .05f);
        }

        /// <summary>바탕색 위에 얹을 글자색 — 흰색과 잉크 중 대비가 큰 쪽.</summary>
        internal static Color HudTextOn(Color fill) =>
            HudContrast(Color.white, fill) >= HudContrast(HudInkColor, fill) ? Color.white : HudInkColor;

        private static Color HudFunctionFill(HudFunction kind, bool enabled, bool hover)
        {
            Color fill = HudFunctionColor(kind);
            return !enabled ? Color.Lerp(fill, HudPanelColor, .44f) :
                hover ? Color.Lerp(fill, Color.white, .18f) : fill;
        }

        private GUIStyle hudFlatButton;

        private void DrawFlat(Rect rect, Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            Color saved = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = saved;
        }

        private void DrawFrame(Rect rect, Color color, float thickness)
        {
            if (Event.current.type != EventType.Repaint) return;
            DrawFlat(new Rect(rect.x, rect.y, rect.width, thickness), color);
            DrawFlat(new Rect(rect.x, rect.yMax - thickness, rect.width, thickness), color);
            DrawFlat(new Rect(rect.x, rect.y, thickness, rect.height), color);
            DrawFlat(new Rect(rect.xMax - thickness, rect.y, thickness, rect.height), color);
        }

        private void HudPanelBackground(Rect rect) => DrawFlat(rect, HudPanelColor);

        /// <summary>기능 색으로 칠한 버튼. 눌림 판정은 기본 버튼과 같고(<see cref="GUI.Button"/>), 바탕만 평면 색이다.</summary>
        private bool HudFunctionButton(Rect rect, string text, HudFunction kind, bool enabled = true)
        {
            if (hudFlatButton == null)
            {
                hudFlatButton = new GUIStyle(hudButton);
                foreach (GUIStyleState state in new[] { hudFlatButton.normal, hudFlatButton.hover, hudFlatButton.active, hudFlatButton.focused,
                             hudFlatButton.onNormal, hudFlatButton.onHover, hudFlatButton.onActive, hudFlatButton.onFocused })
                { state.background = null; state.textColor = Color.white; }
            }
            bool hover = enabled && rect.Contains(Event.current.mousePosition);
            Color shown = HudFunctionFill(kind, enabled, hover);
            DrawFlat(rect, shown);
            Color savedContent = GUI.contentColor;
            GUI.contentColor = HudTextOn(shown);
            GUIContent content = FitHudText(rect, text, hudFlatButton);
            bool clicked = enabled && GUI.Button(rect, content, hudFlatButton);
            if (!enabled) GUI.Label(rect, content, hudFlatButton);
            GUI.contentColor = savedContent;
            return clicked;
        }

        private void HudInkLabel(Rect rect, string text, bool number = false, Color? color = null)
        {
            Color saved = GUI.contentColor;
            GUI.contentColor = color ?? HudInkColor;
            HudLabel(rect, text, number);
            GUI.contentColor = saved;
        }

        private void DrawInkValue(Rect box, float top, string label, string value, Color? valueColor = null)
        {
            Rect row = HudRow(box, top);
            HudInkLabel(HudColumn(row, 0, 2), label);
            HudInkLabel(HudColumn(row, 1, 2), value, number: true, color: valueColor);
        }

        // ── 업그레이드 아이콘 — Tabler Icons(MIT) PNG. StreamingAssets/EquipmentIcons ──────────

        private static readonly (UpgradeKind kind, string file, string meaning)[] UpgradeIconFiles =
        {
            (UpgradeKind.TankCapacity, "droplet.png", "물방울 — 물탱크 증설"),
            (UpgradeKind.SprayRate, "spray.png", "분사기 — 살수 속도 개선"),
            (UpgradeKind.MoveSpeed, "gauge.png", "속도계 — 이동 속도 개선"),
            (UpgradeKind.FirebreakSpeed, "shovel.png", "삽 — 방화선 작업 속도 개선"),
        };
        private readonly Dictionary<string, Texture2D> equipmentIcons = new();
        private static string UpgradeIconDirectory => System.IO.Path.Combine(Application.streamingAssetsPath, "EquipmentIcons");

        /// <summary>업그레이드 항목의 아이콘. 파일이 없거나 못 읽으면 null(모델 그림으로 대신 그린다). 검정 선 PNG라 어두운 배경에서 보이게 흰색으로 칠한다.</summary>
        private Texture2D UpgradeIcon(UpgradeKind kind)
        {
            foreach (var entry in UpgradeIconFiles)
                if (entry.kind == kind) return EquipmentIcon(entry.file, 240);
            return null;
        }

        private Texture2D EquipmentIcon(string file, byte brightness)
        {
            if (equipmentIcons.TryGetValue(file, out Texture2D cached)) return cached;
            string path = System.IO.Path.Combine(UpgradeIconDirectory, file);
            Texture2D icon = null;
            if (System.IO.File.Exists(path))
            {
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) {
                    name = System.IO.Path.GetFileNameWithoutExtension(file),
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
                if (texture.LoadImage(System.IO.File.ReadAllBytes(path), markNonReadable: false))
                {
                    Color32[] pixels = texture.GetPixels32();
                    for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(brightness, brightness, brightness, pixels[i].a);
                    texture.SetPixels32(pixels);
                    texture.Apply(true);
                    icon = texture;
                }
                else Destroy(texture);
            }
            equipmentIcons[file] = icon;
            return icon;
        }

        private void DisposeUpgradeIcons()
        {
            foreach (Texture2D icon in equipmentIcons.Values) if (icon != null) Destroy(icon);
            if (buildingFireIcon != null) Destroy(buildingFireIcon);
            if (markDiscTexture != null) Destroy(markDiscTexture);
            if (markRingTexture != null) Destroy(markRingTexture);
            equipmentIcons.Clear();
        }

        // ── 새 장비가 놓인 기지 알림 · 강조 ──────────────────────────

        private sealed class PlacementNotice
        {
            public string Text;
            public int Station;
            public bool IsTip => Station < 0;
            /// <summary>팁 끄기와 무관하게 보이는 안내(산불 시작).</summary>
            public bool Essential;
            public bool IsHidden => IsTip && !Essential && UserSettings.Current.disableTips;
            public double VisibleUntil;
            public bool Read;
        }

        private readonly List<PlacementNotice> placementNotices = new();
        private readonly Dictionary<int, double> placementHighlights = new();
        private int unreadNotices;
        private const double PlacementHighlightSeconds = 5d;
        private const float PlacementToastHeight = 44f;
        private const float TipToastHeight = 132f;
        private const float TipArchiveHeight = 92f;

        private static int StationIndexOf(UnitManager manager, FireStation station)
        {
            for (int i = 0; i < manager.Stations.Count; i++)
                if (manager.Stations[i] == station) return i;
            return 0;
        }

        /// <summary>
        /// 새 편성이 서면 지난 편성과 비교해 새로 놓인 장비를 기지별로 한 줄씩 알린다. 소방차는 (이름 · 기지)가 지난 편성에 없으면 새로 놓인 것이고
        /// (구매 · 재배정 둘 다), 대원 · 불도저 · 항공기는 종류별 대수가 늘면 본부 몫이다(본부 말고는 둘 곳이 없다).
        /// </summary>
        private void OnFleetPlaced(UnitManager previous, UnitManager next)
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.Notifications);
            if (!ContinuousIncidentPlay) return;
            var had = new HashSet<(string, int)>();
            foreach (FireTruck truck in previous.Trucks) had.Add((truck.Name, StationIndexOf(previous, truck.StorageStation)));
            var perStation = new SortedDictionary<int, List<string>>();
            void Add(int station, string text)
            {
                if (!perStation.TryGetValue(station, out List<string> list)) perStation[station] = list = new List<string>();
                list.Add(text);
            }
            foreach (FireTruck truck in next.Trucks)
            {
                int station = StationIndexOf(next, truck.StorageStation);
                if (!had.Contains((truck.Name, station))) Add(station, truck.Name);
            }
            foreach (Aircraft craft in next.Aircraft)
            {
                if (craft.HomeStation == null) continue;
                int id = craft.HomeStation.AirStationId;
                bool wasPlaced = false;
                foreach (Aircraft old in previous.Aircraft)
                    if (old.Kind == craft.Kind && old.FleetOrdinal == craft.FleetOrdinal &&
                        old.HomeStation?.AirStationId == id) { wasPlaced = true; break; }
                if (!wasPlaced) Add(id, craft.Name);
            }
            var counts = new Dictionary<string, int>();
            foreach (Unit unit in previous.Units)
                if (unit is not FireTruck and not Aircraft { HomeStation: not null }) { string type = UnitTypeName(unit); counts.TryGetValue(type, out int n); counts[type] = n + 1; }
            var nowCounts = new Dictionary<string, int>();
            foreach (Unit unit in next.Units)
                if (unit is not FireTruck and not Aircraft { HomeStation: not null }) { string type = UnitTypeName(unit); nowCounts.TryGetValue(type, out int n); nowCounts[type] = n + 1; }
            foreach (var pair in nowCounts)
            {
                counts.TryGetValue(pair.Key, out int was);
                if (pair.Value > was) Add(0, pair.Value - was > 1 ? $"{pair.Key} {pair.Value - was}대" : pair.Key);
            }
            foreach (var pair in perStation) PublishPlacementNotice(pair.Key, pair.Value);
        }

        private void PublishPlacementNotice(int station, List<string> names)
        {
            string what = names.Count <= 2 ? string.Join(", ", names) : $"{names[0]} 외 {names.Count - 1}대";
            double now = Time.realtimeSinceStartupAsDouble;
            placementNotices.Add(new PlacementNotice
            {
                Text = $"{what} → {StationName(station)} 배치",
                Station = station,
                VisibleUntil = now + ReceiptToastSeconds,
            });
            unreadNotices++;
            placementHighlights[station] = now + PlacementHighlightSeconds;
        }

        private int VisibleNoticeCount(double now)
        {
            int count = 0;
            for (int i = placementNotices.Count - 1; i >= 0 && placementNotices[i].VisibleUntil > now; i--)
                if (!placementNotices[i].IsHidden) count++;
            return count;
        }

        private PlacementNotice VisibleNoticeAt(int slot)
        {
            for (int i = placementNotices.Count - 1; i >= 0; i--)
            {
                PlacementNotice notice = placementNotices[i];
                if (notice.IsHidden) continue;
                if (slot-- == 0) return notice;
            }
            return null;
        }

        /// <summary>알림의 위치 — 영수증 알림 아래에 쌓는다. <paramref name="slot"/>은 영수증 알림을 먼저 센 통짜 번호.</summary>
        private Rect FieldToastRect(int slot, int receiptCount)
        {
            if (slot < receiptCount) return ReceiptToastRect(slot);
            Rect last = ReceiptToastRect(0);
            float top = 48f + receiptCount * (ReceiptToastHeight + ReceiptToastGap);
            int noticeSlot = slot - receiptCount;
            for (int i = 0; i < noticeSlot; i++)
                top += (VisibleNoticeAt(i)?.IsTip == true ? TipToastHeight : PlacementToastHeight) + ReceiptToastGap;
            return new Rect(last.x, top, last.width, VisibleNoticeAt(noticeSlot)?.IsTip == true ? TipToastHeight : PlacementToastHeight);
        }

        private void OpenPlacementNotice(PlacementNotice notice)
        {
            if (!notice.Read) { notice.Read = true; unreadNotices--; }
            if (notice.IsTip)
            {
                CloseShop();
                messageArchiveOpen = true;
                return;
            }
            CloseMessageArchive();
            CloseShop();
            OpenHudStation(notice.Station, focus: true);
        }

        private bool StationHighlightedAsPlaced(int station) =>
            placementHighlights.TryGetValue(station, out double until) && until > Time.realtimeSinceStartupAsDouble;

        /// <summary>기지 강조 틀 — 연 기지는 파란 고정 틀, 새 장비가 놓인 기지는 노란 깜빡임 틀(내 소방서 타일 · 지도 이름표 공통).</summary>
        private void DrawStationHighlight(Rect rect, int station)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (openedStation == station) DrawFrame(rect, HudOpenedFrameColor, 2f);
            if (StationHighlightedAsPlaced(station))
            {
                float pulse = .55f + .45f * Mathf.PingPong(Time.realtimeSinceStartup * 2.5f, 1f);
                Color color = HudPlacedFrameColor;
                color.a = pulse;
                DrawFrame(rect, color, 3f);
            }
        }
    }
}
