using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 사다리차 Meshy 모델(<c>ladder_truck</c>)을 차체와 사다리 둘로 자른 결과(2026-12-20 · 사다리차 1단계).
    /// 두 메시는 이미 모델 좌표(실제 크기 · 바닥 가운데 원점 · 앞 +Z)라 따로 변환이 없다.
    /// 만드는 곳은 <c>Editor/LadderTruckSplit.cs</c> 하나 — 고치면 그 메뉴를 다시 돌린다.
    /// 사다리 메시는 <see cref="pivot"/>(사다리 뒤쪽 받침 · 회전 축)을 원점으로 옮겨 두었다 — 그리는 쪽은 받침 자리로 옮긴 뒤 돌리기만 하면 된다.
    /// </summary>
    public sealed class LadderTruckParts : ScriptableObject
    {
        public const string ResourcePath = "Meshy/ladder_truck_parts";

        /// <summary>사다리를 뺀 차체(회전대 · 받침 포함). 모델 좌표.</summary>
        public Mesh body;
        /// <summary>사다리 한 마디. 원점 = 회전 축(뒤 끝 아래), 길이 방향 +Z(차 앞쪽), 위 +Y.</summary>
        public Mesh ladder;
        /// <summary>회전 축 자리(모델 좌표). 사다리 뒤 끝 · 사다리 바닥 높이 · 차 가운데 줄.</summary>
        public Vector3 pivot;
        /// <summary>사다리 한 마디 길이(m) · 폭(m) · 높이(m).</summary>
        public float ladderLength, ladderWidth, ladderHeight;
        /// <summary>자를 때 생긴 열린 모서리 수(차체 · 사다리) — 검사가 다시 본다.</summary>
        public int bodyOpenEdges, ladderOpenEdges;
        /// <summary>두 메시가 쓰는 재질(원본 모델 재질에서 양면만 켠 것 — 잘린 자리의 구멍 안쪽이 비어 보이지 않게).</summary>
        public Material material;

        private static LadderTruckParts cached;
        private static bool looked;

        public static LadderTruckParts Get()
        {
            if (!looked) { cached = Resources.Load<LadderTruckParts>(ResourcePath); looked = true; }
            return cached;
        }
    }
}
