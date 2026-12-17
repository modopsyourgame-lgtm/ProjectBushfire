using System.Linq;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 교차로 정체(PR #28 보고 · 2026-12-17) — 일반 차가 교차로 안에서 서로 막혀 안전판(45초)이 10분에 7대를 치웠다.
    /// 세 시드로 10분을 돌려 안전판 사용 횟수가 0인지 본다. 막힌 차의 자리 · 주변 차를 기록한다(원인 조사).
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/Fire Look/Probe Intersection Jam (3 seeds)")]
        public static void RunIntersectionJam() => Run("교차로 정체", CheckIntersectionJam);

        private static bool CheckIntersectionJam(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            bool ok = true;
            var (streets, grid, config) = BuildProbeStreets(baseConfig, catalog);
            try
            {
                var view = new RectInt(0, 0, grid.Width, grid.Height);
                int total = 0;
                foreach (int seed in new[] { 12345, 777, 31337 })
                {
                    var traffic = new CityTraffic();
                    traffic.Bind(grid, config, seed);
                    float longest = 0f;
                    var still = new float[CityTraffic.CarLimit];
                    int spawnedPeak = 0;
                    for (int step = 0; step < 12000; step++)
                    {
                        traffic.Step(.05f, view);
                        int active = 0;
                        for (int i = 0; i < traffic.Cars.Count; i++)
                        {
                            var car = traffic.Cars[i];
                            if (!car.Active) { still[i] = 0f; continue; }
                            active++;
                            if (car.Speed < .01f) { still[i] += .05f; longest = Mathf.Max(longest, still[i]); } else still[i] = 0f;
                        }
                        spawnedPeak = Mathf.Max(spawnedPeak, active);
                    }
                    total += traffic.StuckRemovals;
                    report.AppendLine($"    시드 {seed}: 10분 동안 안전판이 치운 차 {traffic.StuckRemovals}대 · 가장 오래 선 시간 {longest:F0}초 · 동시 차 최대 {spawnedPeak}");
                    foreach (string line in traffic.StuckLog.Take(8)) report.AppendLine("      " + line);
                }
                // 대조: 교차로 건너편 자리 기다리기를 끈 채(나머지 고침은 그대로) — 이 규칙이 따로 얼마나 거드는지
                var control = new CityTraffic { WaitForExitRoom = false };
                control.Bind(grid, config, 31337);
                for (int step = 0; step < 12000; step++) control.Step(.05f, view);
                report.AppendLine($"    대조(건너편 자리 기다리기 끔 · 시드 31337): 안전판 {control.StuckRemovals}대");
                ok &= Expect(report, total == 0, $"세 시드 10분에 안전판(45초)이 치운 차 {total}대 = 0");
            }
            finally { UnityEngine.Object.DestroyImmediate(config); }
            return ok;
        }
    }
}
