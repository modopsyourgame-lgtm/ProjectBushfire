using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 게임 껍데기(M1) 검사 — 저장 왕복과 「타이틀 → 새 게임 → 몇 판 → 저장 → 종료 → 재시작 → 이어하기」 한 바퀴.
    ///
    /// <b>씬 없이 돈다.</b> 저장 · 불러오기 · 자동 저장 · 한 틱의 달력 처리가 전부 순수 C#(<see cref="GameSession"/> ·
    /// <see cref="AutoSaver"/> · <see cref="SaveService"/>)에 있어서 러너와 <b>같은 코드</b>를 지난다. 러너에만 있는 것(IMGUI 버튼 배선 ·
    /// 씬 직렬화 참조 · 플레이어 빌드 전용 문제)은 이 검사가 못 잰다 — 빌드한 플레이어의 자체 검사(<c>-m1selftest</c>)와
    /// 사람이 한 바퀴 도는 것이 보완한다.
    ///
    /// <b>비교기는 저장 코드를 재사용하지 않는다.</b> <see cref="Sig"/>가 공개 getter로 따로 읽는다 — 저장 목록에 빠진 필드는
    /// 캡처에도 비교에도 안 들어가므로 같은 코드로 비교하면 누락이 양쪽에 있어도 통과한다. 그래서 (1) 독립 비교기,
    /// (2) 일부러 깨뜨린 스냅샷을 비교기가 잡는지(대조군), (3) 리플렉션 필드 감사(새 필드가 조용히 저장에서 빠지는 것을 막는다),
    /// (4) 불러온 세션과 새 세션이 같은 스냅샷에서 같은 길을 가는지(숨은 상태 누출) 넷을 같이 쓴다.
    ///
    /// 저장 폴더는 임시 폴더로 바꿔 끼운다(<see cref="SaveService.DirectoryOverride"/>) — 실제 저장을 덮어쓰지 않는다.
    /// 실패하면 배치모드에서 종료 코드 1(안 부르면 0이라 CI가 못 잡는다).
    /// </summary>
    public static class ShellProbes
    {
        private const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";
        private const string ShopPath = "Assets/_Project/Data/ShopCatalog.asset";

        [MenuItem("Tools/ProjectBushfire/Probe Save Roundtrip")]
        public static void RunSaveRoundtrip() => Run("저장 왕복", SaveRoundtrip);

        [MenuItem("Tools/ProjectBushfire/Probe Shell Flow")]
        public static void RunShellFlow() => Run("셸 흐름(타이틀→이어하기)", ShellFlow);

        private static void Run(string title, Func<StringBuilder, bool> body)
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.None);

            string previousOverride = SaveService.DirectoryOverride;
            string dir = Path.Combine(Path.GetTempPath(), "bushfire_probe_" + Guid.NewGuid().ToString("N"));
            SaveService.DirectoryOverride = dir;

            var report = new StringBuilder($"[{title} 프로브] 저장 폴더(임시) {dir}\n");
            bool ok;
            try { ok = body(report); }
            catch (Exception e) { report.AppendLine("예외: " + e); ok = false; }
            finally
            {
                SaveService.DirectoryOverride = previousOverride;
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 임시 폴더 정리 실패는 결과와 무관 */ }
            }

            report.AppendLine(ok ? "▶ 통과" : "▶ 실패");
            if (ok) Debug.Log(report.ToString());
            else
            {
                Debug.LogError(report.ToString());
                if (Application.isBatchMode) EditorApplication.Exit(1);
            }
        }

        // ── 장비 ───────────────────────────────────────────────────

        /// <summary>
        /// 짧은 계절 · 짧은 판 · 방치 그림자 끔(안 끄면 판마다 ~14초 대기) · 비화 끔(불러온 세션과 새 세션이 같은 길을 가는지 보려면
        /// 난수 스트림이 둘 다 같아야 하는데 격자의 비화 난수는 이어받을 수 없다).
        /// </summary>
        private static SimConfig NewConfig(SimConfig source)
        {
            SimConfig config = UnityEngine.Object.Instantiate(source);
            var so = new SerializedObject(config);
            so.FindProperty("intensitySampleLogCount").intValue = 0;
            so.FindProperty("macroSpreadLogInterval").floatValue = 0f;
            so.FindProperty("revenueTimeScaleFraction").floatValue = 0f;
            so.FindProperty("spotFireEnabled").boolValue = false;
            so.FindProperty("summerGameMinutes").floatValue = 60f;
            so.FindProperty("winterGameMinutes").floatValue = 30f;
            so.FindProperty("missionLimitGameHours").floatValue = 0.1f;
            so.ApplyModifiedPropertiesWithoutUndo();
            return config;
        }

        private static bool Load(StringBuilder report, out SimConfig config, out ShopCatalog catalog)
        {
            var source = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            config = source != null ? NewConfig(source) : null;
            if (source != null && catalog != null) return true;
            report.AppendLine("✘ SimConfig / ShopCatalog 애셋을 못 찾았다.");
            return false;
        }

        // ── 독립 비교기 ────────────────────────────────────────────
        // 비교기 본체는 Game/SessionSignature.cs(런타임)다 — 빌드한 플레이어의 자체 검사가 같은 것을 쓴다.
        // 저장 코드(Capture)를 부르지 않고 공개 getter로만 읽는다.

        private static string F(float v) => SessionSignature.Bits(v);

        // ── 구동 보조 ──────────────────────────────────────────────

        /// <summary>격자 기준 판 안에서 시뮬을 한 틱 굴린다(러너 <c>Update</c>의 틱 본문과 같은 <see cref="GameSession.Advance"/>).</summary>
        private static CalendarStep Tick(GameSession s) => s.Advance(s.Config.TickInterval);

        private static void CarvePatch(GameSession s, int x0, int y0, int w, int h)
        {
            for (int y = y0; y < y0 + h; y++)
                for (int x = x0; x < x0 + w; x++)
                    s.Grid.BuildFirebreak(x, y);
        }

        // ══════════════════════════════════════════════════════════
        //  프로브 1 — 저장 왕복
        // ══════════════════════════════════════════════════════════

        private static bool SaveRoundtrip(StringBuilder report)
        {
            if (!Load(report, out SimConfig config, out ShopCatalog catalog)) return false;
            bool ok = true;

            ok &= CheckFormat(report);
            ok &= CheckFieldAudit(report, config, catalog);
            ok &= CheckRoundtripAlongRun(report, config, catalog);
            ok &= CheckLockstep(report, config, catalog);
            return ok;
        }

        // ── (가) 형식 · 파일 ──────────────────────────────────────

        private static bool CheckFormat(StringBuilder report)
        {
            bool ok = true;
            report.AppendLine("── 형식 · 파일");

            // 파일 없음
            ok &= Expect(report, SaveService.TryLoad().Status == LoadStatus.Missing, "파일이 없으면 Missing");

            // 부동소수가 JSON을 건너 비트까지 같은가(JsonUtility 정밀도는 확인된 적이 없다)
            float[] tricky = { 0.1f, 123456.789f, 16777216f, 3.14159274f, 2690610.5f, 1e-7f, 0f };
            var snap = new GameSnapshot();
            snap.world.gridWidth = 200; snap.world.gridHeight = 200;
            snap.profile.points = tricky[1]; snap.profile.lifetimePoints = tricky[2]; snap.profile.spentPoints = tricky[3];
            snap.calendar.clockGameMinutes = tricky[0]; snap.ledger.earnedPoints = tricky[4]; snap.ledger.spentAtOpen = tricky[5];
            LoadResult back = SaveService.Parse(JsonUtility.ToJson(snap));
            bool bitsOk = back.Ok
                          && F(back.Snapshot.profile.points) == F(tricky[1]) && F(back.Snapshot.profile.lifetimePoints) == F(tricky[2])
                          && F(back.Snapshot.profile.spentPoints) == F(tricky[3]) && F(back.Snapshot.calendar.clockGameMinutes) == F(tricky[0])
                          && F(back.Snapshot.ledger.earnedPoints) == F(tricky[4]) && F(back.Snapshot.ledger.spentAtOpen) == F(tricky[5]);
            ok &= Expect(report, bitsOk, "float이 JSON 왕복에서 비트까지 같다");

            // 쓰기 · 덮어쓰기 · 임시 파일 정리
            SaveService.Save(snap);
            snap.calendar.year = 2;
            SaveService.Save(snap);
            ok &= Expect(report, File.Exists(SaveService.SavePath) && !File.Exists(SaveService.SavePath + ".tmp"), "저장 파일이 생기고 임시 파일이 안 남는다(덮어쓰기 두 번)");
            LoadResult reread = SaveService.TryLoad();
            ok &= Expect(report, reread.Ok && reread.Snapshot.calendar.year == 2, "덮어쓴 값이 읽힌다(연차 2)");

            // 더 새로운 형식 · 깨진 파일 · 필수 항목 없음
            var tooNew = new GameSnapshot { version = GameSnapshot.CurrentVersion + 1 };
            ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(tooNew)).Status == LoadStatus.TooNew, "더 새로운 형식은 TooNew(덮어쓰지 않는다)");
            ok &= Expect(report, SaveService.Parse("{ not json").Status == LoadStatus.Corrupt, "깨진 JSON은 Corrupt");
            ok &= Expect(report, SaveService.Parse("").Status == LoadStatus.Corrupt, "빈 문자열은 Corrupt");
            ok &= Expect(report, SaveService.Parse("{}").Status == LoadStatus.Corrupt, "필수 값이 빈 파일({})은 Corrupt");
            var noVersion = new GameSnapshot { version = 0 };
            ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(noVersion)).Status == LoadStatus.Corrupt, "형식 번호 0은 Corrupt");

            // 비유한 숫자는 읽는 문에서 막는다(NaN은 Mathf.Max/Clamp를 그대로 통과한다)
            foreach (float bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                var nan = new GameSnapshot();
                nan.world.gridWidth = 200; nan.world.gridHeight = 200;
                nan.calendar.clockGameMinutes = bad;
                ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(nan)).Status == LoadStatus.Corrupt, $"시계가 {bad}이면 Corrupt");
                var nanPoints = new GameSnapshot();
                nanPoints.world.gridWidth = 200; nanPoints.world.gridHeight = 200;
                nanPoints.profile.points = bad;
                ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(nanPoints)).Status == LoadStatus.Corrupt, $"포인트가 {bad}이면 Corrupt");
            }

            // 깨진 파일이 디스크에 있을 때도 예외 없이 상태로 말한다
            File.WriteAllText(SaveService.SavePath, "garbage \u0000 \u0001");
            ok &= Expect(report, SaveService.TryLoad().Status == LoadStatus.Corrupt, "디스크의 깨진 파일은 Corrupt(예외 없음)");
            File.Delete(SaveService.SavePath);

            // 설정
            string settingsPath = UserSettings.SettingsPath;
            UserSettings.Load();
            ok &= Expect(report, UserSettings.Current.masterVolume == 1f && UserSettings.Current.defaultTimeScaleIndex == 0 && UserSettings.Current.fullscreen,
                         "설정 파일이 없으면 기본값(볼륨 1 · 1x · 전체화면)");
            UserSettings.Current.masterVolume = 0.35f; UserSettings.Current.defaultTimeScaleIndex = 2; UserSettings.Current.fullscreen = false;
            ok &= Expect(report, UserSettings.Save() && File.Exists(settingsPath), "설정 저장");
            UserSettings.Current.masterVolume = 1f; UserSettings.Current.defaultTimeScaleIndex = 0; UserSettings.Current.fullscreen = true;
            UserSettings loaded = UserSettings.Load();
            ok &= Expect(report, F(loaded.masterVolume) == F(0.35f) && loaded.defaultTimeScaleIndex == 2 && !loaded.fullscreen, "설정이 왕복한다(볼륨 0.35 · 4x · 창)");
            File.WriteAllText(settingsPath, "{ broken");
            loaded = UserSettings.Load();
            ok &= Expect(report, loaded.masterVolume == 1f && loaded.fullscreen, "깨진 설정 파일은 기본값(게임을 막지 않는다)");
            File.WriteAllText(settingsPath, "{\"version\":1,\"masterVolume\":7.5,\"defaultTimeScaleIndex\":99,\"fullscreen\":true,\"windowedWidth\":1,\"windowedHeight\":1}");
            loaded = UserSettings.Load();
            ok &= Expect(report, loaded.masterVolume == 1f && loaded.defaultTimeScaleIndex == UserSettings.TimeScaleSlots - 1 && loaded.windowedWidth >= 640,
                         "범위 밖 설정은 자른다(볼륨 7.5 → 1 · 배속 99 → 마지막 칸)");
            File.Delete(settingsPath);
            UserSettings.Load();

            // 설정과 저장은 다른 파일
            ok &= Expect(report, UserSettings.SettingsPath != SaveService.SavePath, "설정과 게임 저장은 다른 파일");
            return ok;
        }

        // ── (나) 리플렉션 필드 감사 ───────────────────────────────

        // 필드 이름은 자동 속성의 백킹 필드(<X>k__BackingField)를 X로 줄여 쓴다.
        // 값은 「저장: 어디로」 또는 「비저장: 왜」. 새 필드가 생기면 이 표에 없어서 감사가 실패한다 — 저장할지 말지를 의식적으로 정하게 한다.
        private static readonly Dictionary<Type, Dictionary<string, string>> Audit = new()
        {
            [typeof(SeasonClock)] = new()
            {
                ["config"] = "비저장: 애셋 참조",
                ["clock"] = "저장: calendar.clockGameMinutes",
                ["Season"] = "저장: calendar.season",
                ["Year"] = "저장: calendar.year",
            },
            [typeof(Mission)] = new()
            {
                ["config"] = "비저장: 애셋 참조",
                ["profile"] = "비저장: 같은 프로필 객체(제자리 복원)",
                ["rng"] = "비저장: System.Random은 상태를 못 읽는다 — 이어하기는 새 발화 시드를 뽑는다(calendar.ignitionSeed는 기록용)",
                ["phaseClock"] = "비저장: 단계마다 0으로 시작 — 복원 단계가 정한다",
                ["arrived"] = "비저장: 판 안의 상태",
                ["armed"] = "비저장: 단계에서 파생(Standby=참 · Report/OffSeason=거짓)",
                ["revenueShadow"] = "비저장: 판마다 만드는 방치 그림자",
                ["MissionIndex"] = "저장: calendar.missionIndex",
                ["FireScale"] = "비저장: 발화 때 연차에서 다시 정해진다",
                ["IgnitionCount"] = "비저장: 판 안의 상태",
                ["Phase"] = "저장: calendar.phase(Active는 저장하지 않는다)",
                ["IgnitionCell"] = "비저장: 판 안의 상태",
                ["ArrivalGameMinutes"] = "비저장: 판 안의 상태",
                ["Difficulty"] = "비저장: 발화 때 계산",
                ["Contained"] = "비저장: 판 안의 상태",
                ["ContainedGameMinutes"] = "비저장: 판 안의 상태",
                ["ReportGameMinutes"] = "비저장: 정산 결과(다음 정산이 덮는다)",
                ["ReportContainmentFraction"] = "비저장: 정산 결과",
                ["Score"] = "비저장: 정산 결과 — 정산 중 저장은 불러올 때 다음 단계로 넘긴다",
                ["HasFreshAlert"] = "비저장: 계기",
                ["AlertClickGameMinutes"] = "비저장: 계기",
                ["FirstCommandGameMinutes"] = "비저장: 계기",
                ["RevenueTimeScaleMinutes"] = "비저장: 정산 결과",
                ["Season"] = "저장: SeasonClock(위)",
                ["Ledger"] = "저장: ledger",
                ["LastYearSummary"] = "비저장: 연말 화면용 일회 값(저장 전에 화면이 소비한다)",
            },
            [typeof(PlayerProfile)] = new()
            {
                ["catalog"] = "비저장: 애셋 참조",
                ["levels"] = "저장: profile.levels",
                ["Points"] = "저장: profile.points",
                ["LifetimePoints"] = "저장: profile.lifetimePoints",
                ["SpentPoints"] = "저장: profile.spentPoints",
                ["CurrentYear"] = "비저장: 계절 시계에서 파생(GameSession.SyncShopYear)",
            },
            [typeof(YearLedger)] = new()
            {
                ["Fires"] = "저장: ledger.fires",
                ["LostCells"] = "저장: ledger.lostCells",
                ["CrewDeaths"] = "저장: ledger.crewDeaths",
                ["EarnedPoints"] = "저장: ledger.earnedPoints",
                ["levelsAtOpen"] = "저장: ledger.levelsAtOpen",
                ["spentAtOpen"] = "저장: ledger.spentAtOpen",
            },
            [typeof(GameSession)] = new()
            {
                ["Config"] = "비저장: 애셋 참조",
                ["Catalog"] = "비저장: 애셋 참조",
                ["Grid"] = "저장: world(검증) + firebreaks — 나머지는 시드에서 재생성",
                ["Profile"] = "저장: profile",
                ["Mission"] = "저장: calendar + ledger",
                ["Units"] = "비저장: 판마다 프로필에서 새로 만든다",
                ["IgnitionSeed"] = "저장: calendar.ignitionSeed(기록용)",
                ["Checkpoint"] = "비저장: 이벤트",
            },
        };

        private static bool CheckFieldAudit(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            report.AppendLine("── 필드 감사(새 필드가 조용히 저장에서 빠지지 않게)");
            bool ok = true;
            int fieldCount = 0;

            foreach (var entry in Audit)
            {
                var actual = new HashSet<string>();
                foreach (FieldInfo field in entry.Key.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    string name = field.Name;
                    if (name.StartsWith("<", StringComparison.Ordinal))
                        name = name.Substring(1, name.IndexOf('>') - 1);
                    actual.Add(name);
                }

                foreach (string name in actual)
                {
                    fieldCount++;
                    if (!entry.Value.ContainsKey(name))
                    {
                        report.AppendLine($"  ✘ {entry.Key.Name}.{name} — 감사 표에 없다. 저장할지 말지 정하고 ShellProbes.Audit에 적을 것");
                        ok = false;
                    }
                }

                foreach (string name in entry.Value.Keys)
                {
                    if (actual.Contains(name)) continue;
                    report.AppendLine($"  ✘ {entry.Key.Name}.{name} — 표에는 있는데 클래스에 없다(필드를 지웠거나 이름이 바뀌었다)");
                    ok = false;
                }
            }

            // 「저장: x.y」라고 적은 곳이 실제로 스냅샷에 있는 필드인가(표가 거짓말하지 않는지)
            var snapshotFields = new HashSet<string>();
            CollectFieldPaths(typeof(GameSnapshot), "", snapshotFields);
            foreach (var entry in Audit)
                foreach (var pair in entry.Value)
                {
                    if (!pair.Value.StartsWith("저장: ", StringComparison.Ordinal)) continue;
                    string target = pair.Value.Substring("저장: ".Length);
                    int cut = target.IndexOfAny(new[] { ' ', '(', '+' });
                    if (cut > 0) target = target.Substring(0, cut);
                    if (target.Contains(".") && !snapshotFields.Contains(target))
                    {
                        report.AppendLine($"  ✘ {entry.Key.Name}.{pair.Key} → 「{target}」 — 스냅샷에 그런 필드가 없다");
                        ok = false;
                    }
                }

            if (ok) report.AppendLine($"  ✔ {Audit.Count}개 클래스 · 필드 {fieldCount}개 전부 표에 있고, 표의 모든 항목이 실제 필드이며, 「저장」 대상은 스냅샷에 있다");
            return ok;
        }

        private static void CollectFieldPaths(Type type, string prefix, HashSet<string> into)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                string path = prefix.Length == 0 ? field.Name : prefix + "." + field.Name;
                into.Add(path);
                Type inner = field.FieldType;
                if (inner.IsGenericType) inner = inner.GetGenericArguments()[0];
                if (inner.IsClass && inner.Namespace == typeof(GameSnapshot).Namespace && inner != typeof(string))
                    CollectFieldPaths(inner, path, into);
            }
        }

        // ── (다) 한 번 돌리면서 체크포인트마다 왕복 ───────────────

        private sealed class RunLog
        {
            public int Checkpoints, Roundtrips, ReportRoundtrips, Purchases, Mismatches;
            public readonly Dictionary<CheckpointReason, int> ByReason = new();
            public readonly HashSet<string> PhasesSeen = new();
            public readonly List<string> Failures = new();
            public int FireEndedThisYear;
            public float ScoreSumThisYear;
            public float LifetimeAtYearOpen;
            public int YearsClosed;
            public float ScoreTotalAll;
        }

        private static bool CheckRoundtripAlongRun(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            report.AppendLine("── 체크포인트마다 저장 → 불러오기 → 항목별 비교(짧은 계절로 두 해)");

            var a = new GameSession(config, catalog, 777);
            a.Profile.Earn(900000f);   // 상점 구매를 시험하려고 미리 쥐어 준다(개발용 지급 — 장부 검산은 이 값을 뺀다)
            a.Mission.Ledger.Open(a.Profile);
            var log = new RunLog { LifetimeAtYearOpen = a.Profile.LifetimePoints };

            SortedDictionary<string, string> reportSig = null;      // 정산 중 저장 직전의 A
            GameSession reportLoaded = null;                         // 그 스냅샷을 불러온 B
            bool inHandler = false;

            a.Checkpoint += reason =>
            {
                if (inHandler) return;   // 구매 체크포인트가 구매를 부르는 재귀 방지
                inHandler = true;
                try
                {
                    log.Checkpoints++;
                    log.ByReason[reason] = log.ByReason.TryGetValue(reason, out int n) ? n + 1 : 1;
                    log.PhasesSeen.Add(a.Mission.Phase.ToString());

                    GameSnapshot snapshot = a.Capture();
                    if (snapshot == null) { log.Failures.Add($"체크포인트 {reason}에서 Capture가 null(판 도중이 아니어야 한다)"); return; }

                    // 1) JSON을 건너도 같은 스냅샷인가(저장 형식 자체의 왕복)
                    string json = JsonUtility.ToJson(snapshot, true);
                    LoadResult parsed = SaveService.Parse(json);
                    if (!parsed.Ok) { log.Failures.Add($"{reason}: 방금 쓴 JSON을 못 읽는다 — {parsed.Message}"); return; }
                    if (JsonUtility.ToJson(parsed.Snapshot, true) != json)
                        log.Failures.Add($"{reason}: JSON → 스냅샷 → JSON이 같지 않다");

                    // 2) 새 세션에 적용해 독립 비교기로 항목별 비교
                    var b = new GameSession(a.Config, a.Catalog, 4242);
                    b.Apply(parsed.Snapshot, 999);
                    SortedDictionary<string, string> before = SessionSignature.Of(a);

                    if (a.Mission.Phase == MissionPhase.Report)
                    {
                        // 정산 중 저장: 불러올 때 다음 단계로 넘어가므로 단계 · 경과분 · 판 번호는 달라진다 — 핵심만 대 보고,
                        // 다음 체크포인트에서 A가 따라오는지 본다.
                        List<string> core = SessionSignature.Diff(before, SessionSignature.Of(b), coreOnly: true);
                        log.ReportRoundtrips++;
                        if (core.Count > 0) log.Failures.Add($"{reason}(정산 중): 핵심 항목 불일치 {string.Join(" | ", core)}");
                        if (b.Mission.Phase == MissionPhase.Report || b.Mission.Phase == MissionPhase.Active)
                            log.Failures.Add($"정산 중 저장을 불러온 직후 단계가 {b.Mission.Phase}(Standby/OffSeason이어야 한다)");
                        reportSig = before;
                        reportLoaded = b;
                        string unitsMismatch = SessionSignature.UnitsMatchProfile(b);
                        if (unitsMismatch != null) log.Failures.Add($"{reason}(정산 중) 불러온 유닛 편성: {unitsMismatch}");
                    }
                    else
                    {
                        // 구매 체크포인트에서는 A의 유닛이 아직 구매 전 편성이다(「구매는 다음 화재부터 적용」). 불러온 B는 판을 다시 세워
                        // 새 편성이므로 유닛 수만 A와 비교하지 않는다 — 대신 B의 유닛 수가 프로필 능력치와 같은지 따로 본다(아래).
                        bool purchase = reason == CheckpointReason.Purchase;
                        List<string> diffs = SessionSignature.Diff(before, SessionSignature.Of(b), skip: purchase ? SessionSignature.IsUnitCount : null);
                        log.Roundtrips++;
                        if (diffs.Count > 0) log.Failures.Add($"{reason}({a.Mission.Phase}): 불일치 {diffs.Count}개 — {string.Join(" | ", diffs)}");
                        string mismatch = SessionSignature.UnitsMatchProfile(b);
                        if (mismatch != null) log.Failures.Add($"{reason}({a.Mission.Phase}) 불러온 유닛 편성: {mismatch}");

                        // 정산 중 저장을 불러온 B가 A와 같은 곳으로 갔는지(A가 유예를 끝낸 지금)
                        if (reportLoaded != null)
                        {
                            List<string> followed = SessionSignature.Diff(SessionSignature.Of(reportLoaded), before, coreOnly: true);
                            if (followed.Count > 0) log.Failures.Add($"정산 중 저장 → 불러온 B가 이후 A와 갈라졌다 — {string.Join(" | ", followed)}");
                            reportLoaded = null;
                        }
                    }

                    // 3) 장부 검산 — 판 하나가 끝날 때마다 점수를 따로 센다
                    if (reason == CheckpointReason.FireEnded)
                    {
                        log.FireEndedThisYear++;
                        log.ScoreSumThisYear += a.Mission.Score.Total;
                        log.ScoreTotalAll += a.Mission.Score.Total;
                    }
                }
                finally { inHandler = false; }
            };

            // 구매·방화선 시나리오. 해금 게이트가 있으므로 지금 열린 것만 산다.
            UpgradeKind[] shopping = { UpgradeKind.ExtraTruck, UpgradeKind.ExtraCrew, UpgradeKind.TankCapacity, UpgradeKind.SprayRate,
                                       UpgradeKind.LightHeli, UpgradeKind.MediumHeli, UpgradeKind.ExtraTruck };
            int shoppingIndex = 0;
            const int maxTicks = 120000;
            int ticks = 0;
            int yearsToRun = 2;
            YearSummary summaryAtClose = null;

            a.NotifyCheckpoint(CheckpointReason.Calendar);   // 시작 상태도 한 번 왕복
            while (ticks++ < maxTicks && a.Mission.Season.Year <= yearsToRun)
            {
                CalendarStep step = Tick(a);
                if (step == CalendarStep.None) continue;

                if (step == CalendarStep.EnterOffSeason)
                {
                    // 겨울에 대원이 판 방화선을 흉내 낸다 — 다음 체크포인트(여름 복귀)에 들어 있어야 한다.
                    CarvePatch(a, 30 + 40 * (a.Mission.Season.Year - 1), 30, 25, 4);
                }

                if (step == CalendarStep.EnterFireSeason)
                {
                    YearSummary summary = a.Mission.LastYearSummary;
                    summaryAtClose = summary;
                    log.YearsClosed++;
                    if (summary == null) log.Failures.Add("새 해로 넘어갔는데 LastYearSummary가 null");
                    else
                    {
                        if (summary.Year != a.Mission.Season.Year - 1) log.Failures.Add($"요약 연차 {summary.Year} ≠ 끝난 해 {a.Mission.Season.Year - 1}");
                        if (summary.Fires != log.FireEndedThisYear) log.Failures.Add($"요약 판 수 {summary.Fires} ≠ 정산 횟수 {log.FireEndedThisYear}");
                        if (!Mathf.Approximately(summary.EarnedPoints, log.ScoreSumThisYear)) log.Failures.Add($"요약 번 돈 {summary.EarnedPoints} ≠ 판 점수 합 {log.ScoreSumThisYear}");
                        float earnedFromProfile = a.Profile.LifetimePoints - log.LifetimeAtYearOpen;
                        if (Mathf.Abs(summary.EarnedPoints - earnedFromProfile) > 0.5f) log.Failures.Add($"요약 번 돈 {summary.EarnedPoints} ≠ 프로필 누적 증가분 {earnedFromProfile}");
                        int cost = 0; foreach (PurchaseLine line in summary.Purchases) cost += line.Cost;
                        if (Mathf.Abs(cost - summary.SpentPoints) > 0.5f) log.Failures.Add($"요약 산 것 가격 합 {cost} ≠ 지출 증가분 {summary.SpentPoints}");
                    }
                    log.FireEndedThisYear = 0;
                    log.ScoreSumThisYear = 0f;
                    log.LifetimeAtYearOpen = a.Profile.LifetimePoints;
                }

                // 체크포인트마다 하나씩 사 본다(구매 체크포인트도 왕복해 본다).
                if (shoppingIndex < shopping.Length && step != CalendarStep.EnterFireSeason)
                {
                    a.SyncShopYear();
                    if (a.Profile.TryBuy(shopping[shoppingIndex++], out _))
                    {
                        log.Purchases++;
                        a.NotifyCheckpoint(CheckpointReason.Purchase);
                    }
                }
            }

            if (ticks >= maxTicks) log.Failures.Add($"틱 {maxTicks}에 두 해를 못 끝냈다(연차 {a.Mission.Season.Year})");

            report.AppendLine($"  체크포인트 {log.Checkpoints}회(" + string.Join(", ", ByReasonText(log)) + $") · 단계 {string.Join("/", log.PhasesSeen)} · 한 해 {log.YearsClosed}회 마감 · 구매 {log.Purchases}회");
            report.AppendLine($"  전체 항목 비교 {log.Roundtrips}회, 정산 중 저장(정규화) {log.ReportRoundtrips}회, 비교 항목 {SessionSignature.Of(a).Count}개/회");
            bool ok = log.Failures.Count == 0;
            ok &= Expect(report, log.Roundtrips >= 6, "전체 비교가 여섯 번 이상 돌았다(너무 적으면 시나리오가 안 도는 것)");
            ok &= Expect(report, log.ReportRoundtrips >= 1, "정산 중 저장(FireEnded)이 한 번 이상 돌았다");
            ok &= Expect(report, log.YearsClosed >= 1 && summaryAtClose != null, "한 해가 마감돼 요약이 나왔다");
            ok &= Expect(report, log.ScoreTotalAll > 0f, $"번 돈 검산이 0 = 0이 아니다(판 점수 합 {log.ScoreTotalAll:N0})");
            ok &= Expect(report, log.PhasesSeen.Contains("Standby") && log.PhasesSeen.Contains("OffSeason"), "대기 · 겨울 두 단계 모두에서 저장했다");
            ok &= Expect(report, a.Grid.FirebreakCount > 0, "방화선이 실제로 깔려 있다(없으면 방화선 왕복이 0 = 0이라 검사가 아니다)");
            foreach (string failure in log.Failures) report.AppendLine("  ✘ " + failure);

            // 대조군 — 일부러 깨뜨린 스냅샷을 비교기가 잡는가
            ok &= CheckControls(report, a, config, catalog);
            return ok;
        }

        private static IEnumerable<string> ByReasonText(RunLog log)
        {
            foreach (var pair in log.ByReason) yield return $"{pair.Key} {pair.Value}";
        }

        private static bool CheckControls(StringBuilder report, GameSession a, SimConfig config, ShopCatalog catalog)
        {
            bool ok = true;
            // 대조군은 Standby/OffSeason에서만 만든다 — 판 도중이면 Capture가 null이다. 마지막 틱이 판 도중이면 한 판 끝까지 굴린다.
            int guard = 0;
            while (a.Mission.Phase == MissionPhase.Active && guard++ < 40000) Tick(a);
            GameSnapshot baseSnap = a.Capture();
            if (baseSnap == null) { report.AppendLine("  ✘ 대조군용 스냅샷을 못 만들었다"); return false; }
            SortedDictionary<string, string> want = SessionSignature.Of(a);

            ok &= Control(report, "포인트 +1", want, baseSnap, s => s.profile.points += 1f, config, catalog);
            ok &= Control(report, "상점 레벨 하나 지움", want, baseSnap, s => { if (s.profile.levels.Count > 0) s.profile.levels.RemoveAt(0); else s.profile.levels.Add(new LevelEntry { kind = 0, level = 1 }); }, config, catalog);
            ok &= Control(report, "방화선 하나 누락", want, baseSnap, s => { if (s.firebreaks.Length > 0) { var t = new int[s.firebreaks.Length - 1]; Array.Copy(s.firebreaks, 1, t, 0, t.Length); s.firebreaks = t; } }, config, catalog);
            ok &= Control(report, "연차 +1", want, baseSnap, s => s.calendar.year += 1, config, catalog);
            ok &= Control(report, "계절 경과분 +1", want, baseSnap, s => s.calendar.clockGameMinutes += 1f, config, catalog);
            ok &= Control(report, "장부 판 수 +1", want, baseSnap, s => s.ledger.fires += 1, config, catalog);
            ok &= Control(report, "장부 연초 레벨 누락", want, baseSnap, s => s.ledger.levelsAtOpen.Clear(), config, catalog, expectDiff: baseSnap.ledger.levelsAtOpen.Count > 0);
            return ok;
        }

        private static bool Control(StringBuilder report, string what, SortedDictionary<string, string> want, GameSnapshot baseSnap,
                                    Action<GameSnapshot> corrupt, SimConfig config, ShopCatalog catalog, bool expectDiff = true)
        {
            GameSnapshot copy = JsonUtility.FromJson<GameSnapshot>(JsonUtility.ToJson(baseSnap));
            corrupt(copy);
            var b = new GameSession(config, catalog, 1);
            b.Apply(copy, 2);
            int diffs = SessionSignature.Diff(want, SessionSignature.Of(b)).Count;
            if (!expectDiff) { report.AppendLine($"  · 대조군 「{what}」 — 해당 없음(원본에 항목이 없다)"); return true; }
            return Expect(report, diffs > 0, $"대조군 「{what}」를 비교기가 잡는다(불일치 {diffs}개)");
        }

        // ── (라) 숨은 상태 누출: 쓰던 세션에 불러온 것 vs 새 세션에 불러온 것 ──

        private static bool CheckLockstep(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            report.AppendLine("── 같은 스냅샷에서 같은 길을 가는가(쓰던 세션에 불러오기 vs 새 세션에 불러오기)");

            // 한참 쓴 세션 — 판을 여럿 돌려 격자 · 유닛 · 난수에 흔적을 남긴다
            var used = new GameSession(config, catalog, 31);
            used.Profile.Earn(300000f);
            used.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);
            CarvePatch(used, 60, 60, 20, 3);
            int guard = 0;
            int checkpoints = 0;
            used.Checkpoint += _ => checkpoints++;
            while (checkpoints < 5 && guard++ < 80000) Tick(used);
            while (used.Mission.Phase == MissionPhase.Active && guard++ < 160000) Tick(used);

            GameSnapshot snapshot = used.Capture();
            if (snapshot == null) { report.AppendLine("  ✘ 스냅샷을 못 만들었다"); return false; }

            var fresh = new GameSession(config, catalog, 5);
            used.Apply(snapshot, 12345);
            fresh.Apply(snapshot, 12345);

            bool ok = true;
            List<string> start = SessionSignature.Diff(SessionSignature.Of(used), SessionSignature.Of(fresh));
            ok &= Expect(report, start.Count == 0, "불러온 직후 두 세션의 항목이 같다" + (start.Count > 0 ? " — " + string.Join(" | ", start) : ""));

            // 같은 발화 시드 · 같은 틱 수 — 비화는 끈 설정이라 난수 스트림이 둘 다 발화 시드 하나다.
            int fires = 0, divergedAt = -1;
            string note = "";
            for (int i = 0; i < 6000 && divergedAt < 0; i++)
            {
                used.Advance(config.TickInterval);
                fresh.Advance(config.TickInterval);

                string x = Dyn(used), y = Dyn(fresh);
                if (x != y) { divergedAt = i; note = $"쓰던 세션 {x} / 새 세션 {y}"; }
                if (used.Mission.Phase == MissionPhase.Active) fires++;
            }

            ok &= Expect(report, divergedAt < 0, divergedAt < 0
                ? $"6,000틱 동안 두 세션이 같은 길을 간다(그중 {fires}틱이 불이 난 판)"
                : $"틱 {divergedAt}에서 갈라졌다 — {note}");
            ok &= Expect(report, fires > 0, "그 사이 실제로 불이 났다(불이 안 나면 같은 길이 아무것도 안 잰 것)");
            return ok;
        }

        /// <summary>시뮬의 동적 상태 한 줄 — 단계 · 격자 카운터 · 유닛 위치 합.</summary>
        private static string Dyn(GameSession s)
        {
            float x = 0f, y = 0f;
            foreach (var t in s.Units.Trucks) { x += t.Position.x; y += t.Position.y; }
            return $"{s.Mission.Phase}/{s.Mission.MissionIndex}/{s.Grid.BurningCount}/{s.Grid.SuppressedCount}/{s.Grid.BurntCount}/{s.Grid.TotalIgnitions}/" +
                   $"{s.Grid.ActiveFrontCells}/{F(s.Grid.SimClock)}/{F(x)}/{F(y)}/{F(s.Mission.Season.ElapsedGameMinutes)}";
        }

        // ══════════════════════════════════════════════════════════
        //  프로브 2 — 타이틀 → 새 게임 → 몇 판 → 저장 → 종료 → 재시작 → 이어하기
        // ══════════════════════════════════════════════════════════

        private static bool ShellFlow(StringBuilder report)
        {
            if (!Load(report, out SimConfig config, out ShopCatalog catalog)) return false;
            bool ok = true;

            // ── 1. 타이틀: 저장이 없으면 이어하기는 잠긴다
            report.AppendLine("── 타이틀");
            ok &= Expect(report, SaveService.TryLoad().Status == LoadStatus.Missing, "저장이 없으면 이어하기 비활성(Missing)");

            // 설정은 저장과 별개로 먼저 있다
            UserSettings.Load();
            UserSettings.Current.masterVolume = 0.5f; UserSettings.Current.defaultTimeScaleIndex = 1; UserSettings.Current.fullscreen = false;
            UserSettings.Save();

            // ── 2. 새 게임 — 타이틀에서는 저장하지 않고, 새 게임이 첫 저장을 만든다
            report.AppendLine("── 새 게임");
            var sessionA = new GameSession(config, catalog, 101);
            var saverA = new AutoSaver(sessionA) { Enabled = false };
            sessionA.NotifyCheckpoint(CheckpointReason.Calendar);
            ok &= Expect(report, !SaveService.Exists && saverA.SaveCount == 0, "타이틀(자동 저장 꺼짐)에서는 체크포인트가 서도 저장하지 않는다");
            ok &= Expect(report, !saverA.SaveNow() && !SaveService.Exists, "자동 저장이 꺼져 있으면 SaveNow도 저장하지 않는다(게이트는 AutoSaver가 쥔다)");

            saverA.Enabled = true;
            sessionA.NewGame(102);
            sessionA.NotifyCheckpoint(CheckpointReason.Calendar);
            LoadResult first = SaveService.TryLoad();
            ok &= Expect(report, first.Ok && first.Snapshot.calendar.year == 1 && first.Snapshot.calendar.missionIndex == 0 && first.Snapshot.profile.points == 0f,
                         "새 게임이 첫 저장을 만든다(1년차 · 포인트 0)");

            // ── 3. 몇 판 — 여름 · 겨울을 지나 새 해까지, 구매와 방화선 포함
            report.AppendLine("── 몇 판 (자동 저장이 따라온다)");
            sessionA.Profile.Earn(600000f);
            int fireEnded = 0, saves = 0;
            sessionA.Checkpoint += r => { if (r == CheckpointReason.FireEnded) fireEnded++; };
            saverA.Saved += _ => saves++;

            int guard = 0;
            bool bought = false;
            while (guard++ < 120000 && !(sessionA.Mission.Season.Year >= 2 && fireEnded >= 3 && bought))
            {
                CalendarStep step = Tick(sessionA);
                if (step == CalendarStep.EnterOffSeason) CarvePatch(sessionA, 40, 40, 30, 3);
                if (step != CalendarStep.None && !bought && sessionA.Mission.Season.Year >= 1 && step == CalendarStep.EnterOffSeason)
                {
                    sessionA.SyncShopYear();
                    bought = sessionA.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);
                    sessionA.NotifyCheckpoint(CheckpointReason.Purchase);
                }
            }
            ok &= Expect(report, guard < 120000, $"새 해까지 굴렸다(틱 {guard:N0}, 정산 {fireEnded}판, 연차 {sessionA.Mission.Season.Year}, 저장 {saves}회)");
            ok &= Expect(report, saverA.SaveCount == saves + 1, $"자동 저장 횟수({saverA.SaveCount})가 체크포인트 저장({saves}) + 새 게임 첫 저장 1과 맞는다");
            ok &= Expect(report, saverA.LastError == "", "자동 저장이 한 번도 실패하지 않았다");

            // 마지막 체크포인트가 판 도중이 아닌 곳에서 멈춘다 — 사용자가 창을 닫는 순간
            guard = 0;
            while (sessionA.Mission.Phase == MissionPhase.Active && guard++ < 40000) Tick(sessionA);
            // 사용자가 창을 닫기 전 마지막 순간의 상태를 저장하고(메뉴 「저장하고 타이틀로」), 그 상태를 기억한다.
            saverA.SaveNow();
            SortedDictionary<string, string> sigQuit = SessionSignature.Of(sessionA);
            bool quitInReport = sessionA.Mission.Phase == MissionPhase.Report;
            YearSummary lastYear = sessionA.Mission.LastYearSummary;
            ok &= Expect(report, lastYear != null && lastYear.Fires >= 1, $"한 해 요약이 나왔다(판 {lastYear?.Fires} · 잃은 땅 {lastYear?.LostCells} · 순직 {lastYear?.CrewDeaths} · 번 돈 {lastYear?.EarnedPoints:N0} · 산 것 {lastYear?.Purchases.Count}종)");

            // ── 4. 종료 → 재시작
            report.AppendLine("── 종료 → 재시작 → 이어하기");
            sessionA = null; saverA = null;   // 프로세스가 끝난다 — 메모리의 모든 것이 사라진다

            LoadResult onDisk = SaveService.TryLoad();
            ok &= Expect(report, onDisk.Ok, "다시 켠 타이틀에서 이어하기가 켜진다(저장을 읽었다)");
            if (!onDisk.Ok) return false;

            UserSettings.Load();
            ok &= Expect(report, F(UserSettings.Current.masterVolume) == F(0.5f) && UserSettings.Current.defaultTimeScaleIndex == 1 && !UserSettings.Current.fullscreen,
                         "설정이 재시작을 넘어 남는다(볼륨 0.5 · 2x · 창)");

            var sessionB = new GameSession(config, catalog, 202);   // 새 프로세스 — 발화 시드부터 다르다
            var saverB = new AutoSaver(sessionB) { Enabled = false };
            GameSession.ApplyResult applied = sessionB.Apply(onDisk.Snapshot, 303);
            saverB.Enabled = true;
            ok &= Expect(report, applied.Notice == "" && !applied.FirebreaksDropped, "같은 지도라 방화선이 그대로 불러와진다(경고 없음)");
            ok &= Expect(report, sessionB.IgnitionSeed == 303, "이어하기는 발화 시드를 새로 뽑는다(저장 값은 기록용)");

            List<string> after = SessionSignature.Diff(sigQuit, SessionSignature.Of(sessionB), coreOnly: quitInReport);
            ok &= Expect(report, after.Count == 0, "이어한 상태가 종료 직전과 항목별로 같다" + (quitInReport ? "(정산 중 종료 — 핵심 항목)" : "") + (after.Count > 0 ? " — " + string.Join(" | ", after) : ""));

            // ── 5. 이어한 게임이 실제로 굴러간다
            int fireBefore = sessionB.Mission.Ledger.Fires;
            guard = 0;
            int reached = 0;
            sessionB.Checkpoint += r => { if (r == CheckpointReason.FireEnded) reached++; };
            bool sawActive = false;
            while (guard++ < 60000 && reached < 1)
            {
                Tick(sessionB);
                if (sessionB.Mission.Phase == MissionPhase.Active) sawActive = true;
            }
            ok &= Expect(report, sawActive && reached >= 1 && sessionB.Mission.Ledger.Fires > fireBefore, "이어한 뒤 불이 나고 판이 끝나 장부가 이어서 오른다");

            // 판 도중에는 저장하지 않는다(메뉴 「저장하고 타이틀로」의 Active 동작)
            guard = 0;
            while (sessionB.Mission.Phase != MissionPhase.Active && guard++ < 60000) Tick(sessionB);
            if (sessionB.Mission.Phase == MissionPhase.Active)
            {
                byte[] bytes = File.ReadAllBytes(SaveService.SavePath);
                bool saved = saverB.SaveNow();
                ok &= Expect(report, !saved && BytesEqual(bytes, File.ReadAllBytes(SaveService.SavePath)), "판 도중 SaveNow는 저장하지 않고 마지막 자동 저장이 그대로 남는다");
            }
            else report.AppendLine("  · 판 도중 저장 검사를 건너뜀(다음 불이 안 났다)");

            // ── 6. 새 게임이 저장을 덮어쓴다
            report.AppendLine("── 새 게임이 저장을 덮어쓴다");
            sessionB.NewGame(404);
            sessionB.NotifyCheckpoint(CheckpointReason.Calendar);
            LoadResult overwritten = SaveService.TryLoad();
            ok &= Expect(report, overwritten.Ok && overwritten.Snapshot.calendar.year == 1 && overwritten.Snapshot.profile.points == 0f
                                 && overwritten.Snapshot.firebreaks.Length == 0 && overwritten.Snapshot.ledger.fires == 0,
                         "새 게임 뒤 저장은 1년차 · 포인트 0 · 방화선 0 · 장부 0 — 이전 게임 상태가 새지 않는다");

            // ── 7. 지도가 달라진 빌드에서 불러오기
            report.AppendLine("── 지도가 다른 저장");
            GameSnapshot foreign = JsonUtility.FromJson<GameSnapshot>(JsonUtility.ToJson(onDisk.Snapshot));
            foreign.world.mapSignature ^= 0x5A5A5A5A;
            var c = new GameSession(config, catalog, 9);
            GameSession.ApplyResult dropped = c.Apply(foreign, 10);
            ok &= Expect(report, dropped.FirebreaksDropped && dropped.Notice.Length > 0 && c.Grid.FirebreakCount == 0 && c.Profile.Points == foreign.profile.points,
                         "지도 서명이 다르면 방화선만 버리고 나머지(포인트 · 달력)는 불러온다");
            return ok;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static bool Expect(StringBuilder report, bool condition, string what)
        {
            report.AppendLine((condition ? "  ✔ " : "  ✘ ") + what);
            return condition;
        }
    }
}
