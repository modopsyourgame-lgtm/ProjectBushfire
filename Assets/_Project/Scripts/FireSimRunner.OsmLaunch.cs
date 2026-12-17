using System;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>
        /// ⑪ OSM 도시 확인용(2026-12-18 · 브랜치 claude/osm-city) — 도시 생성기 v4(스포캔 조각 넷) · 4년 차 여름 · 소방차 6대 · 미리 넣은 불 2곳(① 도심 조각) ·
        /// 카메라는 ① 도심+강 조각 가운데에서 시작. 무작위 발화는 켜 둔다(아무도 안 꺼도 새 불이 계속 나는지 본다).
        /// </summary>
        private void PrepareOsmCityAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            RectInt area = session.City?.Bounds ?? throw new InvalidOperationException("도시 생성기 v4(OSM) 지도가 아닙니다.");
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

            int tile = OsmTiles.All[0].Size;
            var downtown = new Vector2(area.xMin + tile * .5f, area.yMax - tile * .5f);
            Building first = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, downtown) <= 14f)
                .OrderBy(b => Vector2.Distance(b.Center, downtown)).FirstOrDefault()
                ?? throw new InvalidOperationException("① 도심 조각에서 첫 불로 쓸 건물을 찾지 못했습니다.");
            Building second = fires.All.Where(b => b != first && b.CanIgnite && b.Height == BuildingHeight.Low && fires.BlockOf(b.Id) != fires.BlockOf(first.Id) &&
                    BuildingFires.DistanceTo(b, first.Center) is >= 6f and <= 14f)
                .OrderBy(b => BuildingFires.DistanceTo(b, first.Center)).FirstOrDefault()
                ?? throw new InvalidOperationException("① 도심 조각에서 둘째 불로 쓸 건물을 찾지 못했습니다(첫 불 둘레 120~280m).");
            fires.IgniteForTest(first);
            fires.IgniteForTest(second);
            zoomVisibleCells = 60f;
            CenterCameraOn(Vector2Int.FloorToInt(downtown));
        }
    }
}
