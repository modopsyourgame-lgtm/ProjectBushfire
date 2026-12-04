using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Bushfire.Game;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private bool receiptDetails;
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
        private int selectedReceipt = -1;
        private int unreadReceipts;
        private bool messageArchiveOpen;
        private Vector2 archiveScroll;

        private sealed class IncidentReceipt
        {
            public readonly MissionScore Score;
            public readonly int Number, PlanCells, FirebreakCells;
            public readonly float Arrival, LifetimePoints, LossCap;
            public readonly bool Contained, FromShadow;
            public readonly string Difficulty;
            public readonly double VisibleUntil;
            public bool Read;

            public IncidentReceipt(FireSimRunner game, double visibleUntil)
            {
                Mission mission = game.mission;
                Score = mission.Score;
                Number = mission.MissionIndex + 1;
                PlanCells = game.config.ProtectedBandCells;
                FirebreakCells = game.grid.FirebreakCount;
                Arrival = mission.ArrivalGameMinutes;
                LifetimePoints = game.profile.LifetimePoints;
                LossCap = game.config.LostPenaltyCapFraction;
                Contained = mission.Contained;
                FromShadow = mission.RevenueTimeScaleFromShadow;
                Difficulty = mission.DifficultyBreakdown;
                VisibleUntil = visibleUntil;
            }
        }

        private void PublishIncidentReceipt()
        {
            incidentReceipts.Add(new IncidentReceipt(this, Time.realtimeSinceStartupAsDouble + ReceiptToastSeconds));
            unreadReceipts++;
        }

        private void ClearIncidentMessages()
        {
            incidentReceipts.Clear();
            unreadReceipts = 0;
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

        private static Rect MessageButtonRect() => new(Screen.width - 380f, 12f, 112f, 30f);

        private static Rect ReceiptToastRect(int row) =>
            new(Screen.width - 312f, 48f + row * (ReceiptToastHeight + ReceiptToastGap), 300f, ReceiptToastHeight);

        private static Rect MessageArchiveRect()
        {
            float width = Mathf.Min(530f, Screen.width - 24f);
            return new Rect(Screen.width - width - 12f, 48f, width, Mathf.Max(0f, Screen.height - 60f));
        }

        private bool BlocksIncidentHudPointer(Vector2 gui)
        {
            if (!ContinuousIncidentPlay) return false;
            if (MessageButtonRect().Contains(gui)) return true;
            if (messageArchiveOpen) return MessageArchiveRect().Contains(gui);
            int visible = VisibleReceiptCount(Time.realtimeSinceStartupAsDouble);
            for (int i = 0; i < visible; i++)
                if (ReceiptToastRect(i).Contains(gui)) return true;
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
                var amounts = new ScoreReceipt(incidentReceipts[index].Score);
                if (GUI.Button(rect, $"획득 +{amounts.EarnedText}\n지출 −{amounts.ExpenseText}\n순이익 {amounts.NetText}", receiptButton))
                {
                    CloseShop();
                    OpenIncidentReceipt(index);
                    return true;
                }
            }
            return false;
        }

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
                var amounts = new ScoreReceipt(entry.Score);
                if (GUILayout.Button($"화재 {entry.Number} · 순이익 {amounts.NetText}", receiptButton))
                    clicked = i;
                if (selectedReceipt != i) continue;
                ReceiptRow("획득 포인트", "+ " + amounts.EarnedText);
                ReceiptRow("지출", "− " + amounts.ExpenseText);
                ReceiptRow("순이익", amounts.NetText);
                if (amounts.Negative) ReceiptNote("보유 포인트에는 0으로 반영");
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
            MissionScore score = mission.Score;
            var amounts = new ScoreReceipt(score);
            float width = Mathf.Min(560f, Screen.width - 32f);
            float height = Mathf.Min(receiptDetails ? 710f : amounts.Negative ? 285f : 262f, Screen.height - 40f);
            GUILayout.BeginArea(new Rect((Screen.width - width) * .5f, (Screen.height - height) * .5f, width, height), receiptPaper);
            ReceiptRow("획득 포인트", "+ " + amounts.EarnedText);
            ReceiptRow("지출", "− " + amounts.ExpenseText);
            ReceiptRule();
            ReceiptRow("순이익", "= " + amounts.NetText);
            if (amounts.Negative) ReceiptNote("보유 포인트에는 0으로 반영");
            ReceiptRow("보유 포인트", ReceiptPoints(profile.Points));
            GUILayout.Space(6f);
            if (GUILayout.Button(receiptDetails ? "세부 정보 ▲" : "세부 정보 ▼", receiptButton, GUILayout.Height(32f)))
            {
                receiptDetails = !receiptDetails;
                GUIUtility.ExitGUI();
            }
            if (receiptDetails)
            {
                ReceiptRule();
                reportScroll = GUILayout.BeginScrollView(reportScroll, GUILayout.ExpandHeight(true));
                DrawReceiptDetails(new IncidentReceipt(this, 0d));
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

        private void DrawReceiptDetails(IncidentReceipt entry)
        {
            MissionScore s = entry.Score;
            ReceiptNote(entry.Contained ? "통제 완료" : "통제 실패 (시간 초과)");
            ReceiptRow($"진화한 셀 {s.SuppressedCells:N0}셀", ReceiptPoints(s.SuppressedPoints));
            ReceiptRow($"통제율(둘레) {s.ContainmentFraction:P0}", ReceiptPoints(s.ContainmentFractionBonus));
            ReceiptNote($"구제율 {s.ContainmentRatio:P0} → ×{s.ContainmentFactor:F2} (진화 {s.SuppressedCells:N0} / 손댄 {s.SuppressedCells + s.LostCells:N0})");
            ReceiptRow($"지켜낸 가연지 {s.ProtectedCells:N0}셀", ReceiptPoints(s.ProtectedPoints));
            ReceiptNote($"화선 {entry.PlanCells}셀 이내 × 기여도");
            ReceiptRow(entry.Arrival >= 0f ? $"도달 보너스 {entry.Arrival:F1}분" : "도달 보너스 · 미도달", ReceiptPoints(s.ArrivalBonus));
            ReceiptNote($"기여도 {s.ContributionGate:P0} (진화 {s.SuppressedCells:N0} + 방화선 {entry.FirebreakCells:N0}셀)");
            ReceiptNote($"통제 시각 {s.ControlGameMinutes:F0}분 → 수익 계수 ×{s.RevenueTimeFactor:F2} (자 {s.RevenueTimeScaleMinutes:F0}분 · {(entry.FromShadow ? "방치 그림자" : "판 제한")})" + (s.FiresControlled < s.FiresTotal ? " · 못 잡은 불이 있어 판 제한으로" : ""));
            ReceiptRule();
            ReceiptRow("성과 합계", ReceiptPoints(s.RawScore));
            ReceiptRow("난이도 배율", "× " + s.Multiplier.ToString("F2"));
            ReceiptNote(entry.Difficulty);
            ReceiptRow($"물 사용 {s.WaterUsedLitres:N0}L", "− " + ReceiptPoints(s.WaterCost));
            ReceiptRow($"불도저 {s.DozerCellsCut:N0}셀 절단", "− " + ReceiptPoints(s.DozerHireCost));
            ReceiptRow($"항공 출격 {s.Sorties:N0}회", "− " + ReceiptPoints(s.SortieCost));
            ReceiptRow("화재 규모 비용", "− " + ReceiptPoints(s.ScaleCost));
            ReceiptNote($"상한 적용 전 {s.ScaleCostBeforeCap:N0}" + (s.ScaleCostCapped ? $" · 성과의 {entry.LossCap:P0} 상한 적용" : ""));
            ReceiptRule();
            ReceiptRow($"대원 순직 {s.CrewDeaths:N0}명", "− " + ReceiptPoints(s.CrewDeathPenalty));
            ReceiptRow($"차량 소실 {s.TrucksLost:N0}대", "− " + ReceiptPoints(s.TruckLossPenalty));
            ReceiptRow($"마을 소실 {s.AssetLostCells:N0}셀", "− " + ReceiptPoints(s.AssetLossPenalty));
            ReceiptNote("마을: 지도 전체 · 상한 밖");
            ReceiptRow($"잃은 땅 {s.LostCells:N0}셀", "− " + ReceiptPoints(s.LostPenaltyBeforeCap));
            ReceiptNote("잃은 땅: 마을 제외 · 상한 밖");
            ReceiptRow("대원 생환", $"{s.CrewAlive:N0}/{s.CrewTotal:N0}");
            ReceiptRow("최종 포인트", ReceiptPoints(s.Total));
            ReceiptRow("누적 포인트", ReceiptPoints(entry.LifetimePoints));
        }
    }
}
