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
        /// 도시 블록 채우기(2026-12-17) 화면 검사 · 캡처 — <c>-m1selftest city-blocks</c>(1920×1080). <c>-citygen 2</c>를 덧붙이면 옛 생성기 도시(같은 도시 · 전후 비교용).
        /// 도심 · 주택가(넓게 · 가까이) · 멀리서 본 같은 건물들(임포스터 · 방위 20° 돌림) · 차선 위 소방차 셋(가까이 · 멀리) 캡처.
        /// </summary>
        private IEnumerator VerifyCityBlocks(Action<bool, string> check)
        {
            string[] args = Environment.GetCommandLineArgs();
            int generator = 0;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "-citygen" && int.TryParse(args[i + 1], out int value)) generator = value;
            if (generator > 0) GameSession.CityGeneratorForNewGames = generator;
            string tag = generator > 0 ? $"-v{generator}" : "";
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            check(fires != null && city != null && city.GeneratorVersion >= 2, $"새 게임 = 도시 생성기 v{city?.GeneratorVersion}{(generator > 0 ? " (강제)" : "")}");
            if (fires == null || city == null || city.GeneratorVersion < 2) yield break;
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = false;
            timeScaleIndex = 0;
            Vector2Int center = Vector2Int.FloorToInt(city.Center);
            Vector2Int hq = unitManager.Station.Cell;

            IEnumerator Shot(string name, Vector2Int at, float zoom, float settle = 1.5f)
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(at);
                yield return new WaitForSecondsRealtime(settle);
                yield return CaptureM3Frame(name + tag, check);
            }

            // ── 찍을 자리 ──
            bool IsHouse(BuildingType t) => t is BuildingType.House or BuildingType.WoodenHouse or BuildingType.House2 or BuildingType.Townhouse or BuildingType.Villa;
            var houses = fires.All.Where(b => IsHouse(city.Buildings[b.Id].Type) && city.ZoneAt(Mathf.FloorToInt(b.Center.x), Mathf.FloorToInt(b.Center.y)) == CityZone.Residential &&
                                             Vector2.Distance(b.Center, city.Center) is > 28f and < 46f).ToList();
            Building residential = houses.OrderByDescending(b => houses.Count(o => (o.Center - b.Center).sqrMagnitude < 100f))
                                         .ThenBy(b => b.Id).FirstOrDefault();
            Building tower = fires.All.Where(b => city.Buildings[b.Id].Type is BuildingType.Office or BuildingType.Midrise or BuildingType.Apartment)
                .OrderBy(b => (b.Center - city.Center).sqrMagnitude).FirstOrDefault();
            check(residential != null && tower != null, $"찍을 자리 — 주택가 {(residential != null ? residential.Footprint.ToString() : "없음")} · 높은 건물 {(tower != null ? tower.Footprint.ToString() : "없음")}");
            if (residential == null || tower == null) yield break;
            Vector2Int homes = Vector2Int.FloorToInt(residential.Center), towerAt = Vector2Int.FloorToInt(tower.Center);

            // ── 도심 · 주택가(전후 — 같은 높이) ──
            yield return Shot("blocks-downtown", center, 34f, 2.5f);
            yield return Shot("blocks-residential", homes, 34f, 2.5f);
            yield return Shot("blocks-residential-close", homes, 9f, 2.5f);

            // ── 멀리서 본 같은 건물들 — 임포스터(방위 0 · 20° · 중간 · 멀리) ──
            var boxes = gridRenderer.BuildingBoxRenderer;
            yield return Shot("blocks-impostor-mid", towerAt, 56f, 2.5f);
            int midImpostors = boxes.ModelBatcher.InstancesByLod[1] + boxes.DetailBatcher.InstancesByLod[1];
            cameraYaw = 20f;
            yield return Shot("blocks-impostor-mid-yaw20", towerAt, 56f, 2.5f);
            cameraYaw = 35f;
            yield return Shot("blocks-impostor-mid-yaw35", towerAt, 56f, 2.5f);
            cameraYaw = 0f;
            yield return Shot("blocks-impostor-far", towerAt, 120f, 2.5f);
            check(midImpostors > 0, $"중간 거리에 임포스터가 그려진다({midImpostors}채)");

            // ── 차선 위 소방차 셋 — 보조도로(차로 4~4.5m)의 곧은 구간 ──
            RoadLine best = null;
            int bestStart = -1;
            float bestScore = float.MaxValue;
            bool Road(int x, int y) => city.RoadClassAt(x, y) is not (RoadClass.None or RoadClass.Rural);
            // 곧은 동서 12칸 중 둘레에 높은 건물이 가장 적은 자리(소방차가 건물에 가려 안 보이면 크기를 못 본다) — 같으면 도시 중심에 가까운 곳.
            var tallCenters = fires.All.Where(b => city.Buildings[b.Id].Height != BuildingHeight.Low).Select(b => b.Center).ToList();
            foreach (RoadLine line in city.Roads.Where(l => l.Class == RoadClass.Collector))
            {
                int run = 0;
                for (int k = 0; k < line.Cells.Count; k++)
                {
                    Vector2Int c = line.Cells[k];
                    bool straight = Road(c.x - 1, c.y) && Road(c.x + 1, c.y) && !Road(c.x, c.y - 1) && !Road(c.x, c.y + 1) && !city.IsBridge(c.x, c.y) && k > 0 && line.Cells[k - 1].y == c.y && line.Cells[k - 1].x == c.x - 1;
                    run = straight ? run + 1 : 0;
                    if (run < 12) continue;
                    Vector2 mid = new(c.x - 5.5f, c.y + .5f);
                    float distance = Vector2.Distance(mid, city.Center);
                    if (distance >= city.Radius * .8f) continue;
                    float score = tallCenters.Count(t => Mathf.Abs(t.x - mid.x) < 12f && Mathf.Abs(t.y - mid.y) < 6f) * 1000f + distance;
                    if (score >= bestScore) continue;
                    best = line; bestStart = k - 11; bestScore = score;
                }
            }            check(best != null, "보조도로의 곧은 동서 구간(12칸)이 있다");
            if (best == null) yield break;
            Vector2Int roadStart = best.Cells[bestStart + 1];
            List<FireTruck> trucks = unitManager.Trucks.Where(t => !t.Lost).Take(3).ToList();
            for (int i = 0; i < 900 && trucks.Any(t => t.IsStored); i++)
            {
                for (int k = 0; k < trucks.Count; k++)
                    if (trucks[k].IsStored) { unitManager.SelectOnly(trucks[k]); OrderGroundPoint(hq + new Vector2Int(-6 + k * 6, 0), useRoads: true); }
                TickOnce(config.TickInterval);
            }
            for (int k = 0; k < trucks.Count; k++)
            {
                trucks[k].TeleportForTest(new Vector2(roadStart.x + .5f + 3f * k, roadStart.y + .5f));
                unitManager.SelectOnly(trucks[k]);
                OrderGroundPoint(new Vector2Int(roadStart.x + 10, roadStart.y), useRoads: true);
            }
            for (int i = 0; i < 12; i++) TickOnce(config.TickInterval);
            unitManager.SelectOnly(null);
            paused = true;
            Vector2Int middle = Vector2Int.FloorToInt(trucks[1].Position);
            yield return Shot("blocks-trucks-close", middle, 6f, 1.2f);
            yield return Shot("blocks-trucks-mid", middle, 18f, 1.2f);
            yield return Shot("blocks-trucks-far", middle, 90f, 1.2f);
            yield return BlocksTruckChecks(check, trucks, city.RoadClassAt(roadStart.x, roadStart.y));
        }
    }
}
