using System;
using System.IO;
using System.Reflection;
using Bushfire.Diagnostics;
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

        public static void RunVerification()
        {
            AssetValidator.Validate();
            ShellProbes.RunSaveRoundtrip();
            ScooperProbes.ProbeScooper();
            RunCellIdentity();
            SimBench.RunExtinguishControlCheck();
        }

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

        [MenuItem("Tools/ProjectBushfire/Probe Playback Cell Identity")]
        public static void RunCellIdentity()
        {
            SimConfig slower = ScooperProbes.LoadConfig(globalSpeed: null,
                tweak: serialized => serialized.FindProperty("revenueTimeScaleFraction").floatValue = 0f);
            SimConfig baseline = UnityEngine.Object.Instantiate(slower);
            var serializedBaseline = new SerializedObject(baseline);
            serializedBaseline.FindProperty("playbackRate").floatValue = 1f;
            serializedBaseline.ApplyModifiedPropertiesWithoutUndo();

            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            var host = new GameObject("Playback cell identity probe");
            host.SetActive(false);
            try
            {
                if (baseline.PlaybackRate == slower.PlaybackRate)
                    throw new InvalidOperationException("셀 동일성 검사에는 서로 다른 재생 배율이 필요하다.");

                var writeCell = PerformanceIdentity.MakeCellWriter();
                CheckIdentity(host, catalog, baseline, slower, writeCell, largeFire: false);
                CheckIdentity(host, catalog, baseline, slower, writeCell, largeFire: true);
                Debug.Log($"[재생 셀 동일성] ✔ 발화 시드 {PerformanceFixture.Seed} · 재생 {baseline.PlaybackRate:G} 대 {slower.PlaybackRate:G}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                UnityEngine.Object.DestroyImmediate(baseline);
                UnityEngine.Object.DestroyImmediate(slower);
            }
        }

        [MenuItem("Tools/ProjectBushfire/Probe Terrain Height Cell Identity")]
        public static void RunHeightCellIdentity()
        {
            var baseline = ScooperProbes.LoadConfig(globalSpeed: null);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            var other = UnityEngine.Object.Instantiate(baseline);
            var host = new GameObject("Terrain height cell identity probe");
            host.SetActive(false);
            try
            {
                var writeCell = PerformanceIdentity.MakeCellWriter();
                foreach (float level in SimConfig.TerrainExaggerationLevels)
                {
                    if (Mathf.Approximately(baseline.TerrainExaggeration, level)) continue;
                    var settings = new SerializedObject(other);
                    settings.FindProperty("terrainExaggeration").floatValue = level;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                    string title = $"지형 과장 셀 동일성 {baseline.TerrainExaggeration:F1}/{other.TerrainExaggeration:F1}";
                    CheckIdentity(host, catalog, baseline, other, writeCell, largeFire: false, title: title);
                    CheckIdentity(host, catalog, baseline, other, writeCell, largeFire: true, title: title);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                UnityEngine.Object.DestroyImmediate(other);
                UnityEngine.Object.DestroyImmediate(baseline);
            }
        }

        private static void CheckIdentity(GameObject host, ShopCatalog catalog, SimConfig baseline,
                                          SimConfig comparison, Action<BinaryWriter, Cell> writeCell, bool largeFire,
                                          string title = "재생 셀 동일성")
        {
            using var oldSession = new GameSession(baseline, catalog, PerformanceFixture.Seed);
            using var newSession = new GameSession(comparison, catalog, PerformanceFixture.Seed);
            var advanceOld = BindAdvance(BindRunner(host, oldSession));
            var advanceNew = BindAdvance(BindRunner(host, newSession));
            float step = baseline.TickInterval;
            float realSeconds = step / (2f * Mathf.Max(baseline.PlaybackRate, comparison.PlaybackRate));
            const int setupTick = 60;
            AdvanceToTick(oldSession, advanceOld, realSeconds, setupTick);
            AdvanceToTick(newSession, advanceNew, realSeconds, setupTick);
            if (oldSession.Mission.Phase != MissionPhase.Active || newSession.Mission.Phase != MissionPhase.Active)
                throw new InvalidOperationException("셀 동일성 검사의 발화 준비가 끝나지 않았다.");
            if (largeFire)
            {
                PerformanceFixture.MakeLargeFire(oldSession.Grid, baseline);
                PerformanceFixture.MakeLargeFire(newSession.Grid, comparison);
            }

            using var oldWriter = new BinaryWriter(new MemoryStream(4_000_000));
            using var newWriter = new BinaryWriter(new MemoryStream(4_000_000));
            int firstTick = Mathf.RoundToInt(oldSession.Grid.SimClock / step);
            const int ticks = 3000;
            const int sampleInterval = 10;
            string fixture = largeFire ? "큰 화재" : "일반 화재";
            for (int offset = 0; offset <= ticks; offset += sampleInterval)
            {
                int tick = firstTick + offset;
                AdvanceToTick(oldSession, advanceOld, realSeconds, tick);
                AdvanceToTick(newSession, advanceNew, realSeconds, tick);
                if (oldSession.Grid.SimClock != newSession.Grid.SimClock ||
                    oldSession.Mission.Season.ElapsedGameMinutes != newSession.Mission.Season.ElapsedGameMinutes ||
                    !CaptureCells(oldSession.Grid, oldWriter, writeCell).SequenceEqual(CaptureCells(newSession.Grid, newWriter, writeCell)))
                    throw new InvalidOperationException($"[{title}] {fixture} {tick}틱에서 시계 또는 셀이 다르다.");
            }
            Debug.Log($"[{title}] {fixture} · {ticks}틱 · {ticks / sampleInterval + 1}개 같은 틱의 전체 격자 " +
                      $"{oldSession.Grid.Width * oldSession.Grid.Height:N0}셀 × {typeof(Cell).GetFields().Length}필드 일치");
        }

        private static void AdvanceToTick(GameSession session, Action<float> advance, float realSeconds, int target)
        {
            float step = session.Config.TickInterval;
            // 실시간 프레임당 최대 1틱이므로 비교할 틱을 건너뛰지 않는다.
            int tick = Mathf.RoundToInt(session.Grid.SimClock / step);
            for (int frame = 0; tick < target && frame < 2000; frame++)
            {
                advance(realSeconds);
                tick = Mathf.RoundToInt(session.Grid.SimClock / step);
            }
            if (tick != target)
                throw new InvalidOperationException($"재생 {session.Config.PlaybackRate:G}에서 비교할 {target}틱에 닿지 못했다(실제 {tick}틱).");
        }

        private static ReadOnlySpan<byte> CaptureCells(FireGrid grid, BinaryWriter writer, Action<BinaryWriter, Cell> writeCell)
        {
            var buffer = (MemoryStream)writer.BaseStream;
            buffer.SetLength(0);
            buffer.Position = 0;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                    writeCell(writer, grid.GetCell(x, y));
            writer.Flush();
            return buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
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
