using System;
using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire
{
    /// <summary>
    /// 5 · 6단계 상점 — 가운데 큰 창(지도는 어둡게). 탭 넷: 장비 / 시설 / 기지 인수 / 훈련·강화. 사고 난 뒤 흐름(<see cref="BuyItem"/> · 기지 인수 · 시설 설치)은 옛 상점과 같은 함수를 부른다.
    /// 옛 다섯 탭(지상 장비 · 항공 · 업그레이드 · 기지 · 시설)은 <c>EquipmentTab</c> 값 그대로 두고 화면 탭에만 이렇게 묶는다 —
    /// 장비 = Ground + Air · 시설 = Facilities · 기지 인수 = Stations · 훈련·강화 = Upgrades(+ 소방서 장비별 훈련 표).
    /// 살 수 없는 카드는 버튼 자리에 노란 상자로 <b>실제 규칙의 거부 사유</b>를 적는다(<see cref="UiShopReason"/>).
    /// </summary>
    public partial class FireSimRunner
    {
        private Vector2 uiShopScroll;
        private bool uiShopWasOpen;

        private static readonly string[] UiShopTabNames = { "장비", "시설", "기지 인수", "훈련 · 강화" };

        private static int UiShopTabOf(EquipmentTab tab) => tab switch
        {
            EquipmentTab.Ground or EquipmentTab.Air => 0,
            EquipmentTab.Facilities => 1,
            EquipmentTab.Stations => 2,
            _ => 3,
        };

        private static EquipmentTab UiShopTabValue(int index) => index switch
        {
            0 => EquipmentTab.Ground,
            1 => EquipmentTab.Facilities,
            2 => EquipmentTab.Stations,
            _ => EquipmentTab.Upgrades,
        };

        private Rect UiShopRect()
        {
            // 위쪽 바 아래에서 시작한다 — 안 그러면 작은 화면(1280×720)에서 창의 「닫기」가 위쪽 바의 「알림」 버튼과 겹쳐 눌린다.
            // 안내 패널이 보이는 동안(첫 겨울 안내가 상점 탭을 가리킨다)은 패널 오른쪽으로 비킨다 — 안내가 상점 창 위에 겹쳐 그려지지 않게.
            float left = (UiW - Mathf.Min(1180f, UiW - 40f)) * .5f;
            if (GuidanceVisible) left = Mathf.Max(left, HudScoreRect.x + GuidancePanelWidth + 10f);
            float width = Mathf.Min(1180f, UiW - left - 20f);
            float top = HudTopHeight + 8f;
            float available = UiH - top - 12f;
            float height = Mathf.Min(780f, available);
            return new Rect(left, top + (available - height) * .5f, width, height);
        }

        private string UiShopHelp(int tab) => tab switch
        {
            0 => "사면 고른 기지에 배치돼요",
            1 => "사면 지도를 눌러 설치해요",
            2 => "지도에 있는 시설을 인수해요",
            _ => $"{mission.Season.Year}년 차 {mission.Season.Name}",
        };

        // ── 창 ─────────────────────────────────────────────────────

        private void DrawUiShop()
        {
            session.SyncShopYear();
            DrawFlat(new Rect(0f, 0f, UiW, UiH), new Color(0f, 0f, 0f, .66f));
            Rect window = UiShopRect();
            DrawFlat(window, UiPanelSolid);
            DrawFrame(window, UiLine, 1f);
            Rect inner = HudInset(window, 16f);
            int tab = UiShopTabOf(equipmentTab);

            UiLabel(new Rect(inner.x, inner.y, 90f, 34f), "상점", UiText, UiFontPoints);
            UiLabel(new Rect(inner.x + 92f, inner.y + 4f, inner.width - 420f, 28f), UiShopHelp(tab), UiMuted, UiFontMid);
            var close = new Rect(inner.xMax - 84f, inner.y, 84f, 34f);
            if (UiButton(close, "닫기", tooltip: "Esc")) { CloseShop(); return; }
            UiLabel(new Rect(close.x - 250f, inner.y, 70f, 34f), "내 포인트", UiMuted, UiFont, TextAnchor.MiddleRight);
            UiLabel(new Rect(close.x - 176f, inner.y, 168f, 34f), $"{profile.Points:N0}", UiGreen, UiFontPoints, TextAnchor.MiddleRight);

            float tabWidth = Mathf.Min(170f, (inner.width - 12f) / 4f);
            for (int i = 0; i < UiShopTabNames.Length; i++)
            {
                var rect = new Rect(inner.x + i * (tabWidth + 4f), inner.y + 44f, tabWidth, 38f);
                if (i == 1) RegisterGuidanceTarget(GuidanceTarget.Facilities, rect);
                bool selected = tab == i;
                if (UiButton(rect, UiShopTabNames[i], selected ? UiButtonKind.Active : UiButtonKind.Normal, size: UiFontMid))
                {
                    equipmentTab = UiShopTabValue(i);
                    uiShopScroll = Vector2.zero;
                    shopMessage = "";
                    if (i == 1) AdvanceWinterTutorial(WinterTutorialStep.FacilitiesTab);
                }
                if (selected) DrawFlat(new Rect(rect.x, rect.yMax - 3f, rect.width, 3f), UiBlue);
            }

            var content = new Rect(inner.x, inner.y + 92f, inner.width, inner.height - 92f - 26f);
            if (tab == 3) DrawUiTrainingTab(content);
            else DrawUiShopCards(content, tab);

            var status = new Rect(inner.x, inner.yMax - 22f, inner.width, 22f);
            UiLabel(new Rect(status.x, status.y, status.width * .5f, status.height), shopMessage, UiYellow);
            if (Time.unscaledTime < toastUntil && !string.IsNullOrEmpty(toastText))
                UiLabel(new Rect(status.x + status.width * .5f, status.y, status.width * .5f, status.height), toastText,
                    toastError ? UiRed : UiText, UiFont, TextAnchor.MiddleRight);
        }

        // ── 카드 ───────────────────────────────────────────────────

        private sealed class UiShopCard
        {
            public string Title, Description, FullDescription, Badge, Quantity;
            public UpgradeKind ImageKind;
            public bool NoImage;
            public float[] Bars;                       // 물 양 · 속도 · 불 끄는 힘 (0~1) — 장비만
            public string[] BarValues;
            public int Price = -1;
            public string ButtonLabel = "사기";
            public Action Action;
            public string Reason;                      // 있으면 버튼 자리에 노란 상자
            public bool ReasonIsInfo;                  // 「인수 완료」처럼 막힌 게 아니라 끝난 상태 — 회색
            public Action ReasonAction;                // 거부 사유여도 눌러야 하는 경우(첫 항공기 구매 안내)
            public string SecondaryLabel;
            public Action Secondary;
            public VillageFacilityKind? Facility;
        }

        private static string UiFirstSentence(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string trimmed = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            int stop = trimmed.IndexOf(". ", StringComparison.Ordinal);
            return stop > 0 ? trimmed.Substring(0, stop + 1) : trimmed;
        }

        private string UiPlaceBadge(UpgradeKind kind)
        {
            if (!PlayerProfile.IsAircraftItem(kind)) return "본부 · 소방서";
            return PlayerProfile.RequiredFacility(PlayerProfile.AircraftKindFor(kind)) == UpgradeKind.HelipadStation ? "헬기장" : "활주로";
        }

        private (float water, float speed, float power) UiEquipmentPower(UpgradeKind kind)
        {
            float scale = config.EffectiveUnitSpeedScale;
            float moderate = Mathf.Max(1f, config.SuppressionWaterFor(FireIntensityGrade.Moderate));
            switch (kind)
            {
                case UpgradeKind.ExtraTruck:
                {
                    float water = config.TruckWaterCapacity + profile.WaterCapacityBonus;
                    return (water, SpeedKmh(config.TruckSpeedCellsPerSecond * profile.MoveSpeedMultiplier * scale), water / moderate);
                }
                case UpgradeKind.ExtraCrew: return (0f, SpeedKmh(config.CrewSpeedCellsPerSecond * profile.MoveSpeedMultiplier * scale), 0f);
                case UpgradeKind.ExtraDozer: return (0f, SpeedKmh(config.DozerSpeedCellsPerSecond * scale), 0f);
            }
            if (!PlayerProfile.IsAircraftItem(kind)) return default;
            AircraftKind type = PlayerProfile.AircraftKindFor(kind);
            float load = type switch
            {
                AircraftKind.LightHeli => config.LightHeliWater,
                AircraftKind.MediumHeli => config.MediumHeliWater,
                AircraftKind.Seat => config.SeatRetardant,
                AircraftKind.Lat => config.LatWater,
                _ => config.ScooperWater,
            };
            return (load, SpeedKmh(config.AircraftSpeedFor(type) * scale), type == AircraftKind.Seat ? 0f : load / moderate);
        }

        private string AircraftPurchaseRefusal(ShopItem item)
        {
            if (!session.UsesAirBases || !PlayerProfile.IsAircraftItem(item.kind)) return null;
            AircraftKind kind = PlayerProfile.AircraftKindFor(item.kind);
            UpgradeKind facility = PlayerProfile.RequiredFacility(kind);
            bool has = false, space = false;
            foreach (FireStation site in session.AirSites)
            {
                if (!profile.StationAcceptsAircraft(site.AirStationId, kind)) continue;
                has = true;
                if (profile.AircraftAtStation(site.AirStationId) < profile.AirStationCapacity(facility)) space = true;
            }
            string name = facility == UpgradeKind.HelipadStation ? "헬기장" : "활주로";
            if (!has) return facility == UpgradeKind.HelipadStation ? "헬기장이 필요해요" : "활주로가 필요해요";
            return space ? null : $"{name}에 빈자리가 없어요";
        }

        /// <summary>살 수 없는 이유 — 지금 규칙의 거부 사유 그대로(없으면 null = 살 수 있다).</summary>
        private string UiShopReason(ShopItem item)
        {
            if (profile.CurrentYear < item.unlockYear) return $"{item.unlockYear}년 차에 열려요";
            int price = profile.PriceOf(item.kind);
            if (price < 0) return PlayerProfile.IsAircraftItem(item.kind) || item.kind is UpgradeKind.ExtraTruck or UpgradeKind.ExtraCrew
                or UpgradeKind.ExtraDozer ? "최대 개수예요" : "최대 단계예요";
            string aircraft = AircraftPurchaseRefusal(item);
            if (aircraft != null) return aircraft;
            return price > profile.Points ? $"{price - profile.Points:N0}점 모자라요" : null;
        }

        private List<UiShopCard> BuildUiEquipmentCards()
        {
            var cards = new List<UiShopCard>();
            var items = new List<ShopItem>();
            foreach (ShopItem item in session.Catalog.Items)
                if (item != null && item.maxLevel > 0 && TabFor(item.kind) is EquipmentTab.Ground or EquipmentTab.Air) items.Add(item);
            float maxWater = 1f, maxSpeed = 1f, maxPower = 1f;
            foreach (ShopItem item in items)
            {
                var p = UiEquipmentPower(item.kind);
                maxWater = Mathf.Max(maxWater, p.water);
                maxSpeed = Mathf.Max(maxSpeed, p.speed);
                maxPower = Mathf.Max(maxPower, p.power);
            }
            foreach (ShopItem item in items)
            {
                var p = UiEquipmentPower(item.kind);
                string reason = UiShopReason(item);
                bool firstAircraftAttempt = reason != null && PlayerProfile.IsAircraftItem(item.kind) &&
                    TutorialSystemsEnabled && !UserSettings.Current.disableTips && !SituationTipSeen(SituationTip.AircraftPurchase);
                ShopItem captured = item;
                cards.Add(new UiShopCard
                {
                    Title = item.displayName, ImageKind = item.kind, Description = UiFirstSentence(item.description), FullDescription = item.description,
                    Badge = $"출격 · {UiPlaceBadge(item.kind)}", Quantity = ShopQuantity(item.kind),
                    Bars = new[] { p.water / maxWater, p.speed / maxSpeed, p.power / maxPower },
                    BarValues = new[] { p.water > 0f ? $"{p.water:N0}L" : "없음", $"{p.speed:F0}km/h", p.power > 0f ? $"{p.power:F0}칸" : "없음" },
                    Price = profile.PriceOf(item.kind), Action = () => BuyItem(captured), Reason = reason,
                    ReasonAction = firstAircraftAttempt ? () => BuyItem(captured) : null,
                });
            }
            return cards;
        }

        private List<UiShopCard> BuildUiStationCards()
        {
            var cards = new List<UiShopCard>();
            var sites = session.StationSites;
            for (int i = 0; i < sites.Count; i++)
            {
                FireStation site = sites[i];
                ShopItem item = session.Catalog.Find(site.FacilityItem);
                if (item == null) continue;
                int siteId = StationId(site);
                bool bought = OwnsStationSite(site);
                bool locked = !bought && session.IsStationRegionLocked(site);
                bool blocked = site is { Kind: StationKind.Garage, HasGarageAccess: false };
                int price = profile.PriceOf(item.kind);
                string reason = bought ? "인수 완료" : locked ? "구역 잠김" : blocked ? "출입로가 없어요" :
                    profile.CurrentYear < item.unlockYear ? $"{item.unlockYear}년 차에 열려요" :
                    price < 0 ? "최대 개수예요" : price > profile.Points ? $"{price - profile.Points:N0}점 모자라요" : null;
                FireStation captured = site;
                int candidate = i;
                cards.Add(new UiShopCard
                {
                    Title = site.IsAirStation ? site.AirStationName : bought ? StationName(siteId) : $"소방서 {candidate + 1}",
                    ImageKind = item.kind, Description = UiFirstSentence(item.description), FullDescription = item.description,
                    Quantity = EquipmentStats(item.kind).first, Price = bought ? -1 : price, ButtonLabel = "인수",
                    Reason = reason, ReasonIsInfo = bought,
                    Action = () =>
                    {
                        if (captured.IsAirStation) { session.TryBuyAirStation(siteId, out shopMessage); shopMessage = Retime(shopMessage); }
                        else BuyGarageFromPanel(captured.Cell);
                    },
                    SecondaryLabel = "위치 보기", Secondary = () => { FocusOnGarage(captured); CloseShop(); },
                });
            }
            return cards;
        }

        private List<UiShopCard> BuildUiFacilityCards()
        {
            var cards = new List<UiShopCard>();
            foreach (var (kind, description) in new[]
            {
                (VillageFacilityKind.Sprinkler, $"반경 {config.SprinklerRadius}칸의 여름 지표를 적셔요."),
                (VillageFacilityKind.WaterTank, "소방차가 와서 물을 채워요."),
            })
            {
                int count = session.VillageFacilityCount(kind), limit = session.VillageFacilityLimit(kind), price = session.VillageFacilityCost(kind);
                string reason = !InWinter ? "겨울에만 설치할 수 있어요" : count >= limit ? "최대 개수예요" :
                    profile.Points < price ? $"{price - profile.Points:N0}점 모자라요" : null;
                VillageFacilityKind captured = kind;
                cards.Add(new UiShopCard
                {
                    Title = GameSession.VillageFacilityName(kind), NoImage = true, Facility = kind, Description = description, FullDescription = description,
                    Quantity = $"최대 {limit}개 · {count}개 있음", Price = price, ButtonLabel = "사기", Reason = reason,
                    Action = () => BeginVillageFacilityPlacement(captured),
                });
            }
            return cards;
        }

        private void DrawUiShopCards(Rect area, int tab)
        {
            List<UiShopCard> cards = tab == 0 ? BuildUiEquipmentCards() : tab == 1 ? BuildUiFacilityCards() : BuildUiStationCards();
            bool bars = tab == 0;
            float cardHeight = bars ? 196f : 150f;
            float gap = 12f;
            // 카드 한 장이 가격 · 보조 버튼 · 주 버튼을 한 줄에 담으려면 280px가 필요하다 — 창이 좁으면(UI 크기 「크게」 · 안내 패널이 열린 작은 화면) 두 줄로.
            int columns = (area.width - 18f - gap * 2f) / 3f >= 280f ? 3 : 2;
            float width = (area.width - 18f - gap * (columns - 1)) / columns;
            int rows = (cards.Count + columns - 1) / columns;
            float contentHeight = Mathf.Max(area.height, rows * (cardHeight + gap));
            uiShopScroll = GUI.BeginScrollView(area, uiShopScroll, new Rect(0f, 0f, area.width - 18f, contentHeight));
            for (int i = 0; i < cards.Count; i++)
                DrawUiShopCard(new Rect((i % columns) * (width + gap), (i / columns) * (cardHeight + gap), width, cardHeight), cards[i], bars);
            if (cards.Count == 0) UiLabel(new Rect(0f, 0f, area.width, 30f), "지금 살 수 있는 것이 없어요", UiMuted);
            GUI.EndScrollView();
        }

        private void DrawUiShopCard(Rect card, UiShopCard model, bool bars)
        {
            DrawFlat(card, UiCard);
            DrawFrame(card, UiLine, 1f);
            Rect image = new(card.x + 10f, card.y + 10f, 116f, 90f);
            if (model.NoImage) DrawUiFacilityIcon(image, model.Facility);
            else DrawEquipmentImage(image, model.ImageKind);
            float textX = image.xMax + 12f, textWidth = card.xMax - textX - 10f;
            UiLabel(new Rect(textX, card.y + 8f, textWidth, 26f), model.Title, UiText, UiFontMid);
            var descRect = new Rect(textX, card.y + 36f, textWidth, 22f);
            UiLabel(descRect, model.Description, UiMuted);
            if (!string.IsNullOrEmpty(model.FullDescription) && model.FullDescription != model.Description)
                GUI.Label(descRect, new GUIContent(string.Empty, model.FullDescription), GUIStyle.none);
            float y = card.y + 62f;
            if (!string.IsNullOrEmpty(model.Badge))
            {
                float badgeWidth = Mathf.Min(textWidth, UiStyle(UiFont).CalcSize(new GUIContent(model.Badge)).x + 16f);
                var badge = new Rect(textX, y, badgeWidth, 22f);
                DrawFlat(badge, UiButtonFill);
                DrawFrame(badge, UiLine, 1f);
                UiLabel(badge, model.Badge, UiText, UiFont, TextAnchor.MiddleCenter);
                y += 26f;
            }
            if (!string.IsNullOrEmpty(model.Quantity)) UiLabel(new Rect(textX, y, textWidth, 22f), model.Quantity, UiMuted);

            float bottomY = card.y + (bars ? 150f : 106f);
            if (bars && model.Bars != null)
            {
                string[] names = { "물 양", "속도", "불 끄는 힘" };
                float gapX = 10f, barWidth = (card.width - 20f - gapX * 2f) / 3f;
                for (int i = 0; i < 3; i++)
                {
                    float bx = card.x + 10f + i * (barWidth + gapX);
                    UiLabel(new Rect(bx, card.y + 106f, barWidth, 20f), names[i], UiMuted);
                    UiLabel(new Rect(bx, card.y + 106f, barWidth, 20f), model.BarValues[i], UiText, UiFont, TextAnchor.MiddleRight);
                    UiBar(new Rect(bx + 2f, card.y + 128f, barWidth - 4f, 8f), model.Bars[i], UiBlue);
                }
            }

            var row = new Rect(card.x + 10f, bottomY, card.width - 20f, 36f);
            // 보조 버튼(위치 보기)이 있는 카드는 좁은 화면에서 가격이 잘리지 않게 주 버튼을 줄인다(1280×720: 카드 폭 약 300px).
            float buttonWidth = model.Secondary != null ? Mathf.Min(96f, row.width - 120f) : Mathf.Min(170f, row.width - 120f);
            var buttonRect = new Rect(row.xMax - buttonWidth, row.y, buttonWidth, row.height);
            float priceRoom = (model.Secondary != null ? buttonRect.x - 92f : buttonRect.x - 6f) - row.x;
            if (model.Price >= 0) UiLabel(new Rect(row.x, row.y, Mathf.Min(130f, priceRoom), row.height), $"{model.Price:N0}점", UiText, UiFontBig);
            if (model.Secondary != null)
            {
                var secondary = new Rect(buttonRect.x - 92f, row.y, 86f, row.height);
                if (UiButton(secondary, model.SecondaryLabel)) model.Secondary();
            }
            if (model.Reason != null)
            {
                Color reasonColor = model.ReasonIsInfo ? UiMuted : UiYellow;
                DrawFlat(buttonRect, model.ReasonIsInfo ? new Color(1f, 1f, 1f, .06f) : new Color(.30f, .24f, .04f, 1f));
                DrawFrame(buttonRect, reasonColor, 1f);
                UiLabel(buttonRect, model.Reason, reasonColor, UiFont, TextAnchor.MiddleCenter);
                if (model.ReasonAction != null && GUI.Button(buttonRect, GUIContent.none, GUIStyle.none)) model.ReasonAction();
            }
            else if (UiButton(buttonRect, model.ButtonLabel, UiButtonKind.Emphasis)) model.Action();
        }

        private void DrawUiFacilityIcon(Rect rect, VillageFacilityKind? kind)
        {
            DrawFlat(rect, UiPanelSolid);
            DrawFrame(rect, UiLine, 1f);
            Vector2 c = rect.center;
            if (kind == VillageFacilityKind.Sprinkler)
            {
                UiDot(new Rect(c.x - 6f, c.y - 6f, 12f, 12f), UiBlue);
                UiDot(new Rect(c.x - 22f, c.y - 22f, 44f, 44f), UiBlue, filled: false);
                UiDot(new Rect(c.x - 36f, c.y - 36f, 72f, 72f), UiBlue, filled: false);
            }
            else
            {
                DrawFlat(new Rect(c.x - 26f, c.y - 24f, 52f, 48f), UiBlue);
                DrawFlat(new Rect(c.x - 26f, c.y - 24f, 52f, 12f), new Color(1f, 1f, 1f, .25f));
            }
        }

        // ── 훈련 · 강화 ────────────────────────────────────────────

        private void DrawUiDots(Rect rect, int filled, int total)
        {
            float size = 14f, gap = 5f;
            for (int i = 0; i < total; i++)
                UiDot(new Rect(rect.x + i * (size + gap), rect.y + (rect.height - size) * .5f, size, size), i < filled ? UiBlue : UiMuted, i < filled);
            UiLabel(new Rect(rect.x + total * (size + gap) + 4f, rect.y, 70f, rect.height), $"{filled} / {total}", UiText);
        }

        /// <summary>「지금 → 다음」 한 줄 — 지금 값은 흰색, 다음 값은 초록(좋아지는 값).</summary>
        private void DrawUiEffect(Rect rect, string now, string next)
        {
            EnsureHudStyles();
            float nowWidth = UiStyle(UiFont).CalcSize(new GUIContent(now + " →")).x + 6f;
            UiLabel(new Rect(rect.x, rect.y, Mathf.Min(nowWidth, rect.width), rect.height), now + " →", UiText);
            UiLabel(new Rect(rect.x + nowWidth, rect.y, Mathf.Max(0f, rect.width - nowWidth), rect.height), next, UiGreen);
        }

        private void DrawUiReasonBox(Rect rect, string text, Color color)
        {
            DrawFlat(rect, color == UiYellow ? new Color(.30f, .24f, .04f, 1f) : new Color(1f, 1f, 1f, .06f));
            DrawFrame(rect, color, 1f);
            UiLabel(rect, text, color, UiFont, TextAnchor.MiddleCenter);
        }

        private void DrawUiTrainingTab(Rect area)
        {
            var notice = new Rect(area.x, area.y, area.width, 36f);
            DrawFlat(notice, new Color(.30f, .24f, .04f, 1f));
            DrawFrame(notice, UiYellow, 1f);
            UiLabel(HudInset(notice, 2f), $"훈련은 겨울에만 할 수 있어요. 훈련하는 동안({config.WinterTrainingGameMinutes:F0}게임분) 그 장비는 쓸 수 없어요.", UiYellow, UiFont, TextAnchor.MiddleLeft);

            var view = new Rect(area.x, area.y + 44f, area.width, area.height - 44f);
            float width = view.width - 18f;
            var units = new List<Unit>();
            foreach (FireTruck truck in unitManager.Trucks) units.Add(truck);
            foreach (CrewSquad crew in unitManager.Crews) units.Add(crew);
            foreach (Bulldozer dozer in unitManager.Dozers) units.Add(dozer);
            var upgrades = new List<ShopItem>();
            foreach (ShopItem item in session.Catalog.Items)
                if (item != null && item.maxLevel > 0 && TabFor(item.kind) == EquipmentTab.Upgrades) upgrades.Add(item);

            const float rowHeight = 46f, headerHeight = 28f;
            float contentHeight = headerHeight * 2f + (units.Count + upgrades.Count) * rowHeight + 70f;
            uiShopScroll = GUI.BeginScrollView(view, uiShopScroll, new Rect(0f, 0f, width, Mathf.Max(view.height, contentHeight)));
            float y = 0f;
            DrawUiTableHeader(ref y, width, "장비", "단계", "효과 (지금 → 다음)", "비용");
            bool registeredTraining = false;
            foreach (Unit unit in units)
            {
                DrawUiTrainingRow(new Rect(0f, y, width, rowHeight), unit, ref registeredTraining, view);
                y += rowHeight;
            }
            if (units.Count == 0) { UiLabel(new Rect(0f, y, width, rowHeight), "훈련할 수 있는 장비가 없어요", UiMuted); y += rowHeight; }
            y += 14f;
            UiLabel(new Rect(0f, y, width, headerHeight), "강화 — 모든 장비에 적용돼요", UiText, UiFontMid);
            y += headerHeight + 4f;
            DrawUiTableHeader(ref y, width, "강화", "단계", "효과 (지금 → 다음)", "비용");
            foreach (ShopItem item in upgrades)
            {
                DrawUiUpgradeRow(new Rect(0f, y, width, rowHeight), item);
                y += rowHeight;
            }
            GUI.EndScrollView();
        }

        private static (Rect name, Rect level, Rect effect, Rect cost, Rect button) UiTableColumns(Rect row)
        {
            float w = row.width;
            return (new Rect(row.x, row.y, w * .24f, row.height), new Rect(row.x + w * .24f, row.y, w * .17f, row.height),
                new Rect(row.x + w * .41f, row.y, w * .27f, row.height), new Rect(row.x + w * .68f, row.y, w * .11f, row.height),
                new Rect(row.x + w * .79f, row.y + 5f, w * .21f - 4f, row.height - 10f));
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

        private void DrawUiTrainingRow(Rect row, Unit unit, ref bool registered, Rect view)
        {
            var cols = UiTableColumns(row);
            DrawFlat(new Rect(row.x, row.yMax - 1f, row.width, 1f), new Color(1f, 1f, 1f, .08f));
            var (level, remaining) = session.TrainingOf(unit);
            int limit = config.WinterTrainingLevelLimit;
            float bonus = config.TrainingWorkBonusPerLevel;
            UiLabel(cols.name, unit.Name, UiText);
            DrawUiDots(cols.level, level, limit);
            string now = $"작업 속도 {Mathf.RoundToInt((1f + level * bonus) * 100f)}%";
            if (level < limit) DrawUiEffect(cols.effect, now, $"{Mathf.RoundToInt((1f + (level + 1) * bonus) * 100f)}%");
            else UiLabel(cols.effect, now, UiText);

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
            if (UiButton(cols.button, "훈련")) TryTrainFromStation(unit);
        }

        /// <summary>강화 항목의 「지금 → 다음」 효과 글. 효과는 레벨당 더해지는 값(<see cref="ShopItem.effectPerLevel"/>)이라 다음 단계도 같은 식으로 계산한다.</summary>
        private (string now, string next) UiUpgradeEffect(ShopItem item)
        {
            float extra = item.effectPerLevel;
            string Now() => profile.CurrentEffectText(item.kind, config);
            string next = item.kind switch
            {
                UpgradeKind.TankCapacity => $"탱크 {config.TruckWaterCapacity + profile.WaterCapacityBonus + extra:N0}L",
                UpgradeKind.SprayRate => $"셀당 {config.SprayDurationSeconds / (profile.SprayRateMultiplier + extra):F2}초",
                UpgradeKind.MoveSpeed => $"소방차 {config.TruckSpeedCellsPerSecond * (profile.MoveSpeedMultiplier + extra) * config.EffectiveUnitSpeedScale:F1}셀/초",
                UpgradeKind.FirebreakSpeed => $"셀당 {config.FirebreakSecondsPerCell / (profile.FirebreakSpeedMultiplier + extra):F1}초",
                _ => "",
            };
            return (Now(), next);
        }

        private void DrawUiUpgradeRow(Rect row, ShopItem item)
        {
            var cols = UiTableColumns(row);
            DrawFlat(new Rect(row.x, row.yMax - 1f, row.width, 1f), new Color(1f, 1f, 1f, .08f));
            int level = profile.LevelOf(item.kind);
            UiLabel(cols.name, item.displayName, UiText);
            DrawUiDots(cols.level, level, item.maxLevel);
            var (now, next) = UiUpgradeEffect(item);
            bool maxed = level >= item.maxLevel;
            if (!maxed && next.Length > 0) DrawUiEffect(cols.effect, now, next);
            else UiLabel(cols.effect, now, UiText);
            int price = profile.PriceOf(item.kind);
            UiLabel(cols.cost, maxed || price < 0 ? "—" : $"{price:N0}점", UiText);
            string reason = UiShopReason(item);
            if (reason != null) DrawUiReasonBox(cols.button, reason == "최대 단계예요" ? "최고 단계" : reason, UiMuted);
            else if (UiButton(cols.button, "사기", UiButtonKind.Emphasis)) BuyItem(item);
        }
    }
}
