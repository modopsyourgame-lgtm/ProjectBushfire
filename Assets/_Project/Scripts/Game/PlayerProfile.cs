using System;
using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Game
{
    internal enum TruckAssignmentResult { Invalid, SameStation, Full, Assigned }

    /// <summary>
    /// 화재를 넘어 유지되는 플레이어 상태 — 보유 포인트와 구매한 업그레이드.
    ///
    /// SimConfig와 분리해 둔 이유: SimConfig는 "이 게임의 밸런스는 이렇다"는 설계값이고
    /// 여기는 "이 플레이어가 지금까지 뭘 샀다"는 진행 상태다. 세이브 대상은 이쪽뿐이고,
    /// 밸런스 패치로 SimConfig가 바뀌어도 플레이어 데이터는 그대로 살아남아야 한다.
    /// </summary>
    public partial class PlayerProfile
    {
        private readonly ShopCatalog catalog;
        private readonly Dictionary<UpgradeKind, int> levels = new();
        private readonly List<Vector2Int> garages = new();
        private int[] truckStations = Array.Empty<int>();

        /// <summary>지금 쓸 수 있는 포인트.</summary>
        public float Points { get; private set; }

        /// <summary>지금까지 번 포인트 총합. 쓴 만큼 줄지 않는다.</summary>
        public float LifetimePoints { get; private set; }

        /// <summary>상점에서 쓴 포인트 총합.</summary>
        public float SpentPoints { get; private set; }

        /// <summary>
        /// 지금 연차 — 해금 게이트(ShopItem.unlockYear)의 기준. 기본 1(게이트 없는 것과 같다).
        /// 계절을 아는 쪽(실제 게임의 FireSimRunner · 벤치의 SeasonFleet)이 채운다 —
        /// PlayerProfile 자신은 계절을 모른다(화재를 넘어 유지되는 상태만 담는 설계).
        /// </summary>
        public int CurrentYear { get; set; } = 1;

        public ShopCatalog Catalog => catalog;

        public PlayerProfile(ShopCatalog catalog)
        {
            this.catalog = catalog;
        }

        /// <summary>정산에서 받은 포인트를 적립한다.</summary>
        public void Earn(float points)
        {
            if (points <= 0f) return;
            Points += points;
            LifetimePoints += points;
        }

        public int LevelOf(UpgradeKind kind)
        {
            if (kind == UpgradeKind.GarageStation) return garages.Count;
            if (FireStation.IsFacilityItem(kind))
            {
                int count = 0;
                foreach (AirStationRecord station in airStations.Values)
                    if (station.kind == (int)kind) count++;
                return count;
            }
            return levels.TryGetValue(kind, out int level) ? level : 0;
        }

        /// <summary>
        /// 편성에 닿는 변경(구매 · 재배정 · 불러오기)이 있을 때마다 오른다. 저장하지 않는다 — 판 안의 유닛이 어느 편성으로 만들어졌는지
        /// 비교하는 용도다(<see cref="Bushfire.Units.UnitManager.BuiltFleetRevision"/>). 발화 대기 중에 산 것이 곧 붙을 불에 들어가는지
        /// 판단하는 유일한 근거라서, 흩어진 변경 지점을 세지 않고 변경 자리에서 직접 올린다.
        /// </summary>
        public int FleetRevision { get; private set; }

        public IReadOnlyList<Vector2Int> Garages => garages;
        private readonly SortedDictionary<int, AirStationRecord> airStations = new();
        public IEnumerable<int> OwnedAirStationIds => airStations.Keys;
        public Vector2Int AirStationCell(int station) => airStations[station].cell;
        public bool HasAirStations => airStations.Count > 0;
        public bool OwnsAirStation(int station) => airStations.ContainsKey(station);
        public int AirStationCapacity(UpgradeKind kind) =>
            Mathf.Max(1, Mathf.RoundToInt(catalog?.Find(kind)?.effectPerLevel ?? 1f));
        public int GarageIndexAt(Vector2Int entrance) => garages.IndexOf(entrance) + 1;
        public int GarageCapacity => Mathf.Max(1, Mathf.RoundToInt(catalog?.Find(UpgradeKind.GarageStation)?.effectPerLevel ?? 1f));

        public int TruckStationOf(int truck) => truck >= 0 && truck < truckStations.Length ? truckStations[truck] : 0;

        public int TrucksAtStation(int station, SimConfig config)
        {
            int count = 0;
            for (int truck = 0; truck < TruckCountFor(config); truck++)
                if (TruckStationOf(truck) == station) count++;
            return count;
        }

        internal TruckAssignmentResult AssignTruck(int truck, int station, SimConfig config)
        {
            if (truck < 0 || truck >= TruckCountFor(config) || station < 0 || station > garages.Count)
                return TruckAssignmentResult.Invalid;

            if (station == TruckStationOf(truck))
                return TruckAssignmentResult.SameStation;

            if (station > 0 && TrucksAtStation(station, config) >= GarageCapacity)
                return TruckAssignmentResult.Full;

            if (truck >= truckStations.Length) Array.Resize(ref truckStations, truck + 1);
            truckStations[truck] = station;
            FleetRevision++;
            return TruckAssignmentResult.Assigned;
        }

        public int MaxLevelOf(UpgradeKind kind)
        {
            ShopItem item = catalog != null ? catalog.Find(kind) : null;
            return item != null ? item.maxLevel : 0;
        }

        public bool IsMaxed(UpgradeKind kind) => LevelOf(kind) >= MaxLevelOf(kind);

        /// <summary>다음 하나를 살 때의 가격. 만렙이거나 판매하지 않거나 연차 해금 전이면 -1.</summary>
        public int PriceOf(UpgradeKind kind)
        {
            ShopItem item = catalog != null ? catalog.Find(kind) : null;
            if (item == null || LevelOf(kind) >= item.maxLevel) return -1;
            if (CurrentYear < item.unlockYear) return -1;
            return ShopCatalog.PriceAt(item, LevelOf(kind));
        }

        /// <summary>구매. 실패해도 이유를 문자열로 돌려준다 — 버튼을 잠그는 대신 이유를 보여준다.</summary>
        public bool TryBuy(UpgradeKind kind, out string message)
        {
            if (!FireStation.IsFacilityItem(kind)) return TryBuyItem(kind, out message);
            message = "인수할 기지를 먼저 선택해 주세요.";
            return false;
        }

        internal bool TryBuyTruckForStation(int station, SimConfig config, out string message)
        {
            const UpgradeKind kind = UpgradeKind.ExtraTruck;
            if (station < 0 || station > garages.Count)
            {
                message = "보유 기지를 선택해 주세요.";
                return false;
            }
            ShopItem item = catalog?.Find(kind);
            int first = TruckCountFor(config);
            if (station > 0 && item != null)
            {
                int next = config.TruckCount + Mathf.RoundToInt((LevelOf(kind) + 1) * item.effectPerLevel);
                if (TrucksAtStation(station, config) + next - first > GarageCapacity)
                {
                    message = $"소방서 {station}은 자리가 없습니다 ({TrucksAtStation(station, config)}/{GarageCapacity}대).";
                    return false;
                }
            }
            if (!TryBuy(kind, out message)) return false;
            for (int truck = first; station > 0 && truck < TruckCountFor(config); truck++)
                AssignTruck(truck, station, config);
            return true;
        }

        internal bool TryBuyGarage(Vector2Int site, out string message)
        {
            if (garages.Contains(site))
            {
                message = "이미 인수한 소방서입니다.";
                return false;
            }

            if (!TryBuyItem(UpgradeKind.GarageStation, out message)) return false;
            garages.Add(site);
            return true;
        }

        internal bool TryBuyAirStation(FireStation site, out string message)
        {
            if (OwnsAirStation(site.AirStationId))
            {
                message = "이미 인수한 기지입니다.";
                return false;
            }
            if (!TryBuyItem(site.FacilityItem, out message)) return false;
            airStations.Add(site.AirStationId, new AirStationRecord
                { id = site.AirStationId, kind = (int)site.FacilityItem, cell = site.Cell });
            AssignWaitingAircraft(site);
            return true;
        }

        private bool TryBuyItem(UpgradeKind kind, out string message)
        {
            ShopItem item = catalog != null ? catalog.Find(kind) : null;
            if (item == null)
            {
                message = "판매하지 않는 품목이다.";
                return false;
            }

            int level = LevelOf(kind);
            if (level >= item.maxLevel)
            {
                message = $"{item.displayName}: 이미 최대 단계다.";
                return false;
            }

            if (CurrentYear < item.unlockYear)
            {
                message = $"{item.displayName}: 연차 {item.unlockYear}부터 해금(지금 연차 {CurrentYear}).";
                return false;
            }

            int price = ShopCatalog.PriceAt(item, level);
            if (!TrySpendPoints(price))
            {
                message = $"{item.displayName}: 포인트가 {price - Points:N0} 모자란다.";
                return false;
            }

            FleetRevision++;
            bool facility = FireStation.IsFacilityItem(kind);
            if (!facility) levels[kind] = level + 1;

            message = facility ? $"{item.displayName} 인수 · {price:N0}점 (다음 화재부터 적용)" :
                $"{item.displayName} 구매 — {price:N0}점 · Lv{level + 1}/{item.maxLevel} (다음 화재부터 적용)";
            return true;
        }

        internal bool TrySpendPoints(int price)
        {
            if (price < 0 || Points < price) return false;
            Points -= price;
            SpentPoints += price;
            return true;
        }

        // ── 저장 · 불러오기 ────────────────────────────────────────
        // 이 클래스의 저장 대상은 포인트 셋과 levels뿐이다 — CurrentYear는 계절 시계에서 파생되고
        // (GameSession.SyncShopYear) 능력치 접근자는 levels에서 파생된다. 목록의 정의는 ProfileState 한 곳.

        /// <summary>저장용 사본. 레벨 0인 품목은 담지 않는다(없는 것과 같다). 순서는 kind 오름차순이라 결정론적이다.</summary>
        public ProfileState ExportState()
        {
            var state = new ProfileState
            {
                points = Points,
                lifetimePoints = LifetimePoints,
                spentPoints = SpentPoints,
                garages = new List<Vector2Int>(garages),
                truckStations = (int[])truckStations.Clone(),
            };
            state.levels = ExportLevels();
            foreach (AirStationRecord station in airStations.Values)
                state.airStations.Add(new AirStationRecord { id = station.id, kind = station.kind, cell = station.cell });
            foreach (AircraftKind kind in AircraftKinds)
                for (int ordinal = 0; ordinal < AircraftCount(kind); ordinal++)
                {
                    int home = AircraftStationOf(kind, ordinal);
                    if (home != 0) state.aircraftHomes.Add(new AircraftHomeRecord
                        { kind = (int)kind, ordinal = ordinal, station = home });
                }
            return state;
        }

        /// <summary>
        /// 불러오기 — 저장한 값으로 <b>덮어쓴다</b>(제자리 복원: <c>Mission</c> · <c>UnitManager</c>가 이 객체를 쥐고
        /// 있어서 새로 만들어 바꿔 끼우면 낡은 참조가 남는다). 포인트는 그대로 대입한다 — 세 값은 float 누적이라
        /// <c>Points ≈ Lifetime − Spent</c>가 정확히 같지 않고, 파생 재계산은 값을 어긋나게 한다.
        /// 레벨은 알려진 품목만, 상점의 현재 최대 레벨로 자른다 — 밸런스가 바뀐 빌드에서 효과가 과대하게 남는 것을 막는다
        /// (<c>TotalEffect</c>는 레벨을 안 자른다).
        /// </summary>
        public void ImportState(ProfileState state)
        {
            FleetRevision++;
            Points = Sanitize(state.points);
            LifetimePoints = Sanitize(state.lifetimePoints);
            SpentPoints = Sanitize(state.spentPoints);

            levels.Clear();
            garages.Clear();
            airStations.Clear();
            aircraftHomes.Clear();
            if (state.airStations != null)
                foreach (AirStationRecord station in state.airStations)
                    airStations.Add(station.id, new AirStationRecord { id = station.id, kind = station.kind, cell = station.cell });
            if (state.aircraftHomes != null)
                foreach (AircraftHomeRecord assignment in state.aircraftHomes)
                    aircraftHomes.Add(((AircraftKind)assignment.kind, assignment.ordinal), assignment.station);
            if (state.garages != null) garages.AddRange(state.garages);
            truckStations = state.truckStations != null ? (int[])state.truckStations.Clone() : Array.Empty<int>();
            if (state.levels == null) return;
            foreach (LevelEntry entry in state.levels)
            {
                if (entry == null || !Enum.IsDefined(typeof(UpgradeKind), entry.kind)) continue;

                var kind = (UpgradeKind)entry.kind;
                if (FireStation.IsFacilityItem(kind)) continue;
                int max = MaxLevelOf(kind);
                int level = Mathf.Clamp(entry.level, 0, max);
                if (level > 0) levels[kind] = level;
            }
        }

        /// <summary>현재 레벨을 (kind, level) 목록으로. 장부의 「연초 레벨」도 같은 모양이라 공용이다.</summary>
        public List<LevelEntry> ExportLevels()
        {
            var list = new List<LevelEntry>();
            foreach (UpgradeKind kind in Enum.GetValues(typeof(UpgradeKind)))
            {
                int level = LevelOf(kind);
                if (level > 0) list.Add(new LevelEntry { kind = (int)kind, name = kind.ToString(), level = level });
            }
            return list;
        }

        private static float Sanitize(float value) =>
            float.IsNaN(value) || float.IsInfinity(value) ? 0f : Mathf.Max(0f, value);

        // ── 파생 능력치. 유닛 생성 시점에 한 번 읽어 간다 ──────────
        /// <summary>이번 화재에 출동할 소방차 대수.</summary>
        public int TruckCountFor(SimConfig config) =>
            config.TruckCount + Mathf.RoundToInt(TotalEffect(UpgradeKind.ExtraTruck));

        /// <summary>출동할 대원 분대 수. 기본 1개.</summary>
        public int CrewSquadCount => 1 + Mathf.RoundToInt(TotalEffect(UpgradeKind.ExtraCrew));

        /// <summary>보유 불도저 수. 기본 0대 — 사야만 생긴다.</summary>
        public int DozerCount => Mathf.RoundToInt(TotalEffect(UpgradeKind.ExtraDozer));
        /// <summary>보유 사다리차 대수(2026-12-20). 1대 이상이면 초고층 불이 난다.</summary>
        public int LadderTruckCount => Mathf.RoundToInt(TotalEffect(UpgradeKind.LadderTruck));

        /// <summary>보유 급수차 대수(2026-12-23). 기본 0대.</summary>
        public int WaterTenderCount => Mathf.RoundToInt(TotalEffect(UpgradeKind.WaterTender));

        public int LightHeliCount => Mathf.RoundToInt(TotalEffect(UpgradeKind.LightHeli));

        public int MediumHeliCount => Mathf.RoundToInt(TotalEffect(UpgradeKind.MediumHeli));

        public int SeatCount => Mathf.RoundToInt(TotalEffect(UpgradeKind.Seat));

        /// <summary>대형 공중급수기(LAT) 대수. 후반 해금이라 대개 0이다.</summary>
        public int LatCount => Mathf.RoundToInt(TotalEffect(UpgradeKind.Lat));

        /// <summary>
        /// 스쿠퍼 대수. 연차 5 해금이라 그전에는 0이다. <b>옛 저장에는 이 품목의 줄이 없어 0으로 읽힌다</b> —
        /// <see cref="ImportState"/>가 목록에 있는 품목만 복원하고 나머지는 레벨 0이다(저장 형식 번호는 안 바꾼다).
        /// </summary>
        public int ScooperCount => Mathf.RoundToInt(TotalEffect(UpgradeKind.Scooper));

        /// <summary>소방차 1대당 추가 탱크 용량(L).</summary>
        public float WaterCapacityBonus => TotalEffect(UpgradeKind.TankCapacity);

        /// <summary>방수 유량 배율. 1.25면 셀당 진화 시간이 80%가 된다.</summary>
        public float SprayRateMultiplier => 1f + TotalEffect(UpgradeKind.SprayRate);

        public float MoveSpeedMultiplier => 1f + TotalEffect(UpgradeKind.MoveSpeed);

        public float FirebreakSpeedMultiplier => 1f + TotalEffect(UpgradeKind.FirebreakSpeed);

        private float TotalEffect(UpgradeKind kind)
        {
            ShopItem item = catalog != null ? catalog.Find(kind) : null;
            return item == null ? 0f : LevelOf(kind) * item.effectPerLevel;
        }

        /// <summary>상점 목록에 찍을 "지금 이 수치가 얼마인지" 한 줄.</summary>
        public string CurrentEffectText(UpgradeKind kind, SimConfig config) => kind switch
        {
            UpgradeKind.ExtraTruck => $"소방차 {TruckCountFor(config)}대",
            UpgradeKind.ExtraCrew => $"대원 분대 {CrewSquadCount}개",
            UpgradeKind.ExtraDozer => $"불도저 {DozerCount}대",
            UpgradeKind.LadderTruck => $"사다리차 {LadderTruckCount}대",
            UpgradeKind.WaterTender => $"급수차 {WaterTenderCount}대",
            UpgradeKind.LightHeli => $"경헬기 {LightHeliCount}기",
            UpgradeKind.MediumHeli => $"중형 헬기 {MediumHeliCount}기",
            UpgradeKind.Seat => $"SEAT {SeatCount}기",
            UpgradeKind.Lat => $"대형 공중급수기 {LatCount}기",
            UpgradeKind.Scooper => $"스쿠퍼 {ScooperCount}기",
            UpgradeKind.TankCapacity =>
                $"탱크 {config.TruckWaterCapacity + WaterCapacityBonus:N0}L",
            UpgradeKind.SprayRate =>
                $"셀당 {config.SprayDurationSeconds / SprayRateMultiplier:F2}초",
            UpgradeKind.MoveSpeed =>
                $"소방차 {config.TruckSpeedCellsPerSecond * MoveSpeedMultiplier * config.EffectiveUnitSpeedScale:F1}셀/초",
            UpgradeKind.FirebreakSpeed =>
                $"셀당 {config.FirebreakSecondsPerCell / FirebreakSpeedMultiplier:F1}초",
            _ => "",
        };
    }
}
