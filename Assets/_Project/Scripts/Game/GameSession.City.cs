using System;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Game
{
    /// <summary>
    /// 도시 화재 규칙(2026-12-12). 게임 러너와 도시 검사만 켠다 — 벤치와 기존 검사(이 값이 거짓)는 숲 지도 · 옛 규칙 그대로다.
    /// 켜면 새 게임이 도시 지도로 시작하고, 숲 산불(자연 발화 · 비화)은 헬기나 고정익을 한 대라도 가진 뒤에만 난다(여름만 —
    /// 겨울은 원래 발화 경로를 안 지난다). 한 번 열리면 장비를 잃어도 다시 닫히지 않는다. docs/CITY_FIRE.md
    /// </summary>
    public sealed partial class GameSession
    {
        /// <summary>도시 화재 규칙을 쓰는 세션인가(게임 · 도시 검사).</summary>
        public bool CityFires { get; }

        /// <summary>지금 지도의 도시 배치(숲 지도면 null).</summary>
        public CityLayout City => Grid.City;

        /// <summary>산불이 열렸나(도시 화재 규칙). 저장한다. 규칙을 안 쓰는 세션은 늘 열린 것과 같다(<see cref="WildfireAllowed"/>).</summary>
        public bool WildfireUnlocked { get; private set; }

        /// <summary>산불이 막 열렸다(처음 한 번). 러너가 알림 · 안내 패널 줄을 띄운다. 불러오기로 열린 상태를 되살릴 때는 안 울린다.</summary>
        public event Action WildfireStarted;

        /// <summary>숲 자연 발화와 비화를 허락하나 — 도시 화재 규칙이 아니면 늘 참.</summary>
        public bool WildfireAllowed => !CityFires || WildfireUnlocked;

        /// <summary>헬기(경 · 중형)나 고정익(SEAT · 대형 공중급수기 · 스쿠퍼)을 한 대라도 가졌나.</summary>
        public bool OwnsAerialEquipment =>
            Profile.LightHeliCount > 0 || Profile.MediumHeliCount > 0 ||
            Profile.SeatCount > 0 || Profile.LatCount > 0 || Profile.ScooperCount > 0;

        /// <summary>
        /// 매 틱 앞에서 산불 조건을 맞춘다. 상점 구매가 어느 경로(상점 · 기지 카드 · 검사)로 오든 다음 틱에 잡힌다.
        /// 미션(자연 발화)과 격자(비화)는 결과값만 받는다 — 둘 다 장비를 모른다.
        /// </summary>
        private void UpdateWildfireGate()
        {
            if (CityFires && !WildfireUnlocked && OwnsAerialEquipment)
            {
                WildfireUnlocked = true;
                WildfireStarted?.Invoke();
            }
            // 초고층 불 — 사다리차를 1대 이상 가졌을 때만(2026-12-20). 저장하지 않는 파생값이다(레벨에서 다시 선다).
            if (Buildings != null) Buildings.SuperTallFiresEnabled = Profile.LadderTruckCount > 0;
            bool allowed = WildfireAllowed;
            Mission.NaturalIgnitionAllowed = allowed;
            if (Grid.SpotFiresAllowed != allowed) Grid.SpotFiresAllowed = allowed;
        }

        // ── 건물 화재 ─────────────────────────────────────────────

        /// <summary>건물 화재(도시 화재 규칙 세션만 · 아니면 null). 격자(<see cref="FireGrid.Buildings"/>)에도 같은 객체가 붙는다.</summary>
        public BuildingFires Buildings { get; private set; }

        /// <summary>건물 화재 사건이 났다(알림). 새 게임 · 불러오기로 건물 화재 객체가 바뀌어도 구독을 다시 할 필요가 없다.</summary>
        public event Action<BuildingIncident> BuildingIncidentStarted;

        /// <summary>건물 화재 사건이 끝나 정산했다 — 포인트 · 한 해 장부는 이미 반영됐다(영수증은 러너가).</summary>
        public event Action<BuildingSettlement> BuildingIncidentFinished;

        /// <summary>마지막 건물 화재 정산(검사용).</summary>
        public BuildingSettlement LastBuildingSettlement { get; private set; }

        /// <summary>
        /// 지금 격자에 건물 화재를 새로 붙인다. 도시 화재 규칙이 아니면 떼어 낸다(벤치 · 기존 검사 — 옛 규칙).
        /// 새 게임이면 첫 불(게임 2분 · 본부 근처 낮은 건물)을 예약한다. 난수는 발화 시드에서 갈라 산불과 다른 흐름이다.
        /// </summary>
        private void RebuildBuildingFires(bool newGame)
        {
            if (!CityFires || Grid.MeasurementMode)
            {
                Buildings = null;
                Grid.Buildings = null;
                return;
            }
            Buildings = BuildingFires.Create(Grid, Config, Units.Station.Cell, IgnitionSeed ^ 0x6B1D3F);
            Buildings.IgniteVegetation = IgniteVegetationFromBuilding;
            Buildings.IncidentStarted += incident => BuildingIncidentStarted?.Invoke(incident);
            Buildings.IncidentFinished += SettleBuildingIncident;
            Grid.Buildings = Buildings;
            if (newGame) Buildings.ScheduleFirstFire(Config.FirstBuildingFireGameMinutes);
        }

        /// <summary>
        /// 건물 화재 사건 정산 — 끈 건물 × 300 − 무너진 건물 × 500(임시). 음수면 0으로 적립한다(산불 판과 같다). 한 해 장부에도 넣는다.
        /// 사건이 끝나는 틱에 한 번 불린다(시뮬 안 · 메인 스레드).
        /// </summary>
        private void SettleBuildingIncident(BuildingIncident incident)
        {
            int superTall = 0;
            if (Buildings != null)
                foreach (int id in incident.ExtinguishedBuildingIds)
                    if (Buildings.All[id].Height == BuildingHeight.SuperTall) superTall++;
            var settlement = new BuildingSettlement(incident, Config, Mission.Season.Year, Mission.Season.Name,
                Buildings?.ElapsedGameMinutes ?? 0f, superTall);
            Profile.Earn(settlement.Credited);
            Mission.Ledger.RecordBuildingIncident(settlement.Credited);
            settlement.LifetimePointsAfter = Profile.LifetimePoints;
            LastBuildingSettlement = settlement;
            Debug.Log($"[건물 화재 정산] {settlement.Number}번 · {settlement.AreaName} · 끈 {settlement.Extinguished} · " +
                      $"지킨 {settlement.Protected} · 무너진 {settlement.Collapsed} · {settlement.Net:+#,0;−#,0;0}점");
            BuildingIncidentFinished?.Invoke(settlement);
        }

        /// <summary>건물 화재 한 틱 — 사계절 · 단계와 무관하게 돈다(겨울에도 건물 불은 난다).</summary>
        private void TickBuildingFires(float step)
        {
            if (Buildings == null) return;
            Buildings.Tick(step, Mission.Season.Year, Config.WindDirection, Mission.Season.IsFireSeason);
        }

        /// <summary>
        /// 건물 세기 80 이상 — 바로 옆 초지 · 관목에 불을 놓는다. 산불이 열린 뒤 · 여름에만(2026-12-14 — 산불이 열리기 전에는
        /// 건물 불이 숲 칸에 붙지 않는다. 그 전에는 여름이면 산불 판을 열었다). 겨울은 산불 판이 없어 안 붙인다.
        /// 산불 판이 열려 있으면 그 판에 더하고, 대기 중이면 그 칸으로 판을 연다. 난수는 부르기 전에 이미 뽑혀 거절해도 흐름이 같다.
        /// </summary>
        private bool IgniteVegetationFromBuilding(Vector2Int cell)
        {
            if (!WildfireAllowed || !Mission.Season.IsFireSeason) return false;
            return Mission.TryStartFireAt(Grid, Units, Units.Station, cell);
        }

        /// <summary>
        /// 저장한 건물 화재 상태가 다시 만든 지도에 맞는지 — 현재 게임을 바꾸기 전에 후보 지도로 대 본다(맞지 않으면 이어하기 거부).
        /// 도시 화재 규칙이 아닌 세션(벤치 · 옛 검사)은 건물 화재를 안 붙이므로 저장된 상태를 안 읽는다.
        /// </summary>
        private void ValidateBuildingFires(BuildingFiresState state, FireGrid candidate, SimConfig config)
        {
            if (!CityFires || candidate.MeasurementMode || state is not { present: true }) return;
            string mismatch = BuildingFires.Create(candidate, config, Vector2Int.zero, 0).StateMismatch(state);
            if (mismatch != null) throw new InvalidOperationException(mismatch + " 원래 저장은 보존했다.");
        }

        /// <summary>새 게임 · 불러오기 뒤 산불 상태를 정한다(알림 없음).</summary>
        private void RestoreWildfireGate(bool unlocked)
        {
            WildfireUnlocked = CityFires && unlocked;
            bool allowed = WildfireAllowed;
            Mission.NaturalIgnitionAllowed = allowed;
            Grid.SpotFiresAllowed = allowed;
        }
    }
}
