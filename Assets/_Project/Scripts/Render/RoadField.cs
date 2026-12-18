using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 도로가 차지하는 땅의 <b>거리장</b>(B2 · 2026-12-15) — 「이 점이 아스팔트에서 몇 m 떨어졌나(안쪽이면 음수)」.
    /// 입체 도로(아스팔트 · 연석 · 보도)는 이 한 함수의 등고선을 잘라 만든다 — 조각끼리 겹치거나 뒤집힐 수 없다
    /// (옛 방식은 도로 줄마다 사각형을 깔아 굽은 곳이 부채꼴로 벌어지고, 다른 길의 연석 · 보도가 교차로를 가로질렀다).
    /// 교차로 모서리는 둥근 합집합(smin)이라 연석이 자연히 둥글어진다. 풀 · 나무도 같은 것을 읽어 도로 위에 안 난다.
    /// 좌표는 격자 칸 단위, 거리는 m. 렌더 전용.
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
            public bool Urban;
        }

        private readonly float cell;
        private readonly int width, height;
        private readonly List<Segment> segments = new();
        private readonly List<int>[] bins;
        private readonly int[] lineSeen;
        private readonly float[] lineDistance;
        private readonly Vector2[] lineDirection;
        private readonly List<int> touched = new();
        private int stamp;
        public float CellMeters => cell;
        public int Lines { get; }
        public int Segments => segments.Count;

        public RoadField(IReadOnlyList<Path> paths, float cellMeters, int gridWidth, int gridHeight)
        {
            cell = cellMeters;
            width = gridWidth;
            height = gridHeight;
            bins = new List<int>[width * height];
            Lines = paths.Count;
            lineSeen = new int[paths.Count];
            lineDistance = new float[paths.Count];
            lineDirection = new Vector2[paths.Count];
            for (int line = 0; line < paths.Count; line++)
            {
                Path path = paths[line];
                float half = CityStreets.AsphaltMeters(path.Class) * .5f;
                if (half <= 0f) continue;
                bool urban = path.Class != RoadClass.Rural;
                int n = path.Points.Count;
                int count = path.Loop ? n : n - 1;
                for (int i = 0; i < count; i++)
                {
                    Vector2 a = path.Points[i] * cell, b = path.Points[(i + 1) % n] * cell;
                    if ((b - a).sqrMagnitude < 1e-6f) continue;
                    int index = segments.Count;
                    segments.Add(new Segment { A = a, B = b, Half = half, Line = line, Urban = urban });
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
            stamp++;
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
            stamp++;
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
    }
}
