using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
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
            int doused = -1;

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

                bool settled = mission.LastSettlement != last && mission.LastSettlement != null;
                bool confirmed = unconfirmed.Exists(x => x.Confirmed);
                bool ignited = phase != MissionPhase.Active && mission.Phase == MissionPhase.Active;
                if (settled && settlements.Count < SettleProbeFires)
                {
                    FireSettlement made = mission.LastSettlement;
                    settlements.Add(made);
                    settleMs.Add(ms);
                    var receipt = incidentReceipts.Count > 0 ? incidentReceipts[incidentReceipts.Count - 1] : null;
                    receiptsMatch &= receipt != null && receipt.Settlement == made && receipt.Pending == !made.Confirmed;
                    if (made.Confirmed) confirmMs[made] = 0;   // 정산 프레임에 바로 확정(그림자가 이미 끝났다)
                }
                foreach (FireSettlement x in unconfirmed) if (x.Confirmed) confirmMs[x] = ms;
                if (!settled && !confirmed)
                {
                    if (ignited) ignitionMax = Math.Max(ignitionMax, ms); else other.Add(ms);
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

            other.Sort();
            double median = other.Count > 0 ? other[other.Count / 2] : 0, otherMax = other.Count > 0 ? other[other.Count - 1] : 0;
            double worst = 0;
            float sum = 0;
            for (int i = 0; i < settlements.Count; i++)
            {
                FireSettlement x = settlements[i];
                double confirm = confirmMs.TryGetValue(x, out double c) ? c : -1;
                worst = Math.Max(worst, Math.Max(settleMs[i], confirm));
                sum += x.Score.Total;
                check(settleMs[i] < SettleProbeFrameLimitMs && confirm >= 0 && confirm < SettleProbeFrameLimitMs,
                      $"화재 {x.Number}: 끈 시각 게임 {(i < dousedAt.Count ? dousedAt[i] : -1):0.0}분 · 정산 프레임 {settleMs[i]:0.00}ms · " +
                      (x.WaitedForShadow ? $"확정 프레임 {confirm:0.00}ms(방치 계산 뒤)" : "정산 프레임에 확정(방치 계산이 이미 끝남)") +
                      $" · 점수 {x.Score.Total:0}");
            }
            float gained = profile.LifetimePoints - lifetimeStart;
            check(Mathf.Abs(gained - sum) < 0.5f, $"누적 포인트 +{gained:0} = 정산 {settlements.Count}건 점수 합 {sum:0}(한 번씩)");
            check(receiptsMatch, "정산 프레임마다 영수증이 그 정산을 들고 확정 대기 여부가 일치");
            check(settlements.Exists(x => x.WaitedForShadow), "방치 계산을 기다린 정산이 있었다(멈춤을 재는 경우를 실제로 지났다)");
            check(worst < SettleProbeFrameLimitMs,
                  $"{settlements.Count}회 최장 — 정산 · 확정 프레임 {worst:0.00}ms (기준 {SettleProbeFrameLimitMs:0}ms) · 그 밖 프레임 중앙 {median:0.00}ms · 최장 {otherMax:0.00}ms" +
                  $" · 발화 프레임 최장 {ignitionMax:0.00}ms (참고 — 8배속 시뮬 · 렌더 자체)");
        }
    }
}
