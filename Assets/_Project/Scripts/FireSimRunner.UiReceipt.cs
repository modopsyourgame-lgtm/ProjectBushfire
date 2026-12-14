using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;

namespace Bushfire
{
    /// <summary>
    /// 7단계 정산 영수증 창 — 초록 알림(또는 알림 보관함 항목)을 누르면 가운데에 열리는 밝은 카드.
    /// 제목(「n번 불 진화 완료」) · 연차 · 계절 · 「받은 포인트」 큰 숫자 · 주요 항목 셋 · 「세부 내역 펼치기」 · 「확인」.
    /// 비동기 정산(PR #16)이 끝나기 전에는 숫자 자리에 「계산 중…」이 보이고, 확정되면 같은 객체가 값을 들고 있어 그대로 채워진다.
    /// 포인트는 이 창이 아니라 정산(<c>FireSettlement</c>) 확정 때 한 번만 반영된다 — 창을 열고 닫는 것은 포인트에 영향이 없다.
    /// 영수증 보관함 200개 상한(<see cref="MaxArchivedReceipts"/>)은 그대로다.
    ///
    /// <b>주요 항목 셋의 선택.</b> 받은 포인트는 큰 숫자가 이미 보여 주므로 나머지 세 줄은 「판에서 무슨 일이 있었나」를 고른 옛 영수증 줄이다 —
    /// 진화한 셀(<c>SuppressedCells</c>) · 마을 소실(<c>AssetLostCells</c>) · 대원 생환(<c>CrewAlive/CrewTotal</c>). 획득 · 지출 · 나머지 줄은 「세부 내역 펼치기」에 있다.
    /// </summary>
    public partial class FireSimRunner
    {
        private bool receiptFromList;
        /// <summary>「확인」 버튼이 마지막으로 그려진 자리(화면 픽셀) — 자체 검사 <c>receipt-ui</c>가 바깥 클릭 도구에 넘긴다. 게임 동작에는 안 쓴다.</summary>
        private Rect receiptConfirmScreenRect;
        private Vector2 receiptWindowScroll;

        private Rect ReceiptWindowRect()
        {
            float width = Mathf.Min(520f, UiW - 32f);
            float height = Mathf.Min(receiptDetails ? 760f : 400f, UiH - 36f);
            return new Rect((UiW - width) * .5f, (UiH - height) * .5f, width, height);
        }

        private bool ReceiptWindowOpen => UsesFieldHud && messageArchiveOpen && selectedReceipt >= 0 && selectedReceipt < incidentReceipts.Count;

        private static string ReceiptSignedPoints(IncidentReceipt entry, out Color color)
        {
            color = entry.Negative ? new Color(.85f, .12f, .10f) : new Color(.0f, .62f, .22f);
            string net = entry.Building != null ? BuildingNetText(entry.Building.Net) : new ScoreReceipt(entry.Score).NetText;
            return net.StartsWith("-") || net.StartsWith("−") || net.StartsWith("+") ? net : "+" + net;
        }

        private void CloseReceiptWindow()
        {
            selectedReceipt = -1;
            receiptDetails = false;
            receiptWindowScroll = Vector2.zero;
            if (!receiptFromList) CloseMessageArchive();
            receiptFromList = false;
        }

