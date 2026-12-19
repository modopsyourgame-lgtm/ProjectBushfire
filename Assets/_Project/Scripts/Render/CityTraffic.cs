using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    public enum SignalLight { Red = 0, Yellow = 1, Green = 2 }

    /// <summary>
    /// 도시 교통(도시 다시 짓기 B1 · 2026-12-14) — 신호 · 일반 차(승용차 · 버스) · 보행자. <b>그리기 전용</b>: 시뮬 · 장비 · 경로탐색과 무관하고,
    /// 소방차는 신호를 안 본다(출동 중 신호 무시 · 일반 차를 기다리지 않는다 — 겹쳐도 된다).
    ///
    /// 시계는 표시 애니메이션 시계(<c>FireGridRenderer.AnimationDelta</c> — 일시정지 · 메뉴면 0, 배속에 비례, 상한 있음)다. 신호 주기는 그 시계로
    /// 초록 12초 · 노랑 3초 · 모두 빨강 1.5초씩 동서 · 남북이 번갈아(임시 · 1배속에서 1초 = 게임 8초라 초록 = 게임 1.6분). 교차로마다 주기의 시작을
    /// 칸 해시로 어긋낸다. 차는 우측통행 — 진행 방향 오른쪽 차로, 빨강(멈출 수 있으면 노랑도)이면 정지선 앞에 서고, 앞차와 간격을 둔다.
    /// 보행자는 보도로 다니다 신호 교차로에서는 자기 방향이 초록일 때만 횡단보도를 건넌다. 같은 시드 · 같은 시계 열이면 같은 움직임.
    /// </summary>
    public sealed class CityTraffic
    {
        public const float GreenSeconds = 12f, YellowSeconds = 3f, AllRedSeconds = 1.5f;
        public const float Cycle = 2f * (GreenSeconds + YellowSeconds + AllRedSeconds);
        public const int CarLimit = 40, WalkerLimit = 40;
        /// <summary>한 대가 이만큼(초) 계속 서 있으면 서로 막힌 것으로 보고 치운다 — 신호 한 주기(33초)보다 길게. 표시용 교통이라 교착이 화면에 남지 않게 하는 안전판.</summary>
        public const float StuckLimitSeconds = 45f;
        /// <summary>안전판이 치운 차 수(검사용).</summary>
        public int StuckRemovals { get; private set; }
        /// <summary>검사용 — 안전판이 치운 차의 자리 기록(처음 40건).</summary>
        public readonly List<string> StuckLog = new();
        public const float SidewalkOffsetCells = .46f, CarGapMeters = 2.5f;   // .42 → .46 — 간선이 16m로 넓어져 보도 걷는 선이 연석(8.3m) 바깥으로(2026-12-17)
        private const float SpawnInterval = .35f, Accel = 1.6f;
        private static readonly Vector2Int[] Four = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

        public struct Car
        {
            public bool Active, Bus;
            /// <summary>서 있던 시간(초) — 신호 · 앞차 때문이 아니라 교차로에서 서로 막혀 45초 넘게 못 움직이면 치운다(<see cref="StuckLimitSeconds"/>).</summary>
            public float StuckSeconds;
            public Vector2Int Back, From, To, Next;
            public bool HasNext;
            public float Progress, Speed, Cruise, LaneMeters, HalfLength;
            public Vector2 Position, Direction;
            public float Yaw;
            /// <summary>검사용 — 지난 걸음에서 빨강 · 노랑 때문에 선 정지선(없으면 null).</summary>
            public Vector2Int? HeldAt;
        }

        public struct Walker
        {
            public bool Active, Waiting;
            public Vector2Int From, To;
            public int Side;   // 진행 축에 수직인 월드 방향의 부호(+1 = 북 · 동)
            public float Progress, Speed, Stride;
            public Vector2 Position;
            public float Yaw;
        }

        private readonly Car[] cars = new Car[CarLimit];
        private readonly Walker[] walkers = new Walker[WalkerLimit];
        private FireGrid grid;
        private CityLayout city;
        private float cellMeters = 20f;
        private System.Random random;
        private readonly Dictionary<Vector2Int, float> signalOffset = new();
        private readonly HashSet<Vector2Int> intersections = new();
        private float spawnIn;
        private RectInt spawnView;
        private readonly List<Vector2Int> visibleRoads = new();

        public float Clock { get; private set; }
        /// <summary>검사용 — 차 · 보행자를 스스로 채우지 않는다.</summary>
        public bool SpawnEnabled { get; set; } = true;
        /// <summary>검사 대조군 — 신호를 안 본다(정지선 검사가 ✘를 낼 수 있는지 보이려고).</summary>
        public bool IgnoreSignalsForTest { get; set; }
        public void SetClockForTest(float clock) => Clock = clock;
        public IReadOnlyList<Car> Cars => cars;
        public IReadOnlyList<Walker> Walkers => walkers;
        public bool Bound => city != null;

        public void Bind(FireGrid world, SimConfig config, int seed)
        {
            grid = world;
            city = world?.City != null && world.City.GeneratorVersion >= 2 ? world.City : null;
            cellMeters = config != null ? config.CellSizeMeters : 20f;
            random = new System.Random(unchecked(seed * 7919 ^ 0x5ca1ab1e));
            signalOffset.Clear();
            intersections.Clear();
            StuckRemovals = 0;
            StuckLog.Clear();
            Array.Clear(cars, 0, cars.Length);
            Array.Clear(walkers, 0, walkers.Length);
            Clock = 0f;
            spawnIn = 0f;
            spawnView = default;
            if (city == null) return;
            foreach (Intersection i in city.Intersections) intersections.Add(i.Cell);
            foreach (Intersection i in city.Intersections)
                if (i.Signal) signalOffset[i.Cell] = (uint)(i.Cell.x * 73856093 ^ i.Cell.y * 19349663) % 1000 / 1000f * Cycle;
        }

        public bool IsSignal(Vector2Int cell) => signalOffset.ContainsKey(cell);
        public bool IsIntersection(Vector2Int cell) => intersections.Contains(cell);

        /// <summary>교차로 칸 · 진행 방향(교차로로 들어가는 쪽)의 신호. 신호 교차로가 아니면 초록.</summary>
        public SignalLight LightFor(Vector2Int intersection, Vector2 travel) => LightAt(intersection, travel, Clock);

        public SignalLight LightAt(Vector2Int intersection, Vector2 travel, float clock)
        {
            if (!signalOffset.TryGetValue(intersection, out float offset)) return SignalLight.Green;
            bool eastWest = Mathf.Abs(travel.x) >= Mathf.Abs(travel.y);
            float t = Mathf.Repeat(clock + offset, Cycle);
            float half = Cycle * .5f;
            float local = eastWest ? t : Mathf.Repeat(t - half, Cycle);   // 동서는 주기 앞 절반, 남북은 뒤 절반이 제 차례
            if (local < GreenSeconds) return SignalLight.Green;
            if (local < GreenSeconds + YellowSeconds) return SignalLight.Yellow;
            return SignalLight.Red;
        }

        private RoadClass ClassAt(Vector2Int c) => city.RoadClassAt(c.x, c.y);
        private bool Drivable(Vector2Int c) => ClassAt(c) is RoadClass.Arterial or RoadClass.Collector or RoadClass.Alley && !grid.IsWater(c.x, c.y);
        private bool Walkable(Vector2Int c) => Drivable(c);

        // ── 한 걸음 ─────────────────────────────────────────────

        /// <summary>시계를 dt만큼 민다(0이면 아무것도 안 움직인다). view 안에 차 · 보행자를 채운다.</summary>
        public void Step(float dt, RectInt view)
        {
            if (city == null) return;
            dt = Mathf.Clamp(dt, 0f, .1f);
            if (dt <= 0f) return;
            Clock += dt;
            spawnIn -= dt;
            if (SpawnEnabled && spawnIn <= 0f && view.width > 0 && view.height > 0)
            {
                spawnIn = SpawnInterval;
                if (view != spawnView) { spawnView = view; FillVisible(view); }
                FillCars();
                FillWalkers();
            }
            RectInt keep = new(view.xMin - 3, view.yMin - 3, view.width + 6, view.height + 6);
            for (int i = 0; i < cars.Length; i++) StepCar(ref cars[i], i, dt, keep);
            for (int i = 0; i < walkers.Length; i++) StepWalker(ref walkers[i], dt, keep);
        }

        private void FillVisible(RectInt view)
        {
            visibleRoads.Clear();
            for (int y = Mathf.Max(0, view.yMin); y < Mathf.Min(grid.Height, view.yMax); y++)
                for (int x = Mathf.Max(0, view.xMin); x < Mathf.Min(grid.Width, view.xMax); x++)
                    if (Drivable(new Vector2Int(x, y)) && !IsSignal(new Vector2Int(x, y))) visibleRoads.Add(new Vector2Int(x, y));
        }

        private void FillCars()
        {
            if (visibleRoads.Count == 0) return;
            int desired = Mathf.Clamp(visibleRoads.Count / 8, 1, CarLimit);
            int active = 0;
            foreach (Car c in cars) if (c.Active) active++;
            for (int i = 0; i < cars.Length && active < desired; i++)
            {
                if (cars[i].Active) continue;
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    Vector2Int start = visibleRoads[random.Next(visibleRoads.Count)];
                    if (!grid.InBounds(start.x, start.y) || !Safe(start) || !ChooseNext(start, start, out Vector2Int to)) continue;
                    if (Occupied(start, to)) continue;
                    bool bus = random.Next(10) == 0 && ClassAt(start) != RoadClass.Alley;
                    SpawnCar(i, start, to, bus, Mathf.Lerp(.42f, .62f, (float)random.NextDouble()), random.Next(2) == 0);
                    active++;
                    break;
                }
            }
        }

        /// <summary>차 하나를 놓는다(검사도 부른다). outerLane — 간선에서 바깥 차로.</summary>
        public void SpawnCar(int slot, Vector2Int from, Vector2Int to, bool bus, float cruise, bool outerLane, float progress = 0f)
        {
            bool hasNext = ChooseNext(to, from, out Vector2Int after);
            cars[slot] = new Car
            {
                Active = true, Bus = bus, From = from, To = to, Back = from - (to - from), Next = after, HasNext = hasNext,
                Progress = progress, Speed = 0f, Cruise = bus ? cruise * .85f : cruise,
                LaneMeters = LaneFor(ClassAt(from), bus || outerLane),
                HalfLength = (bus ? 12f : 4.7f) * .5f / cellMeters,
                Direction = to - from,
                Yaw = Mathf.Atan2(to.x - from.x, to.y - from.y) * Mathf.Rad2Deg,
            };
            cars[slot].Position = PositionOf(cars[slot]);
        }

        public static float LaneFor(RoadClass c, bool outer) => c == RoadClass.Arterial && !outer ? 2f : CityStreets.RightLaneMeters(c);

        private bool Occupied(Vector2Int from, Vector2Int to)
        {
            foreach (Car c in cars)
                if (c.Active && (c.From == from || c.To == from)) return true;
            return false;
        }

        private bool ChooseNext(Vector2Int from, Vector2Int previous, out Vector2Int next)
        {
            next = default;
            Vector2Int straight = from + (from - previous);
            if (previous != from && Drivable(straight) && random.Next(4) != 0) { next = straight; return true; }
            int first = random.Next(4);
            for (int k = 0; k < 4; k++)
            {
                Vector2Int candidate = from + Four[(first + k) % 4];
                if (candidate == previous || !Drivable(candidate)) continue;
                next = candidate;
                return true;
            }
            if (previous != from && Drivable(previous)) { next = previous; return true; }
            return false;
        }

        /// <summary>정지선(진행 방향으로 들어갈 신호 교차로 칸의 가장자리 앞)까지 남은 거리(칸). 앞 두 칸 안에 빨강 · 노랑 신호가 없으면 무한대.</summary>
        public float DistanceToRedStop(in Car car, out Vector2Int? at)
        {
            at = null;
            float stop = CityStreets.StopLineCells;
            float toTo = 1f - car.Progress;
            if (IsSignal(car.To) && Holds(car.To, car.To - car.From, toTo - stop - car.HalfLength))
            {
                at = car.To;
                return toTo - stop - car.HalfLength;
            }
            // 교차로 건너편에 들어갈 자리가 없으면(막힌 줄이 교차로까지 닿았다) 정지선 앞에서 기다린다 — 교차로 안에서 서로 막히지 않게(2026-12-17).
            if (WaitForExitRoom && IsIntersection(car.To) && car.HasNext && toTo - stop - car.HalfLength > -.02f && ExitBlocked(car))
            {
                at = car.To;
                return toTo - stop - car.HalfLength;
            }
            if (car.HasNext && IsSignal(car.Next) && Holds(car.Next, car.Next - car.To, toTo + 1f - stop - car.HalfLength))
            {
                at = car.Next;
                return toTo + 1f - stop - car.HalfLength;
            }
            return float.PositiveInfinity;
        }

        /// <summary>끄면 옛 규칙(교차로 건너편이 막혀도 들어간다) — 검사의 대조군.</summary>
        public bool WaitForExitRoom { get; set; } = true;

        /// <summary>
        /// 이 차가 들어갈 교차로(car.To)에서 나갈 길(car.Next)에 자리가 없나 — 교차로에서 나가는 쪽 칸에 서 있거나 거의 못 움직이는 차가 있으면 참.
        /// 움직이는 차는 곧 비켜 주므로 세지 않는다(속도 .25칸/초 아래만).
        /// </summary>
        private bool ExitBlocked(in Car car)
        {
            Vector2Int x = car.To, exit = car.Next;
            foreach (Car c in cars)
            {
                if (!c.Active || c.Speed > .25f) continue;
                if (c.From == x && c.To == exit && c.Progress < .8f) return true;          // 교차로를 막 나온 차가 서 있다
                if (c.From == exit && c.Progress < .45f && c.To != x) return true;          // 건너편 칸 머리에 줄이 닿았다
            }
            return false;
        }

        /// <summary>신호 때문에 서야 하나 — 빨강이면 정지선 앞(아직 안 넘었으면), 노랑이면 넉넉히 설 수 있을 때만.</summary>
        private bool Holds(Vector2Int intersection, Vector2 travel, float distance)
        {
            if (IgnoreSignalsForTest || distance < -.02f) return false;          // 이미 정지선을 넘었다 — 그대로 간다
            SignalLight light = LightFor(intersection, travel);
            return light == SignalLight.Red || light == SignalLight.Yellow && distance > .15f;
        }

        private void LogStuck(in Car car, int index)
        {
            if (StuckLog.Count >= 40) return;
            string near = "";
            for (int j = 0; j < cars.Length; j++)
            {
                if (j == index || !cars[j].Active || Vector2.Distance(cars[j].Position, car.Position) > 1.6f) continue;
                near += $" #{j}[{cars[j].From}→{cars[j].To}→{(cars[j].HasNext ? cars[j].Next.ToString() : "끝")} p{cars[j].Progress:F2} v{cars[j].Speed:F2}]";
            }
            StuckLog.Add($"#{index} {car.From}→{car.To}→{(car.HasNext ? car.Next.ToString() : "끝")} p{car.Progress:F2} 교차로 {IsIntersection(car.To)}/{IsIntersection(car.From)} 신호 {IsSignal(car.To)} 주변:{near}");
        }

        private void StepCar(ref Car car, int index, float dt, RectInt keep)
        {
            if (!car.Active) return;
            if (!keep.Contains(car.From) || !Safe(car.From) || !Safe(car.To)) { car.Active = false; return; }

            if (car.StuckSeconds > StuckLimitSeconds) { LogStuck(in car, index); car.Active = false; car.StuckSeconds = 0f; StuckRemovals++; return; }
            float allowed = float.PositiveInfinity;
            float stop = DistanceToRedStop(car, out Vector2Int? holdAt);
            if (stop < allowed) allowed = stop;
            car.HeldAt = holdAt;
            float gap = GapAhead(car, index);
            if (gap < allowed) allowed = gap;

            float target = car.Cruise;
            if (allowed < 1.2f) target = Mathf.Min(target, Mathf.Max(0f, allowed) * 1.4f);
            car.Speed = Mathf.MoveTowards(car.Speed, target, Accel * dt);
            car.StuckSeconds = car.Speed < .01f ? car.StuckSeconds + dt : 0f;
            float move = Mathf.Min(car.Speed * dt, Mathf.Max(0f, allowed));
            car.Progress += move;
            while (car.Progress >= 1f)
            {
                if (!car.HasNext) { car.Active = false; return; }
                car.Progress -= 1f;
                car.Back = car.From;
                car.From = car.To;
                car.To = car.Next;
                car.HasNext = ChooseNext(car.To, car.From, out car.Next);
                car.LaneMeters = LaneFor(ClassAt(car.From), car.Bus || car.LaneMeters > 2f);
            }
            Vector2 before = car.Position;
            car.Position = PositionOf(car);
            Vector2 heading = car.Position - before;
            if (heading.sqrMagnitude > 1e-8f) car.Yaw = Mathf.MoveTowardsAngle(car.Yaw, Mathf.Atan2(heading.x, heading.y) * Mathf.Rad2Deg, 360f * dt);
        }

        /// <summary>같은 차로 앞차까지 가도 되는 거리(칸) — 두 차의 반 길이 + 간격을 뺀 값.</summary>
        private float GapAhead(in Car car, int index)
        {
            // 지금 달리는 구간의 방향 — 옛 코드는 태어날 때의 방향(Direction)을 계속 써서 모퉁이를 돈 차끼리 서로 앞차로 보고 마주 서던 게 교착의 원인이었다(2026-12-17).
            Vector2 dir = car.To != car.From ? ((Vector2)(car.To - car.From)).normalized : Vector2.up;
            float best = float.PositiveInfinity;
            for (int j = 0; j < cars.Length; j++)
            {
                if (j == index || !cars[j].Active) continue;
                if ((cars[j].To - cars[j].From) == -(car.To - car.From)) continue;
                // 가로지르는 차(구간이 직각)는 내 앞차가 아니다 — 내가 갈 다음 구간으로 먼저 들어선 차만 앞차로 센다.
                Vector2Int mine = car.To - car.From, theirs = cars[j].To - cars[j].From;
                if (mine.x * theirs.x + mine.y * theirs.y == 0 && !(car.HasNext && cars[j].From == car.To && cars[j].To == car.Next)) continue;         // 마주 오는 차는 반대 차로 — 앞차가 아니다(모퉁이에서 가까워 보여 서로 서던 것)
                Vector2 rel = cars[j].Position - car.Position;
                float along = Vector2.Dot(rel, dir);
                if (along <= 0f || along > 2f) continue;
                float lateral = Mathf.Abs(rel.x * dir.y - rel.y * dir.x);
                if (lateral > .12f) continue;
                float free = along - car.HalfLength - cars[j].HalfLength - CarGapMeters / cellMeters;
                if (free < best) best = free;
            }
            return best;
        }

        /// <summary>차의 자리 — 칸 중심을 이은 모퉁이 곡선(이차) + 진행 방향 오른쪽 차로.</summary>
        public Vector2 PositionOf(in Car car)
        {
            Vector2 C(Vector2Int c) => new(c.x + .5f, c.y + .5f);
            Vector2Int next = car.HasNext ? car.Next : car.To + (car.To - car.From);
            Vector2 p0, c, p2;
            float t;
            if (car.Progress < .5f) { p0 = (C(car.Back) + C(car.From)) * .5f; c = C(car.From); p2 = (C(car.From) + C(car.To)) * .5f; t = .5f + car.Progress; }
            else { p0 = (C(car.From) + C(car.To)) * .5f; c = C(car.To); p2 = (C(car.To) + C(next)) * .5f; t = car.Progress - .5f; }
            float u = 1f - t;
            Vector2 direction = 2f * u * (c - p0) + 2f * t * (p2 - c);
            if (direction.sqrMagnitude < 1e-8f) direction = car.To - car.From;
            direction.Normalize();
            Vector2 right = new(direction.y, -direction.x);
            return u * u * p0 + 2f * u * t * c + t * t * p2 + right * (car.LaneMeters / cellMeters);
        }

        // ── 보행자 ─────────────────────────────────────────────

        private void FillWalkers()
        {
            if (visibleRoads.Count == 0) return;
            int desired = Mathf.Clamp(visibleRoads.Count / 10, 1, WalkerLimit);
            int active = 0;
            foreach (Walker w in walkers) if (w.Active) active++;
            for (int i = 0; i < walkers.Length && active < desired; i++)
            {
                if (walkers[i].Active) continue;
                Vector2Int start = visibleRoads[random.Next(visibleRoads.Count)];
                Vector2Int dir = Four[random.Next(4)];
                if (!Walkable(start + dir) || !Safe(start)) continue;
                SpawnWalker(i, start, start + dir, random.Next(2) == 0 ? 1 : -1, Mathf.Lerp(.06f, .1f, (float)random.NextDouble()));
                active++;
            }
        }

        public void SpawnWalker(int slot, Vector2Int from, Vector2Int to, int side, float speed, float progress = 0f)
        {
            walkers[slot] = new Walker { Active = true, From = from, To = to, Side = side, Speed = speed, Progress = progress, Stride = (float)random.NextDouble() * 6f };
            walkers[slot].Position = WalkerPosition(walkers[slot]);
        }

        /// <summary>보행자가 이 걸음에서 건너는 신호 교차로의 차도 가장자리 직전까지 진행도(없으면 1).</summary>
        public float WalkerWaitProgress(in Walker w, out Vector2Int? signal)
        {
            signal = null;
            if (!IsSignal(w.To)) return float.PositiveInfinity;
            signal = w.To;
            // 건너는 길 = 진행 축에 수직인 도로 — 그 길의 아스팔트 반폭(칸) 앞에서 기다린다.
            Vector2Int travel = w.To - w.From;
            Vector2Int cross = new(travel.y, travel.x);
            RoadClass crossing = ClassAt(w.To + cross) != RoadClass.None ? ClassAt(w.To + cross) : ClassAt(w.To - cross);
            float half = CityStreets.AsphaltMeters(crossing == RoadClass.None ? RoadClass.Collector : crossing) * .5f / cellMeters;
            return 1f - half - .06f;
        }

        private void StepWalker(ref Walker w, float dt, RectInt keep)
        {
            if (!w.Active) return;
            if (!keep.Contains(w.From) || !Safe(w.From) || !Safe(w.To)) { w.Active = false; return; }
            float wait = WalkerWaitProgress(w, out Vector2Int? signal);
            float next = w.Progress + w.Speed * dt;
            w.Waiting = false;
            if (signal is Vector2Int s && w.Progress <= wait + .001f && next > wait && LightFor(s, w.To - w.From) != SignalLight.Green)
            {
                next = wait;
                w.Waiting = true;
            }
            w.Progress = next;
            w.Stride += w.Waiting ? 0f : w.Speed * dt * 35f;
            while (w.Progress >= 1f)
            {
                w.Progress -= 1f;
                Vector2Int travel = w.To - w.From;
                Vector2Int ahead = w.To + travel;
                if (Walkable(ahead) && random.Next(6) != 0) { w.From = w.To; w.To = ahead; }
                else { Vector2Int back = w.From; w.From = w.To; w.To = back; }   // 길 끝 · 가끔 — 돌아선다(보도 같은 쪽)
            }
            w.Position = WalkerPosition(w);
            Vector2 d = w.To - w.From;
            w.Yaw = Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg;
        }

        public Vector2 WalkerPosition(in Walker w)
        {
            Vector2 a = new(w.From.x + .5f, w.From.y + .5f), b = new(w.To.x + .5f, w.To.y + .5f);
            Vector2 travel = b - a;
            Vector2 side = Mathf.Abs(travel.x) >= Mathf.Abs(travel.y) ? new Vector2(0f, w.Side) : new Vector2(w.Side, 0f);
            float offset = SidewalkOffsetCells;
            // 생성기 v8 — 보도는 차도 옆 3m 띠라 걷는 선이 길 등급마다 다르다(보조 6.3m · 간선 9.15m). 신호 교차로 칸은 큰 길 등급이라 건너는 동안은 걷던 길의 선을 지킨다(건널목이 그 선 위에 있다).
            if (city != null && city.SidewalkMeters > 0f)
                offset = Mathf.Lerp(WalkLineCells(w.From, w.To), WalkLineCells(w.To, w.From), w.Progress);
            return Vector2.Lerp(a, b, w.Progress) + side * offset;
        }

        private float WalkLineCells(Vector2Int cell, Vector2Int other)
        {
            RoadClass c = ClassAt(IsSignal(cell) && !IsSignal(other) ? other : cell);
            if (c is RoadClass.None or RoadClass.Rural) c = RoadClass.Collector;
            return RoadGeometry.SidewalkLineMeters(c, city.SidewalkMeters) / cellMeters;
        }

        private bool Safe(Vector2Int cell)
        {
            for (int y = cell.y - 1; y <= cell.y + 1; y++)
                for (int x = cell.x - 1; x <= cell.x + 1; x++)
                {
                    if (!grid.InBounds(x, y)) continue;
                    CellState state = grid.GetCell(x, y).state;
                    if (state is CellState.Igniting or CellState.Burning or CellState.Smouldering) return false;
                    if (grid.Buildings?.AtCell(x, y) is { IsBurning: true }) return false;
                }
            return true;
        }

        // ── 그리기 ─────────────────────────────────────────────

        private readonly MeshyBatcher batcher = new();
        private readonly CrowdRenderer crowd = new();
        /// <summary>마지막 그리기에서 보행자에 쓴 모델 이름(검사용).</summary>
        public string WalkerModelName { get; private set; } = "";
        /// <summary>성능 측정용 — 보행자를 안 그린다.</summary>
        internal bool WalkersHidden { get; set; }
        /// <summary>이 화면 높이(픽셀)보다 작은 보행자는 안 그린다.</summary>
        public const float WalkerMinPixels = 4f;
        private Mesh walkerMesh;
        private Material walkerMaterial;
        private readonly List<Matrix4x4> walkerMatrices = new();
        private readonly Matrix4x4[] buffer = new Matrix4x4[1023];
        public int DrawnCars { get; private set; }
        public int DrawnWalkers { get; private set; }

        public void Draw(Camera camera, int layer, Transform terrain, Func<float, float, float> surface, FirePalette palette)
        {
            DrawnCars = DrawnWalkers = 0;
            if (city == null || camera == null) return;
            Matrix4x4 toWorld = terrain != null ? terrain.localToWorldMatrix : Matrix4x4.identity;
            MeshyModel sedan = MeshyLibrary.Get("car_sedan"), bus = MeshyLibrary.Get("city_bus");
            batcher.Clear();
            Vector3 cameraAt = camera.transform.position;
            foreach (Car car in cars)
            {
                if (!car.Active) continue;
                MeshyModel model = car.Bus ? bus : sedan;
                if (model == null) continue;
                Vector3 local = new(car.Position.x * cellMeters, surface(car.Position.x, car.Position.y) + CityStreets.AsphaltLift, car.Position.y * cellMeters);
                Matrix4x4 placement = toWorld * Matrix4x4.TRS(local, Quaternion.Euler(0f, car.Yaw, 0f), Vector3.one);
                Vector3 world = placement.MultiplyPoint3x4(Vector3.zero);
                int lod = MeshyLibrary.LodFor(model, MeshyLibrary.ProjectedPixels(cameraAt, camera.fieldOfView, camera.pixelHeight, world, model.sizeMeters.magnitude));
                batcher.Add(model, lod, placement);
                DrawnCars++;
            }
            batcher.Flush(layer);
            if (WalkersHidden) return;

            if (CrowdModel.Get("civilian") is CrowdModel civilian)
            {
                DrawCivilians(civilian, camera, layer, toWorld, surface);
                return;
            }
            WalkerModelName = "box";
            if (palette == null) return;
            walkerMesh ??= BuildWalkerMesh();
            if (walkerMaterial == null)
            {
                walkerMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "City Walker", enableInstancing = true };
                walkerMaterial.SetColor("_BaseColor", palette.CityWalkerColor);
            }
            walkerMatrices.Clear();
            foreach (Walker w in walkers)
            {
                if (!w.Active) continue;
                float bob = w.Waiting ? 0f : .05f * (1f + Mathf.Sin(w.Stride));
                Vector3 local = new(w.Position.x * cellMeters, surface(w.Position.x, w.Position.y) + CityStreets.CurbHeight + bob, w.Position.y * cellMeters);
                walkerMatrices.Add(toWorld * Matrix4x4.TRS(local, Quaternion.Euler(0f, w.Yaw, 0f), Vector3.one));
                DrawnWalkers++;
            }
            var parameters = new RenderParams(walkerMaterial) { layer = layer, shadowCastingMode = ShadowCastingMode.On, worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f) };
            for (int offset = 0; offset < walkerMatrices.Count; offset += buffer.Length)
            {
                int count = Mathf.Min(buffer.Length, walkerMatrices.Count - offset);
                walkerMatrices.CopyTo(offset, buffer, 0, count);
                Graphics.RenderMeshInstanced(parameters, walkerMesh, 0, buffer, count);
            }
        }

        private void DrawCivilians(CrowdModel model, Camera camera, int layer, Matrix4x4 toWorld, Func<float, float, float> surface)
        {
            WalkerModelName = model.name;
            float walkSpeed = model.TryClip("walk", out CrowdModel.Clip walk) && walk.speed > 0f ? walk.speed : 1.4f;
            Quaternion front = Quaternion.Euler(0f, model.yawOffset, 0f);
            Vector3 cameraAt = camera.transform.position;
            foreach (Walker w in walkers)
            {
                if (!w.Active) continue;
                Vector3 local = new(w.Position.x * cellMeters, surface(w.Position.x, w.Position.y) + CityStreets.CurbHeight, w.Position.y * cellMeters);
                Matrix4x4 matrix = toWorld * Matrix4x4.TRS(local, Quaternion.Euler(0f, w.Yaw, 0f) * front, Vector3.one);
                if (MeshyLibrary.ProjectedPixels(cameraAt, camera.fieldOfView, camera.pixelHeight, matrix.GetPosition(), model.heightMeters) < WalkerMinPixels)
                    continue;
                // 걷기는 걸은 거리에 맞춘다(발이 안 미끄러짐). 신호에 서면 서 있기.
                float time = w.Waiting ? Clock + w.Stride : w.Stride / 35f * cellMeters / walkSpeed;
                crowd.Add(model, model.Frame(w.Waiting ? "idle" : "walk", time), matrix);
                DrawnWalkers++;
            }
            crowd.Flush(camera, layer);
        }

        /// <summary>만든 메시 · 재질을 놓는다(렌더러가 사라질 때). 다시 그리면 새로 만든다.</summary>
        public void Release()
        {
            crowd.Release();
            if (walkerMesh != null) Discard(walkerMesh);
            if (walkerMaterial != null) Discard(walkerMaterial);
            walkerMesh = null;
            walkerMaterial = null;
        }

        /// <summary>보행자 — 몸통 상자 + 머리 상자(높이 1.75m · 표시용).</summary>
        private static Mesh BuildWalkerMesh()
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            void Box(Vector3 center, Vector3 size)
            {
                Vector3 h = size * .5f;
                int i = vertices.Count;
                for (int k = 0; k < 8; k++)
                    vertices.Add(center + new Vector3((k & 1) == 0 ? -h.x : h.x, (k & 2) == 0 ? -h.y : h.y, (k & 4) == 0 ? -h.z : h.z));
                int[] faces = { 0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5 };
                for (int f = 0; f < 6; f++)
                {
                    int a = i + faces[f * 4], b = i + faces[f * 4 + 1], c = i + faces[f * 4 + 2], d = i + faces[f * 4 + 3];
                    triangles.AddRange(new[] { a, b, c, a, c, d });
                }
            }
            Box(new Vector3(0f, .75f, 0f), new Vector3(.5f, 1.5f, .32f));
            Box(new Vector3(0f, 1.62f, 0f), new Vector3(.28f, .28f, .28f));
            var mesh = new Mesh { name = "City Walker" };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>플레이 중이면 Destroy, 에디터 배치 검사면 DestroyImmediate(Destroy는 편집 모드에서 오류를 찍는다).</summary>
        private static void Discard(UnityEngine.Object owned)
        {
            if (owned == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(owned);
            else UnityEngine.Object.DestroyImmediate(owned);
        }
    }
}
