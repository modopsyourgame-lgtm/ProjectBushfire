using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;
using static Bushfire.Render.FireLookMath;

namespace Bushfire.Render
{
    /// <summary>
    /// 산불의 모습(B3 · 2026-12-17 · 표시 전용). 이어진 불을 하나의 영역으로 묶는 바닥 불길(<see cref="FireRegionSurface"/>)은 그대로 두고
    ///   · 불타는 칸의 <b>앞쪽 줄</b>(안 탄 가연 칸과 맞닿은 칸)에 세기에 맞는 높이의 불길 혀를 세운다(나무가 타면 나무 높이만큼 더 높다).
    ///   · 타는 칸이 모인 곳마다 큰 연기 기둥(가까운 칸은 한 기둥으로 합쳐진다 · 바람 따라 기운다 · 하늘 높이)
    ///   · 불씨 — 센 앞줄에서 바람 방향으로 날고, 실제 비화(<see cref="FireGrid.SpotOrigins"/>)가 있으면 그 착지 자리까지 호를 그린다.
    /// 칸 하나의 입자는 칸 번호 해시로 정해져 칸이 늘고 줄어도 다른 칸이 튀지 않는다.
    /// </summary>
    internal sealed class WildfireLook
    {
        internal const float EmberSeconds = 2.4f;
        private const int Bucket = 8;
        private struct FrontCell { public int X, Y; public float Strength, Canopy, Visibility, Wet; public uint Seed; }
        private struct Plume { public Vector2 Sum; public float Strength; public int Count; public float Canopy; public float MaxStrength; }
        private struct Ember { public Vector3 From, To; public float Born, Arc; }

        private readonly List<FrontCell> front = new();
        private readonly Dictionary<int, Plume> plumes = new();
        private readonly List<KeyValuePair<int, Plume>> ranked = new();
        private readonly List<Ember> embers = new();
        private int spotsSeen;
        private FireGrid knownGrid;
        private bool collecting;

        internal int FrontCells { get; private set; }
        internal int Columns { get; private set; }
        internal int ActiveEmbers => embers.Count;
        internal int LastFlames { get; private set; }

        internal void Reset() { front.Clear(); plumes.Clear(); embers.Clear(); spotsSeen = 0; knownGrid = null; }

        internal void Begin() { front.Clear(); plumes.Clear(); collecting = true; }

        /// <summary>불타는 칸 하나(숲 · 초지). 앞줄이면 불길 후보로, 어느 쪽이든 연기 기둥 후보 묶음에 더한다.</summary>
        internal void Add(FireGrid grid, int x, int y, float strength, float canopyMeters, float visibility, float wetScale)
        {
            if (!collecting || visibility <= .02f) return;
            int key = (y / Bucket) * 4096 + x / Bucket;
            plumes.TryGetValue(key, out Plume p);
            p.Sum += new Vector2(x + .5f, y + .5f) * strength;
            p.Strength += strength;
            p.Count++;
            p.Canopy = Mathf.Max(p.Canopy, canopyMeters);
            p.MaxStrength = Mathf.Max(p.MaxStrength, strength);
            plumes[key] = p;
            if (!IsFront(grid, x, y)) return;
            front.Add(new FrontCell { X = x, Y = y, Strength = strength, Canopy = canopyMeters, Visibility = visibility, Wet = wetScale, Seed = Hash(unchecked((uint)x * 0x9e3779b9u ^ (uint)y * 0x85ebca6bu)) });
        }

