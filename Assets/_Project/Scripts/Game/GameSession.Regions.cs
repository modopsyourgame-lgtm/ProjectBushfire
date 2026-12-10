using System;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire.Game
{
    public sealed partial class GameSession
    {
        public const string LockedRegionMessage = "잠긴 구역입니다";
        private readonly bool regionUnlocks;
        private RegionLayout regionLayout;
        private int openRegionMask;

        public RegionLayout Regions => Grid.MeasurementMode ? null : regionLayout;
        public int OpenRegionMask => Regions == null ? RegionLayout.AllOpenMask : openRegionMask;
        internal int SavedRegionMask => openRegionMask;
        public event Action<int> RegionUnlocked;

        public bool IsRegionLocked(Vector2Int cell) => Grid.IsRegionLocked(cell.x, cell.y);

        public bool IsStationRegionLocked(FireStation site)
        {
            if (site == null || OpenRegionMask == RegionLayout.AllOpenMask) return false;
            if (IsRegionLocked(site.Cell)) return true;
            RectInt footprint = site.IsAirStation ? site.AirFootprint : site.GarageFootprint;
            foreach (Vector2Int cell in footprint.allPositionsWithin)
                if (IsRegionLocked(cell)) return true;
            foreach (Vector2Int cell in site.AccessPath)
                if (IsRegionLocked(cell)) return true;
            return false;
        }

        private RegionLayout BuildRegionLayout(FireGrid grid, SimConfig config, UnitManager units)
        {
            if (!regionUnlocks || grid.MeasurementMode) return null;
            return RegionLayout.Build(grid, config, units.Station.Cell, units.GetGarageSites(grid),
                UsesAirBases ? units.GetAirSites(grid) : null);
        }

        private void RestoreRegionProgress(RegionLayout layout, int savedMask)
        {
            regionLayout = layout;
            // Retain saved progress when this session is running without region restrictions.
            openRegionMask = savedMask;
            if (layout == null) return;

            if (openRegionMask == 0) openRegionMask = EligibleRegionMask();
            layout.Bind(Grid, openRegionMask);
        }

        private int EligibleRegionMask()
        {
            bool helicopter = Profile.LightHeliCount > 0 || Profile.MediumHeliCount > 0;
            bool plane = Profile.SeatCount > 0 || Profile.LatCount > 0 || Profile.ScooperCount > 0;
            int eligible = 1;
            if (Profile.Garages.Count > 0) eligible |= 1 << 1;
            if (helicopter || plane) eligible |= 1 << 2;
            if (helicopter && plane) eligible |= 1 << 3;
            return eligible;
        }

        private void UpdateRegionUnlocks()
        {
            if (Regions == null) return;
            int next = openRegionMask | EligibleRegionMask();
            if (next == openRegionMask) return;

            int opened = next & ~openRegionMask;
            openRegionMask = next;
            regionLayout.Bind(Grid, next);
            for (int i = 1; i < RegionLayout.Count; i++)
                if ((opened & (1 << i)) != 0) RegionUnlocked?.Invoke(i + 1);
        }
    }
}
