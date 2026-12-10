using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 정산이 방치 그림자를 기다리지 않게 바꾼 것(2026-12-10)의 검사 — 판을 실제 <see cref="GameSession"/>으로 돌린다(러너와 같은 코드).
    ///
    ///   ① 불을 1~2게임분에 잡고 4 · 8배속으로 정산할 때 한 프레임이 50ms를 넘지 않는다(<see cref="SettleFreezeTiming"/>).
    ///   ② 정산 직후 「계산 중」(확정 대기)이고 포인트 · 장부는 그대로다 → 그림자가 끝나면 확정되고 포인트가 정확히 한 번 들어간다.
    ///   ③ 확정 전에 다음 불 · 겨울 · 저장 · 불러오기 · 새 게임이 와도 점수가 맞고 다른 판에 섞이지 않는다.
    ///   ④ 벤치 경로(동기 그림자)는 정산한 틱에 확정되고, 그 점수가 기다렸다가 확정한 점수와 비트까지 같다.
    ///   ⑤ 긴 프레임 기록 폴더에 최근 20개만 남는다.
    ///
    /// 그림자 캐시를 매번 비운다 — 같은 불이 캐시에 있으면 그림자가 즉시 끝나 확정 대기가 생기지 않는다.
    /// </summary>
    public static class SettleFreezeProbes
    {
        private const double WaitSeconds = 90.0;

        [MenuItem("Tools/ProjectBushfire/Probe Settle Freeze")]
        public static void Run()
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
            var report = new StringBuilder("[정산 확정 대기 프로브] 정산은 기다리지 않고, 방치 계산이 끝나면 확정한다\n");
            bool previousSync = NeglectShadow.Synchronous;
            string previousDir = SaveService.DirectoryOverride;
            string saveDir = Path.Combine(Path.GetTempPath(), "bushfire_settle_" + Guid.NewGuid().ToString("N"));
            SaveService.DirectoryOverride = saveDir;
            bool ok = true;
            try
            {
                report.AppendLine("── ① 정산 프레임");
                ok &= SettleFreezeTiming.CheckTiming(report);
                report.AppendLine("── ②·④ 계산 중 → 확정 · 포인트 한 번 · 동기와 비트 동일");
                ok &= CheckConfirm(report);
                report.AppendLine("── ③ 확정 전에 다음 불");
                ok &= CheckNextFire(report);
                report.AppendLine("── ③ 확정 전에 겨울");
                ok &= CheckWinter(report);
                report.AppendLine("── ③ 확정 전에 저장");
                ok &= CheckSave(report);
                report.AppendLine("── ③ 확정 전에 불러오기 · 새 게임");
                ok &= CheckDiscard(report, load: true);
                ok &= CheckDiscard(report, load: false);
                report.AppendLine("── ⑤ 긴 프레임 기록 20개");
                ok &= CheckLogRetention(report);
            }
            catch (Exception e) { report.AppendLine("예외: " + e); ok = false; }
            finally
            {
                NeglectShadow.Synchronous = previousSync;
                SaveService.DirectoryOverride = previousDir;
                try { if (Directory.Exists(saveDir)) Directory.Delete(saveDir, true); } catch { /* 임시 폴더 */ }
            }
            SettleFreezeTiming.Finish(report, ok);
        }

        // ── 장비 ───────────────────────────────────────────────────

        private static readonly Action Publish = () => { };

        private static GameSession NewSession(SimConfig config, int seed)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(SettleFreezeTiming.ShopPath);
            return new GameSession(config, catalog, seed) { DeferSettlements = true };   // 게임 러너와 같다
        }

        /// <summary>다음 불이 붙을 때까지 돌리고, 1게임분을 태운 뒤 물을 부어 정산까지. 정산한 틱의 달력 단계를 돌려준다.</summary>
        private static CalendarStep RunOneFire(GameSession s)
        {
            float step = s.Config.TickInterval;
            for (int guard = 0; guard < 200000; guard++)
            {
                if (s.Mission.Phase == MissionPhase.Active && s.Mission.ElapsedGameMinutes >= 1f) SettleFreezeTiming.Douse(s.Grid);
                MissionPhase before = s.Mission.Phase;
                CalendarStep calendar = s.Advance(step, null, Publish);
                if (before == MissionPhase.Active && s.Mission.Phase != MissionPhase.Active) return calendar;
            }
            throw new InvalidOperationException("불이 붙거나 정산되지 않았다");
        }

        /// <summary>확정 대기가 빌 때까지 실시간으로 기다리며 PollSettlements를 부른다.</summary>
        private static bool WaitConfirmed(GameSession s)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < WaitSeconds)
            {
                s.PollSettlements();
                if (!s.HasPendingSettlement) return true;
                Thread.Sleep(20);
            }
            return false;
        }

        private static bool SameBits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

        private static bool SameScore(in MissionScore a, in MissionScore b) =>
            SameBits(a.NetTotal, b.NetTotal) && SameBits(a.Total, b.Total) && SameBits(a.RawScore, b.RawScore) &&
            SameBits(a.FireRevenue, b.FireRevenue) && SameBits(a.RevenueTimeFactor, b.RevenueTimeFactor) &&
            SameBits(a.RevenueTimeScaleMinutes, b.RevenueTimeScaleMinutes) && SameBits(a.ScaleCost, b.ScaleCost) &&
            SameBits(a.LostPenaltyBeforeCap, b.LostPenaltyBeforeCap) && a.SuppressedCells == b.SuppressedCells;

        private static string Describe(in MissionScore s) =>
            $"NetTotal {s.NetTotal:F3}(0x{BitConverter.SingleToInt32Bits(s.NetTotal):X8}) · 자 {s.RevenueTimeScaleMinutes:F0}분 · 계수 ×{s.RevenueTimeFactor:F4}";

        /// <summary>같은 시드 · 같은 진행을 동기 그림자로(벤치 경로) 돌려 정산들을 받는다.</summary>
        private static List<MissionScore> Reference(Func<SimConfig> makeConfig, int seed, int fires)
        {
            SettleFreezeTiming.ClearShadowCache();
            NeglectShadow.Synchronous = true;
            SimConfig config = makeConfig();
            var scores = new List<MissionScore>();
            using (var s = NewSession(config, seed))
            {
                s.Mission.SettlementConfirmed += settlement => scores.Add(settlement.Score);
                for (int i = 0; i < fires; i++) RunOneFire(s);
            }
            UnityEngine.Object.DestroyImmediate(config);
            NeglectShadow.Synchronous = false;
            SettleFreezeTiming.ClearShadowCache();
            return scores;
        }

        private static bool Expect(StringBuilder report, bool condition, string what)
        {
            report.AppendLine((condition ? "  ✔ " : "  ✘ ") + what);
            return condition;
        }

        // ── ②·④ ──────────────────────────────────────────────────

        private static bool CheckConfirm(StringBuilder report)
        {
            const int seed = 5101;
            Func<SimConfig> make = () => SettleFreezeTiming.NewConfig();
            List<MissionScore> reference = Reference(make, seed, 1);

            // ④ 동기(벤치) 경로는 정산한 틱에 확정 — 대기 없음 · 저장 미룸 없음.
            {
                SettleFreezeTiming.ClearShadowCache();
                NeglectShadow.Synchronous = true;
                SimConfig config = make();
                using var s = NewSession(config, seed);
                RunOneFire(s);
                FireSettlement last = s.Mission.LastSettlement;
                bool ok4 = Expect(report, last != null && last.Confirmed && !last.WaitedForShadow && !s.HasPendingSettlement && !s.CheckpointDeferred,
                                  "벤치 경로(동기 그림자)는 정산한 틱에 확정하고 저장을 미루지 않는다");
                ok4 &= Expect(report, reference.Count == 1 && SameScore(last.Score, reference[0]),
                              "벤치 경로 기준 점수 — " + (reference.Count == 1 ? Describe(reference[0]) : "없음"));
                UnityEngine.Object.DestroyImmediate(config);
                NeglectShadow.Synchronous = false;
                if (!ok4) return false;
            }

            SettleFreezeTiming.ClearShadowCache();
            NeglectShadow.Synchronous = false;
            SimConfig asyncConfig = make();
            using var session = NewSession(asyncConfig, seed);
            int checkpoints = 0;
            session.Checkpoint += _ => checkpoints++;
            float lifetimeBefore = session.Profile.LifetimePoints, pointsBefore = session.Profile.Points;
            int ledgerFires = session.Mission.Ledger.Fires;

            RunOneFire(session);
            FireSettlement settlement = session.Mission.LastSettlement;
            bool ok = Expect(report, settlement != null && !settlement.Confirmed && session.HasPendingSettlement,
                             "정산 직후 확정 대기(영수증 「계산 중」) — 정산이 방치 계산을 기다리지 않았다");
            ok &= Expect(report, session.Mission.Phase != MissionPhase.Active, $"판은 바로 넘어갔다(단계 {session.Mission.Phase})");
            ok &= Expect(report, session.Profile.LifetimePoints == lifetimeBefore && session.Profile.Points == pointsBefore &&
                                 session.Mission.Ledger.Fires == ledgerFires,
                         "확정 전에는 포인트 · 장부에 아무것도 안 들어갔다");
            ok &= Expect(report, session.CheckpointDeferred && checkpoints == 0, "확정 전 저장 시점은 미뤘다(자동 저장 안 함)");

            ok &= Expect(report, WaitConfirmed(session), "방치 계산이 끝나 확정됐다");
            MissionScore final = settlement.Score;
            ok &= Expect(report, settlement.Confirmed && settlement.WaitedForShadow, "정산 객체가 확정값을 들고 있다(영수증 · 보관함이 같은 객체를 읽는다)");
            ok &= Expect(report, SameBits(session.Profile.LifetimePoints, lifetimeBefore + final.Total) &&
                                 SameBits(session.Profile.Points, pointsBefore + final.Total) &&
                                 SameBits(settlement.LifetimePointsAfter, session.Profile.LifetimePoints),
                         $"포인트가 확정값(+{final.Total:N0})만큼 한 번 들어갔다");
            ok &= Expect(report, session.Mission.Ledger.Fires == ledgerFires + 1, "장부에 판 하나가 한 번 들어갔다");
            ok &= Expect(report, checkpoints == 1 && !session.CheckpointDeferred, $"미뤘던 저장 시점을 확정 뒤 한 번 알렸다({checkpoints}회)");
            ok &= Expect(report, reference.Count == 1 && SameScore(final, reference[0]),
                         $"④ 기다렸다가 확정한 점수 = 벤치(동기) 점수, 비트까지 — {Describe(final)}");
            ok &= Expect(report, SameScore(session.Mission.Score, final), "Mission.Score가 확정 점수다");

            float lifetime = session.Profile.LifetimePoints;
            for (int i = 0; i < 20; i++) { session.PollSettlements(); session.Advance(session.Config.TickInterval, null, Publish); }
            ok &= Expect(report, SameBits(session.Profile.LifetimePoints, lifetime) && session.Mission.Ledger.Fires == ledgerFires + 1,
                         "확정 뒤 더 돌려도 포인트 · 장부가 다시 들어가지 않는다");
            UnityEngine.Object.DestroyImmediate(asyncConfig);
            return ok;
        }

        // ── ③ 다음 불 ────────────────────────────────────────────

        private static bool CheckNextFire(StringBuilder report)
        {
            const int seed = 5202;
            Func<SimConfig> make = () => SettleFreezeTiming.NewConfig();
            List<MissionScore> reference = Reference(make, seed, 2);

            SimConfig config = make();
            using var s = NewSession(config, seed);
            var confirmed = new List<FireSettlement>();
            s.Mission.SettlementConfirmed += settlement => confirmed.Add(settlement);
            float before = s.Profile.LifetimePoints;
            int ledger = s.Mission.Ledger.Fires;

            RunOneFire(s);
            FireSettlement first = s.Mission.LastSettlement;
            RunOneFire(s);
            FireSettlement second = s.Mission.LastSettlement;
            bool ok = Expect(report, !first.Confirmed && !ReferenceEquals(first, second),
                             "첫 불의 확정 전에 다음 불이 붙고 정산됐다");
            ok &= Expect(report, WaitConfirmed(s), "두 정산이 모두 확정됐다");
            ok &= Expect(report, confirmed.Count == 2 && ReferenceEquals(confirmed[0], first) && ReferenceEquals(confirmed[1], second),
                         "정산 순서대로 확정했다");
            ok &= Expect(report, reference.Count == 2 && SameScore(first.Score, reference[0]) && SameScore(second.Score, reference[1]),
                         $"두 판 점수가 벤치(동기)와 비트까지 같다 — 섞이지 않았다 ({Describe(first.Score)} / {Describe(second.Score)})");
            float expected = before + first.Score.Total;
            expected += second.Score.Total;
            ok &= Expect(report, SameBits(s.Profile.LifetimePoints, expected) && s.Mission.Ledger.Fires == ledger + 2,
                         "포인트 · 장부에 두 판이 한 번씩 들어갔다");
            UnityEngine.Object.DestroyImmediate(config);
            return ok;
        }

        // ── ③ 겨울 ───────────────────────────────────────────────

        private static bool CheckWinter(StringBuilder report)
        {
            const int seed = 5303;
            // 여름 창이 불 도중에 닫히게(대기 2분 + 불 약 1분) — 정산 틱에 바로 겨울로. 겨울은 1게임분이라 확정 전에 새 해가 될 수 있다.
            Func<SimConfig> make = () => SettleFreezeTiming.NewConfig(so =>
            {
                so.FindProperty("summerGameMinutes").floatValue = 2.5f;
                so.FindProperty("winterGameMinutes").floatValue = 1f;
                so.FindProperty("winterTrainingGameMinutes").floatValue = 1f;
            });
            List<MissionScore> reference = Reference(make, seed, 1);

            SimConfig config = make();
            using var s = NewSession(config, seed);
            CalendarStep step = RunOneFire(s);
            FireSettlement settlement = s.Mission.LastSettlement;
            bool ok = Expect(report, step == CalendarStep.EnterOffSeason && s.Mission.Phase == MissionPhase.OffSeason && !settlement.Confirmed,
                             $"확정 전에 겨울로 넘어갔다({step})");
            ok &= Expect(report, s.Mission.Ledger.Fires == 0, "겨울 진입 때 그 판은 아직 장부에 없다(확정 전)");
            s.Profile.Earn(10000f);
            int checkpoints = 0;
            s.Checkpoint += _ => checkpoints++;
            bool trainingStarted = s.TryStartTraining(s.Units.Trucks[0], out _);
            bool installed = false;
            for (int y = 0; y < s.Grid.Height && !installed; y++)
                for (int x = 0; x < s.Grid.Width && !installed; x++)
                    installed = s.TryInstallVillageFacility(VillageFacilityKind.Sprinkler, new Vector2Int(x, y), out _);
            ok &= Expect(report, trainingStarted && installed && s.Profile.Points == 5000f &&
                s.HasPendingSettlement && checkpoints == 0 && s.CheckpointDeferred,
                "확정 전 훈련·시설 비용을 결제하고 자동 저장을 미뤘다");

            // 겨울을 끝까지 — 새 해로 넘어갈 때 장부를 닫기 전에 확정한다.
            float tick = s.Config.TickInterval;
            CalendarStep next = CalendarStep.None;
            for (int guard = 0; guard < 20000 && next != CalendarStep.EnterFireSeason; guard++)
                next = s.Advance(tick, null, Publish);
            YearSummary year = s.Mission.LastYearSummary;
            ok &= Expect(report, next == CalendarStep.EnterFireSeason && settlement.Confirmed && !s.HasPendingSettlement,
                         "새 해로 넘어가기 전에 확정했다");
            ok &= Expect(report, year != null && year.Fires == 1 && SameBits(year.EarnedPoints, settlement.Score.Total),
                         $"지난해 요약에 그 판이 한 번 들어갔다(판 {year?.Fires} · 번 돈 {year?.EarnedPoints:N0})");
            s.PollSettlements();
            ok &= Expect(report, SameBits(s.Profile.Points, 5000f + Mathf.Max(0f, settlement.Score.Total)) &&
                year?.SpentPoints == 5000f && checkpoints == 1 && !s.CheckpointDeferred,
                "정산 확정 뒤 수익 한 번 · 겨울 지출 5,000점 · 자동 저장 한 번");
            ok &= Expect(report, reference.Count == 1 && SameScore(settlement.Score, reference[0]), "점수가 벤치(동기)와 비트까지 같다");
            UnityEngine.Object.DestroyImmediate(config);
            return ok;
        }

        // ── ③ 저장 ───────────────────────────────────────────────

        private static bool CheckSave(StringBuilder report)
        {
            bool ok = true;
            // (가) 자동 저장 — 확정까지 미뤘다가 확정 뒤 저장한다.
            {
                SettleFreezeTiming.ClearShadowCache();
                SimConfig config = SettleFreezeTiming.NewConfig();
                using var s = NewSession(config, 5404);
                var saver = new AutoSaver(s) { Enabled = true };
                int savesBefore = saver.SaveCount;
                RunOneFire(s);
                ok &= Expect(report, s.HasPendingSettlement && saver.SaveCount == savesBefore,
                             "확정 전에는 자동 저장하지 않는다(정산 · 달력 저장 시점을 미룸)");
                ok &= Expect(report, WaitConfirmed(s), "확정됐다");
                LoadResult loaded = SaveService.TryLoad();
                ok &= Expect(report, saver.SaveCount == savesBefore + 1 && loaded.Ok &&
                                     SameBits(loaded.Snapshot.profile.points, s.Profile.Points) &&
                                     loaded.Snapshot.ledger != null,
                             $"확정 뒤 한 번 자동 저장했고 저장한 포인트가 확정값을 포함한다({loaded.Snapshot?.profile.points:N0})");
                UnityEngine.Object.DestroyImmediate(config);
            }
            // (나) 명시 저장(「저장하고 타이틀로」 · 종료) — 확정을 기다린 뒤 저장한다.
            {
                SettleFreezeTiming.ClearShadowCache();
                SimConfig config = SettleFreezeTiming.NewConfig();
                using var s = NewSession(config, 5405);
                var saver = new AutoSaver(s) { Enabled = true };
                RunOneFire(s);
                FireSettlement settlement = s.Mission.LastSettlement;
                bool pending = !settlement.Confirmed;
                bool saved = saver.SaveNow();
                LoadResult loaded = SaveService.TryLoad();
                ok &= Expect(report, pending && saved && settlement.Confirmed && loaded.Ok &&
                                     SameBits(loaded.Snapshot.profile.points, s.Profile.Points) &&
                                     SameBits(s.Profile.Points, settlement.Score.Total),
                             "확정 전 명시 저장은 확정을 기다려 그 판 포인트까지 저장한다");

                using var restored = NewSession(config, 1);
                restored.Apply(loaded.Snapshot, 0);
                ok &= Expect(report, SameBits(restored.Profile.Points, s.Profile.Points) && !restored.HasPendingSettlement &&
                                     restored.Mission.Ledger.Fires == s.Mission.Ledger.Fires,
                             "불러온 세션의 포인트 · 장부가 저장한 세션과 같다(중복 · 누락 없음)");
                UnityEngine.Object.DestroyImmediate(config);
            }
            return ok;
        }

        // ── ③ 불러오기 · 새 게임 ─────────────────────────────────

        private static bool CheckDiscard(StringBuilder report, bool load)
        {
            const int seed = 5506;
            SettleFreezeTiming.ClearShadowCache();
            NeglectShadow.Synchronous = false;
            SimConfig config = SettleFreezeTiming.NewConfig();
            using var s = NewSession(config, seed);
            GameSnapshot start = s.Capture();
            RunOneFire(s);
            FireSettlement settlement = s.Mission.LastSettlement;
            NeglectShadow shadow = settlement.Shadow;
            bool ok = Expect(report, !settlement.Confirmed && shadow != null && !shadow.IsDone, (load ? "불러오기" : "새 게임") + " 직전 확정 대기 중");

            if (load) s.Apply(start, 0);
            else s.NewGame(seed + 1);
            float points = s.Profile.Points, lifetime = s.Profile.LifetimePoints;
            ok &= Expect(report, !s.HasPendingSettlement && settlement.Discarded && !s.CheckpointDeferred,
                         "버린 판의 확정 대기를 비웠다");

            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!shadow.IsDone && clock.Elapsed.TotalSeconds < WaitSeconds) Thread.Sleep(20);
            ok &= Expect(report, shadow.IsDone && shadow.Cancelled && shadow.ScaleGameMinutes < 0f && !settlement.Confirmed,
                         $"버린 판의 방치 계산이 취소됐다(결과 · 캐시 없음 · {clock.Elapsed.TotalSeconds:F1}초 안에 멈춤)");
            for (int i = 0; i < 10; i++) s.PollSettlements();
            ok &= Expect(report, SameBits(s.Profile.Points, points) && SameBits(s.Profile.LifetimePoints, lifetime),
                         $"버린 판의 점수가 {(load ? "불러온" : "새")} 게임의 포인트에 안 들어갔다({points:N0})");

            if (load)
            {
                // 불러온 세션의 다음 불이, 같은 저장에서 새로 시작한 세션의 다음 불과 같은 점수다 — 버린 값이 안 섞였다.
                NeglectShadow.Synchronous = true;
                SettleFreezeTiming.ClearShadowCache();
                RunOneFire(s);
                MissionScore resumed = s.Mission.Score;
                using var fresh = NewSession(config, 1);
                fresh.Apply(start, 0);
                SettleFreezeTiming.ClearShadowCache();
                RunOneFire(fresh);
                ok &= Expect(report, SameScore(resumed, fresh.Mission.Score),
                             $"불러온 뒤 다음 불의 점수가 깨끗한 세션과 비트까지 같다 — {Describe(resumed)}");
                NeglectShadow.Synchronous = false;
            }
            UnityEngine.Object.DestroyImmediate(config);
            return ok;
        }

        // ── 사람 확인용 저장 ──────────────────────────────────────

        /// <summary>
        /// 확인용 실행기의 저장을 만든다(<c>-settlecheckdir &lt;폴더&gt;</c> → <c>settle.json</c>). 1년 차 · 발화 대기가 거의 다 찬 상태라
        /// 이어하기 직후 작은 불(규모 ×1.0 · 1건)이 본부 근처에 바로 붙는다 — 빨리 끄고 높은 배속으로 정산을 보는 확인용이다.
        /// 발화 자리는 발화 시드가 정하므로 본부에서 20셀 안에 첫 불이 붙는 시드를 찾아 쓴다.
        /// </summary>
        public static void WriteSettleCheckSave()
        {
            string[] args = Environment.GetCommandLineArgs();
            int option = Array.IndexOf(args, "-settlecheckdir");
            if (option < 0 || option + 1 >= args.Length) throw new InvalidOperationException("-settlecheckdir <폴더>가 필요하다");
            string directory = args[option + 1];
            Directory.CreateDirectory(directory);
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(SettleFreezeTiming.ConfigPath);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(SettleFreezeTiming.ShopPath);
            float untilIgnition = config.IgnitionIntervalGameMinutes * 60f / config.FireTimeScale;

            for (int seed = 20261210; seed < 20261210 + 400; seed++)
            {
                using var probe = new GameSession(config, catalog, seed, stationStorage: true, airBases: true);
                Vector2Int hq = probe.Units.Station.Cell;
                for (int guard = 0; guard < 2000 && probe.Mission.Phase != MissionPhase.Active; guard++)
                    probe.Advance(config.TickInterval, null, Publish);
                if (probe.Mission.Phase != MissionPhase.Active) continue;
                float distance = Vector2Int.Distance(probe.Mission.IgnitionCell, hq);
                if (distance > 20f) continue;

                using var game = new GameSession(config, catalog, seed, stationStorage: true, airBases: true);
                game.SyncShopYear();
                game.Profile.Earn(30000f);
                GameSnapshot snapshot = game.Capture();
                snapshot.calendar.phaseClock = Mathf.Max(0f, untilIgnition - config.TickInterval * 3f);
                string path = Path.Combine(directory, "settle.json");
                File.WriteAllText(path, JsonUtility.ToJson(snapshot, true));
                LoadResult loaded = SaveService.Parse(File.ReadAllText(path));
                if (!loaded.Ok || loaded.Snapshot.calendar.year != 1 || loaded.Snapshot.calendar.phase != (int)MissionPhase.Standby || !loaded.Snapshot.calendar.armed)
                    throw new InvalidOperationException("확인용 저장을 다시 읽지 못했다");
                Debug.Log($"[정산 확인 저장] {path} · 발화 시드 {seed} · 첫 불 {probe.Mission.IgnitionCell} · 본부 {hq}에서 {distance:F1}셀 · 1년 차 · 30,000점");
                return;
            }
            throw new InvalidOperationException("본부 20셀 안에 첫 불이 붙는 발화 시드를 찾지 못했다");
        }

        // ── ⑤ ────────────────────────────────────────────────────

        private static bool CheckLogRetention(StringBuilder report)
        {
            string dir = Path.Combine(Path.GetTempPath(), "bushfire_longframes_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var names = new List<string>();
                for (int i = 0; i < 26; i++)
                {
                    string name = $"long-frames-202612{(i / 10) + 1:00}-0000{i % 10:00}-0000000-{1000 + i}.log";
                    File.WriteAllText(Path.Combine(dir, name), "#");
                    names.Add(name);
                }
                File.WriteAllText(Path.Combine(dir, "notes.txt"), "keep");
                string current = Path.Combine(dir, "long-frames-20261231-235959-0000000-9999.log");
                File.WriteAllText(current, "#");

                int deleted = LongFrameRecorder.PruneOldLogs(dir, current);
                var left = new List<string>(Directory.GetFiles(dir, LongFrameRecorder.LogFilePattern));
                names.Sort(StringComparer.Ordinal);
                bool newestKept = true;
                for (int i = names.Count - 19; i < names.Count; i++) newestKept &= File.Exists(Path.Combine(dir, names[i]));
                bool ok = Expect(report, left.Count == LongFrameRecorder.KeepLogFiles && File.Exists(current) && newestKept && deleted == 7,
                                 $"기록 27개 → {left.Count}개(이번 실행 + 최근 19개 · 지움 {deleted})");
                ok &= Expect(report, File.Exists(Path.Combine(dir, "notes.txt")), "기록이 아닌 파일은 건드리지 않는다");
                ok &= Expect(report, LongFrameRecorder.PruneOldLogs(dir, current) == 0, "20개 이하이면 지우지 않는다");
                return ok;
            }
            finally { try { Directory.Delete(dir, true); } catch { /* 임시 폴더 */ } }
        }
    }
}
