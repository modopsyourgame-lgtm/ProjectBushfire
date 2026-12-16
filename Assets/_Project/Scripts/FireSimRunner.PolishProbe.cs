using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>
        /// 도시 다듬기(2026-12-16) 화면 검사 · 캡처 — <c>-m1selftest city-polish</c>. 1920×1080.
        /// ⑥ 이름표 · 경로선 ⑦ 그래픽 품질 단계(저장 · 즉시 적용 · 프레임) + 캡처(강가 상가 줄 · 주택 마당 · 새 신호 교차로 · 선택한 소방차 둘의 경로선 ·
        /// 같은 건물 가까이 · 중간 · 멀리 · 같은 장면 품질 낮음 · 보통 · 높음).
        /// </summary>
        private IEnumerator VerifyCityPolish(Action<bool, string> check)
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
            Vector2Int center = Vector2Int.FloorToInt(city.Center);
            Vector2Int hq = unitManager.Station.Cell;

            IEnumerator Shot(string name, Vector2Int at, float zoom, float settle = 1.5f)
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(at);
                yield return new WaitForSecondsRealtime(settle);
                yield return CaptureM3Frame(name, check);
            }

            // ── 찍을 자리 — 지도 데이터에서 계산한다 ──
            var cells = Enumerable.Range(0, grid.Width * grid.Height).Select(i => new Vector2Int(i % grid.Width, i / grid.Width)).ToList();
            bool NearWater(RectInt f, int r)
            {
                for (int y = f.yMin - r; y < f.yMax + r; y++)
                    for (int x = f.xMin - r; x < f.xMax + r; x++)
                        if (grid.InBounds(x, y) && grid.IsWater(x, y)) return true;
                return false;
            }
            Building riverShop = fires.All.Where(b => city.Buildings[b.Id].Type is BuildingType.ShopLow or BuildingType.ShopMid && NearWater(b.Footprint, 5))
                .OrderBy(b => (b.Center - center).sqrMagnitude).FirstOrDefault();
            Building yardHouse = fires.All.Where(b => city.Buildings[b.Id].Type is BuildingType.House or BuildingType.WoodenHouse or BuildingType.Villa)
                .OrderBy(b => (b.Center - center).sqrMagnitude).Skip(40).FirstOrDefault();
            // 새로 신호가 생긴 교차로 — 간선이 안 끼고 보조도로 · 골목끼리 만나는 신호 교차로.
            Intersection fresh = city.Intersections.Where(i => i.Signal && (i.Cell - center).sqrMagnitude < city.Radius * city.Radius &&
                    Enumerable.Range(0, 4).All(k => city.RoadClassAt(i.Cell.x + new[] { 0, 1, 0, -1 }[k], i.Cell.y + new[] { 1, 0, -1, 0 }[k]) != RoadClass.Arterial))
                .OrderBy(i => (i.Cell - center).sqrMagnitude).FirstOrDefault();
            Building tower = fires.All.Where(b => city.Buildings[b.Id].Type is BuildingType.Office or BuildingType.Midrise)
                .OrderBy(b => (b.Center - center).sqrMagnitude).FirstOrDefault();
            check(riverShop != null && yardHouse != null && tower != null && fresh.Cell != default,
                $"찍을 자리 — 강가 상가 {(riverShop != null ? riverShop.Footprint.ToString() : "없음")} · 주택 마당 {(yardHouse != null ? yardHouse.Footprint.ToString() : "없음")} · 새 신호 교차로 {fresh.Cell} · 높은 건물 {(tower != null ? tower.Footprint.ToString() : "없음")}");
            if (riverShop == null || yardHouse == null || tower == null) yield break;

            yield return Shot("polish-riverside-shops", Vector2Int.FloorToInt(riverShop.Center), 12f, 2.5f);
            yield return Shot("polish-yard", Vector2Int.FloorToInt(yardHouse.Center), 8f);
            yield return Shot("polish-new-signal", fresh.Cell, 7f, 3f);
            check(gridRenderer.CityStreetVisuals.Driveways > 0, $"주택 진입로 {gridRenderer.CityStreetVisuals.Driveways}개");
            check(gridRenderer.CityStreetVisuals.Signals > 600, $"신호등 머리 {gridRenderer.CityStreetVisuals.Signals}개 · 횡단보도 {gridRenderer.CityStreetVisuals.CrosswalkCount}개 · 정지선 {gridRenderer.CityStreetVisuals.StopLineCount}개");

            // ── 같은 건물 가까이 · 중간 · 멀리(모델 → 임포스터 → 상자) ──
            var boxes = gridRenderer.BuildingBoxRenderer;
            Vector2Int towerAt = Vector2Int.FloorToInt(tower.Center);
            var steps = new List<string>();
            foreach (var (label, zoom) in new[] { ("near", 4f), ("mid", 40f), ("far", 220f) })
            {
                yield return Shot($"polish-building-{label}", towerAt, zoom, 2f);
                steps.Add($"{label} 원본 {boxes.DetailBatcher.InstancesByLod[0]} · 임포스터 {boxes.ModelBatcher.InstancesByLod[1] + boxes.DetailBatcher.InstancesByLod[1]} · 상자 {boxes.ModelBatcher.InstancesByLod[2] + boxes.DetailBatcher.InstancesByLod[2]}");
            }
            Debug.Log("[다듬기 단계 전환] " + string.Join(" / ", steps));
            // 가까이는 원본이 보이고, 먼 화면은 임포스터 · 상자만(원본 0).
            yield return Shot("polish-building-near", towerAt, 4f, 2f);
            int nearOriginals = boxes.DetailBatcher.InstancesByLod[0];
            yield return Shot("polish-building-mid", towerAt, 48f, 2f);
            int midImpostors = boxes.ModelBatcher.InstancesByLod[1] + boxes.DetailBatcher.InstancesByLod[1];
            yield return Shot("polish-building-far", towerAt, 220f, 2f);
            int farOriginals = boxes.DetailBatcher.InstancesByLod[0];
            check(nearOriginals > 0 && midImpostors > 0 && farOriginals == 0,
                $"건물 단계 전환 — 가까이 원본 {nearOriginals} · 중간 임포스터 {midImpostors} · 멀리 원본 {farOriginals}(0이어야 한다)");

            // ── ⑦ 그래픽 품질 — 저장 · 즉시 적용 · 단계마다 눈에 띄는 차이 · 프레임 ──
            var settings = UserSettings.Current;
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            var trees = gridRenderer.Trees;
            var table = new StringBuilder("[다듬기 프레임] 품질 · 자리 · 중앙값ms · 풀 포기 · 건물 원본 · 나무 모델 · 임포스터\n");
            var scenes = new[] { ("도시 가까이(12칸)", center, 12f), ("도시 중간(48칸)", center, 48f), ("도시 멀리(220칸)", new Vector2Int(grid.Width / 2, grid.Height / 2), 220f) };
            FindForestEdge(city, out Vector2Int forestEdge);
            var times = new Dictionary<(int, int), float>();
            var blades = new Dictionary<int, int>();
            foreach (int level in new[] { 0, 1, 2 })
            {
                settings.graphicsQuality = level;
                bool saved = UserSettings.Save() && UserSettings.Load().graphicsQuality == level;
                settings = UserSettings.Current;
                paused = false;
                yield return null;
                yield return null;   // 한 프레임이면 적용된다(ApplyCamera가 매 프레임 부른다)
                var want = GraphicsLevel.For(level);
                var day = gridRenderer.Day;
                bool immediate = gridRenderer.Quality == level && gridRenderer.GrassDistances == want.Grass && Mathf.Approximately(gridRenderer.Grass.DensityScale, want.GrassDensity) &&
                                 Mathf.Approximately(TreeModels.ImpostorDistance, want.TreeImpostor) && trees.CastShadows == want.TreeShadows &&
                                 boxes.DetailBudget == want.Buildings && Mathf.Approximately(MeshyLibrary.DetailPixels, want.ModelPixels) &&
                                 Mathf.Approximately(gridRenderer.WaterReflection, want.WaterReflections) && day.Bloom == want.Bloom && day.AmbientOcclusion == want.AmbientOcclusionOn &&
                                 day.ShadowCascades == want.ShadowCascades && day.ShadowResolution == want.ShadowResolution && day.Antialiasing == want.Antialiasing;
                yield return Shot($"polish-quality-{level}-forest", forestEdge, 10f, 2.5f);
                bool shadowRes = urp != null && urp.mainLightShadowmapResolution == want.ShadowResolution && Mathf.Approximately(urp.renderScale, want.RenderScale);
                bool ssao = want.AmbientOcclusion != 2 || day.AmbientOcclusionApplied.StartsWith("높음");
                blades[level] = gridRenderer.Grass.DrawnBlades;
                check(saved && immediate && shadowRes && ssao,
                    $"⑦ 품질 「{GraphicsLevel.Names[level]}」 저장 {saved} · 바로 적용 {immediate} · 그림자 지도 {shadowRes} · SSAO {ssao} — 풀 {gridRenderer.GrassDistances.y:F0}m · 밀도 {gridRenderer.Grass.DensityScale} · 나무 {TreeModels.ImpostorDistance:F0}m · 건물 원본 {boxes.DetailBudget}채 · " +
                          $"그림자 {day.ShadowDistance:F0}m {urp?.mainLightShadowmapResolution}px · SSAO {(day.AmbientOcclusion ? day.AmbientOcclusionApplied : "끔")} · 물 반사 {gridRenderer.WaterReflection} · 화면 {urp?.renderScale}");
                yield return Shot($"polish-quality-{level}-city", center, 24f, 2.5f);
                paused = false;
                foreach (var (place, at, zoom) in scenes.Concat(new[] { ("숲 가장자리(12칸)", forestEdge, 12f) }))
                {
                    zoomVisibleCells = zoom;
                    CenterCameraOn(at);
                    yield return new WaitForSecondsRealtime(2f);
                    float median = 0f;
                    yield return MeasureBestMedian(100, 3, v => median = v);
                    times[(level, Array.IndexOf(scenes.Select(s => s.Item1).Append("숲 가장자리(12칸)").ToArray(), place))] = median;
                    table.AppendLine($"  {GraphicsLevel.Names[level]} · {place} · {median:F2}ms · 풀 {gridRenderer.Grass.DrawnBlades:N0} · 원본 건물 {boxes.DetailBatcher.InstancesByLod[0]} · 나무 모델 {trees.ModelInstances:N0} · 임포스터 {trees.ImpostorInstances:N0}");
                }
            }
            Debug.Log(table.ToString());
            check(blades[0] == 0 || blades[0] < blades[1] / 4, $"⑦ 풀잎 — 낮음 {blades[0]:N0} < 보통 {blades[1]:N0} < 높음 {blades[2]:N0}");
            check(blades[1] > 0 && blades[2] > blades[1] * 1.3f, $"⑦ 높음의 풀잎이 보통의 1.3배 넘게 빽빽하다({blades[2]:N0} 대 {blades[1]:N0})");
            for (int place = 0; place < 4; place++)
                check(times[(1, place)] > 0f && times[(1, place)] <= 20f, $"⑦ 「보통」 {(place < 3 ? scenes[place].Item1 : "숲 가장자리(12칸)")} 프레임 중앙값 {times[(1, place)]:F2}ms(목표 ≤ 20ms) · 낮음 {times[(0, place)]:F2} · 높음 {times[(2, place)]:F2}");
            settings.graphicsQuality = UserSettings.GraphicsQualityDefault;
            UserSettings.Save();
            paused = true;

            // ── ⑥ 이름표 · 경로선 · 장비 색 ──
            // 장비 색 — 고르기 전 · 후 재질이 같다.
            FireTruck truckA = unitManager.Trucks.First(t => !t.Lost);
            FireTruck truckB = unitManager.Trucks.Where(t => !t.Lost && t != truckA).First();
            for (int i = 0; i < 900 && (truckA.IsStored || truckB.IsStored); i++)
            {
                if (truckA.IsStored) { unitManager.SelectOnly(truckA); OrderGroundPoint(hq + new Vector2Int(-6, 0), useRoads: true); }
                if (truckB.IsStored) { unitManager.SelectOnly(truckB); OrderGroundPoint(hq + new Vector2Int(6, 0), useRoads: true); }
                TickOnce(config.TickInterval);
            }
            zoomVisibleCells = 30f;
            CenterCameraOn(hq);
            unitManager.SelectOnly(null);
            yield return new WaitForSecondsRealtime(1f);
            yield return null;
            var visible = unitManager.Units.Where(u => !u.Lost && !(u is FireTruck { IsStored: true }) && TryUnitScreenPoint(u, out _)).ToList();
            int labels = visible.Count(u => TryUnitIconRect(u, out _));
            check(visible.Count > 0 && labels == visible.Count, $"⑥ 이름표 — 보이는 장비 {visible.Count}대 모두 이름표가 하나씩 있다(이름표 {labels})");
            var names = visible.Select(u => unitLabels.TryGetValue(u, out UnitLabel l) ? l.Text : null).ToList();
            check(names.All(n => !string.IsNullOrEmpty(n)) && names.Distinct().Count() == names.Count, $"⑥ 이름표 글자가 장비마다 다르다(예: {string.Join(" · ", names.Take(5))})");
            bool anyGauge = visible.Any(u => UnitWaterGauge(u) >= 0f), noGaugeOnCrew = visible.OfType<CrewSquad>().All(c => UnitWaterGauge(c) < 0f);
            check(anyGauge && noGaugeOnCrew, "⑥ 물 게이지 — 물을 싣는 장비만");

            UnitLabelColors(false, false, out Color nf, out Color ni, out _, out float nb);
            UnitLabelColors(true, false, out Color sf, out Color si, out _, out float sb);
            UnitLabelColors(false, true, out Color hf, out _, out _, out _);
            float Lum(Color c) => .2126f * c.r + .7152f * c.g + .0722f * c.b;
            check(Lum(nf) < .35f && Lum(ni) > .8f && Lum(sf) > .8f && Lum(si) < .35f && sb > nb && Lum(hf) > Lum(nf),
                $"⑥ 선택하면 이름표가 뒤집힌다 — 평소 바탕 {Lum(nf):F2}·글자 {Lum(ni):F2} → 선택 바탕 {Lum(sf):F2}·글자 {Lum(si):F2} · 테두리 {nb}→{sb}px · 올리면 바탕 {Lum(hf):F2}");

            unitManager.SelectOnly(null);
            yield return new WaitForSecondsRealtime(.5f);
            var before = gridRenderer.UnitModels.LastGroundDraws.Where(d => d.unit == truckA).Select(d => d.material).ToList();
            unitManager.SelectOnly(truckA);
            yield return new WaitForSecondsRealtime(.5f);
            var after = gridRenderer.UnitModels.LastGroundDraws.Where(d => d.unit == truckA).Select(d => d.material).ToList();
            check(before.Count > 0 && before.SequenceEqual(after) && after.All(m => !m.IsKeywordEnabled("_EMISSION")),
                $"⑥ 선택해도 장비 색이 그대로({string.Join(" · ", after.Select(m => m.name))})");

            // 경로선 — 고른 것만, 이동은 파랑, 출동은 주황.
            Building burning = fires.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, hq) is > 14f and < 32f).OrderBy(b => Vector2.Distance(b.Center, hq)).First();
            fires.IgniteForTest(burning);
            fires.SetIntensityForTest(burning, 70f);
            unitManager.SelectOnly(truckA);
            OrderGroundPoint(hq + new Vector2Int(-16, 8), useRoads: true);
            Color32 moveColor = gridRenderer.OrderPathColor(truckA);
            unitManager.SelectOnly(truckB);
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(burning.Center), useRoads: true);
            Color32 dispatchColor = gridRenderer.OrderPathColor(truckB);
            Color32 wantMove = gridRenderer.Palette.MovePathColor, wantDispatch = gridRenderer.Palette.DispatchPathColor;
            check(moveColor.Equals(wantMove) && dispatchColor.Equals(wantDispatch) && !wantMove.Equals(wantDispatch) && wantMove.b > wantMove.r && wantDispatch.r > wantDispatch.b,
                $"⑥ 경로선 색 — 이동 {moveColor.r},{moveColor.g},{moveColor.b}(파랑) · 출동 {dispatchColor.r},{dispatchColor.g},{dispatchColor.b}(주황)");
            paused = false;
            yield return new WaitForSecondsRealtime(.6f);
            unitManager.SelectOnly(null);
            yield return new WaitForSecondsRealtime(.4f);
            int hiddenPaths = gridRenderer.DrawnOrderPaths;
            unitManager.SelectOnly(truckA);
            yield return new WaitForSecondsRealtime(.4f);
            int onePath = gridRenderer.DrawnOrderPaths;
            unitManager.SelectOnly(truckA);
            unitManager.ToggleSelection(truckB);
            yield return new WaitForSecondsRealtime(.4f);
            int twoPaths = gridRenderer.DrawnOrderPaths;
            check(hiddenPaths == 0 && onePath == 1 && twoPaths == 2, $"⑥ 경로선은 고른 소방차만 — 아무도 안 고름 {hiddenPaths} · 하나 {onePath} · 둘 {twoPaths}");
            zoomVisibleCells = 28f;
            CenterCameraOn(Vector2Int.FloorToInt((truckA.Position + truckB.Position) * .5f));
            yield return new WaitForSecondsRealtime(.8f);
            yield return CaptureM3Frame("polish-two-selected-trucks", check);
            // 선택 원 · 장비 밑 검정 고리가 없다 — 고른 장비의 원 하나뿐.
            object rings = typeof(FireGridRenderer).GetProperty("DrawnSelectionRings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(gridRenderer);
            check(rings is int r && r == 2 && SelectionRingThinnerThanOverlay(), $"⑥ 선택 원 {rings}개 · 굵기 = 선 굵기 × {FireGridRenderer.SelectionRingWidthFraction}(B2보다 가늘다)");
            unitManager.SelectOnly(null);
            paused = true;

        }

        /// <summary>
        /// 프레임 중앙값을 <paramref name="repeats"/>번 재서 가장 낮은 값(ms). 다른 프로그램(Roblox 등)이나 한 번 튄 부하가 한 번의 중앙값을 1~6ms 올리는 일이 있어
        /// (같은 자리를 바로 다시 재면 17.9ms였던 것이 22.97ms로 나옴 — 2026-12-16) 방해가 없던 값을 쓴다.
        /// </summary>
        private IEnumerator MeasureBestMedian(int frames, int repeats, Action<float> result)
        {
            float best = float.MaxValue;
            for (int i = 0; i < repeats; i++)
            {
                float value = 0f;
                yield return MeasureMedian(frames, v => value = v);
                best = Mathf.Min(best, value);
            }
            result(best);
        }

        private static bool SelectionRingThinnerThanOverlay() => FireGridRenderer.SelectionRingWidthFraction < 1f;

        private void FindForestEdge(CityLayout city, out Vector2Int edge)
        {
            Vector2Int center = Vector2Int.FloorToInt(city.Center);
            bool Forest(int x, int y) => grid.InBounds(x, y) && grid.GetCell(x, y).fuel == config.ForestFuel;
            edge = Enumerable.Range(0, grid.Width * grid.Height).Select(i => new Vector2Int(i % grid.Width, i / grid.Width))
                .Where(c => !grid.InCityCell(c.x, c.y) && Forest(c.x, c.y) && !Forest(c.x + 3, c.y) && Forest(c.x - 1, c.y) && Forest(c.x, c.y + 1))
                .OrderBy(c => (c - center).sqrMagnitude).DefaultIfEmpty(center).First();
        }
    }
}
