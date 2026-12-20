using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 도로 우선 경로탐색. 셀 진입 비용을 이동 속도의 역수로 두는 가중 A*다.
    ///
    /// "가장 가까운 도로로 진입 → 도로를 따라 → 목표에 가장 가까운 지점에서 이탈"을
    /// 규칙으로 짜지 않고 비용으로 표현했다. 도로가 오프로드보다 싸기 때문에
    /// 그 행동이 결과로 나오고, 도로가 멀거나 끊긴 경우도 저절로 처리된다.
    ///
    /// 배열을 재사용하므로 인스턴스 하나를 계속 들고 쓸 것.
    /// </summary>
    public class RoadPathfinder
    {
        private readonly int width, height;
        private readonly float[] gScore;
        private readonly int[] cameFrom;
        private readonly bool[] closed;
        private readonly int[] heap;        // 셀 인덱스를 담는 이진 힙
        private readonly float[] fScore;
        private int heapCount;
        private readonly HashSet<Vector2Int> garageRoads = new();
        private readonly HashSet<Vector2Int> garageBuildings = new();

        internal void AddGarageConnector(Game.FireStation garage)
        {
            foreach (Vector2Int cell in garage.GarageFootprint.allPositionsWithin) garageBuildings.Add(cell);
            if (!garage.NeedsConnector) return;
            foreach (Vector2Int cell in garage.AccessPath) garageRoads.Add(cell);
        }

        public float VehicleSpeedMultiplierAt(FireGrid grid, SimConfig config, Vector2Int cell) =>
            garageRoads.Count > 0 && garageRoads.Contains(cell)
                ? config.RoadSpeedMultiplier : grid.VehicleSpeedMultiplierAt(cell.x, cell.y);

        public RoadPathfinder(FireGrid grid)
        {
            width = grid.Width;
            height = grid.Height;
            int size = width * height;

            gScore = new float[size];
            cameFrom = new int[size];
            closed = new bool[size];
            fScore = new float[size];
            heap = new int[size + 1];
        }

        /// <summary>
        /// 경로를 찾는다. 실패하면 목표 한 칸짜리 목록을 돌려줘 유닛이 직선으로 가게 한다.
        /// </summary>
        public List<Vector2Int> FindPath(FireGrid grid, SimConfig config, Vector2Int from, Vector2Int to)
        {
            var result = new List<Vector2Int>();

            if (!grid.InBounds(from.x, from.y) || !grid.InBounds(to.x, to.y))
            {
                result.Add(to);
                return result;
            }

            // 도시 안 지상 장비는 도로로만(2026-12-14) — 목표가 도로가 아니면 목표에 가장 가까운 설 수 있는 칸으로 바꾼다.
            // 부른 쪽의 마지막 직진은 막힌 칸이면 안 간다(FireTruck.FollowRoute). 숲 지도는 막힌 칸이 없어 그대로다.
            bool cityRules = grid.City != null;
            if (cityRules && Blocked(grid, to.x, to.y) &&
                grid.TryVehicleStandCell(new RectInt(to.x, to.y, 1, 1), true, 0f, new Vector2(from.x + .5f, from.y + .5f), out Vector2Int stand, out _))
                to = stand;

            int start = from.y * width + from.x;
            int goal = to.y * width + to.x;
            if (start == goal) { result.Add(to); return result; }

            System.Array.Clear(closed, 0, closed.Length);
            for (int i = 0; i < gScore.Length; i++) gScore[i] = float.PositiveInfinity;

            heapCount = 0;
            gScore[start] = 0f;
            cameFrom[start] = -1;
            Push(start, Heuristic(from, to));

            bool found = false;
            while (heapCount > 0)
            {
                int current = Pop();
                if (current == goal) { found = true; break; }
                if (closed[current]) continue;
                closed[current] = true;

                int cx = current % width;
                int cy = current / width;
                // 도로 밖 칸에 선 차(출발 칸)만 도로 밖으로 나아갈 수 있다 — 도로에 오른 뒤에는 도로 밖 칸을 아예 안 넣는다(힙이 덜 찬다).
                bool fromBlocked = cityRules && Blocked(grid, cx, cy);

                for (int oy = -1; oy <= 1; oy++)
                {
                    int ny = cy + oy;
                    if (ny < 0 || ny >= height) continue;

                    for (int ox = -1; ox <= 1; ox++)
                    {
                        if (ox == 0 && oy == 0) continue;
                        int nx = cx + ox;
                        if (nx < 0 || nx >= width) continue;
                        if (garageBuildings.Count > 0 && (garageBuildings.Contains(new Vector2Int(nx, ny)) ||
                            (ox != 0 && oy != 0 && (garageBuildings.Contains(new Vector2Int(nx, cy)) ||
                                                    garageBuildings.Contains(new Vector2Int(cx, ny)))))) continue;

                        int neighbour = ny * width + nx;
                        if (closed[neighbour]) continue;

                        // 진입 비용 = 거리 ÷ 그 셀에서의 이동 속도 배율.
                        // 도로면 배율이 커서 비용이 싸진다.
                        float distance = (ox != 0 && oy != 0) ? 1.41421f : 1f;
                        float speed = Mathf.Max(0.01f, VehicleSpeedMultiplierAt(grid, config, new Vector2Int(nx, ny)));
                        float tentative = gScore[current] + distance / speed;
                        // 도시 안 도로 밖 칸 · 그런 칸의 모서리를 자르는 대각은 아주 비싸다 — 막지 않고 비싸게 두어 도로 밖에 선 차가
                        // 가장 가까운 도로로 빠져나올 수 있게 한다(도로 사이를 지르는 데는 안 쓴다).
                        if (cityRules && (Blocked(grid, nx, ny) ||
                            (ox != 0 && oy != 0 && (Blocked(grid, nx, cy) || Blocked(grid, cx, ny)))))
                        {
                            if (!fromBlocked) continue;
                            tentative += OffRoadPenalty;
                        }

                        if (tentative >= gScore[neighbour]) continue;

                        gScore[neighbour] = tentative;
                        cameFrom[neighbour] = current;
                        Push(neighbour, tentative + Heuristic(new Vector2Int(nx, ny), to));
                    }
                }
            }

            if (!found) { result.Add(to); return result; }

            for (int node = goal; node != -1; node = cameFrom[node])
                result.Add(new Vector2Int(node % width, node / width));
            result.Reverse();
            result.RemoveAt(0);   // 현재 서 있는 칸은 뺀다

            if (result.Count == 0) result.Add(to);
            return result;
        }

        /// <summary>도시 안 도로 밖 칸에 들어가는 추가 비용 — 지도 전체를 도로로 도는 비용(약 200 × 0.4)보다 훨씬 크다.</summary>
        private const float OffRoadPenalty = 10000f;

        /// <summary>
        /// 바퀴 달린 지상 장비가 못 들어가는 칸 — 도시 안 도로 밖(기지 연결로는 허락) · 도시 지도의 물(도시 사각 밖 강 포함 — 2026-12-18: 사각 바로 밖 강물 칸으로
        /// 지르는 길이 나왔다. 차는 물에 못 선다 <see cref="FireGrid.VehicleCanStandAt"/>). 도시 지도에서만 부른다 — 산불 지도 길찾기는 그대로.
        /// </summary>
        private bool Blocked(FireGrid grid, int x, int y) =>
            (grid.VehicleBlockedAt(x, y) || grid.IsWater(x, y)) && !(garageRoads.Count > 0 && garageRoads.Contains(new Vector2Int(x, y)));

        /// <summary>
        /// 최적 비용의 하한. 전부 도로라고 가정한 값이라 실제 비용을 넘지 않는다.
        /// 넘으면 A*가 최단 경로를 놓친다.
        /// </summary>
        private static float Heuristic(Vector2Int from, Vector2Int to)
        {
            float dx = Mathf.Abs(to.x - from.x);
            float dy = Mathf.Abs(to.y - from.y);
            float diagonal = Mathf.Min(dx, dy);
            return (diagonal * 1.41421f + (dx + dy - diagonal * 2f)) * 0.2f;
        }

        // ── 이진 힙 ────────────────────────────────────────────────
        private void Push(int cell, float priority)
        {
            fScore[cell] = priority;
            heapCount++;
            heap[heapCount] = cell;

            int child = heapCount;
            while (child > 1)
            {
                int parent = child / 2;
                if (fScore[heap[parent]] <= fScore[heap[child]]) break;
                (heap[parent], heap[child]) = (heap[child], heap[parent]);
                child = parent;
            }
        }

        private int Pop()
        {
            int top = heap[1];
            heap[1] = heap[heapCount];
            heapCount--;

            int parent = 1;
            while (true)
            {
                int smallest = parent;
                int left = parent * 2, right = left + 1;
                if (left <= heapCount && fScore[heap[left]] < fScore[heap[smallest]]) smallest = left;
                if (right <= heapCount && fScore[heap[right]] < fScore[heap[smallest]]) smallest = right;
                if (smallest == parent) break;

                (heap[parent], heap[smallest]) = (heap[smallest], heap[parent]);
                parent = smallest;
            }

            return top;
        }
    }
}
