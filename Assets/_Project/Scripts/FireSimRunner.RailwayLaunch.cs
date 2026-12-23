using System;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 실행기 16-Railway-All(2026-12-23 · claude/railway) — 테스트 모드 켬 · 여름 연차 4 · 1×로 바로 시작.
    /// 고층 불 1곳에 사다리차 1대(가까운 소화전에 직접 이은 채 쏘는 중) · 그 30m 안에 소방차 3 + 급수차 1(아무것도 안 이은 채 대기) ·
    /// 소방차 30m 안에 빈 소화전. 사람이 소화전 클릭 · 「급수」(V)로 직접 이어 본다.
    /// </summary>
    public partial class FireSimRunner
    {
        private Building railwayTower;
        private WaterPoint railwayHydrant;

        private void PrepareRailwayAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            PrepareLadderFleet(3, 1, 1);
            UserSettings.Current.testMode = true;   // StartNewGame이 끈 뒤에 켠다
            CityLayout city = session.City ?? throw new InvalidOperationException("도시 지도가 아닙니다.");
            if (city.RailTracks.Count == 0) throw new InvalidOperationException("철길이 있는 도시(생성기 v9)가 아닙니다.");
            Vector2 hq = unitManager.Station.Cell + new Vector2(.5f, .5f);
            LadderTruck ladder = unitManager.LadderTrucks[0];
            WaterTender tender = unitManager.WaterTenders[0];
            var pumpers = unitManager.Trucks.Take(3).ToList();
            float range = config.LadderSupplyRangeCells;

            // 고층 불 — 둘레 30m에 차 넷이 설 도로와 소화전이 넉넉한 곳, 본부에서 가까운 순.
            var tall = fires.All.Where(b => b.HighRise && b.CanIgnite && b.Floors(config) >= 7 && Vector2.Distance(b.Center, hq) > 8f).ToList();
            var withHydrant = tall.Where(b => city.Hydrants.Any(h => BuildingFires.DistanceTo(b, h + Vector2.one * .5f) <= 2f)).ToList();
            Building tower = withHydrant.Where(b => RoadPointsBeside(b).Count >= 8).OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault()
                ?? throw new InvalidOperationException($"소화전 · 도로가 넉넉한 고층 건물이 없습니다(고층 {tall.Count} · 소화전 {withHydrant.Count} · 도로 점 최대 {(withHydrant.Count > 0 ? withHydrant.Max(b => RoadPointsBeside(b).Count) : 0)}).");
            if (!fires.IgniteForTest(tower, Mathf.Min(9, tower.Floors(config)))) throw new InvalidOperationException("고층 불을 놓지 못했습니다.");
            railwayTower = tower;

            unitManager.SelectOnly(ladder);
            unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);
            unitManager.SelectOnly(null);
            fires.RandomFiresEnabled = false;   // 장면을 만드는 동안 다른 불이 안 섞이게
            for (int i = 0; i < 9000 && !(ladder.Ladder == LadderState.Deployed && ladder.BuildingSprayTicks > 10); i++)
            {
                fires.SetIntensityForTest(tower, 30f);
                ladder.RefillForTest();
                TickOnce(config.TickInterval);
            }
            fires.RandomFiresEnabled = true;
            if (ladder.Ladder != LadderState.Deployed) throw new InvalidOperationException($"사다리차를 못 폈습니다({ladder.StatusText}).");

            // 소방차 3 + 급수차 1 — 사다리차 30m 안(보이는 곳) 도로 자리. 그중 소방차가 닿는 자리가 가장 많은 소화전을 골라 그 자리부터 채운다.
            List<Vector2> around = HoseSpots(ladder.Position, range * .97f);
            var best = new List<Vector2>();
            int reach = 0;
            foreach (WaterPoint point in unitManager.WaterPoints.Where(p => p.IsHydrant && Vector2.Distance(p.Center, ladder.Position) <= range * 2f))
            {
                var near = around.Where(p => Vector2.Distance(p, point.Center) <= config.HydrantConnectCells * .97f && grid.SightClear(p, point.Center, null)).ToList();
                var picked = SpreadSpots(near, ladder.Position, 3);
                if (picked.Count <= reach) continue;
                var all = SpreadSpots(picked.Concat(around).ToList(), ladder.Position, 4, picked);
                if (all.Count < 4) continue;
                best = all;
                reach = picked.Count;
                railwayHydrant = point;
                if (reach == 3) break;
            }
            if (best.Count < 4 || reach < 2) throw new InvalidOperationException($"사다리차 30m 안에 차 넷 · 소화전에 닿는 둘이 설 자리가 없습니다(자리 {around.Count} · 닿는 {reach}).");
            var placed = new List<FireTruck>(pumpers) { tender };
            for (int i = 0; i < placed.Count; i++)
            {
                placed[i].TeleportForTest(best[i]);
                placed[i].SetAnchorForTest(Vector2.zero);   // 담당 구역 밖 — 시키기 전에는 안 움직인다
            }
            TickOnce(config.TickInterval);
            // 급수차는 30m 안에 서면 저절로 붙는다 — 「직접 끊은」 상태로 시작한다(한 번 움직이면 저절로 붙는다).
            tender.DisconnectSupply(ladder);
            foreach (FireTruck q in pumpers) tender.DisconnectSupply(q);
            // 사다리차는 소화전에 이어 둔다(안 그러면 30초 만에 물이 떨어져 떠난다). 소방차가 쓸 소화전과 다른 것을 먼저 고른다.
            WaterPoint feed = unitManager.WaterPoints
                .Where(p => p.IsHydrant && unitManager.CheckHydrantHose(grid, ladder, p) == HoseReason.Ok)
                .OrderBy(p => p == railwayHydrant ? 1 : 0).ThenBy(p => (p.Center - ladder.Position).sqrMagnitude).FirstOrDefault();
            if (feed != null) unitManager.ToggleHydrantHose(grid, ladder, feed, out _);
            ladder.RefillForTest();
            fires.SetIntensityForTest(tower, 45f);

            zoomVisibleCells = 12f;
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(ladder.Position + new Vector2(0f, -zoomVisibleCells * .1f)));   // 아래 장비 바가 화면 2할을 가린다
        }

        /// <summary>center에서 radius 칸 안, 차가 설 수 있고 center가 건물에 안 가려 보이는(ignore 건물은 빼고) 도로 점(칸 가운데 · 길 따라 ±0.3).</summary>
        private List<Vector2> HoseSpots(Vector2 center, float radius, Building ignore = null)
        {
            var into = new List<Vector2>();
            int r = Mathf.CeilToInt(radius) + 1;
            foreach (Vector2 offset in new[] { Vector2.zero, new Vector2(.3f, 0f), new Vector2(-.3f, 0f), new Vector2(0f, .3f), new Vector2(0f, -.3f) })
                for (int y = (int)center.y - r; y <= (int)center.y + r; y++)
                    for (int x = (int)center.x - r; x <= (int)center.x + r; x++)
                    {
                        if (!grid.VehicleCanStandAt(x, y) || session.City.RoadClassAt(x, y) == RoadClass.None) continue;
                        Vector2 p = new Vector2(x + .5f, y + .5f) + offset;
                        float d = Vector2.Distance(p, center);
                        if (d > radius || d < .45f || !grid.SightClear(p, center, ignore)) continue;
                        into.Add(p);
                    }
            return into;
        }

        /// <summary>건물 벽에서 1.2칸(24m) 안의 도로 점(칸 가운데 · ±0.3).</summary>
        private List<Vector2> RoadPointsBeside(Building b)
        {
            var into = new List<Vector2>();
            RectInt f = b.Footprint;
            foreach (Vector2 offset in new[] { Vector2.zero, new Vector2(.3f, 0f), new Vector2(-.3f, 0f), new Vector2(0f, .3f), new Vector2(0f, -.3f) })
                for (int y = f.yMin - 2; y < f.yMax + 2; y++)
                    for (int x = f.xMin - 2; x < f.xMax + 2; x++)
                    {
                        if (!grid.VehicleCanStandAt(x, y) || session.City.RoadClassAt(x, y) == RoadClass.None) continue;
                        Vector2 p = new Vector2(x + .5f, y + .5f) + offset;
                        if (BuildingFires.DistanceTo(b, p) <= 1.2f) into.Add(p);
                    }
            return into;
        }

        /// <summary>서로 · 사다리차와 안 겹치게(11m) 가까운 것부터 count곳. 이미 고른 자리(first)는 앞에 둔다.</summary>
        private static List<Vector2> SpreadSpots(List<Vector2> spots, Vector2 ladder, int count, List<Vector2> first = null)
        {
            var picked = first != null ? new List<Vector2>(first) : new List<Vector2>();
            if (picked.Count >= count) return picked;
            foreach (Vector2 p in spots.OrderBy(p => Vector2.Distance(p, ladder)))
            {
                if (Vector2.Distance(p, ladder) < .55f || picked.Any(q => Vector2.Distance(p, q) < .55f)) continue;
                picked.Add(p);
                if (picked.Count == count) break;
            }
            return picked;
        }

        private bool RailwayAllReady(BuildingFires cityFires) =>
            mission.Season.IsFireSeason && !paused && UserSettings.Current.testMode && unitManager.Trucks.Count == 3 &&
            unitManager.LadderTrucks.Count == 1 && unitManager.WaterTenders.Count == 1 && session.City?.RailTracks.Count > 0 &&
            cityFires is { BurningCount: >= 1 } && railwayTower is { IsBurning: true, HighRise: true } &&
            unitManager.LadderTrucks[0].Ladder == LadderState.Deployed && unitManager.LadderTrucks[0].AssignedSuppliers == 0 &&
            unitManager.Trucks.Concat<FireTruck>(unitManager.WaterTenders).All(q =>
                q.AssignedLadder == null && q.ManualHydrant == null && Vector2.Distance(q.Position, unitManager.LadderTrucks[0].Position) <= config.LadderSupplyRangeCells) &&
            railwayHydrant != null && unitManager.Trucks.Count(q => unitManager.CheckHydrantHose(grid, q, railwayHydrant) == HoseReason.Ok) >= 2;
    }
}
