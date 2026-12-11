using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using Bushfire.Diagnostics;

namespace Bushfire.Sim
{
    /// <summary>
    /// <b>방치 그림자</b> — 「이 불을 방치하면 얼마나 커지나」를 같은 지도에서 유닛 없이 판 제한까지 돌려
    /// 수익 시간 계수의 <b>자(尺)</b>를 낸다: 방치 면적이 판 제한 시각 면적의 <c>fraction</c>에 닿는 게임분(T20 등).
    ///
    /// <b>왜 있나(2026-09-21 · 웹 클로드 결정 T20).</b> 옛 자는 판 제한(480분)이라 잡힌 판(t 1~15분)에서 계수가 늘 1이었고
    /// 미션 1~6 수익항이 「잡았나」만 셌다(CLAUDE.md 「수익 시간 계수의 자」). 그 불 자체의 자로 바꾸면 2분에 잡은 판과
    /// 15분에 잡은 판이 갈린다(T20에서 0.98 대 0.73).
    ///
    /// <b>어떻게 만드나.</b> 살아 있는 격자를 복제하지 않는다 — 필드가 많아 하나만 공유돼도 실제 판이 깨진다. 대신 발화
    /// 시점에 필요한 것만 <see cref="Capture"/>가 받아 둔다: 오염되지 않은 초기 지형 + 방화선 마스크 + 규모 계수 + 발화 셀들 +
    /// 대기 길이. 그러면 그림자는 언제 어디서 돌려도 같은 값이다(결정론 · 비화 난수는 새 격자의 기준값) — 게임은 발화
    /// 직후 워커 스레드에서 미리 돌리고, 벤치는 <see cref="Synchronous"/>로 그 자리에서 돌린다. 값이 같은 것이
    /// <c>Probe Score Identity</c>가 보는 것이다.
    ///
    /// <b>비용.</b> 유닛 없는 판 제한 480분 시뮬 하나 — 실측은 <c>Probe Neglect Shadow</c>. 게임에서 정산이 그림자보다 먼저
    /// 오면(1~2분에 잡은 판) <see cref="Result"/>가 그만큼 기다린다.
    /// </summary>
    public sealed class NeglectShadow
    {
        /// <summary>참이면 <see cref="StartAsync"/>가 그 자리에서 돈다. 벤치(워커 8개가 이미 코어를 다 쓴다)가 켠다.</summary>
        public static bool Synchronous;

        /// <summary>
        /// 같은 불(지도 시드 · 발화 셀들 · 방화선 · 규모 · 대기 · 비율)은 한 번만 돌린다. 벤치의 A/B가 같은 불을 조건
        /// 수만큼 되풀이하므로(항공 효과 7조건 · 이탈 3팔 · 시즌 예산 2바퀴) 캐시가 없으면 그림자 비용이 그만큼 곱해진다.
        /// 결정론이라 값이 같다 — 키가 같으면 결과가 같다는 것이 이 캐시의 전제이고, 그래서 키에 그 판을 정하는 것 전부를 넣는다.
        /// </summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (float scale, int area)> cache = new();

        /// <summary>캐시에서 온 결과였나(계기).</summary>
        public bool FromCache { get; private set; }

        public static int CacheCount => cache.Count;
        private readonly string key;

        private readonly SimConfig config;
        private readonly FireGrid grid;
        private readonly List<Vector2Int> ignitions;
        private readonly float standbySeconds;
        private readonly float fraction;
        private Task task;

        public bool IsDone => task != null && task.IsCompleted;

        /// <summary>워커가 예외로 끝났다(결과 없음). 확정하는 쪽이 판 제한을 자로 쓰고 오류를 남긴다.</summary>
        public bool Failed => task != null && task.IsFaulted;

        /// <summary>
        /// 취소 요청(새 게임 · 불러오기 · 개발용 시작이 판을 버릴 때). 워커가 다음 게임분 경계에서 멈추고 결과와 캐시를 쓰지 않는다 —
        /// 버린 판의 값이 다른 판으로 새지 않는다. 이미 끝났으면 아무 일도 없다.
        /// </summary>
        public void Cancel() => cancelled = true;

        /// <summary>취소되어 결과가 없다(<see cref="ScaleGameMinutes"/>는 −1 그대로).</summary>
        public bool Cancelled => cancelled;
        private volatile bool cancelled;

        /// <summary>자(게임분). 방치 면적이 최종 면적 × fraction에 처음 닿는 시각. 안 돌렸으면 −1.</summary>
        public float ScaleGameMinutes { get; private set; } = -1f;

        /// <summary>판 제한 시각의 방치 면적(연소 + 소진 + 잔불 + 진화 셀).</summary>
        public int FinalArea { get; private set; }

        /// <summary>그림자가 실제로 돈 벽시계 초 — 게임에서 정산이 얼마나 기다릴 수 있는지의 자릿수.</summary>
        public double WallSeconds { get; private set; }

        private NeglectShadow(SimConfig config, FireGrid grid, List<Vector2Int> ignitions,
                              float standbySeconds, float fraction, string key)
        {
            this.config = config;
            this.grid = grid;
            this.ignitions = ignitions;
            this.standbySeconds = standbySeconds;
            this.fraction = fraction;
            this.key = key;
        }

