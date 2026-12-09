using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Bushfire.EditorTools
{
    /// <summary>Batch Editor only. Measures natural fires from an armed snapshot in the real Play Mode loop.</summary>
    public static class EditorIgnitionProbe
    {
        private const string Key = "Bushfire.EditorIgnition.";
        private const double BudgetMs = 50.0;
        private static readonly long WindowTicks = 2L * Stopwatch.Frequency;
        private static readonly string Domain = Guid.NewGuid().ToString("N");
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo Session = typeof(FireSimRunner).GetField("session", Private);
        private static readonly FieldInfo Paused = typeof(FireSimRunner).GetField("paused", Private);
        private static readonly FieldInfo Shell = typeof(FireSimRunner).GetField("shellMode", Private);
        private static readonly FieldInfo Shadow = typeof(Mission).GetField("revenueShadow", Private);
        private static readonly FieldInfo Work = typeof(NeglectShadow).GetField("task", Private);
        private static readonly MethodInfo FinishFire = typeof(FireSimRunner).GetMethod("FinishFireNow", Private);

        private readonly struct Frame
        {
            public readonly long Start, End;
            public readonly int Number, Ticks, Ignitions;
            public readonly double Wall, ShadowMs;

            public Frame(LongFrameSample sample)
            {
                End = Stopwatch.GetTimestamp();
                Start = End - (long)(sample.Milliseconds * Stopwatch.Frequency / 1000.0);
                Number = sample.Frame; Ticks = sample.TickCount; Ignitions = sample.IgnitionCount;
                Wall = sample.Milliseconds; ShadowMs = sample.MillisecondsFor(LongFrameSection.Shadow);
            }
        }

        private static readonly Queue<Frame> recent = new Queue<Frame>(1024);
        private static readonly List<Frame> window = new List<Frame>(2048);
        private static FireSimRunner runner;
        private static GameSession game;
        private static int incident, requested;
        private static long eventStart, eventEnd, samplingStarted;
        private static Frame ignitionFrame;
        private static bool windowComplete, cacheMiss, separateTask, syncAtEvent;
        private static Vector2Int ignitionCell;

        private static string Option(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, key);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        private static string Output => SessionState.GetString(Key + "output", "");
        private static void Report(string message)
        {
            File.AppendAllText(Path.Combine(Output, "editor-natural-ignition.txt"), message + Environment.NewLine);
            Debug.Log("[Editor ignition] " + message);
        }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                Array.IndexOf(Environment.GetCommandLineArgs(), "-aircheck") < 0)
                throw new InvalidOperationException("Requires batch Edit Mode with -aircheck.");
            if (Session == null || Paused == null || Shell == null || Shadow == null || Work == null || FinishFire == null)
                throw new MissingMemberException("The runner or shadow probe binding has changed.");
            string fixture = Option("-editorIgnitionFixture");
            string target = Option("-m1savedir");
            string expectedMode = Option("-editorIgnitionReload");
            int count = int.Parse(Option("-editorIgnitionCount") ?? "2", CultureInfo.InvariantCulture);
            if (count < 1 || count > 2 || string.IsNullOrEmpty(fixture) || string.IsNullOrEmpty(target) ||
                !(expectedMode == "on" || expectedMode == "off"))
                throw new ArgumentException("Supply an armed fixture, a new save directory, reload on/off, and 1 or 2 incidents.");
            bool reload = !EditorSettings.enterPlayModeOptionsEnabled ||
                (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) == 0;
            if (reload != (expectedMode == "on"))
                throw new InvalidOperationException("Requested reload mode does not match this project's Editor settings.");
            string output = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string userSave = Path.GetFullPath(Application.persistentDataPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Directory.Exists(output) || File.Exists(output) || output.Equals(userSave, StringComparison.OrdinalIgnoreCase) ||
                output.StartsWith(userSave + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("-m1savedir must be a new directory outside the user's save directory.");
            string source = Path.GetFullPath(fixture);
            var saved = JsonUtility.FromJson<GameSnapshot>(File.ReadAllText(source));
            if (saved == null || saved.version != GameSnapshot.CurrentVersion || saved.calendar == null ||
                saved.calendar.phase != (int)MissionPhase.Standby || !saved.calendar.armed)
                throw new InvalidDataException("The source must be an armed Standby checkpoint in the current format.");

            Directory.CreateDirectory(output);
            File.Copy(source, Path.Combine(output, SaveService.SaveFileName), false);
            File.WriteAllText(Path.Combine(output, "editor-ignitions.csv"),
                "incident,frame,start_relative_ms,wall_ms,shadow_ms,ticks,ignitions\n");
            SessionState.SetString(Key + "output", output);
            SessionState.SetString(Key + "domain", Domain);
            SessionState.SetString(Key + "deadline", DateTime.UtcNow.AddMinutes(5).Ticks.ToString(CultureInfo.InvariantCulture));
            SessionState.SetBool(Key + "reload", reload);
            SessionState.SetInt(Key + "count", count);
            SessionState.SetBool(Key + "passed", NeglectShadow.Synchronous);
            Report($"editSyncBefore={NeglectShadow.Synchronous} reload={expectedMode} requested={count} fixture={source}");
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/FirePrototype.unity");
            SessionState.SetInt(Key + "stage", 1);
            Subscribe();
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        private static void Reconnect()
        {
            if (SessionState.GetInt(Key + "stage", 0) != 0) Subscribe();
        }

        private static void Subscribe()
        {
            EditorApplication.update -= Poll;
            EditorApplication.update += Poll;
        }

        private static void Poll()
        {
            try
            {
                if (DateTime.UtcNow.Ticks > long.Parse(SessionState.GetString(Key + "deadline", "0"), CultureInfo.InvariantCulture))
                    throw new TimeoutException("The Edit/Play transitions or natural fires did not finish.");
                if (SessionState.GetInt(Key + "stage", 0) == 2)
                {
                    if (EditorApplication.isPlayingOrWillChangePlaymode || Application.isPlaying) return;
                    bool result = NeglectShadow.Synchronous && SessionState.GetBool(Key + "passed", false);
                    Report($"editSyncAfter={NeglectShadow.Synchronous} result={(result ? "PASS" : "FAIL")}");
                    Exit(result ? 0 : 1);
                    return;
                }
                if (!EditorApplication.isPlaying || !Application.isPlaying) return;
                if (game == null)
                {
                    runner = UnityEngine.Object.FindFirstObjectByType<FireSimRunner>();
                    if (runner == null) return;
                    game = Session.GetValue(runner) as GameSession;
                    if (game == null) return;
                    if (!Path.GetFullPath(SaveService.Directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        .Equals(Output, StringComparison.OrdinalIgnoreCase) || !game.Mission.IsArmed ||
                        game.Mission.Phase != MissionPhase.Standby || Shell.GetValue(runner).ToString() != "Playing")
                        throw new InvalidOperationException("The runner did not load the isolated armed checkpoint.");
                    bool domainChanged = Domain != SessionState.GetString(Key + "domain", "");
                    if (domainChanged != SessionState.GetBool(Key + "reload", false))
                        throw new InvalidOperationException("Observed domain transition did not match the selected mode.");
                    requested = SessionState.GetInt(Key + "count", 0);
                    Report($"isPlaying={Application.isPlaying} changedDomain={domainChanged} playSync={NeglectShadow.Synchronous} year={game.Mission.Season.Year} graphics={SystemInfo.graphicsDeviceType}");
                    samplingStarted = Stopwatch.GetTimestamp();
                    LongFrameRecorder.FrameCompleted += OnFrame;
                    Paused.SetValue(runner, false);
                }
                else if (windowComplete)
                {
                    CompleteWindow();
                }
            }
            catch (Exception e)
            {
                try { Report("FAIL " + e); }
                finally { Exit(2); }
            }
        }

        private static void OnFrame(LongFrameSample sample)
        {
            if (windowComplete) return;
            Frame frame = new Frame(sample);
            if (eventEnd == 0)
            {
                while (recent.Count > 0 && recent.Peek().End < frame.Start - WindowTicks) recent.Dequeue();
                recent.Enqueue(frame);
                if (frame.Ignitions == 0) return;
                incident++;
                eventStart = frame.Start;
                eventEnd = frame.End;
                ignitionFrame = frame;
                ignitionCell = game.Mission.IgnitionCell;
                syncAtEvent = NeglectShadow.Synchronous;
                var shadow = Shadow.GetValue(game.Mission) as NeglectShadow;
                cacheMiss = shadow != null && !shadow.FromCache;
                var task = shadow == null ? null : Work.GetValue(shadow) as Task;
                // This Mono runtime keeps CompletedTask in a static field. A Task.Run job
                // remains a distinct object even if it finishes before we sample the frame.
                separateTask = task != null && !ReferenceEquals(task, Task.CompletedTask);
                window.AddRange(recent);
                recent.Clear();
            }
            else if (frame.Start < eventEnd + WindowTicks)
                window.Add(frame);
            else
                windowComplete = true;
        }

        private static void CompleteWindow()
        {
            Frame worst = ignitionFrame;
            using (var csv = File.AppendText(Path.Combine(Output, "editor-ignitions.csv")))
            {
                foreach (Frame frame in window)
                {
                    if (frame.Wall > worst.Wall) worst = frame;
                    double relative = (frame.Start - eventStart) * 1000.0 / Stopwatch.Frequency;
                    csv.WriteLine(FormattableString.Invariant(
                        $"{incident},{frame.Number},{relative:F3},{frame.Wall:F3},{frame.ShadowMs:F3},{frame.Ticks},{frame.Ignitions}"));
                }
            }
            bool hasPreWindow = eventStart - samplingStarted >= WindowTicks;
            bool passed = hasPreWindow && cacheMiss && separateTask && !syncAtEvent && worst.Wall <= BudgetMs;
            if (!passed) SessionState.SetBool(Key + "passed", false);
            Report(FormattableString.Invariant($"incident={incident} cell={ignitionCell} synchronous={syncAtEvent} cacheMiss={cacheMiss} distinctTask={separateTask} frame={ignitionFrame.Number} wallMs={ignitionFrame.Wall:F3} shadowMs={ignitionFrame.ShadowMs:F3} ticks={ignitionFrame.Ticks} windowWorstMs={worst.Wall:F3} windowWorstFrame={worst.Number} preWindowComplete={hasPreWindow} pass={passed}"));
            if (incident >= requested)
            {
                LongFrameRecorder.FrameCompleted -= OnFrame;
                SessionState.SetInt(Key + "stage", 2);
                EditorApplication.ExitPlaymode();
                return;
            }
            // The next event remains natural. Only settle the preceding fire, outside the windows.
            FinishFire.Invoke(runner, new object[] { false });
            if (game.Mission.Phase != MissionPhase.Standby || !game.Mission.IsArmed)
                throw new InvalidOperationException("No armed Standby after settlement.");
            samplingStarted = Stopwatch.GetTimestamp();
            eventEnd = 0;
            windowComplete = false;
            window.Clear();
        }

        private static void Exit(int code)
        {
            LongFrameRecorder.FrameCompleted -= OnFrame;
            EditorApplication.update -= Poll;
            SessionState.EraseInt(Key + "stage");
            EditorApplication.Exit(code);
        }
    }
}
