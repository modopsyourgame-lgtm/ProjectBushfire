using System;
using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Units;

namespace Bushfire
{
    /// <summary>
    /// 4단계 하단 바(높이 176px) — 내 장비와 명령. 왼쪽 미니맵(<see cref="DrawUiMinimap"/>), 가운데 기지 탭과 장비 카드 줄, 오른쪽 명령 칸.
    /// 옛 오른쪽 기지 패널(<c>DrawHudStation</c> · <c>DrawStationCard</c> · <c>DrawAirStationContents</c>)의 기능은 전부 이 바로 옮겼다 — 이동 표는 HANDOFF 4절.
    /// 장비 선택 동작(체크박스 · 카드 본문 클릭 → 명령 대기 · Shift 추가 선택)은 옛 카드와 같은 함수(<see cref="ActivateStationCard"/>)를 지난다.
    /// </summary>
    public partial class FireSimRunner
    {
        // 2026-12-12 플레이 확인 「하단 인터페이스가 너무 작다」 — 카드 120×104 → 156×132 · 탭 30 → 40 · 명령 칸 320 → 400 · 명령 버튼 최대 52 → 64.
        private const float UiBarPad = 8f, UiCardWidth = 156f, UiCardHeight = 132f, UiCardGap = 8f, UiTabHeight = 40f;
        private const float UiCommandWidth = 400f, UiAcquireWidth = 128f, UiManageWidth = 112f;
        private const int UiCardWarningFont = 12, UiCardNameFont = 18, UiCardStateFont = 15, UiTabFont = 16, UiCommandNameFont = 17, UiCommandKeyFont = 13, UiCommandTitleFont = 15;
        private const float UiCardGauge = 10f, UiCommandButtonMax = 64f;

        private float uiCardScroll, uiTabScroll;
        private bool uiCardDrag, uiBaseMenuOpen;
        private Rect uiCardZone, uiBaseMenuRect, uiCommandRect;

        private struct UiCardEntry
        {
            public int Truck;                       // 소방차 번호(−1이면 소방차 아님)
            public Unit Unit;
            public (AircraftKind kind, int ordinal)? Air;
            public bool Next;                       // 다음 편성에서 서는 장비 — 아직 지도에 없다
            public string Name;
        }

        /// <summary>마지막으로 그려진 장비 카드의 화면 자리(왼쪽 위 원점) — 자체 검사가 실제로 누를 곳을 찾는다. 게임 동작에는 안 쓴다.</summary>
        private readonly Dictionary<Unit, Rect> uiCardScreenRects = new();
        private readonly List<UiCardEntry> uiCards = new();
        private readonly List<int> uiBases = new();

        private int UiActiveBase => openedStation >= 0 ? openedStation : 0;

        private static Rect UiCardZoneRect()
        {
            float left = UiMinimapRect().xMax + 12f;
            float right = UiW - UiCommandWidth - 20f;
            return new Rect(left, HudBottomRect.y + UiBarPad, Mathf.Max(0f, right - left), HudBottomHeight - 2f * UiBarPad);
        }

        private static Rect UiCommandPanelRect() =>
            new(UiW - UiCommandWidth - 10f, HudBottomRect.y + UiBarPad, UiCommandWidth, HudBottomHeight - 2f * UiBarPad);

        private void BuildUiBases()
        {
            uiBases.Clear();
            uiBases.Add(0);
            for (int i = 1; i <= profile.Garages.Count; i++) uiBases.Add(i);
            if (profile.HasAirStations)
                foreach (FireStation site in session.AirSites)
                    if (profile.OwnsAirStation(site.AirStationId)) uiBases.Add(site.AirStationId);
        }

        private int UiBaseCount(int index)
        {
            FireStation station = HudStation(index);
            if (station == null) return 0;
            if (station.IsAirStation) return profile.AircraftAtStation(index);
            int count = profile.TrucksAtStation(index, config);
            if (index == 0)
                foreach (Unit unit in unitManager.Units)
                    if (!unit.Lost && HeadquartersPanelUnit(unit)) count++;
            return count;
        }

