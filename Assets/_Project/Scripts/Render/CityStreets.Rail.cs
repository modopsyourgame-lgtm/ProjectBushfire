using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 철길(생성기 v9 · 2026-12-23) — 자갈길(폭 config) 위 선로 두 줄(침목 + 레일) · 선로 밑 어두운 띠 · 화물역 지나 터널(내리막 옹벽 · 입구).
    /// 침목 · 레일은 카메라가 낮을 때만 그린다(<see cref="SimConfig.CityRailDetailHeightMeters"/>) — 높으면 어두운 띠 두 줄로 읽힌다. 기차는 없다.
    /// </summary>
    public sealed partial class CityStreets
    {
        // 그리기 치수(m) — 모양 상수. 폭 · 간격 · 상세 높이는 SimConfig.
        private const float GravelLift = .09f, RailBedLift = .10f, RailFarLift = .105f, SleeperLift = .11f, RailTopLift = .26f;
        /// <summary>멀리서 그리는 어두운 띠 폭(m) — 선로 두 줄(간격 4.4 + 띠 2.7)을 덮는다.</summary>
        private const float FarBandMeters = 7f;
        /// <summary>멀리서 그리는 밝은 두 줄(폭 · 지선의 간격) — 보통 확대(1픽셀 ≈ 0.9m)에서도 두 줄로 읽히고, 길 위까지 이어진다.</summary>
        private const float FarLineLift = .45f, FarLineRoadLift = .1f;   // 카메라가 1km 위라 낮게 두면 띠와 깜빡인다
        private const float FarLineWidthMeters = 1.15f, FarBranchLineSpacingMeters = 3.2f, FarBranchBandMeters = 4.8f;
        private const float BedMeters = 2.7f, SleeperLengthMeters = 2.5f, SleeperWidthMeters = .28f, SleeperThickMeters = .08f, SleeperEveryMeters = .65f;
        private const float GaugeMeters = 1.5f, RailWidthMeters = .14f, RailSampleMeters = 1.5f;
        /// <summary>건널목(2026-12-23 다시) — 길에 묻힌 레일 · 안쪽 홈 폭, 콘크리트 판이 레일 바깥으로 나가는 폭, 이음 줄 간격 · 폭. 늘 그린다(보통 확대에서도 두 줄).</summary>
        private const float RoadRailWidthMeters = .32f, GrooveWidthMeters = .18f, SlabBeyondRailMeters = .5f, SeamEveryMeters = 1.2f, SeamWidthMeters = .07f;
        private const float RailJoinCells = .15f;
        /// <summary>터널 — 옹벽이 땅 위로 올라온 턱 · 난간 높이 · 입구 앞벽이 땅 위로 올라온 높이 · 안쪽 어두운 깊이(m · 모양 상수).</summary>
        private const float TunnelLipMeters = .25f, TunnelRailingMeters = 1.1f, HeadwallAboveMeters = 1f, TunnelInsideMeters = 3.5f;

        /// <summary>검사용 — 터널 입구 수 · 침목 수.</summary>
        public int RailTunnels { get; private set; }
        public int RailSleepers { get; private set; }
        private System.Func<float, float, float> railSurface;
        private float railDetailHeight, railCell;

        /// <summary>검사 · 캡처용 — 건널목 자리(격자 좌표 · 길과 선로가 만나는 가운데).</summary>
        public readonly List<Vector2> RailCrossings = new();

        private void BuildRail(CityLayout city, SimConfig config, List<RoadField.Path> paths, System.Func<Vector2, float> height, float cell, Builder[] parts)
        {
            RailTunnels = RailSleepers = 0;
            RailCrossings.Clear();
            railSurface = null;
            if (city.RailTracks.Count == 0) return;
            railDetailHeight = config.CityRailDetailHeightMeters;
            railCell = cell;
            float track = config.CityRailTrackSpacingMeters * .5f / cell;
            float mainHalf = city.RailHalfMeters / cell, branchHalf = config.CityRailBranchGravelWidthMeters * .5f / cell;
            var sampled = new List<List<Vector2>>();
            foreach (Vector2[] line in city.RailTracks) sampled.Add(Resample(Chaikin(Chaikin(line)), RailSampleMeters / cell));
            // 선로는 터널 내리막을 따라 내려간다(땅 높이 − 파인 깊이).
            CityLayout.RailStation station = city.RailFreightStation;
            float depth = config.CityRailTunnelDepthMeters;
            float Track(Vector2 p) => height(p) - TrenchDepth(station, depth, p);

            for (int k = 0; k < sampled.Count; k++)
            {
                List<Vector2> points = sampled[k];
                if (points.Count < 2) continue;
                Vector2[] normal = Normals(points);
                bool single = k < city.RailTrackCounts.Count && city.RailTrackCounts[k] == 1;
                Strip(parts[(int)Part.Gravel], points, normal, 0f, single ? branchHalf : mainHalf, GravelLift, Track, cell);
                Strip(parts[(int)Part.RailFar], points, normal, 0f, (single ? FarBranchBandMeters : FarBandMeters) * .5f / cell, RailFarLift, Track, cell);
                float farHalf = (single ? FarBranchLineSpacingMeters * .5f : config.CityRailTrackSpacingMeters * .5f) / cell;
                foreach (float line in new[] { -farHalf, farHalf })
                    FarLine(parts[(int)Part.RailFarLine], points, normal, line, Track, cell);
                float[] sides = single ? new[] { 0f } : new[] { -track, track };
                foreach (float side in sides)
                {
                    Strip(parts[(int)Part.RailBed], points, normal, side, BedMeters * .5f / cell, RailBedLift, Track, cell);
                    foreach (float rail in new[] { -GaugeMeters * .5f / cell, GaugeMeters * .5f / cell })
                        RailBar(parts[(int)Part.RailSteel], points, normal, side + rail, Track, cell);
                    CrossingSlab(parts, points, normal, side, Track, cell);
                    Sleepers(parts[(int)Part.RailSleeper], points, side, Track, cell);
                }
            }
            if (station != null) BuildTunnel(station, config, height, cell, parts);
            BuildStation(city, config, height, cell, parts);
            BuildLevelCrossings(city, paths, sampled, height, cell, parts);
        }

        /// <summary>그 점에서 땅이 얼마나 파였나(m) — 터널 내리막 안에서만 0보다 크다.</summary>
        private static float TrenchDepth(CityLayout.RailStation station, float depth, Vector2 p)
        {
            if (station == null) return 0f;
            Rect r = station.Trench;
            if (p.x < r.xMin - .02f || p.x > r.xMax || p.y < r.yMin || p.y > r.yMax) return 0f;
            return depth * Mathf.Clamp01((r.xMax - p.x) / r.width);
        }

        /// <summary>
        /// 터널(2026-12-23 claude/crew-entry) — 내리막 바닥(자갈) · 양옆 콘크리트 옹벽과 낮은 난간 · 서쪽 끝의 콘크리트 입구(폭 · 높이 config)와 어두운 안쪽.
        /// 지형 구멍은 <see cref="TerrainMesh"/>가 같은 네모(<see cref="CityLayout.RailStation.Trench"/>)로 뚫는다.
        /// </summary>
        private void BuildTunnel(CityLayout.RailStation station, SimConfig config, System.Func<Vector2, float> height, float cell, Builder[] parts)
        {
            float x0 = station.End.x * cell, x1 = station.RampStartX * cell, zc = station.End.y * cell;
            float half = config.CityRailTunnelWidthMeters * .5f, wall = CityLayout.RailTunnelWallMeters, outer = half + wall;
            float depth = config.CityRailTunnelDepthMeters, open = Mathf.Min(config.CityRailTunnelHeightMeters, depth - .2f);
            float ground = height(new Vector2((station.End.x + station.RampStartX) * .5f, station.End.y)), rim = ground + TunnelLipMeters;
            float Floor(float x) => ground - depth * Mathf.Clamp01((x1 - x) / (x1 - x0));
            Builder concrete = parts[(int)Part.Concrete], railing = parts[(int)Part.Railing];

            int segments = Mathf.CeilToInt((x1 - x0) / 3f);
            for (int i = 0; i < segments; i++)
            {
                float a = Mathf.Lerp(x0, x1, i / (float)segments), b = Mathf.Lerp(x0, x1, (i + 1) / (float)segments);
                float fa = Floor(a) + .02f, fb = Floor(b) + .02f;
                parts[(int)Part.Gravel].Quad(new Vector3(a, fa, zc - half), new Vector3(b, fb, zc - half), new Vector3(b, fb, zc + half), new Vector3(a, fa, zc + half), Vector3.up);
                foreach (float side in new[] { -1f, 1f })
                {
                    float zi = zc + side * half, zo = zc + side * outer;
                    var inward = new Vector3(0f, 0f, -side);
                    concrete.Quad(new Vector3(a, fa, zi), new Vector3(b, fb, zi), new Vector3(b, rim, zi), new Vector3(a, rim, zi), inward);
                    concrete.Quad(new Vector3(a, rim, zi), new Vector3(b, rim, zi), new Vector3(b, rim, zo), new Vector3(a, rim, zo), Vector3.up);
                    concrete.Quad(new Vector3(a, ground, zo), new Vector3(b, ground, zo), new Vector3(b, rim, zo), new Vector3(a, rim, zo), -inward);
                    float rz = zc + side * (half + wall * .5f);
                    railing.Box(new Vector3((a + b) * .5f, rim + TunnelRailingMeters - .04f, rz), new Vector3(b - a, .08f, .08f), 0f);
                }
            }
            for (float x = x0 + 1f; x < x1; x += 2f)
                foreach (float side in new[] { -1f, 1f })
                    railing.Box(new Vector3(x, rim + TunnelRailingMeters * .5f, zc + side * (half + wall * .5f)), new Vector3(.09f, TunnelRailingMeters, .09f), 0f);

            // 입구 앞벽 — 양옆 기둥 + 윗보. 땅 위로 조금 올라온다(위에서 입구 자리가 보이게).
            float bottom = ground - depth, top = ground + HeadwallAboveMeters, front = x0 - .35f, thick = .7f;
            foreach (float side in new[] { -1f, 1f })
            {
                float w = wall + .4f, z = zc + side * (half + w * .5f);
                concrete.Box(new Vector3(front, (bottom + top) * .5f, z), new Vector3(thick, top - bottom, w), 0f);
            }
            float lintel = bottom + open;
            concrete.Box(new Vector3(front, (lintel + top) * .5f, zc), new Vector3(thick, top - lintel, half * 2f), 0f);
            concrete.Box(new Vector3(front, top + .12f, zc), new Vector3(thick + .2f, .24f, outer * 2f + .9f), 0f);

            // 안쪽 — 입구 너머(땅 밑)를 어둡게: 바닥 · 양옆 · 뒤.
            Builder dark = parts[(int)Part.TunnelDark];
            float back = x0 - TunnelInsideMeters, floorIn = bottom + .02f, mouth = x0 - .05f;
            dark.Quad(new Vector3(back, floorIn + .14f, zc - half), new Vector3(mouth, floorIn + .14f, zc - half), new Vector3(mouth, floorIn + .14f, zc + half), new Vector3(back, floorIn + .14f, zc + half), Vector3.up);
            dark.Quad(new Vector3(back, floorIn, zc - half), new Vector3(back, floorIn, zc + half), new Vector3(back, lintel, zc + half), new Vector3(back, lintel, zc - half), Vector3.right);
            foreach (float side in new[] { -1f, 1f })
                dark.Quad(new Vector3(back, floorIn, zc + side * half), new Vector3(mouth, floorIn, zc + side * half), new Vector3(mouth, lintel, zc + side * half),
                          new Vector3(back, lintel, zc + side * half), new Vector3(0f, 0f, -side));
            RailTunnels++;
        }

        /// <summary>화물역 — 선로 옆 낮은 콘크리트 승강장(선로 쪽 흰 안전선)과 지붕만 있는 하역장. 불이 안 나는 장식(시뮬에 없다).</summary>
        private void BuildStation(CityLayout city, SimConfig config, System.Func<Vector2, float> height, float cell, Builder[] parts)
        {
            CityLayout.RailStation station = city.RailFreightStation;
            if (station == null) return;
            Rect r = station.Platform;
            Vector2 middle = r.center;
            float ground = height(middle), top = ground + config.CityRailPlatformHeightMeters;
            float length = r.width * cell, width = r.height * cell;
            parts[(int)Part.Concrete].Box(new Vector3(middle.x * cell, (ground - .5f + top) * .5f, middle.y * cell), new Vector3(length, top - ground + .5f, width), 0f);
            // 안전선 — 선로(북) 쪽 가장자리.
            parts[(int)Part.White].Box(new Vector3(middle.x * cell, top + .02f, r.yMax * cell - .5f), new Vector3(length - .4f, .04f, .3f), 0f);
            // 하역장 지붕 — 승강장의 서쪽 3분의 2(터널 쪽) 위 · 기둥 여섯.
            float roofLength = length * .6f, roofX = (r.xMin + .1f) * cell + roofLength * .5f, roofY = top + 4.2f;
            parts[(int)Part.StationRoof].Box(new Vector3(roofX, roofY, middle.y * cell), new Vector3(roofLength, .3f, width + 1.2f), 0f);
            for (int i = 0; i < 3; i++)
                foreach (float edge in new[] { -1f, 1f })
                    parts[(int)Part.Pole].Box(new Vector3(roofX + (i - 1) * (roofLength * .5f - .5f), (top + roofY) * .5f, middle.y * cell + edge * (width * .5f - .6f)),
                                              new Vector3(.25f, roofY - top, .25f), 0f);
        }

        /// <summary>점이 길 위인가 — 0 = 아스팔트, 1 = 보도 · 연석, −1 = 길 밖. 건널목에서 레일 높이를 정한다.</summary>
        private int RoadSurfaceAt(Vector2 p)
        {
            field.Sample(p, out float asphalt, out float outer);
            if (asphalt <= 0f) return 0;
            return asphalt <= CurbMeters || outer <= 0f ? 1 : -1;
        }

        // ── 건널목 ─────────────────────────────────────────────

        /// <summary>도로선(부드럽게 편 것)이 선로를 45° 넘게 가로지르는 자리마다 — 정지선 · X자 표지 · 올라가 있는 차단봉(움직이지 않는다).</summary>
        private void BuildLevelCrossings(CityLayout city, List<RoadField.Path> paths, List<List<Vector2>> tracks, System.Func<Vector2, float> height, float cell, Builder[] parts)
        {
            float half = city.RailHalfMeters;
            var hits = new List<float>();
            var cumulative = new List<float>();
            foreach (RoadField.Path path in paths)
            {
                IReadOnlyList<Vector2> road = path.Points;
                if (road.Count < 2) continue;
                cumulative.Clear();
                cumulative.Add(0f);
                for (int i = 1; i < road.Count; i++) cumulative.Add(cumulative[i - 1] + (road[i] - road[i - 1]).magnitude * cell);
                hits.Clear();
                var slant = new List<float>();
                for (int i = 0; i + 1 < road.Count; i++)
                {
                    Vector2 p = road[i], q = road[i + 1], r = q - p;
                    if (r.sqrMagnitude < 1e-8f || city.RailDistanceMeters((p + q) * .5f, cell) > 40f) continue;
                    foreach (List<Vector2> track in tracks)
                        for (int k = 0; k + 1 < track.Count; k++)
                        {
                            Vector2 a = track[k], s = track[k + 1] - a;
                            float d = r.x * s.y - r.y * s.x;
                            if (Mathf.Abs(d) < 1e-9f) continue;
                            float u = ((a.x - p.x) * s.y - (a.y - p.y) * s.x) / d, v = ((a.x - p.x) * r.y - (a.y - p.y) * r.x) / d;
                            if (u < 0f || u >= 1f || v < 0f || v >= 1f) continue;
                            float sin = Mathf.Abs(d) / (r.magnitude * s.magnitude);
                            if (sin < .5f) continue;   // 선로를 따라가는 길은 건널목이 아니다
                            float at = cumulative[i] + u * r.magnitude * cell;
                            hits.Add(at);
                            slant.Add(Mathf.Min(12f, half / sin));
                        }
                }
                if (hits.Count == 0) continue;
                var order = new List<int>();
                for (int i = 0; i < hits.Count; i++) order.Add(i);
                order.Sort((x, y) => hits[x].CompareTo(hits[y]));
                float total = cumulative[^1];
                for (int i = 0; i < order.Count;)
                {
                    float from = hits[order[i]] - slant[order[i]], to = hits[order[i]] + slant[order[i]];
                    int j = i + 1;
                    for (; j < order.Count && hits[order[j]] - slant[order[j]] <= to + 6f; j++) to = Mathf.Max(to, hits[order[j]] + slant[order[j]]);
                    i = j;
                    PointOnPath(road, cumulative, cell, (from + to) * .5f, out Vector2 middle, out _);
                    bool seen = false;
                    foreach (Vector2 other in RailCrossings) seen |= (other - middle).magnitude * cell < 15f;
                    if (seen) continue;
                    RailCrossings.Add(middle);
                    CrossingSide(path, road, cumulative, total, from, +1f, height, cell, parts);
                    CrossingSide(path, road, cumulative, total, to, -1f, height, cell, parts);
                }
            }
        }

        private static void PointOnPath(IReadOnlyList<Vector2> road, List<float> cumulative, float cell, float at, out Vector2 point, out Vector2 dir)
        {
            int i = 1;
            while (i < road.Count - 1 && cumulative[i] < at) i++;
            float span = cumulative[i] - cumulative[i - 1];
            point = Vector2.Lerp(road[i - 1], road[i], span > 1e-4f ? Mathf.Clamp01((at - cumulative[i - 1]) / span) : 0f);
            dir = (road[i] - road[i - 1]).normalized;
        }

        /// <summary>
        /// 건널목 한쪽 — edge = 자갈길에 닿는 길 위 거리(m), toward = 건널목 쪽 방향(+1 = 길 진행 방향). 오는 차 기준 오른쪽에
        /// 차단봉(올라가 있음)과 X자 표지판, 오른쪽 차로에 흰 정지선.
        /// </summary>
        private void CrossingSide(in RoadField.Path path, IReadOnlyList<Vector2> road, List<float> cumulative, float total, float edge, float toward,
                                  System.Func<Vector2, float> height, float cell, Builder[] parts)
        {
            float roadHalf = AsphaltMeters(path.Class) * .5f;
            float stopAt = edge - toward * 2.4f, gateAt = edge - toward * .8f, signAt = edge - toward * 1.6f;
            if (stopAt < 0f || stopAt > total) return;
            Vector2 Right(float at, out Vector2 point, out Vector2 coming)
            {
                PointOnPath(road, cumulative, cell, at, out point, out Vector2 dir);
                coming = dir * toward;
                return new Vector2(coming.y, -coming.x);
            }
            Vector3 W(Vector2 p, float rise) => new(p.x * cell, height(p) + rise, p.y * cell);

            // 정지선 — 오는 쪽 차로(오른쪽 반쪽).
            Vector2 right = Right(stopAt, out Vector2 stop, out Vector2 coming);
            Vector2 along = coming * (.45f / cell);
            Vector2 a = stop + right * (.15f / cell), b = stop + right * ((roadHalf - .45f) / cell);
            if (RoadSurfaceAt(Vector2.Lerp(a, b, .5f)) == 0)
                parts[(int)Part.White].Quad(W(a, MarkLift + .004f), W(a + along, MarkLift + .004f), W(b + along, MarkLift + .004f), W(b, MarkLift + .004f), Vector3.up);

            // 바닥의 흰 X — 정지선 앞(건널목에서 먼 쪽) 오는 차로.
            float crossAt = stopAt - toward * 5.5f;
            if (crossAt >= 0f && crossAt <= total)
            {
                right = Right(crossAt, out Vector2 centre, out coming);
                Vector2 lane = centre + right * (roadHalf * .5f / cell);
                if (RoadSurfaceAt(lane) == 0)
                {
                    float wide = Mathf.Min(roadHalf - .8f, 3.2f) * .5f / cell, tall = 2.2f / cell, bar = .22f / cell;
                    foreach (float tilt in new[] { -1f, 1f })
                    {
                        Vector2 from = lane - right * wide - coming * (tall * tilt), to = lane + right * wide + coming * (tall * tilt);
                        Vector2 sideways = new Vector2(-(to - from).y, (to - from).x).normalized * bar;
                        parts[(int)Part.White].Quad(W(from - sideways, MarkLift + .006f), W(from + sideways, MarkLift + .006f),
                                                    W(to + sideways, MarkLift + .006f), W(to - sideways, MarkLift + .006f), Vector3.up);
                    }
                }
            }

            // 차단봉 — 연석 바깥 기둥 + 길 위로 살짝 기운 올라간 봉(빨강 · 흰 번갈아).
            right = Right(gateAt, out Vector2 gate, out coming);
            Vector2 post = gate + right * ((roadHalf + .7f) / cell);
            if (field.Asphalt(post) > .2f)
            {
                float yaw = Mathf.Atan2(coming.x, coming.y) * Mathf.Rad2Deg;
                Vector3 baseAt = W(post, CurbHeight - .02f);
                parts[(int)Part.Pole].Box(baseAt + Vector3.up * .6f, new Vector3(.45f, 1.2f, .45f), yaw);
                Vector3 pivot = baseAt + Vector3.up * 1.15f;
                Vector3 toRoad = new Vector3(-right.x, 0f, -right.y).normalized;
                Vector3 up = (Vector3.up * Mathf.Sin(80f * Mathf.Deg2Rad) + toRoad * Mathf.Cos(80f * Mathf.Deg2Rad)).normalized;
                Quaternion tilt = Quaternion.FromToRotation(Vector3.up, up) * Quaternion.Euler(0f, yaw, 0f);
                float length = Mathf.Clamp(roadHalf + .3f, 3.5f, 7f);
                int bands = Mathf.RoundToInt(length / .6f);
                for (int k = 0; k < bands; k++)
                    parts[k % 2 == 0 ? (int)Part.RailRed : (int)Part.White].Box(pivot + up * ((k + .5f) * length / bands), new Vector3(.24f, length / bands, .24f), tilt);
                parts[(int)Part.Pole].Box(pivot - up * .35f, new Vector3(.28f, .55f, .28f), tilt);   // 평형추
            }

            // X자 건널목 표지판 — 흰 판 두 장(빨간 테)을 X로, 오는 차를 보게.
            right = Right(signAt, out Vector2 signPoint, out coming);
            Vector2 mast = signPoint + right * ((roadHalf + 1.5f) / cell);
            if (field.Asphalt(mast) > .2f)
            {
                Vector3 baseAt = W(mast, 0f);
                var face = new Vector3(coming.x, 0f, coming.y);
                Quaternion look = Quaternion.LookRotation(face);
                parts[(int)Part.Pole].Box(baseAt + Vector3.up * 1.6f, new Vector3(.14f, 3.2f, .14f), look);
                Vector3 top = baseAt + Vector3.up * 3.0f - face * .1f;
                foreach (float roll in new[] { 45f, -45f })
                {
                    Quaternion board = look * Quaternion.Euler(0f, 0f, roll);
                    parts[(int)Part.RailRed].Box(top, new Vector3(1.75f, .40f, .06f), board);
                    foreach (float sideFace in new[] { -1f, 1f })   // 앞뒤 모두 흰 판(뒷면이 빨강 덩어리로 안 보이게)
                        parts[(int)Part.White].Box(top + face * sideFace * (roll > 0f ? .045f : .055f), new Vector3(1.62f, .27f, .02f), board);
                }
            }
        }

        private static bool JoinsOther(List<List<Vector2>> lines, int self, Vector2 p)
        {
            for (int k = 0; k < lines.Count; k++)
            {
                if (k == self) continue;
                List<Vector2> line = lines[k];
                for (int i = 0; i + 1 < line.Count; i++)
                {
                    Vector2 a = line[i], d = line[i + 1] - a;
                    float t = d.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector2.Dot(p - a, d) / d.sqrMagnitude) : 0f;
                    if ((a + d * t - p).magnitude < RailJoinCells) return true;
                }
            }
            return false;
        }

        private static List<Vector2> Chaikin(IReadOnlyList<Vector2> line)
        {
            var result = new List<Vector2>();
            if (line.Count < 3) { result.AddRange(line); return result; }
            result.Add(line[0]);
            for (int i = 0; i + 1 < line.Count; i++)
            {
                if (i > 0) result.Add(Vector2.Lerp(line[i], line[i + 1], .25f));
                if (i + 2 < line.Count) result.Add(Vector2.Lerp(line[i], line[i + 1], .75f));
            }
            result.Add(line[line.Count - 1]);
            return result;
        }

        private static List<Vector2> Resample(List<Vector2> line, float step)
        {
            var result = new List<Vector2>();
            if (line.Count == 0) return result;
            result.Add(line[0]);
            for (int i = 0; i + 1 < line.Count; i++)
            {
                int n = Mathf.Max(1, Mathf.CeilToInt((line[i + 1] - line[i]).magnitude / step));
                for (int j = 1; j <= n; j++) result.Add(Vector2.Lerp(line[i], line[i + 1], j / (float)n));
            }
            return result;
        }

        private static Vector2[] Normals(List<Vector2> points)
        {
            var normal = new Vector2[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                Vector2 dir = (points[Mathf.Min(points.Count - 1, i + 1)] - points[Mathf.Max(0, i - 1)]).normalized;
                normal[i] = new Vector2(-dir.y, dir.x);
            }
            return normal;
        }

        /// <summary>선에서 옆으로 offset(칸) 옮긴 띠(반폭 half · 지형을 따라).</summary>
        private static void Strip(Builder into, List<Vector2> points, Vector2[] normal, float offset, float half, float lift, System.Func<Vector2, float> height, float cell)
        {
            Vector3 P(Vector2 p) => new(p.x * cell, height(p) + lift, p.y * cell);
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vector2 a = points[i] + normal[i] * offset, b = points[i + 1] + normal[i + 1] * offset;
                into.Quad(P(a - normal[i] * half), P(b - normal[i + 1] * half), P(b + normal[i + 1] * half), P(a + normal[i] * half), Vector3.up);
            }
        }

        /// <summary>멀리서 보는 레일 한 줄 — 자갈 · 어두운 띠 위와 길 · 보도 위를 끊지 않고 잇는다.</summary>
        private void FarLine(Builder into, List<Vector2> points, Vector2[] normal, float offset, System.Func<Vector2, float> height, float cell)
        {
            Vector3 P(Vector2 p, float lift) => new(p.x * cell, height(p) + lift, p.y * cell);
            float half = FarLineWidthMeters * .5f / cell;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vector2 a = points[i] + normal[i] * offset, b = points[i + 1] + normal[i + 1] * offset;
                int surface = RoadSurfaceAt((a + b) * .5f);
                float lift = surface < 0 ? FarLineLift : (surface == 0 ? AsphaltLift : CurbHeight) + FarLineRoadLift;
                into.Quad(P(a - normal[i] * half, lift), P(b - normal[i + 1] * half, lift), P(b + normal[i + 1] * half, lift), P(a + normal[i] * half, lift), Vector3.up);
            }
        }

        /// <summary>
        /// 건널목 — 길 · 보도 위를 지나는 토막은 아스팔트 대신 콘크리트 판(레일 사이 + 양옆 0.5m · 이음 줄)을 깔고, 밝은 쇠 레일을 길 높이로 묻는다
        /// (레일 안쪽에 어두운 홈). 침목 · 자갈은 길 위에 없다.
        /// </summary>
        private void CrossingSlab(Builder[] parts, List<Vector2> points, Vector2[] normal, float offset, System.Func<Vector2, float> height, float cell)
        {
            Vector3 P(Vector2 p, float lift) => new(p.x * cell, height(p) + lift, p.y * cell);
            float gauge = GaugeMeters * .5f / cell, slabHalf = gauge + (RoadRailWidthMeters * .5f + SlabBeyondRailMeters) / cell;
            float walked = 0f, nextSeam = SeamEveryMeters * .5f;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                float length = (points[i + 1] - points[i]).magnitude * cell;
                int n = Mathf.Max(1, Mathf.CeilToInt(length / .5f));
                for (int k = 0; k < n; k++)
                {
                    float t0 = k / (float)n, t1 = (k + 1) / (float)n;
                    Vector2 c0 = Vector2.Lerp(points[i], points[i + 1], t0), c1 = Vector2.Lerp(points[i], points[i + 1], t1);
                    Vector2 n0 = Vector2.Lerp(normal[i], normal[i + 1], t0).normalized, n1 = Vector2.Lerp(normal[i], normal[i + 1], t1).normalized;
                    Vector2 a = c0 + n0 * offset, b = c1 + n1 * offset;
                    int surface = RoadSurfaceAt((a + b) * .5f);
                    float segment = (t1 - t0) * length;
                    walked += segment;
                    if (surface < 0) continue;
                    float ground = surface == 0 ? AsphaltLift : CurbHeight;
                    void Band(Builder into, float from, float to, float lift) =>
                        into.Quad(P(a + n0 * from, lift), P(b + n1 * from, lift), P(b + n1 * to, lift), P(a + n0 * to, lift), Vector3.up);
                    Band(parts[(int)Part.RailSlab], -slabHalf, slabHalf, ground + .008f);
                    float railHalf = RoadRailWidthMeters * .5f / cell, groove = GrooveWidthMeters / cell;
                    foreach (float side in new[] { -1f, 1f })
                    {
                        float at = side * gauge;
                        Band(parts[(int)Part.RailRoadSteel], at - railHalf, at + railHalf, ground + .022f);
                        Band(parts[(int)Part.RailGroove], at - side * (railHalf + groove), at - side * railHalf, ground + .012f);
                    }
                    if (walked >= nextSeam)
                    {
                        nextSeam += SeamEveryMeters;
                        Vector2 along = (b - a).normalized * (SeamWidthMeters * .5f / cell);
                        parts[(int)Part.RailGroove].Quad(P(b - along + n1 * -slabHalf, ground + .011f), P(b + along + n1 * -slabHalf, ground + .011f),
                                                         P(b + along + n1 * slabHalf, ground + .011f), P(b - along + n1 * slabHalf, ground + .011f), Vector3.up);
                    }
                }
            }
        }

        /// <summary>레일 하나 — 윗면과 양옆면(높이 RailTopLift). 길 위 토막은 <see cref="CrossingSlab"/>이 깐다.</summary>
        private void RailBar(Builder into, List<Vector2> points, Vector2[] normal, float offset, System.Func<Vector2, float> height, float cell)
        {
            Vector3 P(Vector2 p, float lift) => new(p.x * cell, height(p) + lift, p.y * cell);
            float half = RailWidthMeters * .5f / cell;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vector2 a = points[i] + normal[i] * offset, b = points[i + 1] + normal[i + 1] * offset;
                Vector2 al = a - normal[i] * half, ar = a + normal[i] * half, bl = b - normal[i + 1] * half, br = b + normal[i + 1] * half;
                if (RoadSurfaceAt((a + b) * .5f) >= 0) continue;
                into.Quad(P(al, RailTopLift), P(bl, RailTopLift), P(br, RailTopLift), P(ar, RailTopLift), Vector3.up);
                var side = new Vector3(normal[i].x, 0f, normal[i].y);
                into.Quad(P(al, SleeperLift), P(bl, SleeperLift), P(bl, RailTopLift), P(al, RailTopLift), -side);
                into.Quad(P(br, SleeperLift), P(ar, SleeperLift), P(ar, RailTopLift), P(br, RailTopLift), side);
            }
        }

        private void Sleepers(Builder into, List<Vector2> points, float offset, System.Func<Vector2, float> height, float cell)
        {
            float next = SleeperEveryMeters * .5f, walked = 0f;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vector2 a = points[i], d = points[i + 1] - a;
                float length = d.magnitude * cell;
                if (length < 1e-4f) continue;
                Vector2 dir = d.normalized, across = new(-dir.y, dir.x);
                float yaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
                while (next <= walked + length)
                {
                    Vector2 p = a + d * ((next - walked) / length) + across * offset;
                    next += SleeperEveryMeters;
                    if (RoadSurfaceAt(p) >= 0) continue;
                    into.Box(new Vector3(p.x * cell, height(p) + SleeperLift + SleeperThickMeters * .5f, p.y * cell),
                             new Vector3(SleeperLengthMeters, SleeperThickMeters, SleeperWidthMeters), yaw);
                    RailSleepers++;
                }
                walked += length;
            }
        }

        /// <summary>침목 · 레일을 이번 화면에 그리는가 — 카메라가 땅에서 낮을 때만.</summary>
        private bool RailDetailVisible(Camera camera, Matrix4x4 toWorld)
        {
            if (railSurface == null) return true;
            Vector3 local = toWorld.inverse.MultiplyPoint3x4(camera.transform.position);
            return local.y - railSurface(local.x / railCell, local.z / railCell) <= railDetailHeight;
        }
    }
}
