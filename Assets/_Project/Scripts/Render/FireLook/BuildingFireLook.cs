using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;
using static Bushfire.Render.FireLookMath;

namespace Bushfire.Render
{
    /// <summary>
    /// 건물 불의 모습(B3 · 2026-12-17 · 표시 전용 — 시뮬 값을 읽기만 한다). 세기(0~100)에 따라 단계적으로 커진다.
    ///   초기(~30)   창이 있을 높이 벽면 한두 곳에서 주황 불빛이 깜빡이고 가는 회색 연기가 오른다.
    ///   중기(30~70) 여러 층 벽면에서 불길이 밖으로 혀처럼 나와 위로 휘고, 연기가 회갈색에서 검게 짙어지며 굵어진다.
    ///   최성기(70~) 지붕 위로 큰 불기둥 · 바람 따라 기울며 퍼지는 검은 연기 기둥 · 날리는 불씨 · 주변을 비추는 동적 광원.
    /// 불 자리는 모델 표면의 벽 · 지붕 점(<see cref="FireLookAnchors"/>)이고 뒷집(그리기 전용)도 같이 탄다.
    /// 그을림은 불 자리 둘레 벽 자국에서 시작해 탄 시간만큼 번지고 전체가 어두워진다(건물 재질 단계 — 임포스터도 같다).
    /// 꺼진 뒤에도 그을림이 남고 가는 연기가 잠시 오른다. 무너질 때는 모델이 내려앉으며 먼지 구름이 일고 잔불 연기가 한동안 오른다.
    /// 입자는 상태가 없다 — 시계(표시 애니메이션)와 건물별 씨앗만으로 위치가 정해져 일시정지하면 그대로 멈춘다.
    /// </summary>
    internal sealed class BuildingFireLook
    {
        // ── 임시값(전부 M5에서 다시 — HANDOFF 4절) ──
        internal const float EarlyUntil = .30f, MidUntil = .70f;        // 세기 단계 경계(0~1)
        internal const float SootFullGameMinutes = 40f;                  // 이만큼 타면 전체가 검게
        internal const float CollapseSeconds = 1.5f, DustSeconds = 5.5f, RubbleSmokeSeconds = 80f, SmoulderSeconds = 26f;
        internal const float HeatRise = .55f, HeatFall = 1.1f, SootRate = .35f, WetRise = 1.0f, WetFall = .28f;

        internal sealed class State
        {
            public float Heat, Soot, Wet;
            public float IgnitedGameMinute = float.NaN;
            public bool WasBurning;
            public float OutAt = -1f, CollapseAt = -1f;
            public int ReachedWalls;
            public int DrawnWalls, DrawnRoofs;
            public int Stage;   // 0 초기 · 1 중기 · 2 최성기 (마지막 프레임)
            public Vector3 Top, Base;
            public float Height, Width;
        }

        internal readonly struct LightCandidate
        {
            public readonly Vector3 Position;
            public readonly float Strength, Range;
            public LightCandidate(Vector3 position, float strength, float range) { Position = position; Strength = strength; Range = range; }
        }

        private struct Site { public Vector3 P, N; public int Floor; public uint Seed; }

        private readonly Dictionary<int, State> states = new();
        private readonly List<Site> walls = new(), roofs = new();
        private readonly List<LightCandidate> lights = new();
        private readonly List<(Vector3 Base, float Heat, float Height, float Width)> far = new();
        private readonly List<(MeshyModel Model, FireAnchorModel Anchors, Matrix4x4 World)> parts = new();
        private readonly List<int> finished = new();

        internal IReadOnlyDictionary<int, State> States => states;
        internal IReadOnlyList<LightCandidate> LightCandidates => lights;
        internal int BurningDrawn { get; private set; }
        internal int Dropped { get; private set; }

        internal void Reset() { states.Clear(); lights.Clear(); }

        internal float SootOf(int id) => states.TryGetValue(id, out State s) ? s.Soot : 0f;
        internal bool HasSoot(int id) => states.TryGetValue(id, out State s) && s.Soot > .01f;

        /// <summary>무너지는 중이면 0~1(내려앉은 정도), 아니면 −1.</summary>
        internal float CollapseProgress(int id, float time)
        {
            if (!states.TryGetValue(id, out State s) || s.CollapseAt < 0f) return -1f;
            float p = (time - s.CollapseAt) / CollapseSeconds;
            return p < 1f ? Mathf.Clamp01(p) : -1f;
        }

        internal static int StageOf(float heat) => heat < EarlyUntil ? 0 : heat < MidUntil ? 1 : 2;

