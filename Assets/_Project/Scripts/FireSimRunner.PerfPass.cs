using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using Unity.Profiling;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 성능 작업(2026-12-20 · 브랜치 claude/perf-pass)의 측정 — 그림을 바꾸지 않고 같은 그림을 더 싸게 그리는지 재는 자체 검사 셋.
    /// <list type="bullet">
    /// <item><c>city-perf-zoom</c> — 가장 멀리 본 상태에서 0.5초 안에 가장 가까이 확대(도심 · 주택가 · 숲 가장자리 × 5회). 확대 중 프레임 시간 전부 · 튀는 프레임의 구역 내역.</item>
    /// <item><c>city-perf-steady</c> — 평상시 세 자리(OSM 도심 가장 붐비는 곳 + 건물 불 8 + 소방차 6 · 큰 산불 ⑥ · 숲 가장자리 12칸) 1배속 중앙 · 8배속 P95 · 구역 평균 · CPU/GPU.</item>
    /// <item><c>city-perf-shots</c> — 고정 카메라 6자리(도심 · 주택가 · 공업 · 교외 · 숲 가장자리 · 큰 불) 캡처. 시드 고정(-ignitionseed) · 일시정지 상태로 찍는다.</item>
    /// </list>
    /// 모든 프레임은 결과 폴더의 CSV(perf-*.csv)에도 남긴다 — 전/후 빌드를 번갈아 돌려 대 본다.
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>「-ignitionseed N」 — 새 게임의 발화 시드를 고정한다(전/후 캡처 비교용). 없으면 평소대로 Play마다 무작위.</summary>
        private static int? CommandLineIgnitionSeed =>
            int.TryParse(CommandLineValue("-ignitionseed"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seed) && seed > 0 ? seed : null;

        private struct PerfFrame
        {
            public string Tag;
            public float Zoom, Wall, CpuMain, CpuRender, Gpu;
            public int Gc, GrassBuilt;
            public float GcMs, GrassCompute, GrassMaterialize;
            public long Alloc;
            public float[] Sections;
        }

        /// <summary>프레임마다 기록기(LongFrameRecorder)의 구역 시간 + FrameTimingManager(CPU 메인 · 렌더 스레드 · GPU) + 할당 바이트를 모은다.</summary>
        private sealed class PerfCapture : IDisposable
        {
            public readonly List<PerfFrame> Frames = new();
            public string Tag;
            public float Zoom;
            public bool On;
            private ProfilerRecorder alloc;
            private readonly FrameTiming[] timing = new FrameTiming[1];
            private readonly GrassField grass;

            public PerfCapture(GrassField grass = null)
            {
                this.grass = grass;
                LongFrameRecorder.FrameCompleted += OnFrame;
                alloc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            }

            private void OnFrame(LongFrameSample sample)
            {
                FrameTimingManager.CaptureFrameTimings();
                if (!On) return;
                uint got = FrameTimingManager.GetLatestTimings(1, timing);
                var sections = new float[LongFrameRecorder.SectionNames.Length];
                for (int i = 0; i < sections.Length; i++) sections[i] = (float)sample.MillisecondsFor((LongFrameSection)i);
                Frames.Add(new PerfFrame
                {
                    Tag = Tag, Zoom = Zoom, Wall = (float)sample.Milliseconds, Gc = sample.GcCollections, GrassBuilt = grass?.BuiltChunksLastFrame ?? 0,
                    GcMs = double.IsNaN(sample.GcMilliseconds) ? 0f : (float)sample.GcMilliseconds,
                    GrassCompute = grass != null && grass.BuiltChunksLastFrame > 0 ? grass.ComputeMsLastFrame : 0f,
                    GrassMaterialize = grass != null && grass.BuiltChunksLastFrame > 0 ? grass.MaterializeMsLastFrame : 0f,
                    Alloc = alloc.Valid ? alloc.LastValue : -1,
                    CpuMain = got > 0 ? (float)timing[0].cpuMainThreadFrameTime : -1f,
                    CpuRender = got > 0 ? (float)timing[0].cpuRenderThreadFrameTime : -1f,
                    Gpu = got > 0 ? (float)timing[0].gpuFrameTime : -1f,
                    Sections = sections,
                });
            }

            public void Dispose()
            {
                LongFrameRecorder.FrameCompleted -= OnFrame;
                if (alloc.Valid) alloc.Dispose();
            }

            public void WriteCsv(string path)
            {
                var csv = new StringBuilder("tag,zoom,wall,cpuMain,cpuRender,gpu,gc,gcMs,alloc,grassBuilt,grassCompute,grassMaterialize," + string.Join(",", LongFrameRecorder.SectionNames) + "\n");
                var c = CultureInfo.InvariantCulture;
                foreach (PerfFrame f in Frames)
                {
                    csv.Append(f.Tag).Append(',').Append(f.Zoom.ToString("F2", c)).Append(',').Append(f.Wall.ToString("F3", c)).Append(',')
                       .Append(f.CpuMain.ToString("F3", c)).Append(',').Append(f.CpuRender.ToString("F3", c)).Append(',').Append(f.Gpu.ToString("F3", c)).Append(',')
                       .Append(f.Gc).Append(',').Append(f.GcMs.ToString("F2", c)).Append(',').Append(f.Alloc).Append(',').Append(f.GrassBuilt)
                       .Append(',').Append(f.GrassCompute.ToString("F2", c)).Append(',').Append(f.GrassMaterialize.ToString("F2", c));
                    foreach (float s in f.Sections) csv.Append(',').Append(s.ToString("F3", c));
                    csv.Append('\n');
                }
                File.WriteAllText(path, csv.ToString());
            }
        }

        private static float Percentile(List<float> sorted, float p) =>
            sorted.Count == 0 ? 0f : sorted[Mathf.Clamp(Mathf.CeilToInt(sorted.Count * p) - 1, 0, sorted.Count - 1)];

        private static string TopSections(PerfFrame f, int count) =>
            string.Join(" · ", f.Sections.Select((ms, i) => (ms, i))
                // 겉 구역(GridRender · Hud · Simulation)은 안쪽 구역을 품는다 — 안쪽부터 보이게 겉 구역은 뒤로 미룬다.
                .OrderByDescending(t => t.i is (int)LongFrameSection.GridRender or (int)LongFrameSection.Hud or (int)LongFrameSection.Simulation ? t.ms * .001f : t.ms)
                .Take(count).Where(t => t.ms >= .05f).Select(t => $"{LongFrameRecorder.SectionNames[t.i]} {t.ms:F1}"));

        private static string Describe(PerfFrame f) =>
            $"{f.Wall:F1}ms(확대 {f.Zoom:F0}칸 · CPU 메인 {f.CpuMain:F1} · 렌더 스레드 {f.CpuRender:F1} · GPU {f.Gpu:F1} · GC {f.Gc}회 {f.GcMs:F1}ms · 할당 {f.Alloc / 1024f:F0}KB · 새 풀 묶음 {f.GrassBuilt} 계산 {f.GrassCompute:F1} 만들기 {f.GrassMaterialize:F1}) {TopSections(f, 5)}";

        /// <summary>장면 하나의 프레임 시간 요약 — 중앙 · P95 · 최대 · 구역 평균 상위 · CPU/GPU 중앙.</summary>
        private static (float median, float p95, float max) Summarize(List<PerfFrame> frames, string label, Action<bool, string> check)
        {
            if (frames.Count == 0) { check(false, $"[성능] {label}: 기록된 프레임 없음(긴 프레임 기록기가 꺼졌거나 죽었다)"); return default; }
            var wall = frames.Select(f => f.Wall).OrderBy(v => v).ToList();
            float Med(Func<PerfFrame, float> pick) { var v = frames.Select(pick).Where(x => x >= 0f).OrderBy(x => x).ToList(); return v.Count == 0 ? -1f : v[v.Count / 2]; }
            int n = LongFrameRecorder.SectionNames.Length;
            var mean = new float[n];
            foreach (PerfFrame f in frames) for (int i = 0; i < n; i++) mean[i] += f.Sections[i] / frames.Count;
            string top = string.Join(" · ", mean.Select((ms, i) => (ms, i)).Where(t => t.i != (int)LongFrameSection.GridRender && t.i != (int)LongFrameSection.Hud)
                .OrderByDescending(t => t.ms).Take(8).Select(t => $"{LongFrameRecorder.SectionNames[t.i]} {t.ms:F2}"));
            (float median, float p95, float max) r = (Percentile(wall, .5f), Percentile(wall, .95f), wall.Count > 0 ? wall[^1] : 0f);
            check(true, $"[성능] {label}: 중앙 {r.median:F1}ms · P95 {r.p95:F1}ms · 최대 {r.max:F1}ms · 프레임 {frames.Count} · CPU 메인 중앙 {Med(f => f.CpuMain):F1} · " +
                        $"렌더 스레드 {Med(f => f.CpuRender):F1} · GPU {Med(f => f.Gpu):F1} · 할당 평균 {frames.Average(f => (double)Math.Max(0, f.Alloc)) / 1024:F0}KB/프레임 · " +
                        $"렌더러 {mean[(int)LongFrameSection.GridRender]:F2} · HUD {mean[(int)LongFrameSection.Hud]:F2} · 구역 평균 {top}");
            return r;
        }

        private IEnumerator CaptureFrames(PerfCapture capture, string tag, int frames)
        {
            int vsync = QualitySettings.vSyncCount, target = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            yield return null;
            capture.Tag = tag;
            capture.Zoom = zoomVisibleCells;
            capture.On = true;
            int start = capture.Frames.Count;
            while (capture.Frames.Count - start < frames) yield return null;
            capture.On = false;
            QualitySettings.vSyncCount = vsync;
            Application.targetFrameRate = target;
        }

        /// <summary>새 게임 + 측정 공통 준비(보통 품질 · 팁 끔 · 무작위 불 끔).</summary>
        private void PerfNewGame()
        {
            ignoreCursorOcclusion = true;
            UserSettings.Current.graphicsQuality = 1;
            StartNewGame();
            SetSituationTipsDisabled(true);
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
        }

        /// <summary>
        /// 실행기 12-PerfPass-All(2026-12-20) — OSM 도시 · 여름 연차 4 · 소방차 6대 · 큰 산불 하나 + 건물 불 넷(고층 하나 · 주택 셋) · 카메라는 도심 위 가장 멀리.
        /// 사람이 「한 번에 확 확대」 · 「그림이 전과 같은지」 · 「느려지는 곳」을 본다.
        /// </summary>
        private void PreparePerfPassAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            if (session.City?.Bounds == null) throw new InvalidOperationException("도시 생성기 v4 이상(OSM) 지도가 아닙니다.");
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(900000f);
            ShopItem truckItem = shopCatalog.Find(UpgradeKind.ExtraTruck) ?? throw new InvalidOperationException("소방차 증차 상품이 없습니다.");
            for (int guard = 0; guard < 8 && profile.TruckCountFor(config) < 6; guard++)
                if (!BuyItem(truckItem)) break;
            if (profile.TruckCountFor(config) < 6) throw new InvalidOperationException("소방차를 6대까지 사지 못했습니다.");
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();
            PrepareFireLookAll();   // 헬기 · 큰 산불 · 건물 불 셋(고층 85 · 주택 14 · 50)
            Building tower = fires.All.First(b => b.IsBurning && b.Height == BuildingHeight.High);
            Building fourth = fires.All.Where(b => b.CanIgnite && !b.IsBurning && b.Height == BuildingHeight.Low &&
                    Vector2.Distance(b.Center, tower.Center) is > 6f and < 22f).OrderBy(b => Vector2.Distance(b.Center, tower.Center)).FirstOrDefault()
                ?? throw new InvalidOperationException("넷째 불을 놓을 건물이 없습니다.");
            fires.IgniteForTest(fourth);
            fires.SetIntensityForTest(fourth, 50f);
            zoomVisibleCells = config.ZoomMaxCellsVisible;
            CenterCameraOn(Vector2Int.FloorToInt(OsmBusiestDowntownSpot(out _)));
        }

        /// <summary>
        /// ① 빠른 확대 끊김 — 로딩이 끝난 뒤 가장 멀리(220칸) 본 상태에서 0.5초 동안 로그 눈금으로 가장 가까이(6칸)까지 확대하고 1초 머문다.
        /// 도심 · 주택가 · 숲 가장자리 세 곳 × 5회. 첫 회(처음 보는 가까운 그림)와 2~5회를 갈라 보고한다. 합격: 33ms 넘는 프레임 0 · 최대 25ms 이하.
        /// </summary>
        private IEnumerator VerifyPerfZoom(Action<bool, string> check)
        {
            PerfNewGame();
            float far = config.ZoomMaxCellsVisible, near = config.ZoomMinCellsVisible;
            zoomVisibleCells = far;   // 첫 그림부터 가장 멀리 — 가까운 그림은 확대해야 처음 보인다(실행기와 같다)
            paused = false;
            timeScaleIndex = 0;
            CityLayout city = session.City;
            Vector2 downtown = OsmBusiestDowntownSpot(out _);
            Vector2 residential = OsmTileCenters(city.Bounds.Value)[1];
            FindForestEdge(city, out Vector2Int forest);
            CenterCameraOn(Vector2Int.FloorToInt(downtown));
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            yield return new WaitForSecondsRealtime(3f);

            GrassField.ProfilePhases = true;
            using var capture = new PerfCapture(gridRenderer.Grass);
            var spots = new[] { ("도심", downtown), ("주택가", residential), ("숲 가장자리", (Vector2)forest) };
            int over33 = 0;
            float worst = 0f;
            var firstRuns = new List<PerfFrame>();
            var laterRuns = new List<PerfFrame>();
            int vsync = QualitySettings.vSyncCount, target = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            foreach (var (name, spot) in spots)
                for (int rep = 1; rep <= 5; rep++)
                {
                    zoomVisibleCells = far;
                    CenterCameraOn(Vector2Int.FloorToInt(spot));
                    yield return new WaitForSecondsRealtime(2.5f);
                    int start = capture.Frames.Count;
                    capture.Tag = $"{name}#{rep}";
                    capture.On = true;
                    float begin = Time.realtimeSinceStartup;
                    while (true)
                    {
                        float t = Mathf.Clamp01((Time.realtimeSinceStartup - begin) / .5f);
                        zoomVisibleCells = Mathf.Exp(Mathf.Lerp(Mathf.Log(far), Mathf.Log(near), t));
                        capture.Zoom = zoomVisibleCells;
                        CenterCameraOn(Vector2Int.FloorToInt(spot));
                        if (Time.realtimeSinceStartup - begin > 1.5f) break;   // 0.5초 확대 + 1초 머무름
                        yield return null;
                    }
                    yield return null;
                    capture.On = false;
                    var run = capture.Frames.Skip(start).ToList();
                    // 첫 기록 프레임은 확대 직전 프레임(대기 2.5초의 끝)이다 — 확대 시작 뒤부터 센다.
                    if (run.Count > 1) run.RemoveAt(0);
                    var sorted = run.OrderByDescending(f => f.Wall).ToList();
                    int bad = run.Count(f => f.Wall > 33f);
                    over33 += bad;
                    worst = Mathf.Max(worst, sorted.Count > 0 ? sorted[0].Wall : 0f);
                    (rep == 1 ? firstRuns : laterRuns).AddRange(run);
                    check(true, $"[확대] {name} {rep}회: 프레임 {run.Count} · 최대 {(sorted.Count > 0 ? sorted[0].Wall : 0f):F1}ms · 33ms 넘음 {bad} · 25ms 넘음 {run.Count(f => f.Wall > 25f)} · " +
                                $"중앙 {run.Select(f => f.Wall).OrderBy(v => v).ElementAtOrDefault(run.Count / 2):F1}ms");
                    foreach (PerfFrame f in sorted.Take(3)) check(true, $"    튐 {Describe(f)}");
                }
            QualitySettings.vSyncCount = vsync;
            Application.targetFrameRate = target;
            capture.WriteCsv(Path.Combine(SaveService.Directory, "city-perf-zoom.csv"));
            GrassField.ProfilePhases = false;
            double TickMs(long t) => t * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            check(true, $"[풀 묶음] 만든 수 {gridRenderer.Grass.BuiltChunksTotal} · 단계 합(여러 스레드) 판정 거르개 {TickMs(GrassField.PhaseContextTicks):F0}ms · 포기 자리 {TickMs(GrassField.PhasePointTicks):F0}ms(그중 심기 판정 {TickMs(GrassField.PhasePlantTicks):F0}ms) · 덤불 {TickMs(GrassField.PhaseClumpTicks):F0}ms · 판정별 광장 {TickMs(GrassField.PredPlaza):F0} · 주차장·진입로 {TickMs(GrassField.PredRamps):F0} · 보행로 {TickMs(GrassField.PredWalk):F0} · 도로 거리 {TickMs(GrassField.PredRoad):F0} · 묶음 밖 점 {TickMs(GrassField.PredOutside):F0}ms");
            Summarize(firstRuns, "확대 첫 회(세 곳)", check);
            Summarize(laterRuns, "확대 2~5회(세 곳)", check);
            check(over33 == 0, $"확대 중 33ms 넘는 프레임 {over33}개(목표 0 · 3곳 × 5회)");
            check(worst <= 25f, $"확대 중 최대 프레임 {worst:F1}ms(목표 ≤ 25ms)");

            // 참고(판정 아님) — 가장 나쁜 경우: 처음 가 보는 자리로 옮기자마자(미리 만들 틈 없이) 확대. 미리 만들기가 못 따라올 때 튐이 얼마나 남나.
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
                RectInt bounds = city.Bounds.Value;
                var fresh = new (string, Vector2)[]
                {
                    ("공업", OsmTileCenters(bounds)[2]), ("교외", OsmTileCenters(bounds)[3]),
                    ("지도 구석", new Vector2(bounds.xMin + bounds.width * .15f, bounds.yMax - bounds.height * .15f)),
                };
                var immediate = new List<PerfFrame>();
                foreach (var (name, spot) in fresh)
                {
                    zoomVisibleCells = far;
                    CenterCameraOn(Vector2Int.FloorToInt(spot));
                    yield return null;
                    int start = capture.Frames.Count;
                    capture.Tag = $"즉시:{name}";
                    capture.On = true;
                    float begin = Time.realtimeSinceStartup;
                    while (Time.realtimeSinceStartup - begin <= 1.5f)
                    {
                        float t = Mathf.Clamp01((Time.realtimeSinceStartup - begin) / .5f);
                        zoomVisibleCells = Mathf.Exp(Mathf.Lerp(Mathf.Log(far), Mathf.Log(near), t));
                        capture.Zoom = zoomVisibleCells;
                        CenterCameraOn(Vector2Int.FloorToInt(spot));
                        yield return null;
                    }
                    capture.On = false;
                    var run = capture.Frames.Skip(start).ToList();
                    if (run.Count > 1) run.RemoveAt(0);
                    immediate.AddRange(run);
                    var top = run.OrderByDescending(f => f.Wall).ToList();
                    check(true, $"[즉시 확대 · 참고] {name}: 프레임 {run.Count} · 최대 {(top.Count > 0 ? top[0].Wall : 0f):F1}ms · 33ms 넘음 {run.Count(f => f.Wall > 33f)} · 25ms 넘음 {run.Count(f => f.Wall > 25f)}");
                    foreach (PerfFrame f in top.Take(2)) check(true, $"    튐 {Describe(f)}");
                }
                QualitySettings.vSyncCount = vsync;
                Application.targetFrameRate = target;
                capture.WriteCsv(Path.Combine(SaveService.Directory, "city-perf-zoom.csv"));
            }

            // 그림이 같은가 — 풀 판정 거르개 = 원래 판정(점마다) · 지금 만드는 법 = 이 작업 전 만드는 법(묶음마다 행렬 비트까지 · 한 스레드 / 여러 코어).
            {
                var keys = new List<Vector2Int>();
                for (int cy = 0; cy * GrassField.ChunkCells < grid.Height; cy += 3)
                    for (int cx = 0; cx * GrassField.ChunkCells < grid.Width; cx += 3) keys.Add(new Vector2Int(cx, cy));
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int mismatches = gridRenderer.Grass.CountPlantableMismatches(keys, out int compared);
                check(mismatches == 0 && compared > 100000, $"풀 판정 거르개 = 원래 판정 — 묶음 {keys.Count}개 · 자리 {compared:N0}곳 중 다른 곳 {mismatches}({clock.Elapsed.TotalSeconds:F1}초)");
                clock.Restart();
                int chunkMismatches = gridRenderer.Grass.CountChunkMismatches(keys, out int chunksCompared);
                check(chunkMismatches == 0 && chunksCompared == keys.Count, $"풀 묶음 = 이 작업 전 만드는 법 — 묶음 {chunksCompared}개 중 포기 · 덤불 행렬이 다른 묶음 {chunkMismatches}({clock.Elapsed.TotalSeconds:F1}초)");
            }
        }

        /// <summary>
        /// ② 평상시 세 자리 — 숲 가장자리(12칸 · 불 없음) → OSM 도심 가장 붐비는 곳(건물 불 8 + 소방차 6 분사 · 60칸) → 새 게임 큰 산불 ⑥(건물 불 5 + 산불 · 30칸).
        /// 자리마다 1배속 300프레임(중앙) · 8배속 300프레임(P95). 합격: 1배속 중앙 ≤ 18ms · 8배속 P95 ≤ 50ms.
        /// </summary>
        private IEnumerator VerifyPerfSteady(Action<bool, string> check)
        {
            PerfNewGame();
            paused = false;
            timeScaleIndex = 0;
            using var capture = new PerfCapture(gridRenderer.Grass);
            var results = new List<(string place, float median1, float p95at8)>();

            IEnumerator Measure(string place)
            {
                timeScaleIndex = 0;
                yield return new WaitForSecondsRealtime(1.5f);
                yield return CaptureFrames(capture, place + "@1x", 300);
                var one = Summarize(capture.Frames.Where(f => f.Tag == place + "@1x").ToList(), place + " · 1배속", check);
                // 나눠 보기(판정 아님) — 항목 하나씩 끄면 1배속 중앙이 얼마나 줄어드나. 그림을 낮추는 게 아니라 어디에 시간이 드는지 가르는 것.
                var parts = new (string name, Action off, Action on)[]
                {
                    ("풀", () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.Grass, () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.None),
                    ("나무", () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.Trees, () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.None),
                    ("물", () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.Water, () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.None),
                    ("후처리·SSAO", () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.Post, () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.None),
                    ("그림자", () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.Shadows, () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.None),
                    ("사람", () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.People, () => gridRenderer.HiddenParts = FireGridRenderer.LookPart.None),
                    ("건물 모델(상자만)", () => gridRenderer.BuildingBoxRenderer.ModelsEnabled = false, () => gridRenderer.BuildingBoxRenderer.ModelsEnabled = true),
                    ("불 효과", () => gridRenderer.FireLook.Enabled = false, () => gridRenderer.FireLook.Enabled = true),
                };
                var split = new StringBuilder($"[성능 나눔] {place} · 1배속 중앙 {one.median:F1}ms에서 끄면 줄어드는 ms(CPU 메인 · GPU 중앙 변화):");
                foreach (var (name, off, on) in parts)
                {
                    off();
                    yield return new WaitForSecondsRealtime(.4f);
                    string tag = place + "@off:" + name;
                    yield return CaptureFrames(capture, tag, 120);
                    on();
                    var frames = capture.Frames.Where(f => f.Tag == tag).ToList();
                    float Med(Func<PerfFrame, float> pick) { var v = frames.Select(pick).Where(x => x >= 0f).OrderBy(x => x).ToList(); return v.Count == 0 ? -1f : v[v.Count / 2]; }
                    var baseFrames = capture.Frames.Where(f => f.Tag == place + "@1x").ToList();
                    float BaseMed(Func<PerfFrame, float> pick) { var v = baseFrames.Select(pick).Where(x => x >= 0f).OrderBy(x => x).ToList(); return v.Count == 0 ? -1f : v[v.Count / 2]; }
                    split.Append($" · {name} {one.median - Med(f => f.Wall):+0.0;-0.0}(CPU {BaseMed(f => f.CpuMain) - Med(f => f.CpuMain):+0.0;-0.0} · GPU {BaseMed(f => f.Gpu) - Med(f => f.Gpu):+0.0;-0.0})");
                }
                check(true, split.ToString());
                yield return new WaitForSecondsRealtime(.4f);
                timeScaleIndex = 3;
                yield return new WaitForSecondsRealtime(1f);
                yield return CaptureFrames(capture, place + "@8x", 300);
                var eight = Summarize(capture.Frames.Where(f => f.Tag == place + "@8x").ToList(), place + " · 8배속", check);
                timeScaleIndex = 0;
                // 바닥 칸 나눠 칠하기(2026-12-20)가 한 줄로 칠한 값과 같은가 — 30프레임 동안 조용한 칸을 다시 칠해 대 본다.
                FireGridRenderer.ParallelBaseMismatches = FireGridRenderer.ParallelBaseQuietCells = 0;
                long violationsBefore = FireGridRenderer.ParallelBaseViolations;
                FireGridRenderer.VerifyParallelBase = true;
                for (int i = 0; i < 30; i++) yield return null;
                FireGridRenderer.VerifyParallelBase = false;
                check(FireGridRenderer.ParallelBaseMismatches == 0 && FireGridRenderer.ParallelBaseViolations == violationsBefore,
                      $"{place} · 바닥 칸 나눠 칠하기 = 한 줄로 칠하기 — 조용한 칸 {FireGridRenderer.ParallelBaseQuietCells:N0}칸(30프레임) 중 다른 칸 {FireGridRenderer.ParallelBaseMismatches} · 조용한 칸이 불 갈래에 든 수 {FireGridRenderer.ParallelBaseViolations - violationsBefore}");
                results.Add((place, one.median, eight.p95));
            }

            // 숲 가장자리 12칸(city-look · city-polish와 같은 자리)
            CityLayout city = session.City;
            FindForestEdge(city, out Vector2Int forest);
            zoomVisibleCells = 12f;
            CenterCameraOn(forest);
            yield return new WaitForSecondsRealtime(1.5f);
            yield return Measure("숲 가장자리 12칸");

            // OSM 도심 가장 붐비는 곳 + 건물 불 8 + 소방차 6(city-osm-perf와 같은 장면)
            BuildingFires fires = session.Buildings;
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(5_000_000f);
            ShopItem truckItem = shopCatalog.Find(UpgradeKind.ExtraTruck);
            for (int guard = 0; guard < 8 && profile.TruckCountFor(config) < 6; guard++) if (!BuyItem(truckItem)) break;
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();
            Vector2 downtown = OsmBusiestDowntownSpot(out _);
            var picked = new List<Building>();
            foreach (Building b in fires.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, downtown) <= 26f).OrderBy(b => Vector2.Distance(b.Center, downtown)))
            {
                if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 7f)) continue;
                picked.Add(b);
                if (picked.Count == 8) break;
            }
            foreach (Building b in picked) { fires.IgniteForTest(b); fires.SetIntensityForTest(b, 60f); }
            bool keepBurning = true;
            IEnumerator KeepAlive(IReadOnlyList<Building> keep, float intensity)
            {
                while (keepBurning)
                {
                    foreach (Building b in keep) { if (!b.IsBurning && b.CanIgnite) fires.IgniteForTest(b); fires.SetIntensityForTest(b, intensity); }
                    yield return new WaitForSecondsRealtime(.3f);
                }
            }
            StartCoroutine(KeepAlive(picked, 60f));
            var trucks = unitManager.Trucks.Take(6).ToList();
            for (int i = 0; i < trucks.Count && i < picked.Count; i++)
            {
                unitManager.SelectOnly(trucks[i]);
                unitManager.CommandAt(grid, picked[i].Footprint.position, useRoads: true);
            }
            timeScaleIndex = 3;
            float deadline = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < deadline && trucks.Count(t => t.Activity == TruckActivity.Suppressing) < 6) yield return null;
            check(trucks.Count(t => t.Activity == TruckActivity.Suppressing) >= 5, $"소방차 {trucks.Count(t => t.Activity == TruckActivity.Suppressing)}/6대 분사 중 · 건물 불 {fires.BurningCount}채");
            Vector2 centre = picked.Aggregate(Vector2.zero, (s, b) => s + b.Center) / Mathf.Max(1, picked.Count);
            zoomVisibleCells = 60f;
            CenterCameraOn(Vector2Int.FloorToInt(centre));
            yield return Measure("OSM 도심 불 8 + 차 6");
            keepBurning = false;

            // 큰 산불 ⑥(city-firelook-perf와 같은 장면) — 새 게임
            yield return new WaitForSecondsRealtime(.5f);
            PerfNewGame();
            paused = false;
            keepBurning = true;
            Building tower;
            try
            {
                PrepareFireLookAll();
                fires = session.Buildings;
                tower = fires.All.Where(b => b.IsBurning && b.Height == BuildingHeight.High).First();
                foreach (Building extra in fires.All.Where(b => b.CanIgnite && !b.IsBurning && b.Height == BuildingHeight.Low &&
                             Vector2.Distance(b.Center, tower.Center) is > 6f and < 22f).Take(2))
                    fires.IgniteForTest(extra);
            }
            catch (Exception e) { check(false, "큰 산불 장면 준비 실패: " + e.Message); yield break; }
            var hot = fires.All.Where(b => b.IsBurning).ToList();
            foreach (Building b in hot) fires.SetIntensityForTest(b, 85f);
            StartCoroutine(KeepAlive(hot, 85f));
            zoomVisibleCells = 30f;
            CenterCameraOn(Vector2Int.FloorToInt(tower.Center));
            check(hot.Count >= 5 && grid.BurningCount > 0, $"건물 불 {hot.Count}곳 + 산불(타는 칸 {grid.BurningCount})");
            yield return Measure("큰 산불 ⑥ 30칸");
            keepBurning = false;

            capture.WriteCsv(Path.Combine(SaveService.Directory, "city-perf-steady.csv"));
            foreach (var (place, median1, p95at8) in results)
            {
                check(median1 > 0f && median1 <= 18f, $"{place} 1배속 중앙 {median1:F1}ms ≤ 18ms");
                check(p95at8 > 0f && p95at8 <= 50f, $"{place} 8배속 P95 {p95at8:F1}ms ≤ 50ms");
            }
        }

        /// <summary>
        /// ③ 고정 카메라 6자리 캡처 — 도심 · 주택가 · 공업 · 교외(조각 가운데 24칸) · 숲 가장자리(12칸) · 큰 불(30칸).
        /// 전/후 빌드를 같은 시드(-ignitionseed)로 돌려 픽셀을 댄다. 같은 빌드를 두 번 돌린 차이가 잡음 바닥이다.
        /// </summary>
        private IEnumerator VerifyPerfShots(Action<bool, string> check)
        {
            check(CommandLineIgnitionSeed != null, $"발화 시드 고정 {CommandLineIgnitionSeed?.ToString() ?? "(없음 — -ignitionseed를 줄 것)"}");
            PerfNewGame();
            paused = true;   // 표시 시계를 세운다 — 차 · 사람 · 불꽃이 같은 자리
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            CityLayout city = session.City;
            Vector2[] tiles = OsmTileCenters(city.Bounds.Value);
            FindForestEdge(city, out Vector2Int forest);

            IEnumerator Shot(string name, Vector2 at, float zoom)
            {
                zoomVisibleCells = zoom;
                cameraYaw = 0f;
                CenterCameraOn(Vector2Int.FloorToInt(at));
                yield return new WaitForSecondsRealtime(2.5f);
                yield return CaptureM3Frame(name, check);
            }

            yield return Shot("perf-1-downtown", OsmBusiestDowntownSpot(out _), 24f);
            yield return Shot("perf-2-residential", tiles[1], 24f);
            yield return Shot("perf-3-industrial", tiles[2], 24f);
            yield return Shot("perf-4-suburb", tiles[3], 24f);
            yield return Shot("perf-5-forest-edge", forest, 12f);
            Building tower;
            try
            {
                PrepareFireLookAll();
                tower = session.Buildings.All.Where(b => b.IsBurning && b.Height == BuildingHeight.High).First();
            }
            catch (Exception e) { check(false, "큰 불 장면 준비 실패: " + e.Message); yield break; }
            // 불꽃은 표시 시계로 0.75초에 걸쳐 자란다 — 시계를 3초 돌려 다 자라게 한 뒤 다시 세운다(이 한 장은 잡음 바닥이 다른 장보다 크다).
            paused = false;
            timeScaleIndex = 0;
            zoomVisibleCells = 30f;
            CenterCameraOn(Vector2Int.FloorToInt(tower.Center));
            yield return new WaitForSecondsRealtime(3f);
            paused = true;
            yield return Shot("perf-6-big-fire", tower.Center, 30f);
        }
    }
}