        /// <summary>선택한 기지(또는 「가져오기」 중이면 다른 기지)의 장비 카드 목록. 옛 기지 패널의 목록 규칙 그대로다.</summary>
        private void BuildUiCards(int baseIndex, bool bring)
        {
            uiCards.Clear();
            FireStation station = HudStation(baseIndex);
            if (station == null) return;
            if (station.IsAirStation)
            {
                int id = station.AirStationId;
                foreach (AircraftKind kind in PlayerProfile.AircraftKinds)
                {
                    if (PlayerProfile.RequiredFacility(kind) != station.FacilityItem) continue;
                    for (int ordinal = 0; ordinal < profile.AircraftCount(kind); ordinal++)
                    {
                        int home = profile.AircraftStationOf(kind, ordinal);
                        if (bring ? home == id : home != id) continue;
                        Aircraft craft = null;
                        foreach (Aircraft aircraft in unitManager.Aircraft)
                            if (aircraft.Kind == kind && aircraft.FleetOrdinal == ordinal) { craft = aircraft; break; }
                        uiCards.Add(new UiCardEntry { Truck = -1, Unit = craft, Air = (kind, ordinal), Next = craft == null,
                            Name = craft?.Name ?? $"{AircraftName(kind)} {ordinal + 1}" });
                    }
                }
                return;
            }
            for (int i = 0; i < profile.TruckCountFor(config); i++)
            {
                bool here = profile.TruckStationOf(i) == baseIndex;
                if (here == bring) continue;
                FireTruck truck = i < unitManager.Trucks.Count ? unitManager.Trucks[i] : null;
                uiCards.Add(new UiCardEntry { Truck = i, Unit = truck, Next = truck == null || truck.StorageStation != station,
                    Name = truck?.Name ?? StationTruckName(i) });
            }
            if (baseIndex == 0 && !bring)
                foreach (Unit unit in unitManager.Units)
                    if (HeadquartersPanelUnit(unit)) uiCards.Add(new UiCardEntry { Truck = -1, Unit = unit, Name = unit.Name });
        }

        /// <summary>카드 · 명령 칸이 쓰는 상태 글자와 점 색. 지금 게임에 있는 상태만 쓴다(소실 · 훈련 중 · 이탈 중 · 물 부족 · 급수 중 · 이동 중 · 작업 중 · 대기).</summary>
        private (string text, Color color) UiUnitStatus(Unit unit)
        {
            if (unit.Lost) return ("소실", UiRed);
            if (unit.IsTraining) return ("훈련 중", UiYellow);
            switch (unit)
            {
                case FireTruck truck:
                    return TruckStatus(truck);
                case Aircraft aircraft:
                    return AircraftStatus(aircraft);
                case CrewSquad crew:
                    if (crew.IsAboard) return ("차에 탐", UiMuted);
                    if (crew.IsDigging || crew.HasPrescribedBurnPlan) return ("작업 중", UiBlue);
                    return crew.HasOrderTarget ? ("이동 중", UiBlue) : ("대기", UiMuted);
                default:
                    return unit.HasOrderTarget ? ("이동 중", UiBlue) : ("대기", UiMuted);
            }
        }

        /// <summary>항공기 카드 상태 줄(2026-12-25) — 떠서 기다리는 것과 기지에 선 것, 오가는 까닭을 가른다.</summary>
        public static (string text, Color color) AircraftStatus(Aircraft craft) => craft.Activity switch
        {
            AircraftActivity.Dropping => ("물 뿌리는 중", UiBlue),
            AircraftActivity.Scooping => ("강에서 급수 중", UiBlue),
            AircraftActivity.Loading => ("기지에서 재정비", UiBlue),
            AircraftActivity.Outbound => craft.WindGrounded && craft.AtBase ? ("강풍 · 이륙 못 함", UiYellow) : ("출동 중", UiBlue),
            AircraftActivity.Returning => ("복귀 중", UiBlue),
            AircraftActivity.Loitering => ("선회 대기", UiBlue),
            _ => craft.AtBase ? ("대기", UiMuted) : craft.IsAwaitingNextFire ? ("다음 불 찾는 중", UiBlue) : ("공중 대기", UiYellow),
        };

        /// <summary>
        /// 소방차 카드의 물 상태(2026-12-17) — 물이 20% 이하면 막대가 주황 + 「물 부족」, 0이면 빨강 + 「물 없음」. 할 일(상태 줄)과 따로다.
        /// 소실한 차는 물 표시가 없다. 반환: 막대 색 · 막대 옆 글자(없으면 null).
        /// </summary>
        public static (Color bar, string warning, Color warningColor) TruckWaterDisplay(FireTruck truck)
        {
            if (truck == null || truck.Lost || truck.WaterCapacity <= 0f) return (UiBlue, null, UiMuted);
            // 쏘거나 대주면서 소화전에서 채우는 중(2026-12-23) — 상태 줄은 그대로, 물 막대 옆에 「급수」.
            // 채우는 속도가 분사보다 빨라 쏘는 차는 틱 끝마다 가득 찬다 — 「덜 참」이 아니라 「연결된 채 쓰거나 채우는 중」으로 본다.
            if (truck.HydrantPoint != null && (truck.IsHydrantFilling || truck.WaterFlowThisTick || truck.IsSupplyingWater) && TruckStatus(truck).text != HydrantStatus)
                return (UiBlue, "급수", UiBlue);
            if (truck.Water <= .5f) return (UiRed, "물 없음", UiRed);
            if (truck.Water <= truck.WaterCapacity * UiLowWaterFraction) return (UiOrange, "물 부족", UiOrange);
            return (UiBlue, null, UiMuted);
        }

