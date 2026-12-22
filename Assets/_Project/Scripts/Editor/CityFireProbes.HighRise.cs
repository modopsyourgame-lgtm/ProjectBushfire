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
    /// <summary>
    /// 고층 건물 판정(2026-12-23 · 브랜치 claude/hydrant · 1단계).
    ///   ① 시뮬의 높이 어림(<see cref="BuildingTypes.EstimatedHeightMeters"/>)과 화면에 그려지는 높이가 모든 건물에서 24m 기준을 같은 쪽으로 가르는가.
    ///   ② 고층(24m 이상 · 주차 타워 제외)이 종류별로 몇 채인가.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe High Rise Buildings")]
        public static void RunHighRiseBuildings() => Run("고층 건물 판정", CheckHighRiseBuildings);

        private static bool CheckHighRiseBuildings(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float min = config.HighRiseMinMeters;
            foreach (int seed in new[] { 101, 202, 303 })
            {
                using var session = new GameSession(config, catalog, seed, cityFires: true);
                CityLayout city = session.City;
                BuildingFires fires = session.Buildings;
                var byType = new SortedDictionary<string, (int total, int high, float low, float top)>();
                var wrong = new List<string>();
                int high = 0, towers = 0;
                foreach (Building b in fires.All)
                {
                    BuildingPlan plan = city.Buildings[b.Id];
                    if (plan.Type == BuildingType.ParkingTower) { towers++; if (b.HighRise) wrong.Add($"주차 타워 #{b.Id}가 고층"); continue; }
                    float drawn = DrawnHeight(b, plan, city, config);
                    bool drawnHigh = drawn >= min - .01f;
                    if (drawnHigh != b.HighRise && wrong.Count < 20)
                        wrong.Add($"#{b.Id} {plan.Type} 어림 {b.HeightMeters:F1}m · 그림 {drawn:F1}m · OSM {plan.HeightMeters:F1}m");
                    string key = plan.Type.ToString();
                    if (!byType.TryGetValue(key, out var v)) v = (0, 0, float.MaxValue, 0f);
                    v.total++;
                    if (b.HighRise) { v.high++; high++; v.low = Mathf.Min(v.low, drawn); v.top = Mathf.Max(v.top, drawn); }
                    byType[key] = v;
                }
                report.AppendLine($"    시드 {seed} · 생성기 v{city.GeneratorVersion} · 건물 {fires.All.Count}채(주차 타워 {towers}) · 고층 {high}채");
                foreach (var pair in byType.Where(p => p.Value.high > 0))
                    report.AppendLine($"      {pair.Key,-16} 고층 {pair.Value.high,4}/{pair.Value.total,-4} · 그려지는 높이 {pair.Value.low:F1}~{pair.Value.top:F1}m");
                ok &= Expect(report, wrong.Count == 0 && high > 1,
                    $"시드 {seed} — 시뮬 판정과 그려지는 높이(24m 기준) 어긋남 {wrong.Count}건" + (wrong.Count > 0 ? " · " + string.Join(" / ", wrong.Take(6)) : ""));
            }
            return ok;
        }

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe High Rise Spawn")]
        public static void RunHighRiseSpawn() => Run("고층 불 발생", CheckHighRiseSpawn);

        /// <summary>
        /// 고층 불이 실제로 나는가(2026-12-23 · 2단계) — 사다리차 1대를 가진 3시드 · 1배속 10분. 「끄는 정책」(불이 나자마자 끔)과
        /// 「아무도 안 끔」(차 물을 계속 비워 아무것도 안 뿌림) 각각의 고층 불 사건 수와 첫 고층 불 시각. 모든 경우 2건 이상이어야 한다.
        /// </summary>
        private static bool CheckHighRiseSpawn(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            float realPerTick = dt / config.PlaybackRate;
            int ticks = Mathf.RoundToInt(600f / realPerTick);
            report.AppendLine($"  설정: 고층 확률 {config.HighRiseFireChance * 100f:F0}% · 「없었으면 고층」 {config.HighRiseFireMaxGapSeconds:F0}초(1배속) · 층 {config.HighRiseFireMinFloor}~{config.HighRiseFireMaxFloor} · 동시 상한 {config.BuildingFireMaxBurning}(고층 1건은 별도 자리 · 둘째부터 셈)");
            foreach (bool putOut in new[] { true, false })
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    using var session = new GameSession(config, catalog, seed, cityFires: true);
                    session.Grid.Quiet = true;
                    session.Profile.Earn(10_000_000f);
                    session.Profile.TryBuy(UpgradeKind.LadderTruck, out _);
                    session.RebuildForNewFire();
                    session.Mission.Season.ImportState(Season.Fire, 1, 0f);
                    BuildingFires fires = session.Buildings;
                    var incidents = new HashSet<int>();
                    var floors = new List<int>();
                    var at = new List<float>();
                    int maxNormal = 0, burningAtEnd = 0, maxHigh = 0, maxRandom = 0;
                    for (int i = 1; i <= ticks; i++)
                    {
                        if (!putOut) foreach (var truck in session.Units.AllGroundTrucks) truck.DrainForTest();
                        session.Advance(dt, publishReceipt: () => { });
                        maxNormal = Mathf.Max(maxNormal, fires.RandomBurningCount);
                        maxRandom = Mathf.Max(maxRandom, fires.All.Count(b => b.IsBurning && b.RandomOrigin));
                        int high = 0;
                        foreach (Building b in fires.All)
                        {
                            if (!b.IsBurning) continue;
                            if (b.HighRise)
                            {
                                high++;
                                if (incidents.Add(b.Incident)) { at.Add(i * realPerTick); floors.Add(b.FireFloor); }
                            }
                            if (putOut) fires.SetIntensityForTest(b, 0f);
                        }
                        maxHigh = Mathf.Max(maxHigh, high);
                    }
                    burningAtEnd = fires.BurningCount;
                    string When(float t) => $"{(int)t / 60}:{(int)t % 60:00}";
                    report.AppendLine($"    시드 {seed} · {(putOut ? "끄는 정책" : "아무도 안 끔")} — 고층 불 {incidents.Count}건(무작위 {fires.HighRiseIgnitions}) · " +
                                      $"첫 고층 불 {(at.Count > 0 ? When(at[0]) : "-")} · 시각 {string.Join(" ", at.Select(When))} · 층 {string.Join(",", floors)} · " +
                                      $"무작위 발화 {fires.RandomIgnitions}건 · 동시 무작위 {maxRandom}건(상한에 센 것 {maxNormal}) · 고층 동시 최대 {maxHigh} · 끝에 타는 건물 {burningAtEnd}");
                    ok &= Expect(report, incidents.Count >= 2 && maxNormal <= config.BuildingFireMaxBurning && maxRandom <= config.BuildingFireMaxBurning + 1,
                        $"시드 {seed} · {(putOut ? "끄는 정책" : "아무도 안 끔")} — 10분에 고층 불 {incidents.Count}건(2건 이상) · 상한 {config.BuildingFireMaxBurning} + 고층 1 지킴");
                }
            }
            return ok;
        }

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Test Mode Fire")]
        public static void RunTestModeFire() => Run("테스트 모드 불", CheckTestModeFire);

        /// <summary>
        /// 테스트 모드 불(2026-12-23 · 6단계) — 사다리차 없이도 고층에 5~10층 · 세기 30 · 상한 · 최소 간격 무시 · 타는 중/주차 타워는 아무 일 없음 ·
        /// 무작위 상한과 고층 4분 계산에 안 들어감 · 저장 왕복.
        /// </summary>
        private static bool CheckTestModeFire(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            using var session = new GameSession(config, catalog, 101, cityFires: true);
            session.Grid.Quiet = true;
            session.Buildings.ScheduleFirstFire(-1f);
            session.Buildings.RandomFiresEnabled = false;
            BuildingFires fires = session.Buildings;
            var floors = new List<int>();
            var talls = fires.All.Where(b => b.HighRise && b.CanIgnite).Take(20).ToList();
            for (int i = 0; i < talls.Count; i++)
            {
                if (fires.IgniteTestMode(talls[i], (i % 10) / 10f + .05f)) floors.Add(talls[i].FireFloor);
            }
            bool heights = talls.All(b => b.FireFloor >= Mathf.Min(config.HighRiseFireMinFloor, b.Floors(config)) && b.FireFloor <= Mathf.Min(config.HighRiseFireMaxFloor, b.Floors(config)));
            ok &= Expect(report, floors.Count == 20 && heights && talls.All(b => Mathf.Approximately(b.Intensity, config.TestFireIntensity)),
                $"사다리차 없음 · 고층 {floors.Count}/20채에 바로 불(상한 {config.BuildingFireMaxBurning} 무시) · 층 {string.Join(",", floors)} · 세기 {config.TestFireIntensity:F0}");
            ok &= Expect(report, fires.RandomBurningCount == 0, $"무작위 상한에 안 센다 — 무작위 타는 수 {fires.RandomBurningCount}");
            Building tower = fires.All.FirstOrDefault(b => b.NoFire);
            ok &= Expect(report, !fires.IgniteTestMode(talls[0], .5f) && (tower == null || !fires.IgniteTestMode(tower, .5f)),
                $"이미 타는 건물 · 주차 타워({(tower != null ? "#" + tower.Id : "없음")}) — 아무 일 없음");
            var save = session.Capture();
            var parsed = SaveService.Parse(JsonUtility.ToJson(save));
            using var loaded = new GameSession(config, catalog, 101, cityFires: true);
            if (parsed.Ok) loaded.Apply(parsed.Snapshot, 7);
            Building first = loaded.Buildings.All[talls[0].Id];
            ok &= Expect(report, parsed.Ok && first.IsBurning && first.TestFire && loaded.Buildings.RandomBurningCount == 0,
                $"저장 왕복 — 불러옴 {parsed.Ok} · 테스트 불 표시 {first.TestFire} · 무작위 타는 수 {loaded.Buildings.RandomBurningCount}");
            return ok;
        }

        /// <summary>화면에 그려지는 지붕 높이(m) — 그리기 코드의 배치 결정을 그대로 부른다. 공장 모델은 굴뚝(30m)이 아니라 지붕(12m)을 센다.</summary>
        private static float DrawnHeight(Building b, BuildingPlan plan, CityLayout city, SimConfig config)
        {
            if (BuildingBoxes.IsBig(b, city))
            {
                BuildingBoxes.BigLook look = BuildingBoxes.BigDecision(b, city, config, (x, y) => 0f, out MeshyModel big, out Matrix4x4 m, out _, out _);
                if (look == BuildingBoxes.BigLook.SingleModel && big != null) return RoofMeters(big, big.sizeMeters.y * m.GetColumn(1).magnitude);
                return ExtrudedBuildings.HeightMetersOf(plan, b, config);
            }
            if (BuildingBoxes.TryStaticModelPlacement(b, city, config, (x, y) => 0f, out MeshyModel model, out _, out float height)) return RoofMeters(model, height);
            return config.BuildingBoxHeightMeters(b.Height);
        }

        private static float RoofMeters(MeshyModel model, float drawn) =>
            model != null && model.id == "factory" ? drawn * BuildingTypes.ModelHeightMeters("factory") / model.sizeMeters.y : drawn;
    }
}
