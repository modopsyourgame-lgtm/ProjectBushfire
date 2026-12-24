using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>그려지는 입구의 종류(검사 표의 줄).</summary>
    public enum WalkKind { Model = 0, BackHouse = 1, SlotFront = 2, SlotBack = 3, BigModel = 4, ExtrudedDoor = 5, NoDoor = 6 }

    /// <summary>보행로가 왜 안 되나(검사 표의 칸).</summary>
    public enum WalkFail { None = 0, TooLong = 1, OtherBuilding = 2, SameLot = 3, ParkingLot = 4, Water = 5, OutOfMap = 6, NoSidewalk = 7, NoDoor = 8, EndOff = 9 }

    /// <summary>그려지는 입구 하나와 그 앞 보행로(격자 좌표 · 길이 m).</summary>
    public sealed class WalkwayInfo
    {
        public int Building;
        public WalkKind Kind;
        public Vector2 Door, Normal;
        public float HalfWidthMeters;
        /// <summary>보행로 길이(m · 실패면 실패한 곳까지).</summary>
        public float LengthMeters;
        /// <summary>막힘을 무시하고 보도까지(m · 60m까지 · 못 찾으면 <see cref="BuildingAccess.NoRoad"/>).</summary>
        public float FreeMeters;
        public WalkFail Fail;
        public bool Shutter;
        /// <summary>이 건물이 옛 검사(정면 사각형 바로 앞 칸이 도로)를 통과하나.</summary>
        public bool OldCheckPass;
        /// <summary>(v8) 보행로가 기록된 문 자리가 아니라 모델 정면 가운데에서 난다 — 문 자리에서는 좌우를 뒤집어도 보도에 곧게 못 닿았다.</summary>
        public bool OffDoor;
        public bool Ok => Fail == WalkFail.None;
    }

    /// <summary>
    /// 그려지는 건물마다 현관(입구)과 그 앞 곧은 보행로(2026-12-19 · 「길 있음」 새 정의 · <see cref="BuildingAccess"/>). 계획서(바닥 사각형)가 아니라
    /// <b>실제로 그리는 모델 · 입구</b>를 하나하나 본다 — 옛 검사는 사각형만 봐서 뒷집 · 한 칸 두 채의 뒷집 · 늘린 대지를 못 봤다(1단계 거짓 통과).
    /// 모델 현관 = 모델 정면(+Z) 가운데. 막힘 = 지도 밖 · 물 · 다른 건물 칸 · 다른 모델 바닥(같은 대지의 앞집 포함) · 주차장 판. 길이 ≤ 1칸(20m).
    /// 그리기(생성기 v7 — 보행로 판 · 풀 · 나무 피하기)와 검사가 같이 쓴다. 결정론.
    /// </summary>
    public static class CityWalkways
    {
        private struct ModelRect
        {
            public int Building, Index;
            public Vector2 Center, Forward;
            public float HalfAcross, HalfDeep;   // m
            public bool Contains(Vector2 p, float cell)
            {
                Vector2 d = (p - Center) * cell;
                float along = Vector2.Dot(d, Forward), across = Vector2.Dot(d, new Vector2(-Forward.y, Forward.x));
                return Mathf.Abs(along) <= HalfDeep && Mathf.Abs(across) <= HalfAcross;
            }
        }

        private sealed class Cache
        {
            public List<WalkwayInfo> Walkways;
            public List<WalkwayInfo>[] ByCell;
            /// <summary>입구(셔터문 포함 · 통과한 것)마다 문 칸.</summary>
            public List<WalkwayInfo>[] DoorsByCell;
            /// <summary>건물마다 문 자리(길이 막힌 문 포함 · 대원이 들어가는 곳 · 2026-12-23).</summary>
            public Dictionary<int, List<Vector2>> DoorsByBuilding;
            public float Cell;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CityLayout, Cache> Caches = new();

        /// <summary>
        /// 그려지는 모든 입구와 보행로. drawnOnly = 생성기 v7 그리기용(이미 정한 것 · 도시마다 한 번 담아 둔다). surfaceAt은 모델 자리만 쓰므로 높이는 안 본다.
        /// </summary>
        public static List<WalkwayInfo> Compute(FireGrid grid, SimConfig config, Func<float, float, float> surfaceAt)
        {
            CityLayout city = grid.City;
            var result = new List<WalkwayInfo>();
            if (city == null || city.GeneratorVersion < 2 || grid.Buildings == null) return result;
            float cell = config.CellSizeMeters;
            RoadField field = RoadGeometry.FieldOf(city, cell);
            BuildingFires fires = grid.Buildings;
            int[] occ = CityEntrances.Occupancy(city, fires);
            var models = new List<ModelRect>();
            var doors = new List<(int Building, WalkKind Kind, Vector2 Door, Vector2 Normal, int Model, bool Shutter)>();
            bool doorTable = BuildingBoxes.UsesDoorTable(city);
            for (int id = 0; id < fires.All.Count && id < city.Buildings.Count; id++)
            {
                Building b = fires.All[id];
                BuildingPlan plan = city.Buildings[id];
                if (plan.Type == BuildingType.ParkingTower) continue;   // 타워는 차 입구 · 진입로(주차장 검사가 본다)
                if (BuildingBoxes.IsBig(b, city))
                {
                    BuildingBoxes.BigLook look = BuildingBoxes.BigDecision(b, city, config, surfaceAt, out MeshyModel single, out Matrix4x4 local, out _, out float scale);
                    if (look == BuildingBoxes.BigLook.SingleModel && single != null)
                    {
                        AddModel(id, WalkKind.BigModel, single, local, cell, models, doors, doorTable);
                        continue;
                    }
                    var pieces = ExtrudeGeometry.Pieces(plan, b, out Vector2[] ring);
                    if (pieces == null || pieces.Count == 0) continue;
                    var walls = ExtrudeGeometry.Walls(pieces, ring, b);
                    var roofs = new List<Vector2[]>();
                    foreach (var (piece, _) in pieces) roofs.Add(piece);
                    List<BuildingDoor> placed = CityEntrances.PlaceDoors(b, plan, walls, roofs, city, occ, field, config);
                    if (placed.Count == 0) doors.Add((id, WalkKind.NoDoor, b.Center, Vector2.up, -1, false));
                    foreach (BuildingDoor d in placed) doors.Add((id, WalkKind.ExtrudedDoor, d.Center, d.Normal, -1, d.Shutter));
                    continue;
                }
                if (BuildingBoxes.TryStaticModelPlacement(b, city, config, surfaceAt, out MeshyModel m, out Matrix4x4 l, out _))
                {
                    WalkKind kind = plan.Slot == 1 ? WalkKind.SlotFront : plan.Slot == 2 ? WalkKind.SlotBack : WalkKind.Model;
                    AddModel(id, kind, m, l, cell, models, doors, doorTable);
                    if (BuildingBoxes.TryBackModelPlacement(b, city, config, surfaceAt, out MeshyModel back, out Matrix4x4 backLocal))
                        AddModel(id, WalkKind.BackHouse, back, backLocal, cell, models, doors, doorTable);
                }
            }
            // 모델 바닥 색인(칸마다)
            var modelsInCell = new Dictionary<int, List<int>>();
            for (int k = 0; k < models.Count; k++)
            {
                ModelRect r = models[k];
                float reach = (Mathf.Max(r.HalfAcross, r.HalfDeep) + 1f) / cell;
                for (int y = Mathf.FloorToInt(r.Center.y - reach); y <= Mathf.FloorToInt(r.Center.y + reach); y++)
                    for (int x = Mathf.FloorToInt(r.Center.x - reach); x <= Mathf.FloorToInt(r.Center.x + reach); x++)
                    {
                        int key = y * city.Width + x;
                        if (!modelsInCell.TryGetValue(key, out List<int> list)) modelsInCell[key] = list = new List<int>();
                        list.Add(k);
                    }
            }
            foreach (var d in doors)
            {
                BuildingPlan plan = city.Buildings[d.Building];
                var info = new WalkwayInfo
                {
                    Building = d.Building, Kind = d.Kind, Door = d.Door, Normal = d.Normal, Shutter = d.Shutter,
                    HalfWidthMeters = BuildingAccess.WalkwayWidthMeters(d.Shutter, config) * .5f,
                    OldCheckPass = OldFrontRoad(grid, plan),
                };
                if (d.Kind == WalkKind.NoDoor) { info.Fail = WalkFail.NoDoor; info.FreeMeters = BuildingAccess.NoRoad; result.Add(info); continue; }
                info.FreeMeters = FreeToSidewalk(field, d.Door, d.Normal, cell);
                // 가장 긴 길이 — 1칸(20m). v8 단독주택 모델은 cityHouseWalkwayMaxMeters(생성기와 같은 규칙 한 곳 — BuildingAccess.MaxWalkwayMeters).
                float maxMeters = d.Kind == WalkKind.ExtrudedDoor ? cell : BuildingAccess.MaxWalkwayMeters(plan.Type, config, city.GeneratorVersion);
                Trace(grid, city, field, occ, models, modelsInCell, d.Building, d.Model, d.Door + d.Normal * (.05f / cell), d.Normal, info.HalfWidthMeters, cell, info, maxMeters);
                if (info.Fail != WalkFail.None && doorTable && d.Model >= 0)
                {
                    // 문이 가운데가 아닌 모델 — 문 자리에서는 보도에 곧게 못 닿는다(굽은 길 · 막다른 끝). 좌우를 뒤집어도 안 된 것만 여기 온다(BuildingBoxes.MirrorFor).
                    // 정면 가운데에서 다시 본다 — 되면 보행로는 거기서 나고 「문과 어긋남」으로 센다.
                    ModelRect r = models[d.Model];
                    Vector2 centre = r.Center + r.Forward * (r.HalfDeep / cell);
                    if ((centre - d.Door).sqrMagnitude > 1e-6f)
                    {
                        var retry = new WalkwayInfo { Building = info.Building, Kind = info.Kind, Door = centre, Normal = info.Normal, Shutter = info.Shutter, HalfWidthMeters = info.HalfWidthMeters, OldCheckPass = info.OldCheckPass, OffDoor = true };
                        retry.FreeMeters = FreeToSidewalk(field, centre, d.Normal, cell);
                        Trace(grid, city, field, occ, models, modelsInCell, d.Building, d.Model, centre + d.Normal * (.05f / cell), d.Normal, info.HalfWidthMeters, cell, retry, maxMeters);
                        if (retry.Fail == WalkFail.None) info = retry;
                    }
                }
                result.Add(info);
            }
            return result;
        }

        private static void AddModel(int id, WalkKind kind, MeshyModel model, Matrix4x4 local, float cell, List<ModelRect> models,
                                     List<(int, WalkKind, Vector2, Vector2, int, bool)> doors, bool doorTable)
        {
            Vector3 pos = local.GetColumn(3);
            Vector3 fwd3 = local.MultiplyVector(Vector3.forward);
            Vector3 right3 = local.MultiplyVector(Vector3.right);
            float scaleZ = fwd3.magnitude, scaleX = right3.magnitude;
            // 문 = 기록표의 면 · 자리(v8 · 좌우 뒤집기 · 배율은 행렬이 옮긴다). 바닥 사각형의 「앞」도 문 면 쪽이다(앞 · 뒤 면만 — 폭 · 깊이가 그대로다).
            Vector2 door = BuildingBoxes.ModelDoorPoint(model, local, cell, doorTable, out Vector2 forward);
            var rect = new ModelRect
            {
                Building = id, Index = models.Count, Center = new Vector2(pos.x, pos.z) / cell, Forward = forward,
                HalfAcross = model.sizeMeters.x * scaleX * .5f, HalfDeep = model.sizeMeters.z * scaleZ * .5f,
            };
            models.Add(rect);
            doors.Add((id, kind, door, forward, rect.Index, false));
        }

        /// <summary>옛 검사(2026-12-18까지) — 정면 사각형 바로 앞 줄에 도시 길 칸이 있나.</summary>
        private static bool OldFrontRoad(FireGrid grid, BuildingPlan plan)
        {
            RectInt f = plan.Footprint;
            Vector2Int d = plan.Facing;
            if (d.y != 0) { int y = d.y > 0 ? f.yMax : f.yMin - 1; for (int x = f.xMin; x < f.xMax; x++) if (Road(x, y)) return true; }
            else { int x = d.x > 0 ? f.xMax : f.xMin - 1; for (int y = f.yMin; y < f.yMax; y++) if (Road(x, y)) return true; }
            return false;
            bool Road(int x, int y) => grid.InBounds(x, y) && grid.IsRoad(x, y) && !grid.City.IsBridge(x, y) && grid.City.InCity(x, y);
        }

        private static float FreeToSidewalk(RoadField field, Vector2 door, Vector2 normal, float cell)
        {
            for (float s = .1f; s <= BuildingAccess.RoadSearchMeters; s += BuildingAccess.SampleMeters)
                if (RoadGeometry.OnRoadLand(field, door + normal * (s / cell))) return s;
            return BuildingAccess.NoRoad;
        }

        /// <summary>
        /// 보행로 판정(<see cref="BuildingAccess.TraceWalkway"/>와 같은 규칙에 이유를 단다) — 가로 세 줄이 저마다 도로 땅에 닿을 때까지, 가운데 줄은 보도에 먼저 닿아야 한다.
        /// </summary>
        private static void Trace(FireGrid grid, CityLayout city, RoadField field, int[] occ, List<ModelRect> models, Dictionary<int, List<int>> modelsInCell,
                                  int self, int selfModel, Vector2 door, Vector2 normal, float halfWidthMeters, float cell, WalkwayInfo info, float maxMeters)
        {
            Vector2 tangent = new(-normal.y, normal.x);
            float longest = 0f;
            float max = maxMeters;
            for (int k = -1; k <= 1; k++)
            {
                Vector2 start = door + tangent * (k * halfWidthMeters / cell);
                float hit = -1f;
                for (float s = .1f; s <= max + 1e-3f; s += BuildingAccess.SampleMeters)
                {
                    Vector2 p = start + normal * (s / cell);
                    field.Sample(p, out float asphalt, out float outer);
                    if (asphalt <= RoadGeometry.CurbMeters || outer <= 0f)
                    {
                        if (k == 0 && !(asphalt > RoadGeometry.CurbMeters && outer <= 0f)) { info.Fail = WalkFail.NoSidewalk; info.LengthMeters = s; return; }
                        hit = s;
                        break;
                    }
                    WalkFail why = BlockedWhy(grid, city, occ, models, modelsInCell, self, selfModel, p, cell);
                    if (why != WalkFail.None) { info.Fail = why; info.LengthMeters = s; return; }
                }
                if (hit < 0f) { info.Fail = WalkFail.TooLong; info.LengthMeters = max; return; }
                longest = Mathf.Max(longest, hit);
            }
            for (int k = -1; k <= 1; k++)
                if (!RoadGeometry.OnRoadLand(field, door + tangent * (k * halfWidthMeters / cell) + normal * ((longest + .05f) / cell))) { info.Fail = WalkFail.EndOff; info.LengthMeters = longest; return; }
            info.LengthMeters = longest;
            info.Fail = WalkFail.None;
        }

        private static WalkFail BlockedWhy(FireGrid grid, CityLayout city, int[] occ, List<ModelRect> models, Dictionary<int, List<int>> modelsInCell,
                                           int self, int selfModel, Vector2 p, float cell)
        {
            int ix = Mathf.FloorToInt(p.x), iy = Mathf.FloorToInt(p.y);
            if (!grid.InBounds(ix, iy)) return WalkFail.OutOfMap;
            if (grid.IsWater(ix, iy)) return WalkFail.Water;
            int o = occ[iy * city.Width + ix];
            // 한 칸 두 채 — 짝은 같은 칸(같은 바닥 사각형)을 함께 쓴다. 칸 번호가 아니라 모델 바닥으로 본다(아래).
            if (o >= 0 && o != self && city.Buildings[o].Footprint != city.Buildings[self].Footprint) return WalkFail.OtherBuilding;
            if (modelsInCell.TryGetValue(iy * city.Width + ix, out List<int> list))
                foreach (int k in list)
                {
                    if (k == selfModel || !models[k].Contains(p, cell)) continue;
                    return models[k].Building == self ? WalkFail.SameLot : WalkFail.OtherBuilding;
                }
            if (city.InParkingLot(p)) return WalkFail.ParkingLot;
            return WalkFail.None;
        }

        // ── 그리기용(생성기 v7) — 도시마다 한 번 ─────────────────────────

        /// <summary>생성기 v7 도시의 보행로(되는 것만 · 도시마다 한 번 담아 둔다). v6 이하는 빈 목록(옛 진입로를 그린다).</summary>
        public static List<WalkwayInfo> Drawn(FireGrid grid, SimConfig config, Func<float, float, float> surfaceAt)
        {
            CityLayout city = grid.City;
            if (city == null || city.GeneratorVersion < 7) return new List<WalkwayInfo>();
            lock (Caches)
            {
                if (Caches.TryGetValue(city, out Cache c) && c.Cell == config.CellSizeMeters) return c.Walkways;
                var all = Compute(grid, config, surfaceAt);
                var ok = all.FindAll(w => w.Ok && !w.Shutter);   // 셔터문은 진입판(돌출 건물이 그린다)이 보행로다
                var cache = new Cache { Walkways = ok, Cell = config.CellSizeMeters, ByCell = new List<WalkwayInfo>[city.Width * city.Height] };
                foreach (WalkwayInfo w in ok)
                {
                    float reach = (w.LengthMeters + w.HalfWidthMeters + 1f) / config.CellSizeMeters;
                    Vector2 mid = w.Door + w.Normal * (w.LengthMeters * .5f / config.CellSizeMeters);
                    for (int y = Mathf.FloorToInt(mid.y - reach); y <= Mathf.FloorToInt(mid.y + reach); y++)
                        for (int x = Mathf.FloorToInt(mid.x - reach); x <= Mathf.FloorToInt(mid.x + reach); x++)
                            if (x >= 0 && y >= 0 && x < city.Width && y < city.Height) (cache.ByCell[y * city.Width + x] ??= new List<WalkwayInfo>()).Add(w);
                }
                cache.DoorsByCell = new List<WalkwayInfo>[city.Width * city.Height];
                foreach (WalkwayInfo w in all)
                {
                    if (!w.Ok) continue;
                    int dx = Mathf.FloorToInt(w.Door.x), dy = Mathf.FloorToInt(w.Door.y);
                    if (dx >= 0 && dy >= 0 && dx < city.Width && dy < city.Height) (cache.DoorsByCell[dy * city.Width + dx] ??= new List<WalkwayInfo>()).Add(w);
                }
                cache.DoorsByBuilding = new Dictionary<int, List<Vector2>>();
                foreach (WalkwayInfo w in all)
                {
                    if (w.Kind == WalkKind.NoDoor) continue;
                    if (!cache.DoorsByBuilding.TryGetValue(w.Building, out List<Vector2> list)) cache.DoorsByBuilding[w.Building] = list = new List<Vector2>();
                    list.Add(w.Door);
                }
                Caches.Remove(city);
                Caches.Add(city, cache);
                return ok;
            }
        }

        /// <summary>그 건물의 그려진 문 가운데 from에 가장 가까운 것(생성기 v7 이상). 없으면 거짓.</summary>
        public static bool TryDoor(FireGrid grid, SimConfig config, int building, Vector2 from, Func<float, float, float> surfaceAt, out Vector2 door)
        {
            door = default;
            CityLayout city = grid.City;
            if (city == null || city.GeneratorVersion < 7) return false;
            Drawn(grid, config, surfaceAt);
            lock (Caches)
            {
                if (!Caches.TryGetValue(city, out Cache cache) || !cache.DoorsByBuilding.TryGetValue(building, out List<Vector2> list)) return false;
                float best = float.MaxValue;
                foreach (Vector2 d in list)
                    if ((d - from).sqrMagnitude < best) { best = (d - from).sqrMagnitude; door = d; }
                return true;
            }
        }

        /// <summary>점(격자)이 그려진 보행로 위인가(margin m 넓혀서) — 풀 줄기 · 뒷마당 나무가 보행로를 뚫지 않게. 담아 둔 보행로가 없으면 거짓.</summary>
        /// <summary>점(격자)이 어느 입구의 앞(문 폭 + 2.5m 띠 · 앞으로 meters 안)인가 — 나무가 입구를 안 가리게(생성기 v7 · 셔터문 포함).</summary>
        public static bool NearDoorFront(CityLayout city, Vector2 p, float cell, float meters)
        {
            if (city == null || city.GeneratorVersion < 7) return false;
            Cache c;
            lock (Caches) { if (!Caches.TryGetValue(city, out c)) return false; }
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int cx = x + dx, cy = y + dy;
                    if (cx < 0 || cy < 0 || cx >= city.Width || cy >= city.Height) continue;
                    List<WalkwayInfo> list = c.DoorsByCell[cy * city.Width + cx];
                    if (list == null) continue;
                    foreach (WalkwayInfo w in list)
                    {
                        Vector2 d = (p - w.Door) * cell;
                        float along = Vector2.Dot(d, w.Normal), across = Vector2.Dot(d, new Vector2(-w.Normal.y, w.Normal.x));
                        if (along >= -.5f && along <= meters && Mathf.Abs(across) <= w.HalfWidthMeters + 2.5f) return true;
                    }
                }
            return false;
        }

        /// <summary><see cref="OnAny"/>를 많이 부르는 쪽(주차장 진입로 찾기)용 — 담아 둔 보행로를 한 번만 찾아 묶은 판정(점 · margin).</summary>
        public static Func<Vector2, float, bool> OnAnyTester(CityLayout city, float cell)
        {
            if (city == null || city.GeneratorVersion < 7) return (p, m) => false;
            Cache c;
            lock (Caches) { if (!Caches.TryGetValue(city, out c)) return (p, m) => false; }
            int width = city.Width, height = city.Height;
            return (p, margin) =>
            {
                int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                if (x < 0 || y < 0 || x >= width || y >= height) return false;
                List<WalkwayInfo> list = c.ByCell[y * width + x];
                if (list == null) return false;
                foreach (WalkwayInfo w in list)
                {
                    Vector2 d = (p - w.Door) * cell;
                    float along = Vector2.Dot(d, w.Normal), across = Vector2.Dot(d, new Vector2(-w.Normal.y, w.Normal.x));
                    if (along >= -margin && along <= w.LengthMeters + margin && Mathf.Abs(across) <= w.HalfWidthMeters + margin) return true;
                }
                return false;
            };
        }

        public static bool OnAny(CityLayout city, Vector2 p, float cell, float margin)
        {
            if (city == null || city.GeneratorVersion < 7) return false;
            Cache c;
            lock (Caches) { if (!Caches.TryGetValue(city, out c)) return false; }
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
            if (x < 0 || y < 0 || x >= city.Width || y >= city.Height) return false;
            List<WalkwayInfo> list = c.ByCell[y * city.Width + x];
            if (list == null) return false;
            foreach (WalkwayInfo w in list)
            {
                Vector2 d = (p - w.Door) * cell;
                float along = Vector2.Dot(d, w.Normal), across = Vector2.Dot(d, new Vector2(-w.Normal.y, w.Normal.x));
                if (along >= -margin && along <= w.LengthMeters + margin && Mathf.Abs(across) <= w.HalfWidthMeters + margin) return true;
            }
            return false;
        }
    }
}