        /// <summary>소방차 카드 상태 줄 — 할 일만(출동 중 · 사다리 펴는 중 · 작업 중 · 사다리 접는 중 · 복귀 중 · 충전 중 · 대기). 물 상태는 <see cref="TruckWaterDisplay"/>가 따로 맡는다(2026-12-17).</summary>
        private const string HydrantStatus = "소화전 급수 중";

        public static (string text, Color color) TruckStatus(FireTruck truck) => truck.IsSupplyingWater ? ("물 대주는 중", UiBlue)
            : truck.IsHydrantFilling && truck.Activity is TruckActivity.Idle or TruckActivity.Refilling ? (HydrantStatus, UiBlue)
            : truck.Activity switch
        {
            TruckActivity.Suppressing or TruckActivity.Slowing => ("작업 중", UiBlue),
            TruckActivity.Moving => ("출동 중", UiBlue),
            TruckActivity.Returning => ("복귀 중", UiBlue),
            TruckActivity.Refilling => ("충전 중", UiBlue),
            TruckActivity.Evacuating => ("이탈 중", UiYellow),
            TruckActivity.Deploying => ("사다리 펴는 중", UiBlue),   // 사다리차(2026-12-20)
            TruckActivity.Stowing => ("사다리 접는 중", UiBlue),
            _ => ("대기", UiMuted),
        };

        /// <summary>카드가 보여 주는 글자(검사용) — 상태 줄 글자와 물 막대 옆 글자(없으면 null).</summary>
        public static (string status, string waterWarning) TruckCardTexts(FireTruck truck) => (TruckStatus(truck).text, TruckWaterDisplay(truck).warning);

        private void DrawUiBottom()
        {
            using var timing = Bushfire.Diagnostics.LongFrameRecorder.Measure(Bushfire.Diagnostics.LongFrameSection.HudBottom);
            DrawFlat(HudBottomRect, UiPanel);
            DrawFlat(new Rect(0f, HudBottomRect.y, UiW, 1f), UiLine);
            using var control = new GuiEnabledScope(!shopOpen);
            // 상점이 위에 열려 있으면 아래 바는 눌리지 않는 배경이다 — 배치 검사의 칸 모으기에서도 뺀다.
            var recordedButtons = uiLayoutButtons; var recordedTexts = uiLayoutTexts;
            if (shopOpen) { uiLayoutButtons = null; uiLayoutTexts = null; }
            DrawUiMinimap();
            BuildUiBases();
            if (openedStation >= 0 && !uiBases.Contains(openedStation)) CloseHudStation();
            int active = UiActiveBase;
            uiCardZone = UiCardZoneRect();
            uiCommandRect = UiCommandPanelRect();
            DrawUiTabs(new Rect(uiCardZone.x, uiCardZone.y, uiCardZone.width, UiTabHeight), active);
            DrawUiCards(new Rect(uiCardZone.x, uiCardZone.y + UiTabHeight + 6f, uiCardZone.width, UiCardHeight), active);
            if (!string.IsNullOrEmpty(stationNotice) && !bringTruck)
                UiLabel(new Rect(uiCardZone.x, uiCardZone.yMax - 20f, uiCardZone.width, 20f), stationNotice, UiYellow);
            DrawUiCommands(uiCommandRect);
            if (uiBaseMenuOpen) DrawUiBaseMenu(active);
            uiLayoutButtons = recordedButtons; uiLayoutTexts = recordedTexts;
            if (auditHudText && Event.current.type == EventType.Repaint) hudBottomDrawn++;
        }

        // ── 기지 탭 ────────────────────────────────────────────────

