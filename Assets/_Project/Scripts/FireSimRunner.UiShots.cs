using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// <c>-m1selftest ui-shots</c> — 2026-12-11 UI 개편(HANDOFF 4절)의 캡처 · 배치 검사. 2년 차 여름 · 불 둘 · 본부 · 소방서 1 · 헬기장 보유 · 포인트 넉넉한
    /// 확인용 상태를 스스로 만들고(<see cref="PrepareUiSummerScenario"/>) 화면을 PNG로 남긴다. 해상도는 <c>-screen-width/-screen-height</c>.
    /// 캡처 파일은 저장 폴더의 <c>shots/ui-*.png</c>가 아니라 <c>SaveService.Directory</c> 바로 아래에 남는다(<see cref="CaptureM3Frame"/>과 같다).
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>확인용 ① — 2년 차 여름, 불 둘, 본부 · 소방서 1 · 헬기장 보유, 포인트 넉넉.</summary>
        private void PrepareUiSummerScenario()
        {
            profile.Earn(900000f);
            mission.Season.ImportState(Season.Fire, 2, 0f);
            session.SyncShopYear();
            PrepareM3Region();   // 소방서 1 인수
            foreach (UpgradeKind kind in new[] { UpgradeKind.LightHeli, UpgradeKind.ExtraTruck })
                profile.TryBuy(kind, out _);
            session.TryBuyAirStation(FireStation.FirstAirStation, out string airNotice);
            Debug.Log($"[UI 확인] 헬기장: {airNotice}");
            SimConfig.DebugForceSimultaneous = config.MaxSimultaneousIgnitionsAtYear(2);
        }

        private IEnumerator VerifyUiShots(Action<bool, string> check)
        {
            StartNewGame();
            SetSituationTipsDisabled(true);
            PrepareUiSummerScenario();
            RebuildForNewFire();
            paused = false;
            timeScaleIndex = 0;
            for (int i = 0; i < 3000 && mission.Phase != MissionPhase.Active; i++) TickOnce(config.TickInterval);
            check(mission.Phase == MissionPhase.Active, "확인용 ① 불이 붙었다");
            for (int i = 0; i < 40; i++) TickOnce(config.TickInterval);
            var trucks = unitManager.Trucks.Where(t => !t.Lost).Take(2).ToList();
            foreach (FireTruck truck in trucks) unitManager.ToggleSelection(truck);
            if (trucks.Count > 0) trucks[0].DrainForTest();
            PublishPlacementNotice(0, new List<string> { "소방차 2대" });
            CenterCameraOn(mission.IgnitionCell);
            paused = true;
            yield return new WaitForSecondsRealtime(.5f);
            yield return CaptureM3Frame($"ui-main-{Screen.width}x{Screen.height}", check);
        }
    }
}
