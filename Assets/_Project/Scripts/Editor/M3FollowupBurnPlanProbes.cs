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
    public static class M3FollowupBurnPlanProbes
    {
        private static readonly PropertyInfo WorkSecondsProperty = typeof(CrewSquad)
            .GetProperty("PrescribedBurnWorkSeconds", BindingFlags.Instance | BindingFlags.NonPublic);

        private static float WorkSeconds(CrewSquad crew) => (float)WorkSecondsProperty.GetValue(crew);

        [MenuItem("Tools/ProjectBushfire/Probe Prescribed Burn Edits")]
        public static void Run() => VerifyEdits(legacyReplace: false);

        // This entry point should fail at the append/elapsed assertion.
        public static void RunLegacyReplaceRed() => VerifyEdits(legacyReplace: true);

        private static void VerifyEdits(bool legacyReplace)
        {
            SimConfig config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            ShopCatalog catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            using var game = new GameSession(config, catalog, 73451);
            FireGrid grid = game.Grid;
            grid.Quiet = true;

            ProfileState profile = game.Profile.ExportState();
            profile.levels.Add(new LevelEntry { kind = (int)UpgradeKind.ExtraCrew, level = 1 });
            game.Profile.ImportState(profile);
            game.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            Require(game.Advance(config.TickInterval) == CalendarStep.EnterOffSeason && game.Units.Crews.Count >= 2,
                "두 대원 분대가 있는 겨울 준비");

            CrewSquad worker = game.Units.Crews[0], other = game.Units.Crews[1];
            Vector2Int[] targets = (from y in Enumerable.Range(0, grid.Height)
                                   from x in Enumerable.Range(0, grid.Width)
                                   let cell = new Vector2Int(x, y)
                                   where grid.CanPrescribedBurn(cell)
                                   orderby (cell - worker.CurrentCell).sqrMagnitude
                                   select cell).Take(5).ToArray();
            Require(targets.Length == 5, "소각할 수 있는 서로 다른 다섯 칸");
            Vector2Int active = targets[0], future = targets[1], survivor = targets[2],
                appended = targets[3], tail = targets[4];
            float activeFuel = grid.GetCell(active.x, active.y).fuelAmount;
            float originalFuel = grid.GetCell(survivor.x, survivor.y).fuelAmount;

            game.Units.SelectOnly(worker);
            Require(game.TryOrderPrescribedBurn(new[] { active, future, survivor }, out _),
                "기존 주문 진입점으로 첫 계획 시작");
            AdvanceToWorking(game, worker, active, config.TickInterval);
            float elapsed = WorkSeconds(worker);
            Vector2Int[] extension = { appended, survivor, appended, tail };
            if (legacyReplace)
            {
                // 이전 경로는 새 칸만 검사한 뒤 진행 중인 목록을 통째로 바꿨다.
                typeof(CrewSquad).GetMethod("OrderPrescribedBurn", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(worker, new object[] { extension.Where(grid.CanPrescribedBurn).Distinct().ToArray() });
            }
            else
            {
                Require(game.TryEditPrescribedBurn(extension, false, out _), "작업 중 새 칸을 추가");
            }

            Require(Pending(worker).SequenceEqual(new[] { active, future, survivor, appended, tail }) &&
                worker.PrescribedBurnWorkCell == active && WorkSeconds(worker) == elapsed,
                "추가는 기존 순서와 작업 중인 칸의 경과 시간을 보존");

            game.Units.SelectOnly(other);
            Require(!game.TryEditPrescribedBurn(new[] { active, appended }, false, out _) &&
                !other.HasPrescribedBurnPlan && worker.PrescribedBurnWorkCell == active,
                "다른 분대가 이미 맡은 칸의 중복 배정 거부");
            game.Units.SelectOnly(worker);

            Require(game.TryEditPrescribedBurn(new[] { future }, true, out _) &&
                Pending(worker).SequenceEqual(new[] { active, survivor, appended, tail }) &&
                worker.PrescribedBurnWorkCell == active && WorkSeconds(worker) == elapsed,
                "아직 작업하지 않은 칸만 빼면 현재 칸의 작업 시간은 유지");

            GameSnapshot snapshot = game.Capture();
            var read = SaveService.Parse(JsonUtility.ToJson(snapshot));
            Require(snapshot.version == GameSnapshot.CurrentVersion && read.Ok, "수정한 계획을 저장 형식으로 왕복");
            using (var restored = new GameSession(config, catalog, 73452))
            {
                restored.Apply(read.Snapshot, 73452);
                CrewSquad savedWorker = restored.Units.Crews[0];
                Require(savedWorker.PrescribedBurnWorkCell == active &&
                    Mathf.Approximately(WorkSeconds(savedWorker), elapsed) &&
                    Pending(savedWorker).SequenceEqual(new[] { active, survivor, appended, tail }),
                    "불러온 계획의 현재 칸·시간·남은 작업 순서 유지");
            }

            Require(game.TryEditPrescribedBurn(new[] { active }, true, out _) &&
                worker.HasPrescribedBurnPlan && worker.PrescribedBurnWorkCell != active &&
                WorkSeconds(worker) == 0f &&
                Pending(worker).SequenceEqual(new[] { survivor, appended, tail }) &&
                grid.GetCell(active.x, active.y).fuelAmount == activeFuel,
                "진행 중인 칸을 빼면 작업 시간을 초기화하고 남은 계획은 계속 수행");

            AdvanceToWorking(game, worker, survivor, config.TickInterval);
            Require(WorkSeconds(worker) <= config.TickInterval + .0001f,
                "다음 칸은 앞 칸의 작업 시간을 물려받지 않는다");
            float reduced = originalFuel * .30f;
            for (int tick = 0; tick < 1200 &&
                !Mathf.Approximately(grid.GetCell(survivor.x, survivor.y).fuelAmount, reduced); tick++)
                game.Advance(config.TickInterval);
            Require(Mathf.Approximately(grid.GetCell(survivor.x, survivor.y).fuelAmount, reduced),
                "남겨 둔 칸의 소각을 완료해 연료가 30%로 감소");
            Vector2Int[] remaining = Pending(worker).ToArray();
            Require(remaining.SequenceEqual(new[] { appended, tail }) &&
                !game.TryEditPrescribedBurn(new[] { survivor }, true, out _) &&
                Pending(worker).SequenceEqual(remaining) &&
                Mathf.Approximately(grid.GetCell(survivor.x, survivor.y).fuelAmount, reduced),
                "완료한 칸은 빼지 못하며 남은 계획과 연료도 바뀌지 않는다");
            Debug.Log("[M3 계획 소각 편집] ✔ 추가·빼기 순서 · 진행 시간 · 분대 사이 중복 · 완료 칸 보존 · 저장 왕복");
        }

        private static System.Collections.Generic.IEnumerable<Vector2Int> Pending(CrewSquad crew) =>
            crew.PlannedCells.Skip(crew.PlanIndex);

        private static void AdvanceToWorking(GameSession game, CrewSquad crew, Vector2Int cell, float step)
        {
            for (int tick = 0; tick < 1200; tick++)
            {
                if (crew.PrescribedBurnWorkCell == cell && WorkSeconds(crew) > 0f) return;
                game.Advance(step);
            }
            throw new InvalidOperationException($"계획 소각 작업을 시작하지 못했다: {cell}");
        }

        private static void Require(bool condition, string meaning)
        {
            if (!condition) throw new InvalidOperationException($"[M3 계획 소각 편집] {meaning} 실패");
        }
    }
}
