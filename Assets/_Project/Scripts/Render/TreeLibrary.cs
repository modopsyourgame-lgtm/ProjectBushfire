using System;
using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Render
{
    /// <summary>수관 실루엣. 원뿔은 침엽·유칼립투스, 구는 둥근 관목.</summary>
    public enum CanopyShape { Cone, Sphere }

    /// <summary>
    /// 연료 한 종류가 어떤 나무로 보이는가.
    ///
    /// 실루엣만 다르게 한다 — 높이·수관 비율·밀도. 색으로 위험도를 알리지 않는다.
    /// 위험은 격자 색(연소·진화·지연제)이 이미 말하고 있고, 나무까지 거들면
    /// 같은 정보를 두 번 칠하는 것이라 둘 다 안 읽힌다.
    /// </summary>
    [Serializable]
    public class TreeKind
    {
        public FuelType fuel;

        [Tooltip("다음 단계 교체 지점. 여기에 프리팹을 꽂으면 프리미티브 대신 그 메시를 쓴다.\n" +
                 "비어 있으면 줄기 원기둥 + 수관 원뿔/구로 그린다.")]
        public GameObject prefab;

        [Tooltip("셀 하나에 세울 그루 수. 0이면 이 연료에는 나무가 없다(초지·농지·도로).")]
        [Min(0)]
        public int treesPerCell = 3;

        [Tooltip("나무 전체 높이(m). 셀이 20m이므로 그 안에서 읽히는 크기여야 한다.")]
        [Min(0.1f)]
        public float heightMeters = 18f;

        [Tooltip("전체 높이 중 수관이 차지하는 비율. 낮으면 줄기가 긴 큰키나무, 높으면 덤불.")]
        [Range(0.2f, 0.95f)]
        public float canopyRatio = 0.65f;

        [Tooltip("수관 반지름(m).")]
        [Min(0.05f)]
        public float canopyRadiusMeters = 4f;

        [Tooltip("줄기 반지름(m).")]
        [Min(0.01f)]
        public float trunkRadiusMeters = 0.6f;

        public CanopyShape canopyShape = CanopyShape.Cone;

        [Tooltip("그루마다 높이를 ±이 비율만큼 흩뜨린다. 0이면 전부 같은 키라 격자 티가 난다.")]
        [Range(0f, 0.6f)]
        public float heightJitter = 0.3f;
    }

    /// <summary>
    /// 나무 표시에 필요한 것 전부. 코드에는 수치도 색도 두지 않는다.
    ///
    /// 이 단계는 룩이 아니라 배치와 성능 뼈대다. 실제 모델은 다음 단계에서
    /// <see cref="TreeKind.prefab"/> 한 곳에 꽂아 교체한다 — 그 외에는 아무것도
    /// 안 고쳐도 되도록 프리미티브 경로와 프리팹 경로가 같은 자리에서 갈린다.
    /// </summary>
    [CreateAssetMenu(fileName = "TreeLibrary", menuName = "Bushfire/Tree Library")]
    public class TreeLibrary : ScriptableObject
    {
        [Tooltip("연료별 나무. 목록에 없는 연료에는 나무가 서지 않는다.")]
        [SerializeField] private TreeKind[] kinds = Array.Empty<TreeKind>();

        [Header("색 — 위험도가 아니라 식생을 나타낸다")]
        [Tooltip("줄기 색. 팔레트와 따로 두는 이유는 나무가 지형 색 위에 얹히는 " +
                 "3D 오브젝트라 격자 팔레트와 축이 다르기 때문이다.")]
        [SerializeField] private Color trunkColor = new Color(0.28f, 0.21f, 0.16f);

        [SerializeField] private Color canopyColor = new Color(0.20f, 0.34f, 0.18f);

        [Tooltip("수관 색의 반대쪽 끝. 그루마다 이 둘 사이에서 색을 골라 쓴다.\n" +
                 "위험도가 아니라 나무 개체차를 나타낸다.")]
        [SerializeField] private Color canopyColorAlt = new Color(0.27f, 0.40f, 0.22f);

        [Tooltip("수관 변이 수. 그루마다 모양과 색이 한 벌씩 짝지어 배정된다.\n" +
                 "늘리면 다양해지지만 드로우콜이 그만큼 늘어난다.")]
        [Range(1, 6)]
        [SerializeField] private int canopyVariants = 4;

        public IReadOnlyList<TreeKind> Kinds => kinds;
        public Color TrunkColor => trunkColor;
        public Color CanopyColor => canopyColor;
        public Color CanopyColorAlt => canopyColorAlt;
        public int CanopyVariants => Mathf.Clamp(canopyVariants, 1, 6);

        /// <summary>
        /// 변이 번호에 해당하는 수관 색. 두 색 사이를 균등하게 나눈다.
        /// 색이 전부 이 애셋에서 나오므로 팔레트를 갈아 끼우면 같이 따라온다.
        /// </summary>
        public Color CanopyShade(int variant)
        {
            if (CanopyVariants <= 1) return canopyColor;

            float t = Mathf.Clamp(variant, 0, CanopyVariants - 1) / (float)(CanopyVariants - 1);
            return Color.Lerp(canopyColor, canopyColorAlt, t);
        }

        /// <summary>이 연료의 나무 설정. 없으면 null — 나무를 세우지 않는다.</summary>
        public TreeKind KindFor(FuelType fuel)
        {
            if (fuel == null || kinds == null) return null;

            foreach (TreeKind kind in kinds)
                if (kind != null && kind.fuel == fuel) return kind;

            return null;
        }
    }
}
