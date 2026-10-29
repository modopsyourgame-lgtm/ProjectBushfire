using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditorInternal;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static class PerformanceCaptureSummary
    {
        [Serializable] private sealed class Marker { public string name; public double meanMs; }
        [Serializable] private sealed class Capture { public string label, thread; public int frames, frameOffset; public double cellAlignmentErrorMs; public List<Marker> inclusiveMarkers = new(); }
        [Serializable] private sealed class Summary { public List<Capture> captures = new(); }
        [Serializable] private sealed class RecordedFrame { public int frame, scenario, view; public float cellsMs; }
        [Serializable] private sealed class RecordedFrames { public List<RecordedFrame> frames; }

        public static void Read()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-profilecaptures");
            if (index < 0) return;
            string root = args[index + 1];
            var summary = new Summary();
            ProfilerDriver.enabled = false;
            foreach (string label in new[] { "before", "after" })
            {
                // No-fire case: no worker-completion wait can displace the sampled frames.
                string path = Path.Combine(root, label, "capture-editor-" + label + "-0.data");
                if (!ProfilerDriver.LoadProfile(path, false)) throw new InvalidOperationException("Profiler 캡처 열기 실패: " + path);
                var capture = new Capture { label = label };
                var raw = new Dictionary<int, Dictionary<string, double>>();
                for (int f = ProfilerDriver.firstFrameIndex; f <= ProfilerDriver.lastFrameIndex; f++)
                {
                    using var data = ProfilerDriver.GetRawFrameDataView(f, 0);
                    if (!data.valid) continue;
                    capture.thread = data.threadName;
                    var sums = new Dictionary<string, double>();
                    for (int sample = 0; sample < data.sampleCount; sample++)
                    {
                        string name = data.GetSampleName(sample);
                        sums.TryGetValue(name, out double total);
                        sums[name] = total + data.GetSampleTimeMs(sample);
                    }
                    raw.Add(f, sums);
                }
                var recorded = JsonUtility.FromJson<RecordedFrames>(File.ReadAllText(Path.Combine(root, label, "editor-" + label + ".json"))).frames.Where(f => f.scenario == 0 && f.view == 2).ToArray();
                // Profiler transport and coroutine recorders have a small frame offset.
                // Align using the independently recorded Cells marker, never wall-clock guesses.
                double best = double.MaxValue;
                int center = raw.Keys.Max() - recorded.Max(f => f.frame); // loading rebases the saved history
                for (int offset = center - 8; offset <= center + 8; offset++)
                {
                    int count = 0; double error = 0;
                    foreach (var frame in recorded)
                        if (raw.TryGetValue(frame.frame + offset, out var markers) && markers.TryGetValue("Bushfire.Render.Cells", out double cells))
                        { count++; error += Math.Abs(cells - frame.cellsMs); }
                    if (count >= 80 && error / count < best) { best = error / count; capture.frameOffset = offset; }
                }
                if (best > .01) throw new InvalidOperationException("Profiler와 측정 프레임의 정렬을 검증하지 못했습니다: " + best);
                var totals = new Dictionary<string, double>();
                foreach (var frame in recorded)
                    if (raw.TryGetValue(frame.frame + capture.frameOffset, out var markers))
                    {
                        capture.frames++;
                        foreach (var marker in markers) { totals.TryGetValue(marker.Key, out double total); totals[marker.Key] = total + marker.Value; }
                    }
                capture.cellAlignmentErrorMs = best;
                capture.inclusiveMarkers = totals.OrderByDescending(p => p.Value).Take(30).Select(p => new Marker { name = p.Key, meanMs = p.Value / capture.frames }).ToList();
                summary.captures.Add(capture);
                Debug.Log("[Profiler 원시 CPU] " + label + " " + capture.thread + " " + capture.frames + "프레임 · " +
                    string.Join(" / ", capture.inclusiveMarkers.Take(12).Select(m => m.name + "=" + m.meanMs.ToString("F2") + "ms")));
            }
            File.WriteAllText(Path.Combine(root, "native-capture-summary.json"), JsonUtility.ToJson(summary, true));
            ProfilerDriver.ClearAllFrames();
        }
    }
}
