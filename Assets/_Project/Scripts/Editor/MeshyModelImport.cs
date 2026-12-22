using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Bushfire.Render;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// Meshy 모델 31개 가져오기(도시 다시 짓기 B1 · 2026-12-14 · 도시 다듬기에서 v2 판으로 교체 2026-12-16).
    ///
    ///   원본 glb → <c>Assets/Art/Meshy/Source</c>(<c>D:\Unity\MeshyAssets\v2</c>의 복사본 · glTFast가 가져온다 · <b>더 깎지 않는다</b> —
    ///   나무 둘만 v2가 없어 첫 판 그대로). 면을 줄인 중간 모델(옛 LOD1)은 없앴다.
    ///   단계 0은 가져온 glb 메시를 그대로 쓰고(저장소에 두 번 두지 않게) 실제 크기 · 바닥 y=0 · 가로 가운데 원점 · 앞 +Z는
    ///   <see cref="MeshyModel.meshToModel"/> 행렬(프리팹 자식 변환과 같다)로 건다. 단계 1 = 건물은 v2 모델로 구운 임포스터(<see cref="MeshyImpostorBake"/>) ·
    ///   나무는 빌보드 · 차와 장비는 상자와 같다. 단계 2 상자 · 빌보드 · 임포스터 그림만 <c>Assets/Art/Meshy/Baked</c>에 만든다.
    ///   재질 → <c>Assets/Art/Meshy/Materials</c>(URP Lit · 기본색 텍스처만 — 노멀 · 금속/거칠기 텍스처는 B2)
    ///   프리팹 → <c>Assets/_Project/Resources/Meshy/&lt;id&gt;.prefab</c>(MeshyModel + LODGroup + 자식 단계 셋)
    ///
    /// 크기(manifest.json real_size) — 건물 · 시설: 가로(x · z 같은 배율)는 「폭」, 세로는 「높이」(괄호 안 값까지 중 가장 큰 값 = 굴뚝 · 훈련탑을
    /// 포함한 전체 높이). 차량 · 헬기: 「길이」(앞뒤 = z)로 한 배율. 비행기: 「날개 폭」(좌우 = x)으로 한 배율. 소화전 · 나무: 「높이」로 한 배율.
    /// 방향 — 건물 미리보기는 정면이 glTF +Z(glTFast가 X를 뒤집어도 +Z 그대로)라 그대로, 차량 · 비행기는 옆모습이라 길이가 x —
    /// 앞(운전석 · 기수)이 +Z가 되게 <see cref="Yaw"/>만큼 돌린다.
    /// </summary>
    public static class MeshyModelImport
    {
        public const string SourceFolder = "Assets/Art/Meshy/Source";
        public const string BakedFolder = "Assets/Art/Meshy/Baked";
        public const string MaterialFolder = "Assets/Art/Meshy/Materials";
        public const string PreviewFolder = "Assets/Art/Meshy/Previews";
        public const string ManifestPath = "Assets/Art/Meshy/manifest.json";
        public const string PrefabFolder = "Assets/_Project/Resources/Meshy";

        /// <summary>모델의 쓰임. 표에 없는 id는 건물로 본다.</summary>
        public static MeshyCategory CategoryOf(string id) => id switch
        {
            "fire_engine" or "ladder_truck" or "bulldozer" or "car_sedan" or "city_bus" or "water_tender" => MeshyCategory.Vehicle,
            "firefighting_helicopter" or "seat_plane" or "large_air_tanker" or "scooper_plane" => MeshyCategory.Aircraft,
            "fire_hydrant" => MeshyCategory.Prop,
            "street_tree" or "eucalyptus_tree" => MeshyCategory.Tree,
            _ => MeshyCategory.Building,
        };

        /// <summary>
        /// 가져온 메시를 y축으로 돌리는 각도(도). 차량 · 비행기는 길이 방향이 glTF −X 쪽 앞(미리보기에서 운전석 · 기수가 왼쪽)이고
        /// glTFast가 X를 뒤집어 Unity +X가 앞이다 → −90°로 앞을 +Z에. 가정 — 캡처로 확인한다(CITY_REBUILD.md 1절).
        /// </summary>
        public static float Yaw(string id) => CategoryOf(id) is MeshyCategory.Vehicle or MeshyCategory.Aircraft ? -90f : 0f;

        [Serializable] private class ManifestItem { public string id; public string real_size; public int tris_game; }
        [Serializable] private class ManifestList { public ManifestItem[] items; }

        public static List<(string id, string realSize)> ReadManifest()
        {
            string json = File.ReadAllText(ManifestPath, Encoding.UTF8);
            var list = JsonUtility.FromJson<ManifestList>("{\"items\":" + json + "}");
            return list.items.Select(item => (item.id, item.real_size)).ToList();
        }

        /// <summary>real_size 문구에서 「이름 n m」를 뽑는다. 높이는 괄호 안 값까지 중 가장 큰 값(전체 높이).</summary>
        public static float? ParseMeters(string text, string label)
        {
            if (string.IsNullOrEmpty(text)) return null;
            if (label == "높이")
            {
                Match tail = Regex.Match(text, "높이\\s*([^,]*)");
                if (!tail.Success) return null;
                float best = -1f;
                foreach (Match number in Regex.Matches(tail.Groups[1].Value, "([0-9]+(?:\\.[0-9]+)?)\\s*m"))
                    best = Mathf.Max(best, float.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture));
                return best > 0f ? best : null;
            }
            // 「폭」은 「날개 폭」과 겹치지 않게 앞에 「날개」가 없을 때만.
            string pattern = label == "폭" ? "(?<!날개\\s)폭\\s*([0-9]+(?:\\.[0-9]+)?)\\s*m" : Regex.Escape(label) + "\\s*([0-9]+(?:\\.[0-9]+)?)\\s*m";
            Match match = Regex.Match(text, pattern);
            return match.Success ? float.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        }

        /// <summary>
        /// 구운 메시가 가져야 할 크기 — x(좌우) · y(높이) · z(앞뒤)에서 manifest가 정한 축만 값이 있다(나머지는 NaN = 한 배율을 따른다).
        /// </summary>
        public static Vector3 TargetSize(string id, string realSize)
        {
            float nan = float.NaN;
            float? width = ParseMeters(realSize, "폭");
            float? height = ParseMeters(realSize, "높이");
            float? length = ParseMeters(realSize, "길이");
            float? span = ParseMeters(realSize, "날개 폭");
            return CategoryOf(id) switch
            {
                MeshyCategory.Vehicle => new Vector3(nan, nan, length ?? nan),
                MeshyCategory.Aircraft => length.HasValue ? new Vector3(nan, nan, length.Value) : new Vector3(span ?? nan, nan, nan),
                MeshyCategory.Prop or MeshyCategory.Tree => new Vector3(nan, height ?? nan, nan),
                _ => new Vector3(width ?? nan, height ?? nan, nan),
            };
        }

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Import Meshy Models")]
        public static void Run() => Import(out _);

        /// <summary>배치모드: -executeMethod Bushfire.EditorTools.MeshyModelImport.RunBatch</summary>
        public static void RunBatch()
        {
            bool ok = Import(out string report);
            Debug.Log(report);
            EditorApplication.Exit(ok ? 0 : 1);
        }

        public static bool Import(out string report)
        {
            var log = new StringBuilder("[Meshy 가져오기] 모델 · 쓰임 · real_size → 구운 크기(m) · 면 수 단계 0/1/2\n");
            bool ok = true;
            foreach (string folder in new[] { BakedFolder, MaterialFolder, PrefabFolder }) Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            foreach ((string id, string realSize) in ReadManifest())
            {
                try
                {
                    MeshyModel model = ImportOne(id, realSize, out string line);
                    log.AppendLine(line);
                    if (model == null) ok = false;
                }
                catch (Exception e)
                {
                    ok = false;
                    log.AppendLine($"  ✘ {id}: {e.GetType().Name} {e.Message}");
                }
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            report = log.ToString() + (ok ? "▶ 통과 — 31개 프리팹" : "▶ 실패 — 위 ✘ 줄");
            return ok;
        }

        private static MeshyModel ImportOne(string id, string realSize, out string line)
        {
            string sourcePath = $"{SourceFolder}/{id}.glb";
            Mesh source = LoadMesh(sourcePath);
            if (source == null) { line = $"  ✘ {id}: {sourcePath}에서 메시를 못 읽음(glTFast 가져오기 확인)"; return null; }
            Texture2D baseMap = LoadBaseColor(sourcePath);
            MeshyCategory category = CategoryOf(id);
            Quaternion yaw = Quaternion.Euler(0f, Yaw(id), 0f);

            // 돌린 뒤의 경계에서 배율 · 바닥 가운데를 정한다(단계 1도 같은 변환 — 같은 자리에 겹쳐 보이게).
            Vector3[] raw = source.vertices;
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            foreach (Vector3 v in raw) { Vector3 r = yaw * v; min = Vector3.Min(min, r); max = Vector3.Max(max, r); }
            Vector3 size = max - min;
            Vector3 target = TargetSize(id, realSize);
            float uniform = !float.IsNaN(target.x) ? target.x / size.x : !float.IsNaN(target.z) ? target.z / size.z : target.y / size.y;
            if (float.IsNaN(uniform) || uniform <= 0f) { line = $"  ✘ {id}: real_size 「{realSize}」에서 기준 길이를 못 읽음"; return null; }
            var scale = new Vector3(uniform, !float.IsNaN(target.y) ? target.y / size.y : uniform, uniform);
            var pivot = new Vector3((min.x + max.x) * .5f, min.y, (min.z + max.z) * .5f);

            // 가져온 메시는 그대로 쓰고(저장소에 메시를 두 번 두지 않게) 크기 · 방향 · 바닥은 행렬로 건다.
            // y축 ±90° 회전과 가로 같은 배율이라 S·R = R·S — 프리팹 자식 변환(TRS) 하나로 나타낼 수 있다.
            Matrix4x4 meshToModel = Matrix4x4.TRS(-Vector3.Scale(pivot, scale), yaw, scale);
            Mesh lod0 = source;
            Bounds baked = TransformBounds(min, max, pivot, scale);
            bool billboard = category == MeshyCategory.Tree;
            Mesh lod1, lod2;
            Material material = SaveMaterial(LitMaterial($"{id}", baseMap), $"{MaterialFolder}/{id}.mat");
            Color average = AverageColor(baseMap);
            Material farMaterial, lod1Material;
            bool impostor = category == MeshyCategory.Building || id == "water_tender";   // 급수차는 먼 거리도 임포스터(2026-12-23 · 사람 지시)
            float impostorRadius = 0f, impostorCenterY = 0f;
            if (billboard)
            {
                Texture2D picture = LoadBillboardPicture(id, out Rect uv);
                float aspect = uv.height > 0f && picture != null ? uv.width * picture.width / (uv.height * picture.height) : .7f;
                lod1 = lod2 = SaveMesh(BillboardQuad(baked.size.y * aspect, baked.size.y, uv, $"{id}_billboard"), $"{BakedFolder}/{id}_billboard.asset");
                farMaterial = lod1Material = SaveMaterial(BillboardMaterial($"{id}_billboard", picture), $"{MaterialFolder}/{id}_billboard.mat");
            }
            else
            {
                lod2 = SaveMesh(Box(baked, $"{id}_lod2"), $"{BakedFolder}/{id}_lod2.asset");
                farMaterial = SaveMaterial(ColorMaterial($"{id}_box", average), $"{MaterialFolder}/{id}_box.mat");
                if (impostor)
                {
                    // 건물 — v2 모델을 8방향 × 3높이각에서 구운 임포스터 판(아틀라스).
                    Texture2D atlas = MeshyImpostorBake.Bake(id, source, meshToModel, baseMap, baked, out impostorRadius, out impostorCenterY);
                    Texture2D atlasSaved = MeshyImpostorBake.SaveAtlas(id, atlas, BakedFolder);
                    lod1 = MeshyImpostorBake.Card();
                    lod1Material = SaveMaterial(ImpostorMaterial($"{id}_impostor", atlasSaved, impostorRadius, impostorCenterY), $"{MaterialFolder}/{id}_impostor.mat");
                }
                else
                {
                    // 차 · 장비 · 소품 — 면을 줄인 중간 모델은 없다(구겨짐). 단계 1은 상자와 같다.
                    lod1 = lod2;
                    lod1Material = farMaterial;
                }
            }

            string prefabPath = $"{PrefabFolder}/{id}.prefab";
            var root = new GameObject(id);
            MeshyModel model = root.AddComponent<MeshyModel>();
            model.id = id;
            model.category = category;
            model.realSize = realSize;
            model.sizeMeters = baked.size;
            model.meshToModel = new[] { meshToModel, Matrix4x4.identity, Matrix4x4.identity };
            model.billboard = billboard;
            model.impostor = impostor;
            model.impostorRadius = impostorRadius;
            model.impostorCenterY = impostorCenterY;
            model.averageColor = average;
            model.lods = new[] { lod0, lod1, lod2 };
            model.materials = new[] { material, lod1Material, farMaterial };
            var renderers = new Renderer[3];
            for (int level = 0; level < 3; level++)
            {
                var child = new GameObject($"LOD{level}");
                child.transform.SetParent(root.transform, false);
                Matrix4x4 local = model.meshToModel[level];
                child.transform.localPosition = local.GetColumn(3);
                child.transform.localRotation = local.rotation;
                child.transform.localScale = local.lossyScale;
                child.AddComponent<MeshFilter>().sharedMesh = model.lods[level];
                MeshRenderer renderer = child.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = model.materials[level];
                renderers[level] = renderer;
            }
            LODGroup group = root.AddComponent<LODGroup>();
            group.SetLODs(new[]
            {
                new LOD(.25f, new[] { renderers[0] }),
                new LOD(.04f, new[] { renderers[1] }),
                new LOD(.0f, new[] { renderers[2] }),
            });
            group.RecalculateBounds();
            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            UnityEngine.Object.DestroyImmediate(root);
            MeshyModel saved = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath).GetComponent<MeshyModel>();
            Vector3 s = baked.size;
            line = $"  ✔ {id,-24} {category,-8} 「{realSize}」 → {s.x:F1} × {s.y:F1} × {s.z:F1} · 면 {Triangles(lod0)}/{Triangles(lod1)}/{Triangles(lod2)}" +
                   (baseMap == null ? " · ⚠ 기본색 텍스처 없음" : "");
            return saved;
        }

        private static int Triangles(Mesh mesh)
        {
            int count = 0;
            for (int i = 0; i < mesh.subMeshCount; i++) count += (int)mesh.GetIndexCount(i) / 3;
            return count;
        }

        private static Mesh LoadMesh(string path) =>
            AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().OrderByDescending(m => m.vertexCount).FirstOrDefault();

        /// <summary>glTFast가 만든 재질에서 기본색 텍스처를 찾는다(속성 이름이 판마다 달라 이름으로 고른다).</summary>
        private static Texture2D LoadBaseColor(string path)
        {
            UnityEngine.Object[] all = AssetDatabase.LoadAllAssetsAtPath(path);
            foreach (Material material in all.OfType<Material>())
                foreach (string name in material.GetTexturePropertyNames())
                {
                    string lower = name.ToLowerInvariant();
                    if (!(lower.Contains("basecolor") || lower == "_basemap" || lower == "_maintex")) continue;
                    if (material.GetTexture(name) is Texture2D texture) return texture;
                }
            return all.OfType<Texture2D>().FirstOrDefault();
        }

        /// <summary>돌린 경계(min · max)를 바닥 가운데 원점 · 배율 적용 공간으로 옮긴다.</summary>
        private static Bounds TransformBounds(Vector3 min, Vector3 max, Vector3 pivot, Vector3 scale)
        {
            Vector3 lo = Vector3.Scale(min - pivot, scale), hi = Vector3.Scale(max - pivot, scale);
            var bounds = new Bounds();
            bounds.SetMinMax(Vector3.Min(lo, hi), Vector3.Max(lo, hi));
            return bounds;
        }

        /// <summary>단계 2 — 같은 크기 상자(바닥 없음 · 옆 넷 + 지붕). 바닥 가운데가 원점이다.</summary>
        private static Mesh Box(Bounds bounds, string name)
        {
            Vector3 lo = bounds.min, hi = bounds.max;
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var t = new List<int>();
            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
            {
                int start = v.Count;
                v.AddRange(new[] { a, b, c, d });
                n.AddRange(new[] { normal, normal, normal, normal });
                t.AddRange(new[] { start, start + 2, start + 1, start, start + 3, start + 2 });
            }
            Quad(new(lo.x, lo.y, lo.z), new(hi.x, lo.y, lo.z), new(hi.x, hi.y, lo.z), new(lo.x, hi.y, lo.z), Vector3.back);
            Quad(new(hi.x, lo.y, hi.z), new(lo.x, lo.y, hi.z), new(lo.x, hi.y, hi.z), new(hi.x, hi.y, hi.z), Vector3.forward);
            Quad(new(lo.x, lo.y, hi.z), new(lo.x, lo.y, lo.z), new(lo.x, hi.y, lo.z), new(lo.x, hi.y, hi.z), Vector3.left);
            Quad(new(hi.x, lo.y, lo.z), new(hi.x, lo.y, hi.z), new(hi.x, hi.y, hi.z), new(hi.x, hi.y, lo.z), Vector3.right);
            Quad(new(lo.x, hi.y, lo.z), new(hi.x, hi.y, lo.z), new(hi.x, hi.y, hi.z), new(lo.x, hi.y, hi.z), Vector3.up);
            var mesh = new Mesh { name = name };
            mesh.SetVertices(v);
            mesh.SetNormals(n);
            mesh.SetTriangles(t, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>빌보드 — 바닥 가운데가 원점인 세로 판(+Z를 본다 · 그리는 쪽이 카메라 쪽으로 돌린다).</summary>
        private static Mesh BillboardQuad(float width, float height, Rect uv, string name)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { new Vector3(-width * .5f, 0f, 0f), new Vector3(width * .5f, 0f, 0f), new Vector3(width * .5f, height, 0f), new Vector3(-width * .5f, height, 0f) };
            mesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            mesh.uv = new[] { new Vector2(uv.xMin, uv.yMin), new Vector2(uv.xMax, uv.yMin), new Vector2(uv.xMax, uv.yMax), new Vector2(uv.xMin, uv.yMax) };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>나무 빌보드 그림 — Meshy 미리보기 PNG(투명 배경)를 읽을 수 있게 가져오고, 불투명 픽셀의 경계를 UV로 준다.</summary>
        private static Texture2D LoadBillboardPicture(string id, out Rect uv)
        {
            string path = $"{PreviewFolder}/{id}.png";
            uv = new Rect(0f, 0f, 1f, 1f);
            if (AssetImporter.GetAtPath(path) is TextureImporter importer &&
                (!importer.isReadable || !importer.alphaIsTransparency || importer.wrapMode != TextureWrapMode.Clamp || importer.mipmapEnabled == false))
            {
                importer.isReadable = true;
                importer.alphaIsTransparency = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.mipmapEnabled = true;
                importer.SaveAndReimport();
            }
            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (texture == null || !texture.isReadable) return texture;
            Color32[] pixels = texture.GetPixels32();
            int w = texture.width, h = texture.height, x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (pixels[y * w + x].a < 32) continue;
                    x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x);
                    y0 = Mathf.Min(y0, y); y1 = Mathf.Max(y1, y);
                }
            if (x1 >= x0 && y1 >= y0) uv = Rect.MinMaxRect(x0 / (float)w, y0 / (float)h, (x1 + 1) / (float)w, (y1 + 1) / (float)h);
            return texture;
        }

        private static Shader Lit => Shader.Find("Universal Render Pipeline/Lit");

        private static Material LitMaterial(string name, Texture2D baseMap)
        {
            var material = new Material(Lit) { name = name, enableInstancing = true };
            material.SetColor("_BaseColor", Color.white);
            if (baseMap != null) { material.SetTexture("_BaseMap", baseMap); material.SetTexture("_MainTex", baseMap); }
            material.SetFloat("_Smoothness", .2f);
            material.SetFloat("_Metallic", 0f);
            return material;
        }

        private static Material ImpostorMaterial(string name, Texture2D atlas, float radius, float centerY)
        {
            var material = new Material(Shader.Find("Bushfire/BuildingImpostor")) { name = name, enableInstancing = true };
            material.SetColor("_BaseColor", Color.white);
            material.SetTexture("_BaseMap", atlas);
            material.SetFloat("_Radius", radius);
            material.SetFloat("_CenterY", centerY);
            material.SetFloat("_Cutoff", .45f);
            material.SetFloat("_Views", BuildingImpostorAtlas.Views);
            material.SetFloat("_Rows", BuildingImpostorAtlas.Rows);
            material.SetFloat("_ElevMin", BuildingImpostorAtlas.ElevationMinRadians);
            material.SetFloat("_ElevStep", BuildingImpostorAtlas.ElevationStepRadians);
            return material;
        }

        private static Material ColorMaterial(string name, Color color)
        {
            var material = new Material(Lit) { name = name, enableInstancing = true };
            material.SetColor("_BaseColor", color);
            material.SetFloat("_Smoothness", .1f);
            material.SetFloat("_Metallic", 0f);
            return material;
        }

        private static Material BillboardMaterial(string name, Texture2D picture)
        {
            var material = new Material(Lit) { name = name, enableInstancing = true };
            material.SetColor("_BaseColor", Color.white);
            if (picture != null) { material.SetTexture("_BaseMap", picture); material.SetTexture("_MainTex", picture); }
            material.SetFloat("_AlphaClip", 1f);
            material.SetFloat("_Cutoff", .45f);
            material.EnableKeyword("_ALPHATEST_ON");
            material.SetFloat("_Cull", 0f);
            material.SetFloat("_Smoothness", 0f);
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            return material;
        }

        /// <summary>기본색 텍스처의 평균색 — 작은 렌더 텍스처에 옮겨 읽는다(그래픽 장치가 없으면 회색).</summary>
        private static Color AverageColor(Texture2D texture)
        {
            if (texture == null || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return new Color(.6f, .6f, .6f);
            RenderTexture previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(16, 16, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(texture, target);
            RenderTexture.active = target;
            var read = new Texture2D(16, 16, TextureFormat.RGBA32, false);
            read.ReadPixels(new Rect(0, 0, 16, 16), 0, 0);
            read.Apply();
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            Color sum = Color.clear;
            int count = 0;
            foreach (Color c in read.GetPixels()) { if (c.a < .1f) continue; sum += c; count++; }
            UnityEngine.Object.DestroyImmediate(read);
            if (count == 0) return new Color(.6f, .6f, .6f);
            Color average = sum / count;
            average.a = 1f;
            return average;
        }

        private static Mesh SaveMesh(Mesh mesh, string path)
        {
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing != null)
            {
                EditorUtility.CopySerialized(mesh, existing);
                UnityEngine.Object.DestroyImmediate(mesh);
                EditorUtility.SetDirty(existing);
                return existing;
            }
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        private static Material SaveMaterial(Material material, string path)
        {
            Material existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null)
            {
                existing.CopyPropertiesFromMaterial(material);
                existing.shaderKeywords = material.shaderKeywords;
                existing.renderQueue = material.renderQueue;
                existing.enableInstancing = true;
                UnityEngine.Object.DestroyImmediate(material);
                EditorUtility.SetDirty(existing);
                return existing;
            }
            AssetDatabase.CreateAsset(material, path);
            return material;
        }
    }
}
