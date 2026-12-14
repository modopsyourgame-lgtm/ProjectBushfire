using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Game
{
    public enum StationKind { Headquarters, Garage, Helipad, Runway }

    /// <summary>
    /// 소방서. 소방차가 대기하는 고정 지점이다.
    /// 여기서 발화점까지의 거리가 난이도 배율의 거리 항이다(MissionDifficulty.Evaluate).
    /// 「얼마나 빨리 보냈나」(도달 보너스)는 이 거리를 안 본다 — 발화 t=0부터 최초 직접 살수까지의
    /// 시간(Mission.ArrivalGameMinutes)이고, 소방서는 소방차의 이동 시간을 통해서만 간접으로 든다.
    /// 판마다 UnitManager.Spawn이 새로 만든다(같은 격자면 같은 셀). 판을 넘어 남는 상태는 없다.
    /// </summary>
    public partial class FireStation
    {
        public Vector2Int Cell { get; }
        public Vector2 Center => new Vector2(Cell.x + 0.5f, Cell.y + 0.5f);
        public Vector2Int GarageCell { get; }
        public Rect GarageBounds { get; private set; }
        public RectInt GarageFootprint { get; private set; }
        public bool HasGarageFootprint => GarageFootprint.width > 0;
        public Vector2Int GarageFront => Vector2Int.down; // 메시 정면과 출입로는 지도 남쪽(-Z)을 향한다.
        public IReadOnlyList<Vector2Int> AccessPath { get; private set; } = System.Array.Empty<Vector2Int>();
        public bool HasGarageAccess => AccessPath.Count > 0;
        public bool NeedsConnector => AccessPath.Count > 2;
        public Vector2Int EntranceCell => HasGarageAccess ? AccessPath[0] : Cell;

        public const float GarageMeshWidthMeters = 24f;
        public const float GarageMeshDepthMeters = 14f;
        public const float GarageSizeMultiplier = 2f;

        public static float GarageModelScale(float cellSizeMeters) =>
            GarageSizeMultiplier * Mathf.Min(1f, cellSizeMeters * 0.95f / GarageMeshWidthMeters);

        private static readonly float[] GarageOffsets = { 0f, -0.25f, 0.25f, -0.475f, 0.475f };

        public FireStation(Vector2Int entrance, Vector2Int garageCell)
        {
            Kind = StationKind.Garage;
            Cell = entrance;
            GarageCell = garageCell;
        }

        /// <summary>도로 위에 세운다. 출동로가 없으면 소방서가 아니다.</summary>
        public FireStation(FireGrid grid)
        {
            var center = new Vector2Int(grid.Width / 2, grid.Height / 2);
            Cell = center;
            // 도시 생성기 v2는 본부 칸을 정해 둔다(그 북쪽이 본부 건물 자리 — 생성기가 비워 둠).
            if (grid.City?.Headquarters is Vector2Int headquarters) { Cell = headquarters; return; }

            for (int radius = 1; radius < grid.Width / 2; radius++)
            {
                for (int oy = -radius; oy <= radius; oy++)
                {
                    for (int ox = -radius; ox <= radius; ox++)
                    {
                        if (Mathf.Max(Mathf.Abs(ox), Mathf.Abs(oy)) != radius) continue;

                        int x = center.x + ox, y = center.y + oy;
                        if (!grid.IsLinearFeature(x, y)) continue;
                        if (grid.GetCell(x, y).isWater) continue;   // 하천 위에는 못 세운다

                        Cell = new Vector2Int(x, y);
                        return;
                    }
                }
            }
        }

        private static readonly Vector2Int[] Directions =
            { Vector2Int.right, Vector2Int.up, Vector2Int.left, Vector2Int.down };

        public static bool TryFindGarage(FireGrid grid, SimConfig config, Vector2Int entrance,
                                         out FireStation station)
        {
            station = null;
            if (!grid.IsRoad(entrance.x, entrance.y)) return false;

            bool joinsRoad = false;
            foreach (Vector2Int direction in Directions)
            {
                Vector2Int next = entrance + direction;
                joinsRoad |= grid.IsRoad(next.x, next.y);
            }
            if (!joinsRoad) return false;

            foreach (Vector2Int direction in Directions)
            {
                Vector2Int pad = entrance + direction;
                if (!grid.InBounds(pad.x, pad.y) || grid.IsLinearFeature(pad.x, pad.y) ||
                    grid.GetCell(pad.x, pad.y).fuel == config.BuildingFuel) continue;

                station = new FireStation(entrance, pad);
                return true;
            }
            return false;
        }

        /// <summary>지도 사분면마다 도로에 붙은 후보지 하나. 같은 지도에서는 순서와 위치가 고정된다.</summary>
        public static List<FireStation> FindGarageSites(FireGrid grid, SimConfig config, FireStation main)
        {
            var sites = new List<FireStation>();
            // 도시 생성기 v2 — 생성기가 고른 입구 6~8곳(직선 거리로 고르게 · 북쪽 대지를 비워 둠).
            if (grid.City != null && grid.City.GarageEntrances.Count > 0)
            {
                foreach (Vector2Int entrance in grid.City.GarageEntrances)
                    if (TryFindGarage(grid, config, entrance, out FireStation garage)) sites.Add(garage);
                return sites;
            }
            int separation = Mathf.Max(3, Mathf.Min(grid.Width, grid.Height) / 8);
            for (int row = 0; row < 2; row++)
            {
                for (int column = 0; column < 2; column++)
                {
                    Vector2 target = new((2 * column + 1) * grid.Width * 0.25f,
                                         (2 * row + 1) * grid.Height * 0.25f);
                    // 도시 지도는 주택가 안 목표점(사분면 대각선 · CityLayout.GarageTargets)을 쓴다. 숲 지도는 위 그대로.
                    if (grid.City != null) target = grid.City.GarageTargets[row * 2 + column];
                    FireStation best = null;
                    float bestDistance = float.PositiveInfinity;
                    for (int y = row * grid.Height / 2; y < (row + 1) * grid.Height / 2; y++)
                    {
                        for (int x = column * grid.Width / 2; x < (column + 1) * grid.Width / 2; x++)
                        {
                            var entrance = new Vector2Int(x, y);
                            float distance = ((Vector2)entrance - target).sqrMagnitude;
                            if (distance >= bestDistance || !grid.IsRoad(x, y) ||
                                (entrance - main.Cell).sqrMagnitude < separation * separation ||
                                sites.Exists(site => (site.Cell - entrance).sqrMagnitude < separation * separation) ||
                                !TryFindGarage(grid, config, entrance, out FireStation candidate)) continue;

                            best = candidate;
                            bestDistance = distance;
                        }
                    }
                    if (best != null) sites.Add(best);
                }
            }
            return sites;
        }

        public static void PlaceGarages(List<FireStation> sites, FireGrid grid, SimConfig config,
                                        IEnumerable<Vector2Int> facilityCells)
        {
            var occupied = new HashSet<Vector2Int>(facilityCells);
            float scale = GarageModelScale(config.CellSizeMeters) / config.CellSizeMeters;
            var half = new Vector2(GarageMeshWidthMeters, GarageMeshDepthMeters) * (0.5f * scale);
            foreach (FireStation site in sites)
            {
                var pad = (Vector2)site.GarageCell + Vector2.one * 0.5f;
                float closest = float.PositiveInfinity;
                foreach (float dy in GarageOffsets)
                foreach (float dx in GarageOffsets)
                {
                    var offset = new Vector2(dx, dy);
                    if (offset.sqrMagnitude >= closest) continue;
                    var bounds = new Rect(pad + offset - half, half * 2f);
                    var min = new Vector2Int(Mathf.FloorToInt(bounds.xMin), Mathf.FloorToInt(bounds.yMin));
                    var max = new Vector2Int(Mathf.CeilToInt(bounds.xMax), Mathf.CeilToInt(bounds.yMax));
                    var footprint = new RectInt(min, max - min);
                    if (!FitsGarage(footprint, grid, config, occupied)) continue;
                    closest = offset.sqrMagnitude;
                    site.GarageBounds = bounds;
                    site.GarageFootprint = footprint;
                }
                foreach (Vector2Int cell in site.GarageFootprint.allPositionsWithin) occupied.Add(cell);
            }

            foreach (FireStation site in sites)
                if (site.HasGarageFootprint) site.ConnectGarage(grid, config, occupied);
        }

        private void ConnectGarage(FireGrid grid, SimConfig config, HashSet<Vector2Int> occupied)
        {
            var entrance = new Vector2Int(Mathf.FloorToInt(GarageBounds.center.x), GarageFootprint.yMin - 1);
            if (!CanPassGarageAccess(entrance, grid, config, occupied)) return;

            // 네 방향 탐색이므로 길은 건물 모서리를 대각선으로 가로지르지 않는다.
            var queue = new Queue<Vector2Int>();
            var previous = new Dictionary<Vector2Int, Vector2Int> { [entrance] = entrance };
            queue.Enqueue(entrance);
            while (queue.Count > 0)
            {
                Vector2Int cell = queue.Dequeue();
                if (grid.IsRoad(cell.x, cell.y))
                {
                    var path = new List<Vector2Int> { cell };
                    while (cell != entrance)
                    {
                        cell = previous[cell];
                        path.Add(cell);
                    }
                    path.Reverse();
                    AccessPath = path;
                    return;
                }

                foreach (Vector2Int direction in Directions)
                {
                    Vector2Int next = cell + direction;
                    if (previous.ContainsKey(next) || !CanPassGarageAccess(next, grid, config, occupied)) continue;
                    previous.Add(next, cell);
                    queue.Enqueue(next);
                }
            }
        }

        private static bool CanPassGarageAccess(Vector2Int cell, FireGrid grid, SimConfig config,
                                                HashSet<Vector2Int> occupied) =>
            grid.InBounds(cell.x, cell.y) && !grid.IsWater(cell.x, cell.y) &&
            grid.GetCell(cell.x, cell.y).fuel != config.BuildingFuel && !occupied.Contains(cell);

        private static bool FitsGarage(RectInt footprint, FireGrid grid, SimConfig config, HashSet<Vector2Int> occupied)
        {
            foreach (Vector2Int cell in footprint.allPositionsWithin)
                if (!grid.InBounds(cell.x, cell.y) || grid.IsLinearFeature(cell.x, cell.y) ||
                    grid.GetCell(cell.x, cell.y).fuel == config.BuildingFuel || occupied.Contains(cell))
                    return false;
            return true;
        }

        /// <summary>추가 차고의 차량은 한 도로 셀 안에서 입구 쪽에 나란히 선다.</summary>
        public Vector2 ParkingPosition(int index, int capacity)
        {
            if (HasGarageAccess)
                return (Vector2)EntranceCell + Vector2.one * 0.5f +
                       Vector2.right * ((index + 0.5f) / capacity - 0.5f);
            Vector2 towardRoad = Cell - GarageCell;
            var across = new Vector2(-towardRoad.y, towardRoad.x);
            return Center - towardRoad * 0.25f + across * ((index + 0.5f) / capacity - 0.5f);
        }
    }
}
