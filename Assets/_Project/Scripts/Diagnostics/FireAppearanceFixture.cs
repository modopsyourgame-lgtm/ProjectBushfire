using System;
using System.Collections.Generic;
using System.Reflection;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Diagnostics
{
    // Shared by the isolated playtest launcher and the animation/throughput probes.
    internal static class FireAppearanceFixture
    {
        internal static readonly Vector2Int Center = new(109, 73);

        internal static int PlaceFire(FireGrid grid, SimConfig config, bool fullMap = false, bool gradeSamples = false,
            bool mixedFuel = false, Vector2Int? center = null)
        {
            Vector2Int originCell = center ?? Center;
            var cells = (Cell[])typeof(FireGrid).GetField("cells", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(grid);
            var positions = new List<(Vector2Int point, int grade)>();
            if (gradeSamples)
            {
                var samples = new[]
                {
                    new Vector2Int(-2, 1), new Vector2Int(-1, 0),
                    new Vector2Int(1, 0), new Vector2Int(2, 1),
                };
                for (int grade = 0; grade < samples.Length; grade++)
                {
                    Vector2Int point = originCell + samples[grade];
                    if (!FireGrid.IsCellFlammable(cells[point.y * grid.Width + point.x]) ||
                        positions.Exists(value => value.point == point))
                        point = FindNearest(cells, grid, point, positions);
                    positions.Add((point, grade));
                }
            }
            else
            {
                for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (!FireGrid.IsCellFlammable(cells[y * grid.Width + x])) continue;
                    int dx = x - originCell.x, dy = y - originCell.y;
                    uint hash = unchecked((uint)(x * 73856093 ^ y * 19349663));
                    float radius = Mathf.Sqrt(dx * dx * .75f + dy * dy * 1.25f);
                    float irregular = (hash % 9) * .7f;
                    if (!fullMap && (radius + irregular > (mixedFuel ? 29f : 21f) || radius > 7f && hash % 11 == 0))
                        continue;
                    int grade = fullMap ? (int)(hash % 4) :
                        Mathf.Clamp(Mathf.FloorToInt((radius + irregular * .33f) / 4.8f), 0, 3);
                    positions.Add((new Vector2Int(x, y), grade));
                }
            }

            if (positions.Count == 0) throw new InvalidOperationException("No flammable cells in the fire appearance fixture.");
            Vector2Int origin = positions[0].point;
            if (!grid.HasOrigin) grid.TryIgnite(origin.x, origin.y);
            int fireId = grid.Fires.Count > 0 ? grid.Fires[0].Id : 1;
            float[] strengths =
            {
                config.GradeThresholdModerate * .65f,
                (config.GradeThresholdModerate + config.GradeThresholdHigh) * .5f,
                (config.GradeThresholdHigh + config.GradeThresholdExtreme) * .5f,
                config.GradeThresholdExtreme * 1.6f,
            };
            foreach ((Vector2Int point, int grade) in positions)
            {
                ref Cell cell = ref cells[point.y * grid.Width + point.x];
                cell.state = CellState.Burning;
                cell.heat = cell.fuel.IgnitionEnergy;
                cell.burnTimer = cell.fuel.BurnSeconds;
                cell.fireId = fireId;
                cell.ignitionTime = grid.SimClock;
                cell.peakIntensity = strengths[grade] / config.BurnOutputFraction(0f);
            }
            grid.Tick(config.TickInterval);
            return grid.BurningCount;
        }

        private static Vector2Int FindNearest(Cell[] cells, FireGrid grid, Vector2Int point,
            List<(Vector2Int point, int grade)> taken)
        {
            for (int radius = 1; radius <= 5; radius++)
            for (int z = -radius; z <= radius; z++)
            for (int x = -radius; x <= radius; x++)
            {
                Vector2Int candidate = point + new Vector2Int(x, z);
                if (grid.InBounds(candidate.x, candidate.y) &&
                    FireGrid.IsCellFlammable(cells[candidate.y * grid.Width + candidate.x]) &&
                    !taken.Exists(value => value.point == candidate))
                    return candidate;
            }
            throw new InvalidOperationException("Could not place all four fire intensity sample cells.");
        }
    }
}
