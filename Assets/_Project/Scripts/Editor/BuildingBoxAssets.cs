using System.IO;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 상자 건물 애셋(도시 화재 후속 · 2026-12-14) — 단위 상자 메시(벽 · 지붕 두 서브메시, 바닥 가운데가 원점, 1×1×1) · URP Lit 재질 ·
    /// 높이 등급 프리팹 넷(Resources/Buildings/Building_Low · _High · _SuperTall · _Rubble). 나중에 Meshy 모델로 바꿀 때는 프리팹의
    /// 메시만 바꾸면 된다(렌더러가 메시 경계를 건물 바닥 × 높이에 맞춰 늘인다). 이미 있으면 덮어쓰지 않는다(바꿔 끼운 모델을 지킨다).
    /// </summary>
    public static class BuildingBoxAssets
    {
        public const string Folder = "Assets/_Project/Resources/Buildings";
        private static readonly string[] Prefabs = { "Building_Low", "Building_High", "Building_SuperTall", "Building_Rubble" };

        [MenuItem("Tools/ProjectBushfire/City Fire/Create Building Box Assets")]
        public static void Create()
        {
            Directory.CreateDirectory(Folder);
            string meshPath = $"{Folder}/BuildingBox.asset";
            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            if (mesh == null)
            {
                mesh = BuildBox();
                AssetDatabase.CreateAsset(mesh, meshPath);
            }
            string materialPath = $"{Folder}/BuildingBox.mat";
            Material material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "BuildingBox", enableInstancing = true };
                material.SetColor("_BaseColor", Color.white);
                material.SetFloat("_Smoothness", .15f);
                AssetDatabase.CreateAsset(material, materialPath);
            }
            int made = 0;
            foreach (string name in Prefabs)
            {
                string path = $"{Folder}/{name}.prefab";
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path) != null) continue;
                var go = new GameObject(name);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterials = new[] { material, material };
                PrefabUtility.SaveAsPrefabAsset(go, path);
                Object.DestroyImmediate(go);
                made++;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[상자 건물] 애셋 — 메시 · 재질 · 프리팹 {made}개 새로 만듦({Folder})");
        }

        /// <summary>1×1×1 상자 — 바닥 가운데가 원점, 위가 +Y. 서브메시 0 = 벽 넷, 1 = 지붕. 바닥면은 없다(땅에 놓인다).</summary>
        private static Mesh BuildBox()
        {
            var v = new Vector3[20];
            var n = new Vector3[20];
            var walls = new int[24];
            var roof = new int[6];
            Vector3[] normals = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left };
            for (int side = 0; side < 4; side++)
            {
                Vector3 normal = normals[side];
                Vector3 right = Vector3.Cross(Vector3.up, normal);
                Vector3 center = normal * .5f;
                int b = side * 4;
                v[b] = center - right * .5f;
                v[b + 1] = center + right * .5f;
                v[b + 2] = center + right * .5f + Vector3.up;
                v[b + 3] = center - right * .5f + Vector3.up;
                for (int k = 0; k < 4; k++) n[b + k] = normal;
                int t = side * 6;
                walls[t] = b; walls[t + 1] = b + 1; walls[t + 2] = b + 2;   // Cross(b−a, c−a) = 바깥 법선(유니티 앞면)
                walls[t + 3] = b; walls[t + 4] = b + 2; walls[t + 5] = b + 3;
            }
            v[16] = new Vector3(-.5f, 1f, -.5f);
            v[17] = new Vector3(.5f, 1f, -.5f);
            v[18] = new Vector3(.5f, 1f, .5f);
            v[19] = new Vector3(-.5f, 1f, .5f);
            for (int k = 16; k < 20; k++) n[k] = Vector3.up;
            roof[0] = 16; roof[1] = 19; roof[2] = 18;
            roof[3] = 16; roof[4] = 18; roof[5] = 17;
            var mesh = new Mesh { name = "BuildingBox", vertices = v, normals = n, subMeshCount = 2 };
            mesh.SetTriangles(walls, 0);
            mesh.SetTriangles(roof, 1);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
