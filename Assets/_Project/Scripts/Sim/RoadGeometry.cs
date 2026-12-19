using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 도로의 모양(폭 · 다듬은 곡선 · 거리장 · 교차로 가운데) — 2026-12-19 그리기(<c>Render/CityStreets</c>)에서 시뮬로 옮겼다.
    /// 도시 생성기 v7이 「현관에서 보도까지 곧은 보행로」 · 주차 타워 진입로를 <b>그리기와 같은 보도 모양</b>으로 재야 해서다(같은 사실을 두 곳에서 따로 알지 않게).
    /// 그리기는 이 함수들을 그대로 부른다. 결정론 — 난수 없음.
    /// </summary>
    public static class RoadGeometry
    {
        // 폭(m · 임시) — 칸 20m 안에 차로 + 보도. 간선 4차로 · 보조 2차로 · 골목 2차로 · 산지 2차로(보도 없음). 2026-12-17: 소방차(Meshy 모델 폭 3.68m · 길이 9m)가 실제 크기(1.0배)로 차로 안에 들게 차로 폭을 4 ~ 4.5m로 넓혔다(간선 14 → 16 · 보조 8 → 9 · 골목 5.5 → 8 · 산지 7 → 8m).
        public static float AsphaltMeters(RoadClass c) => c switch
        {
            RoadClass.Arterial => 16f, RoadClass.Collector => 9f, RoadClass.Alley => 8f, RoadClass.Rural => 8f, _ => 0f,
        };

        /// <summary>
        /// 그 등급 길의 보도 띠 폭(m · 생성기 v8 — <paramref name="sidewalkMeters"/> = <see cref="CityLayout.SidewalkMeters"/>). 띠는 길 가운데에서 10m(칸 가장자리)를 안 넘는다 —
        /// 간선(차도 16m)은 1.7m. 산지 길은 보도가 없다(0). 0을 넘기면 옛 규칙(v7 이하)의 폭(10m까지 전부).
        /// </summary>
        public static float SidewalkBandMeters(RoadClass c, float sidewalkMeters)
        {
            if (c is RoadClass.None or RoadClass.Rural) return 0f;
            float room = RoadField.OuterMeters - AsphaltMeters(c) * .5f - CurbMeters;
            return sidewalkMeters > 0f ? Mathf.Min(sidewalkMeters, room) : room;
        }

        /// <summary>보도 띠 가운데선이 길 가운데에서 떨어진 거리(m) — 보행자가 걷는 선 · 건널목 가운데.</summary>
        public static float SidewalkLineMeters(RoadClass c, float sidewalkMeters) =>
            AsphaltMeters(c) * .5f + CurbMeters + SidewalkBandMeters(c, sidewalkMeters) * .5f;

        private static readonly Vector2Int[] Four = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

        /// <summary>
        /// 칸 중심 목록 → 그릴 곡선(2026-12-14 캡처 뒤 고침). ① 꺾이는 칸 중심(앞 방향과 뒤 방향이 다른 칸)을 뺀다 — 한 칸 비켜 가는 계단 ·
        /// ㄱ자 모서리가 대각선이 되어 굽음이 완만해진다(교차로 칸 <paramref name="keep"/>는 남긴다). 그대로 두면 다듬은 굽음의 반지름이 도로 반폭보다
        /// 작아져 안쪽에서 아스팔트 조각이 부채처럼 튀어나왔다. ② 세 번 다듬는다(Chaikin — 자르는 길이는 0.45칸까지라 곡선이 도로 칸을 안 벗어난다).
        /// 닫힌 줄이면 고리로. 끝점은 그대로.
        /// </summary>
        public static List<Vector2> Smooth(IReadOnlyList<Vector2Int> cells, bool loop, ICollection<Vector2Int> keep = null)
        {
            int count = cells.Count;
            var points = new List<Vector2>(count);
            for (int i = 0; i < count; i++)
            {
                bool end = !loop && (i == 0 || i == count - 1);
                if (!end && count >= 3)
                {
                    Vector2Int before = cells[(i - 1 + count) % count], here = cells[i], after = cells[(i + 1) % count];
                    bool corner = here - before != after - here;
                    if (corner && (keep == null || !keep.Contains(here))) continue;
                }
                points.Add(new Vector2(cells[i].x + .5f, cells[i].y + .5f));
            }
            if (points.Count < 2) { points.Clear(); foreach (Vector2Int c in cells) points.Add(new Vector2(c.x + .5f, c.y + .5f)); }
            for (int pass = 0; pass < 3 && points.Count >= 3; pass++)
            {
                var next = new List<Vector2>(points.Count * 2);
                int n = points.Count;
                if (!loop) next.Add(points[0]);
                for (int i = 0; i < (loop ? n : n - 1); i++)
                {
                    Vector2 a = points[i], b = points[(i + 1) % n];
                    float t = Mathf.Min(.25f, .45f / Mathf.Max(1e-4f, Vector2.Distance(a, b)));
                    next.Add(Vector2.Lerp(a, b, t));
                    next.Add(Vector2.Lerp(a, b, 1f - t));
                }
                if (!loop) next.Add(points[n - 1]);
                points = next;
            }
            return points;
        }

        /// <summary>
        /// 도로 줄 → 부드럽게 편 길. lines에는 길이 2 이상인 줄만 같은 차례로 담는다. junction = 길 이웃 셋 이상인 칸 + 교차로 칸(다듬을 때 남긴다).
        /// </summary>
        public static List<RoadField.Path> BuildPaths(int width, int height, System.Func<int, int, RoadClass> classAt, IReadOnlyList<RoadLine> roads,
                                                      IReadOnlyList<Intersection> intersections, List<RoadLine> lines, out HashSet<Vector2Int> junction)
        {
            junction = new HashSet<Vector2Int>();
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    if (classAt(x, y) == RoadClass.None) continue;
                    int arms = 0;
                    foreach (Vector2Int d in Four)
                        if (classAt(x + d.x, y + d.y) != RoadClass.None) arms++;
                    if (arms >= 3) junction.Add(new Vector2Int(x, y));
                }
            foreach (Intersection i in intersections) junction.Add(i.Cell);
            var paths = new List<RoadField.Path>();
            foreach (RoadLine line in roads)
            {
                if (line.Cells.Count < 2) continue;
                lines?.Add(line);
                paths.Add(new RoadField.Path(Smooth(line.Cells, line.Loop, junction), line.Class, line.Loop));
            }
            return paths;
        }

        public static List<RoadField.Path> BuildPaths(CityLayout city, List<RoadLine> lines, out HashSet<Vector2Int> junction) =>
            BuildPaths(city.Width, city.Height, city.RoadClassAt, city.Roads, city.Intersections, lines, out junction);

        /// <summary>도시의 도로 거리장(그리기 · 입구 · 출입구 · 보행로가 같이 쓴다 · 도시마다 한 번 · 여러 스레드에서 부르면 잠근다).</summary>
        public static RoadField FieldOf(CityLayout city, float cell)
        {
            lock (FieldCache)
            {
                if (FieldCache.TryGetValue(city, out RoadField f) && f.CellMeters == cell) return f;
                f = new RoadField(BuildPaths(city, null, out _), cell, city.Width, city.Height, city.SidewalkMeters);
                FieldCache.Remove(city);
                FieldCache.Add(city, f);
                return f;
            }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CityLayout, RoadField> FieldCache = new();

        /// <summary>교차로 · 갈림길 칸 가운데(m) — 길 이웃 셋 이상 또는 교차로 목록.</summary>
        public static List<Vector2> JunctionCentersMeters(int width, int height, System.Func<int, int, RoadClass> classAt, IReadOnlyList<Intersection> intersections, float cell)
        {
            var list = new List<Vector2>();
            var seen = new HashSet<Vector2Int>();
            foreach (Intersection i in intersections) if (seen.Add(i.Cell)) list.Add((new Vector2(i.Cell.x, i.Cell.y) + Vector2.one * .5f) * cell);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    if (classAt(x, y) == RoadClass.None || seen.Contains(new Vector2Int(x, y))) continue;
                    int arms = 0;
                    foreach (Vector2Int d in Four) if (classAt(x + d.x, y + d.y) != RoadClass.None) arms++;
                    if (arms >= 3) { seen.Add(new Vector2Int(x, y)); list.Add((new Vector2(x, y) + Vector2.one * .5f) * cell); }
                }
            return list;
        }

        public static List<Vector2> JunctionCentersMeters(CityLayout city, float cell) =>
            JunctionCentersMeters(city.Width, city.Height, city.RoadClassAt, city.Intersections, cell);

        // ── 점의 땅 종류(보도 · 연석 · 아스팔트) ───────────────────────────

        /// <summary>연석 폭(m) — 아스팔트 가장자리에서 이만큼이 연석, 그 바깥이 보도(그리기와 같은 값).</summary>
        public const float CurbMeters = .3f;

        /// <summary>점(격자)이 보도 위인가 — 도시 길의 보도 띠(연석 바깥 · 보도 바깥 끝 안).</summary>
        public static bool OnSidewalk(RoadField field, Vector2 p)
        {
            field.Sample(p, out float asphalt, out float outer);
            return asphalt > CurbMeters && outer <= 0f;
        }

        /// <summary>점(격자)이 보도 · 연석 · 아스팔트 중 하나 위인가(도로 땅).</summary>
        public static bool OnRoadLand(RoadField field, Vector2 p)
        {
            field.Sample(p, out float asphalt, out float outer);
            return asphalt <= CurbMeters || outer <= 0f;
        }
    }
}
