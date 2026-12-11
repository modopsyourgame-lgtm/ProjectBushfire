using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// <b>자체 검사 <c>settle-freeze</c></b> — 실제 게임 루프(Update · 렌더)에서 빨리 끈 판의 정산이 화면을 멈추지 않는지 잰다.
    ///
    /// 방치 그림자는 켠 채로(다른 자체 검사는 끈다) 새 게임을 최고 배속으로 돌리고, 불이 붙으면 게임 1분 뒤 연소 셀을 전부 물로
    /// 끈다(배치 프로브 <c>Probe Settle Freeze</c>의 Douse와 같은 방법). 앞 판의 확정을 기다리지 않고 다음 불도 1분에 끄므로
    /// 확정 대기가 겹친다. 프레임마다 시간을 스톱워치로 재서 정산 프레임 · 확정 프레임과 그 밖 프레임(중앙 · 최장)을 적는다. 합격 기준은 정산 · 확정 프레임이 50ms 미만이고, 그 밖 프레임은
    /// 8배속 시뮬 · 렌더 자체의 비용이라 참고로만 적는다. 정산 직후 영수증이 확정 대기였는지, 확정 뒤 누적 포인트가 그 판 점수만큼 한 번 늘었는지도 본다.
    /// </summary>
    public partial class FireSimRunner
    {
        private const int SettleProbeFires = 6;
        private const double SettleProbeFrameLimitMs = 50.0;

        private IEnumerator VerifySettleFreeze(Action<bool, string> check)
        {
            StartNewGame();
            timeScaleIndex = timeScaleOptions.Length - 1;
            paused = false;
            check(CurrentTimeScale == timeScaleOptions[timeScaleOptions.Length - 1], $"최고 배속({CurrentTimeScale:0}배)으로 진행");

            var settlements = new List<FireSettlement>();
            var settleMs = new List<double>();
            var confirmMs = new Dictionary<FireSettlement, double>();
            var dousedAt = new List<float>();
            var other = new List<double>();
            double ignitionMax = 0;
            bool receiptsMatch = true;
            float lifetimeStart = profile.LifetimePoints;
            // 확정마다 그 점수를 더한다 — 6건 뒤에 붙은 불이 기다리는 동안 정산 · 확정되면 그 포인트도 누적에 들어가므로 함께 센다.
            float confirmedSum = 0;
            int confirmedCount = 0;
            Mission watched = mission;
            void OnConfirmed(FireSettlement x) { confirmedSum += x.Score.Total; confirmedCount++; }
            watched.SettlementConfirmed += OnConfirmed;
            int doused = -1;

            // 정산 · 확정 밖의 50ms 넘는 프레임은 언제 · 무엇이었는지 적는다 — 긴 프레임 기록기가 닫은 직전 프레임들의 구간 시간을 같이 남긴다.
            var recent = new Queue<string>();
            var slowOthers = new List<string>();
            int pendingSlow = -1;
            var settleDetail = new List<string>();   // 정산 프레임의 기록기 구간(40ms 넘을 때 결과 줄에 붙인다)
            int pendingSettle = -1;   // 느린 프레임의 뒷부분(다음 프레임의 Update)은 기록기의 다음 표본에 들어간다
            void OnFrame(LongFrameSample sample)
            {
                string summary = SummarizeFrame(sample);
                if (pendingSlow >= 0) { slowOthers[pendingSlow] += " | 다음 " + summary; pendingSlow = -1; }
                if (pendingSettle >= 0) { settleDetail[pendingSettle] += " | 다음 " + summary; pendingSettle = -1; }
                recent.Enqueue(summary);
                while (recent.Count > 2) recent.Dequeue();
            }
            int frameIndex = 0;
            // 정산한 틱이 다음 불을 세울 때 지형 재구성은 정산 프레임 밖으로 미뤄 두 프레임에 나눠 한다(2026-12-11) — 정산마다 미뤘는지 · 몇 프레임에 끝났는지
            var terrainDeferred = new List<bool>();
            var terrainFrames = new List<int>();
            int terrainCounting = -1, terrainCount = 0;
            LongFrameRecorder.FrameCompleted += OnFrame;
            try
            {
                var clock = Stopwatch.StartNew();
                double limit = Time.realtimeSinceStartupAsDouble + 600.0;
                // 한 프레임씩: 그 프레임에 무엇이 있었는지로 갈라 시간을 적는다. 불은 게임 1분이 되면 바로 끈다 — 앞 판의 확정을 기다리지
                // 않으므로 확정 대기가 겹친다(대기열이 둘 이상인 경우도 지난다).
                while (settlements.Count < SettleProbeFires || settlements.Exists(x => !x.Confirmed))
                {
                    if (Time.realtimeSinceStartupAsDouble > limit) { check(false, $"600초 안에 {SettleProbeFires}회 정산 · 확정을 못 했다(정산 {settlements.Count})"); yield break; }
                    FireSettlement last = mission.LastSettlement;
                    MissionPhase phase = mission.Phase;
                    var unconfirmed = settlements.FindAll(x => !x.Confirmed);
                    clock.Restart();
                    yield return null;
                    double ms = clock.Elapsed.TotalMilliseconds;

                    frameIndex++;
                    if (terrainCounting >= 0)
                    {
                        terrainCount++;
                        if (!gridRenderer.TerrainRebuildPending) { terrainFrames[terrainCounting] = terrainCount; terrainCounting = -1; }
                    }
                    bool settled = mission.LastSettlement != last && mission.LastSettlement != null;
                    bool confirmed = unconfirmed.Exists(x => x.Confirmed);
                    bool ignited = phase != MissionPhase.Active && mission.Phase == MissionPhase.Active;
                    if (settled && settlements.Count < SettleProbeFires)
                    {
                        FireSettlement made = mission.LastSettlement;
                        settlements.Add(made);
                        settleMs.Add(ms);
                        terrainDeferred.Add(gridRenderer.TerrainRebuildPending);
                        terrainFrames.Add(-1);
                        if (gridRenderer.TerrainRebuildPending) { terrainCounting = terrainFrames.Count - 1; terrainCount = 0; }
                        pendingSettle = settleDetail.Count;
                        settleDetail.Add("기록기 직전 " + string.Join(" | ", recent));
                        var receipt = incidentReceipts.Count > 0 ? incidentReceipts[incidentReceipts.Count - 1] : null;
                        receiptsMatch &= receipt != null && receipt.Settlement == made && receipt.Pending == !made.Confirmed;
                        if (made.Confirmed) confirmMs[made] = 0;   // 정산 프레임에 바로 확정(그림자가 이미 끝났다)
                    }
                    foreach (FireSettlement x in unconfirmed) if (x.Confirmed) confirmMs[x] = ms;
                    if (!settled && !confirmed)
                    {
                        if (ignited) ignitionMax = Math.Max(ignitionMax, ms); else other.Add(ms);
                        if (!ignited && ms > SettleProbeFrameLimitMs)
                        {
                            pendingSlow = slowOthers.Count;
                            slowOthers.Add($"{ms:0.00}ms · 시작 뒤 {frameIndex}번째 프레임 · {phase}→{mission.Phase} · 화재 {mission.MissionIndex + 1} · " +
                                           $"정산 {settlements.Count}건 · 기록기 직전 {string.Join(" | ", recent)}");
                        }
                    }

                    // 끄기 — 검사 코드의 격자 순회 시간은 다음 측정에 안 넣는다(끈 뒤 시계를 다시 잡는다).
                    if (settlements.Count < SettleProbeFires && mission.Phase == MissionPhase.Active &&
                        mission.MissionIndex != doused && mission.ElapsedGameMinutes >= 1f)
                    {
                        doused = mission.MissionIndex;
                        dousedAt.Add(mission.ElapsedGameMinutes);
                        for (int y = 0; y < grid.Height; y++)
                            for (int x = 0; x < grid.Width; x++)
                            {
                                CellState state = grid.GetCell(x, y).state;
                                if (state == CellState.Burning || state == CellState.Igniting || state == CellState.Smouldering)
                                    grid.ApplySuppressionWater(x, y, 1_000_000f);
                            }
                    }
                }
                for (int i = 0; i < 3; i++) yield return null;
            }
            finally { LongFrameRecorder.FrameCompleted -= OnFrame; }
            foreach (string slow in slowOthers) check(true, "정산 · 확정 밖 50ms 넘는 프레임(참고): " + slow);
            check(terrainDeferred.Count > 0 && !terrainDeferred.Contains(false) && !terrainFrames.Exists(n => n < 1 || n > 3),
                  $"정산 프레임은 지형 재구성을 미루고 다음 프레임부터 나눠 끝낸다 — 미룬 정산 {terrainDeferred.FindAll(x => x).Count}/{terrainDeferred.Count} · 끝낸 프레임 수 {string.Join(",", terrainFrames)}");

            other.Sort();
            double median = other.Count > 0 ? other[other.Count / 2] : 0, otherMax = other.Count > 0 ? other[other.Count - 1] : 0;
            double worst = 0;
            for (int i = 0; i < settlements.Count; i++)
            {
                FireSettlement x = settlements[i];
                double confirm = confirmMs.TryGetValue(x, out double c) ? c : -1;
                worst = Math.Max(worst, Math.Max(settleMs[i], confirm));
                check(settleMs[i] < SettleProbeFrameLimitMs && confirm >= 0 && confirm < SettleProbeFrameLimitMs,
                      $"화재 {x.Number}: 끈 시각 게임 {(i < dousedAt.Count ? dousedAt[i] : -1):0.0}분 · 정산 프레임 {settleMs[i]:0.00}ms · " +
                      (x.WaitedForShadow ? $"확정 프레임 {confirm:0.00}ms(방치 계산 뒤)" : "정산 프레임에 확정(방치 계산이 이미 끝남)") +
                      $" · 점수 {x.Score.Total:0}" + (settleMs[i] > 40.0 ? $" · {settleDetail[i]}" : ""));
            }
            watched.SettlementConfirmed -= OnConfirmed;
            float gained = profile.LifetimePoints - lifetimeStart;
            check(Mathf.Abs(gained - confirmedSum) < 0.5f && confirmedCount >= settlements.Count && ReferenceEquals(watched, mission),
                  $"누적 포인트 +{gained:0} = 확정 {confirmedCount}건(잰 정산 {settlements.Count}건 포함) 점수 합 {confirmedSum:0}(한 번씩)");
            check(receiptsMatch, "정산 프레임마다 영수증이 그 정산을 들고 확정 대기 여부가 일치");
            check(settlements.Exists(x => x.WaitedForShadow), "방치 계산을 기다린 정산이 있었다(멈춤을 재는 경우를 실제로 지났다)");
            check(worst < SettleProbeFrameLimitMs,
                  $"{settlements.Count}회 최장 — 정산 · 확정 프레임 {worst:0.00}ms (기준 {SettleProbeFrameLimitMs:0}ms) · 그 밖 프레임 중앙 {median:0.00}ms · 최장 {otherMax:0.00}ms" +
                  $" · 발화 프레임 최장 {ignitionMax:0.00}ms (참고 — 8배속 시뮬 · 렌더 자체)");
        }

        /// <summary>기록기 한 프레임을 한 줄로 — 벽시계 · 틱 · GC와 2ms 넘는 구간(포함 시간 · 큰 순서 6개).</summary>
        private static string SummarizeFrame(LongFrameSample sample)
        {
            var parts = new List<(string name, double ms)>();
            foreach (LongFrameSection section in (LongFrameSection[])Enum.GetValues(typeof(LongFrameSection)))
            {
                double ms = sample.MillisecondsFor(section);
                if (ms >= 2.0) parts.Add((section.ToString(), ms));
            }
            parts.Sort((a, b) => b.ms.CompareTo(a.ms));
            if (parts.Count > 6) parts.RemoveRange(6, parts.Count - 6);
            string gc = sample.GcCollections > 0 ? $" GC {sample.GcCollections}회" : "";
            return $"#{sample.Frame} {sample.Milliseconds:0.0}ms 틱 {sample.TickCount}{gc} [{string.Join(", ", parts.ConvertAll(p => $"{p.name} {p.ms:0.0}"))}]";
        }
    }
}
