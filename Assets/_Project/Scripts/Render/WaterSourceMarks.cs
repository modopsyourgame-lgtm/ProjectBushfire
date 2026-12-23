using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Render
{
    /// <summary>물 공급원 표시 하나 — 칸 · 가장 가까운 것(진한 테두리) · 소화전 · 항공기가 물 뜨는 곳 · 물 부족 장비를 위한 표시.</summary>
    public readonly struct WaterSourceMark
    {
        public readonly Vector2Int Cell;
        public readonly bool Nearest;
        public readonly bool Hydrant;
        public readonly bool Scoop;
        public readonly bool Shortage;
        /// <summary>소화전에 댄(가는 중 포함) 차 수 · 3대가 다 찼는지(2026-12-23). 소화전이 아니면 0 · 거짓.</summary>
        public readonly int Users;
        public readonly bool Full;

        public WaterSourceMark(Vector2Int cell, bool nearest, bool hydrant, bool scoop, bool shortage = false, int users = 0, bool full = false)
        {
            Users = users;
            Full = full;
            Cell = cell;
            Nearest = nearest;
            Hydrant = hydrant;
            Scoop = scoop;
            Shortage = shortage;
        }

        public Vector2 Center => new(Cell.x + .5f, Cell.y + .5f);
    }

    /// <summary>
    /// 물 공급원 표시 규칙(2026-12-14 도시 조작 · 두 번째 정리). 그리기와 떨어진 순수 계산이라 검사가 화면 없이 부른다.
    ///   평소 — 아무 표시도 없다(소화전은 지도에 안 보인다. 들판의 급수 지점 · 마을 물탱크는 바닥 칠 그대로 — 지도 지형지물).
    ///   물을 싣는 장비를 고르면 — 그 장비들 반경 <see cref="SimConfig.WaterSourceShowRadiusCells"/>칸 안의 물 공급원만 작은 파란 점,
    ///   그중 가장 가까운 하나에 진한 테두리. 소방차는 소화전 · 급수 지점 · 물탱크, 헬기는 가장 가까운 수면 칸, 스쿠퍼는 가장 가까운 급수 구간 입구
    ///   (대형 공중급수기 · SEAT는 기지에서 싣는다 — 표시 없음).
    ///   「물 부족」 경고가 뜬 소방차가 있으면 — 고르지 않아도 그 차에서 가장 가까운 물 공급원 하나(진한 테두리).
    /// 점의 크기는 화면 픽셀(지름 약 10px)이라 그리기(게임 러너 화면 그림)가 정한다.
    /// </summary>
    public static class WaterSourceMarks
    {
        private static readonly List<Vector2> truckCarriers = new();
        private static readonly List<Aircraft> aircraftCarriers = new();

        /// <summary>표시 목록을 채운다. shortage = 「물 부족」 경고가 뜬 소방차(없으면 null).</summary>
        public static void Collect(UnitManager units, FireGrid grid, SimConfig config, IReadOnlyList<FireTruck> shortage,
                                   List<WaterSourceMark> output)
        {
            output.Clear();
            if (units == null) return;
            truckCarriers.Clear();
            aircraftCarriers.Clear();
            foreach (Unit unit in units.Selected)
            {
                if (unit == null || unit.Lost) continue;
                if (unit is FireTruck { IsStored: false } truck) truckCarriers.Add(truck.Position);
                else if (unit is Aircraft craft && (craft.ScoopsWater || craft.IsScooper)) aircraftCarriers.Add(craft);
            }

            float radius = config != null ? config.WaterSourceShowRadiusCells : 30f;
            float radiusSq = radius * radius;
            int nearestIndex = -1;
            float nearestSq = float.MaxValue;

            if (truckCarriers.Count > 0)
                foreach (WaterPoint point in units.WaterPoints)
                {
                    float closest = ClosestSq(point.Center, truckCarriers);
                    if (closest > radiusSq) continue;
                    if (closest < nearestSq) { nearestSq = closest; nearestIndex = output.Count; }
                    int users = point.IsHydrant ? units.HydrantUsers(point) : 0;
                    output.Add(new WaterSourceMark(point.Cell, false, point.IsHydrant, false, users: users,
                        full: config != null && users >= config.HydrantTruckLimit));
                }

            if (grid != null)
            {
                foreach (Aircraft craft in aircraftCarriers)
                {
                    Vector2Int cell;
                    if (craft.ScoopsWater)
                    {
                        if (!TryNearestWater(grid, craft.Position, radius, out cell)) continue;
                    }
                    else
                    {
                        if (config == null || !grid.TryFindScoopRun(craft.Position, config.ScooperMinRunCells, out ScoopRun run)) continue;
                        cell = new Vector2Int(Mathf.FloorToInt(run.start.x), Mathf.FloorToInt(run.start.y));
                    }
                    float d = ((Vector2)cell + Vector2.one * .5f - craft.Position).sqrMagnitude;
                    if (d > radiusSq) continue;
                    if (d < nearestSq) { nearestSq = d; nearestIndex = output.Count; }
                    output.Add(new WaterSourceMark(cell, false, false, true));
                }
            }

            if (nearestIndex >= 0)
            {
                WaterSourceMark m = output[nearestIndex];
                output[nearestIndex] = new WaterSourceMark(m.Cell, true, m.Hydrant, m.Scoop, users: m.Users, full: m.Full);
            }

            // 물 부족 — 그 차에서 가장 가까운 물 공급원 하나(거리 제한 없음).
            if (shortage == null) return;
            foreach (FireTruck truck in shortage)
            {
                if (truck == null || truck.Lost) continue;
                WaterPoint best = null;
                float bestSq = float.MaxValue;
                foreach (WaterPoint point in units.WaterPoints)
                {
                    float d = (point.Center - truck.Position).sqrMagnitude;
                    if (d >= bestSq) continue;
                    bestSq = d;
                    best = point;
                }
                if (best == null) continue;
                int existing = output.FindIndex(m => m.Cell == best.Cell && !m.Scoop);
                int count = best.IsHydrant ? units.HydrantUsers(best) : 0;
                var shortageMark = new WaterSourceMark(best.Cell, true, best.IsHydrant, false, true, count,
                    config != null && count >= config.HydrantTruckLimit);
                if (existing >= 0) output[existing] = shortageMark;
                else output.Add(shortageMark);
            }
        }

        private static float ClosestSq(Vector2 point, List<Vector2> carriers)
        {
            float best = float.MaxValue;
            foreach (Vector2 c in carriers)
            {
                float d = (point - c).sqrMagnitude;
                if (d < best) best = d;
            }
            return best;
        }

        /// <summary>반경 안 가장 가까운 수면 칸(헬기가 물 뜨는 곳). 반경 창만 훑는다 — 격자 전체(4만 칸)를 매 프레임 안 돈다.</summary>
        public static bool TryNearestWater(FireGrid grid, Vector2 from, float radius, out Vector2Int found)
        {
            found = default;
            int r = Mathf.CeilToInt(radius);
            int cx = Mathf.FloorToInt(from.x), cy = Mathf.FloorToInt(from.y);
            float best = radius * radius;
            bool any = false;
            for (int y = cy - r; y <= cy + r; y++)
                for (int x = cx - r; x <= cx + r; x++)
                {
                    if (!grid.IsWater(x, y)) continue;
                    float dx = x + .5f - from.x, dy = y + .5f - from.y;
                    float d = dx * dx + dy * dy;
                    if (d > best) continue;
                    best = d;
                    found = new Vector2Int(x, y);
                    any = true;
                }
            return any;
        }
    }
}
