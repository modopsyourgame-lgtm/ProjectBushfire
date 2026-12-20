using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using System.IO;
using System.Linq;
using System.Threading;
using Bushfire.Game;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        // Black-box: the same probe can run against the previous release without the recorder.
        // The opt-out is exercised through the serialized settings that drive the real toggle.
        private IEnumerator VerifyLongFrameLog(Action<bool, string> check)
        {
            string settingsPath = UserSettings.SettingsPath;
            string original = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null;
            string directory = Path.Combine(Application.persistentDataPath, "Diagnostics", "LongFrames");
            int processId;
            using (var process = Process.GetCurrentProcess()) processId = process.Id;
            var started = DateTime.UtcNow;
            Directory.CreateDirectory(SaveService.Directory);
            try
            {
                File.WriteAllText(settingsPath, "{\"version\":1,\"defaultTimeScaleIndex\":0}");
                UserSettings.Load();
                yield return null;
                // Bound the live reference graph (~8 MiB on Windows x64). Prepare and settle
                // allocations before the three adjacent control/collection/control frames.
                var roots = new object[256][];
                for (int i = 0; i < roots.Length; i++) roots[i] = new object[4096];
                // 배경 풀 미리 만들기(2026-12-20 성능 작업)가 끝날 때까지 — 그 할당이 앞뒤 제어 프레임에 GC를 부르면 귀속 검사가 아니라 배경 일을 재게 된다.
                float settleUntil = Time.realtimeSinceStartup + 30f;
                while (gridRenderer != null && gridRenderer.Grass.BackgroundBusy && Time.realtimeSinceStartup < settleUntil) yield return null;
                GC.Collect();
                yield return null;
                yield return null;
                int enabledFrame = Time.frameCount;
                Thread.Sleep(155);
                yield return null;
                int gcFrame = Time.frameCount;
                long gcStart = Stopwatch.GetTimestamp();
                GC.Collect();
                double explicitGcMs = (Stopwatch.GetTimestamp() - gcStart) * 1000.0 / Stopwatch.Frequency;
                GC.KeepAlive(roots);
                Thread.Sleep(155);
                yield return null;
                int afterGcFrame = Time.frameCount;
                Thread.Sleep(155);
                yield return null;

                JsonUtility.FromJsonOverwrite("{\"disableLongFrameRecording\":true}", UserSettings.Current);
                check(UserSettings.Save(), "기록 끄기 설정 저장");
                UserSettings.Load();
                yield return null;
                int disabledFrame = Time.frameCount;
                Thread.Sleep(155);
                yield return null;

                JsonUtility.FromJsonOverwrite("{\"disableLongFrameRecording\":false}", UserSettings.Current);
                check(UserSettings.Save(), "기록 켜기 설정 저장");
                UserSettings.Load();
                yield return null;
                int reenabledFrame = Time.frameCount;
                Thread.Sleep(155);
                yield return null;

                float until = Time.realtimeSinceStartup + 4f;
                string[] lines = Array.Empty<string>();
                string path = null;
                while (Time.realtimeSinceStartup < until)
                {
                    if (Directory.Exists(directory))
                        path = Directory.GetFiles(directory, $"long-frames-*-{processId}.log")
                            .Where(f => File.GetLastWriteTimeUtc(f) >= started)
                            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                    if (path != null)
                    {
                        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var file = new StreamReader(stream);
                        lines = file.ReadToEnd().Split('\n');
                        if (SlowFrameLine(lines, reenabledFrame) != null) break;
                    }
                    yield return null;
                }
                string line = SlowFrameLine(lines, enabledFrame);
                check(line != null, $"옛 설정에 기록 옵션이 없어도 실제 155ms 정지 프레임 {enabledFrame}을 기록 ({path ?? "로그 없음"})");
                check(line != null && line.Contains(" ticks=") && line.Contains(" IgnitionMs=") &&
                      line.Contains(" FireEffectsMs=") && line.Contains(" gcCountGen0="),
                      "같은 프레임 한 줄에 시뮬·발화·화재 표현·GC 횟수");
                check(SlowFrameLine(lines, reenabledFrame) != null, $"기록 재개 뒤 실제 정지 프레임 {reenabledFrame} 기록");
                check(SlowFrameLine(lines, disabledFrame) == null, $"끄기로 저장·로드한 동안 정지 프레임 {disabledFrame} 기록 없음");
                VerifyGcAttribution(check, lines, enabledFrame, gcFrame, afterGcFrame, explicitGcMs);
                LogAvailableGcTimers();
            }
            finally
            {
                if (original != null) File.WriteAllText(settingsPath, original);
                else File.Delete(settingsPath);
                UserSettings.Load();
            }
        }

        private static string GcField(string line, string name)
        {
            if (line == null) return "";
            foreach (string token in line.Split(' '))
                if (token.StartsWith(name + "=", StringComparison.Ordinal)) return token.Substring(name.Length + 1);
            return "";
        }

        private static void VerifyGcAttribution(Action<bool, string> check, string[] lines, int before,
                                                int collected, int after, double stopwatchMs)
        {
            string left = SlowFrameLine(lines, before), middle = SlowFrameLine(lines, collected), right = SlowFrameLine(lines, after);
            bool adjacent = before + 1 == collected && collected + 1 == after;
            bool observed = long.TryParse(GcField(left, "gcMarkerNs"), out long prevNs)
                & long.TryParse(GcField(middle, "gcMarkerNs"), out long eventNs)
                & long.TryParse(GcField(right, "gcMarkerNs"), out long nextNs);
            bool forced = int.TryParse(GcField(middle, "gcCountGen0"), out int collections) && collections > 0;
            bool perFrame = observed && eventNs > 0 && prevNs <= 0 && nextNs <= 0;
            string reported = GcField(middle, "gcMs");
            // Sum of completed marker durations should fit the synchronous call, allowing
            // for the two clocks' rounding/marker boundaries. A different frame is untrusted.
            bool matches = double.TryParse(reported, NumberStyles.Float, CultureInfo.InvariantCulture, out double gcMs)
                && Math.Abs(gcMs - eventNs / 1000000.0) <= 0.00051
                && Math.Abs(gcMs - stopwatchMs) <= Math.Max(1.0, stopwatchMs * 0.25);
            bool unavailable = new[] { left, middle, right }.All(line => GcField(line, "gcMs") == "unavailable");
            string status = perFrame && matches ? "attributed" : "unavailable";
            UnityEngine.Debug.Log(FormattableString.Invariant($"[GC frame attribution] {status} frames={before}/{collected}/{after} ns={prevNs}/{eventNs}/{nextNs} gen0={collections} explicitStopwatchMs={stopwatchMs:F3} logGcMs={reported}"));
            check(adjacent && observed && forced && (perFrame ? matches : unavailable),
                "강제 GC 155ms 프레임과 앞뒤 제어 프레임의 GC 시간 귀속 또는 미지원 표시");
        }

        private static void LogAvailableGcTimers()
        {
            var available = new List<ProfilerRecorderHandle>();
            var timers = new List<string>();
            ProfilerRecorderHandle.GetAvailable(available);
            foreach (var handle in available)
            {
                var metric = ProfilerRecorderHandle.GetDescription(handle);
                string name = metric.Name;
                if (metric.UnitType != ProfilerMarkerDataUnit.TimeNanoseconds || name != "GC.Collect") continue;
                timers.Add(name);
            }
            UnityEngine.Debug.Log($"[GC timer inventory] development={UnityEngine.Debug.isDebugBuild} " +
                $"available={available.Count} timeNs={timers.Count} names=[{string.Join(", ", timers)}]");
        }

        private static string SlowFrameLine(string[] lines, int frame)
        {
            string frameField = $" frame={frame} wallMs=";
            foreach (string line in lines)
            {
                int at = line.IndexOf(frameField, StringComparison.Ordinal);
                if (at < 0) continue;
                int start = at + frameField.Length;
                int end = line.IndexOf(' ', start);
                if (end > start && double.TryParse(line.Substring(start, end - start), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out double duration) && duration >= 140.0)
                    return line;
            }
            return null;
        }
    }
}
