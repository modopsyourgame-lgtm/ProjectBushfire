using System;
using System.Collections.Generic;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;
using static Bushfire.Render.FireLookMath;

namespace Bushfire.Render
{
    /// <summary>
    /// 물의 모습(B3 · 2026-12-17 · 표시 전용). 소방차 물줄기 — 노즐에서 대상까지 포물선을 그리는 띠 + 흐르는 물방울, 끝에서 물보라(불이 있으면 수증기).
    /// 헬기 · 항공기 투하 — 하늘에서 물 커튼이 쏟아지고 땅에 닿으면 물보라와 수증기. 물을 맞은 건물은 잠시 「젖음」으로 표시돼 그 건물의 불길이 작아지고 수증기가 오른다.
    /// 시뮬은 안 건드린다 — 트럭의 <see cref="FireTruck.WaterFlowThisTick"/> · 항공기의 <see cref="Aircraft.DropSerial"/>을 읽기만 한다.
    /// </summary>
    internal sealed class WaterLook
    {
        internal const float DropSeconds = 3.2f, FallSeconds = .9f, WetHoldSeconds = 1.6f, DropWetSeconds = 5f;
        /// <summary>한꺼번에 보이는 투하 수 — 비행기는 한 번에 60칸까지 긋는다(2026-12-25 · 전에는 24라 앞부분이 지워졌다).</summary>
        private const int MaxDrops = 128;
        /// <summary>낙하 시간의 기준 높이(m) — 이 높이에서 <see cref="FallSeconds"/>, 더 높으면 √에 비례해 길게.</summary>
        private const float FallReferenceMeters = 38f;

        /// <summary>투하 하나. From = 물이 떠난 기체 바닥(세계) — 고정 높이가 아니라 그 순간 그려진 자리(2026-12-25).</summary>
        internal struct Drop { public Vector3 Center, From; public float Radius, Born, Fall; public bool Retardant, Hot, Line; public uint Seed; }

        private readonly List<Drop> drops = new();
        private readonly Dictionary<Aircraft, int> serials = new();
        private readonly Dictionary<int, float> wetUntil = new();
        private readonly List<int> expired = new();

        internal int ActiveStreams { get; private set; }
        internal int ActiveDrops => drops.Count;
        internal IReadOnlyList<Drop> Drops => drops;
        /// <summary>항공기 그림 — 동체 바닥 높이(세계 y) · 옆으로 밀려 그려진 양(칸) · 틱 사이 비율(음수면 보간 없음).</summary>
        internal Func<Aircraft, (bool ok, float bellyY, Vector2 nudge, float alpha)> AircraftAt;
        internal int SplashParticles { get; private set; }

        internal void Reset() { drops.Clear(); serials.Clear(); wetUntil.Clear(); aims.Clear(); }

        // ── 겨냥(2026-12-25 claude/spray-aim) — 건물 겉면의 불 자리 ──
        internal const float RetargetSeconds = .5f;
        internal Func<int, BuildingShape> ShapeOf;
        /// <summary>그 건물에서 지금 타는 불 자리(세계 · 겉면 위).</summary>
        internal Func<int, IReadOnlyList<SurfacePoint>> SitesOf;

        internal struct Aim
        {
            public int Building;
            public int Key;
            public WaterAim.Result Chosen;
            public Vector3 From, Shown, FromNormal, Normal;
            public float Peak, Since, LastSeen;
        }

        private readonly Dictionary<FireTruck, Aim> aims = new();
        private readonly Dictionary<int, int> shareOf = new();
        private readonly List<FireTruck> staleAims = new();
        private readonly List<BuildingShape> blockers = new();
        private readonly HashSet<int> blockerSeen = new();

        /// <summary>이 차가 지금 겨누는 점(세계) — 사다리 끝이 같은 점을 본다 · 검사.</summary>
        internal bool TryAimOf(FireTruck truck, out Aim aim) => aims.TryGetValue(truck, out aim);

