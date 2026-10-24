using System;
using System.Collections.Generic;

namespace Bushfire.Game
{
    /// <summary>
    /// 저장 파일 한 벌 — <b>저장 대상 목록의 유일한 정의</b>다. 캡처(<see cref="GameSession.Capture"/>), 적용
    /// (<see cref="GameSession.Apply"/>), 왕복 검사(<c>Probe Save Roundtrip</c>)가 전부 이 클래스의 필드를 읽고
    /// 쓴다 — 목록을 다른 데서 따로 적지 않는다(「같은 사실을 두 곳에서 계산하지 말 것」).
    ///
    /// <b>「판을 넘어 유지되는 것」만 담는다.</b> 판마다 새로 만들어지거나(유닛 · 격자의 화재 흔적 · 점수 · 난이도) 다른
    /// 상태에서 파생되는 것(<c>PlayerProfile.CurrentYear</c> · 능력치 접근자 · <c>FirebreakCount</c>)은 안 담는다.
    /// 난수 스트림(<c>Mission.rng</c> · <c>FireGrid.spotRng</c>)은 <c>System.Random</c>이라 중간 상태를 저장할 수 없고,
    /// 이어하기 때 발화 시드를 새로 뽑으므로 저장하지 않는다 — <see cref="CalendarState.ignitionSeed"/>는 기록용이다.
    ///
    /// <b>형식은 <see cref="version"/>이 정한다.</b> 필드를 더하면 <c>CurrentVersion</c>을 올리고
    /// <see cref="SaveService"/>에 옛 버전을 읽는 길을 둔다. <c>JsonUtility</c>는 사전 · 다형성 · 배열 속 배열을 못
    /// 쓰므로 상점 레벨은 (kind, level) 목록으로 담는다(열거형은 정수 — 프로젝트 규칙 4: 끝에만 추가).
    /// </summary>
    [Serializable]
    public sealed class GameSnapshot
    {
        /// <summary>지금 코드가 쓰는 형식 번호. 이보다 큰 파일은 읽지 않는다(더 새로운 판이 쓴 것).</summary>
        public const int CurrentVersion = 1;

        public int version = CurrentVersion;

        /// <summary>저장한 시각(UTC, ISO 8601). 이어하기 줄에 보이는 용도 — 게임 규칙은 안 읽는다.</summary>
        public string savedAtUtc = "";

        /// <summary>저장한 빌드의 <c>Application.version</c>. 기록용.</summary>
        public string appVersion = "";

        public WorldState world = new();
        public CalendarState calendar = new();
        public ProfileState profile = new();
        public LedgerState ledger = new();

        /// <summary>방화선이 깔린 셀의 인덱스(<c>y × 격자 폭 + x</c>), 오름차순. 판을 넘어 남는 유일한 지도 변경분.</summary>
        public int[] firebreaks = Array.Empty<int>();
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

        /// <summary>저장 시점 Play의 발화 시드. <b>기록용</b> — 이어하기는 새 시드를 뽑는다.</summary>
        public int ignitionSeed;
    }

    /// <summary>플레이어의 진행 — 포인트 셋과 상점 레벨. 셋 다 그대로 저장한다(파생 재계산은 float 누적 오차로 어긋난다).</summary>
    [Serializable]
    public sealed class ProfileState
    {
        public float points;
        public float lifetimePoints;
        public float spentPoints;
        public List<LevelEntry> levels = new();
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
