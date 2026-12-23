using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.SceneManagement;
using Bushfire.Game;

namespace Bushfire
{
    /// <summary>
    /// <b>게임 껍데기(M1)</b> — 타이틀 · 일시정지 메뉴(Esc) · 설정 · 한 해 결과 · 자동 저장/불러오기의 화면 쪽 글루.
    /// <c>FireSimRunner</c>의 <c>partial</c>이다: 격자 · 카메라 · 입력 상태가 private이라 접근자 없이 쓰려고 갈랐다.
    ///
    /// <b>저장 로직은 여기 없다.</b> 무엇을 저장하는지는 <see cref="GameSnapshot"/> 한 곳, 어떻게 담고 되돌리는지는
    /// <see cref="GameSession"/>, 파일은 <see cref="SaveService"/>다. 여기는 「언제 저장하고 어느 버튼이 무엇을 부르는가」뿐이다.
    ///
    /// <b>화면은 IMGUI다</b>(프로젝트 전체가 그렇다 — Canvas · EventSystem · 한글 TMP 폰트 없이 동작한다). 새 메뉴만
    /// <c>GUI.matrix</c>로 해상도에 맞춰 키운다(기존 HUD는 안 건드린다).
    /// </summary>
    public partial class FireSimRunner
    {
        private enum ShellMode
        {
            /// <summary>타이틀. 시뮬은 얼어 있고 지도만 배경으로 보인다.</summary>
            Title,
            /// <summary>게임 중.</summary>
            Playing,
            /// <summary>Esc 일시정지 메뉴. 시뮬이 얼어 있다.</summary>
            Paused,
            /// <summary>한 해가 끝나 결과를 보는 중. 새 해의 첫 불은 armed 상태라 시뮬을 얼려야 한다.</summary>
            YearResult,
        }

        private ShellMode shellMode = ShellMode.Title;
        private bool settingsOpen;
        private bool confirmNewGame;
        private bool settingsDirty;
        private bool quitCheckpointSaved;
        private Vector2 yearPurchasesScroll;

        /// <summary>
        /// 자동 저장 규칙(Game/AutoSaver.cs) — 프로브가 같은 클래스를 지난다. <c>Enabled</c>는 타이틀 · 개발용 시작에서 꺼져 있다:
        /// 개발용 시작(소지금 · 미션 번호를 임의로 정한 상태)이 실제 저장을 덮으면 안 된다.
        /// </summary>
        private AutoSaver autoSaver;

        private string titleMessage = "";

        /// <summary>타이틀이 보여 줄 저장 상태(읽기 결과 캐시). 이어하기 버튼이 이것으로 잠긴다.</summary>
        private LoadResult titleSave;

        private YearSummary yearSummary;

        private string toastText = "";
        private float toastUntil;
        private bool toastError;

        private float shellScale = 1f;
        private GUIStyle shTitle, shHeading, shButton, shLabel, shSmall, shCenter, shTiny;

        /// <summary>에디터 · 개발 빌드의 개발 키와 진단 기능. 개발용 시작 설정은 타이틀에 표시하지 않는다.</summary>
        private static bool DevToolsAvailable => Application.isEditor || Debug.isDebugBuild;

        /// <summary>테스트 시작 설정은 개발자가 인스펙터 메뉴로만 연다. 타이틀의 네 버튼에는 섞지 않는다.</summary>
        [ContextMenu("개발/테스트 시작 설정 열기")]
        private void OpenDeveloperStartSettings()
        {
            if (!Application.isPlaying || !DevToolsAvailable || !showStartScreen || session == null || shellMode != ShellMode.Title) return;
            startScreenOpen = true;
            settingsOpen = false;
            confirmNewGame = false;
        }

        /// <summary>셸 화면(또는 개발용 시작 화면)이 떠 있어 게임 입력 · 시뮬이 막혀야 하는가.</summary>
        private bool ShellBlocksGame => shellMode != ShellMode.Playing || startScreenOpen;

        // ── 시작 ───────────────────────────────────────────────────

        /// <summary>
        /// 세션보다 <b>먼저</b>: 명령행 덮어쓰기(저장 폴더) → 설정 파일 → 볼륨 · 화면 모드. 플레이어 자체 검사가
        /// 실제 저장을 건드리지 않게 하려면 경로가 세션 · 설정보다 먼저 정해져야 한다.
        /// </summary>
        private void InitShellSettings()
        {
            ApplyCommandLineOverrides();
            SelfTestPrepare();   // -m1selftest가 있을 때만: 계절 · 판을 메모리 안에서 줄인다
            UserSettings.Load().Apply();
            SelfTestApplyCommandLineScreen();   // -m1selftest + -screen-width/-height면 명령행 해상도(창)가 설정을 이긴다
            PerformancePrepare();
        }

