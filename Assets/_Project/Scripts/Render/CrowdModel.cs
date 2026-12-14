using System;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 사람 모델 하나를 인스턴싱용으로 구운 것(B2 · 2026-12-15): 가벼운 메시(뼈 번호 · 가중치를 uv1 · uv2에) +
    /// 동작마다 프레임별 뼈 행렬을 담은 텍스처. <c>CrowdModelBake</c>(에디터)가 만들고 <c>CrowdRenderer</c>가 그린다.
    /// </summary>
    public sealed class CrowdModel : ScriptableObject
    {
        [Serializable]
        public struct Clip
        {
            public string name;
            public int start, frames;
            public float fps;
            /// <summary>이 동작이 자연스러운 이동 속도(m/s). 서 있기는 0.</summary>
            public float speed;
        }

        /// <summary>인스턴싱을 켠 재질 자산 — 자산으로 있어야 빌드가 인스턴싱 변형을 남긴다(실행 중에 만든 재질은 조용히 안 그려졌다).</summary>
        public Material material;
        public Mesh mesh;
        /// <summary>서 있는 첫 자세를 구운 고정 메시 — 외곽선 · 선택 원 크기용.</summary>
        public Mesh poseMesh;
        public Texture2D bones;
        public float heightMeters;
        /// <summary>모델이 앞(+Z)을 보게 돌리는 각.</summary>
        public float yawOffset;
        public Clip[] clips;

        public bool TryClip(string name, out Clip clip)
        {
            foreach (Clip c in clips)
                if (c.name == name) { clip = c; return true; }
            clip = default;
            return false;
        }

        /// <summary>동작의 <paramref name="time"/>초 때 프레임(텍스처 줄). 동작이 없으면 서 있기 첫 줄.</summary>
        public int Frame(string name, float time)
        {
            if (!TryClip(name, out Clip clip) && !TryClip("idle", out clip)) return 0;
            int i = Mathf.FloorToInt(Mathf.Repeat(time, clip.frames / clip.fps) * clip.fps);
            return clip.start + Mathf.Clamp(i, 0, clip.frames - 1);
        }

        private static readonly System.Collections.Generic.Dictionary<string, CrowdModel> cache = new();

        /// <summary>Resources/Crowd/&lt;id&gt; — 없으면 null(부른 쪽이 옛 모양으로).</summary>
        public static CrowdModel Get(string id)
        {
            if (!cache.TryGetValue(id, out CrowdModel model) || model == null)
                cache[id] = model = Resources.Load<CrowdModel>("Crowd/" + id);
            return model;
        }
    }
}
