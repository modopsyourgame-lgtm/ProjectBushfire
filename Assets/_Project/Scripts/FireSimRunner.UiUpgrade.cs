using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire
{
    /// <summary>
    /// 2026-12-12 업그레이드 창 — 상점에서 「훈련 · 강화」 탭을 떼어 낸 가운데 큰 창(상점과 같은 크기 · 모양). 탭 둘: 「장비 훈련」(장비 한 대씩) / 「전체 강화」(한 번 사면 모든 장비).
    /// 창을 여닫는 동작은 상점과 같은 <c>shopOpen</c> 상태를 쓴다(시간 잠금 · 지도 클릭 막기 · Esc 닫기가 그대로 걸린다) — <see cref="upgradeWindow"/>가 참이면 상점 대신 이 창을 그린다.
    ///
    /// <b>효과 문구는 코드에서 배율이 실제로 걸리는 곳</b>을 찾아 쓴다(문구만 바꾼 것 — 규칙 · 수치 · 가격은 그대로):
    /// 훈련 배율(<see cref="Unit.TrainingWorkMultiplier"/>) — 소방차: 직접 살수 유량(<c>FireTruck.SprayAt</c>의 비예방 살수) = 「불 끄는 속도」 ·
    /// 대원: 칸 하나 파는 시간(<c>CrewSquad.DigSecondsOf</c> — 방화선과 계획 소각이 같이 쓴다) · 불도저: 굴착 시간(<c>Bulldozer.DigSecondsOf</c>) = 「방화선 만드는 속도」.
    /// 항공기는 훈련 대상이 아니다(<c>GameSession.TryGetTrainingKey</c>가 소방차 · 대원 · 불도저만 받는다).
    /// </summary>
    public partial class FireSimRunner
    {
        private bool upgradeWindow;
        private int upgradeTab;                         // 0 = 장비 훈련 · 1 = 전체 강화
        private readonly HashSet<Unit> upgradeFocus = new();

        private static readonly string[] UiUpgradeTabNames = { "장비 훈련", "전체 강화" };
        private const float UiUpgradeRowHeight = 64f;

        // ── 열기 · 닫기 ────────────────────────────────────────────

        private void ToggleUpgradeWindow()
        {
            if (shopOpen && upgradeWindow) CloseShop();
            else OpenUpgradeWindow(upgradeTab);
        }

        /// <summary>업그레이드 창을 연다(상점이 열려 있으면 그 자리에서 창만 바꾼다). <paramref name="focus"/>가 있으면 그 장비 줄을 강조하고 보이는 자리로 내린다.</summary>
        private void OpenUpgradeWindow(int tab, IReadOnlyList<Unit> focus = null)
        {
            if (!shopOpen) OpenShop();
            upgradeWindow = true;
            upgradeTab = Mathf.Clamp(tab, 0, 1);
            upgradeFocus.Clear();
            uiShopScroll = Vector2.zero;
            if (focus != null)
            {
                float y = 0f;
                bool first = true;
                foreach (Unit unit in UiTrainableUnits())
                {
                    if (System.Linq.Enumerable.Contains(focus, unit))
                    {
                        upgradeFocus.Add(unit);
                        if (first) { uiShopScroll = new Vector2(0f, Mathf.Max(0f, y - UiUpgradeRowHeight)); first = false; }
                    }
                    y += UiUpgradeRowHeight;
                }
            }
            shopMessage = "";
            AdvanceWinterTutorial(WinterTutorialStep.Headquarters);   // 첫 겨울 안내: 「업그레이드」 버튼을 눌렀다 → 다음은 「훈련」
        }

        // ── 훈련 대상 · 지금 훈련할 수 있나 ─────────────────────────

        private List<Unit> UiTrainableUnits()
        {
            var units = new List<Unit>();
            foreach (FireTruck truck in unitManager.Trucks) units.Add(truck);
            foreach (CrewSquad crew in unitManager.Crews) units.Add(crew);
            foreach (Bulldozer dozer in unitManager.Dozers) units.Add(dozer);
            return units;
        }

        private bool CanTrainNow(Unit unit)
        {
            if (!InWinter || unit.Lost || unit.IsTraining) return false;
            int level = session.TrainingOf(unit).level;
            return level < config.WinterTrainingLevelLimit &&
                   profile.Points >= config.WinterTrainingCost(level) &&
                   mission.Season.RemainingGameMinutes >= config.WinterTrainingGameMinutes;
        }

        /// <summary>위쪽 바 「업그레이드」 버튼의 노란 점 — 겨울이고 포인트가 되고 훈련할 수 있는 장비가 하나라도 있다.</summary>
        private bool TrainableNow()
        {
            if (!InWinter) return false;
            foreach (Unit unit in unitManager.Trucks) if (CanTrainNow(unit)) return true;
            foreach (Unit unit in unitManager.Crews) if (CanTrainNow(unit)) return true;
            foreach (Unit unit in unitManager.Dozers) if (CanTrainNow(unit)) return true;
            return false;
        }

        // ── 효과 문구 ──────────────────────────────────────────────

        /// <summary>훈련 배율이 이 장비에서 실제로 빨라지게 하는 일(이름).</summary>
        internal static string UiTrainingEffectName(Unit unit) => unit switch
        {
            FireTruck => "불 끄는 속도",
            CrewSquad => "방화선 · 계획 소각 속도",
            Bulldozer => "방화선 만드는 속도",
            _ => "작업 속도",
        };

        /// <summary>배율 <paramref name="multiplier"/>일 때 「10분 걸리던 일」이 걸리는 분(반올림).</summary>
        internal static int UiMinutesFor10(float multiplier) => Mathf.Max(1, Mathf.RoundToInt(10f / Mathf.Max(.01f, multiplier)));

        internal static string UiPercent(float bonus) => $"+{Mathf.RoundToInt(bonus * 100f)}%";

        private static string UiExample(string work, float multiplier) => $"10분 걸리던 {work} 약 {UiMinutesFor10(multiplier)}분에";

        /// <summary>둘째 줄(작은 회색 글씨) 「10분 걸리던 일을 약 9분에」의 「일」 — 효과 이름과 짝이다.</summary>
        private static string UiTrainingWorkWord(Unit unit) => unit switch
        {
            FireTruck => "일을",
            CrewSquad => "방화선을",
            Bulldozer => "방화선을",
            _ => "일을",
        };

        // ── 창 ─────────────────────────────────────────────────────

        private void DrawUiUpgradeWindow()
        {
            session.SyncShopYear();
            DrawFlat(new Rect(0f, 0f, UiW, UiH), new Color(0f, 0f, 0f, .66f));
            Rect window = UiShopRect();
            DrawFlat(window, UiPanelSolid);
            DrawFrame(window, UiLine, 1f);
            Rect inner = HudInset(window, 16f);

            UiLabel(new Rect(inner.x, inner.y, 150f, 34f), "업그레이드", UiText, UiFontPoints);
            UiLabel(new Rect(inner.x + 156f, inner.y + 4f, inner.width - 480f, 28f),
                upgradeTab == 0 ? "장비 한 대씩 더 빠르게" : "한 번 사면 모든 장비에", UiMuted, UiFontMid);
            var close = new Rect(inner.xMax - 84f, inner.y, 84f, 34f);
            if (UiButton(close, "닫기", tooltip: "Esc")) { CloseShop(); return; }
            UiLabel(new Rect(close.x - 250f, inner.y, 70f, 34f), "내 포인트", UiMuted, UiFont, TextAnchor.MiddleRight);
            UiLabel(new Rect(close.x - 176f, inner.y, 168f, 34f), $"{profile.Points:N0}", UiGreen, UiFontPoints, TextAnchor.MiddleRight);

            float tabWidth = Mathf.Min(170f, (inner.width - 12f) / 2f);
            for (int i = 0; i < UiUpgradeTabNames.Length; i++)
            {
                var rect = new Rect(inner.x + i * (tabWidth + 4f), inner.y + 44f, tabWidth, 38f);
                bool selected = upgradeTab == i;
                if (UiButton(rect, UiUpgradeTabNames[i], selected ? UiButtonKind.Active : UiButtonKind.Normal, size: UiFontMid))
                {
                    upgradeTab = i;
                    uiShopScroll = Vector2.zero;
                    upgradeFocus.Clear();
                }
                if (selected) DrawFlat(new Rect(rect.x, rect.yMax - 3f, rect.width, 3f), UiBlue);
            }

            var content = new Rect(inner.x, inner.y + 92f, inner.width, inner.height - 92f - 26f);
            if (upgradeTab == 0) DrawUiTrainingTab(content);
            else DrawUiGlobalUpgradeTab(content);

            var status = new Rect(inner.x, inner.yMax - 22f, inner.width, 22f);
            UiLabel(new Rect(status.x, status.y, status.width * .5f, status.height), shopMessage, UiYellow);
            if (Time.unscaledTime < toastUntil && !string.IsNullOrEmpty(toastText))
                UiLabel(new Rect(status.x + status.width * .5f, status.y, status.width * .5f, status.height), toastText,
                    toastError ? UiRed : UiText, UiFont, TextAnchor.MiddleRight);
        }

        // ── 표 공통 ────────────────────────────────────────────────

        private void DrawUiNoticeBar(Rect rect, string text, bool caution)
        {
            DrawFlat(rect, caution ? new Color(.30f, .24f, .04f, 1f) : new Color(1f, 1f, 1f, .07f));
            DrawFrame(rect, caution ? UiYellow : UiLine, 1f);
            EnsureHudStyles();
            bool oneLine = UiStyle(UiFont).CalcSize(new GUIContent(text)).x <= rect.width - 24f;
            if (oneLine) UiLabel(new Rect(rect.x + 10f, rect.y, rect.width - 20f, rect.height), text, caution ? UiYellow : UiText);
            else UiWrapped(new Rect(rect.x + 10f, rect.y + 4f, rect.width - 20f, rect.height - 8f), text, caution ? UiYellow : UiText, UiFont);
        }

        private static (Rect name, Rect level, Rect effect, Rect cost, Rect button) UiTableColumns(Rect row)
        {
            float w = row.width;
            return (new Rect(row.x + 4f, row.y, w * .20f - 8f, row.height), new Rect(row.x + w * .20f, row.y, w * .15f, row.height),
                new Rect(row.x + w * .35f, row.y, w * .39f, row.height), new Rect(row.x + w * .74f, row.y, w * .11f, row.height),
                new Rect(row.x + w * .85f, row.y + (row.height - 36f) * .5f, w * .15f - 4f, 36f));
        }

        private void DrawUiTableHeader(ref float y, float width, string a, string b, string c, string d)
        {
            var row = new Rect(0f, y, width, 28f);
            var cols = UiTableColumns(row);
            UiLabel(cols.name, a, UiMuted);
            UiLabel(cols.level, b, UiMuted);
            UiLabel(cols.effect, c, UiMuted);
            UiLabel(cols.cost, d, UiMuted);
            DrawFlat(new Rect(0f, y + 27f, width, 1f), UiLine);
            y += 28f;
        }

        private void DrawUiDots(Rect rect, int filled, int total)
        {
            float size = 14f, gap = 5f;
            for (int i = 0; i < total; i++)
                UiDot(new Rect(rect.x + i * (size + gap), rect.y + (rect.height - size) * .5f, size, size), i < filled ? UiBlue : UiMuted, i < filled);
            UiLabel(new Rect(rect.x + total * (size + gap) + 4f, rect.y, 70f, rect.height), $"{filled} / {total}", UiText);
        }

        /// <summary>효과 두 줄 — 첫 줄 「이름 지금 → 다음」(지금은 흰색, 다음은 초록), 둘째 줄 작은 회색 예시.</summary>
        private void DrawUiEffectLines(Rect rect, string label, string now, string next, string example)
        {
            EnsureHudStyles();
            var line1 = new Rect(rect.x, rect.y + 8f, rect.width, 24f);
            string head = next != null ? $"{label} {now} →" : $"{label} {now}";
            float headWidth = UiStyle(UiFont).CalcSize(new GUIContent(head)).x + 6f;
            if (next != null && headWidth < rect.width)
            {
                UiLabel(new Rect(line1.x, line1.y, headWidth, line1.height), head, UiText);
                UiLabel(new Rect(line1.x + headWidth, line1.y, rect.width - headWidth, line1.height), next, UiGreen);
            }
            else UiLabel(line1, next != null ? $"{label} {now} → {next}" : head, UiText);
            if (!string.IsNullOrEmpty(example))
                UiLabel(new Rect(rect.x, rect.y + 34f, rect.width, 22f), example, UiMuted, 13);
        }

        private void DrawUiReasonBox(Rect rect, string text, Color color)
        {
            DrawFlat(rect, color == UiYellow ? new Color(.30f, .24f, .04f, 1f) : new Color(1f, 1f, 1f, .06f));
            DrawFrame(rect, color, 1f);
            UiLabel(rect, text, color, UiFont, TextAnchor.MiddleCenter);
        }

        // ── 장비 훈련 탭 ───────────────────────────────────────────

        private void DrawUiTrainingTab(Rect area)
        {
            DrawUiNoticeBar(new Rect(area.x, area.y, area.width, 46f),
                $"훈련하면 그 장비 한 대가 더 빨라져요. 겨울에만 할 수 있고, 훈련하는 동안({config.WinterTrainingGameMinutes:F0}게임분) 그 장비는 쓸 수 없어요.", caution: true);

            var view = new Rect(area.x, area.y + 54f, area.width, area.height - 54f);
            float width = view.width - 18f;
            List<Unit> units = UiTrainableUnits();
            float contentHeight = 28f + units.Count * UiUpgradeRowHeight + 20f;
            uiShopScroll = GUI.BeginScrollView(view, uiShopScroll, new Rect(0f, 0f, width, Mathf.Max(view.height, contentHeight)));
            float y = 0f;
            DrawUiTableHeader(ref y, width, "장비", "단계", "효과 (지금 → 다음)", "비용");
            bool registeredTraining = false;
            foreach (Unit unit in units)
            {
                DrawUiTrainingRow(new Rect(0f, y, width, UiUpgradeRowHeight), unit, ref registeredTraining, view);
                y += UiUpgradeRowHeight;
            }
            if (units.Count == 0) UiLabel(new Rect(0f, y, width, UiUpgradeRowHeight), "훈련할 수 있는 장비가 없어요", UiMuted);
            GUI.EndScrollView();
        }

        private void DrawUiTrainingRow(Rect row, Unit unit, ref bool registered, Rect view)
        {
            var cols = UiTableColumns(row);
            if (upgradeFocus.Contains(unit))
            {
                DrawFlat(row, new Color(.38f, .70f, 1f, .10f));
                DrawFrame(row, UiBlue, 2f);
            }
            DrawFlat(new Rect(row.x, row.yMax - 1f, row.width, 1f), new Color(1f, 1f, 1f, .08f));
            var (level, remaining) = session.TrainingOf(unit);
            int limit = config.WinterTrainingLevelLimit;
            float bonus = config.TrainingWorkBonusPerLevel;
            UiLabel(cols.name, unit.Name, UiText, UiFontMid);
            DrawUiDots(cols.level, level, limit);

            string label = UiTrainingEffectName(unit), work = UiTrainingWorkWord(unit);
            float nowMultiplier = 1f + level * bonus, nextMultiplier = 1f + (level + 1) * bonus;
            if (level < limit)
                DrawUiEffectLines(cols.effect, label, UiPercent(level * bonus), UiPercent((level + 1) * bonus), UiExample(work, nextMultiplier));
            else
                DrawUiEffectLines(cols.effect, label, UiPercent(level * bonus) + " (최고 단계)", null, UiExample(work, nowMultiplier));

            int cost = level < limit ? config.WinterTrainingCost(level) : 0;
            UiLabel(cols.cost, unit.IsTraining ? $"남은 {Mathf.CeilToInt(remaining)}분" : level < limit ? $"{cost:N0}점" : "—", UiText);
            string reason = null;
            Color reasonColor = UiMuted;
            if (unit.Lost) reason = "소실";
            else if (unit.IsTraining) { reason = "훈련 중"; reasonColor = UiYellow; }
            else if (level >= limit) reason = "최고 단계";
            else if (!InWinter) reason = "겨울에만 가능";
            else if (mission.Season.RemainingGameMinutes < config.WinterTrainingGameMinutes) reason = "겨울이 모자라요";
            else if (profile.Points < cost) reason = $"{cost - profile.Points:N0}점 모자라요";
            if (reason != null) { DrawUiReasonBox(cols.button, reason, reasonColor); return; }
            if (!registered)
            {
                registered = true;
                Rect visible = new(view.x + cols.button.x, view.y + cols.button.y - uiShopScroll.y, cols.button.width, cols.button.height);
                if (visible.yMin >= view.yMin && visible.yMax <= view.yMax) RegisterGuidanceTarget(GuidanceTarget.Training, visible);
            }
            if (UiButton(cols.button, "훈련", UiButtonKind.Emphasis)) TryTrainFromStation(unit);
        }

        // ── 전체 강화 탭 ───────────────────────────────────────────

        /// <summary>전체 강화 한 줄의 문구 — 어느 장비에 걸리는지(코드에서 확인한 것) · 효과 이름 · 지금 → 다음 · 둘째 줄 예시.</summary>
        private (string target, string label, string now, string next, string example) UiUpgradeLines(ShopItem item)
        {
            int level = profile.LevelOf(item.kind);
            float e = item.effectPerLevel;
            switch (item.kind)
            {
                case UpgradeKind.TankCapacity:
                {
                    float now = config.TruckWaterCapacity + profile.WaterCapacityBonus;
                    return ("소방차", "물탱크", $"{now:N0}L", $"{now + e:N0}L", "한 번에 더 많이 싣고, 급수하러 가는 횟수가 줄어요");
                }
                case UpgradeKind.SprayRate:
                    return ("소방차", "물 뿌리는 속도", UiPercent(level * e), UiPercent((level + 1) * e), UiExample("살수를", 1f + (level + 1) * e));
                case UpgradeKind.MoveSpeed:
                    return ("소방차 · 대원 · 불도저", "이동 속도", UiPercent(level * e), UiPercent((level + 1) * e), UiExample("이동을", 1f + (level + 1) * e));
                case UpgradeKind.FirebreakSpeed:
                    return ("대원 · 불도저", "방화선 만드는 속도", UiPercent(level * e), UiPercent((level + 1) * e), UiExample("방화선을", 1f + (level + 1) * e));
                default:
                    return ("", item.displayName, profile.CurrentEffectText(item.kind, config), null, "");
            }
        }

        private void DrawUiGlobalUpgradeTab(Rect area)
        {
            DrawUiNoticeBar(new Rect(area.x, area.y, area.width, 36f), "한 번 사면 모든 장비에 적용돼요.", caution: false);
            var view = new Rect(area.x, area.y + 44f, area.width, area.height - 44f);
            float width = view.width - 18f;
            var upgrades = new List<ShopItem>();
            foreach (ShopItem item in session.Catalog.Items)
                if (item != null && item.maxLevel > 0 && TabFor(item.kind) == EquipmentTab.Upgrades) upgrades.Add(item);
            float contentHeight = 28f + upgrades.Count * UiUpgradeRowHeight + 20f;
            uiShopScroll = GUI.BeginScrollView(view, uiShopScroll, new Rect(0f, 0f, width, Mathf.Max(view.height, contentHeight)));
            float y = 0f;
            DrawUiTableHeader(ref y, width, "강화", "단계", "효과 (지금 → 다음)", "비용");
            foreach (ShopItem item in upgrades)
            {
                DrawUiUpgradeRow(new Rect(0f, y, width, UiUpgradeRowHeight), item);
                y += UiUpgradeRowHeight;
            }
            GUI.EndScrollView();
        }

        private void DrawUiUpgradeRow(Rect row, ShopItem item)
        {
            var cols = UiTableColumns(row);
            DrawFlat(new Rect(row.x, row.yMax - 1f, row.width, 1f), new Color(1f, 1f, 1f, .08f));
            int level = profile.LevelOf(item.kind);
            var lines = UiUpgradeLines(item);
            // 이름 칸 — 이름 한 줄 + 어느 장비에 걸리는지(작은 회색)
            UiLabel(new Rect(cols.name.x, cols.name.y + 8f, cols.name.width, 24f), item.displayName, UiText, UiFontMid);
            if (!string.IsNullOrEmpty(lines.target))
                UiLabel(new Rect(cols.name.x, cols.name.y + 34f, cols.name.width, 22f), "적용: " + lines.target, UiMuted, 13);
            DrawUiDots(cols.level, level, item.maxLevel);
            bool maxed = level >= item.maxLevel;
            if (!maxed && lines.next != null) DrawUiEffectLines(cols.effect, lines.label, lines.now, lines.next, lines.example);
            else DrawUiEffectLines(cols.effect, lines.label, lines.now + (maxed ? " (최고 단계)" : ""), null, "");
            int price = profile.PriceOf(item.kind);
            UiLabel(cols.cost, maxed || price < 0 ? "—" : $"{price:N0}점", UiText);
            string reason = UiShopReason(item);
            if (reason != null) DrawUiReasonBox(cols.button, reason == "최대 단계예요" ? "최고 단계" : reason, UiMuted);
            else if (UiButton(cols.button, "사기", UiButtonKind.Emphasis)) BuyItem(item);
        }
    }
}
