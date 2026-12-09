using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Bushfire.Game;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using Debug = UnityEngine.Debug;

namespace Bushfire.Diagnostics
{
    public enum LongFrameSection
    {
        Simulation, Ignition, Roster, Autosave, Notifications, EquipmentArt, TreeChunks, Occlusion,
        FireEffects, GridRender, Shadow, IgnitionPick, IgnitionDifficulty, ShadowWait, SaveJson,
        SaveIO, FrontPrediction, Trees, Hud, GridTick, UnitTick,
        HudTop, HudScore, HudStations, HudBottom, HudAlerts, HudIgnition, HudIgnitionButton,
        HudMessages, HudLabelsLayout, HudIcons, HudTextFit
    }

    /// <summary>Section totals are inclusive. Read them or copy the line during FrameCompleted.</summary>
    public readonly struct LongFrameSample
    {
        public int Frame { get; }
        public double Milliseconds { get; }
        public int TickCount { get; }
        public int IgnitionCount { get; }
        public int GcCollections { get; }
        public double GcMilliseconds { get; }
        // Keep raw timing available to the diagnostic probe even when it cannot be attributed.
        internal long GcMarkerNanoseconds { get; }
        private readonly long[] sections;

        internal LongFrameSample(int frame, double milliseconds, int ticks, int ignitions,
                                 int collections, long gcMarkerNs, long[] sections)
        {
            Frame = frame;
            Milliseconds = milliseconds;
            TickCount = ticks;
            IgnitionCount = ignitions;
            GcCollections = collections;
            GcMarkerNanoseconds = gcMarkerNs;
            GcMilliseconds = collections > 0 && gcMarkerNs > 0 ? gcMarkerNs / 1000000.0 : double.NaN;
            this.sections = sections;
        }

        public double MillisecondsFor(LongFrameSection section) =>
            sections[(int)section] * LongFrameRecorder.MillisecondsPerTick;

        public string ToLogLine()
        {
            var culture = CultureInfo.InvariantCulture;
            var line = new StringBuilder(550);
            line.Append(DateTime.UtcNow.ToString("O", culture)).Append(" frame=").Append(Frame)
                .Append(" wallMs=").Append(Milliseconds.ToString("F3", culture))
                .Append(" ticks=").Append(TickCount).Append(" ignitions=").Append(IgnitionCount)
                .Append(" gcCountGen0=").Append(GcCollections).Append(" gcMs=")
                .Append(double.IsNaN(GcMilliseconds) ? "unavailable" : GcMilliseconds.ToString("F3", culture));
            if (LongFrameRecorder.AuditingGcMarker)
                line.Append(" gcMarkerNs=").Append(GcMarkerNanoseconds);
            for (int i = 0; i < sections.Length; i++)
                line.Append(' ').Append(LongFrameRecorder.SectionNames[i]).Append("Ms=")
                    .Append(MillisecondsFor((LongFrameSection)i).ToString("F3", culture));
            return line.ToString();
        }
    }

    /// <summary>Times between consecutive EarlyUpdate entries, including rendering/present and waits.</summary>
    public static class LongFrameRecorder
    {
        internal static readonly double MillisecondsPerTick = 1000.0 / Stopwatch.Frequency;
        internal static readonly string[] SectionNames = Enum.GetNames(typeof(LongFrameSection));
        private static readonly long[] sectionTicks = new long[SectionNames.Length];
        private static readonly bool[] sectionActive = new bool[SectionNames.Length];
        private static int mainThread, frameId, tickCount, ignitionCount, gcAtStart;
        private static long frameStart;
        private static ProfilerRecorder gcTimer;
        internal static bool AuditingGcMarker { get; private set; }
        private static bool recording, installed, focusedAtStart;
        private static int focusChanges;
#if UNITY_EDITOR
        private static int editorPauseChanges;
#endif
        private static BlockingCollection<string> pending;
        private static Thread writer;
        private static string writeError;