        private void DrawUiTabs(Rect row, int active)
        {
            var acquire = new Rect(row.xMax - UiAcquireWidth, row.y, UiAcquireWidth, row.height);
            var manage = new Rect(acquire.x - 6f - UiManageWidth, row.y, UiManageWidth, row.height);
            float available = manage.x - 8f - row.x;
            float tabWidth = Mathf.Clamp((available - 4f * (uiBases.Count - 1)) / Mathf.Max(1, uiBases.Count), 100f, 176f);
            float content = uiBases.Count * (tabWidth + 4f) - 4f;
            uiTabScroll = Mathf.Clamp(uiTabScroll, 0f, Mathf.Max(0f, content - available));
            var view = new Rect(row.x, row.y, available, row.height);
            if (Event.current.type == EventType.ScrollWheel && view.Contains(Event.current.mousePosition))
            {
                uiTabScroll = Mathf.Clamp(uiTabScroll + Event.current.delta.y * 30f, 0f, Mathf.Max(0f, content - available));
                Event.current.Use();
            }
            GUI.BeginGroup(view);
            for (int i = 0; i < uiBases.Count; i++)
            {
                int index = uiBases[i];
                var tab = new Rect(i * (tabWidth + 4f) - uiTabScroll, 0f, tabWidth, row.height);
                if (tab.xMax < 0f || tab.x > available) continue;
                string label = $"{StationName(index)} · {UiBaseCount(index)}";
                bool selected = index == active;
                Rect absolute = new(view.x + tab.x, view.y + tab.y, tab.width, tab.height);
                if (index == 0 && !shopOpen) RegisterGuidanceTarget(GuidanceTarget.Headquarters, absolute);
                // 그룹 밖으로 잘려 보이는 탭(가로로 스크롤되는 중)은 배치 검사의 칸 모으기에서 뺀다 — 잘린 자리는 화면에 안 그려진다.
                var recordedButtons = uiLayoutButtons; var recordedTexts = uiLayoutTexts;
                if (tab.x < -.5f || tab.xMax > available + .5f) { uiLayoutButtons = null; uiLayoutTexts = null; }
                bool clicked = UiButton(tab, label, selected ? UiButtonKind.Active : UiButtonKind.Normal,
                    tooltip: index == 0 ? "본부의 대기 소방차를 고르고 그 자리로 가요" : "이 기지의 장비를 보고 고르기", size: UiTabFont);
                uiLayoutButtons = recordedButtons; uiLayoutTexts = recordedTexts;
                if (selected) DrawFlat(new Rect(tab.x, tab.yMax - 4f, tab.width, 4f), UiBlue);
                if (clicked) ClickUiBaseTab(index);
                DrawStationHighlight(tab, index);
            }
            GUI.EndGroup();
            if (UiButton(manage, uiBaseMenuOpen ? "관리 닫기" : "이 기지 관리", UiButtonKind.Normal, tooltip: "전체 귀소 · 사기 · 가져오기", size: UiTabFont))
                uiBaseMenuOpen = !uiBaseMenuOpen;
            if (UiButton(acquire, "+ 기지 인수", UiButtonKind.Dashed, tooltip: "지도에 있는 기지를 인수해요", size: UiTabFont))
                OpenShopTab(EquipmentTab.Stations);
        }

        private void ClickUiBaseTab(int index)
        {
            bringTruck = false;
            pendingTransfer = -1;
            airTransfer = null;
            uiCardScroll = 0f;
            if (index >= FireStation.FirstAirStation) OpenHudStation(index, focus: true);
            else ClickHudBaseTile(index);
        }

        private void OpenShopTab(EquipmentTab tab)
        {
            if (!shopOpen) OpenShop();
            equipmentTab = tab;
        }

        private void DrawUiBaseMenu(int active)
        {
            FireStation station = HudStation(active);
            if (station == null) { uiBaseMenuOpen = false; return; }
            var entries = new List<(string text, bool enabled, Action action)>();
            if (station.IsAirStation)
            {
                bool away = false;
                foreach (Aircraft aircraft in unitManager.Aircraft) away |= CanReturnAircraft(aircraft, station);
                entries.Add(("전체 귀소", away, () =>
                {
                    bool ordered = false;
                    foreach (Aircraft aircraft in unitManager.Aircraft) ordered |= ReturnStationAircraft(aircraft, station);
                    if (ordered) ReportUnitOrder($"{station.AirStationName}로 복귀");
                }));
                entries.Add(("항공기 사기 (상점)", true, () => { uiBaseMenuOpen = false; OpenShopTab(EquipmentTab.Air); }));
            }
            else
            {
                entries.Add(("전체 귀소", HasAwayTrucks(station), () => ReturnHudStationTrucks(active)));
                ShopItem truckItem = session.Catalog.Find(UpgradeKind.ExtraTruck);
                if (truckItem != null)
                    entries.Add(($"이 기지에 소방차 사기 · {BuyStatus(truckItem)}", true, () => BuyHudTruck(active)));
            }
            entries.Add((bringTruck ? "가져오기 닫기" : "다른 기지에서 가져오기", true, () =>
            {
                ClearStationCardOrders();
                bringTruck = !bringTruck;
                pendingTransfer = -1;
                airTransfer = null;
                uiCardScroll = 0f;
                uiBaseMenuOpen = false;
            }));
            const float width = 340f, rowHeight = 40f;
            float height = entries.Count * (rowHeight + 4f) + 8f;
            Rect manageButton = new(uiCardZone.xMax - UiAcquireWidth - 6f - UiManageWidth, uiCardZone.y, UiManageWidth, UiTabHeight);
            uiBaseMenuRect = new Rect(Mathf.Min(manageButton.xMax - width, UiW - width - 10f), HudBottomRect.y - height - 6f, width, height);
            DrawFlat(uiBaseMenuRect, UiPanelSolid);
            DrawFrame(uiBaseMenuRect, UiLine, 1f);
            for (int i = 0; i < entries.Count; i++)
            {
                var row = new Rect(uiBaseMenuRect.x + 6f, uiBaseMenuRect.y + 6f + i * (rowHeight + 4f), width - 12f, rowHeight);
                if (UiButton(row, entries[i].text, enabled: entries[i].enabled, size: UiTabFont)) entries[i].action();
            }
        }

