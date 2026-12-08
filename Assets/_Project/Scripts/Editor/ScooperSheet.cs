using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 스쿠퍼가 게임 카메라(기울기 75도 · 시야각 45도)에서 어떻게 보이는지 <b>정지 화면 여섯 장</b>으로 찍는다.
    /// 사람이 보기 전에 방향·색·크기·물보라가 눈에 띄게 틀렸는지 걸러 내려는 것이다 — 그럴듯한지의 판정은 사람 몫이다.
    ///
    /// 게임 화면 그대로가 아니다: 지형 텍스처·나무·불은 없고 평평한 땅 위에 하천 셀만 파랗게 깔았다. 대신 유닛은 게임이 쓰는
    /// <see cref="UnitModels"/>가 <b>실제로</b> 그린다(같은 메시 · 같은 팔레트 · 같은 고도 · 같은 물보라 · 같은 태양 컴포넌트).
    /// 기체의 위치는 모의로 돌려 얻는다 — 수면을 스치는 화면은 게임 지도의 실제 급수 구간 위다.
    ///
    /// 기체는 프레임마다 시뮬을 조금 돌리고 그린다(1/60초씩). 기수는 움직인 방향에서, 고도는 실시간 속도로 따라오기 때문에
    /// 그리기를 건너뛰고 시뮬만 돌리면 게임과 다른 모양이 찍힌다.
    ///
    /// 화면이 필요하므로 배치모드에서 <c>-nographics</c> 없이 돌린다. 출력 폴더는 <c>-sheetdir</c>.
    /// </summary>
    public static class ScooperSheet
    {
        private const string ShopPath = "Assets/_Project/Data/ShopCatalog.asset";
        private const string PalettePath = "Assets/_Project/Data/FirePalette.asset";
        private const int Width = 1280, Height = 720;
        private const float Frame = 1f / 60f;

        [MenuItem("Tools/ProjectBushfire/Render Scooper Sheet")]
        public static void Render()
        {
            string dir = ArgumentValue("-sheetdir") ?? Path.GetFullPath("Builds/ScooperSheet");
            Directory.CreateDirectory(dir);

            SimConfig config = ScooperProbes.LoadConfig(tweak: so => so.FindProperty("aircraftMaxWindSpeed").floatValue = 1_000_000f);
            if (config == null) { if (Application.isBatchMode) EditorApplication.Exit(1); return; }

            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>(PalettePath);

            var profile = new PlayerProfile(catalog);
            profile.Earn(10_000_000f);
            profile.CurrentYear = 5;
            foreach (UpgradeKind kind in new[] { UpgradeKind.LightHeli, UpgradeKind.MediumHeli, UpgradeKind.Lat, UpgradeKind.Scooper })
                profile.TryBuy(kind, out _);

            var grid = new FireGrid(config);
            var units = new UnitManager(grid, config, profile);
            Aircraft scooper = units.Aircraft.First(a => a.IsScooper);
            Aircraft lat = units.Aircraft.First(a => a.Kind == AircraftKind.Lat);

            var created = new List<UnityEngine.Object>();
            var models = new UnitModels();

            try
            {
                models.Bind(palette, UnitModelImport.LoadTruckMesh(), UnitModelImport.LoadScooperMesh());

                // 태양은 게임의 SunController 그대로(북서 · 고도 22도 · 강도 1.4)
                var sunObject = new GameObject("sheet sun");
                created.Add(sunObject);
                sunObject.AddComponent<Light>();
                sunObject.AddComponent<SunController>().EditorConfigure(315f, 22f, 1.4f);

                var cameraObject = new GameObject("sheet camera");
                created.Add(cameraObject);
                Camera camera = cameraObject.AddComponent<Camera>();
                cameraObject.AddComponent<UniversalAdditionalCameraData>();
                camera.fieldOfView = config.CameraFieldOfView;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.10f, 0.12f, 0.10f);
                camera.nearClipPlane = 5f;
                camera.farClipPlane = 20000f;

                Shader lit = Shader.Find("Universal Render Pipeline/Lit");
                if (lit == null) { Debug.LogError("[스쿠퍼 시트] URP Lit 셰이더를 못 찾았다."); return; }

                var ground = new Material(lit) { name = "sheet ground" };
                ground.SetColor("_BaseColor", new Color(0.20f, 0.30f, 0.15f));
                var waterMaterial = new Material(lit) { name = "sheet water" };
                waterMaterial.SetColor("_BaseColor", new Color(0.08f, 0.26f, 0.48f));
                created.Add(ground);
                created.Add(waterMaterial);

                // 윗면이 하늘을 보도록 눕힌 사각형 하나가 땅이다(지도 4km × 4km보다 넉넉히).
                GameObject plane = GameObject.CreatePrimitive(PrimitiveType.Quad);
                created.Add(plane);
                plane.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                plane.transform.position = new Vector3(2000f, -0.2f, 2000f);
                plane.transform.localScale = new Vector3(8000f, 8000f, 1f);
                plane.GetComponent<MeshRenderer>().sharedMaterial = ground;

                float cell = config.CellSizeMeters;
                Func<float, float, float> flat = (x, y) => 0f;
                var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
                target.Create();
                created.Add(target);
                camera.targetTexture = target;

                // 화면 중앙 축척으로 「세로 N셀」이 되게 카메라를 놓는다(CLAUDE.md의 줌 정의와 같다).
                void Aim(Vector2 at, float cellsVisible, float height)
                {
                    float pitch = config.CameraTiltForVisibleCells(cellsVisible);
                    camera.transform.rotation = Quaternion.Euler(pitch, 0f, 0f);
                    float distance = config.CameraHeightForVisibleCells(cellsVisible, pitch) / Mathf.Sin(pitch * Mathf.Deg2Rad);
                    var focus = new Vector3(at.x * cell, height, at.y * cell);
                    camera.transform.position = focus - camera.transform.forward * distance;
                }

                // 한 프레임: 시뮬을 simScale × 1/60초 돌리고(0이면 안 돌린다), 게임처럼 그리고, 찍는다.
                void OneFrame(float simScale, Vector2 at, float cellsVisible, float height)
                {
                    if (simScale > 0f) units.Tick(Frame * simScale, grid);
                    models.DrawAircraft(units.Aircraft, camera, null, config, Frame, flat);
                    Aim(at, cellsVisible, height);
                    camera.Render();
                }

                void Save(string name)
                {
                    SavePng(target, Path.Combine(dir, name + ".png"));
                    Debug.Log($"[스쿠퍼 시트] {name}.png");
                }

                // ── 1·2) 주기장에 선 기체들(경헬기 · 중형 · 대형 공중급수기 · 스쿠퍼) ──
                Vector2 pad = Vector2.zero;
                foreach (Aircraft a in units.Aircraft) pad += a.Position;
                pad /= units.Aircraft.Count;

                for (int i = 0; i < 30; i++) OneFrame(0f, pad, 12f, 0f);
                Save("1_주기장_12셀");
                OneFrame(0f, pad, 48f, 0f);
                Save("2_주기장_48셀");

                // ── 3·4) 순항: 둘 다 선을 받고 막 떠서 순항 고도(45m)에 오른 모습 ──
                List<Vector2Int> line = ScooperProbes.FindDropLine(grid, 30);
                units.SelectOnly(scooper);
                units.CommandAerialLine(grid, line, out _);
                units.SelectOnly(lat);
                units.CommandAerialLine(grid, line, out _);

                // 시뮬은 느리게(5%) 돌려 기체가 멀리 가기 전에 고도가 다 오르게 한다 — 기수는 움직인 방향을 따른다.
                for (int i = 0; i < 60; i++) OneFrame(0.05f, scooper.Position, 6f, 45f);
                Save("3_순항_스쿠퍼_6셀");
                OneFrame(0f, lat.Position, 6f, 45f);
                Save("4_순항_대형급수기_6셀");

                // ── 5·6) 수면 활주 ──
                float t = 0f;
                while (!scooper.IsSkimming && t < 60f)
                {
                    OneFrame(1f, scooper.Position, 24f, 0f);
                    t += Frame;
                }

                if (!scooper.IsSkimming)
                {
                    Debug.LogError("[스쿠퍼 시트] 60초 안에 활주가 시작되지 않았다.");
                    return;
                }

                // 하천 셀 — 스쿠퍼 둘레 50셀을 파랗게 깐다(게임의 지형 텍스처 대신)
                Mesh waterMesh = BuildWaterMesh(grid, scooper.Position, 50, cell);
                created.Add(waterMesh);
                var waterObject = new GameObject("sheet water cells");
                created.Add(waterObject);
                waterObject.AddComponent<MeshFilter>().sharedMesh = waterMesh;
                waterObject.AddComponent<MeshRenderer>().sharedMaterial = waterMaterial;

                // 내려앉는 데 반 초, 물보라가 자리 잡는 데 조금 — 활주 3초째 모습을 찍는다.
                for (int i = 0; i < 180; i++) OneFrame(1f, scooper.Position, 6f, 0f);
                Save("5_활주_6셀");
                OneFrame(0f, scooper.Position, 24f, 0f);
                Save("6_활주_24셀");

                Debug.Log($"[스쿠퍼 시트] 끝 — {dir} (활주 중 {(scooper.IsSkimming ? "예" : "아니오")} · 적재 {scooper.Load:F0}L)");
            }
            finally
            {
                models.Dispose();
                foreach (UnityEngine.Object o in created) if (o != null) UnityEngine.Object.DestroyImmediate(o);
                UnityEngine.Object.DestroyImmediate(config);
            }
        }

        private static Mesh BuildWaterMesh(FireGrid grid, Vector2 centre, int radius, float cell)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            int cx = Mathf.FloorToInt(centre.x), cy = Mathf.FloorToInt(centre.y);

            for (int y = cy - radius; y <= cy + radius; y++)
            for (int x = cx - radius; x <= cx + radius; x++)
            {
                if (!grid.IsWater(x, y)) continue;

                int at = vertices.Count;
                vertices.Add(new Vector3(x * cell, 0.05f, y * cell));
                vertices.Add(new Vector3(x * cell, 0.05f, (y + 1) * cell));
                vertices.Add(new Vector3((x + 1) * cell, 0.05f, (y + 1) * cell));
                vertices.Add(new Vector3((x + 1) * cell, 0.05f, y * cell));
                triangles.AddRange(new[] { at, at + 1, at + 2, at, at + 2, at + 3 });
            }

            var mesh = new Mesh { name = "sheet water" };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        private static void SavePng(RenderTexture target, string path)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;

            var texture = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            texture.Apply();
            File.WriteAllBytes(path, texture.EncodeToPNG());

            UnityEngine.Object.DestroyImmediate(texture);
            RenderTexture.active = previous;
        }

        private static string ArgumentValue(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }
    }
}