        /// <summary>그 판을 정하는 것 전부 — 지도 시드 · 판 제한 · 비율 · 대기 · 규모 · 발화 셀들(순서대로) · 방화선 마스크 해시.</summary>
        private static string KeyOf(FireGrid live, SimConfig config, float standbySeconds, float fraction)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(config.Seed).Append('|').Append(config.MissionLimitGameHours).Append('|').Append(fraction).Append('|')
              .Append(standbySeconds).Append('|').Append(live.FireScale).Append('|');
            foreach (FireGrid.FireRecord fire in live.Fires) sb.Append(fire.Cell.x).Append(',').Append(fire.Cell.y).Append(';');
            uint h = 2166136261u;
            for (int y = 0; y < live.Height; y++)
                for (int x = 0; x < live.Width; x++)
                    if (live.IsFirebreak(x, y)) { h ^= (uint)(y * live.Width + x); h *= 16777619u; }
            sb.Append('|').Append(h);
            foreach (int index in live.PrescribedBurnCells) sb.Append('/').Append(index);
            if (live.SprinklerMoistureCells.Count != 0)
            {
                sb.Append("|sprinkler:").Append(config.SprinklerMoistureFloor);
                foreach (int index in live.SprinklerMoistureCells) sb.Append('/').Append(index);
            }
            if (live.RegionRestrictionKey != null)
                sb.Append("|regions:").Append(live.RegionRestrictionKey);
            return sb.ToString();
        }

        /// <summary>
        /// 발화 직후에 부른다(모든 동시 발화가 붙은 뒤 · 메인 스레드).
        /// 살아 있는 격자에서 방화선과 규모 · 발화 셀만 받아 새 격자를 만든다.
        /// </summary>
        public static NeglectShadow Capture(FireGrid live, SimConfig config, float standbySeconds, float fraction)
        {
            using var capture = FrameProfile.ShadowCapture.Auto();
            fraction = Mathf.Clamp01(fraction);
            string key = KeyOf(live, config, standbySeconds, fraction);

            // 캐시에 있으면 지도를 새로 만들지도 않는다.
            if (cache.TryGetValue(key, out var hit))
            {
                var cached = new NeglectShadow(config, null, null, standbySeconds, fraction, key)
                {
                    ScaleGameMinutes = hit.scale, FinalArea = hit.area, FromCache = true,
                    task = Task.CompletedTask,
                };
                return cached;
            }

            FireGrid grid;
            using (FrameProfile.ShadowGrid.Auto())
                grid = live.CreateShadowTerrain();
            grid.CopyFirebreaksFrom(live);
            grid.SetFireScale(live.FireScale);

            var cells = new List<Vector2Int>(live.Fires.Count);
            foreach (FireGrid.FireRecord fire in live.Fires) cells.Add(fire.Cell);

            return new NeglectShadow(config, grid, cells, standbySeconds, fraction, key);
        }

        /// <summary>돌리기 시작한다. <see cref="Synchronous"/>면 지금 이 자리에서 끝까지.</summary>
        public void StartAsync()
        {
            if (task != null) return;
            if (Synchronous) { Run(); task = Task.CompletedTask; }
            else task = Task.Run(() =>
            {
                UnityEngine.Profiling.Profiler.BeginThreadProfiling("Bushfire", "NeglectShadow");
                try { Run(); }
                finally { UnityEngine.Profiling.Profiler.EndThreadProfiling(); }
            });
        }

        /// <summary>
        /// 결과. 아직 도는 중이면 끝날 때까지 기다린다 — <b>메인 스레드가 그만큼 멈춘다.</b> 게임 정산은 이것을 부르지 않고
        /// <see cref="IsDone"/>을 매 프레임 본다(<c>Mission</c>의 확정 대기). 여기를 지나는 것은 벤치(동기라 이미 끝났다)와
        /// 저장 · 종료 직전의 확정, 겨울 끝 장부 마감처럼 기다려도 되는 자리뿐이다.
        /// </summary>
        public float Result()
        {
            if (task == null) StartAsync();
            using (LongFrameRecorder.Measure(LongFrameSection.ShadowWait))
                task.Wait();
            return ScaleGameMinutes;
        }

        private void Run()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;

            // 대기 길이만큼 빈 격자를 굴려 시계(하루 중 시각 → 바람)를 실제 판과 맞춘다.
            for (float t = 0f; t < standbySeconds; t += step) grid.Tick(step);
            if (cancelled) return;

            foreach (Vector2Int cell in ignitions) grid.TryIgnite(cell.x, cell.y);

            float limitGameMinutes = config.MissionLimitGameHours * 60f;
            float horizonSeconds = limitGameMinutes / toGameMin;
            var areaPerMinute = new List<int>();
            float nextMinute = 0f;

            for (float t = 0f; t < horizonSeconds; t += step)
            {
                float minutes = t * toGameMin;
                while (minutes >= nextMinute)
                {
                    if (cancelled) return;   // 버린 판 — 결과도 캐시도 안 쓴다
                    areaPerMinute.Add(Area());
                    nextMinute += 1f;
                }
                grid.Tick(step);
                // 불이 다 꺼졌으면 면적은 더 안 는다 — 나머지 시간은 같은 값이다.
                if (grid.BurningCount == 0 && grid.SmoulderingCount == 0) break;
            }
            if (cancelled) return;
            int final = Area();
            while (nextMinute <= limitGameMinutes) { areaPerMinute.Add(final); nextMinute += 1f; }

            FinalArea = final;
            float target = fraction * final;
            float scale = limitGameMinutes;
            for (int m = 0; m < areaPerMinute.Count; m++)
                if (areaPerMinute[m] >= target) { scale = m; break; }
            ScaleGameMinutes = Mathf.Max(1f, scale);   // 0분(발화 순간)은 자가 될 수 없다
            WallSeconds = sw.Elapsed.TotalSeconds;
            cache[key] = (ScaleGameMinutes, FinalArea);
        }

        private int Area() => grid.BurningCount + grid.BurntCount + grid.SmoulderingCount + grid.SuppressedCount;
    }
}
