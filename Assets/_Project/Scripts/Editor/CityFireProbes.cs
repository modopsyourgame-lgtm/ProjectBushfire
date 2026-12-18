using System;
using System.Collections.Generic;
using System.IO;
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
    /// 도시 화재 1단계(2026-12-12) 검사 — 씬 없이 <see cref="GameSession"/>(도시 화재 규칙)과 격자를 직접 돌린다.
    /// 항목마다 대조군(규칙을 끄거나 숲 지도에 같은 판정을 대 보기)을 같이 돌려, 검사가 실제로 ✘를 낼 수 있는지 보인다.
    /// 배치모드 실패는 종료 코드 1. docs/CITY_FIRE.md
    /// </summary>
    public static partial class CityFireProbes
    {
        private const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";
        private const string ShopPath = "Assets/_Project/Data/ShopCatalog.asset";

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe City Map")]
        public static void RunCityMap() => Run("도시 생성", CheckCityMap);

        // ── ① 도시 생성 ────────────────────────────────────────────

        private static bool CheckCityMap(StringBuilder report)
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            bool ok = true;

            // 옛 생성기(v1) — 옛 도시 저장(형식 7)이 이것으로 다시 만든다. 새 게임(v2)은 CityFireProbes.Rebuild의 ①.
            var city = new FireGrid(config, MapKind.City, 1);
            var again = new FireGrid(config, MapKind.City, 1);
            var forest = new FireGrid(config);
            CityLayout layout = city.City;
            ok &= Expect(report, layout != null && forest.City == null && forest.Kind == MapKind.Forest,
                "도시 생성기는 도시 배치를 만들고 숲 생성기(기본 생성자)는 안 만든다");
            if (layout == null) return false;

            var (low, high, superTall) = layout.CountByHeight();
            int buildingCells = layout.Buildings.Sum(b => b.Footprint.width * b.Footprint.height);
            int total = city.Width * city.Height;
            int eucalypt = 0, vegetationOutside = 0, outside = 0, buildingFuelCells = 0;
            for (int y = 0; y < city.Height; y++)
                for (int x = 0; x < city.Width; x++)
                {
                    Cell cell = city.GetCell(x, y);
                    if (cell.fuel == config.ForestFuel) eucalypt++;
                    if (cell.fuel == config.BuildingFuel) buildingFuelCells++;
                    if (layout.InCity(x, y)) continue;
                    outside++;
                    if (cell.fuel != null && cell.fuel.Flammable && cell.fuel != config.BuildingFuel) vegetationOutside++;
                }
            report.AppendLine($"  기본 시드 {config.Seed}: 건물 {layout.Buildings.Count}채(낮음 {low} · 고층 {high} · 초고층 {superTall}) · " +
                              $"건물 칸 {buildingCells} · 숲(유칼립투스림) {eucalypt * 100f / total:F1}% · 도시 밖 가연지 {vegetationOutside * 100f / Mathf.Max(1, outside):F1}% · " +
                              $"소화전 {layout.Hydrants.Count}개");
            ok &= Expect(report, low > 0 && high > 0 && superTall == config.CitySuperTallCount, "등급별 건물이 다 있고 초고층은 정해진 수");
            ok &= Expect(report, buildingFuelCells == buildingCells, "건물 칸 연료와 건물 목록의 칸 수가 같다");
            ok &= Expect(report, layout.Hydrants.Count > 0 && layout.Hydrants.All(h => city.IsRoad(h.x, h.y) && layout.InCity(h.x, h.y)),
                "소화전은 도시 안 도로 칸에만 있다");

            bool zones = true;
            foreach (BuildingPlan plan in layout.Buildings)
            {
                Vector2 c = plan.Footprint.center;
                float d = Vector2.Distance(c, layout.Center);
                if (d > layout.Radius + 1f) zones = false;
                if (plan.Height == BuildingHeight.SuperTall && d > config.CitySuperTallRadiusCells + 1.5f) zones = false;
                if (plan.Footprint.width > 1 && d > layout.DowntownRadius + config.CityBlockCells) zones = false;
            }
            ok &= Expect(report, zones, "건물은 도시 안 · 초고층은 도심 한가운데 · 큰 건물(2×2)은 도심");

            bool same = city.MapSignature() == again.MapSignature() &&
                        layout.Buildings.SequenceEqual(again.City.Buildings, new PlanComparer()) &&
                        layout.Hydrants.SequenceEqual(again.City.Hydrants);
            ok &= Expect(report, same, "같은 시드는 같은 도시(지도 서명 · 건물 · 소화전)");
            ok &= Expect(report, city.MapSignature() != forest.MapSignature(), "도시 지도와 숲 지도는 다르다");

            // 다른 시드 — 같은 규칙으로 정해진다.
            SimConfig other = UnityEngine.Object.Instantiate(config);
            try
            {
                other.RestoreWorldIdentity(777, config.GridWidth, config.GridHeight);
                var otherCity = new FireGrid(other, MapKind.City, 1);
                var (l2, h2, s2) = otherCity.City.CountByHeight();
                report.AppendLine($"  시드 777: 건물 {otherCity.City.Buildings.Count}채(낮음 {l2} · 고층 {h2} · 초고층 {s2}) · 소화전 {otherCity.City.Hydrants.Count}개");
                ok &= Expect(report, otherCity.MapSignature() != city.MapSignature() && s2 == config.CitySuperTallCount && l2 > 0 && h2 > 0,
                    "다른 시드도 같은 규칙(등급 · 초고층 수)으로 다른 도시");
            }
            finally { UnityEngine.Object.DestroyImmediate(other); }

            // 기지 후보 — 본부는 도시 안, 차고는 도심 밖 6~8곳(도시 생성기 v2 · 2026-12-14 — 옛 도시는 주택가 넷), 헬기장은 도시 가장자리, 활주로는 도시 밖.
            // 새 게임 세션은 v2 도시라 판정도 그 세션의 도시로 한다(위의 layout은 옛 생성기 v1 지도).
            using (var session = new GameSession(config, catalog, 671, stationStorage: true, airBases: true, cityFires: true))
            {
                layout = session.Grid.City;
                float hq = layout.DistanceFromCenter(session.Units.Station.Cell.x, session.Units.Station.Cell.y);
                var garages = session.GarageSites;
                var air = session.AirSites;
                string Where(FireStation s) => $"{s.Cell}({layout.DistanceFromCenter(s.Cell.x, s.Cell.y):F0}{(s.HasGarageAccess || s.Kind != StationKind.Garage ? "" : " 출입로 없음")}{(s.Kind == StationKind.Garage ? " " + CityLayout.ZoneName(layout.ZoneAt(s.Cell.x, s.Cell.y)) : "")})";
                report.AppendLine($"  본부 {session.Units.Station.Cell}(중심에서 {hq:F0}칸) · 차고 후보 {string.Join(" ", garages.Select(Where))} · " +
                                  $"항공 {string.Join(" ", air.Select(s => s.AirStationName + Where(s)))}");
                foreach (FireStation g in garages.Where(s => !s.HasGarageAccess))
                {
                    var fp = g.GarageFootprint;
                    var e = new Vector2Int(Mathf.FloorToInt(g.GarageBounds.center.x), fp.yMin - 1);
                    var sb = new StringBuilder();
                    for (int yy = fp.yMax + 1; yy >= fp.yMin - 3; yy--)
                    {
                        for (int xx = fp.xMin - 3; xx <= fp.xMax + 2; xx++)
                        {
                            Cell c = session.Grid.GetCell(xx, yy);
                            char ch = fp.Contains(new Vector2Int(xx, yy)) ? 'G' : xx == e.x && yy == e.y ? 'E' :
                                c.isWater ? '~' : session.Grid.IsRoad(xx, yy) ? '#' : c.fuel == config.BuildingFuel ? 'B' : '.';
                            sb.Append(ch);
                        }
                        sb.Append(" | ");
                    }
                    report.AppendLine($"  출입로 없는 후보 {g.Cell} 차고칸 {g.GarageCell} 자리 {fp} 경계 {g.GarageBounds} 입구 {e}: {sb}");
                    var wp = string.Join(" ", session.Units.WaterPoints.Select(w => w.Cell.ToString()));
                    var others = string.Join(" ", garages.Select(s => s.GarageFootprint.ToString()));
                    report.AppendLine($"    급수 지점 {wp} · 차고 자리들 {others} · 입구 칸 {session.Grid.GetCell(e.x, e.y).fuel?.name} 물 {session.Grid.IsWater(e.x, e.y)}");
                }
                // 생성기 v4(OSM · 사각 도시 · 2026-12-18) — 본부는 도시 사각 안(가운데 가까이), 헬기장은 사각 가장자리 15칸 안, 활주로는 사각 밖.
                bool square = layout.Bounds != null;
                Vector2Int hqCell = session.Units.Station.Cell;
                ok &= Expect(report, square ? layout.InCity(hqCell.x, hqCell.y) : hq <= layout.DowntownRadius, square ? "본부는 도시(사각) 안" : "본부는 도시(도심) 안");
                // v4(OSM)는 ① 도심 조각이 도시의 4분의 1이라 차고를 도심에도 둔다(생성기 주석).
                ok &= Expect(report, garages.Count >= 6 && garages.Count <= FireStation.MaxGarages && garages.All(s => s.HasGarageAccess &&
                        (square || layout.ZoneAt(s.Cell.x, s.Cell.y) != CityZone.Downtown)), square ? $"차고 후보 {garages.Count}곳(6~8) · 출입로 있음" : $"차고 후보 {garages.Count}곳(6~8) 모두 도심 밖 · 출입로 있음");
                var pads = air.Where(s => s.Kind == StationKind.Helipad).ToList();
                var runways = air.Where(s => s.Kind == StationKind.Runway).ToList();
                ok &= Expect(report, pads.Count == FireStation.HelipadSiteCount && pads.All(s => square
                        ? layout.NearCity(s.Cell.x, s.Cell.y, 15f) && !layout.InCity(s.Cell.x, s.Cell.y)
                        : Mathf.Abs(layout.DistanceFromCenter(s.Cell.x, s.Cell.y) - layout.Radius) <= 15f), "헬기장 후보 셋 모두 도시 가장자리(±15칸)");
                ok &= Expect(report, runways.Count == FireStation.RunwaySiteCount && runways.All(s => square
                        ? !layout.InCity(s.Cell.x, s.Cell.y) : layout.DistanceFromCenter(s.Cell.x, s.Cell.y) > layout.Radius), "활주로 후보 둘 모두 도시 밖");
                ok &= Expect(report, session.Grid.Kind == MapKind.City, "도시 화재 규칙 세션은 도시 지도로 시작한다");
            }

            // 대조군 — 같은 판정을 숲 지도(도시 규칙 없음)에 대면 ✘가 나와야 한다(검사가 실제로 가르는가).
            bool controlFails = forest.City == null;
            report.AppendLine(controlFails ? "  ✔ 대조군: 숲 지도에는 도시 배치가 없어 위 판정이 성립하지 않는다(✘ 쪽)" : "  ✘ 대조군이 갈리지 않는다");
            return ok && controlFails;
        }

        private sealed class PlanComparer : IEqualityComparer<BuildingPlan>
        {
            public bool Equals(BuildingPlan a, BuildingPlan b) => a.Footprint.Equals(b.Footprint) && a.Height == b.Height;
            public int GetHashCode(BuildingPlan p) => p.Footprint.GetHashCode() ^ (int)p.Height;
        }

        // ── ② 구역 잠금 없음 ───────────────────────────────────────

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe No Region Locks")]
        public static void RunNoRegions() => Run("구역 잠금 없음", CheckNoRegions);

        private static bool CheckNoRegions(StringBuilder report)
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            bool ok = true;

            // 구조 — 구역 API가 코드에서 사라졌다(바뀌기 전 코드에서는 이 검사가 ✘다: GameSession.IsRegionLocked · FireGrid.IsRegionLocked가 있었다).
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            string[] leftovers = new[] { typeof(GameSession), typeof(FireGrid), typeof(UnitManager), typeof(FireSimRunner) }
                .SelectMany(type => type.GetMembers(all).Where(m => m.Name.Contains("RegionLock") || m.Name.Contains("RegionUnlock") ||
                    m.Name == "Regions" || m.Name == "OpenRegionMask").Select(m => $"{type.Name}.{m.Name}"))
                .Distinct().ToArray();
            ok &= Expect(report, leftovers.Length == 0, "구역 잠금 코드가 없다" + (leftovers.Length > 0 ? " — 남음: " + string.Join(", ", leftovers) : ""));
            ok &= Expect(report, Type.GetType("Bushfire.Game.RegionLayout, Assembly-CSharp") == null, "구역 배치(RegionLayout) 형식이 없다");

            using var session = new GameSession(config, catalog, 671, stationStorage: true, airBases: true, cityFires: true);
            session.Grid.Quiet = true;
            FireGrid grid = session.Grid;
            FireTruck truck = session.Units.Trucks[0];

            // 지도 네 귀퉁이 · 가장자리 가운데 · 도시 한가운데 — 어디든 명령이 받아진다.
            var points = new[]
            {
                new Vector2Int(6, 6), new Vector2Int(grid.Width - 7, 6), new Vector2Int(6, grid.Height - 7),
                new Vector2Int(grid.Width - 7, grid.Height - 7), new Vector2Int(grid.Width / 2, 4), new Vector2Int(grid.Width / 2 + 3, grid.Height / 2 + 3),
            };
            int accepted = 0;
            foreach (Vector2Int point in points)
            {
                session.Units.SelectOnly(truck);
                string message = session.Units.CommandAt(grid, point, useRoads: true);
                bool good = !string.IsNullOrEmpty(message) && !message.Contains("잠긴");
                if (good) accepted++;
                else report.AppendLine($"    {point}: {message ?? "(응답 없음)"}");
            }
            ok &= Expect(report, accepted == points.Length, $"지도 어디든 소방차 명령을 받는다 ({accepted}/{points.Length})");

            // 기지 인수 — 차고 후보 전부(도시 v2 6~8곳) · 항공 기지 후보 다섯 모두 인수된다(구역 잠김 거부 없음).
            session.Profile.Earn(5_000_000f);
            int garages = 0;
            foreach (FireStation site in session.GarageSites)
                if (session.TryBuyGarage(site.Cell, out string why, allowDuringSeason: true)) garages++;
                else report.AppendLine($"    차고 {site.Cell}: {why}");
            ok &= Expect(report, garages == session.GarageSites.Count && garages >= 6, $"차고 후보 {garages}/{session.GarageSites.Count} 인수");

            var buyAir = typeof(GameSession).GetMethod("TryBuyAirStation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            int air = 0;
            foreach (FireStation site in session.AirSites)
            {
                var args = new object[] { site.AirStationId, null };
                if ((bool)buyAir.Invoke(session, args)) air++;
                else report.AppendLine($"    {site.AirStationName}: {args[1]}");
            }
            ok &= Expect(report, air == session.AirSites.Count && air > 0, $"항공 기지 후보 {air}/{session.AirSites.Count} 인수");
            return ok;
        }

        // ── ③ 산불 조건 ───────────────────────────────────────────

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Wildfire Condition")]
        public static void RunWildfireCondition() => Run("산불 조건", CheckWildfireCondition);

        private static bool CheckWildfireCondition(StringBuilder report)
        {
            // 숲 자연 발화 · 비화 문만 본다 — 건물에서 마당 풀로 번진 불(산불 조건과 무관, ⑦이 본다)과 건물 번짐 · 무작위 건물 불은 끈 사본으로.
            SimConfig config = QuietBuildingConfig(AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath));
            try { return CheckWildfireCondition(report, config, AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath)); }
            finally { UnityEngine.Object.DestroyImmediate(config); }
        }

        private static bool CheckWildfireCondition(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            bool ok = true;
            float tick = config.TickInterval;
            int TicksFor(float gameMinutes) => Mathf.CeilToInt(gameMinutes * 60f / config.FireTimeScale / tick);

            using var session = new GameSession(config, catalog, 4242, stationStorage: true, airBases: true, cityFires: true);
            session.Grid.Quiet = true;
            int started = 0;
            session.WildfireStarted += () => started++;

            // 1) 항공 장비 없음 — 여름 1년 차 600게임분 동안 숲 자연 발화 0(대기에 머문다) · 비화 꺼짐.
            int activeTicks = 0;
            for (int i = 0, n = TicksFor(600f); i < n; i++)
            {
                session.Advance(tick, publishReceipt: () => { });
                if (session.Mission.Phase == MissionPhase.Active) activeTicks++;
            }
            ok &= Expect(report, activeTicks == 0 && session.Mission.IgnitionCount == 0 && !session.WildfireUnlocked && started == 0 &&
                !session.Grid.SpotFiresAllowed && !session.Mission.NaturalIgnitionAllowed,
                $"항공 장비 없음: 여름 600게임분 숲 산불 0 (진행 틱 {activeTicks} · 비화 {(session.Grid.SpotFiresAllowed ? "켬" : "끔")})");

            // 2) 겨울 — 산불 0.
            session.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            CalendarStep step = session.Advance(tick, publishReceipt: () => { });
            int winterActive = 0;
            for (int i = 0, n = TicksFor(100f); i < n && session.Mission.Phase == MissionPhase.OffSeason; i++)
            {
                session.Advance(tick, publishReceipt: () => { });
                if (session.Mission.Phase == MissionPhase.Active) winterActive++;
            }
            ok &= Expect(report, step == CalendarStep.EnterOffSeason && winterActive == 0 && session.Mission.Phase == MissionPhase.OffSeason,
                "겨울에는 산불이 안 난다");

            // 3) 4년 차 여름(헬기 상점 해금) — 경헬기 한 대를 사면 다음 틱에 열리고 곧 숲(도시 밖)에서 산불이 난다.
            session.Mission.Season.ImportState(Season.OffSeason, 3, 0f);
            session.Mission.Season.ImportState(Season.OffSeason, 3, session.Mission.Season.WindowGameMinutes);
            step = session.Advance(tick, publishReceipt: () => { });
            session.SyncShopYear();
            for (int i = 0, n = TicksFor(30f); i < n; i++) session.Advance(tick, publishReceipt: () => { });
            bool stillQuiet = session.Mission.Phase == MissionPhase.Standby && !session.WildfireUnlocked;
            session.Profile.Earn(1_000_000f);
            bool bought = session.Profile.TryBuy(UpgradeKind.LightHeli, out string buyMessage);
            int ticksToFire = -1;
            for (int i = 0, n = TicksFor(30f); i < n; i++)
            {
                session.Advance(tick, publishReceipt: () => { });
                if (session.Mission.Phase == MissionPhase.Active) { ticksToFire = i; break; }
            }
            Vector2Int ignition = session.Mission.IgnitionCell;
            bool inForest = session.City != null && !session.City.InCity(ignition.x, ignition.y);
            ok &= Expect(report, step == CalendarStep.EnterFireSeason && stillQuiet && bought && session.WildfireUnlocked && started == 1 &&
                session.Grid.SpotFiresAllowed && ticksToFire >= 0 && inForest,
                $"경헬기 구매({buyMessage}) → 산불 열림(알림 {started}번) · {ticksToFire}틱 뒤 숲 발화 {ignition}(도시 중심에서 {session.City?.DistanceFromCenter(ignition.x, ignition.y):F0}칸)");

            // 4) 자연 발화 후보는 숲에서만 — 도시 지도에서 후보 400번을 뽑아 도시 안이 하나도 없다.
            var rng = new System.Random(99);
            int picks = 0, inCity = 0;
            for (int i = 0; i < 400; i++)
                if (session.Grid.TryPickNaturalIgnition(rng, out Vector2Int pick)) { picks++; if (session.City.InCity(pick.x, pick.y)) inCity++; }
            ok &= Expect(report, picks > 0 && inCity == 0, $"자연 발화 후보 {picks}번 중 도시 안 {inCity}");

            // 5) 한 번 열리면 장비를 잃어도 유지 · 저장 왕복으로도 유지 — 저장할 수 있는 겨울에서 본다(3년 차 겨울에 헬기를 사서 연다).
            using var keep = new GameSession(config, catalog, 77, stationStorage: true, airBases: true, cityFires: true);
            keep.Grid.Quiet = true;
            int keepStarted = 0;
            keep.WildfireStarted += () => keepStarted++;
            keep.Mission.Season.ImportState(Season.Fire, 3, config.SummerGameMinutes);
            keep.Advance(tick, publishReceipt: () => { });
            keep.SyncShopYear();
            keep.Profile.Earn(1_000_000f);
            bool winterBuy = keep.Profile.TryBuy(UpgradeKind.LightHeli, out _);
            keep.Advance(tick, publishReceipt: () => { });
            bool openedInWinter = keep.Mission.Phase == MissionPhase.OffSeason && keep.WildfireUnlocked && keepStarted == 1;
            ProfileState lost = keep.Profile.ExportState();
            lost.levels.RemoveAll(entry => entry.kind == (int)UpgradeKind.LightHeli);
            lost.aircraftHomes.Clear();
            keep.Profile.ImportState(lost);
            keep.Advance(tick, publishReceipt: () => { });
            GameSnapshot saved = keep.Capture();
            using var restored = new GameSession(config, catalog, 1, stationStorage: true, airBases: true, cityFires: true);
            int restoredStarted = 0;
            restored.WildfireStarted += () => restoredStarted++;
            restored.Apply(saved, 1);
            restored.Advance(tick, publishReceipt: () => { });
            ok &= Expect(report, winterBuy && openedInWinter && !keep.OwnsAerialEquipment && keep.WildfireUnlocked && saved.wildfireUnlocked &&
                restored.WildfireUnlocked && restoredStarted == 0 && restored.Grid.SpotFiresAllowed && keepStarted == 1,
                "겨울에 사도 열림(산불은 다음 여름부터) · 장비를 잃어도 열린 채 · 저장 왕복 뒤에도 열림(알림은 다시 안 울림)");

            // 대조군 — 도시 규칙을 끈 세션(벤치와 같다)은 항공 장비 없이도 숲에서 불이 난다. 게이트가 없으면 위 1)은 ✘다.
            using var control = new GameSession(config, catalog, 4242);
            control.Grid.Quiet = true;
            int controlFire = -1;
            for (int i = 0, n = TicksFor(30f); i < n; i++)
            {
                control.Advance(tick);
                if (control.Mission.Phase == MissionPhase.Active) { controlFire = i; break; }
            }
            ok &= Expect(report, controlFire >= 0 && control.WildfireAllowed, $"대조군(도시 규칙 끔): 항공 장비 없이 {controlFire}틱 뒤 발화");
            return ok;
        }

        // ── 공통 ──────────────────────────────────────────────────
        private static bool Expect(StringBuilder report, bool condition, string label)
        {
            report.AppendLine((condition ? "  ✔ " : "  ✘ ") + label);
            return condition;
        }

        private static void Run(string title, Func<StringBuilder, bool> body)
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.None);

            string previousOverride = SaveService.DirectoryOverride;
            string dir = Path.Combine(Path.GetTempPath(), "bushfire_city_probe_" + Guid.NewGuid().ToString("N"));
            SaveService.DirectoryOverride = dir;

            var report = new StringBuilder($"[{title} 프로브] 저장 폴더(임시) {dir}\n");
            bool ok;
            try { ok = body(report); }
            catch (Exception e) { report.AppendLine("예외: " + e); ok = false; }
            finally
            {
                SaveService.DirectoryOverride = previousOverride;
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 임시 폴더 정리 실패는 결과와 무관 */ }
            }

            report.AppendLine(ok ? "▶ 통과" : "▶ 실패");
            if (ok) Debug.Log(report.ToString());
            else
            {
                Debug.LogError(report.ToString());
                if (Application.isBatchMode) EditorApplication.Exit(1);
            }
        }
    }
}
