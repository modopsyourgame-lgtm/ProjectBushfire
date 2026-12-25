using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static partial class CityFireProbes
    {
        /// <summary>항공기 명령 규칙(2026-12-25) — 고층 거절 · 헬기 여러 대 · 다음 불로 자동 이동 · 5초 뒤 복귀 · 사람 명령 먼저 · 산불 판이 바뀌어도 이어 가기.</summary>
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Aircraft Orders")]
        public static void RunAircraftOrders() => Run("항공기 명령", CheckAircraftOrders);

        private static bool CheckAircraftOrders(StringBuilder report)
        {
            using var h = new AircraftHarness();
            foreach (AircraftKind kind in SoldAircraft) h.Buy(kind);
            float cell = h.Config.CellSizeMeters, dt = h.Config.TickInterval, real = dt / h.Config.PlaybackRate;
            Aircraft Craft(AircraftKind kind) => h.Units.Aircraft.First(a => a.Kind == kind);
            void Until(System.Func<bool> done, int ticks) { for (int i = 0; i < ticks && !done(); i++) h.Tick(false); }
            bool ok = true;

            // 낮은 건물 가운데 둘레 340m에 다른 불이 없는 것 · 200m 안의 짝
            var low = h.Fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low).ToList();
            Building first = low.Where(b => Vector2.Distance(b.Center, h.City.Center) < 40f).Skip(30).First();
            Building near = low.First(b => b != first && BuildingFires.DistanceTo(b, first.Center) * cell is > 150f and < 260f);
            Building far = low.First(b => BuildingFires.DistanceTo(b, first.Center) * cell > 700f && BuildingFires.DistanceTo(b, near.Center) * cell > 700f);
            Building tower = h.Fires.All.Where(b => b.CanIgnite && b.HighRise).OrderBy(b => Vector2.Distance(b.Center, first.Center)).First();
            Aircraft light = Craft(AircraftKind.LightHeli), medium = Craft(AircraftKind.MediumHeli);

            // ① 고층 거절
            h.Fires.IgniteForTest(tower, 6);
            foreach (Aircraft heli in new[] { light, medium })
            {
                h.Units.SelectOnly(heli);
                string said = h.Units.CommandAt(h.Grid, tower.Footprint.position, true);
                h.Tick(false);
                ok &= Expect(report, said == null && h.Units.AirRefusal == UnitManager.HighRiseAirRefusal && heli.AtBase && heli.Activity == AircraftActivity.Idle, $"{heli.Name} — 고층 불에는 안 가고 안내 「{h.Units.AirRefusal}」");
            }
            foreach (AircraftKind kind in new[] { AircraftKind.Lat, AircraftKind.Scooper })
            {
                Aircraft plane = Craft(kind);
                h.Units.SelectOnly(plane);
                Vector2Int c = Vector2Int.FloorToInt(tower.Center);
                string said = h.Units.CommandAerialLine(h.Grid, new List<Vector2Int> { c, c + Vector2Int.right }, out string refusal);
                ok &= Expect(report, said == null && refusal == UnitManager.HighRiseAirRefusal && plane.Activity == AircraftActivity.Idle, $"{plane.Name} — 고층 불만 지나는 선은 거절");
            }
            FireTruck truck = h.Units.Trucks[0];
            h.Units.SelectInBox(u => u == truck || u == light);
            string both = h.Units.CommandAt(h.Grid, tower.Footprint.position, true);
            ok &= Expect(report, both != null && both.Contains(truck.Name) && !both.Contains(light.Name) && light.AtBase && light.Activity == AircraftActivity.Idle && h.Units.AirRefusal != null, $"소방차와 같이 고르면 소방차만 간다(「{both}」 · 안내 {h.Units.AirRefusal != null} · 헬기 {light.Activity})");
            h.Fires.SetIntensityForTest(tower, 0f);
            // 고층이 아닌 불 · 불 없는 땅의 선(미리 적시기)은 그대로
            h.Units.SelectOnly(Craft(AircraftKind.Lat));
            ok &= Expect(report, h.Units.CommandAerialLine(h.Grid, new List<Vector2Int> { new(20, 20), new(21, 20) }, out string none) != null && none == null, "불 없는 숲에 긋는 선은 받는다");
            Craft(AircraftKind.Lat).OrderEmergencyRetreat(h.Grid, h.Config);

            // 사람이 돌려보낸 헬기도 재정비 없이 바로(2026-12-25)
            h.Units.SelectOnly(light);
            h.Units.CommandAt(h.Grid, new Vector2Int(40, 40), true);
            for (int i = 0; i < 5; i++) h.Tick(false);
            light.OrderEmergencyRetreat(h.Grid, h.Config);
            bool reloaded = false;
            Until(() => { reloaded |= light.Activity == AircraftActivity.Loading; return light.AtBase && light.Activity == AircraftActivity.Idle; }, 600);
            ok &= Expect(report, light.AtBase && light.Activity == AircraftActivity.Idle && !reloaded, "사람이 돌려보낸 헬기도 재정비 없이 바로 대기");

            // ② 헬기 둘 → 한 건물: 둘 다 물이 닿는다
            h.Fires.IgniteForTest(first);
            h.Units.SelectInBox(u => u == light || u == medium);
            h.Units.CommandAt(h.Grid, first.Footprint.position, true);
            ok &= Expect(report, h.Units.AirRefusal == null, "낮은 건물 불에는 안내 없이 간다");
            int a0 = light.DropSerial, b0 = medium.DropSerial;
            for (int i = 0; i < 400 && (light.DropSerial == a0 || medium.DropSerial == b0); i++) { h.Fires.SetIntensityForTest(first, 95f); h.Tick(false); }
            float reach = h.Config.AerialDropRadiusCells;
            ok &= Expect(report, light.DropSerial > a0 && medium.DropSerial > b0 && BuildingFires.DistanceTo(first, light.LastDropPoint) <= reach && BuildingFires.DistanceTo(first, medium.LastDropPoint) <= reach,
                $"헬기 두 대를 한 건물에 보내면 둘 다 붓는다(투하 자리 사이 {Vector2.Distance(light.LastDropPoint, medium.LastDropPoint) * cell:F0}m)");
            medium.OrderEmergencyRetreat(h.Grid, h.Config);

            // ③ 불이 꺼지면 300m 안의 다음 건물 불로
            h.Fires.IgniteForTest(near);
            h.Fires.IgniteForTest(far);
            h.Fires.SetIntensityForTest(first, 0f);
            h.Tick(false);
            ok &= Expect(report, light.TargetBuildingId == near.Id, $"맡은 불이 꺼지자 {BuildingFires.DistanceTo(near, first.Center) * cell:F0}m 옆 건물 불로 스스로 옮긴다(700m 밖 불은 안 간다)");
            int before = light.DropSerial;
            Until(() => { h.Fires.SetIntensityForTest(near, 95f); return light.DropSerial > before; }, 600);
            ok &= Expect(report, light.DropSerial > before && BuildingFires.DistanceTo(near, light.LastDropPoint) <= reach, "옮겨 간 불에 물을 붓는다");

            // ④ 고층 불은 스스로도 안 간다 · 없으면 5초 뒤 헬기장
            Building nearTower = h.Fires.All.Where(b => b.CanIgnite && b.HighRise).OrderBy(b => BuildingFires.DistanceTo(b, near.Center)).First();
            h.Fires.IgniteForTest(nearTower, 6);
            Until(() => light.Activity != AircraftActivity.Scooping, 600);
            h.Fires.SetIntensityForTest(near, 0f);
            h.Tick(false);
            ok &= Expect(report, light.IsAwaitingNextFire && light.Activity == AircraftActivity.Idle && !light.AtBase, $"다음 불이 없으면 떠서 기다린다(고층 불 {BuildingFires.DistanceTo(nearTower, near.Center) * cell:F0}m는 안 맡는다) 「{light.StatusText}」");
            float waited = 0f;
            for (int i = 0; i < 400 && light.IsAwaitingNextFire; i++) { h.Tick(false); waited += real; }
            ok &= Expect(report, Mathf.Abs(waited - 5f) < .5f && light.Activity == AircraftActivity.Returning, $"{waited:F1}초(1배속) 뒤 헬기장으로");
            Until(() => light.AtBase && light.Activity == AircraftActivity.Idle, 600);
            ok &= Expect(report, light.AtBase && light.Activity == AircraftActivity.Idle, $"자기 헬기장에 앉아 바로 명령을 받을 수 있다 「{light.StatusText}」");

            // ⑤ 기다리는 동안 새 불 · 사람 명령 먼저
            h.Fires.IgniteForTest(first);
            h.Units.SelectOnly(light);
            h.Units.CommandAt(h.Grid, first.Footprint.position, true);
            Until(() => light.DropSerial > before + 1, 600);
            h.Fires.SetIntensityForTest(first, 0f);
            h.Tick(false); h.Tick(false);
            h.Fires.IgniteForTest(near);
            h.Tick(false);
            ok &= Expect(report, light.TargetBuildingId == near.Id, "기다리는 사이 옆에 불이 나면 그리로");
            h.Units.CommandAt(h.Grid, far.Footprint.position, true);
            h.Tick(false);
            ok &= Expect(report, light.TargetBuildingId == far.Id, "사람이 다른 불을 찍으면 그 명령이 먼저");
            Vector2Int empty = new(Mathf.FloorToInt(far.Center.x), Mathf.FloorToInt(far.Center.y));
            h.Fires.SetIntensityForTest(far, 0f); h.Fires.SetIntensityForTest(near, 0f);
            Vector2Int ground = WildCell(h, new System.Random(11));
            h.Units.CommandAt(h.Grid, ground, true);
            Until(() => light.Activity == AircraftActivity.Idle, 600);
            for (int i = 0; i < 60; i++) h.Tick(false);
            ok &= Expect(report, light.Activity == AircraftActivity.Idle && Vector2.Distance(light.Position, ground + Vector2.one * .5f) < 1f, $"불 없는 땅에 보내면 그 자리에 떠서 기다린다 「{light.StatusText}」");

            // ⑥ 산불 — 맡고, 꺼지면 300m 안의 다른 산불로
            for (int k = 0; k < 3; k++) h.Grid.TryIgnite(ground.x + k, ground.y);
            h.Units.CommandAt(h.Grid, ground, true);
            before = light.DropSerial;
            Until(() => light.DropSerial > before, 200);
            ok &= Expect(report, light.DropSerial > before && Vector2.Distance(light.LastDropPoint, ground) <= reach + 1f, "산불 칸에 물을 붓는다");

            // ⑦ 산불 판이 바뀌어 편성을 다시 세워도 하던 일을 잇는다
            Aircraft scooper = Craft(AircraftKind.Scooper), lat = Craft(AircraftKind.Lat);
            h.Units.SelectOnly(scooper);
            h.Units.CommandAerialLine(h.Grid, Enumerable.Range(0, 20).Select(k => new Vector2Int(ground.x - 8 + k, ground.y + 2)).ToList(), out _);
            Until(() => scooper.IsSkimming, 2000);
            var was = h.Units.Aircraft.Select(a => (a.Kind, a.Activity, a.Position, a.Load, a.OrderTarget, a.HasOrderTarget)).ToList();
            typeof(GameSession).GetMethod("BuildUnits", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(h.Session, new object[] { (System.Action<Unit, Unit>)((_, _) => { }), false });
            var now = h.Units.Aircraft.Select(a => (a.Kind, a.Activity, a.Position, a.Load, a.OrderTarget, a.HasOrderTarget)).ToList();
            ok &= Expect(report, was.SequenceEqual(now) && !ReferenceEquals(scooper, Craft(AircraftKind.Scooper)), $"편성을 다시 세워도 네 기종의 자리 · 할 일 · 물이 그대로({string.Join(" · ", now.Select(n => $"{AirName(n.Kind)} {n.Activity}"))})");
            Aircraft again = Craft(AircraftKind.Scooper);
            int serial = again.DropSerial;
            Until(() => again.DropSerial > serial, 2000);
            ok &= Expect(report, again.DropSerial > serial, "스쿠퍼가 이어서 물을 채우고 다시 뿌린다");
            return ok;
        }
    }
}
