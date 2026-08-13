using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 유닛과 급수 지점의 소유자. 선택 상태와 명령 해석을 담당한다.
    /// 렌더링·입력 장치를 모른다 — 격자 좌표만 다룬다.
    /// </summary>
    public class UnitManager
    {
        private readonly SimConfig config;
        private readonly RoadPathfinder pathfinder;
        private readonly List<Unit> units = new();
        private readonly List<WaterPoint> waterPoints = new();
        private readonly List<Unit> selected = new();

        public IReadOnlyList<Unit> Units => units;
        public IReadOnlyList<WaterPoint> WaterPoints => waterPoints;
        public IReadOnlyList<Unit> Selected => selected;

        public FireTruck Truck { get; private set; }
        public CrewSquad Crew { get; private set; }

        public UnitManager(FireGrid grid, SimConfig config)
        {
            this.config = config;
            pathfinder = new RoadPathfinder(grid);
            Spawn(grid);
        }

        public void Tick(float dt, FireGrid grid)
        {
            foreach (Unit unit in units) unit.Tick(dt, grid, config);
        }

        public bool IsSelected(Unit unit) => selected.Contains(unit);

        /// <summary>위험 구역에 있거나 위험도가 오른 유닛 전부. 위험한 순서로.</summary>
        public List<Unit> EndangeredUnits()
        {
            var result = new List<Unit>();
            foreach (Unit unit in units)
                if (unit.LevelOf(config) != DangerLevel.Safe) result.Add(unit);

            result.Sort((a, b) => b.Danger.CompareTo(a.Danger));
            return result;
        }

        /// <summary>소방차가 선택돼 있는지. 살수 조준 진입 조건.</summary>
        public bool HasTruckSelected
        {
            get
            {
                foreach (Unit unit in selected)
                    if (unit is FireTruck { Lost: false }) return true;
                return false;
            }
        }

        /// <summary>대원이 선택돼 있는지. 우드래그를 방화선으로 볼지 패닝으로 볼지 가른다.</summary>
        public bool HasCrewSelected
        {
            get
            {
                foreach (Unit unit in selected)
                    if (unit is CrewSquad) return true;
                return false;
            }
        }

        // ── 선택 ────────────────────────────────────────────────────
        /// <summary>
        /// 클릭 지점의 유닛을 고른다. 없으면 선택 해제.
        /// 대원이 탑승 중이면 소방차와 위치가 같으므로, 같은 자리를 다시 클릭하면
        /// 다음 유닛으로 순환한다. 그래야 탑승한 대원을 골라 하차시킬 수 있다.
        /// </summary>
        public void SelectAt(Vector2 gridPoint, float radiusCells)
        {
            var hits = new List<Unit>();
            foreach (Unit unit in units)
                if (Vector2.Distance(unit.Position, gridPoint) <= radiusCells) hits.Add(unit);

            if (hits.Count == 0) { selected.Clear(); return; }

            int pick = 0;
            if (selected.Count == 1)
            {
                int current = hits.IndexOf(selected[0]);
                if (current >= 0) pick = (current + 1) % hits.Count;
            }

            selected.Clear();
            selected.Add(hits[pick]);
        }

        /// <summary>박스 선택.</summary>
        public void SelectInBox(Vector2 corner1, Vector2 corner2)
        {
            selected.Clear();

            var min = Vector2.Min(corner1, corner2);
            var max = Vector2.Max(corner1, corner2);

            foreach (Unit unit in units)
            {
                if (unit.Position.x < min.x || unit.Position.x > max.x) continue;
                if (unit.Position.y < min.y || unit.Position.y > max.y) continue;
                selected.Add(unit);
            }
        }

        // ── 명령 ────────────────────────────────────────────────────
        /// <summary>
        /// 우클릭. 소방차는 접근 후 살수(급수 지점이면 급수), 대원은 하차 이동
        /// (소방차를 찍었으면 재탑승).
        /// </summary>
        /// <param name="useRoads">false면 도로를 무시하고 직선으로 간다(더블 우클릭).</param>
        public string CommandAt(FireGrid grid, Vector2Int cell, bool useRoads)
        {
            if (selected.Count == 0) return null;

            WaterPoint point = FindWaterPointNear(cell);
            bool clickedTruck = Truck != null &&
                Vector2.Distance(Truck.Position, new Vector2(cell.x + 0.5f, cell.y + 0.5f))
                    <= config.BoardingRadiusCells;

            var messages = new List<string>();

            foreach (Unit unit in selected)
            {
                switch (unit)
                {
                    case FireTruck truck when point != null:
                        truck.OrderRefill(point, Route(grid, truck.CurrentCell, point.Cell, useRoads));
                        messages.Add(useRoads ? "소방차: 급수하러 이동(도로 우선)" : "소방차: 급수하러 직선 이동");
                        break;

                    // 우클릭은 언제나 이동이다. 살수는 CommandSpray로만 나간다.
                    case FireTruck truck:
                        truck.OrderMove(cell, Route(grid, truck.CurrentCell, cell, useRoads));
                        messages.Add($"소방차: ({cell.x},{cell.y})로 이동{(useRoads ? "" : " — 직선")}");
                        break;

                    // 소방차를 찍었으면 이동이 아니라 재탑승이다.
                    case CrewSquad crew when clickedTruck:
                        crew.OrderBoard(Truck);
                        messages.Add(crew.IsAboard ? "대원: 이미 탑승 중" : "대원: 소방차로 복귀");
                        break;

                    case CrewSquad crew:
                        crew.OrderMove(cell);
                        messages.Add($"대원: 하차 후 ({cell.x},{cell.y})로 도보 이동");
                        break;
                }
            }

            return messages.Count > 0 ? string.Join(" / ", messages) : null;
        }

        /// <summary>
        /// 명시적 살수 명령. 물을 쓰는 유일한 경로다.
        /// 대상 셀이 미착화면 예방 살수, 불붙었으면 직접공격으로 자동 갈린다.
        /// </summary>
        public string CommandSpray(FireGrid grid, Vector2Int cell)
        {
            foreach (Unit unit in selected)
            {
                if (unit is not FireTruck truck || truck.Lost) continue;

                truck.OrderSpray(cell, Route(grid, truck.CurrentCell, cell, true));

                bool preventive = grid.InBounds(cell.x, cell.y) &&
                                  grid.GetCell(cell.x, cell.y).state == CellState.Unburnt;
                return $"{truck.Name}: ({cell.x},{cell.y}) " +
                       (preventive ? "예방 살수" : "직접공격");
            }

            return "살수는 소방차를 선택해야 한다.";
        }

        /// <summary>도로 우선 경로. 직선 모드면 경로 없이 목표만 준다.</summary>
        private IReadOnlyList<Vector2Int> Route(FireGrid grid, Vector2Int from, Vector2Int to, bool useRoads)
        {
            if (!useRoads) return null;
            return pathfinder.FindPath(grid, config, from, to);
        }

        /// <summary>우드래그. 대원이 선택돼 있으면 그 경로를 방화선으로 판다.</summary>
        public string CommandFirebreak(IReadOnlyList<Vector2Int> path)
        {
            foreach (Unit unit in selected)
            {
                if (unit is not CrewSquad crew) continue;
                crew.OrderFirebreak(path);
                return $"대원: 방화선 {path.Count}셀 구축 시작";
            }
            return "방화선은 대원 분대를 선택해야 한다.";
        }

        private WaterPoint FindWaterPointNear(Vector2Int cell)
        {
            var point = new Vector2(cell.x + 0.5f, cell.y + 0.5f);
            foreach (WaterPoint waterPoint in waterPoints)
                if (Vector2.Distance(waterPoint.Center, point) <= config.WaterPointRadiusCells)
                    return waterPoint;
            return null;
        }

        // ── 배치 ────────────────────────────────────────────────────
        private void Spawn(FireGrid grid)
        {
            PlaceWaterPoints(grid);

            // 소방차는 급수 지점 위에서, 대원은 그 옆에서 시작한다.
            Vector2 start = waterPoints.Count > 0
                ? waterPoints[0].Center
                : new Vector2(grid.Width * 0.5f, grid.Height * 0.5f);

            var rng = new System.Random(config.Seed ^ 0x5EED);
            Truck = new FireTruck(start, config, rng);
            Crew = new CrewSquad(start, Truck, 4, rng);   // 대원은 탑승 상태로 시작

            // 순서가 중요하다. 소방차를 먼저 갱신해야 탑승한 대원이 같은 틱에 따라온다.
            units.Add(Truck);
            units.Add(Crew);
        }

        /// <summary>
        /// 도로·하천 위에 급수 지점을 흩뿌린다.
        /// 이미 고른 지점에서 가장 먼 후보를 계속 고르는 방식이라 한쪽에 몰리지 않는다.
        /// </summary>
        private void PlaceWaterPoints(FireGrid grid)
        {
            var candidates = new List<Vector2Int>();
            for (int y = 2; y < grid.Height - 2; y += 3)
            {
                for (int x = 2; x < grid.Width - 2; x += 3)
                    if (grid.IsLinearFeature(x, y)) candidates.Add(new Vector2Int(x, y));
            }

            if (candidates.Count == 0)
            {
                Debug.LogWarning("[UnitManager] 도로·하천을 찾지 못해 급수 지점을 놓지 못했다.");
                return;
            }

            int count = Mathf.Min(config.WaterPointCount, candidates.Count);
            if (count <= 0) return;

            waterPoints.Add(new WaterPoint(candidates[0]));

            while (waterPoints.Count < count)
            {
                Vector2Int best = candidates[0];
                float bestDistance = -1f;

                foreach (Vector2Int candidate in candidates)
                {
                    float nearest = float.MaxValue;
                    foreach (WaterPoint placed in waterPoints)
                        nearest = Mathf.Min(nearest, (candidate - placed.Cell).sqrMagnitude);

                    if (nearest <= bestDistance) continue;
                    bestDistance = nearest;
                    best = candidate;
                }

                waterPoints.Add(new WaterPoint(best));
            }
        }
    }
}
