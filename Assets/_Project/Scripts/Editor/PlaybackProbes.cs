using System;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static class PlaybackProbes
    {
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        private const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";
        private const string ShopPath = "Assets/_Project/Data/ShopCatalog.asset";

        [MenuItem("Tools/ProjectBushfire/Probe Playback Clock")]
        public static void RunClock()
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            using var session = new GameSession(config, catalog, 73451);
            session.Grid.Quiet = true;

            var host = new GameObject("Playback clock probe");
            host.SetActive(false);
            try
            {
                FireSimRunner runner = BindRunner(host, session);
                var advance = BindAdvance(runner);
                float step = config.TickInterval;
                float expectedSeconds = 0f;
                const float frameSeconds = 0.05f;
                const int frames = 37;
                float simulatedBudget = 0f;

                for (int i = 0; i < UserSettings.SpeedOptions.Length; i++)
                {
                    SetRunnerField(runner, "timeScaleIndex", i);
                    for (int frame = 0; frame < frames; frame++) advance(frameSeconds);

                    simulatedBudget += frames * frameSeconds * UserSettings.SpeedOptions[i] * config.PlaybackRate;
                    expectedSeconds = Mathf.Floor(simulatedBudget / step) * step;
                    CheckClock(session.Grid.SimClock, expectedSeconds, $"{UserSettings.SpeedOptions[i]:G}배속");
                }

                SetRunnerField(runner, "paused", true);
                advance(1f);
                CheckClock(session.Grid.SimClock, expectedSeconds, "일시정지");
                SetRunnerField(runner, "paused", false);
                SetShellMode(runner, "Title");
                advance(1f);
                CheckClock(session.Grid.SimClock, expectedSeconds, "타이틀");
                SetShellMode(runner, "Playing");

                var calendar = new CalendarState
                {
                    phase = (int)MissionPhase.Report,
                    year = 1,
                    ignitionRandom = session.Mission.ExportRandomState(),
                };
                session.Mission.ImportCheckpoint(calendar);
                for (int frame = 0; frame < frames; frame++) advance(frameSeconds);
                float reportTicks = Mathf.Floor((simulatedBudget + frames * frameSeconds * config.PlaybackRate) / step)
                                    - Mathf.Floor(simulatedBudget / step);
                CheckClock(session.Mission.PhaseClockSeconds, reportTicks * step, "정산 1배속 잠금");
                CheckClock(session.Grid.SimClock, expectedSeconds, "정산 동안 격자 정지");

                Debug.Log($"[재생 시계] ✔ {config.PlaybackRate:G}시뮬초/실시간초 · 배속 키 전 단계 · 일시정지 · 타이틀 · 정산 잠금");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static FireSimRunner BindRunner(GameObject host, GameSession session)
        {
            var runner = host.AddComponent<FireSimRunner>();
            SetRunnerField(runner, "config", session.Config);
            SetRunnerField(runner, "session", session);
            SetShellMode(runner, "Playing");
            return runner;
        }

        private static Action<float> BindAdvance(FireSimRunner runner) =>
            (Action<float>)typeof(FireSimRunner).GetMethod("AdvanceSimulation", PrivateInstance)
                .CreateDelegate(typeof(Action<float>), runner);

        private static void SetRunnerField(FireSimRunner runner, string name, object value) =>
            typeof(FireSimRunner).GetField(name, PrivateInstance).SetValue(runner, value);

        private static void SetShellMode(FireSimRunner runner, string mode)
        {
            FieldInfo field = typeof(FireSimRunner).GetField("shellMode", PrivateInstance);
            field.SetValue(runner, Enum.Parse(field.FieldType, mode));
        }

        private static void CheckClock(float actual, float expected, string condition)
        {
            if (!Mathf.Approximately(actual, expected))
                throw new InvalidOperationException($"{condition}: {expected:G}시뮬초가 필요하지만 {actual:G}시뮬초가 흘렀다.");
        }
    }
}
