using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 생성기 v9(2026-12-23) — 옛 OSM 철길 앞에서 끊긴 길 잇기(그 철길은 이제 안 그린다 — 새 자리는 FireGrid.CityV9.Route). OSM은 고가철도 밑 길에 tunnel 표시가 있어 가공에서 빠지고,
    /// 남은 두 도막은 칸이 붙어 있어도 다른 도로 줄이라 둥근 막다른 끝 두 개로 그려졌다. 여기서 도로 줄 끝마다 앞(k칸 · 옆 ±1칸)을 보고
    /// 철길을 건너 다른 길이 있으면 이어 한 줄로 만든다(건널목). 짝이 없는 끝이 자갈길 위에 걸치면 물린다.
    /// </summary>
    public sealed partial class FireGrid
    {
        private sealed partial class CityV2Builder
        {
            private RailIndex railIndexV9;

            private void JoinRailRoadsV9(OsmBuildStats stats)
            {
                if (railIndexV9 == null) return;
                int maxGap = config.CityRailCrossingMaxGapCells;
                for (int pass = 0; pass < 512; pass++)
                    if (!JoinOneRailGapV9(maxGap, stats)) break;
                TrimRailEndsV9(stats);
                stats.RailDeadEnds = CountRailDeadEndsV9(stats.RailDeadEndCells);
            }

            /// <summary>줄 끝(head = 앞 끝) 칸 · 바깥 방향. 길이 2 미만 · 고리는 없음.</summary>
            private static bool LineEnd(RoadLine line, bool head, out Vector2Int end, out Vector2Int dir)
            {
                end = dir = default;
                int count = line.Cells.Count;
                if (line.Loop || count < 2) return false;
                end = head ? line.Cells[0] : line.Cells[count - 1];
                int back = Mathf.Min(3, count - 1);
                Vector2Int v = end - (head ? line.Cells[back] : line.Cells[count - 1 - back]);
                if (v == Vector2Int.zero) return false;
                dir = Mathf.Abs(v.x) >= Mathf.Abs(v.y) ? new Vector2Int(System.Math.Sign(v.x), 0) : new Vector2Int(0, System.Math.Sign(v.y));
                return true;
            }

            /// <summary>칸 end가 다른 줄과 겹치거나(교차로 · T) 어떤 줄이 end → end+dir로 이어 가면 막다른 끝이 아니다.</summary>
            private bool Continues(RoadLine self, Vector2Int end, Vector2Int dir)
            {
                foreach (RoadLine line in lines)
                    for (int i = 0; i < line.Cells.Count; i++)
                    {
                        if (line.Cells[i] != end) continue;
                        if (line != self) return true;
                        if ((i > 0 && line.Cells[i - 1] == end + dir) || (i + 1 < line.Cells.Count && line.Cells[i + 1] == end + dir)) return true;
                    }
                return false;
            }

            private float SegmentRailDistance(Vector2Int a, Vector2Int b)
            {
                Vector2 p = (Vector2)a + Vector2.one * .5f, q = (Vector2)b + Vector2.one * .5f;
                float best = float.PositiveInfinity;
                int n = Mathf.Max(1, Mathf.CeilToInt((q - p).magnitude * 8f));
                for (int i = 0; i <= n; i++) best = Mathf.Min(best, railIndexV9.Distance(Vector2.Lerp(p, q, i / (float)n)));
                return best;
            }

            private bool JoinOneRailGapV9(int maxGap, OsmBuildStats stats)
            {
                foreach (RoadLine line in lines)
                    foreach (bool head in new[] { true, false })
                    {
                        if (!LineEnd(line, head, out Vector2Int end, out Vector2Int dir) || Continues(line, end, dir)) continue;
                        var side = new Vector2Int(-dir.y, dir.x);
                        for (int k = 1; k <= maxGap; k++)
                            foreach (int l in new[] { 0, 1, -1 })
                            {
                                Vector2Int t = end + dir * k + side * l;
                                if (!g.InBounds(t.x, t.y) || cls[t.y * w + t.x] == 0 || line.Cells.Contains(t)) continue;
                                // 붙은 칸(k 1)은 둥근 끝 두 개가 맞닿은 것 — 철길 옆이면 잇는다. 두 칸 이상은 선로를 실제로 건너야 건널목이다(나란히 가는 연장은 안 함).
                                if (k == 1 ? SegmentRailDistance(end, t) > .8f
                                           : !railIndexV9.Crosses((Vector2)end + Vector2.one * .5f, (Vector2)t + Vector2.one * .5f)) continue;
                                if (!JoinPath(end, t, dir, k, l, out List<Vector2Int> between)) continue;
                                Join(line, head, between, t, dir);
                                stats.RailCrossingJoins++;
                                stats.RailJoinCells.Add((end, t));
                                return true;
                            }
                    }
                return false;
            }

            /// <summary>end 다음 칸부터 t 앞 칸까지 — 앞으로 가다 가운데쯤에서 옆으로 한 칸(부드럽게 편 길에서는 완만한 휨). 물을 지나면 안 잇는다.</summary>
            private bool JoinPath(Vector2Int end, Vector2Int t, Vector2Int dir, int k, int l, out List<Vector2Int> between)
            {
                between = new List<Vector2Int>();
                var side = new Vector2Int(-dir.y, dir.x);
                Vector2Int at = end;
                int turn = k / 2;
                for (int step = 1; step <= k; step++)
                {
                    at += dir;
                    if (l != 0 && step == turn + 1) { between.Add(at - dir + side * l); at += side * l; }
                    between.Add(at);
                }
                between.Remove(t);
                foreach (Vector2Int c in between)
                    if (!g.InBounds(c.x, c.y) || Water(c.y * w + c.x)) return false;
                return true;
            }

            private void Join(RoadLine line, bool head, List<Vector2Int> between, Vector2Int t, Vector2Int dir)
            {
                var bridgeCells = new List<Vector2Int>(between) { t };
                // 반대쪽에서 마주 끊긴 줄이 있으면 한 줄로 합친다(둥근 끝 · 끊긴 차선 · 보도 조각이 남지 않게).
                RoadLine partner = null;
                bool partnerHead = false;
                foreach (RoadLine other in lines)
                {
                    if (other == line) continue;
                    foreach (bool h in new[] { true, false })
                    {
                        if (partner != null || !LineEnd(other, h, out Vector2Int e, out Vector2Int d) || e != t || d != -dir) continue;
                        partner = other;
                        partnerHead = h;
                    }
                }
                if (head) line.Cells.Reverse();
                RoadClass connecting = line.Class;
                if (partner != null && Rank((byte)partner.Class) > Rank((byte)connecting)) connecting = partner.Class;
                var stamp = new RoadLine { Class = connecting };
                foreach (Vector2Int c in bridgeCells) Stamp(stamp, c.x, c.y);
                foreach (Vector2Int c in bridgeCells)
                    if (line.Cells[^1] != c) line.Cells.Add(c);
                if (partner == null) return;
                var rest = new List<Vector2Int>(partner.Cells);
                if (!partnerHead) rest.Reverse();   // rest[0] = t
                for (int i = 1; i < rest.Count; i++) line.Cells.Add(rest[i]);
                line.Class = connecting;
                lines.Remove(partner);
            }

            /// <summary>짝 없는 끝이 자갈길(+ 길 폭)에 걸치면 최대 두 칸 물린다 — 다른 줄과 나눠 쓰는 칸은 남긴다.</summary>
            private void TrimRailEndsV9(OsmBuildStats stats)
            {
                foreach (RoadLine line in lines)
                    foreach (bool head in new[] { true, false })
                        for (int step = 0; step < 2; step++)
                        {
                            if (!LineEnd(line, head, out Vector2Int end, out Vector2Int dir) || line.Cells.Count < 3 || Continues(line, end, dir)) break;
                            if (routeIndexV9.Distance((Vector2)end + Vector2.one * .5f) > .5f) break;   // 새 선로 위에 걸친 끝만 물린다
                            line.Cells.RemoveAt(head ? 0 : line.Cells.Count - 1);
                            if (!UsedByAnyLine(end)) { Unstamp(end); stats.RailTrimmed++; }
                        }
            }

            private bool UsedByAnyLine(Vector2Int c)
            {
                foreach (RoadLine line in lines)
                    if (line.Cells.Contains(c)) return true;
                return false;
            }

            /// <summary>옛 철길 자리 옆(중심선 1.5칸 안)에 남은 막다른 끝 수 — 보고용.</summary>
            private int CountRailDeadEndsV9(List<Vector2Int> cells)
            {
                var ends = new HashSet<Vector2Int>();
                foreach (RoadLine line in lines)
                    foreach (bool head in new[] { true, false })
                        if (LineEnd(line, head, out Vector2Int end, out Vector2Int dir) && !Continues(line, end, dir) &&
                            !float.IsInfinity(railIndexV9.Distance((Vector2)end + Vector2.one * .5f))) ends.Add(end);
                cells.AddRange(ends);
                return ends.Count;
            }
        }
    }
}
