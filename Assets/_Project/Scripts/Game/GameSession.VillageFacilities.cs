using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Game
{
    public enum VillageFacilityKind { Sprinkler, WaterTank }

    public readonly struct VillageFacility
    {
        public readonly VillageFacilityKind Kind;
        public readonly Vector2Int Cell;

        public VillageFacility(VillageFacilityKind kind, Vector2Int cell)
        {
            Kind = kind;
            Cell = cell;
        }
    }

    public sealed partial class GameSession
    {
        private readonly List<VillageFacility> villageFacilities = new();
        private readonly HashSet<int> villageBuildingCells = new();
        private Sim.FireGrid villageBuildingGrid;
        public IReadOnlyList<VillageFacility> VillageFacilities => villageFacilities;

        public static string VillageFacilityName(VillageFacilityKind kind) =>
            kind == VillageFacilityKind.Sprinkler ? "스프링클러" : "물탱크";

        public int VillageFacilityCost(VillageFacilityKind kind) =>
            kind == VillageFacilityKind.Sprinkler ? Config.SprinklerCost : Config.VillageWaterTankCost;

        public int VillageFacilityLimit(VillageFacilityKind kind) =>
            kind == VillageFacilityKind.Sprinkler ? Config.SprinklerLimit : Config.VillageWaterTankLimit;

        public int VillageFacilityCount(VillageFacilityKind kind)
        {
            int count = 0;
            foreach (VillageFacility facility in villageFacilities)
                if (facility.Kind == kind) count++;
            return count;
        }

        public string VillageFacilityRefusal(VillageFacilityKind kind, Vector2Int cell)
        {
            if (Mission.Phase != MissionPhase.OffSeason) return "마을 대비 시설은 겨울에만 설치할 수 있습니다.";
            string siteRefusal = VillageFacilitySiteRefusal(kind, cell);
            if (siteRefusal != null) return siteRefusal;
            return Profile.Points < VillageFacilityCost(kind) ? $"{VillageFacilityCost(kind):N0}점이 필요합니다." : null;
        }

        private string VillageFacilitySiteRefusal(VillageFacilityKind kind, Vector2Int cell)
        {
            if (kind is not (VillageFacilityKind.Sprinkler or VillageFacilityKind.WaterTank)) return "설치할 시설을 선택하세요.";
            if (!Grid.InBounds(cell.x, cell.y)) return "지도 안의 땅을 선택하세요.";
            if (Grid.IsWater(cell.x, cell.y)) return "물 위에는 설치할 수 없습니다.";
            if (Grid.IsRoad(cell.x, cell.y)) return "도로 위에는 설치할 수 없습니다.";
            if (Grid.GetCell(cell.x, cell.y).fuel == Config.BuildingFuel) return "건물 위에는 설치할 수 없습니다.";
            foreach (VillageFacility facility in villageFacilities)
                if (facility.Cell == cell) return "이미 시설이 있는 자리입니다.";
            foreach (FireStation station in Units.Stations)
                if (station.Cell == cell || station.GarageFootprint.Contains(cell)) return "이미 기지가 있는 자리입니다.";
            if (UsesAirBases && Profile.HasAirStations)
                foreach (FireStation site in AirSites)
                    if (Profile.OwnsAirStation(site.AirStationId) && site.SiteBounds.Contains((Vector2)cell + Vector2.one * .5f))
                        return "이미 항공 기지가 있는 자리입니다.";
            if (!NearVillageBuilding(cell)) return $"마을 건물에서 {Config.VillageFacilityDistance}칸 이내에 설치하세요.";
            if (VillageFacilityCount(kind) >= VillageFacilityLimit(kind)) return $"{VillageFacilityName(kind)} 최대 설치 수에 도달했습니다.";
            return null;
        }

        public bool TryInstallVillageFacility(VillageFacilityKind kind, Vector2Int cell, out string message)
        {
            message = VillageFacilityRefusal(kind, cell);
            if (message != null) return false;
            if (!Profile.TrySpendPoints(VillageFacilityCost(kind))) return false;

            AddVillageFacility(kind, cell);
            NotifyCheckpoint(CheckpointReason.WinterPreparation);
            message = $"{VillageFacilityName(kind)} 설치 완료";
            return true;
        }

        private void AddVillageFacility(VillageFacilityKind kind, Vector2Int cell)
        {
            villageFacilities.Add(new VillageFacility(kind, cell));
            if (kind == VillageFacilityKind.WaterTank) Units.AddWaterTank(cell);
        }

        private bool NearVillageBuilding(Vector2Int cell)
        {
            if (villageBuildingGrid != Grid)
            {
                villageBuildingCells.Clear();
                Grid.FindAssetClusters(8, villageBuildingCells);
                villageBuildingGrid = Grid;
            }
            int radius = Config.VillageFacilityDistance;
            for (int y = -radius; y <= radius; y++)
            for (int x = -radius; x <= radius; x++)
            {
                if (x * x + y * y > radius * radius) continue;
                Vector2Int neighbor = cell + new Vector2Int(x, y);
                if (Grid.InBounds(neighbor.x, neighbor.y) &&
                    villageBuildingCells.Contains(neighbor.y * Grid.Width + neighbor.x)) return true;
            }
            return false;
        }

        private void SyncSprinklerCoverage()
        {
            List<Vector2Int> sprinklers = null;
            if (Mission.Season.IsFireSeason)
                foreach (VillageFacility facility in villageFacilities)
                    if (facility.Kind == VillageFacilityKind.Sprinkler)
                        (sprinklers ??= new List<Vector2Int>()).Add(facility.Cell);
            Grid.SetSprinklerCoverage(sprinklers);
        }
    }
}