        // ── 장비 카드 ───────────────────────────────────────────────

        private void DrawUiCards(Rect row, int active)
        {
            BuildUiCards(active, bringTruck);
            if (Event.current.type == EventType.Repaint) uiCardScreenRects.Clear();
            float content = uiCards.Count * (UiCardWidth + UiCardGap) - UiCardGap;
            float maxScroll = Mathf.Max(0f, content - row.width);
            uiCardScroll = Mathf.Clamp(uiCardScroll, 0f, maxScroll);
            if (Event.current.type == EventType.ScrollWheel && row.Contains(Event.current.mousePosition) && maxScroll > 0f)
            {
                uiCardScroll = Mathf.Clamp(uiCardScroll + Event.current.delta.y * 40f, 0f, maxScroll);
                Event.current.Use();
            }
            if (uiCards.Count == 0)
                UiLabel(new Rect(row.x, row.y, row.width, 28f),
                    bringTruck ? "다른 기지에 옮겨 올 장비가 없어요" : "이 기지에는 표시할 장비가 없어요", UiMuted);
            GUI.BeginGroup(row);
            for (int i = 0; i < uiCards.Count; i++)
            {
                var card = new Rect(i * (UiCardWidth + UiCardGap) - uiCardScroll, 0f, UiCardWidth, UiCardHeight);
                if (card.xMax < 0f || card.x > row.width) continue;
                DrawUiCard(card, uiCards[i], active);
            }
            GUI.EndGroup();
            if (bringTruck)
                UiLabel(new Rect(row.x, row.yMax + 10f, row.width, 22f), "가져올 장비 카드를 누르세요 · 「가져오기 닫기」로 취소", UiYellow);
            if (maxScroll > 0f) DrawUiCardScrollbar(new Rect(row.x, row.yMax + 2f, row.width, 6f), content, maxScroll);
        }

        private void DrawUiCardScrollbar(Rect track, float content, float maxScroll)
        {
            DrawFlat(track, new Color(1f, 1f, 1f, .10f));
            float thumbWidth = Mathf.Max(32f, track.width * track.width / content);
            float thumbX = track.x + (track.width - thumbWidth) * (maxScroll > 0f ? uiCardScroll / maxScroll : 0f);
            DrawFlat(new Rect(thumbX, track.y, thumbWidth, track.height), UiMuted);
            Event e = Event.current;
            Rect hit = new(track.x, track.y - 6f, track.width, track.height + 12f);
            if (e.type == EventType.MouseDown && hit.Contains(e.mousePosition)) { uiCardDrag = true; e.Use(); }
            if (uiCardDrag && (e.type == EventType.MouseDrag || e.type == EventType.MouseDown))
            {
                float t = Mathf.Clamp01((e.mousePosition.x - track.x - thumbWidth * .5f) / Mathf.Max(1f, track.width - thumbWidth));
                uiCardScroll = t * maxScroll;
            }
            if (e.type == EventType.MouseUp) uiCardDrag = false;
        }

