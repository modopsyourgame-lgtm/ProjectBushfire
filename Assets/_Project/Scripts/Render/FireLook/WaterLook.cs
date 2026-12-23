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
        internal const float DropSeconds = 3.2f, FallSeconds = .9f, AircraftAltitude = 38f, WetHoldSeconds = 1.6f, DropWetSeconds = 5f;
        private const int MaxDrops = 24;

        private struct Drop { public Vector3 Center; public float Radius, Born; public bool Retardant, Hot; public uint Seed; }

        private readonly List<Drop> drops = new();
        private readonly Dictionary<Aircraft, int> serials = new();
        private readonly Dictionary<int, float> wetUntil = new();
        private readonly List<int> expired = new();

        internal int ActiveStreams { get; private set; }
        internal int ActiveDrops => drops.Count;
        internal int SplashParticles { get; private set; }

        internal void Reset() { drops.Clear(); serials.Clear(); wetUntil.Clear(); }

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
            foreach (FireTruck truck in units.AllGroundTrucks)
            {
                if (truck.Lost || truck.IsStored || !truck.WaterFlowThisTick) continue;
                Vector3 target = f.GridToWorld(truck.LastSprayPoint);
                bool toBuilding = truck.LastSprayBuildingId >= 0;
                float fireFloorHeight = toBuilding && fireHeight != null ? fireHeight(truck.LastSprayBuildingId) : 0f;
                if (toBuilding && fires != null && truck.LastSprayBuildingId < fires.All.Count &&
                    (truck is LadderTruck || fires.All[truck.LastSprayBuildingId].HighRise))
                {
                    // 사다리차 · 고층 불 — 불 난 층(벽에서 차에 가장 가까운 점 · 그 층 높이)을 겨눈다(2026-12-20 · 고층은 일반 소방차도 2026-12-23).
                    target = f.GridToWorld(fires.All[truck.LastSprayBuildingId].NearestPoint(truck.Position)) + Vector3.up * fireFloorHeight;
                    MarkBuildingWet(truck.LastSprayBuildingId, now + WetHoldSeconds);
                }
                else if (toBuilding)
                {
                    float h = buildingHeight != null ? buildingHeight(truck.LastSprayBuildingId) : 8f;
                    target += Vector3.up * Mathf.Max(2f, h * .5f);
                    MarkBuildingWet(truck.LastSprayBuildingId, now + WetHoldSeconds);
                }
                else target += Vector3.up * 1.2f;
                Vector3 position = f.GridToWorld(truck.Position);
                if (!f.Visible((position + target) * .5f, Vector3.Distance(position, target) * .6f + 8f, frustum)) continue;
                bool hot = toBuilding ? burningBuilding != null && burningBuilding(truck.LastSprayBuildingId)
                                      : grid.GetCell(Mathf.FloorToInt(truck.LastSprayPoint.x), Mathf.FloorToInt(truck.LastSprayPoint.y)).state is CellState.Burning or CellState.Igniting;
                (bool ok, Vector3 tip) ladder = truck is LadderTruck && LadderTip != null ? LadderTip(truck) : (false, default);
                (bool ok, Vector3 a, Vector3 b) crew = toBuilding && CrewNozzles != null ? CrewNozzles(truck) : (false, default, default);
                if (crew.ok)
                {
                    // 대원 두 줄 = 소방차 한 줄만큼 — 가늘게 · 물방울 절반씩 · 끝 물보라와 수증기는 한 번만(2026-12-23 · 두 줄을 다 그리면 GPU가 2배).
                    EmitStream(f, position, target, hot, (uint)truck.GetHashCode(), crew.a, .5f);
                    EmitStream(f, position, target + Vector3.up * .6f, hot, (uint)truck.GetHashCode() + 17u, crew.b, .5f, false);
                }
                else EmitStream(f, position, target, hot, (uint)truck.GetHashCode(), ladder.ok ? ladder.tip : (Vector3?)null);
                ActiveStreams++;
            }

            // ── 항공 투하 ──
            foreach (Aircraft craft in units.Aircraft)
            {
                if (!serials.TryGetValue(craft, out int known)) { serials[craft] = craft.DropSerial; continue; }
                if (craft.DropSerial == known) continue;
                serials[craft] = craft.DropSerial;
                Vector3 center = f.GridToWorld(craft.LastDropPoint);
                float radius = Mathf.Max(8f, craft.LastDropRadiusCells * f.CellSize);
                bool hot = grid.GetCell(Mathf.FloorToInt(craft.LastDropPoint.x), Mathf.FloorToInt(craft.LastDropPoint.y)).state is CellState.Burning or CellState.Igniting;
                if (drops.Count >= MaxDrops) drops.RemoveAt(0);
                drops.Add(new Drop { Center = center, Radius = radius, Born = now, Retardant = craft.LastDropWasRetardant, Hot = hot, Seed = (uint)(craft.DropSerial * 7919 + serials.Count) });
                if (fires != null && !craft.LastDropWasRetardant) WetBuildingsAround(fires, craft.LastDropPoint, craft.LastDropRadiusCells + 1f, now + DropWetSeconds);
            }
            for (int i = drops.Count - 1; i >= 0; i--)
            {
                if (now - drops[i].Born > DropSeconds) { drops.RemoveAt(i); continue; }
                if (!f.Visible(drops[i].Center + Vector3.up * 20f, drops[i].Radius + AircraftAltitude, frustum)) continue;
                EmitDrop(f, drops[i], now);
            }
        }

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

        private void EmitStream(FireLookFrame f, Vector3 truckPosition, Vector3 target, bool hot, uint seedBase, Vector3? nozzleAt = null, float share = 1f, bool splashEnd = true)
        {
            FireLookParticles P = f.Particles;
            Camera cam = f.Camera;
            Vector3 flat = target - truckPosition;
            flat.y = 0f;
            float distance = Mathf.Max(3f, flat.magnitude);
            Vector3 along = flat / distance;
            Vector3 nozzle = nozzleAt ?? truckPosition + Vector3.up * 3.1f + along * 2.6f;
            if (nozzleAt.HasValue) { flat = target - nozzle; flat.y = 0f; distance = Mathf.Max(3f, flat.magnitude); }
            float peak = Mathf.Clamp(distance * .16f + 1.2f, 1.4f, 9f);
            float seed = Unit(Hash(seedBase));
            Vector3 PointAt(float s) => Vector3.Lerp(nozzle, target, s) + Vector3.up * (peak * 4f * s * (1f - s));

            int Segments = Mathf.Clamp(Mathf.RoundToInt(Vector3.Distance(nozzle, target) / 3.5f), 9, 18);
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
                Vector3 p = PointAt(s) + new Vector3(Mathf.Sin(i * 3.1f + seed * 9f), Mathf.Cos(i * 2.3f), Mathf.Cos(i * 1.7f + seed * 5f)) * (.18f + .5f * s);
                P.AddRound(FireParticleKind.Droplet, p, .15f + .08f * s, cam, C(.8f, .9f, 1f, .75f), seed + i * .1f, 1f);
            }
            if (!splashEnd) return;
            // 끝 물보라 · 수증기
            int splash = Mathf.Max(4, Mathf.RoundToInt(10f * f.Tier.Density));
            for (int i = 0; i < splash; i++)
            {
                float age = Mathf.Repeat(f.Time * 1.7f + seed + (float)i / splash, 1f);
                float angle = i * 2.399f + seed * 6f;
                Vector3 p = target + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (age * 2.8f) + Vector3.up * (age * (1f - age) * 4.2f);
                P.AddRound(FireParticleKind.Droplet, p, .22f + age * .5f, cam, C(.85f, .93f, 1f, Bell(age, .1f, .7f) * .55f), seed + i * .13f, 1f - age);
                SplashParticles++;
            }
            if (hot)
            {
                int steam = Mathf.Max(2, Mathf.RoundToInt(4f * f.Tier.Density));
                for (int i = 0; i < steam; i++)
                {
                    float age = Mathf.Repeat(f.Time * .55f + seed + (float)i / steam, 1f);
                    Vector3 p = target + Vector3.up * (age * 9f) + f.Wind * (age * age * (4f + f.WindStrength * 8f));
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
            float fade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 2.2f) / (DropSeconds - 2.2f)));
            int columns = Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp(drop.Radius * .9f, 6f, 36f) * f.Tier.Density), 4, 48);
            Color32 tint = drop.Retardant ? C(1f, .45f, .4f, .62f) : C(.86f, .93f, 1f, .62f);
            Color32 mist = drop.Retardant ? C(1f, .62f, .55f, 1f) : C(.9f, .95f, 1f, 1f);
            for (int i = 0; i < columns; i++)
            {
                uint h = Hash(drop.Seed * 131u + (uint)i * 977u);
                float angle = Unit(h) * 6.2831853f;
                float radial = Mathf.Sqrt(Unit(Hash(h ^ 0x5bd1e995u))) * drop.Radius;
                Vector3 ground = drop.Center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radial;
                float delay = Unit(Hash(h ^ 0x27d4eb2fu)) * .7f;
                float s = (age - delay) / FallSeconds;
                if (s > 0f && s < 1f)
                {
                    float bottom = AircraftAltitude * (1f - s * s);
                    float length = 8f + 6f * Unit(Hash(h ^ 3u));
                    P.AddAlongAxis(FireParticleKind.WaterStream, ground + Vector3.up * bottom, ground + Vector3.up * (bottom + length), 1.6f + .6f * Unit(h), cam, tint, Unit(h), fade);
                }
                else if (s >= 1f)
                {
                    float t = Mathf.Clamp01((s - 1f) * FallSeconds / (DropSeconds - delay - FallSeconds));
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
