using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 생성기 v8(2026-12-19 3차 — 사람 확인 「도로 옆 네모난 회색 포장 · 주차장 진입로 · 입구」) — v7 위에 얹는 것:
    ///   · 보도는 차도 옆 정해진 폭(<c>citySidewalkWidthMeters</c> 3m)의 띠만. 띠는 둥글린 아스팔트 가장자리를 따라가므로 교차로 모서리도 둥글다(<see cref="RoadField"/>).
    ///     회색 네모의 세 겹 — ① 도로 칸(20m) 전체의 보도 바닥 텍셀 ② 길 가운데에서 10m까지 가던 넓은 보도 메시 ③ 상가 · 공업 건물 칸 전체의 포장 — 을 걷어 낸다:
    ///     ①은 그리기가 풀 바닥으로 바꿔 칠하고(땅 종류 Sidewalk = 「도로 칸」이라는 뜻은 시뮬에 그대로 둔다 — 읽는 곳이 많다) ②는 띠 폭, ③은 여기 <see cref="PaintGroundV8"/>.
    ///   · 포장으로 남는 것 = 보행로 · 진입로 · 주차장 판(전부 메시) + 광장(OSM 보행 구역 외곽선대로) + 소방서 대지 · 철도.
    /// v7 이하 도시는 그대로다(띠 폭 0 = 옛 규칙).
    /// </summary>
    public partial class FireGrid
    {
        private sealed partial class CityV2Builder
        {
            /// <summary>보도 띠 폭(m) — v8만. v7 이하는 0(옛 규칙: 길 가운데에서 10m까지).</summary>
            private float SidewalkMetersV8 => version >= 8 ? config.CitySidewalkWidthMeters : 0f;

            private List<Vector2[]> plazaRings = new();
            /// <summary>도로로 안 만든 주차장 service 길(조각별 · v8만 센다).</summary>
            private readonly int[] lotRoadLines = new int[4], lotRoadCells = new int[4];
            /// <summary>v8 — 주차장 판(풀 가장자리 포함)이 걸친 칸. 채움 건물이 못 들어온다.</summary>
            private bool[] lotCell;
            /// <summary>칸 가운데가 광장 안인 칸 — 채움 건물을 안 세운다(v8만 · 그 밖은 null).</summary>
            private bool[] plazaCell;

            /// <summary>OSM 광장 외곽선(조각 좌표 → 격자 좌표) · 광장 칸.</summary>
            private void MarkPlazasV8(IReadOnlyList<OsmTile> tiles)
            {
                plazaCell = new bool[n];
                stripsInCell = new List<int>[n];
                lotCell = new bool[n];
                for (int k = 0; k < tiles.Count; k++)
                    foreach (Vector2[] ring in tiles[k].Plazas)
                    {
                        if (ring == null || ring.Length < 3) continue;
                        var outline = new Vector2[ring.Length];
                        Vector2 lo = ring[0] + tileOrigin[k], hi = lo;
                        for (int p = 0; p < ring.Length; p++)
                        {
                            outline[p] = ring[p] + tileOrigin[k];
                            lo = Vector2.Min(lo, outline[p]);
                            hi = Vector2.Max(hi, outline[p]);
                        }
                        plazaRings.Add(outline);
                        for (int y = Mathf.Max(0, Mathf.FloorToInt(lo.y)); y <= Mathf.Min(h - 1, Mathf.FloorToInt(hi.y)); y++)
                            for (int x = Mathf.Max(0, Mathf.FloorToInt(lo.x)); x <= Mathf.Min(w - 1, Mathf.FloorToInt(hi.x)); x++)
                                if (Inside(outline, new Vector2(x + .5f, y + .5f))) plazaCell[y * w + x] = true;
                    }
            }

            private static bool Inside(Vector2[] ring, Vector2 p)
            {
                bool inside = false;
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    Vector2 a = ring[i], b = ring[j];
                    if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
                }
                return inside;
            }

            // ── 주차장 판 · 진입로(3단계) ─────────────────────────────

            /// <summary>보행로 · 진입로 띠(시작 · 방향 · 반폭 · 길이 m) — 칸 단위 예약(walkReserved)과 같은 것을 정확한 사각형으로도 적어 둔다(주차장 판이 띠만 비키고 칸은 쓰게).</summary>
            private readonly List<(Vector2 Start, Vector2 Normal, float Half, float Length)> strips = new();
            private List<int>[] stripsInCell;
            private readonly List<ParkingLot> lotsV8 = new();
            /// <summary>진입로를 못 내(또는 판을 못 짜) 주차장이 안 된 OSM 주차장.</summary>
            private readonly HashSet<(int Tile, int Index)> failedLots = new();

            private bool InStrip(Vector2 p)
            {
                int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                if (!g.InBounds(x, y)) return false;
                List<int> bin = stripsInCell[y * w + x];
                if (bin == null) return false;
                float cell = config.CellSizeMeters;
                foreach (int k in bin)
                {
                    var s = strips[k];
                    Vector2 rel = (p - s.Start) * cell;
                    float along = Vector2.Dot(rel, s.Normal);
                    if (along < -.5f || along > s.Length + .5f) continue;
                    if (Mathf.Abs(Vector2.Dot(rel, new Vector2(-s.Normal.y, s.Normal.x))) <= s.Half) return true;
                }
                return false;
            }

            private bool OnPlannedLot(Vector2 p, float marginMeters)
            {
                foreach (ParkingLot lot in lotsV8)
                {
                    Vector2 s = (p - lot.Origin) / lot.StepGrid;
                    int i = Mathf.FloorToInt(s.x), j = Mathf.FloorToInt(s.y);
                    if (i < 0 || j < 0 || i >= lot.Width || j >= lot.Height) continue;
                    if (lot.Distance[j * lot.Width + i] > -marginMeters) return true;
                }
                return false;
            }

            /// <summary>주차장 판을 깔 수 있는 점 — 블록 안 · 건물 · 소방서 대지 · 철도 · 물 · 도로 칸 · 광장 · 보행로 띠 · 다른 주차장 판이 아니다.</summary>
            private bool LotFreeV8(Vector2 p)
            {
                int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                if (!InArea(x, y)) return false;
                int i = y * w + x;
                if (blockId[i] < 0 || occupied[i] || reserved[i] || rail[i] || Water(i) || IsCityRoad(i) || plazaCell[i]) return false;
                return !InStrip(p) && !OnPlannedLot(p, 1f);
            }

            /// <summary>진입로가 지나면 안 되는 점 — 도시 밖 · 물 · 철도 · 소방서 대지 · 건물 칸 · 보행로 띠 · 다른 주차장(판 · 아직 안 짠 OSM 외곽선).</summary>
            private bool RampBlockedV8(Vector2 p, (int Tile, int Index) self)
            {
                int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                if (!InArea(x, y)) return true;
                int i = y * w + x;
                if (Water(i) || rail[i] || reserved[i] || planAt[i] >= 0) return true;
                if (InStrip(p) || OnPlannedLot(p, .5f)) return true;
                return false;   // 아직 안 짠 OSM 주차장 외곽선은 안 막는다 — 나중 판이 이 진입로 띠를 비켜 짠다(LotFreeV8 → InStrip)
            }

            /// <summary>
            /// OSM 평지 주차장마다 곧은 변 판(<see cref="ParkingLayout.BuildV8"/>)과 진입로를 같이 정한다 — 판의 통로가 차도를 보고 뻗고, 그 통로 끝에서 곧게 · 도로와 직각으로 차도에 닿는 자리
            /// (<see cref="RampRules.TraceStraight"/> · <see cref="RampRules.Check"/> — 곧은 구간 · 교차로에서 15m)가 있어야 주차장이 된다.
            /// 앞(차도 쪽) = OSM에서 그 주차장의 통로 · 진입로가 공용 도로와 만나던 쪽(<see cref="OsmTile.LotAccess"/>), 없으면 가장 가까운 차도 쪽.
            /// 못 낸 주차장은 풀밭으로 남는다(그리지 않는다).
            /// </summary>
            private void PlanLotsV8(IReadOnlyList<OsmTile> tiles, OsmBuildStats stats)
            {
                float cell = config.CellSizeMeters;
                var failed = new List<(int Ring, int Why, bool Plate)>();
                for (int r = 0; r < lotRings.Count; r++)
                {
                    var ring = lotRings[r];
                    var key = (ring.Tile, ring.Index);
                    OsmTileStats tile = stats.Tile[ring.Tile];
                    tile.ParkingOsm++;
                    if (towerLots.Contains(key)) { tile.ParkingTowers++; continue; }
                    if (PlanLotV8(r, tiles, stats, allSides: false, config.ParkingRampClearMeters, out int why, out bool plate)) continue;
                    failed.Add((r, why, plate));
                }
                // 6단계(2026-12-20) — 못 낸 주차장을 다시: 진입로는 블록의 어느 도로 쪽 면이든 · 교차로 거리 기준을 낮춰(parkingRampRetryClearMeters).
                // 첫 차례(엄격한 규칙)가 다 끝난 뒤에 돈다 — 먼저 된 주차장의 판 · 진입로 띠를 비켜 짠다.
                foreach (var (r, firstWhy, firstPlate) in failed)
                {
                    var ring = lotRings[r];
                    OsmTileStats tile = stats.Tile[ring.Tile];
                    if (PlanLotV8(r, tiles, stats, allSides: true, config.ParkingRampRetryClearMeters, out int why, out bool plate)) { tile.ParkingRevived++; continue; }
                    plate |= firstPlate;
                    why = Mathf.Max(why, firstWhy);
                    failedLots.Add((ring.Tile, ring.Index));
                    tile.ParkingDropped++;
                    if (plate) tile.ParkingNoRamp++; else tile.ParkingNoPlate++;
                    Vector2 centre = Vector2.zero;
                    foreach (Vector2 v in ring.Ring) centre += v;
                    centre /= ring.Ring.Length;
                    float area = Mathf.Abs(ExtrudeGeometry.Area(new List<(Vector2[], RectInt)> { (ring.Ring, default) })) * cell * cell;
                    stats.LotFailures.Add((ring.Tile, ring.Index, plate ? why : 0, area, centre));
                    // 못 낸 주차장 땅은 채움에 내준다 — 그 블록 성격의 건물이 길가에 들어선다(길 있음 규칙은 채움이 지킨다). 안 채워진 칸은 풀밭.
                    ReleaseLotCellsV8(r);
                }
            }

            /// <summary>못 낸 주차장의 OSM 주차장 칸 표시를 지운다(칸 가운데가 외곽선 안 · 다른 주차장 판이 걸친 칸은 그대로) — 채움이 쓸 수 있게.</summary>
            private void ReleaseLotCellsV8(int ringIndex)
            {
                var ring = lotRings[ringIndex];
                var cells = new List<int>();
                for (int y = Mathf.FloorToInt(ring.Box.yMin); y <= Mathf.CeilToInt(ring.Box.yMax); y++)
                    for (int x = Mathf.FloorToInt(ring.Box.xMin); x <= Mathf.CeilToInt(ring.Box.xMax); x++)
                    {
                        if (!InArea(x, y)) continue;
                        int i = y * w + x;
                        if (!osmParking[i] || lotCell[i] || !ExtrudeGeometry.Inside(ring.Ring, new Vector2(x + .5f, y + .5f))) continue;
                        osmParking[i] = false;
                        cells.Add(i);
                    }
                releasedLots.Add((ring.Tile, ring.Index, cells));
            }
            /// <summary>못 낸 주차장마다 채움에 내준 칸 — 채움 뒤에 「건물이 들어섰나 / 풀밭으로 남았나」를 센다.</summary>
            private readonly List<(int Tile, int Index, List<int> Cells)> releasedLots = new();

            /// <summary>채움이 끝난 뒤 — 못 낸 주차장 중 건물이 들어선 곳 · 풀밭으로 남은 곳을 센다.</summary>
            private void CountReleasedLotsV8(OsmBuildStats stats)
            {
                foreach (var (tileIndex, _, cells) in releasedLots)
                {
                    bool built = false;
                    foreach (int i in cells) if (occupied[i]) { built = true; break; }
                    if (built) stats.Tile[tileIndex].ParkingFilled++;
                    else if (cells.Count == 0) stats.Tile[tileIndex].ParkingSliver++;   // 내줄 빈 칸이 없다 — 건물 · 도로 칸에 낀 자투리(풀밭으로도 안 보인다)
                    else stats.Tile[tileIndex].ParkingGrass++;
                }
            }

            /// <summary>주차장 하나의 판 · 진입로를 정한다. allSides = 앞을 네 방향 다 본다(6단계 다시 시도). 되면 판 · 띠 · 칸 표시까지 남긴다.</summary>
            private bool PlanLotV8(int ringIndex, IReadOnlyList<OsmTile> tiles, OsmBuildStats stats, bool allSides, float clearMeters, out int why, out bool plate)
            {
                float cell = config.CellSizeMeters, hw = config.ParkingRampWidthMeters * .5f;
                int seed = config.Seed ^ FillSeedSalt ^ 0x2A11;
                var fronts = planFronts;
                var ring = lotRings[ringIndex];
                var key = (ring.Tile, ring.Index);
                OsmTileStats tile = stats.Tile[ring.Tile];
                {
                    Vector2 centre = Vector2.zero;
                    foreach (Vector2 v in ring.Ring) centre += v;
                    centre /= ring.Ring.Length;
                    // OSM 진입 힌트(공용 도로와 만나던 점) — 가장 가까운 것.
                    Vector2? hint = null;
                    foreach (OsmLotAccess a in tiles[ring.Tile].LotAccess)
                    {
                        if (a.Lot != ring.Index) continue;
                        Vector2 at = a.Point + tileOrigin[ring.Tile];
                        if (hint == null || (at - centre).sqrMagnitude < (hint.Value - centre).sqrMagnitude) hint = at;
                    }
                    ParkingLot best = null;
                    plate = false;
                    why = 0;   // 못 낸 이유(가장 멀리 간 것) — 0 판 못 짬 · 1 차도 없음 · 2 막힘 · 3 직각 아님 · 4 휘어진 구간 · 5 교차로
                    foreach (Vector2Int inward in FrontOrderV8(centre, hint, allSides))
                    {
                        ParkingLot lot = ParkingLayout.BuildV8(lotsV8.Count, ring.Ring, cell, LotFreeV8, inward, config.OsmParkedCarFraction, seed, fronts);
                        if (lot == null) continue;
                        plate = true;
                        Vector2 dir = -(Vector2)inward;
                        TowerRamp? ramp = null;
                        float rampScore = float.MaxValue;
                        foreach (Vector2 front in fronts)
                        {
                            if (!RampRules.TraceStraight(accessField, front + dir * (.05f / cell), dir, hw, cell, config.ParkingRampMaxMeters, q => RampBlockedV8(q, key), out Vector2 roadPoint, out float length))
                            {
                                // 보고용 — 막힌 것인가, 닿을 차도가 없는 것인가.
                                bool road = RampRules.TraceStraight(accessField, front + dir * (.05f / cell), dir, hw, cell, config.ParkingRampMaxMeters, null, out _, out _);
                                why = Mathf.Max(why, road ? 2 : 1);
                                continue;
                            }
                            RampRules.Contact contact = RampRules.Check(accessField, roadPoint, dir, hw, config, clearMeters);
                            if (!contact.Ok)
                            {
                                why = Mathf.Max(why, contact.Reason.StartsWith("직각") ? 3 : contact.Reason.StartsWith("휘어진") ? 4 : 5);
                                continue;
                            }
                            if (!RampRules.CornerClear(accessField, roadPoint, dir, hw, cell)) { why = Mathf.Max(why, 5); continue; }
                            // 힌트가 있으면 그 점에 가까운 통로, 없으면 짧은 진입로.
                            float score = hint != null && !allSides ? (roadPoint - hint.Value).magnitude * cell : length;
                            if (score >= rampScore) continue;
                            rampScore = score;
                            ramp = new TowerRamp(front, dir, new Vector2(-dir.y, dir.x), roadPoint, length);
                        }
                        if (ramp == null) continue;
                        lot.Planned = ramp;
                        lot.Revived = allSides;
                        best = lot;
                        break;   // 앞 쪽 차례가 우선순위다 — 첫 번째로 되는 쪽을 쓴다
                    }
                    if (best == null) return false;
                    lotsV8.Add(best);
                    TowerRamp r = best.Planned.Value;
                    best.EntranceCenter = r.Opening;
                    best.EntranceDirection = r.Normal;
                    // 판이 걸친 칸 — 채움이 못 들어온다(OSM 주차장 칸 표시는 칸 가운데 기준이라 판 가장자리 칸이 빠진다 · 2026-12-20 캡처에서 채움 상가가 주차칸 위에 섰다).
                    for (int j = 0; j < best.Height; j++)
                        for (int i = 0; i < best.Width; i++)
                        {
                            if (best.Distance[j * best.Width + i] <= 0f) continue;
                            Vector2 p = best.SampleAt(i, j);
                            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                            if (InArea(x, y)) lotCell[y * w + x] = true;
                        }
                    ReserveStrip(r.Opening, r.Normal, hw + .5f, r.LengthMeters, int.MinValue);   // 자기 번호 −1은 안 된다 — 빈 칸의 planAt이 −1이라 예약이 통째로 건너뛰어진다(채움 건물 둘이 진입로 위에 섰다)
                    tile.ParkingLots++;
                    tile.ParkingStalls += best.Stalls.Count;
                    foreach (ParkingStall s in best.Stalls) if (s.Car) tile.ParkedCars++;
                    return true;
                }
            }
            private readonly List<Vector2> planFronts = new();

            /// <summary>
            /// 판의 앞(차도 쪽)으로 볼 방향 차례 — 안쪽 방향(차도 → 주차장). 3단계 규칙: OSM 힌트가 있으면 그 점에서 주차장 가운데를 보는 축 방향 하나, 없으면 가운데에서 가장 가까운 차도의 반대 방향 하나.
            /// </summary>
            private List<Vector2Int> FrontOrderV8(Vector2 centre, Vector2? hint, bool allSides = false)
            {
                var order = new List<Vector2Int>();
                float cell = config.CellSizeMeters;
                if (hint is Vector2 h && !allSides)
                {
                    Vector2 d = centre - h;
                    order.Add(Mathf.Abs(d.x) >= Mathf.Abs(d.y) ? new Vector2Int(d.x >= 0f ? 1 : -1, 0) : new Vector2Int(0, d.y >= 0f ? 1 : -1));
                }
                // 가운데에서 네 축 방향으로 차도까지 거리 — 가까운 쪽부터.
                var reach = new List<(float Meters, Vector2Int Inward)>();
                foreach (Vector2Int toRoad in Four)
                {
                    float found = float.MaxValue;
                    for (float s = 0f; s <= 160f; s += 1f)
                    {
                        accessField.Sample(centre + (Vector2)toRoad * (s / cell), out float asphalt, out _);
                        if (asphalt <= 0f) { found = s; break; }
                    }
                    reach.Add((found, -toRoad));
                }
                reach.Sort((a, b) => a.Meters != b.Meters ? a.Meters.CompareTo(b.Meters) : (a.Inward.x * 3 + a.Inward.y).CompareTo(b.Inward.x * 3 + b.Inward.y));
                if (allSides) { foreach (var (meters, inward) in reach) if (meters < float.MaxValue) order.Add(inward); }
                else if (order.Count == 0 && reach[0].Meters < float.MaxValue) order.Add(reach[0].Inward);
                return order;
            }

            /// <summary>
            /// 건물 칸의 포장(상가 · 사무 = Lot, 창고 · 공장 = IndustrialYard)을 잔디로 — 모델 · 외곽선보다 큰 20m 사각 받침이 「뜻 없는 네모 포장」이었다.
            /// 소방서 대지(예약 칸) · 철도는 그대로 둔다(본부 앞마당 · 자갈 마당은 뜻이 있다).
            /// </summary>
            private void PaintGroundV8()
            {
                for (int i = 0; i < n; i++)
                {
                    if (!occupied[i] || reserved[i] || rail[i]) continue;
                    if (ground[i] is (byte)CityGround.Lot or (byte)CityGround.IndustrialYard) ground[i] = (byte)CityGround.Lawn;
                }
            }
        }
    }
}
