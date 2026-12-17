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
        /// ⑩ 불 몰림 · 자동 행동 · 카드 표시 확인용(2026-12-17 · 브랜치 claude/unit-auto) — 4년 차 여름 도시 · 소방차 6대 · 미리 넣은 불 2곳.
        ///   · 불 A는 꺼지기 직전(세기 6) — 소방차 3대가 가서 끈다.
        ///   · 불 B는 A에서 가까이(약 100m · 150m 안) 이미 타고 있다 → A가 꺼지면 남은 소방차들이 B로 저절로 간다(다음 불 자동 이동).
        ///   · 소방차 1대(첫 번째)는 물이 15%인 채로 A 앞 연석에서 이미 작업 중 — 카드에 「작업 중 + 물 부족」이 보이고, 물이 떨어지면
        ///     「복귀 중 + 물 없음」 → 기지에서 「충전 중」 → 「대기」로 이어진다.
        ///   · 무작위 발화는 켜 둔다(불 몰림 규칙 확인 — 평균 20초에 1건 · 최소 8초 간격 · 동시 8채).
        /// </summary>
        private void PrepareUnitAutoAll()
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
            Building a = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, hq) is >= 14f and <= 36f)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault()
                ?? throw new InvalidOperationException("불 A로 쓸 건물을 찾지 못했습니다.");
            Building bFire = fires.All.Where(b => b != a && b.CanIgnite && b.Height == BuildingHeight.Low && fires.BlockOf(b.Id) != fires.BlockOf(a.Id) &&
                    BuildingFires.DistanceTo(b, a.Center) is >= 4f and <= 6.5f)
                .OrderBy(b => BuildingFires.DistanceTo(b, a.Center)).FirstOrDefault()
                ?? throw new InvalidOperationException("불 B로 쓸 건물을 찾지 못했습니다(A 둘레 80~130m).");
            fires.IgniteForTest(a);
            fires.SetIntensityForTest(a, 6f);
            fires.IgniteForTest(bFire);
            fires.SetIntensityForTest(bFire, 40f);

            // 첫 번째 소방차는 A 앞 연석에 이미 서서(순간 이동) 물 15%로 작업 중. 다른 두 대는 달려간다.
            var group = unitManager.Trucks.Take(3).ToList();
            unitManager.SelectInBox(u => group.Contains(u as FireTruck));
            var spots = unitManager.AssignBuildingSpots(grid, a);
            FireTruck worker = group[0];
            if (spots.TryGetValue(worker, out ParkSpot spot)) worker.TeleportForTest(spot.Point);
            unitManager.CommandAt(grid, a.Footprint.position, useRoads: true);
            worker.SetStateForTest(worker.WaterCapacity * .15f, TruckActivity.Idle);
            zoomVisibleCells = 50f;
            CenterCameraOn(Vector2Int.FloorToInt(a.Center));
        }
    }
}
