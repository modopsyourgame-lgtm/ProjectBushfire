using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>도시 화재 1단계 — 건물 화재 정산 검사(⑧). 씬 없이 돈다.</summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Building Settlement")]
        public static void RunBuildingSettlement() => Run("건물 화재 정산", CheckBuildingSettlement);

        private static bool CheckBuildingSettlement(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            SimConfig config = QuietBuildingConfig(baseConfig);
            try { return CheckBuildingSettlement(report, config, catalog); }
            finally { Object.DestroyImmediate(config); }
        }

        private static bool CheckBuildingSettlement(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            bool ok = true;
            using var session = new GameSession(config, catalog, 4242, cityFires: true);
            session.Grid.Quiet = true;
            BuildingFires fires = session.Buildings;
            foreach (FireTruck truck in session.Units.Trucks) truck.DrainForTest();
            Vector2Int hq = session.Units.Station.Cell;
            int settled = 0;
            BuildingSettlement last = null;
            session.BuildingIncidentFinished += s => { settled++; last = s; };

            // 첫 불(게임 2분 예약)은 이 검사에 섞이지 않게 먼저 지나가게 둔다 — 꺼 버린다.
            for (int i = 0, n = TicksForMinutes(config, 3f); i < n; i++) session.Advance(config.TickInterval, publishReceipt: () => { });
            foreach (Building b in fires.All.Where(b => b.IsBurning).ToList()) fires.SetIntensityForTest(b, 0f);
            settled = 0;

            // (1) 건물 하나를 끈다 → +300.
            float points0 = session.Profile.Points, earned0 = session.Mission.Ledger.EarnedPoints;
            int fires0 = session.Mission.Ledger.Fires;
            Building a = FarBuilding(fires, hq, 45f, b => b.Height == BuildingHeight.Low);
            fires.IgniteForTest(a);
            session.Advance(config.TickInterval, publishReceipt: () => { });
            fires.SetIntensityForTest(a, 0f);
            ok &= Expect(report, settled == 1 && last != null && last.Extinguished == 1 && last.Collapsed == 0 &&
                Mathf.Approximately(last.Net, config.BuildingExtinguishPoints) &&
                Mathf.Approximately(session.Profile.Points - points0, config.BuildingExtinguishPoints) &&
                Mathf.Approximately(session.Mission.Ledger.EarnedPoints - earned0, config.BuildingExtinguishPoints) &&
                session.Mission.Ledger.Fires == fires0 + 1,
                $"건물 하나를 끄면 +{config.BuildingExtinguishPoints:N0} (보유 +{session.Profile.Points - points0:N0} · 한 해 장부 번 돈 +{session.Mission.Ledger.EarnedPoints - earned0:N0} · 불 수 +{session.Mission.Ledger.Fires - fires0})");
            ok &= Expect(report, last != null && last.Title.StartsWith("건물 화재 · ") && last.Title.EndsWith("진화 완료"),
                $"영수증 제목 「{last?.Title}」");

            // (2) 무너지게 둔다 → −500, 보유 포인트에는 0.
            float points1 = session.Profile.Points;
            Building c = FarBuilding(fires, hq, 45f, b => b.Height == BuildingHeight.Low && b.Id != a.Id);
            fires.IgniteForTest(c);
            fires.SetIntensityForTest(c, 100f);
            for (int i = 0, n = TicksForMinutes(config, config.BuildingCollapseGameMinutes + 2f); i < n && settled < 2; i++)
                session.Advance(config.TickInterval, publishReceipt: () => { });
            ok &= Expect(report, settled == 2 && last.Collapsed == 1 && last.Extinguished == 0 &&
                Mathf.Approximately(last.Net, -config.BuildingCollapsePenalty) && last.Credited == 0f &&
                Mathf.Approximately(session.Profile.Points, points1) && c.State == BuildingState.Collapsed,
                $"무너지면 −{config.BuildingCollapsePenalty:N0} · 보유 포인트에는 0 (보유 변화 {session.Profile.Points - points1:N0}) · 제목 「{last?.Title}」");

            // (3) 한 사건에 둘 끄고 하나 무너짐 → +100. 같은 건물을 두 번 꺼도 한 채로 센다. 지킨 건물을 센다.
            Building d = FarBuilding(fires, hq, 45f, b => b.Height == BuildingHeight.Low && b.Neighbours.Length >= 3 &&
                b.Neighbours.All(n => fires.All[n].CanIgnite) && b.Id != a.Id && b.Id != c.Id);
            fires.IgniteForTest(d);
            BuildingIncident incident = fires.ActiveIncidents.First(i => i.Buildings.Contains(d.Id));
            Building e = fires.All[d.Neighbours[0]], f = fires.All[d.Neighbours[1]];
            // 같은 사건으로 번진 것처럼 — 검사용 진입점이 없어 이웃 착화를 산불 경로로 대신하지 않고 세기만 맞춘다.
            typeof(BuildingFires).GetMethod("Ignite", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Invoke(fires, new object[] { e, incident, false });
            typeof(BuildingFires).GetMethod("Ignite", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Invoke(fires, new object[] { f, incident, false });
            fires.SetIntensityForTest(e, 0f);
            typeof(BuildingFires).GetMethod("Ignite", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Invoke(fires, new object[] { e, incident, false });   // 다시 붙었다
            fires.SetIntensityForTest(e, 0f);                    // 또 껐다 — 한 채
            fires.SetIntensityForTest(f, 0f);
            fires.SetIntensityForTest(d, 100f);
            float points2 = session.Profile.Points;
            for (int i = 0, n = TicksForMinutes(config, config.BuildingCollapseGameMinutes + 2f); i < n && settled < 3; i++)
                session.Advance(config.TickInterval, publishReceipt: () => { });
            float expectNet = 2f * config.BuildingExtinguishPoints - config.BuildingCollapsePenalty;
            ok &= Expect(report, settled == 3 && last.Extinguished == 2 && last.Collapsed == 1 && Mathf.Approximately(last.Net, expectNet) &&
                Mathf.Approximately(session.Profile.Points - points2, Mathf.Max(0f, expectNet)) && last.Protected >= 1,
                $"끈 2채(한 채는 두 번 껐다) · 무너진 1채 → {last?.Net:+#,0;−#,0;0} (기대 {expectNet:+#,0;−#,0;0}) · 지킨 건물 {last?.Protected}채");

            // 대조군 — 숲 지도 세션에는 건물 화재가 없다(옛 규칙).
            using var forest = new GameSession(config, catalog, 4242);
            ok &= Expect(report, forest.Buildings == null && forest.Grid.Buildings == null, "숲 지도 세션에는 건물 화재가 없다(대조군)");
            return ok;
        }
    }
}
