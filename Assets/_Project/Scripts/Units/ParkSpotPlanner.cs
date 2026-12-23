using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>정차 자리 하나 — 도로 칸 · 그 칸 안의 점(연석 쪽) · 목표에 물이 닿는가(2026-12-17 · 소방차가 불에 더 가까이 · 겹치지 않게).</summary>
    public readonly struct ParkSpot
    {
        public readonly Vector2Int Cell;
        public readonly Vector2 Point;
        public readonly bool InRange;

        public ParkSpot(Vector2Int cell, Vector2 point, bool inRange)
        {
            Cell = cell;
            Point = point;
            InRange = inRange;
        }
    }

    /// <summary>
    /// 소방차 정차 자리 계획(도시 지도 · 2026-12-17). 목표는 건물이면 그 바닥 사각형, 아니면 한 점(불 · 땅 · 찍은 점).
    ///   · 후보 = 도로 칸마다 연석 쪽 점들(가장자리에서 cityCurbInsetCells 안쪽 3×3 + 목표에 가장 가까운 점). 길 가운데 줄 · 교차로는 뺀다.
    ///   · 이미 서 있거나 가는 다른 소방차와 정차 간격(차 길이 9m + 여유 2m = 11m) 이상 떨어진 점만 쓴다 — 그 면이 다 차면 다음으로 가까운 점
    ///     (그 건물에 붙은 다른 도로 · 도로 건너편 연석).
    ///   · 사거리(reach) 안이고 다른 건물이 안 가로막는 점이 먼저, 없으면 목표에 가장 가까운 자리(InRange 거짓).
    /// 한꺼번에 여러 대를 보낼 때(<see cref="UnitManager.AllocateParkSpots"/>)와 스스로 불을 쫓는 차(FireTruck.DriveToStand)가 같은 규칙을 쓴다.
    /// </summary>
    public static class ParkSpotPlanner
    {
        public struct Candidate
        {
            public Vector2Int Cell;
            public Vector2 Point;
            public float Distance;     // 목표까지(칸) — 정렬 기준
            public int Tier;           // 0 = 접근 거리(15m) 안 · 1 = 사거리 안 · 2 = 사거리 밖
            public bool InRange;
        }

        /// <summary>목표 둘레의 정차 후보 점들. building이 있으면 건물이 목표, 아니면 aimPoint 한 점. reach가 무한대면 닿음을 안 따진다(그냥 이동).</summary>
        public static List<Candidate> Candidates(FireGrid grid, SimConfig config, Building building, Vector2 aimPoint, float approach, float reach)
        {
            float inset = config.CityCurbInsetCells;
            bool finiteReach = !float.IsInfinity(reach);
            // 큰 건물(여러 사각형)은 외곽선 하나 — 훑는 범위는 감싸는 사각형, 점마다 가장 가까운 사각형을 목표로 본다.
            RectInt rect = building != null ? building.Bounds : new RectInt(Mathf.FloorToInt(aimPoint.x), Mathf.FloorToInt(aimPoint.y), 1, 1);
            RectInt PartFor(Vector2 p) => building != null ? building.NearestPart(p) : rect;
            var list = new List<Candidate>();
            int box = (finiteReach ? Mathf.CeilToInt(reach) : 3) + 2;
            int firstBox = box;
            bool anyInRange = false;
            for (int pass = 0; pass < 2 && list.Count == 0; pass++, box = 40) Scan(box, true);
            // 연석 쪽 점에서는 물이 안 닿는 건물(2026-12-20 · 도로에서 두 칸 들어간 집 · 교차로 모퉁이에서만 보이는 집 — 전수로 v7 37채 · v8 34채 · Probe OSM Water Reach).
            // 전에는 이런 건물에 여러 대를 보내면 모두 「옛 방식 한 점」(FireTruck.DriveToStand의 안전판 · 정차 간격을 안 본다)에 겹쳐 섰다.
            // 이때만 길 가운데 줄 · 교차로의 닿는 점도 후보로 받는다 — 같은 간격 규칙으로 흩어지고, 닿는 자리가 모자란 차는 닿지 않는 가장 가까운 연석 자리에 선다.
            // 땅 목표(불 · 빈 땅)는 그대로다(연석 쪽 점만).
            if (building != null && finiteReach && !anyInRange) Scan(firstBox, false);
            return list;

            void Scan(int range, bool curbOnly)
            {
                for (int y = rect.yMin - range; y < rect.yMax + range; y++)
                    for (int x = rect.xMin - range; x < rect.xMax + range; x++)
                    {
                        if (!grid.VehicleCanStandAt(x, y)) continue;
                        var cell = new Vector2Int(x, y);
                        Add(cell, grid.StandPointIn(cell, PartFor(new Vector2(x + .5f, y + .5f)), building == null, inset, aimPoint), curbOnly);
                        for (int v = 0; v < 3; v++)
                            for (int u = 0; u < 3; u++)
                                Add(cell, new Vector2(x + (u == 0 ? inset : u == 1 ? .5f : 1f - inset), y + (v == 0 ? inset : v == 1 ? .5f : 1f - inset)), curbOnly);
                    }
            }

            void Add(Vector2Int cell, Vector2 p, bool curbOnly)
            {
                // 달리는 차선(길 가운데)이나 교차로는 정차 자리가 아니다 — 지나가는 차를 안 막게. 둘째 훑기(curbOnly 거짓)는 그 점들 가운데 물이 닿는 것만 더한다.
                if (CurbSide(grid, cell, p) != curbOnly) return;
                float d = building != null ? BuildingFires.DistanceTo(building, p) : Vector2.Distance(p, aimPoint);
                bool inRange = !finiteReach || (d <= reach + 1e-4f &&
                    grid.SightClear(p, building != null ? building.NearestPoint(p) : aimPoint,
                        building ?? grid.Buildings?.AtCell(Mathf.FloorToInt(aimPoint.x), Mathf.FloorToInt(aimPoint.y))));
                if (!curbOnly && !inRange) return;
                anyInRange |= inRange;
                int tier = !finiteReach ? 0 : approach > 0f && d <= approach + 1e-4f && inRange ? 0 : inRange ? 1 : 2;
                list.Add(new Candidate { Cell = cell, Point = p, Distance = d, Tier = tier, InRange = inRange });
            }
        }

        /// <summary>그 도로 칸에서 길이 뻗은 방향(가로면 x · 세로면 y) — 거기 선 차의 몸 방향으로 쓴다.</summary>
        public static Vector2 RoadAxis(FireGrid grid, Vector2Int cell)
        {
            int Span(int dx, int dy)
            {
                int n = 1;
                for (int k = 1; k < 12 && grid.VehicleCanStandAt(cell.x + dx * k, cell.y + dy * k); k++) n++;
                for (int k = 1; k < 12 && grid.VehicleCanStandAt(cell.x - dx * k, cell.y - dy * k); k++) n++;
                return n;
            }
            return Span(1, 0) >= Span(0, 1) ? Vector2.right : Vector2.up;
        }

        /// <summary>
        /// 도로 밖 점에서 가장 가까운 길가 선 위의 점(2026-12-23) — 길가 선 = 도로 띠 가장자리에서 <c>cityCurbInsetCells</c> 안쪽. 교차로 칸은 뺀다.
        /// </summary>
        public static bool NearestCurbPoint(FireGrid grid, SimConfig config, Vector2 aim, out Vector2 best)
        {
            float inset = config.CityCurbInsetCells;
            best = aim;
            float bestDistance = float.MaxValue;
            var centre = Vector2Int.FloorToInt(aim);
            for (int ring = 0; ring <= 40 && !(ring - 1 > bestDistance); ring++)
                for (int y = centre.y - ring; y <= centre.y + ring; y++)
                    for (int x = centre.x - ring; x <= centre.x + ring; x++)
                    {
                        if (Mathf.Max(Mathf.Abs(x - centre.x), Mathf.Abs(y - centre.y)) != ring || !grid.VehicleCanStandAt(x, y)) continue;
                        var cell = new Vector2Int(x, y);
                        int horizontal = Span(grid, cell, 1, 0, out int leftOf), vertical = Span(grid, cell, 0, 1, out int below);
                        if (horizontal >= 3 && vertical >= 3) continue;
                        bool along = horizontal >= vertical;
                        float low = along ? y - below + inset : x - leftOf + inset;
                        float high = along ? y - below + vertical - inset : x - leftOf + horizontal - inset;
                        foreach (float side in new[] { low, high })
                        {
                            var p = along ? new Vector2(Mathf.Clamp(aim.x, x, x + .999f), side) : new Vector2(side, Mathf.Clamp(aim.y, y, y + .999f));
                            if (Mathf.FloorToInt(p.x) != x || Mathf.FloorToInt(p.y) != y || !CurbSide(grid, cell, p)) continue;
                            float d = Vector2.Distance(p, aim);
                            if (d >= bestDistance) continue;
                            bestDistance = d;
                            best = p;
                        }
                    }
            return bestDistance < float.MaxValue;
        }

        /// <summary>그 칸을 지나 (dx, dy) 방향으로 이어진 도로 띠의 칸 수(양쪽 12칸까지) · lo = 뒤쪽 칸 수.</summary>
        private static int Span(FireGrid grid, Vector2Int cell, int dx, int dy, out int lo)
        {
            int forward = 0, back = 0;
            while (forward < 12 && grid.VehicleCanStandAt(cell.x + dx * (forward + 1), cell.y + dy * (forward + 1))) forward++;
            while (back < 12 && grid.VehicleCanStandAt(cell.x - dx * (back + 1), cell.y - dy * (back + 1))) back++;
            lo = back;
            return forward + back + 1;
        }

        /// <summary>
        /// anchor에서 길 방향(axis)을 따라 정차 간격이 비는 점 — anchor 자신 먼저, 그다음 from 쪽으로 정차 간격 다섯 안(뒤에 줄 선다 — 번갈아 두면
        /// 뒤차가 선 차를 뚫고 건너편으로 간다), 그래도 없으면 앞뒤 가까운 순. 도로가 끊기면 그 방향은 거기까지. 160m까지.
        /// </summary>
        public static bool TrySpotAlong(FireGrid grid, Vector2 anchor, Vector2 axis, IList<Vector2> taken, float spacing, Vector2 from, out Vector2 spot)
        {
            const float Step = .05f;
            float toward = Vector2.Dot(from - anchor, axis) >= 0f ? 1f : -1f;
            int near = Mathf.CeilToInt(spacing * 5f / Step);
            for (int k = 0; k <= near; k++)
            {
                Vector2 p = anchor + axis * (toward * k * Step);
                if (!grid.VehicleCanStandAt(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y))) break;
                if (!IsFree(p, taken, spacing)) continue;
                spot = p;
                return true;
            }
            bool forwardOpen = true, backOpen = true;
            for (int k = 0; k <= 160 && (forwardOpen || backOpen); k++)
                foreach (float sign in new[] { toward, -toward })
                {
                    if (k == 0 && sign != toward) continue;
                    ref bool open = ref (sign > 0f ? ref forwardOpen : ref backOpen);
                    if (!open) continue;
                    Vector2 p = anchor + axis * (sign * k * Step);
                    if (!grid.VehicleCanStandAt(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y))) { open = false; continue; }
                    if (!IsFree(p, taken, spacing)) continue;
                    spot = p;
                    return true;
                }
            spot = anchor;
            return false;
        }

        /// <summary>taken의 어느 점과도 정차 간격 이상 떨어졌나.</summary>
        public static bool IsFree(Vector2 p, IList<Vector2> taken, float spacing)
        {
            foreach (Vector2 t in taken)
                if (Vector2.Distance(t, p) < spacing - 1e-3f) return false;
            return true;
        }

        /// <summary>후보 중 가장 좋은 빈 자리 — 접근/사거리 구간 → 목표까지 거리 구간(buildingTarget이면 2.5m · 아니면 1m) → from에 가까움 순서. 없으면 거짓.</summary>
        /// <param name="preferWithin">0보다 크면(사다리차 · 2026-12-20) 목표 벽에서 이 거리(칸) 안이고 물이 닿는 점을 구간보다 먼저 쓴다.</param>
        public static bool TryPick(IList<Candidate> candidates, IList<Vector2> taken, Vector2 from, float spacing, bool buildingTarget, out Candidate best,
                                   float preferWithin = 0f)
        {
            float bucketSize = buildingTarget ? .125f : .05f;
            best = default;
            bool found = false;
            float bestTravel = float.MaxValue;
            int Key(Candidate c) => preferWithin > 0f && c.InRange && c.Distance <= preferWithin + 1e-4f ? -1 : c.Tier;
            foreach (Candidate c in candidates)
            {
                if (!IsFree(c.Point, taken, spacing)) continue;
                float travel = (c.Point - from).sqrMagnitude;
                if (found)
                {
                    int kc = Key(c), kb = Key(best);
                    if (kc != kb) { if (kc > kb) continue; }
                    else
                    {
                        int bc = Mathf.FloorToInt(c.Distance / bucketSize), bb = Mathf.FloorToInt(best.Distance / bucketSize);
                        if (bc > bb || (bc == bb && travel >= bestTravel)) continue;
                    }
                }
                best = c;
                bestTravel = travel;
                found = true;
            }
            return found;
        }

        /// <summary>
        /// 도로 칸 안의 점 p가 길가(연석 쪽)인가 — 길의 가운데 줄에서 0.3칸 이상 떨어진 점만 정차 자리로 쓴다. 가운데 줄 = 길 방향을 따라 이어진 도로 띠의 가운데
        /// (폭 1칸이면 칸 중심선, 폭 2칸이면 두 칸의 경계). 두 방향 다 3칸 넘게 이어진 칸(교차로)은 안 쓴다.
        /// </summary>
        public static bool CurbSide(FireGrid grid, Vector2Int cell, Vector2 p)
        {
            int horizontalSpan = Span(grid, cell, 1, 0, out int leftOf), verticalSpan = Span(grid, cell, 0, 1, out int below);
            if (horizontalSpan >= 3 && verticalSpan >= 3) return false;   // 교차로 · 모퉁이
            if (horizontalSpan >= verticalSpan)   // 가로로 뻗은 길 — 띠는 세로로 verticalSpan칸
            {
                float centre = cell.y - below + verticalSpan * .5f;
                return Mathf.Abs(p.y - centre) >= .3f;
            }
            float centreX = cell.x - leftOf + horizontalSpan * .5f;
            return Mathf.Abs(p.x - centreX) >= .3f;
        }
    }
}
