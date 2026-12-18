using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 주차 타워(생성기 v7 · 2026-12-19 · 사람 지시) 모양의 공통 계산 — 돌출 건물 메시(<see cref="ExtrudedBuildings"/>)와 주차장 그리기(<see cref="ParkingLots"/> — 옥상 주차칸 · 차)가 같이 쓴다.
    ///   · OSM 외곽선 그대로 · 층 <c>parkingTowerFloors</c> × <c>parkingTowerFloorMeters</c>(4 × 3m). 층마다 아래부터 콘크리트 바닥판(층 높이 − 난간 − 틈) + 난간 0.9m + 트인 틈 1.8m(안쪽 어둡게 · 안 차는 안 그린다).
    ///   · 옥상 = 평지 주차장 규칙(<see cref="ParkingLayout.Build"/> — 가장자리 1.5m · 칸 2.5×5m · 통로 7m · 세운 차 <c>osmParkedCarFraction</c>) + 난간.
    ///   · 계단 · 승강기 코어 4×4m — 차 입구에서 가장 먼 바닥 사각형 모서리 · 옥상 위로 3m.
    ///   · 1층 차 입구(차도 쪽 · 폭 = 진입로 폭 · 높이 2.4m 어둡게) — 자리는 생성기가 정한 <see cref="CityLayout.TowerRamps"/>.
    /// 결정론 — 세운 차는 시드 · 건물 번호를 섞은 해시(산불 난수와 다른 흐름).
    /// </summary>
    public static class ParkingTowers
    {
        /// <summary>코어를 바닥 사각형 가장자리에서 안쪽으로 띄우는 거리(m · 난간 안쪽).</summary>
        public const float CoreInsetMeters = .5f;

        /// <summary>타워 바닥 조각들(격자 · 반시계)과 테두리.</summary>
        public static List<(Vector2[] Piece, RectInt Rect)> PiecesOf(BuildingPlan plan, out Vector2[] ring) => ExtrudeGeometry.Pieces(plan, plan.AllParts(), out ring);

        /// <summary>옥상 높이(지형 m) — 바닥 꼭짓점 중 가장 높은 땅 + 층 수 × 층 높이(돌출 건물과 같은 식).</summary>
        public static float RoofY(List<(Vector2[] Piece, RectInt Rect)> pieces, SimConfig config, Func<float, float, float> surfaceAt)
        {
            float highest = float.MinValue;
            foreach (var (piece, _) in pieces)
                foreach (Vector2 v in piece) highest = Mathf.Max(highest, surfaceAt(v.x, v.y));
            return highest + config.ParkingTowerFloors * config.ParkingTowerFloorMeters;
        }

        /// <summary>코어 사각형(격자 좌표 min · max) — 차 입구에서 가장 먼 바닥 사각형 모서리에서 안쪽으로.</summary>
        public static (Vector2 Min, Vector2 Max) CoreRect(List<(Vector2[] Piece, RectInt Rect)> pieces, Vector2 opening, SimConfig config)
        {
            float cell = config.CellSizeMeters, size = config.ParkingTowerCoreMeters / cell, inset = CoreInsetMeters / cell;
            float best = -1f;
            (Vector2, Vector2) result = default;
            foreach (var (piece, _) in pieces)
            {
                Vector2 lo = piece[0], hi = piece[0];
                foreach (Vector2 v in piece) { lo = Vector2.Min(lo, v); hi = Vector2.Max(hi, v); }
                if (hi.x - lo.x < size + inset * 2f || hi.y - lo.y < size + inset * 2f) continue;
                foreach (Vector2 corner in new[] { lo, new Vector2(hi.x, lo.y), hi, new Vector2(lo.x, hi.y) })
                {
                    float d = (corner - opening).sqrMagnitude;
                    if (d <= best) continue;
                    Vector2 inward = new(corner.x == lo.x ? 1f : -1f, corner.y == lo.y ? 1f : -1f);
                    Vector2 a = corner + inward * inset, b = corner + inward * (inset + size);
                    // 모서리 사각형이 조각 안(L자 조각이면 안 맞을 수 있다)
                    if (!ExtrudeGeometry.Inside(piece, (a + b) * .5f)) continue;
                    best = d;
                    result = (Vector2.Min(a, b), Vector2.Max(a, b));
                }
            }
            return result;
        }

        /// <summary>옥상 주차장(평지 주차장 규칙 · 코어 자리 칸은 뺀다). 칸이 하나도 안 들어가면 null.</summary>
        public static ParkingLot RoofLot(int id, BuildingPlan plan, Vector2[] ring, (Vector2 Min, Vector2 Max) core, SimConfig config)
        {
            if (ring == null || ring.Length < 3) return null;
            bool Allowed(int x, int y)
            {
                foreach (RectInt r in plan.AllParts()) if (r.Contains(new Vector2Int(x, y))) return true;
                return false;
            }
            ParkingLot lot = ParkingLayout.Build(-1 - id, ring, config.CellSizeMeters, Allowed, (x, y) => 0f, config.OsmParkedCarFraction, config.Seed ^ 0x6F1AB10C ^ 0x2A11 ^ (id * 7919));
            if (lot == null) return null;
            float cell = config.CellSizeMeters, pad = .5f / cell;
            Vector2 lo = core.Min - Vector2.one * pad, hi = core.Max + Vector2.one * pad;
            lot.Stalls.RemoveAll(s =>
            {
                Vector2 side = new(-s.Front.y, s.Front.x);
                float hw = ParkingLot.StallWidth * .5f / cell, hd = ParkingLot.StallDepth * .5f / cell;
                Vector2 c0 = s.Center, ext = new(Mathf.Abs(side.x) * hw + Mathf.Abs(s.Front.x) * hd, Mathf.Abs(side.y) * hw + Mathf.Abs(s.Front.y) * hd);
                return c0.x + ext.x > lo.x && c0.x - ext.x < hi.x && c0.y + ext.y > lo.y && c0.y - ext.y < hi.y;
            });
            return lot.Stalls.Count > 0 ? lot : null;
        }
    }
}
