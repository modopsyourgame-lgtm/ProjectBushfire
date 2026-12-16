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
        /// 도시 풍경(B2 · 2026-12-15) 확인용 캡처 · 화면 검사 — <c>-m1selftest city-look</c>. 1920×1080.
        /// 찍는 자리는 <b>지도 데이터에서 계산</b>한다(같은 시드면 고치기 전후가 같은 자리) — 곡선 교차로 · 십자 교차로 · 강과 다리 ·
        /// 강둑 · 공원 풀밭 · 숲 가장자리 · 도심 · 선택한 소방차 · 걷는 대원과 보행자 · 겨울.
        /// </summary>
        private IEnumerator VerifyCityLook(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            check(fires != null && city != null && city.GeneratorVersion >= 2, "새 게임 = 도시 생성기 v2");
            if (fires == null || city == null || city.GeneratorVersion < 2) yield break;
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = false;
            timeScaleIndex = 0;

            CityLookSpots spots = FindCityLookSpots(city);
            check(spots.Valid, $"찍을 자리 — {spots}");
            if (!spots.Valid) yield break;

            IEnumerator Shot(string name, Vector2Int at, float zoom, float settle = 1.5f)
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(at);
                yield return new WaitForSecondsRealtime(settle);
                yield return CaptureM3Frame(name, check);
            }

            yield return Shot("look-curve-junction", spots.CurveJunction, 7f);
            yield return Shot("look-cross-junction", spots.CrossJunction, 7f, 4f);
            yield return Shot("look-bridge-river", spots.Bridge, 18f);
            yield return Shot("look-riverbank", spots.Riverbank, 6f);
            paused = false;   // 흔들림 두 장 — 시간이 흘러야 한다
            yield return Shot("look-park", spots.Park, 6f);
            yield return Shot("look-park-wind", spots.Park, 6f, .6f);
            paused = true;
            yield return null;
            float swayAtPause = gridRenderer.Grass.WindTime;
            yield return new WaitForSecondsRealtime(.4f);
            check(swayAtPause > 0f && Mathf.Approximately(swayAtPause, gridRenderer.Grass.WindTime), "⑧ 일시정지 중 풀 흔들림이 멈춘다");
            // ⑥ 풀은 도로 · 보도 · 물 · 건물 위에 없다.
            var grass = gridRenderer.Grass;
            var field = gridRenderer.CityStreetVisuals.Field;
            var river0 = gridRenderer.River;
            int blades = 0, onRoad = 0, onWater = 0, onBuilding = 0;
            foreach (Vector2 p in grass.PlacedPositions())
            {
                blades++;
                int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                if (field != null) { field.Sample(p, out float asphalt, out float outer); if (asphalt < 0f || outer < 0f) onRoad++; }
                if (grid.IsWater(x, y) || river0.Coverage(p) > .5f) onWater++;
                if (grid.Buildings?.AtCell(x, y) != null) onBuilding++;
            }
            check(grass.DrawnBlades > 500 && blades > 500 && onRoad == 0 && onWater == 0 && onBuilding == 0,
                $"⑥ 풀 포기 {blades:N0}(이번 화면 {grass.DrawnBlades:N0} · 덤불 {grass.DrawnClumps}) · 길 {onRoad} · 물 {onWater} · 건물 {onBuilding}");
            yield return Shot("look-forest-edge", spots.ForestEdge, 14f);
            // ⑦ 나무 — 종류가 섞이고(유칼립투스 셋 · 덤불), 가까이는 모델 · 멀면 임포스터.
            var trees = gridRenderer.Trees;
            Dictionary<string, int> TreeMix()
            {
                var mix = new Dictionary<string, int>();
                trees.VisitDrawnTreeGroups((_, mesh, _, count) => mix[mesh.name] = mix.GetValueOrDefault(mesh.name) + count);
                return mix;
            }
            var forestMix = TreeMix();
            string Describe(Dictionary<string, int> mix) => string.Join(" · ", mix.Select(p => $"{p.Key} {p.Value:N0}"));
            check(forestMix.GetValueOrDefault("eucalyptus_tall") > 0 && forestMix.GetValueOrDefault("eucalyptus_tree") > 0 &&
                  forestMix.GetValueOrDefault("eucalyptus_spread") > 0, $"⑦ 유칼립투스림 나무 셋이 섞임 — {Describe(forestMix)}");
            yield return Shot("look-shrubland", spots.Shrubland, 8f);
            var shrubMix = TreeMix();
            check(shrubMix.GetValueOrDefault("shrub") > 0, $"⑦ 관목 지대 = 덤불 — {Describe(shrubMix)}");
            yield return Shot("look-forest-close", spots.ForestEdge, 6f);
            int nearModels = trees.ModelInstances, nearCards = trees.ImpostorInstances;
            yield return Shot("look-forest-far", spots.ForestEdge, 60f, 2f);
            check(nearModels > 0 && trees.ModelInstances == 0 && trees.ImpostorInstances > 1000,
                $"⑦ 임포스터 전환 — 가까이 모델 {nearModels:N0} · 임포스터 {nearCards:N0} → 멀리 모델 {trees.ModelInstances:N0} · 임포스터 {trees.ImpostorInstances:N0}");
            var streets = gridRenderer.CityStreetVisuals;
            check(streets.Trees > 100 && streets.TreeModelInstances + streets.TreeImpostorInstances > 0, $"⑦ 가로수 · 공원 나무 {streets.Trees:N0}(모델 {streets.TreeModelInstances} · 임포스터 {streets.TreeImpostorInstances:N0})");
            paused = false;
            yield return new WaitForSecondsRealtime(.3f);
            paused = true;
            yield return null;
            float treeWind = Shader.GetGlobalVector("_BushWind").w;
            yield return new WaitForSecondsRealtime(.4f);
            check(treeWind > 0f && Mathf.Approximately(treeWind, Shader.GetGlobalVector("_BushWind").w), "⑧ 일시정지 중 나무 흔들림이 멈춘다");
            yield return Shot("look-downtown", Vector2Int.FloorToInt(city.Center), 36f, 2f);
            yield return Shot("look-whole", new Vector2Int(grid.Width / 2, grid.Height / 2), 220f, 2f);

            // 선택한 소방차 — 본부에서 조금 나와 세운 뒤 고른다.
            Vector2Int hq = unitManager.Station.Cell;
            FireTruck truck = unitManager.Trucks.First(t => !t.Lost);
            unitManager.SelectOnly(truck);
            OrderGroundPoint(hq + new Vector2Int(-3, 0), useRoads: true);
            for (int i = 0; i < 900 && truck.IsStored; i++) TickOnce(config.TickInterval);
            for (int i = 0; i < 200; i++) TickOnce(config.TickInterval);   // 지점까지 간다
            unitManager.SelectOnly(null);
            zoomVisibleCells = 6f;
            CenterCameraOn(Vector2Int.FloorToInt(truck.Position));
            yield return new WaitForSecondsRealtime(.5f);
            // ③ 선택해도 재질은 그대로 · 원과 외곽선이 생긴다.
            var unselected = gridRenderer.UnitModels.LastGroundDraws.Where(d => d.unit == truck).Select(d => d.material).ToList();
            unitManager.SelectOnly(truck);
            yield return Shot("look-selected-truck", Vector2Int.FloorToInt(truck.Position), 6f);
            var selected = gridRenderer.UnitModels.LastGroundDraws.Where(d => d.unit == truck).Select(d => d.material).ToList();
            check(unselected.Count > 0 && selected.Count == unselected.Count && selected.SequenceEqual(unselected) &&
                  selected.All(m => !m.name.EndsWith("_Selected") && !m.IsKeywordEnabled("_EMISSION")),
                $"③ 선택해도 장비 재질이 그대로({string.Join(" · ", selected.Select(m => m.name))})");
            object rings = typeof(FireGridRenderer).GetProperty("DrawnSelectionRings",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(gridRenderer);
            check(rings is int r && r > 0, $"③ 선택 원 {rings}개");
            check(gridRenderer.DrawnUnitOutlines >= 1, $"③ 선택 외곽선 {gridRenderer.DrawnUnitOutlines}개");

            // ③ 마우스를 올리면 흰 외곽선(선택하지 않은 장비) — 가상 마우스.
            unitManager.SelectOnly(null);
            var mouse = UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Mouse>();
            var background = UnityEngine.InputSystem.InputSystem.settings.backgroundBehavior;
            UnityEngine.InputSystem.InputSystem.settings.backgroundBehavior = UnityEngine.InputSystem.InputSettings.BackgroundBehavior.IgnoreFocus;
            ignoreCursorOcclusion = false;
            yield return null;
            if (TryUnitScreenPoint(truck, out Vector2 onTruck))
            {
                yield return GarageMouseFrame(mouse, onTruck);
                yield return new WaitForSecondsRealtime(.3f);
                yield return CaptureM3Frame("look-hovered-truck", check);
            }
            object hovered = typeof(FireGridRenderer).GetProperty("HoveredUnit",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(gridRenderer);
            check(ReferenceEquals(hovered, truck), "③ 마우스를 올린 장비가 흰 외곽선 대상");
            UnityEngine.InputSystem.InputSystem.RemoveDevice(mouse);
            UnityEngine.InputSystem.InputSystem.settings.backgroundBehavior = background;
            ignoreCursorOcclusion = true;

            // 걷는 대원과 보행자 — 남쪽이 트인 길에서 대원이 길을 따라 걷는다.
            CrewSquad crew = unitManager.Crews[0];
            crew.Position = (Vector2)spots.WalkRoad + new Vector2(.5f, .5f);
            crew.PreviousPosition = crew.Position;
            unitManager.SelectOnly(null);
            paused = false;
            zoomVisibleCells = 4f;
            CenterCameraOn(spots.WalkRoad);
            yield return new WaitForSecondsRealtime(1.5f);
            // 보행자가 함께 찍히게 — 가장 가까운 보행자가 걷는 길에 분대를 세워 같은 방향으로 걷게 한다.
            var walker = gridRenderer.CityTrafficVisuals.Walkers.Where(w => w.Active)
                .OrderBy(w => (w.Position - (Vector2)spots.WalkRoad).sqrMagnitude).FirstOrDefault();
            Vector2Int road = walker.Active ? walker.From : spots.WalkRoad;
            Vector2Int along = walker.Active ? walker.To - walker.From : new Vector2Int(1, 0);
            crew.Position = (Vector2)road + new Vector2(.5f, .5f);
            crew.PreviousPosition = crew.Position;
            crew.OrderMove(road + along * 6);
            yield return Shot("look-people", walker.Active ? Vector2Int.FloorToInt(walker.Position) : spots.WalkRoad, 4f, 1.2f);
            // ④ 대원은 firefighter 모델 다섯 · 움직이면 걷기/뛰기 · 보행자는 civilian. ⑧ 일시정지면 동작도 멈춘다.
            var models = gridRenderer.UnitModels;
            var men = models.LastGroundDraws.Where(d => ReferenceEquals(d.unit, crew)).ToList();
            check(men.Count == 5 && men.All(d => d.mesh.name == "firefighter pose"),
                $"④ 대원 {men.Count}명 · 모델 {string.Join(",", men.Select(d => d.mesh.name).Distinct())}");
            string moving = models.CrewGait(crew);
            check(moving == "walk" || moving == "run", $"④ 걷는 분대의 동작 {moving}");
            var traffic = gridRenderer.CityTrafficVisuals;
            check(traffic.WalkerModelName == "civilian" && traffic.DrawnWalkers > 0, $"④ 보행자 {traffic.WalkerModelName} {traffic.DrawnWalkers}명");
            paused = true;
            yield return null;
            float gaitAtPause = models.CrewGaitTime(crew);
            yield return new WaitForSecondsRealtime(.6f);
            check(Mathf.Approximately(gaitAtPause, models.CrewGaitTime(crew)), "⑧ 일시정지 중 대원 동작이 멈춘다");
            for (int i = 0; i < 400 && crew.HasOrderTarget; i++) TickOnce(config.TickInterval);
            paused = false;
            yield return new WaitForSecondsRealtime(1.2f);
            check(models.CrewGait(crew) == "idle", $"④ 서 있는 분대의 동작 {models.CrewGait(crew)}");
            paused = true;

            // ⑤ 물 색은 물이 아닌 땅에 섞이지 않는다 — 지형 텍스처의 물 · 다리 칸은 강바닥 색, 땅 칸은 물 색이 아니다.
            var palette = gridRenderer.Palette;
            Color32 bed = palette.RiverBedColor, blue = default;
            int wetCells = 0, wetWrong = 0, landWrong = 0;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                    if (grid.IsWater(x, y)) { blue = palette.ColorFor(grid.GetCell(x, y)); y = grid.Height; break; }
            bool Near(Color32 a, Color32 b) => Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) < 30;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    Color32 texel = gridRenderer.GroundTexel(x, y);
                    if (grid.IsWater(x, y) || (grid.City != null && grid.City.IsBridge(x, y))) { wetCells++; if (!Near(texel, bed)) wetWrong++; }
                    else if (Near(texel, blue)) landWrong++;
                }
            check(wetCells > 0 && wetWrong == 0 && landWrong == 0, $"⑤ 지형 색 — 물·다리 {wetCells}칸 중 강바닥 아닌 칸 {wetWrong} · 물 색이 섞인 땅 칸 {landWrong}");
            var river = gridRenderer.River;
            check(river.WaterMesh != null && river.WaterMesh.vertexCount > 100 && river.RockCount > 0, $"⑤ 물 면 꼭짓점 {river.WaterMesh?.vertexCount} · 바위 {river.RockCount}");
            check(Shader.GetGlobalVector("_WaterFieldInfo").w > .5f, "⑤ 지형 셰이더가 물 모양을 받아 물 아래를 강바닥으로 칠함");
            float flowAtPause = river.FlowTime;
            yield return new WaitForSecondsRealtime(.5f);
            check(paused && Mathf.Approximately(flowAtPause, river.FlowTime), "⑧ 일시정지 중 강 흐름이 멈춘다");

            // ⑨ 그래픽 품질 — 세 단계가 저장되고 그림에 걸린다.
            var settings = UserSettings.Current;
            var applied = new List<string>();
            foreach (int level in new[] { 0, 2, 1 })
            {
                settings.graphicsQuality = level;
                bool saved = UserSettings.Save() && UserSettings.Load().graphicsQuality == level;
                settings = UserSettings.Current;
                paused = false;
                yield return Shot($"look-quality-{level}", spots.ForestEdge, 8f, 2.5f);
                paused = true;
                var want = GraphicsLevel.For(level);
                var day = gridRenderer.Day;
                bool ok = saved && gridRenderer.Quality == level && gridRenderer.GrassDistances == want.Grass &&
                          Mathf.Approximately(TreeModels.ImpostorDistance, want.TreeImpostor) && trees.CastShadows == want.TreeShadows &&
                          day.AmbientOcclusion == want.AmbientOcclusionOn && day.Bloom == want.Bloom && day.ShadowCascades == want.ShadowCascades;
                check(ok, $"⑨ 품질 「{GraphicsLevel.Names[level]}」 저장 · 적용 — 풀 {gridRenderer.GrassDistances.y:F0}m · 임포스터 {TreeModels.ImpostorDistance:F0}m · " +
                          $"그림자 {day.ShadowDistance:F0}m · SSAO {(day.AmbientOcclusion ? "켬" : "끔")} · 풀 포기 {gridRenderer.Grass.DrawnBlades:N0}");
                applied.Add($"{level}:{gridRenderer.Grass.DrawnBlades}");
            }

            // ⑩ 성능 — 1920×1080 「보통」, 도시 가까이 · 중간 · 멀리 + 숲 가장자리. 항목을 하나씩 끄며 그 비용을 잰다.
            var parts = new[] { (FireGridRenderer.LookPart.Grass, "풀"), (FireGridRenderer.LookPart.Trees, "나무"), (FireGridRenderer.LookPart.Water, "물"),
                                (FireGridRenderer.LookPart.Post, "후처리·SSAO"), (FireGridRenderer.LookPart.Shadows, "그림자"), (FireGridRenderer.LookPart.People, "사람") };
            var table = new System.Text.StringBuilder("[B2 프레임] 자리 · 전체ms · 항목을 끄면 줄어드는 ms\n");
            var places = new[] { ("도시 가까이(12칸)", Vector2Int.FloorToInt(city.Center), 12f), ("도시 중간(48칸)", Vector2Int.FloorToInt(city.Center), 48f),
                                 ("도시 멀리(220칸)", new Vector2Int(grid.Width / 2, grid.Height / 2), 220f), ("숲 가장자리(12칸)", spots.ForestEdge, 12f),
                                 ("공원(8칸)", spots.Park, 8f) };
            paused = false;
            foreach (var (place, at, zoom) in places)
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(at);
                yield return new WaitForSecondsRealtime(2f);
                float all = 0f;
                yield return MeasureBestMedian(100, 3, v => all = v);
                var row = new System.Text.StringBuilder($"  {place} {all:F2}ms (나무 CPU {trees.LastDrawMs:F2}ms · 그리기 {trees.DrawCalls}번 · 모델 {trees.ModelInstances:N0} · 임포스터 {trees.ImpostorInstances:N0} · 풀 {gridRenderer.Grass.DrawnBlades:N0})");
                foreach (var (part, label) in parts)
                {
                    gridRenderer.HiddenParts = part;
                    yield return new WaitForSecondsRealtime(.4f);
                    float without = 0f;
                    yield return MeasureMedian(100, v => without = v);
                    gridRenderer.HiddenParts = FireGridRenderer.LookPart.None;
                    row.Append($" · {label} {all - without:F2}");
                }
                float again = 0f;
                yield return MeasureMedian(100, v => again = v);
                row.Append($" · 다시 {again:F2}ms · 건물 원본 {gridRenderer.BuildingBoxRenderer.DetailBatcher.InstancesByLod[0]}");
                table.AppendLine(row.ToString());
                check(all > 0f && all <= 20f, $"⑩ {place} 프레임 중앙값 {all:F2}ms(목표 ≤ 20ms)");
            }
            Debug.Log(table.ToString());
            paused = true;

            // 겨울 눈
            ClearIncidentMessages();
            mission.Season.ImportState(Season.Fire, 2, config.SummerGameMinutes);
            bool winter = TickOnce(config.TickInterval) == CalendarStep.EnterOffSeason && InWinter;
            check(winter, "겨울 진입");
            paused = false;
            yield return Shot("look-winter", spots.Park, 30f, 2.5f);
            paused = true;
        }

        /// <summary>프레임 시간의 중앙값(ms). 가끔 튀는 프레임(다른 프로그램 · 쓰레기 수거)은 값을 안 흔든다.</summary>
        private IEnumerator MeasureMedian(int frames, Action<float> result)
        {
            int vsync = QualitySettings.vSyncCount, target = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            yield return null;
            var times = new float[frames];
            for (int i = 0; i < frames; i++) { yield return null; times[i] = Time.unscaledDeltaTime * 1000f; }
            Array.Sort(times);
            result(times[frames / 2]);
            QualitySettings.vSyncCount = vsync;
            Application.targetFrameRate = target;
        }

        /// <summary>찍을 자리 — 도시 데이터에서 계산한다(같은 지도 = 같은 자리).</summary>
        private struct CityLookSpots
        {
            public bool Valid;
            public Vector2Int CurveJunction, CrossJunction, Bridge, Riverbank, Park, ForestEdge, WalkRoad, Shrubland;
            public override string ToString() =>
                $"곡선 교차로 {CurveJunction} · 십자 {CrossJunction} · 다리 {Bridge} · 강둑 {Riverbank} · 공원 {Park} · 숲 가장자리 {ForestEdge} · 트인 길 {WalkRoad}";
        }

        private CityLookSpots FindCityLookSpots(CityLayout city)
        {
            var spots = new CityLookSpots();
            Vector2Int center = Vector2Int.FloorToInt(city.Center);

            // 도로 줄에서 꺾이는 칸 — 앞 방향과 뒤 방향이 다른 칸.
            var corners = new List<Vector2Int>();
            foreach (RoadLine line in city.Roads)
                for (int i = 1; i < line.Cells.Count - 1; i++)
                    if (line.Cells[i] - line.Cells[i - 1] != line.Cells[i + 1] - line.Cells[i]) corners.Add(line.Cells[i]);
            int CornersNear(Vector2Int c, int r) => corners.Count(k => Mathf.Abs(k.x - c.x) <= r && Mathf.Abs(k.y - c.y) <= r);
            var junctions = city.Intersections.Where(i => (i.Cell - center).sqrMagnitude < city.Radius * city.Radius).ToList();
            if (junctions.Count == 0) return spots;
            // 곡선 교차로 = 본부에서 가까우면서 꺾임이 가장 많은 신호 교차로.
            spots.CurveJunction = junctions.OrderByDescending(i => CornersNear(i.Cell, 3) * 1000 + (i.Signal ? 500 : 0) - (i.Cell - center).magnitude)
                .First().Cell;
            // 십자 = 네 팔 · 신호 · 꺾임 없음 · 본부에서 가장 가까움.
            spots.CrossJunction = junctions.Where(i => i.Signal && i.Arms == 15 && CornersNear(i.Cell, 4) == 0)
                .OrderBy(i => (i.Cell - center).sqrMagnitude).Select(i => i.Cell).DefaultIfEmpty(junctions[0].Cell).First();

            var cells = Enumerable.Range(0, grid.Width * grid.Height).Select(i => new Vector2Int(i % grid.Width, i / grid.Width)).ToList();
            spots.Bridge = cells.Where(c => city.IsBridge(c.x, c.y)).OrderBy(c => (c - center).sqrMagnitude).DefaultIfEmpty(center).First();
            bool Land(int x, int y) => grid.InBounds(x, y) && !grid.IsWater(x, y) && !grid.IsRoad(x, y);
            spots.Riverbank = cells.Where(c => grid.IsWater(c.x, c.y) && (c - center).sqrMagnitude > 100 &&
                    (Land(c.x + 1, c.y) || Land(c.x - 1, c.y)) && (Land(c.x, c.y + 1) || Land(c.x, c.y - 1)))
                .OrderBy(c => (c - center).sqrMagnitude).DefaultIfEmpty(spots.Bridge).First();
            int ParkAround(Vector2Int c)
            {
                int n = 0;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        if (grid.InBounds(c.x + dx, c.y + dy) && city.GroundAt(c.x + dx, c.y + dy) == CityGround.Park) n++;
                return n;
            }
            spots.Park = cells.Where(c => city.GroundAt(c.x, c.y) == CityGround.Park)
                .OrderByDescending(c => ParkAround(c) * 1000 - (c - center).magnitude).DefaultIfEmpty(center).First();
            bool Forest(int x, int y) => grid.InBounds(x, y) && grid.GetCell(x, y).fuel == config.ForestFuel;
            spots.ForestEdge = cells.Where(c => !grid.InCityCell(c.x, c.y) && Forest(c.x, c.y) && !Forest(c.x + 3, c.y) &&
                    Forest(c.x - 1, c.y) && Forest(c.x, c.y + 1))
                .OrderBy(c => (c - center).sqrMagnitude).DefaultIfEmpty(center).First();
            // 걷기 · 소방차 사진 자리 — 가로로 곧은 길 · 남쪽(카메라 쪽)에 건물이 없어 안 가린다.
            bool OpenSouth(Vector2Int c)
            {
                for (int dx = -2; dx <= 7; dx++)
                {
                    if (!grid.InBounds(c.x + dx, c.y) || !grid.IsRoad(c.x + dx, c.y)) return false;
                    for (int dy = 1; dy <= 8; dy++)
                        if (!grid.InBounds(c.x + dx, c.y - dy) || grid.Buildings?.AtCell(c.x + dx, c.y - dy) != null) return false;
                }
                return true;
            }
            spots.WalkRoad = cells.Where(OpenSouth).OrderBy(c => (c - center).sqrMagnitude).DefaultIfEmpty(spots.CrossJunction).First();
            bool Shrub(int x, int y) => grid.InBounds(x, y) && !grid.InCityCell(x, y) && grid.GetCell(x, y).fuel != null &&
                grid.GetCell(x, y).fuel.name.Contains("Shrub");
            spots.Shrubland = cells.Where(c => Shrub(c.x, c.y) && Shrub(c.x + 2, c.y) && Shrub(c.x - 2, c.y) && Shrub(c.x, c.y + 2) && Shrub(c.x, c.y - 2))
                .OrderBy(c => (c - center).sqrMagnitude).DefaultIfEmpty(spots.ForestEdge).First();
            spots.Valid = true;
            return spots;
        }
    }
}