        private void DrawUiCard(Rect card, UiCardEntry entry, int baseIndex)
        {
            Unit unit = entry.Unit;
            bool live = unit != null && !entry.Next;
            bool selectable = live && !unit.Lost && !unit.IsTraining;
            bool selected = live && unitManager.IsSelected(unit);
            DrawFlat(card, selected ? UiCardSelected : UiCard);
            DrawFrame(card, selected ? UiBlue : UiLine, selected ? 2f : 1f);
            if (Event.current.type == EventType.Repaint && unit != null) uiCardScreenRects[unit] = UiScreenRect(card);

            Rect checkbox = new(card.x + 6f, card.y + 6f, StationCheckboxSize, StationCheckboxSize);
            DrawFrame(checkbox, selected ? UiBlue : selectable ? UiMuted : UiLine, 2f);
            if (selected) DrawFlat(HudInset(checkbox, 8f), UiBlue);
            Rect nameRect = new(card.x + 44f, card.y + 6f, card.width - 48f, StationCheckboxSize);
            UiLabel(nameRect, entry.Name ?? "장비", live ? UiText : UiMuted, UiCardNameFont);

            bool carriesWater = live && (unit is FireTruck { WaterCapacity: > 0f } || unit is Aircraft { Capacity: > 0f });
            if (carriesWater)
            {
                float amount = unit is FireTruck t ? t.Water : ((Aircraft)unit).Load;
                float capacity = unit is FireTruck t2 ? t2.WaterCapacity : ((Aircraft)unit).Capacity;
                (Color barColor, string warning, Color warningColor) water = unit is FireTruck waterTruck ? TruckWaterDisplay(waterTruck) : (UiBlue, null, UiMuted);
                float barWidth = card.width - 16f - (water.warning != null ? 50f : 0f);   // 경고 글자가 있으면 막대를 줄여 그 옆에 둔다
                UiBar(new Rect(card.x + 8f, card.y + 52f, barWidth, UiCardGauge), capacity > 0f ? amount / capacity : 0f, water.barColor);
                if (water.warning != null) UiLabel(new Rect(card.x + 8f + barWidth + 2f, card.y + 47f, 46f, 20f), water.warning, water.warningColor, UiCardWarningFont);
                UiLabel(new Rect(card.x + 6f, card.y + 65f, card.width - 12f, 24f), $"물 {amount:N0}/{capacity:N0}L", UiMuted, UiCardStateFont);
            }
            else if (live)
                UiLabel(new Rect(card.x + 6f, card.y + 56f, card.width - 12f, 24f), UnitTypeName(unit), UiMuted, UiCardStateFont);

            if (live && unit is FireTruck { HasCrew: true, Lost: false } crewed)
                UiLabel(new Rect(card.x + 6f, card.y + 83f, card.width - 12f, 18f), CrewText(crewed), crewed.Crew.Injured > 0f ? UiRed : UiMuted, UiCardWarningFont);

            if (live && unit is Aircraft { WildfireCellsOut: > 0 } flown)
                BrightLabel(new Rect(card.x + 6f, card.y + 83f, card.width - 12f, 18f), $"이번 산불 {flown.WildfireCellsOut:N0}칸 끔", UiGreen, airCardStyle ??= BrightStyle(UiCardWarningFont, TextAnchor.MiddleLeft));

            (string text, Color color) status = !live ? ("다음 편성", UiMuted) : UiUnitStatus(unit);
            UiDot(new Rect(card.x + 8f, card.y + UiCardHeight - 26f, 12f, 12f), status.color);
            UiLabel(new Rect(card.x + 24f, card.y + UiCardHeight - 32f, card.width - 28f, 24f), status.text, status.color == UiMuted ? UiText : status.color, UiCardStateFont);

            // 입력 — 체크박스가 먼저 입력을 받고(이어서 카드 본문), 두 동작은 옛 기지 카드와 같다.
            bool additive = Event.current.shift;
            if (bringTruck)
            {
                if (GUI.Button(card, GUIContent.none, GUIStyle.none)) BringUiCard(entry, baseIndex);
                return;
            }
            if (!selectable) return;
            if (GUI.Button(checkbox, GUIContent.none, GUIStyle.none)) ActivateStationCard(unit, additive: true);
            if (GUI.Button(card, GUIContent.none, GUIStyle.none)) ActivateStationCard(unit, additive);
        }

        private void BringUiCard(UiCardEntry entry, int baseIndex)
        {
            if (entry.Air is { } air) TransferHudAircraft(air, baseIndex);
            else if (entry.Truck >= 0) TransferHudTruck(entry.Truck, baseIndex);
        }

        // ── 명령 칸 ─────────────────────────────────────────────────

        private readonly struct UiCommand
        {
            public readonly string Name, Hotkey;
            public readonly Action Action;
            public readonly bool Active, Enabled;
            public readonly GuidanceTarget Target;
            public UiCommand(string name, string hotkey, Action action, bool active = false, bool enabled = true,
                GuidanceTarget target = GuidanceTarget.None)
            { Name = name; Hotkey = hotkey; Action = action; Active = active; Enabled = enabled; Target = target; }
        }

        private static bool UiAll(IReadOnlyList<Unit> units, Func<Unit, bool> test)
        {
            if (units.Count == 0) return false;
            foreach (Unit unit in units) if (!test(unit)) return false;
            return true;
        }

