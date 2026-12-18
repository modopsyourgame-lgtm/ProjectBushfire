using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 도시 풍경(B2 · 2026-12-15) 검사 ① ~ ⑩. 도로 메시는 리플렉션으로 읽는다(고치기 전 코드에도 같은 판정을 돌릴 수 있게).
    /// </summary>
    public static partial class CityFireProbes
    {
        // ── ① 겹치거나 뒤집힌 도로 삼각형 없음 · ② 연석 · 보도가 아스팔트 위에 없음 ─────────

        [MenuItem("Tools/ProjectBushfire/City Look/Probe Road Geometry (1 2)")]
        public static void RunRoadGeometry() => Run("도시 풍경 — 도로 면", CheckRoadGeometry);

        private struct Tri2
        {
            public Vector2 A, B, C;
            public bool Contains(Vector2 p, float margin)
            {
                float area = (B.x - A.x) * (C.y - A.y) - (B.y - A.y) * (C.x - A.x);
                if (Mathf.Abs(area) < 1e-6f) return false;
                float u = ((B.x - p.x) * (C.y - p.y) - (B.y - p.y) * (C.x - p.x)) / area;
                float v = ((C.x - p.x) * (A.y - p.y) - (C.y - p.y) * (A.x - p.x)) / area;
                float w = 1f - u - v;
                return u > margin && v > margin && w > margin;
            }
        }

        private static (CityStreets streets, FireGrid grid, SimConfig config) BuildProbeStreets(SimConfig source, ShopCatalog catalog)
        {
            SimConfig config = QuietBuildingConfig(source);
            var session = new GameSession(config, catalog, 12345, cityFires: true);
            session.Grid.Quiet = true;
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
            var streets = new CityStreets();
            streets.Ensure(session.Grid, config, palette, 1f, (x, y) => 0f);
            return (streets, session.Grid, config);
        }

        private static Mesh StreetMesh(CityStreets streets, string part)
        {
            var meshes = (Mesh[])typeof(CityStreets).GetField("meshes", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(streets);
            Type parts = typeof(CityStreets).GetNestedType("Part", BindingFlags.NonPublic);
            return meshes[(int)Enum.Parse(parts, part)];
        }

        /// <summary>위에서 본(x · z) 삼각형 목록과 뒤집힌 수. 옆면(넓이 0)은 뺀다.</summary>
        private static List<Tri2> TopTriangles(Mesh mesh, out int inverted)
        {
            var list = new List<Tri2>();
            inverted = 0;
            Vector3[] v = mesh.vertices;
            int[] t = mesh.triangles;
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                Vector3 face = Vector3.Cross(b - a, c - a);
                if (Mathf.Abs(face.y) < .001f) continue;       // 옆면 · 티끌
                if (face.y < 0f) inverted++;
                list.Add(new Tri2 { A = new Vector2(a.x, a.z), B = new Vector2(b.x, b.z), C = new Vector2(c.x, c.z) });
            }
            return list;
        }

        private static Dictionary<Vector2Int, List<int>> Bin(List<Tri2> triangles, float size)
        {
            var bins = new Dictionary<Vector2Int, List<int>>();
            for (int i = 0; i < triangles.Count; i++)
            {
                Tri2 t = triangles[i];
                int x0 = Mathf.FloorToInt(Mathf.Min(t.A.x, Mathf.Min(t.B.x, t.C.x)) / size), x1 = Mathf.FloorToInt(Mathf.Max(t.A.x, Mathf.Max(t.B.x, t.C.x)) / size);
                int y0 = Mathf.FloorToInt(Mathf.Min(t.A.y, Mathf.Min(t.B.y, t.C.y)) / size), y1 = Mathf.FloorToInt(Mathf.Max(t.A.y, Mathf.Max(t.B.y, t.C.y)) / size);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        if (!bins.TryGetValue(new Vector2Int(x, y), out var list)) bins[new Vector2Int(x, y)] = list = new List<int>();
                        list.Add(i);
                    }
            }
            return bins;
        }

        /// <summary>삼각형 무게중심 중 <paramref name="others"/> 삼각형의 <b>안쪽 깊이</b> 들어간 것의 수(자기 자신 제외).</summary>
        private static int Covered(List<Tri2> subjects, List<Tri2> others, bool same, int step, out int tested)
        {
            const float size = 5f;
            var bins = Bin(others, size);
            int hit = 0;
            tested = 0;
            for (int i = 0; i < subjects.Count; i += step)
            {
                Tri2 t = subjects[i];
                Vector2 p = (t.A + t.B + t.C) / 3f;
                tested++;
                if (!bins.TryGetValue(new Vector2Int(Mathf.FloorToInt(p.x / size), Mathf.FloorToInt(p.y / size)), out var list)) continue;
                foreach (int k in list)
                    if ((!same || k != i) && others[k].Contains(p, .02f)) { hit++; break; }
            }
            return hit;
        }

        private static bool CheckRoadGeometry(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            var (streets, grid, config) = BuildProbeStreets(baseConfig, catalog);
            try
            {
                bool ok = true;
                var asphalt = TopTriangles(StreetMesh(streets, "Asphalt"), out int flipA);
                var curb = TopTriangles(StreetMesh(streets, "Curb"), out int flipC);
                var walk = TopTriangles(StreetMesh(streets, "Sidewalk"), out int flipW);
                report.AppendLine($"    삼각형 — 아스팔트 {asphalt.Count:N0} · 연석 {curb.Count:N0} · 보도 {walk.Count:N0}");
                ok &= Expect(report, asphalt.Count > 1000 && flipA + flipC + flipW == 0, $"① 뒤집힌 삼각형 {flipA + flipC + flipW}개");
                int step = Mathf.Max(1, asphalt.Count / 40000);
                int over = Covered(asphalt, asphalt, true, step, out int tested);
                ok &= Expect(report, over * 1000 <= tested, $"① 서로 겹치는 아스팔트 삼각형 {over}/{tested}");
                int curbOnRoad = Covered(curb, asphalt, false, 1, out int curbTested);
                int walkOnRoad = Covered(walk, asphalt, false, Mathf.Max(1, walk.Count / 40000), out int walkTested);
                ok &= Expect(report, curbOnRoad == 0, $"② 아스팔트 위에 올라간 연석 삼각형 {curbOnRoad}/{curbTested}");
                ok &= Expect(report, walkOnRoad == 0, $"② 아스팔트 위에 올라간 보도 삼각형 {walkOnRoad}/{walkTested}");
                if (walkOnRoad > 0)
                {
                    int stepW = Mathf.Max(1, walk.Count / 40000), shown = 0;
                    for (int i = 0; i < walk.Count && shown < 4; i += stepW)
                    {
                        Vector2 p = (walk[i].A + walk[i].B + walk[i].C) / 3f;
                        foreach (Tri2 r in asphalt)
                            if (r.Contains(p, .02f)) { Vector2Int c = Vector2Int.FloorToInt(p / config.CellSizeMeters); var b = grid.Buildings?.AtCell(c.x, c.y); report.AppendLine($"      · 보도 삼각형 가운데 {p}m(칸 {c}) · 도로 칸 {grid.IsRoad(c.x, c.y)} · 건물 {b?.Id}"); shown++; break; }
                    }
                }
                return ok;
            }
            finally
            {
                streets.Release();
                UnityEngine.Object.DestroyImmediate(config);
            }
        }
    }
}
