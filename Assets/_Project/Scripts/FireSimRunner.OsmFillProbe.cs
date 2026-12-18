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
        /// ① 도심에서 「가장 붐비는 곳」 — 반경 12칸 안에 그리는 건물 모델 수가 가장 많은 칸(2칸 간격으로 훑는다 · 같으면 조각 가운데에 가까운 쪽).
        /// 성능 검사가 쓴다(2026-12-18 · 큰 건물이 모델 여럿이라 붐비는 곳이 가운데가 아닐 수 있다).
        /// </summary>
        private Vector2 OsmBusiestDowntownSpot(out int models)
        {
            RectInt area = session.City.Bounds.Value;
            Vector2 middle = OsmTileCenters(area)[0];
            int half = OsmTiles.All[0].Size / 2;
            BuildingFires fires = session.Buildings;
            var counts = new int[fires.All.Count];
            BuildingBoxes boxes = gridRenderer.BuildingBoxRenderer;
            for (int i = 0; i < counts.Length; i++) counts[i] = boxes.ModelCountOf(fires.All[i], fires, session.City, (x, y) => 0f);
            Vector2 best = middle;
            models = -1;
            float bestDistance = float.MaxValue;
            for (int y = -half + 12; y <= half - 12; y += 2)
                for (int x = -half + 12; x <= half - 12; x += 2)
                {
                    var p = middle + new Vector2(x, y);
                    int sum = 0;
                    for (int i = 0; i < counts.Length; i++) if (Vector2.Distance(fires.All[i].Center, p) <= 12f) sum += counts[i];
                    float d = Vector2.Distance(p, middle);
                    if (sum < models || (sum == models && d >= bestDistance)) continue;
                    models = sum;
                    best = p;
                    bestDistance = d;
                }
            return best;
        }

        /// <summary>
        /// OSM 빈 땅 채우기 캡처(2026-12-18 · 1920×1080) — 「-citygen 4」로 띄우면 전(v4), 아니면 후(v5) — 같은 자리 · 같은 확대.
        ///   fill-10 ① 도심 빈 땅이 있던 자리(넓게 · 가깝게) · fill-20 큰 건물 불(소방차 3대 분사 중 · 후만) · fill-30 주차장 한 곳.
        /// 판정이 아니라 사람이 볼 그림이다(모델 · 땅 · 불이 화면에 있는지만 센다).
        /// </summary>
        private IEnumerator VerifyOsmFillShots(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            StartNewGame();
            SetSituationTipsDisabled(true);
            UserSettings.Current.graphicsQuality = 1;
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            check(city?.Bounds != null && city.GeneratorVersion >= 4 && fires != null, $"새 게임 = 도시 생성기 v{city?.GeneratorVersion} · 도시 사각 {city?.Bounds}");
            if (city?.Bounds == null || fires == null) yield break;
            bool after = city.GeneratorVersion >= 5;
            string tag = after ? "after" : "before";
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = true;
            RectInt area = city.Bounds.Value;
            int t = OsmTiles.All[0].Size;
            Vector2Int o = new(area.xMin, area.yMin + t + 1);   // ① 도심 조각 왼쪽 아래(생성기 v4 · v5 같다)

            IEnumerator Shot(string name, Vector2 at, float zoom, float settle = 1.8f)
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(Vector2Int.FloorToInt(at));
                yield return new WaitForSecondsRealtime(settle);
                yield return CaptureM3Frame($"{name}-{tag}", check);
            }

            // ① 도심 빈 땅 — 전(v4)의 빈 포장 칸 지도(Probe OSM Empty Land)에서 가장 넓게 비었던 왼쪽 아래 블록들(조각 x 0~16 · y 38~46)과 리버프런트 쪽
            yield return Shot("fill-10-downtown-wide", new Vector2(o.x + 14, o.y + 36), 44f);
            yield return Shot("fill-11-downtown-close", new Vector2(o.x + 8, o.y + 42), 18f);
            yield return Shot("fill-12-downtown-core", new Vector2(o.x + 24, o.y + 22), 24f);

            // 주차장 — ① 도심에서 주차장 바닥이 가장 많이 모인 곳(반경 3칸)
            Vector2 parking = o + new Vector2(t * .5f, t * .5f);
            int bestParking = -1;
            for (int y = o.y + 3; y < o.y + t - 3; y++)
                for (int x = o.x + 3; x < o.x + t - 3; x++)
                {
                    int count = 0;
                    for (int dy = -3; dy <= 3; dy++)
                        for (int dx = -3; dx <= 3; dx++)
                            if (city.GroundAt(x + dx, y + dy) == CityGround.Parking) count++;
                    if (count > bestParking) { bestParking = count; parking = new Vector2(x + .5f, y + .5f); }
                }
            if (after) check(bestParking > 0, $"주차장 바닥 {bestParking}칸이 모인 곳 {parking}");
            yield return Shot("fill-30-parking", parking, 10f);

            if (!after) yield break;
            // 큰 건물 불 — ① 도심의 여러 사각형 건물 중 가장 큰 것에 불(세기 70 유지) · 소방차 3대
            Building big = fires.All.Where(b => b.CanIgnite && b.IsMultiPart && area.Contains(Vector2Int.FloorToInt(b.Center)) && Vector2.Distance(b.Center, OsmTileCenters(area)[0]) < 30f)
                                    .OrderByDescending(b => b.Parts.Sum(r => r.width * r.height)).FirstOrDefault();
            check(big != null, $"큰 건물(사각형 {big?.Parts.Length} · 칸 {big?.Parts.Sum(r => r.width * r.height)}) 불");
            if (big == null) yield break;
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(5_000_000f);
            ShopItem truckItem = shopCatalog.Find(UpgradeKind.ExtraTruck);
            for (int guard = 0; guard < 8 && profile.TruckCountFor(config) < 3; guard++) if (!BuyItem(truckItem)) break;
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();
            fires.IgniteForTest(big);
            fires.SetIntensityForTest(big, 70f);
            bool keep = true;
            IEnumerator Keep()
            {
                while (keep) { if (big.IsBurning) fires.SetIntensityForTest(big, 70f); yield return new WaitForSeconds(.25f); }
            }
            StartCoroutine(Keep());
            var trucks = unitManager.Trucks.Take(3).ToList();
            foreach (FireTruck truck in trucks)
            {
                unitManager.SelectOnly(truck);
                unitManager.CommandAt(grid, big.Footprint.position, useRoads: true);
            }
            paused = false;
            timeScaleIndex = 3;
            float deadline = Time.realtimeSinceStartup + 120f;
            while (Time.realtimeSinceStartup < deadline && trucks.Count(x => x.Activity == TruckActivity.Suppressing) < 2) yield return null;
            timeScaleIndex = 0;
            int spraying = trucks.Count(x => x.Activity == TruckActivity.Suppressing);
            check(spraying >= 1, $"큰 건물에 소방차 {spraying}/3대가 붙어 뿌리는 중 · 세기 {big.Intensity:F0}");
            yield return new WaitForSecondsRealtime(3f);
            ExtrudedBuildings extruded = gridRenderer.BuildingBoxRenderer.Extruded;
            check(true, $"큰 건물 #{big.Id} — 돌출 {extruded.IsExtruded(big.Id)} · 높이 {extruded.HeightOf(big.Id):F0}m · 사각형 중심 {big.Bounds.center} · 타는 중 {big.IsBurning} · " +
                        $"세기 {big.Intensity:F0} · 소방차 {string.Join(" / ", trucks.Select(x => $"{x.Position} {x.Activity}"))}");
            yield return Shot("fill-20-big-building-fire", big.Bounds.center, 14f, 1.2f);
            yield return Shot("fill-21-big-building-fire-wide", big.Bounds.center, 26f, 1.2f);
            keep = false;
            paused = true;
        }
    }
}
