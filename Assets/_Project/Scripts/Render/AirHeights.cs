using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 도시 위를 나는 항공기의 높이(2026-12-25 · claude/aircraft-check · <b>그림만</b> — 시뮬은 높이를 모른다). 좌표는 모두 지형 좌표(m).
    ///
    /// <b>순항</b> — 지면 + 45m. 둘레(<c>AirRoofLookMeters</c>)의 가장 높은 지붕 + <c>AirRoofClearanceMeters</c>보다 낮으면 그만큼 올린다.
    /// 자리마다 정해진 높이라(시간이 아니라) 빠른 기체도 높은 건물에 닿기 전에 비탈(<c>AirClimbSlope</c>)을 타고 미리 오르고, 지나면 내려온다.
    /// <b>낮은 곳</b> — 기지에 내리거나 물을 뜨러 갈 때는 <see cref="Glide"/>를 타고 내려가되, 가까운 건물 · 다리 · 나무 위(<see cref="Floor"/>) 아래로는 안 내려간다.
    /// <b>물가</b> — 물 푸는 자리가 물가에 붙어 있으면 그리는 자리만 강 안쪽으로 민다(<see cref="WaterShift"/>).
    /// </summary>
    public sealed class AirHeights
    {
        /// <summary>이보다 낮게 어림한 건물은 순항 45m가 이미 15m 넘게 위다.</summary>
        private const float TallEstimateMeters = 18f;
        /// <summary>둘레에 더하는 여유(m) — 칸 표본(20m)과 겹침 회피로 옆으로 밀린 만큼(30m).</summary>
        private const float SampleMarginMeters = 60f;
        /// <summary>물가 · 길가에 있을 수 있는 가로수 높이(m)와 수관 반지름(m).</summary>
        private const float RoadsideTreeMeters = 10f, CrownMeters = 4f;

        private readonly FireGrid grid;
        private readonly SimConfig config;
        private readonly TreeLibrary trees;
        private readonly Func<float, float, float> surface;
        private readonly Func<Building, Bounds> boundsOf;
        private readonly float cell;
        private float[] cruise, deckTop, treeTop;
        private float probe = float.NaN;
        private readonly Dictionary<int, Bounds> facilities = new();
        private readonly HashSet<int> seen = new();

        /// <param name="boundsOf">건물 겉면 상자(지형 좌표).</param>
        public AirHeights(FireGrid grid, SimConfig config, TreeLibrary trees, Func<float, float, float> surface, Func<Building, Bounds> boundsOf)
        {
            this.grid = grid;
            this.config = config;
            this.trees = trees;
            this.surface = surface;
            this.boundsOf = boundsOf;
            cell = config.CellSizeMeters;
        }

        public bool For(FireGrid other) => ReferenceEquals(grid, other);

        /// <summary>기지 건물(헬기장 건물 · 격납고)의 상자 — 그리기가 알려 준다.</summary>
        public void NoteFacility(int id, Bounds local) => facilities[id] = local;

        /// <summary>지형 표시 과장(F5)이 바뀌었으면 다시 만든다. 항공기를 그리는 프레임마다 부른다(보통은 비교 하나).</summary>
        public void Refresh()
        {
            Vector2 c = grid.City.Center;
            float now = surface(c.x, c.y) + 3f * surface(c.x + grid.City.Radius * .5f, c.y) + 7f * surface(2f, 2f);
            if (cruise != null && now == probe) return;
            probe = now;
            Build();
        }

        private void Build()
        {
            int w = grid.Width, h = grid.Height;
            cruise = new float[w * h];
            deckTop = new float[w * h];
            treeTop = new float[w * h];
            float[] lifts = CityStreets.BridgeLifts(grid, grid.City, surface);
            for (int i = 0; i < cruise.Length; i++)
            {
                int x = i % w, y = i / w;
                float ground = surface(x + .5f, y + .5f);
                cruise[i] = CruiseGround(x, y) + UnitModels.CruiseAltitude;
                deckTop[i] = IsDeck(x, y) ? ground + lifts[i] + 1.1f : float.NegativeInfinity;
                TreeKind kind = trees != null && grid.GetCell(x, y).fuel is FuelType fuel ? trees.KindFor(fuel) : null;
                float tree = kind != null && kind.treesPerCell > 0 ? kind.heightMeters * (1f + kind.heightJitter) : 0f;
                treeTop[i] = grid.IsWater(x, y) || deckTop[i] > float.NegativeInfinity ? float.NegativeInfinity : ground + Mathf.Max(tree, RoadsideTreeMeters);
            }

            float flat = config.AirRoofLookMeters + SampleMarginMeters;
            foreach (Building b in grid.Buildings.All)
            {
                if (b.State == BuildingState.Collapsed || BuildingBoxes.HeightMeters(b, config) < TallEstimateMeters && b.HeightMeters < TallEstimateMeters) continue;
                Bounds box = boundsOf(b);
                float need = box.max.y + config.AirRoofClearanceMeters + 1f;
                float ground = surface(b.Center.x, b.Center.y) + UnitModels.CruiseAltitude;
                // 부드러운 비탈(smoothstep)의 가장 가파른 곳이 평균의 1.5배라 그만큼 길게.
                float run = Mathf.Max(60f, (need - ground + 20f) * 1.5f / config.AirClimbSlope), reach = flat + run;
                int x0 = Mathf.Max(0, Mathf.FloorToInt((box.min.x - reach) / cell)), x1 = Mathf.Min(w - 1, Mathf.CeilToInt((box.max.x + reach) / cell));
                int y0 = Mathf.Max(0, Mathf.FloorToInt((box.min.z - reach) / cell)), y1 = Mathf.Min(h - 1, Mathf.CeilToInt((box.max.z + reach) / cell));
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        int i = y * w + x;
                        float low = CruiseGround(x, y) + UnitModels.CruiseAltitude;
                        if (need <= low) continue;
                        float d = Distance(box, (x + .5f) * cell, (y + .5f) * cell);
                        if (d >= reach) continue;
                        cruise[i] = Mathf.Max(cruise[i], low + (need - low) * (1f - Mathf.SmoothStep(0f, 1f, (d - flat) / run)));
                    }
            }
        }

        /// <summary>순항이 재는 땅 — 이 칸, 또는 옆 두 칸 안의 비탈이 8m 넘게 높으면 그만큼 올린다(날개 60m짜리가 비탈의 나무를 스치지 않게).</summary>
        private float CruiseGround(int x, int y)
        {
            float best = surface(x + .5f, y + .5f);
            for (int oy = -2; oy <= 2; oy++)
                for (int ox = -2; ox <= 2; ox++) best = Mathf.Max(best, surface(x + ox + .5f, y + oy + .5f) - 8f);
            return best;
        }

        /// <summary>이 자리에서 날개 밑(반지름 half m)의 가장 높은 땅 — waterOnly면 물 위의 점만.</summary>
        public float GroundUnder(Vector2 at, float half, bool waterOnly)
        {
            float best = surface(at.x, at.y);
            for (int ring = 1; ring <= 2; ring++)
                for (int k = 0; k < 8; k++)
                {
                    float a = k * Mathf.PI * .25f, r = half / cell * ring * .5f;
                    float x = at.x + Mathf.Cos(a) * r, y = at.y + Mathf.Sin(a) * r;
                    if (waterOnly && !grid.IsWater(Mathf.FloorToInt(x), Mathf.FloorToInt(y))) continue;
                    best = Mathf.Max(best, surface(x, y));
                }
            return best;
        }

        private bool IsDeck(int x, int y) => grid.City.IsBridge(x, y) || grid.City.WasWater(x, y) && grid.IsRoad(x, y);

        private static float Distance(Bounds b, float x, float z)
        {
            float dx = Mathf.Max(0f, Mathf.Abs(x - b.center.x) - b.extents.x), dz = Mathf.Max(0f, Mathf.Abs(z - b.center.z) - b.extents.z);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>순항 높이(지형 좌표 y) — 칸 사이는 이어 붙인다.</summary>
        public float Cruise(Vector2 at)
        {
            int w = grid.Width, h = grid.Height;
            float fx = Mathf.Clamp(at.x - .5f, 0f, w - 1.001f), fy = Mathf.Clamp(at.y - .5f, 0f, h - 1.001f);
            int x = (int)fx, y = (int)fy;
            float a = Mathf.Lerp(cruise[y * w + x], cruise[y * w + x + 1], fx - x), b = Mathf.Lerp(cruise[(y + 1) * w + x], cruise[(y + 1) * w + x + 1], fx - x);
            return Mathf.Lerp(a, b, fy - y);
        }

        /// <summary>낮은 자리(기지 · 물)에서 d미터 떨어졌을 때 그 자리보다 얼마나 높이 있나 — 끝은 눕고 멀수록 0.4 비탈(0.35에서는 헬기장으로 돌아올 때 250m 밖 고층 위 여유가 12m였다).</summary>
        public static float Glide(float d) => .4f * d * d / (d + 40f);

        /// <summary>
        /// 이 자리에서 안 부딪치는 가장 낮은 높이(지형 좌표 y). 반지름 half(m) 안에 걸리는 것 위로, 떨어질수록 2 : 1로 낮아진다.
        /// home(기지 자리) 안의 나무는 게임이 치워 둔다.
        /// </summary>
        public float Floor(Vector2 at, float half, RectInt home)
        {
            const float Fall = 2f;
            float gap = config.AirObstacleGapMeters, best = GroundUnder(at, half, false) + .5f;
            float px = at.x * cell, pz = at.y * cell;
            int r = Mathf.CeilToInt((half + 50f) / cell), cx = Mathf.FloorToInt(at.x), cy = Mathf.FloorToInt(at.y);
            seen.Clear();
            for (int y = cy - r; y <= cy + r; y++)
                for (int x = cx - r; x <= cx + r; x++)
                {
                    if (!grid.InBounds(x, y)) continue;
                    AddBuilding(grid.Buildings.AtCell(x, y));
                    AddBuilding(grid.Buildings.SecondAtCell(x, y));
                    int i = y * grid.Width + x;
                    bool cleared = home.Contains(new Vector2Int(x, y));
                    float top = Mathf.Max(deckTop[i], cleared ? float.NegativeInfinity : treeTop[i]);
                    if (float.IsNegativeInfinity(top)) continue;
                    float dx = Mathf.Max(0f, Mathf.Max(x * cell - px, px - (x + 1) * cell)), dz = Mathf.Max(0f, Mathf.Max(y * cell - pz, pz - (y + 1) * cell));
                    float d = Mathf.Sqrt(dx * dx + dz * dz) - half - (top == deckTop[i] ? 0f : CrownMeters);
                    best = Mathf.Max(best, top + gap - Fall * Mathf.Max(0f, d));
                }
            foreach (Bounds box in facilities.Values) best = Mathf.Max(best, box.max.y + gap - Fall * Mathf.Max(0f, Distance(box, px, pz) - half));
            return best;

            void AddBuilding(Building b)
            {
                if (b == null || b.State == BuildingState.Collapsed || !seen.Add(b.Id)) return;
                Bounds box = boundsOf(b);
                best = Mathf.Max(best, box.max.y + gap - Fall * Mathf.Max(0f, Distance(box, px, pz) - half));
            }
        }

        // ── 물가에서 떨어지기 ──────────────────────────────────────────

        /// <summary>이 점에서 가장 가까운 뭍 · 다리까지(칸 · 3칸에서 자름). 물 위가 아니면 0.</summary>
        public float ShoreDistance(Vector2 p)
        {
            int cx = Mathf.FloorToInt(p.x), cy = Mathf.FloorToInt(p.y);
            if (!Open(cx, cy)) return 0f;
            float best = 9f;
            for (int y = cy - 3; y <= cy + 3; y++)
                for (int x = cx - 3; x <= cx + 3; x++)
                {
                    if (Open(x, y)) continue;
                    float dx = Mathf.Max(0f, Mathf.Max(x - p.x, p.x - x - 1f)), dy = Mathf.Max(0f, Mathf.Max(y - p.y, p.y - y - 1f));
                    best = Mathf.Min(best, dx * dx + dy * dy);
                }
            return Mathf.Sqrt(best);
        }

        private bool Open(int x, int y) => grid.InBounds(x, y) && grid.IsWater(x, y) && !IsDeck(x, y);

        /// <summary>헬기가 물을 푸는 자리(칸 중심)에서 그림만 옮길 양(칸) — 2칸 안에서 물가와 needMeters만큼 떨어지는 가장 가까운 곳.</summary>
        public Vector2 WaterShift(Vector2 at, float needMeters)
        {
            float need = needMeters / cell, bestScore = float.NegativeInfinity;
            Vector2 best = Vector2.zero;
            for (int iy = -8; iy <= 8; iy++)
                for (int ix = -8; ix <= 8; ix++)
                {
                    var o = new Vector2(ix, iy) * .25f;
                    float score = Mathf.Min(need, ShoreDistance(at + o)) * 4f - o.magnitude * .25f;
                    if (score > bestScore) { bestScore = score; best = o; }
                }
            return best;
        }

        /// <summary>
        /// 급수 구간을 따라 1칸마다 옆으로 얼마나 밀어 그릴까(칸 · 왼쪽 +) — 날개가 물가에 안 걸리게 강 가운데로 완만하게 휜다(그림만).
        /// 자리마다 물가까지의 거리를 벌되 이웃 자리와 4분의 1칸 넘게 안 꺾이는 길 가운데 가장 좋은 것(동적 계획).
        /// </summary>
        public float[] RunShift(Vector2 start, Vector2 end, float needMeters)
        {
            const int Half = 16;   // ±4칸
            const float Step = .25f;
            float need = needMeters / cell;
            Vector2 dir = (end - start).normalized, side = new(-dir.y, dir.x);
            int n = Mathf.Max(1, Mathf.CeilToInt((end - start).magnitude)), w = Half * 2 + 1;
            var best = new float[(n + 1) * w];
            var from = new int[(n + 1) * w];
            for (int k = 0; k <= n; k++)
                for (int j = 0; j < w; j++)
                {
                    float o = (j - Half) * Step, clear = Mathf.Min(need, ShoreDistance(Vector2.Lerp(start, end, k / (float)n) + side * o));
                    float own = clear * clear * 4f + clear * 2f - Mathf.Abs(o) * .05f, top = 0f;
                    int pick = j;
                    if (k > 0)
                    {
                        top = float.NegativeInfinity;
                        for (int p = Mathf.Max(0, j - 1); p <= Mathf.Min(w - 1, j + 1); p++)
                        {
                            float score = best[(k - 1) * w + p] - (p == j ? 0f : .1f);
                            if (score > top) { top = score; pick = p; }
                        }
                    }
                    best[k * w + j] = own + top;
                    from[k * w + j] = pick;
                }
            int at = 0;
            for (int j = 1; j < w; j++) if (best[n * w + j] > best[n * w + at]) at = j;
            var raw = new float[n + 1];
            for (int k = n; k >= 0; k--) { raw[k] = (at - Half) * Step; at = from[k * w + at]; }
            var smooth = new float[n + 1];
            for (int k = 0; k <= n; k++)
            {
                float sum = 0f;
                int count = 0;
                for (int d = -2; d <= 2; d++) if (k + d >= 0 && k + d <= n) { sum += raw[k + d]; count++; }
                smooth[k] = sum / count;
            }
            return smooth;
        }

        /// <summary><see cref="RunShift"/>의 t(0~1) 자리 값.</summary>
        public static float ShiftAt(float[] shift, float t)
        {
            if (shift == null || shift.Length == 0) return 0f;
            float f = Mathf.Clamp01(t) * (shift.Length - 1);
            int i = Mathf.Min((int)f, shift.Length - 1), j = Mathf.Min(i + 1, shift.Length - 1);
            return Mathf.Lerp(shift[i], shift[j], f - i);
        }
    }
}
