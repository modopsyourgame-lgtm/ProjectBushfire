using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Game
{
    public sealed class RegionLayout
    {
        public const int Count = 4;
        public const int AllOpenMask = (1 << Count) - 1;
        public const float MaximumStartingForest = .10f;

        public readonly struct RegionStatistics
        {
            public float ForestRatio { get; }
            public float ShrubRatio { get; }
            public float GrassRatio { get; }
            public float MeanSlope { get; }
            public int NaturalIgnitionCells { get; }
            public float Risk => ForestRatio + MeanSlope / 90f;

            internal RegionStatistics(float forestRatio, float shrubRatio, float grassRatio,
                float meanSlope, int naturalIgnitionCells)
            {
                ForestRatio = forestRatio;
                ShrubRatio = shrubRatio;
                GrassRatio = grassRatio;
                MeanSlope = meanSlope;
                NaturalIgnitionCells = naturalIgnitionCells;
            }
        }

        // The four rectangles are indexed by region number minus one.
        public IReadOnlyList<RectInt> Bounds { get; }
        public IReadOnlyList<RegionStatistics> Statistics { get; }

        private RegionLayout(RectInt[] bounds, RegionStatistics[] statistics)
        {
            Bounds = Array.AsReadOnly(bounds);
            Statistics = Array.AsReadOnly(statistics);
        }

        public int RegionAt(Vector2Int cell)
        {
            for (int i = 0; i < Bounds.Count; i++)
                if (Bounds[i].Contains(cell)) return i + 1;
            return 0;
        }

        internal void Bind(FireGrid grid, int openMask)
        {
            if (openMask == AllOpenMask)
            {
                grid.BindRegionRestrictions(null, null);
                return;
            }

            var locked = new bool[grid.Width * grid.Height];
            var key = new System.Text.StringBuilder().Append(grid.Width).Append('x').Append(grid.Height);
            for (int i = 0; i < Bounds.Count; i++)
            {
                if ((openMask & (1 << i)) != 0) continue;
                RectInt bounds = Bounds[i];
                key.Append('/').Append(bounds.xMin).Append(',').Append(bounds.yMin)
                    .Append(',').Append(bounds.xMax).Append(',').Append(bounds.yMax);
                for (int y = bounds.yMin; y < bounds.yMax; y++)
                    Array.Fill(locked, true, y * grid.Width + bounds.xMin, bounds.width);
            }
            grid.BindRegionRestrictions(locked, key.ToString());
        }

        internal static RegionLayout Build(FireGrid grid, SimConfig config, Vector2Int headquarters,
            IReadOnlyList<FireStation> garages, IReadOnlyList<FireStation> airfields)
        {
            var solver = new LayoutSearch(grid, config, headquarters, garages, airfields);
            solver.Search();
            return solver.Result;
        }

        private sealed class LayoutSearch
        {
            private readonly FireGrid grid;
            private readonly IReadOnlyList<FireStation> garages;
            private readonly IReadOnlyList<FireStation> airfields;
            private readonly int stride;
            private readonly int[] forest, shrub, grass, natural;
            private readonly double[] slopes;
            private readonly RectInt[] rectangles = new RectInt[Count];
            private readonly RegionStatistics[] statistics = new RegionStatistics[Count];
            private readonly int[] ordered = new int[Count];
            private readonly RectInt headquarters;
            private RegionLayout best;
            private float bestStartingForest = float.PositiveInfinity;
            private int bestNaturalRegions = -1;
            private long bestAreaSpread = long.MaxValue;
            private float bestForest = float.PositiveInfinity;

            internal LayoutSearch(FireGrid grid, SimConfig config, Vector2Int hq,
                IReadOnlyList<FireStation> garages, IReadOnlyList<FireStation> airfields)
            {
                this.grid = grid;
                this.garages = garages;
                this.airfields = airfields;
                stride = grid.Width + 1;
                int size = stride * (grid.Height + 1);
                forest = new int[size];
                shrub = new int[size];
                grass = new int[size];
                natural = new int[size];
                slopes = new double[size];
                int minX = Mathf.Max(0, hq.x - 4), minY = Mathf.Max(0, hq.y - 4);
                headquarters = new RectInt(minX, minY, Mathf.Min(grid.Width, hq.x + 5) - minX,
                    Mathf.Min(grid.Height, hq.y + 5) - minY);
                RectInt ignition = grid.NaturalIgnitionBounds();
                // Fuel types have no category identifier. These are the project asset names, never display text.
                var fuelBands = config.FuelBands ?? Array.Empty<FuelBand>();
                FuelType shrubFuel = Array.Find(fuelBands, band => band?.fuel != null && band.fuel.name == "Fuel_Shrub")?.fuel;
                FuelType grassFuel = Array.Find(fuelBands, band => band?.fuel != null && band.fuel.name == "Fuel_Grassland")?.fuel;
                for (int y = 0; y < grid.Height; y++)
                {
                    int forests = 0, shrubs = 0, grasses = 0, candidates = 0;
                    double slope = 0d;
                    for (int x = 0; x < grid.Width; x++)
                    {
                        Cell cell = grid.GetCell(x, y);
                        if (cell.fuel != null && cell.fuel == config.ForestFuel) forests++;
                        if (cell.fuel != null && cell.fuel == shrubFuel) shrubs++;
                        if (cell.fuel != null && cell.fuel == grassFuel) grasses++;
                        if (cell.state == CellState.Unburnt && FireGrid.IsCellFlammable(cell) &&
                            cell.fuel.NaturalIgnitionWeight > 0f && ignition.Contains(new Vector2Int(x, y))) candidates++;
                        slope += cell.slope;
                        int index = (y + 1) * stride + x + 1;
                        forest[index] = forests + forest[index - stride];
                        shrub[index] = shrubs + shrub[index - stride];
                        grass[index] = grasses + grass[index - stride];
                        natural[index] = candidates + natural[index - stride];
                        slopes[index] = slope + slopes[index - stride];
                    }
                }
            }

            internal RegionLayout Result => best ?? throw new InvalidOperationException(
                float.IsPositiveInfinity(bestStartingForest)
                    ? "본부, 인수할 차고와 자연 발화 지점을 함께 둘 수 있는 시작 구역을 만들 수 없습니다."
                    : $"구역 1 조건을 만족하는 배치가 없습니다. 가능한 시작 구역의 최저 유칼립투스림 비율은 {bestStartingForest:P2}입니다.");

            internal void Search()
            {
                int middleX = grid.Width / 2, middleY = grid.Height / 2;
                // Prefer almost equal rectangles. If needed, split the two halves at different positions.
                Search(middleX - 2, middleX + 2, middleY - 2, middleY + 2, vertical: true);
                Search(middleY - 2, middleY + 2, middleX - 2, middleX + 2, vertical: false);
                if (best != null) return;

                Search(1, grid.Width - 1, 1, grid.Height - 1, vertical: true);
                Search(1, grid.Height - 1, 1, grid.Width - 1, vertical: false);
            }

            private void Search(int start, int end, int crossStart, int crossEnd, bool vertical)
            {
                int primaryLimit = vertical ? grid.Width : grid.Height;
                int secondaryLimit = vertical ? grid.Height : grid.Width;
                for (int first = Mathf.Max(1, start); first <= Mathf.Min(primaryLimit - 1, end); first++)
                {
                    bool hqInFirst = (vertical ? headquarters.xMax : headquarters.yMax) <= first;
                    if (!hqInFirst && (vertical ? headquarters.xMin : headquarters.yMin) < first) continue;

                    // Two quadrants in the first half, two in the second. Find admissible HQ cuts before
                    // scanning the other half; the usual case is a tiny search around the center.
                    int crossMin = Mathf.Max(1, crossStart), crossMax = Mathf.Min(secondaryLimit - 1, crossEnd);
                    for (int rootSplit = crossMin; rootSplit <= crossMax; rootSplit++)
                    {
                        bool hqInLower = (vertical ? headquarters.yMax : headquarters.xMax) <= rootSplit;
                        if (!hqInLower && (vertical ? headquarters.yMin : headquarters.xMin) < rootSplit) continue;
                        int rootIndex = (hqInFirst ? 0 : 2) + (hqInLower ? 0 : 1);
                        int rootStart = hqInFirst ? 0 : first, rootEnd = hqInFirst ? first : primaryLimit;
                        RectInt root = Rectangle(rootStart, hqInLower ? 0 : rootSplit, rootEnd,
                            hqInLower ? rootSplit : secondaryLimit, vertical);
                        if (Sum(natural, root) == 0 || !HasAccessibleGarage(root)) continue;
                        float rootForest = (float)Sum(forest, root) / Area(root);
                        bestStartingForest = Mathf.Min(bestStartingForest, rootForest);
                        if (rootForest > MaximumStartingForest) continue;

                        for (int farSplit = crossMin; farSplit <= crossMax; farSplit++)
                        {
                            int firstSplit = hqInFirst ? rootSplit : farSplit;
                            int secondSplit = hqInFirst ? farSplit : rootSplit;
                            rectangles[0] = Rectangle(0, 0, first, firstSplit, vertical);
                            rectangles[1] = Rectangle(0, firstSplit, first, secondaryLimit, vertical);
                            rectangles[2] = Rectangle(first, 0, primaryLimit, secondSplit, vertical);
                            rectangles[3] = Rectangle(first, secondSplit, primaryLimit, secondaryLimit, vertical);
                            Consider(rootIndex, rootForest);
                        }
                    }
                }
            }

            private void Consider(int rootIndex, float rootForest)
            {
                long areaSpread = 0;
                int naturalRegions = 0;
                int mapArea = grid.Width * grid.Height;
                for (int i = 0; i < Count; i++)
                {
                    RectInt bounds = rectangles[i];
                    int area = Area(bounds);
                    long delta = (long)area * Count - mapArea;
                    areaSpread += delta * delta;
                    int ignitionCells = Sum(natural, bounds);
                    if (ignitionCells > 0) naturalRegions++;
                    statistics[i] = new RegionStatistics((float)Sum(forest, bounds) / area,
                        (float)Sum(shrub, bounds) / area, (float)Sum(grass, bounds) / area,
                        (float)(Sum(slopes, bounds) / area), ignitionCells);
                    ordered[i] = i;
                }
                if (naturalRegions < bestNaturalRegions || (naturalRegions == bestNaturalRegions &&
                    (areaSpread > bestAreaSpread || (areaSpread == bestAreaSpread && rootForest >= bestForest)))) return;

                // Stable insertion sort. Forest ratio and then original order break exact risk ties.
                for (int i = 1; i < Count; i++)
                {
                    int value = ordered[i], j = i;
                    while (j > 0 && CompareStatistics(value, ordered[j - 1]) < 0)
                    {
                        ordered[j] = ordered[j - 1];
                        j--;
                    }
                    ordered[j] = value;
                }
                if (ordered[0] != rootIndex) return;
                for (int i = 1; i < Count; i++)
                {
                    if (statistics[ordered[i]].ForestRatio < rootForest ||
                        statistics[ordered[i]].Risk <= statistics[ordered[i - 1]].Risk) return;
                }
                if (!CanGetAircraft()) return;

                var chosenBounds = new RectInt[Count];
                var chosenStatistics = new RegionStatistics[Count];
                for (int i = 0; i < Count; i++)
                {
                    chosenBounds[i] = rectangles[ordered[i]];
                    chosenStatistics[i] = statistics[ordered[i]];
                }
                best = new RegionLayout(chosenBounds, chosenStatistics);
                bestNaturalRegions = naturalRegions;
                bestAreaSpread = areaSpread;
                bestForest = rootForest;
            }

            private bool CanGetAircraft()
            {
                if (airfields == null) return true;
                bool hasHelipad = false, hasRunway = false, firstAircraft = false;
                foreach (FireStation site in airfields)
                {
                    // An airfield divided by two open regions is usable as soon as both parts open.
                    int tier = 0;
                    for (int i = 0; i < Count; i++)
                        if (rectangles[ordered[i]].Overlaps(site.AirFootprint)) tier = i + 1;
                    if (tier <= 0 || tier > 3) continue;
                    if (tier <= 2) firstAircraft = true;
                    if (site.Kind == StationKind.Helipad) hasHelipad = true;
                    if (site.Kind == StationKind.Runway) hasRunway = true;
                }
                return firstAircraft && hasHelipad && hasRunway;
            }

            private bool HasAccessibleGarage(RectInt bounds)
            {
                foreach (FireStation site in garages)
                {
                    if (!site.HasGarageAccess || !bounds.Contains(site.Cell) || !Contains(bounds, site.GarageFootprint)) continue;
                    bool access = true;
                    foreach (Vector2Int cell in site.AccessPath)
                        if (!bounds.Contains(cell)) { access = false; break; }
                    if (access) return true;
                }
                return false;
            }

            private int CompareStatistics(int left, int right)
            {
                int risk = statistics[left].Risk.CompareTo(statistics[right].Risk);
                return risk != 0 ? risk : statistics[left].ForestRatio.CompareTo(statistics[right].ForestRatio);
            }

            private static bool Contains(RectInt outer, RectInt inner) => outer.xMin <= inner.xMin &&
                outer.yMin <= inner.yMin && outer.xMax >= inner.xMax && outer.yMax >= inner.yMax;
            private static int Area(RectInt rect) => rect.width * rect.height;
            private static RectInt Rectangle(int left, int bottom, int right, int top, bool vertical) => vertical
                ? new RectInt(left, bottom, right - left, top - bottom)
                : new RectInt(bottom, left, top - bottom, right - left);
            private int Sum(int[] input, RectInt r) => input[r.yMax * stride + r.xMax] - input[r.yMin * stride + r.xMax] -
                input[r.yMax * stride + r.xMin] + input[r.yMin * stride + r.xMin];
            private double Sum(double[] input, RectInt r) => input[r.yMax * stride + r.xMax] - input[r.yMin * stride + r.xMax] -
                input[r.yMax * stride + r.xMin] + input[r.yMin * stride + r.xMin];
        }
    }
}
