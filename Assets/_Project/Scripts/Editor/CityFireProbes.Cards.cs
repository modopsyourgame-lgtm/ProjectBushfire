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
    /// 장비 카드 상태 표시 · 호출부호 중복(2026-12-17 · 브랜치 claude/unit-auto 4단계).
    /// ① 상태 줄은 할 일만, 물 상태는 물 막대 옆에 따로 — 모든 조합에서 글자가 맞는지 ② 소방차 호출부호가 새 게임 · 구매 · 불러오기에서 안 겹치는지.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Card Texts And Names")]
        public static void RunCardTextsAndNames() => Run("장비 카드 글자 · 호출부호", CheckCardTextsAndNames);

        private static bool CheckCardTextsAndNames(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;

            // ① 카드 글자 — 활동 × 물 양
            using (var session = new GameSession(config, catalog, 5, stationStorage: true, cityFires: true))
            {
                FireTruck truck = session.Units.Trucks[0];
                float cap = truck.WaterCapacity;
                var expectedStatus = new Dictionary<TruckActivity, string>
                {
                    [TruckActivity.Idle] = "대기", [TruckActivity.Suppressing] = "작업 중", [TruckActivity.Slowing] = "작업 중", [TruckActivity.Moving] = "출동 중",
                    [TruckActivity.Returning] = "복귀 중", [TruckActivity.Refilling] = "충전 중", [TruckActivity.Evacuating] = "이탈 중",
                };
                var waters = new (string label, float water, string warning)[]
                {
                    ("가득", cap, null), ("21%", cap * .21f, null), ("20%", cap * .20f, "물 부족"), ("5%", cap * .05f, "물 부족"), ("0", 0f, "물 없음"),
                };
                int checks = 0, wrong = 0;
                foreach (var pair in expectedStatus)
                    foreach (var w in waters)
                    {
                        truck.SetStateForTest(w.water, pair.Key);
                        var (status, warning) = Bushfire.FireSimRunner.TruckCardTexts(truck);
                        checks++;
                        if (status != pair.Value || warning != w.warning)
                        {
                            wrong++;
                            report.AppendLine($"    ✘ {pair.Key} + 물 {w.label}: 상태 「{status}」(기대 「{pair.Value}」) · 물 글자 「{warning ?? "-"}」(기대 「{w.warning ?? "-"}」)");
                        }
                    }
                foreach (var (act, label, water) in new[] { (TruckActivity.Suppressing, "작업 중 + 물 부족", cap * .1f), (TruckActivity.Idle, "대기 + 물 부족", cap * .1f), (TruckActivity.Returning, "복귀 중 + 물 없음", 0f) })
                {
                    truck.SetStateForTest(water, act);
                    var (status, warning) = Bushfire.FireSimRunner.TruckCardTexts(truck);
                    report.AppendLine($"    {label}: 상태 줄 「{status}」 · 물 막대 옆 「{warning}」");
                }
                ok &= Expect(report, wrong == 0, $"카드 글자 {checks}가지 조합(활동 7 × 물 5) 전부 맞다 — 상태 줄은 할 일만 · 물 상태는 따로(20% 이하 물 부족 · 0 물 없음)");
                var bar = new[] { Bushfire.FireSimRunner.TruckWaterDisplay(Fill(truck, cap)).bar, Bushfire.FireSimRunner.TruckWaterDisplay(Fill(truck, cap * .15f)).bar, Bushfire.FireSimRunner.TruckWaterDisplay(Fill(truck, 0f)).bar };
                ok &= Expect(report, bar[0] != bar[1] && bar[1] != bar[2] && bar[0] != bar[2], "물 막대 색: 정상 · 20% 이하 주황 · 0 빨강이 서로 다르다");
            }

            // ② 호출부호 겹침
            int duplicates = 0;
            using (var fresh = new GameSession(config, catalog, 9, stationStorage: true, cityFires: true))
                duplicates += DuplicateNames(fresh.Units.Trucks);
            ok &= Expect(report, duplicates == 0, $"새 게임: 소방차 호출부호 겹침 {duplicates}건");

            SimConfig fifty = CloneWithTruckCount(config, 50);
            try
            {
                using var big = new GameSession(fifty, catalog, 9, stationStorage: true, cityFires: true);
                int dup = DuplicateNames(big.Units.Trucks);
                report.AppendLine($"    소방차 {big.Units.Trucks.Count}대: {string.Join(" ", big.Units.Trucks.Take(8).Select(t => t.Name))} …");
                // 구매 반복 — 같은 세션에서 판을 다시 세우며(구매 · 다음 불 때마다 같은 길) 이름이 안 흔들리고 안 겹치는가
                string before = string.Join(",", big.Units.Trucks.Select(t => t.Name));
                for (int r = 0; r < 5; r++) { big.RebuildForNewFire(); dup += DuplicateNames(big.Units.Trucks); }
                bool stable = before == string.Join(",", big.Units.Trucks.Select(t => t.Name));
                ok &= Expect(report, big.Units.Trucks.Count == 50 && dup == 0 && stable, $"50대 + 다시 세우기 5번: 겹침 {dup}건 · 이름 순서 그대로 {stable}");
            }
            finally { UnityEngine.Object.DestroyImmediate(fifty); }

            // 구매 반복 — 상점에서 소방차를 끝까지 사며 매번 겹침이 없는가
            using (var shop = new GameSession(config, catalog, 14, stationStorage: true, cityFires: true))
            {
                shop.Profile.Earn(50_000_000f);
                int shopDup = DuplicateNames(shop.Units.Trucks);
                for (int guard = 0; guard < 8 && shop.Profile.TryBuy(UpgradeKind.ExtraTruck, out _); guard++)
                {
                    shop.RebuildForNewFire();
                    shopDup += DuplicateNames(shop.Units.Trucks);
                }
                ok &= Expect(report, shopDup == 0, $"상점 구매 반복(소방차 {shop.Units.Trucks.Count}대): 겹침 {shopDup}건");

                // 불러오기 — 저장 → 읽기 → 적용. 이름은 저장하지 않고 시드로 다시 뽑으므로 옛 저장도 같은 길을 지난다.
                GameSnapshot captured = shop.Capture();
                string json = JsonUtility.ToJson(captured);
                LoadResult read = SaveService.Parse(json);
                using var target = new GameSession(config, catalog, 1, stationStorage: true, airBases: true, cityFires: true);
                target.Apply(read.Snapshot, 1);
                int loadDup = DuplicateNames(target.Units.Trucks);
                ok &= Expect(report, read.Ok && loadDup == 0 && target.Units.Trucks.Count == shop.Units.Trucks.Count, $"저장 → 불러오기(소방차 {target.Units.Trucks.Count}대): 겹침 {loadDup}건");
            }
            return ok;
        }

        private static FireTruck Fill(FireTruck truck, float water) { truck.SetStateForTest(water, TruckActivity.Idle); return truck; }

        private static int DuplicateNames(IReadOnlyList<FireTruck> trucks) => trucks.GroupBy(t => t.Name).Where(g => g.Count() > 1).Sum(g => g.Count() - 1);
    }
}
