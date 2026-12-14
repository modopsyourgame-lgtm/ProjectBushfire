using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>
        /// 도시 조작(2026-12-14) 화면 검사 · 캡처 — <c>-m1selftest city-control</c>.
        /// ① 일시정지하면 불꽃 · 연기 · 마을 차와 사람 · 장비 위치가 그대로(카메라는 움직인다) · 다시 흐르면 움직인다 · 배속 상한.
        /// </summary>
        private IEnumerator VerifyCityControl(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            BuildingFires fires = session.Buildings;
            CityLayout city = session.City;
            check(fires != null && city != null, "도시 지도");
            if (fires == null || city == null) yield break;
            fires.ScheduleFirstFire(-1f);
            Vector2Int hq = unitManager.Station.Cell;

            // ── ① 일시정지 ────────────────────────────────────────────────
            Building burning = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low &&
                    Vector2.Distance(b.Center, hq) is > 18f and < 40f)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).First();
            fires.IgniteForTest(burning);
            fires.SetIntensityForTest(burning, 70f);
            // 숲 칸 하나에도 불(땅 불꽃 · 연기) — 도시 밖 가장 가까운 탈 수 있는 칸.
            Vector2Int forest = Enumerable.Range(0, grid.Height).SelectMany(y => Enumerable.Range(0, grid.Width).Select(x => new Vector2Int(x, y)))
                .Where(c => !grid.InCityCell(c.x, c.y) && grid.GetCell(c.x, c.y).fuelAmount > 0f && !grid.IsRoad(c.x, c.y) && grid.GetCell(c.x, c.y).state == CellState.Unburnt)
                .OrderBy(c => Vector2.Distance(c, city.Center)).First();
            grid.TryIgnite(forest.x, forest.y);
            paused = false;
            timeScaleIndex = 0;
            zoomVisibleCells = 36f;
            CenterCameraOn(Vector2Int.FloorToInt(burning.Center));
            yield return new WaitForSecondsRealtime(2.5f);

            paused = true;
            yield return null;
            yield return null;
            var before = PauseSnapshot();
            Vector3 cameraBefore = viewCamera.transform.position;
            CenterCameraOn(Vector2Int.FloorToInt(burning.Center) + new Vector2Int(6, 0));   // 카메라 조작은 일시정지 중에도 된다
            yield return new WaitForSecondsRealtime(1.5f);
            var after = PauseSnapshot();
            check(before.anim == after.anim && Math.Abs(before.signature - after.signature) < 1e-6,
                $"일시정지 1.5초 — 표시 시계 {before.anim:F3} → {after.anim:F3} · 불 표현 상태 {before.signature:F4} → {after.signature:F4}");
            check(before.traffic.Count > 0 && before.traffic.SequenceEqual(after.traffic),
                $"일시정지 — 마을 차 · 사람 {before.traffic.Count}명 위치 그대로({(before.traffic.SequenceEqual(after.traffic) ? "같음" : "달라짐")})");
            check(before.units.SequenceEqual(after.units), $"일시정지 — 장비 {before.units.Count}대 위치 그대로");
            check((viewCamera.transform.position - cameraBefore).sqrMagnitude > 1f, "일시정지 중에도 카메라는 움직인다");

            paused = false;
            yield return new WaitForSecondsRealtime(1f);
            var resumed = PauseSnapshot();
            check(resumed.anim > after.anim + .5f && !resumed.traffic.SequenceEqual(after.traffic),
                $"다시 흐르면 움직인다 — 표시 시계 +{resumed.anim - after.anim:F2}초 · 마을 차 · 사람 위치 바뀜");

            // 배속 상한 — 8배속이어도 표시 애니메이션은 상한(4배)까지만.
            timeScaleIndex = 3;
            float animStart = gridRenderer.AnimationTime, realStart = Time.realtimeSinceStartup;
            yield return new WaitForSecondsRealtime(1f);
            float rate = (gridRenderer.AnimationTime - animStart) / (Time.realtimeSinceStartup - realStart);
            check(rate > config.VisualAnimationMaxRate * .8f && rate < config.VisualAnimationMaxRate * 1.1f,
                $"8배속에서 표시 애니메이션 {rate:F2}배(상한 {config.VisualAnimationMaxRate:F0}배)");
            timeScaleIndex = 0;
            paused = true;
        }

        private (float anim, double signature, List<Vector2> traffic, List<Vector2> units) PauseSnapshot()
        {
            var samples = new List<VillageTraffic.Sample>();
            gridRenderer.TrafficVisuals?.CollectDrawn(samples);
            return (gridRenderer.AnimationTime, gridRenderer.AnimationSignature(),
                samples.Select(s => s.Position).ToList(),
                unitManager.Units.Where(u => !u.Lost).Select(u => u.Position).ToList());
        }
    }
}
