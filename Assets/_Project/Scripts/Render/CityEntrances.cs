using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>돌출 건물 입구 하나(2026-12-19) — 좌표는 격자(칸). 바깥 법선 = 벽 방향을 시계로 90°(돌출 벽과 같은 규칙).</summary>
    public readonly struct BuildingDoor
    {
        public readonly Vector2 Center, Normal, Tangent;
        /// <summary>공업 · 창고 셔터문이면 참(콘크리트 진입판이 붙는다) — 거짓이면 유리문 + 차양.</summary>
        public readonly bool Shutter;
        /// <summary>문 앞에서 차도 가장자리까지(m · 법선 방향) — 못 찾으면 <see cref="CityEntrances.NoRoad"/>.</summary>
        public readonly float RoadMeters;
        /// <summary>진입판 길이(m · 차도 가장자리 − 연석 · 앞이 막히면 거기까지) — 셔터문만.</summary>
        public readonly float ApronMeters;
        public readonly float WallMeters;
        /// <summary>문 앞에서 보도까지 곧은 보행로(m · 생성기 v7 · 그 밖은 0).</summary>
        public readonly float WalkwayMeters;

        public BuildingDoor(Vector2 center, Vector2 normal, Vector2 tangent, bool shutter, float roadMeters, float apronMeters, float wallMeters, float walkwayMeters = 0f)
        {
            Center = center; Normal = normal; Tangent = tangent; Shutter = shutter; RoadMeters = roadMeters; ApronMeters = apronMeters; WallMeters = wallMeters; WalkwayMeters = walkwayMeters;
        }
    }

    /// <summary>
    /// 입구 자리 규칙(돌출 건물 입구 · 주차장 출입구 · 검사가 같이 쓴다 · 2026-12-19). 차도까지의 거리는 도로 거리장(<see cref="RoadField"/> · 아스팔트까지 m)으로 잰다.
    /// </summary>
    public static partial class CityEntrances
    {
        public const float NoRoad = 1000f;
        /// <summary>벽 앞 막힘 검사 — 문 앞 이 거리까지(m · 사람 지시 3) · 표본 간격 · 연석(m · 도로 그리기와 같은 값).</summary>
        public const float FrontMeters = 3f;
        private const float CurbMeters = CityStreets.CurbMeters;
        /// <summary>법선 방향으로 차도를 찾는 최대 거리(m · 임시).</summary>
        public const float RoadSearchMeters = 60f;

        /// <summary>칸마다 건물 번호(없으면 −1).</summary>
        public static int[] Occupancy(CityLayout city, BuildingFires fires)
        {
            var occ = new int[city.Width * city.Height];
            Array.Fill(occ, -1);
            foreach (Building b in fires.All)
                foreach (RectInt r in b.Parts)
                    for (int y = r.yMin; y < r.yMax; y++)
                        for (int x = r.xMin; x < r.xMax; x++)
                            if (x >= 0 && y >= 0 && x < city.Width && y < city.Height) occ[y * city.Width + x] = b.Id;
            return occ;
        }

        /// <summary>점(격자)에서 법선 방향으로 차도(아스팔트) 가장자리까지(m) — 없으면 <see cref="NoRoad"/>.</summary>
        public static float RoadAhead(RoadField field, Vector2 from, Vector2 normal, float cell)
        {
            for (float s = 0f; s <= RoadSearchMeters; s += 1f)
                if (field.Asphalt(from + normal * (s / cell)) <= 0f) return s;
            return NoRoad;
        }

        /// <summary>점(격자)이 다른 건물 · 주차장 · 지도 밖이라 막혔나(self = 이 건물 번호 · 그 건물의 조각은 따로 본다).</summary>
        public static bool Blocked(CityLayout city, int[] occ, int self, IReadOnlyList<Vector2[]> ownPieces, Vector2 p)
        {
            int ix = Mathf.FloorToInt(p.x), iy = Mathf.FloorToInt(p.y);
            if (ix < 0 || iy < 0 || ix >= city.Width || iy >= city.Height) return true;
            int o = occ[iy * city.Width + ix];
            if (o >= 0 && o != self) return true;
            if (ownPieces != null) foreach (Vector2[] piece in ownPieces) if (ExtrudeGeometry.Inside(piece, p)) return true;
            return city.InParkingLot(p);
        }

        /// <summary>생성기 v7 보행로 · 입구가 못 지나는 점(격자) — 지도 밖 · 다른 건물 칸 · 생성기가 만든 주차장 판 · 물. 그리기 차례와 무관하게 같다.</summary>
        public static bool AccessBlocked(CityLayout city, int[] occ, int self, Vector2 p)
        {
            int ix = Mathf.FloorToInt(p.x), iy = Mathf.FloorToInt(p.y);
            if (ix < 0 || iy < 0 || ix >= city.Width || iy >= city.Height) return true;
            int o = occ[iy * city.Width + ix];
            if (o >= 0 && o != self) return true;
            return city.InGeneratedLot(p) || WaterAt(city, p);
        }

        /// <summary>점(격자)이 물 칸인가(보행로가 못 지난다).</summary>
        public static bool WaterAt(CityLayout city, Vector2 p)
        {
            int ix = Mathf.FloorToInt(p.x), iy = Mathf.FloorToInt(p.y);
            return city.WasWater(ix, iy) && city.RoadClassAt(ix, iy) == RoadClass.None;
        }

        /// <summary>문 앞 3m(폭 = 문 폭)가 비었나 — 세로 0.3 · 1 · 2 · 3m × 가로 −반폭 · 0 · +반폭.</summary>
        public static bool FrontClear(CityLayout city, int[] occ, int self, IReadOnlyList<Vector2[]> ownPieces, Vector2 center, Vector2 normal, Vector2 tangent, float halfWidthMeters, float cell)
        {
            foreach (float d in new[] { .3f, 1f, 2f, FrontMeters })
                foreach (float lat in new[] { -halfWidthMeters, 0f, halfWidthMeters })
                    if (Blocked(city, occ, self, ownPieces, center + (normal * d + tangent * lat) / cell)) return false;
            return true;
        }

        /// <summary>같은 방향으로 이어진 바깥 벽을 하나로 잇는다(칸 경계마다 끊긴 긴 벽 · 작은 조각 이음).</summary>
        public static List<(Vector2 A, Vector2 B)> MergeWalls(List<(Vector2 A, Vector2 B)> walls)
        {
            var list = new List<(Vector2 A, Vector2 B)>(walls);
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < list.Count && !merged; i++)
                    for (int j = 0; j < list.Count && !merged; j++)
                    {
                        if (i == j || (list[i].B - list[j].A).sqrMagnitude > 1e-6f) continue;
                        Vector2 d1 = (list[i].B - list[i].A).normalized, d2 = (list[j].B - list[j].A).normalized;
                        if (Mathf.Abs(d1.x * d2.y - d1.y * d2.x) > 1e-3f || Vector2.Dot(d1, d2) < 0f) continue;
                        list[i] = (list[i].A, list[j].B);
                        list.RemoveAt(j);
                        merged = true;
                    }
            }
            return list;
        }

        /// <summary>
        /// 건물 하나의 입구(사람 지시) — 가장 가까운 차도 쪽 벽 1층. 그 벽이 <c>extrudeLongWallMeters</c>를 넘으면 <c>extrudeDoorSpacingMeters</c>마다 하나씩(수 = 올림(길이 ÷ 간격)).
        /// 그 벽 앞이 막혔으면(다른 건물 · 주차장 · 이 건물의 안쪽) 다음으로 가까운 벽. 입구가 하나도 못 서면 빈 목록.
        /// </summary>
        public static List<BuildingDoor> PlaceDoors(Building b, BuildingPlan plan, IReadOnlyList<(Vector2 A, Vector2 B)> walls, IReadOnlyList<Vector2[]> pieces,
                                                    CityLayout city, int[] occ, RoadField field, SimConfig config)
        {
            float cell = config.CellSizeMeters;
            bool shutter = plan.Style == ExtrudeStyle.Industrial;
            if (city.GeneratorVersion >= 7)
            {
                // 생성기 v7(2026-12-19) — 「길 있음」 새 정의: 입구마다 보도까지 곧은 보행로(20m · 다른 대지 · 건물 · 주차장 안 지남 · 도로를 보는 면). 생성기와 같은 규칙.
                var own = new List<(Vector2[] Piece, RectInt Rect)>();
                foreach (Vector2[] piece in pieces) own.Add((piece, default));
                var result = new List<BuildingDoor>();
                foreach (AccessDoor d in BuildingAccess.PlaceDoors(plan, own, walls, field, config, p => AccessBlocked(city, occ, b.Id, p)))
                    result.Add(new BuildingDoor(d.Center, d.Normal, d.Tangent, d.Shutter, d.RoadMeters,
                        d.Shutter ? ApronLength(city, occ, b.Id, pieces, d.Center, d.Normal, d.RoadMeters, cell) : 0f, d.WallMeters, d.WalkwayMeters));
                return result;
            }
            float doorW = shutter ? config.ExtrudeShutterWidthMeters : config.ExtrudeDoorWidthMeters;
            var candidates = new List<(float Road, Vector2 A, Vector2 B, Vector2 N, Vector2 T, float Len)>();
            foreach (var (a, c) in MergeWalls(new List<(Vector2, Vector2)>(walls)))
            {
                Vector2 d = c - a;
                float len = d.magnitude * cell;
                if (len < doorW + 1f) continue;
                Vector2 t = d.normalized, n = new(t.y, -t.x);
                candidates.Add((RoadAhead(field, (a + c) * .5f + n * (.05f / cell), n, cell), a, c, n, t, len));
            }
            candidates.Sort((p, q) => p.Road.CompareTo(q.Road));
            var doors = new List<BuildingDoor>();
            foreach (var w in candidates)
            {
                int count = w.Len > config.ExtrudeLongWallMeters ? Mathf.CeilToInt(w.Len / config.ExtrudeDoorSpacingMeters) : 1;
                float margin = (doorW * .5f + .3f) / w.Len;
                for (int k = 0; k < count; k++)
                {
                    float f = Mathf.Clamp((k + .5f) / count, margin, 1f - margin);
                    Vector2 center = Vector2.Lerp(w.A, w.B, f);
                    if (!FrontClear(city, occ, b.Id, pieces, center, w.N, w.T, doorW * .5f, cell)) continue;
                    float road = RoadAhead(field, center, w.N, cell);
                    doors.Add(new BuildingDoor(center, w.N, w.T, shutter, road, shutter ? ApronLength(city, occ, b.Id, pieces, center, w.N, road, cell) : 0f, w.Len));
                }
                if (doors.Count > 0) break;
            }
            return doors;
        }

        /// <summary>셔터문 진입판 길이 — 차도 가장자리(연석 앞)까지 · 도중에 다른 건물 · 주차장이 나오면 거기까지 · 차도가 없으면 한 구역(20m) 안에서 멈춘다.</summary>
        private static float ApronLength(CityLayout city, int[] occ, int self, IReadOnlyList<Vector2[]> pieces, Vector2 center, Vector2 normal, float roadMeters, float cell)
        {
            float limit = roadMeters >= NoRoad ? 20f : Mathf.Max(0f, roadMeters - CurbMeters);
            float length = 0f;
            for (float s = .5f; s <= limit; s += .5f)
            {
                if (Blocked(city, occ, self, pieces, center + normal * (s / cell))) break;
                length = s;
            }
            return length;
        }
    }
}
