using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 유닛과 급수 지점의 소유자. 선택 상태와 명령 해석을 담당한다.
    /// 렌더링·입력 장치를 모른다 — 격자 좌표만 다룬다.
    /// </summary>
    public partial class UnitManager
    {
        private readonly SimConfig config;
        private readonly Game.PlayerProfile profile;
        private readonly RoadPathfinder pathfinder;
        private readonly List<Unit> units = new();
        private readonly List<WaterPoint> waterPoints = new();
        private readonly List<Unit> selected = new();

        public IReadOnlyList<Unit> Units => units;
        public IReadOnlyList<WaterPoint> WaterPoints => waterPoints;
        internal void AddWaterTank(Vector2Int cell) => waterPoints.Add(new WaterPoint(cell));
        public IReadOnlyList<Unit> Selected => selected;

        private readonly List<FireTruck> trucks = new();
        private readonly List<Game.FireStation> truckHomes = new();

        /// <summary>출동한 소방차 전부(일반 소방차만 — 사다리차는 <see cref="LadderTrucks"/>). 상점 소방차 번호 = 이 목록 번호.</summary>
        public IReadOnlyList<FireTruck> Trucks => trucks;

        // 사다리차(2026-12-20) — 일반 소방차 목록(상점 번호 · 기지 배정 · 서명이 번호로 짝 짓는다)과 따로 둔다. 겹침 · 정차 · 물줄기는 둘을 합친 목록을 본다.
        private readonly List<LadderTruck> ladders = new();
        private readonly List<FireTruck> groundTrucks = new();

        /// <summary>사다리차 전부(본부 소속).</summary>
        public IReadOnlyList<LadderTruck> LadderTrucks => ladders;

        // 급수차(2026-12-23) — 사다리차처럼 따로 둔다(상점 번호가 소방차와 안 섞인다).
        private readonly List<WaterTender> tenders = new();

        /// <summary>급수차 전부(본부 소속).</summary>
        public IReadOnlyList<WaterTender> WaterTenders => tenders;

        /// <summary>일반 소방차 + 사다리차 + 급수차(겹침 · 앞차 간격 · 정차 자리 · 물줄기 · 알림). 일반 소방차가 앞, 사다리차가 뒤.</summary>
        public IReadOnlyList<FireTruck> AllGroundTrucks => groundTrucks;

        /// <summary>소방차가 대기하는 고정 지점.</summary>
        public Game.FireStation Station { get; private set; }
        private readonly List<Game.FireStation> stations = new();
        public IReadOnlyList<Game.FireStation> Stations => stations;
        private List<Game.FireStation> garageSites;
        private List<Game.FireStation> airSites;
        private List<Game.FireStation> stationSites;

        internal List<Game.FireStation> GetStationSites(FireGrid grid)
        {
            if (stationSites != null) return stationSites;
            stationSites = new List<Game.FireStation>(GetGarageSites(grid));
            stationSites.AddRange(GetAirSites(grid));
            return stationSites;
        }

        internal List<Game.FireStation> GetAirSites(FireGrid grid)
        {
            if (airSites != null) return airSites;
            var facilities = new List<Vector2Int>();
            foreach (WaterPoint point in waterPoints) if (!point.IsHydrant) facilities.Add(point.Cell);   // 소화전은 도로 위 점이라 기지 자리를 안 막는다
            airSites = Game.FireStation.FindAirSites(grid, config, Station, GetGarageSites(grid), facilities);
            return airSites;
        }

        internal List<Game.FireStation> GetGarageSites(FireGrid grid)
        {
            if (garageSites != null) return garageSites;
            garageSites = Game.FireStation.FindGarageSites(grid, config, Station);
            var facilities = new List<Vector2Int> { Station.Cell };
            foreach (WaterPoint point in waterPoints) if (!point.IsHydrant) facilities.Add(point.Cell);   // 소화전은 도로 위 점이라 기지 자리를 안 막는다
            Game.FireStation.PlaceGarages(garageSites, grid, config, facilities);
            return garageSites;
        }

        /// <summary>대원을 태우는 선두 차량.</summary>
        public FireTruck Truck { get; private set; }

        private readonly List<CrewSquad> crews = new();
        private readonly List<Bulldozer> dozers = new();
        private readonly List<Aircraft> aircraft = new();

        /// <summary>출동한 대원 분대 전부.</summary>
        public IReadOnlyList<CrewSquad> Crews => crews;

        /// <summary>출동한 항공기 전부. 상점에서 사야 생긴다.</summary>
        public IReadOnlyList<Aircraft> Aircraft => aircraft;

        /// <summary>이번 판의 총 출격 횟수. 정산에서 출격료가 된다.</summary>
        public int TotalSorties
        {
            get
            {
                int total = 0;
                foreach (Aircraft craft in aircraft) total += craft.Sorties;
                return total;
            }
        }

        /// <summary>출동한 불도저 전부. 상점에서 사야 생긴다.</summary>
        public IReadOnlyList<Bulldozer> Dozers => dozers;

        /// <summary>불도저가 이번 판에 판 방화선 셀 수.</summary>
        public int DozerCellsCut
        {
            get
            {
                int total = 0;
                foreach (Bulldozer dozer in dozers) total += dozer.CellsCut;
                return total;
            }
        }

        /// <summary>선두 분대. 분대가 하나뿐일 때의 편의 접근자.</summary>
        public CrewSquad Crew => crews.Count > 0 ? crews[0] : null;

        /// <summary>전 분대 생존 대원 수.</summary>
        public int CrewAlive
        {
            get
            {
                int total = 0;
                foreach (CrewSquad crew in crews) total += crew.Members.Count;
                return total;
            }
        }

        /// <summary>전 분대 순직자 수.</summary>
        public int CrewDeaths
        {
            get
            {
                int total = 0;
                foreach (CrewSquad crew in crews) total += crew.Deaths;
                return total;
            }
        }

        /// <summary>순직 경위별 합계. 셋이 서로 다른 문제라 합계만으로는 못 가른다.</summary>
        public int CrewDeathsDismounted
        {
            get
            {
                int total = 0;
                foreach (CrewSquad crew in crews) total += crew.DeathsDismounted;
                return total;
            }
        }

        public int CrewDeathsAboard
        {
            get
            {
                int total = 0;
                foreach (CrewSquad crew in crews) total += crew.DeathsAboard;
                return total;
            }
        }

        public int CrewDeathsWithCarrier
        {
            get
            {
                int total = 0;
                foreach (CrewSquad crew in crews) total += crew.DeathsWithCarrier;
                return total;
            }
        }

        /// <summary>출동한 전 분대 인원(생존 + 순직).</summary>
        public int CrewTotal => CrewAlive + CrewDeaths;

        /// <summary>
        /// 이 유닛들이 만들어질 때의 <see cref="Game.PlayerProfile.FleetRevision"/>. 지금 프로필의 값과 다르면 그 사이에
        /// 구매나 재배정이 있었다는 뜻이다(발화 대기 중의 변경을 곧 붙을 불에 반영할지 가르는 근거).
        /// </summary>
        public int BuiltFleetRevision { get; }

        public UnitManager(FireGrid grid, SimConfig config, Game.PlayerProfile profile = null, bool stationStorage = false, bool airBases = false)
        {
            this.config = config;
            this.profile = profile;
            BuiltFleetRevision = profile?.FleetRevision ?? 0;
            pathfinder = new RoadPathfinder(grid);
            Spawn(grid, stationStorage, airBases);

            // 기본은 화재 계절 값이다. 계절을 아는 쪽이 겨울에만 덮어쓴다 —
            // 벤치처럼 계절을 안 넘기는 쪽은 여름 값(0 = 꺼짐)을 그대로 쓴다.
            PlanHoldSeconds = config.CrewPlanHoldSeconds;
            CrewFirebreakWidth = config.CrewFirebreakWidthCells;
        }

        private float planHoldSeconds;

        /// <summary>
        /// 지금 적용할 계획 보존 시간(시뮬 초). 0이면 긴급 이탈이 계획을 지운다.
        ///
        /// <b>유닛 레이어는 계절을 모른다.</b> 계절을 아는 쪽(러너·벤치)이
        /// <c>config.PlanHoldSecondsFor(fireSeason)</c>의 결과값만 내려 준다 —
        /// Units가 Mission을 알면 안 된다는 레이어 규칙 때문이다.
        ///
        /// 분대마다 밀어 넣는다. 분대가 매 틱 관리자를 되묻게 하면 "값을 아는
        /// 쪽에서 받아 쓴다"가 아니라 "매번 물어본다"가 되고, 참조가 하나 는다.
        /// </summary>
        public float PlanHoldSeconds
        {
            get => planHoldSeconds;
            set
            {
                planHoldSeconds = value;
                foreach (CrewSquad crew in crews) crew.PlanHoldSeconds = value;
            }
        }

        private int crewFirebreakWidth = 1;

        /// <summary>
        /// 지금 적용할 대원 방화선 폭(셀). <b>유닛 레이어는 계절을 모른다</b> —
        /// 계절을 아는 쪽이 <c>config.CrewFirebreakWidthFor(fireSeason)</c>의
        /// 결과값만 내려 준다. <see cref="PlanHoldSeconds"/>와 같은 모양이다.
        /// </summary>
        public int CrewFirebreakWidth
        {
            get => crewFirebreakWidth;
            set
            {
                crewFirebreakWidth = Mathf.Max(1, value);
                foreach (CrewSquad crew in crews) crew.FirebreakWidth = crewFirebreakWidth;
            }
        }

        /// <summary>
        /// 계획 보존이 켜진 채로 돈 틱. <b>꺼진 기능이 조용히 잊히지 않게 하는 계기다.</b>
        /// 여름 판만 도는 벤치에서는 0이 정상이므로 전제와 같이 읽어야 한다.
        /// </summary>
        public int PlanHoldActiveTicks { get; private set; }

        public void Tick(float dt, FireGrid grid)
        {
            using var frameSample = Bushfire.Diagnostics.FrameProfile.Units.Auto();
            if (planHoldSeconds > 0f) PlanHoldActiveTicks++;

            SampleCrewExposure();
            foreach (Unit unit in units) unit.PreviousPosition = unit.Position;
            UpdateSupplyRosters(grid);   // 사다리차에 대줄 차(최대 3대) — 유닛이 움직이기 전에 정한다
            CheckCrewDanger(grid);        // 살수 앞 — 80에 닿은 팀은 나온다
            foreach (Unit unit in units) unit.Tick(dt, grid, config);
            UpdateTruckHoses(grid, dt);   // 소방차에 잇는 호스(물은 이번 틱에 쓴 뒤 채운다)
            UpdateCrews(grid, dt);        // 대원 — 건물 불 틱 앞(진입 효과를 이번 틱 불에 보탠다)
            if (selected.Count > 0 || selectedAway.Count > 0) DropReturnedTrucksFromSelection();
        }

        // 선택한 채 기지를 나갔던 소방차(나간 것을 본 차).
        private readonly HashSet<FireTruck> selectedAway = new();

        /// <summary>
        /// 선택한 소방차가 기지에서 나갔다가 돌아와 다시 숨으면 선택에서 뺀다. 기지 버튼으로 보관 차를 골라 둔 상태(숨은 채 선택)는
        /// 나간 적이 없으므로 그대로다 — 「나간 것을 본 차」만 대상이라 선택하자마자 풀리지 않는다.
        /// </summary>
        private void DropReturnedTrucksFromSelection()
        {
            if (selectedAway.Count > 0) selectedAway.RemoveWhere(truck => !selected.Contains(truck));
            for (int i = selected.Count - 1; i >= 0; i--)
            {
                if (selected[i] is not FireTruck truck) continue;
                if (!truck.IsStored) selectedAway.Add(truck);
                else if (selectedAway.Remove(truck)) selected.RemoveAt(i);
            }
        }

        /// <summary>실행 커버리지용. 대원이 판 방화선 셀 수 합계.</summary>
        public int CrewPlannedTotal
        {
            get
            {
                int total = 0;
                foreach (CrewSquad crew in crews) total += crew.PlannedTotal;
                return total;
            }
        }

        public int CrewCompletedPlanCells
        {
            get
            {
                int total = 0;
                foreach (CrewSquad crew in crews) total += crew.CompletedPlanCells;
                return total;
            }
        }

        public int CrewCellsCut
        {
            get
            {
                int total = 0;
                foreach (CrewSquad crew in crews) total += crew.CellsCut;
                return total;
            }
        }

        /// <summary>
        /// 대원이 위험한데 우산 밖인 비율. <b>우산만으로 부족한지를 가른다.</b>
        /// 잦으면 두 번째 수단(방화선 작업 중 부분 보호)이 필요하다는 뜻이다.
        /// </summary>
        public int CrewDangerTicks { get; private set; }

        /// <summary>
        /// 대원이 <b>일하는 동안</b> 가장 가까운 소방차까지의 거리. 누계와 표본 수다.
        ///
        /// 판이 끝난 뒤에 재면 안 된다 — 소방차가 그 사이 움직이고, 대원의 계획도
        /// 이탈에 지워진다. 작업 중에 표본해야 "어디서 일했나"가 나온다.
        /// </summary>
        public float CrewWorkDistanceSum { get; private set; }
        public int CrewWorkTicks { get; private set; }

        /// <summary>
        /// 보호가 실제로 걸린 틱. 둘 다 전제는 "대원이 위험 구역에 있었나"다
        /// (<see cref="CrewDangerTicks"/>).
        ///
        /// <b>이 값이 0이면 그 수단은 없는 것과 같다.</b> 이번 세션 내내
        /// "코드에 있는데 실행되지 않는" 것이 문제였고, 우산이 그렇게 될
        /// 자리다 — 대원은 구조적으로 소방차에서 멀리 일한다.
        /// </summary>
        public int CrewGroundShelterTicks { get; private set; }

        /// <summary>완주 실패 원인을 가르는 합계. 자세한 것은 CrewSquad 쪽 주석에.</summary>
        public int CrewPlansIssued
        {
            get
            {
                int t = 0;
                foreach (CrewSquad c in crews) t += c.PlansIssued;
                return t;
            }
        }

        public int CrewPlansCompleted
        {
            get
            {
                int t = 0;
                foreach (CrewSquad c in crews) t += c.PlansCompleted;
                return t;
            }
        }

        public int CrewPlansAbandoned
        {
            get
            {
                int t = 0;
                foreach (CrewSquad c in crews) t += c.PlansAbandoned;
                return t;
            }
        }

        public int CrewPlansSuspended
        {
            get { int t = 0; foreach (CrewSquad c in crews) t += c.PlansSuspended; return t; }
        }

        public int CrewPlansResumed
        {
            get { int t = 0; foreach (CrewSquad c in crews) t += c.PlansResumed; return t; }
        }

        public int CrewPlansExpired
        {
            get { int t = 0; foreach (CrewSquad c in crews) t += c.PlansExpired; return t; }
        }

        public float CrewCompletedPlanSeconds
        {
            get
            {
                float t = 0f;
                foreach (CrewSquad c in crews) t += c.CompletedPlanSeconds;
                return t;
            }
        }

        /// <summary>매 틱 한 번. Tick 안에서 부른다.</summary>
        private void SampleCrewExposure()
        {
            foreach (CrewSquad crew in crews)
            {
                if (crew.Lost || crew.IsAboard || !crew.InDangerZone) continue;

                CrewDangerTicks++;

                // 우산이 실제로 걸린 틱. 전제는 "대원이 위험 구역에 있었나"다.
                // 안 걸리는 기능이 조용히 남는 것을 막는다 — 이 값이 0이면
                // 우산은 없는 것과 같다.
                if (crew.GroundShelter < 1f) CrewGroundShelterTicks++;
            }

            foreach (CrewSquad crew in crews)
            {
                if (crew.Lost || !crew.IsDigging) continue;

                float best = float.MaxValue;
                foreach (FireTruck truck in trucks)
                {
                    if (truck.Lost) continue;
                    best = Mathf.Min(best, Vector2.Distance(crew.Position, truck.Position));
                }

                if (best == float.MaxValue) continue;

                CrewWorkDistanceSum += best;
                CrewWorkTicks++;
            }
        }

        public bool IsSelected(Unit unit) => selected.Contains(unit);

        internal void ParkForTraining(Unit unit)
        {
            selected.Remove(unit);
            switch (unit)
            {
                case FireTruck truck: truck.ParkForTraining(); break;
                case CrewSquad crew: crew.ParkForTraining(Station.Center); break;
                case Bulldozer dozer: dozer.ParkForTraining(Station.Center); break;
            }
            unit.IsTraining = true;
        }

        /// <summary>위험 구역에 있거나 위험도가 오른 유닛 전부. 위험한 순서로.</summary>
        public List<Unit> EndangeredUnits()
        {
            var result = new List<Unit>();
            foreach (Unit unit in units)
                if (unit.LevelOf(config) != DangerLevel.Safe) result.Add(unit);

            result.Sort((a, b) => b.Danger.CompareTo(a.Danger));
            return result;
        }

        /// <summary>소방차가 선택돼 있는지. 살수 조준 진입 조건.</summary>
        /// <summary>불에 쏠 수 있는 차(급수차 말고)를 골랐나 — 「예방 살수」 단추.</summary>
        public bool HasSprayTruckSelected
        {
            get
            {
                foreach (Unit unit in selected)
                    if (unit is FireTruck { Lost: false } and not WaterTender) return true;
                return false;
            }
        }

        public bool HasTruckSelected
        {
            get
            {
                foreach (Unit unit in selected)
                    if (unit is FireTruck { Lost: false }) return true;
                return false;
            }
        }

        /// <summary>
        /// 방화선을 팔 수 있는 유닛이 선택돼 있는지.
        /// 우드래그를 방화선으로 볼지 패닝으로 볼지 가른다.
        /// </summary>
        public bool HasCrewSelected
        {
            get
            {
                foreach (Unit unit in selected)
                    if (unit is CrewSquad or Bulldozer) return true;
                return false;
            }
        }

        // ── 선택 ────────────────────────────────────────────────────
        /// <summary>
        /// 클릭 지점에서 <b>가장 가까운</b> 유닛 하나를 고른다. 없으면 선택 해제.
        ///
        /// 순환은 <b>정말로 겹쳤을 때만</b> 돈다. 예전에는 클릭 반경(5셀) 안의
        /// 유닛 전부가 순환 후보였는데, 소방차 간격이 4셀이라 옆 차가 늘 후보에
        /// 들어갔다 — 같은 자리를 두 번 클릭하면 겹치지도 않은 옆 차로 넘어갔다.
        /// 게다가 후보 목록이 생성 순서라 <b>첫 클릭조차 가장 가까운 차가 아니었다.</b>
        ///
        /// 지금 기지 간격 실측 — 소방차끼리 4.00셀 · 소방차↔대원 4.00~4.12셀 ·
        /// 항공기끼리 5.50셀. 진짜로 겹치는 것은 <b>탑승한 대원과 그 소방차</b>
        /// 하나뿐이고 그때 거리 차는 0이다. 그래서 "거리가 사실상 같은" 것만
        /// 묶으면 순환은 그 경우에만 돈다.
        ///
        /// 반경을 줄이는 쪽은 안 골랐다. 반경은 "얼마나 대충 찍어도 잡히나"를
        /// 정하는 값이라 줄이면 조준이 빡빡해진다. 소방차 4셀 간격을 가르려면
        /// 반경을 2셀 아래로 내려야 하는데, 그러면 40m 안을 찍어야 유닛이 잡힌다.
        /// 고칠 것은 반경이 아니라 <b>고르는 규칙</b>이었다.
        /// </summary>
        public void SelectAt(Vector2 gridPoint, float radiusCells)
        {
            SelectNearest(unit => unit is FireTruck { IsStored: true }
                ? float.PositiveInfinity : Vector2.Distance(unit.Position, gridPoint), radiusCells);
        }

        // The renderer supplies projected distances in cell units for pointer selection.
        internal bool SelectNearest(System.Func<Unit, float> distanceToPointer, float radiusCells, bool additive = false)
        {
            Unit nearest = null;
            float best = float.MaxValue;

            foreach (Unit unit in units)
            {
                if (unit.IsTraining) continue;
                float distance = distanceToPointer(unit);
                if (distance > radiusCells || distance >= best) continue;

                best = distance;
                nearest = unit;
            }

            if (nearest == null)
            {
                if (!additive) selected.Clear();
                return false;
            }
            if (additive)
            {
                ToggleSelection(nearest);
                return true;
            }

            // 가장 가까운 것과 거리가 사실상 같은 것들만 순환 후보다.
            // 목록 순서를 그대로 쓰므로 순환 차례가 판마다 안 바뀐다.
            var tied = new List<Unit>();
            foreach (Unit unit in units)
            {
                if (unit.IsTraining) continue;
                if (distanceToPointer(unit) > best + SelectionTieCells) continue;
                tied.Add(unit);
            }

            int pick = tied.IndexOf(nearest);

            // 이미 그 무리 안의 하나를 고른 상태라면 다음으로 넘긴다.
            if (selected.Count == 1)
            {
                int current = tied.IndexOf(selected[0]);
                if (current >= 0) pick = (current + 1) % tied.Count;
            }

            selected.Clear();
            selected.Add(tied[pick]);
            return true;
        }

        /// <summary>
        /// 순환 후보로 묶는 거리 차(셀). 이 안에 들면 "같은 자리"로 본다.
        ///
        /// 1셀(20m)은 위아래로 넉넉하다 — 진짜 겹침은 차 차이가 0이고, 가장 가까운
        /// 남남은 4셀이다. 4배 여유가 있어 편성 간격을 좀 손대도 안 깨진다.
        /// </summary>
        private const float SelectionTieCells = 1f;

        /// <summary>이 유닛 하나만 선택. 경고에서 바로 짚어 들어갈 때 쓴다.</summary>
        public void SelectOnly(Unit unit)
        {
            selected.Clear();
            if (unit != null && !unit.Lost && !unit.IsTraining) selected.Add(unit);
        }

        internal void ToggleSelection(Unit unit)
        {
            if (unit == null || unit.Lost || unit.IsTraining || selected.Remove(unit)) return;
            selected.Add(unit);
        }

        internal void SelectCheckedUnits(HashSet<Unit> checkedUnits)
        {
            selected.Clear();
            foreach (Unit unit in units)
                if (!unit.Lost && !unit.IsTraining && checkedUnits.Contains(unit)) selected.Add(unit);
        }

        public void SelectStoredTrucks(Game.FireStation station)
        {
            selected.Clear();
            foreach (FireTruck truck in StoredTrucksAt(station)) selected.Add(truck);
        }

        public IEnumerable<FireTruck> StoredTrucksAt(Game.FireStation station)
        {
            foreach (FireTruck truck in groundTrucks)
                if (truck.IsStored && !truck.IsTraining && truck.StorageStation == station) yield return truck;
        }

        /// <summary>살아 있는 유닛 전부 선택. 긴급 이탈을 한 번에 내리기 위한 것이다.</summary>
        public void SelectAll()
        {
            selected.Clear();
            foreach (Unit unit in units)
            {
                if (unit.Lost || unit.IsTraining || unit is FireTruck { IsStored: true }) continue;
                // 탑승 중인 대원은 소방차와 함께 움직이므로 따로 잡지 않는다.
                if (unit is CrewSquad { IsAboard: true }) continue;
                selected.Add(unit);
            }
        }

        /// <summary>
        /// 선택된 유닛 전부를 안전 지점으로 뺀다.
        ///
        /// 자동 후퇴를 없앤 대신 두는 수단이다. 판단은 플레이어가 하되 조작은 한 번으로
        /// 끝나야 한다 — 소방서가 여러 곳이 되고 유닛이 수십 대가 되면 손으로 하나씩
        /// 빼는 것은 불가능하다.
        /// </summary>
        /// <summary>실행 커버리지용. 긴급 이탈이 실제로 유닛을 뺀 횟수 누계.</summary>
        public int EmergencyRetreats { get; private set; }

        /// <summary>실행 커버리지용 합계. 하나라도 0이면 그 경로가 안 돈 것이다.</summary>
        public int RefillTrips
        {
            get
            {
                int total = 0;
                foreach (FireTruck truck in trucks) total += truck.RefillTrips;
                return total;
            }
        }

        public float DefensiveSpraySeconds
        {
            get
            {
                float total = 0f;
                foreach (FireTruck truck in trucks) total += truck.DefensiveSpraySeconds;
                return total;
            }
        }

        /// <summary>방어 살수에만 쓴 물(L) 합계. 진화용과 가르기 위한 것이다.</summary>
        public float DefensiveWaterLitres
        {
            get
            {
                float total = 0f;
                foreach (FireTruck truck in trucks) total += truck.DefensiveWaterLitres;
                return total;
            }
        }

        public int CrewBoardings
        {
            get
            {
                int total = 0;
                foreach (CrewSquad crew in crews) total += crew.BoardCount;
                return total;
            }
        }

        public string OrderEmergencyRetreat(FireGrid grid)
        {
            int moved = 0;
            foreach (Unit unit in selected)
            {
                if (unit.Lost) continue;
                unit.OrderEmergencyRetreat(grid, config);
                EmergencyRetreats++;
                moved++;
            }

            if (moved == 0) return "긴급 이탈: 뺄 유닛이 없다.";
            return $"긴급 이탈 — {moved}개 유닛이 안전 지점으로 빠진다.";
        }

        /// <summary>
        /// 박스 선택. <b>차량이 있으면 대원은 빠진다.</b>
        ///
        /// 박스 선택은 사실상 "출동시켜라"는 뜻으로 쓰인다. 그런데 대원 도보는
        /// 1.2셀/초라 소방차(10셀/초)와 같은 화점 좌표를 받으면 플레이어가 의도한
        /// 적 없는 명령이 된다 — 불 쪽으로 걸어가 놓고 아무도 안 빼 준다.
        ///
        /// 실측(대형 화재 12시드 · 미션 11 · 480분 · 비화 끔): 대원을 하차 상태로
        /// 시작하게 바꾸자 박스 선택에 같이 잡혀 순직이 합계 32 → 39로 늘었다.
        /// 소실·진화·차량손실은 12/12 시드 완전 동일했으므로 그 +7은 순수하게
        /// "의도 안 한 도보 명령" 때문이다(점수로 -7,000).
        ///
        /// 대원만 옮기고 싶으면 클릭으로 고른다. <see cref="SelectAt"/>의 순환은
        /// 그대로라 겹쳐 있어도 집을 수 있다.
        ///
        /// 항공기는 이 규칙 밖이다. 예전처럼 박스에 같이 잡힌다 — 헬기는 점 목표를
        /// 받고 알아서 왕복하므로 같은 우클릭을 받아도 끌려다니지 않는다.
        /// 소방차와 헬기를 한 번에 잡아 우클릭하는 것이 기본 조작이기도 하다.
        /// </summary>
        public void SelectInBox(Vector2 corner1, Vector2 corner2)
        {
            var min = Vector2.Min(corner1, corner2);
            var max = Vector2.Max(corner1, corner2);
            SelectInBox(unit =>
                unit is not FireTruck { IsStored: true } &&
                unit.Position.x >= min.x && unit.Position.x <= max.x &&
                unit.Position.y >= min.y && unit.Position.y <= max.y);
        }

        public void SelectInBox(System.Predicate<Unit> inBox, bool additive = false)
        {
            if (!additive) selected.Clear();

            // 먼저 차량이 있는지만 본다. 한 번에 담으면서 판정할 수 없다 —
            // 대원이 차량보다 앞에 있으면 아직 차량을 못 본 상태로 담게 된다.
            bool hasVehicle = false;
            foreach (Unit unit in units)
            {
                if (unit.IsTraining || unit is not (FireTruck or Bulldozer)) continue;
                if (!inBox(unit)) continue;
                hasVehicle = true;
                break;
            }

            foreach (Unit unit in units)
            {
                // 탑승 중인 대원은 어느 경우에도 박스로 잡지 않는다. 소방차와
                // 자리가 같아 차를 잡을 때마다 딸려 오고, 잡히면 이동 명령이
                // 하차 명령으로 해석되어 의도치 않게 내려버린다.
                if (unit.IsTraining || unit is CrewSquad { IsAboard: true }) continue;

                // 차량이 한 대라도 있으면 이 박스는 출동 명령이다. 대원은 뺀다.
                if (hasVehicle && unit is CrewSquad) continue;

                if (!inBox(unit) || selected.Contains(unit)) continue;
                selected.Add(unit);
            }
        }

        // ── 명령 ────────────────────────────────────────────────────
        /// <summary>
        /// 우클릭. 소방차는 접근 후 살수(급수 지점이면 급수), 대원은 하차 이동
        /// (소방차를 찍었으면 재탑승).
        /// </summary>
        /// <param name="useRoads">false면 도로를 무시하고 직선으로 간다(더블 우클릭).</param>
        public string CommandAt(FireGrid grid, Vector2Int cell, bool useRoads) =>
            CommandAt(grid, cell, useRoads, out _);

        public string CommandAt(FireGrid grid, Vector2Int cell, bool useRoads, out bool dispatchedTruck) =>
            CommandAt(grid, cell, useRoads, out dispatchedTruck, null);

        /// <param name="exact">지도에서 찍은 정확한 점(격자 좌표). 있으면 소방차는 칸 중심이 아니라 그 점으로 간다(불 · 건물을 찍은 때는 빼고 · 2026-12-14).</param>
        /// <param name="supplyTo">화면에서 차(이름표 · 차체)를 찍었다 — 사다리차면 고른 소방차 · 급수차가, 일반 소방차면 고른 급수차가 그 차에 대주기(2026-12-23).</param>
        /// <param name="clickedHydrant">화면에서 소화전 점 · 모형을 직접 눌렀다. 지도 클릭(<paramref name="exact"/> 있음)은 이때만 소화전 명령이다 —
        /// 옆 도로를 찍으면 그냥 이동(2026-12-23 claude/crew-entry).</param>
        public string CommandAt(FireGrid grid, Vector2Int cell, bool useRoads, out bool dispatchedTruck, Vector2? exact,
                                FireTruck supplyTo = null, WaterPoint clickedHydrant = null)
        {
            dispatchedTruck = false;
            if (selected.Count == 0) return null;
            foreach (FireTruck q in SelectedTrucks()) CancelEntry(grid, q);   // 다른 명령 — 진입한 대원은 나와 타고 간다

            // 사다리차 · 소방차를 찍었다 — 뒤의 건물 · 땅보다 먼저. 대주러 갈 차만 갈라내고 나머지 유닛은 아래 규칙을 탄다.
            var supplyMovers = new List<FireTruck>();
            if (supplyTo != null && !supplyTo.Lost && supplyTo is not WaterTender && grid.CityControls)
                foreach (Unit unit in selected)
                    if (unit is FireTruck { Lost: false, IsTraining: false } t && t != supplyTo && t is not LadderTruck &&
                        (supplyTo is LadderTruck || t is WaterTender)) supplyMovers.Add(t);

            // 헬기는 우클릭 한 번으로 목표를 받고 알아서 왕복한다. 셀 하나씩 지시하는
            // 방식은 기체가 여러 대가 되는 순간 조작이 불가능해진다.
            // 헬기도 한 점에 몰지 않는다. 소방차와 같은 규칙으로 흩는다 —
            // 예전에는 이 가지가 cell을 그대로 넘겨 기체가 전부 겹쳤고,
            // 소방차 분산을 만들어 놓고도 헬기는 그 코드를 아예 안 밟았다.
            AirRefusal = null;
            Building airFire = AerialTargetAt(grid, cell, out bool highRiseOnly);
            Dictionary<Aircraft, Vector2Int> heliSpread = airFire != null ? SpreadOverBuilding(grid, airFire, cell) : SpreadAircraftTargets(grid, cell);

            var heliMessages = new List<string>();
            foreach (Unit unit in selected)
            {
                if (unit is not Aircraft { Lost: false, UsesLine: false } heli) continue;
                if (highRiseOnly) { AirRefusal = HighRiseAirRefusal; continue; }

                Vector2Int aim = heliSpread.TryGetValue(heli, out Vector2Int spot) ? spot : cell;

                bool waiting = heli.Activity == AircraftActivity.Loading;

                // 급수를 끊고 나가면 탱크가 덜 찬 채로 간다. 화면에 실린 물량을
                // 적어야 "왜 이번엔 덜 껐지"가 명령의 결과로 읽힌다.
                bool scooping = heli.Activity == AircraftActivity.Scooping;
                float carried = heli.Load;

                heli.OrderDrop(aim);
                if (grid.CityControls && (airFire != null || IsOnFire(grid, cell))) heli.AssignCityFire(airFire);

                heliMessages.Add(waiting
                    ? $"{heli.Name}: ({cell.x},{cell.y}) 예약 — " +
                      $"{heli.ReadyInGameMinutes:F0}분 뒤 출격"
                    : scooping && carried > 0f
                        ? $"{heli.Name}: 급수 중단 — 물 {carried:F0}L로 " +
                          $"({cell.x},{cell.y}) 투하"
                        : scooping
                            ? $"{heli.Name}: 아직 물 0L — 급수 마친 뒤 " +
                              $"({cell.x},{cell.y})로 출격"
                            : $"{heli.Name}: ({cell.x},{cell.y}) 물 투하");
            }

            // 예전에는 여기서 바로 돌아갔다. 그러면 헬기와 소방차를 같이 잡아
            // 우클릭했을 때 소방차가 아무 명령도 못 받고 제자리에 남는다.
            // 드래그로 전부 잡고 한 점을 찍는 것이 기본 조작이라 그게 곧 버그였다.
            WaterPoint point = FindWaterPointNear(grid, cell);
            if (exact != null && grid.CityControls && point is { IsHydrant: true }) point = null;
            if (clickedHydrant != null) point = clickedHydrant;
            // 소화전(도시)은 도로를 따라 촘촘해서 불난 건물을 찍어도 반경 안에 걸린다 — 불을 찍었으면 진화가 먼저다(2026-12-12).
            if (point is { IsHydrant: true } && IsOnFire(grid, cell)) point = null;
            // 도시 지도에서 건물을 찍었으면 그 건물이 대상이다(2026-12-14) — 옆 도로의 소화전 급수로 읽지 않는다.
            Building clickedBuilding = grid.CityControls &&
                grid.Buildings?.AtCell(cell.x, cell.y) is { State: not BuildingState.Collapsed } hit ? hit : null;
            if (clickedBuilding != null) point = null;

            // 차가 여러 대면 "찍은 그 차"에 타야 한다. 선두 차만 보면 옆 차를 찍었을 때
            // 이동 명령으로 해석돼 대원이 엉뚱한 데로 걸어간다.
            FireTruck clickedTruck = FindTruckNear(grid, cell);

            // 한 점을 찍어도 소방차마다 다른 자리를 준다. 안 그러면 전부 한 칸에 겹쳐
            // 서고, 담당 구역(commandAnchor)도 전부 같은 점이 되어 배치가 의미를 잃는다.
            // 급수는 예외다 — 급수 지점 반경 안에 들어가야 물이 나오므로 흩으면 안 된다.
            Dictionary<FireTruck, Vector2Int> spread =
                point != null ? null : SpreadTargets(grid, cell);

            // 도시 지도에서 건물을 찍었다(2026-12-14) — 소방차는 그 건물을 대상으로: 그 건물에 물이 닿는 도로 지점에 한 대씩 나눠 선다.
            // 2026-12-17 — 그 건물에 가장 가까운 도로 가장자리(연석) 점에 차 간격(차 길이 + 여유)을 두고 나란히 선다. 도착한 뒤에만 뿌린다.
            List<FireTruck> parkMovers = SelectedTrucks();
            parkMovers.RemoveAll(t => supplyMovers.Contains(t) || (supplyMovers.Count > 0 && t == supplyTo));
            Dictionary<FireTruck, ParkSpot> buildingSpots = clickedBuilding != null && parkMovers.Count > 0
                ? AllocateParkSpots(grid, parkMovers, clickedBuilding, default, 0f, grid.SprayRangeCells(config), null) : null;

            // 도시 지도에서 땅(건물 아닌 곳)을 찍었다(2026-12-17) — 찍은 점(불이면 15m 안)까지 가서 겹치지 않게 선다. 여러 대면 각자 다른 자리.
            bool groundFire = grid.CityControls && IsOnFire(grid, cell);
            Dictionary<FireTruck, ParkSpot> groundSpots = null;
            if (grid.CityControls && useRoads && point == null && clickedBuilding == null && parkMovers.Count > 0 && !ClickedOtherGarage(cell))
            {
                Vector2 aimPoint = groundFire ? new Vector2(cell.x + .5f, cell.y + .5f) : exact ?? new Vector2(cell.x + .5f, cell.y + .5f);
                groundSpots = !groundFire && exact != null ? AllocatePointSpots(grid, parkMovers, aimPoint)
                    : AllocateParkSpots(grid, parkMovers, null, aimPoint,
                        groundFire ? config.CityTruckApproachFireCells : 0f,
                        groundFire ? grid.SprayRangeCells(config) : float.PositiveInfinity,
                        groundFire ? null : aimPoint);
            }

            var messages = new List<string>();
            if (supplyMovers.Count > 0)
            {
                if (supplyTo is LadderTruck ladderTarget) CommandSupply(grid, ladderTarget, new List<FireTruck>(supplyMovers), messages);
                else
                    foreach (FireTruck tender in supplyMovers)
                    {
                        foreach (LadderTruck other in ladders) other.Roster.Remove(tender);
                        if (tender.AssignSupplyTruck(supplyTo)) messages.Add($"{tender.Name}: {supplyTo.Name}에 물 대주기");
                    }
                dispatchedTruck = true;
            }

            foreach (Unit unit in selected)
            {
                // 대주기로 보낸 차 · 찍힌 사다리차 자신은 건너뛴다.
                if (supplyMovers.Count > 0 && unit is FireTruck done && (done == supplyTo || supplyMovers.Contains(done))) continue;
                switch (unit)
                {
                    case FireTruck truck when truck.IsOwnGarage(cell):
                        truck.ForgetReturnFire();
                        truck.ReleaseSupplyOrder();
                        truck.OrderReturnToStation(grid, config);
                        messages.Add($"{truck.Name}: 소방서로 복귀");
                        break;

                    case FireTruck truck when point != null:
                        // 소화전 하나에 차 한 대 — 이미 잡힌 소화전을 찍으면(여러 대를 함께 보낼 때 포함) 거기서 가장 가까운 빈 소화전으로.
                        WaterPoint goal = point;
                        if (grid.CityControls && point.IsHydrant && !truck.HydrantFree(grid, point)) goal = truck.NearestFreeHydrant(grid, point.Center);
                        if (goal == null) { messages.Add($"{truck.Name}: 빈 소화전이 없음"); break; }
                        truck.OrderRefill(goal, Route(grid, truck.RouteStart, goal.Cell, useRoads));
                        messages.Add(useRoads ? "소방차: 급수하러 이동(도로 우선)" : "소방차: 급수하러 직선 이동");
                        break;

                    case FireTruck truck when buildingSpots != null && buildingSpots.TryGetValue(truck, out ParkSpot buildingSpot):
                        messages.Add(OrderTruckToBuilding(grid, truck, clickedBuilding, buildingSpot));
                        dispatchedTruck = true;
                        break;

                    case FireTruck truck when groundSpots != null && groundSpots.TryGetValue(truck, out ParkSpot groundSpot):
                        messages.Add(OrderTruckToSpot(grid, truck, cell, groundSpot, groundFire));
                        // 도로 밖을 찍었으면 찍은 점을 기억해 설 자리와 선으로 잇는다.
                        if (exact is Vector2 clicked && !groundFire && Vector2.Distance(clicked, groundSpot.Point) > .1f) truck.OrderClicked = clicked;
                        dispatchedTruck = true;
                        break;

                    // 불붙은 셀을 찍으면 진화 임무, 빈 땅이면 단순 이동이다.
                    // 물을 쓰는 쪽은 명확히 "불"을 찍었을 때만 발동한다.
                    case FireTruck truck:
                        Vector2Int dest = spread != null && spread.TryGetValue(truck, out Vector2Int spot) ? spot : cell;
                        // 찍은 점의 칸 안 자리를 흩은 칸에도 그대로 — 가운데 차는 찍은 바로 그 점에 선다.
                        Vector2? exactDest = exact is Vector2 e ? e + (dest - cell) : null;
                        messages.Add(OrderTruck(grid, truck, cell, dest, useRoads, out bool dispatched, exactDest));
                        dispatchedTruck |= dispatched;
                        break;

                    // 소방차를 찍었으면 이동이 아니라 재탑승이다.
                    case CrewSquad crew when clickedTruck != null:
                        crew.OrderBoard(clickedTruck);
                        messages.Add(crew.IsAboard
                            ? $"{crew.Name}: 이미 탑승 중"
                            : $"{crew.Name}: {clickedTruck.Name}(으)로 복귀");
                        break;

                    case CrewSquad crew:
                        crew.OrderMove(cell);
                        messages.Add($"{crew.Name}: 하차 후 ({cell.x},{cell.y})로 도보 이동");
                        break;

                    case Bulldozer dozer:
                        dozer.OrderMove(NearestVehicleCell(grid, cell, dozer.Position));
                        messages.Add($"{dozer.Name}: ({cell.x},{cell.y})로 이동 " +
                                     $"(느리다 — 불이 오기 전에 도착할지 계산할 것)");
                        break;
                }
            }

            messages.InsertRange(0, heliMessages);
            return messages.Count > 0 ? string.Join(" / ", messages) : null;
        }

        /// <summary>
        /// 우클릭 한 번으로 갈린다. 연소중이면 진화 임무, 아니면 이동.
        /// 극한도 임무를 받는다 — 물이 쌓이면 한 칸씩 내려간다(단계 진압). 칸 비용이 가장 클 뿐이다.
        /// </summary>
        /// <param name="cell">플레이어가 찍은 셀. 임무 종류와 접근 거리를 정한다.</param>
        /// <param name="destination">
        /// 이 차가 실제로 갈 자리. 여러 대면 서로 겹치지 않게 흩어진 값이 들어온다.
        /// 임무 판정을 찍은 셀로 하는 이유는, 흩어진 자리가 마침 안 타는 셀이면
        /// "불을 찍었는데 단순 이동"이 되어 접근 거리 없이 불 속으로 들어가기 때문이다.
        /// </param>
        private string OrderTruck(FireGrid grid, FireTruck truck, Vector2Int cell,
                                  Vector2Int destination, bool useRoads, out bool dispatched, Vector2? exact = null)
        {
            dispatched = false;
            for (int i = 1; i < stations.Count; i++)
                if (stations[i] is { HasGarageAccess: true } garage && garage.GarageFootprint.Contains(destination))
                    destination = garage.EntranceCell;
            bool onFire = IsOnFire(grid, cell);

            // 불을 찍었으면 사거리 끝에 세운다. 불 위로 몰고 들어가면 죽는다.
            // 도착하면 소방차가 알아서 자동 살수로 넘어가므로 별도 진화 명령이 필요 없다.
            float standoff = StandoffFor(grid, cell);

            // 도시 안은 도로 칸으로(2026-12-14). 불(건물 · 산불 칸)을 찍었으면 물이 닿는 사거리 안 도로 칸 중 이 차에 가장 가까운 칸,
            // 없으면 불에 가장 가까운 도로 칸까지 가서 멈춘다(알림 「도로에서 물이 닿지 않아요」). 빈 땅이면 찍은 점에 가장 가까운 도로 칸.
            bool outOfReach = false;
            if (grid.InCityCell(cell.x, cell.y) || grid.InCityCell(destination.x, destination.y))
            {
                Building burningBuilding = grid.Buildings?.AtCell(cell.x, cell.y) is { IsBurning: true } b ? b : null;
                bool standFound;
                Vector2Int road;
                bool inRange;
                if (burningBuilding != null)
                    standFound = grid.TryVehicleStandCell(burningBuilding.Footprint, false, grid.SprayRangeCells(config), truck.Position, out road, out inRange, burningBuilding);
                else if (onFire)
                    standFound = grid.TryVehicleStandCell(new RectInt(cell.x, cell.y, 1, 1), true, grid.SprayRangeCells(config), truck.Position, out road, out inRange);
                else
                {
                    inRange = true;
                    road = destination;
                    standFound = !grid.VehicleBlockedAt(destination.x, destination.y) ||
                                 grid.TryVehicleStandCell(new RectInt(destination.x, destination.y, 1, 1), true, 0f, truck.Position, out road, out _);
                }
                if (standFound && road != destination)
                {
                    destination = road;
                    standoff = .6f;
                }
                outOfReach = standFound && !inRange;
            }

            // 명령은 자동 후퇴보다 우선한다 — 위험을 감수할지는 플레이어가 정한다.
            // 다만 경로가 실제로 타는 셀을 관통하면 거부한다. 불 속으로 차를 몰 수는 없다.
            // 이 거부는 route가 null(직선)일 때만 걸린다 — 도로 경로(useRoads)는 A*가 셀을
            // 골라 주므로 여기서 안 본다. 벤치를 도로 경로로 옮기면서 그 사실을 확인했고
            // 따로 검사하지 않기로 했다(2026-09-15).
            IReadOnlyList<Vector2Int> route = Route(grid, truck.RouteStart, destination, useRoads);
            Vector2 arrival = new Vector2(destination.x + 0.5f, destination.y + 0.5f);
            if (route == null && !grid.IsPathClearOfFire(truck.Position, arrival))
                return $"{truck.Name}: 그 직선 경로가 불을 통과한다 — 우회하거나 도로로 갈 것";

            // 담당 구역은 이 차가 실제로 선 자리로 잡힌다. OrderMove가 그렇게 한다.
            // 불이 아닌 곳을 찍은 정확한 점이 있으면(지도 우클릭 · 2026-12-14) 칸 중심 대신 그 점 — 도시 안 도로 밖이면 가장 가까운 도로 칸 안의 가장 가까운 점.
            if (exact is Vector2 aimPoint && !onFire)
            {
                Vector2 point = destination == Vector2Int.FloorToInt(aimPoint) ? aimPoint : ClosestPointIn(destination, aimPoint);
                truck.OrderMovePoint(destination, point, route, .05f);
                dispatched = true;
                return $"{truck.Name}: ({point.x:F1},{point.y:F1})로 이동";
            }
            truck.OrderMove(destination, route, standoff);
            dispatched = true;

            if (outOfReach) return $"{truck.Name}: 도로에서 물이 닿지 않아요 — 가장 가까운 도로 칸({destination.x},{destination.y})에서 멈춥니다";
            if (!onFire) return $"{truck.Name}: ({destination.x},{destination.y})로 이동";
            if (grid.Buildings?.AtCell(cell.x, cell.y) is { IsBurning: true } building)
                return $"{truck.Name}: 불난 건물({cell.x},{cell.y}) 사거리 배치 — 도착 후 자동 살수 [세기 {building.Intensity:F0}]";

            // 한 칸(등급 하나)을 내리는 물과 완전히 끄는 물을 같이 보여준다 — 극한도 내려가지만 큰 칸이다.
            FireIntensityGrade grade = grid.GradeAt(cell.x, cell.y);
            return $"{truck.Name}: ({cell.x},{cell.y}) 사거리 배치 — 도착 후 자동 살수 " +
                   $"[{FireIntensityNames.Of(grade)}, 한 단계 {config.SuppressionWaterFor(grade):N0}L · " +
                   $"끄는 데 {grid.RemainingWaterLitresAt(cell.x, cell.y):N0}L]";
        }

        /// <summary>
        /// 건물을 찍은 소방차들의 설 자리(2026-12-14 → 2026-12-17) — 새 배분(<see cref="AllocateParkSpots"/>)의 칸만 돌려주는 옛 모양. 검사 · 실행기용.
        /// </summary>
        public Dictionary<FireTruck, (Vector2Int stand, bool inRange)> AssignBuildingStands(FireGrid grid, Building building)
        {
            var result = new Dictionary<FireTruck, (Vector2Int, bool)>();
            foreach (var pair in AssignBuildingSpots(grid, building)) result[pair.Key] = (pair.Value.Cell, pair.Value.InRange);
            return result;
        }

        private bool ClickedOtherGarage(Vector2Int cell)
        {
            for (int i = 1; i < stations.Count; i++)
                if (stations[i] is { HasGarageAccess: true } garage && garage.GarageFootprint.Contains(cell)) return true;
            return false;
        }

        private string OrderTruckToBuilding(FireGrid grid, FireTruck truck, Building building, ParkSpot spot)
        {
            truck.OrderToBuildingPoint(building, spot.Cell, spot.Point, Route(grid, truck.RouteStart, spot.Cell, true), !spot.InRange);
            Vector2Int at = building.Footprint.position;
            if (truck is WaterTender) return $"{truck.Name}: 건물({at.x},{at.y}) 앞으로 — 30m 안에서 쏘는 차에 물 대주기";
            if (!spot.InRange) return $"{truck.Name}: 도로에서 물이 닿지 않아요 — 가장 가까운 도로({spot.Point.x:F1},{spot.Point.y:F1})에서 멈춥니다";
            return building.IsBurning
                ? $"{truck.Name}: 불난 건물({at.x},{at.y}) 앞 연석({spot.Point.x:F1},{spot.Point.y:F1})으로 — 도착하면 자동 살수 [세기 {building.Intensity:F0}]"
                : $"{truck.Name}: 건물({at.x},{at.y}) 앞 연석({spot.Point.x:F1},{spot.Point.y:F1})으로 이동";
        }

        /// <summary>도시 지도에서 땅을 찍은 이동(2026-12-17) — 정해진 점에 정확히 선다. 불이면 15m 안까지 다가가 도착한 뒤 자동 살수.</summary>
        private string OrderTruckToSpot(FireGrid grid, FireTruck truck, Vector2Int cell, ParkSpot spot, bool onFire)
        {
            truck.OrderMovePoint(spot.Cell, spot.Point, Route(grid, truck.RouteStart, spot.Cell, true), .05f);
            if (!onFire || truck is WaterTender) return $"{truck.Name}: ({spot.Point.x:F1},{spot.Point.y:F1})로 이동";
            if (!spot.InRange) return $"{truck.Name}: 도로에서 물이 닿지 않아요 — 가장 가까운 도로({spot.Point.x:F1},{spot.Point.y:F1})에서 멈춥니다";
            FireIntensityGrade grade = grid.GradeAt(cell.x, cell.y);
            return $"{truck.Name}: ({cell.x},{cell.y}) 15m 안까지 — 도착 후 자동 살수 " +
                   $"[{FireIntensityNames.Of(grade)}, 한 단계 {config.SuppressionWaterFor(grade):N0}L · 끄는 데 {grid.RemainingWaterLitresAt(cell.x, cell.y):N0}L]";
        }

        /// <summary>
        /// 명시적 살수 명령. 대상 셀이 미착화면 예방 살수, 불붙었으면
        /// 직접공격으로 자동 갈린다.
        ///
        /// <b>물을 쓰는 유일한 경로가 아니다 — 넷 중 하나다.</b>
        ///   FireTruck.Tick           298  방어 살수. 위험 구역이면 명령 없이 자동
        ///   FireTruck.TickAuto       405  자동 태세. 사거리 안 불을 스스로 뿌린다
        ///   FireTruck.TickSlowSpread 463  확산 억제(간접공격)
        ///   FireTruck.TickPreventive 558  <b>이 명령</b>으로 들어온 살수
        /// 물 소모를 세거나 「살수 중」을 화면에 그릴 때 넷을 같이 볼 것 —
        /// 셋은 이 함수를 안 지난다.
        /// </summary>
        public string CommandSpray(FireGrid grid, Vector2Int cell)
        {
            foreach (Unit unit in selected)
            {
                if (unit is not FireTruck truck || truck.Lost || truck is WaterTender) continue;

                truck.OrderPreventiveSpray(cell, Route(grid, truck.RouteStart, cell, true));

                bool preventive = grid.InBounds(cell.x, cell.y) &&
                                  grid.GetCell(cell.x, cell.y).state == CellState.Unburnt;
                return $"{truck.Name}: ({cell.x},{cell.y}) " +
                       (preventive ? "예방 살수" : "직접공격");
            }

            return "살수는 소방차를 선택해야 한다.";
        }

        /// <summary>
        /// 목표 지점 둘레로 소방차를 흩어 놓는다.
        ///
        /// 대형(隊形)을 정하지 않는다. 목표에서 가까운 칸부터 훑어 조건을 만족하는
        /// 첫 칸을 주는 것이 전부다 — 줄이나 원 같은 모양을 강요하면 지형이 그 모양을
        /// 허락하지 않는 자리에서 전부 어그러진다. 결과적으로 목표를 중심으로
        /// 겹치지 않게 뭉쳐 서고, 그 이상은 지형이 정한다.
        ///
        /// 조건은 셋이다.
        ///   설 수 있는 자리인가(하천·불 위가 아닌가)
        ///   이미 배분된 자리와 최소 간격 이상 떨어졌는가
        ///   명령을 안 받은 다른 유닛(헬기 포함)과도 떨어졌는가
        ///
        /// 못 찾으면 찍은 칸을 그대로 준다. 명령을 무시하는 것보다는 겹치는 게 낫다.
        /// </summary>
        private Dictionary<FireTruck, Vector2Int> SpreadTargets(FireGrid grid, Vector2Int centre)
        {
            var movers = new List<FireTruck>();
            foreach (Unit unit in selected)
                if (unit is FireTruck { Lost: false } truck) movers.Add(truck);

            var assignment = new Dictionary<FireTruck, Vector2Int>();
            if (movers.Count == 0) return assignment;

            float spacing = config.UnitSpacingCells;
            if (spacing <= 0f)
            {
                // 분산을 끈 상태. 예전 동작 그대로 전부 한 점으로 간다.
                foreach (FireTruck truck in movers) assignment[truck] = centre;
                return assignment;
            }

            // 명령을 안 받는 유닛은 제자리에 남으므로 그 자리를 피해야 한다.
            // 헬기도 여기 들어간다 — 지상에 표식이 겹치는 것은 소방차끼리와 똑같다.
            var occupied = new List<Vector2>();
            foreach (Unit unit in units)
            {
                if (unit.Lost) continue;
                if (unit is FireTruck truck && movers.Contains(truck)) continue;
                occupied.Add(unit.Position);
            }

            // 가까운 칸부터. 인원수에 맞춰 반경을 잡되 최소 여유는 둔다.
            int radius = Mathf.CeilToInt(spacing * Mathf.Sqrt(movers.Count) + spacing) + 2;

            // 목표에 가까운 차부터 배분한다. 모양을 정하는 게 아니라 순서만 정하는 것이다 —
            // 먼 차가 먼저 좋은 자리를 가져가면 서로 경로가 엇갈려 이동이 길어진다.
            movers.Sort((a, b) =>
                Vector2.SqrMagnitude(a.Position - CellCentre(centre))
                       .CompareTo(Vector2.SqrMagnitude(b.Position - CellCentre(centre))));

            float spacingSqr = spacing * spacing;

            foreach (FireTruck truck in movers)
            {
                Vector2Int best = centre;
                bool found = false;

                for (int ring = 0; ring <= radius && !found; ring++)
                {
                    for (int oy = -ring; oy <= ring && !found; oy++)
                    {
                        for (int ox = -ring; ox <= ring; ox++)
                        {
                            // 링의 테두리만 본다. 안쪽은 앞 링에서 이미 봤다.
                            if (ring > 0 && Mathf.Abs(ox) != ring && Mathf.Abs(oy) != ring) continue;

                            var candidate = new Vector2Int(centre.x + ox, centre.y + oy);
                            if (!CanStandAt(grid, candidate)) continue;

                            Vector2 point = CellCentre(candidate);
                            if (TooClose(point, occupied, spacingSqr)) continue;

                            best = candidate;
                            found = true;
                            break;
                        }
                    }
                }

                assignment[truck] = best;
                occupied.Add(CellCentre(best));
            }

            return assignment;
        }

        /// <summary>
        /// 헬기 목표를 서로 떨어뜨린다. 소방차와 같은 간격을 쓰되 설 수 있는
        /// 자리인지는 안 본다 — 날아가서 물을 붓는 것이라 하천 위도 상관없다.
        /// </summary>
        private Dictionary<Aircraft, Vector2Int> SpreadAircraftTargets(FireGrid grid,
                                                                      Vector2Int centre)
        {
            var movers = new List<Aircraft>();
            foreach (Unit unit in selected)
                if (unit is Aircraft { Lost: false, UsesLine: false } heli) movers.Add(heli);

            var assignment = new Dictionary<Aircraft, Vector2Int>();
            if (movers.Count == 0) return assignment;

            float spacing = config.UnitSpacingCells;
            if (spacing <= 0f)
            {
                foreach (Aircraft heli in movers) assignment[heli] = centre;
                return assignment;
            }

            var taken = new List<Vector2>();
            float spacingSqr = spacing * spacing;
            int radius = Mathf.CeilToInt(spacing * Mathf.Sqrt(movers.Count) + spacing) + 2;

            foreach (Aircraft heli in movers)
            {
                Vector2Int best = centre;
                bool found = false;

                for (int ring = 0; ring <= radius && !found; ring++)
                {
                    for (int oy = -ring; oy <= ring && !found; oy++)
                    {
                        for (int ox = -ring; ox <= ring; ox++)
                        {
                            if (ring > 0 && Mathf.Abs(ox) != ring && Mathf.Abs(oy) != ring) continue;

                            var candidate = new Vector2Int(centre.x + ox, centre.y + oy);
                            if (!grid.InBounds(candidate.x, candidate.y)) continue;

                            if (TooClose(CellCentre(candidate), taken, spacingSqr)) continue;

                            best = candidate;
                            found = true;
                            break;
                        }
                    }
                }

                assignment[heli] = best;
                taken.Add(CellCentre(best));
            }

            return assignment;
        }

        private static Vector2 CellCentre(Vector2Int cell) =>
            new Vector2(cell.x + 0.5f, cell.y + 0.5f);

        private static bool TooClose(Vector2 point, List<Vector2> taken, float spacingSqr)
        {
            foreach (Vector2 other in taken)
                if (Vector2.SqrMagnitude(point - other) < spacingSqr) return true;
            return false;
        }

        /// <summary>
        /// 소방차가 설 수 있는 칸인가. 하천에는 못 들어가고 타는 셀 위에도 못 선다.
        /// 경로탐색은 하천을 비싼 칸으로만 볼 뿐 막지 않으므로, 목적지 판정은 여기서 한다.
        /// </summary>
        private static bool CanStandAt(FireGrid grid, Vector2Int cell)
        {
            if (!grid.InBounds(cell.x, cell.y)) return false;

            Cell data = grid.GetCell(cell.x, cell.y);
            if (data.isWater) return false;

            return data.state is not (CellState.Burning or CellState.Igniting);
        }

        /// <summary>도로 우선 경로. 직선 모드면 경로 없이 목표만 준다.</summary>
        /// <summary>
        /// 고른 소방차를 저마다 가장 가까운 급수 지점(소화전 · 급수지 · 물탱크)으로 보내 채운다(명령 칸 「급수」 · 도시 화재 1단계).
        /// 보낸 대수를 돌려준다. 소실 · 보관 · 훈련 중인 차는 뺀다.
        /// </summary>
        public int CommandRefillNearest(FireGrid grid)
        {
            int sent = 0;
            foreach (Unit unit in selected)
            {
                if (unit is not FireTruck { Lost: false, IsStored: false, IsTraining: false } truck) continue;
                WaterPoint best = null;
                float bestDistance = float.MaxValue;
                foreach (WaterPoint point in waterPoints)
                {
                    float d = Vector2.Distance(truck.Position, point.Center);
                    if (d >= bestDistance || (point.IsHydrant && !truck.HydrantFree(grid, point))) continue;   // 소화전 하나에 차 한 대
                    bestDistance = d;
                    best = point;
                }
                if (best == null) continue;
                truck.OrderRefill(best, Route(grid, truck.RouteStart, best.Cell, true));
                sent++;
            }
            return sent;
        }

        private IReadOnlyList<Vector2Int> Route(FireGrid grid, Vector2Int from, Vector2Int to, bool useRoads)
        {
            // 도시 안은 더블 우클릭(직선)도 도로로 간다(2026-12-14) — 바퀴 달린 지상 장비는 도시 안 도로 밖 칸을 못 밟는다.
            if (!useRoads && !(grid.InCityCell(from.x, from.y) || grid.InCityCell(to.x, to.y))) return null;
            return pathfinder.FindPath(grid, config, from, to);
        }

        /// <summary>칸 안(가장자리 0.05칸 안쪽)에서 point에 가장 가까운 점 — 도로 밖을 찍으면 가장 가까운 도로 칸 위의 정확한 점.</summary>
        private static Vector2 ClosestPointIn(Vector2Int cell, Vector2 point) =>
            new(Mathf.Clamp(point.x, cell.x + .05f, cell.x + .95f), Mathf.Clamp(point.y, cell.y + .05f, cell.y + .95f));

        /// <summary>지상 장비가 갈 칸 — 도시 안 도로 밖이면 그 점에 가장 가까운 도로 칸(2026-12-14). 그 밖은 그대로.</summary>
        private static Vector2Int NearestVehicleCell(FireGrid grid, Vector2Int cell, Vector2 from) =>
            grid.VehicleBlockedAt(cell.x, cell.y) &&
            grid.TryVehicleStandCell(new RectInt(cell.x, cell.y, 1, 1), true, 0f, from, out Vector2Int road, out _) ? road : cell;

        internal static bool IsOnFire(FireGrid grid, Vector2Int cell)
        {
            CellState state = grid.InBounds(cell.x, cell.y)
                ? grid.GetCell(cell.x, cell.y).state : CellState.Burnt;
            return state is CellState.Burning or CellState.Igniting or CellState.Smouldering ||
                   (grid.Buildings != null && grid.InBounds(cell.x, cell.y) && grid.Buildings.IsBurningCell(cell.y * grid.Width + cell.x));
        }

        /// <summary>
        /// 찍은 셀에서 얼마나 떨어져 서나. 불이면 <b>사거리 끝</b>(SprayRangeCells 10), 빈 땅이면 0.6셀(그 자리).
        /// 규칙의 주인은 여기 하나다 — DispatchPathProbe도 이걸 부른다(복제본은 2026-09-16에 없앴다).
        ///
        /// [이력 — 같은 식으로 되돌리기 전에 읽을 것]
        ///   9셀(사거리 × 0.9) 고정 → 「위험 반경 + approachMarginCells(2)를 minApproachCells(3)~사거리로 자름」
        ///   (99071ba, 8/17) → 사거리(2026-09-16).
        ///   위험 반경 식은 「위험 구역에 들어가면 전진 금지」 세계(8/17)에서 「반경 밖에 세워야 다가갔다 물러나기를
        ///   안 반복한다」로 만든 것이다. 그 전제는 18f285c(8/20, 자동 후퇴 제거)에서 사라졌다 — 지금 자동 태세는
        ///   「목표가 사거리 밖이면 다가간다」뿐이고 물러서는 규칙이 없다(FireTruck.TickAuto). 살수 모델에는 거리 항이
        ///   없어(FireTruck.SprayAt) 사거리 안이면 같은 유량이 같은 셀에 들고, 거리가 관여하는 것은 위험도 상승뿐이다.
        ///   실측 — <b>비화를 끈</b> 짝 비교(Probe Standoff Pair · 시드 20·33·56 · 빠름15)에서 옛 식은 9셀 고정 대비
        ///   −13,399 · +437 · −258(차 위치 기준) · −10,050 · +180 · −540(소방서 고정 기준)이고, 사거리 10은 −109 · +1,002 · −683.
        ///   즉 옛 식은 작은 불에 3.5~8셀로 붙는 시드에서 손해였고(20: 진화 1,387 → 1,009 · 극한 목표 살수 48% → 69%),
        ///   9와 10은 같은 값이다. e867891 커밋 메시지의 「격차는 목표 결합이 만든다」는 비화를 켠 채 잰 값의 오독이었다 —
        ///   비화가 켜지면 셀 하나 다른 움직임이 판 전체를 다시 굴린다(±50,000). CLAUDE.md standoff 절.
        ///   approachMarginCells · minApproachCells는 소비처 0이 됐다 — CLAUDE.md 「애셋에 있고 코드에 있는데 실행되지 않는 것」.
        /// </summary>
        public float StandoffFor(FireGrid grid, Vector2Int cell) =>
            IsOnFire(grid, cell) ? grid.SprayRangeCells(config) : 0.6f;

        /// <summary>
        /// 벤치용 — 플레이어 우클릭(CommandAt → OrderTruck)과 <b>같은 함수</b>를 지난다:
        /// 도로 A* 경로 · standoff 사거리(StandoffFor) · 불 관통 거부(직선일 때만).
        /// 벤치 소방차가 route null 직선·standoff 9로 돌던 것을 게임과 같게 옮긴 자리다 —
        /// 벤치의 뜻은 게임을 재는 것이라서다. 선택 목록을 안 거치므로 SpreadTargets(분산)는 없다.
        /// </summary>
        public string OrderTruckForBench(FireGrid grid, FireTruck truck, Vector2Int cell, bool useRoads) =>
            OrderTruck(grid, truck, cell, cell, useRoads, out _);

        /// <summary>
        /// 벤치용 — 전환 실측 ②(경로만 사람 식, standoff는 벤치 값) 전용. 도로 A* 경로만 돌려준다.
        /// 게임 코드는 이것을 안 쓴다.
        /// </summary>
        public IReadOnlyList<Vector2Int> RouteForBench(FireGrid grid, Vector2Int from, Vector2Int to, bool useRoads) =>
            Route(grid, from, to, useRoads);

        /// <summary>
        /// <summary>
        /// 선으로 뿌리는 기체(SEAT·대형 공중급수기·스쿠퍼)가 선택돼 있는지. 우드래그의 의미를 가른다.
        /// </summary>
        public bool HasLineAircraftSelected
        {
            get
            {
                foreach (Unit unit in selected)
                    if (unit is Aircraft { Lost: false, UsesLine: true }) return true;
                return false;
            }
        }

        /// <summary>
        /// 우드래그로 그은 경로를 고정익 살포 선으로 넘긴다.
        ///
        /// 같은 드래그지만 싣는 것이 다르다 — SEAT는 지연제라 안 탄 곳을 못 타게 하고,
        /// LAT는 물이라 지금 타는 화선을 적신다. 그래서 어디에 긋느냐도 달라진다.
        /// 방화선과 달리 불 위를 지나도 거부하지 않는다.
        ///
        /// <b>스쿠퍼는 곧은 수면 구간이 지도에 있어야 선을 받는다.</b> 없으면 스쿠퍼만 거부하고 이유를
        /// <paramref name="refusal"/>에 돌려준다 — 같이 고른 SEAT·대형 공중급수기는 그대로 받는다. 거부는 명령이
        /// 아니므로 돌려주는 메시지에 안 든다(부른 쪽이 메시지가 있을 때만 「명령 냄」으로 센다).
        /// </summary>
        public string CommandAerialLine(FireGrid grid, IReadOnlyList<Vector2Int> cells, out string refusal)
        {
            refusal = null;
            var messages = new List<string>();
            bool scooperRefused = false;
            if (OnlyHighRiseUnder(grid, cells) && selected.Exists(u => u is Aircraft { Lost: false, UsesLine: true }))
            {
                refusal = HighRiseAirRefusal;
                return null;
            }

            foreach (Unit unit in selected)
            {
                if (unit is not Aircraft { Lost: false, UsesLine: true } craft) continue;

                if (craft.IsScooper && grid.ScoopRuns(config.ScooperMinRunCells).Count == 0)
                {
                    scooperRefused = true;
                    continue;
                }

                bool waiting = craft.Activity == AircraftActivity.Loading;
                craft.OrderLine(cells);

                string what = craft.CarriesRetardant ? "지연제 살포"
                    : craft.IsScooper ? "라인 살수를 되풀이(급수 → 투하)"
                    : "라인 살수";
                messages.Add(waiting
                    ? $"{craft.Name}: {cells.Count}셀 예약 — {craft.ReadyInGameMinutes:F0}분 뒤 출격"
                    : $"{craft.Name}: {cells.Count}셀 {what}");
            }

            if (scooperRefused) refusal = ScooperRefusal(grid);

            return messages.Count > 0 ? string.Join(" / ", messages) : null;
        }

        // ── 고층 불에는 항공기가 안 간다(2026-12-25 · claude/aircraft-check) ──
        public const string HighRiseAirRefusal = "고층 불은 항공기로 끌 수 없어요 · 사다리차나 소방차를 보내세요";

        /// <summary>지난 <c>CommandAt</c>이 고른 헬기를 안 보냈으면 그 까닭(화면 안내). 아니면 null.</summary>
        public string AirRefusal { get; private set; }

        /// <summary>찍은 칸에서 항공기 물이 듣는 타는 건물. 그 칸에 타는 것이 고층뿐이면 highRiseOnly.</summary>
        private static Building AerialTargetAt(FireGrid grid, Vector2Int cell, out bool highRiseOnly)
        {
            highRiseOnly = false;
            if (!grid.CityControls || grid.Buildings == null || !grid.InBounds(cell.x, cell.y)) return null;
            Building first = grid.Buildings.AtCell(cell.x, cell.y), second = grid.Buildings.SecondAtCell(cell.x, cell.y);
            if (first is { IsBurning: true, HighRise: false }) return first;
            if (second is { IsBurning: true, HighRise: false }) return second;
            highRiseOnly = first is { IsBurning: true } || second is { IsBurning: true };
            return null;
        }

        /// <summary>선 아래에 타는 것이 고층 건물뿐인가 — 낮은 불 · 산불이 하나라도 있거나 타는 것이 없으면(미리 적시기) 거짓.</summary>
        private bool OnlyHighRiseUnder(FireGrid grid, IReadOnlyList<Vector2Int> cells)
        {
            if (!grid.CityControls || grid.Buildings == null) return false;
            bool high = false;
            int half = Mathf.Max(0, config.LatLineWidth / 2);
            foreach (Vector2Int c in cells)
                for (int y = c.y - half; y <= c.y + half; y++)
                    for (int x = c.x - half; x <= c.x + half; x++)
                    {
                        if (!grid.InBounds(x, y)) continue;
                        if (AerialTargetAt(grid, new Vector2Int(x, y), out bool only) != null) return false;
                        if (only) high = true;
                        else if (grid.GetCell(x, y).state is CellState.Burning or CellState.Igniting or CellState.Smouldering) return false;
                    }
            return high;
        }

        /// <summary>헬기 여러 대가 한 건물 불에 — 물이 그 건물에 닿는(투하 반경 안) 칸 가운데 서로 가장 떨어진 곳을 하나씩. 전에는 4칸씩 흩어 둘째 헬기 물이 빗나갔다.</summary>
        private Dictionary<Aircraft, Vector2Int> SpreadOverBuilding(FireGrid grid, Building building, Vector2Int cell)
        {
            var assignment = new Dictionary<Aircraft, Vector2Int>();
            var spots = new List<Vector2Int>();
            float reach = config.AerialDropRadiusCells - .25f;
            RectInt f = building.Footprint;
            int margin = Mathf.CeilToInt(config.AerialDropRadiusCells);
            for (int y = f.yMin - margin; y < f.yMax + margin; y++)
                for (int x = f.xMin - margin; x < f.xMax + margin; x++)
                    if (grid.InBounds(x, y) && BuildingFires.DistanceTo(building, CellCentre(new Vector2Int(x, y))) <= reach) spots.Add(new Vector2Int(x, y));
            var taken = new List<Vector2Int>();
            foreach (Unit unit in selected)
            {
                if (unit is not Aircraft { Lost: false, UsesLine: false } heli) continue;
                Vector2Int best = cell;
                float bestGap = -1f;
                if (taken.Count > 0)
                    foreach (Vector2Int spot in spots)
                    {
                        float gap = float.MaxValue;
                        foreach (Vector2Int t in taken) gap = Mathf.Min(gap, (spot - t).sqrMagnitude);
                        if (gap > bestGap) { bestGap = gap; best = spot; }
                    }
                taken.Add(best);
                assignment[heli] = best;
            }
            return assignment;
        }

        /// <summary>
        /// 스쿠퍼 명령을 거부하는 이유 한 줄 — 화면에 그대로 뜬다. 수면이 아예 없는 지도와, 수면은 있으나 곧게
        /// 이어진 곳이 모자란 지도를 갈라 적는다(전자는 지도의 문제, 후자는 하천이 너무 굽은 것이다).
        /// </summary>
        private string ScooperRefusal(FireGrid grid)
        {
            float need = config.ScooperMinRunCells;
            float longest = grid.LongestStraightWater();

            return longest <= 0f
                ? "스쿠퍼 명령 거부 — 이 지도에는 물을 퍼 올릴 수면(강·호수)이 없다."
                : $"스쿠퍼 명령 거부 — 물을 퍼 올리려면 수면이 곧게 {need:F1}셀 이상 이어진 구간이 있어야 하는데, " +
                  $"이 지도에서 가장 긴 곧은 수면은 {longest:F1}셀이다.";
        }

        /// 우드래그. 선택된 유닛에게 그 경로를 방화선으로 파게 한다.
        /// 불도저가 섞여 있으면 불도저를 우선한다 — 10배 빠르므로 대원에게 시키면 낭비다.
        /// </summary>
        public string CommandFirebreak(IReadOnlyList<Vector2Int> path)
        {
            foreach (Unit unit in selected)
            {
                if (unit is not Bulldozer dozer || dozer.Lost) continue;
                dozer.OrderFirebreak(path);
                return $"{dozer.Name}: 방화선 {path.Count}셀 구축 시작 " +
                       $"(작업 {dozer.RemainingWorkSeconds(config):F0}초 + 이동)";
            }

            foreach (Unit unit in selected)
            {
                if (unit is not CrewSquad crew) continue;
                crew.OrderFirebreak(path);
                return $"{crew.Name}: 방화선 {path.Count}셀 구축 시작";
            }

            return "방화선은 대원 분대나 불도저를 선택해야 한다.";
        }

        /// <summary>탑승 반경 안의 가장 가까운 소방차. 없으면 null.</summary>
        private FireTruck FindTruckNear(FireGrid grid, Vector2Int cell)
        {
            var point = new Vector2(cell.x + 0.5f, cell.y + 0.5f);
            FireTruck best = null;
            float bestDistance = config.BoardingRadiusCells;

            foreach (FireTruck truck in trucks)
            {
                if (truck.Lost || truck.IsStored) continue;
                float distance = Vector2.Distance(truck.Position, point);
                if (distance > bestDistance) continue;
                bestDistance = distance;
                best = truck;
            }

            return best;
        }

        private WaterPoint FindWaterPointNear(FireGrid grid, Vector2Int cell)
        {
            var point = new Vector2(cell.x + 0.5f, cell.y + 0.5f);
            // 도시 지도의 소화전은 도로를 따라 촘촘하다 — 반경 4칸이면 도로 어디를 찍어도 급수가 돼 조금씩 옮기기가 안 된다(2026-12-14).
            // 소화전은 그 표시(작은 파란 점)를 찍었을 때만 급수로 읽는다. 시골 급수 지점 · 마을 물탱크는 그대로.
            float hydrantRadius = grid.CityControls ? config.CityHydrantClickRadiusCells : config.WaterPointRadiusCells;
            foreach (WaterPoint waterPoint in waterPoints)
                if (Vector2.Distance(waterPoint.Center, point) <= (waterPoint.IsHydrant ? hydrantRadius : config.WaterPointRadiusCells)) return waterPoint;
            return null;
        }

        // ── 배치 ────────────────────────────────────────────────────
        /// <summary>새 편성을 유지하면서 살아남은 유닛의 현장 좌표만 이어 붙인다.</summary>
        internal void RetainSurvivorPositions(UnitManager previous, System.Action<Unit, Unit> retainHeading)
        {
            bool SameHome(int previousTruck, int nextTruck) =>
                previous.truckHomes[previousTruck].Cell == truckHomes[nextTruck].Cell;

            void Restore(Unit oldUnit, Unit newUnit)
            {
                if (oldUnit.Lost) return;
                if (newUnit is FireTruck truck)
                {
                    truck.RestoreFieldPosition(oldUnit.Position);
                    truck.RestoreReturnFire(((FireTruck)oldUnit).ReturnBuildingId);
                }
                else newUnit.Position = oldUnit.Position;
                retainHeading?.Invoke(oldUnit, newUnit);
            }

            for (int i = 0; i < previous.trucks.Count && i < trucks.Count; i++)
                if (SameHome(i, i)) Restore(previous.trucks[i], trucks[i]);

            for (int i = 0; i < previous.crews.Count && i < crews.Count; i++)
                if (SameHome(i % previous.trucks.Count, i % trucks.Count)) Restore(previous.crews[i], crews[i]);

            for (int i = 0; i < previous.dozers.Count && i < dozers.Count; i++)
                Restore(previous.dozers[i], dozers[i]);

            for (int i = 0; i < previous.ladders.Count && i < ladders.Count; i++)
                Restore(previous.ladders[i], ladders[i]);
            for (int i = 0; i < previous.tenders.Count && i < tenders.Count; i++)
                Restore(previous.tenders[i], tenders[i]);

            if (aircraft.Exists(craft => craft.HomeStation != null))
            {
                foreach (Aircraft craft in aircraft)
                {
                    Aircraft old = previous.aircraft.Find(unit => unit.Kind == craft.Kind && unit.FleetOrdinal == craft.FleetOrdinal);
                    if (old != null && !old.Lost && old.HomeStation?.AirStationId == craft.HomeStation?.AirStationId)
                    {
                        craft.ContinueFrom(old);
                        retainHeading?.Invoke(old, craft);
                    }
                }
                return;
            }
            foreach (AircraftKind kind in System.Enum.GetValues(typeof(AircraftKind)))
            {
                int oldIndex = previous.aircraft.FindIndex(craft => craft.Kind == kind);
                int newIndex = aircraft.FindIndex(craft => craft.Kind == kind);
                while (oldIndex >= 0 && oldIndex < previous.aircraft.Count && previous.aircraft[oldIndex].Kind == kind &&
                       newIndex >= 0 && newIndex < aircraft.Count && aircraft[newIndex].Kind == kind)
                    Restore(previous.aircraft[oldIndex++], aircraft[newIndex++]);
            }
        }

        private void Spawn(FireGrid grid, bool stationStorage, bool airBases)
        {
            PlaceWaterPoints(grid);

            // 소방차는 소방서에서 대기한다. 출동 명령을 받아야 움직인다.
            Station = new Game.FireStation(grid);
            stations.Add(Station);
            if (profile != null)
            {
                foreach (Vector2Int entrance in profile.Garages)
                {
                    Game.FireStation garage = GetGarageSites(grid).Find(site => site.Cell == entrance);
                    stations.Add(garage);
                    if (garage != null) pathfinder.AddGarageConnector(garage);
                }
            }
            Vector2 start = Station.Center;

            var rng = new System.Random(config.Seed ^ 0x5EED);

            // 상점에서 산 만큼 대수가 늘어난다. 프로필이 없으면(측정 도구 등) SimConfig 값 그대로.
            int truckCount = profile != null ? profile.TruckCountFor(config) : config.TruckCount;
            int crewCount = profile != null ? profile.CrewSquadCount : 1;

            // 여러 대를 같은 자리에 겹쳐 놓으면 클릭으로 못 고른다. 조금씩 벌려 놓는다.
            var parked = new int[stations.Count];
            for (int i = 0; i < truckCount; i++)
            {
                int station = profile?.TruckStationOf(i) ?? 0;
                if (station >= stations.Count || station < 0 || stations[station] == null) station = 0;
                int slot = parked[station]++;
                Game.FireStation home = stations[station];
                truckHomes.Add(home);
                Vector2 position = station == 0
                    ? stationStorage ? start : start + new Vector2((slot % 3) * 4f - 4f, (slot / 3) * 4f)
                    : home.ParkingPosition(slot, profile.GarageCapacity);
                var truck = new FireTruck(position, config, rng, waterPoints, pathfinder, profile,
                                          station != 0 && home.HasGarageAccess ? home : null,
                                          stationStorage ? home : null);
                truck.MakeNameUnique(trucks);   // 호출부호는 무작위로 뽑으므로 겹칠 수 있다 — 겹치면 다음 빈 번호로(2026-12-17)
                trucks.Add(truck);
                groundTrucks.Add(truck);
                truck.Peers = groundTrucks;     // 사다리차가 없으면 trucks와 같은 차들 · 같은 순서(2026-12-20)
                truck.PeerIndex = groundTrucks.Count - 1;
                units.Add(truck);
            }

            Truck = trucks[0];

            // 분대는 소방서 앞마당에 <b>내려서</b> 대기한다. 판이 열리자마자 보이고
            // 드래그로 잡히고 바로 명령이 되어야 한다 — 차 안에서 시작하면 몸통을
            // 안 그리고 박스 선택에서도 빠져서, 소방차를 두 번 클릭해 순환시켜야만
            // 존재를 알 수 있었다.
            //
            // 소속 차는 그대로 물려 준다. 도보 1.2셀/초로는 현장에 못 가므로
            // 차에 태워 옮기는 것이 여전히 기본 이동 수단이다(소방차 우클릭 →
            // OrderBoard). 한 차에 몰아 태우면 그 차가 소실될 때 전원을 잃으므로
            // 나눠 붙이는 것도 그대로다.
            //
            // 자리는 소방차 줄(+y 쪽) 반대편으로 뺀다. 겹쳐 놓으면 클릭으로 못 고른다.
            for (int i = 0; i < crewCount; i++)
            {
                int carrierIndex = i % trucks.Count;
                FireTruck carrier = trucks[carrierIndex];
                Game.FireStation home = truckHomes[carrierIndex];
                string label = crewCount > 1 ? $"대원 분대 {i + 1}" : "대원 분대";
                var offset = new Vector2((i % 3) * 3f - 3f, -4f - (i / 3) * 3f);

                Vector2 position = home == Station ? start + offset : carrier.Position + offset * 0.25f;
                crews.Add(new CrewSquad(position, carrier, 4, rng, profile, label));
            }

            // 순서가 중요하다. 소방차를 먼저 갱신해야 탑승한 대원이 같은 틱에 따라온다.
            foreach (CrewSquad crew in crews) units.Add(crew);

            // 불도저는 사야만 생긴다. 소방서 옆에서 대기한다.
            int dozerCount = profile != null ? profile.DozerCount : 0;
            for (int i = 0; i < dozerCount; i++)
            {
                var offset = new Vector2(-6f, i * 3f - 3f);
                string label = dozerCount > 1 ? $"불도저 {i + 1}" : "불도저";
                Vector2 spot = start + offset;
                // 도시 v2(2026-12-14) — 본부가 광장이 아니라 길가에 있어 옆자리가 남의 대지일 수 있다. 도시 안 도로 밖이면 가장 가까운 도로 칸 가운데에 둔다
                // (그대로 두면 첫 명령에 대지를 가로질러 도로로 나온다). 숲 지도 · 옛 도시는 칸이 막히지 않아 그대로다.
                Vector2Int spotCell = Vector2Int.FloorToInt(spot);
                if (grid.VehicleBlockedAt(spotCell.x, spotCell.y))
                    spot = NearestVehicleCell(grid, spotCell, start) + new Vector2(.5f, .5f);
                var dozer = new Bulldozer(spot, rng, profile, label) { Pathfinder = pathfinder };
                dozers.Add(dozer);
                units.Add(dozer);
            }

            // 사다리차(2026-12-20) — 사야만 생긴다. 본부 소속(본부 차고에서 대기 · 충전). 이름 · 자리는 따로 뽑는다 —
            // 소방차 · 대원 · 불도저가 쓰는 난수 흐름(rng)을 건드리지 않게(사다리차가 없을 때 모든 것이 전과 같다).
            int ladderCount = profile != null ? profile.LadderTruckCount : 0;
            for (int i = 0; i < ladderCount; i++)
            {
                int slot = parked[0]++;
                Vector2 position = stationStorage ? start : start + new Vector2((slot % 3) * 4f - 4f, (slot / 3) * 4f);
                var ladder = new LadderTruck(position, config, new System.Random(config.Seed ^ (0x1ADD + i)), waterPoints, pathfinder, i + 1,
                                             profile, null, stationStorage ? Station : null);
                ladders.Add(ladder);
                groundTrucks.Add(ladder);
                ladder.Peers = groundTrucks;
                ladder.PeerIndex = groundTrucks.Count - 1;
                units.Add(ladder);
            }

            // 급수차(2026-12-23) — 사야만 생긴다. 본부 소속. 난수는 따로(다른 유닛의 흐름을 안 건드린다).
            int tenderCount = profile != null ? profile.WaterTenderCount : 0;
            for (int i = 0; i < tenderCount; i++)
            {
                int slot = parked[0]++;
                Vector2 position = stationStorage ? start : start + new Vector2((slot % 3) * 4f - 4f, (slot / 3) * 4f);
                var tender = new WaterTender(position, config, new System.Random(config.Seed ^ (0x7E4D + i)), waterPoints, pathfinder, i + 1,
                                             profile, null, stationStorage ? Station : null);
                tenders.Add(tender);
                groundTrucks.Add(tender);
                tender.Peers = groundTrucks;
                tender.PeerIndex = groundTrucks.Count - 1;
                units.Add(tender);
            }

            if (airBases) SpawnStationAircraft(grid);
            else SpawnAircraft(start);
        }

        /// <summary>
        /// 항공기는 헬리패드·격납고에서 뜬다. 프로토타입에서는 소방서를 그 자리로 쓴다.
        /// 기지에서 적재하고 왕복하므로, 기지 위치가 곧 왕복 시간이다.
        /// </summary>
        private void SpawnAircraft(Vector2 basePosition)
        {
            if (profile == null) return;

            AddAircraft(AircraftKind.LightHeli, profile.LightHeliCount, basePosition);
            AddAircraft(AircraftKind.MediumHeli, profile.MediumHeliCount, basePosition);
            AddAircraft(AircraftKind.Seat, profile.SeatCount, basePosition);
            AddAircraft(AircraftKind.Lat, profile.LatCount, basePosition);
            AddAircraft(AircraftKind.Scooper, profile.ScooperCount, basePosition);
        }

        private void SpawnStationAircraft(FireGrid grid)
        {
            if (profile == null || !profile.HasAirStations) return;
            var parked = new Dictionary<int, int>();
            foreach (AircraftKind kind in Game.PlayerProfile.AircraftKinds)
            {
                int count = profile.AircraftCount(kind);
                for (int ordinal = 0; ordinal < count; ordinal++)
                {
                    int home = profile.AircraftStationOf(kind, ordinal);
                    if (!profile.StationAcceptsAircraft(home, kind)) continue;
                    Game.FireStation site = GetAirSites(grid).Find(candidate => candidate.AirStationId == home);
                    if (site == null) continue;
                    parked.TryGetValue(home, out int slot);
                    parked[home] = slot + 1;
                    Vector2 along = site.AirAxisIsHorizontal ? Vector2.right : Vector2.down;
                    Vector2 across = new(-along.y, along.x);
                    Vector2 position = site.SiteCenter + (slot - .5f) * AircraftPadSpacingCells * along - .35f * across;
                    AddAircraftUnit(kind, position, count, ordinal, site);
                }
            }
        }

        /// <summary>
        /// 기지 주기 자리 간격(셀).
        ///
        /// 겹침 회피(<see cref="SimConfig.UnitSpacingCells"/>)보다 <b>넓게</b> 잡는다.
        /// 그래야 기지에 선 기체끼리는 그리기 보정이 0으로 남고, 보이는 자리와
        /// 클릭되는 자리가 같아진다 — 보정은 그리기 전용이라 클릭 판정(SelectAt)이
        /// 안 보는 값이다.
        ///
        /// 세 가지 하한을 넘어야 한다. 가장 큰 것이 클릭 반경이라 그것이 값을 정했다.
        ///
        ///   화면    가장 넓은 기체가 LAT으로 주익 48m = 54px(일반 줌 48셀 960m ·
        ///           1080p · 1.125px/m). LAT 둘이 나란히 서면 중심 간 (48+48)/2 =
        ///           48m를 넘어야 안 겹치고, 한 덩어리로 안 읽히려면 틈이 더 있어야
        ///           한다 → 2.4셀 + 여유
        ///   보정    <see cref="SimConfig.UnitSpacingCells"/>(4셀)보다 넓어야 그리기
        ///           보정이 0으로 남는다 → 4.5셀
        ///   클릭    FireSimRunner.unitPickRadiusCells(5셀)보다 넓어야 한 번 클릭에
        ///           이웃까지 같이 잡히지 않는다. 4.5셀에서는 실측으로 첫 클릭에
        ///           옆 기체가 잡혀 한 번 더 순환해야 했다 → 5.5셀
        ///
        /// 5.5셀 = 110m. LAT 둘 사이 틈이 62m = 70px 남는다.
        /// </summary>
        private float AircraftPadSpacingCells =>
            Mathf.Max(5.5f, config.UnitSpacingCells + 0.5f);

        /// <summary>
        /// 기지 통짜 번호 <paramref name="slot"/>의 기체가 기지 좌표에서 얼마나 떨어져 서나.
        /// 주기 자리를 아는 곳은 여기 하나다 — 프로브가 「기체를 정확히 여기 세워라」를
        /// 할 때 이 값을 빼서 넘긴다(옛 프로브가 (6,−3)을 손으로 들고 있다가 6deab07에서
        /// 자리가 바뀐 뒤 (4, −2.5)셀 어긋나 섰다).
        ///
        /// 주기장을 소방차 줄에서 통째로 떼어 놓는다. x +6에 두었더니
        /// 가장 안쪽 기체가 +4에 선 소방차와 2셀이라, 그 기체를 클릭하면
        /// 소방차가 같이 잡혀 한 번 더 순환해야 했다(실측 LAT 1회).
        /// 소방차는 x 오프셋 ±4까지 쓰므로 클릭 반경 5셀을 얹어 +10부터 깐다.
        /// </summary>
        public Vector2 AircraftPadOffset(int slot)
        {
            float spacing = AircraftPadSpacingCells;
            return new Vector2(10f + slot % 3 * spacing, (slot / 3 - 1) * spacing);
        }

        private void AddAircraft(AircraftKind kind, int count, Vector2 basePosition)
        {
            for (int i = 0; i < count; i++)
            {
                // 자리는 <b>기지 전체 통짜 번호</b>로 정한다. 예전에는 기종 안의
                // 번호(i)만 써서, 기종이 달라도 번호가 같으면 같은 셀에 놓였다 —
                // 네 기종이 전부 한 칸에 겹쳐 서고, 클릭으로도 못 갈랐다.
                int slot = aircraft.Count;
                Vector2 offset = AircraftPadOffset(slot);

                AddAircraftUnit(kind, basePosition + offset, count, i);
            }
        }

        private void AddAircraftUnit(AircraftKind kind, Vector2 position, int count, int ordinal, Game.FireStation home = null)
        {
            string baseName = kind switch
            {
                AircraftKind.LightHeli => "경헬기",
                AircraftKind.MediumHeli => "중형 헬기",
                AircraftKind.Lat => "대형 공중급수기",
                AircraftKind.Scooper => "스쿠퍼",
                _ => "SEAT",
            };
            string label = count > 1 ? $"{baseName} {ordinal + 1}" : baseName;
            var craft = new Aircraft(kind, position, config, label, home, ordinal);
            aircraft.Add(craft);
            units.Add(craft);
        }

        /// <summary>벤치 전용. 항공기를 강제로 배치해 유무 대조를 만든다.</summary>
        public void SpawnAircraftForTest(AircraftKind kind, int count, Vector2 basePosition) =>
            AddAircraft(kind, count, basePosition);

        /// <summary>
        /// 도로·하천 위에 급수 지점을 흩뿌린다.
        /// 이미 고른 지점에서 가장 먼 후보를 계속 고르는 방식이라 한쪽에 몰리지 않는다.
        /// </summary>
        private void PlaceWaterPoints(FireGrid grid)
        {
            var candidates = new List<Vector2Int>();
            for (int y = 2; y < grid.Height - 2; y += 3)
            {
                for (int x = 2; x < grid.Width - 2; x += 3)
                    if (grid.IsLinearFeature(x, y)) candidates.Add(new Vector2Int(x, y));
            }

            // 도로도 하천도 없는 맵(측정용 균질 지형 등)에서도 급수는 가능해야 한다.
            // 급수 지점이 하나도 없으면 소방차가 물을 채울 수 없어 시뮬 자체가 성립하지 않는다.
            if (candidates.Count == 0)
            {
                int span = Mathf.Max(1, config.WaterPointCount);
                for (int i = 0; i < span; i++)
                {
                    int x = Mathf.RoundToInt(grid.Width * (i + 0.5f) / span);
                    candidates.Add(new Vector2Int(Mathf.Clamp(x, 1, grid.Width - 2), grid.Height / 2));
                }
            }

            int count = Mathf.Min(config.WaterPointCount, candidates.Count);
            if (count <= 0) return;

            waterPoints.Add(new WaterPoint(candidates[0]));

            while (waterPoints.Count < count)
            {
                Vector2Int best = candidates[0];
                float bestDistance = -1f;

                foreach (Vector2Int candidate in candidates)
                {
                    float nearest = float.MaxValue;
                    foreach (WaterPoint placed in waterPoints)
                        nearest = Mathf.Min(nearest, (candidate - placed.Cell).sqrMagnitude);

                    if (nearest <= bestDistance) continue;
                    bestDistance = nearest;
                    best = candidate;
                }

                waterPoints.Add(new WaterPoint(best));
            }

            // 도시 지도 — 도로의 소화전도 급수 지점이다(기존 급수 지점 · 물탱크는 그대로 쓴다). 숲 지도는 없다.
            if (grid.City != null)
                foreach (Vector2Int hydrant in grid.City.Hydrants) waterPoints.Add(new WaterPoint(hydrant, isHydrant: true));
        }
    }
}
