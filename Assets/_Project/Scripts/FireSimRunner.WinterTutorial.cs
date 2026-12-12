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

        private void BeginWinterTutorial(bool restoring = false)
        {
            UserSettings settings = UserSettings.Current;
            if (!TutorialSystemsEnabled || selfTestMode == "m3-shots" || !InWinter || mission.Season.Year != 1 ||
                settings.winterTutorialFinished)
            {
                winterTutorialStep = WinterTutorialStep.None;
                return;
            }
            if (!restoring && winterTutorialStep != WinterTutorialStep.None && settings.winterTutorialSeed == IgnitionSeed)
                return;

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
            SetWinterTutorialStep(step);
        }

        private void AdvanceWinterTutorial(WinterTutorialStep expected)
        {
            if (!InWinter || expected == WinterTutorialStep.None || winterTutorialStep != expected) return;
            if (expected == WinterTutorialStep.PlaceFacility) FinishWinterTutorial();
            else SetWinterTutorialStep(expected + 1);
        }

        private void FinishWinterTutorial()
        {
            if (winterTutorialStep == WinterTutorialStep.None) return;
            UserSettings.Current.winterTutorialFinished = true;
            SetWinterTutorialStep(WinterTutorialStep.None);
        }

        private void ResetWinterTutorial()
        {
            UserSettings.Current.winterTutorialFinished = false;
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
            if (!InWinter || mission.Season.Year != 1)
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
