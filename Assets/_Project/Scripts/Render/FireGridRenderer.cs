using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Render
{
    /// <summary>
    /// 격자 상태를 Texture2D 한 장에 찍어 Quad 하나로 그린다.
    /// 셀마다 GameObject를 만들지 않는다 — 200×200이면 4만 개가 된다.
    /// 시뮬을 읽기만 하고 쓰지 않는다.
    /// </summary>
    [RequireComponent(typeof(MeshRenderer))]
    public class FireGridRenderer : MonoBehaviour
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        [SerializeField] private FirePalette palette;

        [Header("유닛 표시")]
        [Tooltip("유닛 사각형의 한 변 길이(셀).")]
        [SerializeField] private int unitMarkerSize = 3;

        [Tooltip("선택된 소방차의 목표 후보를 전부 흐리게 칠한다.\n" +
                 "화선 전체가 띠로 덮여 지저분하므로 기본은 끔.\n" +
                 "\"왜 저기로 갔지?\"를 따질 때만 켠다 — 목표 셀까지의 선은 항상 그린다.")]
        [SerializeField] private bool showTargetCandidates;

        [Tooltip("급수 지점 사각형의 한 변 길이(셀).")]
        [SerializeField] private int waterPointMarkerSize = 5;

        [Header("분석 모드")]
        [Tooltip("지형 메시 높이 과장. 화면에서만 험해 보이게 하며 확산 계산에는 영향이 없다.")]
        [Range(1f, 4f)]
        [SerializeField] private float terrainVerticalExaggeration = 1.6f;

        [Tooltip("강도 히트맵이 최고색에 도달하는 강도(kW/m).")]
        [SerializeField] private float intensityColorReference = 8000f;

        [Tooltip("바람 흐름선 씨앗 간격(셀). 좁을수록 선이 촘촘해진다.")]
        [SerializeField] private int windSeedSpacingCells = 16;

        [Tooltip("흐름선 하나를 이루는 마디 수.")]
        [SerializeField] private int windLineSteps = 14;

        [Tooltip("마디 하나의 길이(셀).")]
        [SerializeField] private float windStepCells = 1.6f;

        [Tooltip("끝이 말리는 정도(라디안). 0이면 직선.")]
        [SerializeField] private float windCurlStrength = 1.4f;

        [Tooltip("흐름이 흘러가는 속도(셀/초).")]
        [SerializeField] private float windFlowSpeed = 6f;

        private UnitManager units;
        private SimConfig simConfig;
        private FireGrid grid;
        // 고도는 지형 생성 때만 바뀌므로 등고선을 미리 구워 둔다.
        // 음영은 코드로 계산하지 않는다 — 지형 메시 노멀에 Unity 조명이 걸린다.
        private bool[] contourMask;
        private float bakedContourInterval = -1f;
        private bool[] dangerMask;
        private Mesh terrainMesh;
        private Texture2D texture;
        private Color32[] buffer;
        private Material instancedMaterial;

        /// <summary>시뮬을 붙이고 텍스처와 지형 메시를 만든다.</summary>
        public void Bind(FireGrid target, SimConfig config)
        {
            grid = target;
            simConfig = config;

            if (palette == null)
            {
                palette = AssetFallback.Find<FirePalette>();
                if (palette != null)
                    Debug.LogWarning($"[FireGridRenderer] palette가 비어 있어 '{palette.name}' 애셋을 " +
                                     "찾아 붙였다. 인스펙터에 직접 연결할 것.", this);
                else
                    Debug.LogError("[FireGridRenderer] FirePalette를 찾지 못했다. 격자가 안 보인다.", this);
            }

            texture = new Texture2D(grid.Width, grid.Height, TextureFormat.RGBA32, false)
            {
                name = "FireGridTexture",
                filterMode = FilterMode.Point,   // 셀 경계를 뭉개지 않는다
                wrapMode = TextureWrapMode.Clamp,
            };
            buffer = new Color32[grid.Width * grid.Height];
            RebuildTerrain();

            // 애셋 머티리얼을 직접 건드리면 에디터에서 .mat 파일이 더러워진다.
            // .material 접근은 인스턴스 사본을 만들어 준다.
            instancedMaterial = GetComponent<MeshRenderer>().material;

            // URP Unlit의 메인 텍스처는 _BaseMap이다. mainTexture가 레거시 _MainTex로
            // 잡히는 경우가 있어 둘 다 지정한다.
            if (instancedMaterial.HasProperty(BaseMapId))
                instancedMaterial.SetTexture(BaseMapId, texture);
            instancedMaterial.mainTexture = texture;

            ApplyAnalysisEmission();
        }

        /// <summary>HUD가 색을 참조할 수 있게 팔레트를 노출한다.</summary>
        public FirePalette Palette => palette;

        /// <summary>진단용. 런타임에 생성된 지형 메시.</summary>
        public Mesh TerrainMeshInstance => terrainMesh;

        /// <summary>분석 모드(블루프린트 뷰) 여부.</summary>
        public bool AnalysisMode { get; private set; }

        /// <summary>분석 모드 안에서 보고 있는 데이터 레이어.</summary>
        public AnalysisLayer Layer { get; private set; } = AnalysisLayer.Wind;

        private const int LayerCount = 3;

        /// <summary>
        /// Tab 순환: 바람 → 강도 → 연료 → 일반 → 바람 …
        /// 숫자키는 모드와 무관하게 항상 배속이어야 하므로 뷰 전환은 전부 이쪽으로 모았다.
        /// </summary>
        public void CycleView()
        {
            if (!AnalysisMode)
            {
                AnalysisMode = true;
                Layer = AnalysisLayer.Wind;
            }
            else if (Layer == AnalysisLayer.FuelType)
            {
                AnalysisMode = false;
            }
            else
            {
                Layer = (AnalysisLayer)((int)Layer + 1);
            }

            ApplyAnalysisEmission();
        }

        /// <summary>Q/E로 레이어만 앞뒤 전환. 분석 모드가 꺼져 있으면 켜면서 진입한다.</summary>
        public void StepLayer(int delta)
        {
            if (!AnalysisMode)
            {
                AnalysisMode = true;
                Layer = AnalysisLayer.Wind;
                return;
            }

            Layer = (AnalysisLayer)((((int)Layer + delta) % LayerCount + LayerCount) % LayerCount);
            ApplyAnalysisEmission();
        }

        /// <summary>
        /// 분석 모드에서 자체 발광을 얹는다. 지형은 3D 메시라 조명을 그대로 받는데,
        /// 저각 태양이면 골짜기가 새까매져 설계도가 안 읽힌다.
        /// 발광은 조명 위에 더해지므로 방향성 명암은 남기면서 그늘 바닥만 들어올린다.
        /// </summary>
        private void ApplyAnalysisEmission()
        {
            if (instancedMaterial == null || palette == null) return;

            float strength = AnalysisMode ? palette.AnalysisEmission : 0f;

            if (strength > 0f)
            {
                instancedMaterial.EnableKeyword("_EMISSION");
                instancedMaterial.globalIlluminationFlags =
                    MaterialGlobalIlluminationFlags.RealtimeEmissive;

                if (instancedMaterial.HasProperty(EmissionMapId))
                    instancedMaterial.SetTexture(EmissionMapId, texture);
                instancedMaterial.SetColor(EmissionColorId, Color.white * strength);
            }
            else
            {
                instancedMaterial.DisableKeyword("_EMISSION");
                instancedMaterial.globalIlluminationFlags =
                    MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                instancedMaterial.SetColor(EmissionColorId, Color.black);
            }
        }

        /// <summary>HUD·로그에 쓰는 현재 뷰 이름.</summary>
        public string ViewName => AnalysisMode ? $"분석 ▶ {LayerName(Layer)}" : "일반";

        public static string LayerName(AnalysisLayer layer) => layer switch
        {
            AnalysisLayer.Wind => "바람",
            AnalysisLayer.FireIntensity => "화재 강도",
            AnalysisLayer.FuelType => "연료 타입",
            _ => "?",
        };

        /// <summary>격자 상태를 텍스처에 다시 찍는다.</summary>
        public void Refresh()
        {
            if (grid == null || palette == null || texture == null) return;

            // 등고선 간격이 바뀌면 마스크만 다시 굽는다. 메시는 건드리지 않는다.
            if (!Mathf.Approximately(palette.ContourIntervalMeters, bakedContourInterval))
                RebuildContourMask();

            if (AnalysisMode) DrawBlueprintBase();
            else DrawNormalBase();

            if (AnalysisMode && Layer == AnalysisLayer.Wind && simConfig != null)
                DrawWindStreamlines();

            DrawUnitOverlay();

            texture.SetPixels32(buffer);
            texture.Apply(false);
        }

        // 이 텍스처는 albedo로만 쓴다. 명암은 지형 메시 노멀에 걸리는 Unity 조명이 만든다.
        private void DrawNormalBase()
        {
            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    buffer[y * grid.Width + x] = palette.ColorFor(cell);
                }
            }
        }

        /// <summary>
        /// 설계도 뷰. 지형은 형태만 남기고(단색 + 등고선), 그 위에 선택한 데이터 레이어를 얹는다.
        /// 불과 유닛은 배경 쪽으로 눌러서 데이터가 읽히게 한다.
        /// </summary>
        private void DrawBlueprintBase()
        {
            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    Color32 color = LayerFill(cell);

                    if (contourMask != null && contourMask[y * grid.Width + x])
                        color = palette.BlueprintContourColor;
                    if (grid.IsLinearFeature(x, y)) color = palette.BlueprintLinearFeatureColor;

                    // 불은 항상 보이되 채도를 낮춘다.
                    if (cell.state != CellState.Unburnt)
                        color = palette.Fade(palette.ColorFor(cell));

                    buffer[y * grid.Width + x] = color;
                }
            }
        }

        /// <summary>레이어별 바탕색. 바람 레이어는 흐름선을 위에 그리므로 지형만 깐다.</summary>
        private Color32 LayerFill(in Cell cell)
        {
            switch (Layer)
            {
                case AnalysisLayer.FuelType:
                    return palette.DebugColorFor(cell.fuel);

                case AnalysisLayer.FireIntensity:
                    // 실제 Byram 강도(kW/m)를 등급 경계로 정규화해 히트맵에 태운다.
                    if (cell.state != CellState.Igniting && cell.state != CellState.Burning)
                        return palette.BlueprintTerrainColor;
                    if (grid == null || simConfig == null) return palette.BlueprintTerrainColor;

                    float intensity = grid.CurrentIntensity(cell);
                    return palette.IntensityColor(intensity / intensityColorReference);

                default:
                    return palette.BlueprintTerrainColor;
            }
        }

        /// <summary>
        /// 지형 메시와 등고선 마스크를 다시 만든다. 지형이 새로 생겼을 때만 호출할 것.
        /// 매 프레임 돌릴 작업이 아니다 — 정점 4만 개에 노멀 재계산이 들어간다.
        /// </summary>
        public void RebuildTerrain()
        {
            if (grid == null) return;

            RebuildContourMask();

            float cellSize = simConfig != null ? simConfig.CellSizeMeters : 20f;

            var meshFilter = GetComponent<MeshFilter>();
            if (meshFilter == null)
            {
                Debug.LogError("[FireGridRenderer] MeshFilter가 없다. 지형을 만들 수 없다.", this);
                return;
            }

            if (terrainMesh == null)
            {
                terrainMesh = new Mesh { name = "FireTerrainMesh" };
                meshFilter.sharedMesh = terrainMesh;
            }

            TerrainMesh.Rebuild(terrainMesh, grid, cellSize, terrainVerticalExaggeration);
            meshFilter.sharedMesh = terrainMesh;   // 재생성 후 확실히 다시 물린다

            int triangleCount = terrainMesh.triangles.Length / 3;
            if (triangleCount == 0)
                Debug.LogError("[지형] 삼각형이 0개다. 인덱스 버퍼가 만들어지지 않았다 — " +
                               "정점만 있으면 bounds는 정상이어도 화면에는 아무것도 안 나온다.", this);

            float min = float.MaxValue, max = float.MinValue;
            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    float elevation = grid.GetCell(x, y).elevation;
                    if (elevation < min) min = elevation;
                    if (elevation > max) max = elevation;
                }
            }

            Debug.Log($"[지형] 메시 재생성 — 정점 {terrainMesh.vertexCount}, " +
                      $"삼각형 {triangleCount}, 인덱스포맷 {terrainMesh.indexFormat}, " +
                      $"고도 {min:F0}~{max:F0}m (기복 {max - min:F0}m, 표시 과장 " +
                      $"{terrainVerticalExaggeration:F1}배), 셀 {cellSize}m");
        }

        /// <summary>등고선 마스크만 다시 굽는다. 메시 재생성보다 훨씬 싸다.</summary>
        private void RebuildContourMask()
        {
            if (grid == null || palette == null) return;

            bakedContourInterval = palette.ContourIntervalMeters;

            contourMask = new bool[grid.Width * grid.Height];
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                    contourMask[y * grid.Width + x] = IsContour(x, y);
        }

        /// <summary>등고선 간격을 한 단계 옮긴다. 다음 Refresh에서 마스크가 다시 구워진다.</summary>
        public float StepContourInterval(float direction) =>
            palette != null ? palette.StepContourInterval(direction) : 0f;

        /// <summary>고도 밴드가 이웃과 다르면 등고선.</summary>
        private bool IsContour(int x, int y)
        {
            int band = ElevationBand(grid.GetCell(x, y).elevation);
            if (x + 1 < grid.Width && ElevationBand(grid.GetCell(x + 1, y).elevation) != band) return true;
            if (y + 1 < grid.Height && ElevationBand(grid.GetCell(x, y + 1).elevation) != band) return true;
            return false;
        }

        private int ElevationBand(float elevation) =>
            Mathf.FloorToInt(elevation / bakedContourInterval);

        private static float FuelIntensity(in Cell cell) => cell.fuel != null ? cell.fuel.Intensity : 0f;

        private static float BurnProgress(in Cell cell) =>
            cell.fuel != null ? 1f - Mathf.Clamp01(cell.burnTimer / cell.fuel.BurnSeconds) : 0f;

        /// <summary>
        /// 일기예보 풍향도풍 흐름선. 씨앗을 격자로 뿌리고 풍향을 따라 적분하되,
        /// 진행할수록 각도를 조금씩 틀어 끝이 소용돌이처럼 말리게 한다.
        /// 씨앗 위치를 시간에 따라 풍향으로 밀어 흐르는 것처럼 보이게 한다.
        /// </summary>
        private void DrawWindStreamlines()
        {
            Vector2 wind = simConfig.WindDirection;
            float baseAngle = Mathf.Atan2(wind.y, wind.x);
            Color32 color = palette.WindColorForSpeed(simConfig.WindSpeed);

            int spacing = Mathf.Max(4, windSeedSpacingCells);
            float phase = Time.time * windFlowSpeed;

            for (int seedY = 0; seedY < grid.Height; seedY += spacing)
            {
                for (int seedX = 0; seedX < grid.Width; seedX += spacing)
                {
                    // 씨앗마다 위상과 말림 방향을 달리해야 줄이 맞춰 서지 않는다.
                    float hash = Hash01(seedX, seedY);
                    float travel = Mathf.Repeat(phase + hash * spacing, spacing);
                    Vector2 start = new Vector2(seedX, seedY) + wind * travel;
                    float curlSign = hash > 0.5f ? 1f : -1f;

                    DrawStreamline(start, baseAngle, curlSign, color);
                }
            }
        }

        private void DrawStreamline(Vector2 start, float baseAngle, float curlSign, Color32 color)
        {
            Vector2 point = start;
            int steps = Mathf.Max(2, windLineSteps);

            for (int i = 0; i < steps; i++)
            {
                // 말림은 뒤로 갈수록 급해진다(t²). 앞부분은 거의 직선이라 풍향이 읽힌다.
                float t = i / (float)steps;
                float angle = baseAngle + curlSign * windCurlStrength * t * t;
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));

                Vector2 next = point + direction * windStepCells;
                DrawLine(point, next, color);
                point = next;
            }
        }

        /// <summary>목표 후보 수집용 버퍼. 매 프레임 새로 할당하지 않는다.</summary>
        private readonly List<Vector2Int> targetCandidateBuffer = new();

        private void DrawLine(Vector2 from, Vector2 to, Color32 color)
        {
            int steps = Mathf.CeilToInt(Vector2.Distance(from, to)) + 1;
            for (int i = 0; i <= steps; i++)
            {
                Vector2 p = Vector2.Lerp(from, to, i / (float)steps);
                SetPixel(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y), color);
            }
        }

        private static float Hash01(int x, int y)
        {
            int hash = x * 73856093 ^ y * 19349663;
            return Mathf.Abs(hash % 1000) / 1000f;
        }

        /// <summary>유닛을 붙인다. 없으면 격자만 그린다.</summary>
        public void BindUnits(UnitManager unitManager) => units = unitManager;

        /// <summary>살수 조준처럼 선택 여부와 무관하게 위험 구역을 띄워야 할 때.</summary>
        public bool ForceDangerZone { get; set; }

        /// <summary>박스 선택 드래그 중인 사각형(격자 좌표). 없으면 null.</summary>
        public (Vector2 from, Vector2 to)? SelectionBox { get; set; }

        /// <summary>방화선 드래그 미리보기 경로. 없으면 null.</summary>
        public IReadOnlyList<Vector2Int> FirebreakPreview { get; set; }

        /// <summary>미리보기 선의 양 끝이 도로·하천에 걸렸는지. 색으로 알린다.</summary>
        public bool FirebreakPreviewAnchored { get; set; }

        /// <summary>SEAT 지연제 살포 드래그 미리보기. 방화선과 색이 달라야 헷갈리지 않는다.</summary>
        public IReadOnlyList<Vector2Int> RetardantPreview { get; set; }

        /// <summary>N분 뒤 불이 도달할 것으로 보이는 선. 점선으로 그린다.</summary>
        public IReadOnlyList<Vector2Int> PredictedFrontCells { get; set; }

        // ── 오버레이 ────────────────────────────────────────────────
        // 격자를 다 찍은 뒤 그 위에 덮어쓴다. 유닛은 GameObject가 아니라
        // 같은 텍스처의 픽셀이라 드로우콜이 늘지 않는다.
        private void DrawUnitOverlay()
        {
            if (units == null) return;

            // 위험 구역은 유닛을 고른 순간이나 살수를 조준할 때만 보여준다.
            // 항상 켜두면 화면이 붉게 뒤덮여 정보가 못 된다.
            if (units.Selected.Count > 0 || ForceDangerZone) DrawDangerZone();

            foreach (WaterPoint point in units.WaterPoints)
                FillSquare(point.Cell, waterPointMarkerSize, Tint(palette.WaterPointColor));

            if (units.Station != null)
            {
                FillSquare(units.Station.Cell, waterPointMarkerSize + 2, Tint(palette.FireStationColor));
                DrawSquareOutline(units.Station.Cell, waterPointMarkerSize + 4,
                                  Tint(palette.FireTruckColor));
            }

            // 계획된 방화선 경로를 먼저 깔아 유닛이 그 위에 오게 한다.
            foreach (CrewSquad crew in units.Crews)
            {
                for (int i = crew.PlanIndex; i < crew.PlannedCells.Count; i++)
                    SetCell(crew.PlannedCells[i], palette.FirebreakPlanColor);
            }

            foreach (Bulldozer dozer in units.Dozers)
            {
                for (int i = dozer.PlanIndex; i < dozer.PlannedCells.Count; i++)
                    SetCell(dozer.PlannedCells[i], palette.FirebreakPlanColor);
            }

            // SEAT가 아직 안 뿌린 구간. 어디까지 그을 수 있는지가 곧 적재량이라
            // 남은 계획이 보여야 판단이 선다.
            foreach (Aircraft craft in units.Aircraft)
            {
                for (int i = craft.PlanIndex; i < craft.PlannedLine.Count; i++)
                    SetCell(craft.PlannedLine[i], palette.Fade(palette.RetardantColor));
            }

            // 예상 도달선을 먼저 깔아 미리보기가 그 위에 오게 한다.
            if (PredictedFrontCells != null)
            {
                // 점선으로 그린다. 실선으로 그리면 방화선과 헷갈린다.
                // 바람 색(강풍)은 거의 검정이라 지형 위에서 안 읽혀 명령 표식 색을 쓴다.
                for (int i = 0; i < PredictedFrontCells.Count; i++)
                {
                    if (i % 3 == 2) continue;   // 두 칸 찍고 한 칸 비운다
                    SetCell(PredictedFrontCells[i], palette.OrderMarkerColor);
                }
            }

            if (RetardantPreview != null)
            {
                foreach (Vector2Int cell in RetardantPreview)
                    SetCell(cell, palette.RetardantColor);
            }

            if (FirebreakPreview != null)
            {
                // 앵커가 걸리면 계획 색, 아니면 위험 구역 색으로 경고한다.
                // 금지가 아니라 경고이므로 그릴 수는 있다.
                Color32 previewColor = FirebreakPreviewAnchored
                    ? palette.FirebreakPlanColor
                    : palette.DangerZoneColor;

                foreach (Vector2Int cell in FirebreakPreview)
                    SetCell(cell, previewColor);
            }

            // 소방차마다 남은 이동 경로
            foreach (FireTruck truck in units.Trucks)
            {
                for (int i = truck.PathIndex; i < truck.Path.Count; i++)
                    SetCell(truck.Path[i], palette.MovePathColor);
            }

            // 선택된 소방차에서 목표 셀까지 선을 긋는다. 어디를 무는지 한눈에 보인다.
            // 후보 전체를 칠하는 것은 화선을 통째로 덮어 지저분하므로 기본은 끈다.
            foreach (FireTruck truck in units.Trucks)
            {
                if (truck.Lost || !units.IsSelected(truck) || simConfig == null || grid == null)
                    continue;

                if (showTargetCandidates)
                {
                    grid.CollectTargetCandidates(
                        truck.Position,
                        simConfig.SprayRangeCells * simConfig.ChaseRangeMultiplier,
                        truck.CommandAnchor, simConfig.RedeployRangeCells,
                        targetCandidateBuffer);

                    Color32 faded = palette.Fade(palette.OrderMarkerColor);
                    foreach (Vector2Int cell in targetCandidateBuffer) SetCell(cell, faded);
                }

                if (truck.HasOrderTarget)
                    DrawLine(truck.Position,
                             new Vector2(truck.OrderTarget.x + 0.5f, truck.OrderTarget.y + 0.5f),
                             palette.OrderMarkerColor);
            }

            foreach (Unit unit in units.Units)
            {
                if (unit.HasOrderTarget)
                    DrawSquareOutline(unit.OrderTarget, 3, palette.OrderMarkerColor);

                // 선택된 유닛의 작업 범위. 사거리 안에 들어왔는지 눈으로 봐야 판단이 된다.
                if (units.IsSelected(unit) && simConfig != null)
                {
                    float radius = unit switch
                    {
                        FireTruck => simConfig.SprayRangeCells,
                        Aircraft => simConfig.AerialDropRadiusCells,
                        _ => simConfig.CrewWorkRadiusCells,
                    };
                    DrawCircleOutline(unit.Position, radius, palette.RangeRingColor);
                }

                // 탑승한 대원은 소방차와 겹치므로 따로 그리지 않는다.
                if (unit is CrewSquad { IsAboard: true }) continue;

                // 불도저는 방화선 색으로 그린다. 하는 일이 방화선이라 그 편이 읽기 쉽고,
                // 팔레트에 항목을 새로 추가하지 않아도 된다.
                Color32 color = unit switch
                {
                    FireTruck => palette.FireTruckColor,
                    Bulldozer => palette.FirebreakPlanColor,
                    Aircraft => palette.AircraftColor,
                    _ => palette.CrewSquadColor,
                };
                FillSquare(unit.CurrentCell, unitMarkerSize, Tint(color));

                if (units.IsSelected(unit))
                    DrawSquareOutline(unit.CurrentCell, unitMarkerSize + 4, palette.SelectionColor);

                // 급수 중인 헬기는 탱크가 차오르는 게 보여야 한다. 왕복이 헬기의
                // 유일한 제약이라 "언제 다시 뜨나"가 화면에서 읽혀야 한다.
                if (unit is Aircraft { Activity: AircraftActivity.Scooping } scooping)
                    DrawLoadGauge(scooping);
            }

            if (SelectionBox.HasValue) DrawBoxOutline(SelectionBox.Value.from, SelectionBox.Value.to);
        }

        /// <summary>
        /// 유닛 표식 위에 얹는 적재량 게이지. 새 스프라이트도 이펙트도 쓰지 않고
        /// 다른 유닛 표기와 똑같이 셀 픽셀로 찍는다 — 렌더를 갈아끼울 때 남지 않는다.
        /// 선택 테두리(표식+4)보다 한 칸 위에 둬서 테두리를 끊지 않는다.
        /// </summary>
        private void DrawLoadGauge(Aircraft craft)
        {
            // 선택 테두리와 같은 폭이라 나란히 읽힌다. 칸이 곧 눈금이므로
            // 좁게 잡으면 차오르는 속도를 눈으로 판단할 수 없다.
            int width = unitMarkerSize + 4;
            int left = craft.CurrentCell.x - width / 2;
            int bottom = craft.CurrentCell.y + width / 2 + 1;
            int filled = Mathf.RoundToInt(craft.LoadFraction * width);

            // 빈 칸도 찍는다. 게이지의 전체 길이가 보여야 채워진 정도가 읽힌다.
            Color32 full = Tint(palette.WaterPointColor);
            Color32 empty = palette.Fade(palette.WaterPointColor);

            for (int row = 0; row < 2; row++)
                for (int i = 0; i < width; i++)
                    SetPixel(left + i, bottom + row, i < filled ? full : empty);
        }

        private void DrawBoxOutline(Vector2 from, Vector2 to)
        {
            int minX = Mathf.FloorToInt(Mathf.Min(from.x, to.x));
            int maxX = Mathf.FloorToInt(Mathf.Max(from.x, to.x));
            int minY = Mathf.FloorToInt(Mathf.Min(from.y, to.y));
            int maxY = Mathf.FloorToInt(Mathf.Max(from.y, to.y));

            for (int x = minX; x <= maxX; x++)
            {
                SetPixel(x, minY, palette.SelectionColor);
                SetPixel(x, maxY, palette.SelectionColor);
            }
            for (int y = minY; y <= maxY; y++)
            {
                SetPixel(minX, y, palette.SelectionColor);
                SetPixel(maxX, y, palette.SelectionColor);
            }
        }

        /// <summary>
        /// 주변 화재로부터의 위험 구역을 붉게 덮는다.
        /// "여기 세워도 되나"를 유닛을 옮기기 전에 판단할 수 있어야 한다.
        /// </summary>
        private void DrawDangerZone()
        {
            if (dangerMask == null || dangerMask.Length != buffer.Length)
                dangerMask = new bool[buffer.Length];

            grid.FillDangerMask(dangerMask);

            Color32 zone = palette.DangerZoneColor;
            float opacity = palette.DangerZoneOpacity;

            for (int i = 0; i < dangerMask.Length; i++)
                if (dangerMask[i]) buffer[i] = Color32.Lerp(buffer[i], zone, opacity);
        }

        /// <summary>격자 좌표계의 원 테두리. 매개변수 방식이라 반지름이 커도 비용이 일정하다.</summary>
        private void DrawCircleOutline(Vector2 center, float radius, Color32 color)
        {
            if (radius <= 0f) return;

            int steps = Mathf.Max(32, Mathf.CeilToInt(radius * 12f));
            for (int i = 0; i < steps; i++)
            {
                float angle = i / (float)steps * Mathf.PI * 2f;
                SetPixel(Mathf.FloorToInt(center.x + Mathf.Cos(angle) * radius),
                         Mathf.FloorToInt(center.y + Mathf.Sin(angle) * radius),
                         color);
            }
        }

        private void FillSquare(Vector2Int center, int size, Color32 color)
        {
            int half = size / 2;
            for (int oy = -half; oy <= half; oy++)
                for (int ox = -half; ox <= half; ox++)
                    SetPixel(center.x + ox, center.y + oy, color);
        }

        private void DrawSquareOutline(Vector2Int center, int size, Color32 color)
        {
            int half = size / 2;
            for (int offset = -half; offset <= half; offset++)
            {
                SetPixel(center.x + offset, center.y - half, color);
                SetPixel(center.x + offset, center.y + half, color);
                SetPixel(center.x - half, center.y + offset, color);
                SetPixel(center.x + half, center.y + offset, color);
            }
        }

        /// <summary>분석 모드면 색을 배경 쪽으로 눌러 데이터 레이어가 우선 읽히게 한다.</summary>
        private Color32 Tint(Color32 color) => AnalysisMode ? palette.Fade(color) : color;

        private void SetCell(Vector2Int cell, Color32 color) => SetPixel(cell.x, cell.y, color);

        private void SetPixel(int x, int y, Color32 color)
        {
            if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) return;
            buffer[y * grid.Width + x] = color;
        }

        /// <summary>월드 좌표 → 셀 좌표. Quad 로컬 메시는 -0.5~0.5 범위다.</summary>
        public bool TryWorldToCell(Vector3 world, out int x, out int y)
        {
            x = y = -1;
            if (!TryWorldToGridPoint(world, out Vector2 point)) return false;

            x = Mathf.FloorToInt(point.x);
            y = Mathf.FloorToInt(point.y);
            return grid.InBounds(x, y);
        }

        /// <summary>
        /// 월드 좌표 → 소수 격자 좌표. 지형 메시는 원점 기준 월드 정렬이라 나눗셈 하나면 된다.
        /// 탑다운 직교 카메라는 광선이 전부 수직이라 고도와 무관하게 XZ가 그대로 맞는다.
        /// </summary>
        public bool TryWorldToGridPoint(Vector3 world, out Vector2 point)
        {
            point = Vector2.zero;
            if (grid == null) return false;

            float cellSize = simConfig != null ? simConfig.CellSizeMeters : 20f;
            Vector3 local = transform.InverseTransformPoint(world);
            point = new Vector2(local.x / cellSize, local.z / cellSize);

            return point.x >= 0f && point.y >= 0f && point.x < grid.Width && point.y < grid.Height;
        }

        /// <summary>화면에 안 나올 때 원인을 좁히기 위한 렌더 상태 덤프.</summary>
        public string DescribeRenderState()
        {
            var meshRenderer = GetComponent<MeshRenderer>();
            var meshFilter = GetComponent<MeshFilter>();
            var sb = new StringBuilder();

            sb.AppendLine($"[진단] MeshRenderer.enabled={meshRenderer.enabled} " +
                          $"mesh={(meshFilter != null && meshFilter.sharedMesh != null ? meshFilter.sharedMesh.name : "없음")}");

            if (instancedMaterial == null)
            {
                sb.AppendLine("[진단] 머티리얼 인스턴스가 없다 — Bind()가 호출되지 않았다.");
                return sb.ToString();
            }

            Texture baseMap = instancedMaterial.HasProperty(BaseMapId)
                ? instancedMaterial.GetTexture(BaseMapId) : null;

            // _Cull: 0=Off, 1=Front, 2=Back(기본). Back이면 뒷면에서 볼 때 통째로 사라진다.
            string cull = instancedMaterial.HasProperty("_Cull")
                ? instancedMaterial.GetFloat("_Cull") switch
                  { 0f => "Off", 1f => "Front", 2f => "Back", var v => v.ToString() }
                : "프로퍼티 없음";

            sb.AppendLine($"[진단] 셰이더='{instancedMaterial.shader.name}' " +
                          $"(_BaseMap 있음={instancedMaterial.HasProperty(BaseMapId)}) 컬링={cull}");
            sb.AppendLine($"[진단] _BaseMap={(baseMap != null ? baseMap.name : "null")} " +
                          $"mainTexture={(instancedMaterial.mainTexture != null ? instancedMaterial.mainTexture.name : "null")} " +
                          $"텍스처={(texture != null ? $"{texture.width}x{texture.height} filter={texture.filterMode} wrap={texture.wrapMode}" : "없음")}");

            if (buffer != null && buffer.Length > 0)
            {
                Color32 center = buffer[buffer.Length / 2];
                sb.Append($"[진단] 텍스처 중앙 픽셀 rgba=({center.r},{center.g},{center.b},{center.a}) " +
                          "— 전부 0이면 Refresh()가 안 돌았거나 팔레트가 검정이다.");
            }

            return sb.ToString();
        }

#if UNITY_EDITOR
        /// <summary>씬 생성 전용. SerializedProperty를 거치지 않고 필드에 직접 대입한다.</summary>
        public void EditorWire(FirePalette firePalette) => palette = firePalette;

        /// <summary>씬 생성 후 검증용.</summary>
        public bool HasPalette => palette != null;
#endif

        private void OnDestroy()
        {
            if (texture != null) Destroy(texture);
            if (instancedMaterial != null) Destroy(instancedMaterial);
        }
    }
}