        /// <summary>
        /// 지금 고른 장비가 <b>모두</b> 할 수 있는 명령(종류가 섞이면 공통 명령만). 명령 이름과 단축키는 게임에 실제로 있는 것이다 — 없는 명령은 만들지 않았다.
        /// 단축키가 없는 명령(위치 보기 · 훈련 · 다른 기지로 보내기 · 강화)은 단축키 자리에 짧은 설명을 쓴다.
        /// </summary>
        private List<UiCommand> BuildUiCommands()
        {
            var list = new List<UiCommand>();
            IReadOnlyList<Unit> sel = unitManager.Selected;
            if (sel.Count == 0) return list;
            if (UiAll(sel, u => !u.Lost && u is FireTruck or CrewSquad or Bulldozer or Aircraft { UsesLine: false }))
                list.Add(new UiCommand("지점 명령", "우클릭", () => SetHudOrder(HudOrder.Point), hudOrder == HudOrder.Point));
            if (UiAll(sel, u => u is FireTruck) && !UiAll(sel, u => u is WaterTender))   // 급수차는 안 쏜다
                list.Add(new UiCommand("예방 살수", "T", ToggleSprayAim, sprayAimMode));
            if (UiAll(sel, u => u is FireTruck))
            {
                // 2026-12-23 — 일반 소방차 · 급수차는 호스 연결(V), 사다리차만 골랐으면 가까운 소화전으로.
                if (grid.CityControls && !UiAll(sel, u => u is LadderTruck))
                    list.Add(new UiCommand("급수", "V · 호스 연결", ToggleSupplyConnect, hoseSupplyMode));
                else list.Add(new UiCommand("급수", "가까운 소화전", RefillHudSelection));
            }
            if (CrewButtonState(out string crewKey, out bool crewActive, out bool crewEnabled))
                list.Add(new UiCommand("건물 진입", crewKey, ToggleCrewEntry, crewActive, crewEnabled));
            if (UiAll(sel, u => u is FireTruck or Aircraft { HomeStation: not null }))
                list.Add(new UiCommand("귀소", "기지 우클릭", ReturnHudSelection));
            if (UiAll(sel, u => u is CrewSquad))
                list.Add(new UiCommand("방화선", "우드래그", () => SetHudOrder(HudOrder.Firebreak), hudOrder == HudOrder.Firebreak));
            if (UiAll(sel, u => u is Aircraft { UsesLine: true }))
                list.Add(new UiCommand("선 투하", "우드래그", () => SetHudOrder(HudOrder.AerialLine), hudOrder == HudOrder.AerialLine));
            if (InWinter && UiAll(sel, u => u is CrewSquad))
                list.Add(new UiCommand("계획 소각", "P", BeginPrescribedBurnOrder, hudOrder == HudOrder.PrescribedBurn,
                    target: GuidanceTarget.BurnTool));
            list.Add(new UiCommand("긴급 이탈", "X", RetreatSelection));
            if (sel.Count == 1)
            {
                Unit one = sel[0];
                list.Add(new UiCommand("위치 보기", "카메라 이동", () => ShowUnitLocation(one), enabled: !one.Lost));
                if (one is FireTruck truck && profile.Garages.Count > 0 && !truck.Lost)
                {
                    int index = UiTruckIndex(truck);
                    if (index >= 0) list.Add(new UiCommand("다른 기지로", "보내기", () => { pendingTransfer = index; airTransfer = null; }));
                }
                else if (one is Aircraft { HomeStation: not null } craft && !craft.Lost)
                    list.Add(new UiCommand("다른 기지로", "보내기", () => { airTransfer = (craft.Kind, craft.FleetOrdinal); pendingTransfer = -1; }));
            }
            if (InWinter && UiAll(sel, u => u is FireTruck or CrewSquad or Bulldozer && !u.Lost && !u.IsTraining &&
                    session.TrainingOf(u).level < config.WinterTrainingLevelLimit))
            {
                int total = 0;
                foreach (Unit unit in sel) total += config.WinterTrainingCost(session.TrainingOf(unit).level);
                bool can = profile.Points >= total && mission.Season.RemainingGameMinutes >= config.WinterTrainingGameMinutes;
                list.Add(new UiCommand("훈련", $"{total:N0}점", TrainUiSelection, enabled: can));
            }
            if (UiAll(sel, u => u is FireTruck or CrewSquad or Bulldozer))
                list.Add(new UiCommand("강화 · 훈련", "업그레이드 열기", () => OpenUpgradeWindow(0, new List<Unit>(unitManager.Selected))));
            return list;
        }

        private int UiTruckIndex(FireTruck truck)
        {
            for (int i = 0; i < unitManager.Trucks.Count; i++) if (unitManager.Trucks[i] == truck) return i;
            return -1;
        }

        private void TrainUiSelection()
        {
            var targets = new List<Unit>(unitManager.Selected);
            foreach (Unit unit in targets) TryTrainFromStation(unit);
        }

        private static string UiSelectionTitle(IReadOnlyList<Unit> sel, bool mixed)
        {
            var counts = new SortedDictionary<string, int>();
            foreach (Unit unit in sel)
            {
                string type = UnitTypeName(unit);
                counts.TryGetValue(type, out int n);
                counts[type] = n + 1;
            }
            var parts = new List<string>();
            foreach (var pair in counts) parts.Add($"{pair.Key} {pair.Value}대");
            return $"{string.Join(" · ", parts)} 선택 · {(mixed ? "공통 명령" : "할 수 있는 명령")}";
        }