        /// <summary>세기 단계에 따라 켜지는 벽 자리 수 — 처음 한두 곳 → 층마다 → 모두.</summary>
        internal static int ActiveWalls(int total, float heat)
        {
            if (total <= 0) return 0;
            float s = SmoothStep(.12f, .95f, heat);
            return Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(1f, total, s)), 1, total);
        }

        internal static float RoofAmount(float heat) => SmoothStep(.55f, .8f, heat);

        /// <summary>연기 색 — 세기가 오를수록 옅은 회색에서 검게.</summary>
        internal static Color SmokeTone(float heat)
        {
            float k = SmoothStep(.08f, .85f, heat);
            Color light = new(.66f, .65f, .63f), mid = new(.38f, .33f, .29f), dark = new(.075f, .07f, .068f);
            return k < .5f ? Color.Lerp(light, mid, k * 2f) : Color.Lerp(mid, dark, (k - .5f) * 2f);
        }

        internal void Update(FireLookFrame f, BuildingFires fires, CityLayout city, BuildingBoxes boxes, Transform terrain,
                             Func<float, float, float> surfaceAt, SimConfig config, Plane[] frustum, Func<int, float> wetOf, Func<int, bool> hiddenOf)
        {
            lights.Clear();
            far.Clear();
            BurningDrawn = 0;
            Dropped = 0;
            if (fires == null || fires.All.Count == 0) return;
            if (fires.BurningCount == 0 && states.Count == 0) return;
            float now = f.Time, dt = f.Dt;
            Matrix4x4 toWorld = terrain != null ? terrain.localToWorldMatrix : Matrix4x4.identity;
            finished.Clear();
            IReadOnlyList<Building> all = fires.All;
            for (int i = 0; i < all.Count; i++)
            {
                Building b = all[i];
                bool known = states.TryGetValue(b.Id, out State st);
                bool burning = b.IsBurning;
                if (!burning && !known) continue;
                if (st == null)
                {
                    st = new State { Heat = b.Intensity / 100f, IgnitedGameMinute = fires.ElapsedGameMinutes - b.Intensity / 2f };
                    states[b.Id] = st;
                }
                // 단계 전환
                if (burning && !st.WasBurning) { st.OutAt = -1f; if (float.IsNaN(st.IgnitedGameMinute)) st.IgnitedGameMinute = fires.ElapsedGameMinutes - b.Intensity / 2f; }
                if (!burning && st.WasBurning)
                {
                    if (b.State == BuildingState.Collapsed) st.CollapseAt = now;
                    else st.OutAt = now;
                }
                st.WasBurning = burning;

                float target = burning ? Mathf.Clamp01(b.Intensity / 100f) : 0f;
                st.Heat = Mathf.MoveTowards(st.Heat, target, (target > st.Heat ? HeatRise : HeatFall) * dt);
                float burnedMinutes = burning ? Mathf.Max(0f, fires.ElapsedGameMinutes - st.IgnitedGameMinute) : 0f;
                float sootTarget = burning ? Mathf.Clamp01(Mathf.Max(burnedMinutes / SootFullGameMinutes, b.Intensity / 100f * .3f)) : st.Soot;
                if (b.State == BuildingState.Collapsed) sootTarget = 1f;
                st.Soot = Mathf.MoveTowards(st.Soot, Mathf.Max(st.Soot, sootTarget), SootRate * dt);
                float wetTarget = wetOf != null ? wetOf(b.Id) : 0f;
                st.Wet = Mathf.MoveTowards(st.Wet, wetTarget, (wetTarget > st.Wet ? WetRise : WetFall) * dt);

                bool collapsed = b.State == BuildingState.Collapsed;
                bool smoulder = !burning && !collapsed && st.OutAt >= 0f && now - st.OutAt < SmoulderSeconds;
                bool rubble = collapsed && st.CollapseAt >= 0f && now - st.CollapseAt < RubbleSmokeSeconds;
                if (!burning && !smoulder && !rubble && st.Soot < .01f) { finished.Add(b.Id); continue; }
                if (!burning && !smoulder && !rubble && st.CollapseAt < 0f && st.OutAt < 0f && !collapsed)
                {
                    // 불이 안 났던 상태가 남은 경우 정리
                    finished.Add(b.Id);
                    continue;
                }
                if (hiddenOf != null && hiddenOf(b.Id)) continue;

                // 모델 자리 → 벽 · 지붕 자리(월드)
                if (!ResolveSites(f, b, fires, city, boxes, toWorld, surfaceAt, config, st)) continue;
                float center = Mathf.Max(60f, st.Height * 1.2f + 60f);
                Vector3 mid = st.Base + Vector3.up * (st.Height * .5f);
                if (!f.Visible(mid, center + 80f, frustum)) continue;
                float cameraDistance = Vector3.Distance(f.CameraPosition, st.Base);
                if (burning && f.Detail == FireEffects.Detail.Overview)
                {
                    far.Add((st.Base, st.Heat, st.Height, st.Width));
                    continue;
                }
                if (burning) BurningDrawn++;
                st.Stage = StageOf(st.Heat);
                EmitBuilding(f, b, st, burning, smoulder, rubble, collapsed, cameraDistance, now);
                if (burning && st.Heat > .25f)
                {
                    float flicker = .85f + .1f * Mathf.Sin(now * 11f + b.Id) + .05f * Mathf.Sin(now * 23f + b.Id * 3f);
                    lights.Add(new LightCandidate(Vector3.Lerp(st.Base + Vector3.up * st.Height * .5f, st.Top, .5f),
                        st.Heat * (1f - .4f * st.Wet) * flicker, 22f + st.Height * .55f));
                }
            }
            foreach (int id in finished) states.Remove(id);
            EmitFarColumns(f, now);
        }

        // ── 자리 풀이 ─────────────────────────────────────────────────

        private bool ResolveSites(FireLookFrame f, Building b, BuildingFires fires, CityLayout city, BuildingBoxes boxes, Matrix4x4 toWorld,
                                  Func<float, float, float> surfaceAt, SimConfig config, State st)
        {
            walls.Clear();
            roofs.Clear();
            parts.Clear();
            if (boxes != null && boxes.TryFirePlacements(b, fires, city, surfaceAt, toWorld, parts) && parts.Count > 0)
            {
                // 모델 좌표 → 월드(placement가 meshToModel 뒤 좌표를 받는다)
            }
            else
            {
                Vector2 c = b.Footprint.center;
                float cell = config.CellSizeMeters;
                float height = BuildingBoxes.HeightMeters(b, config);
                Vector3 size = new(b.Footprint.width * cell * .92f, height, b.Footprint.height * cell * .92f);
                FireAnchorModel box = FireLookAnchors.For("box:" + b.Height, size);
                Matrix4x4 m = toWorld * Matrix4x4.TRS(new Vector3(c.x * cell, surfaceAt(c.x, c.y), c.y * cell), Quaternion.identity, Vector3.one);
                parts.Add((null, box, m));
            }
            float top = 0f, widest = 0f;
            Vector3 baseWorld = Vector3.zero;
            for (int p = 0; p < parts.Count; p++)
            {
                var (_, am, world) = parts[p];
                top = Mathf.Max(top, am.height * world.GetColumn(1).magnitude);
                widest = Mathf.Max(widest, Mathf.Max(am.size.x, am.size.z) * world.GetColumn(0).magnitude);
                if (p == 0) baseWorld = world.MultiplyPoint3x4(Vector3.zero);
            }
            st.Height = top;
            st.Width = widest;
            st.Base = baseWorld;
            st.Top = baseWorld + Vector3.up * top;
            if (BuildingBoxes.UsesTiles(b, city) && parts.Count > 0)
            {
                OutlineSites(b, city, toWorld, config.CellSizeMeters, config.OsmOutlineFireWalls, config.OsmOutlineFireRoofs);
                return true;
            }
            // 앞집 · 뒷집을 번갈아 — 앞에서부터 n개를 쓰면 두 채에 고르게 퍼진다
            int maxWalls = 0, maxRoofs = 0;
            foreach (var part in parts) { maxWalls = Mathf.Max(maxWalls, part.Anchors.walls.Length); maxRoofs = Mathf.Max(maxRoofs, part.Anchors.roofs.Length); }
            for (int k = 0; k < maxWalls; k++)
                foreach (var part in parts)
                    if (k < part.Anchors.walls.Length)
                    {
                        FireAnchor a = part.Anchors.walls[k];
                        walls.Add(new Site { P = part.World.MultiplyPoint3x4(a.p), N = part.World.MultiplyVector(a.n).normalized, Floor = a.f, Seed = (uint)(b.Id * 977 + walls.Count * 131) });
                    }
            for (int k = 0; k < maxRoofs; k++)
                foreach (var part in parts)
                    if (k < part.Anchors.roofs.Length)
                    {
                        FireAnchor a = part.Anchors.roofs[k];
                        roofs.Add(new Site { P = part.World.MultiplyPoint3x4(a.p), N = Vector3.up, Floor = -1, Seed = (uint)(b.Id * 733 + roofs.Count * 197) });
                    }
            return true;
        }

        private static readonly List<FireAnchor> roadSide = new(), otherSide = new(), roofCandidates = new();
        private static readonly List<(Vector2 Center, Vector2 Half)> tileRects = new();

        /// <summary>
        /// 큰 건물(생성기 v5 · 여러 모델)의 불 자리 — 외곽선 바깥면 위에만(모델끼리 맞붙은 안쪽 벽은 안 쓴다), 도로 쪽 면을 먼저, 고루 퍼뜨린다(<see cref="FireLookAnchors.SpreadOrder"/>).
        /// 바깥면 = 벽 점에서 법선 쪽으로 나아가 다른 모델 바닥을 안 지나고 외곽선 밖으로 나가는 면. 도로 쪽 = 외곽선을 나간 뒤 2칸 안에 도시 길이 있는 면.
        /// </summary>
        private void OutlineSites(Building b, CityLayout city, Matrix4x4 toWorld, float cell, int MaxOutlineWalls, int MaxOutlineRoofs)
        {
            walls.Clear();
            roofs.Clear();
            roadSide.Clear();
            otherSide.Clear();
            roofCandidates.Clear();
            tileRects.Clear();
            Matrix4x4 toGrid = toWorld.inverse;
            foreach (var part in parts)
            {
                Matrix4x4 local = toGrid * part.World;
                Vector3 c = local.MultiplyPoint3x4(Vector3.zero);
                Vector3 ex = local.MultiplyVector(new Vector3(part.Anchors.size.x * .5f, 0f, 0f)), ez = local.MultiplyVector(new Vector3(0f, 0f, part.Anchors.size.z * .5f));
                tileRects.Add((new Vector2(c.x, c.z) / cell, new Vector2(Mathf.Abs(ex.x) + Mathf.Abs(ez.x), Mathf.Abs(ex.z) + Mathf.Abs(ez.z)) / cell));
            }
            for (int p = 0; p < parts.Count; p++)
            {
                var part = parts[p];
                foreach (FireAnchor a in part.Anchors.walls)
                {
                    Vector3 world = part.World.MultiplyPoint3x4(a.p), normal = part.World.MultiplyVector(a.n).normalized;
                    Vector3 g = toGrid.MultiplyPoint3x4(world) / cell, gn = toGrid.MultiplyVector(normal);
                    var dir = new Vector2(gn.x, gn.z);
                    if (dir.sqrMagnitude < 1e-6f) continue;
                    dir.Normalize();
                    int facing = Exterior(b, city, new Vector2(g.x, g.z), dir, p);
                    if (facing < 0) continue;
                    var anchor = new FireAnchor { p = world, n = normal, f = a.f };
                    (facing == 1 ? roadSide : otherSide).Add(anchor);
                }
                foreach (FireAnchor a in part.Anchors.roofs)
                    roofCandidates.Add(new FireAnchor { p = part.World.MultiplyPoint3x4(a.p), n = Vector3.up, f = -1 });
            }
            FireAnchor[] first = FireLookAnchors.SpreadOrder(roadSide, MaxOutlineWalls);
            FireAnchor[] rest = FireLookAnchors.SpreadOrder(otherSide, MaxOutlineWalls - first.Length);
            foreach (FireAnchor a in first) walls.Add(new Site { P = a.p, N = a.n, Floor = a.f, Seed = (uint)(b.Id * 977 + walls.Count * 131) });
            foreach (FireAnchor a in rest) walls.Add(new Site { P = a.p, N = a.n, Floor = a.f, Seed = (uint)(b.Id * 977 + walls.Count * 131) });
            foreach (FireAnchor a in FireLookAnchors.SpreadOrder(roofCandidates, MaxOutlineRoofs))
                roofs.Add(new Site { P = a.p, N = Vector3.up, Floor = -1, Seed = (uint)(b.Id * 733 + roofs.Count * 197) });
            OutlineRoadWalls = first.Length;
        }

        /// <summary>검사용 — 마지막으로 푼 큰 건물의 도로 쪽 불 자리 수.</summary>
        internal int OutlineRoadWalls { get; private set; }
        internal IReadOnlyList<Vector3> WallSitePositions { get { var list = new List<Vector3>(); foreach (Site s in walls) list.Add(s.P); return list; } }
        internal IReadOnlyList<Vector3> WallSiteNormals { get { var list = new List<Vector3>(); foreach (Site s in walls) list.Add(s.N); return list; } }

        /// <summary>격자 좌표의 벽 점 p에서 dir로 나아가 — 다른 모델 바닥에 먼저 닿으면 안쪽(−1), 외곽선을 나가면 바깥(0 · 그 뒤 2칸 안에 도시 길이면 1).</summary>
        private static int Exterior(Building b, CityLayout city, Vector2 p, Vector2 dir, int own)
        {
            for (float t = .05f; t < 40f; t += .1f)
            {
                Vector2 q = p + dir * t;
                for (int k = 0; k < tileRects.Count; k++)
                {
                    if (k == own) continue;
                    Vector2 d = q - tileRects[k].Center;
                    if (Mathf.Abs(d.x) < tileRects[k].Half.x && Mathf.Abs(d.y) < tileRects[k].Half.y) return -1;
                }
                if (b.Covers(Mathf.FloorToInt(q.x), Mathf.FloorToInt(q.y))) continue;
                for (float u = 0f; u <= 2f; u += .5f)
                {
                    Vector2 r = q + dir * u;
                    if (city.RoadClassAt(Mathf.FloorToInt(r.x), Mathf.FloorToInt(r.y)) != RoadClass.None) return 1;
                }
                return 0;
            }
            return -1;
        }

        // ── 방출 ──────────────────────────────────────────────────────

        private void EmitBuilding(FireLookFrame f, Building b, State st, bool burning, bool smoulder, bool rubble, bool collapsed, float cameraDistance, float now)
        {
            FireLookParticles P = f.Particles;
            Camera cam = f.Camera;
            float d = f.Tier.Density;
            bool near = f.Detail is FireEffects.Detail.Close or FireEffects.Detail.Tactical;
            bool mid = f.Detail != FireEffects.Detail.Overview;
            float heat = st.Heat, wet = st.Wet;
            Vector3 up = Vector3.up, wind = f.Wind;
            float ws = f.WindStrength;
            uint idSeed = Hash((uint)(b.Id + 1) * 0x9e3779b9u);
            float seedB = Unit(idSeed);

            int active = burning ? ActiveWalls(walls.Count, heat) : 0;
            if (burning) st.ReachedWalls = Mathf.Max(st.ReachedWalls, active);
            st.DrawnWalls = 0;
            st.DrawnRoofs = 0;
            float smokeAlphaScale = Mathf.Lerp(1f, .55f, wet);

            // ── 그을림 자국(꺼진 뒤에도 남는다) ──
            if (near && st.Soot > .03f)
            {
                int marks = Mathf.Min(walls.Count, Mathf.Max(st.ReachedWalls, burning ? active : Mathf.Min(walls.Count, 3)));
                for (int k = 0; k < marks; k++)
                {
                    Site s = walls[k];
                    float grow = Mathf.Clamp01(st.Soot * 1.25f);
                    float hw = Mathf.Lerp(.8f, 2.4f, grow), hh = Mathf.Lerp(1.2f, 4.2f, grow);
                    P.AddOnWall(s.P + up * (hh * .55f), s.N, hw, hh, C(.03f, .027f, .025f, Mathf.Lerp(.16f, .88f, grow)), Unit(s.Seed), 1f, false, up);
                }
            }

            if (burning)
            {
                float stageSmoke = SmoothStep(.05f, .9f, heat);
                Color smokeTone = SmokeTone(heat);

                // ── 벽 불 자리(창 불빛 · 불길 혀 · 가는 연기) ──
                int wallBudget = f.Detail == FireEffects.Detail.Distant ? Mathf.Min(active, 3) : active;
                for (int k = 0; k < wallBudget; k++)
                {
                    Site s = walls[k];
                    float variety = .65f + .7f * Unit(Hash(s.Seed));
                    float strength = Mathf.Clamp01(Mathf.Max(.32f, heat * variety));   // 초기에도 창 불빛이 눈에 읽히게 바닥을 둔다
                    float grown = SmoothStep(0f, .35f, heat - (k == 0 ? 0f : .05f * k));   // 새 자리는 천천히 커진다
                    strength *= Mathf.Lerp(.7f, 1f, grown);
                    float length = Mathf.Lerp(1.7f, 6.5f, strength) * (1f - .55f * wet);
                    float seed = Unit(s.Seed ^ 0xa511e9b3u);
                    st.DrawnWalls++;

                    if (near) P.AddOnWall(s.P + up * .2f, s.N, 1.15f, .9f, C(1f, .58f, .22f, Mathf.Clamp01(.35f + strength * .75f)), seed, 1f, true, up);
                    int tongues = Mathf.Max(1, Mathf.RoundToInt((heat < EarlyUntil ? 1.4f : 2.6f) * d));
                    if (f.Detail == FireEffects.Detail.Distant) tongues = Mathf.Max(1, tongues / 2);
                    for (int t = 0; t < tongues; t++)
                    {
                        float ts = Unit(Hash(s.Seed + (uint)t * 77u));
                        float len = length * (.7f + .55f * ts);
                        Vector3 basePoint = s.P + s.N * .18f + up * (t * .25f);
                        Vector3 dir = (s.N * (.7f - .1f * ts) + up * (.85f + .5f * ts) + wind * (ws * .25f)).normalized;
                        P.AddAlongAxis(FireParticleKind.Flame, basePoint, basePoint + dir * len, len * .46f, cam,
                            C(1f, .55f, .16f, Mathf.Clamp01(.55f + strength)), ts, 1f);
                    }
                    if (strength > .25f)   // 벽을 핥고 오르는 불길
                    {
                        Vector3 b2 = s.P + s.N * .12f + up * .5f;
                        float len = length * 1.25f;
                        P.AddAlongAxis(FireParticleKind.Flame, b2, b2 + (up * 1f + s.N * .25f).normalized * len, len * .38f, cam,
                            C(1f, .5f, .13f, Mathf.Clamp01(.4f + strength * .7f)), seed, 1f);
                    }

                    // 이 자리에서 오르는 연기
                    int puffs = Mathf.Max(1, Mathf.RoundToInt((heat < EarlyUntil ? 3.6f : 5.5f) * d * f.Tier.SmokeScale));
                    if (f.Detail == FireEffects.Detail.Distant) puffs = Mathf.Max(1, puffs / 2);
                    float rise = Mathf.Lerp(9f, 26f, strength) + st.Height * .15f;
                    for (int n = 0; n < puffs; n++)
                    {
                        float age = Mathf.Repeat(now * Mathf.Lerp(.16f, .26f, strength) + seed + (float)n / puffs, 1f);
                        Vector3 pos = s.P + s.N * (.6f + 2.6f * age) + up * (age * rise) + wind * (age * age * rise * (.5f + ws * 1.3f));
                        pos += new Vector3(Mathf.Sin(age * 6f + seed * 12f), 0f, Mathf.Cos(age * 5f + seed * 9f)) * (age * 1.3f);
                        float radius = Mathf.Lerp(.9f, 3.6f + heat * 3f, age);
                        float alpha = Bell(age, .16f, .6f) * Mathf.Lerp(.55f, .9f, heat) * smokeAlphaScale;
                        alpha *= f.EquipmentFade(pos, radius);
                        P.AddRound(FireParticleKind.Smoke, pos, radius, cam, ToC(smokeTone, alpha), seed + n * .13f, age, 0f, heat * .9f, 0f, seed * 6f + age * .8f);
                    }
                    if (wet > .08f) EmitSteam(f, s.P + s.N * .6f, wet, seed, 1);
                }

                // ── 지붕 불기둥 · 불씨 ──
                float roofAmount = RoofAmount(heat);
                if (roofAmount > .02f && roofs.Count > 0 && mid)
                {
                    int roofSites = Mathf.Min(roofs.Count, Mathf.Max(1, Mathf.CeilToInt(roofs.Count * roofAmount)));
                    float heightClass = Mathf.Clamp(st.Height / 30f, .6f, 1.5f);
                    float tall = Mathf.Lerp(5f, 24f, SmoothStep(.55f, 1f, heat)) * heightClass * (1f - .5f * wet) * roofAmount;
                    Vector3 roofCenter = Vector3.zero;
                    for (int r = 0; r < roofSites; r++)
                    {
                        Site s = roofs[r];
                        roofCenter += s.P;
                        st.DrawnRoofs++;
                        float seed = Unit(s.Seed);
                        int tongues = Mathf.Max(1, Mathf.RoundToInt(2.6f * d));
                        for (int t = 0; t < tongues; t++)
                        {
                            float ts = Unit(Hash(s.Seed + (uint)t * 31u));
                            float len = tall * (.65f + .55f * ts) * (r == 0 ? 1.15f : 1f);
                            Vector3 basePoint = s.P + new Vector3(Mathf.Sin(ts * 9f), 0f, Mathf.Cos(ts * 7f)) * (1.4f + st.Width * .05f * t);
                            Vector3 dir = (up + wind * (.22f + ws * .6f)).normalized;
                            P.AddAlongAxis(FireParticleKind.Flame, basePoint, basePoint + dir * len, len * .5f, cam,
                                C(1f, .52f, .14f, Mathf.Clamp01(.7f + heat * .3f)), ts, 1f, 0f, .15f);
                        }
                        if (mid && f.Detail != FireEffects.Detail.Distant)   // 불씨
                        {
                            int embers = Mathf.RoundToInt(3f * f.Tier.Embers * roofAmount);
                            for (int e = 0; e < embers; e++)
                            {
                                float es = Unit(Hash(s.Seed + (uint)e * 53u));
                                float age = Mathf.Repeat(now * (.28f + .22f * es) + es + e * .31f, 1f);
                                Vector3 pos = s.P + up * (age * tall * 2.6f) + wind * (age * age * tall * (1.8f + 5f * ws)) +
                                              new Vector3(Mathf.Sin(age * 11f + es * 20f), 0f, Mathf.Cos(age * 9f + es * 13f)) * (age * 2.5f);
                                Vector3 velocity = up * 2.2f + wind * (age * 3.5f + ws * 3f);
                                float life = 1f - age;
                                P.AddAlongAxis(FireParticleKind.Spark, pos, pos + velocity.normalized * (.18f + .1f * es), .2f + .14f * es, cam,
                                    C(1f, .6f, .2f, life), es, life);
                            }
                        }
                    }
                    roofCenter /= Mathf.Max(1, roofSites);
                    // 큰 불기둥 하나 — 최성기에 바람 쪽으로 기운다
                    if (heat >= MidUntil - .05f && mid)
                    {
                        float len = tall * 1.5f;
                        Vector3 dir = (up + wind * (.3f + ws * .75f)).normalized;
                        P.AddAlongAxis(FireParticleKind.Flame, roofCenter, roofCenter + dir * len, len * .55f, cam,
                            C(1f, .5f, .12f, Mathf.Clamp01(.5f + roofAmount * .5f)), seedB, 1f, 0f, .35f);
                    }
                    if (wet > .08f) EmitSteam(f, roofCenter, wet, seedB, 2);
                }

                // ── 큰 연기 기둥(지붕 위 · 바람에 기운다 · 이웃 기둥과 겹쳐 합쳐 보인다) ──
                if (mid)
                {
                    int count = Mathf.Max(3, Mathf.RoundToInt(Mathf.Lerp(14f, 52f, stageSmoke) * d * f.Tier.SmokeScale *
                                  (f.Detail == FireEffects.Detail.Distant ? .6f : 1f)));
                    float columnHeight = Mathf.Lerp(60f, 260f, stageSmoke) + st.Height * 1.3f;
                    Vector3 root = roofs.Count > 0 ? roofs[0].P : st.Top;
                    float r0 = Mathf.Max(3f, st.Width * .22f), r1 = r0 + columnHeight * Mathf.Lerp(.12f, .24f, stageSmoke);
                    for (int n = 0; n < count; n++)
                    {
                        float age = Mathf.Repeat(now * Mathf.Lerp(.05f, .085f, stageSmoke) + seedB + (float)n / count, 1f);
                        Vector3 pos = root + up * (age * columnHeight) + wind * (age * columnHeight * (.22f + ws * .95f) * Mathf.Lerp(.7f, 1f, age));
                        pos += new Vector3(Mathf.Sin(age * 5.5f + seedB * 20f), 0f, Mathf.Cos(age * 4.2f + seedB * 11f)) * (age * r1 * .35f);
                        float radius = Mathf.Lerp(r0, r1, Mathf.Pow(age, .75f));
                        float alpha = Bell(age, .1f, .7f) * Mathf.Lerp(.55f, 1f, stageSmoke) * smokeAlphaScale;
                        alpha *= f.EquipmentFade(pos, radius);
                        P.AddRound(FireParticleKind.Smoke, pos, radius, cam, ToC(smokeTone, alpha), seedB + n * .071f, age, 0f, heat, 0f, n * 1.7f + age * .5f);
                    }
                }
            }

            // ── 꺼진 뒤 가는 연기 ──
            if (smoulder)
            {
                float fade = 1f - Mathf.Clamp01((now - st.OutAt) / SmoulderSeconds);
                int sites = Mathf.Min(walls.Count, 2);
                for (int k = 0; k < sites; k++)
                {
                    float seed = Unit(walls[k].Seed);
                    for (int n = 0; n < Mathf.Max(1, Mathf.RoundToInt(2f * d)); n++)
                    {
                        float age = Mathf.Repeat(now * .14f + seed + n * .5f, 1f);
                        Vector3 pos = walls[k].P + walls[k].N * (.5f + age) + up * (age * 12f) + wind * (age * age * (6f + ws * 10f));
                        float radius = Mathf.Lerp(.8f, 3f, age);
                        float alpha = Bell(age, .2f, .6f) * .26f * fade;
                        alpha *= f.EquipmentFade(pos, radius);
                        P.AddRound(FireParticleKind.Smoke, pos, radius, cam, ToC(new Color(.5f, .49f, .48f), alpha), seed + n * .2f, age, 0f, 0f, 0f, seed * 5f);
                    }
                }
            }

            // ── 무너짐 — 먼지 구름 · 떨어지는 조각 · 잔불 연기 ──
            if (st.CollapseAt >= 0f && collapsed)
            {
                float age = now - st.CollapseAt;
                if (age < DustSeconds)
                {
                    float t = age / DustSeconds;
                    float spread = Mathf.Max(st.Width * 1.1f, 16f);
                    int count = Mathf.Max(8, Mathf.RoundToInt(24 * d));
                    for (int n = 0; n < count; n++)
                    {
                        float ang = n * 6.2831853f / count + seedB * 6f;
                        float grow = Mathf.Pow(Mathf.Clamp01(t * 1.6f), .6f);
                        Vector3 pos = st.Base + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * (spread * (.3f + grow * 1.1f)) + up * (2f + grow * Mathf.Min(40f, st.Height * .4f + 8f) * (.4f + .6f * Unit(Hash((uint)n + idSeed))));
                        float radius = Mathf.Lerp(spread * .3f, spread * 1.1f, grow);
                        float alpha = Bell(t, .08f, .8f) * .85f;
                        alpha *= f.EquipmentFade(pos, radius);
                        P.AddRound(FireParticleKind.Dust, pos, radius, cam, ToC(new Color(.62f, .57f, .5f), alpha), seedB + n * .09f, t, 0f, 0f, 0f, n * 1.1f);
                    }
                    if (age < 2f)   // 붉은 불씨와 검은 조각이 떨어진다
                        for (int n = 0; n < Mathf.RoundToInt(10 * f.Tier.Embers); n++)
                        {
                            float es = Unit(Hash((uint)n * 17u + idSeed));
                            float a = Mathf.Clamp01(age / 2f);
                            Vector3 pos = st.Base + new Vector3(Mathf.Cos(es * 40f), 0f, Mathf.Sin(es * 40f)) * (spread * .5f * es) + up * (Mathf.Lerp(st.Height * .6f, 0f, a * a) * (.4f + es));
                            P.AddAlongAxis(FireParticleKind.Spark, pos, pos + up * .35f, .26f, cam, C(1f, .5f, .15f, 1f - a), es, 1f - a);
                        }
                }
                if (age < RubbleSmokeSeconds)
                {
                    float fade = 1f - Mathf.Clamp01(age / RubbleSmokeSeconds);
                    int count = Mathf.Max(2, Mathf.RoundToInt(5 * d * f.Tier.SmokeScale));
                    for (int n = 0; n < count; n++)
                    {
                        float a = Mathf.Repeat(now * .09f + seedB + (float)n / count, 1f);
                        Vector3 pos = st.Base + up * (2f + a * 38f) + wind * (a * a * (14f + ws * 40f)) + new Vector3(Mathf.Sin(n * 2f + seedB * 9f), 0f, Mathf.Cos(n * 3f + seedB * 5f)) * (st.Width * .15f);
                        float radius = Mathf.Lerp(2.5f, 9f, a);
                        float alpha = Bell(a, .15f, .6f) * .45f * fade;
                        alpha *= f.EquipmentFade(pos, radius);
                        P.AddRound(FireParticleKind.Smoke, pos, radius, cam, ToC(new Color(.2f, .19f, .18f), alpha), seedB + n * .17f, a, 0f, .1f * fade, 0f, n * 2.3f);
                    }
                }
            }
        }

        private void EmitSteam(FireLookFrame f, Vector3 at, float wet, float seed, int count)
        {
            float d = f.Tier.Density;
            int n = Mathf.Max(1, Mathf.RoundToInt(count * 2f * d));
            for (int i = 0; i < n; i++)
            {
                float age = Mathf.Repeat(f.Time * .5f + seed + (float)i / n, 1f);
                Vector3 pos = at + Vector3.up * (age * 10f) + f.Wind * (age * age * (4f + f.WindStrength * 8f));
                float radius = Mathf.Lerp(1f, 3.8f, age);
                float alpha = Bell(age, .15f, .65f) * Mathf.Clamp01(wet * 1.4f) * .7f * f.EquipmentFade(pos, radius);
                f.Particles.AddRound(FireParticleKind.Steam, pos, radius, f.Camera, C(.96f, .97f, .98f, alpha), seed + i * .2f, age, 0f, 0f, 0f, seed * 4f);
            }
        }

        /// <summary>먼 줌(전체 보기) — 가까운 타는 건물 여럿을 하나의 연기 기둥으로 묶어 비용을 줄인다.</summary>
        private void EmitFarColumns(FireLookFrame f, float now)
        {
            if (far.Count == 0) return;
            const float Merge = 70f;   // m
            var used = new bool[far.Count];
            for (int i = 0; i < far.Count; i++)
            {
                if (used[i]) continue;
                Vector3 sum = far[i].Base;
                float heatSum = far[i].Heat, height = far[i].Height;
                int members = 1;
                used[i] = true;
                for (int j = i + 1; j < far.Count; j++)
                {
                    if (used[j] || (far[j].Base - far[i].Base).sqrMagnitude > Merge * Merge) continue;
                    used[j] = true;
                    sum += far[j].Base;
                    heatSum += far[j].Heat;
                    height = Mathf.Max(height, far[j].Height);
                    members++;
                }
                Vector3 root = sum / members + Vector3.up * height;
                float heat = Mathf.Clamp01(heatSum / members);
                float stage = SmoothStep(.05f, .9f, heat);
                float zoomScale = Mathf.Clamp(f.ZoomCells / 45f, 1f, 3.2f);   // 멀리서 볼수록 기둥을 키워 화면에서 같은 굵기로 읽히게
                float tall = (Mathf.Lerp(60f, 220f, stage) + height * 1.2f + members * 18f) * zoomScale;
                float seed = Unit(Hash((uint)(root.x * 13f + root.z * 29f)));
                Color tone = SmokeTone(Mathf.Max(heat, .35f));
                int count = Mathf.Max(4, Mathf.RoundToInt((6f + members * 2f) * f.Tier.SmokeScale));
                float r0 = (4f + members * 2f) * zoomScale, r1 = r0 + tall * .2f;
                for (int n = 0; n < count; n++)
                {
                    float age = Mathf.Repeat(now * .06f + seed + (float)n / count, 1f);
                    Vector3 pos = root + Vector3.up * (age * tall) + f.Wind * (age * tall * (.22f + f.WindStrength * .95f));
                    float radius = Mathf.Lerp(r0, r1, Mathf.Pow(age, .75f));
                    float alpha = Bell(age, .1f, .7f) * Mathf.Lerp(.4f, .85f, stage);
                    f.Particles.AddRound(FireParticleKind.Smoke, pos, radius, f.Camera, ToC(tone, alpha), seed + n * .09f, age, 0f, heat * .5f, 0f, n * 1.3f);
                }
                if (f.Tier.Density >= .9f)
                    f.Particles.AddAlongAxis(FireParticleKind.Flame, root - Vector3.up * height * .3f, root + Vector3.up * (height * .5f + 14f), 14f, f.Camera,
                        C(1f, .5f, .14f, .9f), seed, 1f);
            }
        }

        private static Color32 ToC(Color c, float alpha) => C(c.r, c.g, c.b, Mathf.Clamp01(alpha));
    }
}
