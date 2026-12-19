using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>주차칸 하나 — 가운데(격자 좌표) · 통로 쪽 방향(단위 벡터 · 격자 좌표) · 세운 차가 있나.</summary>
    public readonly struct ParkingStall
    {
        public readonly Vector2 Center;
        public readonly Vector2 Front;
        public readonly bool Car;

        public ParkingStall(Vector2 center, Vector2 front, bool car)
        {
            Center = center;
            Front = front;
            Car = car;
        }
    }

    /// <summary>
    /// 주차장 출입구 진입로(2026-12-19 · 그리기 전용 · 렌더가 <c>CityEntrances.EnsureRamps</c>로 정한다) — 통로 끝에서 가장 가까운 차도까지 폭 7m 아스팔트.
    /// 좌표는 격자(칸). 꺾임점 Path = 시작(통로 안) · (모퉁이) · 차도에 닿는 점. 마지막 길(Direction)이 차도로 간다.
    /// </summary>
    public sealed class ParkingRamp
    {
        public Vector2[] Path;
        /// <summary>마지막 길의 방향(단위) · 가로 방향(단위) · 마지막 길 시작점(격자).</summary>
        public Vector2 Direction, Lateral, LegStart;
        /// <summary>가운데 선이 차도 아스팔트 가장자리(거리 0)와 만나는 점(격자).</summary>
        public Vector2 RoadPoint;
        public float WidthMeters, LengthMeters;
        /// <summary>통로 끝(통로 가운데 선 · 격자)과 그 통로의 줄 방향 쪽(+1 · −1).</summary>
        public Vector2 AisleEnd;
        /// <summary>가로선(폭 1m 간격 · 왼쪽부터)마다 마지막 길 시작점에서 잰 거리(m) — 연석 바깥(차도 거리 0.3m) · 차도 가장자리(0) · 경사 끝(−0.4m).</summary>
        public float[] CurbOuter, RoadEdge, SlopeEnd;
        /// <summary>연석을 끊는 구간(마지막 길 방향 m · LegStart 기준).</summary>
        public float CutFrom, CutTo;
        /// <summary>
        /// (2026-12-19 2차) 가로선마다 보도가 시작하는 거리(m · 보도 바깥 가장자리 · 도로 땅) — 그 앞까지 아스팔트, 거기서 차도까지 보도 색 낮춘 경사.
        /// 보도 · 연석 · 흰 가장자리선은 [보도 시작 최소, CutTo] × 진입로 폭에서 끊는다.
        /// </summary>
        public float[] SidewalkFrom;
        /// <summary>차단봉 — 마지막 길 방향 거리(m · 기둥 가운데) · 기둥이 선 쪽(가로 +1 · −1). 표지판 — 길 방향 · 가로 거리(m · LegStart 기준) · 못 둔 곳이면 SignOk 거짓.</summary>
        public float BarrierS;
        public int BarrierSide = 1;
        public float SignAlong, SignLateral;
        public bool SignOk;
        /// <summary>주차 타워 차 입구 진입로면 그 건물 번호(평지 주차장은 −1).</summary>
        public int TowerId = -1;
    }

    /// <summary>
    /// OSM 주차장 하나(생성기 v6 · 2026-12-18 · 사람 지시 「주차장 다시 만들기」) — 외곽선을 블록 보도 안쪽(도로 아닌 블록 칸 · 건물 · 소방서 대지 · 철도 · 물 제외)으로
    /// 자른 땅을 <see cref="SampleMeters"/> 간격으로 찍은 부호 거리(가장자리까지 m · 안쪽 +)와 그 위의 주차칸 · 입구. 그리기 전용이다 — 시뮬 칸은 안 건드린다.
    /// </summary>
    public sealed class ParkingLot
    {
        /// <summary>표본 간격(m).</summary>
        public const float SampleMeters = .5f;
        /// <summary>가장자리 풀 띠(1.5m · 사람 지시) · 그 안쪽 연석 폭(m · 임시) · 주차칸 2.5×5m · 통로 7m · 입구 7m(사람 지시).</summary>
        public const float EdgeMeters = 1.5f, CurbMeters = .3f, StallWidth = 2.5f, StallDepth = 5f, AisleMeters = 7f, EntranceMeters = 7f;

        public int Index;
        /// <summary>OSM 외곽선(격자 좌표).</summary>
        public Vector2[] Outline;
        /// <summary>표본 격자의 왼쪽 아래 모서리(격자 좌표) · 칸 크기(m) · 표본 수.</summary>
        public Vector2 Origin;
        public float CellMeters;
        public int Width, Height;
        /// <summary>표본마다 부호 거리(m) — 안쪽은 가장 가까운 바깥 표본까지 +, 바깥은 가장 가까운 안쪽 표본까지 −.</summary>
        public float[] Distance;
        /// <summary>입구 자리(풀 띠 · 연석을 걷어 아스팔트로) 표본.</summary>
        public bool[] Entrance;
        /// <summary>줄 방향(가장 긴 변 · 단위 벡터 · 격자 좌표).</summary>
        public Vector2 Axis;
        public Vector2 EntranceCenter, EntranceDirection;
        public readonly List<ParkingStall> Stalls = new();
        /// <summary>출입구 진입로(렌더가 정한다 · 못 찾으면 null).</summary>
        public ParkingRamp Ramp;
        /// <summary>
        /// 생성기 v8이 정한 진입로(2026-12-19 3차) — 판 앞 가장자리의 통로 가운데(Opening) → 차도(Normal · 곧게 · 도로와 직각). 있으면 그리기는 자리를 다시 찾지 않고 이것으로 진입로를 만든다.
        /// 옛 판(v6 · v7)은 null — 그리기가 통로 끝에서 찾는다.
        /// </summary>
        public TowerRamp? Planned;
        /// <summary>생성기 v8 — 첫 규칙으로 못 내 다시 시도(어느 도로 쪽 면이든 · 교차로 기준 낮춤)로 살린 주차장인가(보고 · 캡처 자리용).</summary>
        public bool Revived;
        /// <summary>안쪽 표본 수 · 아스팔트 표본 수(넓이 = 수 × 0.25m²).</summary>
        public int InsideSamples, AsphaltSamples;

        public float StepGrid => SampleMeters / CellMeters;
        public Vector2 SampleAt(int i, int j) => Origin + new Vector2((i + .5f) * StepGrid, (j + .5f) * StepGrid);

        /// <summary>층 값(마칭 스퀘어용 · 0보다 크면 그 층 안) — 0 풀(외곽선 안) · 1 연석 · 2 아스팔트. 입구 표본은 연석 · 아스팔트를 풀 띠까지 연다.</summary>
        public float Level(int i, int j, int layer)
        {
            if (i < 0 || j < 0 || i >= Width || j >= Height) return -1f;
            int k = j * Width + i;
            float d = Distance[k];
            if (layer == 0) return d;
            float inset = layer == 1 ? EdgeMeters - CurbMeters : EdgeMeters;
            if (Entrance[k] && d > 0f) return Mathf.Max(d - inset, .25f);
            return d - inset;
        }

        /// <summary>격자 좌표의 점이 아스팔트(통로를 깔 수 있는 곳 · 입구 포함)인가 — 가장 가까운 표본으로 본다.</summary>
        public bool AsphaltAt(Vector2 grid)
        {
            Vector2 s = (grid - Origin) / StepGrid;
            return Level(Mathf.FloorToInt(s.x), Mathf.FloorToInt(s.y), 2) >= 0f;
        }

        /// <summary>주차칸을 둘 수 있는 아스팔트인가 — 가장자리에서 1.5m 넘게 안쪽(입구로 연 자리는 아니다).</summary>
        public bool StallGroundAt(Vector2 grid)
        {
            Vector2 s = (grid - Origin) / StepGrid;
            int i = Mathf.FloorToInt(s.x), j = Mathf.FloorToInt(s.y);
            if (i < 0 || j < 0 || i >= Width || j >= Height) return false;
            int k = j * Width + i;
            return Distance[k] >= EdgeMeters && !Entrance[k];
        }

        /// <summary>주차칸(가운데 · 통로 쪽 방향 · 격자 좌표)이 전부 칸을 둘 수 있는 아스팔트인가 — 칸 넓이의 98%를 5×9점으로 본다(검사와 같은 촘촘함).</summary>
        public bool StallFits(Vector2 center, Vector2 front)
        {
            Vector2 side = new(-front.y, front.x);
            float wGrid = StallWidth / CellMeters, dGrid = StallDepth / CellMeters;
            for (int a = 0; a <= 4; a++)
                for (int b = 0; b <= 8; b++)
                    if (!StallGroundAt(center + side * ((a / 4f - .5f) * .98f * wGrid) + front * ((b / 8f - .5f) * .98f * dGrid))) return false;
            return true;
        }
    }

    /// <summary>주차장 판 · 주차칸 배치(생성기 v6이 부른다 · 결정론 — 난수 없음, 세운 차는 시드를 섞은 해시).</summary>
    public static class ParkingLayout
    {
        /// <summary>
        /// 주차장 하나를 만든다. allowed(x, y) = 그 칸에 주차장 판을 깔아도 되나(블록 안 · 건물 · 도로 · 물 아님), roadDistance(x, y) = 그 칸에서 가장 가까운 도시 길까지 칸 수.
        /// 주차칸이 하나도 안 들어가면 null.
        /// </summary>
        public static ParkingLot Build(int index, Vector2[] outline, float cellMeters, Func<int, int, bool> allowed, Func<int, int, float> roadDistance,
                                       float carFraction, int seed) => Build(index, outline, cellMeters, allowed, roadDistance, carFraction, seed, out _);

        /// <summary>dropReason — 0 깔았다 · 1 외곽선 안에 블록 빈 땅이 없다(도로 · 건물 · 물 위) · 2 너무 좁아 가장자리 1.5m 안쪽에 아스팔트가 안 남는다 · 3 외곽선이 잘못.</summary>
        public static ParkingLot Build(int index, Vector2[] outline, float cellMeters, Func<int, int, bool> allowed, Func<int, int, float> roadDistance,
                                       float carFraction, int seed, out int dropReason)
        {
            dropReason = 3;
            if (outline == null || outline.Length < 3) return null;
            Vector2 min = outline[0], max = outline[0];
            foreach (Vector2 p in outline) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            float step = ParkingLot.SampleMeters / cellMeters;
            const int pad = 3;
            var lot = new ParkingLot
            {
                Index = index,
                Outline = outline,
                CellMeters = cellMeters,
                Origin = min - Vector2.one * (pad * step),
                Width = Mathf.CeilToInt((max.x - min.x) / step) + pad * 2,
                Height = Mathf.CeilToInt((max.y - min.y) / step) + pad * 2,
            };
            int w = lot.Width, h = lot.Height, n = w * h;
            if (n <= 0 || n > 4_000_000) return null;
            var inside = new bool[n];
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    Vector2 p = lot.SampleAt(i, j);
                    if (!allowed(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y)) || !InPolygon(outline, p)) continue;
                    inside[j * w + i] = true;
                    lot.InsideSamples++;
                }
            dropReason = 1;
            if (lot.InsideSamples == 0) return null;

            // 부호 거리(m) — 표본 중심 사이 거리에서 반 칸을 뺀다(가장자리는 두 표본 사이).
            float[] toOutside = Edt(inside, w, h, wantInside: false);
            float[] toInside = Edt(inside, w, h, wantInside: true);
            lot.Distance = new float[n];
            for (int k = 0; k < n; k++)
                lot.Distance[k] = inside[k] ? Mathf.Sqrt(toOutside[k]) * ParkingLot.SampleMeters - ParkingLot.SampleMeters * .5f
                                            : -(Mathf.Sqrt(toInside[k]) * ParkingLot.SampleMeters - ParkingLot.SampleMeters * .5f);
            lot.Entrance = new bool[n];

            // 줄 방향 = 외곽선의 가장 긴 변(사람 지시).
            float longest = -1f;
            for (int k = 0; k < outline.Length; k++)
            {
                Vector2 e = outline[(k + 1) % outline.Length] - outline[k];
                if (e.sqrMagnitude > longest) { longest = e.sqrMagnitude; lot.Axis = e.normalized; }
            }

            PlaceEntrance(lot, inside, roadDistance);
            for (int k = 0; k < n; k++) if (lot.Level(k % w, k / w, 2) >= 0f) lot.AsphaltSamples++;
            PlaceStalls(lot, carFraction, seed);
            // 주차칸이 하나도 안 들어가는 작은 주차장(폭 15m 아래 등)도 OSM 외곽선대로 판(풀 가장자리 · 아스팔트)은 깐다 — 칸 선 · 차만 없다.
            dropReason = lot.AsphaltSamples > 0 ? 0 : 2;
            return lot.AsphaltSamples > 0 ? lot : null;
        }

        /// <summary>
        /// 입구 하나(7m) — 안쪽 가장자리 표본 중 바깥 표본이 놓인 칸이 도시 길에 가장 가까운 것(같으면 아스팔트 무게중심에 가까운 것).
        /// 그 둘레 반지름 3.5m의 풀 띠 · 연석을 아스팔트로 연다.
        /// </summary>
        private static void PlaceEntrance(ParkingLot lot, bool[] inside, Func<int, int, float> roadDistance)
        {
            int w = lot.Width, h = lot.Height;
            Vector2 center = Vector2.zero;
            int count = 0;
            for (int k = 0; k < inside.Length; k++)
                if (lot.Distance[k] >= ParkingLot.EdgeMeters) { center += lot.SampleAt(k % w, k / w); count++; }
            if (count == 0) return;
            center /= count;
            float bestRoad = float.MaxValue, bestCenter = float.MaxValue;
            int best = -1;
            Vector2 bestOut = default;
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    int k = j * w + i;
                    if (!inside[k] || lot.Distance[k] > ParkingLot.SampleMeters) continue;
                    foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    {
                        int ni = i + dx, nj = j + dy;
                        if (ni < 0 || nj < 0 || ni >= w || nj >= h || inside[nj * w + ni]) continue;
                        Vector2 o = lot.SampleAt(ni, nj);
                        float road = roadDistance(Mathf.FloorToInt(o.x), Mathf.FloorToInt(o.y));
                        float c = (lot.SampleAt(i, j) - center).sqrMagnitude;
                        if (road > bestRoad || (road == bestRoad && c >= bestCenter)) continue;
                        bestRoad = road; bestCenter = c; best = k; bestOut = new Vector2(dx, dy);
                    }
                }
            if (best < 0) return;
            lot.EntranceCenter = lot.SampleAt(best % w, best / w);
            lot.EntranceDirection = bestOut;
            float radius = ParkingLot.EntranceMeters * .5f / lot.CellMeters;
            for (int k = 0; k < inside.Length; k++)
                if (inside[k] && lot.Distance[k] < ParkingLot.EdgeMeters + ParkingLot.SampleMeters &&
                    (lot.SampleAt(k % w, k / w) - lot.EntranceCenter).magnitude <= radius)
                    lot.Entrance[k] = true;
        }

        /// <summary>
        /// 주차칸 2.5×5m · 통로 7m · 줄은 가장 긴 변과 나란히(사람 지시). 줄 묶음 = 칸 5m · 통로 7m · 칸 5m(17m)을 되풀이하고 끝에 12m가 남으면 칸 · 통로 한 줄.
        /// 칸과 그 앞 통로 자리가 모두 아스팔트여야 칸을 둔다. 줄 시작 위치(가로 0 · 1.25m × 세로 0~16m)를 훑어 칸이 가장 많은 것을 쓴다.
        /// </summary>
        private static void PlaceStalls(ParkingLot lot, float carFraction, int seed)
        {
            Vector2 u = lot.Axis, v = new(-u.y, u.x);
            float m = lot.CellMeters;
            float uMin = float.MaxValue, uMax = float.MinValue, vMin = float.MaxValue, vMax = float.MinValue;
            int w = lot.Width;
            for (int k = 0; k < lot.Distance.Length; k++)
            {
                if (lot.Level(k % w, k / w, 2) < 0f) continue;
                Vector2 p = lot.SampleAt(k % w, k / w) * m;
                float a = Vector2.Dot(p, u), b = Vector2.Dot(p, v);
                uMin = Mathf.Min(uMin, a); uMax = Mathf.Max(uMax, a); vMin = Mathf.Min(vMin, b); vMax = Mathf.Max(vMax, b);
            }
            if (uMin > uMax) return;
            bool Clear(float a0, float a1, float b0, float b1)
            {
                for (int ia = 0; ia <= 2; ia++)
                    for (int ib = 0; ib <= 4; ib++)
                    {
                        float a = Mathf.Lerp(a0 + .15f, a1 - .15f, ia / 2f), b = Mathf.Lerp(b0 + .15f, b1 - .15f, ib / 4f);
                        if (!lot.AsphaltAt((u * a + v * b) / m)) return false;
                    }
                return true;
            }
            var best = new List<(Vector2 center, Vector2 front)>();
            var trial = new List<(Vector2 center, Vector2 front)>();
            const float W = ParkingLot.StallWidth, D = ParkingLot.StallDepth, A = ParkingLot.AisleMeters;
            for (int ov = 0; ov <= 16; ov++)
                foreach (float ou in new[] { 0f, W * .5f })
                {
                    trial.Clear();
                    float b = vMin - .25f + ov;
                    while (b + D + A <= vMax + .25f + 1e-3f)
                    {
                        // 칸(앞이 +v 통로) · 통로 · 칸(앞이 −v 통로)
                        float aisle0 = b + D, aisle1 = b + D + A;
                        for (float a = uMin - .25f + ou; a + W <= uMax + .25f + 1e-3f; a += W)
                        {
                            Vector2 rowA = (u * (a + W * .5f) + v * (b + D * .5f)) / m, rowB = (u * (a + W * .5f) + v * (aisle1 + D * .5f)) / m;
                            if (lot.StallFits(rowA, v) && Clear(a, a + W, aisle0, aisle1)) trial.Add((rowA, v));
                            if (aisle1 + D <= vMax + .25f + 1e-3f && lot.StallFits(rowB, -v) && Clear(a, a + W, aisle0, aisle1)) trial.Add((rowB, -v));
                        }
                        b += D + A + D;
                    }
                    if (trial.Count > best.Count) { best.Clear(); best.AddRange(trial); }
                }
            for (int s = 0; s < best.Count; s++)
            {
                uint hash = (uint)(seed * 73856093) ^ (uint)(lot.Index * 19349663) ^ (uint)(s * 83492791);
                hash ^= hash >> 13; hash *= 0x5bd1e995; hash ^= hash >> 15;
                lot.Stalls.Add(new ParkingStall(best[s].center, best[s].front, (hash & 0xFFFF) / 65536f < carFraction));
            }
        }

        /// <summary>
        /// 생성기 v8 주차장(2026-12-19 3차 · 사람 확인 「주차장 테두리가 울퉁불퉁하다 · 진입로가 통로와 안 맞는다」) — OSM 외곽선을 그대로 쓰지 않고 <b>곧은 변</b>의 판으로 다시 짠다.
        ///   · 틀 = <paramref name="inward"/>(차도에서 주차장 안쪽으로 · 격자 축 방향 — 이 도시의 블록 · 길은 격자 축을 따른다). 판의 변은 전부 이 축에 나란하거나 직각이다.
        ///   · 차도 쪽 앞 줄 = 가로 통로 7m(통로들을 잇는다). 그 뒤로 묶음(주차칸 5 · 통로 7 · 주차칸 5 = 17m, 끝에 12m가 남으면 주차칸 · 통로 한 줄)을 가로로 늘어놓고,
        ///     묶음마다 깔 수 있는 깊이만큼(주차칸 2.5m 단위) 뒤로 뻗는다 — 판의 뒤 가장자리는 17m 계단(곧은 변)이다.
        ///   · 통로는 차도 쪽을 보고 곧게 뻗으므로 진입로가 통로 끝과 일직선으로 이어진다(<paramref name="aisleFronts"/> = 통로마다 판 앞 가장자리의 가운데 · 격자).
        /// free(p) = 그 점(격자)에 판을 깔아도 되나(블록 안 · 건물 · 도로 · 물 · 보행로 아님). 외곽선 안 · free인 표본에서 가장자리 1.5m(풀 띠 + 연석)를 뺀 곳에만 아스팔트가 온다.
        /// 주차칸 둘째 줄까지 못 넣으면(깊이 12m · 폭 12m 미만) null.
        /// </summary>
        public static ParkingLot BuildV8(int index, Vector2[] outline, float cellMeters, Func<Vector2, bool> free, Vector2Int inward, float carFraction, int seed, List<Vector2> aisleFronts)
        {
            aisleFronts?.Clear();
            if (outline == null || outline.Length < 3 || inward.sqrMagnitude != 1) return null;
            Vector2 min = outline[0], max = outline[0];
            foreach (Vector2 p in outline) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            float step = ParkingLot.SampleMeters / cellMeters;
            const int pad = 3;
            var lot = new ParkingLot
            {
                Index = index,
                Outline = outline,
                CellMeters = cellMeters,
                Origin = min - Vector2.one * (pad * step),
                Width = Mathf.CeilToInt((max.x - min.x) / step) + pad * 2,
                Height = Mathf.CeilToInt((max.y - min.y) / step) + pad * 2,
            };
            int w = lot.Width, h = lot.Height, n = w * h;
            if (n <= 0 || n > 4_000_000) return null;
            // 가장자리(풀 띠 1.2 + 연석 0.3 = 1.5m = 표본 3개)를 뺀 「아스팔트를 깔 수 있는 표본」 — 둘레 7×7 표본이 전부 외곽선 안 · free. 적분 그림으로 센다.
            const int edge = 3;
            var sum = new int[(w + 1) * (h + 1)];
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    Vector2 p = lot.SampleAt(i, j);
                    int raw = InPolygon(outline, p) && free(p) ? 1 : 0;
                    sum[(j + 1) * (w + 1) + i + 1] = raw + sum[j * (w + 1) + i + 1] + sum[(j + 1) * (w + 1) + i] - sum[j * (w + 1) + i];
                }
            bool Core(int i, int j)
            {
                int i0 = i - edge, j0 = j - edge, i1 = i + edge + 1, j1 = j + edge + 1;
                if (i0 < 0 || j0 < 0 || i1 > w || j1 > h) return false;
                return sum[j1 * (w + 1) + i1] - sum[j0 * (w + 1) + i1] - sum[j1 * (w + 1) + i0] + sum[j0 * (w + 1) + i0] == (2 * edge + 1) * (2 * edge + 1);
            }
            // 틀 좌표: a = 차도에서 안쪽으로(0이 차도 쪽), b = 가로.
            bool alongX = inward.x != 0, flip = (alongX ? inward.x : inward.y) < 0;
            int na = alongX ? w : h, nb = alongX ? h : w;
            int Index(int a, int b) { int aa = flip ? na - 1 - a : a; return alongX ? b * w + aa : aa * w + b; }
            // run[a, b] = (a, b)에서 안쪽으로 이어지는 깔 수 있는 표본 수.
            var run = new int[na * nb];
            for (int b = 0; b < nb; b++)
                for (int a = na - 1; a >= 0; a--)
                {
                    int k = Index(a, b);
                    run[a * nb + b] = Core(k % w, k / w) ? (a + 1 < na ? run[(a + 1) * nb + b] : 0) + 1 : 0;
                }
            // 치수(표본) — 가로 통로 7m = 14 · 주차칸 폭 2.5m = 5 · 묶음 17m = 34 · 한쪽 묶음 12m = 24 · 가장 얕은 판 = 가로 통로 + 주차칸 두 줄 = 24.
            const int cross = 14, row = 5, both = 34, single = 24, least = cross + 2 * row, deepest = 240;
            int bestStalls = 0, bestA = -1;
            var bestModules = new List<(int b, int width, int rows)>();
            var modules = new List<(int b, int width, int rows)>();
            for (int a0 = 0; a0 + least <= na; a0 += 2)
            {
                int b = 0;
                while (b < nb)
                {
                    if (run[a0 * nb + b] < least) { b++; continue; }
                    int b0 = b;
                    while (b < nb && run[a0 * nb + b] >= least) b++;
                    int length = b - b0;
                    if (length < single) continue;
                    int full = length / both, rest = length - full * both;
                    bool extra = rest >= single;
                    int used = full * both + (extra ? single : 0), offset = (length - used) / 2;
                    modules.Clear();
                    int stalls = 0;
                    for (int m = 0; m < full + (extra ? 1 : 0); m++)
                    {
                        int mb = b0 + offset + m * both, width = m < full ? both : single, depth = deepest;
                        for (int q = mb; q < mb + width; q++) depth = Mathf.Min(depth, run[a0 * nb + q]);
                        int rows = (depth - cross) / row;
                        modules.Add((mb, width, rows));
                        stalls += rows * (width == both ? 2 : 1);
                    }
                    if (stalls <= bestStalls) continue;
                    bestStalls = stalls;
                    bestA = a0;
                    bestModules.Clear();
                    bestModules.AddRange(modules);
                }
            }
            if (bestA < 0) return null;

            var inside = new bool[n];
            foreach ((int mb, int width, int rows) in bestModules)
                for (int a = bestA - edge; a < bestA + cross + rows * row + edge; a++)
                    for (int b = mb - edge; b < mb + width + edge; b++)
                    {
                        if (a < 0 || b < 0 || a >= na || b >= nb) continue;
                        int k = Index(a, b);
                        if (!inside[k]) { inside[k] = true; lot.InsideSamples++; }
                    }
            float[] toOutside = Edt(inside, w, h, wantInside: false);
            float[] toInside = Edt(inside, w, h, wantInside: true);
            lot.Distance = new float[n];
            for (int k = 0; k < n; k++)
                lot.Distance[k] = inside[k] ? Mathf.Sqrt(toOutside[k]) * ParkingLot.SampleMeters - ParkingLot.SampleMeters * .5f
                                            : -(Mathf.Sqrt(toInside[k]) * ParkingLot.SampleMeters - ParkingLot.SampleMeters * .5f);
            lot.Entrance = new bool[n];
            lot.Axis = inward;
            for (int k = 0; k < n; k++) if (lot.Level(k % w, k / w, 2) >= 0f) lot.AsphaltSamples++;

            // 틀 좌표(표본 단위 · 연속) → 격자 좌표.
            Vector2 Grid(float a, float b)
            {
                float aa = flip ? na - a : a;
                return lot.Origin + (alongX ? new Vector2(aa, b) : new Vector2(b, aa)) * step;
            }
            Vector2 across = alongX ? Vector2.up : Vector2.right;
            int s = 0;
            void Stall(Vector2 center, Vector2 front)
            {
                if (!lot.StallFits(center, front)) return;
                uint hash = (uint)(seed * 73856093) ^ (uint)(lot.Index * 19349663) ^ (uint)(s++ * 83492791);
                hash ^= hash >> 13; hash *= 0x5bd1e995; hash ^= hash >> 15;
                lot.Stalls.Add(new ParkingStall(center, front, (hash & 0xFFFF) / 65536f < carFraction));
            }
            foreach ((int mb, int width, int rows) in bestModules)
            {
                for (int r = 0; r < rows; r++)
                {
                    float a = bestA + cross + r * row + row * .5f;
                    Stall(Grid(a, mb + 5f), across);
                    if (width == both) Stall(Grid(a, mb + both - 5f), -across);
                }
                aisleFronts?.Add(Grid(bestA, mb + 17f));
            }
            return lot;
        }

        public static bool InPolygon(Vector2[] poly, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                Vector2 a = poly[i], b = poly[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside;
        }

        /// <summary>정확한 유클리드 거리 변환(Felzenszwalb) — 표본마다 가장 가까운 대상 표본까지 거리²(표본 단위). wantInside면 안쪽 표본이 대상.</summary>
        private static float[] Edt(bool[] inside, int w, int h, bool wantInside)
        {
            const float Inf = 1e20f;
            var f = new float[w * h];
            for (int k = 0; k < f.Length; k++) f[k] = inside[k] == wantInside ? 0f : Inf;
            int size = Mathf.Max(w, h);
            var line = new float[size];
            var outLine = new float[size];
            var v = new int[size];
            var z = new float[size + 1];
            for (int i = 0; i < w; i++)
            {
                for (int j = 0; j < h; j++) line[j] = f[j * w + i];
                Edt1(line, h, outLine, v, z);
                for (int j = 0; j < h; j++) f[j * w + i] = outLine[j];
            }
            for (int j = 0; j < h; j++)
            {
                Array.Copy(f, j * w, line, 0, w);
                Edt1(line, w, outLine, v, z);
                Array.Copy(outLine, 0, f, j * w, w);
            }
            return f;
        }

        private static void Edt1(float[] f, int n, float[] d, int[] v, float[] z)
        {
            int k = 0;
            v[0] = 0;
            z[0] = float.NegativeInfinity;
            z[1] = float.PositiveInfinity;
            for (int q = 1; q < n; q++)
            {
                float s = ((f[q] + q * q) - (f[v[k]] + v[k] * v[k])) / (2 * q - 2 * v[k]);
                while (s <= z[k])
                {
                    k--;
                    s = ((f[q] + q * q) - (f[v[k]] + v[k] * v[k])) / (2 * q - 2 * v[k]);
                }
                k++;
                v[k] = q;
                z[k] = s;
                z[k + 1] = float.PositiveInfinity;
            }
            k = 0;
            for (int q = 0; q < n; q++)
            {
                while (z[k + 1] < q) k++;
                d[q] = (q - v[k]) * (q - v[k]) + f[v[k]];
            }
        }
    }
}
