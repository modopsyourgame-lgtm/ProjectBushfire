using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 주차장 출입구 진입로(2026-12-19 · 사람 지시) — 주차장마다 통로(주차 줄 사이 7m 길) 끝에서 시작해 가장 가까운 차도까지 폭 7m 아스팔트.
    /// 곧은 길이 먼저고(통로 방향 ±), 안 되면 한 번 꺾인 길(통로 끝을 지나 3.5m마다 직각으로). 길이 주차칸 · 건물 · 다른 주차장 · 물 · 지도 밖을 지나거나
    /// 차도에 닿는 점이 교차로 · 횡단보도에서 가깝으면(횡단보도가 닿는 거리 + 반폭 + 0.5m) 그 후보는 버리고 다음(= 차도를 따라 옆으로 옮긴 자리)을 쓴다.
    /// 결정론 — 난수 없음. 주차칸 · 세운 차는 안 건드린다.
    /// </summary>
    public static partial class CityEntrances
    {
        /// <summary>가로선 간격(m) — 폭 7m = 8줄(0 … 7m).</summary>
        public const float RampLineStepMeters = 1f;
        /// <summary>연석 바깥(m) · 경사 끝(m) — 차도 아스팔트 가장자리 기준 거리(+ 바깥 · − 차도 쪽).</summary>
        public const float RampCurbOuter = CityStreets.CurbMeters, RampSlopeEnd = -.4f;
        private const float StallShrinkMeters = .2f;

        /// <summary>건물 칸 점유(계획서 순서 = 건물 번호) — 입구 · 출입구가 같이 쓴다.</summary>
        public static int[] OccupancyOf(CityLayout city)
        {
            var occ = new int[city.Width * city.Height];
            Array.Fill(occ, -1);
            for (int id = 0; id < city.Buildings.Count; id++)
                foreach (RectInt r in city.Buildings[id].AllParts())
                    for (int y = r.yMin; y < r.yMax; y++)
                        for (int x = r.xMin; x < r.xMax; x++)
                            if (x >= 0 && y >= 0 && x < city.Width && y < city.Height) occ[y * city.Width + x] = id;
            return occ;
        }

        /// <summary>교차로 · 갈림길 칸 가운데(m) — 길 이웃 셋 이상 또는 교차로 목록.</summary>
        public static List<Vector2> JunctionCentersMeters(CityLayout city, float cell) => RoadGeometry.JunctionCentersMeters(city, cell);

        /// <summary>두 길이 이만큼(m) 안에서 섞이는 곳은 교차로 둥근 모퉁이 — 진입로가 닿지 못한다(둥글림 4m + 0.5m).</summary>
        public const float CornerMeters = RampRules.CornerMeters;
        /// <summary>횡단보도 · 정지선에서 진입로 닿는 자리까지 띄울 거리(m · 임시).</summary>
        public const float CrosswalkGapMeters = .6f;

        /// <summary>
        /// (옛 중심 거리 규칙 · 검사가 참고만 한다) 진입로 끝(차도에 닿는 점)이 교차로 가운데에서 떨어져야 하는 거리(m) — 횡단보도 사각형의 먼 모서리(길 방향 0.58칸 × 가로 간선 반폭 8m)까지 + 진입로 반폭 + 0.5.
        /// (2026-12-19 첫 값은 횡단보도가 닿는 길이(11.6m)만 봐서 모서리 3곳이 겹쳤다.)
        /// </summary>
        public static float JunctionClearMeters(SimConfig config)
        {
            float reach = (.40f + CityStreets.CrosswalkDepthCells) * config.CellSizeMeters, half = CityStreets.AsphaltMeters(RoadClass.Arterial) * .5f;
            return Mathf.Sqrt(reach * reach + half * half) + config.ParkingRampWidthMeters * .5f + .5f;
        }

        private sealed class RampContext
        {
            public FireGrid Grid;
            public CityLayout City;
            public RoadField Field;
            public int[] Occ;
            public float Cell, HalfWidth;
            public List<Vector2> Junctions;
            public float JunctionClear;
            public Dictionary<int, List<Vector2[]>> Crosswalks;
            public int GridWidth;
            public List<ParkingLot>[] LotsInCell;
            public SimConfig Config;
            /// <summary>건물 보행로 위인가(생성기 v7 · 점 · margin m).</summary>
            public Func<Vector2, float, bool> OnWalkway;
            /// <summary>외곽선 건물의 바닥 조각(건물 번호 → 조각들) — 표지판 자리는 칸이 아니라 실제 외곽선으로 본다.</summary>
            public readonly Dictionary<int, List<Vector2[]>> Pieces = new();
            /// <summary>이 주차장에서 차도에 닿았지만 버린 자리의 이유(직각 · 휘어짐 · 교차로 · 횡단보도) — 못 낸 주차장 보고용.</summary>
            public readonly Dictionary<string, int> Reasons = new();
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CityLayout, List<ParkingRamp>> TowerRampTable = new();

        /// <summary>주차 타워 차 입구 진입로(그리기용 · <see cref="EnsureRamps"/>가 만든다).</summary>
        public static List<ParkingRamp> TowerRampsOf(CityLayout city) => city != null && TowerRampTable.TryGetValue(city, out List<ParkingRamp> list) ? list : new List<ParkingRamp>();

        /// <summary>도시의 모든 진입로 — 평지 주차장 + 주차 타워(연석 · 보도 · 흰 선 끊기 · 나무 비키기 · 차단봉이 같이 쓴다).</summary>
        public static IEnumerable<ParkingRamp> AllRamps(CityLayout city)
        {
            if (city == null) yield break;
            foreach (ParkingLot lot in city.ParkingLots) if (lot.Ramp != null) yield return lot.Ramp;
            foreach (ParkingRamp r in TowerRampsOf(city)) yield return r;
        }

        /// <summary>도시의 주차장마다 진입로를 정하고 판의 풀 띠 · 연석을 연다. 한 번만(<see cref="CityLayout.RampsPlaced"/>) · 그리기 전용이라 시뮬은 안 건드린다.</summary>
        public static void EnsureRamps(FireGrid grid, SimConfig config)
        {
            CityLayout city = grid?.City;
            if (city != null && city.GeneratorVersion >= 7) CityWalkways.Drawn(grid, config, (x, y) => 0f);   // 보행로 캐시 먼저(풀 · 나무 · 진입로가 보행로를 비키게 · 그리기 차례와 무관하게)
            if (city == null || city.RampsPlaced || city.ParkingLots.Count == 0 && (city.TowerRamps == null || city.TowerRamps.Count == 0)) return;
            city.RampsPlaced = true;
            RampFailures.Clear();
            ContactClock.Reset(); MarchClock.Reset();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            float cell = config.CellSizeMeters;
            var ctx = new RampContext
            {
                Grid = grid, City = city, Cell = cell, HalfWidth = config.ParkingRampWidthMeters * .5f,
                Field = CityStreets.SharedField(city, cell), Occ = OccupancyOf(city), Junctions = JunctionCentersMeters(city, cell),
                JunctionClear = JunctionClearMeters(config), Crosswalks = IndexQuads(CityStreets.CrosswalkAreasOf(city, cell), city.Width, cell), GridWidth = city.Width,
                LotsInCell = new List<ParkingLot>[city.Width * city.Height],
                Config = config,
                OnWalkway = CityWalkways.OnAnyTester(city, cell),
            };
            foreach (ParkingLot lot in city.ParkingLots)
            {
                int x0 = Mathf.Max(0, Mathf.FloorToInt(lot.Origin.x) - 1), y0 = Mathf.Max(0, Mathf.FloorToInt(lot.Origin.y) - 1);
                int x1 = Mathf.Min(city.Width - 1, Mathf.CeilToInt(lot.Origin.x + lot.Width * lot.StepGrid) + 1), y1 = Mathf.Min(city.Height - 1, Mathf.CeilToInt(lot.Origin.y + lot.Height * lot.StepGrid) + 1);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++) (ctx.LotsInCell[y * city.Width + x] ??= new List<ParkingLot>()).Add(lot);
            }
            foreach (ParkingLot lot in city.ParkingLots)
            {
                lot.Ramp = null;
                if (lot.Planned is TowerRamp planned)
                {
                    // 생성기 v8이 정한 진입로(통로 끝 → 차도 · 곧게 · 직각 · 교차로 거리) — 자리를 다시 찾지 않는다. 통로 안 1m에서 시작해 판과 겹친다.
                    Vector2 start = planned.Opening - planned.Normal * (1f / cell);
                    lot.Ramp = new ParkingRamp
                    {
                        WidthMeters = config.ParkingRampWidthMeters, Direction = planned.Normal, Lateral = new Vector2(-planned.Normal.y, planned.Normal.x),
                        Path = new[] { start, planned.RoadPoint }, LegStart = start, RoadPoint = planned.RoadPoint, AisleEnd = planned.Opening, LengthMeters = planned.LengthMeters + 1f,
                    };
                    FillLines(ctx, lot.Ramp);
                }
                else lot.Ramp = PlanRamp(ctx, lot, config);
                if (lot.Ramp != null) { OpenBand(lot, lot.Ramp, ctx); PlaceBarrier(ctx, lot.Ramp, lot); }
            }
            // 주차 타워 차 입구 진입로(생성기 v7이 자리를 정했다 — 벽 법선 · 곧은 길 · 직각 · 교차로 15m)
            var towerRamps = new List<ParkingRamp>();
            if (city.TowerRamps != null)
            {
                var ids = new List<int>(city.TowerRamps.Keys);
                ids.Sort();
                foreach (int id in ids)
                {
                    TowerRamp tr = city.TowerRamps[id];
                    Vector2 start = tr.Opening + tr.Normal * (.05f / cell);
                    var ramp = new ParkingRamp
                    {
                        WidthMeters = config.ParkingRampWidthMeters, Direction = tr.Normal, Lateral = new Vector2(-tr.Normal.y, tr.Normal.x),
                        Path = new[] { start, tr.RoadPoint }, LegStart = start, RoadPoint = tr.RoadPoint, AisleEnd = tr.Opening, LengthMeters = tr.LengthMeters, TowerId = id,
                    };
                    FillLines(ctx, ramp);
                    PlaceBarrier(ctx, ramp, null);
                    towerRamps.Add(ramp);
                }
            }
            TowerRampTable.AddOrUpdate(city, towerRamps);
            // 사람 결정(2026-12-19): 폭 7m로 진입로를 못 낸 주차장은 없애고 풀밭으로 — 판 · 주차칸 · 선 · 세운 차가 같이 빠진다(그릴 때만 · 시뮬 칸은 그대로).
            var kept = new List<ParkingLot>();
            RemovedLots.Clear();
            foreach (ParkingLot lot in city.ParkingLots)
            {
                if (lot.Ramp != null) kept.Add(lot);
                else RemovedLots.Add(lot.Index);
            }
            city.ParkingLots = kept;
            Debug.Log($"[주차장 진입로] {kept.Count}곳 · 진입로 못 내 없앤 주차장 {RemovedLots.Count}곳({string.Join(",", RemovedLots)}) · 주차 타워 진입로 {towerRamps.Count} · {clock.ElapsedMilliseconds}ms(닿는 자리 판정 {ContactClock.ElapsedMilliseconds} · 걷기 {MarchClock.ElapsedMilliseconds}ms)");
        }

        // ── 막힘 ─────────────────────────────────────────────────

        private static bool OtherLotAt(RampContext c, ParkingLot self, Vector2 g)
        {
            int ix = Mathf.FloorToInt(g.x), iy = Mathf.FloorToInt(g.y);
            List<ParkingLot> list = c.LotsInCell[iy * c.City.Width + ix];
            if (list == null) return false;
            foreach (ParkingLot lot in list)
            {
                if (ReferenceEquals(lot, self)) continue;
                Vector2 s = (g - lot.Origin) / lot.StepGrid;
                int i = Mathf.FloorToInt(s.x), j = Mathf.FloorToInt(s.y);
                if (i < 0 || j < 0 || i >= lot.Width || j >= lot.Height) continue;
                if (lot.Distance[j * lot.Width + i] > -ParkingLot.SampleMeters) return true;
            }
            return false;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ParkingLot, float[]> StallBounds = new();
        /// <summary>
        /// 진입로 줄 한 토막(가운데 m · 가로 단위 · 길 방향 반길이 · 반폭)이 이 주차장의 주차칸(0.1m 줄인 사각형)과 겹치나 — 두 사각형 분리축(2026-12-19 2차 ·
        /// 표본 점으로는 비스듬한 진입로가 칸 모서리를 스칠 때 빠졌다).
        /// </summary>
        private static bool StripHitsStall(ParkingLot lot, Vector2 centerM, Vector2 lat, float halfAlong, float halfWidth, float cell)
        {
            if (lot == null || lot.Stalls.Count == 0) return false;
            if (!StallBounds.TryGetValue(lot, out _)) InOwnStall(lot, centerM, cell, 0f);   // 경계 상자 만들기
            StallBounds.TryGetValue(lot, out float[] box);
            float reach = halfAlong + halfWidth;
            if (centerM.x + reach < box[0] || centerM.y + reach < box[1] || centerM.x - reach > box[2] || centerM.y - reach > box[3]) return false;
            Vector2 dir = new(lat.y, -lat.x);
            float sd = ParkingLot.StallDepth * .5f - .1f, sw = ParkingLot.StallWidth * .5f - .1f;
            foreach (ParkingStall s in lot.Stalls)
            {
                Vector2 c = s.Center * cell, f = s.Front, side = new(-f.y, f.x), d = c - centerM;
                if ((d.sqrMagnitude) > (reach + sd + sw) * (reach + sd + sw)) continue;
                bool Separated(Vector2 axis)
                {
                    float ra = halfAlong * Mathf.Abs(Vector2.Dot(dir, axis)) + halfWidth * Mathf.Abs(Vector2.Dot(lat, axis));
                    float rb = sd * Mathf.Abs(Vector2.Dot(f, axis)) + sw * Mathf.Abs(Vector2.Dot(side, axis));
                    return Mathf.Abs(Vector2.Dot(d, axis)) > ra + rb;
                }
                if (!Separated(dir) && !Separated(lat) && !Separated(f) && !Separated(side)) return true;
            }
            return false;
        }

        private static bool InOwnStall(ParkingLot lot, Vector2 pm, float cell, float shrink)
        {
            if (!StallBounds.TryGetValue(lot, out float[] box))
            {
                box = new[] { float.MaxValue, float.MaxValue, float.MinValue, float.MinValue };
                foreach (ParkingStall st in lot.Stalls)
                {
                    Vector2 c = st.Center * cell;
                    box[0] = Mathf.Min(box[0], c.x - 4f); box[1] = Mathf.Min(box[1], c.y - 4f); box[2] = Mathf.Max(box[2], c.x + 4f); box[3] = Mathf.Max(box[3], c.y + 4f);
                }
                StallBounds.Add(lot, box);
            }
            if (pm.x < box[0] || pm.y < box[1] || pm.x > box[2] || pm.y > box[3]) return false;
            foreach (ParkingStall s in lot.Stalls)
            {
                Vector2 rel = pm - s.Center * cell;
                if (Mathf.Abs(Vector2.Dot(rel, s.Front)) < ParkingLot.StallDepth * .5f - shrink &&
                    Mathf.Abs(Vector2.Dot(rel, new Vector2(-s.Front.y, s.Front.x))) < ParkingLot.StallWidth * .5f - shrink) return true;
            }
            return false;
        }

        /// <summary>진입로 점(m)이 못 지나는 곳인가 — 건물 칸 · 물 · 다른 주차장 · 지도 밖 · 이 주차장의 주차칸.</summary>
        private static bool RampBlocked(RampContext c, ParkingLot lot, Vector2 pm)
        {
            Vector2 g = pm / c.Cell;
            int ix = Mathf.FloorToInt(g.x), iy = Mathf.FloorToInt(g.y);
            if (ix < 0 || iy < 0 || ix >= c.City.Width || iy >= c.City.Height) return true;
            if (c.Occ[iy * c.City.Width + ix] >= 0 || c.Grid.IsWater(ix, iy)) return true;
            if (OtherLotAt(c, lot, g) || InOwnStall(lot, pm, c.Cell, StallShrinkMeters)) return true;
            return c.OnWalkway(g, .2f);   // 건물 보행로(2026-12-19 2차)
        }

        private static readonly float[] LateralSamples = { -1f, -.5f, 0f, .5f, 1f };

        private static bool StripBlocked(RampContext c, ParkingLot lot, Vector2 centerM, Vector2 lat)
        {
            foreach (float k in LateralSamples) if (RampBlocked(c, lot, centerM + lat * (k * c.HalfWidth))) return true;
            // 주차칸은 걸음(0.5m) 토막 사각형으로(2026-12-19 2차 — 1.75m 간격 표본 사이로 칸 모서리가 빠져나갔다)
            if (StripHitsStall(lot, centerM, lat, .26f, c.HalfWidth, c.Cell)) return true;
            return false;
        }

        private static bool InQuad(Vector2[] q, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = q.Length - 1; i < q.Length; j = i++)
                if ((q[i].y > p.y) != (q[j].y > p.y) && p.x < (q[j].x - q[i].x) * (p.y - q[i].y) / (q[j].y - q[i].y) + q[i].x) inside = !inside;
            return inside;
        }

        /// <summary>
        /// 차도에 닿는 자리가 쓸 만한가(사람 지시 — 교차로 둥근 부분 · 횡단보도와 겹치면 안 된다): 닿는 점 둘레(길 방향 −1.5 … +0.6m × 가로 전폭)가
        /// ① 두 길이 4.5m 안에서 섞이는 곳(교차로 둥근 모퉁이)이 아니고 ② 횡단보도 · 정지선 면적(0.6m 띄워서) 위가 아니다.
        /// </summary>
        /// <summary>사각형들을 칸 번호로 묶는다(점 하나를 볼 때 근처 몇 개만 훑게).</summary>
        public static Dictionary<int, List<Vector2[]>> IndexQuads(List<Vector2[]> quads, int width, float cell)
        {
            var index = new Dictionary<int, List<Vector2[]>>();
            float pad = (CrosswalkGapMeters + .1f) / cell;
            foreach (Vector2[] q in quads)
            {
                Vector2 lo = q[0], hi = q[0];
                foreach (Vector2 v in q) { lo = Vector2.Min(lo, v); hi = Vector2.Max(hi, v); }
                for (int y = Mathf.FloorToInt(lo.y - pad); y <= Mathf.FloorToInt(hi.y + pad); y++)
                    for (int x = Mathf.FloorToInt(lo.x - pad); x <= Mathf.FloorToInt(hi.x + pad); x++)
                    {
                        if (!index.TryGetValue(y * width + x, out List<Vector2[]> list)) index[y * width + x] = list = new List<Vector2[]>();
                        list.Add(q);
                    }
            }
            return index;
        }

        public static bool ContactOk(RoadField field, Dictionary<int, List<Vector2[]>> crosswalks, int gridWidth, Vector2 hit, Vector2 dir, Vector2 lat, float halfWidth, float cell)
        {
            float gap = CrosswalkGapMeters / cell;
            for (int a = -7; a <= 7; a++)
            {
                // 비스듬한 차도 — 가로선마다 차도에 닿는 자리를 따로 찾는다(가운데 닿는 점 ±8m 안).
                Vector2 baseM = hit + lat * (a * halfWidth / 7f);
                float contact = 0f;
                float window = 2f + Mathf.Abs(a) * halfWidth / 7f * 2.5f;   // 가운데에서 멀수록 비스듬한 차도가 더 어긋난다
                for (float t = -window; t <= window; t += .25f)
                    if (field.Asphalt((baseM + dir * t) / cell) <= 0f)
                    {
                        contact = t;
                        for (float f = t - .25f; f < t; f += .05f) if (field.Asphalt((baseM + dir * f) / cell) <= 0f) { contact = f; break; }
                        break;
                    }
                foreach (float along in new[] { -1.5f, 0f, .6f })
                {
                    Vector2 g = (baseM + dir * (contact + along)) / cell;
                    if (field.SecondLineAsphalt(g) < CornerMeters) return false;
                    if (!crosswalks.TryGetValue(Mathf.FloorToInt(g.y) * gridWidth + Mathf.FloorToInt(g.x), out List<Vector2[]> near)) continue;
                    foreach (Vector2[] quad in near)
                    {
                        if (InQuad(quad, g) || InQuad(quad, g + Vector2.right * gap) || InQuad(quad, g - Vector2.right * gap) || InQuad(quad, g + Vector2.up * gap) || InQuad(quad, g - Vector2.up * gap)) return false;
                    }
                }
            }
            return true;
        }

        private static readonly System.Diagnostics.Stopwatch ContactClock = new(), MarchClock = new(), FillClock = new(), BandClock = new();
        private static bool JunctionOk(RampContext c, Vector2 pm, Vector2 dir, Vector2 lat) => JunctionOk2(c, pm, dir, lat);
        private static bool JunctionOk2(RampContext c, Vector2 pm, Vector2 dir, Vector2 lat) => ContactOk(c.Field, c.Crosswalks, c.GridWidth, pm, dir, lat, c.HalfWidth, c.Cell);

        /// <summary>start에서 dir로 걸어 차도 아스팔트 가장자리에 닿는 거리(m) — 도중에 막히거나 100m 안에 못 닿거나 닿는 점이 교차로 가까이면 −1.</summary>
        private static float MarchToRoad(RampContext c, ParkingLot lot, Vector2 start, Vector2 dir, Vector2 lat, float from, float maxS = 100f)
        {
            MarchClock.Start();
            try { return MarchInner(c, lot, start, dir, lat, from, maxS); } finally { MarchClock.Stop(); }
        }

        private static bool LateralOnRoad(RampContext c, Vector2 p, Vector2 lat)
        {
            foreach (float k in LateralSamples) if (c.Field.Asphalt((p + lat * (k * c.HalfWidth)) / c.Cell) <= RampCurbOuter) return true;
            return false;
        }

        /// <summary>가로 표본 중 하나라도 도로 땅(보도 · 연석 · 차도) 위인가 — 앞 길 · 모퉁이는 보도를 따라 달리면 안 된다.</summary>
        private static bool LateralOnRoadLand(RampContext c, Vector2 p, Vector2 lat)
        {
            foreach (float k in LateralSamples) if (RoadGeometry.OnRoadLand(c.Field, (p + lat * (k * c.HalfWidth)) / c.Cell)) return true;
            return false;
        }

        private static float MarchInner(RampContext c, ParkingLot lot, Vector2 start, Vector2 dir, Vector2 lat, float from, float maxS)
        {
            for (float s = from; s <= maxS; s += .5f)
            {
                Vector2 p = start + dir * s;
                if (StripBlocked(c, lot, p, lat)) return -1f;
                if (s < 0f && LateralOnRoadLand(c, p, lat)) return -1f;   // 모퉁이 정사각형이 보도 · 차도에 걸치면 안 된다(2026-12-19 2차 — 보도 위 꺾임 금지)
                float centerD = c.Field.Asphalt(p / c.Cell);
                // 가운데보다 한참 먼저 가장자리가 다른 차도에 들어가면(비스듬한 길을 가로지름) 못 쓴다 — 닿는 자리 둘레(반폭 × 2.2)만 허용
                if (centerD > c.HalfWidth * 2.2f && LateralOnRoad(c, p, lat)) return -1f;
                if (centerD <= 0f) return ContactAllOk(c, p, dir, lat) ? s : -1f;
            }
            return -1f;
        }

        /// <summary>
        /// 차도에 닿는 자리(2026-12-19 2차 · 사람 지시) — 도로 곧은 구간에 직각(90 ± 5°) · 휘어진 구간 · 교차로에서 15m 밖(<see cref="RampRules.Check"/>) ·
        /// 횡단보도 · 정지선과 안 겹침(<see cref="ContactOk"/>). 버린 이유는 <see cref="RampContext.Reasons"/>에 센다.
        /// </summary>
        private static bool ContactAllOk(RampContext c, Vector2 pm, Vector2 dir, Vector2 lat)
        {
            ContactClock.Start();
            RampRules.Contact contact = RampRules.Check(c.Field, pm / c.Cell, dir, c.HalfWidth, c.Config);
            ContactClock.Stop();
            string reason = !contact.Ok ? (contact.AngleOffDegrees > c.Config.ParkingRampAngleDegrees ? "직각 아님" : contact.CurveDegrees > c.Config.ParkingRampAngleDegrees ? "휘어진 구간" : "교차로 15m 안")
                          : !JunctionOk(c, pm, dir, lat) ? "횡단보도 · 모퉁이" : null;
            if (reason == null) return true;
            c.Reasons[reason] = c.Reasons.TryGetValue(reason, out int n) ? n + 1 : 1;
            return false;
        }

        /// <summary>한 번 꺾인 길의 마지막 방향 후보 — 통로에 직각인 두 방향 + 모퉁이에서 가장 가까운 차도의 법선(차도 쪽).</summary>
        private static List<Vector2> TurnDirections(RampContext c, Vector2 cornerM, Vector2 dir)
        {
            var list = new List<Vector2> { new(-dir.y, dir.x), new(dir.y, -dir.x) };
            if (c.Field.Nearest(cornerM / c.Cell, out _, out _, out _, out Vector2 roadDir, out _))
            {
                Vector2 n = new(-roadDir.y, roadDir.x);
                if (c.Field.Asphalt((cornerM + n) / c.Cell) > c.Field.Asphalt(cornerM / c.Cell)) n = -n;   // 차도 쪽
                bool same = false;
                foreach (Vector2 d in list) same |= Vector2.Dot(n, d) > .999f;
                if (!same && Vector2.Dot(n, dir) < .999f) list.Add(n);
            }
            return list;
        }

        // ── 통로 · 후보 ──────────────────────────────────────────

        /// <summary>통로(줄 방향 u와 나란한 가운데 선)마다 가운데 선의 v 좌표(m)와 줄 방향 범위(m) — 주차칸 앞쪽 통로 가운데로 묶는다.</summary>
        public static List<(float V, float U0, float U1)> AislesOf(ParkingLot lot, float cell)
        {
            Vector2 u = lot.Axis, v = new(-u.y, u.x);
            var groups = new List<(float V, float U0, float U1)>();
            foreach (ParkingStall s in lot.Stalls)
            {
                Vector2 ac = s.Center * cell + s.Front * (ParkingLot.StallDepth * .5f + ParkingLot.AisleMeters * .5f);
                float vv = Vector2.Dot(ac, v), uu = Vector2.Dot(s.Center * cell, u);
                int g = groups.FindIndex(x => Mathf.Abs(x.V - vv) < .5f);
                if (g < 0) groups.Add((vv, uu - ParkingLot.StallWidth * .5f, uu + ParkingLot.StallWidth * .5f));
                else groups[g] = (groups[g].V, Mathf.Min(groups[g].U0, uu - ParkingLot.StallWidth * .5f), Mathf.Max(groups[g].U1, uu + ParkingLot.StallWidth * .5f));
            }
            return groups;
        }

        /// <summary>진입로를 못 정한 주차장의 이유(검사 · 보고용 · 주차장 번호: 통로 끝마다 곧은 길이 어디서 막혔나).</summary>
        public static readonly List<string> RampFailures = new();
        /// <summary>진입로를 못 내 풀밭으로 바꾼 주차장 번호(그 게임 도시 하나 기준 · 검사 · 보고용).</summary>
        public static readonly List<int> RemovedLots = new();

        private static string BlockCause(RampContext c, ParkingLot lot, Vector2 pm)
        {
            Vector2 g = pm / c.Cell;
            int ix = Mathf.FloorToInt(g.x), iy = Mathf.FloorToInt(g.y);
            if (ix < 0 || iy < 0 || ix >= c.City.Width || iy >= c.City.Height) return "지도 밖";
            if (c.Occ[iy * c.City.Width + ix] >= 0) return "건물";
            if (c.Grid.IsWater(ix, iy)) return "물";
            if (OtherLotAt(c, lot, g)) return "다른 주차장";
            return InOwnStall(lot, pm, c.Cell, StallShrinkMeters) ? "주차칸" : "";
        }

        private static string WhyNot(RampContext c, ParkingLot lot, Vector2 start, Vector2 dir, Vector2 lat)
        {
            for (float s = 0f; s <= 100f; s += .5f)
            {
                Vector2 p = start + dir * s;
                foreach (float k in LateralSamples)
                {
                    string cause = BlockCause(c, lot, p + lat * (k * c.HalfWidth));
                    if (cause != "") return $"{cause}@{s:F0}m";
                }
                if (c.Field.Asphalt(p / c.Cell) <= 0f) return JunctionOk(c, p, dir, lat) ? "닿음" : $"교차로@{s:F0}m";
            }
            return "100m 안 차도 없음";
        }

        /// <summary>주차칸 없는 작은 판은 통로가 없다 — 판 안 가장 깊은 점을 통로 끝으로 본다.</summary>
        private static List<(float V, float U0, float U1)> AislesOrCenter(ParkingLot lot, float cell)
        {
            if (lot.Stalls.Count > 0) return AislesOf(lot, cell);
            Vector2 u = lot.Axis, v = new(-u.y, u.x);
            int best = -1;
            float depth = 0f;
            for (int k = 0; k < lot.Distance.Length; k++) if (lot.Distance[k] > depth) { depth = lot.Distance[k]; best = k; }
            if (best < 0) return new List<(float, float, float)>();
            Vector2 p = lot.SampleAt(best % lot.Width, best / lot.Width) * cell;
            return new List<(float, float, float)> { (Vector2.Dot(p, v), Vector2.Dot(p, u), Vector2.Dot(p, u)) };
        }

        private static ParkingRamp PlanRamp(RampContext c, ParkingLot lot, SimConfig config)
        {
            float cell = c.Cell, hw = c.HalfWidth;
            Vector2 u = lot.Axis, v = new(-u.y, u.x);
            var aisles = AislesOrCenter(lot, cell);
            c.Reasons.Clear();
            float bestScore = float.MaxValue;
            Vector2 bestStart = default, bestDir = default, bestCorner = default, bestEnd = default;
            bool bestL = false;
            Vector2 bestAisleEnd = default;
            // 곧은 길
            foreach (var (vv, u0, u1) in aisles)
                foreach (int sign in new[] { 1, -1 })
                {
                    Vector2 dir = u * sign, lat = new(-dir.y, dir.x);
                    Vector2 start = u * (sign > 0 ? u1 - 1f : u0 + 1f) + v * vv;
                    float s = MarchToRoad(c, lot, start, dir, lat, 0f, Mathf.Min(80f, bestScore));
                    if (s < 0f || s >= bestScore) continue;
                    bestScore = s; bestStart = start; bestDir = dir; bestL = false; bestEnd = start + dir * s;
                    bestAisleEnd = u * (sign > 0 ? u1 : u0) + v * vv;
                }
            // 한 번 꺾인 길 — 곧은 길이 없을 때(또는 곧은 길보다 확실히 짧을 때만 뒤집는다 · 꺾임 벌점 10m). 마지막 길은 차도와 직각(2026-12-19 2차 · 사람 지시).
            foreach (var (vv, u0, u1) in aisles)
                foreach (int sign in new[] { 1, -1 })
                {
                    Vector2 dir = u * sign, lat = new(-dir.y, dir.x);
                    Vector2 start = u * (sign > 0 ? u1 - 1f : u0 + 1f) + v * vv;
                    if (StripBlocked(c, lot, start, lat)) continue;
                    for (float s1 = 0f; s1 <= 40f && s1 + 10f < bestScore; s1 += 1f)
                    {
                        if (s1 > 0f && (StripBlocked(c, lot, start + dir * s1, lat) || LateralOnRoadLand(c, start + dir * s1, lat))) break;
                        Vector2 corner = start + dir * s1;
                        foreach (Vector2 dir2 in TurnDirections(c, corner, dir))
                        {
                            Vector2 lat2 = new(-dir2.y, dir2.x);
                            float s2 = MarchToRoad(c, lot, corner, dir2, lat2, -hw, Mathf.Min(70f, bestScore - s1 - 10f));
                            if (s2 < 0f) continue;
                            float score = s1 + s2 + (s1 > 0f ? 10f : 0f);
                            if (score >= bestScore) continue;
                            // 통로 끝에서 바로 옆으로 나가는 길(s1 = 0)은 곧은 길 하나 — 길이 0인 앞 길을 안 만든다
                            bestScore = score; bestStart = s1 > 0f ? start : corner; bestDir = dir2; bestCorner = corner; bestL = s1 > 0f; bestEnd = corner + dir2 * s2;
                            bestAisleEnd = u * (sign > 0 ? u1 : u0) + v * vv;
                        }
                    }
                }
            if (bestScore == float.MaxValue)
            {
                var why = new List<string>();
                foreach (var (vv, u0, u1) in aisles)
                    foreach (int sign in new[] { 1, -1 })
                    {
                        Vector2 dir = u * sign, lat = new(-dir.y, dir.x);
                        why.Add(WhyNot(c, lot, u * (sign > 0 ? u1 - 1f : u0 + 1f) + v * vv, dir, lat));
                    }
                RampFailures.Add($"주차장 {lot.Index} · 주차칸 {lot.Stalls.Count} · 통로 끝 곧은 길: {string.Join(" / ", why)}" +
                                 (c.Reasons.Count > 0 ? " · 차도에 닿았지만 버린 자리: " + string.Join(" · ", System.Linq.Enumerable.Select(c.Reasons, e => $"{e.Key} {e.Value}")) : ""));
                return null;
            }
            var ramp = new ParkingRamp
            {
                WidthMeters = config.ParkingRampWidthMeters,
                Direction = bestDir, Lateral = new Vector2(-bestDir.y, bestDir.x),
                RoadPoint = bestEnd / cell,
                AisleEnd = bestAisleEnd / cell,
                Path = bestL ? new[] { bestStart / cell, bestCorner / cell, bestEnd / cell } : new[] { bestStart / cell, bestEnd / cell },
                LegStart = (bestL ? bestCorner : bestStart) / cell,
            };
            float total = 0f;
            for (int i = 0; i + 1 < ramp.Path.Length; i++) total += (ramp.Path[i + 1] - ramp.Path[i]).magnitude * cell;
            ramp.LengthMeters = total;
            FillLines(c, ramp);
            return ramp;
        }

        /// <summary>마지막 길의 가로선마다 연석 바깥 · 차도 가장자리 · 경사 끝까지 거리(m · LegStart 기준) — 비스듬한 차도도 선마다 따로 잰다.</summary>
        private static void FillLines(RampContext c, ParkingRamp ramp)
        {
            int n = Mathf.RoundToInt(ramp.WidthMeters / RampLineStepMeters) + 1;
            ramp.CurbOuter = new float[n];
            ramp.RoadEdge = new float[n];
            ramp.SlopeEnd = new float[n];
            Vector2 start = ramp.LegStart * c.Cell;
            float from = ramp.Path.Length == 3 ? -c.HalfWidth : 0f;
            float centerEdge = (ramp.RoadPoint * c.Cell - start).magnitude;
            ramp.CutFrom = float.MaxValue;
            ramp.CutTo = float.MinValue;
            ramp.SidewalkFrom = new float[n];
            for (int k = 0; k < n; k++)
            {
                Vector2 origin = start + ramp.Lateral * (-c.HalfWidth + k * ramp.WidthMeters / (n - 1));
                float a = float.NaN, b = float.NaN, e = float.NaN, w = float.NaN;
                for (float s = from; s <= 120f; s += .05f)
                {
                    c.Field.Sample((origin + ramp.Direction * s) / c.Cell, out float d, out float outer);
                    if (float.IsNaN(w) && (outer <= 0f || d <= RampCurbOuter)) w = s;
                    if (float.IsNaN(a) && d <= RampCurbOuter) a = s;
                    if (float.IsNaN(b) && d <= 0f) b = s;
                    if (d <= RampSlopeEnd) { e = s; break; }
                }
                if (float.IsNaN(a)) a = centerEdge - RampCurbOuter;
                if (float.IsNaN(b)) b = centerEdge;
                if (float.IsNaN(e)) e = centerEdge + .4f;
                if (float.IsNaN(w)) w = a;
                ramp.CurbOuter[k] = a; ramp.RoadEdge[k] = b; ramp.SlopeEnd[k] = e; ramp.SidewalkFrom[k] = w;
                ramp.CutFrom = Mathf.Min(ramp.CutFrom, w);
                ramp.CutTo = Mathf.Max(ramp.CutTo, b);
            }
            ramp.CutFrom -= .05f;   // 보도 시작부터(2026-12-19 2차 — 전에는 연석 0.3m 앞부터라 보도가 진입로 위에 남았다)
            ramp.CutTo += .3f;
        }

        // ── 차단봉 · 표지판(2026-12-19 2차 · 사람 지시) ───────────────

        private static bool InsideLot(ParkingLot lot, Vector2 g)
        {
            Vector2 s = (g - lot.Origin) / lot.StepGrid;
            int i = Mathf.FloorToInt(s.x), j = Mathf.FloorToInt(s.y);
            return i >= 0 && j >= 0 && i < lot.Width && j < lot.Height && lot.Distance[j * lot.Width + i] > 0f;
        }

        /// <summary>점(격자)이 건물 위인가 — 외곽선 건물(돌출 · 타워)은 바닥 조각으로, 모델 건물은 칸으로.</summary>
        private static bool BuildingAt(RampContext c, Vector2 g)
        {
            int ix = Mathf.FloorToInt(g.x), iy = Mathf.FloorToInt(g.y);
            int id = c.Occ[iy * c.City.Width + ix];
            if (id < 0) return false;
            BuildingPlan plan = c.City.Buildings[id];
            if (plan.Outline == null) return true;
            if (!c.Pieces.TryGetValue(id, out List<Vector2[]> pieces))
            {
                pieces = new List<Vector2[]>();
                var list = ExtrudeGeometry.Pieces(plan, plan.AllParts(), out _);
                if (list != null) foreach (var (piece, _) in list) pieces.Add(piece);
                c.Pieces[id] = pieces;
            }
            if (pieces.Count == 0) return true;
            foreach (Vector2[] piece in pieces) if (ExtrudeGeometry.Inside(piece, g)) return true;
            return false;
        }

        /// <summary>표지판 자리(m)가 비었나 — 보도 · 차도(도로 땅 · 0.4m 여유) · 건물 · 물 · 주차칸 · 다른 주차장 · 다른 진입로 · 보행로가 아니다.</summary>
        private static bool SignFree(RampContext c, ParkingLot lot, ParkingRamp self, Vector2 pm)
        {
            foreach (Vector2 o in new[] { Vector2.zero, new Vector2(.4f, 0f), new Vector2(-.4f, 0f), new Vector2(0f, .4f), new Vector2(0f, -.4f) })
            {
                Vector2 g = (pm + o) / c.Cell;
                int ix = Mathf.FloorToInt(g.x), iy = Mathf.FloorToInt(g.y);
                if (ix < 0 || iy < 0 || ix >= c.City.Width || iy >= c.City.Height) return false;
                if (RoadGeometry.OnRoadLand(c.Field, g)) return false;
                if (BuildingAt(c, g) || c.Grid.IsWater(ix, iy)) return false;
                if (OtherLotAt(c, lot, g)) return false;
                if (lot != null && InOwnStall(lot, pm + o, c.Cell, -.3f)) return false;
                if (c.OnWalkway(g, .1f)) return false;
                foreach (ParkingLot other in c.City.ParkingLots)
                    if (other.Ramp != null && !ReferenceEquals(other.Ramp, self) && RampContains(other.Ramp, g, c.Cell, .2f)) return false;
            }
            return true;
        }

        /// <summary>
        /// 진입로마다 차단봉 하나 — 주차장 경계(마지막 길 가운데 선이 주차장 판을 나가는 자리 · 타워는 입구 밖 1m)에서 0.6m 안쪽, 보도 시작에서 0.6m 넘게 떨어진 자리.
        /// 기둥은 진입로 한쪽 가장자리 · 표지판은 기둥 옆 진입로 밖(보도 쪽부터 · 안 되면 반대편)에.
        /// </summary>
        private static void PlaceBarrier(RampContext c, ParkingRamp ramp, ParkingLot lot)
        {
            float cell = c.Cell, hw = ramp.WidthMeters * .5f, inset = c.Config.ParkingBarrierInsetMeters, gap = c.Config.ParkingSignGapMeters;
            Vector2 o = ramp.LegStart * cell;
            float sidewalk = float.MaxValue;
            foreach (float w in ramp.SidewalkFrom) sidewalk = Mathf.Min(sidewalk, w);
            // 차단봉이 설 수 있는 가장 안쪽 — 꺾인 길은 모퉁이 정사각형 안까지, 곧은 주차장 길은 통로 안 3m까지, 타워는 입구 밖 0.3m
            float from = ramp.Path.Length == 3 ? -hw + .3f : lot != null ? -3f : .3f;
            float s;
            if (lot != null)
            {
                s = Mathf.Max(from, 0f);
                for (float q = s; q <= sidewalk; q += .25f)
                {
                    s = q;
                    if (!InsideLot(lot, (o + ramp.Direction * q) / cell)) break;
                }
                s -= inset;
            }
            else s = 1f;
            s = Mathf.Max(from, Mathf.Min(s, sidewalk - inset - .2f));
            ramp.BarrierS = s;
            ramp.SignOk = false;
            foreach (float lateralGap in new[] { gap, 2f * gap })
            foreach (int side in new[] { 1, -1 })
                foreach (float along in new[] { s + inset, s, s - inset, s - 2f * inset, s - 3f * inset })
                {
                    if (along > sidewalk - gap || along < from) continue;
                    float lateral = side * (hw + lateralGap);
                    if (!SignFree(c, lot, ramp, o + ramp.Direction * along + ramp.Lateral * lateral)) continue;
                    ramp.BarrierSide = side;
                    ramp.SignAlong = along;
                    ramp.SignLateral = lateral;
                    ramp.SignOk = true;
                    return;
                }
            ramp.BarrierSide = 1;
        }

        /// <summary>진입로 점(격자)이 진입로 안인가 — 길마다 길 방향 구간 · 가로 ±(반폭 + margin). 마지막 길은 경사 끝까지(꺾인 길이면 모퉁이 정사각형까지 되짚는다).</summary>
        public static bool RampContains(ParkingRamp ramp, Vector2 gridPoint, float cell, float margin)
        {
            float hw = ramp.WidthMeters * .5f + margin;
            for (int i = 0; i + 1 < ramp.Path.Length; i++)
            {
                Vector2 a = ramp.Path[i] * cell, d = ramp.Path[i + 1] * cell - a;
                float len = d.magnitude;
                if (len < 1e-3f) continue;
                d /= len;
                bool last = i + 2 == ramp.Path.Length;
                Vector2 rel = gridPoint * cell - a;
                float along = Vector2.Dot(rel, d), across = Vector2.Dot(rel, new Vector2(-d.y, d.x));
                float from = last && i > 0 ? -ramp.WidthMeters * .5f : 0f;
                float to = last ? Mathf.Max(len, Mathf.Max(ramp.SlopeEnd)) : len;
                if (along >= from - margin && along <= to + margin && Mathf.Abs(across) <= hw) return true;
            }
            return false;
        }

        /// <summary>점(격자)이 어느 진입로 안인가 — 길가 나무 · 소품이 진입로를 피하게.</summary>
        public static bool OnAnyRamp(CityLayout city, Vector2 gridPoint, float cell, float margin)
        {
            foreach (ParkingRamp r in AllRamps(city))
                if (OnRamp(r, gridPoint, cell, margin)) return true;
            return false;
        }

        /// <summary><see cref="OnAnyRamp"/>과 같은 판정을 진입로 일부 목록에서만(풀 묶음이 근처 진입로만 미리 추려 부른다 · 2026-12-20 성능).</summary>
        public static bool OnAnyRampIn(IReadOnlyList<ParkingRamp> ramps, Vector2 gridPoint, float cell, float margin)
        {
            for (int i = 0; i < ramps.Count; i++)
                if (OnRamp(ramps[i], gridPoint, cell, margin)) return true;
            return false;
        }

        /// <summary>진입로 하나 — 길가 점 · 첫 점에서 <see cref="RampSearchMeters"/> 밖이면 바로 거짓, 아니면 <see cref="RampContains"/>.</summary>
        private static bool OnRamp(ParkingRamp r, Vector2 gridPoint, float cell, float margin)
        {
            if ((gridPoint - r.RoadPoint).sqrMagnitude > RampSearchMeters * RampSearchMeters / (cell * cell) &&
                (gridPoint - r.Path[0]).sqrMagnitude > RampSearchMeters * RampSearchMeters / (cell * cell)) return false;
            return RampContains(r, gridPoint, cell, margin);
        }

        /// <summary><see cref="OnAnyRamp"/>의 거리 거르기(m) — 진입로 길가 점 · 첫 점에서 이보다 먼 점은 그 진입로 안일 수 없다고 보고 건너뛴다.</summary>
        public const float RampSearchMeters = 90f;

        /// <summary>진입로가 지나는 판 표본의 풀 띠 · 연석을 연다(아스팔트로) — 이 주차장의 옛 입구도 진입로로 바뀐다.</summary>
        private static void OpenBand(ParkingLot lot, ParkingRamp ramp, RampContext c)
        {
            Array.Clear(lot.Entrance, 0, lot.Entrance.Length);
            for (int j = 0; j < lot.Height; j++)
                for (int i = 0; i < lot.Width; i++)
                {
                    int k = j * lot.Width + i;
                    if (lot.Distance[k] <= 0f || lot.Distance[k] >= ParkingLot.EdgeMeters + ParkingLot.SampleMeters) continue;
                    if (RampContains(ramp, lot.SampleAt(i, j), c.Cell, .25f)) lot.Entrance[k] = true;
                }
        }
    }
}
