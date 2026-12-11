using System;
using System.Collections;
using System.Collections.Generic;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private bool villageTrafficProbeOff;

        private IEnumerator VerifyVillageTraffic(Action<bool, string> check)
        {
            const float closeZoom = 20f;
            var frameEnd = new WaitForEndOfFrame();
            var drawn = new List<VillageTraffic.Sample>();
            var before = new List<VillageTraffic.Sample>();
            var mouse = InputSystem.AddDevice<Mouse>();
            var oldInput = InputSystem.settings.backgroundBehavior;
            int oldVsync = QualitySettings.vSyncCount;
            int oldTarget = Application.targetFrameRate;
            try
            {
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                UserSettings.Current.tutorialFinished = true;
                UserSettings.Current.winterTutorialFinished = true;
                SetSituationTipsDisabled(true);
                StartNewGame();
                HoldMission();
                paused = true;

                Vector2Int hq = unitManager.Station.Cell;
                Vector2 focus = unitManager.Station.Center;
                SetCameraProbeView(focus, closeZoom, 0f);
                yield return new WaitForSecondsRealtime(.8f);
                yield return frameEnd;
                VillageTraffic traffic = gridRenderer.TrafficVisuals;
                bool prefabs = traffic != null && traffic.ModelsReady && !traffic.PrefabsHaveColliders;
                check(prefabs, "차량·보행자 프리팹에서 콜라이더 없는 표시 메시를 불러왔다");
                if (!prefabs) yield break;

                bool seen = traffic.DrawnCars > 0 && traffic.DrawnPedestrians > 0;
                check(seen, $"가까운 여름 시야에 일반 차량 {traffic.DrawnCars}대·보행자 {traffic.DrawnPedestrians}명");
                if (!seen) yield break;
                yield return CaptureM3Frame("village-traffic", check);
                traffic.CollectDrawn(before);

                bool carMoved = false, personMoved = false, followsTerrain = true, withinCaps = true;
                int carsPeak = 0, peoplePeak = 0;
                float startMotion = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - startMotion < .8f)
                {
                    yield return frameEnd;
                    traffic.CollectDrawn(drawn);
                    carsPeak = Mathf.Max(carsPeak, traffic.DrawnCars);
                    peoplePeak = Mathf.Max(peoplePeak, traffic.DrawnPedestrians);
                    withinCaps &= traffic.DrawnCars <= VillageTraffic.CarLimit &&
                                  traffic.DrawnPedestrians <= VillageTraffic.PedestrianLimit;
                    foreach (VillageTraffic.Sample sample in drawn)
                    {
                        Vector2Int cell = Vector2Int.FloorToInt(sample.Position);
                        followsTerrain &= sample.IsCar
                            ? grid.IsRoad(cell.x, cell.y) && grid.IsRoad(sample.From.x, sample.From.y) &&
                              grid.IsRoad(sample.To.x, sample.To.y)
                            : !grid.IsRoad(cell.x, cell.y) && !grid.IsWater(cell.x, cell.y) &&
                              grid.GetCell(cell.x, cell.y).fuel != config.BuildingFuel;
                        foreach (VillageTraffic.Sample old in before)
                        {
                            if (sample.IsCar != old.IsCar || sample.Slot != old.Slot ||
                                sample.From != old.From || sample.To != old.To ||
                                (old.Position - sample.Position).sqrMagnitude < .0001f) continue;
                            if (sample.IsCar) carMoved = true;
                            else personMoved = true;
                        }
                    }
                    if (carMoved && personMoved && Time.realtimeSinceStartup - startMotion >= .25f) break;
                }
                check(withinCaps && followsTerrain && carMoved && personMoved,
                    $"도로의 차량과 건물 밖 보행자 이동 · 최대 차량 {carsPeak}/{VillageTraffic.CarLimit}대, " +
                    $"보행자 {peoplePeak}/{VillageTraffic.PedestrianLimit}명");

                SetCameraProbeView(focus, config.ZoomMaxCellsVisible, 0f);
                yield return frameEnd;
                check(UnitIconsVisible && traffic.DrawnCars == 0 && traffic.DrawnPedestrians == 0,
                    "원거리 유닛 아이콘 전환과 같은 프레임에 차량·보행자가 숨는다");
                SetCameraProbeView(focus, closeZoom, 0f);
                yield return new WaitForSecondsRealtime(.55f);
                yield return frameEnd;
                check(!UnitIconsVisible && traffic.DrawnCars > 0 && traffic.DrawnPedestrians > 0,
                    "다시 확대하면 차량과 보행자가 돌아온다");

                CrewSquad crew = unitManager.Crews[0];
                Vector2Int crewCell = hq + new Vector2Int(4, -3);
                crewCell.x = Mathf.Clamp(crewCell.x, 2, grid.Width - 3);
                crewCell.y = Mathf.Clamp(crewCell.y, 2, grid.Height - 3);
                crew.Position = (Vector2)crewCell + Vector2.one * .5f;
                unitManager.SelectOnly(null);
                yield return frameEnd;
                bool isVisible = TryUnitScreenPoint(crew, out Vector2 point);
                if (isVisible) yield return GarageClick(mouse, point);
                check(isVisible && unitManager.IsSelected(crew) && traffic.DrawnCars > 0 &&
                    traffic.DrawnPedestrians > 0, "교통 표시가 켜져 있어도 지도 클릭으로 대원을 선택한다");
                unitManager.SelectOnly(null);

                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
                yield return MeasureTrafficFrames(check);

                mission.Season.ImportState(Season.Fire, 2, config.SummerGameMinutes);
                bool winter = TickOnce(config.TickInterval) == CalendarStep.EnterOffSeason && InWinter;
                yield return new WaitForSecondsRealtime(.6f);
                yield return frameEnd;
                check(winter && traffic.DrawnCars > 0 && traffic.DrawnPedestrians > 0,
                    "겨울에도 도로 차량과 보행자가 나타난다");
                if (winter) yield return CaptureM3Frame("village-traffic-winter", check);

                SetCameraProbeView(focus, 28f, 0f);
                float clearanceSquared = VillageTraffic.FireClearanceCells * VillageTraffic.FireClearanceCells;
                float findDeadline = Time.realtimeSinceStartup + 2f;
                Vector2Int? carFire = null, personFire = null;
                while ((!carFire.HasValue || !personFire.HasValue) && Time.realtimeSinceStartup < findDeadline)
                {
                    yield return frameEnd;
                    traffic.CollectDrawn(drawn);
                    carFire ??= IgniteNextTo(isCar: true);
                    personFire ??= IgniteNextTo(isCar: false);
                }
                bool safe = true;
                for (int frame = 0; frame < 18; frame++)
                {
                    yield return frameEnd;
                    traffic.CollectDrawn(drawn);
                    foreach (VillageTraffic.Sample sample in drawn)
                        safe &= !grid.TryFindBurningNear(sample.Position, VillageTraffic.FireClearanceCells, out _) &&
                            (!carFire.HasValue || DistanceSquared(sample.Position, carFire.Value) > clearanceSquared) &&
                            (!personFire.HasValue || DistanceSquared(sample.Position, personFire.Value) > clearanceSquared);
                }
                check(carFire.HasValue && personFire.HasValue && safe,
                    $"차량·보행자 경로 주변에 직접 착화한 뒤 {VillageTraffic.FireClearanceCells:G}칸 이내에 표시되지 않는다 " +
                    $"(차량 {carFire?.ToString() ?? "미착화"}, 보행자 {personFire?.ToString() ?? "미착화"}, 화재 거리 준수 {safe})");

                float DistanceSquared(Vector2 position, Vector2Int cell) =>
                    (position - ((Vector2)cell + Vector2.one * .5f)).sqrMagnitude;

                Vector2Int? IgniteNextTo(bool isCar)
                {
                    foreach (VillageTraffic.Sample sample in drawn)
                    {
                        if (sample.IsCar != isCar) continue;
                        Vector2Int current = Vector2Int.FloorToInt(sample.Position);
                        for (int y = -1; y <= 1; y++)
                            for (int x = -1; x <= 1; x++)
                            {
                                Vector2Int cell = current + new Vector2Int(x, y);
                                if (DistanceSquared(sample.Position, cell) > clearanceSquared) continue;
                                if (carFire == cell || grid.TryIgnite(cell.x, cell.y)) return cell;
                            }
                    }
                    return null;
                }
            }
            finally
            {
                villageTrafficProbeOff = false;
                Application.targetFrameRate = oldTarget;
                QualitySettings.vSyncCount = oldVsync;
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = oldInput;
            }
        }

        private IEnumerator MeasureTrafficFrames(Action<bool, string> check)
        {
            const int samplesPerPass = 48;
            const int pairs = 3;
            var withTraffic = new List<float>(samplesPerPass * pairs);
            var withoutTraffic = new List<float>(samplesPerPass * pairs);
            int visibleTrafficFrames = 0;
            int hiddenTrafficFrames = 0;
            for (int pair = 0; pair < pairs; pair++)
            {
                bool enabledFirst = pair % 2 == 0;
                yield return Sample(enabledFirst);
                yield return Sample(!enabledFirst);
            }
            villageTrafficProbeOff = false;

            withTraffic.Sort();
            withoutTraffic.Sort();
            float onMedian = withTraffic[withTraffic.Count / 2];
            float offMedian = withoutTraffic[withoutTraffic.Count / 2];
            float onP95 = withTraffic[Mathf.CeilToInt(withTraffic.Count * .95f) - 1];
            float offP95 = withoutTraffic[Mathf.CeilToInt(withoutTraffic.Count * .95f) - 1];
            check(visibleTrafficFrames == withTraffic.Count && hiddenTrafficFrames == withoutTraffic.Count &&
                  float.IsFinite(onMedian) && float.IsFinite(offMedian) && onMedian > 0f && offMedian > 0f,
                $"동일 시야 교통 켜기/끄기 각 {withTraffic.Count}프레임 · 중앙값 {onMedian:F2}/{offMedian:F2}ms " +
                $"(차이 {onMedian - offMedian:+0.00;-0.00;0.00}ms) · P95 {onP95:F2}/{offP95:F2}ms " +
                $"(차이 {onP95 - offP95:+0.00;-0.00;0.00}ms)");

            IEnumerator Sample(bool enable)
            {
                villageTrafficProbeOff = !enable;
                yield return new WaitForSecondsRealtime(.6f);
                for (int frame = 0; frame < samplesPerPass; frame++)
                {
                    yield return null;
                    int actors = gridRenderer.TrafficVisuals.DrawnCars + gridRenderer.TrafficVisuals.DrawnPedestrians;
                    if (enable)
                    {
                        if (actors > 0) visibleTrafficFrames++;
                        withTraffic.Add(Time.unscaledDeltaTime * 1000f);
                    }
                    else
                    {
                        if (actors == 0) hiddenTrafficFrames++;
                        withoutTraffic.Add(Time.unscaledDeltaTime * 1000f);
                    }
                }
            }
        }
    }
}
