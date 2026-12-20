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
    /// 모델 덧붙임(2026-12-20 · 5단계 · <see cref="ModelDecals"/> · 굽기 <see cref="MeshyDecalBake"/>) — 화면 없이:
    ///   ① 매니페스트(<c>Assets/Art/Meshy/manifest.json</c>의 doorSide · doorOffset)와 문 기록표(<see cref="ModelDoors.Of"/>)가 건물 모델 14개에서 같다
    ///   ② <c>Resources/Meshy/decals.json</c>이 있고, 지금 모델 · 설정으로 다시 구운 글과 글자까지 같다(굽기를 안 돌렸거나 값을 바꾸고 안 구웠으면 ✘)
    ///   ③ 문이 안 그려진 모델 5개마다 정면 X 0에 문(문틀 + 유리 + 차양)이 있다
    ///   ④ 밋밋한 면마다 창이 1개 이상(면별 개수를 줄로 찍는다)
    ///   ⑤ 창 · 문이 실제 벽에 붙어 있다 — 창틀은 가운데 + 네 귀에서 안쪽으로 쏜 광선이 0.15m 안에서 벽에 닿는다. 문은 문틀 앞면 전체(0.25m 격자)에서
    ///      가장 가까운 표면이 0.15m 안(문틀 상자는 그 뒤 깊은 표면까지 닿는다)이거나, 필로티면 문틀 위가 위층 바닥 밑에 0.15m 안으로 닿는다
    ///   ⑥ 모델 경계 상자 밖으로 0.5m 넘게 나간 조각 0(차양은 깊이만큼 더 나온다 — 차양 깊이 + 0.5m까지)
    /// 그리고 평지붕 + 밋밋한 면 모델의 난간(단 것 · 안 단 이유) · 모델별 메시(꼭짓점 · 삼각형 수)를 적는다.
    ///   배치: -executeMethod Bushfire.EditorTools.CityFireProbes.RunOsmModelDecals
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Model Decals (doors · windows · parapets)")]
        public static void RunOsmModelDecals() => Run("OSM 모델 덧붙임(문 · 창 · 난간)", CheckOsmModelDecals);

        [Serializable] private class DoorManifestItem { public string id; public string doorSide; public float doorOffset; }
        [Serializable] private class DoorManifestList { public DoorManifestItem[] items; }

        /// <summary>붙음 한도(m) — 창틀 · 문 앞면에서 벽까지 · 경계 상자 밖으로 나가도 되는 거리(m).</summary>
        private const float DecalAttachMeters = .15f, DecalOverhangMeters = .5f;

        private static bool CheckOsmModelDecals(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;

            // ── ① 매니페스트 ↔ 문 기록표 ──
            var manifest = new Dictionary<string, DoorManifestItem>(StringComparer.Ordinal);
            string manifestText = File.ReadAllText(MeshyModelImport.ManifestPath, Encoding.UTF8);
            DoorManifestList list = JsonUtility.FromJson<DoorManifestList>("{\"items\":" + manifestText + "}");
            if (list?.items != null) foreach (DoorManifestItem item in list.items) manifest[item.id] = item;
            int same = 0;
            foreach (string id in ModelDoors.BuildingModelIds)
            {
                ModelDoorInfo info = ModelDoors.Of(id);
                if (manifest.TryGetValue(id, out DoorManifestItem item) && item.doorSide == ModelDoors.SideName(info.Side) && Mathf.Abs(item.doorOffset - info.OffsetMeters) < .005f) { same++; continue; }
                report.AppendLine($"      {id}: 매니페스트 {(item == null ? "없음" : item.doorSide + " " + item.doorOffset.ToString("0.##"))} ↔ 기록표 {ModelDoors.SideName(info.Side)} {info.OffsetMeters:0.##}");
            }
            ok &= Expect(report, same == ModelDoors.BuildingModelIds.Length, $"① 매니페스트 doorSide · doorOffset = 문 기록표 — {same}/{ModelDoors.BuildingModelIds.Length} 모델");

            // ── ② 파일이 있고 다시 구운 것과 같다 ──
            bool exists = File.Exists(MeshyDecalBake.OutputPath);
            ok &= Expect(report, exists, $"② {MeshyDecalBake.OutputPath} 있음");
            if (!exists)
            {
                report.AppendLine("      굽기를 먼저 돌린다: Tools > ProjectBushfire > City Rebuild > Bake Meshy Model Decals (배치 MeshyDecalBake.RunBatch)");
                return false;
            }
            string fileText = File.ReadAllText(MeshyDecalBake.OutputPath, Encoding.UTF8).Replace("\r\n", "\n");
            var missing = new List<string>();
            List<MeshyDecalPlanner.Plan> plans = MeshyDecalBake.PlanAll(config, missing);
            ok &= Expect(report, missing.Count == 0, $"   건물 모델 프리팹 {plans.Count}/{ModelDoors.BuildingModelIds.Length}" + (missing.Count > 0 ? " — 없음: " + string.Join(", ", missing) : ""));
            string again = MeshyDecalBake.ToJson(plans);
            bool identical = again == fileText;
            ok &= Expect(report, identical, $"   다시 구운 글 = 파일({fileText.Length}자)");
            if (!identical) report.AppendLine("      " + FirstDifference(fileText, again));

            ModelDecalFile file = ModelDecals.Parse(fileText);
            var decals = new Dictionary<string, ModelDecalModel>(StringComparer.Ordinal);
            foreach (ModelDecalModel model in file.models) decals[model.id] = model;
            var planOf = new Dictionary<string, MeshyDecalPlanner.Plan>(StringComparer.Ordinal);
            foreach (MeshyDecalPlanner.Plan plan in plans) planOf[plan.Id] = plan;
            ok &= Expect(report, file.version == ModelDecals.Version && decals.Count > 0, $"   파일 판 {file.version} · 덧붙임 모델 {decals.Count}개");

            // ── ③ 문 없음 모델의 문 ──
            int doorModels = 0, doorsFound = 0;
            foreach (string id in ModelDoors.BuildingModelIds)
            {
                if (ModelDoors.Of(id).HasDoor) continue;
                doorModels++;
                int frames = CountPieces(decals, id, ModelDecals.Frame, ModelSide.Front, centred: true);
                int glass = CountPieces(decals, id, ModelDecals.Glass, ModelSide.Front, centred: true);
                int canopies = CountPieces(decals, id, ModelDecals.Canopy, ModelSide.Front, centred: true);
                bool has = frames == 1 && glass == 1 && canopies == 1;
                if (has) doorsFound++;
                ModelDecalPiece door = FindPiece(decals, id, ModelDecals.Glass);
                report.AppendLine($"      {id,-20} 문틀 {frames} · 유리 {glass} · 차양 {canopies}" + (door != null ? $" · 유리문 {door.size.x:0.##} × {door.size.y:0.##}m · 깊이 z {door.center.z:0.##}" : "") +
                                  (planOf.TryGetValue(id, out MeshyDecalPlanner.Plan p) && p.Piloti ? " · 필로티" : ""));
            }
            ok &= Expect(report, doorModels == 5 && doorsFound == doorModels, $"③ 문이 안 그려진 모델 {doorModels}개(기대 5) 중 {doorsFound}개에 정면 X 0 문(문틀 + 유리 + 차양)");

            // ── ④ 밋밋한 면의 창 ──
            int blankSides = 0, windowed = 0, windowTotal = 0;
            foreach (string id in ModelDoors.BuildingModelIds)
            {
                ModelDoorInfo info = ModelDoors.Of(id);
                foreach (ModelSide side in new[] { ModelSide.Front, ModelSide.Back, ModelSide.Right, ModelSide.Left })
                {
                    if (!info.IsBlank(side)) continue;
                    blankSides++;
                    int frames = CountPieces(decals, id, ModelDecals.WindowFrame, side, centred: false), glass = CountPieces(decals, id, ModelDecals.WindowGlass, side, centred: false);
                    if (frames > 0 && frames == glass) windowed++;
                    windowTotal += glass;
                    report.AppendLine($"      {id,-20} {ModelDoors.SideName(side),-5} 창 {glass}개(틀 {frames})");
                }
            }
            ok &= Expect(report, blankSides > 0 && windowed == blankSides, $"④ 밋밋한 면 {blankSides}곳 전부에 창 1개 이상(틀 = 유리 수) — 창 {windowTotal}개");

            // ── ⑤ 벽에 붙어 있나 · ⑥ 경계 상자 밖 ──
            int windowsChecked = 0, windowsLoose = 0, doorsChecked = 0, doorsLoose = 0, outside = 0, meshBad = 0;
            float windowGapMin = float.MaxValue, windowGapMax = float.MinValue, overhangMax = 0f;
            var roofLines = new List<string>();
            foreach (string id in ModelDoors.BuildingModelIds)
            {
                if (!decals.TryGetValue(id, out ModelDecalModel model)) continue;
                MeshyModel prefab = MeshyLibrary.Get(id);
                if (prefab == null) continue;
                FireLookAnchorBake.ReadTriangles(prefab, out Vector3[] tri, out Bounds bounds);
                foreach (ModelDecalPiece piece in model.pieces)
                {
                    ModelSide side = ModelDecals.ParseSide(piece.side);
                    ModelDecals.SideAxes(side, out Vector3 n, out Vector3 u);
                    Vector3 half = Abs(u) * (piece.size.x * .5f) + Vector3.up * (piece.size.y * .5f) + Abs(n) * (piece.size.z * .5f);
                    // ⑥ 경계 상자 밖으로 나간 거리(가장 큰 축)
                    Vector3 over = Vector3.Max(Vector3.Max(piece.center + half - bounds.max, bounds.min - (piece.center - half)), Vector3.zero);
                    float overhang = Mathf.Max(over.x, Mathf.Max(over.y, over.z));
                    float allowed = DecalOverhangMeters + (piece.kind == ModelDecals.Canopy ? piece.size.z : 0f);
                    overhangMax = Mathf.Max(overhangMax, overhang - (allowed - DecalOverhangMeters));
                    if (overhang > allowed + 1e-3f) { outside++; report.AppendLine($"      ✘ {id} {piece.kind}({piece.side}) 경계 상자 밖 {overhang:0.##}m"); }

                    if (piece.kind == ModelDecals.WindowFrame)
                    {
                        windowsChecked++;
                        bool loose = false;
                        float hw = piece.size.x * .5f - .05f, hh = piece.size.y * .5f - .05f;
                        foreach (var (a, b) in new[] { (0f, 0f), (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) })
                        {
                            Vector3 origin = piece.center + u * (a * hw) + Vector3.up * (b * hh) + n;   // 창틀 면에서 1m 밖
                            if (!FireLookAnchorBake.Cast(tri, origin, -n, out float t, out _)) { loose = true; continue; }
                            float gap = t - 1f;   // 창틀 면 → 벽(+ = 벽이 창틀 뒤)
                            windowGapMin = Mathf.Min(windowGapMin, gap);
                            windowGapMax = Mathf.Max(windowGapMax, gap);
                            if (gap < -.02f || gap > DecalAttachMeters) loose = true;
                        }
                        if (loose) { windowsLoose++; report.AppendLine($"      ✘ {id} 창({piece.side}) 가운데 {piece.center} — 벽에서 떨어졌다"); }
                    }
                    else if (piece.kind == ModelDecals.Frame)
                    {
                        doorsChecked++;
                        // 문틀 앞면 전체(0.25m 격자)에서 가장 가까운 표면까지 · 문틀 위에서 위로(필로티 — 위층 바닥 밑)
                        float nearest = float.MaxValue;
                        Vector3 front = piece.center + n * (piece.size.z * .5f);
                        for (float x = -piece.size.x * .5f + .1f; x <= piece.size.x * .5f - .1f + 1e-3f; x += .25f)
                            for (float y = -piece.size.y * .5f + .1f; y <= piece.size.y * .5f - .1f + 1e-3f; y += .25f)
                                if (FireLookAnchorBake.Cast(tri, front + u * x + Vector3.up * y + n, -n, out float t, out _)) nearest = Mathf.Min(nearest, t - 1f);
                        float above = float.MaxValue;
                        Vector3 top = piece.center + Vector3.up * (piece.size.y * .5f);
                        foreach (float x in new[] { -.6f, 0f, .6f })
                            if (FireLookAnchorBake.Cast(tri, top + u * (x * piece.size.x * .5f) + Vector3.down * .3f, Vector3.up, out float t, out _)) above = Mathf.Min(above, t - .3f);
                        bool onWall = nearest >= -.02f && nearest <= DecalAttachMeters, underSlab = above >= -.1f && above <= DecalAttachMeters;
                        if (!onWall && !underSlab) doorsLoose++;
                        report.AppendLine($"      {id,-20} 문틀 깊이 {piece.size.z:0.###}m · 앞면 → 가장 가까운 표면 {Gap(nearest)} · 문틀 위 → 위층 바닥 밑 {Gap(above)} — " +
                                          (onWall ? "벽에 붙음" : underSlab ? "위층 바닥 밑에 닿음(필로티)" : "✘ 떠 있다"));
                    }
                }

                Mesh mesh = ModelDecals.BuildMesh(model);
                int expectedVertices = 0;
                foreach (ModelDecalPiece piece in model.pieces) expectedVertices += piece.size.z > 1e-4f ? 24 : 4;
                bool meshOk = mesh != null && mesh.vertexCount == expectedVertices && mesh.subMeshCount == ModelDecals.SlotCount;
                if (!meshOk) meshBad++;
                int triangles = 0;
                if (mesh != null) for (int s = 0; s < mesh.subMeshCount; s++) triangles += (int)mesh.GetIndexCount(s) / 3;
                report.AppendLine($"      {id,-20} 조각 {model.pieces.Length} → 메시 꼭짓점 {(mesh != null ? mesh.vertexCount : 0)}(기대 {expectedVertices}) · 삼각형 {triangles}");
                if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            }
            foreach (MeshyDecalPlanner.Plan plan in plans)
            {
                ModelDoorInfo info = ModelDoors.Of(plan.Id);
                if (!info.FlatRoof || info.BlankSides == 0) continue;
                foreach (string note in plan.Notes) if (note.StartsWith("난간", StringComparison.Ordinal)) roofLines.Add($"      {plan.Id,-20} {note}");
            }
            ok &= Expect(report, windowsChecked > 0 && windowsLoose == 0,
                $"⑤ 창틀 {windowsChecked}개 — 가운데 + 네 귀 광선이 벽에서 {DecalAttachMeters}m 안(틈 {Gap(windowGapMin)} ~ {Gap(windowGapMax)}) · 떨어진 창 {windowsLoose}");
            ok &= Expect(report, doorsChecked == doorModels && doorsLoose == 0, $"   문 {doorsChecked}개 — 벽에 붙거나(앞면 {DecalAttachMeters}m 안) 위층 바닥 밑에 닿음 · 떠 있는 문 {doorsLoose}");
            ok &= Expect(report, outside == 0, $"⑥ 모델 경계 상자 밖으로 {DecalOverhangMeters}m 넘게 나간 조각 {outside}(차양은 깊이만큼 더 허용 · 가장 많이 나간 것 {overhangMax:0.##}m)");
            ok &= Expect(report, meshBad == 0, $"   덧붙임 메시 — 꼭짓점 수가 조각과 맞지 않는 모델 {meshBad}");
            report.AppendLine("   난간(평지붕 + 밋밋한 면 모델):");
            foreach (string line in roofLines) report.AppendLine(line);
            if (roofLines.Count == 0) report.AppendLine("      (해당 모델 없음)");
            return ok;
        }

        private static string Gap(float meters) => meters is float.MaxValue or float.MinValue ? "없음" : meters.ToString("0.###") + "m";

        private static Vector3 Abs(Vector3 v) => new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        private static int CountPieces(Dictionary<string, ModelDecalModel> decals, string id, string kind, ModelSide side, bool centred)
        {
            if (!decals.TryGetValue(id, out ModelDecalModel model)) return 0;
            int count = 0;
            foreach (ModelDecalPiece piece in model.pieces)
                if (piece.kind == kind && piece.side == ModelDoors.SideName(side) && (!centred || Mathf.Abs(piece.center.x) < .01f)) count++;
            return count;
        }

        private static ModelDecalPiece FindPiece(Dictionary<string, ModelDecalModel> decals, string id, string kind)
        {
            if (!decals.TryGetValue(id, out ModelDecalModel model)) return null;
            foreach (ModelDecalPiece piece in model.pieces) if (piece.kind == kind) return piece;
            return null;
        }

        /// <summary>두 글이 처음 갈리는 줄(없으면 길이 차).</summary>
        private static string FirstDifference(string file, string baked)
        {
            string[] a = file.Split('\n'), b = baked.Split('\n');
            for (int i = 0; i < Mathf.Min(a.Length, b.Length); i++)
                if (a[i] != b[i]) return $"{i + 1}번째 줄 — 파일 「{a[i]}」 ↔ 다시 구운 것 「{b[i]}」";
            return $"줄 수 — 파일 {a.Length} ↔ 다시 구운 것 {b.Length}";
        }
    }
}
