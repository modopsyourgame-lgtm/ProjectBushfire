using System;
using System.Linq;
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

        private static void Require(bool condition, string operation)
        {
            if (!condition) throw new InvalidOperationException($"[M3] {operation} 실패");
        }
    }
}
