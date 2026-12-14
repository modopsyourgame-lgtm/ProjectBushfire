using System;
using System.Collections.Generic;
using Bushfire.Game;
using Bushfire.Sim;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    internal sealed class VillageTraffic
    {
        internal const int CarLimit = 8;
        internal const int PedestrianLimit = 12;
        internal const float FireClearanceCells = 1.5f;
        private const int WalkingDistanceCells = 3;
        private const float SpawnInterval = .45f;
        private static readonly ProfilerMarker Marker = new("Bushfire.Render.VillageTraffic");
        private static readonly Vector2Int[] Directions =
            { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

        private readonly Actor[] cars = new Actor[CarLimit];
        private readonly Actor[] pedestrians = new Actor[PedestrianLimit];
        private readonly List<Vector2Int> visibleRoads = new();
        private readonly List<Vector2Int> visibleSidewalks = new();
        private readonly Model carModel = new("VillageTraffic/CivilianCar", CarLimit, "car_sedan");
        private readonly Model pedestrianModel = new("VillageTraffic/Pedestrian", PedestrianLimit);
        private FireGrid grid;
        private FireStation headquarters;
        private IReadOnlyList<FireStation> stations;
        private System.Random random;
        private bool[] roads, sidewalks;
        private RectInt spawnView;
        private float spawnIn;
        private bool visible;

        private struct Actor
        {
            public bool Active, Drawn;
            public Vector2Int From, To;
            // 차만(2026-12-14) — 지나온 칸 · 다음 칸을 미리 알아 모퉁이를 곡선으로 돈다. Ramp = 출발 가속(0 → 1).
            public Vector2Int Back, Next;
            public bool HasNext;
            public Vector2 Position, LaneOffset;
            public float Progress, Yaw, Speed, Stride, Ramp;
        }

        internal readonly struct Sample
        {
            public readonly bool IsCar;
            public readonly int Slot;
            public readonly Vector2 Position;
            public readonly Vector2Int From, To;

            public Sample(bool isCar, int slot, Vector2 position, Vector2Int from, Vector2Int to)
            {
                IsCar = isCar;
                Slot = slot;
                Position = position;
                From = from;
                To = to;
            }
        }

        internal int DrawnCars => carModel.Count;
        internal int DrawnPedestrians => pedestrianModel.Count;
        internal bool ModelsReady => carModel.IsReady && pedestrianModel.IsReady;
        internal bool PrefabsHaveColliders => carModel.HasCollider || pedestrianModel.HasCollider;

        public void Draw(FireGrid world, SimConfig config, Transform terrain, Camera camera,
                         Func<float, float, float> surfaceHeight, FireStation mainStation,
                         IReadOnlyList<FireStation> nearbyStations, RectInt view,
                         IReadOnlyList<TreeScatter.OcclusionTarget> units, float dt)
        {
            using var timing = Marker.Auto();
            if (camera == null || view.width <= 0 || view.height <= 0)
            {
                Hide();
                return;
            }

            if (!ReferenceEquals(grid, world) || !ReferenceEquals(headquarters, mainStation) ||
                !ReferenceEquals(stations, nearbyStations))
                Bind(world, config, mainStation, nearbyStations);

            visible = true;
            dt = Mathf.Clamp(dt, 0f, .1f);
            carModel.Begin(camera, terrain.gameObject.layer);
            pedestrianModel.Begin(camera, terrain.gameObject.layer);
            spawnIn -= dt;
            if (spawnIn <= 0f && (carModel.IsReady || pedestrianModel.IsReady))
            {
                spawnIn = SpawnInterval;
                if (view != spawnView)
                {
                    spawnView = view;
                    FillVisibleCells(view);
                }
                if (carModel.IsReady) FillPopulation(cars, true, visibleRoads);
                if (pedestrianModel.IsReady) FillPopulation(pedestrians, false, visibleSidewalks);
            }

            RectInt keep = Expand(view, 2);
            Matrix4x4 ground = terrain.localToWorldMatrix;
            if (carModel.IsReady) UpdateActors(cars, true, carModel);
            if (pedestrianModel.IsReady) UpdateActors(pedestrians, false, pedestrianModel);
            carModel.Submit();
            pedestrianModel.Submit();

            void UpdateActors(Actor[] population, bool isCar, Model model)
            {
                for (int i = 0; i < population.Length; i++)
                {
                    ref Actor actor = ref population[i];
                    actor.Drawn = false;
                    if (!actor.Active) continue;
                    if (!keep.Contains(actor.From) || !IsSafe(actor.From))
                    {
                        actor.Active = false;
                        continue;
                    }

                    if (!IsSafe(actor.To))
                    {
                        // If the next cell ignites, disappear before moving farther toward it.
                        actor.Active = false;
                        continue;
                    }

                    if (isCar) actor.Ramp = Mathf.MoveTowards(actor.Ramp, 1f, dt / CarRampSeconds);
                    actor.Progress = Mathf.MoveTowards(actor.Progress, 1f, actor.Speed * (isCar ? actor.Ramp : 1f) * dt);
                    if (actor.Progress >= 1f)
                    {
                        Vector2Int previous = actor.From;
                        if (isCar)
                        {
                            if (!actor.HasNext)
                            {
                                actor.Active = false;
                                continue;
                            }
                            actor.Back = actor.From;
                            actor.From = actor.To;
                            actor.To = actor.Next;
                            actor.HasNext = ChooseNext(actor.To, actor.From, true, out actor.Next);
                        }
                        else
                        {
                            actor.From = actor.To;
                            if (!ChooseNext(actor.From, previous, isCar, out actor.To))
                            {
                                actor.Active = false;
                                continue;
                            }
                        }
                        actor.Progress = 0f;
                    }

                    Vector2 direction = actor.To - actor.From;
                    Vector2 center = Vector2.Lerp(Center(actor.From), Center(actor.To), actor.Progress);
                    if (isCar) center = CornerPoint(actor, out direction);
                    Vector2 lane = isCar ? RoadLanes.Offset(grid, config, center, direction) : Vector2.zero;
                    actor.LaneOffset = Vector2.MoveTowards(actor.LaneOffset, lane, 2.4f * dt);
                    actor.Position = center + actor.LaneOffset;
                    Vector2Int occupied = Vector2Int.FloorToInt(actor.Position);
                    if (!CanUse(occupied, isCar) || !IsSafe(occupied) || !IsSafe(actor.Position))
                    {
                        actor.Active = false;
                        continue;
                    }

                    float yaw = Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg;
                    actor.Yaw = Mathf.MoveTowardsAngle(actor.Yaw, yaw, 540f * dt);
                    actor.Stride += actor.Speed * dt * 35f;
                    float lift = isCar ? 0f : .055f * (1f + Mathf.Sin(actor.Stride));
                    Vector3 position = new(actor.Position.x * config.CellSizeMeters,
                        surfaceHeight(actor.Position.x, actor.Position.y) + lift,
                        actor.Position.y * config.CellSizeMeters);
                    Matrix4x4 matrix = ground * Matrix4x4.TRS(position,
                        Quaternion.Euler(0f, actor.Yaw, 0f), Vector3.one);
                    if (!FitsView(camera, matrix, model.Radius, units)) continue;
                    model.Add(matrix);
                    actor.Drawn = true;
                }
            }
        }

        public void Hide()
        {
            if (!visible) return;
            visible = false;
            carModel.Clear();
            pedestrianModel.Clear();
            Array.Clear(cars, 0, cars.Length);
            Array.Clear(pedestrians, 0, pedestrians.Length);
            spawnIn = 0f;
        }

        internal void CollectDrawn(List<Sample> samples)
        {
            samples.Clear();
            if (!visible) return;
            Collect(cars, true);
            Collect(pedestrians, false);

            void Collect(Actor[] population, bool isCar)
            {
                for (int i = 0; i < population.Length; i++)
                {
                    Actor actor = population[i];
                    if (actor.Drawn) samples.Add(new Sample(isCar, i, actor.Position, actor.From, actor.To));
                }
            }
        }

        private void Bind(FireGrid world, SimConfig config, FireStation mainStation,
                          IReadOnlyList<FireStation> nearbyStations)
        {
            Hide();
            grid = world;
            headquarters = mainStation;
            stations = nearbyStations;
            random = new System.Random(unchecked(config.Seed * 397 ^ 0x314677));
            roads = new bool[world.Width * world.Height];
            sidewalks = new bool[roads.Length];
            bool[] blocked = new bool[roads.Length];
            for (int y = 0; y < world.Height; y++)
                for (int x = 0; x < world.Width; x++)
                {
                    int index = y * world.Width + x;
                    roads[index] = world.IsRoad(x, y);
                    Cell cell = world.GetCell(x, y);
                    blocked[index] = roads[index] || cell.isWater;
                    if (config.BuildingFuel == null || cell.fuel != config.BuildingFuel) continue;
                    blocked[index] = true;
                    MarkSidewalks(new RectInt(x, y, 1, 1));
                }

            if (mainStation != null)
                AddStation(new RectInt(mainStation.Cell, Vector2Int.one));
            if (nearbyStations != null)
                foreach (FireStation station in nearbyStations)
                {
                    if (station.IsAirStation) AddStation(station.AirFootprint);
                    else if (station.HasGarageFootprint) AddStation(station.GarageFootprint);
                }

            for (int i = 0; i < sidewalks.Length; i++)
                sidewalks[i] &= !blocked[i];

            spawnView = default;
            spawnIn = 0f;

            void AddStation(RectInt footprint)
            {
                if (footprint.width <= 0 || footprint.height <= 0) return;
                MarkSidewalks(footprint);
                for (int y = Mathf.Max(0, footprint.yMin); y < Mathf.Min(world.Height, footprint.yMax); y++)
                    for (int x = Mathf.Max(0, footprint.xMin); x < Mathf.Min(world.Width, footprint.xMax); x++)
                        blocked[y * world.Width + x] = true;
            }

            void MarkSidewalks(RectInt footprint)
            {
                RectInt vicinity = Expand(footprint, WalkingDistanceCells);
                for (int y = Mathf.Max(0, vicinity.yMin); y < Mathf.Min(world.Height, vicinity.yMax); y++)
                    for (int x = Mathf.Max(0, vicinity.xMin); x < Mathf.Min(world.Width, vicinity.xMax); x++)
                        sidewalks[y * world.Width + x] = true;
            }
        }

        private void FillVisibleCells(RectInt view)
        {
            visibleRoads.Clear();
            visibleSidewalks.Clear();
            for (int y = Mathf.Max(0, view.yMin); y < Mathf.Min(grid.Height, view.yMax); y++)
                for (int x = Mathf.Max(0, view.xMin); x < Mathf.Min(grid.Width, view.xMax); x++)
                {
                    int index = y * grid.Width + x;
                    if (roads[index]) visibleRoads.Add(new Vector2Int(x, y));
                    if (sidewalks[index]) visibleSidewalks.Add(new Vector2Int(x, y));
                }
        }

        private void FillPopulation(Actor[] population, bool isCar, List<Vector2Int> choices)
        {
            if (choices.Count == 0) return;
            // Keep small views from filling one short road or building edge with a crowd.
            int desired = Mathf.Clamp(choices.Count / (isCar ? 12 : 16), 1, population.Length);
            int active = 0;
            foreach (Actor actor in population)
                if (actor.Active) active++;

            for (int i = 0; i < population.Length && active < desired; i++)
            {
                if (population[i].Active) continue;
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    Vector2Int start = choices[random.Next(choices.Count)];
                    if (!IsSafe(start) || HasSpawnNeighbor(population, start) ||
                        !ChooseNext(start, start, isCar, out Vector2Int next)) continue;
                    Vector2 direction = next - start;
                    bool hasNext = false;
                    Vector2Int after = default;
                    if (isCar) hasNext = ChooseNext(next, start, true, out after);
                    population[i] = new Actor
                    {
                        Active = true,
                        From = start,
                        To = next,
                        Back = start - (next - start),
                        Next = after,
                        HasNext = hasNext,
                        Position = Center(start),
                        Yaw = Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg,
                        Speed = isCar ? Range(.42f, .68f) : Range(.07f, .12f),
                        Stride = Range(0f, 2f * Mathf.PI),
                    };
                    active++;
                    break;
                }
            }
        }

        /// <summary>차가 서 있다가 제 속도에 닿는 시간(실시간 초 · 그리기만).</summary>
        private const float CarRampSeconds = 1f;

        /// <summary>
        /// 차의 자리 — 칸 중심을 꺾어 잇지 않고 모퉁이를 이차 곡선으로 돈다(2026-12-14). 앞 절반은 From 모퉁이(지나온 칸 → From → To),
        /// 뒤 절반은 To 모퉁이(From → To → 다음 칸)의 곡선이다. 곧은 길이면 곡선이 직선이 되고 칸 경계에서 이어진다.
        /// </summary>
        private static Vector2 CornerPoint(in Actor actor, out Vector2 direction)
        {
            Vector2Int next = actor.HasNext ? actor.Next : actor.To + (actor.To - actor.From);
            Vector2 p0, c, p2;
            float t;
            if (actor.Progress < .5f)
            {
                p0 = (Center(actor.Back) + Center(actor.From)) * .5f;
                c = Center(actor.From);
                p2 = (Center(actor.From) + Center(actor.To)) * .5f;
                t = .5f + actor.Progress;
            }
            else
            {
                p0 = (Center(actor.From) + Center(actor.To)) * .5f;
                c = Center(actor.To);
                p2 = (Center(actor.To) + Center(next)) * .5f;
                t = actor.Progress - .5f;
            }
            float u = 1f - t;
            direction = 2f * u * (c - p0) + 2f * t * (p2 - c);
            if (direction.sqrMagnitude < 1e-8f) direction = actor.To - actor.From;
            return u * u * p0 + 2f * u * t * c + t * t * p2;
        }

        private bool ChooseNext(Vector2Int from, Vector2Int previous, bool isCar, out Vector2Int next)
        {
            next = default;
            Vector2Int straight = from + (from - previous);
            if (isCar && previous != from && CanUse(straight, true) && IsSafe(straight) && random.Next(4) != 0)
            {
                next = straight;
                return true;
            }

            int first = random.Next(Directions.Length);
            for (int i = 0; i < Directions.Length; i++)
            {
                Vector2Int candidate = from + Directions[(first + i) % Directions.Length];
                if (candidate == previous || !CanUse(candidate, isCar) || !IsSafe(candidate)) continue;
                next = candidate;
                return true;
            }

            if (previous == from || !CanUse(previous, isCar) || !IsSafe(previous)) return false;
            next = previous;
            return true;
        }

        private static bool HasSpawnNeighbor(Actor[] population, Vector2Int start)
        {
            foreach (Actor actor in population)
                if (actor.Active && (actor.Position - Center(start)).sqrMagnitude < 2.25f)
                    return true;
            return false;
        }

        private bool CanUse(Vector2Int cell, bool isCar) =>
            grid.InBounds(cell.x, cell.y) &&
            (isCar ? roads : sidewalks)[cell.y * grid.Width + cell.x];

        private bool IsSafe(Vector2Int cell) => IsSafe(Center(cell));

        private bool IsSafe(Vector2 position)
        {
            int minX = Mathf.Max(0, Mathf.CeilToInt(position.x - FireClearanceCells - .5f));
            int minY = Mathf.Max(0, Mathf.CeilToInt(position.y - FireClearanceCells - .5f));
            int maxX = Mathf.Min(grid.Width - 1, Mathf.FloorToInt(position.x + FireClearanceCells - .5f));
            int maxY = Mathf.Min(grid.Height - 1, Mathf.FloorToInt(position.y + FireClearanceCells - .5f));
            for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++)
                {
                    CellState state = grid.GetCell(x, y).state;
                    if (state is not (CellState.Igniting or CellState.Burning or CellState.Smouldering)) continue;
                    Vector2 fromFire = Center(new Vector2Int(x, y)) - position;
                    if (fromFire.sqrMagnitude <= FireClearanceCells * FireClearanceCells) return false;
                }
            return true;
        }

        private float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
        private static Vector2 Center(Vector2Int cell) => (Vector2)cell + Vector2.one * .5f;
        private static RectInt Expand(RectInt rect, int by) =>
            new(rect.xMin - by, rect.yMin - by, rect.width + by * 2, rect.height + by * 2);

        private static bool FitsView(Camera camera, Matrix4x4 matrix, float radius,
                                     IReadOnlyList<TreeScatter.OcclusionTarget> units)
        {
            Vector3 world = matrix.MultiplyPoint3x4(Vector3.zero);
            Vector3 at = camera.WorldToScreenPoint(world);
            if (at.z <= camera.nearClipPlane || at.z >= camera.farClipPlane) return false;
            float pixels = Mathf.Abs(camera.WorldToScreenPoint(world + camera.transform.right * radius).x - at.x);
            Rect screen = Rect.MinMaxRect(at.x - pixels, at.y - pixels, at.x + pixels, at.y + pixels);
            if (!screen.Overlaps(camera.pixelRect)) return false;
            for (int i = 0; i < units.Count; i++)
                if (screen.Overlaps(units[i].Pixels)) return false;
            return true;
        }

        // Only meshes and materials are taken from the prefab. Nothing joins the scene's physics or input.
        private sealed class Model
        {
            private readonly string path, meshyId;
            private readonly Matrix4x4[] poses;
            private readonly Matrix4x4[] instances;
            private readonly List<Part> parts = new();
            private bool loaded;
            private Camera camera;
            private int layer;

            private readonly struct Part
            {
                public readonly Mesh Mesh;
                public readonly Material Material;
                public readonly int Submesh;
                public readonly Matrix4x4 Local;

                public Part(Mesh mesh, Material material, int submesh, Matrix4x4 local)
                {
                    Mesh = mesh;
                    Material = material;
                    Submesh = submesh;
                    Local = local;
                }
            }

            public int Count { get; private set; }
            public float Radius { get; private set; }
            public bool IsReady => parts.Count > 0;
            public bool HasCollider { get; private set; }

            public Model(string path, int limit, string meshyId = null)
            {
                this.path = path;
                this.meshyId = meshyId;
                poses = new Matrix4x4[limit];
                instances = new Matrix4x4[limit];
            }

            public void Clear() => Count = 0;
            public void Add(Matrix4x4 matrix) => poses[Count++] = matrix;

            public void Begin(Camera view, int objectLayer)
            {
                Count = 0;
                camera = view;
                layer = objectLayer;
                if (loaded) return;
                loaded = true;

                // Meshy 모델이 있으면 그것(도시 다시 짓기 B1 · 2026-12-14 — 마을 차 → car_sedan). 모델 좌표는 바닥 가운데 · 앞 +Z로 옛 프리팹과 같다.
                if (meshyId != null && MeshyLibrary.Get(meshyId) is MeshyModel meshy && meshy.Lod(0) is Mesh meshyMesh && meshy.Material(0) is Material meshyMaterial)
                {
                    parts.Add(new Part(meshyMesh, meshyMaterial, 0, meshy.MeshToModel(0)));
                    Radius = meshy.sizeMeters.magnitude * .5f;
                    return;
                }

                GameObject prefab = Resources.Load<GameObject>(path);
                if (prefab == null)
                {
                    Debug.LogError($"[VillageTraffic] Missing visual prefab {path}");
                    return;
                }

                HasCollider = prefab.GetComponentInChildren<Collider>(true) != null ||
                    prefab.GetComponentInChildren<Collider2D>(true) != null;
                Matrix4x4 root = prefab.transform.worldToLocalMatrix;
                foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>())
                {
                    Mesh mesh = filter.sharedMesh;
                    if (mesh == null || !filter.TryGetComponent(out MeshRenderer renderer)) continue;
                    Matrix4x4 local = root * filter.transform.localToWorldMatrix;
                    Material[] materials = renderer.sharedMaterials;
                    for (int submesh = 0; submesh < Mathf.Min(mesh.subMeshCount, materials.Length); submesh++)
                        if (materials[submesh] != null)
                            parts.Add(new Part(mesh, materials[submesh], submesh, local));

                    Bounds bounds = mesh.bounds;
                    Vector3 scale = new(local.GetColumn(0).magnitude, local.GetColumn(1).magnitude,
                        local.GetColumn(2).magnitude);
                    float extent = Vector3.Scale(bounds.extents, scale).magnitude;
                    Radius = Mathf.Max(Radius, local.MultiplyPoint3x4(bounds.center).magnitude + extent);
                }

                if (!IsReady) Debug.LogError($"[VillageTraffic] No renderable mesh in {path}");
            }

            public void Submit()
            {
                if (Count == 0) return;
                foreach (Part part in parts)
                {
                    var parameters = new RenderParams(part.Material)
                    {
                        camera = camera,
                        layer = layer,
                        shadowCastingMode = ShadowCastingMode.Off,
                        receiveShadows = true,
                    };
                    if (part.Material.enableInstancing && SystemInfo.supportsInstancing)
                    {
                        for (int i = 0; i < Count; i++) instances[i] = poses[i] * part.Local;
                        Graphics.RenderMeshInstanced(parameters, part.Mesh, part.Submesh, instances, Count);
                        continue;
                    }
                    for (int i = 0; i < Count; i++)
                        Graphics.RenderMesh(parameters, part.Mesh, part.Submesh, poses[i] * part.Local);
                }
            }
        }
    }
}