        private void DrawUiReceiptWindow()
        {
            IncidentReceipt entry = incidentReceipts[selectedReceipt];
            DrawFlat(new Rect(0f, 0f, UiW, UiH), new Color(0f, 0f, 0f, .6f));
            Rect window = ReceiptWindowRect();
            DrawFlat(window, HudPaperColor);
            DrawFrame(window, new Color(.75f, .74f, .70f), 1f);
            Rect inner = HudInset(window, 18f);

            UiLabel(new Rect(inner.x, inner.y, inner.width, 32f), entry.Title, HudInkColor, UiFontPoints);
            UiLabel(new Rect(inner.x, inner.y + 34f, inner.width, 22f), $"{entry.Year}년 차 {entry.SeasonName}", new Color(.38f, .38f, .38f));

            UiLabel(new Rect(inner.x, inner.y + 66f, inner.width, 22f), "받은 포인트", new Color(.38f, .38f, .38f));
            if (entry.Pending)
                UiLabel(new Rect(inner.x, inner.y + 88f, inner.width, 52f), ReceiptPendingText, new Color(.38f, .38f, .38f), 36);
            else
            {
                string points = ReceiptSignedPoints(entry, out Color color);
                UiLabel(new Rect(inner.x, inner.y + 88f, inner.width, 52f), points, color, 36);
            }
            if (entry.Negative)
                UiLabel(new Rect(inner.x, inner.y + 140f, inner.width, 20f), "보유 포인트에는 0으로 반영돼요", new Color(.38f, .38f, .38f));

            MissionScore s = entry.DisplayScore;
            float y = inner.y + 168f;
            void Key(string label, string value)
            {
                UiLabel(new Rect(inner.x, y, inner.width * .6f, 28f), label, HudInkColor, UiFontMid);
                UiLabel(new Rect(inner.x + inner.width * .4f, y, inner.width * .6f, 28f), value, HudInkColor, UiFontMid, TextAnchor.MiddleRight);
                DrawFlat(new Rect(inner.x, y + 29f, inner.width, 1f), new Color(0f, 0f, 0f, .12f));
                y += 32f;
            }
            if (entry.Building != null)
            {
                // 건물 화재 영수증의 주요 항목 셋(도시 화재 1단계) — 끈 · 지킨 · 무너진 건물.
                Key("끈 건물", $"{entry.Building.Extinguished:N0}채");
                Key("지킨 건물", $"{entry.Building.Protected:N0}채");
                Key("무너진 건물", $"{entry.Building.Collapsed:N0}채");
            }
            else
            {
                Key("진화한 셀", $"{s.SuppressedCells:N0}셀");
                Key("마을 소실", $"{s.AssetLostCells:N0}셀");
                Key("대원 생환", $"{s.CrewAlive:N0}/{s.CrewTotal:N0}");
            }

            float footerTop = inner.yMax - 40f;
            var toggle = new Rect(inner.x, footerTop, inner.width * .62f - 6f, 36f);
            var confirm = new Rect(inner.x + inner.width * .62f, footerTop, inner.width * .38f, 36f);
            if (receiptDetails)
            {
                var view = new Rect(inner.x, y + 4f, inner.width, footerTop - y - 12f);
                var lines = new List<(string label, string value)>();
                var note = new List<string>();
                DrawReceiptDetails(entry, (k, v) => lines.Add((k, v)), n => lines.Add((n, null)), () => { });
                float contentHeight = lines.Count * 24f;
                receiptWindowScroll = GUI.BeginScrollView(view, receiptWindowScroll, new Rect(0f, 0f, view.width - 18f, Mathf.Max(view.height, contentHeight)));
                float rowY = 0f;
                foreach (var line in lines)
                {
                    if (line.value == null) UiLabel(new Rect(0f, rowY, view.width - 18f, 24f), line.label, new Color(.38f, .38f, .38f));
                    else
                    {
                        UiLabel(new Rect(0f, rowY, (view.width - 18f) * .65f, 24f), line.label, HudInkColor);
                        UiLabel(new Rect((view.width - 18f) * .45f, rowY, (view.width - 18f) * .55f, 24f), line.value, HudInkColor, UiFont, TextAnchor.MiddleRight);
                    }
                    rowY += 24f;
                }
                GUI.EndScrollView();
            }

            if (selfTestMode == "receipt-ui" && Event.current.type == EventType.MouseDown)
                Debug.Log($"[영수증 검사] 마우스 누름 {Event.current.mousePosition} · 펼치기 칸 {toggle} · 확인 칸 {confirm} · 펼침 {receiptDetails}");
            if (UiButton(toggle, receiptDetails ? "세부 내역 접기" : "세부 내역 펼치기", UiButtonKind.Normal))
            {
                receiptDetails = !receiptDetails;
                receiptWindowScroll = Vector2.zero;
            }
            if (Event.current.type == EventType.Repaint) { receiptToggleScreenRect = toggle; receiptConfirmScreenRect = confirm; }
            if (UiButton(confirm, "확인", UiButtonKind.Active)) CloseReceiptWindow();
        }