        /// <summary>세션이 만들어진 뒤: 타이틀 상태로 시작하고 체크포인트를 자동 저장에 묶는다.</summary>
        private void InitShell()
        {
            shellMode = ShellMode.Title;
            startScreenOpen = false;
            settingsOpen = false;
            confirmNewGame = false;
            ApplyDefaultSpeed();

            autoSaver = new AutoSaver(session) { Enabled = false, Background = true };   // 타이틀에서는 저장하지 않는다 · 체크포인트 저장은 백그라운드
            autoSaver.Saved += reason =>
            {
                ShowShellToast("자동 저장됨");
                Debug.Log($"[저장] 자동 저장 — {reason} · {mission.Season.Year}년차 {mission.Season.Name}");
            };
            autoSaver.Failed += e =>
            {
                Debug.LogError($"[저장] 실패: {e}");
                ShowShellToast($"저장하지 못했다: {e.Message}", error: true);
            };
            RefreshTitleSave();

            if (OpenM3Launch()) return;
            OpenGarageCheck();
            OpenM3Check();
            SelfTestStart();   // -m1selftest가 있을 때만
            StartIgnitionProfile();
            StartLauncherIgnitionCapture();
            PerformanceStart();
        }

        private void OpenM3Check()
        {
            if (string.IsNullOrEmpty(SaveService.DirectoryOverride)) return;
            string[] args = Environment.GetCommandLineArgs();
            if (Array.IndexOf(args, "-m3newgame") >= 0 && !SaveService.Exists)
            {
                StartNewGame();
                Debug.Log("[M3 확인] 새 게임 · 튜토리얼 시작");
            }
            else if (Array.IndexOf(args, "-m3winter") >= 0 && titleSave.Ok &&
                titleSave.Snapshot.calendar.phase == (int)MissionPhase.OffSeason)
            {
                ContinueGame();
                Debug.Log($"[M3 확인] {mission.Season.Year}년차 겨울 · 대원 {unitManager.Crews.Count} · 불도저 {unitManager.Dozers.Count} · 소방차 {unitManager.Trucks.Count} · {profile.Points:N0}점");
            }
        }

        private void OpenGarageCheck()
        {
            string[] args = Environment.GetCommandLineArgs();
            bool airCheck = Array.IndexOf(args, "-aircheck") >= 0;
            bool fireCheck = Array.IndexOf(args, "-firecheck") >= 0;
            if ((!airCheck && !fireCheck && Array.IndexOf(args, "-garagecheck") < 0) ||
                string.IsNullOrEmpty(SaveService.DirectoryOverride) || !titleSave.Ok) return;

            var phase = (MissionPhase)titleSave.Snapshot.calendar.phase;
            if (phase is not (MissionPhase.Report or MissionPhase.Standby)) return;

            ContinueGame();
            if (shellMode != ShellMode.Playing) return;

            if (fireCheck && mission.Phase == MissionPhase.Standby)
            {
                OpenFireAppearanceCheck();
                return;
            }

            if (airCheck && mission.Phase == MissionPhase.Standby)
            {
                Debug.Log($"[항공 기지 확인] {mission.Season.Year}년 차 발화 대기 · 일시정지 · 보유 {profile.Points:N0}점");
                return;
            }

            if (mission.Phase == MissionPhase.Report)
            {
                OpenShop(manageStations: true);
                Debug.Log($"[차고 확인] 기지 관리 열림 · 후보지 {session.GarageSites.Count}곳 · 보유 {profile.Points:N0}점");
            }
            else if (mission.Phase == MissionPhase.Standby)
            {
                if (unitManager.Stations.Count > 1) FocusOnGarage(unitManager.Stations[1]);
                paused = false;
                Debug.Log($"[차고 확인] 출동 대기 · 소방서 {profile.Garages.Count}곳 · 보유 {profile.Points:N0}점");
            }
        }

        private void RefreshTitleSave() => titleSave = SaveService.TryLoad();

        /// <summary>설정의 기본 배속을 건다(새 게임 · 이어하기가 시작할 때). 4배속 이상에서 명령하면 1x로 떨어지는 규칙은 그대로다.</summary>
        private void ApplyDefaultSpeed()
        {
            winterFastForwardSelected = false;
            int last = timeScaleOptions != null && timeScaleOptions.Length > 0 ? timeScaleOptions.Length - 1 : 0;
            timeScaleIndex = Mathf.Clamp(UserSettings.Current.defaultTimeScaleIndex, 0, last);
            paused = false;
        }

        // ── Esc ────────────────────────────────────────────────────

