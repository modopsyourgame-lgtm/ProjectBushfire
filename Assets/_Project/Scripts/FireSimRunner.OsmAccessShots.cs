using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>
        /// 길 · 주차장 진입로 · 주차 타워 · 입구 캡처(2026-12-19 2차 · 1920×1080 · captures5) — 「-citygen 6」으로 띄우면 전(v6), 아니면 후(v7) — 같은 자리 · 같은 확대.
        ///   access-10 가운데 줄 집 블록(v6에서 보행로 없는 뒷집이 가장 많이 모인 곳) · access-40/41 v6에서 안 보이던 입구 둘(문 앞이 보도라 문이 보도 판 밑에 묻혔다)
        ///   후만: access-20/21 평지 주차장 진입로 + 차단봉 · access-30/31 주차 타워(가깝게 · 옥상이 보이게).
        /// 자리는 생성기 v6 도시를 따로 만들어 고른다(전 · 후가 같은 자리).
        /// </summary>
        private IEnumerator VerifyOsmAccessShots(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            StartNewGame();
            SetSituationTipsDisabled(true);
            UserSettings.Current.graphicsQuality = 1;
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            check(city?.Bounds != null && city.GeneratorVersion >= 6 && fires != null, $"새 게임 = 도시 생성기 v{city?.GeneratorVersion}");
            if (city?.Bounds == null || fires == null) yield break;
            bool after = city.GeneratorVersion >= 7;
            string tag = after ? "after" : "before";
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = true;
            float cell = config.CellSizeMeters;

            // 자리 고르기 — 생성기 v6 도시(전 빌드와 같은 배치)
            var old = new FireGrid(config, MapKind.City, 6) { Quiet = true };
            old.Buildings = BuildingFires.Create(old, config, old.City.Headquarters ?? Vector2Int.zero, 12345);
            List<WalkwayInfo> oldWalks = CityWalkways.Compute(old, config, (x, y) => 0f);
            var backs = oldWalks.Where(w => !w.Ok && (w.Kind == WalkKind.BackHouse || w.Kind == WalkKind.SlotBack)).Select(w => w.Door).ToList();
            Vector2 middleRow = city.Bounds.Value.center;
            int bestCount = -1;
            foreach (Vector2 p in backs)
            {
                int n = backs.Count(q => (q - p).sqrMagnitude <= 9f);
                if (n > bestCount) { bestCount = n; middleRow = p; }
            }
            check(bestCount > 0, $"가운데 줄 집 블록 — v6 보행로 없는 뒷집 {bestCount}채가 3칸 안에 모인 곳 ({middleRow.x:F1},{middleRow.y:F1})");
            // v6에서 문 앞이 보도인 돌출 건물 입구 둘(건물이 다른 것 · 도심 가운데에서 가까운 차례)
            var oldMeshes = new ExtrudedBuildings();
            var oldIds = old.Buildings.All.Where(b => BuildingBoxes.BigDecision(b, old.City, config, (x, y) => 0f, out _, out _, out _, out _) == BuildingBoxes.BigLook.Extrude).Select(b => b.Id).ToList();
            oldMeshes.Build(old.Buildings, old.City, config, gridRenderer.Palette, (x, y) => 0f, oldIds);
            RoadField oldField = CityStreets.SharedField(old.City, cell);
            Vector2 core = OsmTileCenters(city.Bounds.Value)[0];
            var buried = new List<BuildingDoor>();
            foreach (int id in oldIds.OrderBy(i => Vector2.Distance(old.Buildings.All[i].Center, core)))
            {
                BuildingDoor d = oldMeshes.DoorsOf(id).FirstOrDefault(x => !x.Shutter && RoadGeometry.OnSidewalk(oldField, x.Center + x.Normal * (.3f / cell)));
                if (d.WallMeters <= 0f) continue;
                buried.Add(d);
                if (buried.Count == 2) break;
            }
            oldMeshes.Release();
            check(buried.Count == 2, $"v6에서 안 보이던 입구 {buried.Count}개(문 앞 보도)");
            yield return new WaitForSecondsRealtime(4f);   // 메시가 다 만들어질 때까지

            IEnumerator Shot(string name, Vector2 at, float zoom, Vector2? facing, float settle = 2f)
            {
                zoomVisibleCells = zoom;
                cameraYaw = facing is Vector2 f ? Mathf.Atan2(-f.x, -f.y) * Mathf.Rad2Deg : 0f;
                CenterCameraOn(Vector2Int.FloorToInt(at));
                MoveCamera(gridRenderer.transform.TransformPoint(new Vector3(at.x * cell, 0f, at.y * cell)) - cameraFocus);
                yield return new WaitForSecondsRealtime(settle);
                yield return CaptureM3Frame($"{name}-{tag}", check);
            }

            yield return Shot("access-10-middle-row", middleRow, 9f, null);
            for (int k = 0; k < buried.Count; k++)
            {
                BuildingDoor d = buried[k];
                yield return Shot($"access-4{k}-door", d.Center + d.Normal * (6f / cell), 6f, d.Normal);
            }
            if (!after) { cameraYaw = 0f; yield break; }

            // 평지 주차장 진입로 + 차단봉 둘(칸이 많은 차례) — 차도 쪽에서 주차장을 본다
            var lots = city.ParkingLots.Where(l => l.Ramp != null && l.Stalls.Count > 0).OrderByDescending(l => l.Stalls.Count).Take(2).ToList();
            check(lots.Count == 2, $"진입로 · 차단봉 있는 주차장 {lots.Count}곳");
            for (int k = 0; k < lots.Count; k++)
            {
                ParkingRamp r = lots[k].Ramp;
                Vector2 barrier = r.LegStart + r.Direction * (r.BarrierS / cell);
                yield return Shot($"access-2{k}-ramp-barrier", (barrier + r.RoadPoint) * .5f, 7f, -r.Direction);
            }
            // 주차 타워 둘(옥상 칸이 많은 차례) — 차 입구 쪽에서 약간 위로
            var towers = Enumerable.Range(0, city.Buildings.Count).Where(i => city.Buildings[i].Type == BuildingType.ParkingTower)
                                   .OrderByDescending(i => city.Buildings[i].AllParts().Sum(r => r.width * r.height)).Take(2).ToList();
            check(towers.Count == 2, $"주차 타워 {towers.Count}채");
            foreach (int id in towers)
            {
                Vector2 center = fires.All[id].Center;
                Vector2? facing = city.TowerRamps.TryGetValue(id, out TowerRamp tr) ? tr.Normal : null;
                Vector2 at = facing is Vector2 n ? tr.Opening + n * (10f / cell) : center;
                yield return Shot($"access-3{towers.IndexOf(id)}-tower", (at + center) * .5f, 12f, facing);
            }
            cameraYaw = 0f;
        }
    }
}
