using System.Collections.Generic;
using System.IO;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 건물 임포스터 굽기(도시 다듬기 · 2026-12-16 → 블록 채우기 2026-12-17에 16방향 × 4높이각으로) — Meshy v2 모델을 <see cref="BuildingImpostorAtlas"/>의 방향 · 높이각에서 그려 그림 한 장(아틀라스)에 담는다.
    /// 나무 임포스터(<see cref="TreeBake"/>)와 같은 방식이다. 판의 크기는 모델 좌표(실제 m) 기준 — 모델 가운데(바닥에서 높이의 절반)를 중심으로
    /// 가장 먼 꼭짓점까지의 거리(반지름)를 반 변으로 쓴다. 그래픽 장치가 있어야 한다.
    /// </summary>
    public static class MeshyImpostorBake
    {
        public const int Tile = BuildingImpostorAtlas.TilePixels, Supersample = 3;   // 홀수 — 2×2는 가장자리 절반 덮임이 늘 「켜짐」으로 읽혀 실루엣이 한 픽셀 두꺼웠다
        private static readonly float[] Elevations = BuildingImpostorAtlas.ElevationDegrees;
        public const string CardPath = "Assets/Art/Meshy/Baked/building_card.asset";

        /// <summary>굽는다 → 아틀라스 그림 · 판 반 변 · 판 가운데 높이. meshToModel = 메시 좌표 → 모델 좌표(실제 크기 · 바닥 가운데 원점 · 앞 +Z).</summary>
        public static Texture2D Bake(string id, Mesh mesh, Matrix4x4 meshToModel, Texture2D albedo, Bounds modelBounds, out float radius, out float centerY)
        {
            centerY = modelBounds.center.y;
            var centre = new Vector3(0f, centerY, 0f);
            radius = 0f;
            foreach (Vector3 v in mesh.vertices)
                radius = Mathf.Max(radius, (meshToModel.MultiplyPoint3x4(v) - centre).magnitude);
            radius *= 1.02f;

            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Scripts/Editor/BuildingImpostorBake.shader");
            var material = new Material(shader);
            material.SetTexture("_BaseMap", albedo);
            // 덧붙임(2026-12-20 3차 — 문 없는 모델의 유리문 · 밋밋한 면의 창 · 난간 · ModelDecals)도 같이 굽는다. 안 구우면 먼 거리(임포스터)에서 다시 「창 없는 상자」로 보인다.
            Mesh decalMesh = ModelDecals.BuildMesh(ModelDecals.For(id));
            var decalMaterials = new List<Material>();
            var decalTextures = new List<Texture2D>();
            if (decalMesh != null)
            {
                FirePalette palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
                for (int slot = 0; slot < decalMesh.subMeshCount; slot++)
                {
                    var one = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    one.SetPixel(0, 0, palette != null ? ModelDecals.SlotColor(palette, slot) : Color.gray);
                    one.Apply();
                    decalTextures.Add(one);
                    var colour = new Material(shader);
                    colour.SetTexture("_BaseMap", one);
                    decalMaterials.Add(colour);
                }
            }
            int size = Tile * Supersample;
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var read = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var atlas = new Texture2D(Tile * BuildingImpostorAtlas.Views, Tile * BuildingImpostorAtlas.Rows, TextureFormat.RGBA32, false);
            Matrix4x4 projection = Matrix4x4.Ortho(-radius, radius, -radius, radius, .01f, radius * 6f);
            for (int row = 0; row < BuildingImpostorAtlas.Rows; row++)
                for (int column = 0; column < BuildingImpostorAtlas.Views; column++)
                {
                    float az = column * 360f / BuildingImpostorAtlas.Views * Mathf.Deg2Rad, el = Elevations[row] * Mathf.Deg2Rad;
                    Vector3 eye = centre + new Vector3(Mathf.Sin(az) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Cos(az) * Mathf.Cos(el)) * radius * 3f;
                    Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) *
                                     Matrix4x4.TRS(eye, Quaternion.LookRotation(centre - eye, Vector3.up), Vector3.one).inverse;
                    var commands = new CommandBuffer();
                    commands.SetRenderTarget(target);
                    commands.ClearRenderTarget(true, true, new Color(0f, 0f, 0f, 0f));
                    commands.SetViewProjectionMatrices(view, projection);
                    commands.DrawMesh(mesh, meshToModel, material, 0, 0);
                    for (int slot = 0; slot < decalMaterials.Count; slot++)
                        if (decalMesh.GetSubMesh(slot).indexCount > 0) commands.DrawMesh(decalMesh, Matrix4x4.identity, decalMaterials[slot], slot, 0);
                    Graphics.ExecuteCommandBuffer(commands);
                    commands.Release();
                    RenderTexture.active = target;
                    read.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    RenderTexture.active = null;
                    Color[] pixels = read.GetPixels();
                    var tile = new Color[Tile * Tile];
                    for (int y = 0; y < Tile; y++)
                        for (int x = 0; x < Tile; x++)
                        {
                            float r = 0, g = 0, b = 0, a = 0;
                            for (int sy = 0; sy < Supersample; sy++)
                                for (int sx = 0; sx < Supersample; sx++)
                                {
                                    Color c = pixels[(y * Supersample + sy) * size + x * Supersample + sx];
                                    r += c.r * c.a; g += c.g * c.a; b += c.b * c.a; a += c.a;
                                }
                            tile[y * Tile + x] = a > 0 ? new Color(r / a, g / a, b / a, a / (Supersample * Supersample)) : new Color(0, 0, 0, 0);
                        }
                    atlas.SetPixels(column * Tile, row * Tile, Tile, Tile, tile);
                }
            Bleed(atlas);
            atlas.Apply();
            Object.DestroyImmediate(material);
            foreach (Material m in decalMaterials) Object.DestroyImmediate(m);
            foreach (Texture2D t in decalTextures) Object.DestroyImmediate(t);
            if (decalMesh != null) Object.DestroyImmediate(decalMesh);
            Object.DestroyImmediate(read);
            target.Release();
            Object.DestroyImmediate(target);
            return atlas;
        }

        /// <summary>
        /// 덧붙임이 있는 건물 모델의 임포스터 아틀라스만 다시 굽는다(2026-12-20 · 그래픽 장치 필요 — -nographics 불가). 프리팹 · 재질 · 메시는 안 건드리고
        /// <c>Baked/&lt;id&gt;_impostor.png</c>만 덮어쓴다(판 반 변 · 가운데 높이는 프리팹 값 그대로라 재질 값이 안 바뀐다). 덧붙임을 다시 구우면(MeshyDecalBake) 이것도 다시 돌린다.
        /// 모델 전체 가져오기(Import Meshy Models)도 같은 <see cref="Bake"/>를 지나므로 덧붙임이 들어간다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Rebake Impostors With Model Decals")]
        public static void RebakeDecalModels()
        {
            int done = 0;
            foreach (string id in ModelDoors.BuildingModelIds)
            {
                if (ModelDecals.For(id) == null) continue;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/_Project/Resources/Meshy/{id}.prefab");
                MeshyModel model = prefab != null ? prefab.GetComponent<MeshyModel>() : null;
                if (model == null || model.lods[0] == null || model.materials[0] == null || !model.impostor) { Debug.LogWarning($"[임포스터 다시 굽기] {id} — 프리팹 · 원본 메시 · 재질이 없다"); continue; }
                var albedo = model.materials[0].GetTexture("_BaseMap") as Texture2D;
                var bounds = new Bounds(new Vector3(0f, model.impostorCenterY, 0f), model.sizeMeters);
                Texture2D atlas = Bake(id, model.lods[0], model.meshToModel[0], albedo, bounds, out float radius, out float centerY);
                SaveAtlas(id, atlas, MeshyModelImport.BakedFolder);
                Debug.Log($"[임포스터 다시 굽기] {id} — 판 반 변 {radius:F3}(프리팹 {model.impostorRadius:F3}) · 가운데 높이 {centerY:F3}(프리팹 {model.impostorCenterY:F3})");
                done++;
            }
            AssetDatabase.Refresh();
            Debug.Log($"[임포스터 다시 굽기] 덧붙임 모델 {done}개");
        }

        public static void RebakeDecalModelsBatch()
        {
            RebakeDecalModels();
            EditorApplication.Exit(0);
        }

        /// <summary>아틀라스를 PNG로 저장하고 임포스터에 맞게 가져온다(알파 · 밉맵 · 늘리기 없음).</summary>
        public static Texture2D SaveAtlas(string id, Texture2D atlas, string folder)
        {
            string png = $"{folder}/{id}_impostor.png";
            File.WriteAllBytes(png, atlas.EncodeToPNG());
            Object.DestroyImmediate(atlas);
            AssetDatabase.ImportAsset(png);
            var importer = (TextureImporter)AssetImporter.GetAtPath(png);
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.anisoLevel = 4;
            importer.maxTextureSize = 4096;
            importer.npotScale = TextureImporterNPOTScale.None;   // 3072 × 640 그대로(가까운 2의 거듭제곱으로 늘리면 타일이 어긋나 다시 표집된다)
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(png);
        }

        /// <summary>임포스터 판(−1~1 네 꼭짓점 · 셰이더가 카메라를 보게 세운다).</summary>
        public static Mesh Card()
        {
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(CardPath);
            if (existing != null) return existing;
            var card = new Mesh { name = "Building card" };
            card.vertices = new[] { new Vector3(-1, -1), new Vector3(1, -1), new Vector3(1, 1), new Vector3(-1, 1) };
            card.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
            card.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            card.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            card.bounds = new Bounds(Vector3.zero, Vector3.one * 4000f);
            AssetDatabase.CreateAsset(card, CardPath);
            return card;
        }

        /// <summary>투명한 곳의 색을 이웃 색으로 채워 밉맵에서 검은 테가 안 생기게.</summary>
        private static void Bleed(Texture2D atlas)
        {
            Color[] p = atlas.GetPixels();
            int w = atlas.width, h = atlas.height;
            for (int pass = 0; pass < 8; pass++)
            {
                var next = (Color[])p.Clone();
                for (int y = 1; y < h - 1; y++)
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = y * w + x;
                        if (p[i].a > 0f || p[i].r + p[i].g + p[i].b > 0f) continue;
                        foreach (int n in new[] { i - 1, i + 1, i - w, i + w })
                            if (p[n].a > 0f || p[n].r + p[n].g + p[n].b > 0f) { next[i] = new Color(p[n].r, p[n].g, p[n].b, 0f); break; }
                    }
                p = next;
            }
            atlas.SetPixels(p);
        }
    }
}
