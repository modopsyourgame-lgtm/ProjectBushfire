using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Bushfire.Diagnostics;
using Bushfire.Game;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 백그라운드 자동 저장 검사(2026-12-11 사용자 결정 · M3 정리 판단 목록 5).
    /// <c>autosave-frame</c> — 연차 6 저장(<c>save.json</c> 픽스처 — 실행기 IgnitionCheck의 armed.json)을 이어해 체크포인트를 여러 번 세우고
    /// 그 프레임의 길이와 구간을 잰다. <c>save-interrupt</c> — 백그라운드 저장이 임시 파일을 절반 썼을 때 바깥 실행기가 프로세스를 강제로 끈다
    /// (<c>save_interrupt_ready.txt</c>가 신호). 다시 띄운 둘째 실행이 기존 저장이 그대로인지 본다.
    /// </summary>
    public partial class FireSimRunner
    {
        private const int AutosaveFrameTrials = 8;

        private IEnumerator VerifyAutosaveFrame(Action<bool, string> check, StringBuilder log)
        {
            ContinueGame();
            check(shellMode == ShellMode.Playing && mission.Season.Year == 6 && mission.Phase == MissionPhase.Standby,
                $"연차 6 저장을 이어했다 ({mission.Season.Year}년차 · {mission.Phase})");
            if (shellMode != ShellMode.Playing) yield break;
            for (int i = 0; i < 30; i++) yield return null;

            bool trigger = false;
            // 구간 시간은 FrameCompleted 안에서만 유효하다(기록기가 다음 프레임에 다시 쓴다) — 그 자리에서 복사한다.
            var autosaveFrames = new List<(double ms, double save, double json, double io)>();
            double worstOther = 0d;
            void OnFrame(LongFrameSample sample)
            {
                if (trigger)
                {
                    autosaveFrames.Add((sample.Milliseconds, sample.MillisecondsFor(LongFrameSection.Autosave),
                        sample.MillisecondsFor(LongFrameSection.SaveJson), sample.MillisecondsFor(LongFrameSection.SaveIO)));
                    trigger = false;
                }
                else worstOther = Math.Max(worstOther, sample.Milliseconds);
            }
            int savesBefore = autoSaver.SaveCount;
            LongFrameRecorder.FrameCompleted += OnFrame;
            try
            {
                for (int i = 0; i < AutosaveFrameTrials; i++)
                {
                    session.NotifyCheckpoint(CheckpointReason.Calendar);   // 실제 자동 저장과 같은 길(AutoSaver.OnCheckpoint)
                    trigger = true;
                    for (int f = 0; f < 40; f++) yield return null;
                }
                SaveService.WaitForBackgroundSaves();
                for (int f = 0; f < 3; f++) yield return null;
            }
            finally { LongFrameRecorder.FrameCompleted -= OnFrame; }

            double worst = 0d, sum = 0d;
            var lines = new StringBuilder();
            foreach (var s in autosaveFrames)
            {
                worst = Math.Max(worst, s.ms); sum += s.ms;
                lines.Append($" {s.ms:F1}(저장 {s.save:F1} · JSON {s.json:F1} · 파일 {s.io:F1})");
            }
            log.AppendLine($"  · 자동 저장 프레임 ms:{lines}");
            LoadResult saved = SaveService.TryLoad();
            check(autosaveFrames.Count == AutosaveFrameTrials && autoSaver.SaveCount > savesBefore && saved.Ok && saved.Snapshot.calendar.year == 6,
                $"체크포인트 {AutosaveFrameTrials}회 모두 저장(저장 {autoSaver.SaveCount - savesBefore}회 · 밀린 요청 누계 {SaveService.BackgroundSavesSuperseded}) · 저장 파일 연차 {(saved.Ok ? saved.Snapshot.calendar.year : 0)}");
            check(worst <= 50d, $"자동 저장 프레임 최장 {worst:F2}ms · 평균 {(autosaveFrames.Count > 0 ? sum / autosaveFrames.Count : 0):F2}ms (기준 50ms · 전 45.29ms) · 그 밖 프레임 최장 {worstOther:F2}ms");
        }

        private IEnumerator VerifySaveInterrupt(Action<bool, string> check, StringBuilder log)
        {
            string expectedPath = Path.Combine(SaveService.Directory, "save_interrupt_expected.txt");
            string readyPath = Path.Combine(SaveService.Directory, "save_interrupt_ready.txt");
            string tmp = SaveService.SavePath + ".tmp";

            if (File.Exists(expectedPath))
            {
                // 둘째 실행 — 강제 종료 뒤
                string expected = File.ReadAllText(expectedPath).Trim();
                LoadResult loaded = SaveService.TryLoad();
                string hash = File.Exists(SaveService.SavePath) ? HashFile(SaveService.SavePath) : "(없음)";
                bool partialTmp = File.Exists(tmp) && !SaveService.Parse(File.ReadAllText(tmp)).Ok;
                check(partialTmp, $"강제 종료가 쓰기 도중에 걸렸다 — 반쯤 쓴 임시 파일이 남았다 ({(File.Exists(tmp) ? new FileInfo(tmp).Length : 0)}바이트)");
                check(loaded.Ok && hash == expected, $"기존 저장이 그대로다 — 읽기 {loaded.Status} · 해시 {(hash == expected ? "같음" : "다름")}");
                yield break;
            }

            StartNewGame();
            SaveService.WaitForBackgroundSaves();
            check(File.Exists(SaveService.SavePath), "새 게임 저장이 있다");
            File.WriteAllText(expectedPath, HashFile(SaveService.SavePath));
            profile.Earn(12345f);   // 다음 저장이 내용이 다르게
            SaveService.TestPartialWritePauseMs = 120000;
            SaveService.SaveInBackground(session.Capture(), null);
            float deadline = Time.realtimeSinceStartup + 30f;
            while (!(File.Exists(tmp) && new FileInfo(tmp).Length > 0) && Time.realtimeSinceStartup < deadline) yield return null;
            check(File.Exists(tmp), "백그라운드 저장이 임시 파일을 쓰는 중이다");
            File.WriteAllText(readyPath, "kill now");
            log.AppendLine("  · 바깥 실행기가 지금 프로세스를 강제로 끈다 — 끄지 않으면 시간 제한으로 실패한다");
            while (true) yield return null;
        }

        private static string HashFile(string path)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }
    }
}
