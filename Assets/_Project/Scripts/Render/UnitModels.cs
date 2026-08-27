using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Render
{
    /// <summary>
    /// 유닛 몸통을 3D 메시로 그린다. 지금은 헬기 두 기종만이고 나머지는 판이다.
    ///
    /// 유닛은 수십 개뿐이라 나무처럼 인스턴싱·청크 캐시가 필요 없다.
    /// 기당 드로우 몇 번이면 끝난다.
    ///
    /// 경로·위험 구역·선택 테두리는 지면 표시가 맞아 텍스처에 그대로 둔다.
    /// 여기서 바꾸는 것은 몸통뿐이다.
    /// </summary>
    public class UnitModels
    {
        /// <summary>
        /// 실제 크기를 이 배로 부풀려 그린다.
        ///
        /// 중형 헬기 로터 지름이 실제로 16m인데 셀이 20m라 그대로 그리면 한 칸도
        /// 안 된다. 판으로 그리던 시절의 표식이 3셀(60m)이었던 것도 같은 이유다 —
        /// 유닛은 실물 크기가 아니라 "집어서 명령할 수 있는 크기"여야 한다.
        /// 2.5배로 잡았다가 1.5배로 내렸다. 최대 확대를 6셀(120m)까지 넓히고 나니
        /// 2.5배에서 중형 동체가 62m — 화면 세로의 절반을 차지했다.
        /// 1.5배면 중형이 로터 지름 24m(1.2셀)·동체 37m, 경헬기가 16.5m·26m다.
        /// </summary>
        private const float DisplayScale = 1.5f;

        /// <summary>비행 중 지표 위 높이(m). 지형 과장과 무관하게 그대로 더한다.</summary>
        private const float CruiseAltitude = 45f;

        /// <summary>급수 중 수면 위 높이(m). 호버링이라 낮게 뜬다.</summary>
        private const float HoverAltitude = 8f;

        /// <summary>로터가 서고 도는 데 걸리는 시간(초). 툭 끊기지 않을 만큼만.</summary>
        private const float SpinRate = 1.5f;

        /// <summary>기종 하나의 메시 한 벌.</summary>
        private class Model
        {
            public Mesh body;
            public Mesh blades;
            public Mesh disc;

            /// <summary>
            /// 동체 바닥이 원점보다 얼마나 아래인지(m). 착륙했을 때 이만큼 띄워야
            /// 땅에 묻히지 않는다. 메시 경계에서 바로 읽으므로 치수를 바꿔도 따라온다.
            /// </summary>
            public float groundClearance;
        }

        /// <summary>기체 하나의 그리기 전용 상태. 시뮬은 이런 것을 모른다.</summary>
        private class Visual
        {
            /// <summary>0이면 멈춘 날개, 1이면 도는 원반.</summary>
            public float spin;

            /// <summary>기수 방향(도). 목표를 향해 매 프레임 조금씩 돌아간다.</summary>
            public float heading;

            /// <summary>
            /// 향하려는 기수(도). 자리가 바뀔 때만 갱신한다.
            ///
            /// 예전에는 목표와 회전을 한 덩어리로 묶어 <b>자리가 바뀐 프레임에만</b>
            /// 돌렸다. 유닛은 0.1초 틱마다만 움직이므로 60fps에서 6프레임에 한 번,
            /// 그때 3도씩 = 초당 30도밖에 못 돌았다. 90도 코너를 도는 데 3초가
            /// 걸려 차가 늘 진행 방향에서 수십 도 옆을 보고 달렸다.
            /// </summary>
            public float headingTarget;

            /// <summary>
            /// 실제로 움직인 방향(단위 벡터). <b>차선 오프셋은 이것을 쓴다.</b>
            ///
            /// 완만하게 돌아가는 heading을 쓰면 코너에서 차선이 엉뚱한 쪽으로
            /// 밀린다. 경로선(OverlayLines.ApplyLane)은 경로에서 방향을 내므로
            /// heading을 쓰면 차와 선이 서로 다른 차선에 놓인다.
            /// </summary>
            public Vector2 facing = Vector2.up;

            /// <summary>직전에 그린 행렬. 진단이 "화면에 실제로 어떻게 놓였나"를 읽는다.</summary>
            public Matrix4x4 lastDraw = Matrix4x4.identity;

            /// <summary>직전에 그린 자리(격자). 시뮬 좌표와 얼마나 어긋났는지 본다.</summary>
            public Vector2 lastDrawnCell;

            public Vector2 lastPosition;
            public bool seen;

            /// <summary>겹침을 피해 그려질 때 밀려난 양(셀). 그리기 전용이다.</summary>
            public Vector2 nudge;
        }

        private readonly Dictionary<AircraftKind, Model> models = new();
        private readonly Dictionary<Unit, Visual> visuals = new();

        /// <summary>지상 유닛 한 종류의 메시와 재질.</summary>
        private class GroundModel
        {
            public Mesh mesh;
            public Material material;
            public float groundClearance;
        }

        private GroundModel truckModel;
        private GroundModel dozerModel;
        private GroundModel crewModel;

        private Material bodyMaterial;
        private Material rotorMaterial;
        private Material discMaterial;
        private Material truckMaterial;
        private Material dozerMaterial;
        private Material crewMaterial;

        private FirePalette palette;

        public bool Ready => bodyMaterial != null;

        public void Bind(FirePalette firePalette)
        {
            palette = firePalette;
            if (palette == null) return;

            EnsureMaterials();
            EnsureModels();
        }

        /// <summary>
        /// 그 기체가 지금 어떤 로터 표현으로 그려지는지. 진단이 읽는다.
        /// 그리는 쪽과 같은 값을 봐야 하므로 여기서 낸다.
        /// </summary>
        public string DescribeRotor(Aircraft craft)
        {
            if (!visuals.TryGetValue(craft, out Visual visual)) return "상태없음";

            string shown = visual.spin >= 0.999f ? "원반만"
                : visual.spin <= 0.001f ? "날개만"
                : "날개+원반";

            return $"{craft.Activity,-9} spin {visual.spin:F2} → {shown}";
        }

        /// <summary>진단이 메시를 훑어볼 수 있게.</summary>
        public IEnumerable<(string name, Mesh mesh)> DebugMeshes()
        {
            EnsureGroundModels();

            yield return ("소방차", truckModel?.mesh);
            yield return ("불도저", dozerModel?.mesh);
            yield return ("대원분대", crewModel?.mesh);

            foreach (KeyValuePair<AircraftKind, Model> pair in models)
            {
                string label = pair.Key == AircraftKind.LightHeli ? "경헬기" : "중형헬기";

                yield return ($"{label} 동체", pair.Value.body);
                yield return ($"{label} 날개", pair.Value.blades);
                yield return ($"{label} 원반", pair.Value.disc);
            }
        }

        /// <summary>
        /// 기종·상태별로 어디에 얼마나 뜨는지. 배치 계산이 여기 한 곳에만 있으므로
        /// 진단도 같은 값을 읽는다 — 진단이 따로 계산하면 그건 다른 것을 재는 것이다.
        /// </summary>
        public string DescribePlacement(float cellSize, float minZoomCells)
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine("기종      상태        고도(m)  띄움(m)  동체바닥-지표(m)  로터지름");

            foreach (KeyValuePair<AircraftKind, Model> pair in models)
            {
                string label = pair.Key == AircraftKind.LightHeli ? "경헬기  " : "중형헬기";
                Model model = pair.Value;

                float lift = model.groundClearance * DisplayScale;
                float rotor = model.disc.bounds.size.x * DisplayScale;

                foreach (AircraftActivity activity in new[]
                         { AircraftActivity.Idle, AircraftActivity.Scooping,
                           AircraftActivity.Outbound })
                {
                    float altitude = activity switch
                    {
                        AircraftActivity.Idle => 0f,
                        AircraftActivity.Scooping => HoverAltitude,
                        _ => CruiseAltitude,
                    };

                    // 동체 바닥이 지표에서 얼마나 떨어지는지. 0이면 딱 닿고,
                    // 음수면 묻힌 것이다.
                    float bottom = altitude + lift + model.body.bounds.min.y * DisplayScale;

                    text.AppendLine(string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        "{0}  {1,-10} {2,7:F1} {3,8:F1} {4,17:F2} {5,9:F1}m",
                        label, activity, altitude, lift, bottom, rotor));
                }
            }

            // 지상 유닛. 경사면에서도 그 셀의 지표를 그대로 쓰므로 값이 같다.
            EnsureGroundModels();

            text.AppendLine();
            text.AppendLine("지상유닛   띄움(m)  바닥-지표(m)   길이(m)  폭(m)");

            foreach ((string label, GroundModel ground) in new[]
                     { ("소방차", truckModel), ("불도저", dozerModel), ("대원분대", crewModel) })
            {
                float lift = ground.groundClearance * DisplayScale;
                float bottom = lift + ground.mesh.bounds.min.y * DisplayScale;

                text.AppendLine(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "{0,-10} {1,7:F2} {2,13:F2} {3,9:F1} {4,7:F1}",
                    label, lift, bottom,
                    ground.mesh.bounds.size.z * DisplayScale,
                    ground.mesh.bounds.size.x * DisplayScale));
            }

            // 최대 확대에서 화면에 얼마나 크게 보이는지(1080p).
            float span = minZoomCells * cellSize;
            text.AppendLine();
            text.AppendLine($"최대 확대 화면 세로 {minZoomCells:F0}셀 = {span:F0}m (1080p 기준)");

            foreach (KeyValuePair<AircraftKind, Model> pair in models)
            {
                string label = pair.Key == AircraftKind.LightHeli ? "경헬기" : "중형헬기";
                float rotor = pair.Value.disc.bounds.size.x * DisplayScale;
                float length = pair.Value.body.bounds.size.z * DisplayScale;

                text.AppendLine($"  {label,-8} 로터 지름 {rotor,5:F1}m = {rotor / span * 1080f,4:F0}px · " +
                                $"동체 길이 {length,5:F1}m = {length / span * 1080f,4:F0}px");
            }

            // 일반 줌에서도 갈리는지가 실제 관건이다.
            float normal = 48f * cellSize;

            text.AppendLine();
            text.AppendLine($"지상유닛 크기 — 최대확대 {span:F0}m · 일반줌 {normal:F0}m 기준");

            foreach ((string label, GroundModel ground) in new[]
                     { ("소방차", truckModel), ("불도저", dozerModel), ("대원분대", crewModel) })
            {
                float len = ground.mesh.bounds.size.z * DisplayScale;
                float wide = ground.mesh.bounds.size.x * DisplayScale;

                text.AppendLine($"  {label,-8} 길이 {len,5:F1}m " +
                                $"최대확대 {len / span * 1080f,4:F0}px · 일반줌 {len / normal * 1080f,4:F0}px " +
                                $"| 폭 {wide,4:F1}m 일반줌 {wide / normal * 1080f,4:F0}px");
            }

            return text.ToString();
        }

        private void EnsureModels()
        {
            if (models.Count > 0) return;

            // 실제 제원에서 출발한다. 경헬기는 900L, 중형은 3,000L짜리다.
            //
            // 실루엣으로 갈리게 만든다 — 크기만 다르면 확대를 안 하면 못 가른다.
            //   경헬기  날개 2매 · 짧고 가는 동체 · 짧은 꼬리
            //   중형    날개 4매 · 길고 굵은 동체 · 긴 꼬리
            // 날 수가 가장 잘 읽히는 단서다. 위에서 보면 로터가 제일 크게 보인다.
            // 크기·날 수로만 갈랐더니 일반 줌(30px 대 42px)에서 구분이 안 됐다.
            // 날 수는 그 크기에서 셀 수가 없다. 그래서 <b>윤곽의 축</b>을 바꿨다.
            //
            //   경헬기  단발 + 긴 꼬리   위에서 보면 원 하나에 가는 꼬리 — 잠자리꼴
            //   중형    세로 배치 쌍발   원 두 개가 앞뒤로 — 꼬리가 아예 없다
            //
            // 원 한 개냐 두 개냐는 30px에서도 갈린다. 실제로도 대형 수송 헬기는
            // 탠덤 로터를 쓴다(치누크 계열이 소방에 투입된다). 3,000L을 드는
            // 기체라는 것과도 맞는다.
            models[AircraftKind.LightHeli] = Make(
                UnitMeshes.BuildHelicopterBody(9f, 2.2f, 2.4f, 6f),
                UnitMeshes.BuildRotorBlades(2, 5.5f, 0.35f),
                UnitMeshes.BuildRotorDisc(20, 5.5f));

            var tandem = new[]
            {
                new Vector3(0f, 0f, 5.5f),
                new Vector3(0f, 0.9f, -5.5f),
            };

            models[AircraftKind.MediumHeli] = Make(
                UnitMeshes.BuildTandemBody(15f, 3.6f, 3.4f),
                UnitMeshes.BuildRotorBlades(3, 6.5f, 0.5f, tandem),
                UnitMeshes.BuildRotorDisc(22, 6.5f, tandem));
        }

        private void EnsureGroundModels()
        {
            if (truckModel != null) return;

            // 실제 크기로 만든다. 셀이 20m이므로 소방차 8.5m는 셀의 0.43배다.
            // 헬기와 같은 표시 배율(1.5)을 그대로 쓴다 — 지상 유닛만 배율이
            // 다르면 나란히 있을 때 크기 관계가 어긋난다.
            truckModel = MakeGround(
                UnitMeshes.BuildFireTruck(8.5f, 2.5f, 2.6f), truckMaterial);

            dozerModel = MakeGround(
                UnitMeshes.BuildBulldozer(4.5f, 2.8f, 2.4f, 4.4f), dozerMaterial);

            // 대원은 차량이 아니다. 사람 1.7m 다섯이 3m 안에 모여 선다.
            crewModel = MakeGround(
                UnitMeshes.BuildCrewSquad(3f, 0.55f, 1.7f), crewMaterial);
        }

        private static GroundModel MakeGround(Mesh mesh, Material material) =>
            new()
            {
                mesh = mesh,
                material = material,
                groundClearance = -mesh.bounds.min.y,
            };

        /// <summary>
        /// 지상 유닛 몸통을 그린다.
        ///
        /// 탑승 중인 대원은 그리지 않는다 — 소방차 안에 있는데 몸통이 같이
        /// 움직이면 두 유닛이 겹쳐 보인다.
        /// </summary>
        public void DrawGroundUnits(IReadOnlyList<Unit> units, Camera camera,
                                    Transform terrain, SimConfig config, FireGrid grid,
                                    float deltaTime,
                                    System.Func<float, float, float> surfaceHeight,
                                    System.Func<Unit, bool> isSelected = null)
        {
            if (!Ready || camera == null || units == null) return;

            EnsureGroundModels();

            float cellSize = config.CellSizeMeters;

            foreach (Unit unit in units)
            {
                if (unit.Lost) continue;

                GroundModel model = unit switch
                {
                    FireTruck => truckModel,
                    Bulldozer => dozerModel,
                    CrewSquad { IsAboard: false } => crewModel,
                    _ => null,
                };

                if (model == null) continue;

                Visual visual = VisualFor(unit, deltaTime);

                // 좌측통행. 도로 위를 달리는 차량만 진행 방향 왼쪽으로 민다.
                //
                // 그리는 자리만 옮긴다 — 시뮬 좌표(unit.Position)는 어디에 물을
                // 뿌리느냐를 정하므로 흔들면 판 결과가 바뀐다. 경로선도 같은
                // RoadLanes를 쓰므로 차와 선이 같은 차선에 놓인다.
                //
                // 대원은 차량이 아니라 도보라 차선을 주지 않는다.
                Vector2 drawn = unit.Position;

                if (unit is FireTruck or Bulldozer)
                    drawn += RoadLanes.Offset(grid, config, unit.Position, visual.facing);

                // 지표에 앉힌다. 원점이 몸통 한가운데라 바닥만큼 띄워야
                // 절반이 묻히지 않는다. 경사면에서도 그 셀의 지표를 그대로 쓴다.
                float groundY = surfaceHeight(drawn.x, drawn.y);
                float lift = model.groundClearance * DisplayScale;

                var local = new Vector3(drawn.x * cellSize,
                                        groundY + lift,
                                        drawn.y * cellSize);

                Vector3 world = terrain != null ? terrain.TransformPoint(local) : local;

                var matrix = Matrix4x4.TRS(world, Quaternion.Euler(0f, visual.heading, 0f),
                                           Vector3.one * DisplayScale);

                visual.lastDraw = matrix;
                visual.lastDrawnCell = drawn;

                Draw(model.mesh, Lit(model.material, isSelected, unit), matrix, camera);
            }

            // 이번 프레임에 못 본 유닛의 상태는 버린다. 소실된 유닛이 사전에
            // 계속 쌓이지 않게 한다. 항공·지상을 다 그린 뒤에 한 번만 부른다.
            Prune();
        }

        private static Model Make(Mesh body, Mesh blades, Mesh disc)
        {
            return new Model
            {
                body = body,
                blades = blades,
                disc = disc,
                groundClearance = -body.bounds.min.y,
            };
        }

        private void EnsureMaterials()
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            if (lit == null)
            {
                Debug.LogError("[UnitModels] URP/Lit 셰이더를 찾지 못했다.");
                return;
            }

            bodyMaterial = Opaque(lit, "UnitBody", palette.AircraftColor);
            truckMaterial = Opaque(lit, "UnitTruck", palette.FireTruckColor);
            dozerMaterial = Opaque(lit, "UnitDozer", palette.BulldozerColor);
            crewMaterial = Opaque(lit, "UnitCrew", palette.CrewSquadColor);
            rotorMaterial = Opaque(lit, "UnitRotor", palette.AircraftRotorColor);
            discMaterial = Transparent(lit, "UnitRotorDisc", palette.AircraftRotorDiscColor);
        }

        /// <summary>
        /// 선택된 유닛이면 빛나는 재질로 바꿔 준다.
        ///
        /// 발광 색은 <b>그 유닛 자신의 색</b>이다. 흰색으로 빛내면 빨강·노랑·주황이
        /// 전부 하얗게 떠서 "골랐는데 어느 유닛인지 모르는" 상태가 된다.
        /// 자기 색을 밝히면 정체는 유지되면서 밝기만 오른다.
        /// </summary>
        private Material Lit(Material baseMaterial, System.Func<Unit, bool> isSelected, Unit unit)
        {
            if (baseMaterial == null || isSelected == null || !isSelected(unit))
                return baseMaterial;

            if (glowing.TryGetValue(baseMaterial, out Material lit)) return lit;

            lit = new Material(baseMaterial) { name = baseMaterial.name + "_Selected" };

            Color own = baseMaterial.GetColor("_BaseColor");

            lit.EnableKeyword("_EMISSION");
            lit.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            lit.SetColor("_EmissionColor", own * SelectionGlow);

            glowing[baseMaterial] = lit;
            return lit;
        }

        /// <summary>발광 세기. 자기 색을 이 배로 얹는다.</summary>
        private const float SelectionGlow = 1.6f;

        private readonly Dictionary<Material, Material> glowing = new();

        private static Material Opaque(Shader shader, string name, Color color)
        {
            var material = new Material(shader) { name = name };
            material.SetColor("_BaseColor", color);

            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.25f);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);

            return material;
        }

        /// <summary>
        /// 반투명 재질. URP는 표면 종류를 바꿀 때 블렌드 설정과 키워드를 같이
        /// 손봐야 한다 — _Surface만 바꾸면 인스펙터만 바뀌고 그리기는 그대로다.
        /// </summary>
        private static Material Transparent(Shader shader, string name, Color color)
        {
            var material = new Material(shader) { name = name };

            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetFloat("_Cull", (float)CullMode.Off);

            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHATEST_ON");
            material.renderQueue = (int)RenderQueue.Transparent;

            material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0f);

            return material;
        }

        /// <summary>
        /// 기체를 전부 그린다.
        /// </summary>
        /// <param name="surfaceHeight">격자 좌표를 받아 지표 높이를 돌려주는 함수.</param>
        public void DrawAircraft(IReadOnlyList<Aircraft> aircraft, Camera camera,
                                 Transform terrain, SimConfig config, float deltaTime,
                                 System.Func<float, float, float> surfaceHeight,
                                 System.Func<Unit, bool> isSelected = null)
        {
            if (!Ready || camera == null || aircraft == null) return;

            float cellSize = config.CellSizeMeters;

            foreach (Aircraft craft in aircraft)
            {
                if (craft.Lost) continue;
                if (!models.TryGetValue(craft.Kind, out Model model)) continue;   // 고정익은 아직 판

                Visual visual = VisualFor(craft, deltaTime);

                // 기본은 도는 상태다. 헬기는 착륙장에서만 내려앉으므로 그 밖에서는
                // 늘 로터가 돌고 있다. 예전에는 Idle이면 멈춘 날개를 그렸는데,
                // Idle은 "명령 없이 떠 있음"까지 포함해서 반대로 나왔다.
                //
                // 보이는 것의 애니메이션이라 게임 배속과 무관해야 한다.
                // Time.deltaTime을 쓰면 일시정지에서 로터가 얼어붙는다.
                float spinTarget = ParkedAtPad(craft) ? 0f : 1f;
                visual.spin = Mathf.MoveTowards(visual.spin, spinTarget, deltaTime * SpinRate);

                float altitude = craft.Activity switch
                {
                    AircraftActivity.Idle => 0f,
                    AircraftActivity.Scooping => HoverAltitude,
                    _ => CruiseAltitude,
                };

                // 기체끼리 겹쳐 보이지 않게 그리는 자리만 살짝 민다.
                //
                // 시뮬 좌표는 건드리지 않는다 — 헬기가 어디 있느냐는 물을 어디
                // 붓느냐를 정하므로 그걸 흔들면 판 결과가 바뀐다. 겹쳐 보이는 것은
                // 화면 문제라 화면에서 푼다. 미는 양은 1.5셀로 묶어 클릭 지점과
                // 크게 어긋나지 않게 했다.
                Vector2 drawPosition = craft.Position +
                    Separation(craft, aircraft, config.UnitSpacingCells, deltaTime, visual);

                float groundY = surfaceHeight(drawPosition.x, drawPosition.y);

                // 착륙했을 때 동체 바닥이 지표에 닿게 띄운다. 안 띄우면 원점이
                // 동체 한가운데라 절반이 땅에 묻힌다.
                float lift = model.groundClearance * DisplayScale;

                var local = new Vector3(drawPosition.x * cellSize,
                                        groundY + altitude + lift,
                                        drawPosition.y * cellSize);

                Vector3 world = terrain != null ? terrain.TransformPoint(local) : local;
                Quaternion rotation = Quaternion.Euler(0f, visual.heading, 0f);
                Vector3 scale = Vector3.one * DisplayScale;

                Matrix4x4 matrix = Matrix4x4.TRS(world, rotation, scale);

                Draw(model.body, Lit(bodyMaterial, isSelected, craft), matrix, camera);

                // 로터는 동체 위에 얹는다.
                Matrix4x4 rotorMatrix = matrix * Matrix4x4.Translate(
                    new Vector3(0f, RotorHeight(craft.Kind), 0f));

                // 멈춘 날개와 도는 원반을 서로 반대로 흐리며 바꾼다.
                // 한쪽을 딱 끄고 다른 쪽을 딱 켜면 툭 끊긴다.
                // 날개는 불투명 재질이라 알파를 줘도 안 먹는다. 처음에 알파로
                // 흐리려다 "전환 내내 날개가 그대로 서 있는" 그림이 나왔다.
                // 대신 크기를 접는다 — 불투명이어도 확실히 사라진다.
                if (visual.spin < 0.995f)
                {
                    float fold = 1f - visual.spin;
                    Draw(model.blades, rotorMaterial,
                         rotorMatrix * Matrix4x4.Scale(new Vector3(fold, 1f, fold)), camera);
                }

                if (visual.spin > 0.005f)
                    Draw(model.disc, discMaterial, rotorMatrix, camera, visual.spin);
            }

            // 정리는 지상까지 다 그린 뒤에 한다. 여기서 하면 아직 안 그린
            // 지상 유닛이 "이번 프레임에 못 본 것"으로 잘려 나간다.
        }

        /// <summary>
        /// 가까이 붙은 기체끼리 서로 밀어내는 양(셀). 그리기 전용 보정이다.
        ///
        /// 목표를 흩는 것만으로는 부족했다 — 명령 시점에는 4셀 떨어뜨려도 기지에서
        /// 같이 뜨고 같은 길로 날아가는 동안 겹친다. 실측에서 이동 중 최소 거리가
        /// 0.00셀이었다.
        /// </summary>
        private Vector2 Separation(Aircraft craft, IReadOnlyList<Aircraft> all,
                                   float spacing, float deltaTime, Visual visual)
        {
            var wanted = Vector2.zero;

            if (spacing > 0f)
            {
                foreach (Aircraft other in all)
                {
                    if (ReferenceEquals(other, craft) || other.Lost) continue;

                    Vector2 away = craft.Position - other.Position;
                    float distance = away.magnitude;
                    if (distance >= spacing) continue;

                    // 정확히 겹쳤으면 밀 방향이 없다. 이름으로 갈라 결정론을 지킨다 —
                    // 난수를 쓰면 프레임마다 다른 쪽으로 튄다.
                    Vector2 direction = distance > 0.001f
                        ? away / distance
                        : new Vector2(craft.Name.Length % 2 == 0 ? 1f : -1f, 0.5f).normalized;

                    wanted += direction * (spacing - distance) * 0.5f;
                }
            }

            wanted = Vector2.ClampMagnitude(wanted, 1.5f);

            // 갑자기 튀지 않게 따라가게 한다.
            float ease = 1f - Mathf.Exp(-4f * Mathf.Max(0f, deltaTime));
            visual.nudge = Vector2.Lerp(visual.nudge, wanted, ease);

            return visual.nudge;
        }

        /// <summary>
        /// 착륙장에 주기 중인가. 이때만 멈춘 날개를 그린다.
        ///
        /// 착륙장은 아직 없다. 그래서 지금은 늘 false이고 로터는 항상 돈다 —
        /// 그게 실제로 맞는 그림이다. 착륙장이 생기면 여기 한 줄만 고치면
        /// 멈춘 날개 표현이 그대로 살아난다. 표현을 지우지 않고 남겨 둔 이유다.
        /// </summary>
        private static bool ParkedAtPad(Aircraft craft) => false;

        private float RotorHeight(AircraftKind kind) =>
            kind == AircraftKind.LightHeli ? 1.7f : 2.2f;

        /// <summary>기수가 도는 속도(도/초). 90도 코너를 0.5초에 돈다.</summary>
        private const float TurnDegreesPerSecond = 180f;

        private Visual VisualFor(Unit craft, float deltaTime)
        {
            if (!visuals.TryGetValue(craft, out Visual visual))
            {
                // 처음 보는 기체는 로터가 이미 돌고 있는 상태로 시작한다.
                // 0에서 올리면 판이 시작될 때마다 1.3초 동안 날개가 서 있다.
                // 지상 유닛은 로터가 없으므로 이 값을 안 쓴다.
                visuals[craft] = visual = new Visual
                {
                    lastPosition = craft.Position,
                    spin = craft is Aircraft heli && !ParkedAtPad(heli) ? 1f : 0f,
                };
            }

            // 기수 목표는 실제로 움직인 방향에서 낸다. 서 있으면 마지막 방향을
            // 유지한다 — 매 프레임 0으로 되돌리면 멈출 때마다 홱 돈다.
            //
            // 좌표 규약 (여기서 어긋나면 45도씩 돈다):
            //   격자 (gx,gy) → 월드 (gx·셀, y, gy·셀). 격자 +x = 월드 +X, +y = 월드 +Z
            //   메시 기수는 로컬 +Z
            //   Quaternion.Euler(0,θ,0)은 +Z를 (sinθ, 0, cosθ) = 격자 (sinθ, cosθ)로 보낸다
            //   ⇒ 격자 (dx,dy)를 향하려면 θ = Atan2(dx, dy)
            Vector2 delta = craft.Position - visual.lastPosition;
            if (delta.sqrMagnitude > 0.0001f)
            {
                visual.facing = delta.normalized;
                visual.headingTarget = Mathf.Atan2(delta.x, delta.y) * Mathf.Rad2Deg;
                visual.lastPosition = craft.Position;
            }

            // 회전은 자리가 바뀌었든 아니든 매 프레임 돌린다. 안 그러면 실제
            // 회전 속도가 틱 빈도에 묶여 6분의 1로 떨어진다.
            visual.heading = Mathf.MoveTowardsAngle(visual.heading, visual.headingTarget,
                                                    deltaTime * TurnDegreesPerSecond);

            visual.seen = true;
            return visual;
        }

        /// <summary>
        /// 직전 프레임에 <b>실제로 그린</b> 자리와 방향. 진단 전용이다.
        ///
        /// 계산값을 다시 계산해서 보면 화면과 다른 값을 볼 수 있다 — 차선이
        /// 프로브에서는 벌어지는데 화면에서는 안 벌어진 것이 그 경우였다.
        /// 그래서 그리기가 만든 행렬을 그대로 돌려준다.
        /// </summary>
        public bool TryLastDraw(Unit unit, out Vector2 drawnCell, out Vector2 noseGrid,
                                out Vector2 travel)
        {
            drawnCell = default;
            noseGrid = default;
            travel = default;

            if (!visuals.TryGetValue(unit, out Visual visual)) return false;

            drawnCell = visual.lastDrawnCell;
            travel = visual.facing;

            Vector3 nose = visual.lastDraw.MultiplyVector(Vector3.forward);
            noseGrid = new Vector2(nose.x, nose.z).normalized;

            return true;
        }

        private void Prune()
        {
            List<Unit> stale = null;

            foreach (KeyValuePair<Unit, Visual> pair in visuals)
            {
                if (pair.Value.seen) { pair.Value.seen = false; continue; }
                (stale ??= new List<Unit>()).Add(pair.Key);
            }

            if (stale == null) return;
            foreach (Unit unit in stale) visuals.Remove(unit);
        }

        // 유니티 오브젝트라 필드 초기화나 static 생성자에서 만들면 안 된다.
        //
        // static readonly로 두었다가 게임이 아예 안 떴다. FireGridRenderer가
        // 필드 초기화에서 UnitModels를 만드는데, 그 순간 이 타입의 static 초기화가
        // MonoBehaviour 생성자 안에서 돌아버린다. 유니티는 그 시점의 오브젝트
        // 생성을 막는다("CreateImpl is not allowed to be called from a
        // MonoBehaviour constructor").
        //
        // 처음 쓸 때 만든다. Draw는 Bind 뒤에만 불리므로 Awake 이후가 보장된다.
        // ??= 라 여러 번 불려도 한 번만 만든다.
        private MaterialPropertyBlock block;

        private void Draw(Mesh mesh, Material material, Matrix4x4 matrix,
                          Camera camera, float alpha = 1f)
        {
            if (mesh == null || material == null) return;

            var parameters = new RenderParams(material)
            {
                camera = camera,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = true,
                worldBounds = new Bounds(matrix.GetPosition(), Vector3.one * 200f),
            };

            if (alpha < 0.999f)
            {
                block ??= new MaterialPropertyBlock();
                block.Clear();

                Color color = material.GetColor("_BaseColor");
                color.a *= alpha;
                block.SetColor("_BaseColor", color);

                parameters.matProps = block;
            }

            Graphics.RenderMesh(parameters, mesh, 0, matrix);
        }
    }
}
