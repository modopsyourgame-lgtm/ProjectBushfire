using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 물 대주기(2026-12-21 · 사람 결정 · 브랜치 claude/ladder-truck). 사다리를 편 채 쏘는 사다리차에 30m 안에 정차한 일반 소방차가 물을 대준다.
    ///   ⑩ 조건 — 자기 불에 쏘는 중인 일반 소방차 · 30m 밖에 선 일반 소방차는 안 대준다 · 대주는 동안 사다리차 자기 물은 안 준다.
    ///   ⑪ 자동 다음 불 — 낮은 불을 끈 일반 소방차가 150m 안에서 사다리차가 일하는 초고층 불로 대주러 간다.
    /// 세션은 게임처럼 기지 보관을 켠다(빈 탱크는 기지로 돌아가 충전).
    ///   ⑫ 진압 — 초고층 불 10건(3시드 · 5~10층)에 사다리차 1 + 일반 1 / 사다리차 1 + 일반 2 → 끈 비율 · 걸린 시간 · 대주기 전환 횟수(목표: 1 + 2에서 8/10 이상).
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Ladder Water Supply")]
        public static void RunLadderSupply() => Run("사다리차 물 대주기", CheckLadderSupply);

        private static SimConfig QuietCityConfig(SimConfig config)
        {
            var quietConfig = Object.Instantiate(config);
            var quiet = new SerializedObject(quietConfig);
            quiet.FindProperty("buildingFireSummerIntervalSeconds").floatValue = 1e7f;
            quiet.FindProperty("buildingFireWinterIntervalSeconds").floatValue = 1e7f;
            quiet.ApplyModifiedPropertiesWithoutUndo();
            return quietConfig;
        }

        private static Building NearestTower(GameSession s) =>
            s.Buildings.All.Where(b => b.Height == BuildingHeight.SuperTall && !b.NoFire)
                .OrderBy(b => Vector2.Distance(b.Center, s.Units.Station.Cell)).FirstOrDefault();

        /// <summary>사다리차 한 대를 초고층 불에 보내 다 펼 때까지 돌린다(대주는 차 없이). 다 폈으면 참.</summary>
        private static bool DeployLadderOn(GameSession s, LadderTruck ladder, Building tower, float dt)
        {
            s.Units.SelectOnly(ladder);
            s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
            for (int i = 0; i < 9000 && !(ladder.Ladder == LadderState.Deployed && ladder.BuildingSprayTicks > 0); i++)
            {
                s.Buildings.SetIntensityForTest(tower, 30f);
                s.Advance(dt);
            }
            return ladder.Ladder == LadderState.Deployed;
        }

        private static bool CheckLadderSupply(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            float range = config.LadderSupplyRangeCells;
            report.AppendLine($"  설정: 대주기 거리 {range * 20f:F0}m · 사다리차 물 {config.LadderWaterCapacity:F0}L · 분사량 {config.SprayWaterPerCell / config.SprayDurationSeconds:F0}L/초");
            SimConfig quiet = QuietCityConfig(config);
            try
            {
                // ── ⑩ 조건 ────────────────────────────────────────────
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    using GameSession s = NewLadderSession(quiet, catalog, seed, 2, 1, stationStorage: true);
                    Building tower = NearestTower(s);
                    LadderTruck ladder = s.Units.LadderTrucks[0];
                    FireTruck a = s.Units.Trucks[0], b = s.Units.Trucks[1];
                    s.Buildings.IgniteForTest(tower, 7);
                    if (!DeployLadderOn(s, ladder, tower, dt)) { ok &= Expect(report, false, $"시드 {seed}: 사다리차를 못 폈다({ladder.StatusText})"); continue; }

                    // 1) 일반 소방차 a로 사다리차를 누른다 → 사다리차 30m 안에 서서 대준다 · 사다리차 자기 물은 안 준다.
                    ClickLadder(s, ladder, a);
                    int supplyTicks = 0, ownDropWhileSupplied = 0, invariantBreaks = 0;
                    float maxDist = 0f;
                    for (int i = 0; i < 6000; i++)
                    {
                        s.Buildings.SetIntensityForTest(tower, 30f);
                        if (ladder.Supplier == null) ladder.RefillForTest();   // 대주는 차가 오기 전에 사다리차가 비어 기지로 가지 않게(조건 검사만)
                        float ownStart = ladder.Water;
                        s.Advance(dt);
                        if (ladder.Supplier != null)
                        {
                            supplyTicks++;
                            maxDist = Mathf.Max(maxDist, Vector2.Distance(ladder.Supplier.Position, ladder.Position) * 20f);
                            if (ladder.Water < ownStart - 1e-4f) ownDropWhileSupplied++;
                            if (ladder.Supplier.Activity == TruckActivity.Suppressing || ladder.Supplier.Velocity.sqrMagnitude > 1e-8f) invariantBreaks++;
                        }
                        if (supplyTicks >= 200) break;
                    }
                    ok &= Expect(report, supplyTicks >= 200 && ownDropWhileSupplied == 0 && invariantBreaks == 0 && maxDist <= range * 20f + .01f &&
                                         a.IsSupplyingWater && FireSimRunner.TruckStatus(a).text == "물 대주는 중",
                        $"시드 {seed} ⑩-1 일반 소방차를 초고층 불로 → 사다리차 옆 {Vector2.Distance(a.Position, ladder.Position) * 20f:F1}m에 서서 대줌 {supplyTicks}틱 · " +
                        $"그동안 사다리차 자기 물 줄어든 틱 {ownDropWhileSupplied} · 대주는 차 거리 최대 {maxDist:F1}m · 상태 「{FireSimRunner.TruckStatus(a).text}」 · 사다리차 「{FireSimRunner.TruckStatus(ladder).text}」");

                    // 2) a를 자기가 닿는 낮은 불(사다리차 근처)에 쏘게 한다 → 쏘는 동안 안 대준다.
                    // 사다리차 30m 안에서 쏠 수 있는 낮은 불(1층 · 1.5m) — 사다리차에서 35m 안 건물 중 일반 소방차에 가장 가까운 것.
                    Building low = s.Buildings.All.Where(x => x.CanIgnite && x != tower && BuildingFires.DistanceTo(x, ladder.Position) * 20f <= 35f)
                        .OrderBy(x => BuildingFires.DistanceTo(x, a.Position)).FirstOrDefault();
                    if (low != null)
                    {
                        s.Buildings.IgniteForTest(low);
                        a.RefillForTest();   // 대주느라 줄어든 물 — 자기 불에 쏠 물을 채워 둔다(조건 검사만)
                        s.Units.SelectOnly(a);
                        s.Units.CommandAt(s.Grid, low.Footprint.position, useRoads: true);
                        int ownSprayTicks = 0, suppliedWhileOwn = 0, ownNear = 0;
                        for (int i = 0; i < 3000 && ownNear < 100; i++)
                        {
                            s.Buildings.SetIntensityForTest(tower, 30f);
                            if (ladder.Supplier == null) ladder.RefillForTest();
                            if (low.IsBurning) s.Buildings.SetIntensityForTest(low, 30f);
                            s.Advance(dt);
                            if (a.Activity == TruckActivity.Suppressing && a.LastSprayBuildingId == low.Id)
                            {
                                ownSprayTicks++;
                                if (Vector2.Distance(a.Position, ladder.Position) <= range) ownNear++;   // 30m 안에서 쏜 틱 — 거리로는 대줄 수 있는 자리
                                if (ladder.Supplier == a) suppliedWhileOwn++;
                            }
                        }
                        ok &= Expect(report, ownNear >= 100 && suppliedWhileOwn == 0,
                            $"시드 {seed} ⑩-2 자기 불(건물 #{low.Id} · 1층)에 쏘는 중 {ownSprayTicks}틱(그중 사다리차 30m 안 {ownNear}틱) — 그동안 대준 틱 {suppliedWhileOwn} · 사다리차와 {Vector2.Distance(a.Position, ladder.Position) * 20f:F1}m");
                        s.Buildings.SetIntensityForTest(low, 0f);
                    }
                    else ok &= Expect(report, false, $"시드 {seed} ⑩-2 사다리차 35m 안에 불을 놓을 건물이 없다");

                    // 3) b를 사다리차에서 30m 넘는 도로 칸으로 옮겨 세운다(땅 찍기 · 이동) → 안 대준다.
                    s.Units.SelectOnly(a);
                    s.Units.CommandAt(s.Grid, s.Units.Station.Cell, useRoads: true);   // a는 기지로(대주는 차가 b 하나만 남게)
                    Vector2Int far = default;
                    bool foundFar = false;
                    for (int r = 3; r <= 6 && !foundFar; r++)
                        for (int dy = -r; dy <= r && !foundFar; dy++)
                            for (int dx = -r; dx <= r && !foundFar; dx++)
                            {
                                var c = new Vector2Int(Mathf.FloorToInt(ladder.Position.x) + dx, Mathf.FloorToInt(ladder.Position.y) + dy);
                                if (!s.Grid.VehicleCanStandAt(c.x, c.y)) continue;
                                float d = Vector2.Distance(new Vector2(c.x + .5f, c.y + .5f), ladder.Position) * 20f;
                                if (d >= 45f && d <= 70f) { far = c; foundFar = true; }
                            }
                    s.Units.SelectOnly(b);
                    s.Units.CommandAt(s.Grid, far, useRoads: true);
                    int farStill = 0, farSupplied = 0;
                    float ownBefore = ladder.Water;
                    for (int i = 0; i < 6000 && farStill < 200; i++)
                    {
                        s.Buildings.SetIntensityForTest(tower, 30f);
                        if (ladder.Supplier == null) ladder.RefillForTest();
                        s.Advance(dt);
                        if (b.Velocity.sqrMagnitude < 1e-8f && Vector2.Distance(b.Position, ladder.Position) > range + 1e-3f && b.Activity != TruckActivity.Moving)
                        {
                            farStill++;
                            if (ladder.Supplier == b) farSupplied++;
                        }
                    }
                    ok &= Expect(report, foundFar && farStill >= 200 && farSupplied == 0,
                        $"시드 {seed} ⑩-3 {Vector2.Distance(b.Position, ladder.Position) * 20f:F0}m에 선 일반 소방차(30m 밖) {farStill}틱 — 대준 틱 {farSupplied} · 사다리차 자기 물 {ownBefore:F0} → {ladder.Water:F0}L");
                }

                // ── ⑪ 자동 다음 불 ───────────────────────────────────
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    using GameSession s = NewLadderSession(quiet, catalog, seed, 1, 1, stationStorage: true);
                    Building tower = NearestTower(s);
                    LadderTruck ladder = s.Units.LadderTrucks[0];
                    FireTruck a = s.Units.Trucks[0];
                    s.Buildings.IgniteForTest(tower, 8);
                    if (!DeployLadderOn(s, ladder, tower, dt)) { ok &= Expect(report, false, $"시드 {seed} ⑪ 사다리차를 못 폈다"); continue; }
                    Building low = s.Buildings.All.Where(x => x.CanIgnite && x.Height == BuildingHeight.Low && BuildingFires.DistanceTo(x, tower.Center) is > 2f and < 6f)
                        .OrderBy(x => ((uint)x.Id * 2654435761u ^ (uint)seed) % 9973).FirstOrDefault();
                    if (low == null) { report.AppendLine($"    시드 {seed} ⑪ 초고층 둘레 40~120m에 낮은 건물이 없어 건너뜀"); continue; }
                    s.Buildings.IgniteForTest(low);
                    s.Buildings.SetIntensityForTest(low, 30f);
                    s.Units.SelectOnly(a);
                    s.Units.CommandAt(s.Grid, low.Footprint.position, useRoads: true);
                    bool joined = false, gotSupply = false;
                    for (int i = 0; i < 9000 && !gotSupply; i++)
                    {
                        s.Buildings.SetIntensityForTest(tower, 30f);
                        if (ladder.Supplier == null) ladder.RefillForTest();
                        s.Advance(dt);
                        joined |= a.SupportBuilding == tower || ladder.Supplier == a;
                        gotSupply |= a.LastSprayBuildingId == tower.Id && a.Activity == TruckActivity.Suppressing;
                    }
                    ok &= Expect(report, !low.IsBurning && gotSupply && !joined,   // 2026-12-23 — 저절로 대주지 않고 직접 쏜다
                        $"[낮은 불 분사 {a.BuildingSprayTicks}틱 · 끝 상태 {a.Activity}/{a.IdleReason} · 사다리차와 {Vector2.Distance(a.Position, ladder.Position) * 20f:F0}m · 물 {a.Water:F0}] 시드 {seed} ⑪ 낮은 불 #{low.Id}({BuildingFires.DistanceTo(low, tower.Center) * 20f:F0}m)을 끈 일반 소방차 → 초고층 불에 직접 쏨 {gotSupply} · 저절로 대줌 {joined} · 낮은 불 {(low.IsBurning ? "타는 중" : "꺼짐")}");
                }

                // ── ⑫ 진압 — 초고층 불 10건 ──────────────────────────
                // 세 갈래로 잰다 — 목표 판정은 ㉮(게임 규칙 그대로 · 사람 손 없음)다.
                //   ㉮ 게임 규칙 — 빈 탱크는 기지로 돌아가 충전하고 거기 선다(지금 규칙 · 다음 불은 150m 안만).
                //   ㉯ ㉮ + 사람이 다시 보냄 — 기지에서 다 채우고 선 차를 그 불로 다시 찍는다(사람이 하는 일을 흉내).
                //   ㉰ 옛 검사 세션 — 기지 보관 없이 가까운 급수 지점에서 채우고 제자리로 돌아온다(게임에는 없는 흐름 · 비교용).
                int[] seeds = { 101, 202, 303 };
                foreach (var (variant, storage, resend) in new[] { ("㉮ 게임 규칙", true, false) })   // ㉯ · ㉰(2026-12-21 비교용)는 2026-12-22 「돌아갈 불」 뒤 뺐다
                {
                    var wins = new Dictionary<int, int> { [1] = 0, [2] = 0 };
                    var minutes = new Dictionary<int, List<float>> { [1] = new(), [2] = new() };
                    var switches = new Dictionary<int, int> { [1] = 0, [2] = 0 };
                    var supplied = new Dictionary<int, float> { [1] = 0f, [2] = 0f };
                    var own = new Dictionary<int, float> { [1] = 0f, [2] = 0f };
                    var refills = new Dictionary<int, int> { [1] = 0, [2] = 0 };
                    var resends = new Dictionary<int, int> { [1] = 0, [2] = 0 };
                    var trips = new Dictionary<int, int> { [1] = 0, [2] = 0 };
                    var otherSpray = new Dictionary<int, int> { [1] = 0, [2] = 0 };
                    int cases = 0;
                    report.AppendLine($"  ⑫ {variant}");
                    for (int k = 0; k < 10; k++)
                    {
                        int seed = seeds[k % 3] + 1000 * (k / 3);
                        int floor = config.HighRiseFireMinFloor + k % (config.HighRiseFireMaxFloor - config.HighRiseFireMinFloor + 1);
                        cases++;
                        var line = new StringBuilder($"    {k + 1}) 시드 {seed} · {floor}층({config.FireHeightOfFloor(floor):F1}m)");
                        foreach (int pumpers in new[] { 1, 2 })
                        {
                            using GameSession s = NewLadderSession(quiet, catalog, seed, pumpers, 1, stationStorage: storage);
                            Building tower = NearestTower(s);
                            s.Buildings.IgniteForTest(tower, floor);
                            s.Buildings.SetIntensityForTest(tower, 30f);
                            LadderTruck ladder = s.Units.LadderTrucks[0];
                            var sent = new List<FireTruck> { ladder };
                            sent.AddRange(s.Units.Trucks.Take(pumpers));
                            s.Units.SelectOnly(ladder);
                            s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                            ClickLadder(s, ladder, s.Units.Trucks.Take(pumpers).ToArray());   // 사다리차를 눌러 대주기
                            float t = 0f;
                            int fills = 0, again = 0, others = 0;
                            var lastWater = sent.ToDictionary(q => q, q => q.Water);
                            var filling = sent.ToDictionary(q => q, q => false);
                            for (int i = 0; i < 12000 && tower.IsBurning; i++)
                            {
                                s.Advance(dt);
                                t += dt;
                                foreach (FireTruck q in sent)
                                {
                                    // 빈 탱크 충전 — 물이 거의 0에서 다시 차기 시작한 때(상태 글자와 무관하게).
                                    if (!filling[q] && lastWater[q] < 1f && q.Water > lastWater[q] + 1e-3f) { fills++; filling[q] = true; }
                                    if (filling[q] && q.Water >= q.WaterCapacity - 1f) filling[q] = false;
                                    lastWater[q] = q.Water;
                                    if (q.Activity == TruckActivity.Suppressing && q.LastSprayBuildingId != tower.Id) others++;
                                    if (resend && q.IsStored && q.Water >= q.WaterCapacity - 1f)
                                    {
                                        s.Units.SelectOnly(q);
                                        s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                                        again++;
                                    }
                                }
                            }
                            bool won = !tower.IsBurning && tower.State != BuildingState.Collapsed;
                            if (won) { wins[pumpers]++; minutes[pumpers].Add(t / config.PlaybackRate / 60f); }
                            switches[pumpers] += ladder.SupplySwitches;
                            supplied[pumpers] += ladder.SuppliedLitres;
                            own[pumpers] += ladder.OwnLitresUsed;
                            refills[pumpers] += fills;
                            resends[pumpers] += again;
                            trips[pumpers] += sent.Sum(q => q.EmptyReturnTrips);
                            otherSpray[pumpers] += others;
                            line.Append($" | 사다리차 1 + 일반 {pumpers}: {(won ? $"꺼짐 {t / config.PlaybackRate / 60f:F1}분" : tower.State == BuildingState.Collapsed ? $"무너짐 {t / config.PlaybackRate / 60f:F1}분" : "못 끔")} · " +
                                        $"전환 {ladder.SupplySwitches} · 받은 물 {ladder.SuppliedLitres:F0}L · 자기 물 {ladder.OwnLitresUsed:F0}L · 빈 탱크 충전 {fills}" +
                                        (resend ? $" · 다시 보냄 {again}" : "") + $" · 기지 다녀옴 {sent.Sum(q => q.EmptyReturnTrips)}회 · 옮겨붙은 불 분사 {others}틱");
                        }
                        report.AppendLine(line.ToString());
                    }
                    string Med(List<float> v) => v.Count == 0 ? "-" : v.OrderBy(x => x).ElementAt(v.Count / 2).ToString("F1");
                    foreach (int p in new[] { 1, 2 })
                        report.AppendLine($"  ⑫ {variant} · 사다리차 1 + 일반 {p} — 끈 비율 {wins[p]}/{cases} · 걸린 시간(1배속) 평균 {(minutes[p].Count > 0 ? minutes[p].Average() : 0f):F1}분 · 중앙 {Med(minutes[p])}분 · 최대 {(minutes[p].Count > 0 ? minutes[p].Max() : 0f):F1}분 · " +
                                          $"대주기 전환 {switches[p]}회(10건 합) · 받은 물 {supplied[p]:F0}L · 자기 물 {own[p]:F0}L · 빈 탱크 충전 {refills[p]}회" +
                                          (resend ? $" · 다시 보냄 {resends[p]}회" : "") + $" · 기지 다녀온 횟수 {trips[p]}회 · 옮겨붙은 불 분사 {otherSpray[p]}틱");
                    // 목표는 보고만 한다(사람 결정 — 못 맞추면 수치를 바꾸지 말고 맞춘 데까지와 이유를 보고). 검사 실패로 치지 않는다.
                    report.AppendLine($"  {(wins[2] >= 8 ? "●" : "⚠")} ⑫ 목표 확인 {variant} — 사다리차 1 + 일반 2에서 {wins[2]}/{cases} (목표 8 이상)");
                }
            }
            finally { Object.DestroyImmediate(quiet); }
            return ok;
        }
    }
}
