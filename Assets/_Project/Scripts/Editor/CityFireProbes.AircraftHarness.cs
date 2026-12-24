using System;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static partial class CityFireProbes
    {
        /// <summary>
        /// 항공기 검사 공용(2026-12-25 · claude/aircraft-check) — 게임과 같은 순서로 틱을 돌리고 <b>게임이 그리는 항공기 행렬</b>(UnitModels.LastAirDraws)을 60프레임으로
        /// 받아 건물 겉면(BuildingShape) · 다리 · 나무와 대 본다. 화면은 필요 없다(카메라 객체만).
        /// </summary>
        private sealed class AircraftHarness : IDisposable
        {
            public readonly SimConfig Config;
            public readonly GameSession Session;
            public readonly BuildingFires Fires;
            public readonly FireGrid Grid;
            public readonly CityLayout City;
            public readonly UnitModels Models = new();
            public readonly BuildingBoxes Boxes = new();
            private readonly GameObject cameraObject;
            private readonly Camera camera;
            private readonly float cell;
            private readonly float[] deckTop;
            private readonly float[] treeTop;
            private float accumulator;
            public float FrameSeconds = 1f / 60f;
            public int Speed = 1;
            public float RealSeconds { get; private set; }

            public UnitManager Units => Session.Units;

            public AircraftHarness(int seed = 12345, int year = 5, bool everyBase = true)
            {
                var (config, catalog) = Assets();
                Config = config;
                Session = new GameSession(config, catalog, seed, stationStorage: true, airBases: true, cityFires: true);
                Session.Grid.Quiet = true;
                Session.Buildings.ScheduleFirstFire(-1f);
                Session.Buildings.RandomFiresEnabled = false;
                Session.Mission.Season.ImportState(Season.Fire, year, 0f);
                Session.SyncShopYear();
                Session.Profile.Earn(50_000_000f);
                if (everyBase) foreach (FireStation site in Session.AirSites.ToList()) CallInternal(Session, "TryBuyAirStation", site.AirStationId, null);
                Fires = Session.Buildings;
                Grid = Session.Grid;
                City = Grid.City;
                cell = config.CellSizeMeters;
                var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
                Models.Bind(palette, UnitModelImport.LoadTruckMesh(), UnitModelImport.LoadScooperMesh());
                Boxes.Bind(palette, config);
                cameraObject = new GameObject("aircraft probe camera");
                camera = cameraObject.AddComponent<Camera>();
                camera.transform.position = new Vector3(Grid.Width * cell * .5f, 3000f, Grid.Height * cell * .5f);
                deckTop = BridgeTops();
                treeTop = TreeTops();
                Models.Heights = new AirHeights(Grid, config, AssetDatabase.LoadAssetAtPath<TreeLibrary>("Assets/_Project/Data/TreeLibrary.asset"), Surface, b => ShapeOf(b.Id).Bounds);
            }

            public Aircraft Buy(AircraftKind kind)
            {
                UpgradeKind item = PlayerProfile.AircraftItem(kind);
                foreach (FireStation site in Session.AirSites)
                    if (Session.Profile.OwnsAirStation(site.AirStationId) && Session.Profile.StationAcceptsAircraft(site.AirStationId, kind) &&
                        CallInternal(Session, "TryBuyAircraft", item, site.AirStationId, null)) break;
                Session.RebuildForNewFire();
                return Units.Aircraft.LastOrDefault(a => a.Kind == kind);
            }

            public float Surface(float gx, float gy)
            {
                float fx = Mathf.Clamp(gx - .5f, 0f, Grid.Width - 1.001f), fy = Mathf.Clamp(gy - .5f, 0f, Grid.Height - 1.001f);
                int x = Mathf.FloorToInt(fx), y = Mathf.FloorToInt(fy);
                float E(int ax, int ay) => Grid.GetCell(Mathf.Min(ax, Grid.Width - 1), Mathf.Min(ay, Grid.Height - 1)).elevation;
                return Mathf.Lerp(Mathf.Lerp(E(x, y), E(x + 1, y), fx - x), Mathf.Lerp(E(x, y + 1), E(x + 1, y + 1), fx - x), fy - y) * Config.TerrainExaggeration;
            }

            public BuildingShape ShapeOf(int id) => Boxes.ShapeOf(Fires.All[id], Fires, City, Surface, Matrix4x4.identity);

            /// <summary>한 틱 — 게임처럼 격자 · 유닛 · 판 · 건물 불까지(full), 또는 유닛만.</summary>
            public void Tick(bool full)
            {
                if (full) Session.Advance(Config.TickInterval, publishReceipt: () => { });
                else Units.Tick(Config.TickInterval, Grid);
            }

            /// <summary>화면 한 프레임. 밀린 시간만큼 틱을 돌리고 그린다.</summary>
            public void Frame(bool full = false)
            {
                accumulator += FrameSeconds * Config.PlaybackRate * Speed;
                while (accumulator >= Config.TickInterval) { accumulator -= Config.TickInterval; Tick(full); }
                RealSeconds += FrameSeconds;
                Models.InterpolationAlpha = Mathf.Clamp01(accumulator / Config.TickInterval);
                Models.City = City;
                DrawOnly(FrameSeconds);
            }

            /// <summary>끝날 때까지(또는 limit 프레임) 화면 프레임을 돌린다.</summary>
            public int RealFrames(int limit, bool full, Func<bool> until, Action each = null)
            {
                int i = 0;
                for (; i < limit && !until(); i++) { Frame(full); each?.Invoke(); }
                return i;
            }

            public void DrawOnly(float dt) => Models.DrawAircraft(Units.Aircraft, camera, null, Config, dt, Surface);

            /// <summary>방금 그린 동체 — 메시 상자(모델 좌표)와 행렬.</summary>
            public bool TryBody(Aircraft craft, out Matrix4x4 matrix, out Bounds bounds)
            {
                foreach (UnitModels.DrawRecord d in Models.LastAirDraws)
                    if (ReferenceEquals(d.unit, craft) && d.part is "동체" or "몸통")
                    {
                        if (!ReferenceEquals(d.unit, craft)) continue;
                        matrix = d.matrix; bounds = d.mesh.bounds; return true;
                    }
                matrix = default; bounds = default;
                return false;
            }

            /// <summary>동체 바닥 가운데(세계).</summary>
            public bool TryBottom(Aircraft craft, out Vector3 bottom, out Vector3 half)
            {
                bottom = half = default;
                if (!TryBody(craft, out Matrix4x4 m, out Bounds b)) return false;
                Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 p = m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((k & 1) * 2 - 1, (k >> 1 & 1) * 2 - 1, (k >> 2 & 1) * 2 - 1)));
                    lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
                }
                Vector3 c = (lo + hi) * .5f;
                bottom = new Vector3(c.x, lo.y, c.z);
                half = (hi - lo) * .5f;
                return true;
            }

            private readonly List<Vector3> hull = new();

            /// <summary>동체 표본 점 — 가로 · 세로 십자(날개 · 몸통)를 높이 셋에서.</summary>
            private List<Vector3> Hull(Matrix4x4 m, Bounds b)
            {
                hull.Clear();
                for (int h = -1; h <= 1; h++)
                    for (int i = -4; i <= 4; i++)
                    {
                        hull.Add(m.MultiplyPoint3x4(b.center + new Vector3(b.extents.x * i / 4f, b.extents.y * h * .98f, 0f)));
                        hull.Add(m.MultiplyPoint3x4(b.center + new Vector3(0f, b.extents.y * h * .98f, b.extents.z * i / 4f)));
                    }
                return hull;
            }

            public struct Hit { public int Building; public bool Bridge, Tree, Ground; public Vector3 At; }

            /// <summary>지금 그려진 동체(+ offset)가 무엇을 뚫나.</summary>
            public Hit Pierce(Aircraft craft, Vector3 offset = default)
            {
                var hit = new Hit { Building = -1 };
                if (!TryBody(craft, out Matrix4x4 m, out Bounds b)) return hit;
                foreach (Vector3 raw in Hull(m, b))
                {
                    Vector3 p = raw + offset;
                    float gx = p.x / cell, gy = p.z / cell;
                    int x = Mathf.FloorToInt(gx), y = Mathf.FloorToInt(gy);
                    if (!Grid.InBounds(x, y)) continue;
                    if (p.y < Surface(gx, gy) - .6f) { hit.Ground = true; hit.At = p; }
                    int i = y * Grid.Width + x;
                    if (p.y < deckTop[i]) { hit.Bridge = true; hit.At = p; }
                    if (p.y < treeTop[i] && !Session.AirSites.Any(s => s.AirFootprint.Contains(new Vector2Int(x, y)))) { hit.Tree = true; hit.At = p; }
                    for (int oy = -1; oy <= 1 && hit.Building < 0; oy++)
                        for (int ox = -1; ox <= 1 && hit.Building < 0; ox++)
                        {
                            if (Fires.AtCell(x + ox, y + oy) is Building one && Solid(one) && ShapeOf(one.Id).Inside(p)) { hit.Building = one.Id; hit.At = p; }
                            else if (Fires.SecondAtCell(x + ox, y + oy) is Building two && Solid(two) && ShapeOf(two.Id).Inside(p)) { hit.Building = two.Id; hit.At = p; }
                        }
                }
                return hit;
            }

            private static bool Solid(Building b) => b.State != BuildingState.Collapsed;

            /// <summary>이 자리(세계) 둘레 radius(m)에서 가장 높은 지붕(세계 y).</summary>
            public float HighestRoof(Vector3 at, float radius)
            {
                float best = float.NegativeInfinity;
                int r = Mathf.CeilToInt(radius / cell) + 1, cx = Mathf.FloorToInt(at.x / cell), cy = Mathf.FloorToInt(at.z / cell);
                for (int y = cy - r; y <= cy + r; y++)
                    for (int x = cx - r; x <= cx + r; x++)
                    {
                        if (Fires.AtCell(x, y) is not Building b || !Solid(b)) continue;
                        Bounds shape = ShapeOf(b.Id).Bounds;
                        if (shape.max.y <= best) continue;
                        float dx = Mathf.Max(0f, Mathf.Abs(at.x - shape.center.x) - shape.extents.x), dz = Mathf.Max(0f, Mathf.Abs(at.z - shape.center.z) - shape.extents.z);
                        if (dx * dx + dz * dz <= radius * radius) best = shape.max.y;
                    }
                return best;
            }

            public bool HasDeck(int x, int y) => Grid.InBounds(x, y) && (City.IsBridge(x, y) || City.WasWater(x, y) && Grid.IsRoad(x, y));
            public float DeckTopAt(int x, int y) => deckTop[y * Grid.Width + x];
            public float TreeTopAt(int x, int y) => treeTop[y * Grid.Width + x];

            private float[] BridgeTops()
            {
                float[] lifts = CityStreets.BridgeLifts(Grid, City, Surface);
                var top = new float[lifts.Length];
                for (int i = 0; i < top.Length; i++)
                    top[i] = HasDeck(i % Grid.Width, i / Grid.Width) ? Surface(i % Grid.Width + .5f, i / Grid.Width + .5f) + lifts[i] + 1.1f : float.NegativeInfinity;
                return top;
            }

            /// <summary>칸마다 나무 꼭대기의 위쪽 한계(세계 y) — 그 연료의 가장 큰 나무.</summary>
            private float[] TreeTops()
            {
                var library = AssetDatabase.LoadAssetAtPath<TreeLibrary>("Assets/_Project/Data/TreeLibrary.asset");
                var top = new float[Grid.Width * Grid.Height];
                for (int i = 0; i < top.Length; i++)
                {
                    int x = i % Grid.Width, y = i / Grid.Width;
                    TreeKind kind = Grid.GetCell(x, y).fuel is FuelType fuel ? library.KindFor(fuel) : null;
                    top[i] = kind == null || kind.treesPerCell <= 0 ? float.NegativeInfinity : Surface(x + .5f, y + .5f) + kind.heightMeters * (1f + kind.heightJitter);
                }
                return top;
            }

            public void Dispose()
            {
                Models.Dispose();
                Boxes.Release();
                UnityEngine.Object.DestroyImmediate(cameraObject);
                Session.Dispose();
            }
        }
    }
}
