using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 게임 껍데기(M1) 검사 — 저장 왕복과 「타이틀 → 새 게임 → 몇 판 → 저장 → 종료 → 재시작 → 이어하기」 한 바퀴.
    ///
    /// <b>씬 없이 돈다.</b> 저장 · 불러오기 · 자동 저장 · 한 틱의 달력 처리가 전부 순수 C#(<see cref="GameSession"/> ·
    /// <see cref="AutoSaver"/> · <see cref="SaveService"/>)에 있어서 러너와 <b>같은 코드</b>를 지난다. 러너에만 있는 것(IMGUI 버튼 배선 ·
    /// 씬 직렬화 참조 · 플레이어 빌드 전용 문제)은 이 검사가 못 잰다 — 빌드한 플레이어의 자체 검사(<c>-m1selftest</c>)와
    /// 사람이 한 바퀴 도는 것이 보완한다.
    ///
    /// <b>비교기는 저장 코드를 재사용하지 않는다.</b> <see cref="Sig"/>가 공개 getter로 따로 읽는다 — 저장 목록에 빠진 필드는
    /// 캡처에도 비교에도 안 들어가므로 같은 코드로 비교하면 누락이 양쪽에 있어도 통과한다. 그래서 (1) 독립 비교기,
    /// (2) 일부러 깨뜨린 스냅샷을 비교기가 잡는지(대조군), (3) 리플렉션 필드 감사(새 필드가 조용히 저장에서 빠지는 것을 막는다),
    /// (4) 불러온 세션과 새 세션이 같은 스냅샷에서 같은 길을 가는지(숨은 상태 누출) 넷을 같이 쓴다.
    ///
    /// 저장 폴더는 임시 폴더로 바꿔 끼운다(<see cref="SaveService.DirectoryOverride"/>) — 실제 저장을 덮어쓰지 않는다.
    /// 실패하면 배치모드에서 종료 코드 1(안 부르면 0이라 CI가 못 잡는다).
    /// </summary>
    public static class ShellProbes
    {
        private const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";
        private const string ShopPath = "Assets/_Project/Data/ShopCatalog.asset";

        [MenuItem("Tools/ProjectBushfire/Probe Save Roundtrip")]
        public static void RunSaveRoundtrip() => Run("저장 왕복", SaveRoundtrip);

        [MenuItem("Tools/ProjectBushfire/Probe Shell Flow")]
        public static void RunShellFlow() => Run("셸 흐름(타이틀→이어하기)", ShellFlow);

        public static void RunGarageLayout() => Run("차고 배치", CheckGarageLayout);
        public static void RunGarageAccess() => Run("차고 출입로", CheckGarageAccess);

        private static bool CheckGarageAccess(StringBuilder report)
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            using var session = new GameSession(config, catalog, 671);
            GameSnapshot setup = session.Capture();
            setup.calendar.phase = (int)MissionPhase.Report;
            session.Apply(setup, 0);
            var sites = session.GarageSites;
            var blocked = new List<string>();
            bool ok = Expect(report, sites.Count == 4, "기본 지도 후보지가 네 곳이다");
            session.Profile.Earn(60_000f);

            for (int i = 0; i < sites.Count; i++)
            {
                FireStation site = sites[i];
                string name = $"후보지 {i + 1} {site.Cell}";
                var path = site.AccessPath;
                if (!Expect(report, site.HasGarageAccess, $"{name} 입구에서 기존 도로에 닿는다"))
                {
                    blocked.Add(name);
                    ok = false;
                    continue;
                }
                Vector2Int road = path[path.Count - 1];
                bool clear = site.EntranceCell.y == site.GarageFootprint.yMin - 1 &&
                             session.Grid.IsRoad(road.x, road.y);
                for (int j = 0; j < path.Count; j++)
                {
                    Vector2Int cell = path[j];
                    clear &= session.Grid.InBounds(cell.x, cell.y) && !session.Grid.IsWater(cell.x, cell.y) &&
                             session.Grid.GetCell(cell.x, cell.y).fuel != config.BuildingFuel;
                    foreach (FireStation building in sites) clear &= !building.GarageFootprint.Contains(cell);
                    if (j > 0) clear &= (cell - path[j - 1]).sqrMagnitude == 1;
                }
                ok &= Expect(report, clear, $"{name} 연결 경로 {site.EntranceCell} → {road}, 건물 칸 비경유");
                bool behind = site.Cell.y > site.GarageCell.y;
                ok &= Expect(report, site.NeedsConnector == behind,
                             $"{name} {(behind ? "뒤쪽 도로에 연결로" : "기존 도로로 바로 출입")}");
                ok &= Expect(report, session.TryBuyGarage(site.Cell, out _), $"{name} 구매 가능");
            }
            report.AppendLine("  막힌 후보지: " + (blocked.Count == 0 ? "없음" : string.Join(", ", blocked)));
            if (!ok) return false;

            GameSnapshot purchased = session.Capture();
            ok &= Expect(report, purchased.version == GameSnapshot.CurrentVersion, "출입로 대신 차고 후보 위치를 저장한다");
            for (int i = 0; i < sites.Count; i++)
            {
                session.Apply(purchased, 0);
                if (!Expect(report, session.TryAssignTruck(0, i + 1, out _), $"후보지 {i + 1} 차량 배정"))
                    return false;
                session.StartNextFire();
                FireStation site = session.Units.Stations[i + 1];
                var truck = session.Units.Trucks[0];
                Vector2 parking = truck.Position;
                ok &= Expect(report, truck.CurrentCell == site.EntranceCell, $"후보지 {i + 1} 입구 앞 칸에 배치");
                Vector2Int road = site.AccessPath[site.AccessPath.Count - 1];
                Vector2Int target = road + Vector2Int.right * 5;
                session.Units.SelectOnly(truck);
                session.Units.CommandAt(session.Grid, target, true);
                var exitCells = new HashSet<Vector2Int> { truck.CurrentCell };
                for (int tick = 0; tick < 500; tick++)
                {
                    truck.Tick(0.01f, session.Grid, session.Config);
                    exitCells.Add(truck.CurrentCell);
                }
                bool exit = !site.GarageFootprint.Contains(truck.CurrentCell) &&
                            Vector2.Distance(truck.Position, (Vector2)target + Vector2.one * 0.5f) <= 0.61f;
                foreach (Vector2Int cell in site.AccessPath) exit &= exitCells.Contains(cell);
                ok &= Expect(report, exit, $"후보지 {i + 1} 출동 차량이 입구부터 기존 도로까지 모든 출입 칸을 지난다");

                session.Units.CommandAt(session.Grid, site.GarageCell, true);
                var returnCells = new HashSet<Vector2Int> { truck.CurrentCell };
                for (int tick = 0; tick < 500; tick++)
                {
                    truck.Tick(0.01f, session.Grid, session.Config);
                    returnCells.Add(truck.CurrentCell);
                }
                bool returned = Vector2.Distance(truck.Position, parking) < 0.01f;
                foreach (Vector2Int cell in site.AccessPath) returned &= returnCells.Contains(cell);
                ok &= Expect(report, returned, $"후보지 {i + 1} 복귀 차량이 같은 출입로로 주차한다");
            }
            return ok;
        }

        private static bool CheckGarageLayout(StringBuilder report)
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            using var session = new GameSession(config, catalog, 671);
            Mesh mesh = UnitModelImport.LoadStationMesh();
            Vector3[] vertices = mesh.vertices;
            int[] doors = mesh.GetTriangles(2);
            float doorZ = 0f;
            foreach (int index in doors) doorZ += vertices[index].z - mesh.bounds.center.z;
            bool ok = Expect(report, doors.Length > 0 && doorZ > 0f, "임포트한 차고 문 서브메시가 모델 +Z에 있다");
            var expected = new[] { new Vector2Int(50, 60), new Vector2Int(150, 60),
                                   new Vector2Int(50, 154), new Vector2Int(150, 154) };
            if (!Expect(report, session.GarageSites.Count == expected.Length, "기본 지도 후보지가 네 곳이다"))
                return false;
            var occupied = new HashSet<Vector2Int> { session.Units.Station.Cell };
            foreach (var point in session.Units.WaterPoints) occupied.Add(point.Cell);
            for (int i = 0; i < expected.Length; i++)
            {
                FireStation site = session.GarageSites[i];
                string name = $"후보지 {i + 1} {site.Cell}";
                ok &= Expect(report, site.Cell == expected[i], $"{name} 기존 좌표");
                bool clear = site.HasGarageFootprint;
                foreach (Vector2Int cell in site.GarageFootprint.allPositionsWithin)
                    clear &= occupied.Add(cell) && !session.Grid.IsLinearFeature(cell.x, cell.y) &&
                             session.Grid.GetCell(cell.x, cell.y).fuel != config.BuildingFuel;
                ok &= Expect(report, clear, $"{name} 건물이 도로·수면·시설과 분리된다");

                var matrix = Bushfire.Render.UnitModels.GarageModelMatrix(site, mesh.bounds, config.CellSizeMeters, 0f);
                float oldScale = Mathf.Min(1f, config.CellSizeMeters * 0.95f / mesh.bounds.size.x);
                Vector3 x = matrix.MultiplyVector(Vector3.right);
                Vector3 y = matrix.MultiplyVector(Vector3.up);
                Vector3 z = matrix.MultiplyVector(Vector3.forward);
                ok &= Expect(report, Mathf.Approximately(x.magnitude, oldScale * 2f) &&
                                     Mathf.Approximately(y.magnitude, x.magnitude) &&
                                     Mathf.Approximately(z.magnitude, x.magnitude), $"{name} 균일한 2배 확대");
                ok &= Expect(report, Vector3.Dot(z.normalized, Vector3.back) > 0.9999f, $"{name} 입구가 카메라 쪽이다");
            }
            return ok;
        }

        public static void VerifyGarageStage()
        {
            AssetValidator.Validate();
            RunSaveRoundtrip();
            ScooperProbes.ProbeScooper();
            RunGarageLayout();
            RunGarageAccess();
            WriteGarageCheckSave();
        }

        private static void WriteGarageCheckSave()
        {
            string[] args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-checksavedir");
            if (at < 0 || at + 1 >= args.Length) return;

            string previous = SaveService.DirectoryOverride;
            try
            {
                SaveService.DirectoryOverride = args[at + 1];
                var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
                var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
                using var session = new GameSession(config, catalog, 20261126);
                session.Profile.Earn(60_000f);
                GameSnapshot snapshot = session.Capture();
                snapshot.calendar.phase = (int)MissionPhase.Report;
                SaveService.Save(snapshot);
                LoadResult load = SaveService.TryLoad();
                if (!load.Ok) throw new InvalidOperationException(load.Message);
                session.Apply(load.Snapshot, 0);
                if (session.Mission.Phase != MissionPhase.Report || session.Profile.CurrentYear != 1 ||
                    session.Profile.Points != 60_000f || session.GarageSites.Count < 2)
                    throw new InvalidOperationException("차고 확인 저장이 연차 1 정산 화면으로 이어지지 않는다.");
                Debug.Log($"[M2 차고 확인 저장] {SaveService.SavePath} · 연차 1 정산 · {session.GarageSites.Count}곳 · 60,000점");
            }
            finally { SaveService.DirectoryOverride = previous; }
        }

        private static void Run(string title, Func<StringBuilder, bool> body)
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.None);

            string previousOverride = SaveService.DirectoryOverride;
            string dir = Path.Combine(Path.GetTempPath(), "bushfire_probe_" + Guid.NewGuid().ToString("N"));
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

        // ── 장비 ───────────────────────────────────────────────────

        /// <summary>
        /// 기본 형식/장부 시나리오는 짧은 계절 · 짧은 판 · 방치 그림자와 비화 끔으로 빠르게 돈다.
        /// 실제 비화 난수의 이어짐은 CheckLockstep이 별도 사본에서 비화를 켜고 원본 연속 실행과 직접 대조한다.
        /// </summary>
        private static SimConfig NewConfig(SimConfig source)
        {
            SimConfig config = UnityEngine.Object.Instantiate(source);
            var so = new SerializedObject(config);
            so.FindProperty("intensitySampleLogCount").intValue = 0;
            so.FindProperty("macroSpreadLogInterval").floatValue = 0f;
            so.FindProperty("revenueTimeScaleFraction").floatValue = 0f;
            so.FindProperty("spotFireEnabled").boolValue = false;
            so.FindProperty("summerGameMinutes").floatValue = 60f;
            so.FindProperty("winterGameMinutes").floatValue = 30f;
            so.FindProperty("missionLimitGameHours").floatValue = 0.1f;
            so.ApplyModifiedPropertiesWithoutUndo();
            return config;
        }

        private static bool Load(StringBuilder report, out SimConfig config, out ShopCatalog catalog)
        {
            var source = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            config = source != null ? NewConfig(source) : null;
            if (source != null && catalog != null) return true;
            report.AppendLine("✘ SimConfig / ShopCatalog 애셋을 못 찾았다.");
            return false;
        }

        // ── 독립 비교기 ────────────────────────────────────────────
        // 비교기 본체는 Game/SessionSignature.cs(런타임)다 — 빌드한 플레이어의 자체 검사가 같은 것을 쓴다.
        // 저장 코드(Capture)를 부르지 않고 공개 getter로만 읽는다.

        private static string F(float v) => SessionSignature.Bits(v);

        // ── 구동 보조 ──────────────────────────────────────────────

        /// <summary>격자 기준 판 안에서 시뮬을 한 틱 굴린다(러너 <c>Update</c>의 틱 본문과 같은 <see cref="GameSession.Advance"/>).</summary>
        private static CalendarStep Tick(GameSession s) => s.Advance(s.Config.TickInterval);

        private static void CarvePatch(GameSession s, int x0, int y0, int w, int h)
        {
            for (int y = y0; y < y0 + h; y++)
                for (int x = x0; x < x0 + w; x++)
                    s.Grid.BuildFirebreak(x, y);
        }

        // ══════════════════════════════════════════════════════════
        //  프로브 1 — 저장 왕복
        // ══════════════════════════════════════════════════════════

        private static bool SaveRoundtrip(StringBuilder report)
        {
            if (!Load(report, out SimConfig config, out ShopCatalog catalog)) return false;
            bool ok = true;

            ok &= CheckRandomSequences(report);
            ok &= CheckFormat(report, config, catalog);
            ok &= CheckFieldAudit(report, config, catalog);
            ok &= CheckRoundtripAlongRun(report, config, catalog);
            ok &= CheckCheckpointMoments(report, config, catalog);
            ok &= CheckReportPurchaseRoundtrip(report, config, catalog);
            ok &= CheckGarageStations(report, config, catalog);
            ok &= CheckLockstep(report, config, catalog);
            return ok;
        }

        private static bool CheckGarageStations(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            report.AppendLine("── M2 소방서 구매 · 배정 이동 · 저장");
            using var session = new GameSession(config, catalog, 671);
            if (!Expect(report, session.GarageSites.Count >= 2, "게임 지도에 서로 다른 소방서 후보지가 있다")) return false;

            GameSnapshot setup = session.Capture();
            setup.calendar.phase = (int)MissionPhase.Report;
            session.Apply(setup, 0);
            Vector2Int first = session.GarageSites[0].Cell;
            Vector2Int second = session.GarageSites[1].Cell;
            bool ok = Expect(report, !session.TryBuyGarage(first, out _) && session.Profile.Garages.Count == 0,
                             "포인트가 부족하면 차고가 생기지 않는다");
            int price = session.Profile.PriceOf(UpgradeKind.GarageStation);
            session.Profile.Earn(price * 2 + session.Profile.PriceOf(UpgradeKind.ExtraTruck));
            float before = session.Profile.Points;
            int purchases = 0, changes = 0;
            session.Checkpoint += reason =>
            {
                if (reason == CheckpointReason.Purchase) purchases++;
                if (reason == CheckpointReason.StationAssignment) changes++;
            };

            ok &= Expect(report, !session.TryBuyGarage(session.Units.Station.Cell, out _) && session.Profile.Points == before,
                         "후보지 밖에서는 포인트를 쓰지 않는다");
            ok &= Expect(report, session.Profile.CurrentYear == 1 && session.TryBuyGarage(first, out _) &&
                         !session.TryBuyGarage(first, out _) && session.Profile.Points == before - price,
                         "1년 차에 후보지를 살 수 있고 중복 구매는 차감하지 않는다");
            if (!Expect(report, session.TryBuyGarage(second, out _) && session.Profile.TryBuy(UpgradeKind.ExtraTruck, out _),
                        "두 번째 후보지와 시험용 소방차도 살 수 있다")) return false;

            int capacity = session.Profile.GarageCapacity;
            if (!Expect(report, session.Profile.TruckCountFor(config) > capacity, "만차를 검사할 추가 소방차가 있다")) return false;
            for (int truck = 0; truck < capacity; truck++) ok &= session.TryAssignTruck(truck, 1, out _);
            ok &= Expect(report, !session.TryAssignTruck(capacity, 1, out _) && session.TryAssignTruck(0, 2, out _) &&
                         session.TryAssignTruck(capacity, 1, out _) && purchases == 2 && changes == capacity + 2,
                         "만차는 거부하고 재배정으로 빈 자리가 생기면 받을 수 있다");
            ok &= Expect(report, session.Units.Stations.Count == 1, "정산에서 배정을 바꿔도 종료된 판의 배치는 그대로다");

            SaveService.Save(session.Capture());
            LoadResult load = SaveService.TryLoad();
            if (!Expect(report, load.Ok, "차고와 재배정이 든 저장 파일을 다시 읽는다")) return false;
            using var restored = new GameSession(config, catalog, 0);
            restored.Apply(load.Snapshot, 0);
            restored.StartNextFire();
            ok &= Expect(report, restored.Profile.TruckStationOf(0) == 2 && restored.Profile.Points == session.Profile.Points &&
                         restored.Units.Stations.Count == 3 &&
                         restored.Units.Trucks[0].CurrentCell == restored.Units.Stations[2].EntranceCell &&
                         restored.Units.Trucks[capacity].CurrentCell == restored.Units.Stations[1].EntranceCell,
                         "다음 화재에 저장한 도로 입구에서 출동하고 남은 포인트도 같다");

            setup.version = 2;
            LoadResult legacy = SaveService.Parse(JsonUtility.ToJson(setup));
            if (!Expect(report, legacy.Ok, "형식 2 저장도 읽는다")) return false;
            restored.Apply(legacy.Snapshot, 0);
            ok &= Expect(report, restored.Units.Stations.Count == 1 && restored.Profile.TruckStationOf(0) == 0,
                         "이전 저장은 본부 배정에서 시작한다");
            ok &= CheckSavedGarageSites(report, session, restored);
            return ok;
        }

        private static bool CheckSavedGarageSites(StringBuilder report, GameSession session, GameSession restored)
        {
            if (!Expect(report, session.GarageSites.Count == 4, "기본 지도에 후보지 네 곳이 있다")) return false;

            var saved = session.Capture();
            saved.profile.truckStations = Array.Empty<int>();
            saved.profile.garages.Clear();
            var candidateCells = new HashSet<Vector2Int>();
            foreach (FireStation site in session.GarageSites)
            {
                candidateCells.Add(site.Cell);
                saved.profile.garages.Add(site.Cell);
            }
            restored.Apply(saved, 0);
            bool ok = Expect(report, restored.Profile.Garages.Count == 4, "후보지 네 곳을 담은 저장은 허용한다");

            Vector2Int otherEntrance = default;
            bool found = false;
            for (int y = 0; y < session.Grid.Height && !found; y++)
            for (int x = 0; x < session.Grid.Width && !found; x++)
            {
                var cell = new Vector2Int(x, y);
                if (cell == session.Units.Station.Cell || candidateCells.Contains(cell) ||
                    !FireStation.TryFindGarage(session.Grid, session.Config, cell, out _)) continue;
                otherEntrance = cell;
                found = true;
            }
            if (!Expect(report, found, "도로에 붙었지만 후보지가 아닌 차고 입구가 있다")) return false;

            saved.profile.garages.Add(otherEntrance);
            ok &= Expect(report, RejectsSavedGarageSites(restored, saved), "서로 다른 차고 다섯 곳을 담은 저장을 거부한다");
            saved.profile.garages.Clear();
            saved.profile.garages.Add(otherEntrance);
            ok &= Expect(report, RejectsSavedGarageSites(restored, saved), "도로에 붙어도 후보지가 아닌 차고 저장은 거부한다");
            return ok;
        }

        private static bool RejectsSavedGarageSites(GameSession session, GameSnapshot saved)
        {
            SaveService.Save(saved);
            LoadResult load = SaveService.TryLoad();
            if (!load.Ok) return false; // 파일 구문이 아니라 지도 검증에서 거부되어야 한다.
            FireGrid current = session.Grid;
            try { session.Apply(load.Snapshot, 0); }
            catch (InvalidOperationException e)
            {
                return e.Message == "저장한 소방서 위치가 유효하지 않다." && session.Grid == current;
            }
            return false;
        }

        // ── (가) 형식 · 파일 ──────────────────────────────────────

        private static bool CheckFormat(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            bool ok = true;
            report.AppendLine("── 형식 · 파일");

            // 파일 없음
            ok &= Expect(report, SaveService.TryLoad().Status == LoadStatus.Missing, "파일이 없으면 Missing");

            // 부동소수가 JSON을 건너 비트까지 같은가(JsonUtility 정밀도는 확인된 적이 없다)
            float[] tricky = { 0.1f, 123456.789f, 16777216f, 3.14159274f, 2690610.5f, 1e-7f, 0f };
            GameSnapshot snap = new GameSession(config, catalog, 717).Capture();
            snap.profile.points = tricky[1]; snap.profile.lifetimePoints = tricky[2]; snap.profile.spentPoints = tricky[3];
            snap.calendar.clockGameMinutes = tricky[0]; snap.ledger.earnedPoints = tricky[4]; snap.ledger.spentAtOpen = tricky[5];
            LoadResult back = SaveService.Parse(JsonUtility.ToJson(snap));
            bool bitsOk = back.Ok
                          && F(back.Snapshot.profile.points) == F(tricky[1]) && F(back.Snapshot.profile.lifetimePoints) == F(tricky[2])
                          && F(back.Snapshot.profile.spentPoints) == F(tricky[3]) && F(back.Snapshot.calendar.clockGameMinutes) == F(tricky[0])
                          && F(back.Snapshot.ledger.earnedPoints) == F(tricky[4]) && F(back.Snapshot.ledger.spentAtOpen) == F(tricky[5]);
            ok &= Expect(report, bitsOk, "float이 JSON 왕복에서 비트까지 같다");

            // 쓰기 · 덮어쓰기 · 임시 파일 정리
            SaveService.Save(snap);
            snap.calendar.year = 2;
            SaveService.Save(snap);
            ok &= Expect(report, File.Exists(SaveService.SavePath) && !File.Exists(SaveService.SavePath + ".tmp"), "저장 파일이 생기고 임시 파일이 안 남는다(덮어쓰기 두 번)");
            LoadResult reread = SaveService.TryLoad();
            ok &= Expect(report, reread.Ok && reread.Snapshot.calendar.year == 2, "덮어쓴 값이 읽힌다(연차 2)");
            LoadResult backup = SaveService.Parse(File.Exists(SaveService.SavePath + ".bak") ? File.ReadAllText(SaveService.SavePath + ".bak") : "");
            ok &= Expect(report, backup.Ok && backup.Snapshot.calendar.year == 1, "이전 저장이 .bak으로 한 세대 남는다(연차 1)");

            // 더 새로운 형식 · 깨진 파일 · 필수 항목 없음
            var tooNew = new GameSnapshot { version = GameSnapshot.CurrentVersion + 1 };
            ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(tooNew)).Status == LoadStatus.TooNew, "더 새로운 형식은 TooNew(덮어쓰지 않는다)");
            ok &= Expect(report, SaveService.Parse("{ not json").Status == LoadStatus.Corrupt, "깨진 JSON은 Corrupt");
            ok &= Expect(report, SaveService.Parse("").Status == LoadStatus.Corrupt, "빈 문자열은 Corrupt");
            ok &= Expect(report, SaveService.Parse("{}").Status == LoadStatus.Corrupt, "필수 값이 빈 파일({})은 Corrupt");
            var noVersion = new GameSnapshot { version = 0 };
            ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(noVersion)).Status == LoadStatus.Corrupt, "형식 번호 0은 Corrupt");
            const string legacyJson = "{\"version\":1,\"world\":{\"mapSeed\":12345,\"gridWidth\":200,\"gridHeight\":200,\"mapSignature\":1},"
                + "\"calendar\":{\"season\":0,\"year\":2,\"clockGameMinutes\":12.5,\"missionIndex\":3,\"phase\":0,\"ignitionSeed\":777},"
                + "\"profile\":{\"points\":123,\"lifetimePoints\":456,\"spentPoints\":333,\"levels\":[]},"
                + "\"ledger\":{\"fires\":2,\"lostCells\":7,\"crewDeaths\":0,\"earnedPoints\":456,\"spentAtOpen\":0,\"levelsAtOpen\":[]},\"firebreaks\":[]}";
            LoadResult legacy = SaveService.Parse(legacyJson);
            ok &= Expect(report, legacy.Ok && legacy.Snapshot.version == GameSnapshot.CurrentVersion && legacy.Snapshot.migratedFromVersion1
                && legacy.Snapshot.profile.points == 123f && legacy.Snapshot.calendar.clockGameMinutes == 12.5f,
                "형식 1을 현재 형식으로 이관한다(옛 파일에 없던 난수는 시드 초기 상태)");
            GameSnapshot active = Copy(snap); active.calendar.phase = (int)MissionPhase.Active;
            ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(active)).Status == LoadStatus.Corrupt, "판 도중으로 표시된 저장은 읽지 않는다");
            GameSnapshot invalidRng = Copy(snap); invalidRng.grid.spotRandom.values = null;
            ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(invalidRng)).Status == LoadStatus.Corrupt, "비화 난수 상태가 없는 형식 2는 Corrupt");
            GameSnapshot invalidClock = Copy(snap); invalidClock.calendar.phaseClock = -1f;
            ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(invalidClock)).Status == LoadStatus.Corrupt, "음수 단계 시계는 Corrupt");

            // 비유한 숫자는 읽는 문에서 막는다(NaN은 Mathf.Max/Clamp를 그대로 통과한다)
            foreach (float bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                GameSnapshot nan = Copy(snap);
                nan.calendar.clockGameMinutes = bad;
                ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(nan)).Status == LoadStatus.Corrupt, $"시계가 {bad}이면 Corrupt");
                GameSnapshot nanPoints = Copy(snap);
                nanPoints.profile.points = bad;
                ok &= Expect(report, SaveService.Parse(JsonUtility.ToJson(nanPoints)).Status == LoadStatus.Corrupt, $"포인트가 {bad}이면 Corrupt");
            }

            // 깨진 파일이 디스크에 있을 때도 예외 없이 상태로 말한다
            File.WriteAllText(SaveService.SavePath, "garbage \u0000 \u0001");
            ok &= Expect(report, SaveService.TryLoad().Status == LoadStatus.Corrupt, "디스크의 깨진 파일은 Corrupt(예외 없음)");
            File.Delete(SaveService.SavePath);

            // 설정
            string settingsPath = UserSettings.SettingsPath;
            UserSettings.Load();
            ok &= Expect(report, UserSettings.Current.masterVolume == 1f && UserSettings.Current.defaultTimeScaleIndex == 0 && UserSettings.Current.fullscreen,
                         "설정 파일이 없으면 기본값(볼륨 1 · 1x · 전체화면)");
            UserSettings.Current.masterVolume = 0.35f; UserSettings.Current.defaultTimeScaleIndex = 2; UserSettings.Current.fullscreen = false;
            ok &= Expect(report, UserSettings.Save() && File.Exists(settingsPath), "설정 저장");
            UserSettings.Current.masterVolume = 1f; UserSettings.Current.defaultTimeScaleIndex = 0; UserSettings.Current.fullscreen = true;
            UserSettings loaded = UserSettings.Load();
            ok &= Expect(report, F(loaded.masterVolume) == F(0.35f) && loaded.defaultTimeScaleIndex == 2 && !loaded.fullscreen, "설정이 왕복한다(볼륨 0.35 · 4x · 창)");
            File.WriteAllText(settingsPath, "{ broken");
            loaded = UserSettings.Load();
            ok &= Expect(report, loaded.masterVolume == 1f && loaded.fullscreen, "깨진 설정 파일은 기본값(게임을 막지 않는다)");
            File.WriteAllText(settingsPath, "{\"version\":1,\"masterVolume\":7.5,\"defaultTimeScaleIndex\":99,\"fullscreen\":true,\"windowedWidth\":1,\"windowedHeight\":1}");
            loaded = UserSettings.Load();
            ok &= Expect(report, loaded.masterVolume == 1f && loaded.defaultTimeScaleIndex == UserSettings.TimeScaleSlots - 1 && loaded.windowedWidth >= 640,
                         "범위 밖 설정은 자른다(볼륨 7.5 → 1 · 배속 99 → 마지막 칸)");
            File.Delete(settingsPath);
            UserSettings.Load();

            // 설정과 저장은 다른 파일
            ok &= Expect(report, UserSettings.SettingsPath != SaveService.SavePath, "설정과 게임 저장은 다른 파일");
            return ok;
        }

        private static GameSnapshot Copy(GameSnapshot snapshot) =>
            JsonUtility.FromJson<GameSnapshot>(JsonUtility.ToJson(snapshot));

        /// <summary>밸런스 측정이 아닌 난수 API 호환성 검사. 기존 시드의 수열을 바꾸지 않았는지 직접 대조한다.</summary>
        private static bool CheckRandomSequences(StringBuilder report)
        {
            report.AppendLine("── 난수 API 호환 · 상태 복원(표본의 게임 성과는 측정하지 않는다)");
            bool ok = true;
            foreach (int seed in new[] { 0, 1, -1, int.MinValue, 9137, 777 })
            {
                var legacy = new System.Random(seed);
                var saved = new CheckpointRandom(seed);
                bool same = true;
                for (int i = 0; i < 1000; i++)
                {
                    switch (i % 6)
                    {
                        case 0: same &= legacy.Next() == saved.Next(); break;
                        case 1: same &= legacy.Next(100000) == saved.Next(100000); break;
                        case 2: same &= legacy.Next(-100000, 100000) == saved.Next(-100000, 100000); break;
                        case 3:
                            same &= BitConverter.DoubleToInt64Bits(legacy.NextDouble()) == BitConverter.DoubleToInt64Bits(saved.NextDouble());
                            break;
                        case 4: same &= legacy.Next(int.MinValue, int.MaxValue) == saved.Next(int.MinValue, int.MaxValue); break;
                        default:
                            var a = new byte[11]; var b = new byte[11];
                            legacy.NextBytes(a); saved.NextBytes(b); same &= BytesEqual(a, b);
                            break;
                    }
                }
                ok &= Expect(report, same, $"시드 {seed}: System.Random의 Next/NextDouble/NextBytes와 1,000번 API 결과가 같다");

                RandomState state = saved.ExportState();
                var resumed = new CheckpointRandom(123);
                resumed.ImportState(state);
                bool resumedSame = true;
                for (int i = 0; i < 200; i++)
                    resumedSame &= BitConverter.DoubleToInt64Bits(saved.NextDouble()) == BitConverter.DoubleToInt64Bits(resumed.NextDouble());
                ok &= Expect(report, resumedSame, $"시드 {seed}: 다른 시드의 새 객체에 상태를 넣어 다음 200회가 같다");
            }
            return ok;
        }

        // ── (나) 리플렉션 필드 감사 ───────────────────────────────

        // 필드 이름은 자동 속성의 백킹 필드(<X>k__BackingField)를 X로 줄여 쓴다.
        // 값은 「저장: 어디로」 또는 「비저장: 왜」. 새 필드가 생기면 이 표에 없어서 감사가 실패한다 — 저장할지 말지를 의식적으로 정하게 한다.
        private static readonly Dictionary<Type, Dictionary<string, string>> Audit = new()
        {
            [typeof(SeasonClock)] = new()
            {
                ["config"] = "비저장: 애셋 참조",
                ["clock"] = "저장: calendar.clockGameMinutes",
                ["Season"] = "저장: calendar.season",
                ["Year"] = "저장: calendar.year",
            },
            [typeof(Mission)] = new()
            {
                ["config"] = "비저장: 애셋 참조",
                ["profile"] = "비저장: 같은 프로필 객체(제자리 복원)",
                ["rng"] = "저장: calendar.ignitionRandom",
                ["phaseClock"] = "저장: calendar.phaseClock",
                ["arrived"] = "저장: mission.arrived",
                ["armed"] = "저장: calendar.armed",
                ["revenueShadow"] = "비저장: 판마다 만드는 방치 그림자",
                ["MissionIndex"] = "저장: calendar.missionIndex",
                ["FireScale"] = "저장: mission.fireScale",
                ["IgnitionCount"] = "저장: mission.ignitionCount",
                ["Phase"] = "저장: calendar.phase(Active는 저장하지 않는다)",
                ["IgnitionCell"] = "저장: mission.ignitionCell",
                ["ArrivalGameMinutes"] = "저장: mission.arrivalGameMinutes",
                ["Difficulty"] = "저장: mission.difficulty",
                ["Contained"] = "저장: mission.contained",
                ["ContainedGameMinutes"] = "저장: mission.containedGameMinutes",
                ["ReportGameMinutes"] = "저장: mission.reportGameMinutes",
                ["ReportContainmentFraction"] = "저장: mission.reportContainmentFraction",
                ["Score"] = "저장: mission.score",
                ["HasFreshAlert"] = "저장: mission.hasFreshAlert",
                ["AlertClickGameMinutes"] = "저장: mission.alertClickGameMinutes",
                ["FirstCommandGameMinutes"] = "저장: mission.firstCommandGameMinutes",
                ["RevenueTimeScaleMinutes"] = "저장: mission.revenueTimeScaleMinutes",
                ["RevenueTimeScaleFromShadow"] = "저장: mission.revenueTimeScaleFromShadow",
                ["pendingSettlements"] = "비저장: 확정 대기 정산 — 대기가 있으면 자동 저장을 미루고 명시 저장은 확정을 기다린다(GameSession)",
                ["LastSettlement"] = "비저장: 영수증이 드는 마지막 정산 — 확정 점수는 mission.score로 저장",
                ["SettlementConfirmed"] = "비저장: 이벤트",
                ["ignitionSerial"] = "비저장: 확정이 늦게 올 때 새 불의 자를 덮지 않게 가르는 세션 안 번호",
                ["DeferSettlement"] = "비저장: 실행 모드(게임 러너가 GameSession으로 켠다)",
                ["NaturalIgnitionAllowed"] = "비저장: 세션이 매 틱 산불 조건(wildfireUnlocked)에서 다시 정한다",
                ["Season"] = "저장: SeasonClock(위)",
                ["Ledger"] = "저장: ledger",
                ["LastYearSummary"] = "저장: pendingYear",
            },
            [typeof(PlayerProfile)] = new()
            {
                ["catalog"] = "비저장: 애셋 참조",
                ["levels"] = "저장: profile.levels",
                ["garages"] = "저장: profile.garages",
                ["truckStations"] = "저장: profile.truckStations",
                ["airStations"] = "저장: profile.airStations",
                ["aircraftHomes"] = "저장: profile.aircraftHomes",
                ["Points"] = "저장: profile.points",
                ["LifetimePoints"] = "저장: profile.lifetimePoints",
                ["SpentPoints"] = "저장: profile.spentPoints",
                ["CurrentYear"] = "비저장: 계절 시계에서 파생(GameSession.SyncShopYear)",
                ["FleetRevision"] = "비저장: 편성이 바뀌었는지 비교하는 카운터(유닛이 어느 편성으로 만들어졌는지)",
            },
            [typeof(YearLedger)] = new()
            {
                ["Fires"] = "저장: ledger.fires",
                ["LostCells"] = "저장: ledger.lostCells",
                ["CrewDeaths"] = "저장: ledger.crewDeaths",
                ["EarnedPoints"] = "저장: ledger.earnedPoints",
                ["levelsAtOpen"] = "저장: ledger.levelsAtOpen",
                ["spentAtOpen"] = "저장: ledger.spentAtOpen",
            },
            [typeof(GameSession)] = new()
            {
                ["Config"] = "비저장: 애셋 참조",
                ["Catalog"] = "비저장: 애셋 참조",
                ["ownsRuntimeConfig"] = "비저장: 불러오기용 복제 설정의 자원 소유권",
                ["stationStorage"] = "비저장: 플레이어 러너의 차고 표시와 입구 배치 활성화",
                ["UsesAirBases"] = "비저장: 게임 러너에서만 항공 기지 편성을 적용하는 실행 모드",
                ["WildfireUnlocked"] = "저장: wildfireUnlocked",
                ["WildfireStarted"] = "비저장: 산불 시작 알림 이벤트",
                ["CityFires"] = "비저장: 게임 러너에서 켜는 도시 화재 규칙(지도 종류는 world.mapKind로 저장)",
                ["Buildings"] = "저장: buildings(형식 7) — 타는 · 무너진 건물의 세기 · 탄 시간 · 사건 · 난수 · 누계. 건물 목록 · 소화전은 지도에서 다시 만들고 저장한 높이 · 소화전과 대 본다",
                ["BuildingIncidentStarted"] = "비저장: 건물 화재 사건 알림 이벤트",
                ["LastBuildingSettlement"] = "비저장: 마지막 건물 화재 정산(검사용 — 포인트 · 장부는 정산 때 반영돼 그쪽이 저장된다)",
                ["BuildingIncidentFinished"] = "비저장: 건물 화재 정산 이벤트(포인트 · 장부는 정산 때 반영돼 그쪽이 저장된다)",
                ["Grid"] = "저장: grid + world + firebreaks + winter.burnedCells — 지형은 저장한 시드에서 재생성",
                ["Profile"] = "저장: profile",
                ["Mission"] = "저장: calendar + ledger",
                ["Units"] = "대원 소각 계획은 winter.burnPlans에 저장한다. 나머지 편성은 프로필과 지도에서 다시 만든다",
                ["training"] = "저장: winter.training",
                ["villageFacilities"] = "저장: winter.facilities",
                ["IgnitionSeed"] = "저장: calendar.ignitionSeed",
                ["Checkpoint"] = "비저장: 이벤트",
                ["FleetPlaced"] = "비저장: 이벤트(새 장비 배치 알림)",
                ["checkpointDeferred"] = "비저장: 확정 대기 중 미룬 저장 시점 — 확정 전에는 저장하지 않으므로 저장할 일이 없다",
                ["deferredCheckpoint"] = "비저장: 미룬 저장 시점의 이유",
                ["deferSettlements"] = "비저장: 실행 모드(게임 러너가 켠다)",
            },
        };

        private static bool CheckFieldAudit(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            report.AppendLine("── 필드 감사(새 필드가 조용히 저장에서 빠지지 않게)");
            bool ok = true;
            int fieldCount = 0;

            foreach (var entry in Audit)
            {
                var actual = new HashSet<string>();
                foreach (FieldInfo field in entry.Key.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    string name = field.Name;
                    if (name.StartsWith("<", StringComparison.Ordinal))
                        name = name.Substring(1, name.IndexOf('>') - 1);
                    actual.Add(name);
                }

                foreach (string name in actual)
                {
                    fieldCount++;
                    if (!entry.Value.ContainsKey(name))
                    {
                        report.AppendLine($"  ✘ {entry.Key.Name}.{name} — 감사 표에 없다. 저장할지 말지 정하고 ShellProbes.Audit에 적을 것");
                        ok = false;
                    }
                }

                foreach (string name in entry.Value.Keys)
                {
                    if (actual.Contains(name)) continue;
                    report.AppendLine($"  ✘ {entry.Key.Name}.{name} — 표에는 있는데 클래스에 없다(필드를 지웠거나 이름이 바뀌었다)");
                    ok = false;
                }
            }

            // 「저장: x.y」라고 적은 곳이 실제로 스냅샷에 있는 필드인가(표가 거짓말하지 않는지)
            var snapshotFields = new HashSet<string>();
            CollectFieldPaths(typeof(GameSnapshot), "", snapshotFields);
            foreach (var entry in Audit)
                foreach (var pair in entry.Value)
                {
                    if (!pair.Value.StartsWith("저장: ", StringComparison.Ordinal)) continue;
                    string target = pair.Value.Substring("저장: ".Length);
                    int cut = target.IndexOfAny(new[] { ' ', '(', '+' });
                    if (cut > 0) target = target.Substring(0, cut);
                    if (target.Contains(".") && !snapshotFields.Contains(target))
                    {
                        report.AppendLine($"  ✘ {entry.Key.Name}.{pair.Key} → 「{target}」 — 스냅샷에 그런 필드가 없다");
                        ok = false;
                    }
                }

            if (ok) report.AppendLine($"  ✔ {Audit.Count}개 클래스 · 필드 {fieldCount}개 전부 표에 있고, 표의 모든 항목이 실제 필드이며, 「저장」 대상은 스냅샷에 있다");
            return ok;
        }

        private static void CollectFieldPaths(Type type, string prefix, HashSet<string> into)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                string path = prefix.Length == 0 ? field.Name : prefix + "." + field.Name;
                into.Add(path);
                Type inner = field.FieldType;
                if (inner.IsGenericType) inner = inner.GetGenericArguments()[0];
                if (inner.IsClass && inner.Namespace == typeof(GameSnapshot).Namespace && inner != typeof(string))
                    CollectFieldPaths(inner, path, into);
            }
        }

        // ── (다) 한 번 돌리면서 체크포인트마다 왕복 ───────────────

        private sealed class RunLog
        {
            public int Checkpoints, Roundtrips, ReportRoundtrips, Purchases, Mismatches;
            public readonly Dictionary<CheckpointReason, int> ByReason = new();
            public readonly HashSet<string> PhasesSeen = new();
            public readonly List<string> Failures = new();
            public int FireEndedThisYear;
            public float ScoreSumThisYear;
            public float LifetimeAtYearOpen;
            public int YearsClosed;
            public float ScoreTotalAll;
        }

        private static bool CheckRoundtripAlongRun(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            report.AppendLine("── 체크포인트마다 저장 → 불러오기 → 항목별 비교(짧은 계절로 두 해)");

            var a = new GameSession(config, catalog, 777);
            a.Profile.Earn(900000f);   // 상점 구매를 시험하려고 미리 쥐어 준다(개발용 지급 — 장부 검산은 이 값을 뺀다)
            a.Mission.Ledger.Open(a.Profile);
            var log = new RunLog { LifetimeAtYearOpen = a.Profile.LifetimePoints };

            bool inHandler = false;

            a.Checkpoint += reason =>
            {
                if (inHandler) return;   // 구매 체크포인트가 구매를 부르는 재귀 방지
                inHandler = true;
                try
                {
                    log.Checkpoints++;
                    log.ByReason[reason] = log.ByReason.TryGetValue(reason, out int n) ? n + 1 : 1;
                    log.PhasesSeen.Add(a.Mission.Phase.ToString());

                    GameSnapshot snapshot = a.Capture();
                    if (snapshot == null) { log.Failures.Add($"체크포인트 {reason}에서 Capture가 null(판 도중이 아니어야 한다)"); return; }

                    // 1) JSON을 건너도 같은 스냅샷인가(저장 형식 자체의 왕복)
                    string json = JsonUtility.ToJson(snapshot, true);
                    LoadResult parsed = SaveService.Parse(json);
                    if (!parsed.Ok) { log.Failures.Add($"{reason}: 방금 쓴 JSON을 못 읽는다 — {parsed.Message}"); return; }
                    if (JsonUtility.ToJson(parsed.Snapshot, true) != json)
                        log.Failures.Add($"{reason}: JSON → 스냅샷 → JSON이 같지 않다");

                    // 2) 새 세션에 적용해 독립 비교기로 항목별 비교
                    var b = new GameSession(a.Config, a.Catalog, 4242);
                    b.Apply(parsed.Snapshot, 999);
                    SortedDictionary<string, string> before = SessionSignature.Of(a);

                    // 형식 2는 Report의 단계·남은 유예·정산 값도 그대로 되돌린다. 핵심만 비교하는 예외는 두지 않는다.
                    bool purchase = reason == CheckpointReason.Purchase;
                    List<string> diffs = SessionSignature.Diff(before, SessionSignature.Of(b), skip: purchase ? SessionSignature.IsUnitCount : null);
                    log.Roundtrips++;
                    if (a.Mission.Phase == MissionPhase.Report) log.ReportRoundtrips++;
                    if (diffs.Count > 0) log.Failures.Add($"{reason}({a.Mission.Phase}): 불일치 {diffs.Count}개 — {string.Join(" | ", diffs)}");
                    string mismatch = SessionSignature.UnitsMatchProfile(b);
                    if (mismatch != null) log.Failures.Add($"{reason}({a.Mission.Phase}) 불러온 유닛 편성: {mismatch}");
                    b.Dispose();

                    // 3) 장부 검산 — 판 하나가 끝날 때마다 점수를 따로 센다
                    if (reason == CheckpointReason.FireEnded)
                    {
                        log.FireEndedThisYear++;
                        log.ScoreSumThisYear += a.Mission.Score.Total;
                        log.ScoreTotalAll += a.Mission.Score.Total;
                    }
                }
                finally { inHandler = false; }
            };

            // 구매·방화선 시나리오. 해금 게이트가 있으므로 지금 열린 것만 산다.
            UpgradeKind[] shopping = { UpgradeKind.ExtraTruck, UpgradeKind.ExtraCrew, UpgradeKind.TankCapacity, UpgradeKind.SprayRate,
                                       UpgradeKind.LightHeli, UpgradeKind.MediumHeli, UpgradeKind.ExtraTruck };
            int shoppingIndex = 0;
            const int maxTicks = 120000;
            int ticks = 0;
            int yearsToRun = 2;
            YearSummary summaryAtClose = null;

            a.NotifyCheckpoint(CheckpointReason.Calendar);   // 시작 상태도 한 번 왕복
            while (ticks++ < maxTicks && a.Mission.Season.Year <= yearsToRun)
            {
                CalendarStep step = Tick(a);
                if (step == CalendarStep.None) continue;

                if (step == CalendarStep.EnterOffSeason)
                {
                    // 겨울에 대원이 판 방화선을 흉내 낸다 — 다음 체크포인트(여름 복귀)에 들어 있어야 한다.
                    CarvePatch(a, 30 + 40 * (a.Mission.Season.Year - 1), 30, 25, 4);
                }

                if (step == CalendarStep.EnterFireSeason)
                {
                    YearSummary summary = a.Mission.LastYearSummary;
                    summaryAtClose = summary;
                    log.YearsClosed++;
                    if (summary == null) log.Failures.Add("새 해로 넘어갔는데 LastYearSummary가 null");
                    else
                    {
                        if (summary.Year != a.Mission.Season.Year - 1) log.Failures.Add($"요약 연차 {summary.Year} ≠ 끝난 해 {a.Mission.Season.Year - 1}");
                        if (summary.Fires != log.FireEndedThisYear) log.Failures.Add($"요약 판 수 {summary.Fires} ≠ 정산 횟수 {log.FireEndedThisYear}");
                        if (!Mathf.Approximately(summary.EarnedPoints, log.ScoreSumThisYear)) log.Failures.Add($"요약 번 돈 {summary.EarnedPoints} ≠ 판 점수 합 {log.ScoreSumThisYear}");
                        float earnedFromProfile = a.Profile.LifetimePoints - log.LifetimeAtYearOpen;
                        if (Mathf.Abs(summary.EarnedPoints - earnedFromProfile) > 0.5f) log.Failures.Add($"요약 번 돈 {summary.EarnedPoints} ≠ 프로필 누적 증가분 {earnedFromProfile}");
                        int cost = 0; foreach (PurchaseLine line in summary.Purchases) cost += line.Cost;
                        if (Mathf.Abs(cost - summary.SpentPoints) > 0.5f) log.Failures.Add($"요약 산 것 가격 합 {cost} ≠ 지출 증가분 {summary.SpentPoints}");
                    }
                    log.FireEndedThisYear = 0;
                    log.ScoreSumThisYear = 0f;
                    log.LifetimeAtYearOpen = a.Profile.LifetimePoints;
                    a.AcknowledgeYearSummary();
                }

                // 실제 UI의 상점이 열리는 겨울에서만 산다. Standby 구매는 다음 판 편성을 늦게 바꿔 실제 UI에 없는 상태를 만든다.
                if (step == CalendarStep.EnterOffSeason)
                {
                    a.SyncShopYear();
                    while (shoppingIndex < shopping.Length)
                    {
                        if (a.Profile.TryBuy(shopping[shoppingIndex++], out _))
                        {
                            log.Purchases++;
                            a.NotifyCheckpoint(CheckpointReason.Purchase);
                        }
                    }
                }
            }

            if (ticks >= maxTicks) log.Failures.Add($"틱 {maxTicks}에 두 해를 못 끝냈다(연차 {a.Mission.Season.Year})");

            report.AppendLine($"  체크포인트 {log.Checkpoints}회(" + string.Join(", ", ByReasonText(log)) + $") · 단계 {string.Join("/", log.PhasesSeen)} · 한 해 {log.YearsClosed}회 마감 · 구매 {log.Purchases}회");
            report.AppendLine($"  전체 항목 비교 {log.Roundtrips}회, 정산 중 저장(단계·유예 포함) {log.ReportRoundtrips}회, 비교 항목 {SessionSignature.Of(a).Count}개/회");
            bool ok = log.Failures.Count == 0;
            ok &= Expect(report, log.Roundtrips >= 6, "전체 비교가 여섯 번 이상 돌았다(너무 적으면 시나리오가 안 도는 것)");
            ok &= Expect(report, log.ReportRoundtrips >= 1, "정산 중 저장(FireEnded)이 한 번 이상 돌았다");
            ok &= Expect(report, log.YearsClosed >= 1 && summaryAtClose != null, "한 해가 마감돼 요약이 나왔다");
            ok &= Expect(report, log.ScoreTotalAll > 0f, $"번 돈 검산이 0 = 0이 아니다(판 점수 합 {log.ScoreTotalAll:N0})");
            ok &= Expect(report, log.PhasesSeen.Contains("Standby") && log.PhasesSeen.Contains("OffSeason"), "대기 · 겨울 두 단계 모두에서 저장했다");
            ok &= Expect(report, a.Grid.FirebreakCount > 0, "방화선이 실제로 깔려 있다(없으면 방화선 왕복이 0 = 0이라 검사가 아니다)");
            foreach (string failure in log.Failures) report.AppendLine("  ✘ " + failure);

            // 대조군 — 일부러 깨뜨린 스냅샷을 비교기가 잡는가
            ok &= CheckControls(report, a, config, catalog);
            return ok;
        }

        private static IEnumerable<string> ByReasonText(RunLog log)
        {
            foreach (var pair in log.ByReason) yield return $"{pair.Key} {pair.Value}";
        }

        private static bool CheckControls(StringBuilder report, GameSession a, SimConfig config, ShopCatalog catalog)
        {
            bool ok = true;
            // 대조군은 Standby/OffSeason에서만 만든다 — 판 도중이면 Capture가 null이다. 마지막 틱이 판 도중이면 한 판 끝까지 굴린다.
            int guard = 0;
            while (a.Mission.Phase == MissionPhase.Active && guard++ < 40000) Tick(a);
            GameSnapshot baseSnap = a.Capture();
            if (baseSnap == null) { report.AppendLine("  ✘ 대조군용 스냅샷을 못 만들었다"); return false; }
            SortedDictionary<string, string> want = SessionSignature.Of(a);

            ok &= Control(report, "포인트 +1", want, baseSnap, s => s.profile.points += 1f, config, catalog);
            ok &= Control(report, "상점 레벨 하나 지움", want, baseSnap, s => { if (s.profile.levels.Count > 0) s.profile.levels.RemoveAt(0); else s.profile.levels.Add(new LevelEntry { kind = 0, level = 1 }); }, config, catalog);
            ok &= Control(report, "방화선 하나 누락", want, baseSnap, s => { if (s.firebreaks.Length > 0) { var t = new int[s.firebreaks.Length - 1]; Array.Copy(s.firebreaks, 1, t, 0, t.Length); s.firebreaks = t; } }, config, catalog);
            ok &= Control(report, "연차 +1", want, baseSnap, s => s.calendar.year += 1, config, catalog);
            ok &= Control(report, "계절 경과분 +1", want, baseSnap, s => s.calendar.clockGameMinutes += 1f, config, catalog);
            ok &= Control(report, "장부 판 수 +1", want, baseSnap, s => s.ledger.fires += 1, config, catalog);
            ok &= Control(report, "장부 연초 레벨 누락", want, baseSnap, s => s.ledger.levelsAtOpen.Clear(), config, catalog, expectDiff: baseSnap.ledger.levelsAtOpen.Count > 0);
            ok &= Control(report, "단계 경과초 +0.1", want, baseSnap, s => s.calendar.phaseClock += 0.1f, config, catalog);
            ok &= Control(report, "격자 시계 +0.1", want, baseSnap, s => s.grid.simulationSeconds += 0.1f, config, catalog);
            ok &= Control(report, "발화 난수 한 항목", want, baseSnap, s => s.calendar.ignitionRandom.values[1] = (s.calendar.ignitionRandom.values[1] + 1) % int.MaxValue, config, catalog);
            ok &= Control(report, "비화 난수 한 항목", want, baseSnap, s => s.grid.spotRandom.values[1] = (s.grid.spotRandom.values[1] + 1) % int.MaxValue, config, catalog);
            return ok;
        }

        private static bool Control(StringBuilder report, string what, SortedDictionary<string, string> want, GameSnapshot baseSnap,
                                    Action<GameSnapshot> corrupt, SimConfig config, ShopCatalog catalog, bool expectDiff = true)
        {
            GameSnapshot copy = JsonUtility.FromJson<GameSnapshot>(JsonUtility.ToJson(baseSnap));
            corrupt(copy);
            var b = new GameSession(config, catalog, 1);
            b.Apply(copy, 2);
            int diffs = SessionSignature.Diff(want, SessionSignature.Of(b)).Count;
            b.Dispose();
            if (!expectDiff) { report.AppendLine($"  · 대조군 「{what}」 — 해당 없음(원본에 항목이 없다)"); return true; }
            return Expect(report, diffs > 0, $"대조군 「{what}」를 비교기가 잡는다(불일치 {diffs}개)");
        }

        private static bool StrictRoundtrip(StringBuilder report, GameSession source, string label)
        {
            GameSnapshot snapshot = source.Capture();
            if (snapshot == null) return Expect(report, false, label + ": 저장 가능한 체크포인트여야 한다");
            LoadResult parsed = SaveService.Parse(JsonUtility.ToJson(snapshot));
            if (!parsed.Ok) return Expect(report, false, label + ": JSON을 다시 읽는다 — " + parsed.Message);
            using var loaded = new GameSession(source.Config, source.Catalog, -777);
            loaded.Apply(parsed.Snapshot, 123456);
            List<string> differences = SessionSignature.Diff(SessionSignature.Of(source), SessionSignature.Of(loaded));
            return Expect(report, differences.Count == 0, label + ": 시계·난수·정산·연말을 포함한 전 항목 동일"
                + (differences.Count == 0 ? "" : " — " + string.Join(" | ", differences)));
        }

        private static bool CheckCheckpointMoments(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            report.AppendLine("── 체크포인트 중간 시각 · 남은 정산 유예 · 미확인 한 해 결과");
            bool ok = true;
            using var source = new GameSession(config, catalog, 909);
            source.NewGame(909);
            int guard = 0;
            float initialWait = source.Mission.MinutesUntilIgnition;
            while (source.Mission.Phase == MissionPhase.Standby
                   && source.Mission.MinutesUntilIgnition > initialWait * .5f && guard++ < 1000) Tick(source);
            ok &= Expect(report, source.Mission.Phase == MissionPhase.Standby && source.Mission.PhaseClockSeconds > 0f,
                         "발화 대기 중간에 멈췄다(단계 시계가 0이 아님)");
            ok &= StrictRoundtrip(report, source, "발화 카운트다운 중간");

            guard = 0;
            while (source.Mission.Phase != MissionPhase.Report && guard++ < 20000) Tick(source);
            if (source.Mission.Phase != MissionPhase.Report) return Expect(report, false, "정산 체크포인트에 도달한다");
            Tick(source);
            ok &= Expect(report, source.Mission.Phase == MissionPhase.Report && source.Mission.PhaseClockSeconds > 0f,
                         "남은 유예가 있는 정산 중간에 멈췄다");
            ok &= StrictRoundtrip(report, source, "정산 유예 중간");

            guard = 0;
            while (source.Mission.Phase != MissionPhase.OffSeason && guard++ < 30000) Tick(source);
            if (source.Mission.Phase != MissionPhase.OffSeason) return Expect(report, false, "겨울 체크포인트에 도달한다");
            Tick(source); CarvePatch(source, 50, 50, 12, 2);
            ok &= StrictRoundtrip(report, source, "겨울 시계와 방화선");

            guard = 0;
            while (source.Mission.LastYearSummary == null && guard++ < 20000) Tick(source);
            ok &= Expect(report, source.Mission.LastYearSummary != null, "미확인 한 해 결과가 생겼다");
            ok &= StrictRoundtrip(report, source, "한 해 결과를 확인하기 전");
            source.AcknowledgeYearSummary();
            ok &= Expect(report, source.Mission.LastYearSummary == null, "확인한 한 해 결과는 세션에서 소비된다");
            ok &= StrictRoundtrip(report, source, "한 해 결과를 확인한 뒤(재등장 없음)");

            // 같은 새 게임은 과거 플레이의 비화 난수/규모/계절을 물려받지 않아야 한다.
            source.NewGame(707);
            using var clean = new GameSession(config, catalog, 707);
            clean.NewGame(707);
            ok &= Expect(report, SessionSignature.Diff(SessionSignature.Of(source), SessionSignature.Of(clean)).Count == 0,
                         "쓰던 세션의 새 게임과 새 세션의 새 게임이 전 항목 같다");
            return ok;
        }

        private static bool CheckReportPurchaseRoundtrip(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            report.AppendLine("── 정산 상점 구매 → 자동 저장 → 불러오기 → 다음 화재 편성 수렴");
            using var source = new GameSession(config, catalog, 619);
            source.Profile.Earn(500000f);
            source.Mission.Ledger.Open(source.Profile);
            int guard = 0;
            while (source.Mission.Phase != MissionPhase.Report && guard++ < 20000) Tick(source);
            if (source.Mission.Phase != MissionPhase.Report) return Expect(report, false, "정산 상점 구매를 위한 Report에 도달한다");

            bool ok = true;
            int trucksBefore = source.Units.Trucks.Count;
            source.SyncShopYear();
            bool bought = source.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);
            ok &= Expect(report, bought && source.Units.Trucks.Count == trucksBefore,
                         "정산 상점에서 소방차를 사도 끝난 판의 실제 유닛 수는 즉시 바뀌지 않는다");
            var saver = new AutoSaver(source) { Enabled = true };
            source.NotifyCheckpoint(CheckpointReason.Purchase);
            LoadResult read = SaveService.TryLoad();
            if (!read.Ok) return Expect(report, false, "정산 구매의 자동 저장을 읽는다 — " + read.Message);
            ok &= Expect(report, saver.SaveCount == 1 && read.Snapshot.calendar.phase == (int)MissionPhase.Report,
                         "구매 체크포인트가 Report 상태를 한 번 자동 저장했다");

            using var loaded = new GameSession(config, catalog, 999);
            loaded.Apply(read.Snapshot, 123);
            List<string> beforeNextFire = SessionSignature.Diff(SessionSignature.Of(source), SessionSignature.Of(loaded),
                                                               skip: SessionSignature.IsUnitCount);
            ok &= Expect(report, beforeNextFire.Count == 0,
                         "구매 후 왕복은 실제 유닛 수만 제외하고 저장 항목 전체가 같다"
                         + (beforeNextFire.Count == 0 ? "" : " — " + string.Join(" | ", beforeNextFire)));
            ok &= Expect(report, loaded.Units.Trucks.Count == trucksBefore + 1 && SessionSignature.UnitsMatchProfile(loaded) == null,
                         "불러온 유닛 수는 구매된 프로필의 정규 편성과 같다");

            CalendarStep originalStep = CalendarStep.None, loadedStep = CalendarStep.None;
            guard = 0;
            while (originalStep == CalendarStep.None && loadedStep == CalendarStep.None && guard++ < 10000)
            {
                originalStep = Tick(source);
                loadedStep = Tick(loaded);
            }
            ok &= Expect(report, originalStep == CalendarStep.NextFire && loadedStep == CalendarStep.NextFire,
                         "원본과 불러온 세션이 같은 틱에 다음 화재로 넘어간다");
            List<string> converged = SessionSignature.Diff(SessionSignature.Of(source), SessionSignature.Of(loaded));
            ok &= Expect(report, converged.Count == 0 && SessionSignature.UnitsMatchProfile(source) == null,
                         "다음 화재에서는 유닛 수도 포함한 전체 상태가 수렴한다"
                         + (converged.Count == 0 ? "" : " — " + string.Join(" | ", converged)));
            return ok;
        }

        // ── (라) 숨은 상태 누출: 쓰던 세션에 불러온 것 vs 새 세션에 불러온 것 ──

        private static bool CheckLockstep(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            report.AppendLine("── 비화가 켜진 연속 플레이 vs 새 세션 이어하기(다음 발화·난수·격자 락스텝)");

            // 테스트 사본만 비화가 실제로 일어나기 쉬운 짧은 조건으로 만든다. 애셋·밸런스 표는 바꾸거나 측정하지 않는다.
            SimConfig withSpots = UnityEngine.Object.Instantiate(config);
            var settings = new SerializedObject(withSpots);
            settings.FindProperty("spotFireEnabled").boolValue = true;
            settings.FindProperty("spotFireMinIntensity").floatValue = 1f;
            settings.FindProperty("spotFireMinWindSpeed").floatValue = 0f;
            settings.FindProperty("spotFireChancePerSecond").floatValue = 0.5f;
            settings.FindProperty("spotFireBaseDistanceCells").floatValue = 2f;
            settings.FindProperty("spotFireMaxDistanceCells").floatValue = 12f;
            settings.ApplyModifiedPropertiesWithoutUndo();

            // 한참 쓴 세션 — 판을 여럿 돌려 격자 · 유닛 · 난수에 흔적을 남긴다
            using var used = new GameSession(withSpots, catalog, 31);
            string initialSpotState = RandomText(used.Grid.ExportSpotRandomState());
            used.Profile.Earn(300000f);
            used.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);
            CarvePatch(used, 60, 60, 20, 3);
            int guard = 0;
            int checkpoints = 0;
            used.Checkpoint += _ => checkpoints++;
            while (checkpoints < 5 && guard++ < 80000)
            {
                Tick(used);
                if (used.Mission.LastYearSummary != null) used.AcknowledgeYearSummary();
            }
            while (used.Mission.Phase == MissionPhase.Active && guard++ < 160000) Tick(used);

            GameSnapshot snapshot = used.Capture();
            if (snapshot == null) { report.AppendLine("  ✘ 스냅샷을 못 만들었다"); return false; }

            using var fresh = new GameSession(withSpots, catalog, 5);
            // used에는 Apply하지 않는다. 원본까지 다시 불러오면 잘못된 재시드가 양쪽에 똑같이 생겨 검사가 거짓으로 통과한다.
            fresh.Apply(snapshot, 12345);

            bool ok = true;
            ok &= Expect(report, initialSpotState != RandomText(used.Grid.ExportSpotRandomState()), "체크포인트 전에 비화 난수 상태가 실제로 소비됐다");
            List<string> start = SessionSignature.Diff(SessionSignature.Of(used), SessionSignature.Of(fresh));
            ok &= Expect(report, start.Count == 0, "불러온 직후 두 세션의 항목이 같다" + (start.Count > 0 ? " — " + string.Join(" | ", start) : ""));

            // 발화와 비화 두 난수 스트림이 실제 연속 실행과 같아야 한다.
            int fires = 0, divergedAt = -1;
            string note = "";
            for (int i = 0; i < 6000 && divergedAt < 0; i++)
            {
                used.Advance(withSpots.TickInterval);
                fresh.Advance(withSpots.TickInterval);

                string x = Dyn(used), y = Dyn(fresh);
                if (x != y) { divergedAt = i; note = $"쓰던 세션 {x} / 새 세션 {y}"; }
                if (used.Mission.Phase == MissionPhase.Active) fires++;
                if (used.Mission.LastYearSummary != null) used.AcknowledgeYearSummary();
                if (fresh.Mission.LastYearSummary != null) fresh.AcknowledgeYearSummary();
            }

            ok &= Expect(report, divergedAt < 0, divergedAt < 0
                ? $"6,000틱 동안 두 세션이 같은 길을 간다(그중 {fires}틱이 불이 난 판)"
                : $"틱 {divergedAt}에서 갈라졌다 — {note}");
            ok &= Expect(report, fires > 0, "그 사이 실제로 불이 났다(불이 안 나면 같은 길이 아무것도 안 잰 것)");
            UnityEngine.Object.DestroyImmediate(withSpots);
            return ok;
        }

        private static string RandomText(RandomState state) =>
            state.index + "/" + state.partner + "/" + string.Join(",", state.values);

        /// <summary>시뮬의 동적 상태 한 줄 — 단계 · 격자 카운터 · 유닛 위치 합.</summary>
        private static string Dyn(GameSession s)
        {
            string clocks = $"{s.Mission.Phase}/{s.Mission.MissionIndex}/{F(s.Grid.SimClock)}/{F(s.Grid.FireScale)}/"
                            + $"{F(s.Mission.PhaseClockSeconds)}/{F(s.Mission.Season.ElapsedGameMinutes)}/"
                            + RandomText(s.Mission.ExportRandomState()) + "/" + RandomText(s.Grid.ExportSpotRandomState());
            // 정산 뒤의 화재 그림/유닛 위치는 저장 대상이 아니다. Report는 세션이 정지시켜 후속 난수에 영향을 주지 않는다.
            if (s.Mission.Phase != MissionPhase.Active) return clocks;
            float x = 0f, y = 0f;
            foreach (var t in s.Units.Trucks) { x += t.Position.x; y += t.Position.y; }
            string origins = "";
            foreach (var fire in s.Grid.Fires) origins += "/" + fire.Cell.x + "," + fire.Cell.y;
            return clocks + $"/{s.Grid.BurningCount}/{s.Grid.SuppressedCount}/{s.Grid.BurntCount}/{s.Grid.TotalIgnitions}/"
                   + $"{s.Grid.ActiveFrontCells}/{F(x)}/{F(y)}" + origins;
        }

        // ══════════════════════════════════════════════════════════
        //  프로브 2 — 타이틀 → 새 게임 → 몇 판 → 저장 → 종료 → 재시작 → 이어하기
        // ══════════════════════════════════════════════════════════

        private static bool ShellFlow(StringBuilder report)
        {
            if (!Load(report, out SimConfig config, out ShopCatalog catalog)) return false;
            bool ok = true;

            // ── 1. 타이틀: 저장이 없으면 이어하기는 잠긴다
            report.AppendLine("── 타이틀");
            ok &= Expect(report, SaveService.TryLoad().Status == LoadStatus.Missing, "저장이 없으면 이어하기 비활성(Missing)");

            // 설정은 저장과 별개로 먼저 있다
            UserSettings.Load();
            UserSettings.Current.masterVolume = 0.5f; UserSettings.Current.defaultTimeScaleIndex = 1; UserSettings.Current.fullscreen = false;
            UserSettings.Save();

            // ── 2. 새 게임 — 타이틀에서는 저장하지 않고, 새 게임이 첫 저장을 만든다
            report.AppendLine("── 새 게임");
            var sessionA = new GameSession(config, catalog, 101);
            var saverA = new AutoSaver(sessionA) { Enabled = false };
            sessionA.NotifyCheckpoint(CheckpointReason.Calendar);
            ok &= Expect(report, !SaveService.Exists && saverA.SaveCount == 0, "타이틀(자동 저장 꺼짐)에서는 체크포인트가 서도 저장하지 않는다");
            ok &= Expect(report, !saverA.SaveNow() && !SaveService.Exists, "자동 저장이 꺼져 있으면 SaveNow도 저장하지 않는다(게이트는 AutoSaver가 쥔다)");

            saverA.Enabled = true;
            sessionA.NewGame(102);
            sessionA.NotifyCheckpoint(CheckpointReason.Calendar);
            LoadResult first = SaveService.TryLoad();
            ok &= Expect(report, first.Ok && first.Snapshot.calendar.year == 1 && first.Snapshot.calendar.missionIndex == 0 && first.Snapshot.profile.points == 0f,
                         "새 게임이 첫 저장을 만든다(1년차 · 포인트 0)");

            // ── 3. 몇 판 — 여름 · 겨울을 지나 새 해까지, 구매와 방화선 포함
            report.AppendLine("── 몇 판 (자동 저장이 따라온다)");
            sessionA.Profile.Earn(600000f);
            int fireEnded = 0, saves = 0;
            sessionA.Checkpoint += r => { if (r == CheckpointReason.FireEnded) fireEnded++; };
            saverA.Saved += _ => saves++;

            int guard = 0;
            bool bought = false;
            while (guard++ < 120000 && !(sessionA.Mission.Season.Year >= 2 && fireEnded >= 3 && bought))
            {
                CalendarStep step = Tick(sessionA);
                if (step == CalendarStep.EnterOffSeason) CarvePatch(sessionA, 40, 40, 30, 3);
                if (step != CalendarStep.None && !bought && sessionA.Mission.Season.Year >= 1 && step == CalendarStep.EnterOffSeason)
                {
                    sessionA.SyncShopYear();
                    bought = sessionA.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);
                    sessionA.NotifyCheckpoint(CheckpointReason.Purchase);
                }
            }
            ok &= Expect(report, guard < 120000, $"새 해까지 굴렸다(틱 {guard:N0}, 정산 {fireEnded}판, 연차 {sessionA.Mission.Season.Year}, 저장 {saves}회)");
            ok &= Expect(report, saverA.SaveCount == saves + 1, $"자동 저장 횟수({saverA.SaveCount})가 체크포인트 저장({saves}) + 새 게임 첫 저장 1과 맞는다");
            ok &= Expect(report, saverA.LastError == "", "자동 저장이 한 번도 실패하지 않았다");

            // 마지막 체크포인트가 판 도중이 아닌 곳에서 멈춘다 — 사용자가 창을 닫는 순간
            guard = 0;
            while (sessionA.Mission.Phase == MissionPhase.Active && guard++ < 40000) Tick(sessionA);
            // 사용자가 창을 닫기 전 마지막 순간의 상태를 저장하고(메뉴 「저장하고 타이틀로」), 그 상태를 기억한다.
            saverA.SaveNow();
            SortedDictionary<string, string> sigQuit = SessionSignature.Of(sessionA);
            YearSummary lastYear = sessionA.Mission.LastYearSummary;
            ok &= Expect(report, lastYear != null && lastYear.Fires >= 1, $"한 해 요약이 나왔다(판 {lastYear?.Fires} · 잃은 땅 {lastYear?.LostCells} · 순직 {lastYear?.CrewDeaths} · 번 돈 {lastYear?.EarnedPoints:N0} · 산 것 {lastYear?.Purchases.Count}종)");

            // ── 4. 종료 → 재시작
            report.AppendLine("── 종료 → 재시작 → 이어하기");
            sessionA.Dispose(); sessionA = null; saverA = null;   // 프로세스가 끝난다 — 메모리의 모든 것이 사라진다

            LoadResult onDisk = SaveService.TryLoad();
            ok &= Expect(report, onDisk.Ok, "다시 켠 타이틀에서 이어하기가 켜진다(저장을 읽었다)");
            if (!onDisk.Ok) return false;

            UserSettings.Load();
            ok &= Expect(report, F(UserSettings.Current.masterVolume) == F(0.5f) && UserSettings.Current.defaultTimeScaleIndex == 1 && !UserSettings.Current.fullscreen,
                         "설정이 재시작을 넘어 남는다(볼륨 0.5 · 2x · 창)");

            var sessionB = new GameSession(config, catalog, 202);   // 새 프로세스 — 발화 시드부터 다르다
            var saverB = new AutoSaver(sessionB) { Enabled = false };
            GameSession.ApplyResult applied = sessionB.Apply(onDisk.Snapshot, 303);
            saverB.Enabled = true;
            ok &= Expect(report, applied.Notice == "" && !applied.FirebreaksDropped, "같은 지도라 방화선이 그대로 불러와진다(경고 없음)");
            ok &= Expect(report, sessionB.IgnitionSeed == onDisk.Snapshot.calendar.ignitionSeed, "이어하기는 저장한 발화 시드를 유지한다");

            List<string> after = SessionSignature.Diff(sigQuit, SessionSignature.Of(sessionB));
            ok &= Expect(report, after.Count == 0, "이어한 상태가 종료 직전과 모든 항목이 같다(정산·남은 유예·미확인 연말 포함)"
                         + (after.Count > 0 ? " — " + string.Join(" | ", after) : ""));
            ok &= Expect(report, sessionB.Mission.LastYearSummary != null, "이어하기에서도 미확인 한 해 결과가 남아 있다");
            sessionB.AcknowledgeYearSummary();
            ok &= Expect(report, sessionB.Mission.LastYearSummary == null && SaveService.TryLoad().Snapshot.pendingYear == null,
                         "한 해 결과를 확인하면 그 사실도 자동 저장돼 다음 이어하기에서 재등장하지 않는다");

            // ── 5. 이어한 게임이 실제로 굴러간다
            int fireBefore = sessionB.Mission.Ledger.Fires;
            guard = 0;
            int reached = 0;
            sessionB.Checkpoint += r => { if (r == CheckpointReason.FireEnded) reached++; };
            bool sawActive = false;
            while (guard++ < 60000 && reached < 1)
            {
                Tick(sessionB);
                if (sessionB.Mission.Phase == MissionPhase.Active) sawActive = true;
            }
            ok &= Expect(report, sawActive && reached >= 1 && sessionB.Mission.Ledger.Fires > fireBefore, "이어한 뒤 불이 나고 판이 끝나 장부가 이어서 오른다");

            // 판 도중에는 저장하지 않는다(메뉴 「저장하고 타이틀로」의 Active 동작)
            guard = 0;
            while (sessionB.Mission.Phase != MissionPhase.Active && guard++ < 60000) Tick(sessionB);
            if (sessionB.Mission.Phase == MissionPhase.Active)
            {
                byte[] bytes = File.ReadAllBytes(SaveService.SavePath);
                bool saved = saverB.SaveNow();
                ok &= Expect(report, !saved && BytesEqual(bytes, File.ReadAllBytes(SaveService.SavePath)), "판 도중 SaveNow는 저장하지 않고 마지막 자동 저장이 그대로 남는다");
            }
            else report.AppendLine("  · 판 도중 저장 검사를 건너뜀(다음 불이 안 났다)");

            // ── 6. 새 게임이 저장을 덮어쓴다
            report.AppendLine("── 새 게임이 저장을 덮어쓴다");
            sessionB.NewGame(404);
            sessionB.NotifyCheckpoint(CheckpointReason.Calendar);
            LoadResult overwritten = SaveService.TryLoad();
            ok &= Expect(report, overwritten.Ok && overwritten.Snapshot.calendar.year == 1 && overwritten.Snapshot.profile.points == 0f
                                 && overwritten.Snapshot.firebreaks.Length == 0 && overwritten.Snapshot.ledger.fires == 0,
                         "새 게임 뒤 저장은 1년차 · 포인트 0 · 방화선 0 · 장부 0 — 이전 게임 상태가 새지 않는다");

            // ── 7. 다른 지도에서 이어하기: 저장한 지도 시드/크기를 복원하고, 재현 불가능한 서명은 거부한다.
            report.AppendLine("── 저장한 지도 복원 · 호환되지 않는 서명 거부");
            SimConfig different = UnityEngine.Object.Instantiate(config);
            var mapSettings = new SerializedObject(different);
            mapSettings.FindProperty("seed").intValue = config.Seed + 37;
            mapSettings.FindProperty("gridWidth").intValue = config.GridWidth + 4;
            mapSettings.FindProperty("gridHeight").intValue = config.GridHeight + 4;
            mapSettings.ApplyModifiedPropertiesWithoutUndo();
            using (var c = new GameSession(different, catalog, 9))
            {
                c.Apply(onDisk.Snapshot, 10);
                ok &= Expect(report, c.Config.Seed == onDisk.Snapshot.world.mapSeed
                    && c.Grid.Width == onDisk.Snapshot.world.gridWidth && c.Grid.Height == onDisk.Snapshot.world.gridHeight
                    && c.Grid.MapSignature() == onDisk.Snapshot.world.mapSignature
                    && c.Grid.FirebreakCount == onDisk.Snapshot.firebreaks.Length,
                    "현재 지도 시드·크기가 달라도 저장한 지도를 재생성해 방화선을 보존한다");
                SortedDictionary<string, string> beforeFailure = SessionSignature.Of(c);
                byte[] saveBeforeFailure = File.ReadAllBytes(SaveService.SavePath);
                GameSnapshot foreign = Copy(onDisk.Snapshot); foreign.world.mapSignature ^= 0x5A5A5A5A;
                bool refused = false;
                try { c.Apply(foreign, 11); }
                catch (InvalidOperationException) { refused = true; }
                ok &= Expect(report, refused && SessionSignature.Diff(beforeFailure, SessionSignature.Of(c)).Count == 0
                    && BytesEqual(saveBeforeFailure, File.ReadAllBytes(SaveService.SavePath)),
                    "재현 불가능한 지도는 오류로 거부하고 살아 있는 진행과 저장 파일을 그대로 보존한다");
            }
            UnityEngine.Object.DestroyImmediate(different);
            sessionB.Dispose();
            return ok;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static bool Expect(StringBuilder report, bool condition, string what)
        {
            report.AppendLine((condition ? "  ✔ " : "  ✘ ") + what);
            return condition;
        }
    }
}
