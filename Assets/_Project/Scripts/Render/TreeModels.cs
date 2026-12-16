using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// 나무 모델 종류(B2 · 2026-12-15) — 높이 1m · 바닥 0으로 맞춘 가벼운 메시와, 여러 방향에서 구운 임포스터.
    /// <c>TreeBake</c>(에디터)가 만들고 <see cref="TreeScatter"/>(숲)와 <see cref="CityStreets"/>(가로수 · 공원)가 같이 쓴다.
    /// </summary>
    public sealed class TreeModels : ScriptableObject
    {
        [Serializable]
        public struct Species
        {
            public string id;
            public Mesh mesh;
            public Material model, impostor;
            /// <summary>높이 1m일 때 가로 폭(m) — 가림 판정 범위.</summary>
            public float width;
        }

        public const int Views = 8, Elevations = 3;
        public Species[] species;
        /// <summary>임포스터 판(−1~1 네 꼭짓점) — 셰이더가 카메라를 보게 세운다.</summary>
        public Mesh card;

        public int IndexOf(string id)
        {
            for (int i = 0; i < species.Length; i++)
                if (species[i].id == id) return i;
            return -1;
        }

        private static TreeModels cache;
        public static TreeModels Shared => cache != null ? cache : cache = Resources.Load<TreeModels>("City/TreeModels");

        /// <summary>바람(xy = 방향 · z = 세기 · w = 시각) — 나무 셰이더 전역.</summary>
        public static void SetWind(Vector2 direction, float strength, float time)
        {
            Vector2 d = direction.sqrMagnitude > 1e-4f ? direction.normalized : Vector2.right;
            Shader.SetGlobalVector("_BushWind", new Vector4(d.x, d.y, Mathf.Lerp(.5f, 1.5f, strength), time));
        }

        /// <summary>이 거리(m)보다 먼 나무는 임포스터. 품질 설정이 바꾼다.</summary>
        public static float ImpostorDistance { get; set; } = 200f;
    }

    /// <summary>
    /// 인스턴스를 가까운 것(모델)과 먼 것(임포스터)으로 나눠 제출한다. 가까운 모델은 화면 밖이면 뺀다(그림자 여유 포함).
    /// </summary>
    public sealed class TreeSplit
    {
        private Matrix4x4[] near = new Matrix4x4[1023], far = new Matrix4x4[1023];
        private readonly Plane[] planes = new Plane[6];
        private Vector3 eye;

        public int Near { get; private set; }
        public int Far { get; private set; }

        public void Begin(Camera camera)
        {
            eye = camera.transform.position;
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            Near = Far = 0;
        }

        /// <summary>제출한 그리기 호출 수를 돌려준다.</summary>
        public int Submit(RenderParams modelParameters, Mesh model, RenderParams cardParameters, Mesh card,
                          Matrix4x4[] matrices, int offset, int count)
        {
            float distance = TreeModels.ImpostorDistance;
            int calls = 0, n = 0, f = 0;
            for (int i = offset; i < offset + count; i++)
            {
                Matrix4x4 m = matrices[i];
                float dx = m.m03 - eye.x, dy = m.m13 - eye.y, dz = m.m23 - eye.z;
                // 작은 나무(덤불 · 가로수)는 더 가까이서 임포스터로 — 화면에서 차지하는 크기가 작다.
                float limit = distance * Mathf.Clamp(m.m11 / 16f, .5f, 1f);
                if (dx * dx + dy * dy + dz * dz < limit * limit)
                {
                    var centre = new Vector3(m.m03, m.m13 + m.m11 * .5f, m.m23);
                    float radius = Mathf.Max(m.m11, 4f) * 1.2f;
                    bool inside = true;
                    foreach (Plane plane in planes)
                        if (plane.GetDistanceToPoint(centre) < -radius) { inside = false; break; }
                    if (!inside) continue;
                    near[n++] = m;
                    if (n == near.Length) { Graphics.RenderMeshInstanced(modelParameters, model, 0, near, n); calls++; Near += n; n = 0; }
                }
                else
                {
                    far[f++] = m;
                    if (f == far.Length) { Graphics.RenderMeshInstanced(cardParameters, card, 0, far, f); calls++; Far += f; f = 0; }
                }
            }
            if (n > 0) { Graphics.RenderMeshInstanced(modelParameters, model, 0, near, n); calls++; Near += n; }
            if (f > 0) { Graphics.RenderMeshInstanced(cardParameters, card, 0, far, f); calls++; Far += f; }
            return calls;
        }
    }
}
