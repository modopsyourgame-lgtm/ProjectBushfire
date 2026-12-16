using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Bushfire.Render;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 뼈대 있는 사람 모델(<c>Assets/Art/Meshy/Characters</c> — MeshyAssets의 사본)을 인스턴싱용 <see cref="CrowdModel"/>로 굽는다:
    /// 동작마다 30fps로 뼈 행렬을 텍스처에 담고, 메시는 3cm 꼭짓점 묶기로 가볍게 한다(화면에서 사람은 16픽셀 안팎).
    /// 걷기 · 뛰기의 자연 속도는 땅에 디딘 발이 뒤로 가는 속도의 중앙값이다. 배치: <c>Bushfire.EditorTools.CrowdModelBake.RunBatch</c>.
    /// </summary>
    public static class CrowdModelBake
    {
        private const string SourceDir = "Assets/Art/Meshy/Characters";
        private const string SourcePlants = "Assets/Art/Meshy/Plants";
        private const string OutDir = "Assets/_Project/Resources/Crowd";
        private const float Fps = 30f;
        private const float ClusterMeters = .03f;

        [MenuItem("Tools/ProjectBushfire/City Look/Bake Crowd Models")]
        public static void Bake()
        {
            var report = new StringBuilder("[사람 모델 굽기]\n");
            Directory.CreateDirectory(OutDir);
            BakeOne("firefighter", new[] { "idle", "walk", "run" }, report);
            BakeOne("civilian", new[] { "idle", "walk" }, report);
            InstancedMaterial("Assets/_Project/Resources/City/VertexLit.mat", "Assets/_Project/Resources/Shaders/VertexLit.shader", report);
            InstancedMaterial("Assets/_Project/Resources/City/Grass.mat", "Assets/_Project/Resources/Shaders/Grass.shader", report);
            BakeClump("grass_clump", .8f, .06f, "Assets/_Project/Resources/City/GrassClump.asset", "Assets/_Project/Resources/City/GrassClumpMaterial.mat", report);
            AssetDatabase.SaveAssets();
            Debug.Log(report.ToString());
        }

        public static void RunBatch()
        {
            try { Bake(); EditorApplication.Exit(0); }
            catch (System.Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
        }

        /// <summary>
        /// 식물 모델 하나를 <paramref name="height"/>m(바닥 0 · 가운데)로 맞추고 <paramref name="cluster"/>m 꼭짓점 묶기로 가볍게 해
        /// 메시 · 재질(URP Lit · 양면 · 인스턴싱) 자산으로. 장식 덤불처럼 원본 면 수로는 못 뿌리는 것용.
        /// </summary>
        private static void BakeClump(string id, float height, float cluster, string meshPath, string materialPath, StringBuilder report)
        {
            (Mesh mesh, Texture2D albedo, int original) = PlantMesh(id, height, cluster);
            AssetDatabase.DeleteAsset(meshPath);
            AssetDatabase.CreateAsset(mesh, meshPath);
            var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { enableInstancing = true };
                AssetDatabase.CreateAsset(material, materialPath);
            }
            material.SetTexture("_BaseMap", albedo);
            material.SetFloat("_Smoothness", .05f);
            material.SetFloat("_Cull", 0f);
            material.enableInstancing = true;
            EditorUtility.SetDirty(material);
            report.AppendLine($"  {id}: 삼각형 {original:N0} → {mesh.triangles.Length / 3:N0} · 높이 {mesh.bounds.size.y:F2}m");
        }

        /// <summary><see cref="SourcePlants"/>의 glb를 한 메시로 모아 높이를 맞추고 꼭짓점을 묶는다.</summary>
        internal static (Mesh mesh, Texture2D albedo, int originalTriangles) PlantMesh(string id, float height, float cluster, string folder = SourcePlants)
        {
            string path = $"{folder}/{id}.glb";
            AssetDatabase.ImportAsset(path);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path) ?? throw new System.Exception("가져오지 못함: " + path);
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            Texture2D albedo = null;
            Matrix4x4 toRoot = prefab.transform.worldToLocalMatrix;
            foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>())
            {
                Mesh source = filter.sharedMesh;
                Matrix4x4 m = toRoot * filter.transform.localToWorldMatrix;
                int offset = positions.Count;
                foreach (Vector3 p in source.vertices) positions.Add(m.MultiplyPoint3x4(p));
                foreach (Vector3 n in source.normals) normals.Add(m.MultiplyVector(n).normalized);
                uvs.AddRange(source.uv);
                foreach (int i in source.triangles) triangles.Add(offset + i);
                Material material = filter.GetComponent<MeshRenderer>().sharedMaterial;
                albedo ??= (material.HasProperty("baseColorTexture") ? material.GetTexture("baseColorTexture") : material.mainTexture) as Texture2D;
            }
            var bounds = new Bounds(positions[0], Vector3.zero);
            foreach (Vector3 p in positions) bounds.Encapsulate(p);
            float scale = height / Mathf.Max(1e-4f, bounds.size.y);
            var shift = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            for (int i = 0; i < positions.Count; i++) positions[i] = (positions[i] - shift) * scale;

            var map = new int[positions.Count];
            var clusters = new Dictionary<(int, int, int), int>();
            var keep = new List<int>();
            for (int i = 0; i < positions.Count; i++)
            {
                Vector3 p = positions[i];
                var key = (Mathf.FloorToInt(p.x / cluster), Mathf.FloorToInt(p.y / cluster), Mathf.FloorToInt(p.z / cluster));
                if (!clusters.TryGetValue(key, out int index)) { clusters[key] = index = keep.Count; keep.Add(i); }
                map[i] = index;
            }
            var reduced = new List<int>();
            for (int t = 0; t < triangles.Count; t += 3)
            {
                int a = map[triangles[t]], b = map[triangles[t + 1]], c = map[triangles[t + 2]];
                if (a != b && b != c && a != c) reduced.AddRange(new[] { a, b, c });
            }
            var mesh = new Mesh { name = id, indexFormat = keep.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            mesh.SetVertices(keep.Select(i => positions[i]).ToList());
            mesh.SetNormals(keep.Select(i => normals[i]).ToList());
            mesh.SetUVs(0, keep.Select(i => uvs[i]).ToList());
            mesh.SetTriangles(reduced, 0);
            mesh.RecalculateBounds();
            return (mesh, albedo, triangles.Count / 3);
        }

        /// <summary>인스턴싱 켠 재질 자산 — 자산이 있어야 빌드가 그 셰이더의 인스턴싱 변형을 남긴다.</summary>
        private static void InstancedMaterial(string path, string shaderPath, StringBuilder report)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            AssetDatabase.Refresh();
            if (AssetDatabase.LoadAssetAtPath<Material>(path) == null)
                AssetDatabase.CreateAsset(new Material(AssetDatabase.LoadAssetAtPath<Shader>(shaderPath)) { enableInstancing = true }, path);
            report.AppendLine("  인스턴싱 재질: " + path);
        }

        private sealed class Sampled
        {
            public string name;
            public List<Matrix4x4[]> frames = new();
            public float speed;
        }

        private static void BakeOne(string id, string[] clipNames, StringBuilder report)
        {
            var sampled = new List<Sampled>();
            Mesh source = null;
            Texture2D albedo = null;
            string[] boneNames = null;
            bool facesBack = false;
            foreach (string clipName in clipNames)
            {
                string path = $"{SourceDir}/{id}_{clipName}.glb";
                AssetDatabase.ImportAsset(path);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path) ?? throw new System.Exception("가져오지 못함: " + path);
                AnimationClip clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().First();
                GameObject instance = Object.Instantiate(prefab);
                try
                {
                    var skin = instance.GetComponentInChildren<SkinnedMeshRenderer>();
                    Transform[] bones = skin.bones;
                    Matrix4x4[] binds = skin.sharedMesh.bindposes;
                    string[] names = bones.Select(b => b.name).ToArray();
                    if (boneNames == null)
                    {
                        boneNames = names;
                        source = skin.sharedMesh;
                        Material material = skin.sharedMaterial;
                        albedo = (material.HasProperty("baseColorTexture") ? material.GetTexture("baseColorTexture") : material.mainTexture) as Texture2D;
                    }
                    else if (!names.SequenceEqual(boneNames)) throw new System.Exception($"{id}: {clipName}의 뼈 순서가 다르다");

                    var result = new Sampled { name = clipName };
                    int frames = Mathf.Max(1, Mathf.RoundToInt(clip.length * Fps));
                    var feet = new List<(Vector3 left, Vector3 right)>();
                    int leftFoot = System.Array.IndexOf(names, "LeftToeBase"), rightFoot = System.Array.IndexOf(names, "RightToeBase");
                    int head = System.Array.IndexOf(names, "Head"), front = System.Array.IndexOf(names, "headfront");
                    for (int f = 0; f < frames; f++)
                    {
                        clip.SampleAnimation(instance, f / Fps);
                        Matrix4x4 toRoot = instance.transform.worldToLocalMatrix;
                        var matrices = new Matrix4x4[bones.Length];
                        for (int j = 0; j < bones.Length; j++) matrices[j] = toRoot * bones[j].localToWorldMatrix * binds[j];
                        result.frames.Add(matrices);
                        feet.Add((toRoot.MultiplyPoint3x4(bones[leftFoot].position), toRoot.MultiplyPoint3x4(bones[rightFoot].position)));
                        if (f == 0 && clipName == "idle" && head >= 0 && front >= 0)
                            facesBack = (toRoot.MultiplyPoint3x4(bones[front].position) - toRoot.MultiplyPoint3x4(bones[head].position)).z < 0f;
                    }
                    if (clipName != "idle")
                    {
                        var planted = new List<float>();
                        for (int f = 0; f < frames; f++)
                        {
                            var (left, right) = feet[f];
                            var (nextLeft, nextRight) = feet[(f + 1) % frames];
                            bool useLeft = left.y <= right.y;
                            float back = -((useLeft ? nextLeft.z - left.z : nextRight.z - right.z) * Fps) * (facesBack ? -1f : 1f);
                            if (back > 0f) planted.Add(back);
                        }
                        planted.Sort();
                        result.speed = planted.Count > 0 ? planted[planted.Count / 2] : (clipName == "run" ? 3.5f : 1.4f);
                    }
                    sampled.Add(result);
                }
                finally { Object.DestroyImmediate(instance); }
            }

            // ── 가벼운 메시 ─────────────────────────────────
            Vector3[] positions = source.vertices, normals = source.normals;
            Vector2[] uvs = source.uv;
            BoneWeight[] weights = source.boneWeights;
            var map = new int[positions.Length];
            var clusters = new Dictionary<(int, int, int, int), int>();
            var keep = new List<int>();
            for (int i = 0; i < positions.Length; i++)
            {
                Vector3 p = positions[i];
                var key = (Mathf.FloorToInt(p.x / ClusterMeters), Mathf.FloorToInt(p.y / ClusterMeters), Mathf.FloorToInt(p.z / ClusterMeters), weights[i].boneIndex0);
                if (!clusters.TryGetValue(key, out int index)) { clusters[key] = index = keep.Count; keep.Add(i); }
                map[i] = index;
            }
            var triangles = new List<int>();
            int[] full = source.triangles;
            for (int t = 0; t < full.Length; t += 3)
            {
                int a = map[full[t]], b = map[full[t + 1]], c = map[full[t + 2]];
                if (a != b && b != c && a != c) triangles.AddRange(new[] { a, b, c });
            }
            var mesh = new Mesh { name = id + " crowd" };
            mesh.SetVertices(keep.Select(i => positions[i]).ToList());
            mesh.SetNormals(keep.Select(i => normals[i]).ToList());
            mesh.SetUVs(0, keep.Select(i => uvs[i]).ToList());
            mesh.SetUVs(1, keep.Select(i => new Vector4(weights[i].boneIndex0, weights[i].boneIndex1, weights[i].boneIndex2, weights[i].boneIndex3)).ToList());
            mesh.SetUVs(2, keep.Select(i => new Vector4(weights[i].weight0, weights[i].weight1, weights[i].weight2, weights[i].weight3)).ToList());
            mesh.SetTriangles(triangles, 0);
            mesh.bounds = new Bounds(new Vector3(0f, source.bounds.size.y * .5f, 0f), Vector3.one * (source.bounds.size.y * 1.4f));

            // ── 서 있는 첫 자세 고정 메시(외곽선 · 원 크기) ───────────
            Matrix4x4[] rest = sampled[0].frames[0];
            var posed = new List<Vector3>(keep.Count);
            var posedNormals = new List<Vector3>(keep.Count);
            float height = 0f;
            foreach (int i in keep)
            {
                BoneWeight w = weights[i];
                Vector3 p = Vector3.zero, n = Vector3.zero;
                void Add(int bone, float weight)
                {
                    if (weight <= 0f) return;
                    p += rest[bone].MultiplyPoint3x4(positions[i]) * weight;
                    n += rest[bone].MultiplyVector(normals[i]) * weight;
                }
                Add(w.boneIndex0, w.weight0); Add(w.boneIndex1, w.weight1); Add(w.boneIndex2, w.weight2); Add(w.boneIndex3, w.weight3);
                posed.Add(p);
                posedNormals.Add(n.normalized);
                height = Mathf.Max(height, p.y);
            }
            var pose = new Mesh { name = id + " pose" };
            pose.SetVertices(posed);
            pose.SetNormals(posedNormals);
            pose.SetTriangles(triangles, 0);
            pose.RecalculateBounds();

            // ── 뼈 행렬 텍스처: 가로 = 뼈 × 3(행렬 세 줄), 세로 = 전체 프레임 ──
            int boneCount = boneNames.Length, total = sampled.Sum(s => s.frames.Count);
            var texture = new Texture2D(boneCount * 3, total, TextureFormat.RGBAHalf, false, true)
            { name = id + " bones", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[boneCount * 3 * total];
            var clips = new List<CrowdModel.Clip>();
            int row = 0;
            foreach (Sampled s in sampled)
            {
                clips.Add(new CrowdModel.Clip { name = s.name, start = row, frames = s.frames.Count, fps = Fps, speed = s.speed });
                foreach (Matrix4x4[] matrices in s.frames)
                {
                    for (int j = 0; j < boneCount; j++)
                        for (int r = 0; r < 3; r++)
                        {
                            Vector4 line = matrices[j].GetRow(r);
                            pixels[row * boneCount * 3 + j * 3 + r] = new Color(line.x, line.y, line.z, line.w);
                        }
                    row++;
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(false, false);

            string assetPath = $"{OutDir}/{id}.asset";
            AssetDatabase.DeleteAsset(assetPath);
            var model = ScriptableObject.CreateInstance<CrowdModel>();
            var crowdMaterial = new Material(AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Art/Crowd.shader")) { name = id + " crowd", enableInstancing = true };
            crowdMaterial.SetTexture("_BaseMap", albedo);
            crowdMaterial.SetTexture("_BoneTex", texture);
            model.material = crowdMaterial;
            model.mesh = mesh;
            model.poseMesh = pose;
            model.bones = texture;
            model.heightMeters = height;
            model.yawOffset = facesBack ? 180f : 0f;
            model.clips = clips.ToArray();
            AssetDatabase.CreateAsset(model, assetPath);
            AssetDatabase.AddObjectToAsset(mesh, model);
            AssetDatabase.AddObjectToAsset(pose, model);
            AssetDatabase.AddObjectToAsset(texture, model);
            AssetDatabase.AddObjectToAsset(crowdMaterial, model);

            report.AppendLine($"  {id}: 삼각형 {full.Length / 3:N0} → {triangles.Count / 3:N0} · 뼈 {boneCount} · 프레임 {total} · 키 {height:F2}m · " +
                              $"앞 {(facesBack ? "-Z" : "+Z")} · 그림 {(albedo != null ? albedo.width + "px" : "없음")}");
            foreach (CrowdModel.Clip c in clips) report.AppendLine($"      {c.name}: {c.frames}프레임 · 자연 속도 {c.speed:F2}m/s");
        }
    }
}
