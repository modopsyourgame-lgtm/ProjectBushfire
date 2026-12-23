using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>호스를 못 잇는 까닭 — 마우스를 올리면 보인다.</summary>
    public enum HoseReason { Ok, Moving, TooFar, Blocked, Full, Unavailable }

    /// <summary>
    /// 호스 직접 연결(2026-12-23 · claude/railway) — 소화전 → 차, 차 → 차(급수). 같은 상대를 다시 누르면 끊는다.
    /// 거리 30m(소화전 <c>hydrantConnectMeters</c> · 차 <c>ladderSupplyRangeMeters</c>/<c>tenderHoseMeters</c>) · 건물이 가로막으면 안 된다 · 둘 다 서 있어야 한다.
    /// </summary>
    public partial class UnitManager
    {
        public static string HoseReasonText(HoseReason reason) => reason switch
        {
            HoseReason.Moving => "움직이는 중",
            HoseReason.TooFar => "너무 멂",
            HoseReason.Blocked => "건물에 막힘",
            HoseReason.Full => "3대 연결됨",
            _ => "",
        };

        // ── 저장 · 불러오기 ──
        internal void AddExtraHose(FireTruck source, FireTruck target)
        {
            if (source is WaterTender && IsSupplyPair(source, target) && !source.ExtraHoses.Contains(target)) source.ExtraHoses.Add(target);
        }

        private (int kind, int index) HoseIndex(FireTruck truck)
        {
            for (int i = 0; i < trucks.Count; i++) if (trucks[i] == truck) return (0, i);
            for (int i = 0; i < ladders.Count; i++) if (ladders[i] == truck) return (1, i);
            for (int i = 0; i < tenders.Count; i++) if (tenders[i] == truck) return (2, i);
            return (-1, -1);
        }

        private FireTruck HoseAt(int kind, int index) => kind switch
        {
            0 when index >= 0 && index < trucks.Count => trucks[index],
            1 when index >= 0 && index < ladders.Count => ladders[index],
            2 when index >= 0 && index < tenders.Count => tenders[index],
            _ => null,
        };

        internal List<Game.HydrantHoseRecord> CaptureHydrantHoses()
        {
            var list = new List<Game.HydrantHoseRecord>();
            foreach (FireTruck q in groundTrucks)
            {
                if (q.ManualHydrant == null) continue;
                (int kind, int index) = HoseIndex(q);
                if (kind >= 0) list.Add(new Game.HydrantHoseRecord { kind = kind, index = index, cell = q.ManualHydrant.Cell });
            }
            return list;
        }

        internal List<Game.HoseBlockRecord> CaptureHoseBlocks()
        {
            var list = new List<Game.HoseBlockRecord>();
            for (int t = 0; t < tenders.Count; t++)
                foreach (object blocked in tenders[t].HoseBlocked)
                {
                    if (blocked is WaterPoint point) list.Add(new Game.HoseBlockRecord { tender = t, kind = 3, cell = point.Cell });
                    else if (blocked is FireTruck q && HoseIndex(q) is var (kind, index) && kind >= 0)
                        list.Add(new Game.HoseBlockRecord { tender = t, kind = kind, index = index });
                }
            return list;
        }

        private WaterPoint HydrantAt(Vector2Int cell)
        {
            foreach (WaterPoint p in WaterPoints)
                if (p.IsHydrant && p.Cell == cell) return p;
            return null;
        }

        /// <summary>불러오기 — 지정(<c>supplyOrders</c>)을 되살린 뒤 부른다. 상대 30m 안에 선 차는 그 자리에서 대준다.</summary>
        internal void RestoreHoses(List<Game.HydrantHoseRecord> hydrants, List<Game.HoseBlockRecord> blocks)
        {
            if (hydrants != null)
                foreach (Game.HydrantHoseRecord record in hydrants)
                    if (record != null && HoseAt(record.kind, record.index) is { } truck && HydrantAt(record.cell) is { } point)
                        truck.RestoreHydrant(point);
            if (blocks != null)
                foreach (Game.HoseBlockRecord record in blocks)
                {
                    if (record == null || record.tender < 0 || record.tender >= tenders.Count) continue;
                    object target = record.kind == 3 ? HydrantAt(record.cell) : HoseAt(record.kind, record.index);
                    if (target != null) tenders[record.tender].HoseBlocked.Add(target);
                }
            foreach (FireTruck q in groundTrucks)
            {
                FireTruck target = (FireTruck)q.AssignedLadder ?? q.AssignedTruck;
                if (target == null) continue;
                float range = target is LadderTruck ? config.LadderSupplyRangeCells : config.TenderHoseCells;
                if (Vector2.Distance(q.Position, target.Position) <= range) q.AdoptSupplyStand(target.ParkTarget);
            }
        }

        /// <summary>호스를 다루는 차(일반 · 사다리 · 급수) — 차고 · 훈련 · 소실은 뺀다.</summary>
        public IEnumerable<FireTruck> HoseTrucks
        {
            get
            {
                foreach (FireTruck q in groundTrucks)
                    if (!q.Lost && !q.IsStored && !q.IsTraining) yield return q;
            }
        }

        // ── 소화전 → 차 ──
        public bool IsHydrantConnected(FireTruck truck, WaterPoint point) => truck.HydrantPoint == point || truck.ManualHydrant == point;

        public HoseReason CheckHydrantHose(FireGrid grid, FireTruck truck, WaterPoint point)
        {
            if (truck == null || truck.Lost || truck.IsStored || truck.IsTraining || point is not { IsHydrant: true }) return HoseReason.Unavailable;
            if (IsHydrantConnected(truck, point)) return HoseReason.Ok;   // 끊기는 언제나
            if (IsOnFire(grid, point.Cell)) return HoseReason.Unavailable;
            if (truck.HoseMoving) return HoseReason.Moving;
            if (Vector2.Distance(truck.Position, point.Center) > config.HydrantConnectCells + 1e-4f) return HoseReason.TooFar;
            if (!grid.SightClear(truck.Position, point.Center, null)) return HoseReason.Blocked;
            return HydrantUsersExcept(point, truck) >= config.HydrantTruckLimit ? HoseReason.Full : HoseReason.Ok;
        }

        /// <summary>이어져 있으면 끊고, 아니면 잇는다. 못 이으면 거짓(까닭은 <see cref="CheckHydrantHose"/>).</summary>
        public bool ToggleHydrantHose(FireGrid grid, FireTruck truck, WaterPoint point, out string message)
        {
            message = null;
            if (CheckHydrantHose(grid, truck, point) != HoseReason.Ok) return false;
            if (IsHydrantConnected(truck, point))
            {
                truck.DisconnectHydrant(point);
                message = $"{truck.Name}: 소화전 호스 끊음";
            }
            else
            {
                truck.ConnectHydrant(point);
                message = $"{truck.Name}: 소화전에 연결";
            }
            return true;
        }

        // ── 차 → 차(급수) ──
        /// <summary>그 차가 그 상대에게 물을 댈 수 있는 종류인가.</summary>
        public static bool IsSupplyPair(FireTruck source, FireTruck target) =>
            source != null && target != null && source != target && source is not LadderTruck && target is not WaterTender;

        public bool IsSupplyConnected(FireTruck source, FireTruck target) => target is LadderTruck ladder
            ? source.AssignedLadder == ladder || source.SupplyLadder == ladder
            : source.AssignedTruck == target || source.ExtraHoses.Contains(target) || source.Served.Contains(target);

        public HoseReason CheckSupplyHose(FireGrid grid, FireTruck source, FireTruck target)
        {
            if (!IsSupplyPair(source, target) || source.Lost || source.IsStored || source.IsTraining || target.Lost || target.IsStored || target.IsTraining)
                return HoseReason.Unavailable;
            if (IsSupplyConnected(source, target)) return HoseReason.Ok;   // 끊기는 언제나
            if (source.HoseMoving || target.HoseMoving) return HoseReason.Moving;
            float range = target is LadderTruck ? config.LadderSupplyRangeCells : config.TenderHoseCells;
            if (Vector2.Distance(source.Position, target.Position) > range + 1e-4f) return HoseReason.TooFar;
            if (!grid.SightClear(source.Position, target.Position, null)) return HoseReason.Blocked;
            if (target is LadderTruck ladder) return ladder.Roster.Count >= config.LadderSupplierSlots && !ladder.Roster.Contains(source) ? HoseReason.Full
                : source is WaterTender && HosesUsed(source) >= config.TenderHoseCount ? HoseReason.Full : HoseReason.Ok;
            int others = 0;
            foreach (FireTruck q in groundTrucks)
                if (q != source && !q.Lost && (q.AssignedTruck == target || q.ExtraHoses.Contains(target))) others++;
            if (others >= config.LadderSupplierSlots) return HoseReason.Full;
            return source is WaterTender && HosesUsed(source) >= config.TenderHoseCount ? HoseReason.Full : HoseReason.Ok;
        }

        /// <summary>급수차가 직접 이은 호스 수(사다리차 + 소방차).</summary>
        private static int HosesUsed(FireTruck source) =>
            (source.AssignedLadder != null ? 1 : 0) + (source.AssignedTruck != null ? 1 : 0) + source.ExtraHoses.Count;

        /// <summary>
        /// 이어져 있으면 끊고, 아니면 선 자리에서 잇는다(차를 옮기지 않는다). 일반 소방차는 상대 하나 — 새 상대를 누르면 옮겨 잇는다.
        /// 급수차는 3개까지 — 사다리차 하나 · 소방차 여러 대.
        /// </summary>
        public bool ToggleSupplyHose(FireGrid grid, FireTruck source, FireTruck target, out string message)
        {
            message = null;
            if (CheckSupplyHose(grid, source, target) != HoseReason.Ok) return false;
            if (IsSupplyConnected(source, target))
            {
                source.DisconnectSupply(target);
                message = $"{source.Name}: {target.Name} 호스 끊음";
                return true;
            }
            source.HoseBlocked.Remove(target);
            var keep = new List<FireTruck>(source.ExtraHoses);
            if (source is WaterTender && source.AssignedTruck != null) keep.Insert(0, source.AssignedTruck);
            if (target is LadderTruck ladder)
            {
                if (!AssignSupply(source, ladder)) return false;
                source.AdoptSupplyStand(ladder.ParkTarget);
            }
            else if (source is WaterTender && source.AssignedTruck != null)
            {
                source.ExtraHoses.Add(target);
                message = $"{source.Name}: {target.Name}에 물 대주기";
                return true;
            }
            else
            {
                LadderTruck had = source is WaterTender ? source.AssignedLadder : null;
                if (!AssignSupplyTruck(source, target)) return false;
                source.AdoptSupplyStand(target.ParkTarget);
                if (had != null && AssignSupply(source, had))   // 사다리차가 먼저 · 소방차는 곁 상대로
                {
                    source.ExtraHoses.Add(target);
                    source.AdoptSupplyStand(had.ParkTarget);
                }
            }
            if (source is WaterTender)
                foreach (FireTruck q in keep)
                    if (q != target && !source.ExtraHoses.Contains(q)) source.ExtraHoses.Add(q);
            message = $"{source.Name}: {target.Name}에 물 대주기";
            return true;
        }
    }
}
