using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Profiling;
using Bushfire.Game;
using Debug = UnityEngine.Debug;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private void StartIgnitionProfile()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-ignitionprofile") < 0) return;
            if (string.IsNullOrEmpty(SaveService.DirectoryOverride) ||
                shellMode != ShellMode.Playing || mission.Phase != MissionPhase.Standby || !mission.IsArmed ||
                config.RevenueTimeScaleFraction <= 0f)
            {
                Debug.LogError("[Ignition profile] Requires an armed standby check save loaded with -aircheck and the standard shadow simulation.");
                Application.Quit(2);
                return;
            }
            StartCoroutine(ProfileIgnitions());
        }

        private IEnumerator ProfileIgnitions()
        {
            const float windowSeconds = 2f;
            const double frameBudgetMs = 50.0;
            var endOfFrame = new WaitForEndOfFrame();
            var rows = new List<string> { "ignition,frame,since_ignition_ms,frame_ms" };
            var summaries = new List<string>();
            Application.runInBackground = true;
            Application.targetFrameRate = -1;
            QualitySettings.vSyncCount = 0;
            timeScaleIndex = 0;
            bool passed = true;

            for (int number = 1; number <= 2; number++)
            {
                // Release timing and native Development profiler traces use the same real Update path.
                var samples = new List<(int frame, double end, double duration)>();
                var clock = Stopwatch.StartNew();
                double previous = 0.0, ignitionAt = -1.0;
                int ignitionFrame = -1;
                bool profilerStarted = false;
                float profilerLeadMinutes = 3f * config.FireTimeScale * config.PlaybackRate / 60f;
                paused = false;
                while (clock.Elapsed.TotalSeconds < 70.0)
                {
                    yield return endOfFrame;
                    if (Debug.isDebugBuild && !profilerStarted && mission.Phase == MissionPhase.Standby &&
                        mission.MinutesUntilIgnition <= profilerLeadMinutes)
                    {
                        Profiler.logFile = Path.Combine(SaveService.Directory, $"ignition-{number}.raw");
                        Profiler.enableBinaryLog = true;
                        Profiler.enabled = true;
                        profilerStarted = true;
                    }
                    double now = clock.Elapsed.TotalMilliseconds;
                    if (ignitionFrame < 0 && mission.Phase == MissionPhase.Active)
                    {
                        ignitionAt = previous;
                        ignitionFrame = Time.frameCount;
                    }
                    samples.Add((Time.frameCount, now, now - previous));
                    previous = now;
                    if (ignitionFrame >= 0 && now - ignitionAt >= windowSeconds * 1000.0 &&
                        Time.frameCount > ignitionFrame) break;
                }

                if (profilerStarted)
                {
                    Profiler.enabled = false;
                    Profiler.enableBinaryLog = false;
                }

                double worst = 0.0, eventDuration = 0.0;
                int worstFrame = -1, count = 0;
                foreach (var sample in samples)
                {
                    double offset = sample.end - sample.duration - ignitionAt;
                    if (ignitionFrame < 0 || sample.end - ignitionAt < -windowSeconds * 1000.0 ||
                        offset > windowSeconds * 1000.0) continue;
                    count++;
                    rows.Add(FormattableString.Invariant($"{number},{sample.frame},{offset:F3},{sample.duration:F3}"));
                    if (sample.duration > worst) { worst = sample.duration; worstFrame = sample.frame; }
                    if (sample.frame == ignitionFrame) eventDuration = sample.duration;
                }
                CultureInfo invariant = CultureInfo.InvariantCulture;
                summaries.Add($"ignition {number}: event frame {ignitionFrame} = {eventDuration.ToString("F3", invariant)} ms, " +
                              $"worst frame {worstFrame} = {worst.ToString("F3", invariant)} ms, {count} frames, " +
                              $"cell {mission.IgnitionCell}, budget {frameBudgetMs.ToString(invariant)} ms");
                passed &= count > 1 && ignitionFrame >= 0 && worst <= frameBudgetMs;
                if (ignitionFrame < 0 || number == 2) break;

                // End the first incident outside both timing windows. The real settlement and calendar
                // paths run so the second ignition starts from the same state as continuous play.
                FinishFireNow();
                if (mission.Phase != MissionPhase.Standby)
                {
                    passed = false;
                    break;
                }
            }

            File.WriteAllLines(Path.Combine(SaveService.Directory, "ignition-frames.csv"), rows);
            File.WriteAllLines(Path.Combine(SaveService.Directory, "ignition-summary.txt"), summaries);
            foreach (string summary in summaries) Debug.Log("[Ignition profile] " + summary);
            Application.Quit(passed && summaries.Count == 2 ? 0 : 1);
        }
    }
}
