using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Bushfire.Render;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 문 캡처(2026-12-19) — Meshy 모델마다 네 옆면(앞 +Z · 뒤 −Z · 오른쪽 +X · 왼쪽 −X)을 직교 투영으로 찍어 「문이 어느 면의 어디에 있나」를
    /// 사람이 그림에서 m 단위로 읽게 한다. 모델은 게임이 그리는 그대로다 — <see cref="MeshyModel.Lod"/>(0) 메시 · <see cref="MeshyModel.MeshToModel"/>(0)
    /// (실제 크기 · 바닥 y=0 · 가로 가운데 원점 · 앞 +Z) · 단계 0 재질의 기본색 그림.
    ///
    /// 모델마다 남기는 것(<c>-doorshotsout &lt;폴더&gt;</c> · 없으면 <see cref="DefaultOutput"/>):
    ///   <c>&lt;id&gt;_front|back|right|left.png</c> 768×768 — 카메라는 그 면 쪽에서 수평보다 8° 위. 네 장이 같은 축척(직교 반 변)이다.
    ///   <c>&lt;id&gt;_sheet.png</c> 1536×1596 — 2×2(왼쪽 위 앞 · 오른쪽 위 뒤 · 왼쪽 아래 오른쪽(+X) · 오른쪽 아래 왼쪽(−X))와 그림마다 아래 30px 자:
    ///     1m마다 눈금(5m마다 긴 눈금) · 빨간 눈금 = 모델 원점(앞 · 뒤는 x=0, 오른쪽 · 왼쪽은 z=0) · 초록 덩어리 = 그림에서 모델 +X(앞 · 뒤) 또는 +Z(오른쪽 · 왼쪽) 쪽 끝.
    ///   <c>&lt;id&gt;.json</c> — 크기 · 직교 반 변 · px/m · 면마다 「그림 오른쪽이 모델의 어느 축인가」(카메라 오른쪽 벡터에서 계산한 값).
    ///   높은 건물(전체 틀이 가로 틀의 1.25배를 넘는 모델)은 1m가 몇 px뿐이라 문이 안 읽힌다 — 바닥 쪽만 가로에 맞춰 확대한
    ///   <c>&lt;id&gt;_base_front|…png</c> · <c>&lt;id&gt;_base_sheet.png</c>를 덧붙인다(json의 <c>base</c>).
    ///
    /// 그리기는 임포스터 굽기(<see cref="MeshyImpostorBake"/>)와 같은 길이다 — 명령 버퍼 + 굽기 셰이더(기본색 × 고정 빛). 이 프로젝트의 배치모드(URP)에서
    /// 이미 도는 것이 확인된 방식이라 그대로 쓴다(카메라 · 미리보기 장면을 따로 세우면 URP 빛 설정 · 비동기 셰이더 컴파일이 새 변수가 된다).
    /// 굽기 셰이더의 빛은 세계 좌표에 고정(위 · +X · +Z 쪽)이라, 카메라를 돌리는 대신 <b>모델과 카메라를 함께 돌려</b> 찍는 면이 늘 세계 +Z를 보게 한다 —
    /// 그러면 빛이 언제나 카메라 쪽 왼쪽 위에서 온다(네 면의 밝기가 같다).
    /// 그래픽 장치가 있어야 한다(-nographics 불가).
    ///   배치: -executeMethod Bushfire.EditorTools.MeshyDoorShots.Run [-doorshotsout 폴더] [-doorshotsonly id,id] [-doorshotsdecals]
    ///
    /// 덧붙임 그림(2026-12-20 · <c>-doorshotsdecals</c>) — 덧붙임(<see cref="ModelDecals"/> · <c>Resources/Meshy/decals.json</c>)이 있는 모델은 같은 카메라 · 같은 배치로
    /// 모델 위에 덧붙임 메시(문 · 창 · 난간 — <see cref="ModelDecals.BuildMesh"/>가 만든 것 그대로 · 모델 좌표라 단위 행렬 · 팔레트 색)를 같이 그린
    /// <c>&lt;id&gt;_decal_front|…png</c> · <c>&lt;id&gt;_decal_sheet.png</c>(높은 모델은 <c>&lt;id&gt;_decal_base_sheet.png</c>도)를 덧붙인다 — 원래 그림과 나란히 놓고 본다.
    /// </summary>
    public static class MeshyDoorShots
    {
        public const string DefaultOutput = @"D:\Unity\_BushfireTemp\osm\doorshots";
        public const int ViewPixels = 768, RulerPixels = 30, Supersample = 2;
        public const int SheetWidth = ViewPixels * 2, SheetHeight = (ViewPixels + RulerPixels) * 2;   // 1536 × 1596
        public const float ElevationDegrees = 8f;
        /// <summary>틀 여백 — 경계 상자의 화면 반 변 × 1.06.</summary>
        public const float FrameMargin = 1.06f;
        /// <summary>전체 틀이 가로 틀의 이 배수를 넘으면(높은 건물) 바닥 확대 그림을 덧붙인다.</summary>
        public const float BaseSetRatio = 1.25f;
        private const string BakeShaderPath = "Assets/_Project/Scripts/Editor/BuildingImpostorBake.shader";
        private const string PalettePath = "Assets/_Project/Data/FirePalette.asset";

        // 캡처 그림의 색 — 게임 화면 색(팔레트)이 아니라 이 도구가 내는 그림의 종이 · 눈금 색이라 여기 둔다.
        private static readonly Color32 Background = new(217, 217, 217, 255);   // 밝은 회색 0.85
        private static readonly Color32 RulerPaper = new(246, 246, 246, 255);
        private static readonly Color32 RulerTick = new(40, 40, 40, 255);
        private static readonly Color32 RulerOrigin = new(220, 0, 0, 255);
        private static readonly Color32 RulerPlus = new(0, 170, 60, 255);
        private const int TickShort = 9, TickLong = 18, PlusBlockWidth = 36, PlusBlockHeight = 12;

        private readonly struct View
        {
            public readonly string Name;
            /// <summary>카메라가 서는 쪽(모델 좌표 단위 벡터) — 그 면이 보인다.</summary>
            public readonly Vector3 Side;
            /// <summary>자가 재는 모델 축(+ 방향 단위 벡터) · 이름.</summary>
            public readonly Vector3 RulerAxis;
            public readonly string AxisName;

            public View(string name, Vector3 side, Vector3 rulerAxis, string axisName)
            {
                Name = name;
                Side = side;
                RulerAxis = rulerAxis;
                AxisName = axisName;
            }
        }

        /// <summary>순서가 곧 시트 자리다 — 0 왼쪽 위 · 1 오른쪽 위 · 2 왼쪽 아래 · 3 오른쪽 아래.</summary>
        private static readonly View[] Views =
        {
            new("front", Vector3.forward, Vector3.right, "X"),
            new("back", Vector3.back, Vector3.right, "X"),
            new("right", Vector3.right, Vector3.forward, "Z"),
            new("left", Vector3.left, Vector3.forward, "Z"),
        };

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Capture Meshy Door Shots")]
        public static void Run()
        {
            if (Application.isBatchMode) Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            bool ok;
            try
            {
                ok = Capture(CommandLineValue("-doorshotsout") ?? DefaultOutput, CommandLineValue("-doorshotsonly"), out string report,
                             Array.IndexOf(Environment.GetCommandLineArgs(), "-doorshotsdecals") >= 0);
                if (ok) Debug.Log(report); else Debug.LogError(report);
            }
            catch (Exception e)
            {
                Debug.LogError("[문 캡처] 예외: " + e);
                ok = false;
            }
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }

        private static string CommandLineValue(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == key) return args[i + 1];
            return null;
        }

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Capture Meshy Door Shots (with model decals)")]
        public static void RunWithDecals()
        {
            bool ok = Capture(CommandLineValue("-doorshotsout") ?? DefaultOutput, CommandLineValue("-doorshotsonly"), out string report, true);
            if (ok) Debug.Log(report); else Debug.LogError(report);
        }

        /// <summary>
        /// manifest.json의 모든 id(프리팹이 있는 것)를 찍는다. <paramref name="only"/> = 쉼표로 이은 id만(없으면 전부).
        /// <paramref name="decals"/> = 덧붙임이 있는 모델은 덧붙임을 같이 그린 그림(<c>_decal_</c>)도 낸다.
        /// </summary>
        public static bool Capture(string outDir, string only, out string report, bool decals = false)
        {
            var log = new StringBuilder($"[문 캡처] Meshy 모델 네 면(직교 · 수평보다 {ElevationDegrees:0}° 위 · {ViewPixels}px) → {outDir}\n");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                log.AppendLine("  ✘ 그래픽 장치가 없다(-nographics) — 그림을 못 그린다");
                log.AppendLine("▶ 실패");
                report = log.ToString();
                return false;
            }
            Directory.CreateDirectory(outDir);
            HashSet<string> filter = null;
            if (!string.IsNullOrWhiteSpace(only))
            {
                filter = new HashSet<string>(StringComparer.Ordinal);
                foreach (string part in only.Split(',')) if (part.Trim().Length > 0) filter.Add(part.Trim());
            }

            int done = 0, failed = 0, skipped = 0;
            // 셰이더가 아직 컴파일 중이면 편집기는 임시 셰이더(하늘색)로 그린다 — 찍는 동안은 기다렸다 그리게 한다.
            bool asyncBefore = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            try
            {
                using var stage = new Stage();
                log.AppendLine(stage.Calibrate());
                if (decals)
                {
                    ModelDecals.Reload();   // 방금 구운 파일을 읽게
                    stage.SetOverlayColors(AssetDatabase.LoadAssetAtPath<FirePalette>(PalettePath));
                }
                foreach (var (id, _) in MeshyModelImport.ReadManifest())
                {
                    if (filter != null && !filter.Contains(id)) continue;
                    string prefabPath = $"{MeshyModelImport.PrefabFolder}/{id}.prefab";
                    GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                    MeshyModel model = prefab != null ? prefab.GetComponent<MeshyModel>() : null;
                    if (model == null)
                    {
                        skipped++;
                        Debug.Log($"[문 캡처] {id} — 프리팹 없음({prefabPath}) · 건너뜀");
                        log.AppendLine($"  · {id} — 프리팹 없음 · 건너뜀");
                        continue;
                    }
                    try
                    {
                        string line = CaptureModel(stage, id, model, outDir, decals);
                        done++;
                        Debug.Log($"[문 캡처] {id} ✔ {line}");
                        log.AppendLine($"  ✔ {id,-24} {line}");
                    }
                    catch (Exception e)
                    {
                        failed++;
                        Debug.LogError($"[문 캡처] {id} ✘ {e.GetType().Name} {e.Message}");
                        log.AppendLine($"  ✘ {id}: {e.GetType().Name} {e.Message}");
                    }
                }
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = asyncBefore;
            }
            bool ok = failed == 0 && done > 0;
            log.AppendLine($"  모델 {done}개 캡처 · 실패 {failed} · 프리팹 없어 건너뜀 {skipped}");
            log.AppendLine(ok ? "▶ 통과" : "▶ 실패");
            report = log.ToString();
            return ok;
        }

        // ═══ 모델 하나 ═══════════════════════════════════════════════════════════

        private static string CaptureModel(Stage stage, string id, MeshyModel model, string outDir, bool decals)
        {
            Mesh mesh = model.Lod(0);
            if (mesh == null) throw new InvalidOperationException("단계 0 메시가 없다");
            Matrix4x4 toModel = model.MeshToModel(0);
            Texture texture = BaseTexture(model.Material(0));
            Bounds bounds = ModelBounds(mesh, toModel);

            // 전체 — 그림 가운데 = 모델 원점 위(가로) · 경계 상자 높이의 절반(세로). 네 면의 여덟 꼭짓점이 다 들어오는 반 변 하나를 네 장이 같이 쓴다.
            var centre = new Vector3(0f, bounds.center.y, 0f);
            float fit = 0f, wide = 0f;
            foreach (View view in Views)
            {
                CameraFrame(view.Side, out _, out Quaternion look);
                Vector3 right = look * Vector3.right, up = look * Vector3.up;
                foreach (Vector3 corner in Corners(bounds))
                {
                    float across = Mathf.Abs(Vector3.Dot(corner - centre, right));
                    fit = Mathf.Max(fit, across, Mathf.Abs(Vector3.Dot(corner - centre, up)));
                    wide = Mathf.Max(wide, across);
                }
            }
            if (fit <= 0f) throw new InvalidOperationException("경계 상자가 비었다");
            float half = fit * FrameMargin;
            RenderSet(stage, mesh, toModel, texture, bounds, centre, half, outDir, id, "");

            // 바닥 확대(높은 모델만) — 가로에 맞춘 반 변, 바닥(가까운 쪽 아래 모서리)이 그림 아래 여백에 닿게 가운데 높이를 잡는다.
            float baseHalf = wide * FrameMargin;
            bool tall = baseHalf > 0f && half > baseHalf * BaseSetRatio;
            Vector3 baseCentre = centre;
            if (tall)
            {
                float el = ElevationDegrees * Mathf.Deg2Rad;
                baseCentre = new Vector3(0f, bounds.min.y + wide * (1f - Mathf.Sin(el)) / Mathf.Cos(el), 0f);
                RenderSet(stage, mesh, toModel, texture, bounds, baseCentre, baseHalf, outDir, id, "base_");
            }

            // 덧붙임 그림 — 같은 가운데 · 같은 반 변(틀을 안 바꾼다 — 원래 그림과 겹쳐 볼 수 있게). 차양 · 난간이 틀 여백 밖으로 조금 나갈 수 있다.
            int decalPieces = 0;
            if (decals && stage.HasOverlayColors && ModelDecals.For(id) is ModelDecalModel decalModel && ModelDecals.BuildMesh(decalModel) is Mesh decalMesh)
            {
                try
                {
                    stage.Overlay = decalMesh;
                    RenderSet(stage, mesh, toModel, texture, bounds, centre, half, outDir, id, "decal_");
                    if (tall) RenderSet(stage, mesh, toModel, texture, bounds, baseCentre, baseHalf, outDir, id, "decal_base_");
                    decalPieces = decalModel.pieces.Length;
                }
                finally
                {
                    stage.Overlay = null;
                    UnityEngine.Object.DestroyImmediate(decalMesh);
                }
            }

            File.WriteAllText(Path.Combine(outDir, id + ".json"), Json(id, model, bounds, centre, half, tall, baseCentre, baseHalf), new UTF8Encoding(false));
            Vector3 s = model.sizeMeters;
            return $"{N(s.x, "0.0")} × {N(s.y, "0.0")} × {N(s.z, "0.0")}m · 반 변 {N(half, "0.00")}m · {N(ViewPixels / (2f * half), "0.0")}px/m" +
                   (tall ? $" · 바닥 확대 {N(ViewPixels / (2f * baseHalf), "0.0")}px/m" : "") + (texture == null ? " · ⚠ 기본색 그림 없음" : "") +
                   (decalPieces > 0 ? $" · 덧붙임 {decalPieces}조각 그림(_decal_sheet)" : "");
        }

        /// <summary>네 면 + 시트 한 벌(<paramref name="prefix"/> = "" 전체 · "base_" 바닥 확대).</summary>
        private static void RenderSet(Stage stage, Mesh mesh, Matrix4x4 toModel, Texture texture, Bounds bounds, Vector3 centre, float half,
                                      string outDir, string id, string prefix)
        {
            float radius = 0f;   // 카메라 거리 · 먼 면을 정한다 — 가운데에서 가장 먼 꼭짓점
            foreach (Vector3 corner in Corners(bounds)) radius = Mathf.Max(radius, (corner - centre).magnitude);
            radius = Mathf.Max(radius, half) * 1.02f;
            var shots = new Color32[Views.Length][];
            for (int v = 0; v < Views.Length; v++)
            {
                shots[v] = stage.Shot(mesh, toModel, texture, Views[v].Side, centre, half, radius);
                SavePng(shots[v], ViewPixels, ViewPixels, Path.Combine(outDir, $"{id}_{prefix}{Views[v].Name}.png"));
            }
            SavePng(ComposeSheet(shots, centre, half), SheetWidth, SheetHeight, Path.Combine(outDir, $"{id}_{prefix}sheet.png"));
        }

        /// <summary>
        /// 그 면을 보는 카메라(모델 좌표) — 가운데에서 카메라 쪽 단위 벡터와 카메라 방향. 그림 오른쪽 · 위 = <c>look * Vector3.right</c> · <c>look * Vector3.up</c>.
        /// 그리기 · 자 · json이 모두 이 함수 하나에서 방향을 받는다(「그림 오른쪽이 모델의 어느 쪽인가」를 두 곳에서 따로 알지 않게).
        /// </summary>
        private static void CameraFrame(Vector3 side, out Vector3 toEye, out Quaternion look)
        {
            float el = ElevationDegrees * Mathf.Deg2Rad;
            toEye = side * Mathf.Cos(el) + Vector3.up * Mathf.Sin(el);
            look = Quaternion.LookRotation(-toEye, Vector3.up);
        }

        private static IEnumerable<Vector3> Corners(Bounds bounds)
        {
            Vector3 lo = bounds.min, hi = bounds.max;
            for (int i = 0; i < 8; i++)
                yield return new Vector3((i & 1) == 0 ? lo.x : hi.x, (i & 2) == 0 ? lo.y : hi.y, (i & 4) == 0 ? lo.z : hi.z);
        }

        /// <summary>모델 좌표의 경계(꼭짓점을 실제로 옮겨 잰다 — 프리팹의 sizeMeters는 크기만 알고 자리는 모른다).</summary>
        private static Bounds ModelBounds(Mesh mesh, Matrix4x4 toModel)
        {
            Vector3[] vertices = mesh.vertices;
            if (vertices.Length == 0) throw new InvalidOperationException("메시 꼭짓점을 못 읽었다");
            var bounds = new Bounds(toModel.MultiplyPoint3x4(vertices[0]), Vector3.zero);
            foreach (Vector3 vertex in vertices) bounds.Encapsulate(toModel.MultiplyPoint3x4(vertex));
            return bounds;
        }

        /// <summary>단계 0 재질의 기본색 그림(가져오기가 _BaseMap · _MainTex에 같은 그림을 넣는다).</summary>
        private static Texture BaseTexture(Material material)
        {
            if (material == null) return null;
            if (material.HasProperty("_BaseMap") && material.GetTexture("_BaseMap") != null) return material.GetTexture("_BaseMap");
            return material.HasProperty("_MainTex") ? material.GetTexture("_MainTex") : null;
        }

        // ═══ 그리기 ══════════════════════════════════════════════════════════════

        private sealed class Stage : IDisposable
        {
            private readonly Material material;
            private readonly RenderTexture target;
            private readonly Texture2D read;
            // 읽어 온 그림이 카메라 기준으로 뒤집혀 있나 · 앞뒤 면 판정이 뒤집혀 있나 — 장치 · 투영 관례에 달려 있어 추측하지 않고 Calibrate가 잰다.
            private bool flipX, flipY, invertCulling;
            // 덧붙임(모델 좌표 메시 · 색 칸별 서브메시) — 있으면 모델 뒤에 같은 카메라로 그린다. 색 칸마다 팔레트 색 1×1 그림을 문 재질.
            public Mesh Overlay;
            private Material[] overlayMaterials;
            private Texture2D[] overlayTextures;
            public bool HasOverlayColors => overlayMaterials != null;
            private const int Size = ViewPixels * Supersample;
            private const float CalibrationContrast = 4f;   // 앞면 판 · 뒷면 판의 밝기 차(0~255)가 이보다 작으면 못 가른 것

            public Stage()
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(BakeShaderPath);
                if (shader == null) throw new InvalidOperationException($"굽기 셰이더를 못 찾음: {BakeShaderPath}");
                material = new Material(shader);
                target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                read = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            }

            /// <summary>덧붙임 색 칸의 재질을 만든다(팔레트가 없으면 덧붙임 그림을 안 낸다).</summary>
            public void SetOverlayColors(FirePalette palette)
            {
                if (palette == null || overlayMaterials != null) return;
                overlayMaterials = new Material[ModelDecals.SlotCount];
                overlayTextures = new Texture2D[ModelDecals.SlotCount];
                for (int slot = 0; slot < ModelDecals.SlotCount; slot++)
                {
                    Color color = ModelDecals.SlotColor(palette, slot);
                    color.a = 1f;
                    overlayTextures[slot] = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    overlayTextures[slot].SetPixel(0, 0, color);
                    overlayTextures[slot].Apply(false);
                    overlayMaterials[slot] = new Material(material);
                    overlayMaterials[slot].SetTexture("_BaseMap", overlayTextures[slot]);
                }
            }

            /// <summary>한 면을 찍어 768² 그림(아래 줄부터 · 배경 위에 얹음)으로 돌려준다.</summary>
            public Color32[] Shot(Mesh mesh, Matrix4x4 toModel, Texture texture, Vector3 side, Vector3 centre, float half, float radius) =>
                Resolve(Draw(mesh, toModel, texture, side, centre, half, radius));

            /// <summary>그려서 읽은 그대로(확대 표본 · 뒤집기 전 · 안 그린 곳은 알파 0).</summary>
            private Color32[] Draw(Mesh mesh, Matrix4x4 toModel, Texture texture, Vector3 side, Vector3 centre, float half, float radius)
            {
                CameraFrame(side, out Vector3 toEye, out Quaternion look);
                // 찍는 면이 세계 +Z를 보게 모델 · 카메라를 함께 y축으로 돌린다(굽기 셰이더의 빛이 세계에 고정이라 — 클래스 설명).
                // 함께 돌리므로 그림은 「모델 좌표의 카메라(CameraFrame)」가 본 것과 같다.
                Quaternion turn = Quaternion.Euler(0f, -Mathf.Atan2(side.x, side.z) * Mathf.Rad2Deg, 0f);
                Vector3 eye = turn * (centre + toEye * (radius * 3f));
                Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(eye, turn * look, Vector3.one).inverse;
                Matrix4x4 projection = Matrix4x4.Ortho(-half, half, -half, half, .01f, radius * 6f);
                Matrix4x4 matrix = Matrix4x4.Rotate(turn) * toModel;
                material.SetTexture("_BaseMap", texture != null ? texture : Texture2D.whiteTexture);
                var commands = new CommandBuffer();
                commands.SetRenderTarget(target);
                commands.ClearRenderTarget(true, true, new Color(0f, 0f, 0f, 0f));
                commands.SetViewProjectionMatrices(view, projection);
                if (invertCulling) commands.SetInvertCulling(true);
                for (int sub = 0; sub < mesh.subMeshCount; sub++) commands.DrawMesh(mesh, matrix, material, sub, 0);
                if (Overlay != null && overlayMaterials != null)
                    for (int slot = 0; slot < Mathf.Min(Overlay.subMeshCount, overlayMaterials.Length); slot++)
                        if (Overlay.GetIndexCount(slot) > 0) commands.DrawMesh(Overlay, Matrix4x4.Rotate(turn), overlayMaterials[slot], slot, 0);
                if (invertCulling) commands.SetInvertCulling(false);
                Graphics.ExecuteCommandBuffer(commands);
                commands.Release();
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                RenderTexture.active = null;
                return read.GetPixels32();
            }

            /// <summary>확대 표본을 줄이고(가장자리 부드럽게) 배경 위에 얹는다. 보정에서 잰 뒤집힘을 여기서 바로잡는다.</summary>
            private Color32[] Resolve(Color32[] raw)
            {
                const int n = ViewPixels, s = Supersample, total = s * s;
                var result = new Color32[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        int r = 0, g = 0, b = 0, covered = 0;
                        for (int sy = 0; sy < s; sy++)
                            for (int sx = 0; sx < s; sx++)
                            {
                                Color32 c = raw[(y * s + sy) * Size + x * s + sx];
                                if (c.a < 128) continue;
                                r += c.r; g += c.g; b += c.b;
                                covered++;
                            }
                        int empty = total - covered;
                        int tx = flipX ? n - 1 - x : x, ty = flipY ? n - 1 - y : y;
                        result[ty * n + tx] = covered == 0
                            ? Background
                            : new Color32((byte)((r + Background.r * empty) / total), (byte)((g + Background.g * empty) / total), (byte)((b + Background.b * empty) / total), 255);
                    }
                return result;
            }

            /// <summary>
            /// 보정 — 카메라의 오른쪽 위에 큰 판(앞면이 카메라를 봄), 오른쪽 아래에 작은 판(뒷면이 카메라를 봄)을 그려 읽는다.
            /// 큰 판이 읽은 그림의 오른쪽 위에 없으면 그만큼 뒤집혀 읽히는 것이고, 큰 판이 작은 판보다 어두우면 앞뒤 면 판정이 뒤집힌 것이다
            /// (굽기 셰이더는 뒷면의 법선을 뒤집어 빛을 계산한다 — 뒤집힌 채면 보이는 벽이 전부 그늘 값이 된다).
            /// </summary>
            public string Calibrate()
            {
                CameraFrame(Vector3.forward, out Vector3 toEye, out Quaternion look);
                Mesh mark = CalibrationMesh(look * Vector3.right, look * Vector3.up, toEye);
                try
                {
                    string problem = Measure(mark, out bool mirrored, out bool upsideDown, out float front, out float back);
                    if (problem != null) throw new InvalidOperationException("보정 실패 — " + problem);
                    flipX = mirrored;
                    flipY = upsideDown;
                    string note = "";
                    if (front < back - CalibrationContrast)
                    {
                        invertCulling = true;
                        Measure(mark, out _, out _, out float front2, out float back2);
                        if (front2 > back2 + CalibrationContrast) { front = front2; back = back2; }
                        else { invertCulling = false; note = " · 면 판정을 뒤집어도 안 바뀌어 그대로 둠(벽이 그늘 값으로만 나올 수 있다)"; }
                    }
                    else if (front < back + CalibrationContrast) note = " · 앞면 · 뒷면 밝기가 안 갈린다(빛이 평평하게 나올 수 있다)";
                    return $"  보정 — 좌우 뒤집어 읽힘 {(flipX ? "예(바로잡음)" : "아니오")} · 위아래 뒤집어 읽힘 {(flipY ? "예(바로잡음)" : "아니오")} · " +
                           $"앞뒤 면 뒤집힘 {(invertCulling ? "예(바로잡음)" : "아니오")} · 밝기 앞면 판 {N(front, "0")} / 뒷면 판 {N(back, "0")}{note}";
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(mark);
                }
            }

            /// <summary>보정 판을 그려 사분면별로 센다. 문제가 있으면 그 말을, 없으면 null.</summary>
            private string Measure(Mesh mark, out bool mirrored, out bool upsideDown, out float front, out float back)
            {
                Color32[] raw = Draw(mark, Matrix4x4.identity, Texture2D.whiteTexture, Vector3.forward, Vector3.zero, 1f, 1.5f);
                var count = new int[4];
                var sum = new long[4];
                for (int y = 0; y < Size; y++)
                    for (int x = 0; x < Size; x++)
                    {
                        Color32 c = raw[y * Size + x];
                        if (c.a < 128) continue;
                        int q = (x >= Size / 2 ? 1 : 0) + (y >= Size / 2 ? 2 : 0);   // 1 = 오른쪽 · 2 = 위(읽은 그림은 아래 줄부터)
                        count[q]++;
                        sum[q] += c.r + c.g + c.b;
                    }
                int big = 0;
                for (int q = 1; q < 4; q++) if (count[q] > count[big]) big = q;
                int small = -1;
                for (int q = 0; q < 4; q++) if (q != big && (small < 0 || count[q] > count[small])) small = q;
                mirrored = (big & 1) == 0;
                upsideDown = (big & 2) == 0;
                front = count[big] > 0 ? sum[big] / (3f * count[big]) : 0f;
                back = count[small] > 0 ? sum[small] / (3f * count[small]) : 0f;
                string cells = $"사분면 칸 수 왼아래 {count[0]} · 오른아래 {count[1]} · 왼위 {count[2]} · 오른위 {count[3]}";
                if (count[big] == 0) return "아무것도 안 그려졌다(그래픽 장치 · 굽기 셰이더 확인) — " + cells;
                // 작은 판은 큰 판과 같은 쪽(좌우) · 반대쪽(위아래)에 있어야 한다
                if (count[small] == 0 || (small & 1) != (big & 1) || (small & 2) == (big & 2)) return "보정 판이 예상한 자리에 없다 — " + cells;
                return null;
            }

            /// <summary>카메라 기준 오른쪽 위에 큰 판(시계 방향 = 앞면), 오른쪽 아래에 작은 판(반시계 = 뒷면). 법선은 둘 다 카메라 쪽.</summary>
            private static Mesh CalibrationMesh(Vector3 right, Vector3 up, Vector3 toEye)
            {
                var vertices = new List<Vector3>();
                var normals = new List<Vector3>();
                var uvs = new List<Vector2>();
                var triangles = new List<int>();
                void Quad(Vector3 centre, float h, bool facingCamera)
                {
                    int start = vertices.Count;
                    vertices.Add(centre + (-right - up) * h);   // 왼쪽 아래 → 왼쪽 위 → 오른쪽 위 → 오른쪽 아래 = 카메라가 볼 때 시계 방향
                    vertices.Add(centre + (-right + up) * h);
                    vertices.Add(centre + (right + up) * h);
                    vertices.Add(centre + (right - up) * h);
                    for (int i = 0; i < 4; i++) { normals.Add(toEye); uvs.Add(Vector2.zero); }
                    triangles.AddRange(facingCamera
                        ? new[] { start, start + 1, start + 2, start, start + 2, start + 3 }
                        : new[] { start, start + 2, start + 1, start, start + 3, start + 2 });
                }
                Quad((right + up) * .5f, .3f, true);
                Quad((right - up) * .5f, .15f, false);
                var mesh = new Mesh { name = "Door shot calibration" };
                mesh.SetVertices(vertices);
                mesh.SetNormals(normals);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateBounds();
                return mesh;
            }

            public void Dispose()
            {
                if (overlayMaterials != null)
                    for (int slot = 0; slot < overlayMaterials.Length; slot++)
                    {
                        UnityEngine.Object.DestroyImmediate(overlayMaterials[slot]);
                        UnityEngine.Object.DestroyImmediate(overlayTextures[slot]);
                    }
                UnityEngine.Object.DestroyImmediate(material);
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(read);
            }
        }

        // ═══ 시트 · 자 ═══════════════════════════════════════════════════════════

        /// <summary>2×2 시트(아래 줄부터). 그림마다 바로 아래에 자.</summary>
        private static Color32[] ComposeSheet(Color32[][] shots, Vector3 centre, float half)
        {
            var sheet = new Color32[SheetWidth * SheetHeight];
            for (int v = 0; v < Views.Length; v++)
            {
                int left = v % 2 * ViewPixels, top = v / 2 * (ViewPixels + RulerPixels);
                for (int y = 0; y < ViewPixels; y++)   // y = 위에서부터
                    Array.Copy(shots[v], (ViewPixels - 1 - y) * ViewPixels, sheet, (SheetHeight - 1 - (top + y)) * SheetWidth + left, ViewPixels);
                DrawRuler(sheet, left, top + ViewPixels, Views[v], centre, half);
            }
            return sheet;
        }

        /// <summary>모델 좌표의 자 축 값 c(m)가 그림의 어느 x(px · 왼쪽 0)인가 — 그리기와 같은 카메라에서 계산한다.</summary>
        private static float RulerPixel(View view, Vector3 centre, float half, float c)
        {
            CameraFrame(view.Side, out _, out Quaternion look);
            Vector3 right = look * Vector3.right;
            return ViewPixels * .5f + Vector3.Dot(view.RulerAxis * c - centre, right) * (ViewPixels / (2f * half));
        }

        private static void DrawRuler(Color32[] sheet, int left, int top, View view, Vector3 centre, float half)
        {
            Fill(sheet, left, top, ViewPixels, RulerPixels, RulerPaper);
            float x0 = RulerPixel(view, centre, half, 0f), x1 = RulerPixel(view, centre, half, 1f);
            float perMeter = x1 - x0;   // 부호 = 자 축 +가 그림 오른쪽(+)인가 왼쪽(−)인가
            if (Mathf.Abs(perMeter) < 1e-4f) return;
            float cA = (0f - x0) / perMeter, cB = (ViewPixels - x0) / perMeter;
            int from = Mathf.CeilToInt(Mathf.Min(cA, cB)), to = Mathf.FloorToInt(Mathf.Max(cA, cB));
            for (int c = from; c <= to; c++)
            {
                if (c == 0) continue;
                int x = Mathf.FloorToInt(x0 + perMeter * c);
                if (x < 0 || x >= ViewPixels) continue;
                Fill(sheet, left + x, top, 1, c % 5 == 0 ? TickLong : TickShort, RulerTick);
            }
            // + 쪽 끝의 초록 덩어리(눈금 위에 덮는다 — 끝은 여백이라 가릴 것이 없다)
            Fill(sheet, perMeter > 0f ? left + ViewPixels - PlusBlockWidth : left, top + RulerPixels - PlusBlockHeight, PlusBlockWidth, PlusBlockHeight, RulerPlus);
            // 모델 원점 — 빨간 눈금(3px · 자 높이 전부)
            int origin = Mathf.FloorToInt(x0);
            if (origin >= 0 && origin < ViewPixels)
                Fill(sheet, left + Mathf.Max(0, origin - 1), top, Mathf.Min(ViewPixels - 1, origin + 1) - Mathf.Max(0, origin - 1) + 1, RulerPixels, RulerOrigin);
        }

        /// <summary>시트(아래 줄부터 저장)에 「왼쪽 위 원점」 사각형을 칠한다.</summary>
        private static void Fill(Color32[] sheet, int left, int top, int width, int height, Color32 color)
        {
            for (int y = Mathf.Max(0, top); y < Mathf.Min(SheetHeight, top + height); y++)
            {
                int row = (SheetHeight - 1 - y) * SheetWidth;
                for (int x = Mathf.Max(0, left); x < Mathf.Min(SheetWidth, left + width); x++) sheet[row + x] = color;
            }
        }

        private static void SavePng(Color32[] pixels, int width, int height, string path)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(false);
                File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        // ═══ json ═══════════════════════════════════════════════════════════════

        private static string N(float value, string format = "0.####") => value.ToString(format, CultureInfo.InvariantCulture);

        /// <summary>벡터가 가리키는 모델 축 이름(+X · −X · +Z · −Z) — 가로 성분 중 큰 쪽.</summary>
        private static string AxisLabel(Vector3 direction) =>
            Mathf.Abs(direction.x) >= Mathf.Abs(direction.z) ? (direction.x >= 0f ? "+X" : "-X") : (direction.z >= 0f ? "+Z" : "-Z");

        private static string Json(string id, MeshyModel model, Bounds bounds, Vector3 centre, float half, bool tall, Vector3 baseCentre, float baseHalf)
        {
            string Vec(Vector3 v) => $"[{N(v.x)},{N(v.y)},{N(v.z)}]";
            // 그림 안의 모델 원점(0,0,0) 자리(px · 왼쪽 위 원점) — 자의 빨간 눈금 x와 같다
            string ViewsJson(Vector3 middle, float halfMeters)
            {
                var text = new StringBuilder("{");
                for (int v = 0; v < Views.Length; v++)
                {
                    View view = Views[v];
                    CameraFrame(view.Side, out _, out Quaternion look);
                    Vector3 right = look * Vector3.right, up = look * Vector3.up;
                    float perMeter = ViewPixels / (2f * halfMeters);
                    float originX = ViewPixels * .5f + Vector3.Dot(-middle, right) * perMeter;
                    float originY = ViewPixels * .5f - Vector3.Dot(-middle, up) * perMeter;
                    if (v > 0) text.Append(',');
                    text.Append($"\"{view.Name}\":{{\"imageRightIsModel\":\"{AxisLabel(right)}\",\"cameraSideIsModel\":\"{AxisLabel(view.Side)}\"," +
                                $"\"rulerAxis\":\"{view.AxisName}\",\"originPixelX\":{N(originX, "0.##")},\"originPixelY\":{N(originY, "0.##")}}}");
                }
                return text.Append('}').ToString();
            }
            var json = new StringBuilder("{");
            json.Append($"\"id\":\"{id}\",");
            json.Append($"\"sizeMeters\":{Vec(model.sizeMeters)},");
            json.Append($"\"orthoHalfMeters\":{N(half)},");
            json.Append($"\"pxPerMeter\":{N(ViewPixels / (2f * half))},");
            json.Append($"\"views\":{ViewsJson(centre, half)},");
            json.Append($"\"imagePixels\":{ViewPixels},\"rulerPixels\":{RulerPixels},\"elevationDegrees\":{N(ElevationDegrees)},");
            json.Append($"\"centerMeters\":{Vec(centre)},\"boundsMin\":{Vec(bounds.min)},\"boundsMax\":{Vec(bounds.max)}");
            if (tall)
                json.Append($",\"base\":{{\"orthoHalfMeters\":{N(baseHalf)},\"pxPerMeter\":{N(ViewPixels / (2f * baseHalf))},\"centerMeters\":{Vec(baseCentre)},\"views\":{ViewsJson(baseCentre, baseHalf)}}}");
            return json.Append('}').ToString();
        }
    }
}
