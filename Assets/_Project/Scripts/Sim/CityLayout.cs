using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>지도 종류. 숲(옛 생성기 — 벤치 · 기존 검사 · 형식 6 이하 저장) · 도시(게임). 저장에 정수로 들어간다 — 끝에만 추가.</summary>
    public enum MapKind { Forest = 0, City = 1 }

    /// <summary>건물 높이 등급. 저장에 정수로 들어간다 — 끝에만 추가.</summary>
    public enum BuildingHeight { Low = 0, High = 1, SuperTall = 2 }

    /// <summary>도시 지도의 구역(알림의 지역 이름 · 자연 발화 후보 · 건물 종류). 끝에만 추가.</summary>
    public enum CityZone { Forest = 0, Residential = 1, Downtown = 2, Commercial = 3, Industrial = 4, Park = 5 }

    /// <summary>
    /// 건물 종류(도시 생성기 v2 · 2026-12-14). <b>겉모습(Meshy 모델)과 높이 등급에만 쓴다</b> — 불 규칙은 높이 등급만 본다
    /// (2026-12-14 사용자 결정: 목조 주택을 포함해 종류에 따라 불 규칙을 다르게 하지 않는다). 저장하지 않는다(시드에서 다시 만든다). 끝에만 추가.
    /// </summary>
    public enum BuildingType
    {
        Box = 0, House = 1, WoodenHouse = 2, House2 = 3, Townhouse = 4, Villa = 5, ShopLow = 6, ShopMid = 7,
        Office = 8, Midrise = 9, Apartment = 10, SkyscraperGlass = 11, SkyscraperMixed = 12, Warehouse = 13, Factory = 14,
        /// <summary>주차 타워(생성기 v7 · 2026-12-19) — OSM 다층 주차장 · ① 도심 큰 평지 주차장. 외곽선 그대로 4층 · 불이 안 난다(<see cref="Building.NoFire"/>).</summary>
        ParkingTower = 15,
    }

    /// <summary>도로 등급(그리기 · 신호 · 교통). 시뮬의 도로는 그대로 도로 연료 칸이다. 끝에만 추가.</summary>
    public enum RoadClass : byte { None = 0, Alley = 1, Collector = 2, Arterial = 3, Rural = 4 }

    /// <summary>땅 종류(그리기만 — 연료는 그대로). 끝에만 추가.</summary>
    public enum CityGround : byte { Natural = 0, Sidewalk = 1, Lot = 2, Lawn = 3, Park = 4, IndustrialYard = 5, Parking = 6 }

    /// <summary>생성기 v3가 남는 빈 땅을 무엇으로 채웠나(그리기 · 검사용). 끝에만 추가.</summary>
    public enum CityFill : byte { None = 0, Plaza = 1, Parking = 2, PocketPark = 3, Yard = 4, Reserved = 5 }

    /// <summary>건물 종류의 높이 등급 · 바닥 칸(정면 폭 × 깊이). 생성기가 이 표대로 짓는다.</summary>
    public static class BuildingTypes
    {
        public static BuildingHeight HeightOf(BuildingType type) => type switch
        {
            BuildingType.ShopMid or BuildingType.Office or BuildingType.Midrise or BuildingType.Apartment => BuildingHeight.High,
            BuildingType.SkyscraperGlass or BuildingType.SkyscraperMixed => BuildingHeight.SuperTall,
            _ => BuildingHeight.Low,
        };

        /// <summary>
        /// 생성기 v3(블록 채우기 · 2026-12-17)의 바닥 칸 — <b>모든 건물이 깊이 2칸 이상</b>이다(주택 · 상가 1×2 · 오피스 · 아파트 2×2). 블록 깊이가 5칸이라 길가 양쪽에서
        /// 2칸씩 건물이 서고 가운데 한 칸이 뒷마당이 된다. 깊이 1칸 건물 뒤에 건물을 또 세우면 앞 건물에 시선이 가로막혀 소방차가 못 닿으므로(사거리 · 시야 규칙)
        /// 건물 자체를 깊게 만들었다. 생성기 v2 이하는 <see cref="CellsOf(BuildingType)"/> 그대로.
        /// </summary>
        public static Vector2Int CellsOf(BuildingType type, int generator)
        {
            if (generator < 3) return CellsOf(type);
            return type switch
            {
                BuildingType.House or BuildingType.WoodenHouse or BuildingType.House2 or BuildingType.Townhouse or BuildingType.Villa or
                    BuildingType.ShopLow or BuildingType.ShopMid => new Vector2Int(1, 2),
                BuildingType.Office or BuildingType.Apartment => new Vector2Int(2, 2),
                _ => CellsOf(type),
            };
        }

        /// <summary>바닥 칸 — 정면(도로 쪽) 폭 × 깊이(생성기 v2 이하).</summary>
        public static Vector2Int CellsOf(BuildingType type) => type switch
        {
            BuildingType.Office or BuildingType.Apartment => new Vector2Int(2, 1),
            BuildingType.Midrise or BuildingType.SkyscraperGlass or BuildingType.SkyscraperMixed or BuildingType.Factory => new Vector2Int(2, 2),
            BuildingType.Warehouse => new Vector2Int(2, 3),
            _ => new Vector2Int(1, 1),
        };

        /// <summary>
        /// 이 종류를 그릴 수 있는 Meshy 모델(같은 높이 등급 · 비슷한 바닥 칸 — 도시 다듬기 2026-12-16). 첫째가 본래 모델, 나머지는 같은 길가에서 같은 모델이
        /// 셋 이상 이어질 때 바꿔 끼우는 모델이다. <b>그리기 전용</b> — 바닥 칸 · 높이 등급은 종류가 정하고 모델만 바뀌므로 시뮬은 그대로다.
        /// </summary>
        public static string[] ModelIds(BuildingType type) => type switch
        {
            BuildingType.House => new[] { "house_1storey", "wooden_house", "house_2storey", "townhouse_row", "villa_4f" },
            BuildingType.WoodenHouse => new[] { "wooden_house", "house_1storey", "house_2storey", "villa_4f", "townhouse_row" },
            BuildingType.House2 => new[] { "house_2storey", "townhouse_row", "villa_4f", "house_1storey", "wooden_house" },
            BuildingType.Townhouse => new[] { "townhouse_row", "house_2storey", "villa_4f", "house_1storey", "wooden_house" },
            BuildingType.Villa => new[] { "villa_4f", "house_2storey", "townhouse_row", "house_1storey", "wooden_house" },
            BuildingType.ShopLow => new[] { "shop_lowrise", "townhouse_row", "house_2storey", "villa_4f" },
            BuildingType.ShopMid => new[] { "shop_midrise", "villa_4f", "shop_lowrise" },
            BuildingType.Office => new[] { "office_10f", "apartment_slab_20f", "midrise_15f" },
            BuildingType.Midrise => new[] { "midrise_15f", "office_10f", "apartment_slab_20f" },
            BuildingType.Apartment => new[] { "apartment_slab_20f", "office_10f", "midrise_15f" },
            BuildingType.SkyscraperGlass => new[] { "skyscraper_glass", "skyscraper_mixed" },
            BuildingType.SkyscraperMixed => new[] { "skyscraper_mixed", "skyscraper_glass" },
            BuildingType.Warehouse => new[] { "warehouse", "factory" },
            BuildingType.Factory => new[] { "factory", "warehouse" },
            _ => null,
        };

        /// <summary>
        /// 집 모델의 바닥 크기(m · x = 정면 폭 · y = 깊이) — 한 칸 두 채(생성기 v5)가 「칸 안에 실제로 들어가나」를 재는 값. 시뮬 레이어는 렌더 모델을 모르므로
        /// 프리팹(Resources/Meshy/&lt;id&gt;.prefab · MeshyModel.sizeMeters)의 값을 적어 두고, 검사(Probe OSM Big Buildings)가 실제 모델 크기와 대 본다.
        /// 없는 모델은 (0, 0) — 한 칸 두 채를 안 한다.
        /// </summary>
        public static Vector2 HouseModelFootprintMeters(string modelId) => modelId switch
        {
            "house_1storey" => new Vector2(14f, 14.09f),
            "wooden_house" => new Vector2(12f, 12.84f),
            "house_2storey" => new Vector2(13f, 8.14f),
            "townhouse_row" => new Vector2(20f, 10.89f),
            "villa_4f" => new Vector2(12f, 11.71f),
            _ => Vector2.zero,
        };

        /// <summary>
        /// 건물 모델의 높이(m · 지붕까지 · 2026-12-23 고층 판정). <see cref="ModelFootprintMeters"/>처럼 프리팹(MeshyModel.sizeMeters)을 적어 둔 것 —
        /// 공장만 굴뚝(30m)을 뺀 지붕 높이(12m)다. 검사(Probe High Rise)가 그려지는 높이와 대 본다. 없는 모델은 0.
        /// </summary>
        public static float ModelHeightMeters(string modelId) => modelId switch
        {
            "house_1storey" => 5f,
            "wooden_house" => 6f,
            "house_2storey" or "townhouse_row" => 8f,
            "villa_4f" => 14f,
            "shop_lowrise" => 8f,
            "shop_midrise" => 14f,
            "office_10f" => 40f,
            "apartment_slab_20f" => 60f,
            "midrise_15f" => 50f,
            "warehouse" => 9f,
            "factory" => 12f,
            "skyscraper_glass" => 160f,
            "skyscraper_mixed" => 120f,
            _ => 0f,
        };

        /// <summary>
        /// OSM 외곽선으로 세우는 큰 건물 후보인가(생성기 v5 이상 · 2칸 이상 외곽선 · 한 칸 두 채 · 채운 건물 아님) — 그리기(<c>BuildingBoxes.IsBig</c>)와
        /// 고층 판정(<see cref="EstimatedHeightMeters"/>)이 같은 조건을 쓴다.
        /// </summary>
        public static bool IsOutlineBuilding(BuildingPlan plan, CityLayout city) =>
            city != null && city.GeneratorVersion >= 5 && plan.Slot == 0 && plan.Origin != BuildingOrigin.Filled && plan.Outline != null;

        /// <summary>
        /// 화면에 그려지는 건물 높이의 어림(m · 시뮬 레이어 — 그리기를 모른다 · 2026-12-23 고층 판정). 옛 상자 도시는 높이 등급 상자, 그 밖은 종류의 본래 모델 높이,
        /// 외곽선 큰 건물은 OSM 높이가 더 크면 그 높이(돌출 건물은 OSM 높이로 선다). 검사(Probe High Rise)가 그리는 높이와 24m 판정이 같은지 전부 대 본다.
        /// </summary>
        public static float EstimatedHeightMeters(BuildingPlan plan, CityLayout city, SimConfig config)
        {
            float model = plan.Type == BuildingType.Box ? 0f : ModelHeightMeters(ModelId(plan.Type, plan.Variant));
            if (model <= 0f) model = config.BuildingBoxHeightMeters(plan.Height);
            return IsOutlineBuilding(plan, city) && plan.HeightMeters > model ? plan.HeightMeters : model;
        }

        /// <summary>
        /// 건물 모델의 바닥 크기(m · x = 정면 폭 · y = 깊이 · 2026-12-19) — 생성기 v7이 「모델 정면(현관)이 대지 앞 변에서 얼마나 들어가 있나」를 모델 크기와 무관하게
        /// 가장 나쁜 경우로 재는 값. 프리팹(MeshyModel.sizeMeters)을 적어 둔 것이고 검사(Probe OSM Walkways)가 실제 모델과 대 본다. 없는 모델은 (0, 0).
        /// </summary>
        public static Vector2 ModelFootprintMeters(string modelId) => modelId switch
        {
            "shop_lowrise" => new Vector2(16f, 16.02f),
            "shop_midrise" => new Vector2(20f, 12.18f),
            "office_10f" => new Vector2(25f, 19.6f),
            "apartment_slab_20f" => new Vector2(40f, 18f),
            "midrise_15f" => new Vector2(22f, 22f),
            "warehouse" => new Vector2(40f, 51f),
            "factory" => new Vector2(40f, 41.93f),
            "skyscraper_glass" => new Vector2(30f, 29.97f),
            "skyscraper_mixed" => new Vector2(35f, 27.8f),
            _ => HouseModelFootprintMeters(modelId),
        };

        /// <summary>
        /// 이 종류 · 바닥(정면 폭 × 깊이 칸)으로 그릴 때 모델 정면이 바닥 앞 변에서 들어갈 수 있는 가장 큰 거리(m) — 그 종류의 모든 후보 모델 ×
        /// 가장 작은 배율(맞춤 배율과 0.95 중 작은 것 · 그리기 <c>BuildingBoxes.TryStaticModelPlacement</c>와 같은 식). 모델이 없으면 바닥 깊이의 절반.
        /// </summary>
        public static float MaxDoorSetbackMeters(BuildingType type, int acrossCells, int deepCells, float cell)
        {
            string[] ids = ModelIds(type);
            float half = deepCells * cell * .5f;
            if (ids == null) return half;
            float worst = 0f;
            foreach (string id in ids)
            {
                Vector2 size = ModelFootprintMeters(id);
                if (size.x <= 0f || size.y <= 0f) return half;
                float fit = Mathf.Min(1.1f, acrossCells * cell * .96f / size.x, deepCells * cell * .96f / size.y);
                float scale = Mathf.Min(fit, .95f);
                worst = Mathf.Max(worst, half - size.y * scale * .5f);
            }
            return Mathf.Max(0f, worst);
        }

        /// <summary>한 칸 두 채가 되는 집 종류인가(낮은 주거).</summary>
        public static bool IsSmallHouse(BuildingType type) =>
            type is BuildingType.House or BuildingType.WoodenHouse or BuildingType.House2 or BuildingType.Townhouse or BuildingType.Villa;

        /// <summary>이 건물이 쓸 모델 id(종류 + 변형 번호).</summary>
        public static string ModelId(BuildingType type, int variant)
        {
            string[] ids = ModelIds(type);
            return ids == null ? null : ids[Mathf.Abs(variant) % ids.Length];
        }

        public static string Name(BuildingType type) => type switch
        {
            BuildingType.House => "단독주택", BuildingType.WoodenHouse => "목조 주택", BuildingType.House2 => "2층 주택",
            BuildingType.Townhouse => "연립", BuildingType.Villa => "빌라", BuildingType.ShopLow => "저층 상가",
            BuildingType.ShopMid => "주상복합(4층)", BuildingType.Office => "오피스(10층)", BuildingType.Midrise => "15층 건물",
            BuildingType.Apartment => "아파트(20층)", BuildingType.SkyscraperGlass => "유리 타워", BuildingType.SkyscraperMixed => "주상복합 타워",
            BuildingType.Warehouse => "창고", BuildingType.Factory => "공장", BuildingType.ParkingTower => "주차 타워", _ => "상자",
        };
    }

    /// <summary>
    /// 돌출 건물(OSM 외곽선을 위로 세운 메시 · 2026-12-18)의 색 묶음 — 상업 · 사무 = 회색 콘크리트 + 유리 창 띠 · 아파트 = 벽돌색 또는 베이지 ·
    /// 공업 · 창고 = 밝은 회색 판벽(창 적게) · 초고층 = 청회색 유리. 끝에만 추가.
    /// </summary>
    public enum ExtrudeStyle : byte { Commercial = 0, Apartment = 1, Industrial = 2, SuperTall = 3, ParkingTower = 4 }

    /// <summary>건물이 어디서 왔나(생성기 v6 · 끝에만 추가).</summary>
    public enum BuildingOrigin : byte { Osm = 0, Moved = 1, Filled = 2 }

    /// <summary>건물 한 채의 자리와 높이 등급 — 지도가 정한다(시드마다 같다). 불 상태는 건물 화재 시스템(<c>BuildingFires</c>)이 따로 든다.</summary>
    public readonly struct BuildingPlan
    {
        public readonly RectInt Footprint;
        public readonly BuildingHeight Height;

        /// <summary>겉모습(생성기 v2). v1은 <see cref="BuildingType.Box"/>.</summary>
        public readonly BuildingType Type;

        /// <summary>정면이 보는 방향(격자 단위 · 도로 쪽). v1은 (0, −1).</summary>
        public readonly Vector2Int Facing;

        /// <summary>그릴 모델 변형 번호(<see cref="BuildingTypes.ModelIds"/>의 자리 · 그리기 전용 · 같은 길가의 반복을 줄이려 생성기가 정한다). 0 = 본래 모델.</summary>
        public readonly byte Variant;

        /// <summary>
        /// 큰 건물(생성기 v5 · 2026-12-18)의 나머지 바닥 사각형들 — OSM 외곽선을 사각형 몇 개로 나눈 것 중 <see cref="Footprint"/>(가장 큰 것)를 뺀 나머지.
        /// 비어 있으면(null) 바닥은 <see cref="Footprint"/> 하나. 불 · 그을음 · 무너짐 · 보상 · 정차는 전부 합친 외곽선 하나 단위다.
        /// </summary>
        public readonly RectInt[] Parts;

        /// <summary>한 칸에 작은 집 두 채(생성기 v5) — 0 = 칸 전체, 1 = 칸의 도로 쪽 절반, 2 = 칸의 뒤쪽 절반. 두 채는 같은 칸을 함께 쓴다.</summary>
        public readonly byte Slot;

        /// <summary>
        /// OSM 건물의 실제 높이(m · height → building:levels × 3m → 구역 기본값 · 생성기 v5 이상). 0 = 모름(옛 생성기 · 채운 건물) — 그리기 전용(돌출 건물 높이).
        /// </summary>
        public readonly float HeightMeters;

        /// <summary>돌출 건물(2026-12-18 · 그리기 전용)의 색 묶음 — OSM 건물 값 · 높이로 정한다.</summary>
        public readonly ExtrudeStyle Style;

        /// <summary>
        /// OSM 외곽선(격자 좌표 · 바깥 고리 · 닫는 점 없음 · 생성기 v5 이상 · 2칸 이상 건물). 돌출 건물은 이 다각형을 건물 칸(<see cref="AllParts"/>) 안으로 잘라 세운다.
        /// null이면 칸 모양 그대로. 그리기 전용 — 불 · 정차 · 보상은 칸(<see cref="Parts"/>)만 본다.
        /// </summary>
        public readonly Vector2[] Outline;

        /// <summary>어디서 왔나(검사 · 보고용 · 그리기 규칙) — OSM 건물 그대로 · 도로 위로 떨어져 옮긴 OSM 건물 · 빈 블록을 생성기 규칙으로 채운 건물(생성기 v6).</summary>
        public readonly BuildingOrigin Origin;

        public BuildingPlan(RectInt footprint, BuildingHeight height) : this(footprint, height, BuildingType.Box, Vector2Int.down) { }

        public BuildingPlan(RectInt footprint, BuildingHeight height, BuildingType type, Vector2Int facing, byte variant = 0, RectInt[] parts = null, byte slot = 0,
                            float heightMeters = 0f, ExtrudeStyle style = ExtrudeStyle.Commercial, Vector2[] outline = null, BuildingOrigin origin = BuildingOrigin.Osm)
        {
            Footprint = footprint;
            Height = height;
            Type = type;
            Facing = facing;
            Variant = variant;
            Parts = parts != null && parts.Length > 0 ? parts : null;
            Slot = slot;
            HeightMeters = heightMeters;
            Style = style;
            Outline = outline;
            Origin = origin;
        }

        public BuildingPlan WithVariant(byte variant) => new(Footprint, Height, Type, Facing, variant, Parts, Slot, HeightMeters, Style, Outline, Origin);

        /// <summary>바닥 사각형 전부(<see cref="Footprint"/>가 맨 앞).</summary>
        public IEnumerable<RectInt> AllParts()
        {
            yield return Footprint;
            if (Parts != null) foreach (RectInt r in Parts) yield return r;
        }

        /// <summary>여러 사각형으로 된 큰 건물인가.</summary>
        public bool IsMultiPart => Parts != null;

        /// <summary>실제로 그리는 Meshy 모델 id(없으면 null — 옛 도시 상자).</summary>
        public string ModelId => BuildingTypes.ModelId(Type, Variant);
    }

    /// <summary>도로 한 줄(생성기 v2) — 4방향으로 이어진 칸 차례 · 등급. 입체 도로 메시와 교통이 이 줄을 따라간다.</summary>
    public sealed class RoadLine
    {
        public RoadClass Class;
        public bool Loop;
        public readonly List<Vector2Int> Cells = new();
    }

    /// <summary>교차로(생성기 v2) — 줄 둘 이상이 만나는 칸. 신호는 간선끼리 · 간선과 보조도로가 만나는 곳만.</summary>
    public readonly struct Intersection
    {
        public readonly Vector2Int Cell;
        public readonly bool Signal;

        /// <summary>교차로로 들어오는 길(위 · 오른쪽 · 아래 · 왼쪽 비트 1 · 2 · 4 · 8).</summary>
        public readonly int Arms;

        public Intersection(Vector2Int cell, bool signal, int arms)
        {
            Cell = cell;
            Signal = signal;
            Arms = arms;
        }
    }

    /// <summary>
    /// 도시 지도가 생성 때 정한 것 — 건물 목록 · 소화전 · 구역 반지름 · 기지 후보 목표점. <b>불변</b>이라 방치 그림자 격자와 그대로 나눠 쓴다.
    /// 숲 지도에는 없다(<see cref="FireGrid.City"/>가 null). 생성기 v2(2026-12-14)는 도로 등급 · 다리 · 땅 · 구역 · 도로 줄 · 교차로 ·
    /// 본부 · 차고 후보를 더 든다(<see cref="GeneratorVersion"/> ≥ 2).
    /// </summary>
    public sealed class CityLayout
    {
        /// <summary>
        /// 새 게임이 쓰는 도시 생성기 판. 옛 도시 저장(형식 7)은 1로 다시 만든다. 5(2026-12-18) = v4 OSM 조각 + 큰 건물을 외곽선 하나로 · 한 칸 두 채 ·
        /// 주차장 · 녹지 · 풀 바닥(v4 저장은 v4로 그대로 다시 만든다). 6(2026-12-18 2차) = v5 + 도로 위로 떨어진 OSM 건물 옮기기 · 빈 블록을 생성기 v3 대지 규칙으로 채우기 ·
        /// OSM 주차장 외곽선(주차칸 · 세운 차) — v5 저장은 v5로 그대로. 7(2026-12-19) = v6 + 「길 있음」 새 정의(현관 → 보도 곧은 보행로 20m · 못 내는 OSM 건물 지움) ·
        /// 채우기는 도로에 면한 대지 한 겹 · 주차 타워 — v6 저장은 v6로 그대로.
        /// 8(2026-12-19 3차) = v7 + 보도는 차도 옆 3m 띠만(도로 칸 · 건물 칸 포장은 풀) · 광장(OSM 보행 구역)만 포장 · 주차장에 딸린 service 길은 도로가 아니다 ·
        /// 주차장 외곽선 곧게 + 진입로를 생성기가 정함 · 단독 · 목조주택 보행로 40m · 진입로 못 낸 평지 주차장은 채움 건물 — v7 저장은 v7로 그대로.
        /// 9(2026-12-23) = v8 + 철길(도시 동쪽 바깥 본선 두 줄 + ③ 공업 지선 → 화물역 · 자갈길) · 옛 OSM 철길 자리의 끊긴 도로 잇기 · 새 선로를 건너는 건널목 — v8 저장은 v8로 그대로.
        /// </summary>
        public const int LatestGenerator = 9;

        /// <summary>선로 중심선(격자 좌표 · 생성기 v9 · 그리기 · 나무 · 풀 · 검사가 읽는다). v8 이하는 비어 있다.</summary>
        public IReadOnlyList<Vector2[]> RailTracks => railTracks;
        /// <summary>자갈길 반폭(m · 생성기 v9 · 본선).</summary>
        public float RailHalfMeters { get; private set; }
        /// <summary>선로 줄마다 선로 수 — 본선 2 · 지선 1(<see cref="RailTracks"/>와 같은 차례).</summary>
        public IReadOnlyList<int> RailTrackCounts { get; private set; } = System.Array.Empty<int>();
        /// <summary>화물역 — 지선 끝(터널 입구) 동쪽의 승강장(격자 좌표 · 그리기 전용 · 불 안 남). 선로가 없으면 null.</summary>
        public RailStation RailFreightStation { get; private set; }
        private IReadOnlyList<Vector2[]> railTracks = System.Array.Empty<Vector2[]>();
        private RailIndex railIndex;

        internal void SetRail(IReadOnlyList<Vector2[]> tracks, IReadOnlyList<int> counts, float halfMeters, RailStation station)
        {
            railTracks = tracks ?? System.Array.Empty<Vector2[]>();
            railIndex = railTracks.Count > 0 ? new RailIndex(railTracks) : null;
            RailTrackCounts = counts ?? System.Array.Empty<int>();
            RailHalfMeters = halfMeters;
            RailFreightStation = station;
        }

        /// <summary>화물역 승강장(격자 좌표의 네모 — x가 선로 방향).</summary>
        public sealed class RailStation
        {
            public Rect Platform;
            /// <summary>선로가 끝나는 점 = 터널 입구(2026-12-23 claude/crew-entry — 전에는 차막이).</summary>
            public Vector2 End;
            /// <summary>내리막이 시작하는 x(격자). 지선은 End.x까지 곧게 내려간다.</summary>
            public float RampStartX;
            /// <summary>트렌치 바깥 반폭(칸) — 옹벽 바깥까지. 지형 구멍 · 옹벽이 같이 쓴다.</summary>
            public float TrenchHalfCells;
            /// <summary>땅이 파이는 네모(격자 좌표).</summary>
            public Rect Trench => Rect.MinMaxRect(End.x, End.y - TrenchHalfCells, RampStartX, End.y + TrenchHalfCells);
        }

        /// <summary>터널 내리막 옹벽 두께(m) — 모양 상수.</summary>
        public const float RailTunnelWallMeters = .6f;

        /// <summary>격자 점이 자갈길 가장자리에서 <paramref name="extraMeters"/>m 안인가(자갈길 위 포함). 선로가 없으면 거짓.</summary>
        public bool NearRail(Vector2 p, float cellMeters, float extraMeters) =>
            railIndex != null && railIndex.Distance(p) * cellMeters <= RailHalfMeters + extraMeters;

        /// <summary>격자 점이 화물역 승강장(가장자리에서 <paramref name="extraMeters"/>m 안) 위인가.</summary>
        public bool OnRailPlatform(Vector2 p, float cellMeters, float extraMeters)
        {
            if (RailFreightStation == null) return false;
            Rect r = RailFreightStation.Platform;
            float e = extraMeters / cellMeters;
            return p.x >= r.xMin - e && p.x <= r.xMax + e && p.y >= r.yMin - e && p.y <= r.yMax + e;
        }

        /// <summary>격자 점 → 가장 가까운 선로 중심선(m). 없거나 멀면 +∞.</summary>
        public float RailDistanceMeters(Vector2 p, float cellMeters) => railIndex == null ? float.PositiveInfinity : railIndex.Distance(p) * cellMeters;

        public int GeneratorVersion { get; }
        public Vector2 Center { get; }
        public float DowntownRadius { get; }
        public float Radius { get; }
        public IReadOnlyList<BuildingPlan> Buildings { get; }

        /// <summary>OSM 주차장 판 · 주차칸(생성기 v6 · 그리기 전용 — 저장 안 함, 같은 시드면 같은 배치). 그 밖의 판은 비어 있다.</summary>
        public IReadOnlyList<ParkingLot> ParkingLots
        {
            get => parkingLots;
            internal set { parkingLots = value; generatedLots ??= value; }
        }
        private IReadOnlyList<ParkingLot> parkingLots = System.Array.Empty<ParkingLot>(), generatedLots;

        /// <summary>
        /// 생성기가 만든 주차장 판 그대로(그리기가 진입로를 못 낸 판을 풀밭으로 바꾸기 전 — 2026-12-19). 보행로 · 입구 판정은 이것으로 막는다 — 그리기 차례(진입로를 먼저 정했나)와 무관하게 늘 같게.
        /// </summary>
        public bool InGeneratedLot(Vector2 p) => InLots(generatedLots ?? parkingLots, p);

        /// <summary>
        /// 보도 띠 폭(m · 생성기 v8 — 연석 바깥에서). 0이면 옛 규칙(길 가운데에서 10m까지 전부 보도 · v7 이하). 도로 거리장(<see cref="RoadField"/>)을 만드는 곳이 전부 이 값을 넘긴다 —
        /// 생성기(보행로 판정)와 그리기가 같은 보도 모양을 보게.
        /// </summary>
        public float SidewalkMeters { get; internal set; }

        /// <summary>
        /// 광장(생성기 v8 · OSM <c>highway=pedestrian</c> 닫힌 구역 · 격자 좌표 꼭짓점) — 보도 색으로 포장한다(그리기 · 풀이 안 난다). 그 밖의 판은 비어 있다.
        /// 칸 단위 땅 종류로 두지 않는 까닭: 칸(20m)으로 칠하면 사람 확인 「네모난 회색 포장」이 그대로 다시 생긴다 — 외곽선대로 깐다.
        /// </summary>
        public IReadOnlyList<Vector2[]> Plazas
        {
            get => plazas;
            internal set
            {
                plazas = value ?? System.Array.Empty<Vector2[]>();
                plazaBounds = new Rect[plazas.Count];
                for (int k = 0; k < plazas.Count; k++)
                {
                    Vector2 lo = plazas[k][0], hi = lo;
                    foreach (Vector2 v in plazas[k]) { lo = Vector2.Min(lo, v); hi = Vector2.Max(hi, v); }
                    plazaBounds[k] = Rect.MinMaxRect(lo.x - 1f, lo.y - 1f, hi.x + 1f, hi.y + 1f);   // 한 칸 여유 — 그 밖은 「멀다」
                }
            }
        }
        private IReadOnlyList<Vector2[]> plazas = System.Array.Empty<Vector2[]>();
        private Rect[] plazaBounds = System.Array.Empty<Rect>();

        /// <summary>칸이 어느 광장 근처(외곽선 경계 상자 + 한 칸)인가 — 도로 면 메시가 그 칸도 훑는다.</summary>
        public bool NearPlaza(int x, int y)
        {
            for (int k = 0; k < plazaBounds.Length; k++)
                if (x + 1 >= plazaBounds[k].xMin && x <= plazaBounds[k].xMax && y + 1 >= plazaBounds[k].yMin && y <= plazaBounds[k].yMax) return true;
            return false;
        }

        /// <summary>점(격자)에서 가장 가까운 광장 외곽선까지의 부호 거리(m · 안이 음수 · 광장이 없거나 멀면 큰 양수).</summary>
        public float PlazaDistance(Vector2 p, float cellMeters)
        {
            float best = float.MaxValue;
            for (int k = 0; k < plazas.Count; k++)
            {
                if (!plazaBounds[k].Contains(p)) continue;
                Vector2[] ring = plazas[k];
                float d = float.MaxValue;
                bool inside = false;
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    Vector2 a = ring[i], b = ring[j], ab = b - a;
                    float t = ab.sqrMagnitude > 1e-9f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                    d = Mathf.Min(d, (p - (a + ab * t)).sqrMagnitude);
                    if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
                }
                best = Mathf.Min(best, (inside ? -1f : 1f) * Mathf.Sqrt(d) * cellMeters);
            }
            return best;
        }

        public bool InPlaza(Vector2 p) => plazas.Count > 0 && PlazaDistance(p, 1f) <= 0f;

        /// <summary>주차 타워 차 입구 · 진입로(생성기 v7 · 건물 번호 → 진입로 · 그리기 전용 — 생성기가 정했다).</summary>
        public IReadOnlyDictionary<int, TowerRamp> TowerRamps { get; internal set; } = new Dictionary<int, TowerRamp>();

        /// <summary>주차장 출입구 진입로를 정했나(2026-12-19 · 렌더가 한 번만 · 그리기 전용).</summary>
        public bool RampsPlaced { get; set; }

        /// <summary>격자 좌표의 점이 주차장 판(풀 가장자리 포함) 위인가 — 풀 줄기가 아스팔트를 뚫고 나오지 않게.</summary>
        public bool InParkingLot(Vector2 p) => InLots(parkingLots, p);
        /// <summary>격자 좌표의 점이 주차장의 연석 · 아스팔트 위인가(판 둘레 풀 가장자리 1.2m는 뺀다) — v8에서 풀이 연석까지 자란다.</summary>
        public bool OnParkingPaving(Vector2 p) => InLots(parkingLots, p, ParkingLot.EdgeMeters - ParkingLot.CurbMeters - ParkingLot.SampleMeters);

        /// <summary>
        /// <see cref="InParkingLot"/>(paving 거짓) · <see cref="OnParkingPaving"/>(참)과 같은 판정을 주차장 일부 목록에서만 — 점 근처 주차장만 미리 추린 쪽(풀 묶음 · 2026-12-20 성능)이
        /// 부른다. 목록이 그 점을 덮을 수 있는 주차장을 다 담고 있으면 결과가 같다(판정이 「어느 하나라도」라서).
        /// </summary>
        public static bool InAnyLot(IReadOnlyList<ParkingLot> lots, Vector2 p, bool paving) =>
            paving ? InLots(lots, p, ParkingLot.EdgeMeters - ParkingLot.CurbMeters - ParkingLot.SampleMeters) : InLots(lots, p);

        private static bool InLots(IReadOnlyList<ParkingLot> lots, Vector2 p, float inset = -ParkingLot.SampleMeters)
        {
            foreach (ParkingLot lot in lots)
            {
                Vector2 s = (p - lot.Origin) / lot.StepGrid;
                int i = Mathf.FloorToInt(s.x), j = Mathf.FloorToInt(s.y);
                if (i < 0 || j < 0 || i >= lot.Width || j >= lot.Height) continue;
                if (lot.Distance[j * lot.Width + i] > inset) return true;
            }
            return false;
        }
        public IReadOnlyList<Vector2Int> Hydrants { get; }

        /// <summary>차고형 소방서 후보를 찾을 네 목표점(v1 · 주택가 · 사분면마다 하나).</summary>
        public IReadOnlyList<Vector2> GarageTargets { get; }

        /// <summary>헬기장 후보를 찾을 세 목표점(도시 가장자리).</summary>
        public IReadOnlyList<Vector2> HelipadAnchors { get; }

        // ── 생성기 v2 ──
        public int Width { get; }
        public int Height { get; }
        private readonly byte[] roadClass, ground, zone;
        private readonly bool[] bridge, originalWater;
        private readonly byte[] fill;
        public IReadOnlyList<RoadLine> Roads { get; }
        public IReadOnlyList<Intersection> Intersections { get; }

        /// <summary>본부 칸(도로). v1은 null — 본부는 지도 중심에서 가장 가까운 도로 칸.</summary>
        public Vector2Int? Headquarters { get; }

        /// <summary>본부 건물 자리(도로 북쪽 대지).</summary>
        public RectInt HeadquartersLot { get; }

        /// <summary>차고형 소방서 후보의 입구 칸(동서 도로 칸 · 북쪽이 차고 대지). v1은 비어 있다.</summary>
        public IReadOnlyList<Vector2Int> GarageEntrances { get; }

        /// <summary>소화전 중 「간격 규칙으로 둔 것」의 수(나머지는 거리 조건을 채우려 더한 것).</summary>
        public int RegularHydrantCount { get; }

        /// <summary>도시 영역 사각형(생성기 v4 · OSM 조각 이어붙이기). v3 이하는 null — 도시는 <see cref="Center"/>에서 <see cref="Radius"/> 안의 원이다.</summary>
        public RectInt? Bounds { get; }

        internal CityLayout(int generator, Vector2 center, float downtownRadius, float radius, List<BuildingPlan> buildings,
            List<Vector2Int> hydrants, List<Vector2> garageTargets, List<Vector2> helipadAnchors, int width, int height,
            byte[] roadClass, bool[] bridge, byte[] ground, byte[] zone, List<RoadLine> roads, List<Intersection> intersections,
            Vector2Int? headquarters, RectInt headquartersLot, List<Vector2Int> garageEntrances, int regularHydrants, bool[] originalWater = null, byte[] fill = null, RectInt? bounds = null)
        {
            Bounds = bounds;
            this.originalWater = originalWater;
            this.fill = fill;
            GeneratorVersion = generator;
            Center = center;
            DowntownRadius = downtownRadius;
            Radius = radius;
            Buildings = buildings;
            Hydrants = hydrants;
            GarageTargets = garageTargets ?? new List<Vector2>();
            HelipadAnchors = helipadAnchors;
            Width = width;
            Height = height;
            this.roadClass = roadClass;
            this.bridge = bridge;
            this.ground = ground;
            this.zone = zone;
            Roads = roads ?? new List<RoadLine>();
            Intersections = intersections ?? new List<Intersection>();
            Headquarters = headquarters;
            HeadquartersLot = headquartersLot;
            GarageEntrances = garageEntrances ?? new List<Vector2Int>();
            RegularHydrantCount = regularHydrants;
        }

        public float DistanceFromCenter(int x, int y) => Vector2.Distance(new Vector2(x + .5f, y + .5f), Center);

        public bool InCity(int x, int y) => Bounds is RectInt r ? x >= r.xMin && y >= r.yMin && x < r.xMax && y < r.yMax : DistanceFromCenter(x, y) <= Radius;

        /// <summary>도시 영역에서 margin칸 안인가(활주로 자리를 도시 밖으로 — v3 이하는 옛 식 그대로 「중심 거리 ≤ 반지름 + margin」).</summary>
        public bool NearCity(int x, int y, float margin)
        {
            if (Bounds is not RectInt r) return DistanceFromCenter(x, y) <= Radius + margin;
            float dx = Mathf.Max(r.xMin - (x + .5f), 0f, x + .5f - r.xMax), dy = Mathf.Max(r.yMin - (y + .5f), 0f, y + .5f - r.yMax);
            return dx * dx + dy * dy <= margin * margin;
        }

        private bool Has(byte[] array, int x, int y) => array != null && x >= 0 && y >= 0 && x < Width && y < Height;

        public CityZone ZoneAt(int x, int y)
        {
            if (Has(zone, x, y)) return (CityZone)zone[y * Width + x];
            float distance = DistanceFromCenter(x, y);
            if (Bounds != null && !InCity(x, y)) return CityZone.Forest;
            return distance <= DowntownRadius ? CityZone.Downtown : distance <= Radius ? CityZone.Residential : CityZone.Forest;
        }

        public RoadClass RoadClassAt(int x, int y) => Has(roadClass, x, y) ? (RoadClass)roadClass[y * Width + x] : RoadClass.None;
        /// <summary>도로를 찍기 전에 물이었던 칸(v2) — 다리 아래 물을 그리고 「강 위 도로는 모두 다리」를 검사한다.</summary>
        public bool WasWater(int x, int y) => originalWater != null && x >= 0 && y >= 0 && x < Width && y < Height && originalWater[y * Width + x];

        public bool IsBridge(int x, int y) => bridge != null && x >= 0 && y >= 0 && x < Width && y < Height && bridge[y * Width + x];
        public CityGround GroundAt(int x, int y) => Has(ground, x, y) ? (CityGround)ground[y * Width + x] : CityGround.Natural;
        public bool HasGround => ground != null;

        /// <summary>생성기 v3가 남는 빈 땅을 채운 용도(광장 · 주차장 · 소공원 · 마당). 안 채운 칸 · v2 이하는 <see cref="CityFill.None"/>.</summary>
        public CityFill FillAt(int x, int y) => Has(fill, x, y) ? (CityFill)fill[y * Width + x] : CityFill.None;

        public static string ZoneName(CityZone zone) => zone switch
        {
            CityZone.Downtown => "도심",
            CityZone.Residential => "주택가",
            CityZone.Commercial => "상가",
            CityZone.Industrial => "공업 지대",
            CityZone.Park => "공원",
            _ => "숲",
        };

        /// <summary>등급별 건물 수(낮음 · 고층 · 초고층).</summary>
        public (int low, int high, int superTall) CountByHeight()
        {
            int low = 0, high = 0, superTall = 0;
            foreach (BuildingPlan plan in Buildings)
            {
                if (plan.Height == BuildingHeight.SuperTall) superTall++;
                else if (plan.Height == BuildingHeight.High) high++;
                else low++;
            }
            return (low, high, superTall);
        }
    }
}
