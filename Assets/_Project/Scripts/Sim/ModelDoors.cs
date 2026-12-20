namespace Bushfire.Sim
{
    /// <summary>모델의 면 — 모델 좌표(앞 = +Z · 오른쪽 = +X). 값이 저장되지는 않지만 끝에만 추가한다.</summary>
    public enum ModelSide { None, Front, Back, Right, Left }

    /// <summary>
    /// Meshy 건물 모델 한 개의 문 기록(2026-12-20 · 3차) — 모델을 앞 · 뒤 · 오른쪽 · 왼쪽에서 직교로 그린 그림(<c>MeshyDoorShots</c> · captures6/doors)을
    /// 사람 눈 대신 두 번씩 읽어 적은 값이다. 「문 = 모델 정면 가운데」 가정을 이 표가 대신한다.
    /// </summary>
    public readonly struct ModelDoorInfo
    {
        /// <summary>문이 있는 면. None = 그림에 문이 안 보인다(코드로 유리문 + 차양을 단다).</summary>
        public readonly ModelSide Side;
        /// <summary>문 가운데의 모델 X(m · 배율 1 · 앞에서 볼 때 왼쪽이 +X). 문 없음이면 0(가운데에 단다).</summary>
        public readonly float OffsetMeters;
        /// <summary>문 폭(m · 틀 포함 어림).</summary>
        public readonly float WidthMeters;
        /// <summary>창 · 문이 하나도 없는 밋밋한 면(비트 — 1 앞 · 2 뒤 · 4 오른쪽 · 8 왼쪽). 「흰 상자」로 보이던 면이고, 코드로 창을 단다.</summary>
        public readonly int BlankSides;
        /// <summary>평지붕인가 — 밋밋한 면 위에 지붕 난간을 단다(박공 · 모임지붕 집은 난간이 없다).</summary>
        public readonly bool FlatRoof;

        public ModelDoorInfo(ModelSide side, float offsetMeters, float widthMeters, int blankSides = 0, bool flatRoof = false)
        {
            Side = side; OffsetMeters = offsetMeters; WidthMeters = widthMeters; BlankSides = blankSides; FlatRoof = flatRoof;
        }

        public bool HasDoor => Side != ModelSide.None;
        public bool IsBlank(ModelSide side) => side != ModelSide.None && (BlankSides & (1 << ((int)side - 1))) != 0;
    }

    /// <summary>
    /// 모델 문 기록표 — 주인은 여기다(생성기 · 보행로 · 그리기가 같이 읽는다). <c>Assets/Art/Meshy/manifest.json</c>의 doorSide · doorOffset은 같은 값의 기록이고
    /// 검사(Probe OSM Model Doors)가 둘을 대 본다. 모델을 다시 만들면 <c>MeshyDoorShots</c>로 그림을 다시 뽑아 이 표부터 고친다.
    /// </summary>
    public static class ModelDoors
    {
        public const int BlankFront = 1, BlankBack = 2, BlankRight = 4, BlankLeft = 8;

        /// <summary>OSM 도시에 놓이는 건물 모델(<see cref="BuildingTypes.ModelIds"/>의 합집합 · 14개).</summary>
        public static readonly string[] BuildingModelIds =
        {
            "house_1storey", "wooden_house", "house_2storey", "townhouse_row", "villa_4f", "shop_lowrise", "shop_midrise",
            "office_10f", "midrise_15f", "apartment_slab_20f", "skyscraper_glass", "skyscraper_mixed", "warehouse", "factory",
        };

        public static ModelDoorInfo Of(string modelId) => modelId switch
        {
            // 집 — 현관이 정면에 있다. 뒤(와 한쪽 옆)가 창 없는 벽이다.
            "house_1storey" => new ModelDoorInfo(ModelSide.Front, 0f, 1.8f, BlankBack),
            "wooden_house" => new ModelDoorInfo(ModelSide.Front, .06f, 1.1f, BlankBack),            // 베란다 계단 가운데는 +0.85
            "house_2storey" => new ModelDoorInfo(ModelSide.Front, .49f, 1.1f, BlankBack | BlankRight),   // 차고 셔터는 −4.5
            "townhouse_row" => new ModelDoorInfo(ModelSide.Front, 1.6f, 1.7f, BlankBack | BlankLeft, flatRoof: true),   // 가운데 집 현관(양옆 집은 +8.3 · −5.1)
            "villa_4f" => new ModelDoorInfo(ModelSide.None, 0f, 0f, BlankBack, flatRoof: true),      // 필로티 — 1층이 기둥뿐이고 문이 안 그려져 있다
            // 상가
            "shop_lowrise" => new ModelDoorInfo(ModelSide.Front, 6.2f, 2f, BlankBack),               // 모서리를 깎은 자리의 유리문
            "shop_midrise" => new ModelDoorInfo(ModelSide.Front, 0f, 1.8f),
            // 높은 건물 — 1층이 위층과 같은 반복 무늬라 문이 없다
            "office_10f" => new ModelDoorInfo(ModelSide.None, 0f, 0f),
            "midrise_15f" => new ModelDoorInfo(ModelSide.None, 0f, 0f),                              // 정면 가운데가 유리 칸이지만 문으로 그려져 있지 않다(읽은 둘이 갈림 → 문 없음)
            "apartment_slab_20f" => new ModelDoorInfo(ModelSide.None, 0f, 0f),
            "skyscraper_glass" => new ModelDoorInfo(ModelSide.None, 0f, 0f),
            "skyscraper_mixed" => new ModelDoorInfo(ModelSide.Front, 3.4f, 1.7f),                    // 정면 유리 양개문 셋(−5.2 · +3.4 · +11.7) 중 가운데 것
            // 공업
            "warehouse" => new ModelDoorInfo(ModelSide.Front, 15.8f, 1.7f),                          // 사람 문. 셔터 +10 · −12.8 · 하역 도크 −1.2(플랫폼이 10m 나온다)
            "factory" => new ModelDoorInfo(ModelSide.Back, 2.6f, 1.9f),                              // 뒤(−Z)가 정면답다 — 큰 셔터(−1.9) 옆 같은 차양 아래 쪽문
            _ => new ModelDoorInfo(ModelSide.None, 0f, 0f),
        };

        public static string SideName(ModelSide side) => side switch
        {
            ModelSide.Front => "front", ModelSide.Back => "back", ModelSide.Right => "right", ModelSide.Left => "left", _ => "none",
        };
    }
}
