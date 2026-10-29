using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private string performanceLabel, performanceOut;
        private bool performanceRunning;
        private const int PerformanceSeed = Bushfire.Diagnostics.PerformanceFixture.Seed;
        private static bool PerformanceHasFocus
        {
            get
            {
#if UNITY_EDITOR
                return UnityEditorInternal.InternalEditorUtility.isApplicationActive;
#else
                return Application.isFocused;
#endif
            }
        }

        private void PerformancePrepare()
        {
            performanceLabel = CommandLineValue("-m1profile");
            if (performanceLabel == null) return;
            performanceOut = CommandLineValue("-m1profileout");
            if (string.IsNullOrEmpty(performanceOut) || string.IsNullOrEmpty(SaveService.DirectoryOverride))
                throw new InvalidOperationException("성능 검사는 -m1profileout 및 격리된 -m1savedir가 필요합니다.");
            Directory.CreateDirectory(performanceOut);
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            if (!Application.isEditor) Screen.SetResolution(1920, 1080, false);
        }

        private void PerformanceStart()
        {
            if (performanceLabel == null) return;
            performanceRunning = true;
            StartCoroutine(PerformanceRoutine());
        }

        [Serializable] private sealed class PerformanceResult
        {
            public string label, environment, unity, cpu, gpu, description;
            public int width, height, seed, warmFrames = 20, samplesPerView = 90;
            public string[] availableCounters;
            public List<PerformanceFrame> frames = new(1200);
        }

        [Serializable] private struct PerformanceFrame
        {
            public bool focused;
            public int scenario, view, frame, burning, trees;
            public float wallMs, simSeconds, gridMs, gridWorkerMs, unitsMs, cellsMs, meshesMs, treesMs, overlaysMs, uiMs;
            public long gcBytes;
            public float gcMs, mainMs, renderThreadMs;
        }

        private IEnumerator PerformanceRoutine()
        {
            yield return null; yield return null;
            autoSaver.Enabled = false;
            startScreenOpen = false;
            shellMode = ShellMode.Playing;
            paused = true;
            string environment = Application.isEditor ? "editor" : "development";
            string prefix = Path.Combine(performanceOut, environment + "-" + performanceLabel);
            // The host has a real Profiler target and records a capture per scenario.
            float deadline = Time.realtimeSinceStartup + 120f;
            if (!Application.isEditor)
            {
                while (!File.Exists(Path.Combine(performanceOut, "connected-" + performanceLabel)) && Time.realtimeSinceStartup < deadline)
                    yield return null;
                if (!File.Exists(Path.Combine(performanceOut, "connected-" + performanceLabel)))
                {
                    Debug.LogError("프로파일러 연결 확인 시간 초과");
                    Application.Quit(2); yield break;
                }
            }

            var result = new PerformanceResult
            {
                label = performanceLabel, environment = environment, unity = Application.unityVersion,
                cpu = SystemInfo.processorType, gpu = SystemInfo.graphicsDeviceName,
                width = Screen.width, height = Screen.height, seed = PerformanceSeed,
                description = "Real Update accumulator, 1x/8x; seeded original map; starter roster; 3 fixed views at 48 cells; warm20 + sample90 per view; large-fire stress fixture uses native forest ignition values, one lineage. No balance outcomes measured."
            };
            var names = new[] {"Bushfire.Grid.Tick", "Bushfire.Units.Tick", "Bushfire.Render.Cells", "Bushfire.Render.Meshes", "Bushfire.Render.Trees", "Bushfire.Render.Overlays", "Bushfire.UI.IMGUI"};
            var recorders = new ProfilerRecorder[names.Length];
            var options = ProfilerRecorderOptions.Default | ProfilerRecorderOptions.CollectOnlyOnCurrentThread;
            for (int i = 0; i < names.Length; i++) recorders[i] = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, names[i], 1, options);
            var allGrid = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "Bushfire.Grid.Worker.Tick", 1);
            var gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
            var gcTime = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "GC.Collect", 1);
            var main = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 1);
            var render = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Render Thread", 1);
            var available=new List<string>();
            for(int i=0;i<recorders.Length;i++) if(recorders[i].Valid) available.Add(names[i]);
            if(gc.Valid) available.Add("GC Allocated In Frame");
            if(gcTime.Valid) available.Add("GC.Collect");
            if(main.Valid) available.Add("Main Thread");
            if(render.Valid) available.Add("Render Thread");
            if(allGrid.Valid) available.Add("Bushfire.Grid.Worker.Tick");
            result.availableCounters=available.ToArray();
            var views = new[] {new Vector2(100,100),new Vector2(65,130),new Vector2(140,70)};
            try
            {
                for (int scenario = 0; scenario < 4; scenario++)
                {
                    bool fire = (scenario & 1) != 0;
                        paused = true;
                        object shadowCache=typeof(NeglectShadow).GetField("cache",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
                        shadowCache.GetType().GetMethod("Clear").Invoke(shadowCache,null);
                        session.NewGame(PerformanceSeed);
                        SyncRenderAfterRebuild();
                        if (fire)
                        {
                            for (int t = 0; t < 10000 && mission.Phase != MissionPhase.Active; t++) session.Advance(config.TickInterval);
                            if (mission.Phase != MissionPhase.Active) throw new InvalidOperationException("성능 화재 준비 실패");
                            Bushfire.Diagnostics.PerformanceFixture.MakeLargeFire(grid, config);
                        }
                        else
                        {
                            CalendarState cal = session.Capture().calendar;
                            cal.armed = false;
                            mission.ImportCheckpoint(cal);
                        }
                        timeScaleIndex = scenario < 2 ? 0 : timeScaleOptions.Length - 1;
                    for (int view = 0; view < views.Length; view++)
                    {
                        ((ITreeBenchHost)this).ApplyView(views[view], config.ZoomLevelAt(48f));
                        accumulator = 0f;
                        while(!PerformanceHasFocus) { paused=true; yield return null; }
                        paused = false;
                        for (int w = 0; w < result.warmFrames; w++) yield return null;
                        float previousSim = grid.SimClock;
                        for (int s = 0; s < result.samplesPerView; s++)
                        {
                            yield return null;
                            if(!PerformanceHasFocus)
                            {
                                paused=true;
                                while(!PerformanceHasFocus) yield return null;
                                paused=false; accumulator=0f;
                                for(int w=0;w<result.warmFrames;w++) yield return null;
                                previousSim=grid.SimClock;
                                s--; continue;
                            }
                            float simNow = grid.SimClock;
                            result.frames.Add(new PerformanceFrame
                            {
                                scenario=scenario, view=view, frame=Time.frameCount, focused=PerformanceHasFocus,
                                burning=grid.BurningCount, trees=gridRenderer.Trees.DrawnTrees,
                                wallMs=Time.unscaledDeltaTime*1000f, simSeconds=simNow-previousSim,
                                gridMs=recorders[0].LastValue*1e-6f,
                                gridWorkerMs=allGrid.LastValue*1e-6f,
                                unitsMs=recorders[1].LastValue*1e-6f, cellsMs=recorders[2].LastValue*1e-6f,
                                meshesMs=recorders[3].LastValue*1e-6f, treesMs=recorders[4].LastValue*1e-6f,
                                overlaysMs=recorders[5].LastValue*1e-6f, uiMs=recorders[6].LastValue*1e-6f,
                                gcBytes=gc.LastValue, gcMs=gcTime.LastValue*1e-6f,
                                mainMs=main.LastValue*1e-6f, renderThreadMs=render.LastValue*1e-6f
                            });
                            previousSim=simNow;
                        }
                    }
                    paused=true;
                    File.WriteAllText(prefix+".json",JsonUtility.ToJson(result,true));
                    string request = Path.Combine(performanceOut, "capture-"+environment+"-"+performanceLabel+"-"+scenario);
                    File.WriteAllText(request,"ready");
                    deadline=Time.realtimeSinceStartup+60f;
                    while(!File.Exists(request+".ack") && Time.realtimeSinceStartup<deadline) yield return null;
                    if(!File.Exists(request+".ack")) throw new InvalidOperationException("프로파일러 캡처 확인 시간 초과");
                    // Capture first so waiting frames cannot displace measured samples.
                    // Do not overlap unrelated rounds' workers when changing fixtures.
                    var shadow=(NeglectShadow)typeof(Mission).GetField("revenueShadow",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(mission);
                    while(shadow!=null && !shadow.IsDone) yield return null;
                }
            }
            finally
            {
                foreach(var recorder in recorders) recorder.Dispose();
                allGrid.Dispose(); gc.Dispose(); gcTime.Dispose(); main.Dispose(); render.Dispose();
            }
            File.WriteAllText(prefix+".done","0");
            Debug.Log("[성능] 완료 " + prefix);
            performanceRunning=false;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying=false;
#else
            Application.Quit(0);
#endif
        }

    }
}
