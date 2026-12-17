using System;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>
        /// ⑧ B3 불 · 연기 · 물 확인용(2026-12-17) — 4년 차 여름 · 산불 열림(경헬기 1대 + 헬기장) · 소방차 3대 · 점수 넉넉 ·
        /// 도시 밖 숲에 큰 산불 하나 · 도시 건물 불 셋(초기 · 중기 · 최성기 — 하나는 고층). 건물 불 세기는 놓을 때만 정하고 그 뒤는 게임 규칙대로 자란다.
        /// </summary>
        private void PrepareFireLookAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            CityLayout city = session.City ?? throw new InvalidOperationException("도시가 없습니다.");
            fires.ScheduleFirstFire(-1f);
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(900000f);
            if (!session.TryBuyAirStation(FireStation.FirstAirStation, out string air)) throw new InvalidOperationException(air);
            ShopItem heli = shopCatalog.Find(UpgradeKind.LightHeli);
            if (heli == null || !BuyItem(heli)) throw new InvalidOperationException("경헬기를 사지 못했습니다.");
            if (TickOnce(config.TickInterval) != CalendarStep.None || !session.WildfireUnlocked)
                throw new InvalidOperationException("헬기를 산 뒤 산불이 열리지 않았습니다.");

            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            bool Far(Building b) => Vector2.Distance(b.Center, hq) is >= 22f and <= 70f;
            var picked = new System.Collections.Generic.List<(Building b, float intensity)>();
            Building tower = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.High && Far(b))
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault() ?? throw new InvalidOperationException("불을 놓을 고층 건물이 없습니다.");
            picked.Add((tower, 85f));
            float[] stages = { 14f, 50f };
            foreach (Building b in fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Far(b) &&
                         city.ZoneAt(b.Footprint.x, b.Footprint.y) == CityZone.Residential).OrderBy(b => Vector2.Distance(b.Center, hq)))
            {
                if (picked.Any(p => Vector2.Distance(p.b.Center, b.Center) < 14f)) continue;
                picked.Add((b, stages[picked.Count - 1]));
                if (picked.Count == 3) break;
            }
            if (picked.Count < 3) throw new InvalidOperationException("불을 놓을 주택가 건물을 두 곳 찾지 못했습니다.");
            foreach (var (b, intensity) in picked)
            {
                fires.IgniteForTest(b);
                fires.SetIntensityForTest(b, intensity);
            }

            // 큰 산불 — 도시 가장자리 바깥 숲에서 본부와 가까운 쪽
            Vector2Int pick = default;
            bool found = false;
            for (int ring = Mathf.CeilToInt(city.Radius) + 4; ring < Mathf.CeilToInt(city.Radius) + 40 && !found; ring += 3)
                foreach (int a in Enumerable.Range(0, 24).Select(i => i * 15))
                {
                    int x = Mathf.RoundToInt(city.Center.x + Mathf.Cos(a * Mathf.Deg2Rad) * ring), y = Mathf.RoundToInt(city.Center.y + Mathf.Sin(a * Mathf.Deg2Rad) * ring);
                    if (!grid.InBounds(x, y) || city.InCity(x, y)) continue;
                    var fuel = grid.GetCell(x, y).fuel;
                    if (fuel == null || !fuel.Flammable || fuel.FuelAmount < 15f) continue;
                    pick = new Vector2Int(x, y);
                    found = true;
                    break;
                }
            if (!found) throw new InvalidOperationException("산불을 놓을 숲을 찾지 못했습니다.");
            for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) grid.TryIgnite(pick.x + dx, pick.y + dy);
            for (int i = 0; i < 900; i++) TickOnce(config.TickInterval);
            zoomVisibleCells = 60f;
            CenterCameraOn(Vector2Int.FloorToInt(tower.Center));
        }
    }
}