        /// <summary>Esc를 셸이 쓰는가. 쓰면 참 — 호출한 쪽은 이 프레임의 나머지 키 처리를 하지 않는다.</summary>
        private bool HandleEscape()
        {
            switch (shellMode)
            {
                case ShellMode.Title:
                    if (settingsOpen) CloseSettings();
                    else if (startScreenOpen) startScreenOpen = false;
                    else confirmNewGame = false;
                    return true;

                case ShellMode.Paused:
                    if (settingsOpen) CloseSettings();
                    else ResumeFromPause();
                    return true;

                case ShellMode.YearResult:
                    return true;   // 버튼으로만 닫는다 — Esc로 지나치면 결과를 못 본다

                default:
                    if (CancelVillageFacilityPlacement()) return true;
                    if (ManagingStations && CancelStationSelection()) return true;
                    if (shopOpen) { CloseShop(); return true; }
                    if (messageArchiveOpen) { CloseMessageArchive(); return true; }
                    if (stationCardOrderPending || checkedStationUnits.Count != 0)
                    {
                        ClearStationCardOrders();
                        ResetMapPointer();
                        return true;
                    }
                    if (hoseSupplyMode) { CancelHoseMode(); return true; }
                    if (crewPickMode) { CancelCrewPick(); return true; }
                    if (hudOrder != HudOrder.None) { SetHudOrder(HudOrder.None); return true; }
                    if (pendingTransfer >= 0) { pendingTransfer = -1; return true; }
                    if (openedStation >= 0) { CloseHudStation(); return true; }
                    if (storedTruckListStation != null)
                    {
                        storedTruckListStation = null;
                        return true;
                    }
                    // 살수 조준 중이면 조준만 푼다(화면 문구 「우클릭/Esc 해제」와 같다). 그다음 Esc가 메뉴를 연다.
                    if (sprayAimMode) { sprayAimMode = false; return true; }
                    shellMode = ShellMode.Paused;
                    settingsOpen = false;
                    return true;
            }
        }

        // ── 그리기 ─────────────────────────────────────────────────

        /// <summary>셸 화면을 그렸으면 참 — <c>OnGUI</c>는 나머지(HUD)를 그리지 않는다.</summary>
        private bool DrawShell()
        {
            if (startScreenOpen) { DrawStartScreen(); return true; }
            if (shellMode == ShellMode.Playing) return false;

            EnsureShellStyles();
            Vector2 view = BeginShellGui();

            // 메뉴 뒤 지도를 어둡게. 지도는 계속 그려지고(Update가 Refresh를 부른다) 틱만 얼어 있다.
            Color previous = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, shellMode == ShellMode.Title ? 0.45f : 0.6f);
            GUI.DrawTexture(new Rect(0f, 0f, view.x, view.y), Texture2D.whiteTexture);
            GUI.color = previous;

            if (settingsOpen) DrawSettings(view);
            else switch (shellMode)
            {
                case ShellMode.Title: DrawTitle(view); break;
                case ShellMode.Paused: DrawPauseMenu(view); break;
                case ShellMode.YearResult: DrawYearResult(view); break;
            }

            DrawToastInto(view);
            EndShellGui();
            return true;
        }

        /// <summary>HUD 위에 잠깐 뜨는 알림(자동 저장됨 · 저장 실패 · 불러오기 안내). 게임 중 OnGUI가 부른다.</summary>
        private void DrawShellToast()
        {
            if (Time.unscaledTime >= toastUntil) return;
            EnsureShellStyles();
            Vector2 view = BeginShellGui();
            DrawToastInto(view);
            EndShellGui();
        }

        private void DrawToastInto(Vector2 view)
        {
            if (Time.unscaledTime >= toastUntil || string.IsNullOrEmpty(toastText)) return;

            const float width = 520f, height = 44f;
            var rect = new Rect((view.x - width) * 0.5f, view.y - height - 24f, width, height);
            Color previous = GUI.contentColor;
            GUI.contentColor = toastError ? new Color(1f, 0.55f, 0.45f) : Color.white;
            GUI.Box(rect, toastText, shCenter);
            GUI.contentColor = previous;
        }

        private void ShowShellToast(string text, bool error = false)
        {
            toastText = text;
            toastError = error;
            toastUntil = Time.unscaledTime + (error ? 7f : 3f);
        }

