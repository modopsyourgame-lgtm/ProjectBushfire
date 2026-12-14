using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static class M3WinterProbes
    {
        [MenuItem("Tools/ProjectBushfire/Probe Prescribed Burn")]
        public static void RunPrescribedBurn()
        {
            SimConfig config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            ShopCatalog catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            using var game = new GameSession(config, catalog, 73451);
            FireGrid grid = game.Grid;
            grid.Quiet = true;
            float step = config.TickInterval;

            var cells = from y in Enumerable.Range(0, grid.Height)
                        from x in Enumerable.Range(0, grid.Width)
                        select new Vector2Int(x, y);
            float Fuel(Vector2Int cell) => grid.GetCell(cell.x, cell.y).fuelAmount;
            Vector2Int[] Nearest(CrewSquad crew, int count) => cells.Where(grid.CanPrescribedBurn)
                .OrderBy(cell => (cell - crew.CurrentCell).sqrMagnitude).Take(count).ToArray();

            game.Units.SelectOnly(game.Units.Crews[0]);
            Require(!game.TryOrderPrescribedBurn(Nearest(game.Units.Crews[0], 1), out _), "여름 명령 거부");
            game.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            Require(game.Advance(step) == CalendarStep.EnterOffSeason, "겨울 진입");

            CrewSquad worker = game.Units.Crews[0];
            Vector2Int[] targets = Nearest(worker, 4);
            Vector2Int burn = targets[0], unfinished = targets[1], firebreak = targets[2];
            Vector2Int building = cells.First(cell => grid.GetCell(cell.x, cell.y).fuel == config.BuildingFuel);
            Vector2Int road = cells.First(cell => grid.IsRoad(cell.x, cell.y));
            Vector2Int water = cells.First(cell => grid.IsWater(cell.x, cell.y));
            Require(grid.BuildFirebreak(firebreak.x, firebreak.y), "금지 칸 준비");
            Require(!game.TryOrderPrescribedBurn(targets, out _), "대원 선택 필요");
            game.Units.SelectOnly(worker);
            var forbidden = new[] { building, road, water, firebreak, new Vector2Int(-1, 0) };
            foreach (Vector2Int cell in forbidden)
                Require(!game.TryOrderPrescribedBurn(new[] { cell }, out _), $"금지 칸 거부 {cell}");

            float original = Fuel(burn);
            float unfinishedFuel = Fuel(unfinished);
            var plan = new[] { burn, road, burn, unfinished };
            Require(game.TryOrderPrescribedBurn(plan, out _) && worker.PlannedCells.Count == 2, "중복·금지 칸을 뺀 작업 계획");
            for (int i = 0; i < 600 && worker.PrescribedBurnWorkCell != burn; i++) game.Advance(step);
            Require(worker.PrescribedBurnWorkCell == burn, "대원이 소각 칸까지 도보로 이동");
            float workTime = 0f;
            while (Fuel(burn) == original && workTime < config.FirebreakSecondsPerCell + step * 3f)
            {
                game.Advance(step);
                workTime += step;
            }
            float reduced = original * 0.3f;
            Require(workTime >= config.FirebreakSecondsPerCell - 0.001f &&
                workTime <= config.FirebreakSecondsPerCell + step * 1.01f &&
                Mathf.Approximately(Fuel(burn), reduced), "한 칸 굴착 시간 뒤 연료 30%");
            Require(grid.TotalIgnitions == 0 && grid.BurningCount == 0 && !grid.IsFirebreak(burn.x, burn.y),
                "발화·확산·방화선 없이 소각 완료");

            game.Mission.Season.ImportState(Season.OffSeason, 1, config.WinterGameMinutes);
            Require(game.Advance(step) == CalendarStep.EnterFireSeason, "다음 여름 진입");
            Require(game.Units.Crews.All(crew => !crew.HasPrescribedBurnPlan) && Fuel(unfinished) == unfinishedFuel,
                "겨울 끝에 미완 계획 삭제");
            Require(Mathf.Approximately(Fuel(burn), reduced), "다음 여름 최초 연료 30%");

            for (int i = 0; i < 3; i++)
            {
                game.Mission.ImportCheckpoint(new CalendarState
                {
                    season = (int)Season.Fire,
                    phase = (int)MissionPhase.Report,
                    year = 2,
                    missionIndex = i,
                    ignitionRandom = game.Mission.ExportRandomState(),
                });
                Require(game.Advance(step, publishReceipt: () => { }) == CalendarStep.NextFire &&
                    Mathf.Approximately(Fuel(burn), reduced), $"다음 불 {i + 1}에서 소각 연료 유지");
            }
            game.Mission.Season.ImportState(Season.Fire, 2, config.SummerGameMinutes);
            Require(game.Advance(step) == CalendarStep.EnterOffSeason && Fuel(burn) == original,
                "다음 겨울 시작에 원래 연료 복원");
            Debug.Log($"[계획 소각] ✔ 겨울 제한 · 금지 칸 · 작업 {workTime:F2}시뮬초 · 30% · 미완 삭제 · 3회 화재 전환 · 복원");
        }

        [MenuItem("Tools/ProjectBushfire/Probe Winter Training")]
        public static void RunTraining()
        {
            SimConfig config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            Require(config.WinterGameMinutes == 160f, "겨울 기간 160게임분");
            float trainingGameMinutes = config.WinterTrainingGameMinutes;
            Require(trainingGameMinutes == 80f, "훈련 기간 80게임분");
            ShopCatalog catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            using var game = new GameSession(config, catalog, 73451, stationStorage: true);
            game.Grid.Quiet = true;
            float step = config.TickInterval;
            Require(!game.TryStartTraining(game.Units.Trucks[0], out _), "여름 훈련 거부");

            ProfileState profile = game.Profile.ExportState();
            profile.levels.Add(new LevelEntry { kind = (int)UpgradeKind.ExtraDozer, level = 1 });
            game.Profile.ImportState(profile);

            void EnterWinter(int year)
            {
                game.Mission.Season.ImportState(Season.Fire, year, config.SummerGameMinutes);
                Require(game.Advance(step) == CalendarStep.EnterOffSeason, "훈련용 겨울 진입");
            }

            void FinishWinter(int year)
            {
                game.Mission.Season.ImportState(Season.OffSeason, year, config.WinterGameMinutes);
                Require(game.Advance(step) == CalendarStep.EnterFireSeason, "훈련용 여름 진입");
            }

            void FinishCourse(Unit trainee, int year)
            {
                game.Mission.Season.ImportState(Season.OffSeason, year, trainingGameMinutes - .5f);
                game.Advance(step);
                Require(trainee.IsTraining && game.TrainingOf(trainee).remainingMinutes > 0f,
                    "80게임분 전에는 훈련 중");
                for (int i = 0; i < 40 && trainee.IsTraining; i++) game.Advance(step);
                float elapsed = game.Mission.Season.ElapsedGameMinutes;
                Require(!trainee.IsTraining && elapsed >= trainingGameMinutes && elapsed < trainingGameMinutes + .1f,
                    "80게임분에서 훈련 완료");
            }

            EnterWinter(1);
            FireTruck truck = game.Units.Trucks[0];
            CrewSquad crew = game.Units.Crews[0];
            Bulldozer dozer = game.Units.Dozers[0];
            Require(!game.TryStartTraining(truck, out _), "훈련 비용이 부족하면 거부");
            game.Profile.Earn(40000f);
            game.Units.SelectOnly(truck);
            Require(game.TryStartTraining(truck, out _) && game.TryStartTraining(crew, out _) &&
                game.TryStartTraining(dozer, out _) && game.Profile.Points == 34000f, "세 장비 첫 단계 각 2,000점");
            Require(!game.TryStartTraining(truck, out _) && game.Profile.Points == 34000f, "훈련 중 중복 결제 거부");
            game.Units.SelectOnly(truck);
            Require(game.Units.Selected.Count == 0 && game.Units.CommandAt(game.Grid, new Vector2Int(50, 50), true) == null &&
                truck.IsStored, "훈련 중 장비는 기지에서 명령 불가");
            game.Units.SelectAll();
            Require(!game.Units.Selected.Contains(crew) && !game.Units.Selected.Contains(dozer), "전체 선택에 훈련 장비 제외");
            FinishCourse(truck, 1);
            Require(game.TrainingOf(truck).level == 1 && game.TrainingOf(crew).level == 1 &&
                game.TrainingOf(dozer).level == 1 && truck.TrainingWorkMultiplier == 1f,
                "훈련 단계는 완료 시 증가하고 작업 효과는 겨울 대기");

            float MeasuredSpray(FireTruck vehicle)
            {
                float before = vehicle.TotalWaterUsed;
                typeof(FireTruck).GetMethod("SprayAt", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(vehicle, new object[] { vehicle.CurrentCell, 1f, game.Grid, config, false });
                return vehicle.TotalWaterUsed - before;
            }
            float CrewWork(CrewSquad worker) =>
                (float)typeof(CrewSquad).GetMethod("DigSecondsOf", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(worker, new object[] { config });

            dozer.OrderFirebreak(new[] { dozer.CurrentCell });
            float baseDozer = dozer.RemainingWorkSeconds(config);
            float baseCrew = CrewWork(crew) / config.CrewFirebreakWidthCellsOffSeason;
            float baseTruck = MeasuredSpray(truck);
            FinishWinter(1);
            truck = game.Units.Trucks[0];
            crew = game.Units.Crews[0];
            dozer = game.Units.Dozers[0];
            dozer.OrderFirebreak(new[] { dozer.CurrentCell });
            Require(Mathf.Approximately(MeasuredSpray(truck), baseTruck * 1.1f) &&
                Mathf.Approximately(CrewWork(crew), baseCrew / 1.1f) &&
                Mathf.Approximately(dozer.RemainingWorkSeconds(config), baseDozer / 1.1f),
                "다음 여름 살수·굴착 작업 속도 +10%");

            typeof(FireTruck).GetMethod("OnCasualty", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(truck, new object[] { config });
            game.Advance(step);
            EnterWinter(2);
            crew = game.Units.Crews[0];
            Require(game.TrainingOf(game.Units.Trucks[0]).level == 0 &&
                game.Units.Trucks[0].TrainingWorkMultiplier == 1f, "소실 장비의 대체품은 훈련 초기화");
            Require(game.TryStartTraining(crew, out _) && game.Profile.Points == 31000f, "두 번째 단계 3,000점");
            FinishCourse(crew, 2);
            FinishWinter(2);
            EnterWinter(3);
            crew = game.Units.Crews[0];
            Require(game.TryStartTraining(crew, out _) && game.Profile.Points == 26500f, "세 번째 단계 4,500점");
            FinishCourse(crew, 3);
            Require(game.TrainingOf(crew).level == 3 && !game.TryStartTraining(crew, out _) &&
                game.Profile.Points == 26500f && game.Profile.SpentPoints == 13500f, "최대 3단계와 장부 지출 일치");
            FinishWinter(3);
            Require(Mathf.Approximately(game.Units.Crews[0].TrainingWorkMultiplier, 1.3f), "3단계 효과 +30%");

            EnterWinter(4);
            truck = game.Units.Trucks[0];
            float latestStart = config.WinterGameMinutes - trainingGameMinutes;
            float points = game.Profile.Points;
            game.Mission.Season.ImportState(Season.OffSeason, 4, latestStart + .05f);
            Require(!game.TryStartTraining(truck, out _) && game.Profile.Points == points,
                "겨울이 80게임분 미만이면 훈련을 시작하거나 결제하지 않음");
            game.Mission.Season.ImportState(Season.OffSeason, 4, latestStart);
            Require(game.TryStartTraining(truck, out _) && game.Profile.Points == points - 2000f,
                "정확히 80게임분 남으면 훈련 시작 가능");
            FinishWinter(4);
            Require(game.TrainingOf(game.Units.Trucks[0]).level == 1, "겨울 종료와 같은 틱의 훈련 완료 보존");
            Debug.Log("[훈련] ✔ 겨울 160게임분 · 훈련 80게임분 · 시작 시각 경계 · 명령 잠금 · 비용과 3단계 · 다음 여름 효과 · 소실 초기화");
        }

        [MenuItem("Tools/ProjectBushfire/Probe Village Facilities")]
        public static void RunVillageFacilities()
        {
            SimConfig config = ScooperProbes.LoadConfig(globalSpeed: null,
                tweak: settings => settings.FindProperty("spotFireEnabled").boolValue = false);
            ShopCatalog catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            using var game = new GameSession(config, catalog, 73451);
            using var baseline = new GameSession(config, catalog, 73451);
            using var placement = new GameSession(config, catalog, 73451, stationStorage: true, airBases: true);
            try
            {
                FireGrid grid = game.Grid;
                grid.Quiet = baseline.Grid.Quiet = true;
                const VillageFacilityKind sprinkler = VillageFacilityKind.Sprinkler;
                const VillageFacilityKind tank = VillageFacilityKind.WaterTank;
                float step = config.TickInterval;
                var cells = from y in Enumerable.Range(0, grid.Height)
                            from x in Enumerable.Range(0, grid.Width)
                            select new Vector2Int(x, y);

                float Moisture(FireGrid map, Vector2Int cell) => map.GetCell(cell.x, cell.y).moisture;
                bool Flammable(Vector2Int cell) => grid.InBounds(cell.x, cell.y) &&
                    FireGrid.IsCellFlammable(grid.GetCell(cell.x, cell.y));

                Vector2Int[] buildings = cells.Where(c => grid.GetCell(c.x, c.y).fuel == config.BuildingFuel).ToArray();
                Vector2Int[] farSites = cells.Where(c => Flammable(c) && buildings.All(b => (b - c).sqrMagnitude > 16))
                    .Take(40).ToArray();
                placement.Grid.Quiet = true;
                placement.Profile.Earn(100000f);
                placement.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
                Require(placement.Advance(step) == CalendarStep.EnterOffSeason, "먼 시설 검사용 겨울 진입");
                bool AwayFromBase(Vector2Int c) => (c - placement.Units.Station.Cell).sqrMagnitude > 100 &&
                    placement.GarageSites.All(site => !site.GarageFootprint.Contains(c) && !site.AccessPath.Contains(c)) &&
                    placement.AirSites.All(site => !site.AirFootprint.Contains(c));
                Vector2Int farSprinkler = farSites.First(AwayFromBase);
                Vector2Int farTank = farSites.First(c => c != farSprinkler && AwayFromBase(c));
                Require(placement.TryInstallVillageFacility(sprinkler, farSprinkler, out _) &&
                    placement.TryInstallVillageFacility(tank, farTank, out _) && placement.Profile.Points == 93000f,
                    "모든 건물에서 4칸을 넘는 빈 땅에 두 시설을 각각 설치하고 가격 한 번 차감");

                game.Profile.Earn(100000f);
                Require(!game.TryInstallVillageFacility(sprinkler, game.Units.Station.Cell, out string seasonal) &&
                    seasonal.Contains("겨울"), "여름 시설 설치 거부");
                game.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
                Require(game.Advance(step) == CalendarStep.EnterOffSeason, "시설용 겨울 진입");
                (Vector2Int cell, string word)[] forbidden =
                {
                    (cells.First(c => grid.GetCell(c.x, c.y).fuel == config.BuildingFuel), "건물"),
                    (cells.First(c => grid.IsRoad(c.x, c.y)), "도로"),
                    (cells.First(c => grid.IsWater(c.x, c.y)), "물"),
                    (new Vector2Int(-1, 0), "지도"),
                    (farTank, "시설"),
                    (placement.Units.Station.Cell, "도로"),
                };
                bool Bare(Vector2Int c) => grid.InBounds(c.x, c.y) && !grid.IsRoad(c.x, c.y) &&
                    !grid.IsWater(c.x, c.y) && grid.GetCell(c.x, c.y).fuel != config.BuildingFuel;
                Vector2Int BareCell(RectInt footprint)
                {
                    foreach (Vector2Int c in footprint.allPositionsWithin)
                        if (Bare(c)) return c;
                    throw new InvalidOperationException("기지 검사용 빈 셀이 없다.");
                }
                FireStation garage = placement.GarageSites.First(site => site.HasGarageFootprint);
                Vector2Int headquarters = placement.Units.Station.Cell;
                var baseCells = new List<Vector2Int> { BareCell(garage.GarageFootprint) };
                baseCells.AddRange(placement.AirSites.Select(site => BareCell(site.AirFootprint)));
                Vector2Int headquartersGround = BareCell(new RectInt(headquarters.x - 4, headquarters.y - 4, 9, 9));
                Vector2Int garageEntrance = placement.GarageSites.SelectMany(site => site.AccessPath).First(Bare);
                foreach (VillageFacilityKind kind in new[] { sprinkler, tank })
                {
                    foreach (Vector2Int site in baseCells)
                        Require(!placement.TryInstallVillageFacility(kind, site, out string refusal) && refusal.Contains("기지"),
                            $"{kind} 인수 전에도 기지 면적 설치 거부 {site}");
                    Require(!placement.TryInstallVillageFacility(kind, headquartersGround, out string headquartersReason) &&
                        headquartersReason.Contains("본부"), $"{kind} 본부 테두리 안의 빈 땅 설치 거부");
                    Require(!placement.TryInstallVillageFacility(kind, garageEntrance, out string accessReason) &&
                        accessReason.Contains("진입로"), $"{kind} 차고 진입로 설치 거부");
                    Require(!placement.TryInstallVillageFacility(kind, farSprinkler, out string overlapReason) &&
                        overlapReason.Contains("시설"), $"{kind} 미리 설치한 시설 자리 거부");
                }
                Require(placement.VillageFacilities.Count == 2 && placement.Profile.Points == 93000f, "거부된 설치는 결제하지 않는다");
                foreach (VillageFacilityKind kind in new[] { sprinkler, tank })
                foreach (var (cell, word) in forbidden)
                    Require(!placement.TryInstallVillageFacility(kind, cell, out string reason) && reason.Contains(word),
                        $"{kind} 시설 금지 위치 안내 {word}");

                // 같은 셀에서 기존 살수 효과를 비교한다.
                bool FormerVillageSite(Vector2Int cell) => buildings.Any(building => (building - cell).sqrMagnitude <= 16);

                Vector2Int sprinklerCell = cells.First(c => Flammable(c) && Flammable(c + Vector2Int.right * 3) &&
                    Flammable(c + Vector2Int.right * 4) && FormerVillageSite(c) && game.VillageFacilityRefusal(sprinkler, c) == null);
                Vector2Int inside = sprinklerCell + Vector2Int.right * 3;
                Vector2Int outside = sprinklerCell + Vector2Int.right * 4;
                Vector2Int tankCell = cells.First(c => c != sprinklerCell && game.VillageFacilityRefusal(tank, c) == null &&
                    game.Units.WaterPoints.All(water => (water.Cell - c).sqrMagnitude > 25));
                Require(game.TryInstallVillageFacility(sprinkler, sprinklerCell, out _) &&
                    game.TryInstallVillageFacility(tank, tankCell, out _) && game.Profile.Points == 93000f,
                    "시설 구매 3,000·4,000점");
                Require(!game.TryInstallVillageFacility(tank, sprinklerCell, out string overlap) && overlap.Contains("이미 시설"),
                    "다른 시설과 겹치면 거부");
                Require(Moisture(grid, inside) == Moisture(baseline.Grid, inside), "겨울 스프링클러 비활성");

                FireTruck truck = game.Units.Trucks[0];
                truck.DrainForTest();
                truck.TeleportForTest((Vector2)tankCell + Vector2.one * .5f);
                game.Units.SelectOnly(truck);
                game.Units.CommandAt(grid, tankCell, true);
                for (int i = 0; i < 10; i++) game.Advance(step);
                Require(truck.Water > 0f && game.Units.WaterPoints.Any(point => point.Cell == tankCell), "기존 급수 명령으로 물탱크 급수");

                game.Mission.Season.ImportState(Season.OffSeason, 1, config.WinterGameMinutes);
                Require(game.Advance(step) == CalendarStep.EnterFireSeason && game.VillageFacilities.Count == 2 &&
                    game.Units.WaterPoints.Any(point => point.Cell == tankCell), "시설 및 급수점 계절 지속");
                Require(Moisture(grid, inside) >= 60f && Moisture(grid, outside) == Moisture(baseline.Grid, outside),
                    "스프링클러 반경 3칸 수분 유지");
                Require(grid.TryIgnite(sprinklerCell.x, sprinklerCell.y) && baseline.Grid.TryIgnite(sprinklerCell.x, sprinklerCell.y),
                    "같은 지도·좌표 발화");
                for (int i = 0; i < 900; i++)
                {
                    grid.Tick(step);
                    baseline.Grid.Tick(step);
                }
                Require(grid.TotalIgnitions < baseline.Grid.TotalIgnitions &&
                    Moisture(grid, inside) >= 60f, "같은 불에서 덜 번지고 스프링클러 수분 유지");
                int protectedIgnitions = grid.TotalIgnitions, untreatedIgnitions = baseline.Grid.TotalIgnitions;

                game.Mission.Season.ImportState(Season.Fire, 2, config.SummerGameMinutes);
                Require(game.Advance(step) == CalendarStep.EnterOffSeason, "시설이 다음 겨울까지 지속");
                foreach (VillageFacilityKind kind in new[] { sprinkler, tank })
                {
                    while (game.VillageFacilityCount(kind) < game.VillageFacilityLimit(kind))
                    {
                        Vector2Int site = cells.First(c => game.VillageFacilityRefusal(kind, c) == null);
                        Require(game.TryInstallVillageFacility(kind, site, out _), "상한까지 시설 설치");
                    }
                    Vector2Int excess = cells.First(c => game.VillageFacilityRefusal(kind, c)?.Contains("최대 설치") == true);
                    Require(!game.TryInstallVillageFacility(kind, excess, out _), "시설 개수 상한");
                }
                Require(game.VillageFacilityCount(sprinkler) == 8 && game.VillageFacilityCount(tank) == 4 &&
                    game.Profile.Points == 60000f, "8개·4개 상한과 포인트 일치");
                Debug.Log($"[마을 시설] ✔ 원거리 두 시설·도로·물·건물·기지·중복 거부·비용·상한·급수·계절 지속 · 90시뮬초 착화 누계 {untreatedIgnitions} → {protectedIgnitions}");
            }
            finally { UnityEngine.Object.DestroyImmediate(config); }
        }

        [MenuItem("Tools/ProjectBushfire/Probe Winter Save Roundtrip")]
        public static void RunWinterSaveRoundtrip()
        {
            SimConfig config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            ShopCatalog catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            using var game = new GameSession(config, catalog, 73451, stationStorage: true);
            game.Grid.Quiet = true;
            float step = config.TickInterval;
            game.Profile.Earn(40000f);

            game.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            Require(game.Advance(step) == CalendarStep.EnterOffSeason, "저장용 겨울 진입");
            Require(game.TryStartTraining(game.Units.Trucks[0], out _), "첫 훈련 시작");
            game.Mission.Season.ImportState(Season.OffSeason, 1, config.WinterGameMinutes);
            Require(game.Advance(step) == CalendarStep.EnterFireSeason && game.TrainingOf(game.Units.Trucks[0]).level == 1,
                "훈련 완료 상태 준비");
            game.Mission.Season.ImportState(Season.Fire, 2, config.SummerGameMinutes);
            Require(game.Advance(step) == CalendarStep.EnterOffSeason &&
                game.TryStartTraining(game.Units.Trucks[0], out _), "두 번째 진행 중 훈련 준비");

            var cells = from y in Enumerable.Range(0, game.Grid.Height)
                        from x in Enumerable.Range(0, game.Grid.Width)
                        select new Vector2Int(x, y);
            foreach (VillageFacilityKind kind in new[] { VillageFacilityKind.Sprinkler, VillageFacilityKind.WaterTank })
                Require(game.TryInstallVillageFacility(kind, cells.First(c => game.VillageFacilityRefusal(kind, c) == null),
                    out _), "저장할 마을 시설 설치");

            CrewSquad crew = game.Units.Crews[0];
            Vector2Int[] plan = cells.Where(game.Grid.CanPrescribedBurn)
                .OrderBy(cell => (cell - crew.CurrentCell).sqrMagnitude).Take(2).ToArray();
            game.Units.SelectOnly(crew);
            Require(game.TryOrderPrescribedBurn(plan, out _), "저장할 소각 계획");
            for (int i = 0; i < 600 && crew.PrescribedBurnWorkCell != plan[1]; i++) game.Advance(step);
            Require(crew.PrescribedBurnWorkCell == plan[1], "첫 소각 완료·다음 칸 작업 시작");
            for (int i = 0; i < 10; i++) game.Advance(step);

            GameSnapshot saved = game.Capture();
            Require(saved.version == GameSnapshot.CurrentVersion && saved.winter.burnedCells.Length == 1 && saved.winter.burnsRecoverInWinterYear == 3 &&
                saved.winter.burnPlans.Single().elapsedWorkSeconds > 0f && saved.winter.training.Single().effectiveLevel == 1 &&
                saved.winter.training.Single().finishesAtGameMinute == config.WinterTrainingGameMinutes && saved.winter.facilities.Count == 2,
                "현재 형식의 소각·훈련·시설 필드");

            string former = SaveService.DirectoryOverride;
            string folder = Path.Combine(Path.GetTempPath(), "bushfire_m3_save_" + Guid.NewGuid().ToString("N"));
            SaveService.DirectoryOverride = folder;
            try
            {
                SaveService.Save(saved);
                LoadResult read = SaveService.TryLoad();
                Require(read.Ok, "현재 형식 파일 다시 읽기");
                using var restored = new GameSession(config, catalog, 1, stationStorage: true);
                restored.Apply(read.Snapshot, 1);
                Require(JsonUtility.ToJson(restored.Capture().winter) == JsonUtility.ToJson(saved.winter) &&
                    restored.Profile.Points == game.Profile.Points && restored.Profile.SpentPoints == game.Profile.SpentPoints,
                    "현재 형식 겨울 활동·포인트 왕복");
                Require(restored.Units.Crews[0].PrescribedBurnWorkCell == plan[1] &&
                    restored.Units.Trucks[0].IsTraining && restored.Units.Trucks[0].TrainingWorkMultiplier == 1.1f &&
                    restored.Units.WaterPoints.Any(w => w.Cell == restored.VillageFacilities.Single(f => f.Kind == VillageFacilityKind.WaterTank).Cell),
                    "불러온 유닛 작업·훈련·물탱크 사용 가능");
                int resumeTicks = Mathf.CeilToInt(config.FirebreakSecondsPerCell / step) - 4;
                for (int i = 0; i < resumeTicks; i++) restored.Advance(step);
                Require(restored.Capture().winter.burnedCells.Length == 2, "저장한 소각 작업 시간부터 이어서 완료");
                restored.Mission.Season.ImportState(Season.OffSeason, 2, config.WinterGameMinutes);
                Require(restored.Advance(step) == CalendarStep.EnterFireSeason && restored.Capture().winter.burnedCells.Length == 2 &&
                    Mathf.Approximately(restored.Units.Trucks[0].TrainingWorkMultiplier, 1.2f),
                    "현재 형식에서 이어간 다음 여름의 효과");

                saved.version = 4;
                string json = JsonUtility.ToJson(saved);
                var legacy = SaveService.Parse(json[..json.LastIndexOf(",\"winter\":", StringComparison.Ordinal)] + "}");
                Require(legacy.Ok && legacy.Snapshot.version == GameSnapshot.CurrentVersion, "형식 4에서 현재 형식으로 이전");
                restored.Apply(legacy.Snapshot, 1);
                WinterPreparationState empty = restored.Capture().winter;
                Require(empty.burnedCells.Length == 0 && empty.burnPlans.Count == 0 && empty.training.Count == 0 &&
                    empty.facilities.Count == 0 && restored.Profile.Points == saved.profile.points,
                    "형식 4에 없던 겨울 상태는 비우고 포인트를 보존");
            }
            finally
            {
                SaveService.DirectoryOverride = former;
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
            Debug.Log("[겨울 저장] ✔ 형식 4 이전 · 현재 형식 파일 왕복 · 진행 중 소각과 훈련 재개 · 포인트");
        }

        private static void Require(bool condition, string operation)
        {
            if (!condition) throw new InvalidOperationException($"[M3] {operation} 실패");
        }

        public static void WriteWinterCheckSave()
        {
            string[] args = Environment.GetCommandLineArgs();
            int output = Array.IndexOf(args, "-m3checkdir");
            if (output < 0 || output + 1 == args.Length) throw new ArgumentException("-m3checkdir is required.");
            SimConfig config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            ShopCatalog catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            using var game = new GameSession(config, catalog, 20261211, stationStorage: true, airBases: true);
            ProfileState profile = game.Profile.ExportState();
            profile.levels.Add(new LevelEntry { kind = (int)UpgradeKind.ExtraDozer, level = 1 });
            game.Profile.ImportState(profile);
            game.Profile.Earn(40000f);
            game.Mission.BeginOffSeason();
            game.RebuildForNewFire();
            Require(game.Units.Crews.Count > 0 && game.Units.Dozers.Count > 0 && game.Units.Trucks.Count > 0,
                "확인 실행기 시작 편성");
            string directory = args[output + 1];
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "winter.json"), JsonUtility.ToJson(game.Capture(), true));
        }
    }
}
