using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>그려진 소방차 몸통의 폭 · 길이를 월드 좌표에서 재 차로 폭과 댄다(도시 블록 채우기 · 2026-12-17 ⑥). 길이 방향 = 동서(x) · 폭 = 남북(z).</summary>
        private IEnumerator BlocksTruckChecks(Action<bool, string> check, IReadOnlyList<FireTruck> trucks, RoadClass roadClass)
        {
            yield return null;
            float lane = CityStreets.LaneWidthMeters(roadClass);
            var draws = gridRenderer.UnitModels.LastGroundDraws;
            int measured = 0, fitting = 0;
            float widest = 0f, longest = 0f;
            foreach (FireTruck truck in trucks)
            {
                var body = draws.FirstOrDefault(d => d.unit == truck && d.part == "몸통" && d.mesh != null);
                if (body.mesh == null) continue;
                Bounds b = body.mesh.bounds;
                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 p = body.matrix.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1)));
                    minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x); minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
                }
                float width = Mathf.Min(maxZ - minZ, maxX - minX), length = Mathf.Max(maxZ - minZ, maxX - minX);
                measured++;
                if (width < lane) fitting++;
                widest = Mathf.Max(widest, width);
                longest = Mathf.Max(longest, length);
            }
            check(measured == trucks.Count && fitting == measured && Mathf.Abs(longest - 9f) <= .5f,
                $"⑥ 그려진 소방차 {measured}대 — 가장 넓은 폭 {widest:F2}m < 차로 {lane:F2}m({roadClass}) · 길이 {longest:F1}m(real_size 9m) · 차로 안에 든 차 {fitting}/{measured} · 표시 배율 {UnitModels.DisplayScale:G}");
        }
    }
}
