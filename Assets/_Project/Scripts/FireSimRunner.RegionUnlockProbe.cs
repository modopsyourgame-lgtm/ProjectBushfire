using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyRegionUnlocks(Action<bool, string> check)
        {
            StartNewGame();
            HoldMission();
            paused = true;
            mission.Season.ImportState(Season.Fire, 6, 0f);
            session.SyncShopYear();
            profile.Earn(200000f);

            const int firstRegion = 1;
            const int nextRegion = 2;
            const int firstMask = 1 << (firstRegion - 1);
            const int nextMask = 1 << (nextRegion - 1);
            var regions = session.Regions;
            bool startReady = regions != null && regions.Bounds.Count == 4 && session.OpenRegionMask == firstMask &&
                regions.RegionAt(unitManager.Station.Cell) == firstRegion && !session.IsRegionLocked(unitManager.Station.Cell);
            check(startReady, "처음에는 본부가 있는 구역 1만 열려 있다");
            if (!startReady) yield break;

            FireStation starterGarage = session.GarageSites.FirstOrDefault(site => site.HasGarageAccess && !session.IsStationRegionLocked(site));
            FireStation[] lockedSites = session.StationSites.Where(session.IsStationRegionLocked).ToArray();
            FireStation lockedGarage = lockedSites.FirstOrDefault(site => !site.IsAirStation && site.HasGarageAccess);
            FireStation lockedAirfield = lockedSites.FirstOrDefault(site => site.IsAirStation);
            bool sitesReady = starterGarage != null && lockedGarage != null && lockedAirfield != null;
            check(sitesReady, "처음부터 인수할 수 있는 차고와 잠긴 차고·항공 기지가 있다");
            if (!sitesReady) yield break;

            var frameEnd = new WaitForEndOfFrame();
            var trafficDraws = new List<VillageTraffic.Sample>();
            bool lockedCar = false, lockedWalker = false;
            foreach (FireStation site in lockedSites)
            {
                SetCameraProbeView(site.SiteCenter, 20f, 0f);
                float until = Time.realtimeSinceStartup + 1.2f;
                do
                {
                    yield return frameEnd;
                    gridRenderer.TrafficVisuals?.CollectDrawn(trafficDraws);
                    foreach (VillageTraffic.Sample actor in trafficDraws)
                    {
                        if (!session.IsRegionLocked(Vector2Int.FloorToInt(actor.Position))) continue;
                        if (actor.IsCar) lockedCar = true;
                        else lockedWalker = true;
                    }
                }
                while (Time.realtimeSinceStartup < until && !(lockedCar && lockedWalker));
                if (lockedCar && lockedWalker) break;
            }
            check(lockedCar && lockedWalker, $"잠긴 구역에서도 일반 차량·보행자 표시 ({lockedCar}/{lockedWalker})");

            float beforeDenied = profile.Points;
            bool priced = profile.PriceOf(lockedGarage.FacilityItem) > 0 && profile.PriceOf(lockedAirfield.FacilityItem) > 0;
            bool garageDenied = !session.TryBuyGarage(lockedGarage.Cell, out string garageMessage, allowDuringSeason: true);
            bool airDenied = !session.TryBuyAirStation(lockedAirfield.AirStationId, out string airMessage);
            check(priced && garageDenied && airDenied && garageMessage == GameSession.LockedRegionMessage &&
                airMessage == GameSession.LockedRegionMessage && profile.Points == beforeDenied && session.OpenRegionMask == firstMask,
                "잠긴 차고와 항공 기지 인수 거부, 포인트·구역 상태 유지");
            if (!garageDenied || !airDenied) yield break;

            foreach (FireStation site in new[] { lockedGarage, lockedAirfield })
            {
                FocusOnGarage(site);
                yield return null;
                yield return frameEnd;
                bool labelShown = TryGetStationLabel(site, out Rect label, StoredStationLabelWidth) && label.width > 0f;
                check(labelShown && StationAcquisitionLabel(site) == "구역 잠김", $"{site.Kind} 지도 이름표에 구역 잠김 표시");
            }

            bool adjacent = TryRegionProbeEdge(regions.Bounds[firstRegion - 1], regions.Bounds[nextRegion - 1],
                out Vector2 edgeCenter, out Vector2Int inward);
            check(adjacent, "구역 1과 구역 2의 공통 경계를 카메라 검사에 사용");
            if (!adjacent) yield break;
            Vector2Int sweep = new(-inward.y, inward.x);
            Vector2Int firstInside = Vector2Int.FloorToInt(edgeCenter + (Vector2)inward * .5f);
            var groundSamples = new List<Vector2Int>();
            for (int along = -5; along <= 5; along++)
                for (int depth = 3; depth <= 8; depth++)
                {
                    Vector2Int cell = firstInside + inward * depth + sweep * along;
                    if (regions.RegionAt(cell) == nextRegion && !grid.IsRoad(cell.x, cell.y) &&
                        !grid.IsWater(cell.x, cell.y) && grid.GetCell(cell.x, cell.y).fuel != config.BuildingFuel)
                        groundSamples.Add(cell);
                }
            check(groundSamples.Count >= 8 && groundSamples.All(session.IsRegionLocked), "잠긴 경계 안쪽의 일반 지형 표본 확보");
            if (groundSamples.Count == 0) yield break;

            Vector2Int target = groundSamples[groundSamples.Count / 2];
            FireTruck truck = unitManager.Trucks[0];
            unitManager.SelectOnly(truck);
            Vector2Int[] priorPath = truck.Path.ToArray();
            Vector2Int priorCell = truck.CurrentCell;
            bool wasStored = truck.IsStored;
            string refusal = OrderGroundPoint(target, useRoads: true);
            check(refusal == GameSession.LockedRegionMessage && toastText == GameSession.LockedRegionMessage &&
                truck.Path.SequenceEqual(priorPath) && truck.CurrentCell == priorCell && truck.IsStored == wasStored,
                "잠긴 땅 이동 명령이 알림을 띄우고 실제 차량 명령을 바꾸지 않는다");

            bool oldTrafficSetting = villageTrafficProbeOff;
            villageTrafficProbeOff = true;
            try
            {
                SetCameraProbeView(edgeCenter, 34f, 0f);
                yield return null;
                yield return frameEnd;
                float[] covered = groundSamples.Select(cell => RegionProbeBrightness(gridRenderer.PixelAt(cell.x, cell.y))).ToArray();
                check(gridRenderer.DrawnLockedRegionBorders > 0, "잠긴 구역에 경계선을 그린다");
                yield return CaptureM3Frame("region-boundary-locked", check);

                guidanceCollapsed = true;
                SetSituationTipsDisabled(true);
                int beforeNotices = placementNotices.Count(notice => notice.Text == RegionUnlockGuidance);
                bool acquired = session.TryBuyGarage(starterGarage.Cell, out string acquisitionMessage, allowDuringSeason: true);
                check(acquired && session.OpenRegionMask == (firstMask | nextMask) && !session.IsRegionLocked(target),
                    $"열린 구역의 차고 인수로 구역 2 해금 · {acquisitionMessage}");
                if (!acquired) yield break;
                check(!guidanceCollapsed && GuidanceVisible && GuidancePanelRect().width > 0f && regionGuidance.Contains(nextRegion) &&
                    placementNotices.Count(notice => notice.Text == RegionUnlockGuidance) == beforeNotices + 1 &&
                    VisibleNoticeAt(0)?.Text == RegionUnlockGuidance,
                    "구역 해금 알림이 도착하고 접어 둔 안내 패널에 항목이 추가된다");

                yield return null;
                yield return frameEnd;
                int noticeablyBrighter = 0;
                for (int i = 0; i < groundSamples.Count; i++)
                {
                    Vector2Int cell = groundSamples[i];
                    if (RegionProbeBrightness(gridRenderer.PixelAt(cell.x, cell.y)) > covered[i] + 3f) noticeablyBrighter++;
                }
                check(noticeablyBrighter * 4 >= groundSamples.Count * 3,
                    $"같은 지형에서 해금 후 어두운 덮개 제거 ({noticeablyBrighter}/{groundSamples.Count}개 표본)");
                yield return CaptureM3Frame("region-opened", check);

                string allowed = OrderGroundPoint(target, useRoads: true);
                check(!string.IsNullOrEmpty(allowed) && allowed != GameSession.LockedRegionMessage &&
                    (!truck.Path.SequenceEqual(priorPath) || truck.IsStored != wasStored),
                    "해금된 같은 칸의 차량 이동 명령이 실제로 전달된다");
            }
            finally
            {
                villageTrafficProbeOff = oldTrafficSetting;
            }
        }

        private static bool TryRegionProbeEdge(RectInt first, RectInt second, out Vector2 center, out Vector2Int inward)
        {
            int bottom = Mathf.Max(first.yMin, second.yMin);
            int top = Mathf.Min(first.yMax, second.yMax);
            if (top > bottom && (first.xMax == second.xMin || first.xMin == second.xMax))
            {
                bool right = first.xMax == second.xMin;
                center = new(right ? first.xMax : first.xMin, (bottom + top) * .5f);
                inward = right ? Vector2Int.right : Vector2Int.left;
                return true;
            }

            int left = Mathf.Max(first.xMin, second.xMin);
            int rightEdge = Mathf.Min(first.xMax, second.xMax);
            if (rightEdge > left && (first.yMax == second.yMin || first.yMin == second.yMax))
            {
                bool up = first.yMax == second.yMin;
                center = new((left + rightEdge) * .5f, up ? first.yMax : first.yMin);
                inward = up ? Vector2Int.up : Vector2Int.down;
                return true;
            }

            center = default;
            inward = default;
            return false;
        }

        private static float RegionProbeBrightness(Color32 color) => .2126f * color.r + .7152f * color.g + .0722f * color.b;
    }
}
