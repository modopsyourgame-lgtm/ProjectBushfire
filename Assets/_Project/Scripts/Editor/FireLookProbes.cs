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

            float peak = 3f * config.GradeThresholdExtreme;
            FireGrid grid = MakeLadderGrid(config, peak, out int x, out int y);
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
                float luma = Luminance(c);
                if (luma >= previousLuma) brighterWhenHotter = false;
                previousLuma = luma;
                report.AppendLine($"  {FireIntensityNames.Of(g),-4} → ({c.r},{c.g},{c.b})  선형 휘도 {luma:F3}");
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
            var renderPalette = Object.Instantiate(palette);

            try
            {
                renderer.EditorWire(renderPalette);
                renderer.Bind(grid, config);

                // 물을 안 맞은 이웃 셀 하나(비교용).
                int ox = x + 1, oy = y;
                renderer.Refresh();
                Color32 px0 = renderer.PixelAt(x, y);
                Color32 neighbour0 = renderer.PixelAt(ox, oy);
                Check(LookSame(px0, palette.ColorFor(grid.GetCell(x, y), FireIntensityGrade.Extreme)),
                      $"극한 불 셀: 화면 픽셀 ({px0.r},{px0.g},{px0.b})이 극한 등급 색이다(증기 없음)");

                // 설정의 높음 대역 중앙까지 내린다. 칸 비용을 조정해도 목표 등급이 같아야 한다.
                float highCenter = (config.GradeThresholdHigh + config.GradeThresholdExtreme) * 0.5f;
                float dropLitres = grid.RemainingWaterLitres(cell) -
                                   config.LadderUnitsFor(highCenter) * config.SprayWaterPerCell;
                grid.ApplySuppressionWater(x, y, dropLitres);
                Cell afterHit = grid.GetCell(x, y);
                float intensity = grid.CurrentIntensity(afterHit);
                FireIntensityGrade now = config.GradeOf(intensity);
                renderer.Refresh();
                Color32 px1 = renderer.PixelAt(x, y);
                report.AppendLine($"  물 {dropLitres:F0}L → 강도 {intensity:F0} kW/m [{FireIntensityNames.Of(now)}] · 픽셀 ({px1.r},{px1.g},{px1.b})");
                Check(now == FireIntensityGrade.High, "물을 맞은 극한 셀이 높음으로 내려갔다");
                Check(LookSame(renderer.PixelAt(ox, oy), neighbour0), "물을 안 맞은 이웃 셀은 그대로다 — 증기는 맞은 셀에만");

                // 증기를 껐을 때에도 바뀐 등급이 화면에 반영되어야 한다. 원본 팔레트는 수정하지 않는다.
                var renderSettings = new SerializedObject(renderPalette);
                SerializedProperty strength = renderSettings.FindProperty("steamStrength");
                strength.floatValue = 0f;
                renderSettings.ApplyModifiedPropertiesWithoutUndo();
                renderer.Refresh();
                Color32 gradePixel = renderer.PixelAt(x, y);
                Check(!LookSame(gradePixel, px0) && LookSame(gradePixel, high),
                      "증기를 꺼도 방금 내려간 등급의 색이 나온다");
                Check(LooksWhiter(px1, gradePixel, palette.SteamColor), "물을 맞은 픽셀이 등급 색보다 희다");

                // 한 방으로 꺼지는 경우도 증기가 보인다.
                strength.floatValue = palette.SteamStrength;
                renderSettings.ApplyModifiedPropertiesWithoutUndo();
                float finishLitres = grid.RemainingWaterLitres(afterHit) + config.SprayWaterPerCell;
                grid.ApplySuppressionWater(x, y, finishLitres);
                Cell ended = grid.GetCell(x, y);
                renderer.Refresh();
                Color32 px2 = renderer.PixelAt(x, y);
                Check(ended.state == CellState.Suppressed, "마지막 물로 셀이 꺼졌다");
                Check(LooksWhiter(px2, palette.ColorFor(ended), palette.SteamColor), "꺼진 셀에도 마지막 물의 증기가 얹힌다");
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(renderPalette);
            }

            // ── D 팔레트 애셋 ──
            report.AppendLine("── D 팔레트 애셋 — 증기 값이 파일에 적혀 있나 ──");
            string assetText = System.IO.File.ReadAllText("Assets/_Project/Data/FirePalette.asset");
            LookCheckKey("steam:", assetText, Check);
            LookCheckKey("steamStrength:", assetText, Check);
            LookCheckKey("steamSeconds:", assetText, Check);
            report.AppendLine($"  읽힌 증기 {palette.SteamSeconds:F2}초 · 짙음 {palette.SteamStrength:F2}");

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

        private static bool LookSame(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b;

        private static bool LooksWhiter(Color32 actual, Color32 ground, Color32 steam)
        {
            int Distance(Color32 c) => Mathf.Abs(c.r - steam.r) + Mathf.Abs(c.g - steam.g) + Mathf.Abs(c.b - steam.b);
            return Luminance(actual) > Luminance(ground) && Distance(actual) < Distance(ground);
        }
    }
}
