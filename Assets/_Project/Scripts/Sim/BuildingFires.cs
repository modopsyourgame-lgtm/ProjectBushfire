using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>건물의 상태. 정수로 저장하므로 끝에만 더한다.</summary>
    public enum BuildingState { Intact = 0, Burning = 1, Collapsed = 2 }

    /// <summary>
    /// 건물 하나(도시 화재 1단계 · 2026-12-12). 층마다가 아니라 건물마다 세기 하나다. 칸 여러 개(도심 2×2 · 집 1×1)를 차지한다.
    /// </summary>
    public sealed class Building
    {
        public int Id { get; }
        public RectInt Footprint { get; }
        public BuildingHeight Height { get; }
        public BuildingState State { get; internal set; }

        /// <summary>불 세기 0~100. 탈 때만 0보다 크다.</summary>
        public float Intensity { get; internal set; }

        /// <summary>세기 100에 머문 게임분. 정해진 분을 채우면 무너진다.</summary>
        public float MinutesAtFull { get; internal set; }

        /// <summary>지금 속한 건물 화재 사건(-1 = 없음).</summary>
        public int Incident { get; internal set; } = -1;

        /// <summary>번짐 이웃(가장자리 틈 번짐 거리 안 건물 id · 오름차순).</summary>
        public int[] Neighbours { get; internal set; } = Array.Empty<int>();

        /// <summary>바로 둘레 칸(격자 인덱스) — 세기 80 이상일 때 초지 · 관목 착화 후보.</summary>
        public int[] EdgeCells { get; internal set; } = Array.Empty<int>();
        internal float LastLineDropSimTime = float.NegativeInfinity;

        /// <summary>
        /// 지금 타는 불이 무작위(첫 불 · 검사 · 실행기가 미리 넣은 불 포함)로 새 사건을 연 불인가 — 번져서 · 산불에서 붙은 불은 거짓.
        /// 동시 상한(<see cref="SimConfig.BuildingFireMaxBurning"/>)은 이것만 센다(2026-12-18 · 아무도 안 끄면 번짐이 상한을 채워 새 불이 멈추던 것).
        /// 저장하지 않는다 — 불러올 때 「사건의 첫 건물이고 산불 사건이 아님」으로 다시 구한다.
        /// </summary>
        public bool RandomOrigin { get; internal set; }

        public Vector2 Center => Footprint.center;
        public bool IsBurning => State == BuildingState.Burning;

        /// <summary>
        /// 고층 건물인가(2026-12-23 · 사람 결정) — 화면 높이 24m(<see cref="SimConfig.HighRiseMinMeters"/>) 이상 · 주차 타워 제외. 지도에서 다시 구한다(저장 안 함).
        /// 고층 불은 「소방력」(<see cref="SimConfig.HighRiseIntensityChangePerGameMinute"/>)으로만 변하고 항공기 물이 안 닿는다.
        /// </summary>
        public bool HighRise { get; private set; }

        /// <summary>건물 높이 어림(m · <see cref="BuildingTypes.EstimatedHeightMeters"/>) — 고층 판정과 불 층 상한.</summary>
        public float HeightMeters { get; private set; }

        /// <summary>직전 건물 틱에 이 고층 불이 받은 소방력(화면 「소방력 2/3」). 저장 안 함.</summary>
        public float FirePower { get; internal set; }

        /// <summary>이번 틱에 소방차 · 사다리차가 보탠 소방력(건물 틱이 쓰고 비운다).</summary>
        internal float PendingFirePower;

        /// <summary>이번 틱에 물 · 대원이 깎은 세기(건물 틱이 쓰고 비운다 · 화살표용).</summary>
        internal float PendingReduction;

        /// <summary>게임 1분에 변하는 세기(짧게 평균 · 2026-12-24) — 불 글씨 화살표용. 시뮬에 안 쓰고 저장 안 함.</summary>
        public float TrendPerGameMinute { get; internal set; }

        internal void SetHeight(float meters, float highRiseMin)
        {
            HeightMeters = meters;
            HighRise = !NoFire && meters >= highRiseMin - .01f;
        }

        /// <summary>이 건물에 있는 층 수(높이 ÷ 층 높이 · 최소 1).</summary>
        public int Floors(SimConfig config) => Mathf.Max(1, Mathf.FloorToInt(HeightMeters / config.BuildingFireFloorMeters + .01f));

        /// <summary>테스트 모드 더블클릭으로 난 불인가(2026-12-23 · 동시 상한 · 고층 4분 계산에 안 넣는다 · 저장한다).</summary>
        public bool TestFire { get; internal set; }

        /// <summary>
        /// 지금 타는 불 자리의 층(1부터 · 2026-12-20 사다리차). 일반 건물 불은 1층(불 자리 높이 1.5m — 지금과 같다),
        /// 고층 불은 5~10층(<see cref="SimConfig.HighRiseFireMinFloor"/> · 그 건물에 있는 층까지). 불이 붙을 때 정한다.
        /// </summary>
        public int FireFloor { get; internal set; } = 1;

        /// <summary>불 자리 높이(m) — 불 연출 · 물줄기 · 사다리가 겨누는 높이(2026-12-23부터 높이 제한 없음).</summary>
        public float FireHeightMeters(SimConfig config) => config.FireHeightOfFloor(FireFloor);

        /// <summary>
        /// 바닥 사각형 전부(맨 앞이 <see cref="Footprint"/>) — 큰 건물(생성기 v5 · 2026-12-18)은 OSM 외곽선을 사각형 몇 개로 나눈 것이고, 나머지 건물은 하나뿐이다.
        /// 거리 · 정차 자리 · 시야 · 번짐 이웃 · 둘레 칸은 전부 이 사각형들(외곽선 하나)로 잰다.
        /// </summary>
        public RectInt[] Parts { get; }

        /// <summary>모든 사각형을 감싸는 사각형.</summary>
        public RectInt Bounds { get; }

        /// <summary>여러 사각형으로 된 큰 건물인가.</summary>
        public bool IsMultiPart => Parts.Length > 1;

        /// <summary>한 칸에 두 채(생성기 v5) — 0 = 칸 전체 · 1 = 도로 쪽 절반 · 2 = 뒤쪽 절반(그리기 자리 · 같은 칸을 함께 쓴다).</summary>
        public byte Slot { get; }

        /// <summary>point에 가장 가까운 바닥 사각형.</summary>
        public RectInt NearestPart(Vector2 point)
        {
            if (Parts.Length == 1) return Footprint;
            RectInt best = Footprint;
            float bestD = float.MaxValue;
            foreach (RectInt r in Parts)
            {
                float d = FireGrid.TargetDistance(r, false, point);
                if (d < bestD) { bestD = d; best = r; }
            }
            return best;
        }

        /// <summary>바닥(외곽선)에서 point에 가장 가까운 점.</summary>
        public Vector2 NearestPoint(Vector2 point) => FireGrid.NearestPointOn(NearestPart(point), point);

        /// <summary>이 건물의 칸인가.</summary>
        public bool Covers(int x, int y)
        {
            foreach (RectInt r in Parts) if (x >= r.xMin && y >= r.yMin && x < r.xMax && y < r.yMax) return true;
            return false;
        }

        /// <summary>불이 붙을 수 있는 건물인가 — 멀쩡하고 주차 타워가 아니다. 고층은 사다리차를 가진 뒤에만 게임에서 붙는다(<see cref="BuildingFires.CanCatch"/>).</summary>
        public bool CanIgnite => State == BuildingState.Intact && !NoFire;

        /// <summary>불이 안 나는 건물(주차 타워 · 생성기 v7 · 2026-12-19 사람 지시 「초고층과 같은 취급」) — 길찾기 · 정차 · 시야에서는 다른 건물처럼 장애물. 저장하지 않는다(지도에서 다시 구한다).</summary>
        public bool NoFire { get; }

        internal Building(int id, RectInt footprint, BuildingHeight height, RectInt[] extraParts = null, byte slot = 0, bool noFire = false)
        {
            Id = id;
            NoFire = noFire;
            Footprint = footprint;
            Height = height;
            Slot = slot;
            if (extraParts == null || extraParts.Length == 0)
            {
                Parts = new[] { footprint };
                Bounds = footprint;
            }
            else
            {
                Parts = new RectInt[extraParts.Length + 1];
                Parts[0] = footprint;
                System.Array.Copy(extraParts, 0, Parts, 1, extraParts.Length);
                int x0 = footprint.xMin, y0 = footprint.yMin, x1 = footprint.xMax, y1 = footprint.yMax;
                foreach (RectInt r in extraParts) { x0 = Mathf.Min(x0, r.xMin); y0 = Mathf.Min(y0, r.yMin); x1 = Mathf.Max(x1, r.xMax); y1 = Mathf.Max(y1, r.yMax); }
                Bounds = new RectInt(x0, y0, x1 - x0, y1 - y0);
            }
        }
    }

    /// <summary>건물 화재 사건 — 처음 붙은 건물과 거기서 번진 건물들. 다 꺼지거나 무너지면 끝나고 정산한다.</summary>
    public sealed class BuildingIncident
    {
        public int Id { get; internal set; }
        public int Origin { get; internal set; }
        public string AreaName { get; internal set; }
        public bool FromWildfire { get; internal set; }
        public float StartedGameMinute { get; internal set; }
        public List<int> Buildings { get; } = new();
        internal readonly HashSet<int> ExtinguishedIds = new();
        internal readonly HashSet<int> CollapsedIds = new();

        /// <summary>이 사건에서 꺼진 건물 수(서로 다른 건물 — 같은 건물이 다시 붙었다 꺼져도 한 채, 뒤에 무너졌으면 무너진 쪽).</summary>
        public int Extinguished => ExtinguishedIds.Count;

        /// <summary>이 사건에서 무너진 건물 수.</summary>
        public int Collapsed => CollapsedIds.Count;

        /// <summary>꺼진 건물 id(정산이 초고층 보상을 셀 때 읽는다).</summary>
        public IReadOnlyCollection<int> ExtinguishedBuildingIds => ExtinguishedIds;

        /// <summary>끝났을 때 센다 — 사건 건물 옆(번짐 거리 안)에 있었는데 끝까지 불이 안 붙은 건물 수(초고층 · 이미 무너진 건물 제외).</summary>
        public int Protected { get; internal set; }

        public bool Finished { get; internal set; }
        public Vector2Int OriginCell { get; internal set; }
    }

    /// <summary>
    /// 건물 화재(도시 화재 1단계 · 2026-12-12). 시뮬 레이어 — 유니티 렌더링을 모른다. 격자에 붙어(<see cref="FireGrid.Buildings"/>)
    /// 소방차 · 항공기 · 산불 착화가 같은 객체를 본다. 벤치 · 기존 검사는 붙이지 않아(null) 옛 규칙과 비트까지 같다.
    ///
    /// 규칙(값은 전부 임시 · <see cref="SimConfig"/> City 절):
    ///   불 세기 0~100 · 탈 때 게임분당 +2 · 세기 100에서 30게임분 버티면 무너짐(손실 · 다시 안 탄다)
    ///   번짐 — 가장자리 틈 3칸 안 이웃 건물에, 세기가 높을수록 · 바람 아래쪽일수록 잘 붙는다
    ///   무작위 발화 — 낮은 · 고층 건물, 사계절, 평균 90게임분에 한 번, 동시 사건 수 상한은 연차로(1년 차 2 · 해마다 +1 · 최대 5)
    ///   산불 칸이 건물에 닿으면(격자 착화) 건물에 붙는다 · 세기 80 이상이면 바로 옆 초지 · 관목 칸에 불을 놓을 수 있다(부른 쪽이 정함)
    ///   소방차 살수 −6/게임분(훈련 · 업그레이드 배수, 24m 미만 높이 등급 High 절반) · 항공 투하 한 번 −25 · 0이 되면 꺼진다
    ///   고층(24m 이상) 건물 — 쏘는 차의 「소방력」(소방차 1 · 사다리차 3)만 본다: 0 자람 · 1 절반 · 2 유지 · 3+ 줄어듦 · 항공 물 무효(2026-12-23)
    /// 난수는 산불과 다른 흐름(<see cref="CheckpointRandom"/>) — 같은 시드면 같은 결과다.
    /// </summary>
    public sealed partial class BuildingFires
    {
        private readonly FireGrid grid;
        private readonly SimConfig config;
        private readonly List<Building> buildings = new();
        private readonly int[] buildingAt;
        // 한 칸 두 채(생성기 v5)의 둘째(뒤쪽 절반) 건물 — 없으면 null(옛 도시 · 숲 지도는 안 만든다).
        private int[] secondAt;
        private readonly List<int> burning = new();
        private readonly Dictionary<int, BuildingIncident> active = new();
        private readonly Vector2Int headquarters;
        private readonly CityLayout city;
        private CheckpointRandom rng;
        /// <summary>대원 부상 주사위 — 불 흐름과 따로(2026-12-23 · 도시 쪽 새 난수 흐름).</summary>
        private CheckpointRandom crewRng;

        /// <summary>대원 부상 주사위 한 번.</summary>
        public bool CrewRoll(float chance) => crewRng.NextDouble() < chance;
        private int nextIncidentId = 1;
        private int wildfireIncident = -1;
        private float pendingFirstFireMinutes = -1f;

        // 불 빈도(2026-12-17) — 다음 무작위 발화 시각(달력과 무관한 게임분 · −1 = 아직 안 정함) · 직전 발화들의 블록 번호 · 건물별 블록 번호.
        private float nextRandomDueMinutes = -1f;
        private readonly List<int> recentBlocks = new();
        private readonly List<float> recentIgnitionMinutes = new();   // 직전 무작위 발화 시각(게임분 · 분당 상한 건수까지)
        private int[] blockOfBuilding = Array.Empty<int>();

        public IReadOnlyList<Building> All => buildings;
        public int BurningCount => burning.Count;

        /// <summary>무작위로 새로 나서 아직 타는 건물 수(동시 상한이 세는 것 · 번진 불 제외).</summary>
        public int RandomBurningCount
        {
            get
            {
                int count = 0, high = 0;
                foreach (int id in burning)
                    if (buildings[id].RandomOrigin) { if (buildings[id].HighRise) high++; else count++; }
                return count + Mathf.Max(0, high - 1);   // 고층 불 한 건만 상한과 별도 자리 · 둘째부터는 센다
            }
        }
        private bool RandomHighRiseBurning()
        {
            foreach (int id in burning) if (buildings[id].RandomOrigin && buildings[id].HighRise) return true;
            return false;
        }

        public int ActiveIncidentCount => active.Count;
        public IEnumerable<BuildingIncident> ActiveIncidents => active.Values;

        /// <summary>달력과 무관하게 흐른 게임분(사건 시작 시각 · 첫 불 예약에 쓴다).</summary>
        public float ElapsedGameMinutes { get; private set; }

        /// <summary>새 게임 첫 불이 아직 예약 중인가(게임 2분 전).</summary>
        public bool FirstFirePending => pendingFirstFireMinutes >= 0f;

        /// <summary>지금까지 붙은 · 끈 · 무너진 건물(새 게임부터 누적 — 검사 · 상황 상자용).</summary>
        public int TotalIgnited { get; private set; }
        public int TotalExtinguished { get; private set; }
        public int TotalCollapsed { get; private set; }
        public int RandomIgnitions { get; private set; }
        public int SpreadIgnitions { get; private set; }

        /// <summary>다음 무작위 발화 예정 시각(게임분 · 검사용).</summary>
        public float NextRandomDueMinutes => nextRandomDueMinutes;
        public int WildfireIgnitions { get; private set; }
        public int VegetationIgnitions { get; private set; }

        /// <summary>건물이 옆 초지 · 관목에 불을 놓으려 한다. 부른 쪽(세션)이 계절 · 산불 단계를 보고 정한다. 붙였으면 참.</summary>
        public Func<Vector2Int, bool> IgniteVegetation;

        /// <summary>새 사건이 났다(알림).</summary>
        public event Action<BuildingIncident> IncidentStarted;

        /// <summary>사건이 끝났다 — 모두 꺼지거나 무너졌다(정산).</summary>
        public event Action<BuildingIncident> IncidentFinished;

        private BuildingFires(FireGrid grid, SimConfig config, Vector2Int headquarters, int seed)
        {
            this.grid = grid;
            this.config = config;
            this.headquarters = headquarters;
            city = grid.City;
            rng = new CheckpointRandom(seed);
            crewRng = new CheckpointRandom(seed ^ 0x5C3E11);
            buildingAt = new int[grid.Width * grid.Height];
            Array.Fill(buildingAt, -1);
        }

        /// <summary>
        /// 격자의 건물로 만든다. 도시 지도면 <see cref="CityLayout.Buildings"/>, 숲 지도(옛 저장)면 건물 연료 칸 하나하나를 낮은 집으로 본다.
        /// </summary>
        public static BuildingFires Create(FireGrid grid, SimConfig config, Vector2Int headquarters, int seed)
        {
            var fires = new BuildingFires(grid, config, headquarters, seed);
            if (grid.City != null)
            {
                foreach (BuildingPlan plan in grid.City.Buildings)
                {
                    fires.Add(plan.Footprint, plan.Height, plan.Parts, plan.Slot, plan.Type == BuildingType.ParkingTower);
                    fires.buildings[^1].SetHeight(BuildingTypes.EstimatedHeightMeters(plan, grid.City, config), config.HighRiseMinMeters);
                }
            }
            else if (config.BuildingFuel != null)
            {
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                        if (grid.GetCell(x, y).fuel == config.BuildingFuel)
                            fires.Add(new RectInt(x, y, 1, 1), BuildingHeight.Low);
            }
            fires.LinkNeighbours();
            fires.LabelBlocks();
            return fires;
        }

        /// <summary>
        /// 건물마다 「블록」 번호를 붙인다 — 도로로 둘러싸인 구역(도로가 아닌 칸의 4방향 연결 덩어리). 무작위 발화가 같은 블록에
        /// 연달아 몰리지 않게 고르는 데만 쓴다(시뮬 상태가 아니라 지도에서 다시 구하는 값). 숲 지도(옛 저장)는 도로가 드물어 거의 한 덩어리 —
        /// 그러면 「다른 블록」 규칙이 걸리지 않고 옛 뽑기와 같다.
        /// </summary>
        private void LabelBlocks()
        {
            blockOfBuilding = new int[buildings.Count];
            if (buildings.Count == 0) return;
            int width = grid.Width, height = grid.Height;
            var label = new int[width * height];
            var stack = new Stack<int>();
            int next = 1;
            for (int start = 0; start < label.Length; start++)
            {
                if (label[start] != 0 || grid.IsRoad(start % width, start / width)) continue;
                label[start] = next;
                stack.Push(start);
                while (stack.Count > 0)
                {
                    int at = stack.Pop();
                    int x = at % width, y = at / width;
                    TryLabel(x + 1, y); TryLabel(x - 1, y); TryLabel(x, y + 1); TryLabel(x, y - 1);
                }
                next++;
            }
            for (int i = 0; i < buildings.Count; i++)
            {
                RectInt f = buildings[i].Footprint;
                blockOfBuilding[i] = label[f.yMin * width + f.xMin];
            }

            void TryLabel(int x, int y)
            {
                if (x < 0 || y < 0 || x >= width || y >= height) return;
                int index = y * width + x;
                if (label[index] != 0 || grid.IsRoad(x, y)) return;
                label[index] = next;
                stack.Push(index);
            }
        }

        /// <summary>이 건물이 속한 블록 번호(검사용 · 0 = 도로 위 같은 이상한 자리).</summary>
        public int BlockOf(int buildingId) => buildingId >= 0 && buildingId < blockOfBuilding.Length ? blockOfBuilding[buildingId] : 0;

        /// <summary>직전 무작위 발화들의 블록 번호(오래된 것부터 · 검사용).</summary>
        public IReadOnlyList<int> RecentBlocks => recentBlocks;

        private void NoteRandomIgnitionBlock(Building building)
        {
            recentBlocks.Add(blockOfBuilding[building.Id]);
            while (recentBlocks.Count > Mathf.Max(config.BuildingFireAvoidRecentBlocks, 0)) recentBlocks.RemoveAt(0);
        }

        private void Add(RectInt footprint, BuildingHeight height, RectInt[] extraParts = null, byte slot = 0, bool noFire = false)
        {
            var building = new Building(buildings.Count, footprint, height, extraParts, slot, noFire);
            foreach (RectInt part in building.Parts)
                foreach (Vector2Int cell in part.allPositionsWithin)
                {
                    if (!grid.InBounds(cell.x, cell.y)) continue;
                    int i = cell.y * grid.Width + cell.x;
                    if (buildingAt[i] < 0) buildingAt[i] = building.Id;
                    else
                    {
                        // 한 칸 두 채 — 먼저 놓인 건물(도로 쪽 절반)이 그 칸의 주인, 둘째는 따로 든다.
                        secondAt ??= Fill(new int[buildingAt.Length]);
                        secondAt[i] = building.Id;
                    }
                }
            buildings.Add(building);

            static int[] Fill(int[] a) { Array.Fill(a, -1); return a; }
        }

        /// <summary>이 칸의 둘째 건물(한 칸 두 채의 뒤쪽 절반 · 없으면 null).</summary>
        public Building SecondAtCell(int x, int y) =>
            secondAt != null && grid.InBounds(x, y) && secondAt[y * grid.Width + x] is int id and >= 0 ? buildings[id] : null;

        /// <summary>칸의 건물 중 point에 가까운 쪽(한 칸 두 채면 그리기 절반 기준 · 아니면 그 칸의 건물).</summary>
        public Building AtPoint(Vector2 point)
        {
            int x = Mathf.FloorToInt(point.x), y = Mathf.FloorToInt(point.y);
            Building first = AtCell(x, y);
            Building second = SecondAtCell(x, y);
            if (first == null || second == null) return first;
            Vector2 facing = Vector2.zero;
            if (city != null && first.Id < city.Buildings.Count) facing = city.Buildings[first.Id].Facing;
            float along = Vector2.Dot(point - new Vector2(x + .5f, y + .5f), facing);
            return along >= 0f ? first : second;   // 도로 쪽(정면 방향) 절반 = 첫째
        }

        /// <summary>번짐 이웃(가장자리 틈 range칸 안)과 둘레 칸(초지 · 관목 착화 후보)을 한 번 구해 둔다.</summary>
        private void LinkNeighbours()
        {
            int range = Mathf.Max(0, config.BuildingSpreadRangeCells);
            var found = new List<int>();
            var seen = new HashSet<int>();
            var edge = new List<int>();
            var edgeSeen = new HashSet<int>();
            foreach (Building building in buildings)
            {
                found.Clear();
                seen.Clear();
                foreach (RectInt f in building.Parts)
                    for (int y = f.yMin - range; y < f.yMax + range; y++)
                        for (int x = f.xMin - range; x < f.xMax + range; x++)
                        {
                            if (!grid.InBounds(x, y)) continue;
                            int index = y * grid.Width + x;
                            Consider(buildingAt[index]);
                            if (secondAt != null) Consider(secondAt[index]);
                        }
                found.Sort();
                building.Neighbours = found.ToArray();

                edge.Clear();
                edgeSeen.Clear();
                foreach (RectInt f in building.Parts)
                    for (int y = f.yMin - 1; y <= f.yMax; y++)
                        for (int x = f.xMin - 1; x <= f.xMax; x++)
                        {
                            if (!grid.InBounds(x, y) || building.Covers(x, y)) continue;
                            int index = y * grid.Width + x;
                            if (edgeSeen.Add(index)) edge.Add(index);
                        }
                building.EdgeCells = edge.ToArray();

                void Consider(int other)
                {
                    if (other < 0 || other == building.Id || !seen.Add(other)) return;
                    found.Add(other);
                }
            }
        }

        // ── 질의 ──────────────────────────────────────────────────

        public bool OwnsCell(int index) => index >= 0 && index < buildingAt.Length && buildingAt[index] >= 0;

        public Building AtCell(int x, int y) =>
            grid.InBounds(x, y) && buildingAt[y * grid.Width + x] is int id and >= 0 ? buildings[id] : null;

        public bool IsBurningCell(int index) => OwnsCell(index) && (buildings[buildingAt[index]].IsBurning || Second(index) is { IsBurning: true });

        private Building Second(int index) => secondAt != null && secondAt[index] >= 0 ? buildings[secondAt[index]] : null;

        public bool IsCollapsedCell(int index) => OwnsCell(index) && buildings[buildingAt[index]].State == BuildingState.Collapsed;

        /// <summary>칸이 속한 건물의 세기(탈 때만 · 아니면 0).</summary>
        public float IntensityAtCell(int index) =>
            !OwnsCell(index) ? 0f : Mathf.Max(buildings[buildingAt[index]] is { IsBurning: true } b ? b.Intensity : 0f, Second(index) is { IsBurning: true } s ? s.Intensity : 0f);

        /// <summary>
        /// 화면용 — 건물 세기(0~100)를 산불 화선 강도(kW/m) 눈금으로 옮긴다. 불꽃 · 연기 크기를 산불과 같은 그리기로 키운다(렌더 전용).
        /// 세기 100 = 극한 문턱의 1.5배.
        /// </summary>
        public float FireEquivalentAt(int index)
        {
            float intensity = IntensityAtCell(index);
            return intensity > 0f ? intensity * .01f * config.GradeThresholdExtreme * 1.5f : 0f;
        }

        /// <summary>점에서 건물 바닥 사각형까지의 거리(칸).</summary>
        public static float DistanceTo(Building building, Vector2 point)
        {
            if (building.IsMultiPart) return FireGrid.TargetDistance(building.NearestPart(point), false, point);
            RectInt f = building.Footprint;
            float dx = Mathf.Max(f.xMin - point.x, 0f, point.x - f.xMax);
            float dy = Mathf.Max(f.yMin - point.y, 0f, point.y - f.yMax);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// 소방차가 맡을 건물 — 담당 구역(배치 지점에서 zoneRadius칸) 안에서 지금 타는 건물 중 소방차에 가장 가까운 것.
        /// aim은 그 건물 칸 중 소방차에 가장 가까운 칸이다.
        /// </summary>
        public bool TryFindForTruck(Vector2 position, Vector2 anchor, float zoneRadius, out Building target, out Vector2Int aim)
        {
            target = null;
            aim = default;
            float best = float.PositiveInfinity;
            foreach (int id in burning)
            {
                Building b = buildings[id];
                if (DistanceTo(b, anchor) > zoneRadius) continue;
                float d = DistanceTo(b, position);
                if (d >= best) continue;
                best = d;
                target = b;
            }
            if (target == null) return false;
            RectInt f = target.NearestPart(position);
            aim = new Vector2Int(Mathf.Clamp(Mathf.FloorToInt(position.x), f.xMin, f.xMax - 1),
                                 Mathf.Clamp(Mathf.FloorToInt(position.y), f.yMin, f.yMax - 1));
            return true;
        }

        /// <summary>항공기 물이 듣는 불(고층 제외) 중 from에서 가장 가까운 건물 — 반경(칸) 안. 없으면 null.</summary>
        public Building NearestForAircraft(Vector2 from, float radiusCells)
        {
            Building found = null;
            float best = radiusCells;
            foreach (int id in burning)
            {
                Building b = buildings[id];
                if (!AerialReaches(b)) continue;
                float d = DistanceTo(b, from);
                if (d > best || found != null && d >= best) continue;
                best = d;
                found = b;
            }
            return found;
        }

        // ── 진압 ──────────────────────────────────────────────────

        /// <summary>
        /// 소방차 살수 한 틱(고층이 아닌 건물) — reduction은 배수가 다 곱해진 세기 감소(24m 미만 높이 등급 High의 절반은 여기서). 0이 되면 꺼진다.
        /// 고층 건물은 이 길로 안 줄고 <see cref="AddFirePower"/>로 보탠 소방력이 건물 틱에서 정한다.
        /// </summary>
        public void ApplyTruckSpray(Building building, float reduction)
        {
            if (building == null || !building.IsBurning || building.HighRise || reduction <= 0f) return;
            if (building.Height != BuildingHeight.Low) reduction *= config.MidRiseSuppressionFactor;
            Reduce(building, reduction);
        }

        /// <summary>이번 틱에 고층 불에 물을 뿌린 차의 소방력(일반 1 · 사다리차 3) — 다음 건물 틱이 더한 값으로 세기를 바꾼다.</summary>
        public void AddFirePower(Building building, float power)
        {
            if (building == null || !building.IsBurning || !building.HighRise) return;
            building.PendingFirePower += Mathf.Max(0f, power);
        }

        /// <summary>항공기 물이 이 불에 닿나 — 고층 건물 불에는 효과가 없다(2026-12-23 사람 결정 「지금처럼」).</summary>
        private static bool AerialReaches(Building b) => !b.HighRise;

        /// <summary>헬기 물 투하 — 반경과 닿은 타는 건물마다 한 번 reduction만큼(경헬기 25 · 중형 50). 맞은 건물 수를 돌려준다(0이면 항공기가 다시 겨눈다).</summary>
        public int ApplyAerialDrop(Vector2 center, float radiusCells, float reduction)
        {
            int hits = 0;
            for (int n = burning.Count - 1; n >= 0; n--)
            {
                Building b = buildings[burning[n]];
                if (DistanceTo(b, center) > radiusCells) continue;
                if (!AerialReaches(b)) continue;   // 고층 불은 소방차 · 사다리차만
                hits++;
                Reduce(b, reduction);
            }
            return hits;
        }

        /// <summary>고정익 선 투하의 한 칸 — 그 칸의 타는 건물에 한 번 −25. 한 번의 투하가 같은 건물을 여러 칸 지나도 한 번만(1.5시뮬초 안 중복 무시).</summary>
        public bool ApplyLineDropCell(int index, float simTime)
        {
            if (!OwnsCell(index)) return false;
            bool hit = LineDrop(buildings[buildingAt[index]], simTime);
            if (Second(index) is Building second) hit |= LineDrop(second, simTime);
            return hit;
        }

        private bool LineDrop(Building b, float simTime)
        {
            if (!b.IsBurning || !AerialReaches(b) || simTime - b.LastLineDropSimTime < 1.5f) return false;
            b.LastLineDropSimTime = simTime;
            Reduce(b, config.AerialBuildingDropReduction);
            return true;
        }

        /// <summary>
        /// 화살표용 변화 속도 — 세기 값이 아니라 원인(자람 · 소방력 · 물)의 합이라 100에서 눌려 있어도 「▲」가 맞다.
        /// </summary>
        private void NoteTrend(Building b, float change, float minutes)
        {
            if (minutes <= 0f) return;
            float blend = 1f - Mathf.Exp(-minutes / config.BuildingTrendSmoothGameMinutes);
            b.TrendPerGameMinute = Mathf.Lerp(b.TrendPerGameMinute, change / minutes, blend);
        }

        private void Reduce(Building building, float amount)
        {
            building.PendingReduction += amount;
            building.Intensity -= amount;
            if (building.Intensity <= 0f) Extinguish(building);
        }

        // ── 착화 ──────────────────────────────────────────────────

        /// <summary>
        /// 산불 칸이 건물에 닿았다(격자 착화 · 비화 착지). 건물 칸이면 참을 돌려 격자가 그 칸을 직접 태우지 않게 한다 —
        /// 붙을 수 있는 건물이면 산불 사건에 넣어 붙인다(초고층 · 무너진 · 이미 타는 건물은 그대로).
        /// </summary>
        public bool IgniteFromWildfire(int index)
        {
            if (!OwnsCell(index)) return false;
            WildfireIgnite(buildings[buildingAt[index]]);
            if (Second(index) is Building second) WildfireIgnite(second);
            return true;
        }

        private void WildfireIgnite(Building b)
        {
            if (!CanCatch(b)) return;
            if (wildfireIncident < 0 || !active.ContainsKey(wildfireIncident))
                wildfireIncident = OpenIncident(b, fromWildfire: true).Id;
            Ignite(b, active[wildfireIncident], randomOrigin: false);
            WildfireIgnitions++;
        }

        /// <summary>검사 · 실행기용 — 이 건물에 새 사건으로 불을 붙인다. 붙였으면 참.</summary>
        public bool IgniteForTest(Building building)
        {
            if (building == null || !building.CanIgnite) return false;
            Ignite(building, OpenIncident(building, fromWildfire: false), randomOrigin: true);   // 검사용은 사다리차 · 상한을 안 본다
            return true;
        }

        /// <summary>
        /// 검사 · 실행기용 — 이 건물의 <paramref name="floor"/>층에 새 사건으로 불을 붙인다(고층도 · 사다리차 없이도 — 게임의 고층 불은
        /// <see cref="Tick"/>의 무작위 발화 · 번짐 · 산불이 사다리차를 가진 뒤에만 낸다). 못 타는 건물(주차 타워 · 무너진 · 타는 중)은 거짓.
        /// </summary>
        public bool IgniteForTest(Building building, int floor)
        {
            if (building == null || building.State != BuildingState.Intact || building.NoFire) return false;
            IgniteAt(building, OpenIncident(building, fromWildfire: false), randomOrigin: true, floor);
            return true;
        }

        /// <summary>
        /// 테스트 모드(2026-12-23) — 건물을 왼쪽 더블클릭해 불을 낸다. 사다리차 보유 · 최소 간격 · 동시 상한을 안 본다. 세기 30 ·
        /// 고층이면 <paramref name="floorRoll"/>(0~1)로 5~10층(있는 층까지). 타는 중 · 무너진 · 주차 타워는 거짓(아무 일 없음).
        /// </summary>
        public bool IgniteTestMode(Building building, float floorRoll)
        {
            if (building == null || !building.CanIgnite) return false;
            int floor = 1;
            if (building.HighRise)
            {
                int floors = building.Floors(config);
                int lo = Mathf.Min(config.HighRiseFireMinFloor, floors), hi = Mathf.Max(lo, Mathf.Min(config.HighRiseFireMaxFloor, floors));
                floor = lo + Mathf.Clamp(Mathf.FloorToInt(floorRoll * (hi - lo + 1)), 0, hi - lo);
            }
            building.TestFire = true;
            IgniteAt(building, OpenIncident(building, fromWildfire: false), randomOrigin: false, floor);
            building.Intensity = config.TestFireIntensity;
            return true;
        }

        /// <summary>검사 · 실행기용 — 타는 건물의 세기를 정한다(0 이하면 끈다).</summary>
        public void SetIntensityForTest(Building building, float intensity)
        {
            if (building == null || !building.IsBurning) return;
            building.Intensity = Mathf.Min(100f, intensity);
            if (building.Intensity <= 0f) Extinguish(building);
        }

        private BuildingIncident OpenIncident(Building origin, bool fromWildfire)
        {
            var incident = new BuildingIncident
            {
                Id = nextIncidentId++,
                Origin = origin.Id,
                FromWildfire = fromWildfire,
                StartedGameMinute = ElapsedGameMinutes,
                OriginCell = Vector2Int.FloorToInt(origin.Center),
                AreaName = AreaNameOf(origin),
            };
            active.Add(incident.Id, incident);
            IncidentStarted?.Invoke(incident);
            return incident;
        }

        private string AreaNameOf(Building building)
        {
            if (city == null) return "마을";
            Vector2 c = building.Center;
            return CityLayout.ZoneName(city.ZoneAt(Mathf.FloorToInt(c.x), Mathf.FloorToInt(c.y)));
        }

        private void Ignite(Building building, BuildingIncident incident, bool randomOrigin) => IgniteAt(building, incident, randomOrigin, 1);

        /// <summary>불을 붙인다 — <paramref name="floor"/>층에(1 = 옛 규칙 · 무작위 고층 불만 5~10층).</summary>
        private void IgniteAt(Building building, BuildingIncident incident, bool randomOrigin, int floor)
        {
            building.RandomOrigin = randomOrigin;
            building.FireFloor = Mathf.Max(1, floor);
            building.State = BuildingState.Burning;
            building.Intensity = Mathf.Max(building.Intensity, config.BuildingFireStartIntensity);
            building.MinutesAtFull = 0f;
            building.PendingReduction = 0f;
            building.TrendPerGameMinute = config.BuildingFireGrowthPerGameMinute;
            building.Incident = incident.Id;
            // 테스트 불(과 그 번짐)은 「고층 불 4분」 계산에 안 넣는다.
            if (building.HighRise && !building.TestFire && !buildings[incident.Origin].TestFire) lastHighRiseMinutes = ElapsedGameMinutes;
            incident.Buildings.Add(building.Id);
            InsertSorted(burning, building.Id);
            TotalIgnited++;
        }

        private void Extinguish(Building building)
        {
            building.FirePower = building.PendingFirePower = 0f;
            building.TestFire = false;
            building.Intensity = 0f;
            building.MinutesAtFull = 0f;
            building.State = BuildingState.Intact;   // 다시 탈 수 있다(무너지지 않았다)
            burning.Remove(building.Id);
            TotalExtinguished++;
            if (active.TryGetValue(building.Incident, out BuildingIncident incident)) incident.ExtinguishedIds.Add(building.Id);
            CloseIfDone(building.Incident);
            building.Incident = -1;
        }

        private void Collapse(Building building)
        {
            building.FirePower = building.PendingFirePower = 0f;
            building.TestFire = false;
            building.Intensity = 0f;
            building.State = BuildingState.Collapsed;
            burning.Remove(building.Id);
            TotalCollapsed++;
            if (active.TryGetValue(building.Incident, out BuildingIncident incident))
            {
                incident.CollapsedIds.Add(building.Id);
                incident.ExtinguishedIds.Remove(building.Id);
            }
            CloseIfDone(building.Incident);
            building.Incident = -1;
        }

        private void CloseIfDone(int id)
        {
            if (!active.TryGetValue(id, out BuildingIncident incident)) return;
            foreach (int b in incident.Buildings)
                if (buildings[b].IsBurning && buildings[b].Incident == id) return;

            var exposed = new HashSet<int>();
            var involved = new HashSet<int>(incident.Buildings);
            foreach (int b in incident.Buildings)
                foreach (int n in buildings[b].Neighbours)
                    if (!involved.Contains(n) && CanCatch(buildings[n])) exposed.Add(n);
            incident.Protected = exposed.Count;
            incident.Finished = true;
            active.Remove(id);
            if (wildfireIncident == id) wildfireIncident = -1;
            IncidentFinished?.Invoke(incident);
        }

        // ── 한 틱 ─────────────────────────────────────────────────

        /// <summary>새 게임 첫 불을 예약한다(본부에서 정해진 거리 안 낮은 건물 · 게임 2분).</summary>
        public void ScheduleFirstFire(float gameMinutes) => pendingFirstFireMinutes = gameMinutes;

        /// <summary>
        /// 새 건물 불(무작위 발화)을 내나 — 기본 켬. 끄는 곳은 확인용 실행기 ⑥ 「도시 둘러보기」뿐이다(2026-12-14 · 저장하지 않는다 —
        /// 그 저장을 이어 하면 다시 켜진다). 이미 타는 불 · 번짐은 그대로.
        /// </summary>
        public bool RandomFiresEnabled { get; set; } = true;

        /// <summary>
        /// 고층 건물에 불이 나나(2026-12-23 · 사다리차를 1대 이상 가진 뒤). 세션이 매 틱 맞춘다 — 저장하지 않는다(레벨에서 다시 선다).
        /// 거짓이면 고층 건물은 새로 안 붙고 번지지도 않으며 무작위 발화가 난수를 하나도 더 안 뽑는다.
        /// </summary>
        public bool HighRiseFiresEnabled { get; set; }

        /// <summary>이 건물에 지금 게임 규칙으로 불이 붙을 수 있나(번짐 · 산불 · 지킨 이웃 세기).</summary>
        public bool CanCatch(Building b) => b.CanIgnite && (!b.HighRise || HighRiseFiresEnabled);

        /// <summary>무작위로 난 고층 불 누계(검사 · 실행기용 · 저장하지 않는다).</summary>
        public int HighRiseIgnitions { get; private set; }

        /// <summary>마지막 고층 불이 난 시각(게임분 · −1 = 사다리차가 없음). 「4분 동안 없었으면 다음 새 불은 고층」의 자. 저장한다(형식 12).</summary>
        private float lastHighRiseMinutes = -1f;

        /// <summary>
        /// 시뮬 한 틱. year는 동시 사건 상한을 정한다. 무작위 발화는 사계절이다. 순서: 첫 불 → 무작위 발화 → 타는 건물(세기 · 번짐 ·
        /// 옆 초지 착화 · 무너짐). 건물 id 순서로 돌아 같은 시드면 같은 결과다.
        /// </summary>
        public void Tick(float dt, int year, Vector2 windDirection, bool summer = true)
        {
            float minutes = dt * config.FireTimeScale / 60f;
            if (minutes <= 0f) return;
            ElapsedGameMinutes += minutes;
            if (!HighRiseFiresEnabled) lastHighRiseMinutes = -1f;
            else if (lastHighRiseMinutes < 0f) lastHighRiseMinutes = ElapsedGameMinutes;   // 사다리차를 산 때부터 센다

            if (pendingFirstFireMinutes >= 0f && ElapsedGameMinutes >= pendingFirstFireMinutes)
            {
                pendingFirstFireMinutes = -1f;
                Building first = PickFirstFire();
                if (first != null)
                {
                    Ignite(first, OpenIncident(first, fromWildfire: false), randomOrigin: true);
                    RandomIgnitions++;
                    NoteRandomIgnitionBlock(first);
                    NoteRandomIgnitionTime();
                }
            }

            // 무작위 발화(2026-12-17 · 「쉴 새 없이」) — 평균 간격(여름 20초 · 겨울 40초, 1배속 실제 초)에 맞춘 다음 시각까지 기다렸다가 낸다.
            // 무작위로 새로 나서 아직 타는 건물이 상한이면(번진 불은 안 센다 — 2026-12-18) 시각이 지나도 보류했다가 자리가 나면 바로 낸다. 시각은 지난 발화에서 새로 뽑는다(보류한 시간은 안 갚는다).
            if (RandomFiresEnabled)
            {
                if (nextRandomDueMinutes < 0f) nextRandomDueMinutes = ElapsedGameMinutes + DrawRandomInterval(summer);
                // 예정 시각이 지났고 · 동시 상한에 안 걸렸고 · 직전 발화와 최소 간격 · 분당 상한을 지킬 때만 낸다. 어느 하나에 막혀 보류됐다가 풀려도
                // 한 번에 한 건이고 이 간격이 그대로 적용된다(2026-12-17 · 몰림 방지).
                if (ElapsedGameMinutes >= nextRandomDueMinutes && RandomIgnitionAllowedNow())
                {
                    bool room = RandomBurningCount < config.BuildingFireMaxBurning;
                    // 사다리차를 가진 뒤 4분(1배속) 동안 고층 불이 없었으면 이번 새 불은 고층 — 고층은 동시 상한과 별도 자리라 상한이 차 있어도 낸다.
                    bool overdue = HighRiseFiresEnabled &&
                                   ElapsedGameMinutes - lastHighRiseMinutes >= RealSecondsToGameMinutes(config.HighRiseFireMaxGapSeconds);
                    if (room || (overdue && !RandomHighRiseBurning()))   // 상한을 넘는 별도 자리는 하나뿐
                    {
                        int floor = 1;
                        Building pick = PickHighRise(overdue, ref floor) ?? (room ? PickRandomBuilding() : null);
                        if (pick != null)
                        {
                            IgniteAt(pick, OpenIncident(pick, fromWildfire: false), randomOrigin: true, floor);
                            if (pick.HighRise) HighRiseIgnitions++;
                            RandomIgnitions++;
                            NoteRandomIgnitionBlock(pick);
                            NoteRandomIgnitionTime();
                        }
                        if (room || pick != null) nextRandomDueMinutes = ElapsedGameMinutes + DrawRandomInterval(summer);
                    }
                }
            }

            if (burning.Count == 0) return;
            Vector2 wind = windDirection.sqrMagnitude > 1e-6f ? windDirection.normalized : Vector2.zero;
            float growth = config.BuildingFireGrowthPerGameMinute * minutes;
            float spreadRate = config.BuildingSpreadChancePerGameMinute;
            float boost = config.BuildingSpreadWindBoost;
            float vegetationRate = config.BuildingVegetationIgniteChancePerGameMinute;
            float vegetationAt = config.BuildingVegetationIgniteIntensity;

            // 이 틱에 탄 건물들의 사본을 돈다(번져서 새로 붙은 건물은 다음 틱부터 번진다).
            int[] snapshot = burning.ToArray();
            foreach (int id in snapshot)
            {
                Building b = buildings[id];
                if (!b.IsBurning) continue;

                float before = b.PendingReduction;
                b.PendingReduction = 0f;
                if (b.HighRise)
                {
                    // 고층 불 — 자람 대신 「소방력」 표(0 = 평소처럼 자람 · 1 = 절반 · 2 = 그대로 · 3 이상 = 줄어듦). 이번 틱에 뿌린 차의 합.
                    b.FirePower = b.PendingFirePower;
                    b.PendingFirePower = 0f;
                    float change = config.HighRiseIntensityChangePerGameMinute(b.FirePower) * minutes;
                    NoteTrend(b, change - before, minutes);
                    b.Intensity = Mathf.Min(100f, b.Intensity + change);
                    if (b.Intensity <= 0f) { Extinguish(b); continue; }
                }
                else
                {
                    NoteTrend(b, growth - before, minutes);
                    b.Intensity = Mathf.Min(100f, b.Intensity + growth);
                }
                if (b.Intensity >= 100f)
                {
                    b.MinutesAtFull += minutes;
                    if (b.MinutesAtFull >= config.BuildingCollapseGameMinutes) { Collapse(b); continue; }
                }

                float strength = b.Intensity * .01f;
                foreach (int n in b.Neighbours)
                {
                    Building other = buildings[n];
                    if (!CanCatch(other)) continue;
                    Vector2 toward = other.Center - b.Center;
                    float along = toward.sqrMagnitude > 1e-6f && wind != Vector2.zero ? Vector2.Dot(toward.normalized, wind) : 0f;
                    float windFactor = Mathf.Max(.25f, 1f + boost * along);
                    double chance = 1.0 - Math.Exp(-spreadRate * strength * windFactor * minutes);
                    if (rng.NextDouble() >= chance) continue;
                    if (active.TryGetValue(b.Incident, out BuildingIncident incident))
                    {
                        Ignite(other, incident, randomOrigin: false);
                        SpreadIgnitions++;
                    }
                }

                if (b.Intensity >= vegetationAt && IgniteVegetation != null &&
                    rng.NextDouble() < 1.0 - Math.Exp(-vegetationRate * minutes))
                {
                    int start = rng.Next(Math.Max(1, b.EdgeCells.Length));
                    for (int k = 0; k < b.EdgeCells.Length; k++)
                    {
                        int index = b.EdgeCells[(start + k) % b.EdgeCells.Length];
                        Cell cell = grid.GetCell(index % grid.Width, index / grid.Width);
                        if (cell.state != CellState.Unburnt || !FireGrid.IsCellFlammable(cell) || !config.BuildingIgnites(cell.fuel)) continue;
                        if (IgniteVegetation(new Vector2Int(index % grid.Width, index / grid.Width))) VegetationIgnitions++;
                        break;
                    }
                }
            }
        }

        private float RealSecondsToGameMinutes(float seconds) => seconds * config.FireTimeScale * config.PlaybackRate / 60f;

        /// <summary>최소 간격(8초)과 분당 상한(3건 · 60초)을 지키는 때인가.</summary>
        private bool RandomIgnitionAllowedNow()
        {
            if (recentIgnitionMinutes.Count == 0) return true;
            if (ElapsedGameMinutes < recentIgnitionMinutes[^1] + RealSecondsToGameMinutes(config.BuildingFireMinGapSeconds)) return false;
            int cap = config.BuildingFireMaxPerMinute;
            return recentIgnitionMinutes.Count < cap || ElapsedGameMinutes >= recentIgnitionMinutes[recentIgnitionMinutes.Count - cap] + RealSecondsToGameMinutes(60f);
        }

        private void NoteRandomIgnitionTime()
        {
            recentIgnitionMinutes.Add(ElapsedGameMinutes);
            while (recentIgnitionMinutes.Count > Mathf.Max(1, config.BuildingFireMaxPerMinute)) recentIgnitionMinutes.RemoveAt(0);
        }

        /// <summary>다음 무작위 발화까지의 게임분 — 평균 × (1 ± 흔들림) 안에서 고르게. 평균은 계절마다(1배속 실제 초 → 게임 분).</summary>
        private float DrawRandomInterval(bool summer)
        {
            float mean = config.BuildingFireMeanIntervalGameMinutes(summer);
            float jitter = config.BuildingFireIntervalJitter;
            float drawn = mean * (1f + jitter * (2f * (float)rng.NextDouble() - 1f));
            return Mathf.Max(drawn, RealSecondsToGameMinutes(config.BuildingFireMinGapSeconds));
        }

        /// <summary>
        /// 붙을 수 있는 건물 하나를 고르게 뽑는다 — 직전 몇 건과 같은 블록은 먼저 피한다(60번까지 다시 뽑고, 그래도 없으면 블록 규칙 없이
        /// 40번 더 · 거의 다 타거나 무너진 도시에서 멈추지 않게).
        /// </summary>
        private Building PickRandomBuilding()
        {
            if (buildings.Count == 0) return null;
            for (int attempt = 0; attempt < 100; attempt++)
            {
                Building b = buildings[rng.Next(buildings.Count)];
                if (!b.CanIgnite || b.HighRise) continue;   // 고층은 PickHighRise만 고른다
                if (attempt < 60 && recentBlocks.Contains(blockOfBuilding[b.Id])) continue;
                return b;
            }
            return null;
        }

        /// <summary>
        /// 고층 불 차례인가 — 사다리차를 가졌고 멀쩡한 고층이 있을 때만 확률(애셋 10% · <paramref name="force"/>면 무조건)을 본다. 맞으면 그중 하나를
        /// 고르게 · 층은 5~10층 중 그 건물에 있는 층. 꺼졌거나 고층이 없으면 난수를 안 뽑고 null(그러면 평소 고르기).
        /// </summary>
        private Building PickHighRise(bool force, ref int floor)
        {
            if (!HighRiseFiresEnabled) return null;
            highRiseCandidates.Clear();
            foreach (Building b in buildings)
                if (b.HighRise && b.CanIgnite) highRiseCandidates.Add(b);
            if (highRiseCandidates.Count == 0) return null;
            if (!force && rng.NextDouble() >= config.HighRiseFireChance) return null;
            Building pick = highRiseCandidates[rng.Next(highRiseCandidates.Count)];
            int floors = pick.Floors(config);
            int lo = Mathf.Min(config.HighRiseFireMinFloor, floors), hi = Mathf.Max(lo, Mathf.Min(config.HighRiseFireMaxFloor, floors));
            floor = lo + rng.Next(hi - lo + 1);
            return pick;
        }

        private readonly List<Building> highRiseCandidates = new();

        private Building PickFirstFire()
        {
            float min = config.FirstBuildingFireMinCells, max = config.FirstBuildingFireMaxCells;
            var candidates = new List<Building>();
            foreach (Building b in buildings)
            {
                if (!b.CanIgnite || b.HighRise || b.Height != BuildingHeight.Low) continue;
                float d = Vector2.Distance(b.Center, (Vector2)headquarters + Vector2.one * .5f);
                if (d >= min && d <= max) candidates.Add(b);
            }
            if (candidates.Count == 0) return PickRandomBuilding();
            return candidates[rng.Next(candidates.Count)];
        }

        private static void InsertSorted(List<int> list, int value)
        {
            int at = list.BinarySearch(value);
            if (at >= 0) return;
            list.Insert(~at, value);
        }

    }
}
