using System.Collections.Generic;
using Bushfire.Units;

namespace Bushfire.Game
{
    public partial class PlayerProfile
    {
        private readonly Dictionary<(AircraftKind kind, int ordinal), int> aircraftHomes = new();
        public static readonly AircraftKind[] AircraftKinds = {
            AircraftKind.LightHeli, AircraftKind.MediumHeli, AircraftKind.Seat, AircraftKind.Lat, AircraftKind.Scooper
        };

        public static UpgradeKind AircraftItem(AircraftKind kind) => kind switch
        {
            AircraftKind.LightHeli => UpgradeKind.LightHeli,
            AircraftKind.MediumHeli => UpgradeKind.MediumHeli,
            AircraftKind.Seat => UpgradeKind.Seat,
            AircraftKind.Lat => UpgradeKind.Lat,
            _ => UpgradeKind.Scooper,
        };

        public static bool IsAircraftItem(UpgradeKind kind) => kind is >= UpgradeKind.LightHeli and <= UpgradeKind.Scooper;
        public static AircraftKind AircraftKindFor(UpgradeKind item) => item switch
        {
            UpgradeKind.LightHeli => AircraftKind.LightHeli,
            UpgradeKind.MediumHeli => AircraftKind.MediumHeli,
            UpgradeKind.Seat => AircraftKind.Seat,
            UpgradeKind.Lat => AircraftKind.Lat,
            _ => AircraftKind.Scooper,
        };

        public static UpgradeKind RequiredFacility(AircraftKind kind) => kind is AircraftKind.LightHeli or AircraftKind.MediumHeli
            ? UpgradeKind.HelipadStation : UpgradeKind.RunwayStation;

        public static string FacilityName(UpgradeKind kind) => kind == UpgradeKind.HelipadStation ? "헬기장" : "활주로";

        public int AircraftCount(AircraftKind kind) => kind switch
        {
            AircraftKind.LightHeli => LightHeliCount,
            AircraftKind.MediumHeli => MediumHeliCount,
            AircraftKind.Seat => SeatCount,
            AircraftKind.Lat => LatCount,
            _ => ScooperCount,
        };

        public int AircraftStationOf(AircraftKind kind, int ordinal) =>
            aircraftHomes.TryGetValue((kind, ordinal), out int home) ? home : 0;

        public int AircraftAtStation(int station)
        {
            int count = 0;
            foreach (int home in aircraftHomes.Values) if (home == station) count++;
            return count;
        }

        public bool StationAcceptsAircraft(int station, AircraftKind kind) =>
            airStations.TryGetValue(station, out var facility) && facility.kind == (int)RequiredFacility(kind);

        public bool HasWaitingAircraft(UpgradeKind facility)
        {
            foreach (AircraftKind kind in AircraftKinds)
            {
                if (RequiredFacility(kind) != facility) continue;
                for (int ordinal = 0; ordinal < AircraftCount(kind); ordinal++)
                    if (AircraftStationOf(kind, ordinal) == 0) return true;
            }
            return false;
        }

        internal bool TryBuyAircraft(UpgradeKind item, int requestedStation, IReadOnlyList<FireStation> sites, out string message)
        {
            AircraftKind kind = AircraftKindFor(item);
            UpgradeKind facility = RequiredFacility(kind);
            int selected = 0;
            bool hasFacility = false;
            foreach (FireStation site in sites)
            {
                int candidate = site.AirStationId;
                if (!StationAcceptsAircraft(candidate, kind)) continue;
                hasFacility = true;
                if ((requestedStation == 0 || candidate == requestedStation) &&
                    AircraftAtStation(candidate) < AirStationCapacity(facility))
                {
                    selected = candidate;
                    break;
                }
            }
            if (selected == 0)
            {
                string name = FacilityName(facility);
                message = !hasFacility ? (facility == UpgradeKind.HelipadStation ? "헬기장이 필요합니다." : "활주로가 필요합니다.") :
                    requestedStation != 0 && !StationAcceptsAircraft(requestedStation, kind)
                        ? $"{name}에만 배정할 수 있습니다." : $"{name}에 빈자리가 없습니다.";
                return false;
            }

            int first = AircraftCount(kind);
            if (!TryBuyItem(item, out message)) return false;
            aircraftHomes[(kind, first)] = selected;
            return true;
        }

        internal bool TryAssignAircraft(AircraftKind kind, int ordinal, int station, out string message)
        {
            UpgradeKind facility = RequiredFacility(kind);
            string name = FacilityName(facility);
            if (ordinal < 0 || ordinal >= AircraftCount(kind) || !StationAcceptsAircraft(station, kind))
                message = $"{name}에만 배정할 수 있습니다.";
            else if (AircraftStationOf(kind, ordinal) == station)
                message = "이미 이 기지에 배정되어 있습니다.";
            else if (AircraftAtStation(station) >= AirStationCapacity(facility))
                message = $"{name}에 빈자리가 없습니다.";
            else
            {
                aircraftHomes[(kind, ordinal)] = station;
                FleetRevision++;
                message = "항공기 배정 변경 (다음 화재부터 적용)";
                return true;
            }
            return false;
        }

        private void AssignWaitingAircraft(FireStation site)
        {
            foreach (AircraftKind kind in AircraftKinds)
            {
                if (!StationAcceptsAircraft(site.AirStationId, kind)) continue;
                for (int ordinal = 0; ordinal < AircraftCount(kind); ordinal++)
                {
                    if (AircraftAtStation(site.AirStationId) >= AirStationCapacity(site.FacilityItem)) return;
                    if (AircraftStationOf(kind, ordinal) == 0) aircraftHomes[(kind, ordinal)] = site.AirStationId;
                }
            }
        }
    }
}
