using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 생성기 v9 철길 자리(2026-12-23 다시) — 도시 동쪽 바깥의 본선(두 줄 · 지도 남북 끝까지)과, 본선에서 갈라져 ③ 공업 지역의 옛 선로 줄을 따라
    /// 화물역을 지나 터널로 내려가는 지선(한 줄). 도시 안 OSM 철길(①의 전부 · ③의 나머지)은 없앤다 — 그 자리의 끊긴 길은 보통 도로로 잇고 빈 띠는 길가 대지로 채운다.
    /// 도시 밖은 그림만이다(산불 시뮬 칸은 안 바꾼다).
    /// </summary>
    public sealed partial class FireGrid
    {
        private sealed partial class CityV2Builder
        {
            private List<Vector2[]> routeTracks;
            private List<int> routeCounts;
            private CityLayout.RailStation routeStation;
            private RailIndex routeIndexV9;
            private HashSet<int> oldRailStripV9;

            private void BuildRailRouteV9(IReadOnlyList<OsmTile> tiles)
            {
                float cell = config.CellSizeMeters;
                IReadOnlyList<Vector2> mainControl = config.CityRailMainLine;
                Vector2[] main = Spline(2f * mainControl[0] - mainControl[1], mainControl, 2f * mainControl[^1] - mainControl[^2], .5f).ToArray();

                // 지선 — 본선 서쪽 줄에서 본선과 같은 방향으로 출발해 곡선으로 빠진다.
                float side = config.CityRailTrackSpacingMeters * .5f / cell, jy = config.CityRailJunctionY;
                Vector2 junction = PointAtY(main, jy) + new Vector2(-side, 0f);
                Vector2 above = PointAtY(main, jy + 4f) + new Vector2(-side, 0f);
                var control = new List<Vector2> { junction };
                control.AddRange(config.CityRailBranchCurve);
                List<Vector2> branch = Spline(2f * junction - above, control, 2f * control[^1] - control[^2], .25f);

                // ③의 옛 선로 가운데 가장 긴 동서 줄을 따라 화물역까지.
                Vector2[] industrial = null;
                float widest = 0f;
                foreach (Vector2[] line in tiles[2].Tracks)
                {
                    float min = float.MaxValue, max = float.MinValue;
                    foreach (Vector2 p in line) { min = Mathf.Min(min, p.x); max = Mathf.Max(max, p.x); }
                    if (max - min > widest) { widest = max - min; industrial = line; }
                }
                var along = new List<Vector2>();
                foreach (Vector2 p in industrial) along.Add(p + tileOrigin[2]);
                along.Sort((a, b) => b.x.CompareTo(a.x));
                // 지선 끝은 터널(2026-12-23 claude/crew-entry) — 입구 = endX, 그 동쪽이 내리막, 승강장은 내리막 동쪽. 내리막 · 승강장 옆은 곧은 동서 줄.
                float endX = config.CityRailStationEndX;
                float rampStart = endX + config.CityRailTunnelRampMeters / cell;
                float length = config.CityRailPlatformLengthMeters / cell, width = config.CityRailPlatformWidthMeters / cell;
                float straightX = rampStart + length + 2.5f, yc = YAtX(along, rampStart);
                foreach (Vector2 p in along)
                    if (p.x < branch[^1].x - .3f && p.x > straightX + .3f) branch.Add(p);
                branch.Add(new Vector2(straightX, yc));
                branch.Add(new Vector2(rampStart, yc));
                branch.Add(new Vector2(endX, yc));

                routeTracks = new List<Vector2[]> { main, branch.ToArray() };
                routeCounts = new List<int> { 2, 1 };

                routeStation = new CityLayout.RailStation
                {
                    Platform = new Rect(rampStart + .5f, yc - side - width, length, width),
                    End = branch[^1],
                    RampStartX = rampStart,
                    TrenchHalfCells = (config.CityRailTunnelWidthMeters * .5f + CityLayout.RailTunnelWallMeters) / cell,
                };
            }

            /// <summary>Catmull-Rom — 꺾는 점을 모두 지나는 곡선을 <paramref name="step"/>칸 간격으로.</summary>
            private static List<Vector2> Spline(Vector2 before, IReadOnlyList<Vector2> control, Vector2 after, float step)
            {
                var result = new List<Vector2> { control[0] };
                for (int i = 0; i + 1 < control.Count; i++)
                {
                    Vector2 p0 = i == 0 ? before : control[i - 1], p1 = control[i], p2 = control[i + 1], p3 = i + 2 < control.Count ? control[i + 2] : after;
                    int n = Mathf.Max(1, Mathf.CeilToInt((p2 - p1).magnitude / step));
                    for (int k = 1; k <= n; k++)
                    {
                        float t = k / (float)n, t2 = t * t, t3 = t2 * t;
                        result.Add(.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3));
                    }
                }
                return result;
            }

            private static Vector2 PointAtY(Vector2[] line, float y)
            {
                for (int i = 0; i + 1 < line.Length; i++)
                    if ((line[i].y - y) * (line[i + 1].y - y) <= 0f && line[i].y != line[i + 1].y)
                        return Vector2.Lerp(line[i], line[i + 1], (y - line[i].y) / (line[i + 1].y - line[i].y));
                return line[^1];
            }

            /// <summary>x 내림차순 선의 x 자리 y(밖이면 끝 값).</summary>
            private static float YAtX(List<Vector2> descending, float x)
            {
                for (int i = 0; i + 1 < descending.Count; i++)
                {
                    Vector2 a = descending[i], b = descending[i + 1];
                    if (a.x >= x && b.x <= x) return a.x - b.x < 1e-5f ? a.y : Mathf.Lerp(b.y, a.y, (x - b.x) / (a.x - b.x));
                }
                return x > descending[0].x ? descending[0].y : descending[^1].y;
            }

            /// <summary>옛 철길 자리(이제 빈 띠) 가운데 길에 면한 칸은 기준 비율과 상관없이 길가 대지 한 겹으로 채운다.</summary>
            private int FillOldRailStripV9(System.Random fillRng, IReadOnlyList<OsmTile> tiles, int[] frontDist, OsmBuildStats stats)
            {
                int added = 0;
                var order = new List<int>(oldRailStripV9);
                order.Sort();
                foreach (int i in order)
                {
                    int b = blockId[i];
                    if (b < 0 || !FillableCell(i, tiles, useGaps: true) || walkReserved[i] || !Frontage(i, out _)) continue;
                    char use = BlockUse(blocks[b], tiles, out _);
                    BuildingType type = PickFill(use, fillRng);
                    bool placed = TryPlaceFillV7(i, type, tiles, frontDist, useGaps: true);
                    if (!placed)
                        foreach (BuildingType fallback in FillFallbacks(use))
                            if (TryPlaceFillV7(i, fallback, tiles, frontDist, useGaps: true)) { placed = true; break; }
                    if (!placed) continue;
                    added++;
                    // 블록 집계에도 넣는다 — 채움 표시 건물 수 = 블록들의 Added 합.
                    BlockFillInfo info = stats.Blocks.Find(x => x.Block == b);
                    if (info == null) continue;
                    info.Added++;
                    info.BuildingsAfter++;
                    if (info.Tile >= 0) { stats.Tile[info.Tile].Filled++; stats.Tile[info.Tile].Placed++; }
                }
                return added;
            }
        }
    }
}
