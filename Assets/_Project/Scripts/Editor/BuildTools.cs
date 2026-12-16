using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// Windows 플레이어 빌드와, 빌드에서만 드러나는 셰이더 문제를 막는 보존 재질.
    ///
    /// <b>빌드 목록의 주인은 <c>ProjectSettings/EditorBuildSettings.asset</c> 하나다.</b> 여기서는 그것을 읽어
    /// 「첫 활성 씬이 FirePrototype인가」만 확인하고(<c>Validate Assets</c>가 같은 것을 본다) 따로 목록을 만들지 않는다.
    /// 설치된 Windows 플레이어 변형은 <b>Mono뿐</b>이다(IL2CPP는 모듈도 Windows SDK도 없다) — 스크립팅 백엔드를 바꾸지 말 것.
    ///
    /// 배치모드: <c>-executeMethod Bushfire.EditorTools.BuildTools.BuildWindows</c> (+ <c>-m1out &lt;폴더&gt;</c> · <c>-m1dev</c>).
    /// 에디터가 메인 프로젝트를 잠그므로 평소처럼 복사본에서 돌리고 출력 폴더만 메인의 <c>Builds/</c>(.gitignore 대상)로 준다.
    /// </summary>
    public static class BuildTools
    {
        private const string ScenePath = "Assets/_Project/Scenes/FirePrototype.unity";
        private const string KeeperDir = "Assets/_Project/Art/Materials";
        private const string LitShaderName = "Universal Render Pipeline/Lit";
        private const string UnlitShaderName = "Universal Render Pipeline/Unlit";

        /// <summary>
        /// 빌드 후 사라질 수 있는 셰이더 변종을 붙잡아 두는 재질 이름. 런타임에 <c>Shader.Find</c>로 만든 재질이 켜는 키워드는 빌드 시점의
        /// 재질에 없으면 스트립된다(URP/Lit의 키워드는 <c>shader_feature</c>다).
        /// </summary>
        private static readonly string[] KeeperNames = { "Keep_Lit_Emission_Instanced", "Keep_Lit_Transparent", "Keep_Unlit" };

        [MenuItem("Tools/ProjectBushfire/Build Windows Player")]
        public static void BuildWindowsMenu() => BuildWindows();

        public static void BuildWindows()
        {
            string[] args = Environment.GetCommandLineArgs();
            string outDir = Path.Combine(Directory.GetCurrentDirectory(), "Builds", "Windows");
            bool development = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "-m1out" && i + 1 < args.Length) outDir = args[i + 1];
                if (args[i] == "-m1dev") development = true;
            }

            bool ok = TryBuild(outDir, development, out string message);
            Debug.Log(message);
            if (!ok && Application.isBatchMode) EditorApplication.Exit(1);
        }

        private static bool TryBuild(string outDir, bool development, out string message)
        {
            EditorBuildSettingsScene first = EditorBuildSettings.scenes.FirstOrDefault(s => s.enabled);
            if (first == null || first.path != ScenePath)
            {
                message = $"[빌드] ✘ 빌드 목록의 첫 활성 씬이 {ScenePath}가 아니다(지금 {first?.path ?? "없음"}) — " +
                          "ProjectSettings/EditorBuildSettings.asset을 확인할 것.";
                return false;
            }

            string missing = MissingKeepers();
            if (missing != null)
            {
                message = $"[빌드] ✘ 셰이더 보존 재질이 없다({missing}) — Tools > ProjectBushfire > Setup Build Shader Keepers 를 먼저 돌릴 것. " +
                          "없으면 빌드에서 오버레이 선 · 선택 발광 · 나무 인스턴싱이 조용히 깨질 수 있다.";
                return false;
            }

            // 시작할 때 미리 데울 화면 글자 목록 — 게임 코드의 문자열이 바뀌었으면 여기서 다시 모은다.
            HudGlyphs.Refresh(out _);

            // IL2CPP는 설치돼 있지 않다 — Mono로 못박는다.
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);

            // 그래픽 API는 D3D11 — D3D12로는 B2 그래픽(SSAO 불투명 뒤 합성)을 켠 채 게임을 끝낼 때 D3D12Core에서 접근 위반이 난다
            // (2026-12-15 · Unity 6000.3.21f1 · Intel Arc · 기본 실행 12/12). D3D11은 11/11 정상 종료하고 프레임 시간도 같거나 짧다.
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 });

            Directory.CreateDirectory(outDir);
            var options = new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                locationPathName = Path.Combine(outDir, "ProjectBushfire.exe"),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = development ? BuildOptions.Development | BuildOptions.ConnectWithProfiler : BuildOptions.None,
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;
            bool ok = summary.result == BuildResult.Succeeded;
            message = ok
                ? $"[빌드] ✔ 성공 — {options.locationPathName} · {summary.totalSize / (1024f * 1024f):F0}MB · {summary.totalTime.TotalSeconds:F0}초 · " +
                  $"{(development ? "개발 빌드" : "릴리스 빌드")} · 경고 {summary.totalWarnings} · 오류 {summary.totalErrors}"
                : $"[빌드] ✘ 실패({summary.result}) — 오류 {summary.totalErrors}건. 로그의 error 줄을 볼 것.";
            return ok;
        }

        // ── 셰이더 보존 재질 ──────────────────────────────────────

        private static string MissingKeepers()
        {
            foreach (string name in KeeperNames)
                if (AssetDatabase.LoadAssetAtPath<Material>($"{KeeperDir}/{name}.mat") == null) return name;

            var preloaded = PlayerSettings.GetPreloadedAssets();
            foreach (string name in KeeperNames)
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>($"{KeeperDir}/{name}.mat");
                if (!preloaded.Contains(material)) return name + "(Preloaded Assets에 없음)";
            }
            return null;
        }

        /// <summary>
        /// 보존 재질 셋을 만들고 Preloaded Assets에 올린다(멱등).
        ///
        /// 근거는 CLAUDE.md가 아니라 코드다 — <c>OverlayLines</c>는 <c>Shader.Find("…/Unlit")</c>(빌드 어디에도 참조가 없어 빠지면
        /// Lit으로 조용히 폴백), <c>FireGridRenderer</c> · <c>UnitModels</c>는 <c>_EMISSION</c> 키워드를 런타임에 켜고,
        /// <c>TreeScatter</c>는 GPU 인스턴싱 재질을 쓴다. 셋 다 에디터에서는 멀쩡하고 빌드에서 에러 없이 깨질 수 있는 부류다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Setup Build Shader Keepers")]
        public static void SetupShaderKeepers()
        {
            Shader lit = Shader.Find(LitShaderName);
            Shader unlit = Shader.Find(UnlitShaderName);
            if (lit == null || unlit == null)
            {
                Debug.LogError("[셰이더 보존] URP Lit/Unlit 셰이더를 못 찾았다.");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            var emission = EnsureMaterial("Keep_Lit_Emission_Instanced", lit, m =>
            {
                m.enableInstancing = true;
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", Color.white);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            });

            var transparent = EnsureMaterial("Keep_Lit_Transparent", lit, m =>
            {
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetOverrideTag("RenderType", "Transparent");
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            });

            var keepUnlit = EnsureMaterial("Keep_Unlit", unlit, m => { });

            AssetDatabase.SaveAssets();

            var preloaded = PlayerSettings.GetPreloadedAssets().Where(a => a != null).ToList();
            foreach (Material m in new[] { emission, transparent, keepUnlit })
                if (!preloaded.Contains(m)) preloaded.Add(m);
            PlayerSettings.SetPreloadedAssets(preloaded.ToArray());

            AssetDatabase.SaveAssets();
            Debug.Log("[셰이더 보존] 재질 셋을 만들고 Preloaded Assets에 올렸다: " + string.Join(", ", KeeperNames));
        }

        private static Material EnsureMaterial(string name, Shader shader, Action<Material> configure)
        {
            string path = $"{KeeperDir}/{name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(shader) { name = name };
                AssetDatabase.CreateAsset(material, path);
            }

            material.shader = shader;
            configure(material);
            EditorUtility.SetDirty(material);
            return material;
        }
    }
}
