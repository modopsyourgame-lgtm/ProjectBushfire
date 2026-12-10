using System;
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
                game.Mission.Season.ImportState(Season.OffSeason, year, 239.5f);
                game.Advance(step);
                Require(trainee.IsTraining && game.TrainingOf(trainee).remainingMinutes > 0f,
                    "240게임분 전에는 훈련 중");
                for (int i = 0; i < 40 && trainee.IsTraining; i++) game.Advance(step);
                Require(!trainee.IsTraining && game.Mission.Season.ElapsedGameMinutes is >= 240f and < 240.1f,
                    "240게임분에서 훈련 완료");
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
            Debug.Log("[훈련] ✔ 겨울 제한 · 240게임분 · 명령 잠금 · 비용과 3단계 · 다음 여름 효과 · 소실 초기화");
        }

        private static void Require(bool condition, string operation)
        {
            if (!condition) throw new InvalidOperationException($"[M3] {operation} 실패");
        }
    }
}
