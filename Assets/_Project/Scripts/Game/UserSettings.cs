using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Bushfire.Game
{
    /// <summary>
    /// 사용자 설정 — 마스터 볼륨 · 기본 배속 · 전체화면/창. <b>게임 저장(<see cref="GameSnapshot"/>)과 다른 파일</b>
    /// (<c>settings.json</c>)이다: 저장이 없어도 설정은 있어야 하고(타이틀에서 이미 연다), 새 게임이 설정을 지우면 안 된다.
    /// 밸런스 설정(<c>SimConfig</c>)에 넣지 않은 이유도 같다 — 거기는 개발 키가 런타임에 값을 바꾼다.
    ///
    /// 읽기는 실패하면 기본값이다(깨진 설정 파일이 게임을 막으면 안 된다). 위치는 <see cref="SaveService.Directory"/>와 같다.
    /// </summary>
    [Serializable]
    public sealed class UserSettings
    {
        public const string FileName = "settings.json";
        public const int CurrentVersion = 1;

        /// <summary>플레이와 설정 화면이 함께 쓰는 유일한 배속 목록. 정적 필드이므로 설정 JSON에는 넣지 않는다.</summary>
        public static readonly float[] SpeedOptions = { 1f, 2f, 4f, 8f };

        public static int TimeScaleSlots => SpeedOptions.Length;

        public int version = CurrentVersion;

        /// <summary>0~1. 사운드가 아직 없어도 칸은 있다 — <c>AudioListener.volume</c>에 걸린다.</summary>
        public float masterVolume = 1f;

        /// <summary>새 게임 · 이어하기를 시작할 때의 배속 칸(0 = 1x … 3 = 8x). 4배속 이상에서 명령을 내리면 1x로 떨어지는 규칙은 그대로다.</summary>
        public int defaultTimeScaleIndex;

        /// <summary>참이면 전체화면(창 없는 전체화면), 거짓이면 창.</summary>
        public bool fullscreen = true;

        /// <summary>이전 settings.json에는 이 필드가 없어 기본값 false(기록 켬)로 읽힌다.</summary>
        public bool disableLongFrameRecording;
        public bool tutorialFinished;
        public int tutorialStep;
        public int tutorialSeed;
        public bool winterTutorialFinished;
        public int winterTutorialStep;
        public int winterTutorialSeed;

        /// <summary>산불이 열린 뒤 첫 겨울의 계획 소각 · 마을 대비 시설 안내를 마쳤다(도시 화재 1단계 · 2026-12-12).</summary>
        public bool wildfireWinterTutorialFinished;
        /// <summary>
        /// 2026-12-12 「UI 크기」 — 0 = 작게(90%) · 1 = 보통(100%) · 2 = 크게(125%). 위쪽 바 · 알림 · 안내 · 아래 바 · 상점 · 업그레이드 창에 걸린다.
        /// 화면이 너무 작아 못 쓰는 크기는 <c>FireSimRunner.UiScaleFor</c>가 한 칸 작은 것으로 내린다(저장값은 그대로). 이전 settings.json에는 없어 보통(1)이 아니라
        /// 0으로 읽히므로 <see cref="UiScaleIndexDefault"/>를 필드 초기값으로 둔다 — JsonUtility는 없는 필드를 초기값으로 둔다.
        /// </summary>
        public int uiScaleIndex = UiScaleIndexDefault;
        public const int UiScaleIndexDefault = 1;
        /// <summary>그래픽 품질 — 0 낮음 · 1 보통 · 2 높음(B2). 단계별 값은 <c>Render.GraphicsLevel</c>. 옛 파일에 없으면 보통.</summary>
        public int graphicsQuality = GraphicsQualityDefault;
        public const int GraphicsQualityDefault = 1;
        public bool disableTips;
        /// <summary>테스트 모드(2026-12-23) — 건물을 왼쪽 더블클릭하면 불이 난다. 새 게임은 끈다(실행기는 켠다).</summary>
        public bool testMode;
        public int seenTipMask;

        /// <summary>창 모드의 크기. 전환할 때만 읽는다.</summary>
        public int windowedWidth = 1280;
        public int windowedHeight = 720;

        /// <summary>지금 쓰는 설정. <see cref="Load"/>가 채운다.</summary>
        public static UserSettings Current { get; private set; } = new UserSettings();

        public static string SettingsPath => Path.Combine(SaveService.Directory, FileName);

        /// <summary>파일에서 읽어 <see cref="Current"/>로 한다. 없거나 깨졌으면 기본값. 값은 범위로 자른다.</summary>
        public static UserSettings Load()
        {
            var loaded = new UserSettings();
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var parsed = JsonUtility.FromJson<UserSettings>(File.ReadAllText(SettingsPath, Encoding.UTF8));
                    if (parsed != null && parsed.version >= 1 && parsed.version <= CurrentVersion) loaded = parsed;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[설정] 설정 파일을 못 읽어 기본값을 쓴다: {e.Message}");
            }

            loaded.Clamp();
            Current = loaded;
            return loaded;
        }

        /// <summary>임시 파일을 완성한 뒤 원본과 바꾼다. 실패하면 이전 설정을 보존하고 호출자에게 거짓을 돌려준다.</summary>
        public static bool Save()
        {
            string path = SettingsPath;
            string tmp = path + ".tmp";
            try
            {
                Current.Clamp();
                Directory.CreateDirectory(SaveService.Directory);
                File.WriteAllText(tmp, JsonUtility.ToJson(Current, prettyPrint: true), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
                else File.Move(tmp, path);
                return true;
            }
            catch (Exception e)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 원래 저장 오류를 보존한다. */ }
                Debug.LogWarning($"[설정] 설정을 저장하지 못했다: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// 설정을 지금 프로세스에 건다. 볼륨은 어디서나 걸리고, 화면 모드는 <b>플레이어에서만</b> 건다 —
        /// 에디터 Game 뷰 · 배치모드에서 <c>Screen.SetResolution</c>을 부르면 뷰를 흔든다.
        /// </summary>
        public void Apply()
        {
            Clamp();
            AudioListener.volume = masterVolume;

            if (Application.isEditor || Application.isBatchMode) return;

            if (fullscreen)
            {
                if (Screen.fullScreenMode != FullScreenMode.FullScreenWindow)
                {
                    Resolution native = Screen.currentResolution;
                    Screen.SetResolution(native.width, native.height, FullScreenMode.FullScreenWindow);
                }
            }
            else if (Screen.fullScreenMode != FullScreenMode.Windowed)
            {
                Screen.SetResolution(windowedWidth, windowedHeight, FullScreenMode.Windowed);
            }
        }

        public void Clamp()
        {
            masterVolume = float.IsNaN(masterVolume) ? 1f : Mathf.Clamp01(masterVolume);
            defaultTimeScaleIndex = Mathf.Clamp(defaultTimeScaleIndex, 0, TimeScaleSlots - 1);
            tutorialStep = Mathf.Clamp(tutorialStep, 0, 8);
            winterTutorialStep = Mathf.Clamp(winterTutorialStep, 0, 10);
            seenTipMask &= 0xff;   // 상황 팁 8개(2026-12-12 건물 불 팁 추가)
            uiScaleIndex = Mathf.Clamp(uiScaleIndex, 0, 2);
            graphicsQuality = Mathf.Clamp(graphicsQuality, 0, 2);
            windowedWidth = Mathf.Clamp(windowedWidth, 640, 7680);
            windowedHeight = Mathf.Clamp(windowedHeight, 360, 4320);
        }
    }
}
