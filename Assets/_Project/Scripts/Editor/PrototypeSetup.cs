using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 1단계 프로토타입에 필요한 애셋과 씬을 한 번에 만든다.
    /// 씬은 매번 새로 만들어 덮어쓴다. 데이터 애셋은 이미 있으면 건드리지 않는다
    /// (조정한 밸런싱 수치를 날리지 않기 위해).
    ///
    /// 주의: 이 메서드 안에서 AssetDatabase.Refresh()를 부르면 안 된다.
    /// 스크립트가 수정된 직후라면 Refresh가 컴파일+도메인 리로드를 유발해
    /// 실행 중이던 이 메서드가 로그 한 줄 없이 증발한다.
    /// 폴더 생성도 파일시스템 대신 AssetDatabase API로만 한다.
    /// </summary>
    public static class PrototypeSetup
    {
        private const string ProjectRoot = "Assets/_Project";
        private const string FuelDir = ProjectRoot + "/Data/Fuel";
        private const string DataDir = ProjectRoot + "/Data";
        private const string MaterialDir = ProjectRoot + "/Art/Materials";
        private const string SceneDir = ProjectRoot + "/Scenes";

        private const string ConfigPath = DataDir + "/SimConfig.asset";
        private const string PalettePath = DataDir + "/FirePalette.asset";
        private const string ShopPath = DataDir + "/ShopCatalog.asset";
        private const string TreeLibraryPath = DataDir + "/TreeLibrary.asset";
        private const string MaterialPath = MaterialDir + "/FireGrid.mat";
        private const string ScenePath = SceneDir + "/FirePrototype.unity";

        [MenuItem("Tools/ProjectBushfire/Setup Prototype Scene")]
        public static void Run()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                Debug.LogError("[ProjectBushfire] 아직 컴파일/임포트 중이다. " +
                               "우하단 진행 표시가 사라진 뒤 다시 실행할 것.");
                return;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogError("[ProjectBushfire] Play 중에는 실행할 수 없다. Play를 끄고 다시 실행할 것.");
                return;
            }

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                Debug.LogWarning("[ProjectBushfire] 씬 저장 대화상자에서 취소를 눌렀다. 아무것도 하지 않고 중단한다.");
                return;
            }

            Debug.Log("[ProjectBushfire] 셋업 시작.");

            CreateAssets();
            AssetDatabase.SaveAssets();   // Refresh()는 부르지 않는다 (위 주석 참조)

            BuildScene();
        }

        // ── 애셋 생성 ──────────────────────────────────────────────
        private static void CreateAssets()
        {
            EnsureFolder(FuelDir);
            EnsureFolder(MaterialDir);
            EnsureFolder(SceneDir);

            // 연료 6종. 발화 에너지는 kJ/㎡ (마른 풀 100~300, 유칼립투스 낙엽층 500~1500).
            //          파일명                 표시명       가연  연료량 발화kJ/㎡ 연소초 강도
            Fuel("Fuel_RoadWater", "도로·수면", false, 0f, 0f, 5f, 0f);
            Fuel("Fuel_Farmland", "농지", true, 3f, 250f, 125f, 0.3f);
            Fuel("Fuel_Grassland", "초지", true, 4f, 200f, 150f, 0.4f);
            Fuel("Fuel_Shrub", "관목", true, 10f, 400f, 450f, 0.8f);
            Fuel("Fuel_EucalyptForest", "유칼립투스림", true, 18f, 600f, 1200f, 1.5f);
            Fuel("Fuel_Building", "건물", true, 12f, 500f, 900f, 1.0f);

            // 건물이 타면 마을이 사라진 것이다. 소진 감점이 초지의 몇 배여야 한다.
            // 이미 손댄 값은 건드리지 않도록 기본값(1)일 때만 채운다.
            EnsureLossPenalty("Fuel_Building", 5f);
            EnsureLossPenalty("Fuel_RoadWater", 0f);

            var palette = LoadOrCreate<FirePalette>(PalettePath, out _);
            EnsureDebugFuelColors(palette);

            var config = LoadOrCreate<SimConfig>(ConfigPath, out bool configIsNew);
            EnsureTerrainFuelRefs(config);
            if (configIsNew)
            {
                // Perlin 노이즈가 낮은 값부터 순서대로 배치되므로 배열 순서가 곧 지형 띠 순서다.
                SetFuelBands(config, new List<(FuelType, float)>
                {
                    (LoadFuel("Fuel_RoadWater"), 0.6f),
                    (LoadFuel("Fuel_Farmland"), 1.5f),
                    (LoadFuel("Fuel_Grassland"), 3.0f),
                    (LoadFuel("Fuel_Shrub"), 2.5f),
                    (LoadFuel("Fuel_EucalyptForest"), 2.0f),
                    (LoadFuel("Fuel_Building"), 0.4f),
                });
            }

            // 상점 판매 목록. 이미 있으면 조정한 가격을 그대로 둔다.
            var shop = LoadOrCreate<ShopCatalog>(ShopPath, out _);
            shop.EditorFillIfEmpty();
            EditorUtility.SetDirty(shop);

            EnsureTreeLibrary();

            EnsureGridMaterial();
        }

        // ── 씬 구성 ────────────────────────────────────────────────
        private static void BuildScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // NewScene 이후에 경로로 다시 로드한다. 그 전에 잡아둔 참조는 재임포트로
            // 파괴되었을 수 있고, 파괴된 인스턴스를 대입하면 조용히 null로 저장된다.
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>(PalettePath);
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            var shop = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);

            if (config == null || palette == null || material == null || shop == null)
            {
                Debug.LogError("[ProjectBushfire] 애셋 로드 실패 — " +
                               $"config:{config != null} palette:{palette != null} " +
                               $"material:{material != null} shop:{shop != null}. " +
                               "씬을 만들지 않고 중단한다.");
                return;
            }

            float worldWidth = config.GridWidth * config.CellSizeMeters;
            float worldHeight = config.GridHeight * config.CellSizeMeters;
            var center = new Vector3(worldWidth * 0.5f, 0f, worldHeight * 0.5f);

            float lift = Mathf.Max(worldWidth, worldHeight);

            // 기울인 고정 원근 카메라. 방위각 회전은 없다 — 기울기만 준다.
            // 실행 시 FireSimRunner.ApplyCamera가 SimConfig의 기울기·시야각으로
            // 위치와 회전을 다시 만든다. 여기 값은 씬을 열었을 때의 초기 모습일 뿐이다.
            var cameraGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var camera = cameraGo.AddComponent<Camera>();
            cameraGo.AddComponent<UniversalAdditionalCameraData>();
            camera.orthographic = false;
            camera.fieldOfView = 45f;
            camera.nearClipPlane = 0.3f;
            camera.farClipPlane = lift * 8f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            cameraGo.transform.SetPositionAndRotation(
                center + new Vector3(0f, lift * 0.5f, -lift * 0.7f),
                Quaternion.Euler(35f, 0f, 0f));

            // 지형은 런타임에 생성되는 고도 메시다. 원점 기준 월드 정렬이라 트랜스폼은 단위행렬.
            // 정점 노멀이 있어야 Unity 조명이 걸리고, 그게 음영기복이 된다.
            var terrain = new GameObject("FireTerrain");
            terrain.AddComponent<MeshFilter>();

            var meshRenderer = terrain.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            meshRenderer.receiveShadows = true;

            var gridRenderer = terrain.AddComponent<FireGridRenderer>();

            // 북서 45도 태양. 그림자는 능선이 골짜기에 드리우게 하려는 것.
            var sunGo = new GameObject("Sun");
            sunGo.AddComponent<Light>();
            sunGo.AddComponent<SunController>().EditorConfigure(315f, 22f, 1.4f);
            var runnerGo = new GameObject("FireSimRunner");
            var runner = runnerGo.AddComponent<FireSimRunner>();

            // SerializedProperty를 쓰지 않고 필드에 직접 대입한다.
            gridRenderer.EditorWire(palette,
                AssetDatabase.LoadAssetAtPath<TreeLibrary>(TreeLibraryPath),
                LoadTruckMeshOrWarn(),
                LoadScooperMeshOrWarn(),
                UnitModelImport.LoadStationMesh());
            runner.EditorWire(config, gridRenderer, camera, shop);
            EditorUtility.SetDirty(gridRenderer);
            EditorUtility.SetDirty(runner);

            Debug.Log($"[ProjectBushfire] 격자 {config.GridWidth}×{config.GridHeight} " +
                      $"셀 {config.CellSizeMeters}m → 월드 {worldWidth}×{worldHeight}\n" +
                      $"  Quad  pos={center} scale=({worldWidth},{worldHeight},1) rot=(90,0,0)\n" +
                      $"  Camera pos={cameraGo.transform.position} 원근 fov={camera.fieldOfView} " +
                      $"near={camera.nearClipPlane} far={camera.farClipPlane}");

            ConfigureShadowDistance(Mathf.Max(worldWidth, worldHeight));

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);   // 기존 파일을 덮어쓴다 (GUID 유지)
            AssetDatabase.SaveAssets();
            EditorSceneManager.OpenScene(ScenePath);

            VerifySavedScene();
        }

        /// <summary>디스크에 저장되고 다시 열린 씬에서 참조가 살아 있는지 최종 확인.</summary>
        private static void VerifySavedScene()
        {
            var runner = Object.FindFirstObjectByType<FireSimRunner>();
            var gridRenderer = Object.FindFirstObjectByType<FireGridRenderer>();

            if (runner == null || gridRenderer == null)
            {
                Debug.LogError("[ProjectBushfire] 저장된 씬에서 컴포넌트를 찾지 못했다.");
                return;
            }

            if (runner.IsFullyWired && gridRenderer.HasPalette && gridRenderer.HasFireTruckMesh &&
                gridRenderer.HasScooperMesh)
                Debug.Log("[ProjectBushfire] 프로토타입 씬 생성 완료. 저장된 씬에서 참조 6개 재확인됨. " +
                          "Play를 눌러 좌클릭하면 착화한다.");
            else
                Debug.LogError("[ProjectBushfire] 저장된 씬에 빈 참조가 남았다 — " +
                               $"runner:{runner.IsFullyWired} palette:{gridRenderer.HasPalette} " +
                               $"fireTruckMesh:{gridRenderer.HasFireTruckMesh} scooperMesh:{gridRenderer.HasScooperMesh}");
        }

        /// <summary>
        /// 소방차 메시 애셋. 없으면 경고하고 null을 돌려준다 — 씬 생성은 계속되고,
        /// 게임은 옛 상자로 그리며, Validate Assets가 씬의 빈 참조를 잡는다.
        /// </summary>
        private static Mesh LoadTruckMeshOrWarn()
        {
            Mesh mesh = UnitModelImport.LoadTruckMesh();
            if (mesh == null)
                Debug.LogWarning($"[ProjectBushfire] {UnitModelImport.TruckModelPath} 에서 메시를 못 읽었다. " +
                                 "씬에 소방차 메시가 안 꽂힌다.");
            return mesh;
        }

        /// <summary>스쿠퍼 메시 애셋. 없으면 경고하고 null — 게임은 임시 상자로 그리고 Validate Assets가 씬의 빈 참조를 잡는다.</summary>
        private static Mesh LoadScooperMeshOrWarn()
        {
            Mesh mesh = UnitModelImport.LoadScooperMesh();
            if (mesh == null)
                Debug.LogWarning($"[ProjectBushfire] {UnitModelImport.ScooperModelPath} 에서 메시를 못 읽었다. " +
                                 "씬에 스쿠퍼 메시가 안 꽂힌다.");
            return mesh;
        }

        /// <summary>
        /// 이미 있는 씬에 유닛 메시 참조만 꽂는다. 씬을 다시 만들지 않는다 —
        /// <see cref="Run"/>은 씬을 통째로 새로 만들고 데이터 애셋도 같이 다시
        /// 쓰므로, 메시 하나 꽂자고 그것을 돌리면 무관한 애셋까지 바뀐다.
        ///
        /// 꽂는 방법은 <see cref="BuildScene"/>과 같은 <c>EditorWire</c> 하나다.
        /// 두 곳이 따로 알면 한쪽만 고쳐지는 날이 온다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Wire Unit Meshes")]
        public static void WireUnitMeshes()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogError("[ProjectBushfire] Play 중에는 실행할 수 없다.");
                return;
            }

            Mesh mesh = LoadTruckMeshOrWarn();
            Mesh scooperAircraftMesh = LoadScooperMeshOrWarn();
            Mesh stationMesh = UnitModelImport.LoadStationMesh();
            if (mesh == null || scooperAircraftMesh == null || stationMesh == null)
            {
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var gridRenderer = Object.FindFirstObjectByType<FireGridRenderer>();
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>(PalettePath);

            if (gridRenderer == null || palette == null)
            {
                Debug.LogError($"[ProjectBushfire] {ScenePath} 에서 FireGridRenderer를 못 찾았거나 팔레트가 없다 — " +
                               "Setup Prototype Scene을 먼저 돌릴 것.");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            gridRenderer.EditorWire(palette, truckMesh: mesh, scooperAircraftMesh: scooperAircraftMesh, stationMesh: stationMesh);
            EditorUtility.SetDirty(gridRenderer);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();

            // 디스크에서 다시 열어 확인한다. 대입이 조용히 null로 저장된 적이 있다.
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var reloaded = Object.FindFirstObjectByType<FireGridRenderer>();
            bool wired = reloaded != null && reloaded.HasFireTruckMesh && reloaded.HasScooperMesh && reloaded.HasGarageStationMesh;

            Debug.Log($"[ProjectBushfire] {ScenePath} 에 소방차·스쿠퍼 메시를 꽂았다 — 다시 연 씬에서 " +
                      $"fireTruckMesh {(reloaded != null && reloaded.HasFireTruckMesh ? "있음" : "없음 ✘")} · " +
                      $"scooperMesh {(reloaded != null && reloaded.HasScooperMesh ? "있음" : "없음 ✘")}");
            if (!wired && Application.isBatchMode) EditorApplication.Exit(1);
        }

        // ── 애셋 헬퍼 ──────────────────────────────────────────────
        /// <summary>AssetDatabase만으로 폴더를 만든다. Refresh()를 부르지 않는 것이 요점.</summary>
        private static void EnsureFolder(string path)
        {
            if (string.IsNullOrEmpty(path) || path == "Assets" || AssetDatabase.IsValidFolder(path)) return;

            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        private static T LoadOrCreate<T>(string path, out bool created) where T : ScriptableObject
        {
            var existing = AssetDatabase.LoadAssetAtPath<T>(path);
            if (existing != null) { created = false; return existing; }

            var asset = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
            created = true;
            return asset;
        }

        /// <summary>소진 감점 배수를 채운다. 기본값 1에서 손대지 않은 애셋만 바꾼다.</summary>
        private static void EnsureLossPenalty(string fileName, float multiplier)
        {
            FuelType asset = LoadFuel(fileName);
            if (asset == null) return;

            var so = new SerializedObject(asset);
            SerializedProperty property = so.FindProperty("lossPenaltyMultiplier");
            if (property == null || !Mathf.Approximately(property.floatValue, 1f)) return;

            property.floatValue = multiplier;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
        }

        /// <summary>
        /// 연료별 나무 설정. 실루엣만 다르게 한다 — 높이·수관 비율·밀도.
        /// 색으로 위험도를 알리지 않는다.
        ///
        /// 초지·농지·건물·도로는 그루 수 0이다. 나무가 아니라 풀·작물·지붕이라
        /// 나무를 세우면 연료 구분이 오히려 흐려진다. 세우고 싶으면 애셋에서
        /// 그루 수만 올리면 된다 — 그러라고 노출한 값이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Create Tree Library")]
        public static void EnsureTreeLibrary()
        {
            var library = LoadOrCreate<TreeLibrary>(TreeLibraryPath, out _);

            var so = new SerializedObject(library);
            var array = so.FindProperty("kinds");

            // 이미 손댄 설정을 덮어쓰지 않는다. 비어 있을 때만 채운다.
            if (array == null || array.arraySize > 0)
            {
                Debug.Log($"[ProjectBushfire] TreeLibrary는 이미 " +
                          $"{(array == null ? 0 : array.arraySize)}종이 채워져 있다. 건드리지 않는다.");
                return;
            }

            var entries = new List<(string fuel, int perCell, float height, float canopyRatio,
                                    float canopyRadius, float trunkRadius, int shape, float jitter)>
            {
                // 유칼립투스림 — 큰키나무. 기울기 75도에서는 거의 위에서 보므로
                // 옆모습이 아니라 수관 윤곽·색·간격으로 읽힌다.
                //
                // 성글게 둔다. 유칼립투스림은 수관이 벌어져 위에서 보면 나무 사이로
                // 땅이 꽤 보인다 — 소나무숲처럼 덮이면 다른 숲이 된다.
                // 5그루 × 반경 3.4m면 셀 400㎡ 중 약 45 %만 덮는다.
                ("Fuel_EucalyptForest", 5, 22f, 0.55f, 3.4f, 0.7f, 0, 0.30f),

                // 관목 — 덤불이다. 작은 나무가 아니라 땅에 붙은 둥근 덩어리.
                // 4.5m·수관 반경 1.8m였을 때는 20m 셀에서 점으로만 보여 형체를
                // 알 수 없었다. 키를 7m로 올리고 수관을 폭 7m로 넓혀 '높이보다 넓은'
                // 실루엣으로 만들었다 — 유칼립투스(22m·좁은 원뿔)와 반대 모양이다.
                // 줄기는 거의 없다(수관 비율 0.9). 밀도는 겹침을 줄이려 9 → 6.
                ("Fuel_Shrub", 6, 7f, 0.9f, 3.5f, 0.35f, 1, 0.35f),

                // 아래 셋은 나무가 없다. 목록에는 둬야 인스펙터에서 바로 올릴 수 있다.
                ("Fuel_Grassland", 0, 1.2f, 0.9f, 0.6f, 0.08f, 1, 0.4f),
                ("Fuel_Farmland", 0, 1.0f, 0.9f, 0.5f, 0.08f, 1, 0.4f),
                ("Fuel_Building", 0, 6f, 0.6f, 2f, 0.3f, 1, 0.2f),
            };

            array.arraySize = entries.Count;
            for (int i = 0; i < entries.Count; i++)
            {
                var element = array.GetArrayElementAtIndex(i);
                element.FindPropertyRelative("fuel").objectReferenceValue = LoadFuel(entries[i].fuel);
                element.FindPropertyRelative("prefab").objectReferenceValue = null;
                element.FindPropertyRelative("treesPerCell").intValue = entries[i].perCell;
                element.FindPropertyRelative("heightMeters").floatValue = entries[i].height;
                element.FindPropertyRelative("canopyRatio").floatValue = entries[i].canopyRatio;
                element.FindPropertyRelative("canopyRadiusMeters").floatValue = entries[i].canopyRadius;
                element.FindPropertyRelative("trunkRadiusMeters").floatValue = entries[i].trunkRadius;
                element.FindPropertyRelative("canopyShape").enumValueIndex = entries[i].shape;
                element.FindPropertyRelative("heightJitter").floatValue = entries[i].jitter;
            }

            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(library);
            AssetDatabase.SaveAssets();

            Debug.Log($"[ProjectBushfire] TreeLibrary {entries.Count}종을 채웠다 — " +
                      $"{TreeLibraryPath}");
        }

        private static FuelType LoadFuel(string fileName) =>
            AssetDatabase.LoadAssetAtPath<FuelType>($"{FuelDir}/{fileName}.asset");

        private static void Fuel(string fileName, string displayName, bool flammable,
                                 float fuelAmount, float ignitionThreshold,
                                 float burnSeconds, float intensity)
        {
            string path = $"{FuelDir}/{fileName}.asset";
            var asset = LoadOrCreate<FuelType>(path, out bool created);
            if (!created) return;   // 사용자가 조정한 수치를 덮어쓰지 않는다

            var so = new SerializedObject(asset);
            so.FindProperty("displayName").stringValue = displayName;
            so.FindProperty("flammable").boolValue = flammable;
            so.FindProperty("fuelAmount").floatValue = fuelAmount;
            so.FindProperty("ignitionEnergyKjPerSqm").floatValue = ignitionThreshold;
            so.FindProperty("burnSeconds").floatValue = burnSeconds;
            so.FindProperty("intensity").floatValue = intensity;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
        }

        private static void SetFuelBands(SimConfig config, List<(FuelType fuel, float weight)> bands)
        {
            var so = new SerializedObject(config);
            var array = so.FindProperty("fuelBands");
            array.arraySize = bands.Count;
            for (int i = 0; i < bands.Count; i++)
            {
                var element = array.GetArrayElementAtIndex(i);
                element.FindPropertyRelative("fuel").objectReferenceValue = bands[i].fuel;
                element.FindPropertyRelative("weight").floatValue = bands[i].weight;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(config);
        }

        /// <summary>
        /// 지형 생성이 참조하는 연료를 채운다. 비어 있으면 숲·도로·하천이 조용히 생략되므로
        /// 기존 SimConfig에도 (비어 있을 때만) 적용한다. 숫자 설정은 건드리지 않는다.
        /// </summary>
        private static void EnsureTerrainFuelRefs(SimConfig config)
        {
            var so = new SerializedObject(config);
            bool changed = false;

            changed |= FillIfEmpty(so, "forestFuel", LoadFuel("Fuel_EucalyptForest"));
            changed |= FillIfEmpty(so, "measurementFuel", LoadFuel("Fuel_Shrub"));
            changed |= FillIfEmpty(so, "linearFeatureFuel", LoadFuel("Fuel_RoadWater"));

            if (!changed) return;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(config);
        }

        /// <summary>연료 색 배열이 비어 있을 때만 채운다. 조정한 색은 건드리지 않는다.</summary>
        private static void FillFuelColors(FirePalette palette, string fieldName,
                                           List<(FuelType fuel, Color color)> entries)
        {
            var so = new SerializedObject(palette);
            var array = so.FindProperty(fieldName);
            if (array == null || array.arraySize > 0) return;

            array.arraySize = entries.Count;
            for (int i = 0; i < entries.Count; i++)
            {
                var element = array.GetArrayElementAtIndex(i);
                element.FindPropertyRelative("fuel").objectReferenceValue = entries[i].fuel;
                element.FindPropertyRelative("color").colorValue = entries[i].color;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(palette);
        }

        private static bool FillIfEmpty(SerializedObject so, string fieldName, Object value)
        {
            var property = so.FindProperty(fieldName);
            if (property == null || property.objectReferenceValue != null || value == null) return false;

            property.objectReferenceValue = value;
            return true;
        }

        /// <summary>
        /// 팔레트의 연료 디버그 색이 비어 있으면 기본 매핑을 채운다.
        /// 이미 채워져 있으면 사용자가 조정한 색을 존중하고 건드리지 않는다.
        /// </summary>
        private static void EnsureDebugFuelColors(FirePalette palette)
        {
            // 일반 모드용 자연 식생 색. 명도 차이를 좁게 두어 조명 명암과 섞이게 한다.
            FillFuelColors(palette, "naturalFuelColors", new List<(FuelType, Color)>
            {
                (LoadFuel("Fuel_Grassland"),      new Color(0.58f, 0.58f, 0.37f)),  // 마른 풀
                (LoadFuel("Fuel_Shrub"),          new Color(0.42f, 0.47f, 0.30f)),  // 관목 올리브
                (LoadFuel("Fuel_EucalyptForest"), new Color(0.27f, 0.35f, 0.26f)),  // 짙은 숲
                (LoadFuel("Fuel_Farmland"),       new Color(0.64f, 0.60f, 0.42f)),  // 밀밭
                (LoadFuel("Fuel_RoadWater"),      new Color(0.48f, 0.47f, 0.45f)),  // 도로 회색
                (LoadFuel("Fuel_Building"),       new Color(0.52f, 0.45f, 0.41f)),  // 지붕
            });

            var so = new SerializedObject(palette);
            var array = so.FindProperty("debugFuelColors");
            if (array.arraySize > 0) return;

            var entries = new List<(FuelType fuel, Color color)>
            {
                (LoadFuel("Fuel_Grassland"),      new Color(0.93f, 0.90f, 0.55f)),  // 연노랑
                (LoadFuel("Fuel_Shrub"),          new Color(0.45f, 0.48f, 0.20f)),  // 올리브
                (LoadFuel("Fuel_EucalyptForest"), new Color(0.10f, 0.35f, 0.15f)),  // 진초록
                (LoadFuel("Fuel_Farmland"),       new Color(0.85f, 0.75f, 0.55f)),  // 베이지
                (LoadFuel("Fuel_RoadWater"),      new Color(0.25f, 0.45f, 0.80f)),  // 파랑
                (LoadFuel("Fuel_Building"),       new Color(0.55f, 0.55f, 0.58f)),  // 회색
            };

            array.arraySize = entries.Count;
            for (int i = 0; i < entries.Count; i++)
            {
                var element = array.GetArrayElementAtIndex(i);
                element.FindPropertyRelative("fuel").objectReferenceValue = entries[i].fuel;
                element.FindPropertyRelative("color").colorValue = entries[i].color;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(palette);
        }

        /// <summary>
        /// 팔레트 애셋을 다시 써서 <b>코드에는 있는데 애셋에 없는 필드</b>를 채운다.
        ///
        /// 애셋은 만들어질 때의 필드만 담고 있다. 그 뒤 코드에 더한 필드는 애셋에
        /// 줄이 없어 <b>코드 기본값이 적용값</b>이 된다 — 애셋을 아무리 들여다봐도
        /// 안 보이고, 「애셋이 코드를 덮는다」와 「애셋에 없으면 코드가 산다」 두 규칙을
        /// 매번 갈라 생각해야 한다. 소방차 색이 그 자리였다: 산호색이 「planned」로만
        /// 있고 코드는 빨강이었는데, 애셋에 줄이 없어 어느 쪽이 적용값인지 애셋으로는
        /// 알 수 없었다. SimConfig.asset도 같은 이유로 한 번 다시 썼다(필드 77개).
        ///
        /// 값은 안 바뀐다 — 없던 필드가 코드 기본값 그대로 들어갈 뿐이다. 그래서
        /// 다시 쓴 뒤에는 애셋 하나만 보면 된다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Resave Palette Asset")]
        public static void ResavePaletteAsset()
        {
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>(PalettePath);
            if (palette == null)
            {
                Debug.LogError($"[ProjectBushfire] {PalettePath} 를 찾지 못했다.");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            HashSet<string> before = SerializedFieldNames(PalettePath);
            EditorUtility.SetDirty(palette);
            AssetDatabase.SaveAssets();
            HashSet<string> after = SerializedFieldNames(PalettePath);

            // 채운 것과 버린 것을 따로 센다. 차이만 찍으면 「코드에서 사라진 필드를
            // 유니티가 버린 것」이 「채운 것」에 가려진다 — 실제로 첫 실행에서 4개가 그랬다.
            var added = new List<string>(after); added.RemoveAll(before.Contains);
            var removed = new List<string>(before); removed.RemoveAll(after.Contains);

            Debug.Log($"[ProjectBushfire] {PalettePath} 다시 씀 — 최상위 필드 {before.Count} → {after.Count}\n" +
                      $"  채움 {added.Count}개: {string.Join(", ", added)}\n" +
                      $"  버림 {removed.Count}개 (코드에 없는 필드): {string.Join(", ", removed)}");
        }

        /// <summary>애셋 YAML의 최상위 직렬화 필드 이름(들여쓰기 두 칸짜리 키). 다시 쓰기 전후 비교용.</summary>
        private static HashSet<string> SerializedFieldNames(string assetPath)
        {
            var names = new HashSet<string>();
            foreach (string line in File.ReadAllLines(assetPath))
            {
                // "  name:" 꼴. m_ 로 시작하는 유니티 내부 필드와 배열 원소("  - ")는 세지 않는다.
                if (line.Length < 4 || line[0] != ' ' || line[1] != ' ' || line[2] == ' ') continue;
                if (line.StartsWith("  m_") || line.StartsWith("  - ")) continue;

                int colon = line.IndexOf(':');
                if (colon > 2) names.Add(line.Substring(2, colon - 2));
            }
            return names;
        }

        private static void EnsureGridMaterial()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "FireGrid" };
                AssetDatabase.CreateAsset(material, MaterialPath);
            }

            // 조명을 받아야 하므로 Unlit이면 Lit으로 갈아끼운다.
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            if (lit == null)
            {
                Debug.LogError("[ProjectBushfire] URP Lit 셰이더를 찾지 못했다.");
                return;
            }

            if (material.shader != lit) material.shader = lit;

            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0f);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
            if (material.HasProperty("_Cull")) material.SetFloat("_Cull", 2f);   // 2=Back

            EditorUtility.SetDirty(material);
        }

        /// <summary>
        /// URP 기본 그림자 거리는 50m라 4km 맵에서는 카메라 코앞에만 그림자가 생긴다.
        /// 맵을 덮도록 늘린다. 그만큼 그림자 해상도는 거칠어진다.
        /// </summary>
        private static void ConfigureShadowDistance(float worldSize)
        {
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset urp)
            {
                Debug.LogWarning("[ProjectBushfire] URP 애셋을 찾지 못해 그림자 거리를 못 바꿨다.");
                return;
            }

            urp.shadowDistance = Mathf.Max(urp.shadowDistance, worldSize * 1.5f);
            urp.shadowCascadeCount = 4;
            EditorUtility.SetDirty(urp);
            Debug.Log($"[ProjectBushfire] 그림자 거리 {urp.shadowDistance:F0}m, 캐스케이드 4단");
        }
    }
}
