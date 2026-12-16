using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 스쿠퍼 확인용 프로브 — <b>밸런스를 재지 않는다</b>(밸런스 벤치는 동결). 판을 돌려 점수를 내지 않고
    /// 「동작하는가 · 거부하는가 · 저장이 되는가」만 본다. 이 파일의 숫자는 전부 기능 검사의 결과다.
    ///
    ///   Probe Scoop Runs      게임 지도(애셋 시드)에서 급수 구간이 있는지, 얼마나 되는지 잰다(수면 마스크 덤프 포함)
    ///   Probe Scooper         아래 셋을 차례로 — 한 번에 통과/실패를 낸다
    ///     · 반복      게임 지도에서 급수 → 투하를 5회 이상 끊김 없이 되풀이하는가 · 투하된 셀에 물이 실제로 들어가는가
    ///     · 거부      급수 구간이 없는 지도(수면 없음 · 수면은 있으나 곧은 구간이 모자람)에서 명령이 거부되는가
    ///     · 저장      스쿠퍼를 가진 저장이 왕복하는가 · 옛 저장(스쿠퍼 줄 없음)이 레벨 0으로 읽히는가 · 형식 번호가 그대로인가
    ///     · 그리기    화면 없이 렌더러가 넘긴 그리기 기록으로: 기지에서 슬롯 넷 · 순항 45m · 스치면 2m와 물보라 다섯 · 다 차면 다시 오름
    ///                 · 메시가 없으면 임시 상자 (모양이 그럴듯한지는 사람이 본다)
    ///
    /// 설정은 SimBench와 같은 방식으로 만든다(애셋을 복제해 SerializedObject로 고친다) — 애셋 자체는 안 건드린다.
    /// 실패하면 배치모드에서 종료 코드 1(안 부르면 0이라 CI가 못 잡는다).
    /// </summary>
    public static class ScooperProbes
    {
        private const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";
        private const string ShopPath = "Assets/_Project/Data/ShopCatalog.asset";

        /// <summary>애셋 SimConfig의 복제본. 로그가 시끄럽지 않게 표본 로그를 끄고, 호출자가 더 고칠 수 있다.</summary>
        /// <param name="globalSpeed">
        /// 격리 검사에는 배율 1을 기본으로 쓰고, null이면 애셋 배율로 실행한다.
        /// </param>
        internal static SimConfig LoadConfig(int mapSeed = -1, bool river = true, Action<SerializedObject> tweak = null,
                                             float? globalSpeed = 1f)
        {
            var source = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            if (source == null)
            {
                Debug.LogError($"[스쿠퍼] SimConfig를 찾지 못했다: {ConfigPath}");
                return null;
            }

            SimConfig config = UnityEngine.Object.Instantiate(source);
            var so = new SerializedObject(config);
            so.FindProperty("intensitySampleLogCount").intValue = 0;
            so.FindProperty("macroSpreadLogInterval").floatValue = 0f;
            if (mapSeed >= 0) so.FindProperty("seed").intValue = mapSeed;
            if (!river) so.FindProperty("generateRiver").boolValue = false;
            if (globalSpeed.HasValue) so.FindProperty("globalSpeedMultiplier").floatValue = globalSpeed.Value;
            tweak?.Invoke(so);
            so.ApplyModifiedPropertiesWithoutUndo();
            return config;
        }

        /// <summary>
        /// 연차 5 「스쿠퍼 확인 편성」 — 검사용 저장(<see cref="WriteCheckSave"/>)과 화면 점검, 소화 규칙 측정(<c>ExtinguishProbes</c>)이
        /// 같은 편성을 쓴다. 기본 편성에 더한 구매 목록이 그 사실의 유일한 자리다.
        /// 결과: 소방차 6 · 대원 3 · 경헬기 1 · 중형 헬기 1 · 대형 공중급수기 1 · 스쿠퍼 1.
        /// </summary>
        internal static readonly (UpgradeKind kind, int levels)[] CheckFleet =
        {
            (UpgradeKind.ExtraTruck, 3), (UpgradeKind.ExtraCrew, 2),
            (UpgradeKind.LightHeli, 1), (UpgradeKind.MediumHeli, 1),
            (UpgradeKind.Lat, 1), (UpgradeKind.Scooper, 1),
        };

        /// <summary>연차 5에서 <see cref="CheckFleet"/>을 산 프로필. 상점 경로(<c>TryBuy</c>)를 그대로 지난다.</summary>
        internal static PlayerProfile BuildCheckProfile(ShopCatalog catalog)
        {
            var profile = new PlayerProfile(catalog);
            profile.Earn(10_000_000f);
            profile.CurrentYear = 5;

            foreach ((UpgradeKind kind, int levels) in CheckFleet)
                for (int i = 0; i < levels; i++)
                    if (!profile.TryBuy(kind, out string why))
                        throw new InvalidOperationException($"확인 편성을 만들다 {kind} 구매 실패: {why}");

            return profile;
        }

        /// <summary>항목마다 ✔/✘를 쌓는 보고서. 실패 수를 센다.</summary>
        private sealed class Report
        {
            public readonly StringBuilder text = new();
            public int failures;

            public void Line(string line) => text.AppendLine(line);

            public bool Check(bool ok, string what)
            {
                text.AppendLine($"  {(ok ? "✔" : "✘")} {what}");
                if (!ok) failures++;
                return ok;
            }
        }

        private static void Finish(string title, Report report)
        {
            report.Line(report.failures == 0 ? "▶ 통과" : $"▶ 실패 {report.failures}건");

            if (report.failures == 0)
            {
                Debug.Log($"{title}\n{report.text}");
                return;
            }

            Debug.LogError($"{title}\n{report.text}");
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }

        // ══════════════════════════════════════════════════════════
        //  급수 구간 실측
        // ══════════════════════════════════════════════════════════

        [MenuItem("Tools/ProjectBushfire/Probe Scoop Runs")]
        public static void ProbeScoopRuns()
        {
            SimConfig config = LoadConfig();
            if (config == null) { if (Application.isBatchMode) EditorApplication.Exit(1); return; }

            var report = new StringBuilder();
            report.AppendLine($"[스쿠퍼] 급수 구간 실측 — 게임 지도(애셋 시드 {config.Seed}) · 밸런스 아님");

            var grid = new FireGrid(config);

            int water = 0, minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
            for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                if (!grid.IsWater(x, y)) continue;
                water++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }

            report.AppendLine($"  격자 {grid.Width}×{grid.Height} · 수면 셀 {water}개 · 경계 x {minX}~{maxX} · y {minY}~{maxY}" +
                              $" · 하천 폭 {config.RiverWidth} · 굽이 진폭 {config.RiverAmplitudeCells}셀");

            var clock = System.Diagnostics.Stopwatch.StartNew();
            float longest = grid.LongestStraightWater();
            long longestMs = clock.ElapsedMilliseconds;
            report.AppendLine($"  가장 긴 곧은 수면(지나는 셀이 전부 수면 · 양옆 0.15셀도 수면 · 양끝 0.25셀씩 줄임) {longest:F1}셀 — 계산 {longestMs}ms");
            report.AppendLine($"  설정 최소 급수 구간 {config.ScooperMinRunCells:F1}셀 (= 활주 {config.ScooperSkimSpeedCellsPerSecond:G}셀/초 × 급수 {config.ScooperScoopSeconds:G}초)");

            report.AppendLine();
            report.AppendLine($"  최소 길이별 서로 다른 급수 구간 수 ({ScoopRunFinder.Directions}방향 · 평행선 0.25셀 · 지나는 셀 전부 수면 · 겹친 후보는 같은 구간으로 묶음)");
            report.AppendLine("  최소길이(셀)  구간 수  가장 긴 구간  (계산 ms)");
            foreach (float minLength in new[] { 8f, 10f, 12f, 16f, 20f, 24f, 30f, 40f, 50f, 60f })
            {
                clock.Restart();
                List<ScoopRun> runs = ScoopRunFinder.Find(grid, minLength);
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,10:F0}  {1,7}  {2}  ({3}ms)",
                                                minLength, runs.Count, runs.Count > 0 ? runs[0].ToString() : "—",
                                                clock.ElapsedMilliseconds));
            }

            report.AppendLine();
            report.AppendLine("  길이 12셀 이상 구간 전부 (긴 것부터)");
            List<ScoopRun> listed = ScoopRunFinder.Find(grid, 12f);
            for (int i = 0; i < listed.Count; i++)
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,3}  {1}", i + 1, listed[i]));

            // 오프라인 대조용 — 반올림 안 한 구간 좌표(사람용 표는 소수 첫째 자리라 물가를 스치는 선이 반올림에 갈린다)와
            // 수면 마스크 전체. 파이썬이 독립 구현으로 각 구간이 정말 수면만 지나는지, 더 늘릴 수 없는지를 다시 잰다.
            report.AppendLine();
            for (int i = 0; i < listed.Count; i++)
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "RUNRAW {0} {1:R} {2:R} {3:R} {4:R}",
                                                i + 1, listed[i].start.x, listed[i].start.y, listed[i].end.x, listed[i].end.y));

            report.AppendLine();
            report.AppendLine("  [수면 마스크] 행 y=0..H-1, 열 x=0..W-1 · # 수면 . 그 밖");
            for (int y = 0; y < grid.Height; y++)
            {
                var row = new StringBuilder(grid.Width);
                for (int x = 0; x < grid.Width; x++) row.Append(grid.IsWater(x, y) ? '#' : '.');
                report.AppendLine($"WATER {y:D3} {row}");
            }

            Debug.Log(report.ToString());
            UnityEngine.Object.DestroyImmediate(config);
        }

        // ══════════════════════════════════════════════════════════
        //  사람 확인용 저장 파일
        // ══════════════════════════════════════════════════════════

        /// <summary>
        /// 사람이 릴리스 빌드에서 두 비행기를 써 볼 수 있게 <b>연차 5 저장 파일</b>을 만든다. 스쿠퍼는 연차 5에 열리는데 개발용 시작 설정은
        /// 에디터에서만 열려서(인스펙터 컨텍스트 메뉴), 빌드로는 4년을 놀아야 닿는다.
        ///
        /// 새 기능이 아니다 — 플레이어가 이미 가진 <c>-m1savedir &lt;폴더&gt;</c> 덮어쓰기와 타이틀의 「이어하기」를 그대로 쓴다.
        /// 저장은 게임이 쓰는 <c>GameSession.Capture</c>로 만든다(숫자를 손으로 적지 않는다). 내용: 연차 5 · 소방차 +3 · 대원 +2 ·
        /// 경헬기 · 중형 헬기 · <b>대형 공중급수기 1기 · 스쿠퍼 1기</b> · 포인트 60,000. 첫 화재가 곧 붙는 대기 상태에서 시작한다.
        ///
        /// 폴더는 <c>-checksavedir &lt;폴더&gt;</c>(배치모드), 없으면 <c>Builds/ScooperCheck/save</c>. 실제 사용자 저장
        /// (<c>%USERPROFILE%\AppData\LocalLow\DefaultCompany\ProjectBushfire</c>)은 건드리지 않는다.
        /// 한계: 연말 결과 화면의 「올해 산 것」 목록은 1년차 장부에서 이어져 구매가 전부 올해 것으로 보인다(검사 파일일 뿐이다).
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Write Scooper Check Save")]
        public static void WriteCheckSave()
        {
            string dir = ArgumentValue("-checksavedir") ?? Path.GetFullPath("Builds/ScooperCheck/save");
            string previousOverride = SaveService.DirectoryOverride;

            SimConfig config = LoadConfig();
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);

            try
            {
                Directory.CreateDirectory(dir);
                SaveService.DirectoryOverride = dir;

                var session = new GameSession(config, catalog, 20261103);
                session.Mission.Season.SetYearForTesting(5);
                session.SyncShopYear();
                session.Profile.Earn(10_000_000f);

                foreach ((UpgradeKind kind, int levels) in CheckFleet)
                    for (int i = 0; i < levels; i++)
                        if (!session.Profile.TryBuy(kind, out string why))
                            throw new InvalidOperationException($"검사용 저장을 만들다 {kind} 구매 실패: {why}");

                GameSnapshot snapshot = session.Capture();
                if (snapshot == null) throw new InvalidOperationException("스냅샷을 만들 수 없다.");

                // 남은 포인트를 보기 좋은 값으로 — 산 값(spent)은 그대로 두고 번 합계를 맞춘다.
                snapshot.profile.points = 60000f;
                snapshot.profile.lifetimePoints = snapshot.profile.spentPoints + snapshot.profile.points;

                SaveService.Save(snapshot);

                // 쓴 파일을 다시 읽어 확인한다.
                LoadResult read = SaveService.TryLoad();
                var reloaded = new GameSession(config, catalog, 1);
                bool ok = read.Ok;
                if (ok)
                {
                    reloaded.Apply(read.Snapshot, 0);
                    ok = reloaded.Mission.Season.Year == 5 && reloaded.Profile.ScooperCount == 1 && reloaded.Profile.LatCount == 1;
                }

                Debug.Log($"[스쿠퍼 검사용 저장] {SaveService.SavePath} — 연차 {reloaded.Mission.Season.Year} · 포인트 {reloaded.Profile.Points:N0} · " +
                          $"소방차 {reloaded.Profile.TruckCountFor(reloaded.Config)} · 대원 {reloaded.Profile.CrewSquadCount} · " +
                          $"경헬기 {reloaded.Profile.LightHeliCount} · 중형 {reloaded.Profile.MediumHeliCount} · " +
                          $"대형 공중급수기 {reloaded.Profile.LatCount} · 스쿠퍼 {reloaded.Profile.ScooperCount} → {(ok ? "다시 읽혔다 ✔" : "다시 읽기 실패 ✘")}");

                reloaded.Dispose();
                session.Dispose();
                if (!ok && Application.isBatchMode) EditorApplication.Exit(1);
            }
            finally
            {
                SaveService.DirectoryOverride = previousOverride;
                UnityEngine.Object.DestroyImmediate(config);
            }
        }

        /// <summary>명령행에서 <c>-이름 값</c>의 값. 없으면 null.</summary>
        private static string ArgumentValue(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }

        // ══════════════════════════════════════════════════════════
        //  확인용 프로브 묶음
        // ══════════════════════════════════════════════════════════

        [MenuItem("Tools/ProjectBushfire/Probe Scooper")]
        public static void ProbeScooper()
        {
            var report = new Report();
            report.Line("[스쿠퍼 프로브] 기능 확인 — 밸런스 아님(수치는 전부 임시)");

            RunGuarded(report, "반복", RunCycleCheck);
            RunGuarded(report, "거부", RunRefusalCheck);
            RunGuarded(report, "저장", RunSaveCheck);
            RunGuarded(report, "그리기", RunRenderCheck);

            Finish("[스쿠퍼 프로브]", report);
        }

        private static void RunGuarded(Report report, string name, Action<Report> body)
        {
            try { body(report); }
            catch (Exception e) { report.Check(false, $"{name} 확인 중 예외: {e}"); }
        }

        // ── 구매 · 반복 ───────────────────────────────────────────

        /// <summary>
        /// 게임 지도에서 스쿠퍼를 <b>상점 경로로</b> 사서 띄우고(연차 4에서는 못 사고 연차 5에서 12,000에 산다),
        /// 플레이어와 같은 함수(<c>CommandAerialLine</c>)로 투하 선을 한 번 주고 모의 시간을 돌려 본다.
        ///
        /// 바람 규칙(이륙 한계)은 이 프로브의 대상이 아니라서 한계를 크게 올린 복제 설정으로 돈다 — 바람 때문에 기지에서 못 뜨면
        /// 반복을 못 본다. 투하 선은 30칸이다(24칸 = 6,000L이므로 한 번에 선 끝까지 못 가서 이어 긋기 · 처음으로 감기까지 본다).
        /// </summary>
        private static void RunCycleCheck(Report report)
        {
            report.Line("── 급수 → 투하 반복 (게임 지도 · 애셋 시드)");

            SimConfig config = LoadConfig(tweak: so => so.FindProperty("aircraftMaxWindSpeed").floatValue = 1_000_000f,
                                          globalSpeed: null);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            var profile = new PlayerProfile(catalog);
            profile.Earn(10_000_000f);

            // 상점 경로
            profile.CurrentYear = 4;
            report.Check(profile.PriceOf(UpgradeKind.Scooper) == -1 && !profile.TryBuy(UpgradeKind.Scooper, out _),
                         "연차 4에서는 스쿠퍼를 못 산다(해금 연차 5)");
            profile.CurrentYear = 5;
            report.Check(profile.PriceOf(UpgradeKind.Scooper) == 12000, "연차 5에서 첫 구매 가격이 12,000");
            bool bought = profile.TryBuy(UpgradeKind.Scooper, out string buyMessage);
            report.Check(bought && profile.ScooperCount == 1, $"구매하면 스쿠퍼 1기 — {buyMessage}");

            var grid = new FireGrid(config);

            // 게임이 실제로 쓰는 호출(설정의 최소 급수 구간)로 구간을 구한다 — 보고서의 「급수 구간 목록」이 이 줄이다.
            IReadOnlyList<ScoopRun> runs = grid.ScoopRuns(config.ScooperMinRunCells);
            report.Check(runs.Count > 0,
                         $"게임 지도에 급수 구간이 있다 — 길이 {config.ScooperMinRunCells:F1}셀 이상 {runs.Count}개" +
                         (runs.Count > 0 ? $" (가장 긴 구간 {runs[0].Length:F1}셀)" : ""));
            for (int i = 0; i < runs.Count; i++)
                report.Line(string.Format(CultureInfo.InvariantCulture, "      {0,2}. {1}", i + 1, runs[i]));

            var units = new UnitManager(grid, config, profile);
            Aircraft scooper = units.Aircraft.FirstOrDefault(a => a.IsScooper);

            if (!report.Check(scooper != null && units.Aircraft.Count == 1, "유닛이 만들어질 때 스쿠퍼 1기가 기지에 선다")) return;
            report.Check(scooper.Name == "스쿠퍼" && scooper.UsesLine && Mathf.Approximately(scooper.Capacity, 6000f),
                         $"이름 {scooper.Name} · 선 기체 · 적재 {scooper.Capacity:F0}L(6,000L)");

            List<Vector2Int> line = FindDropLine(grid, 30);
            if (!report.Check(line != null, "수면·도로를 피한 30칸 투하 선 자리를 찾았다")) return;

            float[] moistureBefore = line.Select(c => grid.MoistureAt(c.x, c.y)).ToArray();

            units.SelectOnly(scooper);
            string message = units.CommandAerialLine(grid, line, out string refusal);
            report.Check(message != null && refusal == null, $"게임 지도에서 투하 선을 받는다 — {message}");

            const float dt = 0.05f;
            float time = 0f;
            bool started = false, interrupted = false, wasSkimming = false;
            string interruptedAt = null;
            int offWaterSteps = 0, skimCompletions = 0;
            float skimStartedAt = 0f;
            var skimSeconds = new List<float>();
            var loadAfterSkim = new List<float>();
            var indexWhenScoopBegins = new List<int>();
            var loadWhenScoopBegins = new List<float>();
            AircraftActivity previous = scooper.Activity;

            while (time < 600f && skimCompletions < 7)
            {
                units.Tick(dt, grid);
                time += dt;

                AircraftActivity now = scooper.Activity;
                if (now != AircraftActivity.Idle) started = true;

                if (started && (now is AircraftActivity.Idle or AircraftActivity.Returning or AircraftActivity.Loading ||
                                !scooper.HasOrderTarget))
                {
                    interrupted = true;
                    interruptedAt = $"{time:F1}초 {now}";
                    break;
                }

                if (previous != AircraftActivity.Scooping && now == AircraftActivity.Scooping)
                {
                    indexWhenScoopBegins.Add(scooper.PlanIndex);
                    loadWhenScoopBegins.Add(scooper.Load);
                }

                if (scooper.IsSkimming)
                {
                    if (!wasSkimming) skimStartedAt = time;
                    if (!grid.IsWater(scooper.CurrentCell.x, scooper.CurrentCell.y)) offWaterSteps++;
                }
                else if (wasSkimming)
                {
                    skimCompletions++;
                    skimSeconds.Add(time - skimStartedAt);
                    loadAfterSkim.Add(scooper.Load);
                }

                wasSkimming = scooper.IsSkimming;
                previous = now;
            }

            report.Check(started && !interrupted,
                         "끊김 없음 — 되풀이하는 동안 대기 · 복귀 · 재정비로 빠지지 않고 선을 쥔 채다" +
                         (interrupted ? $" (끊긴 곳 {interruptedAt})" : $" ({time:F1}초 모의)"));
            report.Check(skimCompletions >= 5, $"급수 → 투하를 {skimCompletions}회 되풀이했다(기준 5회 이상)");
            report.Check(scooper.Sorties >= 5, $"투하 구간 {scooper.Sorties}회(출격으로 센다)");
            report.Check(loadAfterSkim.Count > 0 && loadAfterSkim.All(l => Mathf.Approximately(l, scooper.Capacity)),
                         $"활주가 끝날 때마다 탱크가 만재다(채운 뒤 적재 {string.Join(" / ", loadAfterSkim.Select(l => l.ToString("F0")))}L)");
            report.Check(offWaterSteps == 0, $"활주 중 기체 위치가 전부 수면 셀 위다(벗어난 틱 {offWaterSteps})");

            // 배율이 활주에 실제로 한 번 걸리는지 빈 탱크와 1/4 급수 양쪽에서 확인한다.
            float fullSkimSeconds = config.ScoopFullSecondsFor(AircraftKind.Scooper);
            report.Check(skimSeconds.Count >= 2 && Mathf.Abs(skimSeconds[0] - fullSkimSeconds) <= 0.2f,
                         $"빈 탱크에서 만재까지 활주 {(skimSeconds.Count > 0 ? skimSeconds[0] : 0f):F2}초 (설정 {fullSkimSeconds:G}초)");
            report.Check(skimSeconds.Count >= 2 && Mathf.Abs(skimSeconds[1] - fullSkimSeconds * 0.25f) <= 0.2f,
                         $"6칸만 뿌린 뒤 모자란 1/4만 채우는 활주 {(skimSeconds.Count > 1 ? skimSeconds[1] : 0f):F2}초 (기대 {fullSkimSeconds * 0.25f:F2}초)");

            // 선 이어 긋기와 처음으로 감기: 30칸 선, 한 번에 24칸(6,000L ÷ 250L) → 24 다음은 끝까지 가서 0으로 감긴다.
            report.Check(indexWhenScoopBegins.Count >= 2 && indexWhenScoopBegins[0] == 24 && indexWhenScoopBegins[1] == 0,
                         $"첫 투하는 24칸(6,000L ÷ 셀당 {config.LatLitresPerCell:G}L)에서 탱크가 비고, 다음 투하는 선 끝까지 간 뒤 처음으로 감긴다" +
                         $"(급수를 시작할 때의 선 위치 {string.Join(" → ", indexWhenScoopBegins)})");
            report.Check(loadWhenScoopBegins.Count > 0 && Mathf.Approximately(loadWhenScoopBegins[0], 0f),
                         $"첫 투하가 끝났을 때 탱크가 비었다({(loadWhenScoopBegins.Count > 0 ? loadWhenScoopBegins[0] : -1f):F0}L)");

            // 투하된 셀에 물이 실제로 들어갔는가: 수분이 오르고 물 띠(착화 차단)가 깔린다.
            int wet = line.Count(c => grid.WetBlockSecondsAt(c.x, c.y) > 0f);
            int moistened = 0;
            for (int i = 0; i < line.Count; i++)
                if (grid.MoistureAt(line[i].x, line[i].y) > moistureBefore[i] + 0.01f) moistened++;

            report.Check(wet == line.Count, $"투하 선 {line.Count}칸 전부에 물 띠가 깔렸다({wet}칸)");
            report.Check(moistened == line.Count, $"투하 선 {line.Count}칸 전부 수분이 올랐다({moistened}칸 — 예: {moistureBefore[0]:F1} → {grid.MoistureAt(line[0].x, line[0].y):F1})");
            report.Check(grid.WetBlockCellsApplied >= line.Count, $"격자의 물 띠 계수기 {grid.WetBlockCellsApplied}칸");

            // 긴급 이탈이 반복의 취소다: 선을 접고 기지로 돌아가 다시 찬 뒤 대기한다.
            string retreat = units.OrderEmergencyRetreat(grid);
            float untilIdle = 0f;
            while (untilIdle < 120f && scooper.Activity != AircraftActivity.Idle)
            {
                units.Tick(dt, grid);
                untilIdle += dt;
            }

            report.Check(!scooper.HasOrderTarget && scooper.Activity == AircraftActivity.Idle && scooper.AtBase &&
                         Mathf.Approximately(scooper.Load, scooper.Capacity),
                         $"긴급 이탈로 반복을 취소하면 선을 접고 기지에 내려 다시 찬 뒤 대기한다({untilIdle:F1}초 · 적재 {scooper.Load:F0}L)");

            UnityEngine.Object.DestroyImmediate(config);
        }

        /// <summary>
        /// 수평으로 <paramref name="length"/>칸 이어진 투하 선 자리. 위아래 한 줄까지(물 띠 폭 3) 도로·수면이 없는 곳을
        /// 한 줄씩 위로 훑어 처음 맞는 곳 — 도로·수면은 불에 안 타서 <c>DropWaterLine</c>이 건너뛴다.
        /// </summary>
        internal static List<Vector2Int> FindDropLine(FireGrid grid, int length)
        {
            for (int y = 100; y < grid.Height - 2; y++)
            {
                for (int x0 = 100; x0 + length < grid.Width - 2; x0 += 5)
                {
                    bool clear = true;
                    for (int x = x0; x < x0 + length && clear; x++)
                        for (int oy = -1; oy <= 1; oy++)
                            if (grid.IsLinearFeature(x, y + oy)) { clear = false; break; }

                    if (!clear) continue;

                    var cells = new List<Vector2Int>(length);
                    for (int x = x0; x < x0 + length; x++) cells.Add(new Vector2Int(x, y));
                    return cells;
                }
            }

            return null;
        }

        // ── 거부 ──────────────────────────────────────────────────

        /// <summary>
        /// 급수 구간이 없는 지도에서 스쿠퍼 명령이 거부되는지. 둘을 가른다: 수면이 아예 없는 지도(하천 생성을 끈 복제본)와
        /// 수면은 있으나 곧은 구간이 모자란 지도(활주 속도를 키워 최소 구간을 1,200셀로 올린 복제본). 같이 고른 대형 공중급수기는
        /// 그대로 선을 받아야 한다.
        /// </summary>
        private static void RunRefusalCheck(Report report)
        {
            report.Line("── 급수 구간이 없는 지도에서의 거부");

            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);

            CheckRefusal(report, catalog, "수면이 없는 지도",
                         LoadConfig(river: false, tweak: so => so.FindProperty("aircraftMaxWindSpeed").floatValue = 1_000_000f),
                         expectNoWater: true);

            CheckRefusal(report, catalog, "곧은 수면이 모자란 지도(최소 구간 1,200셀)",
                         LoadConfig(tweak: so =>
                         {
                             so.FindProperty("aircraftMaxWindSpeed").floatValue = 1_000_000f;
                             so.FindProperty("scooperSkimSpeedCellsPerSecond").floatValue = 100f;
                         }),
                         expectNoWater: false);
        }

        private static void CheckRefusal(Report report, ShopCatalog catalog, string label, SimConfig config, bool expectNoWater)
        {
            var profile = new PlayerProfile(catalog);
            profile.Earn(10_000_000f);
            profile.CurrentYear = 5;
            profile.TryBuy(UpgradeKind.Scooper, out _);
            profile.TryBuy(UpgradeKind.Lat, out _);

            var grid = new FireGrid(config);
            var units = new UnitManager(grid, config, profile);
            Aircraft scooper = units.Aircraft.First(a => a.IsScooper);
            Aircraft lat = units.Aircraft.First(a => a.Kind == AircraftKind.Lat);

            report.Line($"  [{label}] 수면 셀 {CountWater(grid)}개 · 최소 급수 구간 {config.ScooperMinRunCells:F1}셀 · 가장 긴 곧은 수면 {grid.LongestStraightWater():F1}셀");

            var line = new List<Vector2Int>();
            for (int x = 120; x < 150; x++) line.Add(new Vector2Int(x, 120));

            // 스쿠퍼만 고른다
            units.SelectOnly(scooper);
            string message = units.CommandAerialLine(grid, line, out string refusal);
            report.Check(message == null && !string.IsNullOrEmpty(refusal),
                         $"스쿠퍼만 고르면 명령을 거부하고 이유를 돌려준다 — 「{refusal}」");
            report.Check(!scooper.HasOrderTarget && scooper.Activity == AircraftActivity.Idle && scooper.Sorties == 0,
                         "거부된 스쿠퍼는 선을 안 받는다(대기 · 선 없음 · 출격 0)");
            report.Check(expectNoWater
                             ? refusal != null && refusal.Contains("수면") && refusal.Contains("없다")
                             : refusal != null && refusal.Contains("가장 긴 곧은 수면"),
                         expectNoWater ? "이유가 「수면이 없다」를 말한다" : "이유가 「가장 긴 곧은 수면 N셀」을 말한다");

            // 모의 시간을 돌려도 아무것도 안 일어난다
            for (int i = 0; i < 200; i++) units.Tick(0.05f, grid);
            report.Check(scooper.Activity == AircraftActivity.Idle && scooper.Sorties == 0,
                         "10초가 지나도 거부된 스쿠퍼는 기지에서 안 움직인다");

            // 대형 공중급수기와 같이 고르면 그쪽만 선을 받는다
            units.SelectAll();
            message = units.CommandAerialLine(grid, line, out refusal);
            report.Check(message != null && message.Contains("대형 공중급수기") && !string.IsNullOrEmpty(refusal) &&
                         lat.HasOrderTarget && !scooper.HasOrderTarget,
                         $"둘을 같이 고르면 대형 공중급수기는 선을 받고 스쿠퍼만 거부된다 — {message}");

            UnityEngine.Object.DestroyImmediate(config);
        }

        private static int CountWater(FireGrid grid)
        {
            int n = 0;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                    if (grid.IsWater(x, y)) n++;
            return n;
        }

        // ── 그리기 ────────────────────────────────────────────────

        /// <summary>
        /// 화면 없이 <b>그리기 기록</b>(<see cref="UnitModels.LastAirDraws"/> — 렌더러가 RenderMesh에 실제로 넘긴 것)으로
        /// 스쿠퍼 그리기를 확인한다: 기지에서는 슬롯 넷 · 수면을 스치면 고도가 낮아지고 물보라 원반 다섯이 붙고 · 다 차면
        /// 다시 오른다. 메시 애셋이 없을 때의 임시 상자 대체도 본다. 눈으로 보기에 그럴듯한지는 사람이 본다.
        /// </summary>
        private static void RunRenderCheck(Report report)
        {
            report.Line("── 그리기 (그리기 기록으로 확인 — 모양이 그럴듯한지는 사람 몫)");

            SimConfig config = LoadConfig(tweak: so => so.FindProperty("aircraftMaxWindSpeed").floatValue = 1_000_000f);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            var palette = AssetDatabase.LoadAssetAtPath<Render.FirePalette>("Assets/_Project/Data/FirePalette.asset");
            Mesh scooperAsset = UnitModelImport.LoadScooperMesh();

            var profile = new PlayerProfile(catalog);
            profile.Earn(10_000_000f);
            profile.CurrentYear = 5;
            profile.TryBuy(UpgradeKind.Scooper, out _);

            var grid = new FireGrid(config);
            var units = new UnitManager(grid, config, profile);
            Aircraft scooper = units.Aircraft.First(a => a.IsScooper);

            var cameraObject = new GameObject("scooper probe camera");
            Camera camera = cameraObject.AddComponent<Camera>();
            var models = new Render.UnitModels();
            var fallbackModels = new Render.UnitModels();

            bool formerMeshy = Render.UnitModels.UseMeshyModels;
            try
            {
                models.Bind(palette, UnitModelImport.LoadTruckMesh(), scooperAsset);
                Func<float, float, float> flat = (x, y) => 0f;
                const float frame = 1f / 60f;

                // 0) Meshy 스쿠퍼(도시 다시 짓기 B1 · 2026-12-14) — 켜져 있으면 모델 하나로 그리고 땅에 앉는다. 아래 1~5는 애셋 메시 경로(대체 · 되돌릴 자리)를 본다.
                Render.UnitModels.UseMeshyModels = true;
                models.DrawAircraft(units.Aircraft, camera, null, config, frame, flat);
                List<Render.UnitModels.DrawRecord> meshy = models.LastAirDraws.Where(d => ReferenceEquals(d.unit, scooper)).ToList();
                Render.MeshyModel scooperModel = Render.MeshyLibrary.Get("scooper_plane");
                report.Check(scooperModel != null && meshy.Count == 1 && scooperModel.lods.Contains(meshy[0].mesh) &&
                             Mathf.Abs(meshy[0].matrix.MultiplyPoint3x4(meshy[0].mesh.bounds.center - Vector3.up * meshy[0].mesh.bounds.extents.y).y) < .3f,
                             $"Meshy 스쿠퍼 모델 하나로 그리고 기지 바닥에 앉는다({meshy.Count}건)");
                Render.UnitModels.UseMeshyModels = false;

                List<Render.UnitModels.DrawRecord> Mine() =>
                    models.LastAirDraws.Where(d => ReferenceEquals(d.unit, scooper)).ToList();

                // 1) 기지에 서 있을 때: 슬롯 넷, 애셋 메시, 팔레트 색, 바닥(고도 0)
                models.DrawAircraft(units.Aircraft, camera, null, config, frame, flat);
                List<Render.UnitModels.DrawRecord> parked = Mine();
                report.Check(parked.Count == 4 && parked.Select(d => d.slotName).SequenceEqual(Render.UnitModels.ScooperSlotNames) &&
                             parked.All(d => d.mesh == scooperAsset),
                             $"기지에서 애셋 메시를 슬롯 넷(Body · Light · Dark · Beacon)으로 그린다({parked.Count}건)");
                report.Check(parked.Count == 4 &&
                             SameColor(parked[0].material.GetColor("_BaseColor"), palette.ScooperColor) &&
                             SameColor(parked[1].material.GetColor("_BaseColor"), palette.ScooperStripeColor) &&
                             SameColor(parked[2].material.GetColor("_BaseColor"), palette.ScooperDarkColor) &&
                             SameColor(parked[3].material.GetColor("_BaseColor"), palette.ScooperBeaconColor),
                             "슬롯 색이 팔레트의 스쿠퍼 네 색이다(코드에 박힌 색 없음)");
                report.Check(parked.Count > 0 && Mathf.Abs(parked[0].matrix.GetPosition().y) < 0.01f &&
                             Mathf.Approximately(parked[0].matrix.lossyScale.x, Render.UnitModels.DisplayScale),
                             $"기지에서는 땅에 앉고(고도 {(parked.Count > 0 ? parked[0].matrix.GetPosition().y : -1f):F2}m) 표시 배율은 다른 기체와 같은 {Render.UnitModels.DisplayScale:F1}(실제 크기 · 2026-12-17부터 1.0)다");

                // 2) 선을 주면 출격 상태가 되어 순항 고도로 오른다: 45m, 물보라 없음(시뮬을 안 돌리고 그리기만 1.5초)
                List<Vector2Int> line = FindDropLine(grid, 30);
                units.SelectOnly(scooper);
                units.CommandAerialLine(grid, line, out _);
                for (int i = 0; i < 90; i++) models.DrawAircraft(units.Aircraft, camera, null, config, frame, flat);
                List<Render.UnitModels.DrawRecord> cruising = Mine();
                report.Check(!scooper.IsSkimming && scooper.Activity == AircraftActivity.Outbound && cruising.Count == 4 &&
                             Mathf.Abs(cruising[0].matrix.GetPosition().y - 45f) < 0.5f,
                             $"출격하면 순항 고도(45m)로 오르고 물보라가 없다(고도 {(cruising.Count > 0 ? cruising[0].matrix.GetPosition().y : -1f):F1}m · 기록 {cruising.Count}건)");

                // 3) 수면을 스친다: 활주가 시작될 때까지 모의 시간을 돌린다
                float t = 0f;
                while (!scooper.IsSkimming && t < 60f) { units.Tick(0.05f, grid); t += 0.05f; }
                report.Check(scooper.IsSkimming, $"수면 활주가 시작된다({t:F1}초 뒤)");

                for (int i = 0; i < 90; i++) models.DrawAircraft(units.Aircraft, camera, null, config, frame, flat);
                List<Render.UnitModels.DrawRecord> skimming = Mine();
                List<Render.UnitModels.DrawRecord> splash = skimming.Where(d => d.part == "물보라").ToList();
                report.Check(skimming.Count(d => d.part == "몸통") == 4 &&
                             Mathf.Abs(skimming.First(d => d.part == "몸통").matrix.GetPosition().y - 2f) < 0.3f,
                             $"수면을 스치는 동안 고도가 수면 위 2m로 내려온다({skimming.First(d => d.part == "몸통").matrix.GetPosition().y:F2}m)");
                report.Check(splash.Count == 5 && splash.All(d => d.mesh != null && d.material != null) &&
                             splash.All(d => d.matrix.GetPosition().y > 0f && d.matrix.GetPosition().y < 2f),
                             $"물보라 원반 다섯이 수면 바로 위에 붙는다({splash.Count}건 · 높이 {(splash.Count > 0 ? splash[0].matrix.GetPosition().y : -1f):F2}m)");
                report.Check(splash.Count == 5 && splash[4].matrix.lossyScale.x > splash[0].matrix.lossyScale.x,
                             "물보라는 뒤로 갈수록 커진다");

                // 4) 다 차면 다시 오른다
                while (scooper.IsSkimming && t < 120f) { units.Tick(0.05f, grid); t += 0.05f; }
                for (int i = 0; i < 90; i++) models.DrawAircraft(units.Aircraft, camera, null, config, frame, flat);
                List<Render.UnitModels.DrawRecord> climbed = Mine();
                report.Check(!scooper.IsSkimming && climbed.Count == 4 && Mathf.Abs(climbed[0].matrix.GetPosition().y - 45f) < 0.5f,
                             $"다 차면 활주를 끝내고 다시 순항 고도로 오르며 물보라가 사라진다({(climbed.Count > 0 ? climbed[0].matrix.GetPosition().y : -1f):F1}m · 기록 {climbed.Count}건)");

                // 5) 메시 애셋이 없으면 임시 상자
                fallbackModels.Bind(palette, UnitModelImport.LoadTruckMesh(), null);
                fallbackModels.DrawAircraft(units.Aircraft, camera, null, config, frame, flat);
                List<Render.UnitModels.DrawRecord> box = fallbackModels.LastAirDraws.Where(d => ReferenceEquals(d.unit, scooper)).ToList();
                report.Check(box.Count == 1 && box[0].mesh != null && box[0].mesh.name == "PlaceholderBox",
                             $"스쿠퍼 메시를 안 꽂으면 임시 상자 하나로 그린다({box.Count}건)");
            }
            finally
            {
                Render.UnitModels.UseMeshyModels = formerMeshy;
                models.Dispose();
                fallbackModels.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
                UnityEngine.Object.DestroyImmediate(config);
            }
        }

        /// <summary>머티리얼의 실제 색이 팔레트의 Color32와 같은지(8비트로 반올림해 비교 — 팔레트가 8비트 색이다).</summary>
        private static bool SameColor(Color actual, Color32 expected)
        {
            Color32 a = actual;
            return a.r == expected.r && a.g == expected.g && a.b == expected.b;
        }

        // ── 저장 ──────────────────────────────────────────────────

        /// <summary>
        /// 저장 형식은 그대로(2)이고, 스쿠퍼 레벨이 왕복하며, 옛 저장(스쿠퍼 줄이 없는 것)이 레벨 0으로 읽히는지.
        /// 저장 폴더는 임시 폴더로 바꿔 끼운다 — 실제 저장을 덮어쓰지 않는다.
        /// </summary>
        private static void RunSaveCheck(Report report)
        {
            report.Line("── 저장");

            string previousOverride = SaveService.DirectoryOverride;
            string dir = Path.Combine(Path.GetTempPath(), "bushfire_scooper_probe_" + Guid.NewGuid().ToString("N"));
            SaveService.DirectoryOverride = dir;

            SimConfig config = LoadConfig();
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);

            try
            {
                var session = new GameSession(config, catalog, 717);
                session.Profile.Earn(10_000_000f);
                session.Profile.CurrentYear = 5;
                session.Profile.TryBuy(UpgradeKind.Scooper, out _);
                session.Profile.TryBuy(UpgradeKind.Lat, out _);
                session.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);

                GameSnapshot snapshot = session.Capture();
                if (!report.Check(snapshot != null, "스냅샷을 만들 수 있다")) return;

                bool listed = snapshot.profile.levels.Any(e => e.kind == (int)UpgradeKind.Scooper && e.level == 1);
                report.Check(listed, "스쿠퍼 Lv1이 저장 목록(profile.levels)에 (kind 11, 이름 Scooper, 레벨 1)로 들어간다");

                // 디스크 왕복
                SaveService.Save(snapshot);
                LoadResult onDisk = SaveService.TryLoad();
                var restored = new GameSession(config, catalog, 1);
                if (report.Check(onDisk.Ok, "디스크에 쓰고 다시 읽는다"))
                {
                    restored.Apply(onDisk.Snapshot, 0);
                    report.Check(restored.Profile.ScooperCount == 1 && restored.Profile.LatCount == 1 &&
                                 restored.Profile.LevelOf(UpgradeKind.ExtraTruck) == 1 &&
                                 JsonUtility.ToJson(restored.Profile.ExportState()) == JsonUtility.ToJson(session.Profile.ExportState()),
                                 "불러오면 스쿠퍼 1기 · 대형 공중급수기 1기 · 소방차 +1이 그대로 돌아오고 프로필 전체가 같다");
                    restored.Dispose();
                }

                // 옛 저장 흉내: 스쿠퍼 줄만 뺀다(이 기능이 없던 빌드가 쓴 파일과 같은 모양)
                GameSnapshot old = JsonUtility.FromJson<GameSnapshot>(JsonUtility.ToJson(snapshot));
                old.version = 2;
                old.profile.levels.RemoveAll(e => e.kind == (int)UpgradeKind.Scooper);
                if (old.ledger.levelsAtOpen != null) old.ledger.levelsAtOpen.RemoveAll(e => e.kind == (int)UpgradeKind.Scooper);
                string oldJson = JsonUtility.ToJson(old);

                LoadResult oldResult = SaveService.Parse(oldJson);
                report.Check(oldResult.Ok && oldResult.Snapshot.version == GameSnapshot.CurrentVersion && !oldResult.Snapshot.migratedFromVersion1,
                             "스쿠퍼 줄이 없는 형식 2도 읽힌다");

                var fromOld = new GameSession(config, catalog, 2);
                fromOld.Apply(oldResult.Snapshot, 0);
                report.Check(fromOld.Profile.ScooperCount == 0 && fromOld.Profile.LevelOf(UpgradeKind.Scooper) == 0 &&
                             fromOld.Profile.LatCount == 1 && fromOld.Profile.LevelOf(UpgradeKind.ExtraTruck) == 1,
                             "옛 저장을 열면 스쿠퍼는 레벨 0이고 나머지 품목은 그대로다");
                fromOld.Dispose();

                // 스쿠퍼를 안 가진 새 저장은 옛 저장과 모양이 같다(레벨 0은 안 적는다)
                var plain = new GameSession(config, catalog, 3);
                string plainJson = JsonUtility.ToJson(plain.Capture());
                report.Check(!plainJson.Contains("Scooper"), "스쿠퍼를 안 가진 저장 파일에는 스쿠퍼가 아예 안 적힌다(옛 빌드와 같은 모양)");
                plain.Dispose();

                // 최대 레벨 자르기: 이 빌드의 최대(2)를 넘는 값은 잘린다
                GameSnapshot tooMany = JsonUtility.FromJson<GameSnapshot>(JsonUtility.ToJson(snapshot));
                tooMany.profile.levels.First(e => e.kind == (int)UpgradeKind.Scooper).level = 9;
                var clamped = new GameSession(config, catalog, 4);
                clamped.Apply(SaveService.Parse(JsonUtility.ToJson(tooMany)).Snapshot, 0);
                report.Check(clamped.Profile.ScooperCount == 2, $"최대 레벨(2)을 넘는 값은 잘려 읽힌다(9 → {clamped.Profile.ScooperCount})");
                clamped.Dispose();

                session.Dispose();
            }
            finally
            {
                SaveService.DirectoryOverride = previousOverride;
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 임시 폴더 정리 실패는 결과와 무관 */ }
                UnityEngine.Object.DestroyImmediate(config);
            }
        }
    }
}
