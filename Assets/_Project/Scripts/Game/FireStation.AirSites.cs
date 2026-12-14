using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Game
{
    public partial class FireStation
    {
        /// <summary>기지 번호: 0 = 본부 · 1~8 = 산 차고(구매 순) · 9~ = 항공 기지(2026-12-14 · 도시 생성기 v2의 차고 후보 최대 8곳).</summary>
        public const int MaxGarages = 8;
        public const int FirstAirStation = MaxGarages + 1;

        /// <summary>형식 7 이하 저장의 첫 항공 기지 번호(차고 최대 4곳이던 때) — 불러올 때 옮긴다(SaveService).</summary>
        public const int LegacyFirstAirStation = 5;
        public const int HelipadSiteCount = 3;
        public const int RunwaySiteCount = 2;
        public const float RunwayMaxGrade = .04f;
        private const int PadLongCells = 10;
        private const int PadShortCells = 5;

        public StationKind Kind { get; }
        public int AirStationId { get; }
        public bool IsAirStation => Kind is StationKind.Helipad or StationKind.Runway;
        public RectInt AirFootprint { get; }
        public bool AirAxisIsHorizontal { get; }
        public float AirAxisGrade { get; }
        public Rect SiteBounds => IsAirStation ? new Rect(AirFootprint.position, AirFootprint.size) : GarageBounds;
        public Vector2 SiteCenter => IsAirStation || HasGarageFootprint ? SiteBounds.center : Center;

        public UpgradeKind FacilityItem => Kind switch
        {
            StationKind.Helipad => UpgradeKind.HelipadStation,
            StationKind.Runway => UpgradeKind.RunwayStation,
            _ => UpgradeKind.GarageStation
        };

        public string AirStationName => Kind == StationKind.Helipad
            ? $"헬기장 {AirStationId - FirstAirStation + 1}"
            : $"활주로 {AirStationId - FirstAirStation - HelipadSiteCount + 1}";

        private FireStation(StationKind kind, int id, RectInt footprint, bool horizontal, float grade)
        {
            Kind = kind;
            AirStationId = id;
            Cell = Vector2Int.FloorToInt(footprint.center);
            AirFootprint = footprint;
            AirAxisIsHorizontal = horizontal;
            AirAxisGrade = grade;
        }

        public static bool IsFacilityItem(UpgradeKind kind) =>
            kind is UpgradeKind.GarageStation or UpgradeKind.HelipadStation or UpgradeKind.RunwayStation;

        public static List<FireStation> FindAirSites(FireGrid grid, SimConfig config, FireStation headquarters,
            IEnumerable<FireStation> garageSites, IEnumerable<Vector2Int> facilities)
        {
            var occupied = new HashSet<Vector2Int>(facilities);
            var headquartersBounds = new RectInt(headquarters.Cell - new Vector2Int(5, 5), new Vector2Int(11, 11));
            foreach (var cell in headquartersBounds.allPositionsWithin) occupied.Add(cell);
            foreach (FireStation garage in garageSites)
            {
                occupied.Add(garage.Cell);
                occupied.Add(garage.GarageCell);
                foreach (var cell in garage.GarageFootprint.allPositionsWithin) occupied.Add(cell);
                foreach (var cell in garage.AccessPath) occupied.Add(cell);
            }

            // Search close to distributed map anchors. Reserve the runway rectangles first.
            var sites = new List<FireStation>();
            Place(StationKind.Runway, FirstAirStation + HelipadSiteCount, .20f, .25f);
            Place(StationKind.Runway, FirstAirStation + HelipadSiteCount + 1, .80f, .25f);
            Place(StationKind.Helipad, FirstAirStation, .23f, .68f);
            Place(StationKind.Helipad, FirstAirStation + 1, .52f, .27f);
            Place(StationKind.Helipad, FirstAirStation + 2, .77f, .44f);
            sites.Sort((a, b) => a.AirStationId.CompareTo(b.AirStationId));
            return sites;

            void Place(StationKind kind, int id, float anchorX, float anchorY)
            {
                Vector2 target = new(grid.Width * anchorX, grid.Height * anchorY);
                // 도시 지도 — 헬기장은 도시 가장자리 목표점, 활주로는 도시 밖 평지(아래 거리 조건). 숲 지도는 위 그대로.
                CityLayout city = grid.City;
                if (city != null && kind == StationKind.Helipad) target = city.HelipadAnchors[id - FirstAirStation];
                FireStation best = null;
                float nearest = float.PositiveInfinity;
                for (int y = 5; y <= grid.Height - 5; y++)
                for (int x = 5; x <= grid.Width - 5; x++)
                {
                    var cell = new Vector2Int(x, y);
                    float distance = ((Vector2)cell - target).sqrMagnitude;
                    if (kind == StationKind.Runway && (x < grid.Width / 2) != (anchorX < .5f)) continue;
                    if (city != null && kind == StationKind.Runway && city.DistanceFromCenter(x, y) <= city.Radius + 4f) continue;
                    if (distance >= nearest) continue;
                    var horizontal = AirBounds(cell, true, kind == StationKind.Runway);
                    var vertical = AirBounds(cell, false, kind == StationKind.Runway);
                    float xGrade = AirGrade(grid, config, horizontal, true, occupied);
                    float zGrade = AirGrade(grid, config, vertical, false, occupied);
                    bool alongX = xGrade <= zGrade;
                    float grade = alongX ? xGrade : zGrade;
                    if (grade > (kind == StationKind.Runway ? RunwayMaxGrade : .12f)) continue;
                    nearest = distance;
                    best = new FireStation(kind, id, alongX ? horizontal : vertical, alongX, grade);
                }
                if (best == null) return;
                sites.Add(best);
                foreach (var cell in best.AirFootprint.allPositionsWithin) occupied.Add(cell);
            }
        }

        public static RectInt AirBounds(Vector2Int center, bool horizontal, bool runway)
        {
            int length = runway ? 8 : PadLongCells;
            int width = runway ? 3 : PadShortCells;
            Vector2Int size = horizontal ? new(length, width) : new(width, length);
            return new RectInt(center - size / 2, size);
        }

        public static float AirGrade(FireGrid grid, SimConfig config, RectInt footprint, bool horizontal,
            HashSet<Vector2Int> occupied = null)
        {
            Vector2Int direction = horizontal ? Vector2Int.right : Vector2Int.up;
            float grade = 0f;
            foreach (var cell in footprint.allPositionsWithin)
            {
                if (!grid.InBounds(cell.x, cell.y) || grid.IsRoad(cell.x, cell.y) || grid.IsWater(cell.x, cell.y) ||
                    occupied?.Contains(cell) == true) return float.PositiveInfinity;
                var terrain = grid.GetCell(cell.x, cell.y);
                if (terrain.fuel == config.BuildingFuel) return float.PositiveInfinity;
                var next = cell + direction;
                if (footprint.Contains(next))
                    grade = Mathf.Max(grade, Mathf.Abs(terrain.elevation - grid.GetCell(next.x, next.y).elevation) /
                        config.CellSizeMeters);
            }
            return grade;
        }
    }
}
