using UnityEngine;
using Bushfire.Game;

namespace Bushfire
{
    /// <summary>
    /// 2단계 왼쪽 위 「지금 할 일」 — 상황 상자(타는 불 · 끈 칸 · 마을 피해). 그 아래에 안내 패널(<see cref="GuidancePanelRect"/>)이 붙는다.
    /// 옛 성과 상자의 값 중 「진화한 셀」은 「끈 칸」으로, 「방화선」 · 「지켜낸 가연지」 · 「대원 생환」은 영수증 세부 내역에 이미 있어 여기서 뺐다
    /// (방화선 셀 수는 겨울에 쓰는 값이라 겨울 머리줄 「비화재 계절 · 방화선 N칸」으로 옮겼다).
    /// </summary>
    public partial class FireSimRunner
    {
        private float uiVillageCheckTime = -99f;
        private int uiVillageLost;

        private string UiPhaseCaption() => mission.Phase switch
        {
            MissionPhase.Standby when session != null && !session.WildfireAllowed => "건물 화재 대비 중",
            MissionPhase.Standby => $"발화 대기 {Mathf.Max(0f, mission.MinutesUntilIgnition):F1}분",
            MissionPhase.Active => ActivePhaseText(mission.ElapsedGameMinutes),
            MissionPhase.OffSeason => $"비화재 계절 · 방화선 {grid.FirebreakCount:N0}칸",
            _ => "정산",
        };

        private int UiBurningFires()
        {
            int count = 0;
            var fires = grid.Fires;
            for (int i = 0; i < fires.Count; i++)
                if (!fires[i].Controlled && !fires[i].Settled) count++;
            return mission.Phase == MissionPhase.Active ? count : 0;
        }

        private void DrawUiSituation()
        {
            Rect box = HudScoreRect;
            UiPanelBox(box);
            Rect inner = HudInset(box, 8f);
            UiLabel(new Rect(inner.x, inner.y, inner.width, 20f), UiPhaseCaption(), UiMuted);

            if (session?.Buildings != null)
            {
                // 도시 화재(1단계) — 타는 불(타는 건물 + 못 잡은 산불) · 끈 불(끈 건물) · 무너진 건물.
                var city = UiCitySituation();
                Rect cells = new(inner.x, inner.y + 22f, inner.width, inner.height - 22f);
                DrawUiSituationCell(HudColumn(cells, 0, 3), "타는 불", city.burning > 0 ? $"{city.burning}곳" : "없음",
                    city.burning > 0 ? UiRed : UiMuted);
                DrawUiSituationCell(HudColumn(cells, 1, 3), "끈 불", $"{city.extinguished:N0}", UiText);
                DrawUiSituationCell(HudColumn(cells, 2, 3), "무너진 건물", city.collapsed > 0 ? $"{city.collapsed:N0}채" : "없음",
                    city.collapsed > 0 ? UiYellow : UiMuted);
                return;
            }

            // 마을 피해는 지도를 훑는 값이라 반 초에 한 번만 센다.
            if (Time.unscaledTime - uiVillageCheckTime > .5f)
            {
                uiVillageCheckTime = Time.unscaledTime;
                grid.CountLostAssets(out uiVillageLost, out _);
            }
            int fires = UiBurningFires();
            DrawUiSituationCell(HudColumn(new Rect(inner.x, inner.y + 22f, inner.width, inner.height - 22f), 0, 3), "타는 불",
                fires > 0 ? $"{fires}곳" : "없음", fires > 0 ? UiRed : UiMuted);
            DrawUiSituationCell(HudColumn(new Rect(inner.x, inner.y + 22f, inner.width, inner.height - 22f), 1, 3), "끈 칸",
                $"{grid.SuppressedCount:N0}", UiText);
            DrawUiSituationCell(HudColumn(new Rect(inner.x, inner.y + 22f, inner.width, inner.height - 22f), 2, 3), "마을 피해",
                uiVillageLost > 0 ? $"{uiVillageLost:N0}칸" : "없음", uiVillageLost > 0 ? UiYellow : UiMuted);
        }

        private void DrawUiSituationCell(Rect cell, string label, string value, Color valueColor)
        {
            UiLabel(new Rect(cell.x, cell.y, cell.width, 20f), label, UiMuted);
            UiLabel(new Rect(cell.x, cell.y + 20f, cell.width, 30f), value, valueColor, UiFontBig);
        }
    }
}
