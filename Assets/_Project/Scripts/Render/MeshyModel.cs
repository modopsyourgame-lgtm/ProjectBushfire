using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>Meshy 모델의 쓰임(가져오기가 정한다 · 크기 맞추는 규칙과 먼 단계 모양이 갈린다).</summary>
    public enum MeshyCategory { Building = 0, Vehicle = 1, Aircraft = 2, Prop = 3, Tree = 4 }

    /// <summary>
    /// Meshy 모델 프리팹 하나(도시 다시 짓기 B1 · 2026-12-14 · <c>Resources/Meshy/&lt;id&gt;</c>). 편집기 가져오기
    /// (<c>MeshyModelImport</c>)가 만든다 — 단계마다 메시 → 모델 행렬(<see cref="meshToModel"/>)이 실제 크기 · 바닥 y=0 · 가로 가운데 원점 ·
    /// 앞 +Z로 옮긴다. 그리는 쪽은 「자리 · 방향 행렬 × meshToModel」을 넘기면 된다.
    ///   단계 0 = 가져온 모델(Meshy v2 · 더 깎지 않는다) · 1 = 건물은 v2 모델로 구운 임포스터 판(<see cref="impostor"/>) · 2 = 같은 크기 · 평균색 상자.
    ///   나무는 1 · 2가 빌보드(세로 판 하나). 차 · 장비 · 소품은 단계 1이 상자와 같다(면을 줄인 중간 모델은 없다 — 2026-12-16).
    /// </summary>
    public sealed class MeshyModel : MonoBehaviour
    {
        public string id;
        public MeshyCategory category;

        /// <summary>manifest.json의 real_size 문구 그대로(검사가 다시 읽어 크기를 대 본다).</summary>
        public string realSize;

        /// <summary>구운 메시(단계 0)의 경계 크기(m).</summary>
        public Vector3 sizeMeters;

        public Mesh[] lods = new Mesh[3];

        /// <summary>단계마다 메시 좌표 → 모델 좌표(실제 크기 · 바닥 가운데 원점 · 앞 +Z). 상자 · 빌보드는 단위 행렬.</summary>
        public Matrix4x4[] meshToModel = { Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity };
        public Material[] materials = new Material[3];

        /// <summary>단계 1 · 2가 카메라를 보는 세로 판(나무).</summary>
        public bool billboard;

        /// <summary>단계 1이 건물 임포스터 판이다(8방향 × 3높이각 · 셰이더가 카메라를 보게 세운다).</summary>
        public bool impostor;
        /// <summary>임포스터 판 반 변(모델 좌표 m) · 판 가운데 높이(m) — 구울 때 정한 값을 셰이더가 읽는다.</summary>
        public float impostorRadius, impostorCenterY;

        /// <summary>단계 2 상자 · 빌보드가 쓰는 평균색(어둡게 할 때도 쓴다).</summary>
        public Color averageColor = Color.gray;

        public Mesh Lod(int level) => lods[Mathf.Clamp(level, 0, 2)] ?? lods[0];
        public Material Material(int level) => materials[Mathf.Clamp(level, 0, 2)] ?? materials[0];
        public Matrix4x4 MeshToModel(int level) => meshToModel != null && meshToModel.Length == 3 ? meshToModel[Mathf.Clamp(level, 0, 2)] : Matrix4x4.identity;
    }

    /// <summary>Meshy 프리팹 찾기(한 번 읽어 둔다). 없으면 null — 그리는 쪽은 옛 상자 · 코드 메시로 돌아간다.</summary>
    public static class MeshyLibrary
    {
        public const string ResourceFolder = "Meshy";
        private static readonly Dictionary<string, MeshyModel> cache = new();

        public static MeshyModel Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (cache.TryGetValue(id, out MeshyModel model) && model != null) return model;
            GameObject prefab = Resources.Load<GameObject>(ResourceFolder + "/" + id);
            model = prefab != null ? prefab.GetComponent<MeshyModel>() : null;
            if (model != null && model.lods[0] == null) model = null;
            cache[id] = model;
            return model;
        }

        /// <summary>
        /// 화면에 보이는 크기(px)로 단계를 고른다 — 모델의 가장 큰 변을 카메라 거리 · 세로 시야각으로 화면에 옮긴 값.
        /// 단계 0 ≥ <see cref="Lod0Pixels"/> · 단계 1 ≥ <see cref="Lod1Pixels"/> · 그 밖 단계 2(임시값 · 2026-12-14).
        /// </summary>
        public const float Lod0Pixels = 90f, Lod1Pixels = 14f;

        public static float ProjectedPixels(Camera camera, Vector3 worldCenter, float sizeMeters) =>
            camera == null ? 0f : ProjectedPixels(camera.transform.position, camera.fieldOfView, camera.pixelHeight, worldCenter, sizeMeters);

        public static float ProjectedPixels(Vector3 cameraPosition, float fieldOfViewDegrees, float screenHeight, Vector3 worldCenter, float sizeMeters)
        {
            float distance = Mathf.Max(.01f, Vector3.Distance(cameraPosition, worldCenter));
            float viewHeight = 2f * distance * Mathf.Tan(fieldOfViewDegrees * .5f * Mathf.Deg2Rad);
            return sizeMeters / Mathf.Max(1e-4f, viewHeight) * screenHeight;
        }

        public static int LodFor(float pixels) => pixels >= Lod0Pixels ? 0 : pixels >= Lod1Pixels ? 1 : 2;

        /// <summary>
        /// 모델 종류별 단계(2026-12-16 · Meshy v2) — 면을 줄인 중간 모델(옛 단계 1)은 건물 · 차를 구겨진 돌처럼 만들어 없앴다. v2 모델은 더 깎지 않는다.
        /// 건물 · 소품: 문턱(<see cref="DetailPixels"/>) 이상이면 원본(단계 0) · 그 아래 <see cref="ImpostorMinPixels"/> 이상이면 임포스터(단계 1) · 그 밖은 평균색 상자(단계 2).
        /// 차와 장비 · 항공기: <see cref="VehicleDetailPixels"/> 이상이면 원본, 아래면 상자. 나무는 원본이 무거워(가로수 26만 면) <see cref="TreeDetailPixels"/> 이상에서만 원본, 그 밖은 빌보드.
        /// </summary>
        public static int LodFor(MeshyModel model, float pixels)
        {
            if (model != null && model.billboard) return pixels >= TreeDetailPixels ? 0 : pixels >= Lod1Pixels ? 1 : 2;
            bool vehicle = model != null && model.category is MeshyCategory.Vehicle or MeshyCategory.Aircraft;
            if (pixels >= (vehicle ? VehicleDetailPixels : DetailPixels)) return 0;
            return DemotedLod(model, pixels);
        }

        /// <summary>원본을 못 쓸 때(문턱 아래 · 원본 예산 밖)의 단계 — 임포스터가 있으면 임포스터, 아주 작으면 상자.</summary>
        public static int DemotedLod(MeshyModel model, float pixels) =>
            // 임포스터가 있는 차(급수차)는 먼 거리에서 상자 대신 임포스터(2026-12-23) — 차의 원본 문턱 6px가 임포스터 최소 크기보다 작다.
            model != null && model.impostor && (pixels >= ImpostorMinPixels || model.category == MeshyCategory.Vehicle) ? 1 : 2;

        /// <summary>임포스터로 그리는 가장 작은 화면 크기(px · 임시값 2026-12-16) — 이보다 작으면 상자.</summary>
        public const float ImpostorMinPixels = 7f;

        /// <summary>
        /// 원본으로 그리는 화면 크기(px · 임시값) — 건물 · 소품은 아래 <see cref="DefaultDetailPixels"/> · 차 · 장비 · 항공기 6(수십 대뿐이라 일반 줌에서도 원본 — 상자가 되면 장비가 안 읽힌다) ·
        /// 나무 160.
        /// </summary>
        public const float VehicleDetailPixels = 6f, TreeDetailPixels = 160f;

        /// <summary>건물 · 소품의 원본 문턱(px) — 상수가 아니라 값인 것은 자체 검사가 문턱별 프레임을 한 번에 재기 위해서다(게임은 바꾸지 않는다).</summary>
        public static float DetailPixels = DefaultDetailPixels;
        public const float DefaultDetailPixels = 40f;   // 60 → 40(도시 블록 채우기 2026-12-17 · 임포스터가 맞아져 더 멀리서 바꿔도 비틀리지 않는다)
    }
}
