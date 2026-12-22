using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 도시 다듬기(2026-12-16) 편집기 검사 — ① 모든 모델 · 단계의 구멍 · 찢어짐 ② 건물 모델이 Meshy v2 파일에서 왔고 더 깎지 않음 ③ 대지 바닥 색(모래색은 강가에만)
    /// ④ 같은 모델 연속 최대 2채 ⑤ 막다른 길 끝 외 모든 교차로에 신호 · 횡단보도 · 정지선(교통이 막히지 않음) ⑦ 그래픽 품질 단계 값.
    /// 각 검사는 옛 값 · 옛 규칙(대조군)에 같은 판정을 대 보아 ✘를 낼 수 있음을 보인다.
    /// </summary>
    public static partial class CityFireProbes
    {
        private const string V2Folder = @"D:\Unity\MeshyAssets\v2";
        private const string PolishPalette = "Assets/_Project/Data/FirePalette.asset";

        // ═══ ① 모든 모델 · 단계의 구멍 · 찢어짐 ═════════════════════════════════════

        [MenuItem("Tools/ProjectBushfire/City Polish/Probe Model Holes (1)")]
        public static void RunModelHoles() => Run("모델 구멍 · 찢어짐", CheckModelHoles);

        private const int MaskSize = 128;   // 건물 임포스터 타일(128px)과 같은 해상도로 비교한다(192에서 다시 늘려 비교하면 가장자리 한 픽셀이 「넘침」으로 잡혔다 · 2026-12-17)
        private static readonly float[] MaskElevations = { 35f, 78f };   // 옆 · 위(임포스터 구운 높이각과 같은 둘)
        private static readonly int[] MaskRows = { 0, 2 };               // 임포스터 아틀라스 행
        private const int MaskViews = 8;

        private sealed class MaskRenderer : IDisposable
        {
            private readonly Material material;
            private readonly RenderTexture target;
            private readonly Texture2D read;

            public MaskRenderer()
            {
                material = new Material(AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Scripts/Editor/BuildingImpostorBake.shader"));
                target = new RenderTexture(MaskSize, MaskSize, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                read = new Texture2D(MaskSize, MaskSize, TextureFormat.RGBA32, false);
            }

            /// <summary>모델 좌표 메시를 가운데 · 반지름 프레임에서 그려 불투명 칸(true) 지도를 돌려준다 — 굽기(임포스터)와 같은 투영 · 방향.</summary>
            public bool[] Render(Mesh mesh, Matrix4x4 model, Vector3 centre, float radius, float azimuthDegrees, float elevationDegrees)
            {
                float az = azimuthDegrees * Mathf.Deg2Rad, el = elevationDegrees * Mathf.Deg2Rad;
                Matrix4x4 projection = Matrix4x4.Ortho(-radius, radius, -radius, radius, .01f, radius * 6f);
                Vector3 eye = centre + new Vector3(Mathf.Sin(az) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Cos(az) * Mathf.Cos(el)) * radius * 3f;
                Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(eye, Quaternion.LookRotation(centre - eye, Vector3.up), Vector3.one).inverse;
                var commands = new CommandBuffer();
                commands.SetRenderTarget(target);
                commands.ClearRenderTarget(true, true, new Color(0f, 0f, 0f, 0f));
                commands.SetViewProjectionMatrices(view, projection);
                for (int sub = 0; sub < mesh.subMeshCount; sub++) commands.DrawMesh(mesh, model, material, sub, 0);
                Graphics.ExecuteCommandBuffer(commands);
                commands.Release();
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, MaskSize, MaskSize), 0, 0);
                RenderTexture.active = null;
                Color32[] pixels = read.GetPixels32();
                var mask = new bool[pixels.Length];
                for (int i = 0; i < pixels.Length; i++) mask[i] = pixels[i].a >= 128;
                return mask;
            }

            public void Dispose()
            {
                UnityEngine.Object.DestroyImmediate(material);
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(read);
            }
        }

        /// <summary>바깥에서 닿지 않는 빈 칸(= 실루엣 안의 구멍) 수.</summary>
        private static int InteriorHoles(bool[] mask)
        {
            int n = MaskSize;
            var reached = new bool[mask.Length];
            var stack = new Stack<int>();
            void Push(int i) { if (!mask[i] && !reached[i]) { reached[i] = true; stack.Push(i); } }
            for (int k = 0; k < n; k++) { Push(k); Push((n - 1) * n + k); Push(k * n); Push(k * n + n - 1); }
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                int x = i % n, y = i / n;
                if (x > 0) Push(i - 1);
                if (x < n - 1) Push(i + 1);
                if (y > 0) Push(i - n);
                if (y < n - 1) Push(i + n);
            }
            int holes = 0;
            for (int i = 0; i < mask.Length; i++) if (!mask[i] && !reached[i]) holes++;
            return holes;
        }

        private static (float missing, float extra) Compare(bool[] reference, bool[] other)
        {
            int total = 0, missing = 0, extra = 0;
            for (int i = 0; i < reference.Length; i++)
            {
                if (reference[i]) { total++; if (!other[i]) missing++; }
                else if (other[i]) extra++;
            }
            return total == 0 ? (1f, 1f) : (missing / (float)total, extra / (float)total);
        }

        private static bool[] AtlasMask(byte[] png, int tile, int column, int row)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            texture.LoadImage(png);
            Color32[] pixels = texture.GetPixels32();
            int width = texture.width;
            UnityEngine.Object.DestroyImmediate(texture);
            var mask = new bool[MaskSize * MaskSize];
            for (int y = 0; y < MaskSize; y++)
                for (int x = 0; x < MaskSize; x++)
                {
                    int sx = x * tile / MaskSize, sy = y * tile / MaskSize;
                    mask[y * MaskSize + x] = pixels[(row * tile + sy) * width + column * tile + sx].a >= 128;
                }
            return mask;
        }

        private static bool CheckModelHoles(StringBuilder report)
        {
            bool ok = true;
            using var renderer = new MaskRenderer();
            report.AppendLine("  모델 · 단계 · 쓰임 | 가까이(0) 안쪽 구멍 % | 단계 1(임포스터 · 상자) 빠짐 % / 넘침 % | 단계 2(상자) 빠짐 %  — 건물은 16방향 × (옆 38° · 위 86°), 그 밖은 8방향 × (옆 35° · 위 78°) 중 가장 나쁜 값");
            int bad = 0, rows = 0;
            foreach ((string id, _) in MeshyModelImport.ReadManifest())
            {
                MeshyModel model = MeshyLibrary.Get(id);
                if (model == null) { report.AppendLine($"  ✘ {id}: 프리팹 없음"); ok = false; continue; }
                bool building = model.category == MeshyCategory.Building, tree = model.billboard;
                Mesh lod0 = model.Lod(0), box = model.Lod(2);
                Matrix4x4 m0 = model.MeshToModel(0);
                Vector3 centre = building ? new Vector3(0f, model.impostorCenterY, 0f) : new Vector3(0f, model.sizeMeters.y * .5f, 0f);
                float radius = building ? model.impostorRadius : box.bounds.extents.magnitude * 1.05f;
                byte[] atlas = building ? File.ReadAllBytes($"{MeshyModelImport.BakedFolder}/{id}_impostor.png") : null;
                float worstHole = 0f, worstMissing1 = 0f, worstExtra1 = 0f, worstMissing2 = 0f;
                // 건물은 임포스터 아틀라스(16방향 × 4높이각 — 맨 아래 · 맨 위 줄)와 같은 각도로, 그 밖은 8방향 × (옆 35° · 위 78°)로 잰다.
                float[] elevations = building ? new[] { BuildingImpostorAtlas.ElevationDegrees[0], BuildingImpostorAtlas.ElevationDegrees[BuildingImpostorAtlas.Rows - 1] } : MaskElevations;
                int[] atlasRows = building ? new[] { 0, BuildingImpostorAtlas.Rows - 1 } : MaskRows;
                int views = building ? BuildingImpostorAtlas.Views : MaskViews;
                for (int e = 0; e < elevations.Length; e++)
                    for (int v = 0; v < views; v++)
                    {
                        float az = v * 360f / views;
                        bool[] m0mask = renderer.Render(lod0, m0, centre, radius, az, elevations[e]);
                        int area = m0mask.Count(b => b);
                        if (area == 0) { worstHole = 1f; continue; }
                        worstHole = Mathf.Max(worstHole, InteriorHoles(m0mask) / (float)area);
                        bool[] m2 = renderer.Render(box, Matrix4x4.identity, centre, radius, az, elevations[e]);
                        (float missing2, _) = Compare(m0mask, m2);
                        worstMissing2 = Mathf.Max(worstMissing2, missing2);
                        if (building)
                        {
                            bool[] m1 = AtlasMask(atlas, MeshyImpostorBake.Tile, v, atlasRows[e]);
                            (float missing1, float extra1) = Compare(m0mask, m1);
                            worstMissing1 = Mathf.Max(worstMissing1, missing1);
                            worstExtra1 = Mathf.Max(worstExtra1, extra1);
                        }
                    }
                // 판정 — 건물은 구멍 · 임포스터 · 상자 모두 ✘ 판정(벽 · 지붕이 찢어졌던 것이 이 건이다). 차 · 비행기 · 소품은 원본의 틈(바퀴 사이 · 날개 사이 · 창)이 자연스러워
                // 구멍은 보고(⚠)만 하고 상자가 실루엣을 덮는지만 ✘ 판정한다. 나무는 가지 사이가 비는 모양이라 구멍 판정을 안 하고 보고만 한다(나무는 따로 나무 임포스터 경로).
                bool strict = building;
                bool pass = worstMissing2 <= .03f && (!strict || (worstHole <= .02f && worstMissing1 <= .06f && worstExtra1 <= .06f)) || tree;
                string mark = pass ? (!strict && worstHole > .02f ? "⚠" : "✔") : "✘";
                rows++;
                if (!pass) bad++;
                report.AppendLine($"  {mark} {id,-24} {model.category,-8} | {worstHole * 100f,5:F2} | " +
                                  (building ? $"임포스터 {worstMissing1 * 100f,5:F2} / {worstExtra1 * 100f,5:F2}" : "          —          ") + $" | {worstMissing2 * 100f,5:F2}");
            }
            ok &= Expect(report, bad == 0 && rows == 31, $"Meshy 31개 모델 — 건물은 안쪽 구멍 ≤ 2% · 임포스터 빠짐 · 넘침 ≤ 6% · 상자 빠짐 ≤ 3%, 장비는 상자 빠짐 ≤ 3%(구멍은 ⚠ 보고) (실패 {bad}/{rows})");

            // 대조군 — 일부러 찢은 메시(삼각형 한 줄 건너뛰기)가 구멍으로 잡히는지.
            MeshyModel house = MeshyLibrary.Get("house_1storey");
            Mesh torn = TearMesh(house.Lod(0));
            Vector3 hc = new(0f, house.impostorCenterY, 0f);
            bool[] whole = renderer.Render(house.Lod(0), house.MeshToModel(0), hc, house.impostorRadius, 0f, 78f);
            bool[] ripped = renderer.Render(torn, house.MeshToModel(0), hc, house.impostorRadius, 0f, 78f);
            (float tornMissing, _) = Compare(whole, ripped);
            UnityEngine.Object.DestroyImmediate(torn);
            ok &= Expect(report, tornMissing > .06f || InteriorHoles(ripped) > InteriorHoles(whole) * 3 + whole.Length / 400,
                $"대조군 — 삼각형을 4분의 1 지운 단독주택은 빠짐 {tornMissing * 100f:F1}%로 잡힌다(검사가 ✘를 낼 수 있다)");

            // 사람 · 식물 — 고치지 않고 보고만 한다(문제가 나와도 통과 · 표에 남긴다).
            report.AppendLine("  사람 · 식물(보고만 — 고치지 않는다) | 안쪽 구멍 % | 가까운 모델 대 원본 빠짐 % / 넘침 % | 임포스터 대 원본 빠짐 % / 넘침 %");
            foreach (string id in new[] { "firefighter", "civilian" })
            {
                CrowdModel crowd = CrowdModel.Get(id);
                if (crowd == null || crowd.poseMesh == null) { report.AppendLine($"  ⚠ {id}: 사람 모델 없음"); continue; }
                Bounds b = crowd.poseMesh.bounds;
                float r = b.extents.magnitude * 1.1f;
                float hole = 0f;
                for (int e = 0; e < MaskElevations.Length; e++)
                    for (int v = 0; v < MaskViews; v++)
                    {
                        bool[] mask = renderer.Render(crowd.poseMesh, Matrix4x4.identity, b.center, r, v * 45f, MaskElevations[e]);
                        int area = mask.Count(x => x);
                        if (area > 0) hole = Mathf.Max(hole, InteriorHoles(mask) / (float)area);
                    }
                report.AppendLine($"  {(hole <= .02f ? "✔" : "⚠")} {id,-18} 사람 | {hole * 100f,5:F2} | 서 있는 자세 {crowd.poseMesh.triangles.Length / 3:N0}삼각형 · 키 {b.size.y:F2}m");
            }
            TreeModels trees = TreeModels.Shared;
            if (trees != null)
                foreach (var species in trees.species)
                {
                    (Mesh full, _, int original) = CrowdModelBake.PlantMesh(species.id, 1f, 1f / 400f, species.id is "eucalyptus_tree" or "street_tree" ? "Assets/Art/Meshy/Source" : "Assets/Art/Meshy/Plants");
                    var centre = new Vector3(0f, .5f, 0f);
                    float radius = species.impostor != null && species.impostor.HasProperty("_Radius") ? species.impostor.GetFloat("_Radius") : 0f;
                    string png = $"Assets/_Project/Resources/City/Trees/{species.id}_impostor.png";
                    byte[] atlas = File.Exists(png) ? File.ReadAllBytes(png) : null;
                    float hole = 0f, litMissing = 0f, litExtra = 0f, impMissing = 0f, impExtra = 0f;
                    bool flat = full.bounds.size.z < full.bounds.size.x * .2f;
                    for (int e = 0; e < MaskElevations.Length; e++)
                        for (int v = 0; v < MaskViews; v++)
                        {
                            bool[] reference = renderer.Render(full, Matrix4x4.identity, centre, radius, v * 45f, MaskElevations[e]);
                            int area = reference.Count(x => x);
                            if (area == 0) continue;
                            hole = Mathf.Max(hole, InteriorHoles(reference) / (float)area);
                            if (!flat)
                            {
                                (float lm, float lx) = Compare(reference, renderer.Render(species.mesh, Matrix4x4.identity, centre, radius, v * 45f, MaskElevations[e]));
                                litMissing = Mathf.Max(litMissing, lm); litExtra = Mathf.Max(litExtra, lx);
                            }
                            if (atlas != null && !flat)
                            {
                                (float im, float ix) = Compare(reference, AtlasMask(atlas, 256, v, MaskRows[e]));
                                impMissing = Mathf.Max(impMissing, im); impExtra = Mathf.Max(impExtra, ix);
                            }
                        }
                    UnityEngine.Object.DestroyImmediate(full);
                    report.AppendLine($"  {(hole <= .08f && litMissing <= .15f && impMissing <= .1f ? "✔" : "⚠")} {species.id,-18} 식물 | {hole * 100f,5:F1} | " +
                                      (flat ? "납작한 판(덤불로 둘러 만든 모양이라 비교 안 함)" : $"{litMissing * 100f,5:F1} / {litExtra * 100f,5:F1}") + $" | {impMissing * 100f,5:F1} / {impExtra * 100f,5:F1} · 원본 {original:N0}삼각형");
                }
            return ok;
        }

        /// <summary>삼각형을 4개 중 1개 지운 메시(대조군).</summary>
        private static Mesh TearMesh(Mesh source)
        {
            var torn = new Mesh { name = source.name + " torn", indexFormat = source.indexFormat };
            torn.vertices = source.vertices;
            torn.normals = source.normals;
            torn.uv = source.uv;
            int[] indices = source.triangles;
            var kept = new List<int>();
            for (int t = 0; t < indices.Length; t += 3)
                if ((t / 3) % 4 != 0) kept.AddRange(new[] { indices[t], indices[t + 1], indices[t + 2] });
            torn.SetTriangles(kept, 0);
            torn.RecalculateBounds();
            return torn;
        }

        // ═══ ② 건물 모델이 v2 파일에서 왔고 면 수가 manifest와 같다(더 깎지 않았다) ══════════

        [MenuItem("Tools/ProjectBushfire/City Polish/Probe Meshy V2 Source (2)")]
        public static void RunMeshyV2Source() => Run("Meshy v2 출처", CheckMeshyV2Source);

        private static string Sha(string path)
        {
            using var sha = SHA256.Create();
            using FileStream stream = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        private static bool CheckMeshyV2Source(StringBuilder report)
        {
            bool ok = true;
            string manifestPath = Path.Combine(V2Folder, "manifest.json");
            bool haveV2 = File.Exists(manifestPath);
            var v2Tris = new Dictionary<string, int>();
            if (haveV2)
                foreach (var entry in JsonUtility.FromJson<TrisList>("{\"items\":" + File.ReadAllText(manifestPath, Encoding.UTF8) + "}").items)
                    v2Tris[entry.id] = entry.tris_game;
            var projectTris = new Dictionary<string, int>();
            foreach (var entry in JsonUtility.FromJson<TrisList>("{\"items\":" + File.ReadAllText(MeshyModelImport.ManifestPath, Encoding.UTF8).TrimStart('\uFEFF') + "}").items)
                projectTris[entry.id] = entry.tris_game;
            report.AppendLine($"  v2 폴더 {(haveV2 ? V2Folder : "없음(이 컴퓨터에 없으면 파일 비교는 건너뛴다)")}");
            int fromV2 = 0, sameTris = 0, sameFile = 0, total = 0;
            report.AppendLine("  모델 | 프로젝트 모델 면 수 | manifest tris_game(v2) | 원본 파일 = v2 파일");
            foreach (string id in projectTris.Keys.Where(k => k is not ("street_tree" or "eucalyptus_tree")))
            {
                MeshyModel model = MeshyLibrary.Get(id);
                int tris = 0;
                if (model != null) for (int s = 0; s < model.Lod(0).subMeshCount; s++) tris += (int)model.Lod(0).GetIndexCount(s) / 3;
                bool trisOk = model != null && tris == projectTris[id] && (!haveV2 || v2Tris.GetValueOrDefault(id) == tris);
                string source = $"{MeshyModelImport.SourceFolder}/{id}.glb", v2File = Path.Combine(V2Folder, id + ".glb");
                bool fileOk = !haveV2 || (File.Exists(source) && File.Exists(v2File) && Sha(source) == Sha(v2File));
                total++;
                if (trisOk) sameTris++;
                if (fileOk) sameFile++;
                if (trisOk && fileOk) fromV2++;
                report.AppendLine($"  {(trisOk && fileOk ? "✔" : "✘")} {id,-24} {tris,7:N0} | {projectTris[id],7:N0} | {(haveV2 ? (fileOk ? "같음" : "다름") : "건너뜀")}");
            }
            ok &= Expect(report, total == 28 && fromV2 == 28, $"v2 모델 28개 모두 v2 파일에서 왔고 프로젝트 면 수가 manifest tris_game과 같다({fromV2}/{total} — 면 수 {sameTris} · 파일 {sameFile})");
            ok &= Expect(report, !Directory.Exists("Assets/Art/Meshy/LOD1") && !Directory.GetFiles("Assets", "*_lod1.glb", SearchOption.AllDirectories).Any(),
                "면 10% 줄인 옛 중간 단계(LOD1 폴더 · *_lod1.glb)가 없다");
            bool cards = true;
            foreach (string id in projectTris.Keys.Where(k => MeshyModelImport.CategoryOf(k) == MeshyCategory.Building))
            {
                MeshyModel model = MeshyLibrary.Get(id);
                cards &= model != null && model.impostor && model.Lod(1).vertexCount == 4 && model.Material(1).shader.name == "Bushfire/BuildingImpostor";
            }
            ok &= Expect(report, cards, "건물의 단계 1은 구운 임포스터 판(꼭짓점 4개 · 임포스터 셰이더)이다 — 줄인 모델이 아니다");
            if (haveV2)
            {
                bool trees = true;
                foreach (string id in new[] { "street_tree", "eucalyptus_tree" })
                {
                    string first = Path.Combine(@"D:\Unity\MeshyAssets", id + ".glb");
                    trees &= File.Exists(first) && Sha($"{MeshyModelImport.SourceFolder}/{id}.glb") == Sha(first);
                }
                ok &= Expect(report, trees, "나무 둘(street_tree · eucalyptus_tree)은 v2 대상이 아니라 첫 판 그대로");
            }
            // 대조군 — 첫 판의 면 수(house_1storey 19,752)는 manifest(55,600)와 다르다.
            ok &= Expect(report, projectTris["house_1storey"] != 19752, "대조군 — 첫 판 면 수 19,752는 지금 manifest와 달라 같은 판정이 ✘를 낸다");
            return ok;
        }

        [Serializable] private class TrisItem { public string id; public int tris_game; }
        [Serializable] private class TrisList { public TrisItem[] items; }

        // ═══ ③ 대지 바닥 종류별 색 — 모래색은 강가에만 ═════════════════════════════

        [MenuItem("Tools/ProjectBushfire/City Polish/Probe Lot Ground (3)")]
        public static void RunLotGround() => Run("대지 바닥", CheckLotGround);

        private static float ColorDistance(Color a, Color b) => Mathf.Sqrt((a.r - b.r) * (a.r - b.r) + (a.g - b.g) * (a.g - b.g) + (a.b - b.b) * (a.b - b.b));

        private static bool CheckLotGround(StringBuilder report)
        {
            var (config, _) = Assets();
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>(PolishPalette);
            bool ok = true;
            Color[] sands = { palette.BankSandColor, palette.RiverBedColor, new Color(.71f, .67f, .58f) };
            bool Sandy(Color c) => sands.Any(s => ColorDistance(c, s) < .08f);
            var kinds = new[] { CityGround.Sidewalk, CityGround.Lot, CityGround.Lawn, CityGround.Park, CityGround.IndustrialYard, CityGround.Parking };
            foreach (CityGround kind in kinds)
            {
                Color c = palette.CityGroundColor(kind);
                report.AppendLine($"    {kind,-16} ({c.r:F2}, {c.g:F2}, {c.b:F2}) 강가 모래와의 거리 {sands.Min(s => ColorDistance(c, s)):F2}");
            }
            ok &= Expect(report, kinds.All(k => !Sandy(palette.CityGroundColor(k))), "대지 · 땅 종류 여섯 색 어느 것도 모래 · 강바닥 · 옛 대지색(0.71, 0.67, 0.58)과 비슷하지 않다");
            ok &= Expect(report, Sandy(new Color(.71f, .67f, .58f)), "대조군 — 옛 대지색(모래색)은 같은 판정에서 모래로 잡힌다");

            var grid = new FireGrid(config, MapKind.City, 3);
            CityLayout city = grid.City;
            int houses = 0, housesLawn = 0, shops = 0, shopsLot = 0, apartments = 0, apartmentsLawn = 0, industrial = 0, industrialYard = 0, sandCells = 0, cityCells = 0, parking = 0;
            foreach (BuildingPlan plan in city.Buildings)
            {
                CityGround at = city.GroundAt(plan.Footprint.x, plan.Footprint.y);
                switch (plan.Type)
                {
                    case BuildingType.House or BuildingType.WoodenHouse or BuildingType.House2 or BuildingType.Townhouse or BuildingType.Villa: houses++; if (at == CityGround.Lawn) housesLawn++; break;
                    case BuildingType.ShopLow or BuildingType.ShopMid or BuildingType.Office or BuildingType.Midrise: shops++; if (at == CityGround.Lot) shopsLot++; break;
                    case BuildingType.Apartment: apartments++; if (at == CityGround.Lawn) apartmentsLawn++; break;
                    case BuildingType.Warehouse or BuildingType.Factory: industrial++; if (at == CityGround.IndustrialYard) industrialYard++; break;
                }
            }
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    CityGround g = city.GroundAt(x, y);
                    if (g == CityGround.Natural) continue;
                    cityCells++;
                    if (g == CityGround.Parking) parking++;
                    if (Sandy(palette.CityGroundColor(g))) sandCells++;
                }
            report.AppendLine($"    주택 {houses}채 중 잔디 마당 {housesLawn} · 상가 · 오피스 {shops} 중 포장 {shopsLot} · 아파트 {apartments} 중 잔디 {apartmentsLawn} · 공업 {industrial} 중 콘크리트 마당 {industrialYard} · 주차장 칸 {parking} · 도시 땅 {cityCells}칸 중 모래색 {sandCells}");
            ok &= Expect(report, houses > 0 && housesLawn == houses, "주택 · 목조 · 2층 · 연립 · 빌라는 잔디 마당 위에 선다");
            ok &= Expect(report, shops > 0 && shopsLot == shops, "상가 · 주상복합 · 오피스 · 15층은 보도와 같은 포장(Lot) 위에 선다");
            ok &= Expect(report, apartments > 0 && apartmentsLawn == apartments && parking > 0, "아파트는 잔디 위에 서고 단지 옆에 주차장 칸이 있다");
            ok &= Expect(report, industrial > 0 && industrialYard == industrial, "공업(창고 · 공장)은 콘크리트 마당 위에 선다");
            ok &= Expect(report, cityCells > 1000 && sandCells == 0, $"도시 땅 {cityCells}칸 어느 곳도 모래색이 아니다(강가 둑 · 강바닥은 물 모양이 따로 그린다)");
            return ok;
        }

        // ═══ ④ 같은 모델 연속 최대 2채 ════════════════════════════════════════════

        [MenuItem("Tools/ProjectBushfire/City Polish/Probe Building Repetition (4)")]
        public static void RunBuildingRepetition() => Run("건물 반복", CheckBuildingRepetition);

        /// <summary>길가(블록 · 정면 방향 · 도로 쪽 줄)마다 건물을 늘어놓아 같은 모델이 이어진 최대 길이를 돌려준다. useVariants가 거짓이면 종류의 본래 모델만(대조군).</summary>
        private static (int maxRun, int rows, int buildings, int changed, Dictionary<int, int> histogram) RepetitionOf(CityLayout city, bool useVariants)
        {
            var rows = new Dictionary<(int dx, int dy, int front, int block), List<BuildingPlan>>();
            // 블록 경계 — 두 건물 사이(앞줄 한 줄)에 도로 칸이 끼면 다른 블록이다(생성기의 블록 번호는 밖에 안 나온다).
            bool RoadBetween(BuildingPlan a, BuildingPlan b, bool vertical)
            {
                int from = vertical ? a.Footprint.xMax : a.Footprint.yMax, to = vertical ? b.Footprint.xMin : b.Footprint.yMin;
                RectInt f = a.Footprint;
                int line = a.Facing.y > 0 ? f.yMax - 1 : a.Facing.y < 0 ? f.yMin : a.Facing.x > 0 ? f.xMax - 1 : f.xMin;
                for (int k = from; k < to; k++)
                {
                    int x = vertical ? k : line, y = vertical ? line : k;
                    if (city.RoadClassAt(x, y) is not (RoadClass.None or RoadClass.Rural)) return true;
                }
                return false;
            }
            // 블록 번호 대신 정면 줄 둘레의 연결을 쓴다 — 같은 줄(정면 방향 · 도로 쪽 줄)에서 칸이 2칸 넘게 비면 끊는다.
            foreach (BuildingPlan plan in city.Buildings)
            {
                RectInt f = plan.Footprint;
                int front = plan.Facing.y > 0 ? f.yMax : plan.Facing.y < 0 ? f.yMin : plan.Facing.x > 0 ? f.xMax : f.xMin;
                var key = (plan.Facing.x, plan.Facing.y, front, 0);
                if (!rows.TryGetValue(key, out var list)) rows.Add(key, list = new List<BuildingPlan>());
                list.Add(plan);
            }
            int maxRun = 0, changed = 0;
            var histogram = new Dictionary<int, int>();
            foreach (var entry in rows)
            {
                bool vertical = entry.Key.dy != 0;
                var list = entry.Value.OrderBy(p => vertical ? p.Footprint.x : p.Footprint.y).ToList();
                string last = null;
                int run = 0, lastEnd = int.MinValue;
                BuildingPlan? lastPlan = null;
                foreach (BuildingPlan plan in list)
                {
                    int start = vertical ? plan.Footprint.xMin : plan.Footprint.yMin;
                    string id = useVariants ? plan.ModelId : BuildingTypes.ModelId(plan.Type, 0);
                    if (useVariants && plan.Variant != 0) changed++;
                    if (id == null) { last = null; run = 0; lastPlan = null; continue; }
                    bool sameStreet = lastPlan.HasValue && start - lastEnd <= 2 && !RoadBetween(lastPlan.Value, plan, vertical);
                    run = (id == last && sameStreet) ? run + 1 : 1;
                    lastPlan = plan;
                    last = id;
                    lastEnd = vertical ? plan.Footprint.xMax : plan.Footprint.yMax;
                    maxRun = Math.Max(maxRun, run);
                    histogram[run] = histogram.GetValueOrDefault(run) + 1;
                }
            }
            return (maxRun, rows.Count, city.Buildings.Count, changed, histogram);
        }

        private static bool CheckBuildingRepetition(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;
            foreach (int seed in new[] { config.Seed, 777, 4242 })
            {
                SimConfig other = UnityEngine.Object.Instantiate(config);
                try
                {
                    other.RestoreWorldIdentity(seed, config.GridWidth, config.GridHeight);
                    var grid = new FireGrid(other, MapKind.City, 3);
                    CityLayout city = grid.City;
                    var after = RepetitionOf(city, true);
                    var before = RepetitionOf(city, false);
                    string Hist(Dictionary<int, int> h) => string.Join(" · ", h.OrderBy(p => p.Key).Select(p => $"{p.Key}채 이어짐 {p.Value}곳"));
                    report.AppendLine($"    시드 {seed}: 건물 {after.buildings}채 · 길가 줄 {after.rows}개 · 변형으로 바꾼 건물 {after.changed}채 — 같은 모델 연속 최대 {after.maxRun}채(변형 전 {before.maxRun}채) · {Hist(after.histogram)}");
                    ok &= Expect(report, after.maxRun <= 2, $"시드 {seed} — 같은 모델이 연달아 2채를 넘지 않는다(최대 {after.maxRun})");
                    if (seed == config.Seed) ok &= Expect(report, before.maxRun > 2, $"대조군 — 변형 없이 종류의 본래 모델만 쓰면 같은 모델이 {before.maxRun}채까지 이어진다(검사가 ✘를 낼 수 있다)");
                    // 시뮬 불변 — 변형은 모델만 바꾼다: 바닥 칸 크기 · 높이 등급이 종류의 표와 같고, 변형 번호가 표 안이다.
                    bool sim = true;
                    foreach (BuildingPlan plan in city.Buildings)
                    {
                        Vector2Int cells = BuildingTypes.CellsOf(plan.Type, city.GeneratorVersion);
                        bool sizeOk = (plan.Footprint.width == cells.x && plan.Footprint.height == cells.y) || (plan.Footprint.width == cells.y && plan.Footprint.height == cells.x);
                        string[] ids = BuildingTypes.ModelIds(plan.Type);
                        sim &= sizeOk && plan.Height == BuildingTypes.HeightOf(plan.Type) && ids != null && plan.Variant < ids.Length;
                    }
                    ok &= Expect(report, sim, $"시드 {seed} — 바닥 칸 · 높이 등급은 종류 표 그대로(변형은 그리는 모델만 바꾼다 — 시뮬 불변)");
                }
                finally { UnityEngine.Object.DestroyImmediate(other); }
            }
            return ok;
        }

        // ═══ ⑤ 막다른 길 끝 외 모든 교차로에 신호 · 횡단보도 · 정지선 ═════════════════

        [MenuItem("Tools/ProjectBushfire/City Polish/Probe All Signals (5)")]
        public static void RunAllSignals() => Run("모든 교차로 신호", CheckAllSignals);

        /// <summary>검사 쪽의 따로 쓴 정의(생성기와 같은 판정을 다시 쓴 것) — 길 이웃이 셋 이상이고, 셋이면 곧은 두 길에 가로로 이웃 없는 줄기가 붙은 T자. 나란한 두 길의 칸은 아니다.</summary>
        private static bool IsRealJunction(CityLayout city, int x, int y, int around)
        {
            if (around < 3) return false;
            if (around == 4) return true;
            Vector2Int[] four = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };
            bool Road(int cx, int cy) => city.RoadClassAt(cx, cy) is not (RoadClass.None or RoadClass.Rural);
            for (int k = 0; k < 4; k++)
            {
                Vector2Int d = four[k];
                if (!Road(x + d.x, y + d.y) || Road(x - d.x, y - d.y)) continue;
                Vector2Int side = four[(k + 1) % 4];
                if (!Road(x + d.x + side.x, y + d.y + side.y) && !Road(x + d.x - side.x, y + d.y - side.y)) return true;
            }
            return false;
        }

        private static bool CheckAllSignals(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            bool ok = true;
            var (streets, grid, config) = BuildProbeStreets(baseConfig, catalog);
            try
            {
                CityLayout city = grid.City;
                int bitCount(int a) => (a & 1) + (a >> 1 & 1) + (a >> 2 & 1) + (a >> 3 & 1);
                var junctions = city.Intersections.Where(i => bitCount(i.Arms) >= 3).ToList();
                var deadEnds = city.Intersections.Where(i => bitCount(i.Arms) <= 2).ToList();
                var signalJunctions = city.Intersections.Where(i => i.Signal).ToList();
                int arms = signalJunctions.Sum(i => bitCount(i.Arms));
                // 옛 규칙(간선이 낀 교차로만) — 도로 줄 등급으로 같은 식을 다시 계산한다(대조군).
                var arterial = new Dictionary<Vector2Int, int>();
                var collector = new Dictionary<Vector2Int, int>();
                foreach (RoadLine line in city.Roads.Where(l => l.Class != RoadClass.Rural))
                    foreach (Vector2Int c in line.Cells.Distinct())
                    {
                        if (line.Class == RoadClass.Arterial) arterial[c] = arterial.GetValueOrDefault(c) + 1;
                        else if (line.Class == RoadClass.Collector) collector[c] = collector.GetValueOrDefault(c) + 1;
                    }
                int oldSignals = city.Intersections.Count(i => !city.IsBridge(i.Cell.x, i.Cell.y) &&
                    (arterial.GetValueOrDefault(i.Cell) >= 2 || (arterial.GetValueOrDefault(i.Cell) >= 1 && collector.GetValueOrDefault(i.Cell) >= 1)));
                int junctionCells = 0, withoutSignal = 0;
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        var c = new Vector2Int(x, y);
                        if (city.RoadClassAt(x, y) is RoadClass.None or RoadClass.Rural || city.IsBridge(x, y)) continue;
                        int around = 0;
                        foreach (Vector2Int d in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                            if (city.RoadClassAt(x + d.x, y + d.y) is not (RoadClass.None or RoadClass.Rural)) around++;
                        if (!IsRealJunction(city, x, y, around)) continue;
                        junctionCells++;
                        if (!city.Intersections.Any(i => i.Signal && Mathf.Abs(i.Cell.x - x) <= 2 && Mathf.Abs(i.Cell.y - y) <= 2)) withoutSignal++;
                    }
                report.AppendLine($"    교차로 {city.Intersections.Count}곳 — 십자 · T자 {junctions.Count} · 꺾이는 길 · 막다른 끝 {deadEnds.Count} · 신호 교차로 {signalJunctions.Count}(옛 규칙 {oldSignals}) · 길 셋 이상이 만나는 칸 {junctionCells}");
                report.AppendLine($"    신호등 머리 {streets.Signals} · 횡단보도 {streets.CrosswalkCount} · 정지선 {streets.StopLineCount} (신호 교차로의 길 수 합 {arms})");
                ok &= Expect(report, junctions.Where(i => !city.IsBridge(i.Cell.x, i.Cell.y)).All(i => i.Signal), "십자 · T자 교차로(길 셋 이상 · 다리 위 아님)는 모두 신호 교차로다");
                ok &= Expect(report, deadEnds.All(i => !i.Signal), "막다른 길 끝 · 꺾이는 길(길 둘 이하)에는 신호가 없다");
                int shown = 0;
                for (int y = 0; y < grid.Height && shown < 8; y++)
                    for (int x = 0; x < grid.Width && shown < 8; x++)
                    {
                        if (city.RoadClassAt(x, y) is RoadClass.None or RoadClass.Rural || city.IsBridge(x, y)) continue;
                        int around = 0;
                        foreach (Vector2Int d in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                            if (city.RoadClassAt(x + d.x, y + d.y) is not (RoadClass.None or RoadClass.Rural)) around++;
                        if (!IsRealJunction(city, x, y, around) || city.Intersections.Any(i => i.Signal && Mathf.Abs(i.Cell.x - x) <= 2 && Mathf.Abs(i.Cell.y - y) <= 2)) continue;
                        shown++;
                        string classes = string.Join("", new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left }.Select(d => ((int)city.RoadClassAt(x + d.x, y + d.y)).ToString()));
                        report.AppendLine($"      신호 없는 길 셋 이상 칸 ({x},{y}) 등급 {city.RoadClassAt(x, y)} · 위 오른쪽 아래 왼쪽 등급 {classes} · 교차로 목록에 {(city.Intersections.Any(i => i.Cell == new Vector2Int(x, y)) ? "있음" : "없음")}");
                    }
                ok &= Expect(report, junctionCells > 0 && withoutSignal == 0, $"길 셋 이상이 만나는 도로 칸 {junctionCells}곳 모두 2칸 안에 신호 교차로가 있다(없는 곳 {withoutSignal})");
                ok &= Expect(report, streets.Signals >= arms * .95f && streets.CrosswalkCount >= arms * .95f && streets.StopLineCount >= arms * .95f,
                    $"신호 교차로마다 길마다 신호등 · 횡단보도 · 정지선이 있다(머리 {streets.Signals} · 횡단보도 {streets.CrosswalkCount} · 정지선 {streets.StopLineCount} / 길 수 {arms})");
                ok &= Expect(report, signalJunctions.Count > oldSignals, $"대조군 — 옛 규칙은 신호 교차로가 {oldSignals}곳뿐이라 같은 판정에서 {junctions.Count - oldSignals}곳이 빠진다");

                // 교통이 막혀 멈추는 곳이 없다 — 지도 전체에서 600초를 돌려 어떤 차도 오래(3주기) 서 있지 않다.
                var traffic = new CityTraffic();
                traffic.Bind(grid, config, 12345);
                var view = new RectInt(0, 0, grid.Width, grid.Height);
                var still = new float[CityTraffic.CarLimit];
                float longest = 0f, travelled = 0f;
                int carsSeen = 0;
                var previous = new Vector2[CityTraffic.CarLimit];
                for (int step = 0; step < 12000; step++)
                {
                    traffic.Step(.05f, view);
                    for (int i = 0; i < traffic.Cars.Count; i++)
                    {
                        CityTraffic.Car car = traffic.Cars[i];
                        if (!car.Active) { still[i] = 0f; continue; }
                        if (step % 100 == 0 && step > 0) { travelled += Vector2.Distance(car.Position, previous[i]); previous[i] = car.Position; }
                        if (car.Speed < .01f) { still[i] += .05f; longest = Mathf.Max(longest, still[i]); }
                        else still[i] = 0f;
                        if (step == 11999) carsSeen++;
                    }
                }
                for (int i = 0; i < traffic.Cars.Count; i++)
                {
                    CityTraffic.Car car = traffic.Cars[i];
                    if (car.Active && still[i] >= 60f)
                        report.AppendLine($"      오래 선 차 #{i}: {still[i]:F0}초 · {car.From}→{car.To}→{(car.HasNext ? car.Next.ToString() : "끝")} · 진행 {car.Progress:F2} · 속도 {car.Speed:F3} · 신호에 걸림 {car.HeldAt} · " +
                                          $"등급 {city.RoadClassAt(car.From.x, car.From.y)}/{city.RoadClassAt(car.To.x, car.To.y)} · 다음 신호 {(traffic.IsSignal(car.To) ? traffic.LightFor(car.To, car.To - car.From).ToString() : "없음")}");
                }
                report.AppendLine($"    교통 600초 — 마지막 순간 차 {carsSeen}대 · 한 대가 계속 서 있던 가장 긴 시간 {longest:F0}초(신호 한 주기 {CityTraffic.Cycle:F0}초) · 5초마다 잰 이동 {travelled:F0}칸");
                report.AppendLine($"    안전판(45초 넘게 서로 막힌 차를 치움)이 600초 동안 치운 차 {traffic.StuckRemovals}대");
                ok &= Expect(report, longest <= CityTraffic.Cycle * 3f && travelled > 100f, $"교통이 막히지 않는다 — 가장 오래 선 차 {longest:F0}초 ≤ 3주기({CityTraffic.Cycle * 3f:F0}초) · 이동 {travelled:F0}칸");
            }
            finally { UnityEngine.Object.DestroyImmediate(config); }
            return ok;
        }

        // ═══ ⑦ 그래픽 품질 단계 값 ═══════════════════════════════════════════════

        [MenuItem("Tools/ProjectBushfire/City Polish/Probe Quality Levels (7)")]
        public static void RunQualityLevels() => Run("그래픽 품질 단계", CheckQualityLevels);

        private static bool CheckQualityLevels(StringBuilder report)
        {
            bool ok = true;
            GraphicsLevel low = GraphicsLevel.For(0), normal = GraphicsLevel.For(1), high = GraphicsLevel.For(2);
            foreach (int level in new[] { 0, 1, 2 })
            {
                GraphicsLevel g = GraphicsLevel.For(level);
                report.AppendLine($"    {GraphicsLevel.Names[level]}: 풀잎 밀도 {g.GrassDensity} · 풀 {g.Grass.x:F0}→{g.Grass.y:F0}m · 나무 모델 {g.TreeImpostor:F0}m · 건물 원본 {g.Buildings}채 {g.ModelPixels:F0}px · 그림자 {g.ShadowReach}배 {g.ShadowCascades}단계 {g.ShadowResolution}px · " +
                                  $"SSAO {g.AmbientOcclusion} · 빛 번짐 {g.Bloom} · 물 반사 {g.WaterReflections} · 화면 {g.RenderScale} · {g.Antialiasing}");
            }
            ok &= Expect(report, low.GrassDensity == 0f && normal.GrassDensity == 1f && high.GrassDensity >= 1.5f, "풀 — 낮음은 풀잎 없음(덤불만) · 보통 1 · 높음 1.5배 빽빽");
            ok &= Expect(report, low.Grass.y < normal.Grass.y && normal.Grass.y < high.Grass.y && high.Grass.y >= 600f, "풀이 사라지는 거리 낮음 < 보통 < 높음(더 멀리)");
            ok &= Expect(report, low.ShadowReach < normal.ShadowReach && normal.ShadowReach < high.ShadowReach && low.ShadowResolution < normal.ShadowResolution && normal.ShadowResolution < high.ShadowResolution,
                "그림자 — 낮음은 짧고 낮은 해상도 · 높음은 더 멀고 선명(해상도 1,024 < 2,048 < 4,096)");
            ok &= Expect(report, low.AmbientOcclusion == 0 && normal.AmbientOcclusion == 1 && high.AmbientOcclusion == 2 && !low.Bloom && normal.Bloom && high.Bloom, "SSAO 끔 · 보통 · 높음 · 빛 번짐은 낮음만 끔");
            ok &= Expect(report, low.WaterReflections == 0f && normal.WaterReflections == 1f && high.WaterReflections > 1.5f, "물 반사 — 낮음 없음 · 보통 · 높음 강하게");
            ok &= Expect(report, low.TreeImpostor < normal.TreeImpostor && Mathf.Approximately(high.TreeImpostor, normal.TreeImpostor * 2f), "나무 모델 거리 — 낮음 가까이만 · 높음은 보통의 2배");
            ok &= Expect(report, low.ModelPixels > normal.ModelPixels && Mathf.Approximately(high.ModelPixels * 2f, normal.ModelPixels) && low.Buildings < normal.Buildings && normal.Buildings < high.Buildings,
                "건물 원본 모델 — 낮음은 큰 건물만(임포스터 비중 높게) · 높음은 거리 2배(문턱 px 절반) · 채 수 50 < 250 < 500");
            ok &= Expect(report, normal.Grass == new Vector2(180f, 500f) && Mathf.Approximately(normal.TreeImpostor, 200f) && normal.Buildings == 250 && normal.ShadowCascades == 2 && normal.AmbientOcclusion == 1 &&
                                 Mathf.Approximately(normal.ModelPixels, MeshyLibrary.DefaultDetailPixels), "보통은 B2 값 그대로(풀 180→500m · 나무 200m · 원본 건물 250채 · 그림자 2단계)");
            ok &= Expect(report, GraphicsLevel.For(7).Grass == normal.Grass && GraphicsLevel.Default == 1, "알 수 없는 값은 보통으로");
            // 대조군 — B2의 낮음 · 높음은 풀 밀도 · 그림자 해상도 · 물 반사 세기가 보통과 같아(= 눈에 안 띄었다) 같은 판정에서 ✘다.
            bool oldDiffers = low.GrassDensity != normal.GrassDensity && high.WaterReflections != normal.WaterReflections;
            ok &= Expect(report, oldDiffers, "대조군 — 풀 밀도 · 물 반사 세기가 단계마다 다르다(B2에는 이 축이 없어 낮음 · 보통 · 높음이 거의 같게 보였다)");
            return ok;
        }
    }
}
