using System;
using System.Collections;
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
        /// 불 빈도 · 소방차 거리 · 겹침 ④ 성능(2026-12-17) — 건물 불 12채가 동시에 타고 소방차 8대가 건물마다 붙어 뿌리는 장면을
        /// 1920×1080 · 그래픽 「보통」으로 1배속 중앙값 · 8배속 P95를 잰다(목표 20ms · 50ms). 소방차 8대는 시험 전용으로 기본 대수를 5로 올려(메모리만)
        /// 증차 3대를 더한 값이다 — 상점 상한은 6대다. 불은 이 검사가 계속 다시 붙여(세기 60) 장면이 안 꺼진다.
        /// </summary>
        private IEnumerator VerifyFirePacePerf(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            SetPrivate(config, "truckCount", 5);
            StartNewGame();
            SetSituationTipsDisabled(true);
            UserSettings.Current.graphicsQuality = 1;
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(5_000_000f);
            ShopItem truckItem = shopCatalog.Find(UpgradeKind.ExtraTruck);
            for (int guard = 0; guard < 8 && profile.TruckCountFor(config) < 8; guard++) if (!BuyItem(truckItem)) break;
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();
            check(unitManager.Trucks.Count >= 8, $"소방차 {unitManager.Trucks.Count}대(목표 8대)");

            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            var picked = new System.Collections.Generic.List<Building>();
            foreach (Building b in fires.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, hq) is >= 10f and <= 45f)
                         .OrderBy(b => fires.BlockOf(b.Id) * 7919 % 1009 + b.Id % 13))
            {
                if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 9f)) continue;
                picked.Add(b);
                if (picked.Count == 12) break;
            }
            check(picked.Count == 12, $"건물 불 자리 {picked.Count}곳(목표 12)");
            foreach (Building b in picked) { fires.IgniteForTest(b); fires.SetIntensityForTest(b, 60f); }
            bool keepBurning = true;
            IEnumerator KeepAlive()
            {
                while (keepBurning)
                {
                    foreach (Building b in picked) { if (!b.IsBurning && b.CanIgnite) fires.IgniteForTest(b); fires.SetIntensityForTest(b, 60f); }
                    yield return new WaitForSeconds(.3f);
                }
            }
            StartCoroutine(KeepAlive());

            var trucks = unitManager.Trucks.Take(8).ToList();
            for (int i = 0; i < trucks.Count; i++)
            {
                unitManager.SelectOnly(trucks[i]);
                unitManager.CommandAt(grid, picked[i].Footprint.position, useRoads: true);
            }
            paused = false;
            timeScaleIndex = 3;   // 8배속으로 달려가게
            float deadline = Time.realtimeSinceStartup + 120f;
            while (Time.realtimeSinceStartup < deadline && trucks.Count(t => t.Activity == TruckActivity.Suppressing) < 8) yield return null;
            int spraying = trucks.Count(t => t.Activity == TruckActivity.Suppressing);
            check(spraying >= 7, $"소방차 {spraying}/8대가 건물에 붙어 뿌리는 중 · 불 {fires.BurningCount}채");

            Vector2 centre = Vector2.zero;
            foreach (Building b in picked) centre += b.Center;
            centre /= picked.Count;
            zoomVisibleCells = 60f;
            CenterCameraOn(Vector2Int.FloorToInt(centre));
            float normal1 = 0f, p95At8 = 0f;
            foreach (float scale in new[] { 1f, 8f })
            {
                timeScaleIndex = scale > 1f ? 3 : 0;
                yield return new WaitForSecondsRealtime(1f);
                (float mean, float p95, float max) stat = default;
                yield return MeasureFrameStats(300, r => stat = r);
                FireLookSystem look = gridRenderer.FireLook;
                check(true, $"[성능] 보통 · {(int)scale}배속 · 건물 불 {fires.BurningCount}채 + 소방차 8대 분사 · 1920×1080: 중앙 {stat.mean:F1}ms · P95 {stat.p95:F1}ms · 최대 {stat.max:F1}ms · 입자 {look.ParticleCount} · 분사 중 {trucks.Count(t => t.Activity == TruckActivity.Suppressing)}대");
                if (scale == 1f) normal1 = stat.mean; else p95At8 = stat.p95;
            }
            keepBurning = false;
            check(normal1 > 0f && normal1 <= 20f, $"④ 보통 · 1배속 · 건물 불 12채 + 소방차 8대 분사 중앙 {normal1:F1}ms ≤ 20ms");
            check(p95At8 > 0f && p95At8 <= 50f, $"④ 보통 · 8배속 P95 {p95At8:F1}ms ≤ 50ms");
        }
    }
}
