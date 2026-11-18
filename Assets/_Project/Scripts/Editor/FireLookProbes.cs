using System.Globalization;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 불의 모습 검사 — 판을 안 돌린다. 「물을 뿌리면 불이 줄어드는 게 눈에 보이는가」의 기능 쪽을 본다.
    ///   A 등급 색 — 연소 셀 색이 강도 등급마다 다르고(극한이 가장 밝다) 등급이 내려갈수록 어두워진다 ·
    ///               등급을 모르는 옛 호출은 높음 색 그대로다
    ///   B 격자 색 — 물을 맞아 등급이 내려간 <b>다음 프레임</b>에 화면 픽셀이 바뀐다
    ///   C 증기   — 물을 맞은 셀에만 흰 증기가 얹히고(안 맞은 셀은 그대로), 마지막 한 방으로 꺼진 셀에도 얹힌다
    ///   D 팔레트 — 애셋에 증기 값이 실제로 적혀 있다(「애셋에 없어서 코드 기본값이 적용값」 함정을 막는다)
    /// 눈으로 보는 판정은 사람이 한다 — 이 프로브는 「눈에 띄게 틀린 것」만 거른다.
    /// </summary>
    public static partial class SimBench
    {
        [MenuItem("Tools/ProjectBushfire/Probe Fire Look")]
        public static void RunFireLookProbe()
        {
            var report = new StringBuilder();
            int failures = 0;

            void Check(bool ok, string what)
            {
                report.AppendLine((ok ? "    ✔ " : "    ✘ ") + what);
                if (!ok) failures++;
            }

            SimConfig config = BuildScoringConfig(-1);
            var so = new SerializedObject(config);
            SerializedProperty spot = so.FindProperty("spotFireEnabled");
            if (spot != null) spot.boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();

            var palette = AssetDatabase.LoadAssetAtPath<Render.FirePalette>("Assets/_Project/Data/FirePalette.asset");
            report.AppendLine("[불 모습] 등급 색 · 증기 검사 — 판을 안 돌린다");

            if (palette == null)
            {
                Check(false, "FirePalette 애셋을 못 읽었다");
                Finish();
                return;
            }

            FireGrid grid = MakeLadderGrid(config, 20000f, out int x, out int y);
            if (grid == null)
            {
                Check(false, "불 셀을 못 만들었다");
                Finish();
                return;
            }

            // ── A 등급 색 ──
            report.AppendLine("── A 등급 색 — 같은 셀(진행도 0)을 등급만 바꿔 칠한다 ──");
            Cell cell = grid.GetCell(x, y);
            var grades = new[] { FireIntensityGrade.Extreme, FireIntensityGrade.High, FireIntensityGrade.Moderate, FireIntensityGrade.Low };
            float previousLuma = float.MaxValue;
            bool brighterWhenHotter = true;
            foreach (FireIntensityGrade g in grades)
            {
                Color32 c = palette.ColorFor(cell, g);
                float luma = LookLuma(c);
                if (luma >= previousLuma) brighterWhenHotter = false;
                previousLuma = luma;
                report.AppendLine($"  {FireIntensityNames.Of(g),-4} → ({c.r},{c.g},{c.b})  휘도 {luma:F3}");
            }

            Check(brighterWhenHotter, "극한 > 높음 > 중간 > 낮음 순으로 어두워진다");
            Color32 legacy = palette.ColorFor(cell);
            Color32 high = palette.ColorFor(cell, FireIntensityGrade.High);
            Check(LookSame(legacy, high), "등급을 안 주는 옛 호출은 높음 색(옛 연소중 색)과 같다 — 벤치 · 대비 검사가 안 바뀐다");

            // ── B 격자 색 + C 증기 ──
            report.AppendLine("── B·C 화면 — 렌더러를 붙여 한 프레임씩 칠한다 ──");
            var holder = new GameObject("FireLookProbeTerrain");
            holder.AddComponent<MeshFilter>();
            holder.AddComponent<MeshRenderer>();
            var renderer = holder.AddComponent<Render.FireGridRenderer>();

            try
            {
                renderer.EditorWire(palette);
                renderer.Bind(grid, config);

                // 물을 안 맞은 이웃 셀 하나(비교용).
                int ox = x + 1, oy = y;
                renderer.Refresh();
                Color32 px0 = renderer.PixelAt(x, y);
                Color32 neighbour0 = renderer.PixelAt(ox, oy);
                Check(LookSame(px0, palette.ColorFor(grid.GetCell(x, y), FireIntensityGrade.Extreme)),
                      $"극한 불 셀: 화면 픽셀 ({px0.r},{px0.g},{px0.b})이 극한 등급 색이다(증기 없음)");

                // 물 3000L → 극한이 높음으로 내려간다.
                grid.ApplySuppressionWater(x, y, 3000f);
                Cell afterHit = grid.GetCell(x, y);
                FireIntensityGrade now = config.GradeOf(grid.CurrentIntensity(afterHit));
                renderer.Refresh();
                Color32 px1 = renderer.PixelAt(x, y);
                Color32 expected1 = palette.BlendSteam(palette.ColorFor(afterHit, now), 1f);
                report.AppendLine($"  물 3000L → 강도 {grid.CurrentIntensity(afterHit):F0} kW/m [{FireIntensityNames.Of(now)}] · 픽셀 ({px1.r},{px1.g},{px1.b}) · 증기까지 계산한 기대 ({expected1.r},{expected1.g},{expected1.b})");

                Check(now == FireIntensityGrade.High, "물 3000L를 맞은 극한 셀이 높음으로 내려갔다");
                Check(!LookSame(px1, px0), "다음 프레임에 화면 픽셀이 바로 바뀌었다(등급 색 + 증기)");
                Check(LookNear(px1, expected1, 2), "픽셀이 「내려간 등급의 색에 흰 증기를 섞은 값」과 같다");
                Check(LookLuma(px1) > LookLuma(palette.ColorFor(afterHit, now)), "증기가 얹혀 같은 등급 색보다 밝게(희게) 보인다");
                Check(LookSame(renderer.PixelAt(ox, oy), neighbour0), "물을 안 맞은 이웃 셀은 그대로다 — 증기는 맞은 셀에만");

                // 한 방으로 꺼지는 경우도 증기가 보인다.
                grid.ApplySuppressionWater(x, y, 20000f);
                Cell ended = grid.GetCell(x, y);
                renderer.Refresh();
                Color32 px2 = renderer.PixelAt(x, y);
                Color32 expected2 = palette.BlendSteam(palette.ColorFor(ended), 1f);
                report.AppendLine($"  이어서 20000L → 상태 {ended.state} · 픽셀 ({px2.r},{px2.g},{px2.b}) · 기대 ({expected2.r},{expected2.g},{expected2.b})");
                Check(ended.state == CellState.Suppressed, "마지막 물로 셀이 꺼졌다");
                Check(LookNear(px2, expected2, 2), "꺼진 셀에도 마지막 물의 증기가 얹힌다");
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }

            // ── D 팔레트 애셋 ──
            report.AppendLine("── D 팔레트 애셋 — 증기 값이 파일에 적혀 있나 ──");
            string assetText = System.IO.File.ReadAllText("Assets/_Project/Data/FirePalette.asset");
            LookCheckKey("steam:", assetText, Check);
            LookCheckKey("steamStrength:", assetText, Check);
            LookCheckKey("steamSeconds:", assetText, Check);
            Check(Mathf.Abs(palette.SteamSeconds - 0.9f) < 1e-4f && Mathf.Abs(palette.SteamStrength - 0.65f) < 1e-4f,
                  $"읽힌 값이 의도와 같다(증기 {palette.SteamSeconds:F2}초 · 짙음 {palette.SteamStrength:F2})");

            Finish();

            void Finish()
            {
                Object.DestroyImmediate(config);
                report.AppendLine();
                report.AppendLine(failures == 0 ? "[불 모습] ▶ 통과" : $"[불 모습] ✘ {failures}건 실패");
                if (failures == 0) Debug.Log(report.ToString());
                else Debug.LogError(report.ToString());

                if (failures > 0 && Application.isBatchMode) EditorApplication.Exit(1);
            }
        }

        private static void LookCheckKey(string key, string assetText, System.Action<bool, string> check) =>
            check(assetText.Contains("\n  " + key), $"FirePalette.asset에 「{key}」 줄이 있다(없으면 코드 기본값이 조용히 적용값이 된다)");

        private static float LookLuma(Color32 c) => (0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b) / 255f;

        private static bool LookSame(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b;

        private static bool LookNear(Color32 a, Color32 b, int tolerance) =>
            Mathf.Abs(a.r - b.r) <= tolerance && Mathf.Abs(a.g - b.g) <= tolerance && Mathf.Abs(a.b - b.b) <= tolerance;
    }
}
