using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>도시 화재 후속(2026-12-14) ④ 상자 건물 높이 · 잔해 · 세기 막대 규칙 · ⑤ 고층 가림 반투명. 씬 없이 돈다(그리기와 떨어진 규칙).</summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Building Boxes")]
        public static void RunBuildingBoxes() => Run("상자 건물", CheckBuildingBoxes);

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Building Occlusion")]
        public static void RunBuildingOcclusion() => Run("고층 가림 반투명", CheckBuildingOcclusion);

        private static bool CheckBuildingBoxes(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");

            // 프리팹 넷(나중에 Meshy 모델로 바꿀 자리)
            string[] names = { "Building_Low", "Building_High", "Building_SuperTall", "Building_Rubble" };
            var prefabs = names.Select(n => Resources.Load<GameObject>("Buildings/" + n)).ToArray();
            ok &= Expect(report, prefabs.All(p => p != null && p.GetComponent<MeshFilter>()?.sharedMesh != null && p.GetComponent<MeshRenderer>() != null),
                $"높이 등급 프리팹 {prefabs.Count(p => p != null)}/4 (Resources/Buildings — 메시만 바꿔 끼우면 된다)");
            Mesh mesh = prefabs[0]?.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh == null) return false;

            using var session = new GameSession(config, catalog, 12345, cityFires: true);
            BuildingFires fires = session.Buildings;
            float cell = config.CellSizeMeters;
            (float min, float max) WorldY(Building b, float baseY)
            {
                Matrix4x4 m = BuildingBoxes.LocalMatrix(b.Footprint, baseY, BuildingBoxes.HeightMeters(b, config), cell, mesh.bounds);
                Vector3 lo = m.MultiplyPoint3x4(new Vector3(mesh.bounds.center.x, mesh.bounds.min.y, mesh.bounds.center.z));
                Vector3 hi = m.MultiplyPoint3x4(new Vector3(mesh.bounds.center.x, mesh.bounds.max.y, mesh.bounds.center.z));
                return (lo.y, hi.y);
            }
            foreach (BuildingHeight h in new[] { BuildingHeight.Low, BuildingHeight.High, BuildingHeight.SuperTall })
            {
                Building b = fires.All.First(x => x.Height == h);
                var a = WorldY(b, 10f);
                var c = WorldY(b, 37.5f);   // 지형 과장이 바뀌어 바닥 높이가 달라져도
                float expect = config.BuildingBoxHeightMeters(h);
                Matrix4x4 m = BuildingBoxes.LocalMatrix(b.Footprint, 0f, expect, cell, mesh.bounds);
                Vector3 p0 = m.MultiplyPoint3x4(mesh.bounds.min), p1 = m.MultiplyPoint3x4(mesh.bounds.max);
                bool footprint = Mathf.Abs(p0.x - b.Footprint.xMin * cell) < .01f && Mathf.Abs(p1.x - b.Footprint.xMax * cell) < .01f &&
                                 Mathf.Abs(p0.z - b.Footprint.yMin * cell) < .01f && Mathf.Abs(p1.z - b.Footprint.yMax * cell) < .01f;
                ok &= Expect(report, Mathf.Abs(a.max - a.min - expect) < .01f && Mathf.Abs(c.max - c.min - expect) < .01f &&
                    Mathf.Abs(a.min - 10f) < .01f && Mathf.Abs(c.min - 37.5f) < .01f && footprint,
                    $"{h} 상자 높이 {a.max - a.min:F1}m(기대 {expect:G}m) · 바닥 높이가 바뀌어도 {c.max - c.min:F1}m · 바닥 칸 모양 {b.Footprint.width}×{b.Footprint.height}칸 그대로");
            }

            // 무너진 건물 → 높이 2m 진한 회색 잔해
            Building victim = fires.All.First(x => x.Height == BuildingHeight.High && x.CanIgnite);
            fires.IgniteForTest(victim);
            fires.SetIntensityForTest(victim, 100f);
            int startDark = BuildingBoxes.DarkStepOf(victim, config);
            for (int i = 0, n = TicksForMinutes(config, config.BuildingCollapseGameMinutes - 2f); i < n; i++)
                fires.Tick(config.TickInterval, 1, Vector2.zero);
            int lateDark = BuildingBoxes.DarkStepOf(victim, config);
            for (int i = 0, n = TicksForMinutes(config, 5f); i < n && victim.State == BuildingState.Burning; i++)
                fires.Tick(config.TickInterval, 1, Vector2.zero);
            var rubble = WorldY(victim, 0f);
            ok &= Expect(report, victim.State == BuildingState.Collapsed && Mathf.Abs(rubble.max - rubble.min - config.BuildingRubbleHeightMeters) < .01f &&
                BuildingBoxes.LookOf(victim, session.City) == BuildingBoxes.Look.Rubble,
                $"무너진 고층 → 잔해 상자 {rubble.max - rubble.min:F1}m(기대 {config.BuildingRubbleHeightMeters:G}m) · 겉모습 {BuildingBoxes.LookOf(victim, session.City)}");
            ok &= Expect(report, lateDark > startDark,
                $"타는 벽이 탄 시간에 따라 어두워진다(어두움 단계 {startDark} → {lateDark}/{BuildingBoxes.DarkSteps})");

            // 색 — 파랑 계열을 안 쓴다(파랑은 물 · 내 장비).
            bool noBlue = Enum.GetValues(typeof(BuildingBoxes.Look)).Cast<BuildingBoxes.Look>().All(look =>
            {
                Color c = palette.BuildingColor(look);
                return c.b <= Mathf.Max(c.r, c.g) + .01f;
            });
            Color house = palette.BuildingColor(BuildingBoxes.Look.House), shop = palette.BuildingColor(BuildingBoxes.Look.Shop),
                  down = palette.BuildingColor(BuildingBoxes.Look.Downtown), wreck = palette.BuildingColor(BuildingBoxes.Look.Rubble);
            ok &= Expect(report, noBlue && house.r > house.b + .05f && down.grayscale < shop.grayscale && wreck.grayscale < down.grayscale &&
                palette.BuildingRoofShade < 1f,
                $"색: 주택 베이지 · 상가 밝은 회색 · 도심 큰 건물 중간 회색 · 잔해 진한 회색 · 지붕 ×{palette.BuildingRoofShade:G} · 파랑 계열 없음");
            var looks = fires.All.GroupBy(b => BuildingBoxes.LookOf(b, session.City)).ToDictionary(g => g.Key, g => g.Count());
            report.AppendLine($"    겉모습별 건물 수 — 주택 {looks.GetValueOrDefault(BuildingBoxes.Look.House)} · 상가 {looks.GetValueOrDefault(BuildingBoxes.Look.Shop)} · " +
                              $"도심 큰 건물 {looks.GetValueOrDefault(BuildingBoxes.Look.Downtown)} · 잔해 {looks.GetValueOrDefault(BuildingBoxes.Look.Rubble)}");

            // 세기 막대 — 건물 폭만큼(최소 60px) · 두께 8px
            ok &= Expect(report, BuildingBoxes.BarWidthPixels(12f) == BuildingBoxes.MinBarWidthPixels && BuildingBoxes.BarWidthPixels(140f) == 140f &&
                BuildingBoxes.MinBarWidthPixels == 90f && BuildingBoxes.BarThicknessPixels == 12f,
                $"세기 막대 폭 = 화면의 건물 폭(최소 {BuildingBoxes.MinBarWidthPixels:G}px) · 두께 {BuildingBoxes.BarThicknessPixels:G}px");
            return ok;
        }

        // ── ⑤ 고층 가림 반투명 ────────────────────────────────────────

        private static bool CheckBuildingOcclusion(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            using var session = new GameSession(config, catalog, 12345, cityFires: true);
            BuildingFires fires = session.Buildings;
            float cell = config.CellSizeMeters;
            Mesh mesh = Resources.Load<GameObject>("Buildings/Building_Low")?.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh == null) return Expect(report, false, "프리팹이 없다");

            // 화면 없이 카메라 투영을 흉내 낸다 — 남쪽에서 북쪽을 50° 내려다보는 원근(1920×1080).
            Building tower = fires.All.First(b => b.Height == BuildingHeight.SuperTall);
            Vector3 towerBase = new(tower.Center.x * cell, 0f, tower.Center.y * cell);
            Vector3 eye = towerBase + new Vector3(0f, 420f, -520f);
            Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.LookAt(eye, towerBase + new Vector3(0f, 0f, 120f), Vector3.up).inverse;
            Matrix4x4 proj = Matrix4x4.Perspective(45f, 1920f / 1080f, 1f, 5000f);
            (bool ok, Rect rect, float near, float far) ProjectBox(Building b)
            {
                Matrix4x4 m = BuildingBoxes.LocalMatrix(b.Footprint, 0f, BuildingBoxes.HeightMeters(b, config), cell, mesh.bounds);
                return ProjectBounds(m, mesh.bounds);
            }
            (bool ok, Rect rect, float near, float far) ProjectBounds(Matrix4x4 m, Bounds bounds)
            {
                Vector2 min = new(float.MaxValue, float.MaxValue), max = new(float.MinValue, float.MinValue);
                float near = float.MaxValue, far = float.MinValue;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 corner = new((k & 1) == 0 ? bounds.min.x : bounds.max.x, (k & 2) == 0 ? bounds.min.y : bounds.max.y,
                                         (k & 4) == 0 ? bounds.min.z : bounds.max.z);
                    Vector3 world = m.MultiplyPoint3x4(corner);
                    Vector3 camera = view.MultiplyPoint3x4(world);
                    Vector4 clip = proj * new Vector4(camera.x, camera.y, camera.z, 1f);
                    if (clip.w <= 0f) return default;
                    Vector2 pixel = new((clip.x / clip.w * .5f + .5f) * 1920f, (clip.y / clip.w * .5f + .5f) * 1080f);
                    min = Vector2.Min(min, pixel);
                    max = Vector2.Max(max, pixel);
                    near = Mathf.Min(near, -camera.z);
                    far = Mathf.Max(far, -camera.z);
                }
                return (true, Rect.MinMaxRect(min.x, min.y, max.x, max.y), near, far);
            }
            (Rect rect, float depth) PointTarget(Vector2 grid, float halfPixels)
            {
                var p = ProjectBounds(Matrix4x4.Translate(new Vector3(grid.x * cell, 2f, grid.y * cell)), new Bounds(Vector3.zero, Vector3.one * 4f));
                Vector2 c = p.rect.center;
                return (new Rect(c.x - halfPixels, c.y - halfPixels, halfPixels * 2f, halfPixels * 2f), p.far);
            }

            var faded = new HashSet<int>();
            // 고른 장비가 초고층 바로 북쪽(카메라에서 보면 뒤)에 있다 → 초고층이 반투명.
            var behind = PointTarget(tower.Center + new Vector2(0f, tower.Footprint.height * .5f + 3f), 20f);
            var targets = new List<TreeScatter.OcclusionTarget> { new(behind.rect, behind.depth) };
            BuildingBoxes.CollectFaded(fires.All, ProjectBox, targets, faded);
            ok &= Expect(report, faded.Contains(tower.Id), $"고른 장비가 초고층 뒤 → 초고층 반투명(반투명 {faded.Count}채)");

            // 같은 장비가 초고층 바로 남쪽(앞)이면 안 가린다.
            var front = PointTarget(tower.Center - new Vector2(0f, tower.Footprint.height * .5f + 3f), 20f);
            BuildingBoxes.CollectFaded(fires.All, ProjectBox, new List<TreeScatter.OcclusionTarget> { new(front.rect, front.depth) }, faded);
            ok &= Expect(report, !faded.Contains(tower.Id), "장비가 초고층 앞이면 그대로(불투명)");

            // 낮은 건물은 가려도 반투명이 안 된다(고층 · 초고층만).
            Building low = fires.All.Where(b => b.Height == BuildingHeight.Low).OrderBy(b => Vector2.Distance(b.Center, tower.Center)).First();
            var lowBehind = PointTarget(low.Center + new Vector2(0f, 1.5f), 20f);
            BuildingBoxes.CollectFaded(fires.All, ProjectBox, new List<TreeScatter.OcclusionTarget> { new(lowBehind.rect, lowBehind.depth) }, faded);
            ok &= Expect(report, !faded.Contains(low.Id), "낮은 건물은 반투명 대상이 아니다");

            // 커서 근처(깊이 무한) — 커서 사각형에 겹치는 고층 · 초고층.
            var cursor = PointTarget(tower.Center, BuildingBoxes.CursorHalfPixels);
            BuildingBoxes.CollectFaded(fires.All, ProjectBox, new List<TreeScatter.OcclusionTarget> { new(cursor.rect, float.PositiveInfinity) }, faded);
            ok &= Expect(report, faded.Contains(tower.Id), $"커서 근처 고층 반투명({faded.Count}채)");

            // 타는 건물이 초고층 뒤 → 초고층 반투명. 타는 건물 자신은 반투명 대상이 아니다.
            var towerBox = ProjectBox(tower);
            Building burning = fires.All.Where(b => b.Height != BuildingHeight.SuperTall && b.CanIgnite)
                .OrderBy(b => Vector2.Distance(b.Center, tower.Center))
                .FirstOrDefault(b => ProjectBox(b) is { ok: true } q && BuildingBoxes.Occludes(towerBox.rect, towerBox.near, new TreeScatter.OcclusionTarget(q.rect, q.near)));
            if (burning != null)
            {
                fires.IgniteForTest(burning);
                var p = ProjectBox(burning);
                BuildingBoxes.CollectFaded(fires.All, b => b.IsBurning ? default : ProjectBox(b),
                    new List<TreeScatter.OcclusionTarget> { new(p.rect, p.near) }, faded);
                ok &= Expect(report, faded.Contains(tower.Id) && !faded.Contains(burning.Id),
                    $"타는 건물({burning.Footprint.position})이 초고층 뒤 → 초고층 반투명 · 타는 건물은 그대로");
            }
            else ok &= Expect(report, false, "초고층 뒤 건물이 없다");

            // 대상이 없으면 아무것도 반투명이 아니다(대조군).
            BuildingBoxes.CollectFaded(fires.All, ProjectBox, new List<TreeScatter.OcclusionTarget>(), faded);
            ok &= Expect(report, faded.Count == 0, "가림 대상 없음 → 반투명 0채(대조군)");
            return ok;
        }
    }
}
