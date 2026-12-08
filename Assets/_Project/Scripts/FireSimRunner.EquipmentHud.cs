using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Units;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private static readonly string[] EquipmentTabNames = { "지상 장비", "항공", "업그레이드", "기지" };
        private const float StationCardHeight = 148f;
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
            Rect outer = HudShopRect;
            HudBackground(outer);
            Rect body = HudInset(outer, 10f);
            HudLabel(new Rect(body.x, body.y, body.width - 84f, HudLine), "장비 상점");
            if (HudButton(new Rect(body.xMax - 76f, body.y, 76f, HudLine), "닫기")) CloseShop();
            Rect header = HudRow(body, HudLine + 4f);
            for (int i = 0; i < EquipmentTabNames.Length; i++)
            {
                string label = (int)equipmentTab == i ? $"● {EquipmentTabNames[i]}" : EquipmentTabNames[i];
                if (HudButton(HudColumn(header, i, EquipmentTabNames.Length), label)) SetEquipmentTab((EquipmentTab)i);
            }

            Rect view = new(body.x, body.y + 58f, body.width, body.height - 88f);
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
            bool bought = site != null && (site.IsAirStation ? profile.OwnsAirStation(siteId) : siteId > 0);
            string name = site == null ? item.displayName :
                site.IsAirStation ? site.AirStationName : bought ? StationName(siteId) : $"소방서 후보지 {candidate + 1}";
            HudLabel(HudRow(specs, 0), name);
            var stats = EquipmentStats(item.kind);
            HudLabel(HudRow(specs, HudLine), stats.first);
            HudLabel(HudRow(body, HudLine * 3), stats.second);
            DrawHudValue(body, HudLine * 4, ShopQuantity(item.kind), bought ? "구매 완료" : BuyStatus(item));

            int price = profile.PriceOf(item.kind);
            bool blockedGarage = site is { Kind: StationKind.Garage, HasGarageAccess: false };
            bool available = price >= 0 && price <= profile.Points && !bought && !blockedGarage;
            Rect actions = HudRow(body, HudLine * 5 - 2f, 24f);
            if (site != null && HudButton(HudColumn(actions, 0, 2), "위치 보기"))
            {
                FocusOnGarage(site);
                CloseShop();
            }
            Rect purchase = site == null ? actions : HudColumn(actions, 1, 2);
            if (HudButton(purchase, blockedGarage ? "출입로 없음" : "구매", available))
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
                openedStation = pendingTransfer = upgradeTruck = -1;
                bringTruck = false;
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
                bringTruck = !bringTruck;
                pendingTransfer = upgradeTruck = -1;
                stationScroll = Vector2.zero;
            }
            HudLabel(HudRow(body, body.height - HudLine), stationNotice);

            Rect view = new(body.x, body.y + 62f, body.width, body.height - 92f);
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
            var thumb = new Rect(body.x, body.y, 68f, 66f);
            UpgradeKind kind = ItemFor(unit);
            DrawEquipmentImage(thumb, kind);
            Rect info = new(thumb.xMax + 6f, body.y, body.xMax - thumb.xMax - 6f, body.height);
            string state = unit is FireTruck vehicle ?
                vehicle.Lost ? "소실" : vehicle.StorageStation != station ? "다음 편성" : vehicle.IsStored ? "대기" : "출타"
                : unit == null ? "다음 편성" : unit.StatusText;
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
            if (truck < 0)
            {
                HudLabel(HudRow(body, 67f, 22f), "기지 이동은 아직 소방차만 가능");
                if (HudFunctionButton(HudColumn(controls, 0, 2), "위치 보기", HudFunction.Command, !unit.Lost)) ShowUnitLocation(unit);
                if (HudFunctionButton(HudColumn(controls, 1, 2), "선택", HudFunction.Command, !unit.Lost)) SelectHudUnit(unit);
                return;
            }
            bool live = unit is FireTruck { Lost: false };
            Rect movement = HudRow(body, body.height - 48f, 22f);
            if (HudFunctionButton(HudColumn(movement, 0, 3), "위치 보기", HudFunction.Command, live)) ShowUnitLocation(unit);
            if (HudFunctionButton(HudColumn(movement, 1, 3), "선택", HudFunction.Command, live)) SelectHudUnit(unit);
            if (HudFunctionButton(HudColumn(movement, 2, 3), "귀소", HudFunction.Command, unit is FireTruck { IsStored: false, Lost: false } v && v.StorageStation == station)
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

        private void SelectHudUnit(Unit unit)
        {
            unitManager.SelectOnly(unit);
            followTarget = null;
        }
    }
}
