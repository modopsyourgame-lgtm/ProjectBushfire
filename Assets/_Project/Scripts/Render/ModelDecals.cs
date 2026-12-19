using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// 덧붙임 조각 하나(모델 좌표 · 바닥 가운데 원점 · 앞 +Z · m). 면(<see cref="side"/>)이 조각의 축을 정한다 —
    /// 바깥 법선 n과 벽을 따라 가는 가로 축 u(앞 · 뒤 = 모델 X, 오른쪽 · 왼쪽 = 모델 Z). 세로는 늘 모델 Y.
    ///   <see cref="size"/> = (u 폭, 높이, n 깊이). 깊이 0 = n을 보는 납작한 네모 하나 · 깊이 &gt; 0 = 상자(여섯 면).
    ///   <see cref="center"/> = 네모 · 상자의 가운데.
    /// </summary>
    [Serializable]
    public sealed class ModelDecalPiece
    {
        public string kind;
        public string side;
        public Vector3 center;
        public Vector3 size;
    }

    [Serializable]
    public sealed class ModelDecalModel
    {
        public string id;
        public ModelDecalPiece[] pieces = Array.Empty<ModelDecalPiece>();
    }

    [Serializable]
    public sealed class ModelDecalFile
    {
        public int version = ModelDecals.Version;
        public ModelDecalModel[] models = Array.Empty<ModelDecalModel>();
    }

    /// <summary>
    /// Meshy 건물 모델 덧붙임(2026-12-20 · 5단계) — 모델은 못 고치므로(외부 에셋 · 더 깎지 않는다) 코드로 만든 조각을 모델 좌표로 얹어 모델과 같은 행렬로 그린다:
    ///   · 문이 안 그려진 모델(<see cref="ModelDoorInfo.Side"/> = None)의 정면 1층에 유리문 + 문틀 + 차양(돌출 건물 문과 같은 치수 · 색)
    ///   · 창 · 문이 없는 밋밋한 면(<see cref="ModelDoorInfo.IsBlank"/>)에 창(틀 + 어두운 유리)
    ///   · 평지붕 + 밋밋한 면의 지붕 가장자리에 낮은 난간
    /// 조각 자리는 편집기 굽기(<c>MeshyDecalBake</c>)가 모델 메시에서 벽 깊이를 재어 <c>Resources/Meshy/decals.json</c>에 담는다. 여기는 그 파일을 읽어
    /// 모델 id마다 메시 하나(색 칸별 서브메시)를 만들고, 매 프레임 <see cref="Clear"/> → <see cref="Add"/> … → <see cref="Flush"/>로 인스턴싱해 그린다.
    /// 좌우를 뒤집어 그리는 건물은 행렬의 배율이 음수라 면이 안팎으로 바뀐다 — 재질은 양면(Cull Off)이다. 그림자는 안 드리운다(받기만).
    /// 색은 팔레트 한 곳(<see cref="SlotColor"/>) — 타는 건물은 모델과 같은 식으로 어두워진다.
    /// </summary>
    public sealed class ModelDecals
    {
        public const string Resource = "Meshy/decals";
        public const int Version = 1;

        /// <summary>조각 종류 — 파일에 글자로 적힌다(주인은 여기).</summary>
        public const string Frame = "frame", Glass = "glass", Canopy = "canopy", WindowFrame = "windowFrame", WindowGlass = "windowGlass", Parapet = "parapet";

        /// <summary>색 칸(서브메시) 수 — 0 문틀 · 차양 · 1 유리(문 · 창) · 2 창틀 · 3 난간.</summary>
        public const int SlotCount = 4;

        public static int SlotOf(string kind) => kind switch
        {
            Frame or Canopy => 0,
            Glass or WindowGlass => 1,
            WindowFrame => 2,
            Parapet => 3,
            _ => -1,
        };

        /// <summary>색 칸의 색 — 문틀 · 유리는 돌출 건물 문과 같은 팔레트 항목이다.</summary>
        public static Color SlotColor(FirePalette palette, int slot) => slot switch
        {
            0 => palette.ExtrudeDoorFrame,
            1 => palette.ExtrudeDoorGlass,
            2 => palette.ModelWindowFrame,
            _ => palette.ModelParapet,
        };

        public static ModelSide ParseSide(string side) => side switch
        {
            "front" => ModelSide.Front, "back" => ModelSide.Back, "right" => ModelSide.Right, "left" => ModelSide.Left, _ => ModelSide.None,
        };

        /// <summary>면의 바깥 법선 n · 벽을 따라 가는 가로 축 u(모델 좌표). 굽기 · 메시 · 검사가 같이 읽는다.</summary>
        public static void SideAxes(ModelSide side, out Vector3 normal, out Vector3 across)
        {
            switch (side)
            {
                case ModelSide.Back: normal = Vector3.back; across = Vector3.right; break;
                case ModelSide.Right: normal = Vector3.right; across = Vector3.forward; break;
                case ModelSide.Left: normal = Vector3.left; across = Vector3.forward; break;
                default: normal = Vector3.forward; across = Vector3.right; break;
            }
        }

        // ── 파일 ──────────────────────────────────────────────────────

        private static Dictionary<string, ModelDecalModel> table;

        public static ModelDecalFile Parse(string json) =>
            string.IsNullOrEmpty(json) ? new ModelDecalFile() : JsonUtility.FromJson<ModelDecalFile>(json) ?? new ModelDecalFile();

        /// <summary>굽기 뒤 다시 읽게 한다(이미 만든 메시는 인스턴스의 <see cref="Release"/>가 지운다).</summary>
        public static void Reload() => table = null;

        public static int ModelCount { get { EnsureTable(); return table.Count; } }

        /// <summary>그 모델의 덧붙임(없으면 null).</summary>
        public static ModelDecalModel For(string modelId)
        {
            EnsureTable();
            return modelId != null && table.TryGetValue(modelId, out ModelDecalModel model) ? model : null;
        }

        private static void EnsureTable()
        {
            if (table != null) return;
            table = new Dictionary<string, ModelDecalModel>(StringComparer.Ordinal);
            TextAsset asset = Resources.Load<TextAsset>(Resource);
            if (asset == null) return;   // 굽기 전 — 덧붙임 없이 그린다
            ModelDecalFile file = Parse(asset.text);
            if (file.models == null) return;
            foreach (ModelDecalModel model in file.models)
                if (model != null && !string.IsNullOrEmpty(model.id) && model.pieces != null && model.pieces.Length > 0) table[model.id] = model;
        }

        // ── 메시 ──────────────────────────────────────────────────────

        /// <summary>모델 하나의 덧붙임 메시(모델 좌표 · 색 칸별 서브메시 <see cref="SlotCount"/>개 · 빈 칸은 빈 서브메시). 조각이 없으면 null.</summary>
        public static Mesh BuildMesh(ModelDecalModel model)
        {
            if (model?.pieces == null || model.pieces.Length == 0) return null;
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var indices = new List<int>[SlotCount];
            for (int s = 0; s < SlotCount; s++) indices[s] = new List<int>();
            foreach (ModelDecalPiece piece in model.pieces)
            {
                int slot = SlotOf(piece.kind);
                ModelSide side = ParseSide(piece.side);
                if (slot < 0 || side == ModelSide.None) continue;
                SideAxes(side, out Vector3 n, out Vector3 u);
                AppendPiece(positions, normals, indices[slot], piece.center, piece.size, n, u);
            }
            if (positions.Count == 0) return null;
            var mesh = new Mesh { name = "ModelDecals " + model.id };
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.subMeshCount = SlotCount;
            for (int s = 0; s < SlotCount; s++) mesh.SetTriangles(indices[s], s);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AppendPiece(List<Vector3> positions, List<Vector3> normals, List<int> indices, Vector3 c, Vector3 size, Vector3 n, Vector3 u)
        {
            Vector3 hu = u * (size.x * .5f), hv = Vector3.up * (size.y * .5f), hn = n * (size.z * .5f);
            if (size.z <= 1e-4f)
            {
                Quad(positions, normals, indices, c - hu - hv, c + hu - hv, c + hu + hv, c - hu + hv, n);
                return;
            }
            Quad(positions, normals, indices, c + hn - hu - hv, c + hn + hu - hv, c + hn + hu + hv, c + hn - hu + hv, n);        // 바깥 면
            Quad(positions, normals, indices, c - hn - hu - hv, c - hn + hu - hv, c - hn + hu + hv, c - hn - hu + hv, -n);       // 벽 쪽 면
            Quad(positions, normals, indices, c + hv - hu - hn, c + hv + hu - hn, c + hv + hu + hn, c + hv - hu + hn, Vector3.up);
            Quad(positions, normals, indices, c - hv - hu - hn, c - hv + hu - hn, c - hv + hu + hn, c - hv - hu + hn, Vector3.down);
            Quad(positions, normals, indices, c + hu - hn - hv, c + hu + hn - hv, c + hu + hn + hv, c + hu - hn + hv, u);
            Quad(positions, normals, indices, c - hu - hn - hv, c - hu + hn - hv, c - hu + hn + hv, c - hu - hn + hv, -u);
        }

        /// <summary>네모(a b c d) — 감는 방향을 법선에 맞춘다(삼각형 a b c의 앞 법선 = Cross(b − a, c − a) · 돌출 건물 메시와 같은 규칙).</summary>
        private static void Quad(List<Vector3> positions, List<Vector3> normals, List<int> indices, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
        {
            int s = positions.Count;
            positions.Add(a); positions.Add(b); positions.Add(c); positions.Add(d);
            for (int k = 0; k < 4; k++) normals.Add(n);
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), n) >= 0f) { indices.Add(s); indices.Add(s + 1); indices.Add(s + 2); indices.Add(s); indices.Add(s + 2); indices.Add(s + 3); }
            else { indices.Add(s); indices.Add(s + 2); indices.Add(s + 1); indices.Add(s); indices.Add(s + 3); indices.Add(s + 2); }
        }

        // ── 그리기 ────────────────────────────────────────────────────

        private const int BatchSize = 1023;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        private FirePalette palette;
        private readonly Dictionary<string, Mesh> meshes = new(StringComparer.Ordinal);   // 덧붙임이 없는 모델은 null을 담아 둔다
        private readonly Dictionary<int, Material> materials = new();
        private readonly Dictionary<(string id, int dark), List<Matrix4x4>> lists = new();
        private readonly List<(string id, int dark)> order = new();
        private readonly Matrix4x4[] buffer = new Matrix4x4[BatchSize];

        /// <summary>끄면 아무것도 안 그린다(「덧붙임 켬 / 끔」 비교 캡처 · 검사용).</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>직전 프레임에 얹은 건물 수 · 직전 <see cref="Flush"/>의 그리기 호출 수.</summary>
        public int Instances { get; private set; }
        public int DrawCalls { get; private set; }

        public void Bind(FirePalette firePalette)
        {
            Release();
            palette = firePalette;
        }

        public void Release()
        {
            foreach (Mesh mesh in meshes.Values) if (mesh != null) UnityEngine.Object.Destroy(mesh);
            meshes.Clear();
            foreach (Material material in materials.Values) if (material != null) UnityEngine.Object.Destroy(material);
            materials.Clear();
            lists.Clear();
            order.Clear();
            Instances = 0;
        }

        public void Clear()
        {
            foreach (List<Matrix4x4> list in lists.Values) list.Clear();
            order.Clear();
            Instances = 0;
        }

        /// <summary>
        /// 모델 하나를 얹는다 — modelToWorld = 그 모델을 그린 행렬(모델 좌표 → 월드 · <c>MeshToModel</c>을 곱하기 전 · 좌우 뒤집기 포함).
        /// dark = 그을음 단계(0 ~ <see cref="BuildingBoxes.DarkSteps"/> · 모델 재질과 같은 단계). 덧붙임이 없는 모델이면 아무 일도 없다.
        /// </summary>
        public void Add(string modelId, Matrix4x4 modelToWorld, int dark = 0)
        {
            if (!Enabled || palette == null || modelId == null || MeshFor(modelId) == null) return;
            var key = (modelId, Mathf.Clamp(dark, 0, BuildingBoxes.DarkSteps));
            if (!lists.TryGetValue(key, out List<Matrix4x4> list)) lists.Add(key, list = new List<Matrix4x4>());
            if (list.Count == 0) order.Add(key);
            list.Add(modelToWorld);
            Instances++;
        }

        public int Flush(int layer)
        {
            DrawCalls = 0;
            foreach (var key in order)
            {
                Mesh mesh = MeshFor(key.id);
                if (mesh == null) continue;
                List<Matrix4x4> list = lists[key];
                for (int slot = 0; slot < SlotCount; slot++)
                {
                    if (mesh.GetIndexCount(slot) == 0) continue;
                    var parameters = new RenderParams(MaterialFor(slot, key.dark))
                    {
                        layer = layer,
                        shadowCastingMode = ShadowCastingMode.Off,
                        receiveShadows = true,
                        worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                    };
                    for (int offset = 0; offset < list.Count; offset += BatchSize)
                    {
                        int count = Mathf.Min(BatchSize, list.Count - offset);
                        list.CopyTo(offset, buffer, 0, count);
                        Graphics.RenderMeshInstanced(parameters, mesh, slot, buffer, count);
                        DrawCalls++;
                    }
                }
            }
            return DrawCalls;
        }

        private Mesh MeshFor(string modelId)
        {
            if (meshes.TryGetValue(modelId, out Mesh mesh)) return mesh;
            mesh = BuildMesh(For(modelId));
            meshes[modelId] = mesh;
            return mesh;
        }

        private Material MaterialFor(int slot, int dark)
        {
            int key = slot * (BuildingBoxes.DarkSteps + 1) + dark;
            if (materials.TryGetValue(key, out Material material) && material != null) return material;
            Color color = SlotColor(palette, slot);
            color = Color.Lerp(color, color * palette.BuildingScorchShade, dark / (float)BuildingBoxes.DarkSteps);
            color.a = 1f;
            material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = $"Model Decal {slot} d{dark}", enableInstancing = true };
            material.SetColor(BaseColorId, color);
            material.SetFloat("_Smoothness", .12f);
            // 좌우 뒤집힌 건물(행렬 배율 음수)은 앞면 · 뒷면이 바뀐다 — 양면으로 그린다.
            if (material.HasProperty("_Cull")) material.SetFloat("_Cull", (float)CullMode.Off);
            materials[key] = material;
            return material;
        }
    }
}
