using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 도시 조작(2026-12-14 사용자 플레이) — 일시정지하면 화면 속 움직임도 멈춘다 · 사거리 · 건물을 찍으면 그 건물로 · 정확한 지점 이동.
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>
        /// 표시 애니메이션 시계를 민다 — 일시정지 · 메뉴면 0, 아니면 배속만큼(상한 <see cref="Sim.SimConfig.VisualAnimationMaxRate"/>).
        /// 상점 · 업그레이드 창이 열려 시간이 1배로 흐르면 애니메이션도 1배로 흐른다(옛 규칙 그대로 — <see cref="CurrentTimeScale"/>가 정한다).
        /// 옛 자체 검사(<c>-m1selftest</c>)는 일시정지해 둔 채 불꽃이 자라기를 기다려 캡처하므로 예전처럼 실제 시간을 쓴다 — 새 검사 <c>city-control</c>만 이 시계를 쓴다.
        /// </summary>
        private void DriveAnimationClock()
        {
            if (selfTestMode != null && selfTestMode != "city-control") return;
            float rate = ShellBlocksGame || paused ? 0f : Mathf.Min(CurrentTimeScale, config.VisualAnimationMaxRate);
            gridRenderer.AdvanceAnimationClock(Time.unscaledDeltaTime * rate);
        }
    }
}
