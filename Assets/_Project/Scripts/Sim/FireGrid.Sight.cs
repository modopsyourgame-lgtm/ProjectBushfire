using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 조작(2026-12-14 · 게임 러너) — 물줄기 사거리를 실제 비율로(소방차 2칸 = 40m) 줄이고, 소방차와 대상 사이에 다른 건물이 있으면 못 뿌린다.
    /// 숲 지도(벤치 · 옛 저장)는 <see cref="City"/>가 null이라 옛 사거리 · 시야 없음 그대로다.
    /// </summary>
    public partial class FireGrid
    {
        /// <summary>도시 조작 규칙(사거리 · 시야 · 매끈한 이동 · 건물 대상)을 쓰는 지도인가 — 도시 지도(게임 새 게임)만.</summary>
        public bool CityControls => City != null;

        /// <summary>소방차 물줄기 사거리(칸) — 도시 지도는 실제 비율 값, 숲 지도는 옛 값.</summary>
        public float SprayRangeCells(SimConfig config) => CityControls ? config.CitySprayRangeCells : config.SprayRangeCells;

        /// <summary>확산 억제 · 예방 살수 사거리(칸) — 같은 비율로 줄인 값.</summary>
        public float IndirectRangeCells(SimConfig config) => CityControls ? config.CityIndirectRangeCells : config.IndirectRangeCells;

        /// <summary>
        /// from에서 to까지 다른 건물이 가로막지 않나(도시 지도만 · 숲 지도는 늘 참). target 건물 자신과 무너진 잔해는 막지 않는다.
        /// 선을 0.2칸 간격으로 짚는다(건물 바닥은 칸 단위라 모서리를 스치는 선도 잡힌다).
        /// </summary>
        public bool SightClear(Vector2 from, Vector2 to, Building target = null) => !TryFindSightBlock(from, to, target, out _);

        /// <summary>from → to 선에서 처음 가로막는 건물 안의 점. 막힌 데가 없으면 거짓(호스가 막힌 자리 X 표시 · 2026-12-23).</summary>
        public bool TryFindSightBlock(Vector2 from, Vector2 to, Building target, out Vector2 hit)
        {
            hit = default;
            if (!CityControls || Buildings == null) return false;
            Vector2 delta = to - from;
            float length = delta.magnitude;
            if (length < 1e-4f) return false;
            int steps = Mathf.CeilToInt(length / .2f);
            for (int i = 1; i < steps; i++)
            {
                Vector2 p = from + delta * (i / (float)steps);
                int px = Mathf.FloorToInt(p.x), py = Mathf.FloorToInt(p.y);
                if (target != null && target.Covers(px, py)) continue;   // 목표 건물 자신의 칸(한 칸 두 채면 그 칸의 다른 집도 그 자리)
                Building b = Buildings.AtCell(px, py);
                if (b != null && b != target && b.State != BuildingState.Collapsed) { hit = p; return true; }
            }
            return false;
        }

        /// <summary>건물 바닥에서 point에 가장 가까운 점(물줄기가 겨누는 곳).</summary>
        public static Vector2 NearestPointOn(RectInt footprint, Vector2 point) =>
            new(Mathf.Clamp(point.x, footprint.xMin, footprint.xMax), Mathf.Clamp(point.y, footprint.yMin, footprint.yMax));

        /// <summary>이 자리에서 이 건물에 물이 닿나 — 사거리 안이고 다른 건물이 안 가로막는다.</summary>
        public bool ReachesBuilding(Vector2 from, Building building, float range) =>
            BuildingFires.DistanceTo(building, from) <= range && SightClear(from, building.NearestPoint(from), building);

        /// <summary>이 자리에서 이 칸(산불 칸 · 빈 땅)에 물이 닿나.</summary>
        public bool ReachesCell(Vector2 from, Vector2Int cell, float range)
        {
            Vector2 c = new(cell.x + .5f, cell.y + .5f);
            return Vector2.Distance(from, c) <= range && SightClear(from, c, Buildings?.AtCell(cell.x, cell.y));
        }
    }
}
