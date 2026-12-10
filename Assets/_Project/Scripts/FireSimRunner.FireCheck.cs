using Bushfire.Diagnostics;
using Bushfire.Game;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private void OpenFireAppearanceCheck()
        {
            // GarageQuickCheck has already loaded an isolated standby save. Enter the actual
            // incident state before laying out the visual sample so ordinary play can resume.
            CalendarState calendar = session.Capture().calendar;
            calendar.armed = true;
            float untilIgnition = config.IgnitionIntervalGameMinutes * 60f / config.FireTimeScale;
            calendar.phaseClock = Mathf.Max(0f, untilIgnition - config.TickInterval * .5f);
            mission.ImportCheckpoint(calendar);
            TickOnce(config.TickInterval);
            if (mission.Phase != MissionPhase.Active)
            {
                Debug.LogError("[화재 모습 확인] 시험 화재가 발화하지 않았습니다.");
                return;
            }

            Vector2Int boundary = MixedTerrainBoundary();
            int burning = FireAppearanceFixture.PlaceFire(grid, config, mixedFuel: true, center: boundary);
            if (unitManager.Trucks.Count > 0)
                PlaceReadabilityTruck(unitManager.Trucks[0], (Vector2)boundary + new Vector2(-3.5f, -2.5f));
            zoomVisibleCells = 48f;
            CenterCameraOn(boundary);
            paused = true;
            toastUntil = 0f;
            Debug.Log($"[화재 모습 확인] 6년 차 예시 · 숲/관목/초지 경계 {boundary} · 발화 진행 중 · 연소 {burning:N0}셀 · 일시정지");
        }

    }
}