        /// <summary>알림 보관함 목록(오른쪽) — 영수증과 안내가 한 줄씩. 영수증을 누르면 가운데 영수증 창이 열린다.</summary>
        private void DrawUiArchiveList()
        {
            Rect panel = MessageArchiveRect();
            UiPanelBox(panel);
            Rect inner = HudInset(panel, 10f);
            UiLabel(new Rect(inner.x, inner.y, inner.width - 84f, 30f), "알림 보관함", UiText, UiFontMid);
            if (UiButton(new Rect(inner.xMax - 76f, inner.y, 76f, 30f), "닫기")) { CloseMessageArchive(); return; }

            var view = new Rect(inner.x, inner.y + 38f, inner.width, inner.height - 38f);
            float noticeHeight = 0f;
            foreach (PlacementNotice notice in placementNotices) noticeHeight += (notice.IsTip ? TipArchiveHeight : 34f) + 4f;
            var content = new Rect(0f, 0f, view.width - 18f, Mathf.Max(view.height, noticeHeight + incidentReceipts.Count * 38f));
            archiveScroll = GUI.BeginScrollView(view, archiveScroll, content);
            float y = 0f;
            for (int i = placementNotices.Count - 1; i >= 0; i--)
            {
                PlacementNotice notice = placementNotices[i];
                float height = notice.IsTip ? TipArchiveHeight : 34f;
                var row = new Rect(0f, y, content.width, height);
                DrawFlat(row, UiCard);
                DrawFlat(new Rect(row.x, row.y, 5f, row.height), UiMuted);
                if (notice.IsTip) UiWrapped(new Rect(row.x + 12f, row.y + 4f, row.width - 18f, row.height - 8f), (notice.Read ? "" : "● ") + notice.Text, UiText);
                else UiLabel(new Rect(row.x + 12f, row.y, row.width - 18f, row.height), (notice.Read ? "" : "● ") + notice.Text, UiText);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none))
                {
                    OpenPlacementNotice(notice);
                    GUI.EndScrollView();
                    return;
                }
                y += height + 4f;
            }
            int opened = -1;
            for (int i = incidentReceipts.Count - 1; i >= 0; i--)
            {
                IncidentReceipt entry = incidentReceipts[i];
                var row = new Rect(0f, y, content.width, 34f);
                DrawFlat(row, UiCard);
                DrawFlat(new Rect(row.x, row.y, 5f, row.height), UiGreen);
                var lines = ReceiptLines(entry);
                UiLabel(new Rect(row.x + 12f, row.y, row.width * .6f, row.height), (entry.Read ? "" : "● ") + entry.ArchiveLabel, UiText);
                UiLabel(new Rect(row.x + row.width * .6f, row.y, row.width * .4f - 8f, row.height), entry.Pending ? ReceiptPendingText : lines.net,
                    entry.Pending ? UiMuted : entry.Negative ? UiRed : UiGreen, UiFont, TextAnchor.MiddleRight);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none)) opened = i;
                y += 38f;
            }
            if (incidentReceipts.Count == 0 && placementNotices.Count == 0) UiLabel(new Rect(0f, 0f, content.width, 28f), "알림이 없어요", UiMuted);
            GUI.EndScrollView();
            if (opened >= 0)
            {
                receiptFromList = true;
                OpenIncidentReceipt(opened);
            }
        }
    }
}
