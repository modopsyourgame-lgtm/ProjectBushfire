using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Bushfire.Render;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 나무 모델을 <see cref="TreeModels"/>로 굽는다: 높이 1 · 바닥 0의 가벼운 메시(꼭짓점 묶기 · 둥근 노멀)와,
    /// 원본을 8방향 × 3높이각(35 · 57 · 78도)에서 그린 임포스터 그림. 그래픽 장치가 있어야 한다.
    /// 배치: <c>Bushfire.EditorTools.TreeBake.RunBatch</c>.
    /// </summary>
    public static class TreeBake
    {
        private const string OutDir = "Assets/_Project/Resources/City/Trees";
        private const string AssetPath = "Assets/_Project/Resources/City/TreeModels.asset";
        private const int Tile = 256, Supersample = 2;
        private static readonly float[] Elevations = { 35f, 57f, 78f };

        /// <summary>(종류, 원본 폴더, 가벼운 메시의 묶기 간격 — 높이 1 기준).</summary>
        private static readonly (string id, string folder, float cluster)[] Trees =
        {
            ("eucalyptus_tall", "Assets/Art/Meshy/Plants", 1f / 48f),
            ("eucalyptus_spread", "Assets/Art/Meshy/Plants", 1f / 28f),
            ("eucalyptus_tree", "Assets/Art/Meshy/Source", 1f / 40f),
            ("shrub", "Assets/Art/Meshy/Plants", 1f / 14f),
            ("street_tree", "Assets/Art/Meshy/Source", 1f / 28f),
        };

        [MenuItem("Tools/ProjectBushfire/City Look/Bake Trees")]
        public static void Bake()
        {
            var report = new StringBuilder("[나무 굽기]\n");
            Directory.CreateDirectory(OutDir);
            var bakeShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Scripts/Editor/ImpostorBake.shader");
            var treeShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Resources/Shaders/Tree.shader");
            var models = AssetDatabase.LoadAssetAtPath<TreeModels>(AssetPath);
            if (models == null)
            {
                models = ScriptableObject.CreateInstance<TreeModels>();
                AssetDatabase.CreateAsset(models, AssetPath);
            }
            foreach (Object sub in AssetDatabase.LoadAllAssetsAtPath(AssetPath))
                if (sub != models) Object.DestroyImmediate(sub, true);

            var species = new List<TreeModels.Species>();
            foreach (var (id, folder, cluster) in Trees)
            {
                (Mesh full, Texture2D albedo, int original) = CrowdModelBake.PlantMesh(id, 1f, 1f / 400f, folder);
                (Mesh lite, _, _) = CrowdModelBake.PlantMesh(id, 1f, cluster, folder);
                bool flat = full.bounds.size.z < full.bounds.size.x * .2f;
                if (flat) { full = Bush(full); lite = Bush(lite); }
                RoundNormals(full);
                RoundNormals(lite);
                lite.name = id;

                float radius = 0f, width = 0f;
                foreach (Vector3 p in full.vertices)
                {
                    radius = Mathf.Max(radius, (p - new Vector3(0f, .5f, 0f)).magnitude);
                    width = Mathf.Max(width, Mathf.Abs(p.x) * 2f, Mathf.Abs(p.z) * 2f);
                }

                Texture2D atlas = RenderAtlas(full, albedo, bakeShader, radius);
                string png = $"{OutDir}/{id}_impostor.png";
                File.WriteAllBytes(png, atlas.EncodeToPNG());
                Object.DestroyImmediate(atlas);
                AssetDatabase.ImportAsset(png);
                var importer = (TextureImporter)AssetImporter.GetAtPath(png);
                importer.alphaIsTransparency = true;
                importer.mipmapEnabled = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.anisoLevel = 4;
                importer.maxTextureSize = 2048;
                importer.textureCompression = TextureImporterCompression.CompressedHQ;
                importer.SaveAndReimport();

                var model = new Material(treeShader) { name = id + " model", enableInstancing = true };
                model.SetTexture("_BaseMap", albedo);
                var impostor = new Material(treeShader) { name = id + " impostor", enableInstancing = true };
                impostor.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(png));
                impostor.SetFloat("_Impostor", 1f);
                impostor.SetFloat("_Radius", radius);
                AssetDatabase.AddObjectToAsset(lite, models);
                AssetDatabase.AddObjectToAsset(model, models);
                AssetDatabase.AddObjectToAsset(impostor, models);
                species.Add(new TreeModels.Species { id = id, mesh = lite, model = model, impostor = impostor, width = width });
                report.AppendLine($"  {id}: 삼각형 {original:N0} → {lite.triangles.Length / 3:N0} · 폭 {width:F2} · 반지름 {radius:F2}");
                Object.DestroyImmediate(full);
            }

            var card = new Mesh { name = "Tree card" };
            card.vertices = new[] { new Vector3(-1, -1), new Vector3(1, -1), new Vector3(1, 1), new Vector3(-1, 1) };
            card.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
            card.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            card.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            card.bounds = new Bounds(Vector3.zero, Vector3.one * 4f);
            AssetDatabase.AddObjectToAsset(card, models);

            models.species = species.ToArray();
            models.card = card;
            EditorUtility.SetDirty(models);
            AssetDatabase.SaveAssets();
            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 원본이 납작한 판(shrub — 두께가 폭의 4%)이면 작게 줄인 판 여럿을 반구에 바깥을 보게 붙여 덤불 모양을 만든다
        /// (게임의 잎 카드 방식). 결과는 키 1 · 바닥 0으로 다시 맞춘다.
        /// </summary>
        private static Mesh Bush(Mesh flat)
        {
            const int Cards = 9;
            var centre = flat.bounds.center;
            var combine = new CombineInstance[Cards];
            for (int i = 0; i < Cards; i++)
            {
                // 반구 위 고른 방향(황금각) — 마지막 한 장은 꼭대기.
                float up = i == Cards - 1 ? 1f : .12f + .7f * i / (Cards - 1f);
                float around = i * 137.5f * Mathf.Deg2Rad, flatLength = Mathf.Sqrt(1f - up * up);
                var d = new Vector3(Mathf.Cos(around) * flatLength, up, Mathf.Sin(around) * flatLength);
                Quaternion turn = Quaternion.LookRotation(d, Mathf.Abs(d.y) > .95f ? Vector3.forward : Vector3.up) *
                                  Quaternion.Euler(0f, 0f, (i * 53) % 40 - 20);
                Vector3 at = new Vector3(0f, .42f, 0f) + Vector3.Scale(d, new Vector3(.3f, .26f, .3f));
                combine[i] = new CombineInstance
                {
                    mesh = flat,
                    transform = Matrix4x4.TRS(at, turn, Vector3.one * .62f) * Matrix4x4.Translate(-centre),
                };
            }
            var mesh = new Mesh { name = flat.name, indexFormat = IndexFormat.UInt32 };
            mesh.CombineMeshes(combine, true, true);
            mesh.RecalculateBounds();
            Vector3[] v = mesh.vertices;
            float bottom = mesh.bounds.min.y, height = mesh.bounds.size.y;
            for (int i = 0; i < v.Length; i++) v[i] = new Vector3(v[i].x, v[i].y - bottom, v[i].z) / height;
            mesh.vertices = v;
            mesh.RecalculateBounds();
            Object.DestroyImmediate(flat);
            return mesh;
        }

        public static void RunBatch()
        {
            try { Bake(); EditorApplication.Exit(0); }
            catch (System.Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
        }

        /// <summary>잎 덩이의 노멀을 가운데에서 바깥으로 섞어 점처럼 튀는 음영을 누그러뜨린다.</summary>
        private static void RoundNormals(Mesh mesh)
        {
            Vector3[] v = mesh.vertices, n = mesh.normals;
            var centre = new Vector3(0f, .65f, 0f);
            for (int i = 0; i < n.Length; i++)
                n[i] = Vector3.Slerp(n[i], (v[i] - centre).normalized, .65f).normalized;
            mesh.normals = n;
        }

        private static Texture2D RenderAtlas(Mesh mesh, Texture2D albedo, Shader shader, float radius)
        {
            var material = new Material(shader);
            material.SetTexture("_BaseMap", albedo);
            int size = Tile * Supersample;
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var read = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var atlas = new Texture2D(Tile * TreeModels.Views, Tile * TreeModels.Elevations, TextureFormat.RGBA32, false);
            var centre = new Vector3(0f, .5f, 0f);
            Matrix4x4 projection = Matrix4x4.Ortho(-radius, radius, -radius, radius, .01f, radius * 6f);
            for (int row = 0; row < TreeModels.Elevations; row++)
                for (int column = 0; column < TreeModels.Views; column++)
                {
                    float az = column * 360f / TreeModels.Views * Mathf.Deg2Rad, el = Elevations[row] * Mathf.Deg2Rad;
                    Vector3 eye = centre + new Vector3(Mathf.Sin(az) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Cos(az) * Mathf.Cos(el)) * radius * 3f;
                    Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) *
                                     Matrix4x4.TRS(eye, Quaternion.LookRotation(centre - eye, Vector3.up), Vector3.one).inverse;
                    var commands = new CommandBuffer();
                    commands.SetRenderTarget(target);
                    commands.ClearRenderTarget(true, true, new Color(0f, 0f, 0f, 0f));
                    commands.SetViewProjectionMatrices(view, projection);
                    commands.DrawMesh(mesh, Matrix4x4.identity, material, 0, 0);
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

        /// <summary>투명한 곳의 색을 이웃 잎 색으로 채워 밉맵에서 검은 테가 안 생기게.</summary>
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
