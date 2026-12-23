using System;
using System.Collections;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 빌드 자체 검사 <c>-m1selftest city-railway-shots</c>(2026-12-23 · 브랜치 claude/railway) — 사람이 눈으로 볼 캡처.
    ///   railway16 실행기 16 장면, railway16-moving 6초 뒤(뛰어드는 두 대가 다가가는 중), labels 고층 불 하나에 사다리차 1 · 급수차 2 · 소방차 2.
    /// </summary>
    public partial class FireSimRunner
    {
        private IEnumerator VerifyRailwayShots(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareRailwayAll(); }
            catch (Exception e) { check(false, "실행기 16 준비 실패: " + e.Message); yield break; }
            paused = true;   // 실행기와 같이 일시정지로 연다
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            check(RailwayAllReady(session.Buildings), $"실행기 16 — 소방차 {unitManager.Trucks.Count} · 급수차 {unitManager.WaterTenders.Count} · 사다리차 {unitManager.LadderTrucks[0].StatusText} · 뛰어들 두 대 → 낮은 불 {string.Join(" · ", railwayRunners.Select(q => $"{BuildingFires.DistanceTo(railwayHouse, q.Position) * config.CellSizeMeters:F0}m"))}");
            yield return new WaitForSecondsRealtime(1f);
            yield return CaptureM3Frame("railway16", check);
            Vector2[] start = railwayRunners.Select(q => q.Position).ToArray();
            paused = false;
            yield return new WaitForSecondsRealtime(1.2f);
            paused = true;
            float[] toward = railwayRunners.Select((q, i) => Vector2.Distance(start[i], railwayHouse.Center) - Vector2.Distance(q.Position, railwayHouse.Center)).ToArray();
            check(toward.All(t => t > .5f), $"재생하면 두 대가 스스로 다가간다 — 1초 남짓에 좁힌 거리 {string.Join(" · ", toward.Select(t => $"{t * config.CellSizeMeters:F0}m"))} · {string.Join(" · ", railwayRunners.Select(q => q.StatusText))}");
            yield return CaptureM3Frame("railway16-moving", check);
            paused = false;
            float arrive = Time.realtimeSinceStartup + 20f;
            while (Time.realtimeSinceStartup < arrive && !railwayRunners.All(q => q.LastSprayBuildingId == railwayHouse.Id))
            {
                if (railwayHouse.IsBurning) session.Buildings.SetIntensityForTest(railwayHouse, 40f);
                if (railwayTower.IsBurning) session.Buildings.SetIntensityForTest(railwayTower, 30f);
                unitManager.LadderTrucks[0].RefillForTest();
                yield return null;
            }
            paused = true;
            check(railwayRunners.All(q => q.LastSprayBuildingId == railwayHouse.Id), $"도착해서 낮은 건물 불을 직접 끈다 — {string.Join(" · ", railwayRunners.Select(q => q.StatusText))}");
            yield return CaptureM3Frame("railway16-arrived", check);
            paused = false;

            // ── 불 글씨와 이름표 — 사다리차 1 · 급수차 2 · 소방차 2가 한 고층 불에 ──
            PerfNewGame();
            try { PrepareRailwayAll(); }
            catch (Exception e) { check(false, "실행기 16 준비 실패(2): " + e.Message); yield break; }
            LadderTruck ladder = unitManager.LadderTrucks[0];
            var tankers = unitManager.WaterTenders.Cast<FireTruck>().ToList();
            var pumpers = unitManager.Trucks.Take(2).Cast<FireTruck>().ToList();
            foreach (FireTruck q in tankers.Concat(pumpers))
            {
                unitManager.SelectOnly(q);
                unitManager.CommandAt(grid, Vector2Int.FloorToInt(ladder.Position), true, out _, null, ladder);
            }
            unitManager.SelectOnly(null);
            timeScaleIndex = 2;
            float deadline = Time.realtimeSinceStartup + 120f;
            bool Arrived() => tankers.Concat(pumpers).All(q => q.Velocity.sqrMagnitude < 1e-8f && Vector2.Distance(q.Position, ladder.Position) <= config.LadderSupplyRangeCells + .5f);
            while (Time.realtimeSinceStartup < deadline && !Arrived())
            {
                if (railwayTower.IsBurning) session.Buildings.SetIntensityForTest(railwayTower, 40f);
                ladder.RefillForTest();
                yield return null;
            }
            timeScaleIndex = 0;
            cameraYaw = 0f;
            zoomVisibleCells = 10f;
            CenterCameraOn(Vector2Int.FloorToInt(ladder.Position));
            yield return new WaitForSecondsRealtime(1.5f);
            paused = true;
            yield return new WaitForSecondsRealtime(.5f);
            yield return CaptureM3Frame("labels", check);
            // 여러 확대에서 — 「비켜 가기 전 자리」가 이름표를 덮는 구도를 찾아, 실제 자리는 안 덮는지 본다.
            var lines = new System.Collections.Generic.List<string>();
            int hidden = 0, wouldHide = 0;
            bool shot = false;
            foreach (float zoom in new[] { 10f, 16f, 22f, 28f, 36f, 48f })
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(Vector2Int.FloorToInt(ladder.Position));
                yield return new WaitForSecondsRealtime(.8f);
                int before = BuildingFireBarWantedRects.Sum(bar => unitLabelBlocks.Count(label => label.Overlaps(bar)));
                int after = BuildingFireBarRects.Sum(bar => unitLabelBlocks.Count(label => label.Overlaps(bar)));
                wouldHide += before;
                hidden += after;
                lines.Add($"{zoom:F0}칸 {before}→{after}(이름표 {unitLabelBlocks.Count})");
                if (before > 0 && !shot) { shot = true; yield return CaptureM3Frame("labels-dodge", check); }
            }
            check(Arrived() && wouldHide > 0 && hidden == 0, $"불 글씨와 이름표 겹친 쌍(비키기 전 → 후) — {string.Join(" · ", lines)}");
            paused = false;
            UserSettings.Current.testMode = false;
        }
    }
}
