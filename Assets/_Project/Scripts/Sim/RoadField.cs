using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도로가 차지하는 땅의 <b>거리장</b>(B2 · 2026-12-15) — 「이 점이 아스팔트에서 몇 m 떨어졌나(안쪽이면 음수)」.
    /// 입체 도로(아스팔트 · 연석 · 보도)는 이 한 함수의 등고선을 잘라 만든다 — 조각끼리 겹치거나 뒤집힐 수 없다
    /// (옛 방식은 도로 줄마다 사각형을 깔아 굽은 곳이 부채꼴로 벌어지고, 다른 길의 연석 · 보도가 교차로를 가로질렀다).
    /// 교차로 모서리는 둥근 합집합(smin)이라 연석이 자연히 둥글어진다. 풀 · 나무도 같은 것을 읽어 도로 위에 안 난다.
    /// 좌표는 격자 칸 단위, 거리는 m. 2026-12-19: 시뮬로 옮겼다 — 도시 생성기 v7이 「현관에서 보도까지 보행로」 · 주차 타워 진입로를 그리기와 같은 보도 모양으로 잰다(그리기 · 생성기가 같은 함수).
    /// </summary>
    public sealed class RoadField
    {
        /// <summary>보도 바깥 끝 — 길 가운데에서 m(칸 가장자리).</summary>
        public const float OuterMeters = 10f;

        /// <summary>교차로 모서리를 둥글리는 반지름(smin의 k · m).</summary>
        public const float FilletMeters = 4f;

        /// <summary>거리를 이 값보다 크게는 안 센다(그 밖은 「멀다」).</summary>
        public const float Far = 1000f;

        /// <summary>다듬은 도로 줄 — 격자 칸 좌표의 점 차례.</summary>
        public readonly struct Path
        {
            public readonly IReadOnlyList<Vector2> Points;
            public readonly RoadClass Class;
            public readonly bool Loop;
            public Path(IReadOnlyList<Vector2> points, RoadClass roadClass, bool loop) { Points = points; Class = roadClass; Loop = loop; }
        }

        private struct Segment
        {
            public Vector2 A, B;   // m
            public float Half;     // m
            public int Line;
            public int Index;      // 줄 안의 점 번호(A = Points[Index])
            public bool Urban;
        }

        private readonly float cell;
        /// <summary>보도 띠 폭(m · 연석 바깥에서) — 0이면 옛 규칙(길 가운데에서 <see cref="OuterMeters"/>까지 전부 보도 · 생성기 v7 이하).</summary>
        private readonly float sidewalk;
        private readonly bool[] lineUrban;
        private readonly int width, height;
        private readonly List<Segment> segments = new();
        private readonly List<int>[] bins;

        /// <summary>
        /// <see cref="Sample"/> · <see cref="SecondLineAsphalt"/>의 임시 버퍼 — 스레드마다 따로(2026-12-20 성능 작업: 풀 청크를 여러 코어에서 동시에 만든다).
        /// 버퍼는 결과를 안 바꾼다(줄마다 가장 가까운 거리를 모으는 자리일 뿐 · 순회 차례는 칸의 선분 목록 그대로).
        /// </summary>
        private sealed class Scratch
        {
            public RoadField Owner;
            public int[] LineSeen;
            public float[] LineDistance;
            public Vector2[] LineDirection;
            public readonly List<int> Touched = new();
            public int Stamp;
        }
        [System.ThreadStatic] private static Scratch threadScratch;

        private Scratch ScratchForThisThread()
        {
            Scratch s = threadScratch;
            if (s != null && ReferenceEquals(s.Owner, this)) return s;
            s = threadScratch = new Scratch { Owner = this, LineSeen = new int[Lines], LineDistance = new float[Lines], LineDirection = new Vector2[Lines] };
            return s;
        }
        public float CellMeters => cell;
        public int Lines { get; }
        public int Segments => segments.Count;

        /// <summary>다듬은 도로 줄(격자 좌표 · 줄 번호 = 거리장의 줄 번호).</summary>
        public IReadOnlyList<Path> Paths { get; }

        /// <param name="sidewalkMeters">
        /// 보도 띠 폭(m). 0(기본)이면 옛 규칙 — 보도가 길 가운데에서 10m(칸 가장자리)까지라 보조도로(아스팔트 9m)는 보도가 5.2m였다(사람 확인 「도로 옆 네모난 회색 포장」의 한 겹).
        /// 양수(생성기 v8 · 2026-12-19 3차)면 보도 = <b>둥글린 아스팔트 가장자리에서 연석 + 이 폭</b>까지 — 교차로 모서리를 따라 같이 둥글어진다.
        /// 다만 길 가운데에서 10m를 넘지는 않는다(간선은 아스팔트 반폭 8m라 보도가 1.7m로 남는다 — 넘기면 옆 건물 칸으로 들어간다).
        /// </param>
        public RoadField(IReadOnlyList<Path> paths, float cellMeters, int gridWidth, int gridHeight, float sidewalkMeters = 0f)
        {
            cell = cellMeters;
            sidewalk = Mathf.Max(0f, sidewalkMeters);
            lineUrban = new bool[paths.Count];
            width = gridWidth;
            height = gridHeight;
            bins = new List<int>[width * height];
            Paths = paths;
            Lines = paths.Count;
            for (int line = 0; line < paths.Count; line++)
            {
                Path path = paths[line];
                float half = RoadGeometry.AsphaltMeters(path.Class) * .5f;
                if (half <= 0f) continue;
                bool urban = path.Class != RoadClass.Rural;
                lineUrban[line] = urban;
                int n = path.Points.Count;
                int count = path.Loop ? n : n - 1;
                for (int i = 0; i < count; i++)
                {
                    Vector2 a = path.Points[i] * cell, b = path.Points[(i + 1) % n] * cell;
                    if ((b - a).sqrMagnitude < 1e-6f) continue;
                    int index = segments.Count;
                    segments.Add(new Segment { A = a, B = b, Half = half, Line = line, Index = i, Urban = urban });
                    float reach = OuterMeters + FilletMeters + 2f;
                    int x0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.x, b.x) - reach) / cell), 0, width - 1);
                    int x1 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Max(a.x, b.x) + reach) / cell), 0, width - 1);
                    int y0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.y, b.y) - reach) / cell), 0, height - 1);
                    int y1 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Max(a.y, b.y) + reach) / cell), 0, height - 1);
                    for (int y = y0; y <= y1; y++)
                        for (int x = x0; x <= x1; x++)
                            (bins[y * width + x] ??= new List<int>()).Add(index);
                }
            }
        }

        /// <summary>
        /// 칸 (x, y) 안의 어느 점에서도 <see cref="Sample"/>이 asphalt ≥ asphaltAtLeast 이고 outer ≥ outerAtLeast 임을 하한으로 보일 수 있나(2026-12-20 풀 성능 작업).
        /// 하한: 선분 중심선까지 거리 ≥ 칸 사각형까지 거리 · 둥근 합집합은 줄 하나마다 최대 FilletMeters/4만 깎는다 · 보도 띠는 outer를 줄이지 않는다(max).
        /// 참이면 그 칸의 점은 재 볼 필요 없이 기준을 넘는다 — 거짓은 「모른다」(재 본다).
        /// </summary>
        public bool CellSurelyClear(int x, int y, float asphaltAtLeast, float outerAtLeast)
        {
            if (x < 0 || y < 0 || x >= width || y >= height) return false;
            List<int> bin = bins[y * width + x];
            if (bin == null) return true;
            Vector2 lo = new Vector2(x, y) * cell, hi = lo + new Vector2(cell, cell);
            float minAsphalt = float.MaxValue, minUrbanCentre = float.MaxValue;
            Scratch scratch = ScratchForThisThread();
            int stamp = ++scratch.Stamp, lines = 0;
            foreach (int index in bin)
            {
                Segment s = segments[index];
                float centre = SegmentRectDistance(s.A, s.B, lo, hi);
                minAsphalt = Mathf.Min(minAsphalt, centre - s.Half);
                if (s.Urban) minUrbanCentre = Mathf.Min(minUrbanCentre, centre);
                if (scratch.LineSeen[s.Line] != stamp) { scratch.LineSeen[s.Line] = stamp; lines++; }
            }
            const float slack = .01f;
            if (minAsphalt - (lines - 1) * FilletMeters * .25f < asphaltAtLeast + slack) return false;
            if (minUrbanCentre < float.MaxValue && minUrbanCentre - OuterMeters < outerAtLeast + slack) return false;
            return true;
        }

        /// <summary>선분과 축 정렬 사각형 사이의 가장 짧은 거리(겹치면 0).</summary>
        private static float SegmentRectDistance(Vector2 a, Vector2 b, Vector2 lo, Vector2 hi)
        {
            // 선분이 사각형을 지나는가(Liang–Barsky 자르기).
            Vector2 d = b - a;
            float t0 = 0f, t1 = 1f;
            bool Clip(float p, float q)
            {
                if (Mathf.Abs(p) < 1e-12f) return q >= 0f;
                float r = q / p;
                if (p < 0f) { if (r > t1) return false; if (r > t0) t0 = r; }
                else { if (r < t0) return false; if (r < t1) t1 = r; }
                return true;
            }
            if (Clip(-d.x, a.x - lo.x) && Clip(d.x, hi.x - a.x) && Clip(-d.y, a.y - lo.y) && Clip(d.y, hi.y - a.y)) return 0f;
            float best = Mathf.Min(PointRectDistance(a, lo, hi), PointRectDistance(b, lo, hi));
            var segment = new Segment { A = a, B = b };
            best = Mathf.Min(best, Distance(lo, segment));
            best = Mathf.Min(best, Distance(hi, segment));
            best = Mathf.Min(best, Distance(new Vector2(lo.x, hi.y), segment));
            best = Mathf.Min(best, Distance(new Vector2(hi.x, lo.y), segment));
            return best;
        }

        private static float PointRectDistance(Vector2 p, Vector2 lo, Vector2 hi)
        {
            float dx = Mathf.Max(0f, Mathf.Max(lo.x - p.x, p.x - hi.x)), dy = Mathf.Max(0f, Mathf.Max(lo.y - p.y, p.y - hi.y));
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>길에서 가까운 칸인가(그 칸에 걸치는 선분이 있는가).</summary>
        public bool NearCell(int x, int y) => x >= 0 && y >= 0 && x < width && y < height && bins[y * width + x] != null;

        private static float Distance(Vector2 p, in Segment s)
        {
            Vector2 ab = s.B - s.A;
            float t = Mathf.Clamp01(Vector2.Dot(p - s.A, ab) / ab.sqrMagnitude);
            return Vector2.Distance(p, s.A + ab * t);
        }

        /// <summary>
        /// 점(격자 칸 좌표)에서 아스팔트까지의 거리(m · 안쪽 음수)와 보도 바깥 끝까지의 거리(도시 길 · 음수면 그 안).
        /// 다른 방향으로 만나는 길끼리는 둥근 합집합(<see cref="FilletMeters"/>) — 나란히 겹치는 길은 그냥 합집합(폭이 안 부풀게).
        /// </summary>
        public void Sample(Vector2 gridPos, out float asphalt, out float outer)
        {
            asphalt = outer = Far;
            int cx = Mathf.Clamp(Mathf.FloorToInt(gridPos.x), 0, width - 1), cy = Mathf.Clamp(Mathf.FloorToInt(gridPos.y), 0, height - 1);
            List<int> bin = bins[cy * width + cx];
            if (bin == null) return;
            Vector2 p = gridPos * cell;
            Scratch scratch = ScratchForThisThread();
            int[] lineSeen = scratch.LineSeen;
            float[] lineDistance = scratch.LineDistance;
            Vector2[] lineDirection = scratch.LineDirection;
            List<int> touched = scratch.Touched;
            int stamp = ++scratch.Stamp;
            touched.Clear();
            foreach (int index in bin)
            {
                Segment s = segments[index];
                float centre = Distance(p, s);
                if (s.Urban) outer = Mathf.Min(outer, centre - OuterMeters);
                float d = centre - s.Half;
                if (lineSeen[s.Line] != stamp)
                {
                    lineSeen[s.Line] = stamp;
                    lineDistance[s.Line] = d;
                    lineDirection[s.Line] = (s.B - s.A).normalized;
                    touched.Add(s.Line);
                }
                else if (d < lineDistance[s.Line])
                {
                    lineDistance[s.Line] = d;
                    lineDirection[s.Line] = (s.B - s.A).normalized;
                }
            }
            Vector2 direction = default;
            foreach (int line in touched)
            {
                float d = lineDistance[line];
                if (direction == default) { asphalt = d; direction = lineDirection[line]; continue; }
                bool crossing = Mathf.Abs(Vector2.Dot(direction, lineDirection[line])) < .93f;
                float blend = crossing ? Mathf.Max(FilletMeters - Mathf.Abs(asphalt - d), 0f) / FilletMeters : 0f;
                if (d < asphalt) direction = lineDirection[line];
                asphalt = Mathf.Min(asphalt, d) - blend * blend * FilletMeters * .25f;
            }
            if (sidewalk <= 0f || outer >= Far) return;
            // 보도 띠(v8) — 도시 길만의 둥글린 아스팔트 거리에서 연석 + 띠 폭. 산지 길(보도 없음)이 섞이면 그 길가에도 보도가 생기므로 도시 길만 다시 섞는다.
            float urban = Far;
            direction = default;
            foreach (int line in touched)
            {
                if (!lineUrban[line]) continue;
                float d = lineDistance[line];
                if (direction == default) { urban = d; direction = lineDirection[line]; continue; }
                bool crossing = Mathf.Abs(Vector2.Dot(direction, lineDirection[line])) < .93f;
                float blend = crossing ? Mathf.Max(FilletMeters - Mathf.Abs(urban - d), 0f) / FilletMeters : 0f;
                if (d < urban) direction = lineDirection[line];
                urban = Mathf.Min(urban, d) - blend * blend * FilletMeters * .25f;
            }
            outer = Mathf.Max(outer, urban - (RoadGeometry.CurbMeters + sidewalk));
        }

        /// <summary>
        /// 두 번째로 가까운 길(다른 줄)의 아스팔트까지 거리(m) — 하나뿐이면 <see cref="Far"/>. 이 값이 작은 곳이 교차로 둥근 모퉁이(두 길이 4m 안에서 섞이는 곳)다.
        /// </summary>
        public float SecondLineAsphalt(Vector2 gridPos)
        {
            int cx = Mathf.Clamp(Mathf.FloorToInt(gridPos.x), 0, width - 1), cy = Mathf.Clamp(Mathf.FloorToInt(gridPos.y), 0, height - 1);
            List<int> bin = bins[cy * width + cx];
            if (bin == null) return Far;
            Vector2 p = gridPos * cell;
            Scratch scratch = ScratchForThisThread();
            int[] lineSeen = scratch.LineSeen;
            float[] lineDistance = scratch.LineDistance;
            Vector2[] lineDirection = scratch.LineDirection;
            List<int> touched = scratch.Touched;
            int stamp = ++scratch.Stamp;
            touched.Clear();
            foreach (int index in bin)
            {
                Segment s = segments[index];
                float d = Distance(p, s) - s.Half;
                if (lineSeen[s.Line] != stamp) { lineSeen[s.Line] = stamp; lineDistance[s.Line] = d; touched.Add(s.Line); }
                else if (d < lineDistance[s.Line]) lineDistance[s.Line] = d;
            }
            float first = Far, second = Far;
            foreach (int line in touched)
            {
                float d = lineDistance[line];
                if (d < first) { second = first; first = d; }
                else if (d < second) second = d;
            }
            return second;
        }

        /// <summary>
        /// 점(격자)에서 가장 가까운 도로 가운데선 조각(2026-12-19 · 진입로 직각 · 곧은 구간 검사) — 줄 번호 · 조각(점 번호) · 조각 위 비율 · 방향(단위 · 격자 = m 방향).
        /// 근처에 길이 없으면 거짓.
        /// </summary>
        public bool Nearest(Vector2 gridPos, out int line, out int index, out float t, out Vector2 direction, out float centreMeters)
        {
            line = index = -1;
            t = 0f;
            direction = default;
            centreMeters = Far;
            int cx = Mathf.Clamp(Mathf.FloorToInt(gridPos.x), 0, width - 1), cy = Mathf.Clamp(Mathf.FloorToInt(gridPos.y), 0, height - 1);
            List<int> bin = bins[cy * width + cx];
            if (bin == null) return false;
            Vector2 p = gridPos * cell;
            float best = Far;
            foreach (int k in bin)
            {
                Segment s = segments[k];
                Vector2 ab = s.B - s.A;
                float u = Mathf.Clamp01(Vector2.Dot(p - s.A, ab) / ab.sqrMagnitude);
                float centre = Vector2.Distance(p, s.A + ab * u);
                if (centre - s.Half >= best) continue;   // 아스팔트 가장자리가 가장 가까운 길
                best = centre - s.Half;
                centreMeters = centre;
                line = s.Line; index = s.Index; t = u; direction = ab.normalized;
            }
            return line >= 0;
        }

        /// <summary>
        /// 도로 줄의 한 자리(조각 · 비율)에서 길을 따라 앞뒤 meters 안의 가운데선 방향이 그 자리 방향에서 가장 많이 돌아간 각(도) — 곧은 구간이면 0에 가깝다.
        /// 줄 끝을 넘어가면 거기까지만 본다(닫힌 줄은 감는다).
        /// </summary>
        public float HeadingDeviation(int line, int index, float t, float meters)
        {
            Path path = Paths[line];
            IReadOnlyList<Vector2> pts = path.Points;
            int n = pts.Count;
            int count = path.Loop ? n : n - 1;
            Vector2 baseDir = (pts[(index + 1) % n] - pts[index]).normalized;
            float worst = 0f;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                // 이 조각 안에서 남은 길이부터
                float segLen = Vector2.Distance(pts[index], pts[(index + 1) % n]) * cell;
                float left = meters - (sign > 0 ? (1f - t) : t) * segLen;
                int k = index;
                int steps = 0;
                while (left > 0f && steps++ < count)
                {
                    k += sign;
                    if (path.Loop) k = (k % count + count) % count;
                    else if (k < 0 || k >= count) break;
                    Vector2 a = pts[k], b = pts[(k + 1) % n];
                    float len = Vector2.Distance(a, b) * cell;
                    if (len < 1e-4f) continue;
                    worst = Mathf.Max(worst, Vector2.Angle(baseDir, (b - a).normalized));
                    left -= len;
                }
            }
            return worst;
        }

        public float Asphalt(Vector2 gridPos)
        {
            Sample(gridPos, out float asphalt, out _);
            return asphalt;
        }

        /// <summary>한 길(<paramref name="except"/>)을 뺀 나머지 아스팔트까지의 거리(m) — 교차로 안에서 차선을 안 긋는 데 쓴다.</summary>
        public float OtherAsphalt(Vector2 gridPos, int except)
        {
            float best = Far;
            int cx = Mathf.Clamp(Mathf.FloorToInt(gridPos.x), 0, width - 1), cy = Mathf.Clamp(Mathf.FloorToInt(gridPos.y), 0, height - 1);
            List<int> bin = bins[cy * width + cx];
            if (bin == null) return best;
            Vector2 p = gridPos * cell;
            foreach (int index in bin)
            {
                Segment s = segments[index];
                if (s.Line != except) best = Mathf.Min(best, Distance(p, s) - s.Half);
            }
            return best;
        }
        /// <summary>
        /// 가로지르는 길(<paramref name="except"/> 줄이 아니고 방향이 <paramref name="direction"/>과 나란하지 않은 조각 — |cos| &lt; 0.93, 둥근 합집합과 같은 기준)의
        /// 아스팔트까지 거리(m) — 2026-12-19 진입로 「교차로 15m」 판정. 같은 길이 다른 줄로 이어진 곳(나란한 조각)은 안 센다.
        /// </summary>
        public float CrossingAsphalt(Vector2 gridPos, int except, Vector2 direction)
        {
            float best = Far;
            int cx = Mathf.Clamp(Mathf.FloorToInt(gridPos.x), 0, width - 1), cy = Mathf.Clamp(Mathf.FloorToInt(gridPos.y), 0, height - 1);
            List<int> bin = bins[cy * width + cx];
            if (bin == null) return best;
            Vector2 p = gridPos * cell;
            foreach (int index in bin)
            {
                Segment s = segments[index];
                if (s.Line == except) continue;
                if (Mathf.Abs(Vector2.Dot((s.B - s.A).normalized, direction)) >= .93f) continue;
                best = Mathf.Min(best, Distance(p, s) - s.Half);
            }
            return best;
        }
    }
}
