using Bushfire.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Bushfire.Game;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private bool receiptDetails;
        /// <summary>
        /// 「세부 정보」 버튼이 마지막으로 그려진 자리(화면 픽셀 · 왼쪽 위 원점). 자체 검사 <c>receipt-ui</c>가 바깥 클릭 도구
        /// (<c>tools/click_receipt_ui.ps1</c>)에 넘긴다 — 펼치면 영수증이 커져 버튼이 움직이므로 상수로 적을 수 없다. 게임 동작에는 안 쓴다.
        /// </summary>
        private Rect receiptToggleScreenRect;
        private int receiptMissionIndex = -1;
        private Mission receiptMission;
        private GUIStyle receiptPaper, receiptLabel, receiptNumber, receiptSmall, receiptButton;
        private Texture2D receiptPaperTexture, receiptButtonTexture;
        private Font receiptNumberFont;
        private static readonly Color ReceiptInk = new(.12f, .12f, .12f);
        private const double ReceiptToastSeconds = 8d;
        private const float ReceiptToastHeight = 74f;
        private const float ReceiptToastGap = 4f;
        private readonly List<IncidentReceipt> incidentReceipts = new();
        /// <summary>
        /// 메시지 보관함에 남기는 영수증 수. 넘으면 가장 오래된 것부터 버린다(세션 메모리 안에서만 — 영수증은 저장하지 않는다).
        /// 2026-12-11 사용자 결정(M3 정리 판단 목록 8). 포인트는 정산(<c>FireSettlement</c>) 쪽에서 들어오므로 영수증을 버려도 안 바뀐다.
        /// </summary>
        private const int MaxArchivedReceipts = 200;
        private int selectedReceipt = -1;
        private int unreadReceipts;
        private bool messageArchiveOpen;
        private Vector2 archiveScroll;

        private sealed class IncidentReceipt
        {
            private readonly MissionScore publishedScore;
            private readonly float publishedLifetimePoints;
            private MissionScore? provisionalScore;

            /// <summary>
            /// 이 영수증의 정산. 방치 계산이 끝나기 전이면 <see cref="Pending"/>이고, 끝나면 같은 객체가 확정값을 들고 있다 —
            /// 영수증 · 보관함 항목이 따로 갱신할 것이 없다. 정산 없이 만든 영수증(검사용)은 null이다.
            /// </summary>
            public readonly FireSettlement Settlement;
            public readonly int Number, PlanCells, FirebreakCells;
            public readonly float Arrival, LossCap;
            public readonly bool Contained, FromShadow;
            public readonly string Difficulty;
            private readonly double publishedVisibleUntil;
            public bool Read;

            /// <summary>수익 계수(방치 계산)를 아직 모른다 — 획득 · 순이익 · 최종 · 누적 포인트는 「계산 중」으로 보인다.</summary>
            public bool Pending => Settlement != null && !Settlement.Confirmed;

            /// <summary>확정된 점수. 확정 전에는 읽지 말고 <see cref="DisplayScore"/>와 <see cref="Pending"/>을 쓴다.</summary>
            public MissionScore Score => Settlement != null && Settlement.Confirmed ? Settlement.Score : publishedScore;

            /// <summary>
            /// 화면에 그릴 점수. 확정 전에는 자를 판 제한으로 둔 임시 계산이다 — 자와 무관한 줄(진화 · 지출 · 감점 등)은 확정값과 같고,
            /// 자에 기대는 줄(수익 계수 · 성과 합계 · 획득 · 순이익 · 최종 · 누적)은 그리는 쪽이 「계산 중」으로 가린다.
            /// </summary>
            public MissionScore DisplayScore => Pending
                ? (provisionalScore ??= MissionScore.Finish(Settlement.Inputs, -1f))
                : Score;

            public float LifetimePoints => Settlement != null && Settlement.Confirmed ? Settlement.LifetimePointsAfter : publishedLifetimePoints;

            private double confirmedSeenAt = -1d;

            /// <summary>
            /// 알림이 보이는 마지막 실시간. 확정 전에는 계속 보이고, 확정이 늦게 왔으면 확정을 처음 본 때부터 알림 시간만큼 더 보인다.
            /// 확정 시각은 영수증이 처음 본 프레임에 적는다(메인 스레드에서만 읽힌다 — 정산은 벤치 워커에서도 일어나므로 시뮬 쪽에서 시각을 안 읽는다).
            /// </summary>
            public double VisibleUntil
            {
                get
                {
                    if (Pending) return double.PositiveInfinity;
                    if (Settlement != null && Settlement.WaitedForShadow)
                    {
                        if (confirmedSeenAt < 0d) confirmedSeenAt = Time.realtimeSinceStartupAsDouble;
                        return System.Math.Max(publishedVisibleUntil, confirmedSeenAt + ReceiptToastSeconds);
                    }
                    return publishedVisibleUntil;
                }
            }

            public IncidentReceipt(FireSimRunner game, double visibleUntil)
            {
                Mission mission = game.mission;
                Settlement = mission.LastSettlement;
                publishedScore = mission.Score;
                Number = Settlement?.Number ?? mission.MissionIndex + 1;
                PlanCells = game.config.ProtectedBandCells;
                FirebreakCells = game.grid.FirebreakCount;
                Arrival = mission.ArrivalGameMinutes;
                publishedLifetimePoints = game.profile.LifetimePoints;
                LossCap = game.config.LostPenaltyCapFraction;
                Contained = mission.Contained;
                FromShadow = mission.RevenueTimeScaleFromShadow;
                Difficulty = mission.DifficultyBreakdown;
                publishedVisibleUntil = visibleUntil;
            }
        }

        /// <summary>방치 계산(수익 계수)이 끝나기 전에 그 값에 기대는 칸에 쓰는 글.</summary>
        private const string ReceiptPendingText = "계산 중…";

        /// <summary>영수증 알림 세 줄(획득 · 지출 · 순이익)의 글. 확정 전에는 지출만 숫자다 — 지출은 수익 계수와 무관하다.</summary>
        private static (string earned, string expense, string net) ReceiptLines(IncidentReceipt entry)
        {
            if (!entry.Pending)
            {
                var amounts = new ScoreReceipt(entry.Score);
                return ("+ " + amounts.EarnedText, "− " + amounts.ExpenseText, amounts.NetText);
            }
            return (ReceiptPendingText, "− " + ReceiptPoints(entry.Settlement.Inputs.Expense), ReceiptPendingText);
        }

        private static Color? ReceiptNetColorOf(IncidentReceipt entry) =>
            entry.Pending ? (Color?)null : ReceiptNetColor(new ScoreReceipt(entry.Score));

        private void PublishIncidentReceipt()
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.Notifications);
            incidentReceipts.Add(new IncidentReceipt(this, Time.realtimeSinceStartupAsDouble + ReceiptToastSeconds));
            unreadReceipts++;
            TrimArchivedReceipts();
            if (tutorialStep != TutorialStep.None && mission.MissionIndex == 0) tutorialFirstReceipt = true;
            ObserveTutorialFire();
        }

        /// <summary>보관함을 <see cref="MaxArchivedReceipts"/>개로 줄인다 — 오래된 것부터. 안 읽음 수와 열린 영수증 번호를 같이 맞춘다.</summary>
        private void TrimArchivedReceipts()
        {
            while (incidentReceipts.Count > MaxArchivedReceipts)
            {
                if (!incidentReceipts[0].Read) unreadReceipts--;
                incidentReceipts.RemoveAt(0);
                if (selectedReceipt >= 0) selectedReceipt--;   // 0이었으면 -1 — 열린 영수증이 빠졌다
            }
        }

        private void ClearIncidentMessages()
        {
            incidentReceipts.Clear();
            placementNotices.Clear();
            placementHighlights.Clear();
            regionGuidance.Clear();
            unreadReceipts = unreadNotices = 0;
            CloseMessageArchive();
        }

        private void CloseMessageArchive()
        {
            selectedReceipt = -1;
            archiveScroll = Vector2.zero;
            messageArchiveOpen = false;
        }

        private void OpenIncidentReceipt(int index)
        {
            ClearStationCardOrders();
            IncidentReceipt entry = incidentReceipts[index];
            if (!entry.Read)
            {
                entry.Read = true;
                unreadReceipts--;
            }
            selectedReceipt = index;
            messageArchiveOpen = true;
        }

        private int VisibleReceiptCount(double now)
        {
            int count = 0;
            for (int i = incidentReceipts.Count - 1; i >= 0 && incidentReceipts[i].VisibleUntil > now; i--)
                count++;
            return count;
        }

        private Rect MessageButtonRect() => UsesFieldHud
            ? new Rect(Screen.width - 128f, 8f, 120f, 26f)
            : new Rect(Screen.width - 380f, 12f, 112f, 30f);

        private Rect ReceiptToastRect(int row)
        {
            float right = UsesFieldHud && openedStation >= 0 && !shopOpen ? HudStationRect.xMin : Screen.width;
            return new Rect(right - 312f, 48f + row * (ReceiptToastHeight + ReceiptToastGap), 300f, ReceiptToastHeight);
        }

        private Rect MessageArchiveRect()
        {
            float width = Mathf.Min(530f, Screen.width - 24f);
            float bottom = UsesFieldHud ? HudBottomHeight + 8f : 12f;
            return new Rect(Screen.width - width - 12f, 48f, width, Mathf.Max(0f, Screen.height - 48f - bottom));
        }

        private bool BlocksIncidentHudPointer(Vector2 gui)
        {
            if (!ContinuousIncidentPlay) return false;
            if (MessageButtonRect().Contains(gui)) return true;
            if (messageArchiveOpen) return MessageArchiveRect().Contains(gui);
            double now = Time.realtimeSinceStartupAsDouble;
            int receipts = VisibleReceiptCount(now);
            int visible = receipts + (UsesFieldHud ? VisibleNoticeCount(now) : 0);
            for (int i = 0; i < visible; i++)
            {
                // 그려지는 알림만 클릭을 막는다 — 그리는 쪽(DrawFieldMessages · DrawIncidentMessages)과 같은 잘림 규칙이다.
                Rect rect = FieldToastRect(i, receipts);
                if (rect.yMax > (UsesFieldHud ? HudBottomRect.yMin : Screen.height)) break;
                if (rect.Contains(gui)) return true;
            }
            return false;
        }

        private bool DrawIncidentMessages()
        {
            string label = unreadReceipts == 0 ? "메시지" : $"메시지 ({unreadReceipts})";
            if (GUI.Button(MessageButtonRect(), label))
            {
                if (messageArchiveOpen) CloseMessageArchive();
                else
                {
                    CloseShop();
                    messageArchiveOpen = true;
                }
                return true;
            }

            if (messageArchiveOpen) return DrawMessageArchive();
            if (incidentReceipts.Count == 0) return false;

            EnsureReceiptStyles();
            int visible = VisibleReceiptCount(Time.realtimeSinceStartupAsDouble);
            for (int row = 0; row < visible; row++)
            {
                Rect rect = ReceiptToastRect(row);
                if (rect.yMax > Screen.height) break;
                int index = incidentReceipts.Count - 1 - row;
                var lines = ReceiptLines(incidentReceipts[index]);
                if (GUI.Button(rect, $"획득 {lines.earned}\n지출 {lines.expense}\n순이익 {lines.net}", receiptButton))
                {
                    CloseShop();
                    OpenIncidentReceipt(index);
                    return true;
                }
            }
            return false;
        }

        private void DrawFieldMessages()
        {
            int unread = unreadReceipts + unreadNotices;
            string label = unread == 0 ? "메시지" : $"메시지 ({unread})";
            if (HudButton(MessageButtonRect(), label))
            {
                if (messageArchiveOpen) CloseMessageArchive();
                else
                {
                    ClearStationCardOrders();
                    CloseShop();
                    messageArchiveOpen = true;
                }
            }

            if (!messageArchiveOpen)
            {
                double now = Time.realtimeSinceStartupAsDouble;
                int receipts = VisibleReceiptCount(now), notices = VisibleNoticeCount(now);
                for (int slot = 0; slot < receipts + notices; slot++)
                {
                    Rect rect = FieldToastRect(slot, receipts);
                    if (rect.yMax > HudBottomRect.yMin) break;
                    if (slot < receipts)
                    {
                        int index = incidentReceipts.Count - 1 - slot;
                        var lines = ReceiptLines(incidentReceipts[index]);
                        DrawFlat(rect, HudPaperColor);
                        if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
                        {
                            CloseShop();
                            OpenIncidentReceipt(index);
                        }
                        Rect body = HudInset(rect, 5f);
                        DrawInkValue(body, 0, "획득", lines.earned);
                        DrawInkValue(body, 21f, "지출", lines.expense);
                        DrawInkValue(body, 42f, "순이익", lines.net, ReceiptNetColorOf(incidentReceipts[index]));
                    }
                    else
                    {
                        PlacementNotice notice = VisibleNoticeAt(slot - receipts);
                        HudBackground(rect);
                        DrawFrame(rect, HudPlacedFrameColor, 1f);
                        if (GUI.Button(rect, GUIContent.none, GUIStyle.none)) OpenPlacementNotice(notice);
                        if (notice.IsTip) GUI.Label(HudInset(rect, 6f), notice.Text, hudWrappedLabel);
                        else HudLabel(HudInset(rect, 6f), notice.Text);
                    }
                }
                return;
            }

            Rect panel = MessageArchiveRect();
            HudBackground(panel);
            Rect inner = HudInset(panel, 8f);
            HudLabel(new Rect(inner.x, inner.y, inner.width - 74f, HudLine), "메시지 보관함");
            if (HudButton(new Rect(inner.xMax - 68f, inner.y, 68f, HudLine), "닫기"))
            {
                CloseMessageArchive();
                return;
            }

            var details = new List<(string label, string value)>();
            if (selectedReceipt >= 0 && selectedReceipt < incidentReceipts.Count)
            {
                IncidentReceipt entry = incidentReceipts[selectedReceipt];
                var lines = ReceiptLines(entry);
                details.Add(("획득 포인트", lines.earned));
                details.Add(("지출", lines.expense));
                details.Add(("순이익", lines.net));
                if (!entry.Pending && new ScoreReceipt(entry.Score).Negative) details.Add(("보유 포인트에는 0으로 반영", null));
                DrawReceiptDetails(entry, (k, v) => details.Add((k, v)), note => details.Add((note, null)), () => { });
            }

            var view = new Rect(inner.x, inner.y + 28f, inner.width, inner.height - 28f);
            float noticeHeight = 0f;
            foreach (PlacementNotice notice in placementNotices) noticeHeight += notice.IsTip ? TipArchiveHeight : HudLine;
            var content = new Rect(0, 0, view.width - 18f,
                Mathf.Max(view.height, noticeHeight + (incidentReceipts.Count + details.Count) * HudLine));
            archiveScroll = GUI.BeginScrollView(view, archiveScroll, content);
            int clicked = -1;
            float y = 0;
            // 배치 알림 — 영수증이 아니라 현재 색(어두운 배경)을 그대로 쓴다.
            for (int i = placementNotices.Count - 1; i >= 0; i--)
            {
                PlacementNotice notice = placementNotices[i];
                if (notice.IsTip)
                {
                    Rect row = new(0f, y, content.width, TipArchiveHeight - 2f);
                    HudBackground(row);
                    if (GUI.Button(row, GUIContent.none, GUIStyle.none)) OpenPlacementNotice(notice);
                    GUI.Label(HudInset(row, 6f), (notice.Read ? "" : "● ") + notice.Text, hudWrappedLabel);
                    y += TipArchiveHeight;
                    continue;
                }
                if (HudButton(new Rect(0, y, content.width, 22f), (notice.Read ? "" : "● ") + notice.Text))
                {
                    OpenPlacementNotice(notice);
                    GUI.EndScrollView();
                    return;
                }
                y += HudLine;
            }
            // 영수증 — 흰 종이에 어두운 글자.
            for (int i = incidentReceipts.Count - 1; i >= 0; i--)
            {
                IncidentReceipt entry = incidentReceipts[i];
                float height = HudLine + (selectedReceipt == i ? details.Count * HudLine : 0f);
                DrawFlat(new Rect(0, y, content.width, height - 2f), HudPaperColor);
                if (GUI.Button(new Rect(0, y, content.width, 22f), GUIContent.none, GUIStyle.none)) clicked = i;
                HudInkLabel(new Rect(0, y, content.width, 22f), $"화재 {entry.Number} · 순이익 {ReceiptLines(entry).net}",
                    color: ReceiptNetColorOf(entry));
                y += HudLine;
                if (selectedReceipt != i) continue;
                foreach (var detail in details)
                {
                    if (detail.value == null) HudInkLabel(HudRow(content, y), detail.label);
                    else DrawInkValue(content, y, detail.label, detail.value,
                        detail.label == "순이익" ? ReceiptNetColorOf(entry) : null);
                    y += HudLine;
                }
            }
            if (incidentReceipts.Count == 0 && placementNotices.Count == 0) HudLabel(HudRow(content, 0f), "메시지가 없습니다.");
            GUI.EndScrollView();
            if (clicked == selectedReceipt && clicked >= 0) selectedReceipt = -1;
            else if (clicked >= 0) OpenIncidentReceipt(clicked);
        }

        private static Color ReceiptNetColor(ScoreReceipt amounts) => amounts.Negative ? HudNetLossColor : HudNetGainColor;

        private bool DrawMessageArchive()
        {
            EnsureReceiptStyles();
            bool close;
            int clicked = -1;
            GUILayout.BeginArea(MessageArchiveRect(), receiptPaper);
            GUILayout.BeginHorizontal();
            GUILayout.Label("메시지 보관함", receiptLabel);
            close = GUILayout.Button("닫기", receiptButton, GUILayout.Width(76f));
            GUILayout.EndHorizontal();
            archiveScroll = GUILayout.BeginScrollView(archiveScroll);
            if (incidentReceipts.Count == 0) ReceiptNote("메시지가 없습니다.");
            for (int i = incidentReceipts.Count - 1; i >= 0; i--)
            {
                IncidentReceipt entry = incidentReceipts[i];
                var lines = ReceiptLines(entry);
                if (GUILayout.Button($"화재 {entry.Number} · 순이익 {lines.net}", receiptButton))
                    clicked = i;
                if (selectedReceipt != i) continue;
                ReceiptRow("획득 포인트", lines.earned);
                ReceiptRow("지출", lines.expense);
                ReceiptRow("순이익", lines.net);
                if (!entry.Pending && new ScoreReceipt(entry.Score).Negative) ReceiptNote("보유 포인트에는 0으로 반영");
                DrawReceiptDetails(entry);
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
            if (close) CloseMessageArchive();
            else if (clicked >= 0)
            {
                if (selectedReceipt == clicked) selectedReceipt = -1;
                else OpenIncidentReceipt(clicked);
            }
            return close || clicked >= 0;
        }

        private void ResetReceipt()
        {
            receiptDetails = false;
            reportScroll = Vector2.zero;
            receiptMission = null;
            receiptMissionIndex = -1;
        }

        private void EnsureReceiptStyles()
        {
            if (receiptPaper != null) return;
            Texture2D Flat(Color color)
            {
                var texture = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
                texture.SetPixel(0, 0, color); texture.Apply();
                return texture;
            }
            receiptPaperTexture = Flat(new Color(.97f, .95f, .89f));
            receiptButtonTexture = Flat(new Color(.86f, .85f, .81f));
            receiptNumberFont = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Courier New" }, 20);
            receiptPaper = new GUIStyle { padding = new RectOffset(16, 16, 16, 16), normal = { background = receiptPaperTexture } };
            receiptLabel = new GUIStyle(GUI.skin.label) { fontSize = 18, alignment = TextAnchor.MiddleLeft, wordWrap = true, normal = { textColor = ReceiptInk } };
            receiptNumber = new GUIStyle(receiptLabel) { font = receiptNumberFont, fontSize = 20, alignment = TextAnchor.MiddleRight, wordWrap = false };
            receiptSmall = new GUIStyle(receiptLabel) { fontSize = 14, wordWrap = true };
            receiptButton = new GUIStyle(GUI.skin.button) { fontSize = 17, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(8, 8, 6, 6) };
            foreach (GUIStyleState state in new[] { receiptButton.normal, receiptButton.hover, receiptButton.active, receiptButton.focused })
            { state.background = receiptButtonTexture; state.textColor = ReceiptInk; }
        }

        private void DisposeReceipt()
        {
            if (receiptPaperTexture != null) Destroy(receiptPaperTexture);
            if (receiptButtonTexture != null) Destroy(receiptButtonTexture);
            if (receiptNumberFont != null) Destroy(receiptNumberFont);
        }

        private void ReceiptRow(string label, string value)
        {
            GUILayout.BeginHorizontal(GUILayout.MinHeight(29f));
            GUILayout.Label(label, receiptLabel, GUILayout.ExpandWidth(true));
            GUILayout.Label(value, receiptNumber, GUILayout.Width(170f));
            GUILayout.EndHorizontal();
        }

        private static string ReceiptPoints(float value) => value.ToString("N0", CultureInfo.InvariantCulture);
        private void ReceiptNote(string text) => GUILayout.Label(text, receiptSmall);

        private void ReceiptRule()
        {
            Rect line = GUILayoutUtility.GetRect(0f, 9f, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            Color previous = GUI.color;
            GUI.color = ReceiptInk;
            for (float x = line.x; x < line.xMax; x += 5f)
                GUI.DrawTexture(new Rect(x, line.y + 4f, 2f, 1f), Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private void DrawReceipt()
        {
            if (mission.Phase != MissionPhase.Report) { ResetReceipt(); return; }
            if (shopOpen) { DrawShop(); return; }
            if (!ReferenceEquals(receiptMission, mission) || receiptMissionIndex != mission.MissionIndex)
            {
                ResetReceipt(); receiptMission = mission; receiptMissionIndex = mission.MissionIndex;
            }
            EnsureReceiptStyles();
            var current = new IncidentReceipt(this, 0d);
            var lines = ReceiptLines(current);
            bool negative = !current.Pending && new ScoreReceipt(current.Score).Negative;
            float width = Mathf.Min(560f, Screen.width - 32f);
            float height = Mathf.Min(receiptDetails ? 710f : negative ? 285f : 262f, Screen.height - 40f);
            GUILayout.BeginArea(new Rect((Screen.width - width) * .5f, (Screen.height - height) * .5f, width, height), receiptPaper);
            ReceiptRow("획득 포인트", lines.earned);
            ReceiptRow("지출", lines.expense);
            ReceiptRule();
            ReceiptRow("순이익", "= " + lines.net);
            if (negative) ReceiptNote("보유 포인트에는 0으로 반영");
            ReceiptRow("보유 포인트", ReceiptPoints(profile.Points));
            GUILayout.Space(6f);
            if (GUILayout.Button(receiptDetails ? "세부 정보 ▲" : "세부 정보 ▼", receiptButton, GUILayout.Height(32f)))
            {
                receiptDetails = !receiptDetails;
                GUIUtility.ExitGUI();
            }
            if (Event.current.type == EventType.Repaint)
            {
                Rect toggle = GUILayoutUtility.GetLastRect();
                Vector2 min = GUIUtility.GUIToScreenPoint(toggle.min), max = GUIUtility.GUIToScreenPoint(toggle.max);
                receiptToggleScreenRect = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            }
            if (receiptDetails)
            {
                ReceiptRule();
                reportScroll = GUILayout.BeginScrollView(reportScroll, GUILayout.ExpandHeight(true));
                DrawReceiptDetails(current);
                float grace = mission.SecondsUntilNextFire;
                if (grace >= 0f) ReceiptNote(paused ? $"다음 화재까지 {grace:F0}초 · Space 또는 메뉴의 계속으로 재개" : $"다음 화재까지 {grace:F0}초 · 배속·일시정지 잠김");
                ReceiptNote("'다음 화재로'를 누를 때까지 발화하지 않는다.");
                GUILayout.EndScrollView();
            }
            else GUILayout.FlexibleSpace();
            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("다음 화재로", receiptButton, GUILayout.Height(36f))) StartNextFire();
            if (GUILayout.Button("상점", receiptButton, GUILayout.Height(36f), GUILayout.Width(130f)))
                OpenShop();
            if (GUILayout.Button("기지 관리", receiptButton, GUILayout.Height(36f), GUILayout.Width(130f)))
                OpenShop(manageStations: true);
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void DrawReceiptDetails(IncidentReceipt entry, System.Action<string, string> row = null,
            System.Action<string> note = null, System.Action rule = null)
        {
            row ??= ReceiptRow;
            note ??= ReceiptNote;
            rule ??= ReceiptRule;
            MissionScore s = entry.DisplayScore;
            bool pending = entry.Pending;
            note(entry.Contained ? "통제 완료" : "통제 실패 (시간 초과)");
            row($"진화한 셀 {s.SuppressedCells:N0}셀", ReceiptPoints(s.SuppressedPoints));
            row($"통제율(둘레) {s.ContainmentFraction:P0}", ReceiptPoints(s.ContainmentFractionBonus));
            note($"구제율 {s.ContainmentRatio:P0} → ×{s.ContainmentFactor:F2} (진화 {s.SuppressedCells:N0} / 손댄 {s.SuppressedCells + s.LostCells:N0})");
            row($"지켜낸 가연지 {s.ProtectedCells:N0}셀", ReceiptPoints(s.ProtectedPoints));
            note($"화선 {entry.PlanCells}셀 이내 × 기여도");
            row(entry.Arrival >= 0f ? $"도달 보너스 {entry.Arrival:F1}분" : "도달 보너스 · 미도달", ReceiptPoints(s.ArrivalBonus));
            note($"기여도 {s.ContributionGate:P0} (진화 {s.SuppressedCells:N0} + 방화선 {entry.FirebreakCells:N0}셀)");
            note(pending
                ? $"통제 시각 {s.ControlGameMinutes:F0}분 → 수익 계수 {ReceiptPendingText} (방치 그림자)"
                : $"통제 시각 {s.ControlGameMinutes:F0}분 → 수익 계수 ×{s.RevenueTimeFactor:F2} (자 {s.RevenueTimeScaleMinutes:F0}분 · {(entry.FromShadow ? "방치 그림자" : "판 제한")})" + (s.FiresControlled < s.FiresTotal ? " · 못 잡은 불이 있어 판 제한으로" : ""));
            rule();
            row("성과 합계", pending ? ReceiptPendingText : ReceiptPoints(s.RawScore));
            row("난이도 배율", "× " + s.Multiplier.ToString("F2"));
            note(entry.Difficulty);
            row($"물 사용 {s.WaterUsedLitres:N0}L", "− " + ReceiptPoints(s.WaterCost));
            row($"불도저 {s.DozerCellsCut:N0}셀 절단", "− " + ReceiptPoints(s.DozerHireCost));
            row($"항공 출격 {s.Sorties:N0}회", "− " + ReceiptPoints(s.SortieCost));
            row("화재 규모 비용", "− " + ReceiptPoints(s.ScaleCost));
            note($"상한 적용 전 {s.ScaleCostBeforeCap:N0}" + (s.ScaleCostCapped ? $" · 성과의 {entry.LossCap:P0} 상한 적용" : ""));
            rule();
            row($"대원 순직 {s.CrewDeaths:N0}명", "− " + ReceiptPoints(s.CrewDeathPenalty));
            row($"차량 소실 {s.TrucksLost:N0}대", "− " + ReceiptPoints(s.TruckLossPenalty));
            row($"마을 소실 {s.AssetLostCells:N0}셀", "− " + ReceiptPoints(s.AssetLossPenalty));
            note("마을: 지도 전체 · 상한 밖");
            row($"잃은 땅 {s.LostCells:N0}셀", "− " + ReceiptPoints(s.LostPenaltyBeforeCap));
            note("잃은 땅: 마을 제외 · 상한 밖");
            row("대원 생환", $"{s.CrewAlive:N0}/{s.CrewTotal:N0}");
            row("최종 포인트", pending ? ReceiptPendingText : ReceiptPoints(s.Total));
            row("누적 포인트", pending ? ReceiptPendingText : ReceiptPoints(entry.LifetimePoints));
        }
    }
}
