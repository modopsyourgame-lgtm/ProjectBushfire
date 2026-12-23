using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 생성기 v4(2026-12-18) — 실제 미국 도시(워싱턴주 스포캔 · OpenStreetMap) 조각 넷을 이어 붙인다. 200×200 · 칸 20m · 큰 배치(가운데 도시 ·
    /// 둘레 숲 · 남북으로 흐르는 강)는 그대로다. 조각 하나 = 60×60칸(1.2km). v1~v3 도시 저장은 옛 생성기로 그대로 다시 만든다.
    ///
    /// <code>
    ///          ① 도심+강     ║강║  ③ 공업(철도)
    ///   ───── 가로 이음매(1칸) ─────
    ///          ② 격자 주택가 ║강║  ④ 교외(막다른 길)
    /// </code>
    /// 세로 이음매 = 왼쪽 강변도로 1칸 + 강(<c>osmRiverSeamWaterCells</c>) + 오른쪽 강변도로 1칸. ① 동쪽으로 나간 스포캔 강이 이 띠를 따라 남쪽으로 흘러
    /// 도시 아래에서 게임 강 줄기로 돌아가고, ① 북쪽 출구는 도시 위에서 게임 강 줄기와 이어지며, ① 서쪽 출구는 지도 서쪽 끝까지 곧게 간다.
    ///
    /// 순서: 숲 규칙 바탕 → 도시 사각 평탄화 → 숲 덩어리 · 게임 강 → (물 자리 기억) → 산지 도로 → 도시 사각 비우기(위 · 아래 강 구간도) →
    /// 물(조각 · 이음매 강 · 출구 물길) → 철도(통과 불가) → OSM 도로(간선 · 보조) → 강변도로 · 다리 → 가로 이음매 잇기 → 산지 도로를 도시 길에 잇기 →
    /// 도로 섬 잇기(못 이으면 지움) → 본부 · 헬기장 목표 → 블록 · 구역 → 차고 후보 → OSM 건물(바닥 칸 · 도로에 맞닿거나 1칸 앞마당) → 소화전 · 땅 · 교차로.
    /// 난수는 숲 규칙 바탕에서만 쓴다(같은 시드 = 같은 숲 · 같은 강 줄기, 도시는 늘 같다).
    /// </summary>
    public partial class FireGrid
    {
        private void GenerateCityV4(System.Random rng)
        {
            if (!GenerateBaseFuel(rng)) return;
            GenerateElevation(rng);
            RectInt area = OsmCityArea();
            FlattenArea(area);
            ComputeSlopes();
            StampForestPatches(rng);
            StampRiver(rng);
            var waterBefore = new bool[cells.Length];
            for (int i = 0; i < cells.Length; i++) waterBefore[i] = cells[i].isWater;
            StampRoads(rng);
            City = new CityV2Builder(this, rng, waterBefore).BuildV4(area);
            vehicleBlocked = null;
        }

        /// <summary>조각 넷 + 이음매가 차지하는 도시 사각형(지도 가운데).</summary>
        private RectInt OsmCityArea()
        {
            int tile = OsmTiles.All[0].Size, river = config.OsmRiverSeamWaterCells;
            int width = 2 * tile + river + 2, height = 2 * tile + 1;
            return new RectInt((Width - width) / 2, (Height - height) / 2, width, height);
        }

        /// <summary>도시 사각 안을 평균 고도로 — 바깥 <c>cityFlattenBlendCells</c> 폭에서 원래 고도로 돌아간다(v1~v3의 원 평탄화와 같은 식, 거리만 사각에서 잰다).</summary>
        private void FlattenArea(RectInt area)
        {
            double sum = 0d;
            int count = 0;
            foreach (Vector2Int c in area.allPositionsWithin)
            {
                if (!InBounds(c.x, c.y)) continue;
                sum += cells[c.y * Width + c.x].elevation;
                count++;
            }
            if (count == 0) return;
            float level = (float)(sum / count), blend = config.CityFlattenBlendCells;
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    float dx = Mathf.Max(area.xMin - (x + .5f), 0f, x + .5f - area.xMax), dy = Mathf.Max(area.yMin - (y + .5f), 0f, y + .5f - area.yMax);
                    float t = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, blend, Mathf.Sqrt(dx * dx + dy * dy)));
                    int i = y * Width + x;
                    cells[i].elevation = Mathf.Lerp(cells[i].elevation, level, t);
                }
        }

        private sealed partial class CityV2Builder
        {
            private RectInt area;
            private bool[] osmBuilt, rail, osmParking, osmGreen;
            private Vector2Int[] tileOrigin;
            private int tileSize, seamLeft, seamRight, seamRow;
            private bool garageAvoidOsm;

            public CityLayout BuildV4(RectInt cityArea)
            {
                area = cityArea;
                IReadOnlyList<OsmTile> tiles = OsmTiles.All;
                tileSize = tiles[0].Size;
                int t = tileSize, x0 = area.xMin, y0 = area.yMin;
                seamLeft = x0 + t;
                seamRight = x0 + t + config.OsmRiverSeamWaterCells + 1;
                seamRow = y0 + t;
                // 조각 차례 = OsmTileData.Ids(① 도심 · ② 격자 주택가 · ③ 공업 · ④ 교외) → 왼쪽 위 · 왼쪽 아래 · 오른쪽 위 · 오른쪽 아래.
                tileOrigin = new[] { new Vector2Int(x0, y0 + t + 1), new Vector2Int(x0, y0), new Vector2Int(seamRight + 1, y0 + t + 1), new Vector2Int(seamRight + 1, y0) };
                osmBuilt = new bool[n];
                rail = new bool[n];
                osmParking = new bool[n];
                osmGreen = new bool[n];
                var stats = new OsmBuildStats();

                ClearAreaV4(out float[] riverCenter, out float[] riverHalf);
                StampWaterV4(tiles[0], riverCenter, riverHalf);
                if (version >= 9) StampRailBedV9(tiles); else StampRailV4(tiles);
                MarkOsmBuildingsV4(tiles);
                MarkOsmLandV5(tiles);
                StampOsmRoadsV4(tiles);
                stats.Bridges = CrossRiverSeamV4();
                stats.SeamLinks = LinkRowSeamV4(area.xMin, seamLeft - 1, seamLeft) + LinkRowSeamV4(seamRight + 1, area.xMax - 1, seamRight);
                stats.RuralLinks = ContinueRuralRoadsV4();
                if (version >= 9) JoinRailRoadsV9(stats);
                ConnectRoadsV4(stats);
                ReserveHeadquartersV4();
                AnchorHelipadsV4();
                PruneDisconnected();
                FindBlocks();
                AssignZonesV4(tiles);
                ChooseGaragesV4(stats);
                if (version >= 8) MarkPlazasV8(tiles);
                if (version >= 7) PrepareAccessV7(tiles);
                if (version >= 5) PlaceOsmBuildingsV5(tiles, stats); else PlaceOsmBuildingsV4(tiles, stats);
                if (version >= 6) MoveDroppedV6(tiles, stats);
                if (version >= 7)
                {
                    // v7 — 보행로 못 내는 OSM 건물 지우기 · 주차 타워 · 대지 한 겹 채우기(2026-12-19).
                    RebuildPlanAt();
                    CheckOsmAccessV7(tiles, stats);
                    TowersFromLotsV7(tiles, stats);
                    if (version >= 8) PlanLotsV8(tiles, stats);   // 주차장 판 · 진입로를 채움보다 먼저(채움이 진입로를 못 덮게 · 못 낸 주차장 땅을 알게)
                    FillBlocksV7(tiles, stats);
                    if (version >= 8) CountReleasedLotsV8(stats);
                    OsmAccessStats.Last = access;
                }
                else if (version >= 5) FillBlocksV6(tiles, stats, fill: version >= 6);   // v5는 블록 수치만 센다(검사의 「전」 표 · 지도는 그대로)
                AssignVariants();
                List<Vector2Int> hydrants = PlaceHydrants(out int regular);
                MarkRuralRoads();
                PaintGround();
                if (version >= 5) PaintGroundV5();
                for (int i = 0; i < n; i++)
                    if (rail[i] && !IsCityRoad(i))   // 철도 — 통과 불가(도로 아님)만. v8 이하는 자갈 마당 색 · v9는 풀밭(자갈길 · 선로는 그리기가 얹는다)
                        ground[i] = (byte)(version >= 9 ? CityGround.Lawn : CityGround.IndustrialYard);
                if (version >= 8) PaintGroundV8();
                List<Intersection> intersections = FindIntersections();
                stats.LotRoadLines = lotRoadLines;
                stats.LotRoadCells = lotRoadCells;
                OsmBuildStats.Last = stats;
                var layout = new CityLayout(version, area.center, downtown, Mathf.Min(area.width, area.height) * .5f, buildings, hydrants, null, helipadAnchors, w, h,
                    cls, bridge, ground, zone, lines, intersections, headquarters, headquartersLot, garageEntrances, regular, waterBefore, null, area);
                layout.SidewalkMeters = SidewalkMetersV8;   // 거리장을 만드는 곳이 전부 이 값을 읽는다 — 주차장 · 타워 진입로보다 먼저
                if (version >= 9) layout.SetRail(routeTracks, routeCounts, config.CityRailGravelWidthMeters * .5f, routeStation);
                if (version >= 8) layout.Plazas = plazaRings;
                if (version >= 8) layout.ParkingLots = lotsV8;
                else if (version >= 6) layout.ParkingLots = BuildParkingV6(tiles, stats);
                if (version >= 7) layout.TowerRamps = FinalTowerRamps();
                return layout;
            }

            private bool InArea(int x, int y) => x >= area.xMin && y >= area.yMin && x < area.xMax && y < area.yMax;

            /// <summary>가장 가까운 OSM 조각(이음매 칸은 -1) · 조각 안 좌표.</summary>
            private int TileAt(int x, int y, out int lx, out int ly)
            {
                for (int k = 0; k < tileOrigin.Length; k++)
                {
                    lx = x - tileOrigin[k].x;
                    ly = y - tileOrigin[k].y;
                    if (lx >= 0 && ly >= 0 && lx < tileSize && ly < tileSize) return k;
                }
                lx = ly = -1;
                return -1;
            }

            private bool ValidRoad(int x, int y)
            {
                if (!g.InBounds(x, y)) return false;
                int i = y * w + x;
                return IsCityRoad(i) && !bridge[i];
            }

            private static int Rank(byte c) => c == (byte)RoadClass.Arterial ? 3 : c == (byte)RoadClass.Collector ? 2 : c == (byte)RoadClass.Alley ? 1 : 0;

            // ── 바탕 · 물 ─────────────────────────────────────────

            /// <summary>
            /// 도시 사각을 마당으로 비운다(게임 강도). 위 · 아래 <c>osmRiverJoinCells</c>행의 게임 강도 지운다(그 자리를 출구 물길이 이어 그린다).
            /// 지우기 전 줄마다 게임 강의 가운데 · 반폭을 기억한다.
            /// </summary>
            private void ClearAreaV4(out float[] center, out float[] half)
            {
                center = new float[h];
                half = new float[h];
                for (int y = 0; y < h; y++)
                {
                    int min = int.MaxValue, max = int.MinValue;
                    for (int x = 0; x < w; x++)
                        if (waterBefore[y * w + x]) { min = Mathf.Min(min, x); max = Mathf.Max(max, x); }
                    center[y] = min == int.MaxValue ? -1f : (min + max) * .5f;
                    half[y] = min == int.MaxValue ? 0f : (max - min) * .5f;
                }
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (InArea(x, y))
                        {
                            if (yard != null) g.SetFuel(x, y, yard);
                            waterBefore[i] = false;
                        }
                    }
                int join = config.OsmRiverJoinCells;
                for (int y = 0; y < h; y++)
                {
                    bool band = (y >= area.yMax && y < area.yMax + join) || (y < area.yMin && y >= area.yMin - join);
                    if (!band) continue;
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (!waterBefore[i] && !g.cells[i].isWater) continue;
                        waterBefore[i] = false;
                        if (!g.cells[i].isWater) continue;   // 산지 도로의 다리 — 도로로 남긴다
                        g.SetFuel(x, y, LandFuelBeside(x, y));
                    }
                }
            }

            /// <summary>지운 강 칸을 채울 연료 — 같은 줄에서 가장 가까운 물 · 도로 아닌 칸의 연료.</summary>
            private FuelType LandFuelBeside(int x, int y)
            {
                for (int d = 1; d < w; d++)
                    foreach (int nx in new[] { x - d, x + d })
                    {
                        if (!g.InBounds(nx, y)) continue;
                        Cell c = g.cells[y * w + nx];
                        if (!c.isWater && c.fuel != null && c.fuel != road) return c.fuel;
                    }
                return yard;
            }

            /// <summary>물 칸을 만든다 — 산지 도로가 지나는 칸은 도로로 두고 다리로 표시한다(도로 아래가 물).</summary>
            private void MakeWater(int x, int y)
            {
                if (!g.InBounds(x, y)) return;
                int i = y * w + x;
                waterBefore[i] = true;
                if (g.IsRoad(x, y)) return;
                g.SetFuel(x, y, road);
                g.cells[i].isWater = true;
            }

            private void StampWaterV4(OsmTile downtown, float[] riverCenter, float[] riverHalf)
            {
                int t = tileSize;
                Vector2Int o = tileOrigin[0];
                // 조각 안의 물(네 조각 다 — 지금은 ①에만 있다).
                IReadOnlyList<OsmTile> tiles = OsmTiles.All;
                for (int k = 0; k < tiles.Count; k++)
                    for (int ly = 0; ly < t; ly++)
                        for (int lx = 0; lx < t; lx++)
                            if (tiles[k].Water[tiles[k].Index(lx, ly)]) MakeWater(tileOrigin[k].x + lx, tileOrigin[k].y + ly);

                // ① 동쪽 출구 → 세로 이음매 강(도시 아래 끝부터 출구 맨 위 줄까지). 출구 줄의 왼쪽 강변도로 칸도 물(그 위 도로 = 다리).
                int riverTop = int.MinValue;
                for (int ly = 0; ly < t; ly++)
                    if (downtown.Water[downtown.Index(t - 1, ly)]) { MakeWater(seamLeft, o.y + ly); riverTop = Mathf.Max(riverTop, o.y + ly); }
                int join = config.OsmRiverJoinCells;
                if (riverTop != int.MinValue)
                {
                    for (int y = area.yMin; y <= riverTop; y++)
                        for (int x = seamLeft + 1; x < seamRight; x++) MakeWater(x, y);
                    // 남쪽 — 이음매 강 아래 끝에서 게임 강 줄기로.
                    float from = (seamLeft + 1 + seamRight - 1) * .5f, fromHalf = (seamRight - seamLeft - 2) * .5f;
                    Channel(area.yMin - 1, -1, from, fromHalf, riverCenter, riverHalf, join);
                }
                // ① 북쪽 출구 → 도시 위에서 게임 강 줄기로.
                int nMin = int.MaxValue, nMax = int.MinValue;
                for (int lx = 0; lx < t; lx++)
                    if (downtown.Water[downtown.Index(lx, t - 1)]) { nMin = Mathf.Min(nMin, lx); nMax = Mathf.Max(nMax, lx); }
                if (nMin != int.MaxValue)
                    Channel(area.yMax, 1, o.x + (nMin + nMax) * .5f, (nMax - nMin) * .5f, riverCenter, riverHalf, join);
                // ① 서쪽 출구 → 지도 서쪽 끝까지 곧게.
                for (int ly = 0; ly < t; ly++)
                    if (downtown.Water[downtown.Index(0, ly)])
                        for (int x = 0; x < o.x; x++) MakeWater(x, o.y + ly);
            }

            /// <summary>도시 가장자리 줄 startY에서 step 쪽으로 join줄 — 출구 가운데 · 반폭에서 게임 강 줄기(join줄 뒤의 줄)로 부드럽게 옮겨 간다. 게임 강이 없으면 곧게 지도 끝까지.</summary>
            private void Channel(int startY, int step, float fromCenter, float fromHalf, float[] riverCenter, float[] riverHalf, int join)
            {
                int targetY = startY + step * join;
                bool hasRiver = targetY >= 0 && targetY < h && riverCenter[targetY] >= 0f;
                int previous = int.MinValue;
                for (int k = 0; ; k++)
                {
                    int y = startY + step * k;
                    if (y < 0 || y >= h) break;
                    if (hasRiver && k > join) break;
                    float f = hasRiver ? Mathf.SmoothStep(0f, 1f, k / (float)join) : 0f;
                    float c = hasRiver ? Mathf.Lerp(fromCenter, riverCenter[targetY], f) : fromCenter;
                    float hw = hasRiver ? Mathf.Lerp(fromHalf, riverHalf[targetY], f) : fromHalf;
                    int a = Mathf.RoundToInt(c - hw), b = Mathf.RoundToInt(c + hw);
                    int mid = Mathf.RoundToInt(c);
                    if (previous != int.MinValue) { a = Mathf.Min(a, previous); b = Mathf.Max(b, previous); }   // 굽어도 줄이 안 끊기게
                    previous = mid;
                    for (int x = a; x <= b; x++) MakeWater(x, y);
                }
            }

            /// <summary>
            /// v9 — 새 선로(본선 · 지선)의 자갈길이 닿는 도시 칸과 승강장 칸은 선로 칸(건물 · 주차장 · 길 채움 금지). 옛 OSM 철길은 더는 칸을 안 차지하고,
            /// 그 자리(<see cref="oldRailStripV9"/>)는 끊긴 길 잇기의 기준과 길가 채우기에만 쓴다.
            /// </summary>
            private void StampRailBedV9(IReadOnlyList<OsmTile> tiles)
            {
                var old = new List<Vector2[]>();
                for (int k = 0; k < tiles.Count; k++)
                    foreach (Vector2[] line in tiles[k].Tracks)
                    {
                        var moved = new Vector2[line.Length];
                        for (int i = 0; i < line.Length; i++) moved[i] = line[i] + tileOrigin[k];
                        old.Add(moved);
                    }
                railIndexV9 = new RailIndex(old);
                BuildRailRouteV9(tiles);
                routeIndexV9 = new RailIndex(routeTracks);
                float half = config.CityRailGravelWidthMeters * .5f / config.CellSizeMeters;
                oldRailStripV9 = new HashSet<int>();
                for (int y = area.yMin; y < area.yMax; y++)
                    for (int x = area.xMin; x < area.xMax; x++)
                    {
                        int i = y * w + x;
                        if (!g.InBounds(x, y) || Water(i)) continue;
                        if (routeIndexV9.CellTouches(x, y, half) || routeStation.Platform.Overlaps(new Rect(x, y, 1f, 1f)))
                        {
                            rail[i] = true; reserved[i] = true;
                            continue;
                        }
                        int t = TileAt(x, y, out int lx, out int ly);
                        if (railIndexV9.CellTouches(x, y, half) || (t >= 0 && tiles[t].Rail[tiles[t].Index(lx, ly)])) oldRailStripV9.Add(i);
                    }
            }

            private void StampRailV4(IReadOnlyList<OsmTile> tiles)
            {
                for (int k = 0; k < tiles.Count; k++)
                    for (int ly = 0; ly < tileSize; ly++)
                        for (int lx = 0; lx < tileSize; lx++)
                        {
                            if (!tiles[k].Rail[tiles[k].Index(lx, ly)]) continue;
                            int x = tileOrigin[k].x + lx, y = tileOrigin[k].y + ly, i = y * w + x;
                            if (Water(i)) continue;
                            rail[i] = true;
                            reserved[i] = true;
                        }
            }

            private void MarkOsmBuildingsV4(IReadOnlyList<OsmTile> tiles)
            {
                for (int k = 0; k < tiles.Count; k++)
                    foreach (OsmBuilding b in tiles[k].Buildings)
                    {
                        if (b.Cut) continue;
                        foreach (Vector2Int c in b.Cells) osmBuilt[(tileOrigin[k].y + c.y) * w + tileOrigin[k].x + c.x] = true;
                    }
            }

            // ── 도로 ───────────────────────────────────────────────

            private void StampOsmRoadsV4(IReadOnlyList<OsmTile> tiles)
            {
                for (int k = 0; k < tiles.Count; k++)
                    for (int r = 0; r < tiles[k].Roads.Count; r++)
                    {
                        (RoadClass roadClass, Vector2Int[] path) = tiles[k].Roads[r];
                        // v8(2026-12-19 3차) — 주차장에 딸린 service 길(주차장 다각형 안을 지나거나 주차장에서 끝나는 길)은 도로가 아니다.
                        // 도로로 찍으면 주차장 안 통로가 차선 · 횡단보도 · 둥근 막다른 끝을 가진 일반 도로로 그려졌다(사람 확인). 그 길이 공용 도로와 만나던 점은 진입로 자리 힌트(OsmTile.LotAccess)로 쓴다.
                        if (version >= 8 && tiles[k].RoadServesParking(r))
                        {
                            lotRoadLines[k]++;
                            lotRoadCells[k] += path.Length;
                            continue;
                        }
                        var line = new RoadLine { Class = roadClass };
                        foreach (Vector2Int c in path) Stamp(line, tileOrigin[k].x + c.x, tileOrigin[k].y + c.y);
                        if (line.Cells.Count > 0) lines.Add(line);
                    }
                // 세로 이음매의 강변도로 둘(도시 위아래 끝까지).
                foreach (int x in new[] { seamLeft, seamRight })
                {
                    var bank = new RoadLine { Class = RoadClass.Collector };
                    for (int y = area.yMin; y < area.yMax; y++) Stamp(bank, x, y);
                    lines.Add(bank);
                }
            }

            /// <summary>같은 축으로 이어진 칸의 묶음(시작 · 끝 포함).</summary>
            private static List<(int a, int b)> Runs(int from, int to, System.Func<int, bool> on)
            {
                var runs = new List<(int, int)>();
                int start = int.MinValue;
                for (int v = from; v <= to + 1; v++)
                {
                    bool hit = v <= to && on(v);
                    if (hit && start == int.MinValue) start = v;
                    if (!hit && start != int.MinValue) { runs.Add((start, v - 1)); start = int.MinValue; }
                }
                return runs;
            }

            /// <summary>
            /// 세로 이음매를 건너는 길 — 왼쪽 조각의 끊긴 길 끝과 오른쪽 조각의 끊긴 길 끝이 2줄 안에서 마주 보면 그 줄에 다리(물 위)를 놓는다.
            /// 그다음 건너는 길 사이가 <c>osmRiverCrossingMaxGapCells</c>보다 벌어진 곳마다 가운데 쯤(왼쪽 길 끝이 있으면 그 줄)에 하나 더.
            /// </summary>
            private int CrossRiverSeamV4()
            {
                List<(int a, int b)> left = Runs(area.yMin, area.yMax - 1, y => y != seamRow && ValidRoad(seamLeft - 1, y) && !IsBankOnly(seamLeft - 1, y));
                List<(int a, int b)> right = Runs(area.yMin, area.yMax - 1, y => y != seamRow && ValidRoad(seamRight + 1, y));
                var crossings = new List<int>();
                foreach ((int a, int b) l in left)
                {
                    int rl = (l.a + l.b) / 2;
                    foreach ((int a, int b) r in right)
                    {
                        int rr = (r.a + r.b) / 2;
                        if (Mathf.Abs(rr - rl) > 2 || crossings.Exists(c => Mathf.Abs(c - rl) <= 2)) continue;
                        crossings.Add(rl);
                        break;
                    }
                }
                int maxGap = config.OsmRiverCrossingMaxGapCells, lo = area.yMin, hi = area.yMax - 1;
                for (int guard = 0; guard < 64; guard++)
                {
                    crossings.Sort();
                    var points = new List<int> { lo - maxGap / 2 };
                    points.AddRange(crossings);
                    points.Add(hi + maxGap / 2);
                    int gapAt = -1;
                    for (int k = 0; k + 1 < points.Count; k++)
                        if (points[k + 1] - points[k] > maxGap) { gapAt = k; break; }
                    if (gapAt < 0) break;
                    int mid = Mathf.Clamp((points[gapAt] + points[gapAt + 1]) / 2, lo, hi), best = mid, bestDistance = int.MaxValue;
                    foreach ((int a, int b) l in left)
                    {
                        int rl = (l.a + l.b) / 2, d = Mathf.Abs(rl - mid);
                        if (rl > points[gapAt] + 2 && rl < points[gapAt + 1] - 2 && d < bestDistance && d <= maxGap / 4) { best = rl; bestDistance = d; }
                    }
                    if (best == seamRow) best = Mathf.Clamp(best + 1, lo, hi);
                    crossings.Add(best);
                }
                foreach (int y in crossings)
                {
                    byte c = (byte)Mathf.Max(cls[y * w + seamLeft - 1], cls[y * w + seamRight + 1]);
                    var line = new RoadLine { Class = c == (byte)RoadClass.Arterial ? RoadClass.Arterial : RoadClass.Collector };
                    // 줄은 양쪽 조각의 길 끝 칸까지 담는다 — 아스팔트 · 건널목은 줄을 따라 그린다(줄에 없는 이음은 그림에서 끊긴다).
                    int from = ValidRoad(seamLeft - 1, y) ? seamLeft - 1 : seamLeft, to = ValidRoad(seamRight + 1, y) ? seamRight + 1 : seamRight;
                    for (int x = from; x <= to; x++) Stamp(line, x, y);
                    lines.Add(line);
                }
                // 강변도로에 닿는 조각의 가로 길 끝(그 줄에 다리가 없는 곳)도 강변도로와 한 줄로 잇는다(T자).
                foreach ((int edge, int bank, int step) in new[] { (seamLeft - 1, seamLeft, -1), (seamRight + 1, seamRight, 1) })
                    for (int y = area.yMin; y < area.yMax; y++)
                    {
                        if (y == seamRow || crossings.Contains(y) || !ValidRoad(edge, y) || !ValidRoad(edge + step, y)) continue;
                        var tee = new RoadLine { Class = RoadClass.Collector };
                        Stamp(tee, edge, y);
                        Stamp(tee, bank, y);
                        lines.Add(tee);
                    }
                return crossings.Count;
            }

            /// <summary>왼쪽 조각 가장자리 칸이 강변도로와 나란히 붙은 세로 길의 일부일 뿐인가(위아래가 길이면 끊긴 길 끝이 아니다).</summary>
            private bool IsBankOnly(int x, int y) => ValidRoad(x, y + 1) && ValidRoad(x, y - 1) && !ValidRoad(x - 1, y);

            /// <summary>
            /// 가로 이음매(1줄) — 아래 조각 맨 윗줄 · 위 조각 맨 아랫줄의 끊긴 길 끝마다: 반대쪽 길 끝이 <c>osmSeamLinkMaxCells</c> 안이면 이음매 줄을 따라
            /// 서로 잇고, 없으면 이음매 줄을 따라 가장 가까운 길(이미 놓은 이음매 길 · 강변도로)까지 잇는다.
            /// </summary>
            private int LinkRowSeamV4(int xFrom, int xTo, int bankX)
            {
                int y = seamRow, links = 0, max = config.OsmSeamLinkMaxCells;
                List<(int a, int b)> below = Runs(xFrom, xTo, x => ValidRoad(x, y - 1));
                List<(int a, int b)> above = Runs(xFrom, xTo, x => ValidRoad(x, y + 1));
                bool Touches((int a, int b) run)
                {
                    for (int x = run.a; x <= run.b; x++) if (ValidRoad(x, y)) return true;
                    return false;
                }
                // 줄은 길 끝 칸(이음매 위 · 아래 줄)부터 담는다 — 아스팔트 · 건널목은 줄을 따라 그린다.
                void Link(int from, int fromSide, int to, int toSide, RoadClass roadClass)
                {
                    var line = new RoadLine { Class = roadClass };
                    if (fromSide != 0) Stamp(line, from, y + fromSide);
                    int step = to >= from ? 1 : -1;
                    for (int x = from; ; x += step) { Stamp(line, x, y); if (x == to) break; }
                    if (toSide != 0) Stamp(line, to, y + toSide);
                    lines.Add(line);
                    links++;
                }
                // 첫 바퀴 — 마주 보는 길 끝끼리.
                foreach ((List<(int a, int b)> mine, List<(int a, int b)> other, int side) in new[] { (below, above, -1), (above, below, 1) })
                    foreach ((int a, int b) run in mine)
                    {
                        if (Touches(run)) continue;
                        int bestGap = int.MaxValue;
                        (int a, int b) partner = default;
                        foreach ((int a, int b) o in other)
                        {
                            int gapCells = Mathf.Max(0, Mathf.Max(o.a - run.b, run.a - o.b));
                            if (gapCells < bestGap) { bestGap = gapCells; partner = o; }
                        }
                        if (bestGap > max) continue;
                        byte c = (byte)Mathf.Max(cls[(y + side) * w + run.a], cls[(y - side) * w + partner.a]);
                        RoadClass roadClass = c == (byte)RoadClass.Arterial ? RoadClass.Arterial : RoadClass.Collector;
                        int lo = Mathf.Max(run.a, partner.a), hi = Mathf.Min(run.b, partner.b);
                        if (lo <= hi) Link((lo + hi) / 2, side, (lo + hi) / 2, -side, roadClass);
                        else if (partner.a > run.b) Link(run.b, side, partner.a, -side, roadClass);
                        else Link(run.a, side, partner.b, -side, roadClass);
                    }
                // 둘째 바퀴 — 남은 길 끝은 이음매 줄을 따라 가장 가까운 길까지(강변도로가 늘 있다).
                foreach ((List<(int a, int b)> mine, int side) in new[] { (below, -1), (above, 1) })
                    foreach ((int a, int b) run in mine)
                    {
                        if (Touches(run)) continue;
                        int bestX = bankX, bestDistance = Mathf.Min(Mathf.Abs(bankX - run.a), Mathf.Abs(bankX - run.b));
                        for (int x = Mathf.Min(xFrom, bankX); x <= Mathf.Max(xTo, bankX); x++)
                        {
                            if (!ValidRoad(x, y)) continue;
                            int d = Mathf.Min(Mathf.Abs(x - run.a), Mathf.Abs(x - run.b));
                            if (d < bestDistance) { bestDistance = d; bestX = x; }
                        }
                        int start = Mathf.Abs(bestX - run.a) <= Mathf.Abs(bestX - run.b) ? run.a : run.b;
                        Link(start, side, bestX, 0, RoadClass.Collector);
                    }
                return links;
            }

            /// <summary>도시 밖 산지 도로가 도시 가장자리에 닿는 곳(여러 칸 폭이면 가운데 줄 하나) — 곧게 안으로 들어가 도시 길에 닿으면 잇는다.</summary>
            private int ContinueRuralRoadsV4()
            {
                int links = 0, max = config.OsmConnectMaxPathCells;
                void Try(Vector2Int outside, Vector2Int inward)
                {
                    var path = new List<Vector2Int>();
                    Vector2Int at = outside;
                    for (int k = 0; k < max; k++)
                    {
                        at += inward;
                        if (!InArea(at.x, at.y)) return;
                        int i = at.y * w + at.x;
                        if (IsCityRoad(i))
                        {
                            if (path.Count == 0) return;
                            var line = new RoadLine { Class = RoadClass.Collector };
                            line.Cells.Add(outside);   // 도시 밖 산지 도로 칸(도시 길로 바꾸지 않는다 — 줄에만 담아 아스팔트가 이어지게)
                            foreach (Vector2Int c in path) Stamp(line, c.x, c.y);
                            Stamp(line, at.x, at.y);
                            lines.Add(line);
                            links++;
                            return;
                        }
                        if (Water(i) || rail[i] || osmBuilt[i] || reserved[i]) return;
                        path.Add(at);
                    }
                }
                foreach ((int y, int dy) in new[] { (area.yMin - 1, 1), (area.yMax, -1) })
                    foreach ((int a, int b) run in Runs(area.xMin, area.xMax - 1, x => g.InBounds(x, y) && g.IsRoad(x, y)))
                        Try(new Vector2Int((run.a + run.b) / 2, y), new Vector2Int(0, dy));
                foreach ((int x, int dx) in new[] { (area.xMin - 1, 1), (area.xMax, -1) })
                    foreach ((int a, int b) run in Runs(area.yMin, area.yMax - 1, y => g.InBounds(x, y) && g.IsRoad(x, y)))
                        Try(new Vector2Int(x, (run.a + run.b) / 2), new Vector2Int(dx, 0));
                return links;
            }

            /// <summary>
            /// 도로가 하나로 이어지게 — 가장 큰 도로 덩어리가 본 도로망이다. 나머지 덩어리는 큰 것부터: OSM 건물 · 물 · 철도를 피해 <c>osmConnectMaxPathCells</c>칸 안의
            /// 길로 본 도로망에 닿으면 그 길을 놓고, 못 닿으면 덩어리를 지운다(섬 0).
            /// </summary>
            private void ConnectRoadsV4(OsmBuildStats stats)
            {
                int max = config.OsmConnectMaxPathCells;
                var label = new int[n];
                var queue = new Queue<int>();
                for (int round = 0; round < 1000; round++)
                {
                    List<List<int>> parts = RoadComponents(label, queue);
                    if (parts.Count <= 1) break;
                    int main = 0;
                    for (int k = 1; k < parts.Count; k++) if (parts[k].Count > parts[main].Count) main = k;
                    int pick = -1;
                    for (int k = 0; k < parts.Count; k++)
                        if (k != main && (pick < 0 || parts[k].Count > parts[pick].Count)) pick = k;
                    List<int> path = PathToMain(parts[pick], label, main, max, queue);
                    if (path != null)
                    {
                        var line = new RoadLine { Class = RoadClass.Collector };
                        foreach (int i in path) Stamp(line, i % w, i / w);
                        lines.Add(line);
                        stats.IslandsLinked++;
                        continue;
                    }
                    var gone = new HashSet<Vector2Int>();
                    foreach (int i in parts[pick]) { Vector2Int c = new(i % w, i / w); Unstamp(c); gone.Add(c); }
                    for (int k = lines.Count - 1; k >= 0; k--)
                    {
                        lines[k].Cells.RemoveAll(gone.Contains);
                        if (lines[k].Cells.Count == 0) lines.RemoveAt(k);
                    }
                    stats.IslandsRemoved++;
                    stats.IslandCellsRemoved += parts[pick].Count;
                }
            }

            private List<List<int>> RoadComponents(int[] label, Queue<int> queue)
            {
                var parts = new List<List<int>>();
                for (int i = 0; i < n; i++) label[i] = -1;
                for (int s = 0; s < n; s++)
                {
                    if (label[s] >= 0 || !IsCityRoad(s)) continue;
                    var members = new List<int>();
                    label[s] = parts.Count;
                    queue.Enqueue(s);
                    while (queue.Count > 0)
                    {
                        int i = queue.Dequeue();
                        members.Add(i);
                        int px = i % w, py = i / w;
                        foreach (Vector2Int d in Four)
                        {
                            int nx = px + d.x, ny = py + d.y;
                            if (!g.InBounds(nx, ny)) continue;
                            int j = ny * w + nx;
                            if (label[j] >= 0 || !IsCityRoad(j)) continue;
                            label[j] = parts.Count;
                            queue.Enqueue(j);
                        }
                    }
                    parts.Add(members);
                }
                return parts;
            }

            /// <summary>덩어리에서 본 도로망까지 빈 땅으로 가는 가장 짧은 길(양 끝의 기존 도로 칸 포함 · 없거나 너무 길면 null).</summary>
            private List<int> PathToMain(List<int> part, int[] label, int main, int max, Queue<int> queue)
            {
                var from = new Dictionary<int, int>();
                var depth = new Dictionary<int, int>();
                queue.Clear();
                foreach (int s in part) { from[s] = -1; depth[s] = 0; queue.Enqueue(s); }
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    int px = i % w, py = i / w;
                    foreach (Vector2Int d in Four)
                    {
                        int nx = px + d.x, ny = py + d.y;
                        if (!InArea(nx, ny)) continue;
                        int j = ny * w + nx;
                        if (from.ContainsKey(j)) continue;
                        if (label[j] == main)
                        {
                            var path = new List<int> { j };   // 줄은 본 도로망 칸 · 새 칸 · 덩어리 칸까지 담는다
                            int at = i;
                            for (; at >= 0 && label[at] != label[part[0]]; at = from[at]) path.Add(at);
                            if (at >= 0) path.Add(at);
                            path.Reverse();
                            queue.Clear();
                            return path;
                        }
                        if (depth[i] >= max || IsCityRoad(j) || Water(j) || rail[j] || osmBuilt[j] || reserved[j]) continue;
                        from[j] = i;
                        depth[j] = depth[i] + 1;
                        queue.Enqueue(j);
                    }
                }
                return null;
            }

            // ── 본부 · 헬기장 ───────────────────────────────────────

            /// <summary>본부 — 동서 도로 칸(좌우가 길 · 위아래는 아님 · 다리 아님) 중 북쪽 2×2 대지와 그 둘레가 빈 곳, 도시 가운데에 가깝고(첫째) OSM 건물을 덜 지우는 쪽(둘째 · 칸당 0.5칸 거리로 친다).</summary>
            private void ReserveHeadquartersV4()
            {
                Vector2 middle = area.center;
                float bestScore = float.MaxValue;
                Vector2Int best = default;
                for (int y = area.yMin + 1; y < area.yMax - 4; y++)
                    for (int x = area.xMin + 2; x < area.xMax - 3; x++)
                    {
                        int i = y * w + x;
                        if (!IsCityRoad(i) || bridge[i] || !IsCityRoad(i - 1) || !IsCityRoad(i + 1) || IsCityRoad(i + w) || IsCityRoad(i - w)) continue;
                        int lost = 0;
                        bool free = true;
                        for (int ly = y + 1; ly <= y + 3 && free; ly++)
                            for (int lx = x - 1; lx <= x + 2; lx++)
                            {
                                int j = ly * w + lx;
                                if (!InArea(lx, ly) || cls[j] != 0 || Water(j) || reserved[j]) { free = false; break; }
                                if (osmBuilt[j]) lost++;
                            }
                        if (!free) continue;
                        float score = Vector2.Distance(new Vector2(x + .5f, y + .5f), middle) + .5f * lost;
                        if (score < bestScore) { bestScore = score; best = new Vector2Int(x, y); }
                    }
                if (bestScore == float.MaxValue)
                {
                    Debug.LogError("[도시 v4] 본부 자리를 못 찾았다 — 가운데에서 가장 가까운 도로 칸으로 둔다.");
                    for (int i = 0; i < n; i++)
                        if (IsCityRoad(i))
                        {
                            float s = Vector2.Distance(new Vector2(i % w + .5f, i / w + .5f), middle);
                            if (s < bestScore) { bestScore = s; best = new Vector2Int(i % w, i / w); }
                        }
                }
                headquarters = best;
                headquartersLot = new RectInt(best.x, best.y + 1, 2, 2);
                for (int y = best.y + 1; y <= best.y + 3; y++)
                    for (int x = best.x - 1; x <= best.x + 2; x++)
                        if (g.InBounds(x, y) && cls[y * w + x] == 0) reserved[y * w + x] = true;
            }

            /// <summary>헬기장 목표 — v1 · v2와 같은 세 방향, 도시 사각 바깥 8칸(헬기장은 숲 쪽 평지에 선다 · 실제 도시 건물을 안 지운다).</summary>
            private void AnchorHelipadsV4()
            {
                Vector2 c = area.center;
                foreach (Vector2 anchor in new[] { new Vector2(.23f, .68f), new Vector2(.52f, .27f), new Vector2(.77f, .44f) })
                {
                    Vector2 direction = (new Vector2(w * anchor.x, h * anchor.y) - c).normalized;
                    float tx = Mathf.Abs(direction.x) > 1e-4f ? area.width * .5f / Mathf.Abs(direction.x) : float.MaxValue;
                    float ty = Mathf.Abs(direction.y) > 1e-4f ? area.height * .5f / Mathf.Abs(direction.y) : float.MaxValue;
                    Vector2 p = c + direction * (Mathf.Min(tx, ty) + 8f);
                    helipadAnchors.Add(new Vector2(Mathf.Clamp(p.x, 6f, w - 6f), Mathf.Clamp(p.y, 6f, h - 6f)));
                }
            }

            // ── 구역 · 차고 ─────────────────────────────────────────

            /// <summary>구역 = 조각 성격 + OSM 토지 이용(① 도심 · ② ④ 주거 · ③ 공업이 바탕, 녹지는 공원). 이음매 칸은 가까운 조각을 따르고 강 이음매는 공원.</summary>
            private void AssignZonesV4(IReadOnlyList<OsmTile> tiles)
            {
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        zone[y * w + x] = (byte)(InArea(x, y) ? ZoneV4(tiles, x, y) : CityZone.Forest);
                kinds = new BlockKind[blocks.Count];
                var count = new int[6];
                for (int b = 0; b < blocks.Count; b++)
                {
                    System.Array.Clear(count, 0, count.Length);
                    foreach (int i in blocks[b]) count[zone[i]]++;
                    int top = 1;
                    for (int z = 1; z < count.Length; z++) if (count[z] > count[top]) top = z;
                    kinds[b] = (CityZone)top switch
                    {
                        CityZone.Downtown => BlockKind.Downtown,
                        CityZone.Commercial => BlockKind.Commercial,
                        CityZone.Industrial => BlockKind.Industrial,
                        CityZone.Park => BlockKind.Park,
                        _ => BlockKind.Residential,
                    };
                }
            }

            private CityZone ZoneV4(IReadOnlyList<OsmTile> tiles, int x, int y)
            {
                if (x >= seamLeft && x <= seamRight) return CityZone.Park;
                int qx = x, qy = y == seamRow ? y - 1 : y;
                int k = TileAt(qx, qy, out int lx, out int ly);
                if (k < 0) return CityZone.Residential;
                char use = tiles[k].LanduseAt(lx, ly);
                return k switch
                {
                    0 => use == 'g' ? CityZone.Park : use == 'i' ? CityZone.Industrial : use == 'r' ? CityZone.Residential : CityZone.Downtown,
                    2 => use == 'g' ? CityZone.Park : use == 'r' ? CityZone.Residential : use == 'c' ? CityZone.Commercial : CityZone.Industrial,
                    _ => use == 'g' ? CityZone.Park : use == 'c' ? CityZone.Commercial : use == 'i' ? CityZone.Industrial : CityZone.Residential,
                };
            }

            /// <summary>
            /// 차고 후보 자리(v4) — 북쪽 3×2가 도시 사각 안 · 가장자리에서 2칸 넘게 안쪽 · (첫 고르기에서는) OSM 건물이 없는 곳. ① 도심 조각이 도시의 4분의 1이라
            /// v2 · v3의 「차고는 도심 밖」 규칙은 v4에서 안 쓴다(쓰면 도심 먼 구석이 소방서에서 멀어진다).
            /// </summary>
            private bool GarageLotOkV4(int x, int y)
            {
                var lot = new RectInt(x - 1, y + 1, 3, 2);
                if (lot.xMin < area.xMin + 2 || lot.yMin < area.yMin + 2 || lot.xMax > area.xMax - 2 || lot.yMax > area.yMax - 2) return false;
                if (!garageAvoidOsm) return true;
                foreach (Vector2Int c in lot.allPositionsWithin) if (osmBuilt[c.y * w + c.x]) return false;
                return true;
            }

            /// <summary>
            /// 차고 후보 — v2와 같은 욕심쟁이 k-중심 고르기를 두 번(① OSM 건물이 없는 자리만 ② 건물 자리도) 하고, 후보 수가 차고 가장 먼 건물 앞 도로까지의
            /// 도로 거리가 짧은 쪽을 쓴다. ②를 쓰면 그 자리의 OSM 건물은 안 짓는다.
            /// </summary>
            private void ChooseGaragesV4(OsmBuildStats stats)
            {
                var fronts = new List<int>();
                var seen = new HashSet<int>();
                foreach (List<int> block in blocks)
                    foreach (int i in block)
                        if (Frontage(i, out Vector2Int facing) && seen.Add((i / w + facing.y) * w + i % w + facing.x)) fronts.Add((i / w + facing.y) * w + i % w + facing.x);
                fronts.Sort();
                var tried = new List<(List<Vector2Int> entrances, int cover)>();
                foreach (bool avoid in new[] { true, false })
                {
                    garageAvoidOsm = avoid;
                    ChooseGarages();
                    tried.Add((new List<Vector2Int>(garageEntrances), MaxCover(garageEntrances, fronts)));
                    foreach (Vector2Int e in garageEntrances)
                        foreach (Vector2Int c in new RectInt(e.x - 1, e.y + 1, 3, 2).allPositionsWithin) reserved[c.y * w + c.x] = false;
                    garageEntrances.Clear();
                }
                int pick = tried[0].entrances.Count > tried[1].entrances.Count ||
                    (tried[0].entrances.Count == tried[1].entrances.Count && tried[0].cover <= tried[1].cover) ? 0 : 1;
                stats.GaragesOnOsmLand = pick == 1;
                stats.GarageCoverCells = tried[pick].cover;
                foreach (Vector2Int e in tried[pick].entrances)
                {
                    garageEntrances.Add(e);
                    foreach (Vector2Int c in new RectInt(e.x - 1, e.y + 1, 3, 2).allPositionsWithin) reserved[c.y * w + c.x] = true;
                }
            }

            // ── 건물 ───────────────────────────────────────────────

            /// <summary>
            /// OSM 건물 — 큰 것부터. 바닥 = 건물 칸 안에서 비어 있는 가장 큰 직사각형(같은 블록). 도로에 맞닿으면 그 쪽이 정면, 아니면 도로 쪽 한 칸이 비어 있고
            /// 그 너머가 도로일 때 그 한 칸을 앞마당으로 대지에 넣어 도로에 붙인다. 둘 다 아니면 짓지 않는다(길 없는 건물 0). 조각 경계에 잘린 건물은 짓지 않는다.
            /// </summary>
            private void PlaceOsmBuildingsV4(IReadOnlyList<OsmTile> tiles, OsmBuildStats stats)
            {
                var order = new List<(int tile, int index)>();
                stats.Tile = new OsmTileStats[tiles.Count];
                for (int k = 0; k < tiles.Count; k++)
                {
                    stats.Tile[k] = new OsmTileStats { Origin = tileOrigin[k], Size = tileSize };
                    for (int b = 0; b < tiles[k].Buildings.Count; b++)
                    {
                        stats.OsmBuildings++;
                        stats.Tile[k].Osm++;
                        if (tiles[k].Buildings[b].Cut) { stats.DroppedCut++; stats.Tile[k].Drop(OsmDrop.Seam); continue; }
                        order.Add((k, b));
                    }
                }
                order.Sort((p, q) =>
                {
                    int a = tiles[q.tile].Buildings[q.index].AreaSquareMeters.CompareTo(tiles[p.tile].Buildings[p.index].AreaSquareMeters);
                    return a != 0 ? a : p.tile != q.tile ? p.tile.CompareTo(q.tile) : p.index.CompareTo(q.index);
                });
                Vector4 heights = config.OsmDefaultHeightMeters;
                foreach ((int k, int index) in order)
                {
                    OsmBuilding source = tiles[k].Buildings[index];
                    Vector2Int o = tileOrigin[k];
                    var mine = new HashSet<int>();
                    var perBlock = new Dictionary<int, int>();
                    bool overlap = false;
                    foreach (Vector2Int c in source.Cells)
                    {
                        int x = o.x + c.x, y = o.y + c.y, i = y * w + x;
                        if (InArea(x, y) && occupied[i]) overlap = true;
                        if (!InArea(x, y) || blockId[i] < 0 || occupied[i] || reserved[i]) continue;
                        mine.Add(i);
                        perBlock[blockId[i]] = perBlock.TryGetValue(blockId[i], out int v) ? v + 1 : 1;
                    }
                    stats.Tile[k].OsmCells += source.Cells.Length;
                    int block = -1, most = 0;
                    foreach (var e in perBlock) if (e.Value > most || (e.Value == most && e.Key < block)) { block = e.Key; most = e.Value; }
                    if (block < 0) { stats.DroppedNoLand++; stats.Tile[k].Drop(overlap ? OsmDrop.OnePerCell : OsmDrop.Other); continue; }
                    RectInt rect = LargestRect(mine, block);
                    if (rect.width <= 0) { stats.DroppedNoLand++; stats.Tile[k].Drop(overlap ? OsmDrop.OnePerCell : OsmDrop.Other); continue; }
                    if (!FacingV4(rect, out Vector2Int facing))
                    {
                        if (!ExtendToRoadV4(ref rect, block, out facing)) { stats.DroppedNoRoad++; stats.Tile[k].Drop(OsmDrop.RoadAccess); continue; }
                        stats.FrontYards++;
                    }
                    stats.Tile[k].Placed++;
                    int inside = 0;
                    foreach (Vector2Int c in rect.allPositionsWithin) if (mine.Contains(c.y * w + c.x)) inside++;
                    stats.Tile[k].PlacedCells += inside;
                    BuildingType type = ClassifyV4(source, rect, heights, out bool knownHeight);
                    if (knownHeight) stats.WithHeight++;
                    foreach (Vector2Int c in rect.allPositionsWithin)
                    {
                        int j = c.y * w + c.x;
                        occupied[j] = true;
                        g.cells[j].fuel = building;
                        g.cells[j].fuelAmount = building.FuelAmount;
                    }
                    buildings.Add(new BuildingPlan(rect, BuildingTypes.HeightOf(type), type, facing));
                }
                stats.Placed = buildings.Count;
            }

            /// <summary>칸 모음 안에서 (같은 블록) 칸 수가 가장 많은 직사각형 — 높이 막대 방식.</summary>
            private RectInt LargestRect(HashSet<int> cellsIn, int block)
            {
                int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
                foreach (int i in cellsIn) { int x = i % w, y = i / w; x0 = Mathf.Min(x0, x); y0 = Mathf.Min(y0, y); x1 = Mathf.Max(x1, x); y1 = Mathf.Max(y1, y); }
                if (x0 == int.MaxValue) return default;
                int bw = x1 - x0 + 1;
                var heights = new int[bw];
                RectInt best = default;
                int bestArea = 0;
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        int i = y * w + x;
                        heights[x - x0] = cellsIn.Contains(i) && blockId[i] == block ? heights[x - x0] + 1 : 0;
                    }
                    for (int a = 0; a < bw; a++)
                    {
                        int minH = int.MaxValue;
                        for (int b = a; b < bw && heights[b] > 0; b++)
                        {
                            minH = Mathf.Min(minH, heights[b]);
                            int ar = minH * (b - a + 1);
                            if (ar > bestArea) { bestArea = ar; best = new RectInt(x0 + a, y - minH + 1, b - a + 1, minH); }
                        }
                    }
                }
                return best;
            }

            /// <summary>바닥 사각의 네 변 바로 밖 — 도시 길(다리 아님)이 있는 변 중 길 등급이 가장 높은 · 길 칸이 많은 변이 정면.</summary>
            private bool FacingV4(RectInt r, out Vector2Int facing)
            {
                facing = default;
                int bestRank = 0, bestCount = 0;
                foreach (Vector2Int d in Four)
                {
                    int rank = 0, count = 0;
                    foreach (Vector2Int c in SideCells(r, d, 1))
                    {
                        if (!ValidRoad(c.x, c.y)) continue;
                        count++;
                        rank = Mathf.Max(rank, Rank(cls[c.y * w + c.x]));
                    }
                    if (count == 0 || rank < bestRank || (rank == bestRank && count <= bestCount)) continue;
                    bestRank = rank;
                    bestCount = count;
                    facing = d;
                }
                return bestRank > 0;
            }

            /// <summary>도로 쪽 한 칸(같은 블록 · 빈 칸)을 대지에 넣으면 길에 맞닿는 변이 있나 — 있으면 그 변으로 사각을 한 칸 늘린다.</summary>
            private bool ExtendToRoadV4(ref RectInt r, int block, out Vector2Int facing)
            {
                facing = default;
                int bestRank = 0, bestCount = 0;
                foreach (Vector2Int d in Four)
                {
                    bool free = true;
                    foreach (Vector2Int c in SideCells(r, d, 1))
                    {
                        int j = c.y * w + c.x;
                        if (!g.InBounds(c.x, c.y) || blockId[j] != block || occupied[j] || reserved[j]) { free = false; break; }
                    }
                    if (!free) continue;
                    int rank = 0, count = 0;
                    foreach (Vector2Int c in SideCells(r, d, 2))
                    {
                        if (!ValidRoad(c.x, c.y)) continue;
                        count++;
                        rank = Mathf.Max(rank, Rank(cls[c.y * w + c.x]));
                    }
                    if (count == 0 || rank < bestRank || (rank == bestRank && count <= bestCount)) continue;
                    bestRank = rank;
                    bestCount = count;
                    facing = d;
                }
                if (bestRank == 0) return false;
                if (facing.x > 0) r.width++;
                else if (facing.x < 0) { r.x--; r.width++; }
                else if (facing.y > 0) r.height++;
                else { r.y--; r.height++; }
                return true;
            }

            /// <summary>사각 r의 d 쪽 변에서 distance칸 밖의 줄.</summary>
            private static IEnumerable<Vector2Int> SideCells(RectInt r, Vector2Int d, int distance)
            {
                if (d.y != 0)
                {
                    int y = d.y > 0 ? r.yMax - 1 + distance : r.yMin - distance;
                    for (int x = r.xMin; x < r.xMax; x++) yield return new Vector2Int(x, y);
                }
                else
                {
                    int x = d.x > 0 ? r.xMax - 1 + distance : r.xMin - distance;
                    for (int y = r.yMin; y < r.yMax; y++) yield return new Vector2Int(x, y);
                }
            }

            /// <summary>
            /// 건물 종류 — OSM 건물 값(주거 · 상업 · 공업, 모르면 구역)과 높이(height → 층수 × 3m → 구역 기본값)로 기존 Meshy 모델 중 높이가 가까운 것을 고른다.
            /// 초고층(<c>osmSuperTallMinMeters</c> 이상)은 지금 규칙 그대로(불이 안 난다).
            /// </summary>
            private BuildingType ClassifyV4(OsmBuilding source, RectInt rect, Vector4 defaults, out bool knownHeight) =>
                ClassifyV4(source, rect, defaults, out knownHeight, out _, out _);

            /// <summary><see cref="ClassifyV4(OsmBuilding, RectInt, Vector4, out bool)"/> + 실제 높이(m) · 돌출 건물 색 묶음(그리기 전용 · 2026-12-18).</summary>
            private BuildingType ClassifyV4(OsmBuilding source, RectInt rect, Vector4 defaults, out bool knownHeight, out float heightMeters, out ExtrudeStyle style)
            {
                BuildingType type = ClassifyV4Type(source, rect, defaults, out knownHeight, out heightMeters, out int family);
                style = type is BuildingType.SkyscraperGlass or BuildingType.SkyscraperMixed ? ExtrudeStyle.SuperTall
                    : family == 2 ? ExtrudeStyle.Industrial : family == 0 ? ExtrudeStyle.Apartment : ExtrudeStyle.Commercial;
                return type;
            }

            private BuildingType ClassifyV4Type(OsmBuilding source, RectInt rect, Vector4 defaults, out bool knownHeight, out float height, out int family)
            {
                family = source.Kind switch
                {
                    "house" or "detached" or "residential" or "apartments" or "terrace" or "semidetached_house" or "bungalow" or "dormitory" or "cabin" or "duplex" => 0,
                    "commercial" or "retail" or "office" or "hotel" or "supermarket" or "civic" or "public" or "government" or "school" or "university" or "college" or
                        "hospital" or "church" or "kindergarten" or "train_station" or "transportation" or "fire_station" or "cathedral" or "chapel" or "mosque" or
                        "synagogue" or "temple" or "stadium" or "sports_hall" or "parking" => 1,
                    "industrial" or "warehouse" or "manufacture" or "factory" or "storage_tank" or "hangar" or "service" => 2,
                    _ => (CityZone)zone[(rect.y + rect.height / 2) * w + rect.x + rect.width / 2] switch
                    {
                        CityZone.Downtown or CityZone.Commercial => 1,
                        CityZone.Industrial => 2,
                        CityZone.Park => 3,
                        _ => 0,
                    },
                };
                knownHeight = source.Height >= 0f;
                height = knownHeight ? source.Height : family switch { 0 => defaults.x, 1 => defaults.y, 2 => defaults.z, _ => defaults.w };
                Vector4 t = config.OsmHeightThresholdsMeters;
                float superTall = config.OsmSuperTallMinMeters;
                if (family == 1)
                    return height >= superTall ? BuildingType.SkyscraperGlass : height >= t.w ? BuildingType.Midrise : height >= t.z ? BuildingType.Office :
                        height >= t.y ? BuildingType.ShopMid : BuildingType.ShopLow;
                if (family == 2)
                    return source.AreaSquareMeters >= config.OsmIndustrialMinAreaSquareMeters ? (height >= t.y ? BuildingType.Factory : BuildingType.Warehouse) : BuildingType.ShopLow;
                return height >= superTall ? BuildingType.SkyscraperMixed : height >= t.z ? BuildingType.Apartment : height >= t.y ? BuildingType.Villa :
                    height >= t.x ? (source.AreaSquareMeters >= config.OsmTownhouseMinAreaSquareMeters ? BuildingType.Townhouse : BuildingType.House2) : BuildingType.House;
            }

            /// <summary>v4 건물의 정면 앞 도로 칸 — 정면 변 바로 밖의 길 칸 중 변 가운데에 가장 가까운 것.</summary>
            private Vector2Int FrontRoadV4(BuildingPlan plan)
            {
                Vector2 middle = plan.Footprint.center;
                Vector2Int best = new(-1, -1);
                float bestDistance = float.MaxValue;
                foreach (Vector2Int c in SideCells(plan.Footprint, plan.Facing, 1))
                {
                    if (!ValidRoad(c.x, c.y)) continue;
                    float d = (new Vector2(c.x + .5f, c.y + .5f) - middle).sqrMagnitude;
                    if (d < bestDistance) { bestDistance = d; best = c; }
                }
                return best;
            }
        }
    }

    /// <summary>OSM 건물을 못 지은 이유(검사 · 보고용 · 2026-12-18 빈 땅 원인 표).</summary>
    public enum OsmDrop { RoadAccess = 0, OnePerCell = 1, Seam = 2, NoModel = 3, Other = 4, Walkway = 5 }

    /// <summary>조각 하나의 건물 수치 — OSM 외곽선 수 · 지은 수 · 못 지은 이유별 · 칸 수.</summary>
    public sealed class OsmTileStats
    {
        public Vector2Int Origin;
        public int Size, Osm, Placed, OsmCells, PlacedCells, MultiModel, SharedCell;
        /// <summary>생성기 v6 — 도로 위로 떨어진 건물을 옮겨 살린 수 · 빈 블록에 생성기 규칙으로 채운 건물 수.</summary>
        public int Moved, Filled;
        /// <summary>생성기 v6 주차장 — OSM 주차장 외곽선 수 · 판을 깐 수 · 주차칸이 하나도 안 들어가 뺀 수 · 주차칸 · 세운 차.</summary>
        public int ParkingOsm, ParkingLots, ParkingDropped, ParkingStalls, ParkedCars, ParkingPlateOnly, ParkingNoLand, ParkingTooThin;
        /// <summary>생성기 v7 — 주차 타워가 된 평지 주차장 수(판을 안 깐다).</summary>
        public int ParkingTowers;
        /// <summary>생성기 v8 — 곧은 변 판을 못 짠 수(외곽선 안에 주차칸 두 줄 + 가로 통로가 안 들어감) · 판은 짰지만 진입로를 못 낸 수.</summary>
        public int ParkingNoPlate, ParkingNoRamp;
        /// <summary>생성기 v8 6단계 — 다시 시도해 살린 주차장 · 못 내 채움 건물이 들어선 곳 · 풀밭으로 남은 곳.</summary>
        public int ParkingRevived, ParkingFilled, ParkingGrass, ParkingSliver;
        public readonly int[] Dropped = new int[6];
        public void Drop(OsmDrop why) => Dropped[(int)why]++;
    }

    /// <summary>생성기 v4 한 번의 수치(검사 · 보고용).</summary>
    public sealed class OsmBuildStats
    {
        /// <summary>조각별(차례 = <see cref="OsmTileData.Ids"/>).</summary>
        public OsmTileStats[] Tile = System.Array.Empty<OsmTileStats>();
        /// <summary>생성기 v6 — 블록마다 채움 수치(차례 = 블록 번호).</summary>
        public readonly System.Collections.Generic.List<BlockFillInfo> Blocks = new();
        public int OsmBuildings, DroppedCut, DroppedNoLand, DroppedNoRoad, FrontYards, Placed, WithHeight;
        public int Bridges, SeamLinks, RuralLinks, IslandsLinked, IslandsRemoved, IslandCellsRemoved;
        /// <summary>생성기 v9 — 철길 앞에서 끊긴 길을 이은 수 · 자갈길에서 물린 끝 칸 수 · 철길 옆에 남은 막다른 끝 수.</summary>
        public int RailCrossingJoins, RailTrimmed, RailDeadEnds;
        /// <summary>생성기 v9 — 이은 자리(끊긴 끝 칸 → 붙인 칸)와 남은 막다른 끝 칸(검사 · 캡처 자리).</summary>
        public readonly System.Collections.Generic.List<(UnityEngine.Vector2Int From, UnityEngine.Vector2Int To)> RailJoinCells = new();
        public readonly System.Collections.Generic.List<UnityEngine.Vector2Int> RailDeadEndCells = new();
        /// <summary>생성기 v8 — 도로로 안 만든 주차장 service 길(조각별 줄 수 · 그 줄들의 칸 수 — 다른 길과 겹치는 칸 포함).</summary>
        public int[] LotRoadLines = System.Array.Empty<int>(), LotRoadCells = System.Array.Empty<int>();
        /// <summary>생성기 v8 — 주차장이 못 된 OSM 주차장(조각 · 번호 · 이유 0 판 못 짬 · 1 차도 없음 · 2 막힘 · 3 직각 아님 · 4 휘어진 구간 · 5 교차로 · 외곽선 넓이 ㎡ · 가운데).</summary>
        public readonly System.Collections.Generic.List<(int Tile, int Index, int Why, float AreaSquareMeters, UnityEngine.Vector2 Centre)> LotFailures = new();
        public static readonly string[] LotFailureNames = { "판 못 짬(주차칸 두 줄 + 가로 통로가 안 들어감)", "닿을 차도 없음", "막힘(건물 · 보행로 · 다른 주차장 · 물)", "직각 아님", "휘어진 구간", "교차로 가까움" };
        public bool GaragesOnOsmLand;
        public int GarageCoverCells;

        /// <summary>마지막으로 만든 v4 도시의 수치(검사 · 보고용 — 시뮬은 안 쓴다).</summary>
        public static OsmBuildStats Last { get; internal set; }

        public override string ToString() =>
            $"OSM 건물 {OsmBuildings} → 지음 {Placed}(높이 정보 {WithHeight}) · 뺌: 조각 경계 {DroppedCut} · 자리 없음 {DroppedNoLand} · 길 없음 {DroppedNoRoad} · " +
            $"앞마당 붙임 {FrontYards} | 이음매 다리 {Bridges} · 가로 이음매 연결 {SeamLinks} · 산지 도로 연결 {RuralLinks} · 도로 섬 이음 {IslandsLinked} · 섬 지움 {IslandsRemoved}({IslandCellsRemoved}칸)" +
            $" | 차고 후보 최대 도로 거리 {GarageCoverCells}칸" + (GaragesOnOsmLand ? "(OSM 건물 자리도 쓴 쪽)" : "(OSM 건물 없는 자리만)") +
            (LotRoadLines.Length > 0 && LotRoadLines[0] + LotRoadLines[1] + LotRoadLines[2] + LotRoadLines[3] > 0
                ? $" | 도로로 안 만든 주차장 service 길 {LotRoadLines[0] + LotRoadLines[1] + LotRoadLines[2] + LotRoadLines[3]}줄(① {LotRoadLines[0]} · ② {LotRoadLines[1]} · ③ {LotRoadLines[2]} · ④ {LotRoadLines[3]} · 칸 {LotRoadCells[0] + LotRoadCells[1] + LotRoadCells[2] + LotRoadCells[3]})" : "");
    }
}