        /// <summary>노즐과 건물 사이의 다른 건물(무너진 것은 뺀다).</summary>
        internal static void CollectBlockers(BuildingFires fires, Building own, Vector2 from, Func<int, BuildingShape> shapeOf,
                                             HashSet<int> seen, List<BuildingShape> into)
        {
            seen.Clear();
            into.Clear();
            RectInt r = own.Footprint;
            int x0 = Mathf.FloorToInt(Mathf.Min(from.x, r.xMin)) - 1, x1 = Mathf.CeilToInt(Mathf.Max(from.x, r.xMax)) + 1;
            int y0 = Mathf.FloorToInt(Mathf.Min(from.y, r.yMin)) - 1, y1 = Mathf.CeilToInt(Mathf.Max(from.y, r.yMax)) + 1;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    Building other = fires.AtCell(x, y);
                    if (other == null || other.Id == own.Id || other.State == BuildingState.Collapsed || !seen.Add(other.Id)) continue;
                    BuildingShape shape = shapeOf(other.Id);
                    if (shape != null) into.Add(shape);
                }
        }

        /// <summary>겨냥을 정하고 0.5초에 걸쳐 옮긴다. 입력(노즐 · 불 자리 · 층 · 순번)이 그대로면 지난 선택을 쓴다.</summary>
        private Aim Resolve(FireLookFrame f, FireTruck truck, Building b, BuildingFires fires, Vector3 aimFrom, Vector3 nozzle,
                            float aimY, int share, float now)
        {
            IReadOnlyList<SurfacePoint> sites = SitesOf?.Invoke(b.Id);
            int key = HashCode.Combine(Vector3Int.RoundToInt(aimFrom * 2f), Vector3Int.RoundToInt(nozzle), sites?.Count ?? 0, b.FireFloor, share, b.State);
            bool known = aims.TryGetValue(truck, out Aim aim) && aim.Building == b.Id;
            BuildingShape own = ShapeOf(b.Id);
            if (!known || aim.Key != key)
            {
                CollectBlockers(fires, b, truck.Position, ShapeOf, blockerSeen, blockers);
                WaterAim.Result chosen = WaterAim.Choose(own, sites, aimFrom, aimY, share, blockers);
                float peak = (nozzle - aimFrom).sqrMagnitude < .25f ? chosen.Peak : WaterAim.PeakFor(own, blockers, nozzle, chosen.Target);
                if (!known) aim = new Aim { Building = b.Id, From = chosen.Target, Shown = chosen.Target, FromNormal = chosen.Normal, Normal = chosen.Normal, Since = now };
                else if ((chosen.Target - aim.Chosen.Target).sqrMagnitude > .09f)
                {
                    aim.From = aim.Shown;
                    aim.FromNormal = aim.Normal;
                    aim.Since = now;
                }
                aim.Chosen = chosen;
                aim.Peak = peak;
                aim.Key = key;
            }
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((now - aim.Since) / RetargetSeconds));
            aim.Shown = Vector3.Lerp(aim.From, aim.Chosen.Target, k);
            aim.Normal = Vector3.Slerp(aim.FromNormal, aim.Chosen.Normal, k);
            // 옮기는 중에도 끝은 겉면 위에 둔다(허공 · 건물 속 금지).
            if (k < 1f && own.Nearest(aim.Shown, aim.Normal, out SurfacePoint on)) aim.Shown = on.P;
            aim.LastSeen = now;
            aims[truck] = aim;
            return aim;
        }

        /// <summary>이 건물이 지금 물을 맞고 있나(0 또는 1) — 건물 불 효과가 천천히 따라간다.</summary>
        internal float WetOfBuilding(int id, float now) => wetUntil.TryGetValue(id, out float until) && until > now ? 1f : 0f;

        internal void MarkBuildingWet(int id, float until)
        {
            if (!wetUntil.TryGetValue(id, out float old) || old < until) wetUntil[id] = until;
        }

        /// <summary>사다리차 끝(세계) — 그리기(UnitModels)가 이번 프레임에 정한 점. 없으면 몸통 위 노즐(2026-12-20).</summary>
        internal Func<FireTruck, (bool ok, Vector3 tip)> LadderTip;
        /// <summary>내려서 뿌리는 대원의 노즐 두 끝(2026-12-23) — 있으면 물줄기는 차 지붕 대신 여기서.</summary>
        internal Func<FireTruck, (bool ok, Vector3 a, Vector3 b)> CrewNozzles;

        internal void Update(FireLookFrame f, UnitManager units, BuildingFires fires, FireGrid grid, Plane[] frustum,
                             Func<int, float> buildingHeight, Func<int, bool> burningBuilding, Func<int, float> fireHeight = null)
        {
            ActiveStreams = 0;
            SplashParticles = 0;
            float now = f.Time;
            expired.Clear();
            foreach (var pair in wetUntil) if (pair.Value < now - 1f) expired.Add(pair.Key);
            foreach (int id in expired) wetUntil.Remove(id);
            if (units == null || grid == null) return;

            // ── 소방차 물줄기 ──
            shareOf.Clear();
            foreach (FireTruck truck in units.AllGroundTrucks)
            {
                if (truck.Lost || truck.IsStored) continue;
                bool flowing = truck.WaterFlowThisTick;
                // 사다리차는 물이 안 나와도 펴고 있으면 겨눈다 — 사다리 끝이 같은 점을 본다.
                Building deployed = truck is LadderTruck reach ? reach.DeployedOn : null;
                if (!flowing && deployed == null) continue;
                Building b = null;
                if (deployed != null) b = deployed;
                else if (truck.LastSprayBuildingId >= 0 && fires != null && truck.LastSprayBuildingId < fires.All.Count) b = fires.All[truck.LastSprayBuildingId];
                Vector3 position = f.GridToWorld(truck.Position);
                uint seed = (uint)truck.GetHashCode();
                (bool ok, Vector3 tip) ladder = truck is LadderTruck && LadderTip != null ? LadderTip(truck) : (false, default);

                if (b == null || ShapeOf == null)
                {
                    if (!flowing) continue;
                    Vector3 ground = f.GridToWorld(truck.LastSprayPoint) + Vector3.up * 1.2f;
                    if (!f.Visible((position + ground) * .5f, Vector3.Distance(position, ground) * .6f + 8f, frustum)) continue;
                    bool burning = grid.GetCell(Mathf.FloorToInt(truck.LastSprayPoint.x), Mathf.FloorToInt(truck.LastSprayPoint.y)).state is CellState.Burning or CellState.Igniting;
                    Vector3 nozzleG = ladder.ok ? ladder.tip : WaterAim.RoofNozzle(position, ground);
                    EmitStream(f, nozzleG, ground, WaterAim.BasePeak(nozzleG, ground), Vector3.zero, burning, seed, 1f, true);
                    ActiveStreams++;
                    continue;
                }

                shareOf.TryGetValue(b.Id, out int share);
                shareOf[b.Id] = share + 1;
                float fireUp = b.FireFloor > 1 || b.HighRise ? (fireHeight != null ? fireHeight(b.Id) : 0f)
                                                             : Mathf.Max(1.5f, (buildingHeight != null ? buildingHeight(b.Id) : 8f) * .45f);
                float aimY = f.GridToWorld(b.Center).y + fireUp;
                Vector3 toward = f.GridToWorld(b.NearestPoint(truck.Position));
                (bool ok, Vector3 a, Vector3 b) crew = CrewNozzles != null ? CrewNozzles(truck) : (false, default, default);
                // 노즐 — 대원이면 손, 사다리차면 불 높이의 차 위(끝이 아직 움직여도 흔들리지 않게), 아니면 지붕.
                Vector3 aimFrom = crew.ok ? crew.a
                    : truck is LadderTruck ? new Vector3(position.x, Mathf.Max(position.y + 4f, aimY), position.z)
                    : WaterAim.RoofNozzle(position, toward, ShapeOf(b.Id));
                Vector3 nozzle = ladder.ok ? ladder.tip : aimFrom;
                Aim aim = Resolve(f, truck, b, fires, aimFrom, nozzle, aimY, share, now);
                if (!flowing) continue;
                MarkBuildingWet(b.Id, now + WetHoldSeconds);
                Vector3 target = aim.Shown;
                if (!f.Visible((position + target) * .5f, Vector3.Distance(position, target) * .6f + 8f, frustum)) continue;
                bool hot = burningBuilding != null && burningBuilding(b.Id);
                if (crew.ok)
                {
                    // 대원 두 줄 = 소방차 한 줄만큼 — 가늘게 · 물방울 절반씩 · 끝 물보라와 수증기는 한 번만(2026-12-23 · 두 줄을 다 그리면 GPU가 2배).
                    EmitStream(f, crew.a, target, aim.Peak, aim.Normal, hot, seed, .5f, true);
                    Vector3 second = target + Vector3.Cross(Vector3.up, aim.Normal).normalized * 1.1f;
                    BuildingShape shape = ShapeOf(b.Id);
                    if (shape != null && shape.Nearest(second, aim.Normal, out SurfacePoint side)) second = side.P;
                    EmitStream(f, crew.b, second, aim.Peak, aim.Normal, hot, seed + 17u, .5f, false);
                }
                else EmitStream(f, nozzle, target, aim.Peak, aim.Normal, hot, seed, 1f, true);
                ActiveStreams++;
            }
            staleAims.Clear();
            foreach (var pair in aims) if (pair.Value.LastSeen < now - 1f) staleAims.Add(pair.Key);
            foreach (FireTruck key in staleAims) aims.Remove(key);

            // ── 항공 투하 ──
            foreach (Aircraft craft in units.Aircraft)
            {
                if (!serials.TryGetValue(craft, out int known)) { serials[craft] = craft.DropSerial; continue; }
                if (craft.DropSerial == known) continue;
                (bool ok, float bellyY, Vector2 nudge, float alpha) shown = AircraftAt != null ? AircraftAt(craft) : (false, default, default, -1f);
                foreach (Aircraft.DropMark mark in craft.DropMarks)
                {
                    if (mark.Serial <= known) continue;
                    // 그림의 비행기가 아직 그 칸에 안 왔으면 다음 프레임에.
                    if (shown.alpha >= 0f && mark.Tick == craft.TickSerial && mark.Fraction > shown.alpha + .001f) break;
                    known = mark.Serial;
                    Vector3 center = f.GridToWorld(mark.Point);
                    // 물은 그 칸을 지날 때의 기체 바닥에서 — 겹침 회피로 옆으로 밀린 만큼도 따라간다.
                    Vector3 from = shown.ok ? new Vector3(center.x + shown.nudge.x * f.CellSize, shown.bellyY, center.z + shown.nudge.y * f.CellSize)
                                            : center + Vector3.up * FallReferenceMeters;
                    bool hot = grid.GetCell(Mathf.FloorToInt(mark.Point.x), Mathf.FloorToInt(mark.Point.y)).state is CellState.Burning or CellState.Igniting;
                    if (drops.Count >= MaxDrops) drops.RemoveAt(0);
                    drops.Add(new Drop
                    {
                        Center = center, From = from, Radius = Mathf.Max(8f, mark.RadiusCells * f.CellSize), Born = now, Retardant = mark.Retardant, Hot = hot, Line = craft.UsesLine,
                        Fall = FallSeconds * Mathf.Sqrt(Mathf.Max(4f, from.y - center.y) / FallReferenceMeters), Seed = (uint)(mark.Serial * 7919 + serials.Count),
                    });
                    if (fires != null && !mark.Retardant) WetBuildingsAround(fires, mark.Point, mark.RadiusCells + 1f, now + DropWetSeconds);
                }
                serials[craft] = known;
            }
            for (int i = drops.Count - 1; i >= 0; i--)
            {
                if (now - drops[i].Born > LifeOf(drops[i])) { drops.RemoveAt(i); continue; }
                if (!f.Visible((drops[i].Center + drops[i].From) * .5f, drops[i].Radius + Vector3.Distance(drops[i].Center, drops[i].From) * .5f + 12f, frustum)) continue;
                EmitDrop(f, drops[i], now);
            }
        }

        private static float LifeOf(Drop drop) => DropSeconds - FallSeconds + drop.Fall;

        private void WetBuildingsAround(BuildingFires fires, Vector2 point, float radiusCells, float until)
        {
            int r = Mathf.CeilToInt(radiusCells);
            for (int y = -r; y <= r; y++)
                for (int x = -r; x <= r; x++)
                {
                    if (x * x + y * y > radiusCells * radiusCells) continue;
                    Building b = fires.AtCell(Mathf.FloorToInt(point.x) + x, Mathf.FloorToInt(point.y) + y);
                    if (b != null) MarkBuildingWet(b.Id, until);
                }
        }

        /// <param name="normal">맞는 벽의 바깥 방향 — 0이면 땅(물보라가 사방으로).</param>
        private void EmitStream(FireLookFrame f, Vector3 nozzle, Vector3 target, float peak, Vector3 normal, bool hot, uint seedBase, float share, bool splashEnd)
        {
            FireLookParticles P = f.Particles;
            Camera cam = f.Camera;
            float seed = Unit(Hash(seedBase));
            Vector3 PointAt(float s) => WaterAim.PointAt(nozzle, target, peak, s);

            int Segments = Mathf.Clamp(Mathf.RoundToInt((Vector3.Distance(nozzle, target) + peak) / 3.5f), 9, 18);
            Vector3 previous = PointAt(0f);
            for (int k = 1; k <= Segments; k++)
            {
                Vector3 next = PointAt(k / (float)Segments);
                P.AddAlongAxis(FireParticleKind.WaterStream, previous, next, Mathf.Lerp(.38f, .7f, k / (float)Segments) * Mathf.Lerp(.5f, 1f, share), cam, C(.85f, .93f, 1f, .62f), seed + k * .07f, 1f);
                previous = next;
            }
            int drops = Mathf.Max(3, Mathf.RoundToInt(15f * f.Tier.Density * share));
            for (int i = 0; i < drops; i++)
            {
                float s = Mathf.Repeat(f.Time * 2.6f + seed + (float)i / drops, 1f);
                float spread = .18f + .5f * s * (1f - .8f * Mathf.SmoothStep(.75f, 1f, s));   // 끝에서는 모인다
                Vector3 p = PointAt(s) + new Vector3(Mathf.Sin(i * 3.1f + seed * 9f), Mathf.Cos(i * 2.3f), Mathf.Cos(i * 1.7f + seed * 5f)) * spread;
                P.AddRound(FireParticleKind.Droplet, p, .15f + .08f * s, cam, C(.8f, .9f, 1f, .75f), seed + i * .1f, 1f);
            }
            if (!splashEnd) return;
            // 끝 물보라 · 수증기 — 벽이면 벽에서 바깥으로 튀어 흘러내린다.
            bool wall = normal.sqrMagnitude > .25f;
            Vector3 side = wall ? Vector3.Cross(Vector3.up, normal).normalized : Vector3.right;
            int splash = Mathf.Max(4, Mathf.RoundToInt(10f * f.Tier.Density));
            for (int i = 0; i < splash; i++)
            {
                float age = Mathf.Repeat(f.Time * 1.7f + seed + (float)i / splash, 1f);
                float angle = i * 2.399f + seed * 6f;
                Vector3 p = wall
                    ? target + normal * (.15f + age * 1.1f) + side * (Mathf.Cos(angle) * age * 2.2f) + Vector3.up * (Mathf.Sin(angle) * age * 1.8f - age * age * 2.6f)
                    : target + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (age * 2.8f) + Vector3.up * (age * (1f - age) * 4.2f);
                P.AddRound(FireParticleKind.Droplet, p, .22f + age * .5f, cam, C(.85f, .93f, 1f, Bell(age, .1f, .7f) * .55f), seed + i * .13f, 1f - age);
                SplashParticles++;
            }
            if (hot)
            {
                Vector3 root = wall ? target + normal * .7f : target;
                int steam = Mathf.Max(2, Mathf.RoundToInt(4f * f.Tier.Density));
                for (int i = 0; i < steam; i++)
                {
                    float age = Mathf.Repeat(f.Time * .55f + seed + (float)i / steam, 1f);
                    Vector3 p = root + Vector3.up * (age * 9f) + f.Wind * (age * age * (4f + f.WindStrength * 8f));
                    float radius = Mathf.Lerp(1.1f, 4.2f, age);
                    P.AddRound(FireParticleKind.Steam, p, radius, cam, C(.97f, .97f, .98f, Bell(age, .15f, .65f) * .75f), seed + i * .17f, age, 0f, 0f, 0f, i * 1.3f);
                }
            }
        }

        private void EmitDrop(FireLookFrame f, Drop drop, float now)
        {
            FireLookParticles P = f.Particles;
            Camera cam = f.Camera;
            float age = now - drop.Born;
            float life = LifeOf(drop);
            float fade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - life + 1f) / 1f));
            // 비행기의 선은 칸마다 하나씩 60개까지 이어지므로 하나하나는 성기게.
            int columns = Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp(drop.Radius * (drop.Line ? .32f : .9f), 5f, 36f) * f.Tier.Density), 4, 48);
            float mouth = drop.Line ? 4f : 1.5f;   // 기체 바닥에서 물이 나오는 폭(m)
            Color32 tint = drop.Retardant ? C(1f, .45f, .4f, .62f) : C(.86f, .93f, 1f, .62f);
            Color32 mist = drop.Retardant ? C(1f, .62f, .55f, 1f) : C(.9f, .95f, 1f, 1f);
            for (int i = 0; i < columns; i++)
            {
                uint h = Hash(drop.Seed * 131u + (uint)i * 977u);
                float angle = Unit(h) * 6.2831853f;
                float radial = Mathf.Sqrt(Unit(Hash(h ^ 0x5bd1e995u))) * drop.Radius;
                Vector3 ground = drop.Center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radial;
                float delay = Unit(Hash(h ^ 0x27d4eb2fu)) * (drop.Line ? .25f : .7f);
                float s = (age - delay) / drop.Fall;
                if (s > 0f && s < 1f)
                {
                    // 기체 바닥에서 나와 퍼지며 떨어진다 — 옆으로는 고르게, 아래로는 점점 빠르게.
                    Vector3 origin = drop.From + (ground - drop.Center) * (mouth / Mathf.Max(mouth, drop.Radius));
                    float before = Mathf.Max(0f, s - (.16f + .1f * Unit(Hash(h ^ 3u))));
                    Vector3 Fallen(float k) { Vector3 q = Vector3.Lerp(origin, ground, k); q.y = Mathf.Lerp(origin.y, ground.y, k * k); return q; }
                    P.AddAlongAxis(FireParticleKind.WaterStream, Fallen(s), Fallen(before) + Vector3.up * .5f, 1.6f + .6f * Unit(h), cam, tint, Unit(h), fade);
                }
                else if (s >= 1f)
                {
                    float t = Mathf.Clamp01((s - 1f) * drop.Fall / Mathf.Max(.2f, life - delay - drop.Fall));
                    float radius = 1.4f + t * 3.4f;
                    P.AddRound(FireParticleKind.Droplet, ground + Vector3.up * (1.2f + t * 3f), radius, cam, new Color32(mist.r, mist.g, mist.b, (byte)(Bell(t, .08f, .8f) * 150f * fade)), Unit(h), 1f - t);
                    SplashParticles++;
                    if (drop.Hot && i % 3 == 0)
                        P.AddRound(FireParticleKind.Steam, ground + Vector3.up * (2f + t * 14f) + f.Wind * (t * t * (5f + f.WindStrength * 12f)), 2.4f + t * 5f, cam,
                            C(.97f, .97f, .98f, Bell(t, .12f, .7f) * .72f * fade), Unit(h), t, 0f, 0f, 0f, i * 1.1f);
                }
            }
        }
    }
}
