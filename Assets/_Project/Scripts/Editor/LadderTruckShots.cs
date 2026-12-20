using System.Collections.Generic;
using System.IO;
using System.Text;
using Bushfire.Render;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 사다리차 모양 캡처(2026-12-20 · 사다리차 1단계 확인) — 자른 차체 + 사다리 + 받침다리를 <see cref="LadderRig"/> 자세대로 세워
    /// 접힘 · 펴는 중 · 다 편 자세를 몇 방향에서 찍는다. 눈으로 찢어짐 · 겹침을 본다(숫자 검사는 <see cref="LadderTruckSplit"/>).
    /// 배치모드(그래픽 필요): -executeMethod Bushfire.EditorTools.LadderTruckShots.RunBatch -shotdir &lt;폴더&gt;
    /// </summary>
    public static class LadderTruckShots
    {
        [MenuItem("Tools/ProjectBushfire/Ladder Truck/Render Ladder Truck Shots")]
        public static void Run() => Debug.Log(Shoot(Path.Combine(Application.dataPath, "../Logs/ladder_shots"), out _));

        public static void RunBatch()
        {
            string dir = "D:/Unity/_BushfireTemp/ladder/shots";
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "-shotdir") dir = args[i + 1];
            string report = Shoot(dir, out bool ok);
            Debug.Log(report);
            EditorApplication.Exit(ok ? 0 : 1);
        }

        public static string Shoot(string dir, out bool ok)
        {
            var log = new StringBuilder("[사다리차 모양 캡처]\n");
            ok = false;
            LadderTruckParts parts = AssetDatabase.LoadAssetAtPath<LadderTruckParts>("Assets/_Project/Resources/Meshy/ladder_truck_parts.asset");
            MeshyModel model = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Resources/Meshy/ladder_truck.prefab")?.GetComponent<MeshyModel>();
            if (parts == null || model == null) return log.Append("  ✘ ladder_truck_parts 없음 — Split Ladder From Model 먼저").ToString();
            Directory.CreateDirectory(dir);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var sun = new GameObject("Sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.2f;
            sun.transform.rotation = Quaternion.Euler(45f, 240f, 0f);
            RenderSettings.ambientLight = new Color(.55f, .58f, .62f);
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.transform.localScale = new Vector3(8f, 1f, 8f);
            ground.GetComponent<Renderer>().sharedMaterial = model.Material(2);

            var cameraGo = new GameObject("Cam");
            Camera cam = cameraGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(.62f, .74f, .86f);
            cam.fieldOfView = 40f;
            var rt = new RenderTexture(1280, 720, 24) { antiAliasing = 4 };
            cam.targetTexture = rt;

            var shots = new List<(string name, float progress, float yaw, float elev, float extra, Vector3 eye, Vector3 look)>
            {
                ("1_stowed_side", 0f, 0f, 0f, 0f, new Vector3(16f, 6f, 2f), new Vector3(0f, 2f, 0f)),
                ("2_stowed_top", 0f, 0f, 0f, 0f, new Vector3(9f, 18f, -9f), new Vector3(0f, 1.5f, 0f)),
                ("3_outriggers", .3f, 0f, 0f, 0f, new Vector3(10f, 9f, 12f), new Vector3(0f, 1f, 0f)),
                ("4_raising", .55f, 70f, 55f, 14f, new Vector3(-14f, 10f, 20f), new Vector3(0f, 5f, 0f)),
                ("5_deployed_side", 1f, 90f, 50f, 16f, new Vector3(-26f, 14f, 6f), new Vector3(8f, 10f, -4f)),
                ("6_deployed_top", 1f, 90f, 50f, 16f, new Vector3(-18f, 34f, -12f), new Vector3(6f, 8f, -4f)),
                ("7_deployed_close", 1f, 90f, 50f, 16f, new Vector3(-7f, 7f, -10f), new Vector3(0f, 3f, -4f)),
                ("8_deployed_max", 1f, -60f, 70f, LadderRig.MaxLength(parts) - parts.ladderLength, new Vector3(30f, 18f, 30f), new Vector3(-6f, 14f, 0f)),
            };
            var made = new List<GameObject>();
            foreach (var shot in shots)
            {
                foreach (GameObject g in made) Object.DestroyImmediate(g);
                made.Clear();
                LadderRig.Pose pose = LadderRig.PoseAt(shot.progress, shot.yaw, shot.elev, shot.extra);
                made.Add(Spawn("body", parts.body, parts.material, Matrix4x4.identity));
                for (int k = 0; k < LadderRig.Sections; k++)
                    if (LadderRig.SectionVisible(pose, k)) made.Add(Spawn($"ladder{k}", parts.ladder, parts.material, LadderRig.SectionMatrix(parts, pose, k)));
                for (int i = 0; i < 4; i++)
                {
                    LadderRig.Outrigger(pose, i, out Matrix4x4 beam, out Matrix4x4 leg, out Matrix4x4 pad);
                    made.Add(Spawn("beam", LadderRig.Cube, model.Material(2), beam));
                    made.Add(Spawn("leg", LadderRig.Cube, model.Material(2), leg));
                    made.Add(Spawn("pad", LadderRig.Cube, model.Material(2), pad));
                }
                cam.transform.position = shot.eye;
                cam.transform.LookAt(shot.look);
                cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                string path = Path.Combine(dir, shot.name + ".png");
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                Vector3 tip = LadderRig.TipModel(parts, pose);
                log.AppendLine($"  {shot.name}: 진행 {shot.progress:F2} · 받침 밖 {pose.outriggerOut:F2} 내림 {pose.outriggerDown:F2} · 올림 {pose.elevationDegrees:F0}° 돌림 {pose.yawDegrees:F0}° · 늘임 {pose.extraLength:F1}m · 끝 {tip} → {path}");
            }
            foreach (GameObject g in made) Object.DestroyImmediate(g);
            cam.targetTexture = null;
            rt.Release();
            log.AppendLine($"  최대 길이 {LadderRig.MaxLength(parts):F1}m(마디 {parts.ladderLength:F2}m × {LadderRig.Sections})");
            ok = true;
            log.Append("▶ 통과(눈 확인은 캡처를 연다)");
            return log.ToString();
        }

        private static GameObject Spawn(string name, Mesh mesh, Material material, Matrix4x4 m)
        {
            var go = new GameObject(name);
            go.transform.position = m.GetColumn(3);
            go.transform.rotation = m.rotation;
            go.transform.localScale = m.lossyScale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            return go;
        }
    }
}