        public static string LogPath { get; private set; }
        // Gameplay has no subscriber. Release measurements can also inspect sub-threshold frames.
        public static event Action<LongFrameSample> FrameCompleted;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            if (installed) return;
            mainThread = Thread.CurrentThread.ManagedThreadId;
            AuditingGcMarker = Array.IndexOf(Environment.GetCommandLineArgs(), "-m1selftest") >= 0;
            using (var process = Process.GetCurrentProcess())
                LogPath = Path.Combine(Application.persistentDataPath, "Diagnostics", "LongFrames",
                    $"long-frames-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{process.Id}.log");
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            if (!SetLoopHook(ref loop, true)) return;
            PlayerLoop.SetPlayerLoop(loop);
            installed = true;
            Application.quitting += Stop;
            Application.focusChanged += OnFocusChange;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeChange;
            UnityEditor.EditorApplication.pauseStateChanged += OnEditorPauseChange;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Stop;
#endif
        }

        private static void OnFocusChange(bool focused) => focusChanges++;

#if UNITY_EDITOR
        private static void OnEditorPauseChange(UnityEditor.PauseState state) => editorPauseChanges++;

        private static void OnPlayModeChange(UnityEditor.PlayModeStateChange state)
        {
            if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode) Stop();
        }
#endif

        private static bool SetLoopHook(ref PlayerLoopSystem loop, bool add)
        {
            var phases = loop.subSystemList;
            if (phases == null) return false;
            for (int i = 0; i < phases.Length; i++)
            {
                if (phases[i].type != typeof(EarlyUpdate)) continue;
                var entries = new System.Collections.Generic.List<PlayerLoopSystem>(phases[i].subSystemList);
                entries.RemoveAll(entry => entry.type == typeof(LongFrameRecorder));
                if (add)
                    entries.Insert(0, new PlayerLoopSystem { type = typeof(LongFrameRecorder), updateDelegate = FrameBoundary });
                phases[i].subSystemList = entries.ToArray();
                return true;
            }
            return false;
        }

        private static void Stop()
        {
            if (!installed) return;
            installed = recording = false;
            Application.quitting -= Stop;
            Application.focusChanged -= OnFocusChange;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeChange;
            UnityEditor.EditorApplication.pauseStateChanged -= OnEditorPauseChange;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= Stop;
#endif
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            if (SetLoopHook(ref loop, false)) PlayerLoop.SetPlayerLoop(loop);
            FrameCompleted = null;
            if (gcTimer.Valid) gcTimer.Dispose();
            pending?.CompleteAdding();
            // The background writer owns the queue and never uses Unity objects.
            writer?.Join(500);
            writer = null;
            pending = null;
            writeError = null;
        }

        private static void StartGcTimer()
        {
            var handles = new List<ProfilerRecorderHandle>();
            ProfilerRecorderHandle.GetAvailable(handles);
            foreach (var handle in handles)
            {
                var metric = ProfilerRecorderHandle.GetDescription(handle);
                if (metric.UnitType != ProfilerMarkerDataUnit.TimeNanoseconds || metric.Name != "GC.Collect") continue;
                // Each completed main-thread marker stays separate until the next EarlyUpdate.
                // Frame-aggregated LastValue may still refer to an older frame.
                gcTimer = new ProfilerRecorder(handle, 64, ProfilerRecorderOptions.StartImmediately |
                    ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
                return;
            }
        }

        private static long DrainGcTimer()
        {
            if (!gcTimer.Valid) return -1;
            int count = gcTimer.Count;
            if (count == 0) return 0;
            long nanoseconds = 0;
            for (int i = 0; i < count; i++) nanoseconds += gcTimer.GetSample(i).Value;
            bool possiblyTruncated = count >= gcTimer.Capacity;
            gcTimer.Reset();
            gcTimer.Start();
            return possiblyTruncated ? -1 : nanoseconds;
        }

        private static void FrameBoundary()
        {
            long now = Stopwatch.GetTimestamp();
            bool enabled = !UserSettings.Current.disableLongFrameRecording;
            if (recording)
            {
                long gcMarkerNs = DrainGcTimer();
                double wallMs = (now - frameStart) * MillisecondsPerTick;
                if (wallMs > 100.0 || ignitionCount > 0 || FrameCompleted != null)
                {
                    var sample = new LongFrameSample(frameId, wallMs, tickCount, ignitionCount,
                        GC.CollectionCount(0) - gcAtStart, gcMarkerNs, sectionTicks);
                    // A short ignition is a useful reference when a later frame is the one that stalls.
                    if (wallMs > 100.0 || ignitionCount > 0)
                    {
                        string focus = $" focus={focusedAtStart}->{Application.isFocused} focusChanges={focusChanges}";
#if UNITY_EDITOR
                        focus += $" editorPauseChanges={editorPauseChanges}";
#endif
                        Enqueue(sample.ToLogLine() + focus);
                    }
                    FrameCompleted?.Invoke(sample);
                }
            }
            string error = Interlocked.Exchange(ref writeError, null);
            if (error != null) Debug.LogWarning($"[긴 프레임 기록] {LogPath}: {error}");
            if (!recording && enabled) StartGcTimer();
            if (recording && !enabled && gcTimer.Valid) gcTimer.Dispose();
            recording = enabled;
            if (!enabled) return;
            if (pending == null)
                Enqueue($"# Unity {Application.unityVersion} build={Application.buildGUID} editor={Application.isEditor} " +
                        $"screen={Screen.width}x{Screen.height} gpu={SystemInfo.graphicsDeviceName} vsync={QualitySettings.vSyncCount}");
            frameStart = now;
            focusedAtStart = Application.isFocused;
            focusChanges = 0;
#if UNITY_EDITOR
            editorPauseChanges = 0;
#endif
            frameId = Time.frameCount;
            tickCount = ignitionCount = 0;
            gcAtStart = GC.CollectionCount(0);
            Array.Clear(sectionTicks, 0, sectionTicks.Length);
            Array.Clear(sectionActive, 0, sectionActive.Length);
        }

        public static void NoteTick()
        {
            if (recording && Thread.CurrentThread.ManagedThreadId == mainThread) tickCount++;
        }

        public static void NoteIgnition()
        {
            if (recording && Thread.CurrentThread.ManagedThreadId == mainThread) ignitionCount++;
        }

        public static Scope Measure(LongFrameSection section)
        {
            if (!recording || Thread.CurrentThread.ManagedThreadId != mainThread) return default;
            int index = (int)section;
            // Nested calls of one section (including same-method recursion) count the outer call once.
            if (sectionActive[index]) return default;
            sectionActive[index] = true;
            return new Scope(index, frameId, Stopwatch.GetTimestamp());
        }

        public readonly struct Scope : IDisposable
        {
            private readonly int index, frame;
            private readonly long start;

            internal Scope(int index, int frame, long start)
            {
                this.index = index;
                this.frame = frame;
                this.start = start;
            }

            public void Dispose()
            {
                if (start == 0 || frame != frameId) return;
                sectionTicks[index] += Stopwatch.GetTimestamp() - start;
                sectionActive[index] = false;
            }
        }

        private static void Enqueue(string line)
        {
            if (pending == null)
            {
                var queue = new BlockingCollection<string>(256);
                string path = LogPath;
                pending = queue;
                writer = new Thread(() => WriteFrames(path, queue)) { IsBackground = true, Name = "LongFrameLog" };
                writer.Start();
            }
            if (!pending.TryAdd(line))
                Interlocked.CompareExchange(ref writeError, "기록 대기열이 가득 차 이 프레임을 저장하지 못했습니다.", null);
        }

        private static void WriteFrames(string path, BlockingCollection<string> queue)
        {
            using (queue)
            {
                foreach (string line in queue.GetConsumingEnumerable())
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        using var file = new StreamWriter(stream, new UTF8Encoding(false));
                        if (stream.Length == 0)
                            file.WriteLine("# EarlyUpdate-to-EarlyUpdate wall ms. Main-thread section times are inclusive; do not sum them. gcMs requires a main-thread GC.Collect timing sample and a same-frame generation-0 collection; unavailable means the collector duration is unknown.");
                        file.WriteLine(line);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Interlocked.Exchange(ref writeError, e.Message);
                    }
                }
            }
        }
    }
}
