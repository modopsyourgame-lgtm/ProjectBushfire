using Bushfire.Diagnostics;
using System;
using System.IO;
using System.Text;
using System.Collections;
using System.Reflection;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Game
{
    public enum LoadStatus
    {
        /// <summary>읽었고 쓸 수 있다.</summary>
        Ok,
        /// <summary>저장 파일이 없다 — 이어하기를 잠근다.</summary>
        Missing,
        /// <summary>파일은 있는데 못 읽는다(깨졌거나 필수 값이 비었다) — 이어하기를 잠그고 이유를 보인다.</summary>
        Corrupt,
        /// <summary>더 새로운 빌드가 쓴 형식이다 — 이 빌드는 읽지 않는다(덮어쓰면 새 빌드의 저장을 망친다).</summary>
        TooNew,
    }

    /// <summary><see cref="SaveService.TryLoad"/>의 결과. <see cref="Snapshot"/>은 <see cref="Status"/>가 <c>Ok</c>일 때만 있다.</summary>
    public readonly struct LoadResult
    {
        public readonly LoadStatus Status;
        public readonly GameSnapshot Snapshot;
        public readonly string Message;

        public LoadResult(LoadStatus status, GameSnapshot snapshot, string message)
        {
            Status = status; Snapshot = snapshot; Message = message;
        }

        public bool Ok => Status == LoadStatus.Ok;
    }

    /// <summary>
    /// 저장 파일 한 벌의 읽기와 쓰기. <b>슬롯은 하나</b>(<c>save.json</c>)이고 자동 저장이 이 파일을 덮어쓴다.
    ///
    /// <b>쓰기는 임시 파일에 쓴 뒤 바꿔 끼운다</b> — 쓰는 도중 프로세스가 죽어도 이전 저장이 온전하다.
    /// 읽기는 어떤 실패든 예외를 밖으로 안 던지고 <see cref="LoadStatus"/>로 말한다(이어하기 버튼이 그것으로 잠긴다).
    ///
    /// <b>위치는 <see cref="Directory"/> 하나</b>다. 평소에는 <c>Application.persistentDataPath</c>
    /// (<c>%USERPROFILE%\AppData\LocalLow\&lt;회사&gt;\&lt;제품&gt;</c>, 에디터와 빌드가 같은 폴더를 쓴다 — 에디터에서 만든 저장이
    /// 빌드에서 보이는 이유이자 형식 번호가 필요한 이유다). 프로브 · 자동 검사는 <see cref="DirectoryOverride"/>로 임시 폴더를
    /// 넣어 실제 저장을 덮어쓰지 않는다. 회사 · 제품 이름(ProjectSettings)을 바꾸면 이 폴더가 바뀌어 기존 저장이 고아가 된다.
    /// </summary>
    public static class SaveService
    {
        public const string SaveFileName = "save.json";

        /// <summary>테스트 훅 — null이 아니면 이 폴더를 쓴다(프로브 · 플레이어 자동 검사). 게임 코드는 건드리지 않는다.</summary>
        public static string DirectoryOverride { get; set; }

        public static string Directory =>
            string.IsNullOrEmpty(DirectoryOverride) ? Application.persistentDataPath : DirectoryOverride;

        public static string SavePath => Path.Combine(Directory, SaveFileName);

        public static bool Exists => File.Exists(SavePath);

        /// <summary>저장한다. 실패하면 예외 — 부르는 쪽이 잡아 화면에 알린다(자동 저장이 조용히 실패하면 안 된다).</summary>
        public static void Save(GameSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            using (LongFrameRecorder.Measure(LongFrameSection.SaveIO))
                System.IO.Directory.CreateDirectory(Directory);
            string path = SavePath;
            string tmp = path + ".tmp";
            string json;
            using (LongFrameRecorder.Measure(LongFrameSection.SaveJson))
            {
                json = JsonUtility.ToJson(snapshot, prettyPrint: true);
                LoadResult validation = Parse(json);
                if (!validation.Ok) throw new InvalidDataException("저장할 상태를 검증하지 못했다: " + validation.Message);
            }

            using var fileTiming = LongFrameRecorder.Measure(LongFrameSection.SaveIO);
            try
            {
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                // 이전 저장은 한 세대 .bak으로 남긴다 — 읽기 실패 · 형식 불일치 · 보정된 불러오기(최대 레벨로 자름 · 방화선 버림) 뒤의
                // 자동 저장이 원본을 백업 없이 덮어쓰지 않게.
                if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
                else File.Move(tmp, path);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 정리 실패는 원래 예외를 가리지 않는다 */ }
                throw;
            }
        }

        /// <summary>읽는다. 파일이 없으면 <c>Missing</c>, 못 읽으면 <c>Corrupt</c>, 더 새로운 형식이면 <c>TooNew</c>. 예외는 안 던진다.</summary>
        public static LoadResult TryLoad()
        {
            string path = SavePath;
            if (!File.Exists(path)) return new LoadResult(LoadStatus.Missing, null, "저장 파일이 없다.");

            string json;
            try { json = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception e) { return new LoadResult(LoadStatus.Corrupt, null, $"저장 파일을 읽을 수 없다: {e.Message}"); }

            return Parse(json);
        }

        /// <summary>JSON 문자열을 스냅샷으로. 왕복 프로브가 파일 없이 형식만 검사할 수 있게 분리했다.</summary>
        public static LoadResult Parse(string json)
        {
            GameSnapshot snapshot;
            try { snapshot = JsonUtility.FromJson<GameSnapshot>(json); }
            catch (Exception e) { return new LoadResult(LoadStatus.Corrupt, null, $"저장 파일 형식이 깨졌다: {e.Message}"); }

            if (snapshot == null)
                return new LoadResult(LoadStatus.Corrupt, null, "저장 파일이 비어 있다.");

            if (snapshot.version > GameSnapshot.CurrentVersion)
                return new LoadResult(LoadStatus.TooNew, null,
                    $"더 새로운 버전(형식 {snapshot.version})이 만든 저장이다. 이 빌드는 형식 {GameSnapshot.CurrentVersion}까지 읽는다.");

            if (snapshot.version < 1)
                return new LoadResult(LoadStatus.Corrupt, null, "저장 파일에 형식 번호가 없다.");

            // 필수 덩어리가 비었으면 깨진 파일이다(JsonUtility는 없는 필드를 조용히 기본값으로 채운다).
            if (snapshot.world == null || snapshot.calendar == null || snapshot.profile == null || snapshot.ledger == null)
                return new LoadResult(LoadStatus.Corrupt, null, "저장 파일에 필수 항목이 없다.");

            if (snapshot.world.gridWidth <= 0 || snapshot.world.gridHeight <= 0
                || (long)snapshot.world.gridWidth * snapshot.world.gridHeight > 1000000 || snapshot.calendar.year < 1
                || !Enum.IsDefined(typeof(Season), snapshot.calendar.season)
                || !Enum.IsDefined(typeof(MissionPhase), snapshot.calendar.phase)
                || snapshot.calendar.phase == (int)MissionPhase.Active || snapshot.calendar.missionIndex < 0)
                return new LoadResult(LoadStatus.Corrupt, null, "저장 파일의 값이 비정상이다.");

            // 비유한 float(NaN · ∞)은 Mathf.Max/Clamp를 그대로 통과해 시계 · 포인트를 망가뜨린다 — 읽는 문에서 깨진 파일로 막는다.
            if (!Finite(snapshot.calendar.clockGameMinutes) || !Finite(snapshot.profile.points) || !Finite(snapshot.profile.lifetimePoints)
                || !Finite(snapshot.profile.spentPoints) || !Finite(snapshot.ledger.earnedPoints) || !Finite(snapshot.ledger.spentAtOpen))
                return new LoadResult(LoadStatus.Corrupt, null, "저장 파일에 비정상 숫자(NaN/무한)가 있다.");

            snapshot.firebreaks ??= Array.Empty<int>();
            snapshot.profile.levels ??= new System.Collections.Generic.List<LevelEntry>();
            snapshot.profile.garages ??= new System.Collections.Generic.List<UnityEngine.Vector2Int>();
            snapshot.profile.truckStations ??= Array.Empty<int>();
            snapshot.ledger.levelsAtOpen ??= new System.Collections.Generic.List<LevelEntry>();

            Migrate(snapshot);
            if (!GameSnapshot.IsValidOpenedRegionMask(snapshot.openedRegionMask))
                return new LoadResult(LoadStatus.Corrupt, null, "저장된 구역 해금 상태가 비정상이다.");
            if (snapshot.pendingYear != null)
            {
                // JsonUtility는 null인 일반 클래스를 기본값 객체로 되살릴 수 있다. 연차 0은 '미확인 결과 없음'이다.
                if (snapshot.pendingYear.Year == 0) snapshot.pendingYear = null;
                else if (snapshot.pendingYear.Year < 0)
                    return new LoadResult(LoadStatus.Corrupt, null, "저장된 한 해 결과의 연차가 비정상이다.");
                else snapshot.pendingYear.Purchases ??= new System.Collections.Generic.List<PurchaseLine>();
            }
            if (snapshot.grid == null || snapshot.mission == null || !FiniteFields(snapshot)
                || snapshot.calendar.clockGameMinutes < 0f || snapshot.calendar.phaseClock < 0f
                || snapshot.grid.simulationSeconds < 0f || snapshot.grid.fireScale <= 0f
                || !CheckpointRandom.IsValid(snapshot.calendar.ignitionRandom)
                || !CheckpointRandom.IsValid(snapshot.grid.spotRandom))
                return new LoadResult(LoadStatus.Corrupt, null, "저장 파일의 시계·난수·결과 상태가 비정상이다.");

            long cells = (long)snapshot.world.gridWidth * snapshot.world.gridHeight;
            foreach (int index in snapshot.firebreaks)
                if (index < 0 || index >= cells)
                    return new LoadResult(LoadStatus.Corrupt, null, "저장된 방화선 위치가 지도 범위를 벗어났다.");
            foreach (int index in snapshot.winter.burnedCells)
                if (index < 0 || index >= cells)
                    return new LoadResult(LoadStatus.Corrupt, null, "계획 소각 위치가 지도 범위를 벗어났다.");
            return new LoadResult(LoadStatus.Ok, snapshot, "");
        }

        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        // 결과 자료형의 float 목록을 별도로 복사하지 않는다. 새 결과 필드도 같은 검사를 자동으로 지난다.
        private static bool FiniteFields(object value)
        {
            if (value == null) return true;
            if (value is float single) return Finite(single);
            if (value is double number) return !double.IsNaN(number) && !double.IsInfinity(number);
            Type type = value.GetType();
            if (type.IsPrimitive || type.IsEnum || value is string) return true;
            if (value is IEnumerable sequence)
            {
                foreach (object item in sequence) if (!FiniteFields(item)) return false;
                return true;
            }
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
                if (!field.IsNotSerialized && !FiniteFields(field.GetValue(value))) return false;
            return true;
        }

        /// <summary>
        /// 형식 1의 난수·정산을 안전한 초기값으로 채운다. 형식 1·2의 차고와 배정은 빈 목록에서 시작한다. <b>필드를 더하거나 뜻을 바꿀 때</b> 여기에
        /// <c>if (s.version &lt; 2) { … s.version = 2; }</c>를 쌓는다 — 옛 파일이 새 빌드에서 이어하기가 되어야 한다.
        /// </summary>
        private static void Migrate(GameSnapshot snapshot)
        {
            if (snapshot.version == 1)
            {
                snapshot.migratedFromVersion1 = true;
                snapshot.calendar.phaseClock = 0f;
                snapshot.calendar.armed = snapshot.calendar.phase == (int)MissionPhase.Standby;
                snapshot.calendar.ignitionRandom = new CheckpointRandom(snapshot.calendar.ignitionSeed).ExportState();
                snapshot.grid = new GridCheckpointState { spotRandom = new CheckpointRandom(9137).ExportState() };
                snapshot.mission = new MissionCheckpointState();
                snapshot.pendingYear = null;
            }
            if (snapshot.version < 3)
            {
                snapshot.profile.garages.Clear();
                snapshot.profile.truckStations = Array.Empty<int>();
            }
            if (snapshot.version < 4)
            {
                // Keep owned aircraft. Missing assignments mean they are waiting for a suitable facility.
                snapshot.profile.airStations = new();
                snapshot.profile.aircraftHomes = new();
            }
            snapshot.profile.airStations ??= new();
            snapshot.profile.aircraftHomes ??= new();
            if (snapshot.version < 5) snapshot.winter = new WinterPreparationState();
            snapshot.winter ??= new WinterPreparationState();
            snapshot.winter.burnedCells ??= Array.Empty<int>();
            snapshot.winter.burnPlans ??= new();
            snapshot.winter.training ??= new();
            snapshot.winter.facilities ??= new();
            if (snapshot.version < 6)
            {
                snapshot.openedRegionMask = 0;
                if (snapshot.calendar.season == (int)Season.OffSeason)
                {
                    // Keep the relative progress of winter (480 → 160) and training (240 → 80).
                    const float oldMinutesPerNewMinute = 3f;
                    snapshot.calendar.clockGameMinutes /= oldMinutesPerNewMinute;
                    foreach (UnitTrainingState course in snapshot.winter.training)
                        if (course != null && course.finishesAtGameMinute > 0f)
                            course.finishesAtGameMinute /= oldMinutesPerNewMinute;
                }
            }
            snapshot.version = GameSnapshot.CurrentVersion;
        }
    }
}
