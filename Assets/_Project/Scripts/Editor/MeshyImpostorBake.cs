using System.IO;
using Bushfire.Render;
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
            Object.DestroyImmediate(read);
            target.Release();
            Object.DestroyImmediate(target);
            return atlas;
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
