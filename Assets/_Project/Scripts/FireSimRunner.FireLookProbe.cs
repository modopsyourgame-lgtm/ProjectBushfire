using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>
        /// B3 불 · 연기 · 물 효과 화면 검사 · 캡처(2026-12-17) — <c>-m1selftest fire-look</c>(1920×1080).
        /// 건물 불 단계(초기 · 중기 · 최성기) · 진화 중 · 꺼진 뒤 · 무너짐 · 물줄기 · 헬기 투하 · 산불 · 먼 연기 기둥 · 품질 단계를 찍고 숫자로 확인한다.
        /// </summary>
        private IEnumerator VerifyFireLook(Action<bool, string> check)
        {
            string tag = "";
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            check(fires != null && city != null && city.GeneratorVersion >= 2, $"새 게임 = 도시 생성기 v{city?.GeneratorVersion}");
            if (fires == null || city == null) yield break;
            FireLookSystem look = gridRenderer.FireLook;
            check(look.Enabled, "B3 불 효과가 켜져 있다");
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = false;
            timeScaleIndex = 0;
            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            bool Far(Building b) => Vector2.Distance(b.Center, hq) is >= 24f and <= 60f;

            IEnumerator Shot(string name, Vector2Int at, float zoom, float settle = 1.2f)
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(at);
                yield return new WaitForSecondsRealtime(settle);
                yield return CaptureM3Frame(name + tag, check);
            }

            // 찍을 건물 — 모델이 있는 주택(앞집 · 뒷집이 있는 1×2칸) · 도심 고층
            Building house = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Far(b) &&
                    city.Buildings[b.Id].Type is BuildingType.House2 or BuildingType.House or BuildingType.WoodenHouse && city.ZoneAt(b.Footprint.x, b.Footprint.y) == CityZone.Residential)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault();
            Building tower = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.High && Vector2.Distance(b.Center, hq) is >= 24f and <= 90f && Vector2.Distance(b.Center, house.Center) > 20f)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault();
            check(house != null && tower != null, $"찍을 건물 — 주택 {house?.Id} · 고층 {tower?.Id}");
            if (house == null || tower == null) yield break;
            Vector2Int houseAt = Vector2Int.FloorToInt(house.Center), towerAt = Vector2Int.FloorToInt(tower.Center);

            // ── 건물 불 단계 ──
            fires.IgniteForTest(house);
            fires.SetIntensityForTest(house, 14f);
            yield return Shot("fire-1-initial", houseAt, 8f, 2.5f);
            fires.SetIntensityForTest(house, 50f);
            yield return new WaitForSecondsRealtime(2.5f);
            yield return Shot("fire-2-mid", houseAt, 8f, 1f);
            fires.SetIntensityForTest(house, 92f);
            yield return new WaitForSecondsRealtime(2.5f);
            yield return Shot("fire-3-peak", houseAt, 8f, 1f);
            yield return Shot("fire-3-peak-tactical", houseAt, 22f, 1f);
            yield return Shot("fire-3-peak-far", houseAt, 90f, 1f);
            var P = look.Particles;
            yield return Shot("fire-3-peak-again", houseAt, 8f, .6f);
            int flameBefore = P.CountOf(FireParticleKind.Flame);

            // ── 진화 중 · 물줄기 ──
            FireTruck truck = unitManager.Trucks.First(t => !t.Lost);
            unitManager.SelectOnly(truck);
            var stands = unitManager.AssignBuildingStands(grid, house);
            if (stands.TryGetValue(truck, out var standInfo))
            {
                OrderGroundPoint(standInfo.stand, useRoads: true);
                for (int i = 0; i < 900 && truck.IsStored; i++) TickOnce(config.TickInterval);
                Vector2 standPos = (Vector2)standInfo.stand + Vector2.one * .5f;
                truck.TeleportForTest(standPos);
                truck.SetAnchorForTest(standPos);
                truck.OrderToBuilding(house, standInfo.stand, new List<Vector2Int> { standInfo.stand }, false);
            }
            int sprayTicks = 0, steamSeen = 0, streamSeen = 0;
            for (int i = 0; i < 90; i++)
            {
                TickOnce(config.TickInterval);
                if (truck.WaterFlowThisTick) sprayTicks++;
            }
            fires.SetIntensityForTest(house, 70f);
            yield return Shot("water-stream-close", Vector2Int.FloorToInt(truck.Position * .5f + house.Center * .5f), 10f, 1.2f);
            streamSeen = P.CountOf(FireParticleKind.WaterStream) + P.CountOf(FireParticleKind.Droplet);
            steamSeen = P.CountOf(FireParticleKind.Steam);
            check(sprayTicks > 0 && streamSeen > 0, $"④ 소방차가 물을 쏘면 물줄기가 그려진다 — 살수 틱 {sprayTicks} · 물줄기·물방울 입자 {streamSeen}");
            check(steamSeen > 0, $"④ 물이 불에 닿으면 흰 수증기가 생긴다 — 수증기 입자 {steamSeen}");
            yield return Shot("fire-4-extinguishing", houseAt, 8f, 1.2f);
            int flameWet = P.CountOf(FireParticleKind.Flame);
            check(flameWet < flameBefore, $"④ 물을 맞으면 불꽃이 줄어든다 — 불꽃 입자 {flameBefore} → {flameWet}");

            // ── 꺼진 뒤 ──
            fires.SetIntensityForTest(house, 0f);
            for (int i = 0; i < 10; i++) TickOnce(config.TickInterval);
            yield return Shot("fire-5-after-out", houseAt, 8f, 2f);
            check(P.CountOf(FireParticleKind.Flame) == 0 || P.CountOf(FireParticleKind.Flame) < flameWet, $"꺼진 뒤 불꽃이 사라진다 — {P.CountOf(FireParticleKind.Flame)}");

            // ── 고층 · 품질 단계별 ──
            fires.IgniteForTest(tower);
            fires.SetIntensityForTest(tower, 90f);
            yield return new WaitForSecondsRealtime(3f);
            yield return Shot("fire-tower-peak", towerAt, 30f, 1f);
            int savedQuality = UserSettings.Current.graphicsQuality;
            var counts = new int[3];
            var lightCounts = new int[3];
            string[] names = { "low", "normal", "high" };
            for (int q = 0; q <= 2; q++)
            {
                UserSettings.Current.graphicsQuality = q;
                yield return new WaitForSecondsRealtime(.6f);
                yield return Shot("fire-quality-" + names[q], towerAt, 30f, .6f);
                counts[q] = look.ParticleCount;
                lightCounts[q] = look.LightsOn;
            }
            UserSettings.Current.graphicsQuality = savedQuality;
            yield return new WaitForSecondsRealtime(.4f);
            P = look.Particles;
            check(counts[0] < counts[1] && counts[1] < counts[2] && lightCounts[0] <= lightCounts[1] && lightCounts[1] <= lightCounts[2],
                $"⑦ 품질 단계별 입자 낮음 {counts[0]} · 보통 {counts[1]} · 높음 {counts[2]} / 광원 {lightCounts[0]} · {lightCounts[1]} · {lightCounts[2]}");

            // ── 일시정지 — 그려진 입자가 그대로 멈춘다 ──
            paused = true;
            yield return new WaitForSecondsRealtime(.5f);
            float sig(FireLookParticles pp) { float t = 0f; for (int i = 0; i < pp.Count; i += 7) { pp.Snapshot(i, out _, out Vector3 c, out float r, out float a); t += c.x * .31f + c.y * .17f + c.z * .13f + r + a; } return t; }
            float s1 = sig(look.Particles);
            yield return new WaitForSecondsRealtime(.7f);
            float s2 = sig(look.Particles);
            check(Mathf.Abs(s1 - s2) < .01f && look.ParticleCount > 0, $"⑥ 일시정지 중 모든 불 · 연기 입자가 멈춘다 — 서명 {s1:F3} → {s2:F3}");
            paused = false;

            // ── 헬기 투하 ──
            fires.SetIntensityForTest(tower, 0f);
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(300000f);
            session.TryBuyAirStation(FireStation.FirstAirStation, out _);
            BuyItem(shopCatalog.Find(UpgradeKind.LightHeli));
            TickOnce(config.TickInterval);
            Aircraft heli = unitManager.Aircraft.FirstOrDefault(a => !a.Lost);
            check(heli != null, "헬기를 샀다");
            Building drop = house;
            fires.IgniteForTest(drop);
            fires.SetIntensityForTest(drop, 85f);
            if (heli != null)
            {
                heli.OrderDrop(Vector2Int.FloorToInt(drop.Center));
                int serial = heli.DropSerial;
                for (int i = 0; i < 6000 && heli.DropSerial == serial; i++) TickOnce(config.TickInterval);
                check(heli.DropSerial != serial, "헬기가 투하했다");
                yield return new WaitForSecondsRealtime(.9f);
                yield return Shot("heli-drop", Vector2Int.FloorToInt(heli.LastDropPoint), 14f, .1f);
                check(P.CountOf(FireParticleKind.Droplet) + P.CountOf(FireParticleKind.Steam) > 0, "⑦ 투하하면 물 커튼 · 물보라 · 수증기가 그려진다");
                yield return Shot("heli-drop-wide", Vector2Int.FloorToInt(heli.LastDropPoint), 40f, .6f);
            }
            fires.SetIntensityForTest(drop, 0f);

            // ── 무너짐 ──
            Building other = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Far(b) && b.Id != house.Id &&
                    Vector2.Distance(b.Center, house.Center) > 14f && b.State != BuildingState.Collapsed)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).First();
            fires.IgniteForTest(other);
            fires.SetIntensityForTest(other, 100f);
            for (int i = 0; i < 700 && other.State != BuildingState.Collapsed; i++)
            {
                fires.SetIntensityForTest(other, 100f);
                for (int k = 0; k < 40; k++) TickOnce(config.TickInterval);
                yield return null;
            }
            check(other.State == BuildingState.Collapsed, "건물이 무너졌다");
            Vector2Int otherAt = Vector2Int.FloorToInt(other.Center);
            yield return Shot("fire-6-collapse-dust", otherAt, 8f, .5f);
            int dust = P.CountOf(FireParticleKind.Dust);
            check(dust > 0, $"⑤ 무너질 때 먼지 구름이 생긴다 — 먼지 입자 {dust}");
            yield return Shot("fire-6-rubble", otherAt, 8f, 6f);

            // ── 산불 ──
            {
                int forestCx = 0, forestCy = 0; int guard = 0;
                Vector2Int pick = default;
                for (int ring = 40; ring < 90 && guard == 0; ring += 4)
                    for (int a = 0; a < 360; a += 15)
                    {
                        int x = grid.Width / 2 + Mathf.RoundToInt(Mathf.Cos(a * Mathf.Deg2Rad) * ring), y = grid.Height / 2 + Mathf.RoundToInt(Mathf.Sin(a * Mathf.Deg2Rad) * ring);
                        if (grid.InBounds(x, y) && grid.GetCell(x, y).fuel != null && grid.GetCell(x, y).fuel.Flammable && grid.GetCell(x, y).fuel.FuelAmount >= 15f && !city.InCity(x, y)) { pick = new Vector2Int(x, y); guard = 1; break; }
                    }
                forestCx = pick.x; forestCy = pick.y;
                if (guard == 1)
                {
                    for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) grid.TryIgnite(forestCx + dx, forestCy + dy);
                    for (int i = 0; i < 1800; i++) TickOnce(config.TickInterval);
                    yield return Shot("wildfire-front", pick, 45f, 1.2f);
                    yield return Shot("wildfire-near", pick, 16f, .6f);
                    yield return Shot("wildfire-far-smoke", pick, 160f, .6f);
                    check(P.CountOf(FireParticleKind.Flame) > 0 && P.CountOf(FireParticleKind.Smoke) > 0, $"산불 불꽃 {P.CountOf(FireParticleKind.Flame)} · 연기 {P.CountOf(FireParticleKind.Smoke)} 입자");
                }
                else check(false, "산불을 놓을 숲을 못 찾았다");
            }
            check(true, $"[불 효과] 입자 {look.ParticleCount}/{look.Tier.Particles} · 광원 {look.LightsOn}");
        }

        /// <summary>frames 프레임의 프레임 시간(ms) — 중앙값 · 95번째 백분위 · 최대.</summary>
        private IEnumerator MeasureFrameStats(int frames, Action<(float mean, float p95, float max)> result)
        {
            int vsync = QualitySettings.vSyncCount, target = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            yield return null;
            var samples = new List<float>(frames);
            for (int i = 0; i < frames; i++)
            {
                yield return null;
                samples.Add(Time.unscaledDeltaTime * 1000f);
            }
            samples.Sort();
            result((samples[samples.Count / 2], samples[Mathf.Min(samples.Count - 1, Mathf.CeilToInt(samples.Count * .95f) - 1)], samples[samples.Count - 1]));
            QualitySettings.vSyncCount = vsync;
            Application.targetFrameRate = target;
        }

        /// <summary>
        /// B3 성능(2026-12-17) — 1920×1080 · 그래픽 품질 낮음/보통/높음 · 건물 불 다섯 + 큰 산불 하나. 1배속과 8배속 프레임 시간(평균 · P95 · 최대)을 잰다.
        /// 목표(보통): 1배속 ≤ 20ms · 8배속 ≤ 50ms.
        /// </summary>
        private IEnumerator VerifyFireLookPerf(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            BuildingFires fires = session.Buildings;
            CityLayout city = session.City;
            FireLookSystem look = gridRenderer.FireLook;
            // 기준선 — 불이 하나도 없는 같은 화면(도시 · 나무 · 길만의 비용)
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = false;
            timeScaleIndex = 0;
            zoomVisibleCells = 30f;
            CenterCameraOn(Vector2Int.FloorToInt(city.Center));
            yield return new WaitForSecondsRealtime(1f);
            (float mean, float p95, float max) baseline = default;
            yield return MeasureFrameStats(240, r => baseline = r);
            check(true, $"[성능] 기준선 — 불 없음 · 도시 30칸: 중앙 {baseline.mean:F1}ms · P95 {baseline.p95:F1}ms · 최대 {baseline.max:F1}ms");
            try { PrepareFireLookAll(); }
            catch (Exception e) { check(false, "장면 준비 실패: " + e.Message); yield break; }
            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            Building tower = fires.All.Where(b => b.IsBurning && b.Height == BuildingHeight.High).First();
            foreach (Building extra in fires.All.Where(b => b.CanIgnite && !b.IsBurning && b.Height == BuildingHeight.Low &&
                         Vector2.Distance(b.Center, tower.Center) is > 6f and < 22f).Take(2))
                fires.IgniteForTest(extra);
            foreach (Building b in fires.All.Where(b => b.IsBurning)) fires.SetIntensityForTest(b, 85f);
            var keep = fires.All.Where(b => b.IsBurning).ToList();
            bool keepBurning = true;
            IEnumerator KeepAlive() { while (keepBurning) { foreach (Building b in keep) { if (!b.IsBurning && b.CanIgnite) fires.IgniteForTest(b); fires.SetIntensityForTest(b, 85f); } yield return new WaitForSecondsRealtime(.2f); } }
            StartCoroutine(KeepAlive());
            // 대조 — 새 불 효과를 끈 옛 그림(같은 불 · 같은 화면)
            look.Enabled = false;
            timeScaleIndex = 0;
            zoomVisibleCells = 30f;
            CenterCameraOn(Vector2Int.FloorToInt(tower.Center));
            yield return new WaitForSecondsRealtime(1f);
            (float mean, float p95, float max) oldLook = default;
            yield return MeasureFrameStats(240, r => oldLook = r);
            check(true, $"[성능] 대조 — 옛 불 그림(새 효과 끔) · 건물 불 5 + 산불 · 30칸: 중앙 {oldLook.mean:F1}ms · P95 {oldLook.p95:F1}ms · 최대 {oldLook.max:F1}ms");
            look.Enabled = true;
            // 비용 분해 — 보통 품질 같은 화면에서 입자 쌓기 · 그리기 · 광원을 하나씩 끈다
            UserSettings.Current.graphicsQuality = 1;
            foreach (var (mode, label) in new[] { (2, "쌓기·그리기 둘 다 끔"), (1, "그리기만 끔(쌓기 켬)"), (3, "광원만 끔"), (4, "연기 · 수증기 · 먼지만 끔"), (5, "불꽃 · 불씨만 끔"), (0, "전부 켬") })
            {
                FireLookSystem.DebugCostMode = mode;
                yield return new WaitForSecondsRealtime(.6f);
                (float mean, float p95, float max) c = default;
                yield return MeasureFrameStats(240, r => c = r);
                check(true, $"[성능] 비용 분해 — {label}: 중앙 {c.mean:F1}ms · P95 {c.p95:F1}ms");
            }
            FireLookSystem.DebugCostMode = 0;
            check(fires.All.Count(b => b.IsBurning) >= 5, $"건물 불 {fires.All.Count(b => b.IsBurning)}곳 + 산불(타는 칸 {grid.BurningCount})");
            paused = false;
            string[] names = { "낮음", "보통", "높음" };
            int[] counts = new int[3], lightsOn = new int[3];
            float normal1 = 0f, normal8 = 0f;
            foreach (int q in new[] { 1, 0, 2 })
            {
                UserSettings.Current.graphicsQuality = q;
                yield return new WaitForSecondsRealtime(.8f);
                foreach (float scale in new[] { 1f, 8f })
                {
                    timeScaleIndex = scale > 1f ? 3 : 0;
                    zoomVisibleCells = 30f;
                    CenterCameraOn(Vector2Int.FloorToInt(tower.Center));
                    yield return new WaitForSecondsRealtime(.5f);
                    (float mean, float p95, float max) stat = default;
                    yield return MeasureFrameStats(240, r => stat = r);
                    check(true, $"[성능] 품질 {names[q]} · {(int)scale}배속 · 건물 불 5 + 산불 · 도시 30칸: 중앙 {stat.mean:F1}ms · P95 {stat.p95:F1}ms · 최대 {stat.max:F1}ms · 입자 {look.ParticleCount} · 광원 {look.LightsOn}");
                    if (scale == 1f) { counts[q] = look.ParticleCount; lightsOn[q] = look.LightsOn; }
                    if (q == 1 && scale == 1f) normal1 = stat.mean;
                    if (q == 1 && scale > 1f) normal8 = stat.p95;
                }
                // 산불 · 먼 화면
                zoomVisibleCells = 90f;
                CenterCameraOn(Vector2Int.FloorToInt(city.Center));
                yield return new WaitForSecondsRealtime(.5f);
                (float mean, float p95, float max) far = default;
                timeScaleIndex = 0;
                yield return MeasureFrameStats(200, r => far = r);
                check(true, $"[성능] 품질 {names[q]} · 1배속 · 도시 전체 90칸: 중앙 {far.mean:F1}ms · P95 {far.p95:F1}ms · 최대 {far.max:F1}ms · 입자 {look.ParticleCount}");
            }
            keepBurning = false;
            UserSettings.Current.graphicsQuality = 1;
            check(normal1 > 0f && normal1 <= 20f, $"⑥ 보통 · 1배속 · 건물 불 5 + 큰 산불 중앙 {normal1:F1}ms ≤ 20ms");
            check(normal8 > 0f && normal8 <= 50f, $"⑥ 보통 · 8배속 P95 {normal8:F1}ms ≤ 50ms");
            check(counts[0] < counts[1] && counts[1] <= counts[2], $"입자 상한 낮음 {counts[0]} · 보통 {counts[1]} · 높음 {counts[2]} / 광원 {lightsOn[0]} · {lightsOn[1]} · {lightsOn[2]}");
        }
    }
}
