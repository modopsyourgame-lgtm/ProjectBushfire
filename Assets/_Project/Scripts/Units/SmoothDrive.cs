using System;
using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 매끈한 지상 이동(2026-12-14 · 도시 지도 = 게임 러너에서만). 칸 중심을 잇는 꺾은선 대신 모퉁이를 둥글린 선을 따라 가속 · 감속하며 달리고,
    /// 목표 지점에 정확히 선다. 최고 속도는 옛 값 그대로(칸마다 도로 배율) — 가감속 · 모퉁이 감속만큼 도착이 늦어진다.
    ///
    /// <b>시뮬레이션이다</b>(소방차 · 불도저의 실제 위치) — 같은 입력이면 같은 결과(난수 · 실제 시간 없음).
    /// 숲 지도(벤치 · 옛 저장)에서는 아무도 이 클래스를 안 쓴다(부르는 쪽이 <c>grid.City != null</c>로 가른다).
    /// 차선(도로 한쪽)은 그리기만 민다(<see cref="Render.RoadLanes"/>) — 물이 닿는 거리를 흔들지 않게.
    /// </summary>
    public sealed class SmoothDrive
    {
        private readonly List<Vector2> points = new();
        private readonly List<float> distances = new();   // 각 점까지의 누적 거리(칸)
        private readonly List<float> caps = new();        // 각 점에서의 속도 상한 비율(1 = 상한 없음 · 모퉁이는 작다)
        private float travelled;                          // 선 위에서 간 거리
        private float stopDistance;
        private int version;
        private float tickStartTravelled;
        private int tickStartVersion = -1;

        /// <summary>지금 속도(칸/시뮬초). 서 있으면 0.</summary>
        public float Speed { get; private set; }

        /// <summary>이번 선의 목표 지점.</summary>
        public Vector2 Goal { get; private set; }

        public bool HasLine => points.Count >= 2;
        public bool Arrived => HasLine && travelled >= Length - stopDistance - 1e-4f;
        public float Length => distances.Count > 0 ? distances[distances.Count - 1] : 0f;
        /// <summary>선 위에서 지금까지 온 거리(칸).</summary>
        public float Travelled => travelled;

        /// <summary>
        /// 이 거리(선 위)를 넘어 못 간다 — 앞차와 간격을 지키려고 부른 쪽이 매 틱 정한다(2026-12-17). 무한대면 제한 없음.
        /// 상한이 가까우면 거기서 딱 서게 미리 감속한다(도착이 아니다 — <see cref="Arrived"/>는 안 변한다).
        /// </summary>
        public float TravelCap = float.PositiveInfinity;

        /// <summary>선 위 거리 s로 되돌린다(다른 차 몸과 겹치게 되는 걸음을 물릴 때). 속도는 0.</summary>
        public void Rewind(float s)
        {
            travelled = Mathf.Clamp(s, 0f, Length);
            Speed = 0f;
        }

        public float Remaining => Mathf.Max(0f, Length - stopDistance - travelled);
        public IReadOnlyList<Vector2> Points => points;

        /// <summary>선을 버리고 선다.</summary>
        public void Clear()
        {
            points.Clear();
            distances.Clear();
            caps.Clear();
            travelled = 0f;
            Speed = 0f;
            version++;
        }

        /// <summary>움직이지 않은 틱 — 속도를 0으로(선은 남겨 둔다).</summary>
        public void Halt() => Speed = 0f;

        /// <summary>
        /// 새 선을 깐다 — start(지금 자리) → cells[fromIndex..]의 칸 중심 → goal. 지금 속도는 이어 간다(가다가 목표가 바뀌어도 서지 않는다).
        /// 시작 칸 · 목표 칸과 같은 칸의 중심은 뺀다(1칸 안으로 옮길 때 칸 중심을 들르지 않게). 한 줄로 놓인 점은 합친다.
        /// 모퉁이는 반지름 cornerRadius(칸 · 양옆 구간 절반 이하)로 둥글린다.
        /// </summary>
        public void Build(Vector2 start, IReadOnlyList<Vector2Int> cells, int fromIndex, Vector2 goal, float stopDistance,
                          float cornerRadius, float cornerSpeedFraction)
        {
            Vector2 oldDirection = HasLine ? DirectionAt(travelled) : Vector2.zero;
            var raw = new List<Vector2>(16) { start };
            Vector2Int startCell = Vector2Int.FloorToInt(start), goalCell = Vector2Int.FloorToInt(goal);
            if (cells != null)
                for (int i = Mathf.Max(0, fromIndex); i < cells.Count; i++)
                {
                    Vector2Int c = cells[i];
                    if (c == startCell && raw.Count == 1) continue;
                    if (c == goalCell) break;
                    raw.Add(new Vector2(c.x + .5f, c.y + .5f));
                }
            if ((goal - raw[raw.Count - 1]).sqrMagnitude > 1e-6f) raw.Add(goal);

            // 한 줄로 놓인 점 · 거의 겹친 점은 합친다.
            var line = new List<Vector2>(raw.Count) { raw[0] };
            for (int i = 1; i < raw.Count; i++)
            {
                Vector2 p = raw[i];
                if ((p - line[line.Count - 1]).sqrMagnitude < 1e-6f) continue;
                if (line.Count >= 2 && i < raw.Count)
                {
                    Vector2 a = line[line.Count - 2], b = line[line.Count - 1];
                    Vector2 d1 = (b - a).normalized, d2 = (p - b).normalized;
                    if (Vector2.Dot(d1, d2) > .9999f) { line[line.Count - 1] = p; continue; }
                }
                line.Add(p);
            }

            points.Clear();
            caps.Clear();
            points.Add(line[0]);
            caps.Add(1f);
            const int ArcSamples = 6;
            for (int i = 1; i < line.Count - 1; i++)
            {
                Vector2 a = line[i - 1], p = line[i], b = line[i + 1];
                Vector2 din = p - a, dout = b - p;
                float lin = din.magnitude, lout = dout.magnitude;
                float turn = Vector2.Angle(din, dout);
                float r = Mathf.Min(cornerRadius, lin * .5f, lout * .5f);
                if (turn < 3f || r < .02f)
                {
                    points.Add(p);
                    caps.Add(1f);
                    continue;
                }
                Vector2 p1 = p - din / lin * r, p2 = p + dout / lout * r;
                // 45도 이하(계단 같은 대각 길의 한 꺾임)는 거의 안 줄이고, 90도에서 cornerSpeedFraction까지.
                float cap = Mathf.Lerp(1f, cornerSpeedFraction, Mathf.InverseLerp(45f, 90f, turn));
                for (int k = 0; k <= ArcSamples; k++)
                {
                    float t = k / (float)ArcSamples, u = 1f - t;
                    points.Add(u * u * p1 + 2f * u * t * p + t * t * p2);
                    caps.Add(cap);
                }
            }
            if (line.Count >= 2)
            {
                points.Add(line[line.Count - 1]);
                caps.Add(1f);
            }

            distances.Clear();
            float total = 0f;
            for (int i = 0; i < points.Count; i++)
            {
                if (i > 0) total += Vector2.Distance(points[i - 1], points[i]);
                distances.Add(total);
            }
            travelled = 0f;
            this.stopDistance = Mathf.Clamp(stopDistance, 0f, total);
            Goal = goal;
            version++;
            // 가던 방향과 반대쪽으로 새 선이 나면 그 자리에서 선다(속도를 이어 가면 달리던 속도로 홱 뒤돈다).
            if (oldDirection != Vector2.zero && points.Count >= 2 && Vector2.Dot(oldDirection, DirectionAt(0f)) < 0f) Speed = 0f;
        }

        /// <summary>선 위 거리 s에서의 진행 방향(단위 벡터).</summary>
        public Vector2 DirectionAt(float s)
        {
            if (points.Count < 2) return Vector2.zero;
            int i = Mathf.Min(Segment(Mathf.Max(0f, s)), points.Count - 2);
            Vector2 d = points[i + 1] - points[i];
            return d.sqrMagnitude > 1e-8f ? d.normalized : Vector2.zero;
        }

        /// <summary>틱 시작 — 그리기가 이 틱 사이를 선을 따라 메울 수 있게 출발 거리를 적어 둔다.</summary>
        public void MarkTickStart()
        {
            tickStartTravelled = travelled;
            tickStartVersion = version;
        }

        /// <summary>틱 사이 그리기 자리 — 이 틱 동안 선이 안 바뀌었으면 선 위에서, 아니면 false(직선 보간을 쓴다).</summary>
        public bool TryInterpolate(float alpha, out Vector2 point)
        {
            point = default;
            if (!HasLine || tickStartVersion != version) return false;
            point = PointAt(Mathf.Lerp(tickStartTravelled, travelled, Mathf.Clamp01(alpha)));
            return true;
        }

        /// <summary>선 위 거리 s의 점.</summary>
        public Vector2 PointAt(float s)
        {
            if (points.Count == 0) return Goal;
            if (s <= 0f) return points[0];
            int i = Segment(s);
            if (i >= points.Count - 1) return points[points.Count - 1];
            float len = distances[i + 1] - distances[i];
            return len <= 1e-6f ? points[i + 1] : Vector2.Lerp(points[i], points[i + 1], (s - distances[i]) / len);
        }

        private int Segment(float s)
        {
            int lo = 0, hi = distances.Count - 1;
            while (lo < hi - 1)
            {
                int mid = (lo + hi) >> 1;
                if (distances[mid] <= s) lo = mid; else hi = mid;
            }
            return lo;
        }

        /// <summary>
        /// 한 틱(dt 시뮬초) 달린다. maxSpeedAt(점) = 그 자리의 최고 속도(칸/초 — 옛 값 그대로), accel = 가속 · 감속(칸/초²).
        /// 앞의 모퉁이(상한 비율)와 끝(멈출 자리)에 맞춰 미리 감속한다. 도착하면 참이고 자리는 목표(정확히)다.
        /// </summary>
        public bool Advance(ref Vector2 position, Func<Vector2, float> maxSpeedAt, float accel, float dt)
        {
            if (!HasLine) return true;
            float end = Length - stopDistance;
            const int Substeps = 4;
            float h = dt / Substeps;
            for (int step = 0; step < Substeps; step++)
            {
                float left = end - travelled;
                if (left <= 1e-4f) { Finish(ref position); return true; }
                float capLeft = TravelCap < end ? Mathf.Max(0f, TravelCap - travelled) : float.PositiveInfinity;
                Vector2 here = PointAt(travelled);
                float top = Mathf.Max(.01f, maxSpeedAt(here));
                float target = top;
                // 멈출 자리까지 감속.
                target = Mathf.Min(target, Mathf.Sqrt(2f * accel * left));
                if (capLeft < float.PositiveInfinity) target = Mathf.Min(target, Mathf.Sqrt(2f * accel * capLeft));
                // 앞 모퉁이 — 제동 거리 안의 점만 본다.
                float brake = Speed * Speed / (2f * accel) + top * h;
                for (int i = Segment(travelled) + 1; i < points.Count && distances[i] - travelled <= brake; i++)
                {
                    if (caps[i] >= 1f) continue;
                    float ahead = Mathf.Max(0f, distances[i] - travelled);
                    float capSpeed = caps[i] * Mathf.Max(.01f, maxSpeedAt(points[i]));
                    target = Mathf.Min(target, Mathf.Sqrt(capSpeed * capSpeed + 2f * accel * ahead));
                }
                Speed = Speed < target ? Mathf.Min(target, Speed + accel * h) : Mathf.Max(target, Speed - 2f * accel * h);
                float move = Mathf.Max(Speed, accel * h) * h;   // 아주 느려도 기어서 끝에 닿는다
                if (move >= capLeft) { travelled += capLeft; Speed = 0f; continue; }   // 앞차 때문에 막힌 자리에서 선다
                if (move >= left) { Finish(ref position); return true; }
                travelled += move;
            }
            position = PointAt(travelled);
            return false;
        }

        private void Finish(ref Vector2 position)
        {
            travelled = Length - stopDistance;
            position = stopDistance <= 0f ? Goal : PointAt(travelled);
            Speed = 0f;
        }
    }
}