        private static bool IsFront(FireGrid grid, int x, int y)
        {
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= grid.Width || ny >= grid.Height) continue;
                    Cell n = grid.GetCell(nx, ny);
                    if (n.state == CellState.Unburnt && FireGrid.IsCellFlammable(n)) return true;
                }
            return false;
        }

        internal void Emit(FireLookFrame f, FireGrid grid, Plane[] frustum, Func<Vector2Int, bool> hiddenByCity)
        {
            collecting = false;
            FireLookParticles P = f.Particles;
            Camera cam = f.Camera;
            FrontCells = front.Count;
            LastFlames = 0;
            Columns = 0;
            if (grid != knownGrid) { knownGrid = grid; spotsSeen = grid.SpotOrigins.Count; embers.Clear(); }
            if (f.Detail == FireEffects.Detail.Overview && front.Count == 0 && plumes.Count == 0) { EmitEmbers(f, grid, frustum); return; }

            // ── 앞줄 불길 ──
            float keep = front.Count == 0 ? 1f : Mathf.Min(1f, f.Tier.WildCells / (float)front.Count);
            if (f.Detail == FireEffects.Detail.Distant) keep *= .55f;
            if (f.Detail == FireEffects.Detail.Overview) keep = 0f;
            float d = f.Tier.Density;
            foreach (FrontCell cell in front)
            {
                if (Unit(cell.Seed) > keep) continue;
                Vector3 ground = f.GridToWorld(new Vector2(cell.X + .5f + (Unit(Hash(cell.Seed ^ 1u)) - .5f) * .7f, cell.Y + .5f + (Unit(Hash(cell.Seed ^ 2u)) - .5f) * .7f));
                if (!f.Visible(ground + Vector3.up * 8f, 26f, frustum)) continue;
                float strength = Mathf.Clamp01(cell.Strength) * Mathf.Lerp(1f, .45f, 1f - cell.Wet) * cell.Visibility;
                float crown = cell.Canopy * .85f;
                float flame = Mathf.Lerp(4.5f, 20f, strength) * Mathf.Lerp(.5f, 1f, cell.Wet);
                float tongues = f.Detail == FireEffects.Detail.Tactical ? 2f : 3f;
                int n = Mathf.Max(1, Mathf.RoundToInt(tongues * d));
                for (int t = 0; t < n; t++)
                {
                    float ts = Unit(Hash(cell.Seed + (uint)t * 41u));
                    float len = (crown * (.55f + .45f * ts) + flame * (.7f + .6f * ts));
                    Vector3 basePoint = ground + Vector3.up * (crown * .35f) + new Vector3(Mathf.Sin(ts * 17f), 0f, Mathf.Cos(ts * 13f)) * (2.5f + 3f * t);
                    Vector3 dir = (Vector3.up + f.Wind * (.18f + f.WindStrength * .55f + .1f * Mathf.Sin(f.Time * 1.3f + ts * 9f))).normalized;
                    P.AddAlongAxis(FireParticleKind.Flame, basePoint, basePoint + dir * len, len * .5f + 1.8f, cam, C(1f, .5f, .13f, Mathf.Clamp01(.55f + strength * .5f)), ts, 1f, 0f, .1f);
                    LastFlames++;
                }
                if (strength > .55f && f.Tier.Embers > .3f && Unit(Hash(cell.Seed ^ 9u)) < .45f * f.Tier.Embers)
                {
                    float age = Mathf.Repeat(f.Time * .42f + Unit(Hash(cell.Seed ^ 5u)), 1f);
                    Vector3 pos = ground + Vector3.up * (4f + age * (crown + flame) * 2.2f) + f.Wind * (age * age * (30f + f.WindStrength * 120f)) +
                                  new Vector3(Mathf.Sin(age * 9f + cell.Seed), 0f, Mathf.Cos(age * 7f)) * (age * 4f);
                    P.AddAlongAxis(FireParticleKind.Spark, pos, pos + (Vector3.up * 3f + f.Wind * 4f).normalized * .45f, .3f, cam, C(1f, .6f, .2f, 1f - age), age, 1f - age);
                }
            }

            // ── 연기 기둥 — 타는 칸이 모인 곳마다(가까운 것은 한 기둥) ──
            ranked.Clear();
            foreach (var pair in plumes) ranked.Add(pair);
            ranked.Sort((a, b) => b.Value.Strength.CompareTo(a.Value.Strength));
            int limit = f.Detail switch { FireEffects.Detail.Close => 7, FireEffects.Detail.Tactical => 10, FireEffects.Detail.Distant => 10, _ => 8 };
            limit = Mathf.Max(2, Mathf.RoundToInt(limit * Mathf.Lerp(.5f, 1.4f, f.Tier.SmokeScale / 1.5f)));
            for (int i = 0; i < ranked.Count && Columns < limit; i++)
            {
                Plume p = ranked[i].Value;
                float mean = p.Strength / Mathf.Max(1, p.Count);
                if (mean < .12f && p.Count < 3) continue;
                Vector2 center = p.Sum / Mathf.Max(.001f, p.Strength);
                Vector3 root = f.GridToWorld(center) + Vector3.up * (p.Canopy * .6f);
                float size01 = Mathf.Clamp01(p.Count / 14f);
                float tall = Mathf.Lerp(150f, 520f, Mathf.Clamp01(mean * .6f + size01 * .6f));
                float r0 = 14f + Mathf.Sqrt(p.Count) * 9f;
                float r1 = r0 + tall * .2f;
                float seed = Unit(Hash((uint)(i * 8191 + (int)(center.x * 7f) + (int)(center.y * 131f))));
                float baseAlpha = Mathf.Lerp(.42f, .85f, Mathf.Clamp01(mean + size01 * .4f));
                if (!f.Visible(root + Vector3.up * tall * .5f, tall * .7f + 80f, frustum)) continue;
                int count = Mathf.Max(5, Mathf.RoundToInt(Mathf.Lerp(8f, 22f, size01) * d * f.Tier.SmokeScale * (f.Detail == FireEffects.Detail.Overview ? .7f : 1f)));
                Color tone = Color.Lerp(new Color(.30f, .24f, .19f), new Color(.07f, .065f, .06f), Mathf.Clamp01(mean * 1.4f));
                for (int n = 0; n < count; n++)
                {
                    float age = Mathf.Repeat(f.Time * .04f + seed + (float)n / count, 1f);
                    Vector3 pos = root + Vector3.up * (age * tall) + f.Wind * (age * tall * (.2f + f.WindStrength * 1f));
                    pos += new Vector3(Mathf.Sin(age * 6f + seed * 17f), 0f, Mathf.Cos(age * 4.7f + seed * 9f)) * (age * r1 * .3f);
                    float radius = Mathf.Lerp(r0, r1, Mathf.Pow(age, .7f));
                    float alpha = Bell(age, .08f, .72f) * baseAlpha * f.EquipmentFade(pos, radius);
                    P.AddRound(FireParticleKind.Smoke, pos, radius, cam, new Color32((byte)(tone.r * 255f), (byte)(tone.g * 255f), (byte)(tone.b * 255f), (byte)(Mathf.Clamp01(alpha) * 255f)),
                        seed + n * .06f, age, 0f, mean, 0f, n * 1.9f);
                }
                Columns++;
            }

            EmitEmbers(f, grid, frustum);
        }

        // ── 비화 불씨 호 — 실제 비화 착지(SpotOrigins)를 따른다 ──
        private void EmitEmbers(FireLookFrame f, FireGrid grid, Plane[] frustum)
        {
            var spots = grid.SpotOrigins;
            if (spots.Count < spotsSeen) spotsSeen = 0;
            for (; spotsSeen < spots.Count; spotsSeen++)
            {
                FireGrid.SpotOrigin spot = spots[spotsSeen];
                Vector2 land = new(spot.Cell.x + .5f, spot.Cell.y + .5f);
                Vector2 wind2 = new(f.Wind.x, f.Wind.z);
                Vector2 source = land - wind2 * 6f;
                for (float step = 2f; step <= 40f; step += 2f)   // 바람 윗쪽으로 거슬러 처음 만나는 타는 칸이 출발점
                {
                    Vector2 probe = land - wind2 * step;
                    int px = Mathf.FloorToInt(probe.x), py = Mathf.FloorToInt(probe.y);
                    if (px < 0 || py < 0 || px >= grid.Width || py >= grid.Height) break;
                    if (grid.GetCell(px, py).state == CellState.Burning) { source = probe; break; }
                }
                if (embers.Count >= 40) embers.RemoveAt(0);
                float distance = Vector2.Distance(source, land) * f.CellSize;
                embers.Add(new Ember { From = f.GridToWorld(source) + Vector3.up * 6f, To = f.GridToWorld(land), Born = f.Time, Arc = Mathf.Clamp(distance * .35f, 8f, 60f) });
            }
            Camera cam = f.Camera;
            for (int i = embers.Count - 1; i >= 0; i--)
            {
                float age = (f.Time - embers[i].Born) / EmberSeconds;
                if (age > 1.15f) { embers.RemoveAt(i); continue; }
                Ember e = embers[i];
                if (!f.Visible(Vector3.Lerp(e.From, e.To, .5f), Vector3.Distance(e.From, e.To) * .6f + 20f, frustum)) continue;
                int trail = Mathf.Max(3, Mathf.RoundToInt(6f * f.Tier.Embers));
                for (int k = 0; k < trail; k++)
                {
                    float a = Mathf.Clamp01(age - k * .035f);
                    if (a <= 0f) continue;
                    Vector3 pos = Vector3.Lerp(e.From, e.To, a) + Vector3.up * (e.Arc * 4f * a * (1f - a));
                    float life = 1f - k / (float)trail;
                    f.Particles.AddAlongAxis(FireParticleKind.Spark, pos, pos + Vector3.up * .3f, .5f + .25f * life, cam, C(1f, .55f, .15f, life), k * .17f, life * (age < 1f ? 1f : Mathf.Clamp01(1.15f - age) * 6f));
                }
                if (age >= 1f)   // 착지 — 작은 불꽃 번쩍임과 연기 한 점
                {
                    float t = Mathf.Clamp01((age - 1f) / .15f);
                    f.Particles.AddAlongAxis(FireParticleKind.Flame, e.To, e.To + Vector3.up * (3f + 2f * t), 2.4f, cam, C(1f, .55f, .15f, 1f - t), e.Born, 1f);
                }
            }
        }
    }
}
