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

            /// <summary>기수 방향(도). 움직일 때만 갱신하고 서 있으면 마지막 값을 쓴다.</summary>
            public float heading;

            public Vector2 lastPosition;
            public bool seen;

            /// <summary>겹침을 피해 그려질 때 밀려난 양(셀). 그리기 전용이다.</summary>
            public Vector2 nudge;
        }

        private readonly Dictionary<AircraftKind, Model> models = new();
        private readonly Dictionary<Aircraft, Visual> visuals = new();

        private Material bodyMaterial;
        private Material rotorMaterial;
        private Material discMaterial;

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
            rotorMaterial = Opaque(lit, "UnitRotor", palette.AircraftRotorColor);
            discMaterial = Transparent(lit, "UnitRotorDisc", palette.AircraftRotorDiscColor);
        }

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
                                 System.Func<float, float, float> surfaceHeight)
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

                Draw(model.body, bodyMaterial, matrix, camera);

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

            // 이번 프레임에 못 본 기체의 상태는 버린다. 유닛이 소실되면 사전에
            // 죽은 항목이 계속 쌓인다.
            Prune();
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

        private Visual VisualFor(Aircraft craft, float deltaTime)
        {
            if (!visuals.TryGetValue(craft, out Visual visual))
            {
                // 처음 보는 기체는 로터가 이미 돌고 있는 상태로 시작한다.
                // 0에서 올리면 판이 시작될 때마다 1.3초 동안 날개가 서 있다.
                visuals[craft] = visual = new Visual
                {
                    lastPosition = craft.Position,
                    spin = ParkedAtPad(craft) ? 0f : 1f,
                };
            }

            // 기수는 실제로 움직인 방향에서 낸다. 서 있으면 마지막 방향을 유지한다 —
            // 매 프레임 0으로 되돌리면 멈출 때마다 홱 돈다.
            Vector2 delta = craft.Position - visual.lastPosition;
            if (delta.sqrMagnitude > 0.0001f)
            {
                // 격자 +x가 월드 +X, +y가 월드 +Z다. 메시는 +Z를 기수로 만들었다.
                float target = Mathf.Atan2(delta.x, delta.y) * Mathf.Rad2Deg;
                visual.heading = Mathf.MoveTowardsAngle(visual.heading, target,
                                                        deltaTime * 180f);
                visual.lastPosition = craft.Position;
            }

            visual.seen = true;
            return visual;
        }

        private void Prune()
        {
            List<Aircraft> stale = null;

            foreach (KeyValuePair<Aircraft, Visual> pair in visuals)
            {
                if (pair.Value.seen) { pair.Value.seen = false; continue; }
                (stale ??= new List<Aircraft>()).Add(pair.Key);
            }

            if (stale == null) return;
            foreach (Aircraft craft in stale) visuals.Remove(craft);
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
