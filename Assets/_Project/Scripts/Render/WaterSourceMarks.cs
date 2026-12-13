using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Render
{
    /// <summary>물 공급원 표시 하나 — 칸 · 한 변(셀, 홀수) · 가장 가까운 것(진한 테두리) · 소화전 · 항공기가 물 뜨는 곳.</summary>
    public readonly struct WaterSourceMark
    {
        public readonly Vector2Int Cell;
        public readonly int Size;
        public readonly bool Nearest;
        public readonly bool Hydrant;
        public readonly bool Scoop;

        public WaterSourceMark(Vector2Int cell, int size, bool nearest, bool hydrant, bool scoop)
        {
            Cell = cell;
            Size = size;
            Nearest = nearest;
            Hydrant = hydrant;
            Scoop = scoop;
        }
    }

    /// <summary>
    /// 물 공급원 표시 규칙(도시 화재 후속 · 2026-12-14). 그리기와 떨어진 순수 계산이라 검사가 화면 없이 부른다.
    ///   평소 — 소화전은 작은 파란 점(1칸), 급수 지점 · 물탱크는 원래 크기.
    ///   물을 싣는 장비(소방차 · 헬기 · 스쿠퍼)를 고르면 그 장비들 반경 <see cref="SimConfig.WaterSourceShowRadiusCells"/>칸 안의
    ///   물 공급원만 한 단계(+2칸) 크게, 그중 가장 가까운 하나에 진한 테두리. 소방차는 소화전 · 급수 지점 · 물탱크,
    ///   헬기는 가장 가까운 수면 칸, 스쿠퍼는 가장 가까운 급수 구간 입구. 반경 밖은 평소 그대로다.
    /// 전에는 소방차를 고르면 지도의 소화전 전부(기본 시드 363개)가 1칸 → 3칸으로 커졌다.
    /// </summary>
    public static class WaterSourceMarks
    {
        /// <summary>평소 소화전 크기(칸).</summary>
        public const int HydrantSize = 1;

        /// <summary>반경 안에서 커지는 양(칸 · 양쪽 한 칸씩).</summary>
        public const int Grow = 2;

        private static readonly List<Vector2> truckCarriers = new();
        private static readonly List<Aircraft> aircraftCarriers = new();

        /// <summary>표시 목록을 채운다. pointSize = 급수 지점 · 물탱크의 평소 크기(칸).</summary>
        public static void Collect(UnitManager units, FireGrid grid, SimConfig config, int pointSize, List<WaterSourceMark> output)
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

            foreach (WaterPoint point in units.WaterPoints)
            {
                int size = point.IsHydrant ? HydrantSize : pointSize;
                float closest = ClosestSq(point.Center, truckCarriers);
                if (closest <= radiusSq)
                {
                    size += Grow;
                    if (closest < nearestSq) { nearestSq = closest; nearestIndex = output.Count; }
                }
                output.Add(new WaterSourceMark(point.Cell, size, false, point.IsHydrant, false));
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
                    output.Add(new WaterSourceMark(cell, HydrantSize + Grow, false, false, true));
                }
            }

            if (nearestIndex >= 0)
            {
                WaterSourceMark m = output[nearestIndex];
                output[nearestIndex] = new WaterSourceMark(m.Cell, m.Size, true, m.Hydrant, m.Scoop);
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
