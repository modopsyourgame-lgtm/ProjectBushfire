using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// Meshy 모델을 같은 (모델 · 단계 · 재질)끼리 모아 <see cref="Graphics.RenderMeshInstanced"/>로 그린다(도시 다시 짓기 B1 · 2026-12-14).
    /// 매 프레임 Clear → Add … → Flush. 묶음 하나는 1,023개씩 끊어 한 번 — 묶음 수 · 단계별 개수는 검사(⑦)가 읽는다.
    /// </summary>
    public sealed class MeshyBatcher
    {
        public const int BatchSize = 1023;

        private readonly Dictionary<(MeshyModel model, int lod, Material material), List<Matrix4x4>> lists = new();
        private readonly List<(MeshyModel model, int lod, Material material)> order = new();
        private readonly Matrix4x4[] buffer = new Matrix4x4[BatchSize];

        /// <summary>직전 Flush의 그리기 호출 수(인스턴싱 묶음 수).</summary>
        public int DrawCalls { get; private set; }

        /// <summary>직전 Flush의 묶음 종류 수(모델 · 단계 · 재질).</summary>
        public int Groups { get; private set; }

        public int Instances { get; private set; }
        public readonly int[] InstancesByLod = new int[3];
        /// <summary>직전 Flush에서 화면 밖이라 안 넘긴 개수(측정용 · 아래 cull).</summary>
        public int CulledInstances { get; private set; }
        private readonly Plane[] planes = new Plane[6];
        private readonly List<Matrix4x4> visible = new();

        public void Clear()
        {
            foreach (List<Matrix4x4> list in lists.Values) list.Clear();
            order.Clear();
            Instances = 0;
            InstancesByLod[0] = InstancesByLod[1] = InstancesByLod[2] = 0;
        }

        /// <summary>placement = 모델 좌표(바닥 가운데 원점 · 앞 +Z) → 월드. 메시 → 모델 행렬은 여기서 곱한다.</summary>
        public void Add(MeshyModel model, int lod, Matrix4x4 placement, Material material = null)
        {
            if (model == null) return;
            lod = Mathf.Clamp(lod, 0, 2);
            material ??= model.Material(lod);
            if (material == null || model.Lod(lod) == null) return;
            var key = (model, lod, material);
            if (!lists.TryGetValue(key, out List<Matrix4x4> list)) lists.Add(key, list = new List<Matrix4x4>());
            if (list.Count == 0) order.Add(key);
            list.Add(placement * model.MeshToModel(lod));
            Instances++;
            InstancesByLod[lod]++;
        }

        /// <param name="cull">
        /// 주면(2026-12-20 성능 작업) 그림자를 안 드리우는 묶음에서 이 카메라 시야 밖에 있는 것은 넘기지 않는다 — 카메라 패스에만 그려지는 것이라
        /// 시야 밖이면 화면에 한 점도 안 남는다(그림은 같다). 판(빌보드 · 임포스터)은 셰이더가 카메라 쪽으로 돌리므로 메시 경계로 못 재 빼지 않는다.
        /// </param>
        public int Flush(int layer, ShadowCastingMode shadows = ShadowCastingMode.On, Camera cull = null)
        {
            DrawCalls = 0;
            CulledInstances = 0;
            Groups = order.Count;
            if (cull != null) GeometryUtility.CalculateFrustumPlanes(cull, planes);
            foreach (var key in order)
            {
                List<Matrix4x4> list = lists[key];
                Mesh mesh = key.model.Lod(key.lod);
                // 판(나무 빌보드 · 건물 임포스터)은 그림자를 안 드리운다 — 건물 임포스터의 그림자는 같은 자리 상자가 따로 드리운다.
                bool billboard = (key.model.billboard && key.lod > 0) || (key.model.impostor && key.lod == 1);
                var parameters = new RenderParams(key.material)
                {
                    layer = layer,
                    shadowCastingMode = billboard ? ShadowCastingMode.Off : shadows,
                    receiveShadows = true,
                    worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                };
                if (cull != null && parameters.shadowCastingMode == ShadowCastingMode.Off && !billboard)
                {
                    visible.Clear();
                    Bounds local = mesh.bounds;
                    foreach (Matrix4x4 m in list)
                        if (GeometryUtility.TestPlanesAABB(planes, WorldBounds(local, m))) visible.Add(m);
                    CulledInstances += list.Count - visible.Count;
                    list = visible;
                }
                for (int offset = 0; offset < list.Count; offset += BatchSize)
                {
                    int count = Mathf.Min(BatchSize, list.Count - offset);
                    list.CopyTo(offset, buffer, 0, count);
                    for (int sub = 0; sub < mesh.subMeshCount; sub++)
                    {
                        Graphics.RenderMeshInstanced(parameters, mesh, sub, buffer, count);
                        DrawCalls++;
                    }
                }
            }
            return DrawCalls;
        }

        /// <summary>메시 경계 상자를 행렬로 옮긴 월드 경계(축 정렬 · 넉넉한 쪽).</summary>
        public static Bounds WorldBounds(Bounds local, in Matrix4x4 m)
        {
            Vector3 c = m.MultiplyPoint3x4(local.center), e = local.extents;
            var extents = new Vector3(
                Mathf.Abs(m.m00) * e.x + Mathf.Abs(m.m01) * e.y + Mathf.Abs(m.m02) * e.z,
                Mathf.Abs(m.m10) * e.x + Mathf.Abs(m.m11) * e.y + Mathf.Abs(m.m12) * e.z,
                Mathf.Abs(m.m20) * e.x + Mathf.Abs(m.m21) * e.y + Mathf.Abs(m.m22) * e.z);
            return new Bounds(c, extents * 2f);
        }

        /// <summary>
        /// 빌보드(나무 단계 1 · 2) 자리 — 바닥 자리에서 세로로 서서 카메라 쪽(수평 방향)을 본다. 판은 −Z가 앞이다.
        /// </summary>
        public static Matrix4x4 BillboardPlacement(Vector3 worldBase, Camera camera, float scale)
        {
            Vector3 toCamera = camera != null ? camera.transform.position - worldBase : Vector3.back;
            toCamera.y = 0f;
            if (toCamera.sqrMagnitude < 1e-6f) toCamera = Vector3.back;
            Quaternion facing = Quaternion.LookRotation(-toCamera.normalized, Vector3.up);
            return Matrix4x4.TRS(worldBase, facing, Vector3.one * scale);
        }
    }
}
