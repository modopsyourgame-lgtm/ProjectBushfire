using System;
using System.Collections.Generic;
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
        /// ⑨ 불 빈도 · 소방차 거리 · 겹침 확인용(2026-12-17) — 4년 차 여름 도시 · 소방차 6대 · 점수 넉넉 · 건물 불이 이미 두 곳 타고 있고(2026-12-17 몰림 수정으로 6곳 → 2곳)
        /// (무작위 발화는 켜 둔 채라 평균 20초마다 새 불이 이어진다 · 동시 12채까지) · 소방차 4대는 이미 가장 가까운 불타는 건물의 연석으로 가는 중.
        /// 나머지 둘은 기지에 있어 직접 건물이나 땅 한 점에 여러 대를 보내 보면 된다.
        /// </summary>
        /// <summary>실행기가 미리 넣는 건물 불 수 — 최대 2곳(불 몰림 방지 · 2026-12-17).</summary>
        private const int CityFireProbesPreFires = 2;

        private void PrepareFirePaceAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(900000f);
            ShopItem truckItem = shopCatalog.Find(UpgradeKind.ExtraTruck) ?? throw new InvalidOperationException("소방차 증차 상품이 없습니다.");
            for (int guard = 0; guard < 8 && profile.TruckCountFor(config) < 6; guard++)
                if (!BuyItem(truckItem)) break;
            if (profile.TruckCountFor(config) < 6) throw new InvalidOperationException("소방차를 6대까지 사지 못했습니다.");
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();

            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            var picked = new List<Building>();
            foreach (Building b in fires.All.Where(b => b.CanIgnite && b.Height != BuildingHeight.SuperTall &&
                         Vector2.Distance(b.Center, hq) is >= 14f and <= 50f).OrderBy(b => Vector2.Distance(b.Center, hq)))
            {
                if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 16f || fires.BlockOf(p.Id) == fires.BlockOf(b.Id))) continue;
                picked.Add(b);
                if (picked.Count == CityFireProbesPreFires) break;
            }
            if (picked.Count < CityFireProbesPreFires) throw new InvalidOperationException($"불을 놓을 건물을 {CityFireProbesPreFires}곳 찾지 못했습니다.");
            float[] stages = { 40f, 25f, 55f, 18f, 35f, 8f };
            for (int i = 0; i < picked.Count; i++)
            {
                fires.IgniteForTest(picked[i]);
                fires.SetIntensityForTest(picked[i], stages[i]);
            }

            // 소방차 4대는 이미 첫 불타는 건물로 가는 중 — 그 건물 앞 연석에 차 간격을 두고 나란히 선다.
            Building target = picked[0];
            var four = unitManager.Trucks.Take(4).ToList();
            unitManager.SelectInBox(u => four.Contains(u as FireTruck));
            unitManager.CommandAt(grid, target.Footprint.position, useRoads: true);
            zoomVisibleCells = 50f;
            CenterCameraOn(Vector2Int.FloorToInt(target.Center));
        }
    }
}
