using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 가상 도시 지도(게임 러너용 · 2026-12-12). 200×200 · 칸 20m는 그대로다. <b>숲 생성기(<c>Generate</c>)는 그대로 두었다</b> —
    /// 벤치 · 기존 검사 · 형식 6 이하 저장이 그것을 쓴다.
    ///
    /// 순서: 숲 규칙 바탕(연료 밴드 · 고도) → 도시 평탄화 → 경사 → 숲 덩어리 · 하천 · 곧은 도로(숲 규칙 그대로) → 도시 찍기.
    /// 도시 찍기 — 반지름 안을 마당(초지)으로 비우고, 격자 도로(간격 <c>cityBlockCells</c>)를 깔고, 헬기장 · 차고 자리를 비운 뒤 블록마다
    /// 도심(큰 건물 2×2 · 틈은 포장) · 주택가(집 1×1 · 마당) · 공원을 정한다. 초고층은 도심 한가운데 몇 채, 소화전은 격자 도로를 따라 일정 간격.
    /// 같은 시드면 같은 도시가 나온다(난수는 지도 난수 하나를 이어 쓴다).
    /// </summary>
    public partial class FireGrid
    {
        /// <summary>지도 종류. 생성자가 정한다(바뀌지 않는다 — 새 게임이 종류를 바꿀 때는 격자를 새로 만든다).</summary>
        public MapKind Kind { get; private set; } = MapKind.Forest;

        /// <summary>
        /// 비화(불티)를 허락하나. 도시 화재 규칙에서 산불이 열리기 전(항공 장비 없음)에는 세션이 끈다 — 건물에서 번진 불도 그때는 불티를 안 날린다.
        /// 기본 참(벤치 · 숲 지도 · 옛 규칙은 그대로). 방치 그림자 격자도 같은 값을 받는다.
        /// </summary>
        public bool SpotFiresAllowed { get; set; } = true;

        /// <summary>
        /// 건물 화재(도시 화재 규칙 세션만 붙인다). 붙어 있으면 건물 칸은 격자가 직접 태우지 않는다 — 산불 열이 문턱을 넘거나 비화가
        /// 떨어지면 건물에 넘긴다(<see cref="BuildingFires.IgniteFromWildfire"/>). 벤치 · 기존 검사 · 방치 그림자는 null — 옛 규칙 그대로.
        /// </summary>
        public BuildingFires Buildings { get; set; }

        /// <summary>도시 지도의 배치. 숲 지도면 null.</summary>
        public CityLayout City { get; private set; }

        /// <summary>도시 생성기 판(도시 지도만 · 숲은 0). 새 게임 = <see cref="CityLayout.LatestGenerator"/>, 옛 도시 저장(형식 7) = 1.</summary>
        public int CityGenerator { get; private set; }

        public FireGrid(SimConfig config, MapKind kind, int cityGenerator = CityLayout.LatestGenerator) : this(config, null, kind, cityGenerator) { }

        private void GenerateCity(System.Random rng)
        {
            if (CityGenerator >= 4) { GenerateCityV4(rng); return; }
            if (CityGenerator >= 2) { GenerateCityV2(rng); return; }
            if (!GenerateBaseFuel(rng)) return;
            GenerateElevation(rng);
            FlattenCity();
            ComputeSlopes();
            StampForestPatches(rng);
            StampRiver(rng);
            StampRoads(rng);
            City = StampCity(rng);
            vehicleBlocked = null;   // 도로가 새로 찍혔다 — 지상 장비 금지 칸을 다음 질의에서 다시 구한다
        }

        private Vector2 CityCenter => new(Width * .5f, Height * .5f);

        /// <summary>
        /// 자연 발화(산불)는 숲에서만 — 도시 지도면 도시 반지름 안은 후보에서 빠진다. 숲 지도(벤치 · 옛 저장)는 아무것도 안 뺀다
        /// (난수 흐름이 그대로다 — 후보를 고르는 저수지 표집은 건너뛴 칸에서 난수를 안 뽑는다).
        /// </summary>
        private bool ExcludedFromNaturalIgnition(int x, int y) =>
            (City != null && City.InCity(x, y)) || (Buildings != null && Buildings.OwnsCell(y * Width + x));

        /// <summary>도시 안을 평평하게 — 도시 평균 고도로 끌어당기고 바깥 <c>cityFlattenBlendCells</c> 폭에서 원래 고도로 돌아간다.</summary>
        private void FlattenCity()
        {
            Vector2 center = CityCenter;
            float radius = config.CityRadiusCells, blend = config.CityFlattenBlendCells;
            double sum = 0d;
            int count = 0;
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    if (Vector2.Distance(new Vector2(x + .5f, y + .5f), center) > radius) continue;
                    sum += cells[y * Width + x].elevation;
                    count++;
                }
            if (count == 0) return;
            float level = (float)(sum / count);
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    float distance = Vector2.Distance(new Vector2(x + .5f, y + .5f), center);
                    float t = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(radius, radius + blend, distance));
                    int i = y * Width + x;
                    cells[i].elevation = Mathf.Lerp(cells[i].elevation, level, t);
                }
        }

        private CityLayout StampCity(System.Random rng)
        {
            FuelType road = config.LinearFeatureFuel;
            FuelType building = config.BuildingFuel;
            FuelType yard = config.CityYardFuel;
            Vector2 center = CityCenter;
            int cx = Width / 2, cy = Height / 2;
            float radius = config.CityRadiusCells, downtown = config.CityDowntownRadiusCells;
            int block = config.CityBlockCells;

            bool Inside(int x, int y) => InBounds(x, y) && Vector2.Distance(new Vector2(x + .5f, y + .5f), center) <= radius;

            // 1) 도시 안을 마당(초지)으로 비운다. 하천과 숲 규칙의 곧은 도로는 남긴다(도시를 지나는 강 · 바깥과 잇는 큰길).
            var straightRoad = new bool[cells.Length];
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    if (!Inside(x, y)) continue;
                    int i = y * Width + x;
                    if (cells[i].isWater) continue;
                    if (IsRoad(x, y)) { straightRoad[i] = true; continue; }
                    if (yard != null) SetFuel(x, y, yard);
                }

            // 2) 격자 도로 — 지도 중심을 지나는 선에서 block 간격으로. 하천을 건너면 다리(SetFuel이 수면을 내린다).
            int reach = Mathf.CeilToInt(radius / block);
            var roadLines = new List<List<Vector2Int>>();
            for (int k = -reach; k <= reach; k++)
            {
                var vertical = new List<Vector2Int>();
                var horizontal = new List<Vector2Int>();
                for (int t = -Mathf.CeilToInt(radius) - 1; t <= Mathf.CeilToInt(radius) + 1; t++)
                {
                    int vx = cx + k * block, vy = cy + t;
                    if (Inside(vx, vy)) { SetFuel(vx, vy, road); vertical.Add(new Vector2Int(vx, vy)); }
                    int hx = cx + t, hy = cy + k * block;
                    if (Inside(hx, hy)) { SetFuel(hx, hy, road); horizontal.Add(new Vector2Int(hx, hy)); }
                }
                if (vertical.Count > 0) roadLines.Add(vertical);
                if (horizontal.Count > 0) roadLines.Add(horizontal);
            }

            // 3) 헬기장 자리 — 숲 지도 헬기장 목표점 쪽 방향, 도시 가장자리 안쪽에 정사각 자리를 비운다(격자 도로도 걷는다).
            //    곧은 도로 · 하천이 지나면 각도를 조금씩 돌려 다른 자리를 찾는다. 판(10×5)이 가로든 세로든 들어가게 12×12.
            var reserved = new bool[cells.Length];
            var helipadAnchors = new List<Vector2>();
            const int lot = 12;
            foreach (Vector2 anchor in new[] { new Vector2(.23f, .68f), new Vector2(.52f, .27f), new Vector2(.77f, .44f) })
            {
                Vector2 direction = (new Vector2(Width * anchor.x, Height * anchor.y) - center).normalized;
                float baseAngle = Mathf.Atan2(direction.y, direction.x);
                bool placed = false;
                foreach (float offset in new[] { 0f, 8f, -8f, 16f, -16f, 24f, -24f, 32f, -32f, 40f, -40f })
                {
                    float angle = baseAngle + offset * Mathf.Deg2Rad;
                    Vector2 lotCenter = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (radius - lot * .75f);
                    var area = new RectInt(Mathf.RoundToInt(lotCenter.x) - lot / 2, Mathf.RoundToInt(lotCenter.y) - lot / 2, lot, lot);
                    bool free = true;
                    foreach (Vector2Int cell in area.allPositionsWithin)
                        if (!Inside(cell.x, cell.y) || cells[cell.y * Width + cell.x].isWater ||
                            straightRoad[cell.y * Width + cell.x] || reserved[cell.y * Width + cell.x]) { free = false; break; }
                    if (!free) continue;
                    foreach (Vector2Int cell in area.allPositionsWithin)
                    {
                        reserved[cell.y * Width + cell.x] = true;
                        if (yard != null) SetFuel(cell.x, cell.y, yard);
                    }
                    helipadAnchors.Add(area.center);
                    placed = true;
                    break;
                }
                // 자리가 없으면 옛 방식(도시 가장자리 바로 바깥 방향)으로 둔다 — 항공 기지 찾기가 가장 가까운 평지를 고른다.
                if (!placed) helipadAnchors.Add(center + direction * (radius + 6f));
            }

            // 4) 차고 자리 — 사분면마다 주택가 가운데(대각선)에 가장 가까운, 곧은 도로 · 하천 · 헬기장 자리가 안 걸친 블록을 공원으로 둔다.
            var garageTargets = new List<Vector2>();
            var parkBlocks = new HashSet<Vector2Int>();
            float garageRadius = (downtown + radius) * .5f;
            foreach (Vector2 direction in new[] { new Vector2(-1f, -1f), new Vector2(1f, -1f), new Vector2(-1f, 1f), new Vector2(1f, 1f) })
            {
                Vector2 target = center + direction.normalized * garageRadius;
                Vector2Int best = default;
                float bestDistance = float.PositiveInfinity;
                for (int j = -reach - 1; j <= reach; j++)
                    for (int i = -reach - 1; i <= reach; i++)
                    {
                        var blockRect = new RectInt(cx + i * block + 1, cy + j * block + 1, block - 1, block - 1);
                        float distance = Vector2.Distance(blockRect.center, target);
                        float fromCenter = Vector2.Distance(blockRect.center, center);
                        if (distance >= bestDistance || fromCenter <= downtown + block * .5f || fromCenter >= radius - block) continue;
                        // 같은 사분면이어야 한다(소방서 후보 찾기가 사분면마다 하나씩 본다).
                        if (Mathf.Sign(blockRect.center.x - center.x) != Mathf.Sign(direction.x) ||
                            Mathf.Sign(blockRect.center.y - center.y) != Mathf.Sign(direction.y)) continue;
                        bool free = true;
                        foreach (Vector2Int cell in blockRect.allPositionsWithin)
                            if (!Inside(cell.x, cell.y) || cells[cell.y * Width + cell.x].isWater ||
                                straightRoad[cell.y * Width + cell.x] || reserved[cell.y * Width + cell.x]) { free = false; break; }
                        if (!free) continue;
                        best = new Vector2Int(i, j);
                        bestDistance = distance;
                    }
                if (float.IsPositiveInfinity(bestDistance)) { garageTargets.Add(target); continue; }
                parkBlocks.Add(best);
                // 목표점은 공원 블록 왼쪽 가장자리 칸 — 가장 가까운 도로가 블록 왼쪽 세로 도로가 되고, 소방서 후보 찾기가 오른쪽(공원 안)을
                // 먼저 차고 자리로 고르므로 차고와 남쪽 입구가 공원 안에 들어선다(옆 블록 집에 입구가 막히지 않게).
                garageTargets.Add(new Vector2(cx + best.x * block + 1.5f, cy + best.y * block + 1 + (block - 1) * .5f));
            }

            // 5) 블록 채우기. 블록 (i, j)의 안쪽 칸은 x = cx + i·block + 1 … cx + (i+1)·block − 1.
            var buildings = new List<BuildingPlan>();
            var downtownPlans = new List<int>();
            int buildingSize = config.CityDowntownBuildingCells;
            for (int j = -reach - 1; j <= reach; j++)
            {
                for (int i = -reach - 1; i <= reach; i++)
                {
                    int x0 = cx + i * block + 1, y0 = cy + j * block + 1;
                    var blockCenter = new Vector2(x0 + (block - 1) * .5f, y0 + (block - 1) * .5f);
                    float blockDistance = Vector2.Distance(blockCenter, center);
                    if (blockDistance > radius + block) continue;

                    if (blockDistance <= downtown)
                    {
                        // 도심 — 큰 건물이 빽빽하다. 틈(한 칸)은 포장(도로와 같은 안 타는 땅).
                        for (int y = y0; y < y0 + block - 1; y++)
                            for (int x = x0; x < x0 + block - 1; x++)
                                if (Inside(x, y) && !cells[y * Width + x].isWater && !reserved[y * Width + x]) SetFuel(x, y, road);
                        for (int by = 0; by + buildingSize <= block - 1; by += buildingSize + 1)
                            for (int bx = 0; bx + buildingSize <= block - 1; bx += buildingSize + 1)
                            {
                                var footprint = new RectInt(x0 + bx, y0 + by, buildingSize, buildingSize);
                                if (!PlaceBuilding(footprint, NearHeadquarters(footprint, cx, cy))) continue;
                                BuildingHeight height = rng.NextDouble() < config.CityDowntownHighFraction
                                    ? BuildingHeight.High : BuildingHeight.Low;
                                downtownPlans.Add(buildings.Count);
                                buildings.Add(new BuildingPlan(footprint, height));
                            }
                        continue;
                    }

                    // 주택가 — 공원 블록(차고 자리 포함)은 마당 그대로. 아니면 2칸 간격 집 자리에 확률로 집.
                    var blockKey = new Vector2Int(i, j);
                    bool park = parkBlocks.Contains(blockKey) || rng.NextDouble() < config.CityParkBlockFraction;
                    if (park) continue;
                    for (int y = y0; y < y0 + block - 1; y += 2)
                        for (int x = x0; x < x0 + block - 1; x += 2)
                        {
                            if (rng.NextDouble() >= config.CityHouseChance) continue;
                            var footprint = new RectInt(x, y, 1, 1);
                            if (!PlaceBuilding(footprint, false)) continue;
                            BuildingHeight height = rng.NextDouble() < config.CityResidentialHighFraction
                                ? BuildingHeight.High : BuildingHeight.Low;
                            buildings.Add(new BuildingPlan(footprint, height));
                        }
                }
            }

            // 6) 초고층 — 도심 한가운데 반지름 안 도심 건물에서 몇 채(1단계에서는 불이 안 난다).
            var superCandidates = new List<int>();
            foreach (int index in downtownPlans)
                if (Vector2.Distance(buildings[index].Footprint.center, center) <= config.CitySuperTallRadiusCells)
                    superCandidates.Add(index);
            for (int n = 0; n < config.CitySuperTallCount && superCandidates.Count > 0; n++)
            {
                int pick = rng.Next(superCandidates.Count);
                int index = superCandidates[pick];
                superCandidates.RemoveAt(pick);
                buildings[index] = new BuildingPlan(buildings[index].Footprint, BuildingHeight.SuperTall);
            }

            // 7) 소화전 — 격자 도로를 따라 일정 간격(교차로 중복 제거 · 다리 위도 된다 · 헬기장 자리로 걷힌 칸은 건너뛴다).
            var hydrants = new List<Vector2Int>();
            var hydrantSet = new HashSet<Vector2Int>();
            int spacing = config.CityHydrantSpacingCells;
            foreach (List<Vector2Int> line in roadLines)
                for (int n = spacing / 2; n < line.Count; n += spacing)
                {
                    Vector2Int cell = line[n];
                    if (!IsRoad(cell.x, cell.y) || !hydrantSet.Add(cell)) continue;
                    hydrants.Add(cell);
                }

            // 8) 계획에 없는 건물 칸(연료 밴드 끝에서 드물게 뽑히는 칸) — 건물 목록과 지도가 어긋나지 않게 마당으로 바꾼다.
            var planned = new bool[cells.Length];
            foreach (BuildingPlan plan in buildings)
                foreach (Vector2Int cell in plan.Footprint.allPositionsWithin) planned[cell.y * Width + cell.x] = true;
            for (int i = 0; i < cells.Length; i++)
                if (building != null && yard != null && cells[i].fuel == building && !planned[i])
                {
                    cells[i].fuel = yard;
                    cells[i].fuelAmount = yard.FuelAmount;
                }

            return new CityLayout(1, center, downtown, radius, buildings, hydrants, garageTargets, helipadAnchors, 0, 0,
                null, null, null, null, null, null, null, default, null, hydrants.Count);

            bool PlaceBuilding(RectInt footprint, bool nearHeadquarters)
            {
                if (nearHeadquarters || building == null) return false;
                foreach (Vector2Int cell in footprint.allPositionsWithin)
                    if (!Inside(cell.x, cell.y) || cells[cell.y * Width + cell.x].isWater ||
                        straightRoad[cell.y * Width + cell.x] || reserved[cell.y * Width + cell.x]) return false;
                foreach (Vector2Int cell in footprint.allPositionsWithin)
                {
                    int index = cell.y * Width + cell.x;
                    cells[index].fuel = building;
                    cells[index].fuelAmount = building.FuelAmount;
                }
                return true;
            }
        }

        /// <summary>본부 표시(7×7)가 덮는 자리 — 지도 중심 둘레 체비쇼프 3칸에는 건물을 안 짓는다(본부 마당).</summary>
        private static bool NearHeadquarters(RectInt footprint, int cx, int cy)
        {
            foreach (Vector2Int cell in footprint.allPositionsWithin)
                if (Mathf.Max(Mathf.Abs(cell.x - cx), Mathf.Abs(cell.y - cy)) <= 3) return true;
            return false;
        }
    }
}
