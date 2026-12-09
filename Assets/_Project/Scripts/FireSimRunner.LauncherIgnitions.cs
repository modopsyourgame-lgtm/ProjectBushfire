using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Text;
using Bushfire.Diagnostics;
using Bushfire.Game;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        // Set only by tools/measure_launcher_ignitions.ps1. Normal player launches leave this unset.
        private void StartLauncherIgnitionCapture()
        {
            string output = Environment.GetEnvironmentVariable("BUSHFIRE_LAUNCHER_IGNITIONS");
            if (string.IsNullOrEmpty(output)) return;
            string[] args = Environment.GetCommandLineArgs();
            bool showcase = Array.IndexOf(args, "-firecheck") >= 0;
            bool standby = Array.IndexOf(args, "-aircheck") >= 0;
            if (showcase == standby || string.IsNullOrEmpty(SaveService.DirectoryOverride)) return;

            Directory.CreateDirectory(output);
            bool ready = shellMode == ShellMode.Playing && paused &&
                (showcase ? mission.Phase == MissionPhase.Active : mission.Phase == MissionPhase.Standby && mission.IsArmed);
            if (!ready || UnityEngine.Debug.isDebugBuild || Array.IndexOf(args, "-ignitionprofile") >= 0)
            {
                File.WriteAllText(Path.Combine(output, "result.txt"), "INVALID launcher save, build or profiler mode");
                Application.Quit(2);
                return;
            }
            StartCoroutine(MeasureLauncherIgnitions(output, showcase));
        }

        private sealed class LauncherFrameBreakdown : IDisposable
        {
            private readonly LongFrameSection[] sections = (LongFrameSection[])Enum.GetValues(typeof(LongFrameSection));
            private readonly List<(int frame, double ms, int ticks, int ignitions, int gc, double[] costs)> slow = new();

            public LauncherFrameBreakdown() => LongFrameRecorder.FrameCompleted += OnFrame;
            public void Dispose() => LongFrameRecorder.FrameCompleted -= OnFrame;

            private void OnFrame(LongFrameSample frame)
            {
                // The render-end interval and the player-loop interval have different endpoints.
                // Keep near misses too so their adjacent frame IDs can be inspected afterwards.
                if (frame.IgnitionCount == 0 && frame.Milliseconds < 35.0) return;
                var costs = new double[sections.Length];
                for (int i = 0; i < costs.Length; i++) costs[i] = frame.MillisecondsFor(sections[i]);
                slow.Add((frame.Frame, frame.Milliseconds, frame.TickCount, frame.IgnitionCount, frame.GcCollections, costs));
            }

            public void Write(string output)
            {
                using var writer = new StreamWriter(Path.Combine(output, "sections.csv"));
                var row = new StringBuilder("frame,loop_ms,ticks,ignitions,gc0");
                foreach (var section in sections) row.Append(',').Append(section);
                writer.WriteLine(row);
                foreach (var sample in slow)
                {
                    row.Clear().Append(sample.frame).Append(',').Append(sample.ms.ToString("F3", CultureInfo.InvariantCulture))
                        .Append(',').Append(sample.ticks).Append(',').Append(sample.ignitions).Append(',').Append(sample.gc);
                    foreach (double cost in sample.costs) row.Append(',').Append(cost.ToString("F3", CultureInfo.InvariantCulture));
                    writer.WriteLine(row);
                }
            }
        }

        private IEnumerator MeasureLauncherIgnitions(string output, bool showcase)
        {
            using var sections = new LauncherFrameBreakdown();
            const int incidentTarget = 5;
            const double window = 2000.0;
            var eof = new WaitForEndOfFrame();
            var rows = new List<string> { "incident,frame,frame_start_relative_ms,frame_ms,focused" };
            var summaries = new List<string> { "incident,year,mission,cell_x,cell_y,simultaneous,event_frame,event_ms,worst_frame,worst_ms,frame_count,unfocused_frames,event_session_ms" };
            var samples = new List<(int frame, double start, double end, bool focused)>(8192);
            var clock = Stopwatch.StartNew();
            int initialBurning = grid.BurningCount;
            yield return eof;
            // The same unpause the player gets from Space. Preserve frame pacing, window, speed,
            // camera and application focus settings from the real CMD and its settings.json.
            while (!Application.isFocused) yield return eof;
            paused = false;
            int airBases = 0;
            foreach (int id in profile.OwnedAirStationIds) airBases++;
            string environment = FormattableString.Invariant(
                $"mode={(showcase ? "default" : "ignition")} fixture={(showcase ? "ready.json" : "armed.json")} release={!UnityEngine.Debug.isDebugBuild} size={Screen.width}x{Screen.height} window={Screen.fullScreenMode} vsync={QualitySettings.vSyncCount} targetFps={Application.targetFrameRate} background={Application.runInBackground} speed={CurrentTimeScale} playback={config.PlaybackRate} zoom={zoomVisibleCells} seed={session.IgnitionSeed} initialBurning={initialBurning} startPhase={mission.Phase} year={mission.Season.Year} points={profile.Points} trucks={unitManager.Trucks.Count} crews={unitManager.Crews.Count} dozers={unitManager.Dozers.Count} aircraft={unitManager.Aircraft.Count} garages={profile.Garages.Count} airBases={airBases} cpu={SystemInfo.processorType} gpu={SystemInfo.graphicsDeviceName}/{SystemInfo.graphicsDeviceType} unity={Application.unityVersion}");
            File.WriteAllLines(Path.Combine(output, "environment.txt"), new[] { environment, SaveService.Directory });
            if (showcase)
            {
                // The display fixture is already burning when the first frame appears. Let it be
                // displayed for a few seconds and close that incident outside every natural-fire window.
                while (clock.Elapsed.TotalMilliseconds < 3000.0) yield return eof;
                if (mission.Phase == MissionPhase.Active) FinishFireNow();
            }

            int complete = 0;
            bool withinBudget = true, validWindows = true;
            for (int number = 1; number <= incidentTarget; number++)
            {
                if (mission.Phase == MissionPhase.OffSeason)
                {
                    // A winter boundary is allowed between samples. Skip the idle part of winter,
                    // then run the usual year-result transition before waiting for a natural fire.
                    mission.Season.ImportState(Season.OffSeason, mission.Season.Year, mission.Season.WindowGameMinutes);
                    TickOnce(config.TickInterval);
                }
                if (shellMode == ShellMode.YearResult) DismissYearResult();
                if (mission.Phase != MissionPhase.Standby || !mission.IsArmed) break;

                samples.Clear();
                double previous = clock.Elapsed.TotalMilliseconds, start = previous;
                double eventStart = -1.0, eventEnd = -1.0, eventDuration = 0.0;
                int eventFrame = -1, year = 0, missionIndex = 0, simultaneous = 0;
                Vector2Int cell = default;
                while (clock.Elapsed.TotalMilliseconds - start < 90000.0)
                {
                    yield return eof;
                    double now = clock.Elapsed.TotalMilliseconds;
                    int frame = Time.frameCount;
                    samples.Add((frame, previous, now, Application.isFocused));
                    if (eventFrame < 0 && mission.Phase == MissionPhase.Active)
                    {
                        eventFrame = frame;
                        eventStart = previous;
                        eventEnd = now;
                        eventDuration = now - previous;
                        cell = mission.IgnitionCell;
                        year = mission.Season.Year;
                        missionIndex = mission.MissionIndex;
                        simultaneous = mission.IgnitionCount;
                    }
                    previous = now;
                    if (eventFrame >= 0 && now >= eventEnd + window) break;
                }
                if (eventFrame < 0 || previous < eventEnd + window || eventStart - start < window) break;

                int count = 0, unfocused = 0, worstFrame = -1;
                double worst = 0.0;
                foreach (var sample in samples)
                {
                    if (sample.end < eventStart - window || sample.start > eventEnd + window) continue;
                    count++;
                    if (!sample.focused) unfocused++;
                    double duration = sample.end - sample.start;
                    if (duration > worst) { worst = duration; worstFrame = sample.frame; }
                    rows.Add(FormattableString.Invariant($"{number},{sample.frame},{sample.start - eventStart:F3},{duration:F3},{(sample.focused ? 1 : 0)}"));
                }
                summaries.Add(FormattableString.Invariant($"{number},{year},{missionIndex},{cell.x},{cell.y},{simultaneous},{eventFrame},{eventDuration:F3},{worstFrame},{worst:F3},{count},{unfocused},{eventStart:F3}"));
                withinBudget &= worst <= 50.0;
                validWindows &= unfocused == 0;
                complete++;
                if (number < incidentTarget && mission.Phase == MissionPhase.Active) FinishFireNow();
            }
            sections.Write(output);
            File.WriteAllLines(Path.Combine(output, "frames.csv"), rows);
            File.WriteAllLines(Path.Combine(output, "ignitions.csv"), summaries);
            string result = complete != incidentTarget || !validWindows ? "INVALID" : withinBudget ? "PASS" : "OVER_BUDGET";
            File.WriteAllText(Path.Combine(output, "result.txt"), $"{result} natural={complete}/{incidentTarget}");
            Application.Quit(result == "PASS" ? 0 : 1);
        }
    }
}
