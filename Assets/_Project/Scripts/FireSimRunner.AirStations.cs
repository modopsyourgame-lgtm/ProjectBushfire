using System.Collections.Generic;
using Bushfire.Game;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private (AircraftKind kind, int ordinal)? airTransfer;

        private bool HasSelectedStationAircraft()
        {
            foreach (Unit unit in unitManager.Selected)
                if (unit is Aircraft { HomeStation: not null, Lost: false }) return true;
            return false;
        }

        private int StationReadyCount(int index)
        {
            if (index < unitManager.Stations.Count) return StoredTruckCount(unitManager.Stations[index]);
            int count = 0;
            foreach (Aircraft aircraft in unitManager.Aircraft)
                if (!aircraft.Lost && aircraft.AtBase && aircraft.HomeStation?.AirStationId == index) count++;
            return count;
        }

        private bool CanReturnAircraft(Aircraft aircraft, FireStation station = null) =>
            aircraft is { HomeStation: not null, Lost: false, AtBase: false } &&
            (station == null || aircraft.HomeStation.AirStationId == station.AirStationId);

        private bool ReturnStationAircraft(Aircraft aircraft, FireStation station = null)
        {
            if (!CanReturnAircraft(aircraft, station)) return false;
            if (session.IsStationRegionLocked(aircraft.HomeStation))
            {
                RefuseLockedRegion();
                return false;
            }
            aircraft.OrderEmergencyRetreat(grid, config);
            return true;
        }

        private string ReturnSelectedAircraftTo(FireStation station)
        {
            bool ordered = false;
            foreach (Unit unit in unitManager.Selected)
                if (unit is Aircraft aircraft) ordered |= ReturnStationAircraft(aircraft, station);
            return ordered ? $"{station.AirStationName}로 복귀" : "소속 기지의 출타 항공기만 귀소할 수 있습니다.";
        }

        private void DrawAirStationContents(Rect body, FireStation station)
        {
            int id = station.AirStationId;
            int capacity = profile.AirStationCapacity(station.FacilityItem);
            HudLabel(new Rect(body.x, body.y, body.width - 180f, HudLine),
                $"{station.AirStationName} · {profile.AircraftAtStation(id)}/{capacity}대");
            bool away = false;
            foreach (Aircraft aircraft in unitManager.Aircraft) away |= CanReturnAircraft(aircraft, station);
            if (HudFunctionButton(new Rect(body.xMax - 176f, body.y, 108f, HudLine), "전체 귀소", HudFunction.Command, away))
            {
                bool ordered = false;
                foreach (Aircraft aircraft in unitManager.Aircraft) ordered |= ReturnStationAircraft(aircraft, station);
                if (ordered) ReportUnitOrder($"{station.AirStationName}로 복귀");
            }
            if (HudFunctionButton(new Rect(body.xMax - 62f, body.y, 62f, HudLine), "닫기", HudFunction.Command))
            {
                CloseHudStation();
                return;
            }
            if (HudFunctionButton(HudRow(body, 30), bringTruck ? "가져오기 닫기" : "가져오기", HudFunction.Assign))
            {
                ClearStationCardOrders();
                bringTruck = !bringTruck;
                airTransfer = null;
                stationScroll = Vector2.zero;
            }

            var products = new List<ShopItem>();
            var assignments = new List<(AircraftKind kind, int ordinal)>();
            foreach (AircraftKind kind in PlayerProfile.AircraftKinds)
            {
                if (PlayerProfile.RequiredFacility(kind) != station.FacilityItem) continue;
                ShopItem item = session.Catalog.Find(PlayerProfile.AircraftItem(kind));
                if (!bringTruck && item != null && item.maxLevel > 0) products.Add(item);
                for (int ordinal = 0; ordinal < profile.AircraftCount(kind); ordinal++)
                {
                    int home = profile.AircraftStationOf(kind, ordinal);
                    if (bringTruck ? home != id : home == id) assignments.Add((kind, ordinal));
                }
            }
            Rect view = StationCardScrollRect(body);
            float width = view.width - 17f;
            float extra = HudLine * (products.Count + 5);
            float height = Mathf.Max(view.height, extra + assignments.Count * (StationCardHeight + HudGap));
            stationScroll = GUI.BeginScrollView(view, stationScroll, new Rect(0, 0, width, height));
            float y = 0;
            foreach (ShopItem item in products)
            {
                if (HudFunctionButton(new Rect(0f, y, width, 22f), $"{item.displayName} · {BuyStatus(item)}", HudFunction.Purchase))
                {
                    session.TryBuyAircraft(item.kind, id, out stationNotice);
                    stationNotice = Retime(stationNotice);
                }
                y += HudLine;
            }
            if (airTransfer is { } selection)
            {
                foreach (FireStation destination in session.AirSites)
                {
                    if (destination.AirStationId == id || !profile.StationAcceptsAircraft(destination.AirStationId, selection.kind)) continue;
                    if (HudFunctionButton(new Rect(0f, y, width, 22f), $"{destination.AirStationName}로 보내기", HudFunction.Assign))
                        TransferHudAircraft(selection, destination.AirStationId);
                    y += HudLine;
                }
                if (HudFunctionButton(new Rect(0f, y, width, 22f), "보내기 취소", HudFunction.Assign)) airTransfer = null;
                y += HudLine;
            }
            foreach (var entry in assignments)
            {
                DrawAirStationCard(new Rect(0, y, width, StationCardHeight), station, entry);
                y += StationCardHeight + HudGap;
            }
            GUI.EndScrollView();
            HudLabel(HudRow(body, body.height - HudLine), stationNotice);
        }

        private void TransferHudAircraft((AircraftKind kind, int ordinal) entry, int station)
        {
            if (session.TryAssignAircraft(entry.kind, entry.ordinal, station, out stationNotice))
            {
                ClearStationCardOrders();
                airTransfer = null;
                bringTruck = false;
            }
            stationNotice = Retime(stationNotice);
        }

        private void DrawAirStationCard(Rect card, FireStation station, (AircraftKind kind, int ordinal) entry)
        {
            Aircraft craft = null;
            foreach (Aircraft aircraft in unitManager.Aircraft)
                if (aircraft.Kind == entry.kind && aircraft.FleetOrdinal == entry.ordinal) { craft = aircraft; break; }
            DrawFlat(card, HudPanelCardColor);
            Rect body = HudInset(card, 6f);
            Rect image = StationCardImageRect(body);
            UpgradeKind item = PlayerProfile.AircraftItem(entry.kind);
            DrawEquipmentImage(image, item);
            Rect info = StationCardTextRect(body, image);
            HudLabel(HudRow(info, 0), craft?.Name ?? $"{AircraftName(entry.kind)} {entry.ordinal + 1}");
            int home = profile.AircraftStationOf(entry.kind, entry.ordinal);
            HudLabel(HudRow(info, 22f), home == 0 ? "배정 대기" : craft?.StatusText ?? "다음 편성에서 배치");
            var specs = EquipmentStats(item, craft);
            HudLabel(HudRow(info, 44f), specs.first);
            HudLabel(HudRow(info, 64f), specs.second);
            Rect last = HudRow(body, body.height - 22f, 22f);
            if (bringTruck)
            {
                string action = home == 0 ? "배정 대기에서 가져오기" : $"{StationName(home)}에서 가져오기";
                if (HudFunctionButton(last, action, HudFunction.Assign)) TransferHudAircraft(entry, station.AirStationId);
                return;
            }
            bool live = craft != null && !craft.Lost;
            Rect commands = HudRow(body, body.height - 48f, 22f);
            DrawStationCardSelection(card, body, commands.y, craft);
            if (HudFunctionButton(HudColumn(commands, 0, 2), "위치 보기", HudFunction.Command, live)) ShowUnitLocation(craft);
            if (HudFunctionButton(HudColumn(commands, 1, 2), "귀소", HudFunction.Command, CanReturnAircraft(craft, station)))
                ReturnStationAircraft(craft, station);
            if (HudFunctionButton(last, "같은 종류 기지로 보내기", HudFunction.Assign))
            {
                airTransfer = entry;
                stationScroll = Vector2.zero;
            }
        }
    }
}
