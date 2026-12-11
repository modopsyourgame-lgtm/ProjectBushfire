using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Bushfire.Diagnostics;
using Bushfire.Game;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Bushfire
{
    /// <summary>
    /// <c>-m1selftest title-ready</c> — 타이틀의 「준비 중…」(2026-12-11 사용자 결정). 실제 마우스로 누른다: 바깥 도구
    /// <c>tools/click_receipt_ui.ps1 -Steps early,ready -ReadyFile title_ready.txt</c>가 이 검사가 적는 「새 게임」 버튼 자리를 누른다.
    /// ① 글자 미리 그리기 중(「준비 중…」이 보일 때) 누르면 아무 일도 없다 ② 끝나면 「준비 중…」이 사라지고 누르면 새 게임이 시작된다
    /// ③ 준비 시간(실행 뒤 실시간)과 새 게임 직후 첫 프레임을 잰다.
    /// </summary>
    public partial class FireSimRunner
    {
        private IEnumerator VerifyTitleReady(Action<bool, string> check, StringBuilder log)
        {
            string ready = Path.Combine(SaveService.Directory, "title_ready.txt");
            string Line(string step) => string.Format(CultureInfo.InvariantCulture, "{0} {1:F0} {2:F0} {3:F0} {4:F0}", step,
                titleNewGameScreenRect.x, titleNewGameScreenRect.y, titleNewGameScreenRect.width, titleNewGameScreenRect.height);
            float deadline = Time.realtimeSinceStartup + 120f;

            check(shellMode == ShellMode.Title && !HudGlyphsWarm, $"실행 직후 타이틀 · 글자 준비 중 ({warmGlyphIndex}자 잼)");
            while (titleNewGameScreenRect.width <= 0f && Time.realtimeSinceStartup < deadline) yield return null;
            check(titleReadyNoticeShown, "준비 중에는 「준비 중…」이 보인다");

            // ① 준비 중 클릭 — 실제 마우스 누름이 준비 중에 들어오는지 본다.
            File.WriteAllText(ready, Line("early"));
            bool pressedWhileWarming = false;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < deadline)
            {
                if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame) { pressedWhileWarming = true; break; }
                yield return null;
            }
            for (int i = 0; i < 5; i++) yield return null;
            check(pressedWhileWarming && shellMode == ShellMode.Title && !confirmNewGame,
                pressedWhileWarming ? "준비 중에 「새 게임」을 실제로 눌러도 타이틀에 남는다" : "준비 중 클릭이 들어오기 전에 준비가 끝났다 — 이 판은 ①을 못 봤다");

            // ② 준비 끝
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < deadline) yield return null;
            float readyAt = Time.realtimeSinceStartup;
            yield return null; yield return null;
            check(HudGlyphsWarm && !titleReadyNoticeShown, $"준비가 끝나면 「준비 중…」이 사라진다 — 실행 뒤 {readyAt:F2}초 · 글자 {warmGlyphs?.Length ?? 0}자 · 잰 시간 합 {warmGlyphMs:F0}ms");

            var frames = new List<(int frame, double ms)>();
            void OnFrame(LongFrameSample sample) { if (shellMode == ShellMode.Playing) frames.Add((sample.Frame, sample.Milliseconds)); }
            LongFrameRecorder.FrameCompleted += OnFrame;
            try
            {
                File.WriteAllText(ready, Line("ready"));
                while (shellMode == ShellMode.Title && Time.realtimeSinceStartup < deadline) yield return null;
                check(shellMode == ShellMode.Playing, "준비가 끝난 뒤 「새 게임」을 실제로 누르면 게임이 시작된다");
                for (int i = 0; i < 30; i++) yield return null;
            }
            finally { LongFrameRecorder.FrameCompleted -= OnFrame; }

            // frames[0] = 「새 게임」을 누른 프레임(새 게임을 만드는 불러오기 프레임 — 전에는 남은 글자 재기까지 겹쳐 1,711.9ms였다),
            // frames[1] = 그 다음 첫 플레이 프레임(M3 정리 1단계의 「새 게임 직후 첫 프레임 54~65ms」와 같은 자리).
            double start = frames.Count > 0 ? frames[0].ms : double.NaN, first = frames.Count > 1 ? frames[1].ms : double.NaN, worst = 0d;
            for (int i = 1; i < frames.Count; i++) worst = Math.Max(worst, frames[i].ms);
            check(frames.Count > 1, $"새 게임 시작(불러오기) 프레임 {start:F2}ms · 그 다음 첫 플레이 프레임 {first:F2}ms · 뒤 {frames.Count - 1}프레임 최장 {worst:F2}ms (참고 — 전 시작 프레임 1,711.9ms · 첫 플레이 프레임 54~65ms)");
            log.AppendLine($"  · 글자 준비 {readyAt:F2}초 · 시작 프레임 {start:F2}ms · 첫 플레이 프레임 {first:F2}ms");
        }
    }
}
