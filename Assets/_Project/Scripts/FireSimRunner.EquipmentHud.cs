using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Units;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private static readonly string[] EquipmentTabNames = { "지상 장비", "항공", "업그레이드", "기지", "시설" };
        private const float StationCardHeight = 164f;
        private const float StationCheckboxSize = 32f;
        private const float EquipmentCardHeight = 154f;

        private static EquipmentTab TabFor(UpgradeKind kind) => kind switch
        {
            UpgradeKind.ExtraTruck or UpgradeKind.ExtraCrew or UpgradeKind.ExtraDozer => EquipmentTab.Ground,
            UpgradeKind.LightHeli or UpgradeKind.MediumHeli or UpgradeKind.Seat or UpgradeKind.Lat or UpgradeKind.Scooper => EquipmentTab.Air,
            UpgradeKind.GarageStation or UpgradeKind.HelipadStation or UpgradeKind.RunwayStation => EquipmentTab.Stations,
            _ => EquipmentTab.Upgrades,
        };

        private void SetEquipmentTab(EquipmentTab tab)
        {
            equipmentTab = tab;
            equipmentScroll = Vector2.zero;
            shopMessage = "";
        }

        private void ClickEquipmentTab(EquipmentTab tab)
        {
            SetEquipmentTab(tab);
            if (tab == EquipmentTab.Facilities) AdvanceWinterTutorial(WinterTutorialStep.FacilitiesTab);
        }

        private static UpgradeKind ItemFor(Unit unit) => unit switch
        {
            CrewSquad => UpgradeKind.ExtraCrew,
            Bulldozer => UpgradeKind.ExtraDozer,
            Aircraft { Kind: AircraftKind.LightHeli } => UpgradeKind.LightHeli,
            Aircraft { Kind: AircraftKind.MediumHeli } => UpgradeKind.MediumHeli,
            Aircraft { Kind: AircraftKind.Seat } => UpgradeKind.Seat,
            Aircraft { Kind: AircraftKind.Lat } => UpgradeKind.Lat,
            Aircraft => UpgradeKind.Scooper,
            _ => UpgradeKind.ExtraTruck,
        };

        private static readonly UpgradeKind[] TruckUpgrades =
            { UpgradeKind.TankCapacity, UpgradeKind.SprayRate, UpgradeKind.MoveSpeed };

        private string ShopQuantity(UpgradeKind kind) => kind switch
        {
            UpgradeKind.ExtraTruck => $"보유 {profile.TruckCountFor(config):N0}대",
            UpgradeKind.ExtraCrew => $"보유 {profile.CrewSquadCount:N0}분대",
            UpgradeKind.ExtraDozer => $"보유 {profile.DozerCount:N0}대",
            UpgradeKind.LightHeli => $"보유 {profile.LightHeliCount:N0}대",
            UpgradeKind.MediumHeli => $"보유 {profile.MediumHeliCount:N0}대",
            UpgradeKind.Seat => $"보유 {profile.SeatCount:N0}대",
            UpgradeKind.Lat => $"보유 {profile.LatCount:N0}대",
            UpgradeKind.Scooper => $"보유 {profile.ScooperCount:N0}대",
            UpgradeKind.GarageStation => $"보유 {profile.Garages.Count:N0}곳",
            UpgradeKind.HelipadStation or UpgradeKind.RunwayStation => $"보유 {profile.LevelOf(kind):N0}곳",
            _ => $"보유 단계 {profile.LevelOf(kind)}",
        };

        private (string first, string second) EquipmentStats(UpgradeKind kind, Unit unit = null)
        {
            string Speed(float cells) => $"이동 속도 {SpeedKmh(cells * config.EffectiveUnitSpeedScale):F0}km/h";
            string Capacity(float litres) => $"적재 용량 {litres:N0}L";
            (string, string) Air(AircraftKind type, float capacity) => (Capacity(capacity), Speed(config.AircraftSpeedFor(type)));
            return kind switch
            {
                UpgradeKind.ExtraTruck => (Capacity(unit is FireTruck truck ? truck.WaterCapacity : config.TruckWaterCapacity + profile.WaterCapacityBonus),
                    $"{Speed(config.TruckSpeedCellsPerSecond * profile.MoveSpeedMultiplier)} · 사거리 {config.SprayRangeCells * config.CellSizeMeters:N0}m"),
                UpgradeKind.ExtraCrew => (Speed(config.CrewSpeedCellsPerSecond * profile.MoveSpeedMultiplier), $"방화선 폭 {unitManager.CrewFirebreakWidth}셀"),
                UpgradeKind.ExtraDozer => (Speed(config.DozerSpeedCellsPerSecond), $"방화선 폭 {config.DozerFirebreakWidthCells}셀"),
                UpgradeKind.LightHeli => Air(AircraftKind.LightHeli, config.LightHeliWater),
                UpgradeKind.MediumHeli => Air(AircraftKind.MediumHeli, config.MediumHeliWater),
                UpgradeKind.Seat => Air(AircraftKind.Seat, config.SeatRetardant),
                UpgradeKind.Lat => Air(AircraftKind.Lat, config.LatWater),
                UpgradeKind.Scooper => Air(AircraftKind.Scooper, config.ScooperWater),
                UpgradeKind.GarageStation => ($"소방차 {profile.GarageCapacity}대 수용", ""),
            UpgradeKind.HelipadStation or UpgradeKind.RunwayStation => ($"항공기 {profile.AirStationCapacity(kind)}대 수용", ""),
                _ => (profile.CurrentEffectText(kind, config), ""),
            };
        }

        private string BuyStatus(ShopItem item)
        {
            if (profile.CurrentYear < item.unlockYear) return $"{item.unlockYear}년차 해금";
            int cost = profile.PriceOf(item.kind);
            return cost >= 0 ? $"{cost:N0}점" : "최대";
        }

        private void DrawEquipmentImage(Rect rect, UpgradeKind kind)
        {
            Texture2D icon = UpgradeIcon(kind);
            if (icon != null)
            {
                // 업그레이드 항목은 그 기능의 아이콘 — 모델 그림과 같은 청사진 배경 위에 가운데로.
                DrawFlat(rect, gridRenderer.Palette.BlueprintBackgroundColor);
                float side = Mathf.Min(rect.width, rect.height) * .78f;
                GUI.DrawTexture(new Rect(rect.center.x - side * .5f, rect.center.y - side * .5f, side, side), icon, ScaleMode.ScaleToFit, true);
                return;
            }
            Texture thumbnail = gridRenderer.UnitModels.EquipmentThumbnail(kind);
            if (thumbnail != null) GUI.DrawTexture(rect, thumbnail, ScaleMode.ScaleToFit, false);
        }

        private void DrawEquipmentShop()
        {
            session.SyncShopYear();
            Rect outer = EquipmentShopRect;
            HudBackground(outer);
            Rect body = HudInset(outer, 10f);
            HudLabel(new Rect(body.x, body.y, body.width - 84f, HudLine), "장비 상점");
            if (HudButton(new Rect(body.xMax - 76f, body.y, 76f, HudLine), "닫기")) CloseShop();
            Rect header = HudRow(body, HudLine + 4f);
            int tabs = InWinter ? EquipmentTabNames.Length : EquipmentTabNames.Length - 1;
            if ((int)equipmentTab >= tabs) SetEquipmentTab(EquipmentTab.Ground);
            for (int i = 0; i < tabs; i++)
            {
                string label = (int)equipmentTab == i ? $"● {EquipmentTabNames[i]}" : EquipmentTabNames[i];
                Rect tab = HudColumn(header, i, tabs);
                if ((EquipmentTab)i == EquipmentTab.Facilities) RegisterGuidanceTarget(GuidanceTarget.Facilities, tab);
                if (HudButton(tab, label)) ClickEquipmentTab((EquipmentTab)i);
            }

            Rect view = new(body.x, body.y + 58f, body.width, body.height - 88f);
            if (equipmentTab == EquipmentTab.Facilities)
            {
                DrawVillageFacilityShop(view);
                return;
            }
            float width = view.width - 18f;
            int count = 0;
            List<ShopItem> items = new();
            var sites = equipmentTab == EquipmentTab.Stations ? session.StationSites : null;
            if (equipmentTab == EquipmentTab.Stations) count = sites.Count;
            else
                foreach (ShopItem item in session.Catalog.Items)
                    if (item != null && item.maxLevel > 0 && TabFor(item.kind) == equipmentTab) items.Add(item);
            if (equipmentTab != EquipmentTab.Stations) count = items.Count;
            const int columns = 3;
            equipmentScroll = GUI.BeginScrollView(view, equipmentScroll,
                new Rect(0, 0, width, Mathf.Max(view.height, ((count + columns - 1) / columns) * (EquipmentCardHeight + HudGap))));
            for (int i = 0; i < count; i++)
            {
                Rect card = HudColumn(new Rect(0, (i / columns) * (EquipmentCardHeight + HudGap), width, EquipmentCardHeight),
                    i % columns, columns);
                if (equipmentTab == EquipmentTab.Stations)
                {
                    ShopItem garage = session.Catalog.Find(sites[i].FacilityItem);
                    if (garage != null) DrawEquipmentCard(card, garage, i, sites[i]);
                }
                else DrawEquipmentCard(card, items[i]);
            }
            GUI.EndScrollView();
            Rect status = HudRow(body, body.height - HudLine);
            HudLabel(HudColumn(status, 0, 2), shopMessage);
            DrawHudShellNotice(HudColumn(status, 1, 2));
        }

        private void DrawEquipmentCard(Rect card, ShopItem item, int candidate = -1, FireStation site = null)
        {
            GUI.Box(card, GUIContent.none);
            Rect body = HudInset(card, 7f);
            Rect thumb = new(body.x, body.y, 86f, 62f);
            DrawEquipmentImage(thumb, item.kind);
            Rect specs = new(thumb.xMax + 8f, body.y, body.xMax - thumb.xMax - 8f, body.height);
            int siteId = site != null ? StationId(site) : 0;
            bool bought = site != null && OwnsStationSite(site);
            string name = site == null ? item.displayName :
                site.IsAirStation ? site.AirStationName : bought ? StationName(siteId) : $"소방서 {candidate + 1}";
            HudLabel(HudRow(specs, 0), name);
            var stats = EquipmentStats(item.kind);
            HudLabel(HudRow(specs, HudLine), stats.first);
            HudLabel(HudRow(body, HudLine * 3), stats.second);
            DrawHudValue(body, HudLine * 4, ShopQuantity(item.kind), bought ? "인수 완료" : BuyStatus(item));

            int price = profile.PriceOf(item.kind);
            bool locked = site != null && !bought && session.IsStationRegionLocked(site);
            bool blockedGarage = site is { Kind: StationKind.Garage, HasGarageAccess: false };
            bool available = price >= 0 && price <= profile.Points && !bought && !blockedGarage && !locked;
            Rect actions = HudRow(body, HudLine * 5 - 2f, 24f);
            if (site != null && HudButton(HudColumn(actions, 0, 2), "위치 보기"))
            {
                FocusOnGarage(site);
                CloseShop();
            }
            Rect purchase = site == null ? actions : HudColumn(actions, 1, 2);
            bool firstAircraftAttempt = site == null && PlayerProfile.IsAircraftItem(item.kind) &&
                TutorialSystemsEnabled && !UserSettings.Current.disableTips && !SituationTipSeen(SituationTip.AircraftPurchase);
            string action = site == null ? "구매" : locked ? "구역 잠김" : blockedGarage ? "출입로 없음" : "인수";
            if (HudButton(purchase, action, available || firstAircraftAttempt))
            {
                if (site is { IsAirStation: true }) { session.TryBuyAirStation(siteId, out shopMessage); shopMessage = Retime(shopMessage); }
                else if (site != null) BuyGarageFromPanel(site.Cell);
                else BuyItem(item);
            }
        }

        private void DrawHudStation()
        {
            FireStation station = HudStation(openedStation);
            if (station == null) return;
            session.SyncShopYear();
            Rect outer = HudStationRect;
            HudPanelBackground(outer);
            Rect body = HudInset(outer, 8f);
            DrawStationCardOrderHeader(body);
            if (station.IsAirStation)
            {
                DrawAirStationContents(body, station);
                return;
            }
            int assigned = profile.TrucksAtStation(openedStation, config);
            HudLabel(new Rect(body.x, body.y, body.width - 180f, HudLine), openedStation == 0 ?
                $"본부 · {assigned}대" : $"{StationName(openedStation)} · {assigned}/{profile.GarageCapacity}대");
            if (HudFunctionButton(new Rect(body.xMax - 176f, body.y, 108f, HudLine), "전체 귀소", HudFunction.Command, HasAwayTrucks(station)))
                ReturnHudStationTrucks(openedStation);
            if (HudFunctionButton(new Rect(body.xMax - 62f, body.y, 62f, HudLine), "닫기", HudFunction.Command))
            {
                CloseHudStation();
                return;
            }

            ShopItem truckItem = session.Catalog.Find(UpgradeKind.ExtraTruck);
            if (truckItem != null)
            {
                HudLabel(new Rect(body.x, body.y + 30f, 136f, HudLine), "이 기지에 장비 구매");
                if (HudFunctionButton(new Rect(body.x + 136f, body.y + 30f, 137f, HudLine), $"소방차 · {BuyStatus(truckItem)}", HudFunction.Purchase))
                    BuyHudTruck(openedStation);
            }
            if (HudFunctionButton(new Rect(body.x + 279f, body.y + 30f, body.width - 279f, HudLine), bringTruck ? "가져오기 닫기" : "가져오기", HudFunction.Assign))
            {
                ClearStationCardOrders();
                bringTruck = !bringTruck;
                pendingTransfer = upgradeTruck = -1;
                stationScroll = Vector2.zero;
            }
            HudLabel(HudRow(body, body.height - HudLine), stationNotice);

            Rect view = StationCardScrollRect(body);
            var roster = new List<(int index, Unit unit)>();
            for (int i = 0; i < profile.TruckCountFor(config); i++)
            {
                bool here = profile.TruckStationOf(i) == openedStation;
                if (here == bringTruck) continue;
                roster.Add((i, i < unitManager.Trucks.Count ? unitManager.Trucks[i] : null));
            }
            if (openedStation == 0 && !bringTruck)
                foreach (Unit unit in unitManager.Units)
                    if (HeadquartersPanelUnit(unit)) roster.Add((-1, unit));

            float width = view.width - 17f;
            float transferHeight = pendingTransfer >= 0 ? HudLine * (profile.Garages.Count + 1) : 0;
            float upgradeHeight = upgradeTruck >= 0 ? HudLine * (TruckUpgrades.Length + 1) : 0;
            float contentHeight = Mathf.Max(view.height, roster.Count * (StationCardHeight + HudGap) + transferHeight + upgradeHeight);
            stationScroll = GUI.BeginScrollView(view, stationScroll, new Rect(0, 0, width, contentHeight));
            float y = 0;
            if (pendingTransfer >= 0)
            {
                for (int i = 0; i <= profile.Garages.Count; i++)
                {
                    if (i == openedStation) continue;
                    if (HudFunctionButton(new Rect(0, y, width, 21f), $"{StationName(i)}로 보내기", HudFunction.Assign))
                        TransferHudTruck(pendingTransfer, i);
                    y += HudLine;
                }
                if (HudFunctionButton(new Rect(0, y, width, 21f), "보내기 취소", HudFunction.Assign)) pendingTransfer = -1;
                y += HudLine;
            }
            if (upgradeTruck >= 0)
            {
                foreach (UpgradeKind kind in TruckUpgrades)
                {
                    ShopItem item = session.Catalog.Find(kind);
                    if (item == null) continue;
                    if (HudFunctionButton(new Rect(0, y, width, 21f), $"{item.displayName} · {BuyStatus(item)}", HudFunction.Purchase))
                    {
                        BuyItem(item);
                        stationNotice = shopMessage;
                    }
                    y += HudLine;
                }
                if (HudFunctionButton(new Rect(0, y, width, 21f), "업그레이드 닫기", HudFunction.Command)) upgradeTruck = -1;
                y += HudLine;
            }
            foreach (var entry in roster)
            {
                DrawStationCard(new Rect(0, y, width, StationCardHeight), entry.index, entry.unit, station);
                y += StationCardHeight + HudGap;
            }
            if (roster.Count == 0) HudLabel(new Rect(0, y, width, HudLine), "표시할 장비가 없습니다.");
            GUI.EndScrollView();
        }

        private bool HasAwayTrucks(FireStation station)
        {
            foreach (FireTruck truck in unitManager.Trucks)
                if (!truck.Lost && !truck.IsStored && truck.StorageStation == station) return true;
            return false;
        }

        private static bool HeadquartersPanelUnit(Unit unit) => unit is not FireTruck and not Aircraft { HomeStation: not null };

        private void DrawStationCard(Rect card, int truck, Unit unit, FireStation station)
        {
            DrawFlat(card, HudPanelCardColor);
            Rect body = HudInset(card, 6f);
            Rect thumb = StationCardImageRect(body);
            UpgradeKind kind = ItemFor(unit);
            DrawEquipmentImage(thumb, kind);
            Rect info = StationCardTextRect(body, thumb);
            string state = unit is FireTruck vehicle ?
                vehicle.Lost ? "소실" : vehicle.StorageStation != station ? "다음 편성" : vehicle.IsStored ? "대기" : "출타"
                : unit == null ? "다음 편성" : unit.StatusText;
            if (unit?.IsTraining == true) state = "훈련 중";
            string name = unit?.Name ?? StationTruckName(truck);
            HudLabel(HudRow(info, 0), $"{name} · {(unit == null ? "소방차" : UnitTypeName(unit))} · {state}");
            var stats = EquipmentStats(kind, unit);
            HudLabel(HudRow(info, 22f), stats.first);
            HudLabel(HudRow(info, 44f), stats.second);
            Rect controls = HudRow(body, body.height - 22f, 22f);
            if (bringTruck)
            {
                if (HudFunctionButton(controls, $"{StationName(profile.TruckStationOf(truck))}에서 가져오기", HudFunction.Assign))
                    TransferHudTruck(truck, openedStation);
                return;
            }
            if (unit is FireTruck or CrewSquad or Bulldozer)
            {
                float offset = truck < 0 ? 89f : 67f;
                DrawTrainingControls(HudRow(info, offset, 22f), unit);
            }
            if (truck < 0)
            {
                HudLabel(StationCardRestrictionRect(info), "기지 이동은 아직 소방차만 가능");
                DrawStationCardSelection(card, body, controls.y, unit);
                if (HudFunctionButton(controls, "위치 보기", HudFunction.Command, !unit.Lost)) ShowUnitLocation(unit);
                return;
            }
            bool live = unit is FireTruck { Lost: false };
            Rect movement = HudRow(body, body.height - 48f, 22f);
            DrawStationCardSelection(card, body, movement.y, unit);
            if (HudFunctionButton(HudColumn(movement, 0, 2), "위치 보기", HudFunction.Command, live)) ShowUnitLocation(unit);
            if (HudFunctionButton(HudColumn(movement, 1, 2), "귀소", HudFunction.Command, unit is FireTruck { IsStored: false, Lost: false } v && v.StorageStation == station)
                && ReturnHudTruck((FireTruck)unit, station)) ReportUnitOrder("소방서로 복귀");
            if (HudFunctionButton(HudColumn(controls, 0, 2), "다른 기지로 보내기", HudFunction.Assign, profile.Garages.Count > 0))
            {
                pendingTransfer = truck;
                upgradeTruck = -1;
                stationScroll = Vector2.zero;
            }
            if (HudFunctionButton(HudColumn(controls, 1, 2), "업그레이드", HudFunction.Purchase))
            {
                upgradeTruck = truck;
                pendingTransfer = -1;
                stationScroll = Vector2.zero;
            }
        }

        private void DrawTrainingControls(Rect row, Unit unit)
        {
            var (level, remaining) = session.TrainingOf(unit);
            int limit = config.WinterTrainingLevelLimit;
            HudLabel(HudColumn(row, 0, 2), $"훈련 {level}/{limit}단계");
            Rect action = HudColumn(row, 1, 2);
            if (unit.IsTraining)
                HudLabel(action, $"{Mathf.CeilToInt(remaining)}분 남음");
            else if (InWinter && !unit.Lost && level < limit)
            {
                int price = config.WinterTrainingCost(level);
                Rect view = StationCardScrollRect(HudInset(HudStationRect, 8f));
                Rect visibleAction = new(view.position + action.position - stationScroll, action.size);
                if (visibleAction.yMin >= view.yMin && visibleAction.yMax <= view.yMax && profile.Points >= price &&
                    mission.Season.RemainingGameMinutes >= config.WinterTrainingGameMinutes)
                    RegisterGuidanceTarget(GuidanceTarget.Training, visibleAction);
                if (HudFunctionButton(action, $"훈련 · {price:N0}점", HudFunction.Purchase)) TryTrainFromStation(unit);
            }
        }

        private bool TryTrainFromStation(Unit unit)
        {
            if (!session.TryStartTraining(unit, out stationNotice)) return false;
            ClearStationCardOrders();
            AdvanceWinterTutorial(WinterTutorialStep.Train);
            return true;
        }

        private void SelectHudUnit(Unit unit)
        {
            unitManager.SelectOnly(unit);
            followTarget = null;
        }

        private readonly HashSet<Unit> checkedStationUnits = new();
        private bool stationCardOrderPending;

        private static Rect StationCardScrollRect(Rect panel) =>
            new(panel.x, panel.y + 86f, panel.width, panel.height - 116f);

        private void DrawStationCardOrderHeader(Rect panel)
        {
            Rect row = HudRow(panel, 56f);
            if (stationCardOrderPending)
                HudLabel(new Rect(row.x, row.y, row.width - 74f, row.height), "지도를 클릭해 이동 위치 지정 (취소: Esc)");
            if (checkedStationUnits.Count != 0)
                HudLabel(new Rect(row.xMax - 68f, row.y, 68f, row.height), $"{checkedStationUnits.Count}대 선택");
        }

        private static Rect StationCardImageRect(Rect body) => new(body.x, body.y + StationCheckboxSize + 4f, 68f, 66f);

        private static Rect StationCardTextRect(Rect body, Rect image) =>
            new(image.xMax + 6f, body.y, body.xMax - image.xMax - 6f, body.height);

        private static Rect StationCardCheckboxRect(Rect body) =>
            new(body.x, body.y, StationCheckboxSize, StationCheckboxSize);

        private static Rect StationCardRestrictionRect(Rect info) => HudRow(info, 67f, 22f);

        private static Rect StationCardClickRect(Rect card, float firstButtonY) =>
            new(card.x, card.y, card.width, firstButtonY - card.y);

        private void DrawStationCardSelection(Rect card, Rect body, float firstButtonY, Unit unit)
        {
            if (unit == null || unit.Lost || unit.IsTraining) return;
            if (unitManager.IsSelected(unit)) DrawFrame(card, HudOpenedFrameColor, 2f);

            bool wasChecked = unitManager.IsSelected(unit);
            bool additive = Event.current.shift;
            Rect checkbox = StationCardCheckboxRect(body);
            DrawFlat(checkbox, wasChecked ? HudOpenedFrameColor : HudAssignColor);
            DrawFlat(HudInset(checkbox, 2f), HudPanelColor);
            if (wasChecked) DrawFlat(HudInset(checkbox, 8f), HudOpenedFrameColor);
            if (GUI.Button(checkbox, GUIContent.none, GUIStyle.none))
                ActivateStationCard(unit, additive: true);

            // 버튼 행을 카드 본문 클릭 영역에서 제외한다. 체크박스는 별도 IMGUI 컨트롤이 먼저 입력을 받는다.
            if (GUI.Button(StationCardClickRect(card, firstButtonY), GUIContent.none, GUIStyle.none))
                ActivateStationCard(unit, additive);
        }

        // A Shift click and the checkbox share the same action, including selections made on the map.
        private void ActivateStationCard(Unit unit, bool additive)
        {
            if (!additive)
            {
                SelectStationCard(unit);
                return;
            }

            CopyStationChecksFromMap();
            ToggleStationCard(unit, !checkedStationUnits.Contains(unit));
        }

        private void CopyStationChecksFromMap()
        {
            checkedStationUnits.Clear();
            foreach (Unit unit in unitManager.Selected) checkedStationUnits.Add(unit);
        }

        private void KeepStationOrderAfterAdditiveSelection()
        {
            if (!stationCardOrderPending && checkedStationUnits.Count == 0) return;
            CopyStationChecksFromMap();
            stationCardOrderPending = checkedStationUnits.Count > 0;
        }

        private void SelectStationCard(Unit unit)
        {
            checkedStationUnits.Clear();
            SelectHudUnit(unit);
            ArmStationCardOrder();
        }

        private void ToggleStationCard(Unit unit, bool isChecked)
        {
            if (isChecked) checkedStationUnits.Add(unit);
            else checkedStationUnits.Remove(unit);
            unitManager.SelectCheckedUnits(checkedStationUnits);
            followTarget = null;
            ArmStationCardOrder();
        }

        private void ArmStationCardOrder()
        {
            SetHudOrder(HudOrder.None);
            stationCardOrderPending = unitManager.Selected.Count != 0;
        }

        private void ClearStationCardOrders()
        {
            checkedStationUnits.Clear();
            stationCardOrderPending = false;
        }

        private void CloseHudStation()
        {
            ClearStationCardOrders();
            openedStation = pendingTransfer = upgradeTruck = -1;
            bringTruck = false;
            airTransfer = null;
        }
    }
}
