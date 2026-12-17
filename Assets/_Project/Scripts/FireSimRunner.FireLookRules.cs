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
        /// B3 규칙 검사(2026-12-17) — <c>-m1selftest city-firelook-rules</c>.
        /// ① 세기 구간 ↔ 효과 단계 · 불꽃 수 ③ 그을음이 탄 시간에 따라 짙어지고 임포스터에도 붙는다 ⑧ 장비 가까이 연기가 옅어진다(대조: 장비 없음) ⑩ 시뮬 결과 그대로(효과 켬 · 끔 같은 판의 체크섬).
        /// </summary>
        private IEnumerator VerifyFireLookRules(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            FireLookSystem look = gridRenderer.FireLook;
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = false;
            timeScaleIndex = 0;
            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            Building house = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, hq) is >= 24f and <= 60f &&
                    city.Buildings[b.Id].Type is BuildingType.House2 or BuildingType.House or BuildingType.WoodenHouse)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).First();
            Vector2Int at = Vector2Int.FloorToInt(house.Center);

            // ① 세기 구간 → 단계
            var map = new[] { (.01f, 0), (.15f, 0), (.29f, 0), (.31f, 1), (.5f, 1), (.69f, 1), (.71f, 2), (1f, 2) };
            check(map.All(m => BuildingFireLook.StageOf(m.Item1) == m.Item2), "① 세기 1~30 = 초기 · 31~70 = 중기 · 71~100 = 최성기 단계로 나뉜다");
            check(BuildingFireLook.StageOf(.5f) != BuildingFireLook.StageOf(.2f) && BuildingFireLook.StageOf(.9f) != BuildingFireLook.StageOf(.5f), "① 대조 — 구간을 안 나누는 식(단계 1개)이면 ✘");
            fires.IgniteForTest(house);
            var flames = new int[3];
            var smoke = new int[3];
            var stages = new int[3];
            float[] levels = { 18f, 50f, 92f };
            for (int s = 0; s < 3; s++)
            {
                fires.SetIntensityForTest(house, levels[s]);
                zoomVisibleCells = 8f;
                CenterCameraOn(at);
                yield return new WaitForSecondsRealtime(3f);
                flames[s] = look.Particles.CountOf(FireParticleKind.Flame);
                smoke[s] = look.Particles.CountOf(FireParticleKind.Smoke);
                stages[s] = look.Buildings.States.TryGetValue(house.Id, out var st) ? st.Stage : -1;
            }
            check(stages[0] == 0 && stages[1] == 1 && stages[2] == 2, $"① 그려진 단계 {stages[0]} · {stages[1]} · {stages[2]} (0 · 1 · 2여야)");
            check(flames[0] > 0 && flames[0] < flames[1] && flames[1] < flames[2], $"① 불꽃 입자가 단계마다 는다 — 초기 {flames[0]} · 중기 {flames[1]} · 최성기 {flames[2]}");
            check(smoke[0] < smoke[1] && smoke[1] < smoke[2], $"① 연기 입자가 단계마다 는다 — {smoke[0]} · {smoke[1]} · {smoke[2]}");

            // ③ 그을음 — 탄 시간에 따라
            float soot0 = look.Buildings.SootOf(house.Id);
            paused = true;   // 시뮬은 아래 틱 루프만 돌린다(표시 시계는 계속 간다 — 그을음 비율은 표시 시계로 번진다)
            for (int block = 0; block < 6; block++)
            {
                for (int k = 0; k < 75; k++) { fires.SetIntensityForTest(house, 55f); TickOnce(config.TickInterval); }
                yield return null;
            }
            paused = false;
            yield return new WaitForSecondsRealtime(2.5f);
            paused = true;
            float soot1 = look.Buildings.SootOf(house.Id);
            for (int block = 0; block < 10; block++)
            {
                for (int k = 0; k < 90; k++) { fires.SetIntensityForTest(house, 55f); TickOnce(config.TickInterval); }
                yield return null;
            }
            paused = false;
            yield return new WaitForSecondsRealtime(3f);
            float soot2 = look.Buildings.SootOf(house.Id);
            check(soot1 > soot0 + .05f && soot1 < .95f && soot2 > soot1 && soot2 >= .9f, $"③ 그을음이 탄 시간에 따라 서서히 짙어진다 — 처음 {soot0:F2} → 450틱(18게임분) 뒤 {soot1:F2} → 1,350틱(54게임분) 뒤 {soot2:F2}");
            zoomVisibleCells = 8f;
            CenterCameraOn(at);
            yield return new WaitForSecondsRealtime(.4f);
            check(gridRenderer.BuildingBoxRenderer.SootedDrawn.Sum() > 0, $"③ 그을음이 그려진다 — 원본 {gridRenderer.BuildingBoxRenderer.SootedDrawn[0]} · 임포스터 {gridRenderer.BuildingBoxRenderer.SootedDrawn[1]} · 상자 {gridRenderer.BuildingBoxRenderer.SootedDrawn[2]}");
            int impostorSooted = 0;
            foreach (float far in new[] { 50f, 70f, 90f, 120f })
            {
                zoomVisibleCells = far;
                CenterCameraOn(at);
                yield return new WaitForSecondsRealtime(.5f);
                impostorSooted = Mathf.Max(impostorSooted, gridRenderer.BuildingBoxRenderer.SootedDrawn[1] + gridRenderer.BuildingBoxRenderer.SootedDrawn[2]);
            }
            check(impostorSooted > 0, $"③ 멀어져 임포스터 · 상자로 바뀐 건물에도 그을음이 붙어 그려진다(그을음 건물 {impostorSooted}채)");

            // ⑧ 장비 가까이 연기가 옅어진다
            fires.SetIntensityForTest(house, 90f);
            FireTruck truck = unitManager.Trucks.First(t => !t.Lost);
            unitManager.SelectOnly(truck);
            zoomVisibleCells = 14f;
            CenterCameraOn(at);
            Vector2 stand = house.Center + new Vector2(0f, -5f);
            truck.TeleportForTest(stand);
            truck.SetAnchorForTest(stand);
            yield return new WaitForSecondsRealtime(1.2f);
            var frame = look.Frame;
            Vector3 truckWorld = frame.GridToWorld(truck.Position);
            Vector3 smokeNearTruck = truckWorld + Vector3.up * 6f;
            float near = frame.EquipmentFade(smokeNearTruck, 6f);
            float farAway = frame.EquipmentFade(truckWorld + new Vector3(400f, 40f, 0f), 6f);
            check(frame.Equipment.Count > 0, $"⑧ 장비 위치가 연기 계산에 들어간다(장비 {frame.Equipment.Count})");
            check(near < .6f && farAway > .99f, $"⑧ 장비 바로 위 연기는 옅어지고(투명도 ×{near:F2}) 멀리는 그대로(×{farAway:F2})");
            var saved = new List<Vector3>(frame.Equipment);
            frame.Equipment.Clear();
            float noEquipment = frame.EquipmentFade(smokeNearTruck, 6f);
            frame.Equipment.AddRange(saved);
            check(noEquipment > .99f, $"⑧ 대조 — 장비가 없으면 옅어지지 않는다(×{noEquipment:F2})");
            fires.SetIntensityForTest(house, 0f);
        }

        /// <summary>
        /// ⑤ 무너짐 — 아무것도 안 타는 새 게임에서 집 하나를 세기 100으로 태워 무너뜨리고 먼지 구름 · 잔해를 찍는다(깨끗한 화면).
        /// </summary>
        private IEnumerator VerifyFireLookCollapse(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            BuildingFires fires = session.Buildings;
            CityLayout city = session.City;
            FireLookSystem look = gridRenderer.FireLook;
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = false;
            timeScaleIndex = 0;
            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            Building house = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, hq) is >= 26f and <= 60f &&
                    city.Buildings[b.Id].Type is BuildingType.House2 or BuildingType.House or BuildingType.WoodenHouse)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).First();
            Vector2Int at = Vector2Int.FloorToInt(house.Center);
            fires.IgniteForTest(house);
            fires.SetIntensityForTest(house, 100f);
            zoomVisibleCells = 8f;
            CenterCameraOn(at);
            yield return new WaitForSecondsRealtime(1.5f);
            for (int i = 0; i < 700 && house.State != BuildingState.Collapsed; i++)
            {
                fires.SetIntensityForTest(house, 100f);
                for (int k = 0; k < 40; k++) TickOnce(config.TickInterval);
                yield return null;
            }
            check(house.State == BuildingState.Collapsed, "건물이 무너졌다");
            yield return new WaitForSecondsRealtime(.4f);
            yield return CaptureM3Frame("collapse-1-dust-start", check);
            int dust = look.Particles.CountOf(FireParticleKind.Dust);
            check(dust > 0, $"⑤ 무너질 때 먼지 구름이 생긴다 — 먼지 입자 {dust}");
            yield return new WaitForSecondsRealtime(2.5f);
            yield return CaptureM3Frame("collapse-2-dust-cloud", check);
            yield return new WaitForSecondsRealtime(6f);
            yield return CaptureM3Frame("collapse-3-rubble-smoke", check);
            int rubbleSmoke = look.Particles.CountOf(FireParticleKind.Smoke);
            check(rubbleSmoke > 0, $"⑤ 무너진 뒤 잔해에서 연기가 한동안 오른다 — 연기 입자 {rubbleSmoke}");
            check(look.Particles.CountOf(FireParticleKind.Dust) == 0, $"⑤ 먼지 구름은 몇 초 뒤 걷힌다(먼지 {look.Particles.CountOf(FireParticleKind.Dust)})");
            yield return CaptureM3Frame("collapse-4-rubble-after", check);
        }

        private string SimChecksum()
        {
            long hash = 17;
            foreach (Building b in session.Buildings.All) hash = hash * 31 + (int)(b.Intensity * 100f) + (int)b.State * 7 + b.Id;
            hash = hash * 31 + grid.BurningCount * 1009 + grid.BurntCount * 31 + grid.AffectedCount;
            foreach (FireTruck t in unitManager.Trucks) hash = hash * 31 + (int)(t.Position.x * 100f) + (int)(t.Position.y * 100f) + (int)(t.Water * 10f);
            return $"{hash:X} 타는칸 {grid.BurningCount} 탄칸 {grid.BurntCount} 타는건물 {session.Buildings.BurningCount}";
        }

        /// <summary>
        /// ⑩ 시뮬 결과 그대로 — (가) 같은 판을 새 불 효과 켬 · 끔 · 켬 · 켬+틱 하나로 돌려 체크섬을 댄다(효과는 시뮬을 읽기만 한다).
        /// (나) 그리는 동안(시뮬을 멈춘 채 프레임만) 체크섬이 안 변한다. 게임이 같은 시작에서도 매번 다르면 (가)는 못 쓰고 (나)만 본다.
        /// </summary>
        private IEnumerator VerifyFireLookSimIdentity(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            var sums = new string[4];
            bool[] on = { true, false, true, true };
            for (int pass = 0; pass < 4; pass++)
            {
                StartNewGame();
                session.NewGame(12345);   // 새 게임마다 발화 시드가 달라서 — 같은 시드로 다시 만든다(켬/끔 직접 비교용)
                SyncRenderAfterRebuild();
                SetSituationTipsDisabled(true);
                gridRenderer.FireLook.Enabled = on[pass];
                paused = true;   // 시뮬은 틱 루프만 돌린다(프레임 시간에 따라 틱 수가 달라지지 않게)
                try { PrepareFireLookAll(); session.Buildings.RandomFiresEnabled = false; }
                catch (Exception e) { check(false, "장면 준비 실패: " + e.Message); yield break; }
                paused = true;
                for (int block = 0; block < 20; block++)
                {
                    for (int k = 0; k < 60; k++) TickOnce(config.TickInterval);
                    yield return null;
                }
                if (pass == 3) TickOnce(config.TickInterval);   // 대조 — 한 틱만 더 돌려도 체크섬이 달라져야 한다
                sums[pass] = SimChecksum();
            }
            gridRenderer.FireLook.Enabled = true;
            if (sums[0] == sums[2])
                check(sums[0] == sums[1], $"⑩ 효과 켬/끔 시뮬 결과 같음 — 켬 {sums[0]} · 끔 {sums[1]} (같은 시작 두 번은 같다 = 결정론 확인)");
            else
                check(false, $"⑩ 같은 시작 두 번이 달라 켬/끔을 직접 못 댄다 — {sums[0]} · {sums[2]}");
            check(sums[0] != sums[3], $"⑩ 대조 — 틱 하나만 더 돌려도 체크섬이 달라진다(검사가 ✘를 낼 수 있다) — {sums[3]}");
            // (나) 그리는 동안 시뮬이 안 변한다 — 효과를 켠 채 프레임만 120번
            string before = SimChecksum();
            zoomVisibleCells = 20f;
            for (int i = 0; i < 120; i++) yield return null;
            check(SimChecksum() == before && gridRenderer.FireLook.ParticleCount > 0, $"⑩ 시뮬을 멈추고 효과만 120프레임 그려도 체크섬이 그대로다(입자 {gridRenderer.FireLook.ParticleCount})");
        }
    }
}
