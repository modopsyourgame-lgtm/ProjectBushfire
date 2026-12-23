using Bushfire.Diagnostics;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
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

        /// <summary>파일이 있나. 진행 중인 백그라운드 저장이 있으면 끝난 뒤에 본다(첫 저장을 쓰는 중이면 아직 없다고 답하지 않게).</summary>
        public static bool Exists { get { WaitForBackgroundSaves(); return File.Exists(SavePath); } }

        /// <summary>
        /// 저장한다(이 프레임에 끝낸다). 실패하면 예외 — 부르는 쪽이 잡아 화면에 알린다(자동 저장이 조용히 실패하면 안 된다).
        /// 진행 중인 백그라운드 저장이 있으면 그것이 끝난 뒤에 쓴다 — 늦게 끝난 백그라운드 저장이 이 저장을 덮지 않게.
        /// </summary>
        public static void Save(GameSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            WaitForBackgroundSaves();
            string path = SavePath;
            string json;
            using (LongFrameRecorder.Measure(LongFrameSection.SaveJson))
                json = Serialize(snapshot);
            using var fileTiming = LongFrameRecorder.Measure(LongFrameSection.SaveIO);
            WriteJson(json, path);
        }

        /// <summary>
        /// 스냅숏을 JSON으로 바꾸고 다시 읽어 검증한다. Unity 객체 · 긴 프레임 기록기를 안 건드려 <b>백그라운드 스레드에서 불러도 된다</b>
        /// (<c>JsonUtility.ToJson/FromJson</c>은 백그라운드 스레드에서 쓸 수 있다).
        /// </summary>
        public static string Serialize(GameSnapshot snapshot)
        {
            string json = JsonUtility.ToJson(snapshot, prettyPrint: true);
            LoadResult validation = Parse(json);
            if (!validation.Ok) throw new InvalidDataException("저장할 상태를 검증하지 못했다: " + validation.Message);
            return json;
        }

        /// <summary>
        /// 검사 전용 — 0보다 크면 임시 파일을 절반 쓴 뒤 이만큼 멈춘다. 「저장 도중 꺼져도 기존 저장이 남는가」를 실제 강제 종료로 재려고
        /// 자체 검사 <c>save-interrupt</c>만 건다. 평소에는 0이다.
        /// </summary>
        public static int TestPartialWritePauseMs;

        /// <summary>
        /// JSON을 임시 파일(<c>.tmp</c>)에 다 쓴 뒤 바꿔 끼운다 — 쓰는 도중 프로세스가 죽어도 이전 저장이 온전하다. 이전 저장은 한 세대 .bak으로
        /// 남긴다(읽기 실패 · 형식 불일치 · 보정된 불러오기 뒤의 자동 저장이 원본을 백업 없이 덮어쓰지 않게). 경로는 부르는 쪽이 메인 스레드에서 정해
        /// 넘긴다(<c>Application.persistentDataPath</c>는 메인 스레드에서 읽는다). 백그라운드 스레드에서 불러도 된다.
        /// </summary>
        public static void WriteJson(string json, string path)
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    int pause = TestPartialWritePauseMs;
                    int half = pause > 0 ? bytes.Length / 2 : bytes.Length;
                    stream.Write(bytes, 0, half);
                    if (pause > 0) { stream.Flush(true); Thread.Sleep(pause); }
                    stream.Write(bytes, half, bytes.Length - half);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
                else File.Move(tmp, path);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 정리 실패는 원래 예외를 가리지 않는다 */ }
                throw;
            }
        }

        // ── 백그라운드 저장 (2026-12-11 사용자 결정 · M3 정리 판단 목록 5) ──────────────────────────
        // 메인 스레드는 스냅숏만 만든다(GameSession.Capture — 새 객체만 담는 복사). JSON · 검증 · 파일 쓰기는 백그라운드 작업 하나가 한다.
        // 한 번에 하나만 쓴다: 쓰는 중에 또 요청되면 그 요청을 대기 칸에 두고, 대기 칸에 이미 있으면 최신 것으로 바꾼다(끝난 뒤 최신 스냅숏으로 한 번).
        // 결과(성공 · 실패)는 메인 스레드가 PumpBackgroundSaves로 받아 부른 쪽 콜백을 부른다 — 화면 알림은 메인 스레드에서만.

        private static readonly object backgroundGate = new();
        private static GameSnapshot queuedSnapshot;
        private static string queuedPath;
        private static List<Action<Exception>> queuedCallbacks = new();
        private static Task backgroundWriter;
        private static readonly ConcurrentQueue<(List<Action<Exception>> callbacks, Exception error)> finishedSaves = new();

        /// <summary>백그라운드 저장이 쓰는 중이거나 기다리는 것이 있나.</summary>
        public static bool BackgroundSaveBusy { get { lock (backgroundGate) return backgroundWriter != null; } }

        /// <summary>대기 칸에서 더 새로운 요청에 밀려 따로 쓰지 않은 스냅숏 수(검사용 누계).</summary>
        public static int BackgroundSavesSuperseded { get; private set; }

        /// <summary>
        /// 백그라운드에서 저장한다. <paramref name="completed"/>는 쓰기가 끝난 뒤(대기 칸에서 밀렸으면 그것을 대신 쓴 저장이 끝난 뒤)
        /// <see cref="PumpBackgroundSaves"/> · <see cref="WaitForBackgroundSaves"/>를 부른 메인 스레드에서 불린다. 실패면 예외가 넘어온다.
        /// </summary>
        public static void SaveInBackground(GameSnapshot snapshot, Action<Exception> completed)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            string path = SavePath;   // 메인 스레드에서 정한다
            lock (backgroundGate)
            {
                if (queuedSnapshot != null) BackgroundSavesSuperseded++;
                queuedSnapshot = snapshot;
                queuedPath = path;
                if (completed != null) queuedCallbacks.Add(completed);
                backgroundWriter ??= Task.Run(WriteQueuedSaves);
            }
        }

        private static void WriteQueuedSaves()
        {
            while (true)
            {
                GameSnapshot snapshot; string path; List<Action<Exception>> callbacks;
                lock (backgroundGate)
                {
                    if (queuedSnapshot == null) { backgroundWriter = null; return; }
                    snapshot = queuedSnapshot; path = queuedPath; callbacks = queuedCallbacks;
                    queuedSnapshot = null; queuedPath = null; queuedCallbacks = new List<Action<Exception>>();
                }
                Exception error = null;
                try { WriteJson(Serialize(snapshot), path); }
                catch (Exception e) { error = e; }
                finishedSaves.Enqueue((callbacks, error));
            }
        }

        /// <summary>끝난 백그라운드 저장의 콜백을 부른다 — 메인 스레드에서 프레임마다(<c>AutoSaver.Pump</c>).</summary>
        public static void PumpBackgroundSaves()
        {
            while (finishedSaves.TryDequeue(out var done))
                foreach (Action<Exception> callback in done.callbacks) callback(done.error);
        }

        /// <summary>
        /// 진행 중 · 대기 중인 백그라운드 저장이 다 끝날 때까지 기다린 뒤 콜백을 부른다. 게임 종료 · 타이틀 복귀 · 불러오기 · 즉시 저장 앞에서 부른다.
        /// 메인 스레드에서만 부른다.
        /// </summary>
        public static void WaitForBackgroundSaves()
        {
            while (true)
            {
                Task writer;
                lock (backgroundGate) writer = backgroundWriter;
                if (writer == null) break;
                try { writer.Wait(); } catch (AggregateException) { /* 결과는 finishedSaves로 온다 */ }
            }
            PumpBackgroundSaves();
        }

        /// <summary>읽는다. 파일이 없으면 <c>Missing</c>, 못 읽으면 <c>Corrupt</c>, 더 새로운 형식이면 <c>TooNew</c>. 예외는 안 던진다.
        /// 진행 중인 백그라운드 저장이 있으면 끝난 뒤에 읽는다.</summary>
        public static LoadResult TryLoad()
        {
            WaitForBackgroundSaves();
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
            snapshot.buildings ??= new BuildingFiresState();
            snapshot.buildings.heights ??= Array.Empty<int>();
            snapshot.buildings.hydrants ??= Array.Empty<int>();
            snapshot.buildings.changed ??= new System.Collections.Generic.List<BuildingRecord>();
            snapshot.buildings.incidents ??= new System.Collections.Generic.List<BuildingIncidentState>();

            Migrate(snapshot);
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
                // 형식 6의 구역 해금 값(openedRegionMask)은 2026-12-12 구역 잠금을 없애며 안 읽는다 — JSON에 있어도 버린다.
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
            if (snapshot.version < 7)
            {
                // 형식 6 이하는 전부 숲 지도다(world.mapKind 0). 숲 지도로 읽고 마을 건물(건물 연료 칸)에 건물 불을 붙인다 —
                // 저장된 건물 상태가 없으니 전부 멀쩡한 채로 시작한다. 산불은 헬기 · 고정익을 지금 가졌으면 열린 채로(알림 없이).
                snapshot.buildings = new BuildingFiresState();
                foreach (LevelEntry entry in snapshot.profile.levels)
                    if (entry != null && entry.level > 0 && Enum.IsDefined(typeof(UpgradeKind), entry.kind) &&
                        PlayerProfile.IsAircraftItem((UpgradeKind)entry.kind))
                        snapshot.wildfireUnlocked = true;
            }
            if (snapshot.version < 8)
            {
                // 형식 8(2026-12-14 · 도시 생성기 v2): 차고 후보가 최대 8곳이 되어 항공 기지 번호가 5~ → 9~로 밀렸다.
                // 옛 저장의 항공 기지 번호와 항공기 소속을 같은 만큼 옮긴다. 도시 생성기 판이 없는 옛 도시 저장(형식 7)은 v1으로 다시 만든다.
                int shift = FireStation.FirstAirStation - FireStation.LegacyFirstAirStation;
                foreach (AirStationRecord station in snapshot.profile.airStations)
                    if (station != null && station.id >= FireStation.LegacyFirstAirStation) station.id += shift;
                foreach (AircraftHomeRecord home in snapshot.profile.aircraftHomes)
                    if (home != null && home.station >= FireStation.LegacyFirstAirStation) home.station += shift;
                if (snapshot.world.mapKind == (int)MapKind.City && snapshot.world.cityGenerator <= 0) snapshot.world.cityGenerator = 1;
            }
            // 형식 10(2026-12-20 · 사다리차 · 초고층 불): 옮길 것이 없다 — 옛 저장에는 사다리차 레벨이 없고(0대) 타는 건물의 불 층은
            // 필드 기본값 0을 불러오기가 1층으로 읽는다(BuildingFires.ImportState).
            if (snapshot.version < 11) snapshot.returnFires = new();   // 형식 11(2026-12-22 · 돌아갈 불) — 옛 저장에는 없다
            snapshot.returnFires ??= new();
            if (snapshot.version < 13) snapshot.supplyOrders = new();   // 형식 13(2026-12-23 · 대주기 지정) — 옛 저장에는 없다
            snapshot.supplyOrders ??= new();
            snapshot.version = GameSnapshot.CurrentVersion;
        }
    }
}
