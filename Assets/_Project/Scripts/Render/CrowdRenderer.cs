using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// 사람 모델을 모델별 한 번의 인스턴싱으로 그린다 — 뼈 행렬은 구운 텍스처에서 읽는다(GPU 스키닝).
    /// 인스턴스마다 다른 것은 위치와 동작 프레임뿐이다.
    /// </summary>
    public sealed class CrowdRenderer
    {
        private const int Batch = 1023;
        private static readonly int FrameId = Shader.PropertyToID("_CrowdFrame");

        private sealed class Group
        {
            public readonly List<Matrix4x4> matrices = new();
            public readonly List<float> frames = new();
        }

        private readonly Dictionary<CrowdModel, Group> groups = new();
        private readonly Matrix4x4[] matrixBuffer = new Matrix4x4[Batch];
        private readonly float[] frameBuffer = new float[Batch];
        private MaterialPropertyBlock block;

        /// <summary>마지막 <see cref="Flush"/>가 넘긴 인스턴스 수(검사용).</summary>
        public int Drawn { get; private set; }

        private Group GroupFor(CrowdModel model)
        {
            if (!groups.TryGetValue(model, out Group group)) groups[model] = group = new Group();
            return group;
        }

        public void Add(CrowdModel model, int frame, in Matrix4x4 matrix)
        {
            Group group = GroupFor(model);
            group.matrices.Add(matrix);
            group.frames.Add(frame);
        }

        public void Flush(Camera camera, int layer)
        {
            Drawn = 0;
            block ??= new MaterialPropertyBlock();
            foreach (var pair in groups)
            {
                CrowdModel model = pair.Key;
                Group group = pair.Value;
                if (group.matrices.Count == 0) continue;
                var parameters = new RenderParams(model.material)
                {
                    camera = camera,
                    layer = layer,
                    shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true,
                    matProps = block,
                    worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                };
                for (int offset = 0; offset < group.matrices.Count; offset += Batch)
                {
                    int count = Mathf.Min(Batch, group.matrices.Count - offset);
                    group.matrices.CopyTo(offset, matrixBuffer, 0, count);
                    group.frames.CopyTo(offset, frameBuffer, 0, count);
                    block.Clear();
                    block.SetFloatArray(FrameId, frameBuffer);
                    Graphics.RenderMeshInstanced(parameters, model.mesh, 0, matrixBuffer, count);
                    Drawn += count;
                }
                group.matrices.Clear();
                group.frames.Clear();
            }
        }

        public void Release() => groups.Clear();
    }
}