        private void EnsureShellStyles()
        {
            if (shButton != null) return;

            // GUI.skin은 OnGUI 안에서만 읽을 수 있다 — 그래서 첫 호출 때 만든다(필드 초기화에서 만들면 안 된다).
            shTitle = new GUIStyle(GUI.skin.label)
                { fontSize = 46, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            shHeading = new GUIStyle(GUI.skin.label)
                { fontSize = 28, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            shButton = new GUIStyle(GUI.skin.button) { fontSize = 22 };
            shLabel = new GUIStyle(GUI.skin.label) { fontSize = 20, wordWrap = true };
            shSmall = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true };
            shCenter = new GUIStyle(GUI.skin.box) { fontSize = 18, alignment = TextAnchor.MiddleCenter, wordWrap = true };
        }

        /// <summary>새 메뉴만 해상도에 맞춘다. 작은 창에서도 설정과 아래쪽 버튼이 화면 안에 남는다.</summary>
        private Vector2 BeginShellGui()
        {
            shellScale = Mathf.Max(0.5f, Mathf.Min(Screen.width / 960f, Screen.height / 720f));
            GUI.matrix = Matrix4x4.Scale(new Vector3(shellScale, shellScale, 1f));
            return new Vector2(Screen.width / shellScale, Screen.height / shellScale);
        }

        private void EndShellGui() => GUI.matrix = Matrix4x4.identity;

        private static Rect Centered(Vector2 view, float width, float height) =>
            new Rect((view.x - width) * 0.5f, Mathf.Max(8f, (view.y - height) * 0.5f), width, height);

        // ── 타이틀 ─────────────────────────────────────────────────

        /// <summary>타이틀 「새 게임」 버튼이 마지막으로 그려진 자리(화면 픽셀) · 「준비 중…」이 보였나 — 자체 검사 <c>title-ready</c>가 읽는다.</summary>
        private Rect titleNewGameScreenRect;
        private bool titleReadyNoticeShown;

        private void DrawTitle(Vector2 view)
        {
            const float width = 560f, height = 520f;
            GUILayout.BeginArea(Centered(view, width, height), GUI.skin.box);

            GUILayout.Space(20f);
            GUILayout.Label("산불 진화", shTitle);
            GUILayout.Space(24f);

            if (confirmNewGame)
            {
                GUILayout.Label("저장된 게임이 있다. 새 게임을 시작하면 그 저장을 덮어쓴다.", shLabel);
                GUILayout.Space(12f);
                if (GUILayout.Button("덮어쓰고 새 게임", shButton, GUILayout.Height(52f))) StartNewGame();
                if (GUILayout.Button("취소", shButton, GUILayout.Height(52f))) confirmNewGame = false;
                GUILayout.EndArea();
                return;
            }

            // 글자 미리 그리기(GlyphWarmup)가 끝날 때까지 새 게임 · 이어하기를 잠근다 — 끝나기 전에 시작하면 남은 글자가 첫 프레임에 몰린다
            // (2026-12-11 사용자 결정 · M3 정리 판단 목록 3). 설정 · 종료는 막지 않는다.
            bool glyphsReady = HudGlyphsWarm;
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && glyphsReady;
            if (GUILayout.Button("새 게임", shButton, GUILayout.Height(52f)))
            {
                // 파일이 있으면(읽을 수 있든 없든) 덮어쓰기 전에 한 번 묻는다. 더 새로운 빌드의 저장이면 특히.
                if (SaveService.Exists) confirmNewGame = true;
                else StartNewGame();
            }
            if (Event.current.type == EventType.Repaint)
            {
                Rect button = GUILayoutUtility.GetLastRect();
                Vector2 min = GUIUtility.GUIToScreenPoint(button.min), max = GUIUtility.GUIToScreenPoint(button.max);
                titleNewGameScreenRect = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
                titleReadyNoticeShown = !glyphsReady;
            }

            GUILayout.Space(8f);
            GUI.enabled = wasEnabled && glyphsReady && titleSave.Ok;
            if (GUILayout.Button("이어하기", shButton, GUILayout.Height(52f))) ContinueGame();
            GUI.enabled = wasEnabled;
            // 「준비 중…」 줄은 끝난 뒤에도 빈 줄로 자리를 지킨다 — 사라질 때 아래 버튼(설정 · 종료)이 위로 밀려 잘못 눌리지 않게.
            GUILayout.Label(glyphsReady ? " " : "준비 중…", shSmall);
            GUILayout.Label(DescribeTitleSave(), shSmall);

            GUILayout.Space(8f);
            if (GUILayout.Button("설정", shButton, GUILayout.Height(52f))) settingsOpen = true;

            GUILayout.Space(8f);
            if (GUILayout.Button("종료", shButton, GUILayout.Height(52f))) QuitGame();

            if (!string.IsNullOrEmpty(titleMessage))
            {
                GUILayout.Space(8f);
                Color previous = GUI.contentColor;
                GUI.contentColor = new Color(1f, 0.55f, 0.45f);
                GUILayout.Label(titleMessage, shSmall);
                GUI.contentColor = previous;
            }

            GUILayout.EndArea();
            DrawMapAttribution(view);
        }

        /// <summary>타이틀 화면 아래 가운데 — OpenStreetMap 출처(ODbL 표기 의무 · 2026-12-18 OSM 도시). 늘 보인다.</summary>
        private void DrawMapAttribution(Vector2 view)
        {
            shTiny ??= new GUIStyle(GUI.skin.label) { fontSize = 14, alignment = TextAnchor.MiddleCenter, wordWrap = false };
            Color previous = GUI.contentColor;
            GUI.contentColor = new Color(1f, 1f, 1f, .85f);
            GUI.Label(new Rect(0f, view.y - 30f, view.x, 24f), Bushfire.Sim.OsmTiles.Attribution, shTiny);
            GUI.contentColor = previous;
        }

        /// <summary>이어하기 버튼 아래 한 줄 — 어떤 저장인지, 못 읽는다면 왜인지.</summary>
        private string DescribeTitleSave()
        {
            switch (titleSave.Status)
            {
                case LoadStatus.Ok:
                {
                    GameSnapshot s = titleSave.Snapshot;
                    string season = s.calendar.season == (int)Season.OffSeason ? "겨울" : "여름";
                    string when = "";
                    if (DateTime.TryParse(s.savedAtUtc, CultureInfo.InvariantCulture,
                                          DateTimeStyles.RoundtripKind, out DateTime utc))
                        when = " · " + utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    return $"{s.calendar.year}년차 {season} · 보유 {s.profile.points:N0}점{when}";
                }
                case LoadStatus.Missing: return "저장된 게임이 없다.";
                default: return titleSave.Message;   // 깨짐 · 더 새로운 형식
            }
        }

        // ── 일시정지 메뉴 ──────────────────────────────────────────

        private void DrawPauseMenu(Vector2 view)
        {
            const float width = 520f, height = 470f;
            GUILayout.BeginArea(Centered(view, width, height), GUI.skin.box);

            GUILayout.Space(16f);
            GUILayout.Label("일시정지", shHeading);
            GUILayout.Space(16f);

            if (GUILayout.Button("계속", shButton, GUILayout.Height(52f))) ResumeFromPause();
            GUILayout.Space(8f);
            if (GUILayout.Button("설정", shButton, GUILayout.Height(52f))) settingsOpen = true;
            GUILayout.Space(8f);
            if (GUILayout.Button("저장하고 타이틀로", shButton, GUILayout.Height(52f))) SaveAndReturnToTitle();
            GUILayout.Space(8f);
            if (GUILayout.Button("종료", shButton, GUILayout.Height(52f))) QuitGame();

            GUILayout.Space(12f);
            GUILayout.Label(mission.Phase == MissionPhase.Active
                ? "진행 중인 판은 저장되지 않는다. 지금 나가면 이 판은 처음부터 다시 시작하고, 마지막 자동 저장(이 판이 시작된 시점)이 남는다."
                : mission.Phase == MissionPhase.OffSeason
                    ? "나가거나 종료하면 지금 상태가 저장된다. 이미 판 방화선 · 소지금 · 상점 레벨은 이어지지만, 대원이 하던 방화선 명령(남은 계획)은 저장되지 않는다."
                    : "판 사이에는 자동으로 저장되고, 나가거나 종료하면 지금 상태가 저장된다.", shSmall);

            GUILayout.EndArea();
        }

        // ── 설정 ───────────────────────────────────────────────────

        private void DrawSettings(Vector2 view)
        {
            const float width = 600f, height = 724f;
            UserSettings settings = UserSettings.Current;
            GUILayout.BeginArea(Centered(view, width, height), GUI.skin.box);

            GUILayout.Space(16f);
            GUILayout.Label("설정", shHeading);
            GUILayout.Space(16f);

            GUILayout.Label($"마스터 볼륨   {Mathf.RoundToInt(settings.masterVolume * 100f)}%", shLabel);
            float volume = GUILayout.HorizontalSlider(settings.masterVolume, 0f, 1f, GUILayout.Height(24f));
            if (!Mathf.Approximately(volume, settings.masterVolume))
            {
                settings.masterVolume = volume;
                AudioListener.volume = volume;   // 슬라이더를 끄는 동안 바로 들린다
                settingsDirty = true;
            }

            GUILayout.Space(16f);
            GUILayout.Label("기본 배속   (새 게임 · 이어하기를 시작할 때)", shLabel);
            int speed = GUILayout.Toolbar(settings.defaultTimeScaleIndex, SpeedLabels(), shButton, GUILayout.Height(44f));
            if (speed != settings.defaultTimeScaleIndex)
            {
                settings.defaultTimeScaleIndex = speed;
                settingsDirty = true;
            }

            GUILayout.Space(16f);
            GUILayout.Label("화면", shLabel);
            int screen = GUILayout.Toolbar(settings.fullscreen ? 0 : 1, new[] { "전체화면", "창" }, shButton, GUILayout.Height(44f));
            if ((screen == 0) != settings.fullscreen)
            {
                settings.fullscreen = screen == 0;
                settings.Apply();
                settingsDirty = true;
            }

            GUILayout.Space(8f);
            GUILayout.Label("그래픽 품질   (풀 · 그림자 · 그늘 · 나무 거리 · 물 반사)", shLabel);
            int quality = GUILayout.Toolbar(settings.graphicsQuality, Bushfire.Render.GraphicsLevel.Names, shButton, GUILayout.Height(40f));
            if (quality != settings.graphicsQuality)
            {
                settings.graphicsQuality = quality;
                settingsDirty = true;
            }

            GUILayout.Space(8f);
            GUILayout.Label("UI 크기   (위·아래 바 · 알림 · 안내 · 상점 · 업그레이드)", shLabel);
            int uiSize = GUILayout.Toolbar(settings.uiScaleIndex, UiScaleNames, shButton, GUILayout.Height(44f));
            if (uiSize != settings.uiScaleIndex)
            {
                settings.uiScaleIndex = uiSize;
                settingsDirty = true;
            }
            int shown = UiScaleIndexFor(settings.uiScaleIndex, Screen.width, Screen.height);
            if (shown != settings.uiScaleIndex)
                GUILayout.Label($"이 화면({Screen.width}×{Screen.height})에서는 「{UiScaleNames[settings.uiScaleIndex]}」가 안 들어가요 — 「{UiScaleNames[shown]}」로 보여요.", shSmall);

            GUILayout.Space(8f);
            string recording = settings.disableLongFrameRecording ? "끔" : "켬";
            GUILayout.BeginHorizontal();
            if (GUILayout.Button($"긴 프레임 기록 (100ms 초과)   {recording}", shButton, GUILayout.Height(40f)))
            {
                settings.disableLongFrameRecording = !settings.disableLongFrameRecording;
                settingsDirty = true;
            }
            if (GUILayout.Button($"테스트 모드   {(settings.testMode ? "켬" : "끔")}", shButton, GUILayout.Height(40f), GUILayout.Width(190f)))
            {
                settings.testMode = !settings.testMode;
                settingsDirty = true;
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("튜토리얼 다시 보기", shButton, GUILayout.Height(40f))) RestartTutorial();
            if (GUILayout.Button(settings.disableTips ? "팁 켜기" : "팁 끄기", shButton, GUILayout.Height(40f)))
                SetSituationTipsDisabled(!settings.disableTips);
            GUILayout.EndHorizontal();
            GUILayout.FlexibleSpace();
            shTiny ??= new GUIStyle(GUI.skin.label) { fontSize = 14, alignment = TextAnchor.MiddleCenter, wordWrap = false };
            GUILayout.Label(Bushfire.Sim.OsmTiles.Attribution + "  ·  " + Bushfire.Sim.OsmTiles.CopyrightUrl, shTiny);
            if (GUILayout.Button("닫기", shButton, GUILayout.Height(48f))) CloseSettings();

            GUILayout.EndArea();
        }

        private string[] speedLabels;
        private string[] SpeedLabels()
        {
            if (speedLabels != null) return speedLabels;
            int count = timeScaleOptions != null ? timeScaleOptions.Length : 0;
            speedLabels = new string[Mathf.Max(1, count)];
            for (int i = 0; i < speedLabels.Length; i++)
                speedLabels[i] = count > 0 ? $"{timeScaleOptions[i]:F0}배" : "1배";
            return speedLabels;
        }

        private bool CloseSettings()
        {
            if (settingsDirty && !UserSettings.Save())
            {
                ShowShellToast("설정을 저장하지 못했다. 저장 폴더를 확인해 주세요.", error: true);
                return false;
            }

            settingsOpen = false;
            settingsDirty = false;
            return true;
        }

        /// <summary>
        /// 종료(메뉴 「종료」 · 창 닫기 · Alt+F4)에서 지금 상태를 저장한다 — 겨울에 대원이 판 방화선은 어떤 체크포인트에도 안
        /// 잡혀서(구매가 없으면) 그냥 끄면 마지막 체크포인트로 되돌아간다. 판 도중(Active)은 <c>Capture</c>가 null이라 저장하지 않는다.
        /// 자체 검사(-m1selftest)는 비교 기준 저장을 덮지 않게 건너뛴다. 크래시 · 강제 종료는 이 훅으로 못 막는다.
        /// </summary>
        private void OnApplicationQuit()
        {
            SaveService.WaitForBackgroundSaves();   // 진행 중인 자동 저장이 끝난 뒤에 끈다
            if (settingsDirty) UserSettings.Save();
            if (!quitCheckpointSaved && selfTestMode == null && autoSaver != null && autoSaver.Enabled && session != null && session.CanCapture)
                autoSaver.SaveNow();
        }

        /// <summary>개발 키(R 리셋 · M 측정 모드)는 지도 · 방화선을 깨뜨린다 — 그 상태가 실제 저장을 덮지 않게 이 세션의 자동 저장을 끈다.</summary>
        private void DisableAutosaveForDevKey(string key)
        {
            if (autoSaver == null || !autoSaver.Enabled) return;
            autoSaver.Enabled = false;
            ShowShellToast($"개발 키({key}) — 이 세션의 자동 저장을 껐다", error: true);
            Debug.LogWarning($"[저장] 개발 키 {key}로 지도/방화선이 바뀌어 자동 저장을 껐다(실제 저장 보호).");
        }

        // ── 한 해 결과 ─────────────────────────────────────────────

        private void DrawYearResult(Vector2 view)
        {
            const float width = 640f;
            float height = Mathf.Min(view.y - 40f, 560f);
            GUILayout.BeginArea(Centered(view, width, height), GUI.skin.box);

            GUILayout.Space(14f);
            GUILayout.Label($"{yearSummary.Year}년차 결과", shHeading);
            GUILayout.Space(12f);

            GUILayout.Label($"판 수: {yearSummary.Fires:N0}판", shLabel);
            GUILayout.Label($"잃은 땅: {yearSummary.LostCells:N0}셀", shLabel);
            GUILayout.Label($"순직: {yearSummary.CrewDeaths:N0}명", shLabel);
            GUILayout.Label($"번 돈: {yearSummary.EarnedPoints:N0}점", shLabel);

            GUILayout.Space(8f);
            GUILayout.Label("산 것", shLabel);
            yearPurchasesScroll = GUILayout.BeginScrollView(yearPurchasesScroll);
            if (yearSummary.Purchases.Count == 0)
            {
                GUILayout.Label("   없음", shSmall);
            }
            else
            {
                foreach (PurchaseLine line in yearSummary.Purchases)
                    GUILayout.Label($"   {line.Name}   레벨 {line.FromLevel} → {line.ToLevel}   (−{line.Cost:N0}점)", shSmall);
            }
            GUILayout.EndScrollView();

            if (GUILayout.Button($"{yearSummary.Year + 1}년차 시작", shButton, GUILayout.Height(52f)))
                DismissYearResult();

            GUILayout.EndArea();
        }

        private void ResumeFromPause()
        {
            paused = false;
            shellMode = ShellMode.Playing;
        }

        private void DismissYearResult()
        {
            session.AcknowledgeYearSummary();
            yearSummary = null;
            ResumeFromPause();
        }

        /// <summary>상점 구매 버튼이 부르는 것 — 샀으면 즉시 체크포인트(저장은 구독자가 정한다). 플레이어 자체 검사도 같은 함수를 부른다.</summary>
        private bool BuyItem(ShopItem item)
        {
            if (PlayerProfile.IsAircraftItem(item.kind)) PublishSituationTip(SituationTip.AircraftPurchase);
            bool airPurchase = session.UsesAirBases && PlayerProfile.IsAircraftItem(item.kind);
            bool bought = airPurchase ? session.TryBuyAircraft(item.kind, 0, out shopMessage)
                : profile.TryBuy(item.kind, out shopMessage);
            shopMessage = Retime(shopMessage);
            Debug.Log($"[상점] {shopMessage}");

            // 정산 중 · 겨울 구매는 마지막 자동 저장 뒤에 생긴다 — 산 즉시 체크포인트.
            if (bought && !airPurchase) session.NotifyCheckpoint(CheckpointReason.Purchase);
            return bought;
        }

        /// <summary>달력이 넘어간 틱의 뒤처리. 새 해로 넘어갔으면(겨울 끝) 방금 끝난 해의 결과 화면을 연다.</summary>
        private void OnCalendarStep(CalendarStep step)
        {
            if (step == CalendarStep.EnterOffSeason)
            {
                PublishSituationTip(SituationTip.Winter);
                if (InWinter)
                {
                    if (tutorialStep != TutorialStep.None) SetTutorialStep(TutorialStep.None);
                    BeginWinterTutorial();
                }
            }
            if (step == CalendarStep.EnterFireSeason)
            {
                CancelVillageFacilityPlacement();
                if (hudOrder == HudOrder.PrescribedBurn) SetHudOrder(HudOrder.None);
                winterFastForwardSelected = false;
                OpenPendingYearResult();
            }
        }

        /// <summary>아직 확인하지 않은 한 해 결과는 다시 실행한 뒤에도 같은 화면으로 보여 준다.</summary>
        private bool OpenPendingYearResult()
        {
            if (mission.LastYearSummary == null) return false;

            yearSummary = mission.LastYearSummary;
            yearPurchasesScroll = Vector2.zero;
            shellMode = ShellMode.YearResult;
            settingsOpen = false;
            CloseShop();
            return true;
        }

        // ── 새 게임 · 이어하기 · 저장 ──────────────────────────────

        private void StartNewGame(bool saveOnStart = true)
        {
            FinishHudGlyphWarmup();
            CancelVillageFacilityPlacement();
            ClearIncidentMessages();
            openedStation = -1;
            confirmNewGame = false;
            startScreenOpen = false;
            titleMessage = "";

            UserSettings.Current.testMode = false;   // 새 게임은 테스트 모드 끔(실행기는 그 뒤에 켠다)
            UserSettings.Save();
            session.NewGame(CommandLineIgnitionSeed ?? NewRandomIgnitionSeed());
            SyncRenderAfterRebuild();
            ApplyDefaultSpeed();

            autoSaver.Enabled = saveOnStart;
            shellMode = ShellMode.Playing;
            BeginTutorial();
            if (saveOnStart) session.NotifyCheckpoint(CheckpointReason.Calendar);

            Debug.Log($"[새 게임] 지도 시드 {config.Seed} · 발화 시드 {IgnitionSeed}");
        }

        /// <summary>저장한 지도·달력·발화 난수 상태를 복원하고, 미확인 연간 결과가 있으면 먼저 보여 준다.</summary>
        private void ContinueGame()
        {
            FinishHudGlyphWarmup();
            CancelVillageFacilityPlacement();
            LoadResult loaded = SaveService.TryLoad();
            titleSave = loaded;   // 방금 읽은 결과로 버튼 상태도 맞춘다
            if (!loaded.Ok)
            {
                titleMessage = loaded.Message;
                return;
            }

            GameSession.ApplyResult result;
            try
            {
                result = session.Apply(loaded.Snapshot, NewRandomIgnitionSeed());
                if (ContinuousIncidentPlay && mission.Phase == MissionPhase.Report)
                    session.AdvanceCalendar(skipReportGrace: true);
            }
            catch (Exception e)
            {
                Debug.LogError($"[이어하기] 실패: {e}");
                titleMessage = $"이어하기에 실패했다: {e.Message}";
                return;
            }

            ClearIncidentMessages();
            openedStation = -1;
            SyncRenderAfterRebuild();
            ApplyDefaultSpeed();
            paused = true;   // 이어하기 직후에는 멈춘 채 시작한다. Space 또는 Esc 메뉴의 계속으로 재개한다.

            titleMessage = "";
            autoSaver.Enabled = true;
            shellMode = ShellMode.Playing;
            RestoreTutorial();
            BeginWinterTutorial(restoring: true);
            bool pendingYearResult = OpenPendingYearResult();
            string continued = pendingYearResult ? "이어하기 — 한 해 결과에서 다음 해 시작을 누르면 재개" : "이어하기 — Space 또는 메뉴의 계속으로 재개";
            ShowShellToast(string.IsNullOrEmpty(result.Notice) ? continued : result.Notice, result.FirebreaksDropped);

            Debug.Log($"[이어하기] {loaded.Snapshot.calendar.year}년차 " +
                      $"{(loaded.Snapshot.calendar.season == (int)Season.OffSeason ? "겨울" : "여름")} · " +
                      $"보유 {profile.Points:N0}점 · 방화선 {grid.FirebreakCount}셀 · 발화 시드 {IgnitionSeed}(복원)" +
                      (string.IsNullOrEmpty(result.Notice) ? "" : $" · {result.Notice}"));
        }

        /// <summary>개발용 시작 화면에서 게임을 시작했다 — 타이틀에서 플레이로. 자동 저장은 끈다(임의로 정한 상태가 실제 저장을 덮으면 안 된다).</summary>
        private void EnterPlayingFromDevStart()
        {
            autoSaver.Enabled = false;
            ApplyDefaultSpeed();
            shellMode = ShellMode.Playing;
            ShowShellToast("개발용 시작 — 자동 저장이 꺼져 있다");
        }

        private void SaveAndReturnToTitle()
        {
            // 판 도중이면 Capture가 null이라 저장하지 않는다 — 마지막 자동 저장이 그대로 남는다(메뉴 문구가 그렇게 말한다).
            // 저장하려 했는데 실패했으면 나가지 않는다 — 토스트가 이유를 보인다. 진행 중인 백그라운드 저장은 먼저 끝낸다.
            SaveService.WaitForBackgroundSaves();
            if (autoSaver.Enabled && session.CanCapture && !autoSaver.SaveNow())
                return;

            if (settingsDirty && !CloseSettings()) return;
            Scene scene = SceneManager.GetActiveScene();
            if (scene.buildIndex >= 0) SceneManager.LoadScene(scene.buildIndex);
            else SceneManager.LoadScene(scene.name);   // 에디터에서 빌드 목록에 없는 씬을 직접 연 경우
        }

        private void QuitGame()
        {
            if (settingsDirty && !CloseSettings()) return;
            SaveService.WaitForBackgroundSaves();
            if (autoSaver != null && autoSaver.Enabled && session != null && session.CanCapture)
            {
                if (!autoSaver.SaveNow()) return;
                quitCheckpointSaved = true;
            }
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        // ── 명령행 ─────────────────────────────────────────────────

        /// <summary>
        /// <c>-m1savedir &lt;폴더&gt;</c> — 저장 · 설정 폴더를 바꾼다(플레이어 자체 검사가 실제 저장을 덮어쓰지 않게).
        /// 평소 실행에는 인자가 없어 아무 일도 안 한다.
        /// </summary>
        private static void ApplyCommandLineOverrides()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "-m1savedir")
                    SaveService.DirectoryOverride = args[i + 1];
        }
    }
}
