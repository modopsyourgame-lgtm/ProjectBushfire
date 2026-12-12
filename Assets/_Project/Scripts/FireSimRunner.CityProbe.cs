using System;
using System.Collections;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 도시 화재 1단계 Windows 자체 검사(2026-12-12). <c>-m1selftest city-winter</c> — ⑨ 겨울 건물 불과 16배속 자동 해제.
    /// 실제 러너(배속 · 알림 · 상단 바 단추)를 그대로 쓴다.
    /// </summary>
    public partial class FireSimRunner
    {
        private IEnumerator VerifyCityWinter(Action<bool, string> check)
        {
            StartNewGame();
            check(session.CityFires && session.Buildings != null, "도시 화재 규칙으로 새 게임");
            mission.BeginOffSeason();
            RebuildForNewFire();
            BuildingFires fires = session.Buildings;
            foreach (Building b in fires.All.Where(b => b.IsBurning).ToList()) fires.SetIntensityForTest(b, 0f);
            paused = false;
            ClearIncidentMessages();

            int winterButton = timeScaleOptions.Length;
            SelectPlaybackSpeed(winterButton);
            check(InWinter && !WinterFastForwardBlocked && CurrentTimeScale == WinterFastForward, $"불이 없는 겨울에는 16배속 (배속 {CurrentTimeScale:F0})");

            Vector2Int hq = unitManager.Station.Cell;
            Building target = fires.All.First(b => b.CanIgnite && b.Height == BuildingHeight.Low &&
                Vector2.Distance(b.Center, hq) > 20f && Vector2.Distance(b.Center, hq) < 45f);
            int noticesBefore = placementNotices.Count;
            fires.IgniteForTest(target);
            check(CurrentTimeScale == 1f && !winterFastForwardSelected && timeScaleIndex == 0,
                $"16배속 중 건물에 불이 나면 1배속으로 (배속 {CurrentTimeScale:F0})");
            check(placementNotices.Count == noticesBefore + 1 && placementNotices[^1].Text == WinterFastForwardStoppedText,
                $"1배속으로 돌아왔다는 알림 「{(placementNotices.Count > 0 ? placementNotices[^1].Text : "")}」");

            toastText = "";
            SelectPlaybackSpeed(winterButton);
            check(CurrentTimeScale == 1f && WinterFastForwardBlocked && toastText == WinterFastForwardBlockedText,
                $"불이 타는 동안은 16배속을 못 고른다 — 「{toastText}」");

            zoomVisibleCells = 30f;
            CenterCameraOn(Vector2Int.FloorToInt(target.Center));
            fires.SetIntensityForTest(target, 70f);
            for (int i = 0; i < 30; i++) TickOnce(config.TickInterval);
            yield return new WaitForSecondsRealtime(.6f);
            yield return null;
            yield return new WaitForEndOfFrame();
            check(DrawnBuildingFireBars >= 1, $"겨울 건물 불 위에 세기 막대 ({DrawnBuildingFireBars}개)");
            yield return CaptureM3Frame("city-winter-fire", check);

            fires.SetIntensityForTest(target, 0f);
            check(!WinterFastForwardBlocked, "불이 꺼지면 다시 고를 수 있다");
            SelectPlaybackSpeed(winterButton);
            check(CurrentTimeScale == WinterFastForward, $"끈 뒤 16배속 (배속 {CurrentTimeScale:F0})");
        }
    }
}
