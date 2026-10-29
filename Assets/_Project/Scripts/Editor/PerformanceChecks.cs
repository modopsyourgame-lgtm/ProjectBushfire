using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Debug = UnityEngine.Debug;

namespace Bushfire.EditorTools
{
    public static class PerformanceChecks
    {
        public static void Run()
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            AssetValidator.Validate();
            CheckPalette();
            PerformanceCaptureSummary.Read();
            MeasureGridPhases();
            PerformanceIdentity.Capture();
        }

        private static void CheckPalette()
        {
            var palette = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset"));
            var unknown = ScriptableObject.CreateInstance<FuelType>();
            try
            {
                var fuels = AssetDatabase.FindAssets("t:FuelType").Select(g => AssetDatabase.LoadAssetAtPath<FuelType>(AssetDatabase.GUIDToAssetPath(g))).Concat(new[] { null, unknown }).ToArray();
                int comparisons = 0;
                void Compare()
                {
                    const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                    var natural = (FuelDebugColor[])typeof(FirePalette).GetField("naturalFuelColors", flags).GetValue(palette);
                    var debug = (FuelDebugColor[])typeof(FirePalette).GetField("debugFuelColors", flags).GetValue(palette);
                    Color32 fallback = (Color)typeof(FirePalette).GetField("debugUnmappedFuel", flags).GetValue(palette);
                    Color32 Linear(FuelDebugColor[] table, FuelType fuel)
                    {
                        if (fuel != null && table != null)
                            foreach (var entry in table) if (entry.fuel == fuel) return entry.color;
                        return fallback;
                    }
                    foreach (var fuel in fuels)
                    {
                        if (!palette.DebugColorFor(fuel).Equals(Linear(debug, fuel)) ||
                            !palette.NaturalColorFor(fuel).Equals(Linear(natural?.Length > 0 ? natural : debug, fuel)))
                            throw new InvalidOperationException("팔레트 캐시가 원래 RGBA32 색과 다릅니다.");
                        comparisons += 2;
                    }
                }
                Compare(); Compare(); // cold and warm lookups
                var so = new SerializedObject(palette);
                var table = so.FindProperty("naturalFuelColors");
                table.GetArrayElementAtIndex(0).FindPropertyRelative("color").colorValue = new Color(.123f, .456f, .789f);
                so.ApplyModifiedPropertiesWithoutUndo();
                Compare(); // OnValidate must invalidate warm cached values.
                table.arraySize = 0;
                so.ApplyModifiedPropertiesWithoutUndo();
                Compare(); // absent natural mapping falls back to the debug table.
                Debug.Log("[팔레트 동일성] RGBA32 " + comparisons + "개 통과 · 미등록/빈 매핑/인스펙터 수정 포함");
            }
            finally { UnityEngine.Object.DestroyImmediate(palette); UnityEngine.Object.DestroyImmediate(unknown); }
        }

        private static void MeasureGridPhases()
        {
            bool synchronous = NeglectShadow.Synchronous;
            var config = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset"));
            try
            {
                NeglectShadow.Synchronous = true; // separate CPU diagnostic, no concurrent stopwatch writers
                var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
                using var session = new GameSession(config, catalog, PerformanceFixture.Seed);
                session.Grid.Quiet = true;
                while (session.Mission.Phase != MissionPhase.Active) session.Advance(config.TickInterval);
                PerformanceFixture.MakeLargeFire(session.Grid, config);
                for (int t = 0; t < 800; t++) session.Advance(config.TickInterval);
                FireGrid.ProfileReset();
                FireGrid.ProfileEnabled = true;
                var wall = Stopwatch.StartNew();
                for (int t = 0; t < 400; t++) session.Advance(config.TickInterval);
                wall.Stop();
                FireGrid.ProfileEnabled = false;
                Debug.Log($"[격자 구간 CPU] 400틱 · 연소 {session.Grid.BurningCount} · 전체 {wall.Elapsed.TotalMilliseconds:F1}ms · " +
                    $"열전달 {FireGrid.ProfHeat.Elapsed.TotalMilliseconds:F1} · 상태 {FireGrid.ProfStates.Elapsed.TotalMilliseconds:F1} " +
                    $"(이웃 {FireGrid.ProfNeighbour.Elapsed.TotalMilliseconds:F1}, 비화 {FireGrid.ProfSpot.Elapsed.TotalMilliseconds:F1}) · " +
                    $"풍향 {FireGrid.ProfWind.Elapsed.TotalMilliseconds:F1} · 경사 {FireGrid.ProfSlope.Elapsed.TotalMilliseconds:F1}");
            }
            finally { FireGrid.ProfileEnabled = false; NeglectShadow.Synchronous = synchronous; UnityEngine.Object.DestroyImmediate(config); }
        }
    }
}
