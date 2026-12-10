using System;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Debug = UnityEngine.Debug;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 정산 멈춤 측정 — 불을 1~2게임분 안에 잡고 4배속 · 8배속으로 정산할 때 한 프레임(러너와 같은 틱 누적)이 메인 스레드를
    /// 얼마나 붙드는지 잰다. 방치 그림자는 실제처럼 워커에서 돈다(<see cref="NeglectShadow.Synchronous"/>를 끈다).
    ///
    /// <b>이 파일은 이번 수정 전에도 있던 공개 API만 쓴다</b> — 수정 전 코드에 이 파일만 넣어 돌리면 정산 프레임이 그림자를 기다려
    /// 실패하는 것을 보일 수 있다(「추가한 검사가 수정 전 코드에서 실패하는지」). 나머지 검사는 <c>SettleFreezeProbes</c>.
    ///
    /// 배치모드는 화면이 없어 프레임이 실제 시간보다 빨리 돈다 — 그림자가 정산 전에 끝날 수 없는 <b>가장 나쁜 경우</b>를 잰다.
    /// </summary>
    public static class SettleFreezeTiming
    {
        public const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";
        public const string ShopPath = "Assets/_Project/Data/ShopCatalog.asset";
        public const double FrameBudgetMs = 50.0;
        private const double FrameSeconds = 1.0 / 60.0;

        public struct Result
        {
            public bool Settled;
            public float SettleGameMinutes;
            public double SettleFrameMs, IgnitionFrameMs, MaxOtherFrameMs;
            public int Frames;
        }

        [MenuItem("Tools/ProjectBushfire/Probe Settle Freeze (timing)")]
        public static void RunTimingProbe()
        {
            var report = new StringBuilder("[정산 멈춤 측정] 불을 약 1게임분에 끄고 4·8배속 프레임으로 정산 — 그림자는 워커에서\n");
            bool ok = CheckTiming(report);
            Finish(report, ok);
        }

        /// <summary>4배속 · 8배속을 잰다. 통과 = 정산 프레임과 발화 프레임 밖의 모든 프레임이 50ms 미만이고 불이 2게임분 안에 정산됐다.</summary>
        public static bool CheckTiming(StringBuilder report)
        {
            bool previous = NeglectShadow.Synchronous;
            NeglectShadow.Synchronous = false;
            bool ok = true;
            try
            {
                foreach (float speed in new[] { 4f, 8f })
                {
                    ClearShadowCache();
                    SimConfig config = NewConfig();
                    var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
                    using var session = new GameSession(config, catalog, 4100 + (int)speed);
                    // 게임 러너와 같이 정산 확정을 미루게 한다. 수정 전 코드에는 이 속성이 없어 그대로 기다린다(반사로 켠다 — 두 코드에서 다 컴파일).
                    typeof(GameSession).GetProperty("DeferSettlements")?.SetValue(session, true);
                    Result r = Run(session, speed);
                    bool pass = r.Settled && r.SettleGameMinutes <= 2.0f && r.SettleFrameMs < FrameBudgetMs && r.MaxOtherFrameMs < FrameBudgetMs;
                    ok &= pass;
                    report.AppendLine($"  {(pass ? "✔" : "✘")} {speed:F0}배속 — 정산 게임 {r.SettleGameMinutes:F2}분 · 정산 프레임 {r.SettleFrameMs:F2}ms · " +
                                      $"그 밖 최장 {r.MaxOtherFrameMs:F2}ms · 발화 프레임 {r.IgnitionFrameMs:F2}ms(기준 밖 · 참고) · 프레임 {r.Frames}");
                    UnityEngine.Object.DestroyImmediate(config);
                }
            }
            finally { NeglectShadow.Synchronous = previous; }
            return ok;
        }

        /// <summary>러너와 같은 방식으로 프레임마다 틱을 누적해 돌린다. 불이 1게임분을 타면 모든 연소 셀에 물을 부어 끈다.</summary>
        public static Result Run(GameSession session, float speed)
        {
            SimConfig config = session.Config;
            float step = config.TickInterval;
            float perFrame = (float)(FrameSeconds * config.PlaybackRate * speed);
            int tickCap = 8 * Mathf.Max(1, Mathf.CeilToInt(config.PlaybackRate * speed));
            float accumulator = 0f;
            var result = new Result { MaxOtherFrameMs = 0 };
            int settledFrame = -1;
            var sw = new Stopwatch();
            Action publish = () => { };

            for (int frame = 0; frame < 20000; frame++)
            {
                Mission mission = session.Mission;
                if (mission.Phase == MissionPhase.Active && mission.ElapsedGameMinutes >= 1f) Douse(session.Grid);
                MissionPhase before = mission.Phase;

                sw.Restart();
                accumulator += perFrame;
                int ticks = 0;
                bool settledNow = false, ignitedNow = false;
                while (accumulator >= step && ticks < tickCap)
                {
                    accumulator -= step;
                    ticks++;
                    MissionPhase phase = session.Mission.Phase;
                    float elapsed = session.Mission.ElapsedGameMinutes;
                    session.Advance(step, null, publish);
                    if (phase == MissionPhase.Active && session.Mission.Phase != MissionPhase.Active)
                    {
                        settledNow = true;
                        result.SettleGameMinutes = elapsed + step * config.FireTimeScale / 60f;
                    }
                    if (phase != MissionPhase.Active && session.Mission.Phase == MissionPhase.Active) ignitedNow = true;
                }
                sw.Stop();
                double ms = sw.Elapsed.TotalMilliseconds;
                result.Frames = frame + 1;

                if (settledNow)
                {
                    result.Settled = true;
                    result.SettleFrameMs = ms;
                    settledFrame = frame;
                }
                else if (ignitedNow) result.IgnitionFrameMs = ms;
                else if (before == MissionPhase.Active || settledFrame >= 0) result.MaxOtherFrameMs = Math.Max(result.MaxOtherFrameMs, ms);

                // 정산 뒤 60프레임(실시간 1초)까지 본다 — 정산 다음 프레임들이 붙잡히지 않는지.
                if (settledFrame >= 0 && frame - settledFrame >= 60) break;
            }
            return result;
        }

        /// <summary>타는 셀 전부에 큰 물을 붓는다(단계 진압 규칙 그대로 — 한 번에 바닥까지 내려가 꺼진다).</summary>
        public static void Douse(FireGrid grid)
        {
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    CellState state = grid.GetCell(x, y).state;
                    if (state == CellState.Burning || state == CellState.Igniting || state == CellState.Smouldering)
                        grid.ApplySuppressionWater(x, y, 1_000_000f);
                }
        }

        /// <summary>실제 설정 복사본 — 비화 · 강도 표본 로그만 끈다(방치 그림자 비율 · 판 제한 · 계절은 애셋 그대로).</summary>
        public static SimConfig NewConfig(Action<SerializedObject> tweak = null)
        {
            var source = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            SimConfig config = UnityEngine.Object.Instantiate(source);
            var so = new SerializedObject(config);
            so.FindProperty("intensitySampleLogCount").intValue = 0;
            so.FindProperty("macroSpreadLogInterval").floatValue = 0f;
            so.FindProperty("spotFireEnabled").boolValue = false;
            tweak?.Invoke(so);
            so.ApplyModifiedPropertiesWithoutUndo();
            return config;
        }

        /// <summary>그림자 캐시를 비운다 — 같은 불이 캐시에 있으면 그림자가 즉시 끝나 확정 대기를 못 잰다.</summary>
        public static void ClearShadowCache()
        {
            FieldInfo field = typeof(NeglectShadow).GetField("cache", BindingFlags.NonPublic | BindingFlags.Static);
            object cache = field?.GetValue(null);
            cache?.GetType().GetMethod("Clear")?.Invoke(cache, null);
        }

        public static void Finish(StringBuilder report, bool ok)
        {
            report.AppendLine(ok ? "▶ 통과" : "▶ 실패");
            if (ok) Debug.Log(report.ToString());
            else
            {
                Debug.LogError(report.ToString());
                if (Application.isBatchMode) EditorApplication.Exit(1);
            }
        }
    }
}
