using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>입구 하나(2026-12-19 · 생성기 v7) — 좌표는 격자(칸). 바깥 법선 = 벽 방향을 시계로 90°(돌출 벽과 같은 규칙).</summary>
    public readonly struct AccessDoor
    {
        public readonly Vector2 Center, Normal, Tangent;
        /// <summary>공업 · 창고 셔터문이면 참 — 거짓이면 유리문 + 차양.</summary>
        public readonly bool Shutter;
        /// <summary>문 앞에서 보도까지 곧은 보행로 길이(m).</summary>
        public readonly float WalkwayMeters;
        /// <summary>문 앞에서 차도 아스팔트까지(m · 법선 방향 · 막힘 무시).</summary>
        public readonly float RoadMeters;
        public readonly float WallMeters;

        public AccessDoor(Vector2 center, Vector2 normal, Vector2 tangent, bool shutter, float walkwayMeters, float roadMeters, float wallMeters)
        {
            Center = center; Normal = normal; Tangent = tangent; Shutter = shutter; WalkwayMeters = walkwayMeters; RoadMeters = roadMeters; WallMeters = wallMeters;
        }
    }

    /// <summary>
    /// 「길 있음」의 정의(2026-12-19 · 사람 지시 — 블록 안 가운데 줄 집이 보도로 가는 길이 없었다) — 건물마다 현관(입구)에서 보도까지 <b>곧은</b> 보행로가
    /// 있어야 한다: 길이 1칸(20m) 이하 · 다른 대지 · 건물 · 주차장을 지나지 않음 · 현관 쪽 면이 그 도로를 본다(법선 방향으로 곧게 가서 보도에 닿는다).
    /// 생성기 v7(못 맞추는 OSM 건물은 지우고 채운 건물은 처음부터 안 놓는다) · 그리기(보행로 판 · 돌출 건물 입구) · 검사가 이 한 규칙을 같이 쓴다.
    /// 보도 모양은 도로 거리장(<see cref="RoadField"/> — 그리기와 같은 것).
    /// </summary>
    public static class BuildingAccess
    {
        /// <summary>보행로를 따라 재는 표본 간격(m).</summary>
        public const float SampleMeters = .25f;
        /// <summary>입구 앞 막힘 검사 — 문 앞 이 거리까지(m · 2026-12-19 사람 지시 3).</summary>
        public const float FrontMeters = 3f;
        /// <summary>법선 방향으로 차도를 찾는 최대 거리(m · 벽 차례를 정할 때만).</summary>
        public const float RoadSearchMeters = 60f;
        public const float NoRoad = 1000f;

        /// <summary>
        /// 곧은 보행로 — 문(격자)에서 법선 방향으로 폭 2 × halfWidth. 가로 세 줄(−반폭 · 0 · +반폭)이 저마다 도로 땅(보도 · 연석 · 아스팔트)에 닿을 때까지 가고,
        /// 닿기 전에 막힌 점(<paramref name="blocked"/>)이 있으면 실패. 가운데 줄이 처음 닿는 도로 땅이 <b>보도</b>여야 한다(차도 · 연석에 바로 닿으면 실패 — 보도가 없는 길).
        /// 길이 = 세 줄 중 가장 긴 것(보행로 판의 끝 변이 보도에 다 닿게) — maxMeters를 넘으면 실패.
        /// </summary>
        public static bool TraceWalkway(RoadField field, Vector2 door, Vector2 normal, float halfWidthMeters, float cell, float maxMeters,
                                        Func<Vector2, bool> blocked, out float lengthMeters)
        {
            lengthMeters = 0f;
            Vector2 tangent = new(-normal.y, normal.x);
            float longest = 0f;
            for (int k = -1; k <= 1; k++)
            {
                Vector2 start = door + tangent * (k * halfWidthMeters / cell);
                float hit = -1f;
                for (float s = .1f; s <= maxMeters + 1e-3f; s += SampleMeters)
                {
                    Vector2 p = start + normal * (s / cell);
                    field.Sample(p, out float asphalt, out float outer);
                    bool road = asphalt <= RoadGeometry.CurbMeters || outer <= 0f;
                    if (road)
                    {
                        if (k == 0 && !(asphalt > RoadGeometry.CurbMeters && outer <= 0f)) return false;   // 가운데 줄이 보도를 안 거치고 차도 · 연석에 닿았다
                        hit = s;
                        break;
                    }
                    if (blocked != null && blocked(p)) return false;
                }
                if (hit < 0f) return false;
                longest = Mathf.Max(longest, hit);
            }
            // 보행로 판의 끝 변(가로 세 점)이 다 도로 땅 위 — 판이 보도에 닿는다(둥근 모퉁이 끝을 스치고 다시 땅으로 나가는 줄은 안 된다).
            for (int k = -1; k <= 1; k++)
            {
                Vector2 end = door + tangent * (k * halfWidthMeters / cell) + normal * ((longest + .05f) / cell);
                if (!RoadGeometry.OnRoadLand(field, end)) return false;
            }
            lengthMeters = longest;
            return true;
        }

        /// <summary>점(격자)에서 법선 방향으로 차도(아스팔트) 가장자리까지(m) — 없으면 <see cref="NoRoad"/>. 막힘은 안 본다(벽 차례용).</summary>
        public static float RoadAhead(RoadField field, Vector2 from, Vector2 normal, float cell)
        {
            for (float s = 0f; s <= RoadSearchMeters; s += 1f)
                if (field.Asphalt(from + normal * (s / cell)) <= 0f) return s;
            return NoRoad;
        }

        /// <summary>같은 방향으로 이어진 바깥 벽을 하나로 잇는다(칸 경계마다 끊긴 긴 벽 · 작은 조각 이음).</summary>
        public static List<(Vector2 A, Vector2 B)> MergeWalls(IReadOnlyList<(Vector2 A, Vector2 B)> walls)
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

        /// <summary>보행로 폭(m) — 셔터문은 진입판 폭, 유리문은 보행로 폭(<c>cityWalkwayWidthMeters</c>).</summary>
        public static float WalkwayWidthMeters(bool shutter, SimConfig config) => shutter ? config.ExtrudeApronWidthMeters : config.CityWalkwayWidthMeters;

        /// <summary>
        /// 돌출 건물(외곽선 조각) 하나의 입구 — 차도에 가까운 벽 차례(법선 방향 아스팔트까지 · 같으면 벽 차례)로, 1층 입구 자리마다 「앞 3m가 비었고 곧은 보행로가 있다」면 선다.
        /// 벽이 <c>extrudeLongWallMeters</c>를 넘으면 <c>extrudeDoorSpacingMeters</c>마다 하나씩(수 = 올림(길이 ÷ 간격)) — 그 구간 가운데가 안 되면 1m씩 옆으로 옮겨 본다.
        /// 입구가 하나라도 선 첫 벽에서 멈춘다. 하나도 못 서면 빈 목록(= 길 없는 건물). blockedOther = 다른 건물 · 주차장 · 물 · 지도 밖(이 건물 조각은 여기서 따로 본다).
        /// </summary>
        public static List<AccessDoor> PlaceDoors(BuildingPlan plan, IReadOnlyList<(Vector2[] Piece, RectInt Rect)> pieces, IReadOnlyList<(Vector2 A, Vector2 B)> walls,
                                                  RoadField field, SimConfig config, Func<Vector2, bool> blockedOther)
        {
            float cell = config.CellSizeMeters;
            bool shutter = plan.Style == ExtrudeStyle.Industrial;
            float doorW = shutter ? config.ExtrudeShutterWidthMeters : config.ExtrudeDoorWidthMeters;
            float walkHalf = WalkwayWidthMeters(shutter, config) * .5f;
            bool Blocked(Vector2 p)
            {
                if (blockedOther != null && blockedOther(p)) return true;
                foreach (var (piece, _) in pieces) if (ExtrudeGeometry.Inside(piece, p)) return true;
                return false;
            }
            var candidates = new List<(float Road, int Order, Vector2 A, Vector2 B, Vector2 N, Vector2 T, float Len)>();
            List<(Vector2 A, Vector2 B)> merged = MergeWalls(walls);
            for (int w = 0; w < merged.Count; w++)
            {
                var (a, c) = merged[w];
                Vector2 d = c - a;
                float len = d.magnitude * cell;
                if (len < doorW + 1f) continue;
                Vector2 t = d.normalized, n = new(t.y, -t.x);
                candidates.Add((RoadAhead(field, (a + c) * .5f + n * (.05f / cell), n, cell), w, a, c, n, t, len));
            }
            candidates.Sort((p, q) => p.Road != q.Road ? p.Road.CompareTo(q.Road) : p.Order.CompareTo(q.Order));   // 같으면 벽 차례(결정론)
            var doors = new List<AccessDoor>();
            foreach (var w in candidates)
            {
                if (w.Road >= NoRoad) break;   // 법선 쪽에 차도가 없는 벽 — 현관이 도로를 안 본다
                int count = w.Len > config.ExtrudeLongWallMeters ? Mathf.CeilToInt(w.Len / config.ExtrudeDoorSpacingMeters) : 1;
                float margin = Mathf.Max(doorW * .5f + .3f, walkHalf) / w.Len;
                for (int k = 0; k < count; k++)
                {
                    float lo = Mathf.Max(margin, (float)k / count), hi = Mathf.Min(1f - margin, (k + 1f) / count);
                    if (hi < lo) continue;
                    float mid = Mathf.Clamp((k + .5f) / count, lo, hi);
                    float stepF = 1f / w.Len;   // 1m
                    for (int m = 0; ; m++)
                    {
                        // 가운데 → +1m → −1m → +2m → −2m … (구간 밖인 쪽은 건너뛴다 · 양쪽 다 밖이면 끝)
                        float up = mid + m * stepF, down = mid - m * stepF;
                        bool upIn = up <= hi + 1e-4f, downIn = down >= lo - 1e-4f;
                        if (!upIn && !downIn) break;
                        bool placed = false;
                        foreach (float f in m == 0 ? new[] { mid } : new[] { up, down })
                        {
                            if (f > hi + 1e-4f || f < lo - 1e-4f) continue;
                            Vector2 center = Vector2.Lerp(w.A, w.B, f);
                            if (!FrontClear(Blocked, center, w.N, w.T, doorW * .5f, cell)) continue;
                            if (!TraceWalkway(field, center + w.N * (.05f / cell), w.N, walkHalf, cell, cell, Blocked, out float walk)) continue;
                            doors.Add(new AccessDoor(center, w.N, w.T, shutter, walk, RoadAhead(field, center, w.N, cell), w.Len));
                            placed = true;
                            break;
                        }
                        if (placed) break;
                    }
                }
                if (doors.Count > 0) break;
            }
            return doors;
        }

        /// <summary>문 앞 3m(폭 = 문 폭)가 비었나 — 세로 0.3 · 1 · 2 · 3m × 가로 −반폭 · 0 · +반폭.</summary>
        public static bool FrontClear(Func<Vector2, bool> blocked, Vector2 center, Vector2 normal, Vector2 tangent, float halfWidthMeters, float cell)
        {
            foreach (float d in new[] { .3f, 1f, 2f, FrontMeters })
                foreach (float lat in new[] { -halfWidthMeters, 0f, halfWidthMeters })
                    if (blocked(center + (normal * d + tangent * lat) / cell)) return false;
            return true;
        }

        /// <summary>
        /// 모델 하나로 그리는 건물(집 · 상가 · 아파트 …)의 현관 — 모델 정면(+Z) 가운데. center = 모델 자리(격자), facing = 정면 방향(단위 · 격자),
        /// halfDepthMeters = 모델 깊이의 절반(m · 배율 반영).
        /// </summary>
        public static Vector2 ModelDoor(Vector2 center, Vector2 facing, float halfDepthMeters, float cell) => center + facing * (halfDepthMeters / cell);

        /// <summary>단독주택 · 목조주택인가(1층 · 목조 · 2층 단독) — 생성기 v8에서 현관 보행로가 길어도 된다(연립 · 빌라 · 상가는 아니다).</summary>
        public static bool IsDetachedHouse(BuildingType type) => type is BuildingType.House or BuildingType.WoodenHouse or BuildingType.House2;

        /// <summary>
        /// 모델 건물의 현관 보행로 최대 길이(m) — 1칸(20m). 생성기 v8부터 단독주택 · 목조주택은 <c>cityHouseWalkwayMaxMeters</c>(40m · 2026-12-20 6단계 —
        /// 보도가 3m 띠로 좁아지며 길가에서 한 칸 들어간 교외 집의 보행로가 20m를 넘었다). 생성기 · 그리기 · 검사가 같이 읽는다.
        /// </summary>
        public static float MaxWalkwayMeters(BuildingType type, SimConfig config, int generator) =>
            generator >= 8 && IsDetachedHouse(type) ? Mathf.Max(config.CellSizeMeters, config.CityHouseWalkwayMaxMeters) : config.CellSizeMeters;

        /// <summary>문 자리가 모델 가운데에서 옆으로 벗어날 수 있는 가장 큰 거리(m) — 그 종류의 후보 모델 문 자리(<see cref="ModelDoors"/>) × 가장 큰 배율 1.1.</summary>
        public static float MaxDoorOffsetMeters(BuildingType type)
        {
            string[] ids = BuildingTypes.ModelIds(type);
            float worst = 0f;
            if (ids != null) foreach (string id in ids) worst = Mathf.Max(worst, Mathf.Abs(ModelDoors.Of(id).OffsetMeters) * 1.1f);
            return worst;
        }
    }
}
