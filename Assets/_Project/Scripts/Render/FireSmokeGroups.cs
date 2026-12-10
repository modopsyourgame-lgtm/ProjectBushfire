using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>Render-only clustering of strong burning cells. The camera never changes the groups.</summary>
    internal sealed class FireSmokeGroups
    {
        private const int GroupCells = 8;
        private const float RefreshPeriod = .4f;
        private FireGrid grid;
        private int lastBurning;
        private float refreshAt;
        private Group[] bins = Array.Empty<Group>();
        private readonly List<Group> groups = new();
        internal IReadOnlyList<Group> Groups => groups;

        internal struct Group
        {
            private Vector2 sum;
            private float intensitySum;
            private Vector2Int southwest, northwest, northeast, southeast;
            public int Count { get; private set; }
            public Vector2 Center => sum / Count;
            public float MeanIntensity => intensitySum / Count;
            public Vector2Int Minimum { get; private set; }
            public Vector2Int Maximum { get; private set; }

            public void Add(Vector2Int cell, float intensity)
            {
                if (Count == 0)
                {
                    southwest = northwest = northeast = southeast = cell;
                    Minimum = Maximum = cell;
                }
                else
                {
                    IncludeExtremeCells(cell, cell, cell, cell);
                    Minimum = Vector2Int.Min(Minimum, cell);
                    Maximum = Vector2Int.Max(Maximum, cell);
                }
                Count++;
                sum += cell;
                intensitySum += intensity;
            }

            public void Merge(in Group other)
            {
                IncludeExtremeCells(other.southwest, other.northwest, other.northeast, other.southeast);
                Minimum = Vector2Int.Min(Minimum, other.Minimum);
                Maximum = Vector2Int.Max(Maximum, other.Maximum);
                Count += other.Count;
                sum += other.sum;
                intensitySum += other.intensitySum;
            }

            public Vector2Int RootCell(int index) => index switch
            {
                0 => southwest,
                1 => northwest,
                2 => northeast,
                _ => southeast,
            };

            private void IncludeExtremeCells(Vector2Int sw, Vector2Int nw, Vector2Int ne, Vector2Int se)
            {
                if (sw.x + sw.y < southwest.x + southwest.y) southwest = sw;
                if (nw.x - nw.y < northwest.x - northwest.y) northwest = nw;
                if (ne.x + ne.y > northeast.x + northeast.y) northeast = ne;
                if (se.x - se.y > southeast.x - southeast.y) southeast = se;
            }
        }

        internal void Refresh(FireGrid source, float highThreshold, float time)
        {
            if (source == grid && (source.BurningCount == 0) == (lastBurning == 0) && time < refreshAt) return;
            grid = source;
            lastBurning = source.BurningCount;
            refreshAt = time + RefreshPeriod;
            groups.Clear();
            if (lastBurning == 0) return;

            int columns = (grid.Width + GroupCells - 1) / GroupCells;
            int rows = (grid.Height + GroupCells - 1) / GroupCells;
            int length = columns * rows;
            if (bins.Length < length) bins = new Group[length];
            Array.Clear(bins, 0, length);

            for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                Cell cell = grid.GetCell(x, y);
                if (cell.peakIntensity < highThreshold ||
                    cell.state is not (CellState.Burning or CellState.Igniting)) continue;
                float intensity = grid.CurrentIntensity(cell);
                if (intensity >= highThreshold)
                    bins[y / GroupCells * columns + x / GroupCells].Add(new Vector2Int(x, y), intensity);
            }

            for (int i = 0; i < length; i++)
            {
                Group group = bins[i];
                if (group.Count == 0) continue;

                int nearest = -1;
                float distance = GroupCells * GroupCells;
                Vector2 center = group.Center;
                for (int j = 0; j < groups.Count; j++)
                {
                    float squared = (groups[j].Center - center).sqrMagnitude;
                    if (squared > distance) continue;
                    distance = squared;
                    nearest = j;
                }
                if (nearest < 0) groups.Add(group);
                else
                {
                    Group joined = groups[nearest];
                    joined.Merge(group);
                    groups[nearest] = joined;
                }
            }

            groups.Sort(static (a, b) => a.Count == b.Count
                ? b.MeanIntensity.CompareTo(a.MeanIntensity) : b.Count.CompareTo(a.Count));
        }
    }
}
