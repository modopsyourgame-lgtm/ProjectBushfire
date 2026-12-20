using System;
using System.IO;
using System.Text;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// OSM 도시 생성기 판마다의 지문(2026-12-19 3차) — 가공 데이터(<c>Data/OSM/processed</c>)나 생성기 공용 코드를 고친 뒤 <b>옛 판(v4~)이 그대로인가</b>를 대 본다.
    /// 옛 OSM 판을 잡는 지문 검사가 없었다(v1 · v2 상수뿐 · 「저장 열기」 검사는 같은 실행 안에서 양쪽을 새로 만들어 대므로 데이터가 바뀌어도 통과한다).
    /// 상수를 코드에 박지 않는다 — 바꾸기 전 체크아웃(미러)과 바꾼 뒤를 각각 돌려 파일 두 개를 비교한다(<c>-sigout 파일</c>).
    /// 지문 = 지도 서명(칸 연료 · 물) + 건물 계획(바닥 · 부분 · 종류 · 정면 · 변형 · 높이) + 땅 종류 + 도로 등급 + 소화전 + 주차장 판(칸 수 · 주차칸) + 타워 입구.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Signatures (v4~)")]
        public static void RunOsmSignatures() => Run("OSM 생성기 지문", CheckOsmSignatures);

        private static bool CheckOsmSignatures(StringBuilder report)
        {
            var (config, _) = Assets();
            string[] args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-sigout");
            string outPath = at >= 0 && at + 1 < args.Length ? args[at + 1] : @"D:\Unity\_BushfireTemp\osm\r3\sig.txt";
            var lines = new StringBuilder();
            for (int generator = 4; generator <= CityLayout.LatestGenerator; generator++)
            {
                var grid = new FireGrid(config, MapKind.City, generator);
                CityLayout city = grid.City;
                if (city == null) { report.AppendLine($"  ✘ v{generator} 도시 없음"); return false; }
                uint plans = 2166136261, ground = 2166136261, roads = 2166136261, lots = 2166136261;
                void Mix(ref uint h, int v) { unchecked { h = (h ^ (uint)v) * 16777619; } }
                foreach (BuildingPlan plan in city.Buildings)
                {
                    foreach (RectInt r in plan.AllParts()) { Mix(ref plans, r.xMin); Mix(ref plans, r.yMin); Mix(ref plans, r.width); Mix(ref plans, r.height); }
                    Mix(ref plans, (int)plan.Type); Mix(ref plans, plan.Facing.x * 3 + plan.Facing.y); Mix(ref plans, plan.Variant); Mix(ref plans, plan.Slot);
                    Mix(ref plans, Mathf.RoundToInt(plan.HeightMeters * 10f)); Mix(ref plans, (int)plan.Origin);
                }
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        Mix(ref ground, city.HasGround ? (int)city.GroundAt(x, y) : 0);
                        Mix(ref roads, (int)city.RoadClassAt(x, y) + (city.IsBridge(x, y) ? 16 : 0));
                    }
                foreach (Vector2Int h in city.Hydrants) { Mix(ref roads, h.x); Mix(ref roads, h.y); }
                int stalls = 0, cars = 0;
                foreach (ParkingLot lot in city.ParkingLots)
                {
                    Mix(ref lots, lot.Width); Mix(ref lots, lot.Height); Mix(ref lots, lot.Stalls.Count);
                    Mix(ref lots, Mathf.RoundToInt(lot.Origin.x * 100f)); Mix(ref lots, Mathf.RoundToInt(lot.Origin.y * 100f));
                    stalls += lot.Stalls.Count;
                    foreach (ParkingStall stall in lot.Stalls) if (stall.Car) cars++;
                }
                foreach (var pair in city.TowerRamps)
                {
                    Mix(ref lots, pair.Key); Mix(ref lots, Mathf.RoundToInt(pair.Value.Opening.x * 100f)); Mix(ref lots, Mathf.RoundToInt(pair.Value.Opening.y * 100f));
                }
                string line = $"v{generator} 지도 {grid.MapSignature():X8} · 건물 {city.Buildings.Count} {plans:X8} · 땅 {ground:X8} · 도로 {roads:X8} · 소화전 {city.Hydrants.Count} · " +
                              $"주차장 {city.ParkingLots.Count} 주차칸 {stalls} 차 {cars} {lots:X8} · 타워 입구 {city.TowerRamps.Count}";
                lines.AppendLine(line);
                report.AppendLine("  · " + line);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, lines.ToString(), Encoding.UTF8);
            report.AppendLine($"  ✔ 지문을 {outPath}에 썼다(바꾸기 전 것과 비교할 것)");
            return true;
        }
    }
}
