using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using Bushfire.Render;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 사다리차 · 초고층 화재(2026-12-20 · 브랜치 claude/ladder-truck)의 확인용 실행기와 자체 검사.
    /// <list type="bullet">
    /// <item>실행기 <c>ladder-all</c>(13-Ladder-All) — OSM 도시 · 여름 연차 4 · 사다리차 1 + 일반 소방차 4(모두 기지 대기) · 초고층 7층 불 1 + 일반 건물 불 1 · 카메라 초고층 근처.</item>
    /// <item><c>city-ladder-shots</c> — 사다리차 대기 · 펴는 중 3장 · 쏘는 중 · 초고층 알림 카드 · 상점 사다리차 칸 캡처. 일시정지면 펴기가 멈추는지도 본다.</item>
    /// <item><c>city-ladder-perf</c> — OSM 도심 가장 붐비는 곳 + 건물 불 8(초고층 포함) + 소방차 6 + 사다리차 2 · 1배속 중앙 · 8배속 P95.</item>
    /// </list>
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>본부에서 가장 가까운 초고층(불이 날 수 있는 것) — 없으면 null.</summary>
        private Building NearestSuperTall()
        {
            BuildingFires fires = session.Buildings;
            if (fires == null) return null;
            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            return fires.All.Where(b => b.Height == BuildingHeight.SuperTall && !b.NoFire && b.State == BuildingState.Intact)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault();
        }

        /// <summary>여름 연차 4 · 돈 · 일반 소방차 trucks대 · 사다리차 ladders대를 사고 유닛을 다시 세운다(모두 기지에서 시작).</summary>
        private void PrepareLadderFleet(int trucks, int ladders, int tenders = 0)
        {
            if (session.City?.Bounds == null) throw new InvalidOperationException("도시 생성기 v4 이상(OSM) 지도가 아닙니다.");
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(5_000_000f);
            ShopItem truckItem = shopCatalog.Find(UpgradeKind.ExtraTruck) ?? throw new InvalidOperationException("소방차 증차 상품이 없습니다.");
            ShopItem ladderItem = shopCatalog.Find(UpgradeKind.LadderTruck) ?? throw new InvalidOperationException("사다리차 상품이 없습니다.");
            for (int guard = 0; guard < 8 && profile.TruckCountFor(config) < trucks; guard++) if (!BuyItem(truckItem)) break;
            for (int guard = 0; guard < 8 && profile.LadderTruckCount < ladders; guard++) if (!BuyItem(ladderItem)) break;
            if (profile.TruckCountFor(config) < trucks || profile.LadderTruckCount < ladders)
                throw new InvalidOperationException($"소방차 {trucks}대 · 사다리차 {ladders}대를 사지 못했습니다(소방차 {profile.TruckCountFor(config)} · 사다리차 {profile.LadderTruckCount}).");
            if (tenders > 0)
            {
                ShopItem tenderItem = shopCatalog.Find(UpgradeKind.WaterTender) ?? throw new InvalidOperationException("급수차 상품이 없습니다.");
                for (int guard = 0; guard < 8 && profile.WaterTenderCount < tenders; guard++) if (!BuyItem(tenderItem)) break;
                if (profile.WaterTenderCount < tenders) throw new InvalidOperationException($"급수차 {tenders}대를 사지 못했습니다.");
            }
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();
        }

        /// <summary>
        /// 실행기 13-Ladder-All(2026-12-20) — OSM 도시 · 여름 연차 4 · 사다리차 1 + 일반 소방차 4(기지 대기) · 초고층 7층 불 + 그 근처 일반 건물 불 1 ·
        /// 카메라는 초고층 불 근처. 사람이 사다리차 모양 · 펴기 · 접기 · 물줄기 · 알림을 본다.
        /// </summary>
        private void PrepareLadderAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            PrepareLadderFleet(4, 1);
            Building tower = NearestSuperTall() ?? throw new InvalidOperationException("지도에 초고층 건물이 없습니다.");
            // 일반 건물 불은 기지의 대기 차 3대가 저절로 출동하지 않게 기지에서 담당 구역(300m) 밖에 놓는다(2026-12-22).
            Vector2 hq = unitManager.Station.Cell + new Vector2(.5f, .5f);
            Building house = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, tower.Center) is > 8f and < 45f &&
                                                  Vector2.Distance(b.Center, hq) > config.RedeployRangeCells + 3f)
                .OrderBy(b => Vector2.Distance(b.Center, tower.Center)).FirstOrDefault()
                ?? throw new InvalidOperationException("초고층 근처에 일반 건물 불을 놓을 곳이 없습니다.");
            if (!fires.IgniteForTest(tower, 7)) throw new InvalidOperationException("불을 놓지 못했습니다.");
            fires.SetIntensityForTest(tower, 30f);
            // 사다리차 + 일반 소방차 1대를 초고층으로 보내 사다리를 다 펴고 대주기가 걸릴 때까지 돌린다(2026-12-21 · 실행기 2판).
            LadderTruck ladder = unitManager.LadderTrucks[0];
            FireTruck supplier = unitManager.Trucks[0];
            unitManager.SelectOnly(ladder);
            unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);
            unitManager.SelectOnly(supplier);
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(ladder.Position), true, out _, null, ladder);   // 사다리차를 눌러 대주기
            unitManager.SelectOnly(null);
            int supplied = 0;
            for (int i = 0; i < 6000 && supplied < 10; i++)
            {
                if (tower.IsBurning) fires.SetIntensityForTest(tower, 30f);
                TickOnce(config.TickInterval);
                if (ladder.Supplier == supplier) supplied++;
            }
            if (supplied < 10) throw new InvalidOperationException($"일반 소방차가 사다리차에 물을 대주지 못했습니다(사다리차 {ladder.StatusText} · 일반 {supplier.StatusText}).");
            ladder.RefillForTest();
            supplier.SetStateForTest(1000f, supplier.Activity);   // 곧 비어 기지로 가서 채우고 돌아온다(2026-12-22)
            if (!fires.IgniteForTest(house)) throw new InvalidOperationException("일반 건물 불을 놓지 못했습니다.");
            fires.SetIntensityForTest(tower, 30f);
            zoomVisibleCells = 14f;
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt((ladder.Position + supplier.Position) * .5f));
            // 실행기 카메라는 OpenM3Launch가 공통으로 다시 맞춘다(Start의 FitCameraToGrid 뒤 · 2026-12-21).
        }

        private bool LadderAllReady(BuildingFires cityFires) =>
            mission.Season.IsFireSeason && !paused && unitManager.Trucks.Count == 4 && unitManager.LadderTrucks.Count == 1 &&
            cityFires is { BurningCount: >= 2 } && cityFires.All.Any(b => b.IsBurning && b.Height == BuildingHeight.SuperTall && b.FireFloor == 7) &&
            session.City?.GeneratorVersion >= 4 && zoomVisibleCells <= 60f &&
            unitManager.LadderTrucks[0].Ladder == LadderState.Deployed &&
            unitManager.Trucks.Any(t => t.IsSupplyingWater && t.Water <= 1000.5f) && unitManager.Trucks.Count(t => t.IsStored) == 3;

        // ── 자체 검사 city-ladder-shots ────────────────────────────────────

        private IEnumerator VerifyLadderShots(Action<bool, string> check)
        {
            PerfNewGame();   // 보통 품질 · 팁 끔 · 무작위 불 끔
            try { PrepareLadderFleet(4, 1); }
            catch (Exception e) { check(false, "준비 실패: " + e.Message); yield break; }
            BuildingFires fires = session.Buildings;
            LadderTruck ladder = unitManager.LadderTrucks[0];
            Building tower = NearestSuperTall();
            check(tower != null, $"초고층 #{tower?.Id} — 지도 초고층 {fires.All.Count(b => b.Height == BuildingHeight.SuperTall)}채");
            if (tower == null) yield break;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            paused = false;
            timeScaleIndex = 0;

            // ① 대기 — 사다리를 접은 채 초고층 앞길에 세운다(기지 안은 차고에 가려 안 보인다).
            unitManager.SelectOnly(ladder);
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(tower.Center), useRoads: true);
            timeScaleIndex = 3;
            float deadline = Time.realtimeSinceStartup + 120f;
            while (Time.realtimeSinceStartup < deadline && (ladder.Velocity.sqrMagnitude > 1e-6f || ladder.Activity == TruckActivity.Moving ||
                   Vector2.Distance(ladder.Position, (Vector2)unitManager.Station.Cell) < 3f)) yield return null;
            timeScaleIndex = 0;
            unitManager.SelectOnly(null);
            check(ladder.Ladder == LadderState.Stowed, $"① 대기 — 사다리 {ladder.Ladder} · 자리 ({ladder.Position.x:F1},{ladder.Position.y:F1}) · 건물까지 {BuildingFires.DistanceTo(tower, ladder.Position) * 20f:F0}m");
            IEnumerator Aim(float zoom)
            {
                zoomVisibleCells = zoom;
                // 카메라를 차 뒤(건물 반대쪽)에 두고 건물 쪽을 본다 — 초고층 위로 카메라가 들리지 않고 사다리가 건물 벽을 배경으로 보인다.
                RectInt part = tower.NearestPart(ladder.Position);
                Vector2 wall = new(Mathf.Clamp(ladder.Position.x, part.xMin, part.xMax), Mathf.Clamp(ladder.Position.y, part.yMin, part.yMax));
                Vector2 toTower = wall - ladder.Position;
                if (toTower.sqrMagnitude < 1e-4f) toTower = tower.Center - ladder.Position;
                cameraYaw = Mathf.Atan2(toTower.x, toTower.y) * Mathf.Rad2Deg;
                CenterCameraOn(Vector2Int.FloorToInt(ladder.Position));
                yield return new WaitForSecondsRealtime(1.2f);
            }
            yield return Aim(6f);
            paused = true;
            yield return CaptureM3Frame("ladder-1-idle", check);
            paused = false;

            // ④ 초고층 알림 카드 — 7층에 불을 놓은 직후.
            fires.IgniteForTest(tower, 7);
            fires.SetIntensityForTest(tower, 30f);
            bool keep = true;
            IEnumerator Hold()
            {
                while (keep) { if (tower.IsBurning) fires.SetIntensityForTest(tower, 30f); yield return new WaitForSecondsRealtime(.3f); }
            }
            StartCoroutine(Hold());
            yield return new WaitForSecondsRealtime(1.5f);
            yield return CaptureM3Frame("ladder-4-alert", check);

            // ② 펴는 중 3장(25 · 55 · 85%) — 그 순간 일시정지해 찍고, 1초 뒤에도 진행이 그대로인지(일시정지면 멈춘다) 본다.
            unitManager.SelectOnly(ladder);
            unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);
            unitManager.SelectOnly(null);
            deadline = Time.realtimeSinceStartup + 120f;
            while (Time.realtimeSinceStartup < deadline && ladder.Activity != TruckActivity.Deploying) yield return null;
            check(ladder.Activity == TruckActivity.Deploying, $"② 펴기 시작 — {ladder.StatusText}");
            yield return Aim(6f);
            int shot = 0;
            foreach (float at in new[] { .25f, .55f, .85f })
            {
                deadline = Time.realtimeSinceStartup + 30f;
                while (Time.realtimeSinceStartup < deadline && ladder.DeployProgress < at && ladder.Ladder != LadderState.Deployed) yield return null;
                paused = true;
                float frozen = ladder.DeployProgress;
                yield return CaptureM3Frame($"ladder-2-deploying-{++shot}", check);
                yield return new WaitForSecondsRealtime(1f);
                check(Mathf.Approximately(frozen, ladder.DeployProgress), $"② 펴는 중 {frozen * 100f:F0}% — 일시정지 1초 뒤 {ladder.DeployProgress * 100f:F0}%(멈춤)");
                paused = false;
            }

            // ③ 쏘는 중 — 사다리 끝에서 물줄기.
            deadline = Time.realtimeSinceStartup + 60f;
            while (Time.realtimeSinceStartup < deadline && !(ladder.Activity == TruckActivity.Suppressing && ladder.WaterFlowThisTick)) yield return null;
            yield return new WaitForSecondsRealtime(1.5f);
            check(ladder.BuildingSprayTicks > 0, $"③ 쏘는 중 — 분사 {ladder.BuildingSprayTicks}틱 · 물 {ladder.Water:F0}/{ladder.WaterCapacity:F0}L");
            yield return Aim(6f);
            yield return CaptureM3Frame("ladder-3-spraying", check);
            yield return Aim(16f);
            yield return CaptureM3Frame("ladder-3b-spraying-wide", check);

            // ⑦ 물 대주기(2026-12-21) — 일반 소방차 1대를 초고층으로 보내 사다리차 옆에서 대주게 하고 호스를 본다.
            FireTruck supplier = unitManager.Trucks[0];
            ladder.RefillForTest();
            unitManager.SelectOnly(supplier);
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(ladder.Position), true, out _, null, ladder);   // 사다리차를 눌러 대주기
            unitManager.SelectOnly(null);
            timeScaleIndex = 3;
            deadline = Time.realtimeSinceStartup + 120f;
            while (Time.realtimeSinceStartup < deadline && !(supplier.IsSupplyingWater && ladder.Supplier == supplier)) { ladder.RefillForTest(); yield return null; }
            timeScaleIndex = 0;
            supplier.RefillForTest();
            yield return new WaitForSecondsRealtime(1.2f);
            UnitModels models = gridRenderer.UnitModels;
            var hose = models.LastHoses.FirstOrDefault(h => h.from == supplier && h.to == ladder);
            check(supplier.IsSupplyingWater && hose.cells != null,
                $"⑦ 대주는 중 — 일반 「{TruckStatus(supplier).text}」 · 사다리차 「{TruckStatus(ladder).text}」 · 두 차 {Vector2.Distance(supplier.Position, ladder.Position) * 20f:F1}m · 호스 {(hose.cells != null ? "그림" : "없음")}");
            if (hose.cells != null)
            {
                float length = 0f, lowest = float.MaxValue, highest = 0f, nearestWall = float.MaxValue;
                int inBuilding = 0, inTruck = 0;

                for (int i = 0; i < hose.cells.Length; i++)
                {
                    Vector3 c = hose.cells[i];
                    if (i > 0) length += Vector2.Distance(new Vector2(c.x, c.z), new Vector2(hose.cells[i - 1].x, hose.cells[i - 1].z)) * config.CellSizeMeters;
                    lowest = Mathf.Min(lowest, c.y);
                    highest = Mathf.Max(highest, c.y);
                    // 건물 안 — 둘레 건물의 그려진 모양(모델 바닥 상자 · 돌출 건물 다각형)에 점이 들어가나. 칸(20m) 단위로 보면 건물 대지(풀밭 · 보도)까지 건물로 센다.
                    bool inside = false;
                    for (int oy = -2; oy <= 2 && !inside; oy++)
                        for (int ox = -2; ox <= 2 && !inside; ox++)
                            if (fires.AtCell(Mathf.FloorToInt(c.x) + ox, Mathf.FloorToInt(c.z) + oy) is Building near && InsideDrawnBuilding(near, new Vector2(c.x, c.z))) inside = true;
                    if (inside) inBuilding++;
                    for (int oy = -2; oy <= 2; oy++)
                        for (int ox = -2; ox <= 2; ox++)
                            if (fires.AtCell(Mathf.FloorToInt(c.x) + ox, Mathf.FloorToInt(c.z) + oy) is Building b)
                                nearestWall = Mathf.Min(nearestWall, BuildingFires.DistanceTo(b, new Vector2(c.x, c.z)) * config.CellSizeMeters);
                    foreach (FireTruck other in unitManager.AllGroundTrucks)
                    {
                        if (other == supplier || other == ladder || other.Lost || other.IsStored) continue;
                        Vector2 d = new Vector2(c.x, c.z) - other.Position;
                        Vector2 fwd = other.Heading.sqrMagnitude > 1e-6f ? other.Heading.normalized : Vector2.up;
                        if (Mathf.Abs(Vector2.Dot(d, fwd)) <= other.BodyLengthCells(config) * .5f &&
                            Mathf.Abs(Vector2.Dot(d, new Vector2(-fwd.y, fwd.x))) <= 1.25f / config.CellSizeMeters) inTruck++;
                    }
                }
                check(inBuilding == 0 && inTruck == 0 && lowest <= UnitModels.HoseDiameterMeters * .5f + .01f,
                    $"⑦ 호스 — 길이 {length:F1}m · 점 {hose.cells.Length}개 중 건물 안 {inBuilding} · 다른 차 안 {inTruck} · 건물 칸 경계까지 최소 {nearestWall:F1}m · 높이 {lowest:F2}~{highest:F2}m(가운데 땅 · 끝 {UnitModels.HoseOutletMeters:F1}m) · 지름 {UnitModels.HoseDiameterMeters:F2}m");
                paused = true;
                Vector3 frozen = hose.cells[hose.cells.Length / 2];
                yield return new WaitForSecondsRealtime(1f);
                var again = models.LastHoses.FirstOrDefault(h => h.from == supplier && h.to == ladder);
                check(again.cells != null && (again.cells[again.cells.Length / 2] - frozen).sqrMagnitude < 1e-8f, "⑦ 일시정지 1초 — 호스 그대로");
                paused = false;
            }
            IEnumerator AimHose(float zoom, float turn)
            {
                zoomVisibleCells = zoom;
                // 길 쪽(건물 반대쪽)에서 건물을 보며 두 차와 호스를 담는다 — 차 뒤에 초고층이 있어 반대로 보면 건물에 가린다.
                Vector2 mid = (supplier.Position + ladder.Position) * .5f;
                RectInt part = tower.NearestPart(mid);
                Vector2 wall = new(Mathf.Clamp(mid.x, part.xMin, part.xMax), Mathf.Clamp(mid.y, part.yMin, part.yMax));
                Vector2 toTower = wall - mid;
                if (toTower.sqrMagnitude < 1e-4f) toTower = tower.Center - mid;
                cameraYaw = Mathf.Atan2(toTower.x, toTower.y) * Mathf.Rad2Deg + turn;
                MoveCamera(gridRenderer.transform.TransformPoint(new Vector3(mid.x * config.CellSizeMeters, 0f, mid.y * config.CellSizeMeters)) - cameraFocus);
                yield return new WaitForSecondsRealtime(1.2f);
            }
            yield return AimHose(6f, 0f);
            paused = true;
            yield return CaptureM3Frame("ladder-7-supply-1", check);
            paused = false;
            yield return AimHose(48f, 0f);   // 보통 플레이 확대(화면 세로 48칸)
            paused = true;
            yield return CaptureM3Frame("ladder-7-supply-2", check);
            paused = false;

            // ⑧ 돌아갈 불(2026-12-22) — 대주던 차의 물을 1,000L로 줄여 비우고, 채워서 같은 불로 돌아와 다시 대주는지.
            // 2026-12-23부터 빈 차는 기지보다 가까운 소화전이 있으면 그리로 간다 — 기지행 · 소화전행 둘 다 「비어서 떠남」이다.
            int tripsBefore = supplier.EmptyReturnTrips + supplier.HydrantTrips;
            supplier.SetStateForTest(1000f, supplier.Activity);
            timeScaleIndex = 3;
            bool left = false, back = false;
            float limit = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < limit && !back)
            {
                if (ladder.Supplier == null) ladder.RefillForTest();   // 사다리차가 비어 같이 떠나지 않게(이 검사는 대주는 차만 본다)
                left |= supplier.EmptyReturnTrips + supplier.HydrantTrips > tripsBefore;
                back = left && supplier.IsSupplyingWater;
                yield return null;
            }
            timeScaleIndex = 0;
            check(left && back && supplier.ReturnBuildingId < 0,
                $"⑧ 대주던 차 — 비어서 채우러 {left}(소화전 {supplier.HydrantTrips}회) · 채우고 돌아와 다시 대줌 {back} · 상태 「{TruckStatus(supplier).text}」 · 물 {supplier.Water:F0}L · 기억 {supplier.ReturnBuildingId}");
            yield return AimHose(6f, 0f);
            paused = true;
            yield return CaptureM3Frame("ladder-8-returned", check);
            paused = false;
            keep = false;

            // ⑤ 상점 사다리차 칸.
            OpenShop();
            equipmentTab = EquipmentTab.Ground;
            uiShopScroll = new Vector2(0f, 100000f);
            yield return new WaitForSecondsRealtime(.5f);
            yield return CaptureM3Frame("ladder-5-shop", check);
            CloseShop();
        }

        /// <summary>점(격자 좌표)이 그려진 건물 모양 안인가 — 큰 건물은 모델 하나(바닥 상자) 또는 돌출 다각형, 작은 건물은 모델 바닥 상자(뒷집 포함).</summary>
        private bool InsideDrawnBuilding(Building b, Vector2 p)
        {
            CityLayout city = session.City;
            if (city == null || b.Id < 0 || b.Id >= city.Buildings.Count) return BuildingFires.DistanceTo(b, p) <= 1e-4f;
            Func<float, float, float> surface = gridRenderer.SurfaceHeightAtGrid;
            bool InModel(Render.MeshyModel model, Matrix4x4 local)
            {
                Vector3 q = local.inverse.MultiplyPoint3x4(new Vector3(p.x * config.CellSizeMeters, 0f, p.y * config.CellSizeMeters));
                Vector3 c = model.sizeMeters;
                return Mathf.Abs(q.x) <= c.x * .5f && Mathf.Abs(q.z) <= c.z * .5f;
            }
            if (BuildingBoxes.IsBig(b, city))
            {
                if (BuildingBoxes.BigDecision(b, city, config, surface, out Render.MeshyModel single, out Matrix4x4 local, out _, out _) == BuildingBoxes.BigLook.SingleModel && single != null)
                    return InModel(single, local);
                var pieces = ExtrudeGeometry.Pieces(city.Buildings[b.Id], b, out _);
                if (pieces != null)
                    foreach (var (piece, _) in pieces)
                        if (InPolygon(piece, p)) return true;
                return false;
            }
            if (BuildingBoxes.TryStaticModelPlacement(b, city, config, surface, out Render.MeshyModel m, out Matrix4x4 l, out _) && InModel(m, l)) return true;
            return BuildingBoxes.TryBackModelPlacement(b, city, config, surface, out Render.MeshyModel back, out Matrix4x4 bl) && InModel(back, bl);

            static bool InPolygon(Vector2[] poly, Vector2 q)
            {
                bool inside = false;
                for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
                    if ((poly[i].y > q.y) != (poly[j].y > q.y) && q.x < (poly[j].x - poly[i].x) * (q.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x) inside = !inside;
                return inside;
            }
        }

        // ── 자체 검사 city-ladder-perf ─────────────────────────────────────

        private IEnumerator VerifyLadderPerf(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareLadderFleet(6, 2); }
            catch (Exception e) { check(false, "준비 실패: " + e.Message); yield break; }
            BuildingFires fires = session.Buildings;
            Building tower = NearestSuperTall();
            if (tower == null) { check(false, "지도에 초고층이 없다"); yield break; }
            Vector2 downtown = OsmBusiestDowntownSpot(out _);
            var picked = new List<Building>();
            foreach (Building b in fires.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, downtown) <= 26f).OrderBy(b => Vector2.Distance(b.Center, downtown)))
            {
                if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 7f)) continue;
                picked.Add(b);
                if (picked.Count == 7) break;
            }
            foreach (Building b in picked) { fires.IgniteForTest(b); fires.SetIntensityForTest(b, 60f); }
            fires.IgniteForTest(tower, 7);
            fires.SetIntensityForTest(tower, 60f);
            check(true, $"불 {picked.Count + 1}곳(초고층 1 · 지도 초고층 {fires.All.Count(b => b.Height == BuildingHeight.SuperTall)}채 — 둘째 초고층이 없어 1곳) · 도심 가장 붐비는 곳~초고층 {Vector2.Distance(downtown, tower.Center) * 20f:F0}m");
            bool keepBurning = true;
            IEnumerator KeepAlive()
            {
                while (keepBurning)
                {
                    foreach (Building b in picked) { if (!b.IsBurning && b.CanIgnite) fires.IgniteForTest(b); fires.SetIntensityForTest(b, 60f); }
                    if (!tower.IsBurning && tower.State == BuildingState.Intact) fires.IgniteForTest(tower, 7);
                    fires.SetIntensityForTest(tower, 60f);
                    yield return new WaitForSecondsRealtime(.3f);
                }
            }
            StartCoroutine(KeepAlive());
            var trucks = unitManager.Trucks.Take(6).ToList();
            for (int i = 0; i < trucks.Count && i < picked.Count; i++)
            {
                unitManager.SelectOnly(trucks[i]);
                unitManager.CommandAt(grid, picked[i].Footprint.position, useRoads: true);
            }
            foreach (LadderTruck l in unitManager.LadderTrucks)
            {
                unitManager.SelectOnly(l);
                unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);
            }
            unitManager.SelectOnly(null);
            paused = false;
            timeScaleIndex = 3;
            float deadline = Time.realtimeSinceStartup + 180f;
            while (Time.realtimeSinceStartup < deadline && (trucks.Count(t => t.Activity == TruckActivity.Suppressing) < 5 ||
                   unitManager.LadderTrucks.Count(l => l.Ladder != LadderState.Stowed) < 1)) yield return null;
            check(trucks.Count(t => t.Activity == TruckActivity.Suppressing) >= 5, $"소방차 {trucks.Count(t => t.Activity == TruckActivity.Suppressing)}/6대 분사 중 · " +
                  $"사다리차 {string.Join(" · ", unitManager.LadderTrucks.Select(l => l.StatusText))} · 건물 불 {fires.BurningCount}채");
            Vector2 centre = (picked.Aggregate(Vector2.zero, (s, b) => s + b.Center) + tower.Center) / (picked.Count + 1);
            zoomVisibleCells = 60f;
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(centre));
            using var capture = new PerfCapture(gridRenderer.Grass);
            timeScaleIndex = 0;
            yield return new WaitForSecondsRealtime(1.5f);
            yield return CaptureFrames(capture, "ladder@1x", 300);
            var one = Summarize(capture.Frames.Where(f => f.Tag == "ladder@1x").ToList(), "OSM 도심 불 8(초고층 1) + 소방차 6 + 사다리차 2 · 1배속", check);
            timeScaleIndex = 3;
            yield return new WaitForSecondsRealtime(1f);
            yield return CaptureFrames(capture, "ladder@8x", 300);
            var eight = Summarize(capture.Frames.Where(f => f.Tag == "ladder@8x").ToList(), "OSM 도심 불 8(초고층 1) + 소방차 6 + 사다리차 2 · 8배속", check);
            timeScaleIndex = 0;
            keepBurning = false;
            capture.WriteCsv(Path.Combine(SaveService.Directory, "ladder-perf.csv"));
            check(one.median > 0f && one.median <= 20f, $"1배속 중앙 {one.median:F1}ms ≤ 20ms");
            check(eight.p95 > 0f && eight.p95 <= 50f, $"8배속 P95 {eight.p95:F1}ms ≤ 50ms");
            yield return CaptureM3Frame("ladder-6-perf-scene", check);
        }
    }
}