        private void DrawUiCommands(Rect panel)
        {
            UiPanelBox(panel);
            IReadOnlyList<Unit> sel = unitManager.Selected;
            Rect inner = HudInset(panel, 6f);
            if (sel.Count == 0)
            {
                UiLabel(new Rect(inner.x, inner.y, inner.width, 30f), "장비 카드를 눌러 고르세요", UiText, UiFontBig);
                UiLabel(new Rect(inner.x, inner.y + 34f, inner.width, 24f), "고르면 할 수 있는 명령이 여기 나와요", UiMuted, UiCommandTitleFont);
                return;
            }
            bool mixed = false;
            string firstType = UnitTypeName(sel[0]);
            foreach (Unit unit in sel) if (UnitTypeName(unit) != firstType) mixed = true;
            UiLabel(new Rect(inner.x, inner.y, inner.width, 24f), UiSelectionTitle(sel, mixed), UiText, UiCommandTitleFont);

            Rect gridArea = new(inner.x, inner.y + 28f, inner.width, inner.height - 28f);
            if (pendingTransfer >= 0 || airTransfer != null)
            {
                DrawUiTransferChooser(gridArea);
                return;
            }
            List<UiCommand> commands = BuildUiCommands();
            int columns = commands.Count > 9 ? 4 : 3;   // 「건물 진입」이 더해져 10개가 되면 네 줄 대신 넷씩
            float gap = 4f, width = (gridArea.width - gap * (columns - 1)) / columns;
            // 명령이 여섯 개 이하면 두 줄(버튼 높이 최대 64), 일곱 개 이상이면 세 줄이 칸 안에 들어가게 버튼이 낮아진다.
            int rows = Mathf.Clamp((commands.Count + columns - 1) / columns, 1, 3);
            float buttonHeight = Mathf.Min(UiCommandButtonMax, (gridArea.height - gap * (rows - 1)) / rows);
            for (int i = 0; i < commands.Count; i++)
            {
                int row = i / columns;
                if (row >= 3) break;
                var button = new Rect(gridArea.x + (i % columns) * (width + gap), gridArea.y + row * (buttonHeight + gap), width, buttonHeight);
                UiCommand command = commands[i];
                if (command.Target != GuidanceTarget.None && !shopOpen) RegisterGuidanceTarget(command.Target, button);
                if (UiCommandButton(button, command)) command.Action();
            }
        }

        private bool UiCommandButton(Rect rect, UiCommand command)
        {
            EnsureHudStyles();
            bool hover = command.Enabled && !shopOpen && rect.Contains(Event.current.mousePosition);
            Color fill = !command.Enabled ? Color.Lerp(UiButtonFill, UiPanelSolid, .55f) :
                command.Active ? new Color(.16f, .38f, .66f) : hover ? Color.Lerp(UiButtonFill, Color.white, .14f) : UiButtonFill;
            if (uiLayoutButtons != null && Event.current.type == EventType.Repaint) uiLayoutButtons.Add((command.Name, UiScreenRect(rect)));
            DrawFlat(rect, fill);
            if (command.Active) DrawFrame(rect, UiBlue, 2f);
            Color ink = command.Enabled ? UiText : UiMuted;
            float textTop = rect.y + (rect.height - 46f) * .5f;   // 이름(24) + 단축키(22)를 버튼 높이 가운데에
            UiLabel(new Rect(rect.x + 2f, textTop, rect.width - 4f, 24f), command.Name, ink, UiCommandNameFont, TextAnchor.MiddleCenter);
            UiLabel(new Rect(rect.x + 2f, textTop + 24f, rect.width - 4f, 22f), command.Hotkey,
                command.Enabled ? new Color(.80f, .85f, .92f) : UiMuted, UiCommandKeyFont, TextAnchor.MiddleCenter);
            return command.Enabled && GUI.Button(rect, GUIContent.none, GUIStyle.none);
        }

        private void DrawUiTransferChooser(Rect area)
        {
            var targets = new List<(string name, Action action)>();
            if (pendingTransfer >= 0)
            {
                for (int i = 0; i <= profile.Garages.Count; i++)
                {
                    int destination = i;
                    if (destination == profile.TruckStationOf(pendingTransfer)) continue;
                    targets.Add(($"{StationName(destination)}로", () => TransferHudTruck(pendingTransfer, destination)));
                }
            }
            else if (airTransfer is { } selection)
            {
                foreach (FireStation destination in session.AirSites)
                {
                    int id = destination.AirStationId;
                    if (!profile.OwnsAirStation(id) || id == UiActiveBase || !profile.StationAcceptsAircraft(id, selection.kind)) continue;
                    targets.Add(($"{destination.AirStationName}로", () => TransferHudAircraft(selection, id)));
                }
            }
            targets.Add(("보내기 취소", () => { pendingTransfer = -1; airTransfer = null; }));
            const int columns = 3;
            float gap = 5f, width = (area.width - gap * 2f) / 3f;
            for (int i = 0; i < targets.Count && i < 9; i++)
            {
                var button = new Rect(area.x + (i % columns) * (width + gap), area.y + (i / columns) * (44f + gap), width, 44f);
                if (UiButton(button, targets[i].name, size: UiTabFont)) targets[i].action();
            }
        }
    }
}
