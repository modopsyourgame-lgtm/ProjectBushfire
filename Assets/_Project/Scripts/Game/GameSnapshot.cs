using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Game
{
    /// <summary>
    /// 저장 파일 한 벌 — <b>저장 대상 목록의 유일한 정의</b>다. 캡처(<see cref="GameSession.Capture"/>), 적용
    /// (<see cref="GameSession.Apply"/>), 왕복 검사(<c>Probe Save Roundtrip</c>)가 전부 이 클래스의 필드를 읽고
    /// 쓴다 — 목록을 다른 데서 따로 적지 않는다(「같은 사실을 두 곳에서 계산하지 말 것」).
    ///
    /// <b>「판을 넘어 유지되는 것」과 정산 체크포인트를 담는다.</b> 판마다 새로 만들어지거나(유닛 · 격자의 화재 흔적) 다른
    /// 상태에서 파생되는 것(<c>PlayerProfile.CurrentYear</c> · 능력치 접근자 · <c>FirebreakCount</c>)은 안 담는다.
    /// 발화와 비화의 난수 스트림은 같은 수열을 유지하는 <c>CheckpointRandom</c>의 상태를 저장한다.
    ///
    /// <b>형식은 <see cref="version"/>이 정한다.</b> 필드를 더하면 <c>CurrentVersion</c>을 올리고
    /// <see cref="SaveService"/>에 옛 버전을 읽는 길을 둔다. <c>JsonUtility</c>는 사전 · 다형성 · 배열 속 배열을 못
    /// 쓰므로 상점 레벨은 (kind, level) 목록으로 담는다(열거형은 정수 — 프로젝트 규칙 4: 끝에만 추가).
    /// </summary>
    [Serializable]
    public sealed class GameSnapshot
    {
        /// <summary>지금 코드가 쓰는 형식 번호. 이보다 큰 파일은 읽지 않는다(더 새로운 판이 쓴 것).</summary>
        /// 형식 9(2026-12-18 · 도시 생성기 v4 · OSM 조각) — 필드는 그대로, 새 도시(생성기 4)를 옛 빌드가 「더 새로운 저장」으로 막게 올렸다.
        /// 형식 10(2026-12-20 · 사다리차 · 초고층 불) — 상점 품목 사다리차(kind 15)와 타는 건물의 불 난 층(<c>BuildingRecord.fireFloor</c>).
        /// 옛 저장은 사다리차 0대 · 모든 불이 1층으로 읽힌다(필드 기본값). 사다리차를 산 저장을 옛 빌드가 「더 새로운 저장」으로 막는다.
        /// 형식 11(2026-12-22 · 돌아갈 불) — 물이 떨어져 기지로 간 차가 기억한 불(<see cref="returnFires"/>). 옛 저장은 빈 목록으로 읽힌다.
        /// 형식 12(2026-12-23 · 고층 규칙) — 마지막 고층 불 시각(<c>lastHighRiseMinutes</c>) · 테스트 불 표시. 옛 저장은 기본값으로 읽힌다.
        /// 형식 13(2026-12-23 · claude/supply-click) — 사람이 정한 대주기 지정(<see cref="supplyOrders"/>). 옛 저장은 빈 목록으로 읽힌다.
        public const int CurrentVersion = 13;

        public int version = CurrentVersion;

        /// <summary>저장한 시각(UTC, ISO 8601). 이어하기 줄에 보이는 용도 — 게임 규칙은 안 읽는다.</summary>
        public string savedAtUtc = "";

        /// <summary>저장한 빌드의 <c>Application.version</c>. 기록용.</summary>
        public string appVersion = "";

        public WorldState world = new();
        public CalendarState calendar = new();
        public ProfileState profile = new();
        public LedgerState ledger = new();
        public GridCheckpointState grid = new();
        public MissionCheckpointState mission = new();
        public YearSummary pendingYear;

        /// <summary>도시 화재 규칙 — 숲 산불이 열렸나(헬기나 고정익을 한 대라도 가진 적이 있다). 한 번 열리면 닫히지 않는다.</summary>
        public bool wildfireUnlocked;

        /// <summary>
        /// 건물 화재(형식 7 · 도시 화재 1단계) — 타는 · 무너진 건물, 안 끝난 사건, 난수, 대조용 높이 등급 · 소화전 자리.
        /// 형식 6 이하(숲 지도)는 비어(<c>present</c> 거짓) 마을 건물이 전부 멀쩡한 채로 건물 불을 시작한다.
        /// </summary>
        public BuildingFiresState buildings = new();

        /// <summary>돌아갈 불(형식 11 · 2026-12-22) — 유닛은 저장하지 않고 불러오면 기지에 다시 서므로, 기억만 차 번호로 담는다.</summary>
        public List<ReturnFireRecord> returnFires = new();

        /// <summary>사람이 정한 대주기(형식 13) — 돌아갈 불과 같이 차 번호로 담는다.</summary>
        public List<SupplyOrderRecord> supplyOrders = new();
        /// <summary>직접 이은 소화전 호스 · 급수차가 직접 끊어 안 붙는 상대(2026-12-23 · 옛 저장은 비어 있다).</summary>
        public List<HydrantHoseRecord> hydrantHoses = new();
        public List<HoseBlockRecord> hoseBlocks = new();
        /// <summary>소방차 대원(2026-12-23) — 탑승 · 멀쩡한 팀은 안 적는다. 옛 저장은 비어 있다.</summary>
        public List<CrewRecord> crews = new();

        /// <summary>형식 1 호환 불러오기에서만 쓰는 런타임 안내. 파일에는 다시 저장하지 않는다.</summary>
        [NonSerialized] public bool migratedFromVersion1;

        /// <summary>방화선이 깔린 셀의 인덱스(<c>y × 격자 폭 + x</c>), 오름차순.</summary>
        public int[] firebreaks = Array.Empty<int>();
        public WinterPreparationState winter = new();
    }

    [Serializable]
    public sealed class ReturnFireRecord
    {
        /// <summary>참이면 <c>UnitManager.LadderTrucks</c>, 거짓이면 <c>Trucks</c>의 순번.</summary>
        public bool ladder;
        /// <summary>참이면 <c>UnitManager.WaterTenders</c>의 순번(2026-12-23).</summary>
        public bool tender;
        public int index;
        public int buildingId;
    }

    [Serializable]
    public sealed class SupplyOrderRecord
    {
        /// <summary>대주는 쪽 — 참이면 급수차(<c>UnitManager</c>의 급수차 순번), 거짓이면 <c>Trucks</c>의 순번.</summary>
        public bool tender;
        public int index;
        /// <summary>받는 쪽 — 참이면 일반 소방차(<c>Trucks</c>), 거짓이면 사다리차(<c>LadderTrucks</c>)의 순번.</summary>
        public bool toTruck;
        public int target;
        /// <summary>급수차의 둘째 · 셋째 상대(2026-12-23).</summary>
        public bool extra;
    }

    [Serializable]
    public sealed class CrewRecord
    {
        /// <summary>일반 소방차 순번.</summary>
        public int truck;
        public int state;
        public int building = -1;
        public bool ordered;
        public float injured, timer, idle;
        /// <summary>타러 오는 팀이 어디서 왔나(0 밖 · 1 낮은 건물 · 2 고층 · 2026-12-24) — 옛 저장은 0.</summary>
        public int boardFrom;
        /// <summary>물 채우러 간 팀이 다시 들어갈 건물 번호 + 1(0 = 없음 · 2026-12-24).</summary>
        public int resumePlusOne;
        public UnityEngine.Vector2 a, b, goalA, goalB;
    }

    [Serializable]
    public sealed class HydrantHoseRecord
    {
        /// <summary>0 = 일반 소방차 · 1 = 사다리차 · 2 = 급수차(각 목록의 순번).</summary>
        public int kind;
        public int index;
        public Vector2Int cell;
    }

    [Serializable]
    public sealed class HoseBlockRecord
    {
        /// <summary>끊은 급수차의 순번.</summary>
        public int tender;
        /// <summary>상대 — 0 = 일반 소방차 · 1 = 사다리차 · 3 = 소화전(cell).</summary>
        public int kind;
        public int index;
        public Vector2Int cell;
    }

    [Serializable]
    public sealed class WinterPreparationState
    {
        public int burnsRecoverInWinterYear;
        public int[] burnedCells = Array.Empty<int>();
        public List<PrescribedBurnPlanState> burnPlans = new();
        public List<UnitTrainingState> training = new();
        public List<VillageFacilityState> facilities = new();
    }

    [Serializable]
    public sealed class PrescribedBurnPlanState
    {
        public int crewSlot;
        public Vector2 position;
        public bool working;
        public float elapsedWorkSeconds;
        public Vector2Int[] remainingCells = Array.Empty<Vector2Int>();
    }

    [Serializable]
    public sealed class UnitTrainingState
    {
        public int kind;
        public int slot;
        public int level;
        public int effectiveLevel;
        public float finishesAtGameMinute;
    }

    [Serializable]
    public sealed class VillageFacilityState
    {
        public int kind;
        public Vector2Int cell;
    }

    /// <summary>이 저장이 어느 지도의 것인가 — 불러올 때 현재 빌드의 지도와 대 본다.</summary>
    [Serializable]
    public sealed class WorldState
    {
        public int mapSeed;
        public int gridWidth;
        public int gridHeight;

        /// <summary><see cref="Bushfire.Sim.FireGrid.MapSignature"/> — 연료 분포가 같은 지도인가.</summary>
        public int mapSignature;

        /// <summary><see cref="Bushfire.Sim.MapKind"/> 정수 — 숲(0 · 형식 6 이하는 전부 숲) · 도시(1). 지도는 시드와 이 값으로 다시 만든다.</summary>
        public int mapKind;

        /// <summary>도시 생성기 판(형식 8 · 2026-12-14) — 도시 지도만. 1 = 옛 격자 도시(형식 7 도시 저장) · 2 = 실제 도시 배치(v2). 숲은 0.</summary>
        public int cityGenerator;
    }

    /// <summary>달력과 판 번호. <c>phase</c>는 <see cref="MissionPhase"/> 정수 — Standby(0) · Report(2) · OffSeason(3)만 나온다.</summary>
    [Serializable]
    public sealed class CalendarState
    {
        /// <summary><see cref="Bushfire.Game.Season"/> 정수.</summary>
        public int season;

        public int year = 1;

        /// <summary>이 계절에서 흐른 게임 분. 여름 창(2,160분)은 판 사이에도 흘러 소모되므로 빠지면 해가 안 끝난다.</summary>
        public float clockGameMinutes;

        public int missionIndex;
        public int phase;

        /// <summary>발화 스트림의 시작 시드. 이어하기에서도 유지하며 정확한 위치는 ignitionRandom이 정한다.</summary>
        public int ignitionSeed;
        public float phaseClock;
        public bool armed = true;
        public RandomState ignitionRandom;
    }

    [Serializable]
    public sealed class GridCheckpointState
    {
        public float simulationSeconds;
        public float fireScale = 1f;
        public RandomState spotRandom;
    }

    /// <summary>정산 화면을 재계산 없이 재현하는 결과. 발화 대기/겨울에서는 기존 표시값도 함께 보존한다.</summary>
    [Serializable]
    public sealed class MissionCheckpointState
    {
        public bool arrived;
        public float fireScale = 1f;
        public int ignitionCount;
        public Vector2Int ignitionCell;
        public float arrivalGameMinutes = -1f;
        public MissionDifficulty difficulty;
        public bool contained;
        public float containedGameMinutes = -1f;
        public float reportGameMinutes;
        public float reportContainmentFraction;
        public MissionScore score;
        public float revenueTimeScaleMinutes = -1f;
        public bool revenueTimeScaleFromShadow;
        public bool hasFreshAlert;
        public float alertClickGameMinutes = -1f;
        public bool hasFirstCommand;
        public float firstCommandGameMinutes;
    }

    /// <summary>플레이어의 진행 — 포인트 셋과 상점 레벨. 셋 다 그대로 저장한다(파생 재계산은 float 누적 오차로 어긋난다).</summary>
    [Serializable]
    public sealed class ProfileState
    {
        public float points;
        public float lifetimePoints;
        public float spentPoints;
        public List<LevelEntry> levels = new();
        public List<Vector2Int> garages = new();
        public int[] truckStations = Array.Empty<int>();
        public List<AirStationRecord> airStations = new();
        public List<AircraftHomeRecord> aircraftHomes = new();
    }

    [Serializable]
    public sealed class AirStationRecord
    {
        public int id;
        public int kind;
        public Vector2Int cell;
    }

    [Serializable]
    public sealed class AircraftHomeRecord
    {
        public int kind;
        public int ordinal;
        public int station;
    }

    /// <summary>상점 품목 하나의 레벨. <c>name</c>은 사람이 파일을 열어 볼 때를 위한 것 — 읽을 때는 <c>kind</c>만 쓴다.</summary>
    [Serializable]
    public sealed class LevelEntry
    {
        public int kind;
        public string name = "";
        public int level;
    }

    /// <summary>한 해 장부(<see cref="YearLedger"/>). 해 중간 저장이 일상이므로 저장에 들어간다.</summary>
    [Serializable]
    public sealed class LedgerState
    {
        public int fires;
        public int lostCells;
        public int crewDeaths;
        public float earnedPoints;

        /// <summary>장부가 열린 때의 <see cref="ProfileState.spentPoints"/>. 한 해 동안 쓴 돈 = 지금 − 이 값.</summary>
        public float spentAtOpen;

        /// <summary>장부가 열린 때의 상점 레벨. 「산 것」 = 닫을 때 레벨과의 차이.</summary>
        public List<LevelEntry> levelsAtOpen = new();
    }
}
