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
        /// <summary>OSM 도시(생성기 v4)의 조각 가운데 — 차례 ① 도심 · ② 격자 주택가 · ③ 공업 · ④ 교외(왼쪽 위 · 왼쪽 아래 · 오른쪽 위 · 오른쪽 아래).</summary>
        private static Vector2[] OsmTileCenters(RectInt area)
        {
            float t = OsmTiles.All[0].Size, half = t * .5f;
            return new[]
            {
                new Vector2(area.xMin + half, area.yMax - half),
                new Vector2(area.xMin + half, area.yMin + half),
                new Vector2(area.xMax - half, area.yMax - half),
                new Vector2(area.xMax - half, area.yMin + half),
            };
        }

        /// <summary>
        /// OSM 도시 화면 캡처(2026-12-18 · 1920×1080) — 타이틀(출처 글씨) · 설정(출처 · 주소) · 조각 넷 · 이음매 둘(세로 강 · 가로) · 강 · 전체. 판정이 아니라 사람이 볼 그림이다.
        /// </summary>
        private IEnumerator VerifyOsmShots(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            yield return new WaitForSecondsRealtime(.5f);
            yield return CaptureM3Frame("osm-00-title", check);
            settingsOpen = true;
            yield return new WaitForSecondsRealtime(.4f);
            yield return CaptureM3Frame("osm-01-settings", check);
            settingsOpen = false;

            StartNewGame();
            SetSituationTipsDisabled(true);
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            check(city?.Bounds != null && city.GeneratorVersion >= 4 && fires != null, $"새 게임 = 도시 생성기 v{city?.GeneratorVersion} · 도시 사각 {city?.Bounds}");
            if (city?.Bounds == null || fires == null) yield break;
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = true;
            RectInt area = city.Bounds.Value;
            Vector2[] tiles = OsmTileCenters(area);
            int t = OsmTiles.All[0].Size, seamX = area.xMin + t + 1 + config.OsmRiverSeamWaterCells / 2, seamY = area.yMin + t;

            IEnumerator Shot(string name, Vector2 at, float zoom, float settle = 1.5f)
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(Vector2Int.FloorToInt(at));
                yield return new WaitForSecondsRealtime(settle);
                yield return CaptureM3Frame(name, check);
            }

            string[] names = { "osm-10-tile1-downtown-river", "osm-11-tile2-grid-residential", "osm-12-tile3-industrial", "osm-13-tile4-suburb" };
            for (int k = 0; k < 4; k++) yield return Shot(names[k], tiles[k], 48f);
            yield return Shot("osm-20-seam-vertical-river", new Vector2(seamX, area.yMin + t * .5f), 36f);
            yield return Shot("osm-21-seam-horizontal", new Vector2(area.xMin + t * .5f, seamY), 30f);
            yield return Shot("osm-30-river-downtown", new Vector2(seamX - 8, area.yMax - t * .35f), 40f);
            yield return Shot("osm-31-river-north-exit", new Vector2(tiles[0].x, area.yMax + 4), 50f);
            yield return Shot("osm-40-overview", area.center, 160f, 2.5f);
        }

        /// <summary>
        /// OSM 도시 성능(2026-12-18) — 1920×1080 · 그래픽 「보통」 · 가장 붐비는 ① 도심 조각 가운데. 먼저 불 없는 기준선, 그다음 건물 불 8채(세기 60 유지) +
        /// 소방차 6대 분사로 1배속 중앙값(목표 ≤ 20ms) · 8배속 P95(목표 ≤ 50ms).
        /// </summary>
        private IEnumerator VerifyOsmPerf(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            UserSettings.Current.graphicsQuality = 1;
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            RectInt area = session.City?.Bounds ?? throw new InvalidOperationException("도시 생성기 v4 지도가 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(5_000_000f);
            ShopItem truckItem = shopCatalog.Find(UpgradeKind.ExtraTruck);
            for (int guard = 0; guard < 8 && profile.TruckCountFor(config) < 6; guard++) if (!BuyItem(truckItem)) break;
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();
            check(unitManager.Trucks.Count >= 6, $"소방차 {unitManager.Trucks.Count}대(목표 6대)");

            Vector2 downtown = OsmBusiestDowntownSpot(out int busyModels);   // ① 도심 가장 붐비는 곳(2026-12-18 · 생성기 v5 — 큰 건물이 모델 여럿)
            check(busyModels > 0, $"① 도심 가장 붐비는 곳 {downtown} — 반경 12칸 건물 모델 {busyModels}개");
            // 「-perfspot x:y」 — 자리를 고정한다(전 판과 같은 자리에서 대 보기 · 2026-12-18 v6: 돌출 건물은 모델 하나로 세어 가장 붐비는 곳이 옮겨 갔다).
            string[] perfArgs = Environment.GetCommandLineArgs();
            int spotAt = Array.IndexOf(perfArgs, "-perfspot");
            if (spotAt >= 0 && spotAt + 1 < perfArgs.Length && perfArgs[spotAt + 1].Split(':', ',') is { Length: 2 } xy &&
                float.TryParse(xy[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sx) &&
                float.TryParse(xy[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sy))
            {
                downtown = new Vector2(sx, sy);
                check(true, $"자리 고정 -perfspot {downtown}");
            }
            zoomVisibleCells = 60f;
            CenterCameraOn(Vector2Int.FloorToInt(downtown));
            paused = false;
            timeScaleIndex = 0;
            yield return new WaitForSecondsRealtime(2f);
            (float mean, float p95, float max) baseline = default;
            yield return MeasureFrameStats(300, r => baseline = r);
            check(true, $"[성능] 기준선 — 불 없음 · ① 도심 가장 붐비는 곳 · 60칸 · 1배속: 중앙 {baseline.mean:F1}ms · P95 {baseline.p95:F1}ms · 최대 {baseline.max:F1}ms · 건물 {fires.All.Count}채");
            // 나눠 보기(판정 아님 · 2026-12-18) — 무엇을 빼면 얼마나 빨라지나. 그린 모델 · 풀 수도 같이 적는다.
            BuildingBoxes boxes = gridRenderer.BuildingBoxRenderer;
            check(true, $"[성능 나눔] 기준선의 그린 건물 모델 {boxes.DrawnModels} · 풀잎 {gridRenderer.Grass.DrawnBlades} · 덤불 {gridRenderer.Grass.DrawnClumps}");
            foreach ((string name, FireGridRenderer.LookPart part) in new[] { ("풀 끔", FireGridRenderer.LookPart.Grass), ("그림자 끔", FireGridRenderer.LookPart.Shadows), ("나무 끔", FireGridRenderer.LookPart.Trees) })
            {
                gridRenderer.HiddenParts = part;
                yield return new WaitForSecondsRealtime(.5f);
                (float mean, float p95, float max) cut = default;
                yield return MeasureFrameStats(200, r => cut = r);
                gridRenderer.HiddenParts = FireGridRenderer.LookPart.None;
                check(true, $"[성능 나눔] {name}: 중앙 {cut.mean:F1}ms(기준선과 차이 {cut.mean - baseline.mean:+0.0;-0.0}ms)");
            }
            boxes.ModelsEnabled = false;
            yield return new WaitForSecondsRealtime(.5f);
            (float mean, float p95, float max) boxesOnly = default;
            yield return MeasureFrameStats(200, r => boxesOnly = r);
            boxes.ModelsEnabled = true;
            check(true, $"[성능 나눔] 건물 모델 끔(상자만): 중앙 {boxesOnly.mean:F1}ms(차이 {boxesOnly.mean - baseline.mean:+0.0;-0.0}ms)");
            // 모델 덧붙임(문 없는 모델의 유리문 · 창 없는 면의 창 · 난간 · 2026-12-20) — 가까운 원본 모델에만 얹는다. 얼마나 드는지 같은 실행 안에서 잰다.
            int decalInstances = boxes.Decals.Instances, decalCalls = boxes.Decals.DrawCalls;
            boxes.Decals.Enabled = false;
            yield return new WaitForSecondsRealtime(.5f);
            (float mean, float p95, float max) noDecals = default;
            yield return MeasureFrameStats(200, r => noDecals = r);
            boxes.Decals.Enabled = true;
            check(true, $"[성능 나눔] 모델 덧붙임 끔(문 · 창 · 난간 — 얹은 모델 {decalInstances} · 그리기 호출 {decalCalls}): 중앙 {noDecals.mean:F1}ms(차이 {noDecals.mean - baseline.mean:+0.0;-0.0}ms)");
            yield return new WaitForSecondsRealtime(.5f);

            var picked = new List<Building>();
            foreach (Building b in fires.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, downtown) <= 26f).OrderBy(b => Vector2.Distance(b.Center, downtown)))
            {
                if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 7f)) continue;
                picked.Add(b);
                if (picked.Count == 8) break;
            }
            check(picked.Count == 8, $"① 도심 건물 불 자리 {picked.Count}곳(목표 8)");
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
            var trucks = unitManager.Trucks.Take(6).ToList();
            for (int i = 0; i < trucks.Count; i++)
            {
                unitManager.SelectOnly(trucks[i]);
                unitManager.CommandAt(grid, picked[i].Footprint.position, useRoads: true);
            }
            timeScaleIndex = 3;
            float deadline = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < deadline && trucks.Count(t => t.Activity == TruckActivity.Suppressing) < 6) yield return null;
            int spraying = trucks.Count(t => t.Activity == TruckActivity.Suppressing);
            check(spraying >= 5, $"소방차 {spraying}/6대가 건물에 붙어 뿌리는 중 · 불 {fires.BurningCount}채");

            Vector2 centre = Vector2.zero;
            foreach (Building b in picked) centre += b.Center;
            centre /= picked.Count;
            CenterCameraOn(Vector2Int.FloorToInt(centre));
            float normal1 = 0f, p95At8 = 0f;
            foreach (float scale in new[] { 1f, 8f })
            {
                timeScaleIndex = scale > 1f ? 3 : 0;
                yield return new WaitForSecondsRealtime(1f);
                (float mean, float p95, float max) stat = default;
                yield return MeasureFrameStats(300, r => stat = r);
                FireLookSystem look = gridRenderer.FireLook;
                check(true, $"[성능] 보통 · {(int)scale}배속 · ① 도심 · 건물 불 {fires.BurningCount}채 + 소방차 6대 · 1920×1080: 중앙 {stat.mean:F1}ms · P95 {stat.p95:F1}ms · 최대 {stat.max:F1}ms · 입자 {look.ParticleCount} · 분사 중 {trucks.Count(t => t.Activity == TruckActivity.Suppressing)}대");
                if (scale == 1f) normal1 = stat.mean; else p95At8 = stat.p95;
            }
            keepBurning = false;
            check(normal1 > 0f && normal1 <= 20f, $"OSM ① 도심 · 보통 · 1배속 · 건물 불 8채 + 소방차 6대 중앙 {normal1:F1}ms ≤ 20ms");
            check(p95At8 > 0f && p95At8 <= 50f, $"OSM ① 도심 · 보통 · 8배속 P95 {p95At8:F1}ms ≤ 50ms");
        }
    }
}
