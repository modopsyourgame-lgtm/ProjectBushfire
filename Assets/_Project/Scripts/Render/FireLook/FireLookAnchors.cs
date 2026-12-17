using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>건물 모델 표면 위의 불 자리 하나(모델 좌표 — 바닥 가운데 원점 · 앞 +Z · m).</summary>
    [Serializable]
    public struct FireAnchor
    {
        public Vector3 p;     // 표면 위(벽 · 지붕) 점
        public Vector3 n;     // 바깥을 향한 법선
        public int f;         // 층(0부터 · 지붕은 −1)
    }

    [Serializable]
    public sealed class FireAnchorModel
    {
        public string id;
        public float height;
        public Vector3 size;
        public FireAnchor[] walls = Array.Empty<FireAnchor>();   // 퍼진 순서(처음 하나가 불이 시작하는 층의 벽 · 다음은 가장 먼 곳)
        public FireAnchor[] roofs = Array.Empty<FireAnchor>();
    }

    [Serializable]
    public sealed class FireAnchorFile
    {
        public int version = 1;
        public float floorHeight = FireLookAnchors.FloorHeightMeters;
        public FireAnchorModel[] models = Array.Empty<FireAnchorModel>();
    }

    /// <summary>
    /// 건물 모델별 「불이 나는 자리」(B3 · 2026-12-17). 편집기 굽기(<c>FireLookAnchorBake</c>)가 모델 메시에 광선을 쏴
    /// 층 높이 간격(3.2m)으로 사방 벽면과 지붕의 표면 점을 골라 <c>Resources/FireLook/anchors.json</c>에 담는다.
    /// 파일에 없는 모델 · 옛 도시의 상자 건물은 경계 상자 표면에서 같은 규칙으로 만든 자리를 쓴다.
    /// 자리는 퍼진 순서(가장 먼 곳 우선)라 앞에서부터 n개를 쓰면 사방에 고르게 퍼진다 — 세기가 오르면 개수가 는다.
    /// </summary>
    public static class FireLookAnchors
    {
        public const float FloorHeightMeters = 3.2f;
        public const string Resource = "FireLook/anchors";
        public const int MaxWalls = 24, MaxRoofs = 6;

        private static Dictionary<string, FireAnchorModel> table;
        private static readonly Dictionary<string, FireAnchorModel> boxCache = new();

        public static bool Loaded => table != null && table.Count > 0;
        public static int ModelCount => table?.Count ?? 0;

        public static void Reload() { table = null; boxCache.Clear(); }

        private static void Load()
        {
            if (table != null) return;
            table = new Dictionary<string, FireAnchorModel>();
            TextAsset asset = Resources.Load<TextAsset>(Resource);
            if (asset == null) return;
            FireAnchorFile file = JsonUtility.FromJson<FireAnchorFile>(asset.text);
            if (file?.models == null) return;
            foreach (FireAnchorModel model in file.models)
                if (model != null && !string.IsNullOrEmpty(model.id)) table[model.id] = model;
        }

        /// <summary>모델의 불 자리. 굽기 파일에 없으면 경계 상자에서 만든다(검사 · 옛 도시).</summary>
        public static FireAnchorModel For(string modelId, Vector3 sizeMeters)
        {
            Load();
            if (modelId != null && table.TryGetValue(modelId, out FireAnchorModel baked))
            {
                if (baked.roofs.Length == 0)   // 지붕이 톱니 · 요철이라 굽기에서 한 점도 못 고른 모델(공장) — 경계 상자 지붕 자리를 대신 쓴다
                    baked.roofs = FromBox(modelId, baked.size.sqrMagnitude > 0f ? baked.size : sizeMeters).roofs;
                return baked;
            }
            string key = modelId + "|" + sizeMeters.x.ToString("F1") + "|" + sizeMeters.y.ToString("F1") + "|" + sizeMeters.z.ToString("F1");
            if (!boxCache.TryGetValue(key, out FireAnchorModel box))
                boxCache[key] = box = FromBox(modelId, sizeMeters);
            return box;
        }

        /// <summary>경계 상자 표면에서 같은 규칙으로 자리를 만든다 — 굽기와 같은 순서 규칙(처음 = 둘째 층 · 다음 = 가장 먼 곳).</summary>
        public static FireAnchorModel FromBox(string id, Vector3 size)
        {
            float height = Mathf.Max(2f, size.y);
            int floors = Mathf.Clamp(Mathf.FloorToInt(height / FloorHeightMeters), 1, 20);
            var candidates = new List<FireAnchor>();
            float hx = size.x * .5f, hz = size.z * .5f;
            for (int f = 0; f < floors; f++)
            {
                float y = Mathf.Min(height * .95f, (f + .55f) * FloorHeightMeters);
                foreach (float u in new[] { -.25f, .25f })
                {
                    candidates.Add(new FireAnchor { p = new Vector3(hx, y, u * size.z), n = Vector3.right, f = f });
                    candidates.Add(new FireAnchor { p = new Vector3(-hx, y, u * size.z), n = Vector3.left, f = f });
                    candidates.Add(new FireAnchor { p = new Vector3(u * size.x, y, hz), n = Vector3.forward, f = f });
                    candidates.Add(new FireAnchor { p = new Vector3(u * size.x, y, -hz), n = Vector3.back, f = f });
                }
            }
            var roofs = new List<FireAnchor>();
            foreach (var (u, v) in new[] { (0f, 0f), (-.28f, -.25f), (.28f, .25f), (-.28f, .25f), (.28f, -.25f) })
                roofs.Add(new FireAnchor { p = new Vector3(u * size.x, height, v * size.z), n = Vector3.up, f = -1 });
            return new FireAnchorModel
            {
                id = id, height = height, size = size,
                walls = SpreadOrder(candidates, Mathf.Min(MaxWalls, HeightClassWalls(height))),
                roofs = SpreadOrder(roofs, Mathf.Min(MaxRoofs, HeightClassRoofs(height))),
            };
        }

        public static int HeightClassWalls(float height) => height < 12f ? 8 : height < 40f ? 14 : MaxWalls;
        public static int HeightClassRoofs(float height) => height < 12f ? 3 : height < 40f ? 4 : MaxRoofs;

        /// <summary>
        /// 처음 하나는 둘째 층(없으면 첫 층) 근처 — 불은 낮은 곳에서 시작한다. 다음부터는 이미 고른 것들에서 가장 먼 후보(가장 먼 점 순서).
        /// 같은 거리면 입력 순서 — 결정론.
        /// </summary>
        public static FireAnchor[] SpreadOrder(List<FireAnchor> candidates, int count)
        {
            var result = new List<FireAnchor>();
            if (candidates.Count == 0 || count <= 0) return result.ToArray();
            int first = 0;
            float best = float.MaxValue;
            for (int i = 0; i < candidates.Count; i++)
            {
                float score = Mathf.Abs(candidates[i].f - 1) * 100f + i * .001f;
                if (score < best) { best = score; first = i; }
            }
            var used = new bool[candidates.Count];
            result.Add(candidates[first]);
            used[first] = true;
            var nearest = new float[candidates.Count];
            for (int i = 0; i < nearest.Length; i++) nearest[i] = Distance(candidates[i], candidates[first]);
            while (result.Count < Mathf.Min(count, candidates.Count))
            {
                int pick = -1;
                float far = -1f;
                for (int i = 0; i < candidates.Count; i++)
                    if (!used[i] && nearest[i] > far) { far = nearest[i]; pick = i; }
                if (pick < 0) break;
                used[pick] = true;
                result.Add(candidates[pick]);
                for (int i = 0; i < nearest.Length; i++) nearest[i] = Mathf.Min(nearest[i], Distance(candidates[i], candidates[pick]));
            }
            return result.ToArray();
        }

        // 층 차이를 거리에 조금 더해 한 면에 몰리지 않게 사방 · 여러 층으로 퍼뜨린다.
        private static float Distance(FireAnchor a, FireAnchor b) =>
            Vector3.Distance(a.p, b.p) + Mathf.Abs(a.f - b.f) * .6f + (1f - Vector3.Dot(a.n, b.n)) * 2f;
    }
}
