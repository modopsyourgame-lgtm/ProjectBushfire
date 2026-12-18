using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 안 바퀴 달린 지상 장비(소방차 · 불도저)는 도로 칸으로만 다닌다(도시 화재 후속 · 2026-12-14).
    /// 도시 밖은 그대로다. 숲 지도(벤치 · 기존 검사 · 옛 저장)는 <see cref="City"/>가 null이라 아무 칸도 막지 않는다 —
    /// 그래서 벤치 경로는 이 파일의 어떤 분기도 안 탄다.
    /// </summary>
    public partial class FireGrid
    {
        private bool[] vehicleBlocked;

        /// <summary>도시 반경 안의 칸인가(숲 지도면 늘 거짓).</summary>
        public bool InCityCell(int x, int y) => City != null && InBounds(x, y) && City.InCity(x, y);

        /// <summary>
        /// 바퀴 달린 지상 장비가 못 들어가는 칸 — 도시 반경 안에서 도로가 아닌 칸. 도로는 지도를 만들 때 정해지므로 한 번 구해 둔다
        /// (기지 연결로는 경로 탐색이 따로 허락한다).
        /// </summary>
        public bool VehicleBlockedAt(int x, int y)
        {
            if (City == null || !InBounds(x, y)) return false;
            vehicleBlocked ??= BuildVehicleMask();
            return vehicleBlocked[y * Width + x];
        }

        private bool[] BuildVehicleMask()
        {
            var mask = new bool[Width * Height];
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    mask[y * Width + x] = City.InCity(x, y) && !IsRoad(x, y);
            return mask;
        }

        /// <summary>지상 장비가 설 수 있는 칸인가 — 막힌 칸 · 수면이 아니다.</summary>
        public bool VehicleCanStandAt(int x, int y) => InBounds(x, y) && !VehicleBlockedAt(x, y) && !IsWater(x, y);

        /// <summary>
        /// 목표에 물이 닿는(사거리 range 안) 설 수 있는 칸 중 from에 가장 가까운 칸. 그런 칸이 없으면 목표에 가장 가까운 설 수 있는 칸을
        /// 주고 inRange가 거짓이다(거기서 멈추고 「도로에서 물이 닿지 않아요」). pointTarget이면 목표 칸 중심까지(산불 칸 · 빈 땅),
        /// 아니면 바닥 사각형 가장자리까지(건물) 잰다 — 소방차가 뿌릴지 정하는 판정과 같은 거리다.
        /// </summary>
        public bool TryVehicleStandCell(RectInt target, bool pointTarget, float range, Vector2 from,
                                        out Vector2Int cell, out bool inRange, Building sightTarget = null, float curbInset = .5f)
        {
            cell = default;
            inRange = false;
            // 큰 건물(여러 사각형 · 생성기 v5) — 외곽선 하나로 잰다: 훑는 범위는 감싸는 사각형, 칸마다 가장 가까운 사각형을 목표로 본다.
            Building whole = !pointTarget && sightTarget != null && sightTarget.IsMultiPart && sightTarget.Footprint.Equals(target) ? sightTarget : null;
            RectInt scan = whole != null ? whole.Bounds : target;
            RectInt PartFor(int x, int y) => whole != null ? whole.NearestPart(new Vector2(x + .5f, y + .5f)) : target;
            int reach = Mathf.CeilToInt(Mathf.Max(0f, range)) + 1;
            float best = float.MaxValue;
            for (int y = scan.yMin - reach; y < scan.yMax + reach; y++)
                for (int x = scan.xMin - reach; x < scan.xMax + reach; x++)
                {
                    if (!VehicleCanStandAt(x, y)) continue;
                    RectInt part = PartFor(x, y);
                    Vector2 c = StandPointIn(new Vector2Int(x, y), part, pointTarget, curbInset);
                    if (TargetDistance(part, pointTarget, c) > range) continue;
                    if (!StandSees(part, pointTarget, c, sightTarget)) continue;
                    float d = (c - from).sqrMagnitude;
                    if (d >= best) continue;
                    best = d;
                    cell = new Vector2Int(x, y);
                    inRange = true;
                }
            if (inRange) return true;

            // 사거리 안에 설 칸이 없다 — 목표에 가장 가까운 설 수 있는 칸(같으면 from에 가까운 쪽). 둘레를 넓혀 가며 찾는다.
            const int MaxSearch = 60;
            float bestTarget = float.MaxValue;
            best = float.MaxValue;
            bool found = false;
            for (int ring = reach; ring <= MaxSearch && !found; ring += 4)
                for (int y = scan.yMin - ring; y < scan.yMax + ring; y++)
                    for (int x = scan.xMin - ring; x < scan.xMax + ring; x++)
                    {
                        if (!VehicleCanStandAt(x, y)) continue;
                        RectInt part = PartFor(x, y);
                        Vector2 c = StandPointIn(new Vector2Int(x, y), part, pointTarget, curbInset);
                        float t = TargetDistance(part, pointTarget, c);
                        float d = (c - from).sqrMagnitude;
                        if (t > bestTarget + 1e-4f || (Mathf.Abs(t - bestTarget) <= 1e-4f && d >= best)) continue;
                        bestTarget = t;
                        best = d;
                        cell = new Vector2Int(x, y);
                        found = true;
                    }
            return found;
        }

        /// <summary>도시 지도 — 이 자리에서 목표까지 다른 건물이 안 가로막나(2026-12-14). 숲 지도는 늘 참.</summary>
        public bool StandSees(RectInt target, bool pointTarget, Vector2 stand, Building sightTarget)
        {
            if (!CityControls) return true;
            if (pointTarget)
            {
                Vector2 aim = target.center;
                return SightClear(stand, aim, sightTarget ?? Buildings?.AtCell(Mathf.FloorToInt(aim.x), Mathf.FloorToInt(aim.y)));
            }
            return SightClear(stand, NearestPointOn(target, stand), sightTarget);
        }

        /// <summary>
        /// 도로 칸 안에서 목표에 가장 가까운 점(연석 쪽) — 칸 가장자리에서 inset칸 안쪽으로 들어간다. inset 0.5면 칸 중심(옛 규칙).
        /// 소방차는 칸 중심이 아니라 이 점에 서서 뿌린다(2026-12-17 · 「불에 더 가까이」). aimPoint가 있으면 점 목표는 그 점(찍은 정확한 점).
        /// </summary>
        public Vector2 StandPointIn(Vector2Int cell, RectInt target, bool pointTarget, float inset, Vector2? aimPoint = null)
        {
            inset = Mathf.Clamp(inset, 0f, .5f);
            Vector2 center = new(cell.x + .5f, cell.y + .5f);
            Vector2 aim = pointTarget ? aimPoint ?? target.center : NearestPointOn(target, center);
            return new Vector2(Mathf.Clamp(aim.x, cell.x + inset, cell.x + 1f - inset), Mathf.Clamp(aim.y, cell.y + inset, cell.y + 1f - inset));
        }

        public static float TargetDistance(RectInt target, bool pointTarget, Vector2 point)
        {
            if (pointTarget) return Vector2.Distance(point, target.center);
            float dx = Mathf.Max(target.xMin - point.x, 0f, point.x - target.xMax);
            float dy = Mathf.Max(target.yMin - point.y, 0f, point.y - target.yMax);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
    }
}
