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
        HudMessages, HudLabelsLayout, HudIcons, HudTextFit, Buildings,
        // 렌더러 Refresh 안쪽 단계(2026-12-20 성능 작업 — 확대 끊김 · 평상시 프레임을 어디서 쓰는지 가른다)
        GridBase, GridFireLook, GridUnits, GridStreets, GridRiver, GridGrass, GridDayLook, GridReadability, GridUpload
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
            // Count는 용량을 넘을 수 있다(한 프레임에 GC.Collect 표본이 64개 넘게 — 새 게임 생성 같은 긴 프레임). 용량 밖 표본을 읽으면
            // GetSample이 예외를 던지고, Reset 전에 죽어 그 뒤 모든 프레임이 같은 예외로 기록을 멈췄다(2026-12-20 성능 작업에서 발견).
            int readable = Math.Min(count, gcTimer.Capacity);
            for (int i = 0; i < readable; i++) nanoseconds += gcTimer.GetSample(i).Value;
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

        /// <summary>
        /// 기록 폴더에 남기는 파일 수(이번 실행 파일 포함). 실행마다 파일이 하나씩 생겨 끝없이 쌓이던 것을 막는다 —
        /// 2026-12-10 결정(이 PC에 327개가 쌓여 있었다). 켜고 끄는 설정(<c>disableLongFrameRecording</c>)은 그대로다.
        /// </summary>
        public const int KeepLogFiles = 20;
        public const string LogFilePattern = "long-frames-*.log";

        /// <summary>
        /// 기록 파일 하나의 크기 상한(바이트). 파일 수(<see cref="KeepLogFiles"/>)만 묶여 있어 긴 프레임이 끝없이 나는 실행에서는 파일 하나가
        /// 한없이 커질 수 있었다(2026-12-11 M3 정리 판단 목록 9). 평소 실행의 기록은 수 KB다. 넘으면 한 줄로 알리고 그 실행은 더 쓰지 않는다.
        /// </summary>
        public const long MaxLogFileBytes = 8L * 1024 * 1024;

        /// <summary>
        /// <paramref name="directory"/>의 기록 파일(<see cref="LogFilePattern"/>) 중 <paramref name="current"/>를 빼고 이름이 최신인
        /// <c>keep − 1</c>개만 남기고 지운다 — 이번 실행 파일과 합쳐 <paramref name="keep"/>개. 파일 이름이 UTC 시각으로 시작해 이름순이
        /// 곧 시간순이다. 다른 이름의 파일은 건드리지 않는다. 지운 수를 돌려준다. 지우다 실패한 파일은 다음 실행에 다시 본다.
        /// </summary>
        public static int PruneOldLogs(string directory, string current, int keep = KeepLogFiles)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return 0;
            string currentName = string.IsNullOrEmpty(current) ? null : Path.GetFileName(current);
            var others = new List<string>();
            foreach (string file in Directory.GetFiles(directory, LogFilePattern))
                if (!string.Equals(Path.GetFileName(file), currentName, StringComparison.OrdinalIgnoreCase))
                    others.Add(file);
            others.Sort((a, b) => string.CompareOrdinal(Path.GetFileName(b), Path.GetFileName(a)));   // 최신이 앞
            int deleted = 0;
            for (int i = Math.Max(0, keep - 1); i < others.Count; i++)
            {
                try { File.Delete(others[i]); deleted++; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
            return deleted;
        }

        private static void WriteFrames(string path, BlockingCollection<string> queue)
        {
            // 이번 실행의 기록을 쓰기 전에 오래된 기록을 정리한다 — 쓰기 스레드에서 하므로 메인 스레드는 기다리지 않는다.
            try { PruneOldLogs(Path.GetDirectoryName(path), path); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Interlocked.Exchange(ref writeError, e.Message);
            }
            bool capped = false;
            using (queue)
            {
                foreach (string line in queue.GetConsumingEnumerable())
                {
                    if (capped) continue;   // 상한에 닿은 뒤에는 대기열만 비운다
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        using var file = new StreamWriter(stream, new UTF8Encoding(false));
                        if (stream.Length >= MaxLogFileBytes)
                        {
                            capped = true;
                            file.WriteLine($"# size cap {MaxLogFileBytes} bytes reached; later long frames of this run are not recorded.");
                            continue;
                        }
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
