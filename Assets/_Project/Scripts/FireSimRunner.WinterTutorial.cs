using Bushfire.Game;
using Bushfire.Units;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private enum WinterTutorialStep
        {
            None,
            Welcome,
            SelectCrew,
            BurnTool,
            PlanBurn,
            BurnResult,
            Headquarters,   // 2026-12-12부터 뜻: 위쪽 「업그레이드」 버튼 누르기(이름은 이어하기 저장값 호환으로 그대로)
            Train,
            Shop,
            FacilitiesTab,
            PlaceFacility,
        }

        private const string WinterFacilityInstruction =
            "'시설' 탭에서 스프링클러(주변 땅을 적셔 불이 잘 안 붙음)나 물탱크(소방차 급수)를 고르고 지도에 설치하세요.";

        private static readonly string[] WinterTutorialText =
        {
            "",
            "겨울이에요. 불이 나지 않는 동안 다음 여름을 준비해요. 위쪽 배속 버튼의 16×(5 키)로 빨리 넘길 수도 있어요.",
            "계획 소각: 대원을 고르세요.",
            "'계획 소각' 버튼을 누르세요.",
            "붓으로 칠하거나 '범위' 도구로 끌어서 태울 곳을 정하세요. 태운 땅은 다음 여름 동안 불이 약하게 번져요.",
            "대원이 칸을 하나씩 태워요. 진행은 칸 색으로 보여요.",
            "훈련: 위쪽 '업그레이드' 버튼을 누르세요.",
            "'훈련'을 누르면 그 장비가 더 빨라져요. 훈련 중엔 쓸 수 없어요.",
            "마을 대비 시설: 위 '상점'을 누르세요.",
            WinterFacilityInstruction,
            WinterFacilityInstruction,
        };

        private static readonly string[] WinterTutorialChecklist =
        {
            "",
            "겨울 준비",
            "대원 선택",
            "계획 소각 켜기",
            "소각할 곳 지정",
            "소각 진행 확인",
            "업그레이드 열기",
            "장비 훈련",
            "상점 열기",
            "시설 탭 열기",
            "대비 시설 설치",
        };

        private WinterTutorialStep winterTutorialStep;

        /// <summary>
        /// 이번 겨울 안내가 「산불이 열린 뒤 첫 겨울」 안내인가(도시 화재 1단계 · 2026-12-12). 도시 화재 규칙에서는 첫 겨울(1년 차)에
        /// 환영 · 훈련만 보여 주고, 계획 소각 · 마을 대비 시설은 산불이 열린 뒤 첫 겨울에 따로 보여 준다(이때는 훈련을 빼고).
        /// 숲 지도(옛 규칙 · 기존 검사)는 1년 차에 전부 그대로다.
        /// </summary>
        private bool winterGuideWildfirePhase;

        private const string CityWinterWelcome = "겨울이에요. 겨울에도 건물 불은 나요. 불이 없을 때만 16배속을 쓸 수 있어요. 훈련으로 다음 여름을 준비해요.";
        private const string WildfireWinterWelcome = "산불이 열린 뒤 첫 겨울이에요. 계획 소각과 마을 대비 시설로 다음 여름 산불을 준비해요. 겨울에도 건물 불은 나요.";

        private bool WinterGuideIncludes(WinterTutorialStep step)
        {
            if (session?.Buildings == null || step == WinterTutorialStep.Welcome) return true;
            bool training = step is WinterTutorialStep.Headquarters or WinterTutorialStep.Train;
            return winterGuideWildfirePhase ? !training : training;
        }

        private string WinterTutorialTextOf(WinterTutorialStep step) =>
            step == WinterTutorialStep.Welcome && session?.Buildings != null
                ? (winterGuideWildfirePhase ? WildfireWinterWelcome : CityWinterWelcome)
                : WinterTutorialText[(int)step];

        /// <summary>안내 패널 목록 — 이번 겨울에 안 보이는 단계는 비운다(패널이 빈 줄을 건너뛴다).</summary>
        private string[] WinterGuideChecklist
        {
            get
            {
                var list = (string[])WinterTutorialChecklist.Clone();
                for (int i = 1; i < list.Length; i++)
                    if (!WinterGuideIncludes((WinterTutorialStep)i)) list[i] = null;
                return list;
            }
        }

        /// <summary>그 단계부터 이번 겨울에 보이는 첫 단계(없으면 None).</summary>
        private WinterTutorialStep FirstIncludedFrom(WinterTutorialStep step)
        {
            for (int i = (int)step; i <= (int)WinterTutorialStep.PlaceFacility; i++)
                if (WinterGuideIncludes((WinterTutorialStep)i)) return (WinterTutorialStep)i;
            return WinterTutorialStep.None;
        }

        private void BeginWinterTutorial(bool restoring = false)
        {
            UserSettings settings = UserSettings.Current;
            bool city = session?.Buildings != null;
            bool wildfirePhase = city && session.WildfireUnlocked && !settings.wildfireWinterTutorialFinished;
            bool firstWinter = mission.Season.Year == 1 && !settings.winterTutorialFinished;
            if (!TutorialSystemsEnabled || selfTestMode == "m3-shots" || !InWinter || !(wildfirePhase || firstWinter))
            {
                winterTutorialStep = WinterTutorialStep.None;
                return;
            }
            if (!restoring && winterTutorialStep != WinterTutorialStep.None && settings.winterTutorialSeed == IgnitionSeed)
                return;
            winterGuideWildfirePhase = wildfirePhase;

            WinterTutorialStep step = WinterTutorialStep.Welcome;
            if (restoring && settings.winterTutorialSeed == IgnitionSeed)
            {
                // 이어하기에서는 대원 선택·전술 도구·상점과 본부 패널이 초기화된다.
                step = (WinterTutorialStep)settings.winterTutorialStep switch
                {
                    WinterTutorialStep.BurnTool or WinterTutorialStep.PlanBurn => WinterTutorialStep.SelectCrew,
                    WinterTutorialStep.Train => WinterTutorialStep.Headquarters,
                    WinterTutorialStep.FacilitiesTab or WinterTutorialStep.PlaceFacility => WinterTutorialStep.Shop,
                    WinterTutorialStep.SelectCrew or WinterTutorialStep.BurnResult or
                        WinterTutorialStep.Headquarters or WinterTutorialStep.Shop => (WinterTutorialStep)settings.winterTutorialStep,
                    _ => WinterTutorialStep.Welcome,
                };
            }
            step = FirstIncludedFrom(step);
            if (step == WinterTutorialStep.None) step = WinterTutorialStep.Welcome;
            SetWinterTutorialStep(step);
        }

        private void AdvanceWinterTutorial(WinterTutorialStep expected)
        {
            if (!InWinter || expected == WinterTutorialStep.None || winterTutorialStep != expected) return;
            WinterTutorialStep next = expected == WinterTutorialStep.PlaceFacility ? WinterTutorialStep.None : FirstIncludedFrom(expected + 1);
            if (next == WinterTutorialStep.None) FinishWinterTutorial();
            else SetWinterTutorialStep(next);
        }

        private void FinishWinterTutorial()
        {
            if (winterTutorialStep == WinterTutorialStep.None) return;
            if (winterGuideWildfirePhase) UserSettings.Current.wildfireWinterTutorialFinished = true;
            else UserSettings.Current.winterTutorialFinished = true;
            SetWinterTutorialStep(WinterTutorialStep.None);
        }

        private void ResetWinterTutorial()
        {
            UserSettings.Current.winterTutorialFinished = false;
            UserSettings.Current.wildfireWinterTutorialFinished = false;
            SetWinterTutorialStep(WinterTutorialStep.None);
        }

        private void ObserveWinterTutorial()
        {
            if (session == null || winterTutorialStep == WinterTutorialStep.None) return;
            if (UserSettings.Current.winterTutorialSeed != IgnitionSeed)
            {
                winterTutorialStep = WinterTutorialStep.None;
                return;
            }
            if (!InWinter || (!winterGuideWildfirePhase && mission.Season.Year != 1))
            {
                FinishWinterTutorial();
                return;
            }
            if (winterTutorialStep != WinterTutorialStep.SelectCrew) return;

            foreach (Unit unit in unitManager.Selected)
            {
                if (unit is not CrewSquad { Lost: false, IsTraining: false }) continue;
                AdvanceWinterTutorial(WinterTutorialStep.SelectCrew);
                break;
            }
        }

        private void SetWinterTutorialStep(WinterTutorialStep step)
        {
            winterTutorialStep = step;
            UserSettings settings = UserSettings.Current;
            settings.winterTutorialStep = (int)step;
            settings.winterTutorialSeed = step == WinterTutorialStep.None ? 0 : IgnitionSeed;
            if (step != WinterTutorialStep.None) GuideChanged();
            UserSettings.Save();
        }
    }
}
