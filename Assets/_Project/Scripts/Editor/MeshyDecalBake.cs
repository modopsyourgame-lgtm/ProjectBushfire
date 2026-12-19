using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 모델 덧붙임 굽기(2026-12-20 · 5단계) — 건물 모델 14개(<see cref="ModelDoors.BuildingModelIds"/>)의 단계 0 메시를 모델 좌표로 읽어
    /// (<see cref="FireLookAnchorBake.ReadTriangles"/> — 불 자리 굽기와 같은 길) 문 · 창 · 난간 자리를 계산하고(<see cref="MeshyDecalPlanner"/>)
    /// <c>Resources/Meshy/decals.json</c>에 쓴다. 무엇을 다는지는 문 기록표(<see cref="ModelDoors.Of"/>)가 정한다 — 문 없음 모델에 문, 밋밋한 면에 창,
    /// 평지붕 + 밋밋한 면에 난간. 수치는 <c>SimConfig</c>(문 = 돌출 건물 문 값 · 창 · 난간 = modelDecal* 값)에서 읽는다 — 값을 바꾸면 다시 굽는다.
    /// 그래픽 장치가 필요 없다(-nographics 가능).
    ///   배치: -executeMethod Bushfire.EditorTools.MeshyDecalBake.RunBatch
    /// </summary>
    public static class MeshyDecalBake
    {
        public const string OutputPath = "Assets/_Project/Resources/Meshy/decals.json";
        private const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";

        public static MeshyDecalPlanner.Settings SettingsFrom(SimConfig config) => new()
        {
            DoorWidth = config.ExtrudeDoorWidthMeters,
            DoorHeight = config.ExtrudeDoorHeightMeters,
            CanopyDepth = config.ExtrudeCanopyDepthMeters,
            WindowWidth = config.ModelDecalWindowWidthMeters,
            WindowHeight = config.ModelDecalWindowHeightMeters,
            WindowSill = config.ModelDecalWindowSillMeters,
            WindowSpacing = config.ModelDecalWindowSpacingMeters,
            WindowEdge = config.ModelDecalWindowEdgeMeters,
            FloorMeters = config.ExtrudeFloorMeters,
            ParapetHeight = config.ModelDecalParapetMeters,
            ParapetThickness = config.ModelDecalParapetThicknessMeters,
        };

        /// <summary>
        /// 14개 모델의 계획(파일은 안 건드린다 — 검사가 「다시 구우면 같은 내용」을 볼 때도 부른다). 프리팹이 없는 모델은 missing에 적고 건너뛴다.
        /// </summary>
        public static List<MeshyDecalPlanner.Plan> PlanAll(SimConfig config, List<string> missing = null)
        {
            MeshyDecalPlanner.Settings settings = SettingsFrom(config);
            var plans = new List<MeshyDecalPlanner.Plan>();
            foreach (string id in ModelDoors.BuildingModelIds)
            {
                MeshyModel model = MeshyLibrary.Get(id);
                if (model == null) { missing?.Add(id); continue; }
                FireLookAnchorBake.ReadTriangles(model, out Vector3[] tri, out _);
                plans.Add(MeshyDecalPlanner.PlanModel(id, ModelDoors.Of(id), tri, settings));
            }
            return plans;
        }

        /// <summary>계획 → 파일 글(조각이 있는 모델만 · 문 기록표 순서).</summary>
        public static string ToJson(List<MeshyDecalPlanner.Plan> plans)
        {
            var models = new List<ModelDecalModel>();
            foreach (MeshyDecalPlanner.Plan plan in plans)
                if (plan.Pieces.Count > 0) models.Add(plan.ToModel());
            return MeshyDecalPlanner.ToJson(models);
        }

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Bake Meshy Model Decals")]
        public static void Bake() => Bake(out _);

        public static bool Bake(out string report)
        {
            var log = new StringBuilder("[모델 덧붙임 굽기] 문 없음 모델의 문 · 밋밋한 면의 창 · 평지붕 난간 → " + OutputPath + "\n");
            SimConfig config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            if (config == null)
            {
                log.AppendLine("  ✘ SimConfig를 못 읽음: " + ConfigPath);
                report = log.ToString();
                Debug.LogError(report);
                return false;
            }
            var missing = new List<string>();
            List<MeshyDecalPlanner.Plan> plans = PlanAll(config, missing);
            int pieces = 0, doors = 0, windows = 0, parapets = 0;
            foreach (MeshyDecalPlanner.Plan plan in plans)
            {
                pieces += plan.Pieces.Count;
                if (plan.Door) doors++;
                foreach (int n in plan.Windows.Values) windows += n;
                parapets += plan.Parapets;
                log.AppendLine($"  {plan.Id} — 조각 {plan.Pieces.Count}");
                foreach (string note in plan.Notes) log.AppendLine("      " + note);
            }
            foreach (string id in missing) log.AppendLine($"  ✘ {id} — 프리팹이 없다(Import Meshy Models 먼저)");
            Directory.CreateDirectory(Path.GetDirectoryName(OutputPath)!);
            File.WriteAllText(OutputPath, ToJson(plans), new UTF8Encoding(false));
            AssetDatabase.ImportAsset(OutputPath);
            ModelDecals.Reload();
            bool ok = missing.Count == 0;
            log.AppendLine($"  모델 {plans.Count}개 · 조각 {pieces}(문 {doors} · 창 {windows} · 난간 {parapets})");
            log.AppendLine(ok ? "▶ 통과" : "▶ 실패 — 위 ✘ 줄");
            report = log.ToString();
            if (ok) Debug.Log(report); else Debug.LogError(report);
            return ok;
        }

        public static void RunBatch()
        {
            if (Application.isBatchMode) Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            bool ok;
            try { ok = Bake(out _); }
            catch (Exception e) { Debug.LogError("[모델 덧붙임 굽기] 예외: " + e); ok = false; }
            EditorApplication.Exit(ok ? 0 : 1);
        }
    }
}
