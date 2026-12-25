using Bushfire.Diagnostics;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Bushfire.Sim;
using Bushfire.Units;
using Bushfire.Game;

namespace Bushfire.Render
{
    /// <summary>
    /// 유닛 몸통을 3D 메시로 그린다. 유닛 전부가 여기로 온다 — 판(빌보드)으로
    /// 그리던 표식은 남지 않았다.
    ///
    /// 유닛은 수십 개뿐이라 나무처럼 인스턴싱·청크 캐시가 필요 없다.
    /// 기당 드로우 몇 번이면 끝난다 — 항공기 3(동체·날개·원반), 소방차 4(슬롯),
    /// 나머지 1. 실측 호출당 0.97µs(Probe Meshes 「몸통 그리기 비용」 — 29호출 0.028ms).
    ///
    /// 메시는 코드로 만든다(<see cref="UnitMeshes"/>). <b>소방차만 애셋 메시</b>
    /// (BrigadeTanker_B)이고, 그것이 슬롯 넷을 각각 다른 팔레트 색으로 그리는
    /// 유일한 자리다 — <see cref="FireTruckSlotNames"/>.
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
        ///
        /// <b>2026-12-17 1.5 → 1.0.</b> Meshy 모델(실제 크기 — manifest real_size · 소방차 길이 9m)을 1.5배로 그리니 소방차 폭이 차선(3.5~4m)보다 커졌다(사용자 플레이:
        /// 「소방차가 너무 큼, 차선보다 크다」). 늘 떠 있는 이름표 · 몸통 클릭이 장비를 찾게 해 주므로 실제 크기로 되돌렸다. 선택 원은 그려진 몸통 크기에 맞고
        /// 살수 사거리 원은 시뮬 사거리 그대로다(둘 다 이 값을 따로 안 쓴다).
        /// </summary>
        public const float DisplayScale = 1f;

        /// <summary>비행 중 지표 위 높이(m). 지형 과장과 무관하게 그대로 더한다.</summary>
        internal const float CruiseAltitude = 45f;

        /// <summary>급수 중 수면 위 높이(m). 호버링이라 낮게 뜬다.</summary>
        private const float HoverAltitude = 8f;

        /// <summary>
        /// 스쿠퍼가 수면을 스칠 때 수면 위 높이(m). 선체 바닥(메시 y=0)과 수면 사이의 간격이다.
        /// 기울기 75도에서 높이는 cos75° ≈ 0.26배로만 화면에 나타나 순항 45m와의 차이가 12m(약 13px)쯤 보인다 —
        /// 고도 하나로는 약해서 같은 때 수면에 물보라를 낸다.
        /// </summary>
        private const float SkimAltitude = 2f;

        /// <summary>스쿠퍼 고도가 오르내리는 속도(m/초, 실시간). 순항 45m ↔ 수면 2m가 0.5초다.</summary>
        private const float ClimbRate = 86f;

        /// <summary>스쿠퍼가 급수 구간 입구에 이 거리(셀) 안으로 들어오면 내려오기 시작한다. 실제 순항 속도가 낮을수록 일찍 내려온다.</summary>
        private const float DescentLeadCells = 40f;

        /// <summary>로터가 서고 도는 데 걸리는 시간(초). 툭 끊기지 않을 만큼만.</summary>
        private const float SpinRate = 1.5f;

        /// <summary>기종 하나의 메시 한 벌.</summary>
        private class Model
        {
            public Mesh body;
            public Mesh blades;
            public Mesh disc;

            /// <summary>
            /// 로터·프로펠러를 동체 어디에 얹나(로컬 m). 헬기는 동체 위,
            /// 고정익은 허브 좌표가 메시 안에 이미 들어 있어 0이다.
            /// </summary>
            public Vector3 rotorOffset;

            /// <summary>
            /// 멈춘 날개를 접을 때 어느 축을 줄이나. 1이면 접히고 0이면 그대로 둔다.
            ///
            /// 헬기 로터는 수평이라 XZ를 접고(두께인 Y는 남긴다), 프로펠러는
            /// 수직이라 XY를 접는다(두께인 Z를 남긴다). 알파로 흐리는 방법은
            /// 불투명 재질에서 안 먹어 이미 한 번 버렸다 — 크기를 접는 쪽이다.
            ///
            /// 접기는 <b>모델 원점</b>을 기준으로 한다. 축이 여럿인 기종(탠덤 헬기,
            /// 4발 LAT)에서는 접히는 동안 축들이 가운데로 딸려 온다. 지금은
            /// <see cref="ParkedAtPad"/>가 늘 false라 멈춘 날개가 그려지는 일이
            /// 없어 화면에 나타나지 않는다. 착륙장이 생겨 이 경로가 살아나면
            /// 허브마다 따로 접어야 한다.
            /// </summary>
            public Vector3 bladeFoldAxes = new(1f, 0f, 1f);

            /// <summary>
            /// 회전면 하나의 반지름(m)과 개수. 진단이 원반 지름을 여기서 받는다 —
            /// 메시 경계에서 되뽑으면 4발 LAT에서 "지름 22m"가 나온다(바깥
            /// 프로펠러 끝에서 끝까지다). 값을 아는 쪽에서 받아 쓴다.
            /// </summary>
            public float rotorRadius;

            public int rotorCount = 1;

            /// <summary>회전면이 수직인가(프로펠러). 수평이면 헬기 로터다.</summary>
            public bool propeller;

            /// <summary>
            /// 기체 <b>전체</b>의 최저점이 원점보다 얼마나 아래인지(m). 로터 자리를
            /// 얹은 뒤의 날개·원반까지 포함한다. 메시 경계에서 바로 읽으므로
            /// 치수를 바꿔도 따라온다.
            /// </summary>
            public float lowestY;

            /// <summary>
            /// 착륙했을 때 이만큼 띄워야 땅에 묻히지 않는다.
            ///
            /// 동체가 아니라 <b>최저점</b>으로 잡는다. 동체만 보고 잡았더니 고정익
            /// 프로펠러 원반이 지름의 절반만큼 땅에 묻혔다 — SEAT 1.06m, LAT
            /// 0.59m. 최저점으로 잡으면 동체가 그만큼 떠서 착륙 장치 위에 선 것처럼
            /// 보이는데, 프로펠러기가 실제로 그렇게 서 있으므로 그쪽이 맞다.
            /// 헬기는 로터가 동체 위라 값이 안 바뀐다.
            /// </summary>
            public float groundClearance => -lowestY;
        }

        /// <summary>기체 하나의 그리기 전용 상태. 시뮬은 이런 것을 모른다.</summary>
        private class Visual
        {
            /// <summary>0이면 멈춘 날개, 1이면 도는 원반.</summary>
            public float spin;

            /// <summary>
            /// 지금 그리는 고도(m). 스쿠퍼만 쓴다 — 수면으로 내려오고 다시 오르는 것을 부드럽게 잇는다.
            /// NaN이면 아직 못 정했다(처음 본 프레임은 목표 고도로 바로 앉는다).
            /// </summary>
            public float altitude = float.NaN;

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
            public Vector3 bodyWorldCenter;

            public Vector2 lastPosition;
            public bool seen;

            /// <summary>겹침을 피해 그려질 때 밀려난 양(셀). 그리기 전용이다.</summary>
            public Vector2 nudge;

            /// <summary>도시 위 항공기(2026-12-25) — 지금 그린 바닥 높이(지형 좌표 y · NaN이면 처음) · 자리 · 물가에서 민 양 · 그 계산의 열쇠.</summary>
            public float airY = float.NaN;
            public Vector2 airAt, waterShift, shiftKey = new(float.NaN, 0f), shiftWanted;
            public float[] runShift;

            /// <summary>대원 동작 — 지난 창의 이동 속도(m/s) · 동작 이름 · 동작 시간(초).</summary>
            public Vector2 gaitAt;
            public float gaitDistance, gaitWindow, gaitSpeed, gaitTime;
            public string gait = "idle";
            public bool gaitStarted;
        }

        /// <summary>대원 다섯 명의 자리(대형 크기의 배수). 앞선 한 명 + 뒤의 넷.</summary>
        private static readonly Vector2[] CrewSpots = { new(0f, .5f), new(-.3f, 0f), new(.3f, 0f), new(-.26f, -.5f), new(.26f, -.5f) };
        private const float FirefighterSpreadMeters = 3.2f;
        private readonly CrowdRenderer crowd = new();

        /// <summary>대원 분대의 지금 동작(idle · walk · run). 사람 모델로 그리지 않았으면 빈 문자열.</summary>
        public string CrewGait(Unit unit) => visuals.TryGetValue(unit, out Visual v) && v.gaitStarted ? v.gait : "";
        public float CrewGaitTime(Unit unit) => visuals.TryGetValue(unit, out Visual v) ? v.gaitTime : 0f;

        private void DrawFirefighters(CrewSquad squad, CrowdModel model, Visual visual, Vector2 at, Camera camera,
                                      Transform terrain, float cellSize, float deltaTime, System.Func<float, float, float> surfaceHeight)
        {
            if (!visual.gaitStarted) { visual.gaitStarted = true; visual.gaitAt = at; }
            if (deltaTime > 1e-5f)
            {
                // 틱마다 움직이므로 0.4초 창의 평균 속도를 쓴다. 일시정지(deltaTime 0)면 동작도 멈춘다.
                visual.gaitDistance += (at - visual.gaitAt).magnitude * cellSize;
                visual.gaitAt = at;
                visual.gaitWindow += deltaTime;
                if (visual.gaitWindow >= .4f)
                {
                    visual.gaitSpeed = visual.gaitDistance / visual.gaitWindow;
                    visual.gaitDistance = visual.gaitWindow = 0f;
                }
                visual.gait = squad.IsWorking || visual.gaitSpeed < .3f ? "idle" : visual.gaitSpeed < 2.5f ? "walk" : "run";
                float rate = visual.gait != "idle" && model.TryClip(visual.gait, out CrowdModel.Clip clip) && clip.speed > 0f
                    ? Mathf.Clamp(visual.gaitSpeed / clip.speed, .6f, 2.5f) : 1f;
                visual.gaitTime += deltaTime * rate;
            }

            Quaternion facing = Quaternion.Euler(0f, visual.heading, 0f);
            Quaternion rotation = facing * Quaternion.Euler(0f, model.yawOffset, 0f);
            Material material = model.material;
            for (int i = 0; i < CrewSpots.Length; i++)
            {
                Vector3 offset = facing * new Vector3(CrewSpots[i].x, 0f, CrewSpots[i].y) * FirefighterSpreadMeters;
                Vector2 member = at + new Vector2(offset.x, offset.z) / cellSize;
                var local = new Vector3(member.x * cellSize, surfaceHeight(member.x, member.y), member.y * cellSize);
                Vector3 world = terrain != null ? terrain.TransformPoint(local) : local;
                var matrix = Matrix4x4.TRS(world, rotation, Vector3.one);
                crowd.Add(model, model.Frame(visual.gait, visual.gaitTime + i * .37f), matrix);
                // 외곽선 · 선택 원 · 나무 가림은 서 있는 고정 메시로 본다(화면에서 사람은 16픽셀 안팎).
                groundDraws.Add(new DrawRecord(squad, "대원", model.poseMesh, material, matrix));
            }
            var centre = new Vector3(at.x * cellSize, surfaceHeight(at.x, at.y), at.y * cellSize);
            visual.lastDraw = Matrix4x4.TRS(terrain != null ? terrain.TransformPoint(centre) : centre, facing, Vector3.one);
            visual.lastDrawnCell = at;
            visual.bodyWorldCenter = visual.lastDraw.MultiplyPoint3x4(Vector3.up * model.heightMeters * .5f);
        }

        private readonly Dictionary<AircraftKind, Model> models = new();
        private readonly Dictionary<Unit, Visual> visuals = new();

        /// <summary>지상 유닛 한 종류의 메시와 재질.</summary>
        private class GroundModel
        {
            public Mesh mesh;

            /// <summary>
            /// 서브메시 번호 = 재질 번호. 코드로 만든 메시(불도저·대원)는 서브메시가
            /// 하나라 원소도 하나다. 소방차 애셋 메시는 슬롯 넷이라 넷이다 —
            /// 서브메시마다 <see cref="Graphics.RenderMesh"/>를 한 번씩 부른다.
            /// </summary>
            public Material[] materials;

            /// <summary>슬롯 이름(진단용). 서브메시가 하나뿐인 메시는 null.</summary>
            public string[] slotNames;

            public float groundClearance;

            /// <summary>
            /// 이 종류만의 표시 배율. 차량은 <see cref="DisplayScale"/>을 쓰고
            /// 대원만 1.0이다 — 대원 메시는 실제 치수가 아니라 이미 표시 치수로
            /// 만들어져 있다. 이유는 <see cref="EnsureGroundModels"/> 참조.
            /// </summary>
            public float scale = DisplayScale;
        }

        /// <summary>
        /// 직전에 <b>실제로 넘긴</b> 그리기 하나. 진단이 이것만 읽는다.
        ///
        /// 그리기 조건을 진단이 다시 판정하면 화면과 다른 답을 볼 수 있다 —
        /// "그려졌다고 계산했는데 화면에 없다"가 정확히 그 경우다. 그래서
        /// <see cref="Graphics.RenderMesh"/>에 넘긴 것을 그대로 쌓아 둔다.
        /// </summary>
        public readonly struct DrawRecord
        {
            public DrawRecord(Unit unit, string part, Mesh mesh, Material material,
                              Matrix4x4 matrix, int slot = 0, string slotName = "")
            {
                this.unit = unit;
                this.part = part;
                this.mesh = mesh;
                this.material = material;
                this.matrix = matrix;
                this.slot = slot;
                this.slotName = slotName;
            }

            public readonly Unit unit;
            public readonly string part;
            public readonly Mesh mesh;

            /// <summary>실제로 넘긴 재질. 선택 발광이 걸렸는지를 여기서 읽는다.</summary>
            public readonly Material material;

            public readonly Matrix4x4 matrix;

            /// <summary>
            /// 넘긴 서브메시 번호. <b>소방차는 한 대가 슬롯 넷 = 기록 넷이다</b> —
            /// 기록 하나가 RenderMesh 호출 하나라는 정의를 그대로 지킨 결과다.
            /// 유닛 수를 세려면 기록 수가 아니라 unit을 세어야 한다.
            /// </summary>
            public readonly int slot;

            /// <summary>슬롯 이름(Body·Light·Dark·Beacon). 서브메시가 하나뿐인 메시는 빈 문자열.</summary>
            public readonly string slotName;
        }

        private readonly List<DrawRecord> groundDraws = new();
        private readonly List<DrawRecord> airDraws = new();

        public const int OccludedOutlineWidthPixels = 2;

        private readonly UnitOutlineRendererFeature.Frame outlineFrame = new();

        /// <summary>이번 프레임의 모델 중 가림 판정을 받은 장비의 외곽선을 그린다.</summary>
        public int DrawOccludedOutlines(HashSet<Unit> units, Camera camera, IReadOnlyDictionary<Unit, Color32> colors = null)
        {
            outlineFrame.Clear();
            if (!Ready || camera == null || units.Count == 0) return 0;

            CollectOutlineParts(groundDraws, units, camera, colors);
            CollectOutlineParts(airDraws, units, camera, colors);
            if (outlineFrame.Count > 0) outlineFrame.Submit(camera, palette.UnitShadowColor);
            return outlineFrame.Count;
        }

        private void CollectOutlineParts(List<DrawRecord> draws, HashSet<Unit> units, Camera camera, IReadOnlyDictionary<Unit, Color32> colors)
        {
            foreach (DrawRecord draw in draws)
            {
                // 탑승 표식과 물보라는 장비 몸통의 실루엣을 이루지 않는다.
                if (!units.Contains(draw.unit) || draw.material == helmetMaterial ||
                    draw.material == splashMaterial) continue;

                Color32 color = draw.unit switch
                {
                    FireTruck => palette.FireTruckColor,
                    Bulldozer => palette.BulldozerColor,
                    CrewSquad => palette.CrewSquadColor,
                    Aircraft { IsScooper: true } => palette.ScooperColor,
                    _ => palette.AircraftColor,
                };
                if (colors != null && colors.TryGetValue(draw.unit, out Color32 chosen)) color = chosen;
                outlineFrame.Add(draw, camera, color);
            }
        }

        /// <summary>직전 <see cref="DrawGroundUnits"/>가 넘긴 그리기 전부.</summary>
        public IReadOnlyList<DrawRecord> LastGroundDraws => groundDraws;

        /// <summary>직전 <see cref="DrawAircraft"/>가 넘긴 그리기 전부.</summary>
        public IReadOnlyList<DrawRecord> LastAirDraws => airDraws;

        // The acquisition probe records actual submissions with the same mesh, material and matrix.
        internal List<(FireStation station, Mesh mesh, Material material, Matrix4x4 matrix, int slot)> StationDrawAudit { get; set; }

        private GroundModel truckModel;
        private GroundModel dozerModel;
        private GroundModel crewModel;

        /// <summary>
        /// 스쿠퍼 몸통. 소방차와 같은 모양(애셋 메시 + 슬롯별 재질)이라 <see cref="GroundModel"/>을 쓰지만
        /// 그려지는 곳은 <see cref="DrawAircraft"/>다 — 지상 유닛 목록(<see cref="GroundModels"/>)에는 안 든다.
        /// </summary>
        private GroundModel scooperModel;

        /// <summary>탑승 표식. 지상 유닛과 달리 지표가 아니라 소방차에 얹힌다.</summary>
        private Mesh helmetMesh;

        private Material bodyMaterial;
        private Material rotorMaterial;
        private float splashSeconds;
        private Material discMaterial;
        private Material thumbnailMaterial;
        private readonly Dictionary<UpgradeKind, RenderTexture> equipmentThumbnails = new();
        private readonly HashSet<UpgradeKind> pendingEquipmentThumbnails = new();

        public Texture EquipmentThumbnail(UpgradeKind kind)
        {
            kind = kind switch
            {
                UpgradeKind.TankCapacity or UpgradeKind.SprayRate or UpgradeKind.MoveSpeed => UpgradeKind.ExtraTruck,
                UpgradeKind.FirebreakSpeed => UpgradeKind.ExtraCrew,
                _ => kind,
            };
            if (equipmentThumbnails.TryGetValue(kind, out RenderTexture previous)) return previous;
            pendingEquipmentThumbnails.Add(kind);
            return null;
        }

        public void RenderPendingEquipmentThumbnails(Camera sourceCamera)
        {
            if (sourceCamera == null || !Ready || pendingEquipmentThumbnails.Count == 0) return;
            using var timing = LongFrameRecorder.Measure(LongFrameSection.EquipmentArt);
            foreach (UpgradeKind kind in pendingEquipmentThumbnails) RenderEquipmentThumbnail(kind, sourceCamera);
            pendingEquipmentThumbnails.Clear();
        }

        private void RenderEquipmentThumbnail(UpgradeKind kind, Camera sourceCamera)
        {
            EnsureGroundModels();
            if (kind == UpgradeKind.Scooper) EnsureScooperModel();
            // local = 메시 → 그림 좌표 · albedo = 텍스처로 칠하는 모델(급수차)만. 나머지는 팔레트 단색.
            var parts = new List<(Mesh mesh, Material[] materials, Matrix4x4 local, Texture albedo)>();
            void AddGround(GroundModel model)
            {
                if (model?.mesh != null) parts.Add((model.mesh, model.materials, Matrix4x4.identity, null));
            }
            switch (kind)
            {
                case UpgradeKind.ExtraTruck: AddGround(truckModel); break;
                case UpgradeKind.WaterTender:
                {
                    // 급수차(2026-12-23) — Meshy 모델 그대로 · 텍스처로 칠한다(은색 물탱크가 소방차와 가른다).
                    MeshyModel tender = UseMeshyModels ? MeshyLibrary.Get("water_tender") : null;
                    if (tender != null) parts.Add((tender.Lod(0), new[] { tender.Material(0) }, tender.MeshToModel(0), tender.Material(0).GetTexture("_BaseMap")));
                    else AddGround(truckModel);
                    break;
                }
                case UpgradeKind.ExtraDozer: AddGround(dozerModel); break;
                case UpgradeKind.ExtraCrew: AddGround(crewModel); break;
                case UpgradeKind.LadderTruck:
                {
                    // 사다리차(2026-12-20) — 자른 Meshy 차체 + 접힌 사다리. 그림 셰이더가 텍스처를 안 읽으므로 옆 칸 소방차와 같은 팔레트 칸 색으로 —
                    // 차체 = 소방차 몸통(빨강) · 사다리 = 소방차 금속(은색). 모델 평균색은 갈색으로 칙칙해 다른 칸과 어긋났다(캡처 확인).
                    LadderTruckParts ladderParts = LadderTruckParts.Get();
                    if (ladderParts != null && truckModel?.materials is { Length: >= 2 } slots)
                    {
                        parts.Add((ladderParts.body, new[] { slots[0] }, Matrix4x4.identity, null));
                        parts.Add((ladderParts.ladder, new[] { slots[1] }, Matrix4x4.Translate(ladderParts.pivot), null));
                    }
                    break;
                }
                case UpgradeKind.Scooper: AddGround(scooperModel); break;
                case UpgradeKind.GarageStation:
                    if (stationMeshAsset != null) parts.Add((stationMeshAsset, stationMaterials, Matrix4x4.identity, null));
                    break;
                case UpgradeKind.HelipadStation:
                case UpgradeKind.RunwayStation:
                    parts.Add((AirFacilityMesh(kind == UpgradeKind.RunwayStation), airFacilityMaterials, Matrix4x4.identity, null));
                    break;
                default:
                    AircraftKind aircraft = kind switch
                    {
                        UpgradeKind.LightHeli => AircraftKind.LightHeli,
                        UpgradeKind.MediumHeli => AircraftKind.MediumHeli,
                        UpgradeKind.Seat => AircraftKind.Seat,
                        _ => AircraftKind.Lat,
                    };
                    if (models.TryGetValue(aircraft, out Model model))
                    {
                        if (model.body != null) parts.Add((model.body, new[] { bodyMaterial }, Matrix4x4.identity, null));
                        if (model.blades != null) parts.Add((model.blades, new[] { rotorMaterial }, Matrix4x4.Translate(model.rotorOffset), null));
                    }
                    break;
            }
            if (parts.Count == 0)
            {
                equipmentThumbnails.Add(kind, null);
                return;
            }

            var surface = new RenderTexture(192, 144, 24, RenderTextureFormat.ARGB32)
                { name = $"Equipment thumbnail {kind}", hideFlags = HideFlags.HideAndDontSave };
            surface.Create();
            Bounds bounds = MeshyBatcher.WorldBounds(parts[0].mesh.bounds, parts[0].local);
            foreach (var part in parts) bounds.Encapsulate(MeshyBatcher.WorldBounds(part.mesh.bounds, part.local));

            // 앞쪽 비스듬히 위에서 본 3/4 각도 — 모델은 앞이 +Z, 위가 +Y다. 방위각은 앞(+Z)에서 오른쪽(+X)으로, 고도는 수평에서 위로.
            float azimuth = EquipmentPreviewAzimuthDegrees * Mathf.Deg2Rad, elevation = EquipmentPreviewElevationDegrees * Mathf.Deg2Rad;
            Vector3 toEye = new(Mathf.Sin(azimuth) * Mathf.Cos(elevation), Mathf.Sin(elevation), Mathf.Cos(azimuth) * Mathf.Cos(elevation));
            Quaternion rotation = Quaternion.LookRotation(-toEye, Vector3.up);
            // 모델 전체가 들어오도록 경계 상자의 여덟 모서리를 화면 축에 투영해 맞춘다.
            Quaternion inverse = Quaternion.Inverse(rotation);
            float halfX = .05f, halfY = .05f;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 offset = new((corner & 1) == 0 ? -bounds.extents.x : bounds.extents.x,
                    (corner & 2) == 0 ? -bounds.extents.y : bounds.extents.y, (corner & 4) == 0 ? -bounds.extents.z : bounds.extents.z);
                Vector3 projected = inverse * offset;
                halfX = Mathf.Max(halfX, Mathf.Abs(projected.x));
                halfY = Mathf.Max(halfY, Mathf.Abs(projected.y));
            }
            float aspect = (float)surface.width / surface.height;
            float height = Mathf.Max(halfY, halfX / aspect) * 1.08f;
            float width = height * aspect;
            float distance = bounds.extents.magnitude * 4f + 1f;
            Vector3 eye = bounds.center + toEye * distance;
            Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(eye, rotation, Vector3.one).inverse;
            Matrix4x4 projection = Matrix4x4.Ortho(-width, width, -height, height, .01f, distance + bounds.extents.magnitude * 2f);
            thumbnailMaterial ??= new Material(Shader.Find("Universal Render Pipeline/Unlit"))
            {
                hideFlags = HideFlags.HideAndDontSave,
                name = "Equipment thumbnail material",
            };
            thumbnailMaterial.SetFloat("_Cull", (float)CullMode.Off);
            using var commands = new CommandBuffer { name = "Equipment thumbnail" };
            var shadedMeshes = new List<Mesh>();
            try
            {
                commands.SetRenderTarget(surface);
                commands.SetViewport(new Rect(0, 0, surface.width, surface.height));
                commands.ClearRenderTarget(true, true, palette.BlueprintBackgroundColor);
                // 깊이 방향을 앞으로 되돌린다 — 반전 깊이(reversed-Z) 플랫폼의 투영 행렬을 그대로 쓰면 이 명령 버퍼에서는 깊이 비교가 거꾸로 돼
                // 먼저 그린 가장 먼 면(바닥)만 남는다. 12-07 플레이 확인 「상점 그림이 바닥만 보임」의 원인이 이것이었다.
                Matrix4x4 gpuProjection = GL.GetGPUProjectionMatrix(projection, false);
                if (SystemInfo.usesReversedZBuffer) gpuProjection.SetRow(2, gpuProjection.GetRow(3) - gpuProjection.GetRow(2));
                commands.SetViewProjectionMatrices(view, gpuProjection);
                foreach (var part in parts)
                {
                    // 조명 하나(위쪽 · 약간 앞오른쪽) — 평면 음영. 셰이더 없이 삼각형을 밝기 단계별 서브메시로 나눠 단계마다 색을 곱한다.
                    if (part.albedo != null && !part.mesh.isReadable)
                    {
                        // 읽을 수 없는 텍스처 모델은 음영 없이 원래 메시를 그대로(텍스처에 명암이 있다).
                        var flat = new MaterialPropertyBlock();
                        flat.SetColor("_BaseColor", Color.white);
                        flat.SetTexture("_BaseMap", part.albedo);
                        for (int slot = 0; slot < part.mesh.subMeshCount; slot++)
                            commands.DrawMesh(part.mesh, part.local, thumbnailMaterial, slot, 0, flat);
                        continue;
                    }
                    Mesh shaded = BuildShadedPreviewMesh(part.mesh, part.local, out float[] bandShade);
                    shadedMeshes.Add(shaded);
                    int slots = part.mesh.subMeshCount;
                    for (int slot = 0; slot < slots; slot++)
                    {
                        Color baseColor = part.albedo != null ? Color.white
                            : part.materials[Mathf.Min(slot, part.materials.Length - 1)].GetColor("_BaseColor");
                        for (int band = 0; band < EquipmentPreviewBands; band++)
                        {
                            int sub = slot * EquipmentPreviewBands + band;
                            if (shaded.GetIndexCount(sub) == 0) continue;
                            float level = bandShade[band];
                            var properties = new MaterialPropertyBlock();
                            properties.SetColor("_BaseColor", new Color(baseColor.r * level, baseColor.g * level, baseColor.b * level, baseColor.a));
                            if (part.albedo != null) properties.SetTexture("_BaseMap", part.albedo);
                            commands.DrawMesh(shaded, Matrix4x4.identity, thumbnailMaterial, sub, 0, properties);
                        }
                    }
                }
                Graphics.ExecuteCommandBuffer(commands);
                equipmentThumbnails.Add(kind, surface);
            }
            catch
            {
                surface.Release();
                Release(surface);
                throw;
            }
            finally
            {
                foreach (Mesh temporary in shadedMeshes) Release(temporary);
            }
        }

        /// <summary>상점 · 기지 패널 그림의 카메라 각도(도). 앞(+Z)에서 오른쪽으로 방위각, 수평에서 위로 고도 — 정면도 옆면도 위에서 본 그림도 아닌 중간.</summary>
        public const float EquipmentPreviewAzimuthDegrees = 35f;
        public const float EquipmentPreviewElevationDegrees = 28f;
        public const int EquipmentPreviewBands = 6;
        private static readonly Vector3 EquipmentPreviewLight = new Vector3(.25f, 1f, .35f).normalized;

        /// <summary>
        /// 삼각형을 면 법선과 조명의 각도로 <see cref="EquipmentPreviewBands"/>단계 서브메시로 나눈 임시 메시. 서브메시 번호 = 원래 번호 × 단계 수 + 단계.
        /// 읽을 수 없는 메시(Read/Write 꺼짐)면 전부 가장 밝은 단계에 둔다 — 그림이 평평해질 뿐 안 그려지지는 않는다.
        /// </summary>
        private static Mesh BuildShadedPreviewMesh(Mesh source, Matrix4x4 local, out float[] bandShade)
        {
            const float ambient = .45f;
            bandShade = new float[EquipmentPreviewBands];
            for (int band = 0; band < EquipmentPreviewBands; band++)
                bandShade[band] = ambient + (1f - ambient) * band / (EquipmentPreviewBands - 1);
            int slots = source.subMeshCount;
            var mesh = new Mesh { name = "Equipment preview shaded", hideFlags = HideFlags.HideAndDontSave, subMeshCount = slots * EquipmentPreviewBands };
            if (!source.isReadable)
            {
                mesh.vertices = new Vector3[3];
                for (int sub = 0; sub < mesh.subMeshCount; sub++) mesh.SetTriangles(new int[0], sub);
                return mesh;
            }
            Vector3[] vertices = source.vertices, normals = source.normals;
            for (int i = 0; i < vertices.Length; i++) vertices[i] = local.MultiplyPoint3x4(vertices[i]);
            for (int i = 0; i < normals.Length; i++) normals[i] = local.MultiplyVector(normals[i]).normalized;
            mesh.indexFormat = source.indexFormat;
            mesh.vertices = vertices;
            if (source.uv.Length == vertices.Length) mesh.uv = source.uv;
            for (int slot = 0; slot < slots; slot++)
            {
                int[] triangles = source.GetTriangles(slot);
                var perBand = new List<int>[EquipmentPreviewBands];
                for (int band = 0; band < perBand.Length; band++) perBand[band] = new List<int>();
                for (int i = 0; i + 2 < triangles.Length; i += 3)
                {
                    Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                    Vector3 face = Vector3.Cross(b - a, c - a);
                    // 감는 방향에 상관없이 바깥을 향하게 — 정점 법선과 같은 쪽을 고른다.
                    if (normals.Length == vertices.Length && Vector3.Dot(face, normals[triangles[i]] + normals[triangles[i + 1]] + normals[triangles[i + 2]]) < 0f)
                        face = -face;
                    float lit = face.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector3.Dot(face.normalized, EquipmentPreviewLight)) : 0f;
                    int index = Mathf.Clamp(Mathf.RoundToInt(lit * (EquipmentPreviewBands - 1)), 0, EquipmentPreviewBands - 1);
                    perBand[index].Add(triangles[i]); perBand[index].Add(triangles[i + 1]); perBand[index].Add(triangles[i + 2]);
                }
                for (int band = 0; band < perBand.Length; band++) mesh.SetTriangles(perBand[band], slot * EquipmentPreviewBands + band);
            }
            return mesh;
        }

        /// <summary>소방차 슬롯별 재질. 번호는 <see cref="FireTruckSlotNames"/>를 따른다.</summary>
        private Material[] truckMaterials;

        /// <summary>스쿠퍼 슬롯별 재질. 번호는 <see cref="ScooperSlotNames"/>를 따른다.</summary>
        private Material[] scooperMaterials;

        /// <summary>수면 물보라 — 납작한 단위 원반(반지름 1m)과 반투명 재질. 크기·알파는 그릴 때 준다.</summary>
        private Mesh splashMesh;
        private Material splashMaterial;

        private Material dozerMaterial;
        private Material crewMaterial;
        private Material helmetMaterial;
        private Material hoseMaterial;
        private Material crewHoseMaterial;

        // ── 물 대주기 호스(2026-12-21) ─────────────────────────────────────
        /// <summary>이번 프레임에 그린 소방차의 바닥 자리(지형 좌표 · m) · 방향 · 차체 반 크기(폭 · 길이, m).</summary>
        private readonly Dictionary<FireTruck, (Vector3 local, float heading, Vector2 half)> truckFootprints = new();

        /// <summary>차체 상자(길이 · 폭 · 높이 4m × 표시 배율)의 화면 사각형. 이번 프레임에 안 그렸으면 거짓.</summary>
        public bool TryTruckScreenRect(FireTruck truck, Camera camera, Transform terrain, out Rect rect)
        {
            rect = default;
            if (camera == null || !truckFootprints.TryGetValue(truck, out var f)) return false;
            Quaternion turn = Quaternion.Euler(0f, f.heading, 0f);
            float height = 4f * DisplayScale;
            Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
            for (int i = 0; i < 8; i++)
            {
                Vector3 p = f.local + turn * new Vector3((i & 1) == 0 ? -f.half.x : f.half.x, (i & 2) == 0 ? 0f : height,
                                                         (i & 4) == 0 ? -f.half.y : f.half.y);
                Vector3 screen = camera.WorldToScreenPoint(terrain != null ? terrain.TransformPoint(p) : p);
                if (screen.z <= 0f) return false;
                min = Vector2.Min(min, screen);
                max = Vector2.Max(max, screen);
            }
            rect = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            return true;
        }

        /// <summary>호스 지름(m) · 차에서 나오는 높이(m) · 마디 수.</summary>
        public const float HoseDiameterMeters = .4f, HoseOutletMeters = .8f;   // 지름 0.4m(2026-12-22 · 임시)

        private const int HoseSegments = 16;

        /// <summary>검사용 — 이번 프레임에 그린 호스의 점(격자 칸 좌표 x · z와 높이 m) 목록. 대주는 차 · 받는 차 짝마다 하나.</summary>
        public readonly List<(FireTruck from, FireTruck to, Vector3[] cells)> LastHoses = new();

        /// <summary>검사용 — 이번 프레임에 그린 소화전 호스(차 · 소화전 칸 · 점 목록).</summary>
        public readonly List<(FireTruck truck, Vector2Int hydrant, Vector3[] cells)> LastHydrantHoses = new();

        private readonly List<FireTruck> hoseTargets = new();
        /// <summary>직접 이은 호스를 그리는 거리(칸 · 30m) — 렌더러가 설정값을 넣는다.</summary>
        public float HoseRangeCells { get; set; } = 1.5f;

        /// <summary>소화전 자리를 알아야 호스를 그린다 — 렌더러가 매 프레임 그 격자의 도시를 넣는다(숲 지도는 null).</summary>
        public CityLayout City { get; set; }

        private static Mesh hoseCylinder;
        private static Mesh HoseCylinder
        {
            get
            {
                if (hoseCylinder != null) return hoseCylinder;
                GameObject temp = GameObject.CreatePrimitive(PrimitiveType.Cylinder);   // 높이 2 · 지름 1 · Y축
                hoseCylinder = Object.Instantiate(temp.GetComponent<MeshFilter>().sharedMesh);
                hoseCylinder.name = "SupplyHose";
                if (Application.isPlaying) Object.Destroy(temp); else Object.DestroyImmediate(temp);
                return hoseCylinder;
            }
        }

        /// <summary>
        /// 대주는 일반 소방차와 사다리차를 잇는 호스 — 두 차를 잇는 직선 위, 차체 가장자리(서로 마주 보는 쪽)의 높이 0.8m에서 나와 가운데로 갈수록 땅에 닿게 처진다.
        /// 위치는 그린 차 자리(틱 사이 보간)를 따르므로 일시정지면 그대로 멈춘다.
        /// </summary>
        private void DrawSupplyHoses(Camera camera, Transform terrain, float cellSize, System.Func<float, float, float> surfaceHeight)
        {
            LastHoses.Clear();
            LastHydrantHoses.Clear();
            if (hoseMaterial == null || camera == null) return;
            foreach (var pair in truckFootprints)
            {
                // 대주는 차 → 받는 차(흐르는 중 · 직접 이어 둔 상대 · 2026-12-23).
                pair.Key.CollectHoseTargets(hoseTargets, HoseRangeCells);
                foreach (FireTruck target in hoseTargets)
                    if (truckFootprints.TryGetValue(target, out var to))
                        LastHoses.Add((pair.Key, target, DrawHose(EdgeToward(pair.Value, to.local), EdgeToward(to, pair.Value.local),
                            camera, terrain, cellSize, surfaceHeight)));
                if (pair.Key.HydrantPoint is not { } point || City == null) continue;
                // 소화전 호스(2026-12-23) — 소화전 모델 자리에서 차체 가장자리까지.
                Vector2 at = CityStreets.HydrantPosition(City, point.Cell, cellSize, out _);
                var h = new Vector3(at.x * cellSize, surfaceHeight(at.x, at.y), at.y * cellSize);
                Vector3 end = EdgeToward(pair.Value, h);
                LastHydrantHoses.Add((pair.Key, point.Cell, DrawHose(end, h, camera, terrain, cellSize, surfaceHeight)));
            }
        }

        // ── 일반 소방차 대원(2026-12-23 claude/crew-entry) ─────────────────
        private readonly Dictionary<FireTruck, float> crewClock = new();
        private readonly Dictionary<FireTruck, (Vector3 a, Vector3 b)> crewNozzles = new();
        /// <summary>검사 · 캡처용 — 이번 프레임에 그린 소방차 대원 수.</summary>
        internal int DrawnCrewMembers { get; private set; }

        /// <summary>대원이 자리를 잡고 뿌리는 중이면 노즐 두 끝(세계) — 물줄기는 여기서 나간다(WaterLook).</summary>
        internal bool TryCrewNozzles(FireTruck truck, out Vector3 a, out Vector3 b)
        {
            bool found = crewNozzles.TryGetValue(truck, out var tips);
            (a, b) = tips;
            return found;
        }

        /// <summary>대원 2명(사람 모델 firefighter · 서기 · 뛰기) · 손의 노즐 · 소방차에서 잇는 가는 흰 호스.</summary>
        private void DrawPumperCrews(IReadOnlyList<Unit> units, Camera camera, Transform terrain, SimConfig config, FireGrid grid,
                                     System.Func<float, float, float> surfaceHeight, float deltaTime)
        {
            crewNozzles.Clear();
            DrawnCrewMembers = 0;
            if (!UseMeshyModels || grid == null || !grid.CityControls || CrowdModel.Get("firefighter") is not CrowdModel model) return;
            float cell = config.CellSizeMeters;
            RoadField roads = grid.City != null ? RoadGeometry.FieldOf(grid.City, cell) : null;
            float Ground(Vector2 p)
            {
                float y = surfaceHeight(p.x, p.y);
                if (roads == null) return y;
                roads.Sample(p, out float asphalt, out float outer);   // 보도 위면 연석 높이만큼(발이 묻히지 않게)
                return asphalt > 0f && outer < 0f ? y + CityStreets.CurbHeight : y;
            }
            Vector3 World(Vector3 local) => terrain != null ? terrain.TransformPoint(local) : local;

            foreach (Unit unit in units)
            {
                if (unit is not FireTruck { Lost: false, IsStored: false, HasCrew: true } truck) continue;
                CrewTeam crew = truck.Crew;
                if (!crew.Outside) continue;
                crewClock.TryGetValue(truck, out float clock);
                clock += deltaTime * (crew.Moving ? 1.3f : 1f);
                crewClock[truck] = clock;
                Building b = crew.BuildingId >= 0 && grid.Buildings != null ? grid.Buildings.All[crew.BuildingId] : null;
                bool spraying = crew.State == CrewState.Spraying && b is { HighRise: false };
                Vector3 first = default, second = default;
                for (int i = 0; i < 2; i++)
                {
                    Vector2 at = i == 0 ? crew.A : crew.B, goal = i == 0 ? crew.GoalA : crew.GoalB;
                    Vector2 toward = crew.Moving && (goal - at).sqrMagnitude > 1e-6f ? goal - at
                        : b != null ? b.NearestPoint(at) - at : at - truck.Position;
                    if (toward.sqrMagnitude < 1e-8f) toward = Vector2.up;
                    float heading = Mathf.Atan2(toward.x, toward.y) * Mathf.Rad2Deg;
                    var local = new Vector3(at.x * cell, Ground(at), at.y * cell);
                    var matrix = Matrix4x4.TRS(World(local), Quaternion.Euler(0f, heading + model.yawOffset, 0f), Vector3.one);
                    string gait = crew.Moving && (goal - at).sqrMagnitude > 1e-6f ? "run" : "idle";
                    crowd.Add(model, model.Frame(gait, clock + i * .37f), matrix);
                    DrawnCrewMembers++;

                    // 노즐(가슴 앞 1.1m) · 호스는 차 옆(대원 쪽 가장자리) 1m 높이에서.
                    Vector3 forward = Quaternion.Euler(0f, heading, 0f) * Vector3.forward;
                    Vector3 hand = local + Vector3.up * 1.15f + forward * .3f, tip = hand + forward * .5f + Vector3.up * .05f;
                    if (spraying)
                        Draw(HoseCylinder, truckMaterials[2], Matrix4x4.TRS(World((hand + tip) * .5f),
                            Quaternion.FromToRotation(Vector3.up, (World(tip) - World(hand)).normalized), new Vector3(.12f, (tip - hand).magnitude * .5f, .12f)), camera);
                    if (i == 0) first = World(tip); else second = World(tip);
                    if (truckFootprints.TryGetValue(truck, out var foot)) DrawCrewHose(EdgeToward(foot, local), hand, camera, terrain, cell, Ground);
                }
                if (spraying) crewNozzles[truck] = (first, second);
            }
        }

        /// <summary>가는 흰 호스 — 차체 가장자리 1m에서 나와 땅에 닿게 처졌다가 대원 손으로.</summary>
        private void DrawCrewHose(Vector3 from, Vector3 hand, Camera camera, Transform terrain, float cell, System.Func<Vector2, float> ground)
        {
            const int Segments = 8;
            const float Diameter = .09f;
            from.y = ground(new Vector2(from.x / cell, from.z / cell)) + 1f;
            var points = new Vector3[Segments + 1];
            for (int i = 0; i <= Segments; i++)
            {
                float t = i / (float)Segments;
                Vector3 p = Vector3.Lerp(from, hand, t);
                float low = ground(new Vector2(p.x / cell, p.z / cell)) + Diameter * .5f;
                float sag = (2f * t - 1f) * (2f * t - 1f);
                p.y = Mathf.Lerp(low, p.y, sag * sag);
                points[i] = terrain != null ? terrain.TransformPoint(p) : p;
            }
            for (int i = 0; i < Segments; i++)
            {
                Vector3 d = points[i + 1] - points[i];
                float len = d.magnitude;
                if (len < 1e-4f) continue;
                Draw(HoseCylinder, crewHoseMaterial, Matrix4x4.TRS((points[i] + points[i + 1]) * .5f, Quaternion.FromToRotation(Vector3.up, d / len),
                    new Vector3(Diameter, len * .5f + Diameter * .5f, Diameter)), camera);
            }
        }

        /// <summary>a → b 호스 한 줄(양 끝 높이 0.8m · 가운데는 땅에 닿게 처짐). 그린 점(칸 좌표 x · z와 높이 m)을 돌려준다.</summary>
        private Vector3[] DrawHose(Vector3 a, Vector3 b, Camera camera, Transform terrain, float cellSize, System.Func<float, float, float> surfaceHeight)
        {
            var cells = new Vector3[HoseSegments + 1];
            var world = new Vector3[HoseSegments + 1];
            const float diameter = HoseDiameterMeters;
            float r = diameter * .5f;
            for (int i = 0; i <= HoseSegments; i++)
            {
                float t = i / (float)HoseSegments;
                Vector3 p = Vector3.Lerp(a, b, t);
                float ground = surfaceHeight(p.x / cellSize, p.z / cellSize);
                float sag = (2f * t - 1f) * (2f * t - 1f);   // 끝 1 · 가운데 0
                p.y = ground + r + (HoseOutletMeters - r) * sag;
                cells[i] = new Vector3(p.x / cellSize, p.y - ground, p.z / cellSize);
                world[i] = terrain != null ? terrain.TransformPoint(p) : p;
            }
            for (int i = 0; i < HoseSegments; i++)
            {
                Vector3 d = world[i + 1] - world[i];
                float len = d.magnitude;
                if (len < 1e-4f) continue;
                var m = Matrix4x4.TRS((world[i] + world[i + 1]) * .5f, Quaternion.FromToRotation(Vector3.up, d / len),
                    new Vector3(diameter, len * .5f + r * .5f, diameter));
                Draw(HoseCylinder, hoseMaterial, m, camera);
            }
            return cells;
        }

        /// <summary>차체 상자(그린 자리 · 방향 · 반 크기) 가장자리에서 target 쪽으로 나가는 점(지형 좌표 · m) — 0.2m 밖.</summary>
        private static Vector3 EdgeToward((Vector3 local, float heading, Vector2 half) truck, Vector3 target)
        {
            Vector3 d = target - truck.local;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-6f) return truck.local;
            d.Normalize();
            Vector3 l = Quaternion.Inverse(Quaternion.Euler(0f, truck.heading, 0f)) * d;   // 차 기준(앞 +Z · 오른쪽 +X)
            float tx = Mathf.Abs(l.x) > 1e-5f ? truck.half.x / Mathf.Abs(l.x) : float.MaxValue;
            float tz = Mathf.Abs(l.z) > 1e-5f ? truck.half.y / Mathf.Abs(l.z) : float.MaxValue;
            return truck.local + d * (Mathf.Min(tx, tz) + .2f);
        }

        private FirePalette palette;

        /// <summary>
        /// 소방차 메시 애셋(BrigadeTanker_B). <see cref="Bind"/>에서 받는다.
        /// null이면 <see cref="EnsureGroundModels"/>가 옛 상자 메시로 대신 그리고 경고한다.
        /// </summary>
        private Mesh fireTruckMeshAsset;

        /// <summary>
        /// 스쿠퍼 메시 애셋(ScooperAircraft). <see cref="Bind"/>에서 받는다.
        /// null이면 <see cref="EnsureScooperModel"/>이 임시 상자로 대신 그리고 경고한다.
        /// </summary>
        private Mesh scooperMeshAsset;
        private Mesh stationMeshAsset;
        private Material[] stationMaterials;
        private Material[] airFacilityMaterials;
        private Mesh helipadMesh, runwayMesh;
        private Mesh AirFacilityMesh(bool runway) => runway
            ? (runwayMesh ??= UnitMeshes.BuildAirFacility(true))
            : (helipadMesh ??= UnitMeshes.BuildAirFacility(false));

        /// <summary>
        /// 소방차 메시(BrigadeTanker_B)의 슬롯. <b>번호 = 서브메시 = OBJ의 usemtl 순서.</b>
        ///
        /// 슬롯 이름을 아는 곳은 여기 하나다. 임포트 프로브와 검증기가 이 배열을
        /// 읽어 파일의 usemtl 순서와 대조한다 — 파일 순서가 바뀌면 그쪽이 잡는다.
        /// 재질 배열(<see cref="truckMaterials"/>)도 같은 순서다.
        ///
        ///   (납품 3 · 빨간 펌프차 기준. 슬롯 이름·순서는 납품 1과 같고 덮는 부위만 다르다)
        ///   0 Body    캡·장비함 외피·측면 연결판·바퀴 덮개·사다리 받침·창문 기둥   FireTruckColor
        ///   1 Light   은색 셔터·사다리·하단 띠·전조등·앞 범퍼                      FireTruckMetalColor
        ///   2 Dark    연결부 틈·섀시·창문·타이어·그릴·뒤 범퍼·셔터 홈·경광등 받침   FireTruckChassisColor
        ///   3 Beacon  경광등 둘                                                      FireTruckBeaconColor
        /// </summary>
        public static readonly string[] FireTruckSlotNames = { "Body", "Light", "Dark", "Beacon" };

        /// <summary>
        /// 소방서 건물 메시(FireStation_ThreeBay)의 슬롯. <b>번호 = 서브메시 = OBJ의 usemtl 순서.</b>
        /// 소방차와 같은 이유로 이름을 아는 곳은 여기 하나다 — 임포트 프로브와 검증기가
        /// 읽어 파일과 대조한다. 재질과 팔레트도 같은 순서로 붙인다.
        ///
        /// <b>색은 인계서의 후보 B로 확정했다(2026-09-15)</b> — 적갈 지붕 (0.46, 0.19, 0.14) Y 0.061 ·
        /// 밝은 석재 벽 (0.67, 0.64, 0.58) Y 0.370 · 문 (0.07, 0.09, 0.12) Y 0.008 · 밝은 띠 (0.78, 0.80, 0.81) Y 0.598.
        /// 이유: A·C의 지붕(Y 0.042 · 0.034)은 소방서 테두리 남색(0.031)과 흑백에서 같고, 지붕이 건물 면적의
        /// 80%(342/424px²)라 그 자리가 안 갈리면 건물이 테두리와 한 덩어리로 읽힌다. B의 밝은 띠는 소방차
        /// 빨강(0.154)과도 안 겹친다. 팔레트 필드 이름과 배치는 아직 안 정했다 — 값은 그때 그 필드로 옮긴다.
        ///
        ///   0 Roof     낮은 맞배지붕 전체(앞·뒤 경사면·측면·하부)                      16 삼각형
        ///   1 Wall     외벽 덩어리·낮은 기단·차고 문 수평 패널 구분선                    42
        ///   2 BayDoor  차고 문 셋·문 앞 어두운 진입판 셋·작은 측면 출입문                180
        ///   3 Trim     지붕 앞 색 띠와 처마·차고 문 좌우 기둥과 상인방                  122
        /// </summary>
        public static readonly string[] FireStationSlotNames = { "Roof", "Wall", "BayDoor", "Trim" };

        /// <summary>
        /// 스쿠퍼 메시(ScooperAircraft)의 슬롯. <b>번호 = 서브메시 = OBJ의 usemtl 순서.</b>
        /// 소방차와 같은 이유로 이름을 아는 곳은 여기 하나다 — 임포트 프로브와 검증기가 읽어
        /// 파일과 대조하고, 재질 배열(<c>scooperMaterials</c>)도 같은 순서다.
        ///
        ///   0 Body    선체·주익·날개 연결부·꼬리·보조 플로트        192 삼각형   ScooperColor
        ///   1 Light   동체 양쪽 밝은 띠·앞 창                         36          ScooperStripeColor
        ///   2 Dark    엔진·프로펠러·플로트 지지대·선체 바닥 용골       196          ScooperDarkColor
        ///   3 Beacon  꼬리 위 경광등                                   12          ScooperBeaconColor
        ///
        /// MTL의 색은 납품자의 미리보기용(빨간 소방차 견본)이고 실제 색은 팔레트가 정한다.
        /// </summary>
        public static readonly string[] ScooperSlotNames = { "Body", "Light", "Dark", "Beacon" };

        public bool Ready => bodyMaterial != null;

        /// <param name="fireTruckMesh">
        /// 소방차 메시 애셋. 게임에서는 FireGridRenderer의 인스펙터 참조가 들어오고,
        /// 프로브는 UnitModelImport.LoadTruckMesh()로 읽어 넘긴다. null이면 옛 상자다.
        /// </param>
        /// <param name="scooperAircraftMesh">
        /// 스쿠퍼 메시 애셋. 소방차와 같은 경로로 들어온다 — 게임에서는 FireGridRenderer의 인스펙터 참조,
        /// 프로브는 UnitModelImport.LoadScooperMesh(). null이면 임시 상자다.
        /// </param>
        public void Bind(FirePalette firePalette, Mesh fireTruckMesh = null, Mesh scooperAircraftMesh = null,
                         Mesh stationMesh = null)
        {
            // 재시작/불러오기로 다시 묶을 때도 앞 세션의 네이티브 자원을 남기지 않는다.
            Dispose();
            palette = firePalette;
            fireTruckMeshAsset = fireTruckMesh;
            scooperMeshAsset = scooperAircraftMesh;
            stationMeshAsset = stationMesh;
            if (palette == null) return;

            EnsureMaterials();
            EnsureModels();
        }

        /// <summary>
        /// 이 렌더러가 코드로 만든 메시·재질만 해제한다. 소방차 임포트 메시와 팔레트는
        /// 빌려 쓰는 애셋이므로 지우지 않는다. 씬 왕복과 Bind 양쪽에서 불러도 안전하다.
        /// </summary>
        public void Dispose()
        {
            outlineFrame.Clear();
            foreach (RenderTexture thumbnail in equipmentThumbnails.Values)
                if (thumbnail != null) { thumbnail.Release(); Release(thumbnail); }
            equipmentThumbnails.Clear();
            pendingEquipmentThumbnails.Clear();
            Release(thumbnailMaterial);
            thumbnailMaterial = null;
            var meshes = new HashSet<Mesh>();
            foreach (Model model in models.Values)
            {
                meshes.Add(model.body);
                meshes.Add(model.blades);
                meshes.Add(model.disc);
            }
            meshes.Add(truckModel?.mesh);
            meshes.Add(dozerModel?.mesh);
            meshes.Add(crewModel?.mesh);
            meshes.Add(helmetMesh);
            meshes.Add(scooperModel?.mesh);
            meshes.Add(splashMesh);
            meshes.Add(helipadMesh);
            meshes.Add(runwayMesh);
            helipadMesh = runwayMesh = null;
            foreach (Mesh mesh in meshes)
                if (mesh != null && mesh != fireTruckMeshAsset && mesh != scooperMeshAsset) Release(mesh);

            var materials = new HashSet<Material>
            {
                bodyMaterial, rotorMaterial, discMaterial, dozerMaterial, crewMaterial, helmetMaterial, splashMaterial, hoseMaterial,
            };
            if (truckMaterials != null)
                foreach (Material material in truckMaterials) materials.Add(material);
            if (scooperMaterials != null)
                foreach (Material material in scooperMaterials) materials.Add(material);
            if (stationMaterials != null)
                foreach (Material material in stationMaterials) materials.Add(material);
            if (airFacilityMaterials != null)
                foreach (Material material in airFacilityMaterials) materials.Add(material);
            airFacilityMaterials = null;
            // 선택 발광 복제본은 별도 소유 자원이다. 원본과 구분하되 한 번씩만 해제한다.
            foreach (Material material in materials)
                if (material != null) Release(material);

            crowd.Release();
            models.Clear();
            visuals.Clear();
            groundDraws.Clear();
            airDraws.Clear();
            truckModel = dozerModel = crewModel = scooperModel = null;
            helmetMesh = null;
            splashMesh = null;
            bodyMaterial = rotorMaterial = discMaterial = dozerMaterial = crewMaterial = helmetMaterial = splashMaterial = crewHoseMaterial = null;
            truckMaterials = null;
            scooperMaterials = null;
            stationMaterials = null;
            palette = null;
            fireTruckMeshAsset = null;
            scooperMeshAsset = null;
            stationMeshAsset = null;
        }

        private static void Release(UnityEngine.Object owned)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(owned);
            else UnityEngine.Object.DestroyImmediate(owned);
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
            EnsureScooperModel();

            yield return ("소방차", truckModel?.mesh);
            yield return ("불도저", dozerModel?.mesh);
            yield return ("대원분대", crewModel?.mesh);
            yield return ("탑승헬멧", helmetMesh);
            yield return ("스쿠퍼", scooperModel?.mesh);
            yield return ("물보라 원반", splashMesh);
            yield return ("헬기장", AirFacilityMesh(false));
            yield return ("활주로", AirFacilityMesh(true));

            foreach (KeyValuePair<AircraftKind, Model> pair in models)
            {
                string label = KindLabel(pair.Key);

                yield return ($"{label} 동체", pair.Value.body);
                yield return ($"{label} 날개", pair.Value.blades);
                yield return ($"{label} 원반", pair.Value.disc);
            }
        }

        /// <summary>진단 표에 찍히는 기종 이름. 한 곳에서만 정한다.</summary>
        private static string KindLabel(AircraftKind kind) => kind switch
        {
            AircraftKind.LightHeli => "경헬기",
            AircraftKind.MediumHeli => "중형헬기",
            AircraftKind.Seat => "SEAT",
            AircraftKind.Scooper => "스쿠퍼",
            _ => "LAT",
        };

        /// <summary>
        /// 기종·상태별로 어디에 얼마나 뜨는지. 배치 계산이 여기 한 곳에만 있으므로
        /// 진단도 같은 값을 읽는다 — 진단이 따로 계산하면 그건 다른 것을 재는 것이다.
        /// </summary>
        public string DescribePlacement(float cellSize, float minZoomCells,
                                        float tiltDegrees)
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine("기종      상태        고도(m)  띄움(m)  최저점-지표  동체바닥-지표  회전면지름");

            foreach (KeyValuePair<AircraftKind, Model> pair in models)
            {
                string label = KindLabel(pair.Key).PadRight(8);
                Model model = pair.Value;

                float lift = model.groundClearance * DisplayScale;
                float rotor = model.rotorRadius * 2f * DisplayScale;

                foreach (AircraftActivity activity in new[]
                         { AircraftActivity.Idle, AircraftActivity.Loading,
                           AircraftActivity.Scooping, AircraftActivity.Outbound })
                {
                    float altitude = AltitudeFor(activity);

                    // 최저점이 지표에서 얼마나 떨어지는지. 0이면 딱 닿고 음수면
                    // 묻힌 것이다. 동체 바닥은 그보다 위일 수 있다 — 고정익은
                    // 프로펠러가 더 아래로 내려오므로 동체가 떠서 선다.
                    float lowest = altitude + lift + model.lowestY * DisplayScale;
                    float bodyBottom = altitude + lift + model.body.bounds.min.y * DisplayScale;

                    text.AppendLine(string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        "{0}  {1,-10} {2,7:F1} {3,8:F1} {4,12:F2} {5,14:F2} {6,9:F1}m",
                        label, activity, altitude, lift, lowest, bodyBottom, rotor));
                }
            }

            // 지상 유닛. 경사면에서도 그 셀의 지표를 그대로 쓰므로 값이 같다.
            EnsureGroundModels();

            text.AppendLine();
            text.AppendLine("지상유닛   배율  띄움(m)  바닥-지표(m)   길이(m)  폭(m)  높이(m)");

            foreach ((string label, GroundModel ground) in GroundModels())
            {
                float lift = ground.groundClearance * ground.scale;
                float bottom = lift + ground.mesh.bounds.min.y * ground.scale;

                text.AppendLine(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "{0,-10} {1,4:F1} {2,7:F2} {3,13:F2} {4,9:F1} {5,6:F1} {6,7:F1}",
                    label, ground.scale, lift, bottom,
                    ground.mesh.bounds.size.z * ground.scale,
                    ground.mesh.bounds.size.x * ground.scale,
                    ground.mesh.bounds.size.y * ground.scale));
            }

            // 화면에서 실제로 갈리는지가 관건이다. 두 확대도에서 같이 본다.
            float span = minZoomCells * cellSize;
            float normal = NormalZoomCells * cellSize;

            text.AppendLine();
            text.AppendLine($"항공기 크기 — 최대확대 {minZoomCells:F0}셀 {span:F0}m · " +
                            $"일반줌 {NormalZoomCells:F0}셀 {normal:F0}m (1080p 세로)");
            text.AppendLine("기종      전폭(m)  최대/일반(px)   길이(m)  최대/일반(px)  " +
                            "회전면  개수  투영높이(px) 최대/일반");

            foreach (KeyValuePair<AircraftKind, Model> pair in models)
            {
                Model model = pair.Value;

                float wide = model.body.bounds.size.x * DisplayScale;
                float length = model.body.bounds.size.z * DisplayScale;
                float rotor = model.rotorRadius * 2f * DisplayScale;

                // 회전면이 화면에서 차지하는 세로 길이. 헬기 원반은 수평이라
                // 기울기의 sin, 프로펠러는 수직이라 cos이 곱해진다 — 같은 지름을
                // 그대로 적으면 프로펠러를 3.7배 크게 보고하는 셈이 된다.
                float tiltRad = tiltDegrees * Mathf.Deg2Rad;
                float projected = rotor * (model.propeller ? Mathf.Cos(tiltRad)
                                                           : Mathf.Sin(tiltRad));

                text.AppendLine(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "{0,-8} {1,7:F1} {2,6:F0}/{3,-6:F0} {4,9:F1} {5,6:F0}/{6,-6:F0} " +
                    "{7,6:F1} {8,5} {9,8:F0}/{10:F1}",
                    KindLabel(pair.Key), wide,
                    wide / span * 1080f, wide / normal * 1080f,
                    length,
                    length / span * 1080f, length / normal * 1080f,
                    rotor, model.rotorCount,
                    projected / span * 1080f, projected / normal * 1080f));
            }

            text.AppendLine();
            text.AppendLine($"지상유닛 크기 — 최대확대 {span:F0}m · 일반줌 {normal:F0}m 기준");

            foreach ((string label, GroundModel ground) in GroundModels())
            {
                float len = ground.mesh.bounds.size.z * ground.scale;
                float wide = ground.mesh.bounds.size.x * ground.scale;

                text.AppendLine($"  {label,-8} 길이 {len,5:F1}m " +
                                $"최대확대 {len / span * 1080f,4:F0}px · 일반줌 {len / normal * 1080f,4:F0}px " +
                                $"| 폭 {wide,4:F1}m 일반줌 {wide / normal * 1080f,4:F0}px");
            }

            // 대원은 덩어리 하나가 아니라 다섯이다. 분대 전체가 커도 사람 하나가
            // 1px이면 안 보인다 — 실제로 그래서 안 보였다.
            float person = CrewPersonWidth;

            text.AppendLine($"  {"└ 사람 하나",-8} 폭  {person,4:F1}m " +
                            $"최대확대 {person / span * 1080f,4:F0}px · " +
                            $"일반줌 {person / normal * 1080f,4:F1}px");

            return text.ToString();
        }

        /// <summary>진단이 기준으로 삼는 "일반 줌"(화면 세로 셀 수).</summary>
        private const float NormalZoomCells = 48f;

        /// <summary>
        /// 대원 한 명의 표시 폭(m). <see cref="EnsureGroundModels"/>가 넘기는 값과
        /// 같아야 하므로 여기 한 곳에서 정하고 양쪽이 받아 쓴다.
        /// </summary>
        private const float CrewPersonWidth = 2.2f;

        /// <summary>대원 대형의 표시 지름(m).</summary>
        private const float CrewSpread = 4.6f;

        /// <summary>대원 한 명의 표시 키(m). 소방차 높이 3.9m보다 낮아야 한다.</summary>
        private const float CrewPersonHeight = 3.2f;

        /// <summary>
        /// 탑승 표식(안전헬멧)의 밑동 반지름·높이(m).
        ///
        /// 지름 2.4m는 일반 줌(48셀 960m · 1080p, 1.125px/m)에서 2.7px다.
        /// 1px 아래로는 어떤 색을 써도 안 보이므로 이보다 작게는 못 잡는다.
        /// 소방차 폭이 3.75m라 표식이 차보다 넓어지지 않는 상한도 여기서 걸린다.
        /// </summary>
        private const float HelmetRadius = 1.2f;

        private const float HelmetHeight = 1.4f;

        /// <summary>
        /// 표식을 소방차에서 얼마나 밀어 놓나(m). 화면 기준 오른쪽·위다.
        ///
        /// 가로와 세로 오프셋은 카메라 방위를 따라간다. 높이는 지면 기준이다.
        ///
        /// Y는 차 지붕(3.9m) 위로 올린다. 안 올리면 차체에 가려 안 보인다.
        /// </summary>
        private static readonly Vector3 HelmetOffset = new(3.4f, 3.0f, 3.0f);

        private IEnumerable<(string label, GroundModel model)> GroundModels()
        {
            yield return ("소방차", truckModel);
            yield return ("불도저", dozerModel);
            yield return ("대원분대", crewModel);
        }

        /// <summary>
        /// 상태별 지표 위 높이(m). 그리기와 진단이 같은 값을 봐야 하므로
        /// 한 곳에서만 정한다 — 진단이 따로 계산하면 그건 다른 것을 재는 것이다.
        /// </summary>
        private static float AltitudeFor(AircraftActivity activity) => activity switch
        {
            // 재적재(Loading)는 기지 지상이다. 예전에는 이 갈래가 없어 순항
            // 고도로 떨어졌고, 판의 대부분을 기지에서 보내는 고정익이 활주로
            // 위 45m에 떠 있었다. 헬기도 물을 못 찾으면 이 상태로 기지에
            // 앉으므로 두 기종 모두 0이 맞다.
            AircraftActivity.Idle => 0f,
            AircraftActivity.Loading => 0f,
            AircraftActivity.Scooping => HoverAltitude,
            _ => CruiseAltitude,
        };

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
                UnitMeshes.BuildRotorDisc(20, 5.5f),
                new Vector3(0f, 1.7f, 0f), rotorRadius: 5.5f, rotorCount: 1);

            var tandem = new[]
            {
                new Vector3(0f, 0f, 5.5f),
                new Vector3(0f, 0.9f, -5.5f),
            };

            models[AircraftKind.MediumHeli] = Make(
                UnitMeshes.BuildTandemBody(15f, 3.6f, 3.4f),
                UnitMeshes.BuildRotorBlades(3, 6.5f, 0.5f, tandem),
                UnitMeshes.BuildRotorDisc(22, 6.5f, tandem),
                new Vector3(0f, 2.2f, 0f), rotorRadius: 6.5f, rotorCount: 2);

            EnsureFixedWingModels();
        }

        /// <summary>
        /// 고정익 두 기종. 헬기와도, 서로와도 갈려야 한다.
        ///
        /// ── 헬기와 갈리는 축 ──
        /// 위에서 헬기는 <b>원반</b>이고 고정익은 <b>십자</b>다. 진행 방향과
        /// 직각으로 지나는 긴 막대(주익)는 헬기에 없는 모양이라 확대도와 무관하게
        /// 갈린다. 크기로 가르려던 시도가 헬기 두 기종에서 이미 실패했다 —
        /// 일반 줌에서 30px 대 42px은 나란히 놓기 전에는 못 가른다.
        ///
        /// ── SEAT와 LAT을 가르는 축 ──
        /// 적재량이 3,000L 대 15,000L이다. 실기로 옮기면
        ///   SEAT — 에어트랙터 AT-802F급. 단발, 전폭 18m, 길이 11m
        ///   LAT  — C-130/MD-87급. 4발, 전폭 32m, 길이 28m
        /// 두 축을 같이 쓴다.
        ///   <b>크기</b>가 먼 쪽 단서다. 전폭 1.8배는 일반 줌에서 30px 대 54px이라
        ///   헬기 두 기종(30/42px)보다 훨씬 크게 갈린다.
        ///   <b>엔진 수</b>가 가까운 쪽 단서다. 주익에 나셀 넷이 얹힌 것과
        ///   맨 주익은 최대 확대에서 한눈에 다르다.
        /// 실기 치수를 그대로 쓰면 C-130은 전폭 40m라 표시 배율 1.5에서 60m —
        /// 최대 확대(화면 세로 120m) 화면을 반쯤 덮는다. 그래서 LAT은 적재량이
        /// 비슷한 MD-87쪽(전폭 32m)으로 잡았다.
        ///
        /// 프로펠러 원반은 갈리는 축에 넣지 않았다. 수직이라 기수 방향에 따라
        /// 사라진다 — 자세한 이유는 <see cref="UnitMeshes.BuildPropDisc"/>에 있다.
        /// </summary>
        private void EnsureFixedWingModels()
        {
            // SEAT — 단발. 프로펠러는 기수 끝에 하나뿐이라 나셀이 없다.
            const float SeatLength = 11f;
            var seatProp = new[] { new Vector3(0f, -SeatLength * 0.06f, SeatLength * 0.52f) };

            models[AircraftKind.Seat] = Make(
                UnitMeshes.BuildFixedWingBody(SeatLength, 1.6f, 1.8f,
                                              wingSpan: 18f, wingChord: 2.4f, wingAtZ: 0.55f,
                                              tailSpan: 6.5f, tailChord: 1.4f,
                                              nacelles: null,
                                              nacelleLength: 0f, nacelleWidth: 0f),
                UnitMeshes.BuildPropBlades(3, 1.5f, 0.3f, seatProp),
                UnitMeshes.BuildPropDisc(16, 1.5f, seatProp),
                Vector3.zero, rotorRadius: 1.5f, rotorCount: 1, propeller: true);

            // LAT — 4발. 나셀이 주익 앞전을 물고 앞으로 튀어나온다.
            const float LatLength = 28f;
            const float LatWingZ = 1.4f;
            const float LatWingChord = 3.6f;
            const float LatNacelleLength = 4.5f;

            // 주익 앞전보다 앞으로 나오게 놓는다. 위에서 보면 막대 하나에
            // 앞으로 튀어나온 혹 넷이라 엔진 수가 그대로 읽힌다.
            float nacelleZ = LatWingZ + LatWingChord * 0.5f;

            var latNacelles = new[]
            {
                new Vector3(-9.0f, -LatLength * 0.007f, nacelleZ),
                new Vector3(-4.4f, -LatLength * 0.007f, nacelleZ),
                new Vector3(4.4f, -LatLength * 0.007f, nacelleZ),
                new Vector3(9.0f, -LatLength * 0.007f, nacelleZ),
            };

            // 프로펠러는 나셀 앞에 선다. 지름 4m·간격 4.6m라 서로 닿지 않는다.
            var latProps = new Vector3[latNacelles.Length];
            for (int i = 0; i < latNacelles.Length; i++)
                latProps[i] = latNacelles[i] + new Vector3(0f, 0f, LatNacelleLength * 0.5f);

            models[AircraftKind.Lat] = Make(
                UnitMeshes.BuildFixedWingBody(LatLength, 3.4f, 3.6f,
                                              wingSpan: 32f, wingChord: LatWingChord,
                                              wingAtZ: LatWingZ,
                                              tailSpan: 12f, tailChord: 3f,
                                              nacelles: latNacelles,
                                              nacelleLength: LatNacelleLength,
                                              nacelleWidth: 1.6f),
                UnitMeshes.BuildPropBlades(4, 2f, 0.4f, latProps),
                UnitMeshes.BuildPropDisc(16, 2f, latProps),
                Vector3.zero, rotorRadius: 2f, rotorCount: 4, propeller: true);
        }

        private void EnsureGroundModels()
        {
            if (truckModel != null) return;

            // 실제 크기로 만든다. 셀이 20m이므로 소방차 8.5m는 셀의 0.43배다.
            // 헬기와 같은 표시 배율(1.5)을 그대로 쓴다 — 지상 유닛만 배율이
            // 다르면 나란히 있을 때 크기 관계가 어긋난다.
            //
            // 소방차만 애셋 메시다(BrigadeTanker_B · 682삼각형 · 슬롯 넷). 좌표 1 = 1m ·
            // 바닥 y=0 · 앞 +Z라 옛 상자 메시와 같은 자리에 같은 배율로 놓인다 —
            // groundClearance가 경계에서 나오므로(바닥이 0이면 띄움도 0) 따로 맞출 것이 없다.
            //
            // <b>애셋이 안 꽂혀 있으면 옛 상자로 그리고 경고한다.</b> 조용히 상자로
            // 돌아가는 것은 Validate Assets가 씬의 참조를 봐서 따로 잡는다 — 경고만으로는
            // 로그를 안 보는 날 놓친다. 이 프로젝트가 그것으로 여러 번 당했다.
            Mesh truckMesh = fireTruckMeshAsset;
            if (truckMesh == null)
            {
                Debug.LogWarning("[UnitModels] 소방차 메시 애셋(fireTruckMesh)이 안 꽂혀 있다. " +
                                 "옛 상자 메시로 그린다 — Tools > ProjectBushfire > Wire Unit Meshes를 돌릴 것.");
                truckMesh = UnitMeshes.BuildFireTruck(8.5f, 2.5f, 2.6f);
            }
            else if (truckMesh.subMeshCount != truckMaterials.Length)
            {
                Debug.LogWarning($"[UnitModels] 소방차 메시 서브메시 {truckMesh.subMeshCount}개 · " +
                                 $"슬롯 재질 {truckMaterials.Length}개 — 어긋난다. 앞의 것만 그린다.");
            }

            truckModel = MakeGround(truckMesh, truckMaterials, FireTruckSlotNames);

            dozerModel = MakeGround(
                UnitMeshes.BuildBulldozer(4.5f, 2.8f, 2.4f, 4.4f), dozerMaterial);

            // 대원만 배율이 다르다. 실제 치수(사람 0.55×1.7m 다섯이 3m 안)에
            // 표시 배율 1.5를 곱하면 사람 하나가 0.83m다. 일반 줌은 화면 세로
            // 48셀 = 960m이므로 1080p에서 1.125px/m — 사람 하나가 0.93px이고
            // 분대 전체가 6×4px이다. 그 크기에서는 아무것도 안 보인다.
            //
            // 그래서 여기 넘기는 것은 <b>표시 치수</b>이고 배율은 1.0이다.
            // 배율만 3배로 올리는 방법은 안 된다 — 폭과 키가 같이 커져 키 6m짜리
            // 사람이 되고, 대형까지 벌어져 다시 점 다섯으로 흩어진다.
            //
            // 값을 정한 근거 (소방차는 표시 12.75×3.75×3.9m)
            //   사람 폭 2.2m  — 일반 줌 2.5px. 1px 아래로는 어떤 색을 써도 안 보인다
            //   키 3.2m       — 소방차 높이 3.9m보다 낮다. 사람이 차보다 커 보이면 안 된다
            //   대형 4.6m     — 발자국 4.96×6.8m. 소방차 길이 12.75m의 절반이라
            //                   나란히 놓으면 여전히 대원 쪽이 작은 덩어리로 읽힌다
            crewModel = MakeGround(
                UnitMeshes.BuildCrewSquad(CrewSpread, CrewPersonWidth, CrewPersonHeight),
                crewMaterial, scale: 1f);

            helmetMesh = UnitMeshes.BuildCrewHelmet(HelmetRadius, HelmetHeight, 8);
        }

        /// <summary>
        /// 스쿠퍼 메시(애셋)와 물보라 원반을 처음 필요할 때 만든다.
        ///
        /// <b>애셋이 안 꽂혀 있으면 임시 상자로 그리고 경고한다.</b> 소방차와 같은 두 겹이다 — 조용히 상자로 돌아가는 것은
        /// Validate Assets가 씬 파일의 <c>scooperMesh:</c> 참조를 직접 읽어 따로 잡는다. 표시 배율은 소방차·헬기와 같은
        /// <see cref="DisplayScale"/>(1.5)이다 — 납품 메시는 배율을 굽지 않았다(전폭 28m → 화면 42m).
        /// </summary>
        private void EnsureScooperModel()
        {
            if (scooperModel != null || scooperMaterials == null) return;

            Mesh mesh = scooperMeshAsset;
            if (mesh == null)
            {
                Debug.LogWarning("[UnitModels] 스쿠퍼 메시 애셋(scooperMesh)이 안 꽂혀 있다. " +
                                 "임시 상자로 그린다 — Tools > ProjectBushfire > Wire Unit Meshes를 돌릴 것.");
                mesh = UnitMeshes.BuildPlaceholderBox(28f, 9f, 20f);
            }
            else if (mesh.subMeshCount != scooperMaterials.Length)
            {
                Debug.LogWarning($"[UnitModels] 스쿠퍼 메시 서브메시 {mesh.subMeshCount}개 · " +
                                 $"슬롯 재질 {scooperMaterials.Length}개 — 어긋난다. 앞의 것만 그린다.");
            }

            scooperModel = MakeGround(mesh, scooperMaterials, ScooperSlotNames);
            splashMesh ??= UnitMeshes.BuildRotorDisc(16, 1f);
        }

        private static GroundModel MakeGround(Mesh mesh, Material material,
                                              float scale = DisplayScale) =>
            MakeGround(mesh, new[] { material }, null, scale);

        private static GroundModel MakeGround(Mesh mesh, Material[] materials,
                                              string[] slotNames,
                                              float scale = DisplayScale) =>
            new()
            {
                mesh = mesh,
                materials = materials,
                slotNames = slotNames,
                groundClearance = -mesh.bounds.min.y,
                scale = scale,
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
            groundDraws.Clear();
            truckFootprints.Clear();

            float cellSize = config.CellSizeMeters;

            foreach (Unit unit in units)
            {
                if (unit.Lost) continue;
                if (unit is FireTruck { IsStored: true })
                {
                    if (visuals.TryGetValue(unit, out Visual parked)) parked.seen = true;
                    continue;
                }

                GroundModel model = unit switch
                {
                    FireTruck => truckModel,
                    Bulldozer => dozerModel,
                    CrewSquad { IsAboard: false } => crewModel,
                    _ => null,
                };

                if (model == null) continue;

                Vector2 simDrawn = InterpolatedPosition(unit);
                Visual visual = VisualFor(unit, deltaTime, simDrawn, InterpolationAlpha >= 0f ? 4f : 1f);

                // 대원은 사람 모델 다섯(B2 · 2026-12-15). 모델이 없으면 옛 상자.
                if (unit is CrewSquad walkingCrew && UseMeshyModels && CrowdModel.Get("firefighter") is CrowdModel firefighter)
                {
                    DrawFirefighters(walkingCrew, firefighter, visual, simDrawn, camera, terrain, cellSize, deltaTime, surfaceHeight);
                    continue;
                }

                // 좌측통행. 도로 위를 달리는 차량만 진행 방향 왼쪽으로 민다.
                //
                // 그리는 자리만 옮긴다 — 시뮬 좌표(unit.Position)는 어디에 물을
                // 뿌리느냐를 정하므로 흔들면 판 결과가 바뀐다. 경로선도 같은
                // RoadLanes를 쓰므로 차와 선이 같은 차선에 놓인다.
                //
                // 대원은 차량이 아니라 도보라 차선을 주지 않는다.
                Vector2 drawn = simDrawn;

                // 도시 지도는 우측통행이고 차가 서면 차선을 거둬 목표 지점에 정확히 선다(달리는 속도에 따라 · 2026-12-14).
                if (unit is FireTruck or Bulldozer)
                    drawn += RoadLanes.Offset(grid, config, simDrawn, visual.facing) * LaneScale(unit, grid);

                // 지표에 앉힌다. 원점이 몸통 한가운데라 바닥만큼 띄워야
                // 절반이 묻히지 않는다. 경사면에서도 그 셀의 지표를 그대로 쓴다.
                float groundY = surfaceHeight(drawn.x, drawn.y);
                float lift = model.groundClearance * model.scale;

                var local = new Vector3(drawn.x * cellSize,
                                        groundY + lift,
                                        drawn.y * cellSize);

                Vector3 world = terrain != null ? terrain.TransformPoint(local) : local;

                var matrix = Matrix4x4.TRS(world, Quaternion.Euler(0f, visual.heading, 0f),
                                           Vector3.one * model.scale);

                visual.lastDraw = matrix;
                visual.lastDrawnCell = drawn;
                if (unit is FireTruck hoseTruck)
                {
                    MeshyModel hoseBody = UseMeshyModels ? MeshyLibrary.Get(TruckModelId(hoseTruck)) : null;
                    Vector2 half = hoseBody != null ? new Vector2(hoseBody.sizeMeters.x, hoseBody.sizeMeters.z) * .5f * model.scale
                        : new Vector2(1.25f, hoseTruck.BodyLengthCells(config) * cellSize * .5f) * model.scale;
                    truckFootprints[hoseTruck] = (new Vector3(drawn.x * cellSize, groundY, drawn.y * cellSize), visual.heading, half);
                }
                visual.bodyWorldCenter = matrix.MultiplyPoint3x4(model.mesh.bounds.center);

                // 사다리차(2026-12-20) — 자른 차체 + 사다리 마디 + 받침다리를 펴기 진행도대로.
                if (unit is LadderTruck ladderTruck)
                {
                    Vector3 ladderGround = terrain != null ? terrain.TransformPoint(new Vector3(drawn.x * cellSize, groundY, drawn.y * cellSize))
                        : new Vector3(drawn.x * cellSize, groundY, drawn.y * cellSize);
                    var ladderPlacement = Matrix4x4.TRS(ladderGround, Quaternion.Euler(0f, visual.heading, 0f), Vector3.one * model.scale);
                    if (TryDrawLadderTruck(ladderTruck, ladderPlacement, camera, isSelected, terrain, config, grid, surfaceHeight, out Vector3 ladderCenter))
                    {
                        visual.bodyWorldCenter = ladderCenter;
                        continue;
                    }
                }

                // Meshy 모델(도시 다시 짓기 B1 · 2026-12-14) — 소방차 · 불도저. 모델 바닥이 0이라 띄우지 않는다.
                string meshyId = unit is FireTruck body ? TruckModelId(body) : unit is Bulldozer ? "bulldozer" : null;
                if (meshyId != null)
                {
                    Vector3 ground = terrain != null ? terrain.TransformPoint(new Vector3(drawn.x * cellSize, groundY, drawn.y * cellSize))
                        : new Vector3(drawn.x * cellSize, groundY, drawn.y * cellSize);
                    var placement = Matrix4x4.TRS(ground, Quaternion.Euler(0f, visual.heading, 0f), Vector3.one * model.scale);
                    if (TryDrawMeshy(meshyId, placement, camera, unit, isSelected, groundDraws, "몸통", out Vector3 bodyCenter))
                    {
                        visual.bodyWorldCenter = bodyCenter;
                        continue;
                    }
                }

                // 서브메시마다 한 번씩 넘긴다. 소방차는 슬롯 넷이라 드로우 넷이고,
                // 불도저·대원은 하나다. 유닛은 수십 개뿐이라 인스턴싱으로 묶을
                // 이유가 없다 — 실측 호출당 0.97µs, 소방차 6대 최대 24콜이면 0.023ms다.
                // 선택 발광은 슬롯마다 자기 색을 얹는다(Lit). Dark는 어두운 채라
                // 캡과 탱크 사이 간격이 선택해도 산다.
                int slots = Mathf.Min(model.mesh.subMeshCount, model.materials.Length);

                for (int slot = 0; slot < slots; slot++)
                {
                    Material material = Lit(model.materials[slot], isSelected, unit);
                    string slotName = model.slotNames != null && slot < model.slotNames.Length
                        ? model.slotNames[slot] : "";

                    groundDraws.Add(new DrawRecord(unit, "몸통", model.mesh, material, matrix,
                                                   slot, slotName));
                    Draw(model.mesh, material, matrix, camera, subMesh: slot);
                }
            }

            DrawPumperCrews(units, camera, terrain, config, grid, surfaceHeight, deltaTime);
            crowd.Flush(camera, 0);
            DrawCrewHelmets(units, camera, terrain, config, surfaceHeight);
            DrawSupplyHoses(camera, terrain, cellSize, surfaceHeight);

            // 이번 프레임에 못 본 유닛의 상태는 버린다. 소실된 유닛이 사전에
            // 계속 쌓이지 않게 한다. 항공·지상을 다 그린 뒤에 한 번만 부른다.
            Prune();
        }

        public void DrawGarageStations(IReadOnlyList<Bushfire.Game.FireStation> stations, Camera camera, Transform terrain,
                                       SimConfig config, System.Func<float, float, float> surfaceHeight)
        {
            if (!Ready || camera == null || stationMeshAsset == null || stationMaterials == null) return;

            float cellSize = config.CellSizeMeters;
            foreach (var station in stations)
            {
                if (station == null || !station.HasGarageFootprint) continue;
                Vector2 center = station.GarageBounds.center;
                if (MeshyLibrary.Get("station_garage") is MeshyModel garage && UseMeshyModels)
                {
                    float fit = station.GarageBounds.width * cellSize / Mathf.Max(.1f, garage.sizeMeters.x);
                    Vector2Int front = station.GarageFront;
                    Vector3 at = new(center.x * cellSize, surfaceHeight(center.x, center.y), center.y * cellSize);
                    var placement = terrain.localToWorldMatrix * Matrix4x4.TRS(at, Quaternion.LookRotation(new Vector3(front.x, 0f, front.y)), Vector3.one * fit);
                    if (TryDrawMeshy("station_garage", placement, camera, null, null, null, "차고", out _, station)) continue;
                }
                var matrix = terrain.localToWorldMatrix * GarageModelMatrix(station, stationMeshAsset.bounds, cellSize,
                                                                             surfaceHeight(center.x, center.y));
                int slots = Mathf.Min(stationMeshAsset.subMeshCount, stationMaterials.Length);
                for (int slot = 0; slot < slots; slot++)
                    DrawStationPart(station, stationMeshAsset, stationMaterials[slot], matrix, camera, slot);
            }
        }

        public void DrawAirStation(FireStation station, Camera camera, Transform terrain, SimConfig config,
                                   System.Func<float, float, float> surfaceHeight)
        {
            if (!Ready || camera == null || airFacilityMaterials == null) return;
            Vector2 center = station.SiteCenter;
            float cell = config.CellSizeMeters;
            (float high, float low) = AirDeckRange(station, surfaceHeight);
            var position = new Vector3(center.x * cell, high, center.y * cell);
            Quaternion turn = station.AirAxisIsHorizontal ? Quaternion.identity : Quaternion.Euler(0f, 90f, 0f);
            float length = station.AirAxisIsHorizontal ? station.AirFootprint.width : station.AirFootprint.height;
            float width = station.AirAxisIsHorizontal ? station.AirFootprint.height : station.AirFootprint.width;
            var matrix = terrain.localToWorldMatrix * Matrix4x4.TRS(position, turn,
                new Vector3(cell * length / 200f, 1f, cell * width / 100f));
            Mesh mesh = AirFacilityMesh(station.Kind == StationKind.Runway);
            // Meshy(2026-12-14) — 헬기장은 helibase 모델 하나, 활주로는 옛 활주로 바닥에 격납고(hangar)를 한쪽 끝 옆에 얹는다.
            if (UseMeshyModels && station.Kind != StationKind.Runway && MeshyLibrary.Get("helibase") is MeshyModel helibase)
            {
                // 실제 크기 × 장비 표시 배율(헬기와 같은 비) — 대지(12×12칸)에 맞춰 늘리면 H가 헬기의 일곱 배가 됐다(2026-12-14 캡처).
                // 헬기는 대지 가운데에서 한쪽(-along)에 선다(UnitManager.SpawnStationAircraft) — 그 자리는 옛 평평한 패드 그대로 두고, 건물은 반대쪽에.
                Vector3 beside = position + turn * Vector3.right * (length * cell * .28f);
                beside.y = high;   // 바닥판 위 — 땅 높이로 놓으면 비탈 자리에서 건물이 판 속에 묻혔다(2026-12-25)
                var pad = terrain.localToWorldMatrix * Matrix4x4.TRS(beside, turn * Quaternion.Euler(0f, -90f, 0f), Vector3.one * DisplayScale);
                TryDrawMeshy("helibase", pad, camera, null, null, null, "헬기장", out _, station);
                Heights?.NoteFacility(station.AirStationId, new Bounds(beside + Vector3.up * helibase.sizeMeters.y * .5f, Around(helibase.sizeMeters, !station.AirAxisIsHorizontal)));
            }
            if (UseMeshyModels && station.Kind == StationKind.Runway && MeshyLibrary.Get("hangar") is MeshyModel hangar)
            {
                Vector3 along = turn * Vector3.right, side = turn * Vector3.forward;
                Vector3 at = position + along * (length * cell * .32f) + side * (width * cell * .5f + hangar.sizeMeters.z * DisplayScale * .55f);
                at.y = surfaceHeight(center.x, center.y);
                var shed = terrain.localToWorldMatrix * Matrix4x4.TRS(at, turn * Quaternion.Euler(0f, 180f, 0f), Vector3.one * DisplayScale);
                TryDrawMeshy("hangar", shed, camera, null, null, null, "격납고", out _, station);
                Heights?.NoteFacility(station.AirStationId, new Bounds(at + Vector3.up * hangar.sizeMeters.y * .5f, Around(hangar.sizeMeters, station.AirAxisIsHorizontal)));
            }
            for (int slot = 0; slot < airFacilityMaterials.Length; slot++)
            {
                Matrix4x4 placement = slot == 0
                    ? matrix * Matrix4x4.Scale(new Vector3(1f, Mathf.Max(1f, (high - low) / 3f), 1f))
                    : matrix;
                DrawStationPart(station, mesh, airFacilityMaterials[slot], placement, camera, slot);
            }
        }

        /// <summary>모델 크기(m)를 놓인 방향의 상자 크기로 — alongX면 모델의 가로가 지도 가로다.</summary>
        private static Vector3 Around(Vector3 size, bool alongX) => alongX ? size : new Vector3(size.z, size.y, size.x);

        private void DrawStationPart(FireStation station, Mesh mesh, Material material, Matrix4x4 matrix, Camera camera, int slot)
        {
            if (mesh == null || material == null) return;
            Draw(mesh, material, matrix, camera, subMesh: slot);
            StationDrawAudit?.Add((station, mesh, material, matrix, slot));
        }

        internal static (float high, float low) AirDeckRange(FireStation station, System.Func<float, float, float> surfaceHeight)
        {
            float high = float.NegativeInfinity, low = float.PositiveInfinity;
            RectInt footprint = station.AirFootprint;
            for (int y = footprint.yMin; y <= footprint.yMax; y++)
                for (int x = footprint.xMin; x <= footprint.xMax; x++)
                {
                    float surface = surfaceHeight(x, y);
                    high = Mathf.Max(high, surface);
                    low = Mathf.Min(low, surface);
                }
            return (high, low);
        }

        public static Matrix4x4 GarageModelMatrix(Bushfire.Game.FireStation station, Bounds meshBounds,
                                                    float cellSize, float groundHeight)
        {
            float scale = Bushfire.Game.FireStation.GarageModelScale(cellSize);
            Vector2 center = station.GarageBounds.center;
            Vector2Int front = station.GarageFront;
            var heading = Quaternion.LookRotation(new Vector3(front.x, 0f, front.y));
            var local = new Vector3(center.x * cellSize, groundHeight - meshBounds.min.y * scale, center.y * cellSize);
            local -= heading * new Vector3(meshBounds.center.x, 0f, meshBounds.center.z) * scale;
            return Matrix4x4.TRS(local, heading, Vector3.one * scale);
        }

        /// <summary>
        /// 대원을 태운 소방차에 안전헬멧 표식을 얹는다.
        ///
        /// 탑승 중에는 대원 몸통을 안 그리므로, 화면에서 "이 차에 대원이 탔다"를
        /// 읽을 방법이 없었다. 표식은 <b>대원이 아니라 차</b> 쪽에 붙는다 —
        /// 대원을 안 그린다는 규칙은 그대로 두고 차에 배지를 다는 것이다.
        ///
        /// 어느 차에 붙일지는 <see cref="CrewSquad.Carrier"/>가 정한다. 분대가
        /// 여럿이면 차마다 다르므로 선두 차만 보면 안 된다.
        ///
        /// 자리는 그 차가 <b>실제로 그려진</b> 셀에서 낸다. 여기서 차선 보정을
        /// 다시 계산하면 차와 표식이 서로 다른 차선에 놓인다.
        /// </summary>
        private void DrawCrewHelmets(IReadOnlyList<Unit> units, Camera camera,
                                     Transform terrain, SimConfig config,
                                     System.Func<float, float, float> surfaceHeight)
        {
            if (helmetMesh == null || helmetMaterial == null) return;

            float cellSize = config.CellSizeMeters;

            foreach (Unit unit in units)
            {
                if (unit is not CrewSquad { Lost: false, IsAboard: true } crew) continue;

                FireTruck carrier = crew.Carrier;
                if (carrier == null || carrier.Lost || carrier.IsStored) continue;
                if (!visuals.TryGetValue(carrier, out Visual visual)) continue;

                Vector2 drawn = visual.lastDrawnCell;
                float groundY = surfaceHeight(drawn.x, drawn.y);

                var local = new Vector3(drawn.x * cellSize, groundY, drawn.y * cellSize);
                Vector3 world = terrain != null ? terrain.TransformPoint(local) : local;
                Vector3 right = Vector3.ProjectOnPlane(camera.transform.right, Vector3.up).normalized;
                world += right * HelmetOffset.x + Vector3.up * HelmetOffset.y
                       + Vector3.Cross(right, Vector3.up) * HelmetOffset.z;
                var matrix = Matrix4x4.TRS(world, Quaternion.identity, Vector3.one);

                groundDraws.Add(new DrawRecord(crew, "헬멧", helmetMesh, helmetMaterial, matrix));
                Draw(helmetMesh, helmetMaterial, matrix, camera);
            }
        }

        private static Model Make(Mesh body, Mesh blades, Mesh disc, Vector3 rotorOffset,
                                  float rotorRadius, int rotorCount, bool propeller = false)
        {
            // 로터·프로펠러는 그릴 때 rotorOffset만큼 옮겨 얹으므로, 최저점을 잴
            // 때도 같이 옮겨서 재야 한다. 메시 경계를 그대로 쓰면 헬기 로터가
            // 동체 한가운데 있는 것으로 계산된다.
            float lowest = Mathf.Min(
                body.bounds.min.y,
                Mathf.Min(blades.bounds.min.y, disc.bounds.min.y) + rotorOffset.y);

            return new Model
            {
                lowestY = lowest,
                body = body,
                blades = blades,
                disc = disc,
                rotorOffset = rotorOffset,
                rotorRadius = rotorRadius,
                rotorCount = rotorCount,
                propeller = propeller,

                // 접히는 축은 회전면 안의 두 축이다. 헬기 로터는 수평(XZ),
                // 프로펠러는 수직(XY)이라 남는 두께 축이 서로 다르다.
                bladeFoldAxes = propeller ? new Vector3(1f, 1f, 0f)
                                          : new Vector3(1f, 0f, 1f),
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
            airFacilityMaterials = new[]
            {
                Opaque(lit, "AirFacilityDeck", palette.StationBayDoorColor),
                Opaque(lit, "AirFacilityBuilding", palette.StationWallColor),
                Opaque(lit, "AirFacilityPaint", palette.FireStationColor),
            };
            if (stationMeshAsset != null)
            {
                stationMaterials = new[]
                {
                    Opaque(lit, "StationRoof", palette.StationRoofColor),
                    Opaque(lit, "StationWall", palette.StationWallColor),
                    Opaque(lit, "StationBayDoor", palette.StationBayDoorColor),
                    Opaque(lit, "StationTrim", palette.StationTrimColor),
                };
            }

            // 순서가 곧 서브메시 번호다 — FireTruckSlotNames와 같은 순서.
            // 이름 "UnitTruck"은 그대로 둔다. 진단 표의 「재질」 열이 이 이름으로
            // 옛 실측과 이어진다.
            truckMaterials = new[]
            {
                Opaque(lit, "UnitTruck", palette.FireTruckColor),                // 0 Body
                Opaque(lit, "UnitTruckMetal", palette.FireTruckMetalColor),      // 1 Light
                Opaque(lit, "UnitTruckChassis", palette.FireTruckChassisColor),  // 2 Dark
                Opaque(lit, "UnitTruckBeacon", palette.FireTruckBeaconColor),    // 3 Beacon
            };

            // 순서가 곧 서브메시 번호다 — ScooperSlotNames와 같은 순서.
            scooperMaterials = new[]
            {
                Opaque(lit, "UnitScooper", palette.ScooperColor),                // 0 Body
                Opaque(lit, "UnitScooperStripe", palette.ScooperStripeColor),    // 1 Light
                Opaque(lit, "UnitScooperDark", palette.ScooperDarkColor),        // 2 Dark
                Opaque(lit, "UnitScooperBeacon", palette.ScooperBeaconColor),    // 3 Beacon
            };

            // 물보라는 반투명이다. 알파는 그릴 때 거리에 따라 곱한다(Draw의 alpha).
            splashMaterial = Transparent(lit, "UnitScooperSplash", palette.ScooperSplashColor);

            dozerMaterial = Opaque(lit, "UnitDozer", palette.BulldozerColor);
            crewMaterial = Opaque(lit, "UnitCrew", palette.CrewSquadColor);
            helmetMaterial = Opaque(lit, "UnitCrewHelmet", palette.CrewHelmetColor);
            rotorMaterial = Opaque(lit, "UnitRotor", palette.AircraftRotorColor);
            hoseMaterial = Opaque(lit, "UnitLadderHose", palette.LadderSupplyHoseColor);
            crewHoseMaterial = Opaque(lit, "UnitCrewHose", palette.CrewHoseColor);
            discMaterial = Transparent(lit, "UnitRotorDisc", palette.AircraftRotorDiscColor);
        }

        /// <summary>
        /// 선택은 장비 색을 안 바꾼다(2026-12-15) — 발치의 파란 원과 얇은 파란 외곽선(<see cref="DrawOccludedOutlines"/>)으로만 알린다.
        /// 예전에는 자기 색을 1.6배로 더해 빛나게 했는데 텍스처 모델은 통째로 하얗게 떴다. 부르는 곳은 그대로 두고 원래 재질을 돌려준다.
        /// </summary>
        private static Material Lit(Material baseMaterial, System.Func<Unit, bool> isSelected, Unit unit) => baseMaterial;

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

            airDraws.Clear();
            splashSeconds += Mathf.Max(0f, deltaTime);   // 물보라 맥동 — 표시 시계(일시정지면 멈춘다 · 2026-12-14)

            float cellSize = config.CellSizeMeters;

            foreach (Aircraft craft in aircraft)
            {
                if (craft.Lost) continue;

                // 스쿠퍼는 로터·프로펠러 원반 대신 애셋 메시(슬롯 넷)와 수면 물보라를 그린다.
                if (craft.IsScooper)
                {
                    DrawScooper(craft, aircraft, camera, terrain, config, deltaTime, surfaceHeight, isSelected);
                    continue;
                }

                if (!models.TryGetValue(craft.Kind, out Model model)) continue;

                Visual visual = VisualFor(craft, deltaTime, config);

                // 기본은 도는 상태다. 헬기는 착륙장에서만 내려앉으므로 그 밖에서는
                // 늘 로터가 돌고 있다. 예전에는 Idle이면 멈춘 날개를 그렸는데,
                // Idle은 "명령 없이 떠 있음"까지 포함해서 반대로 나왔다.
                //
                // 보이는 것의 애니메이션이라 게임 배속과 무관해야 한다.
                // Time.deltaTime을 쓰면 일시정지에서 로터가 얼어붙는다.
                float spinTarget = ParkedAtPad(craft) ? 0f : 1f;
                visual.spin = Mathf.MoveTowards(visual.spin, spinTarget, deltaTime * SpinRate);

                // 기체끼리 겹쳐 보이지 않게 그리는 자리만 살짝 민다.
                //
                // 시뮬 좌표는 건드리지 않는다 — 헬기가 어디 있느냐는 물을 어디
                // 붓느냐를 정하므로 그걸 흔들면 판 결과가 바뀐다. 겹쳐 보이는 것은
                // 화면 문제라 화면에서 푼다. 미는 양은 1.5셀로 묶어 클릭 지점과
                // 크게 어긋나지 않게 했다.
                (Vector2 drawPosition, float bellyY) = PlaceAircraft(craft, aircraft, config, deltaTime, surfaceHeight, visual, HalfSpan(craft.Kind));

                // 착륙했을 때 동체 바닥이 지표에 닿게 띄운다. 안 띄우면 원점이
                // 동체 한가운데라 절반이 땅에 묻힌다.
                float lift = model.groundClearance * DisplayScale;

                var local = new Vector3(drawPosition.x * cellSize,
                                        bellyY + lift,
                                        drawPosition.y * cellSize);

                Vector3 world = terrain != null ? terrain.TransformPoint(local) : local;
                Quaternion rotation = Quaternion.Euler(0f, visual.heading, 0f);
                Vector3 scale = Vector3.one * DisplayScale;

                Matrix4x4 matrix = Matrix4x4.TRS(world, rotation, scale);
                visual.lastDraw = matrix;
                visual.lastDrawnCell = drawPosition;
                visual.bodyWorldCenter = matrix.MultiplyPoint3x4(model.body.bounds.center);

                string meshyAir = craft.Kind switch
                {
                    AircraftKind.LightHeli or AircraftKind.MediumHeli => "firefighting_helicopter",
                    AircraftKind.Seat => "seat_plane",
                    AircraftKind.Lat => "large_air_tanker",
                    _ => null,
                };
                if (meshyAir != null)
                {
                    Vector3 hull = terrain != null ? terrain.TransformPoint(local - Vector3.up * lift) : local - Vector3.up * lift;
                    if (TryDrawMeshy(meshyAir, Matrix4x4.TRS(hull, rotation, scale), camera, craft, isSelected, airDraws, "동체", out Vector3 airCenter))
                    {
                        visual.bodyWorldCenter = airCenter;
                        continue;
                    }
                }

                Material material = Lit(bodyMaterial, isSelected, craft);

                airDraws.Add(new DrawRecord(craft, "동체", model.body, material, matrix));
                Draw(model.body, material, matrix, camera);

                // 로터는 동체 위에, 프로펠러는 메시 안의 허브 자리에 그대로 얹는다.
                Matrix4x4 rotorMatrix = matrix * Matrix4x4.Translate(model.rotorOffset);

                // 멈춘 날개와 도는 원반을 서로 반대로 흐리며 바꾼다.
                // 한쪽을 딱 끄고 다른 쪽을 딱 켜면 툭 끊긴다.
                // 날개는 불투명 재질이라 알파를 줘도 안 먹는다. 처음에 알파로
                // 흐리려다 "전환 내내 날개가 그대로 서 있는" 그림이 나왔다.
                // 대신 크기를 접는다 — 불투명이어도 확실히 사라진다.
                if (visual.spin < 0.995f)
                {
                    float fold = 1f - visual.spin;
                    Vector3 axes = model.bladeFoldAxes;
                    var foldScale = new Vector3(Mathf.Lerp(1f, fold, axes.x),
                                                Mathf.Lerp(1f, fold, axes.y),
                                                Mathf.Lerp(1f, fold, axes.z));

                    Matrix4x4 bladeMatrix = rotorMatrix * Matrix4x4.Scale(foldScale);

                    airDraws.Add(new DrawRecord(craft, "날개", model.blades,
                                                rotorMaterial, bladeMatrix));
                    Draw(model.blades, rotorMaterial, bladeMatrix, camera);
                }

                if (visual.spin > 0.005f)
                {
                    airDraws.Add(new DrawRecord(craft, "원반", model.disc,
                                                discMaterial, rotorMatrix));
                    Draw(model.disc, discMaterial, rotorMatrix, camera, visual.spin);
                }
            }

            // 정리는 지상까지 다 그린 뒤에 한다. 여기서 하면 아직 안 그린
            // 지상 유닛이 "이번 프레임에 못 본 것"으로 잘려 나간다.
        }

        /// <summary>
        /// 스쿠퍼 하나를 그린다.
        ///
        /// <b>고도</b> — 기지(Idle · Loading)는 0, 급수 구간에 가까워지거나 수면을 스치는 동안은 수면 위 <see cref="SkimAltitude"/>,
        /// 나머지는 순항 고도다. 목표 고도로 <see cref="ClimbRate"/>의 속도로 부드럽게 오르내린다(실시간 — 배속과 무관해야
        /// 보이는 애니메이션이 일시정지에서 얼어붙지 않는다). 다 차면 시뮬이 활주를 끝내므로(<c>Aircraft.IsSkimming</c> 거짓)
        /// 저절로 다시 오른다.
        ///
        /// <b>물보라</b> — 수면을 스치는 동안만, 선체 아래에서 뒤로 번지는 납작한 반투명 원반 다섯 개다(뒤로 갈수록 커지고
        /// 옅어진다). 색은 팔레트의 <c>ScooperSplashColor</c>. 그 이상의 연출은 넣지 않았다.
        ///
        /// 스치는 동안은 겹침 회피 밀기(<c>Separation</c>)를 안 건다 — 하천 위를 정확히 따라가야 한다.
        /// </summary>
        private void DrawScooper(Aircraft craft, IReadOnlyList<Aircraft> all, Camera camera,
                                 Transform terrain, SimConfig config, float deltaTime,
                                 System.Func<float, float, float> surfaceHeight,
                                 System.Func<Unit, bool> isSelected)
        {
            EnsureScooperModel();
            if (scooperModel == null) return;

            Visual visual = VisualFor(craft, deltaTime, config);

            float cellSize = config.CellSizeMeters;
            (Vector2 drawPosition, float bellyY) = PlaceAircraft(craft, all, config, deltaTime, surfaceHeight, visual, HalfSpan(craft.Kind));
            float lift = scooperModel.groundClearance * scooperModel.scale;

            var local = new Vector3(drawPosition.x * cellSize,
                                    bellyY + lift,
                                    drawPosition.y * cellSize);

            Vector3 world = terrain != null ? terrain.TransformPoint(local) : local;
            Quaternion rotation = Quaternion.Euler(0f, visual.heading, 0f);
            var matrix = Matrix4x4.TRS(world, rotation, Vector3.one * scooperModel.scale);

            visual.lastDraw = matrix;
            visual.lastDrawnCell = drawPosition;
            visual.bodyWorldCenter = matrix.MultiplyPoint3x4(scooperModel.mesh.bounds.center);

            // Meshy 스쿠퍼(2026-12-14) — 있으면 그것을, 없으면 애셋 메시 슬롯 넷.
            Vector3 hullAt = terrain != null ? terrain.TransformPoint(local - Vector3.up * lift) : local - Vector3.up * lift;
            bool meshyScooper = TryDrawMeshy("scooper_plane", Matrix4x4.TRS(hullAt, rotation, Vector3.one * DisplayScale), camera, craft, isSelected,
                airDraws, "몸통", out Vector3 scooperCenter);
            if (meshyScooper) visual.bodyWorldCenter = scooperCenter;
            // 서브메시마다 한 번씩 — 소방차와 같다. 선택 발광은 슬롯마다 자기 색을 얹는다.
            int slots = meshyScooper ? 0 : Mathf.Min(scooperModel.mesh.subMeshCount, scooperModel.materials.Length);
            for (int slot = 0; slot < slots; slot++)
            {
                Material material = Lit(scooperModel.materials[slot], isSelected, craft);
                string slotName = scooperModel.slotNames != null && slot < scooperModel.slotNames.Length
                    ? scooperModel.slotNames[slot] : "";

                airDraws.Add(new DrawRecord(craft, "몸통", scooperModel.mesh, material, matrix, slot, slotName));
                Draw(scooperModel.mesh, material, matrix, camera, subMesh: slot);
            }

            // 물보라 — 수면을 스치는 동안만, 그리고 이미 수면 가까이 내려온 뒤에만(내려오는 도중에는 공중이다).
            if (!craft.IsSkimming || visual.altitude > SkimAltitude + 6f) return;

            float surfaceY = world.y - visual.altitude - lift + SplashLift;
            Vector3 back = -(rotation * Vector3.forward);
            float pulse = splashSeconds * SplashPulseRate;

            for (int i = 0; i < SplashDiscs; i++)
            {
                float t = i / (float)SplashDiscs;
                Vector3 at = new Vector3(world.x, surfaceY, world.z) + back * (i * SplashSpacing);

                float radius = (SplashRadius + SplashGrowth * i) * (1f + 0.1f * Mathf.Sin(pulse + i * 1.7f));
                var discMatrix = Matrix4x4.TRS(at, Quaternion.identity, new Vector3(radius, 1f, radius));

                airDraws.Add(new DrawRecord(craft, "물보라", splashMesh, splashMaterial, discMatrix));
                Draw(splashMesh, splashMaterial, discMatrix, camera, SplashOpacity * (1f - t));
            }
        }

        // ── 항공기를 그릴 자리와 높이 ─────────────────────────────────────

        /// <summary>도시 위 높이 계산기(2026-12-25) — 있으면 건물 · 다리 · 나무를 피해 난다. 없으면(숲 지도 · 옛 검사) 옛 규칙(순항 45m 고정).</summary>
        public AirHeights Heights { get; set; }

        /// <summary>날개 · 로터 끝까지의 반폭(m) — 부딪침을 볼 때 쓴다.</summary>
        internal static float HalfSpan(AircraftKind kind) => kind switch
        {
            AircraftKind.Lat => 30f,
            AircraftKind.Scooper => 14f,
            _ => 9f,
        };

        /// <summary>한 프레임에 오르내릴 수 있는 높이 — 나아간 거리의 이만큼 + 초당 이만큼(m).</summary>
        private const float ClimbPerMeter = .45f, ClimbPerSecond = 20f;

        /// <summary>
        /// 항공기를 그릴 자리(칸)와 바닥 높이(지형 좌표 y). 시뮬 좌표는 안 건드린다.
        /// 도시에서는 <see cref="AirHeights"/>를 따르고 틱 사이를 이어 그린다(전에는 틱마다 146~400m씩 뛰었다).
        /// </summary>
        private (Vector2 at, float bellyY) PlaceAircraft(Aircraft craft, IReadOnlyList<Aircraft> all, SimConfig config, float deltaTime,
                                                         System.Func<float, float, float> surfaceHeight, Visual visual, float half)
        {
            if (Heights == null) return PlaceAircraftFlat(craft, all, config, deltaTime, surfaceHeight, visual);
            Heights.Refresh();
            float cell = config.CellSizeMeters;
            bool parked = craft.AtBase && craft.Activity is AircraftActivity.Idle or AircraftActivity.Loading;
            bool scooping = craft.Activity == AircraftActivity.Scooping;
            bool homing = craft.Activity == AircraftActivity.Returning;
            Vector2 sim = AircraftPosition(craft, config);

            // 물 푸는 자리가 물가에 붙어 있으면 그림만 강 안쪽으로 — 다가가며 조금씩, 떠나며 조금씩.
            Vector2 wantedShift = Vector2.zero;
            if (scooping) wantedShift = WaterShift(craft, visual, sim, half);
            float moved = float.IsNaN(visual.airY) ? 0f : Vector2.Distance(sim, visual.airAt) * cell;
            visual.waterShift = Vector2.MoveTowards(visual.waterShift, wantedShift, (moved * .3f + deltaTime * 6f) / cell);

            // 낮은 자리에 가까우면 겹침 회피로 옆으로 안 민다(패드 · 물 위를 정확히).
            float lowDistance = float.MaxValue, lowY = 0f;
            if (homing || parked) { lowDistance = Vector2.Distance(sim, craft.HomePosition) * cell; lowY = craft.HomeStation != null ? AirDeckRange(craft.HomeStation, surfaceHeight).high : surfaceHeight(craft.HomePosition.x, craft.HomePosition.y); }
            else if (scooping)
            {
                Vector2 water = craft.WaterPoint + visual.shiftWanted;
                lowDistance = craft.IsSkimming ? 0f : Mathf.Max(0f, Vector2.Distance(sim + visual.waterShift, water) * cell - 2f);
                Vector2 under = craft.IsSkimming ? sim + visual.waterShift : water;
                lowY = Heights.GroundUnder(under, half, true) + (craft.IsScooper ? SkimAltitude : HoverAltitude);
            }
            float apart = parked ? 0f : Mathf.Clamp01(lowDistance / 120f);
            Vector2 at = sim + visual.waterShift + Separation(craft, all, config.UnitSpacingCells, deltaTime, visual) * apart;

            float cruise = Heights.Cruise(at);
            float wanted = lowDistance < float.MaxValue ? Mathf.Min(cruise, lowY + AirHeights.Glide(lowDistance)) : cruise;
            float y = float.IsNaN(visual.airY) ? wanted : Mathf.MoveTowards(visual.airY, wanted, moved * ClimbPerMeter + deltaTime * ClimbPerSecond);
            // 낮게 나는 동안에는 가까운 것들 위로(기지에 서 있을 때는 빼고).
            if (y < cruise - 1f && Vector2.Distance(sim, craft.HomePosition) >= .5f)
                y = Mathf.Max(y, Mathf.Min(cruise, Heights.Floor(at, half, craft.HomeStation?.AirFootprint ?? default)));

            visual.airY = y;
            visual.airAt = sim;
            visual.altitude = y - surfaceHeight(at.x, at.y);
            return (at, y);
        }

        /// <summary>항공기의 틱 사이 자리(칸 · 겹침 회피 전).</summary>
        public Vector2 AircraftPosition(Aircraft craft, SimConfig config)
        {
            if (Heights == null || InterpolationAlpha < 0f) return craft.Position;
            float alpha = Mathf.Clamp01(InterpolationAlpha);
            Vector2 at = craft.InterpolatedPosition(alpha, config);
            if (!craft.ScoopsWater || craft.DropSerial == 0) return at;
            // 헬기는 물을 붓는 동안 그 자리에 떠 있다가 떠난다 — 시뮬은 붓자마자 초속 480m로 강에 가 있어 붓는 모습이 안 보였다.
            // 그림만 늦게 떠나고, 물을 푸는 동안(1배속 24초) 따라잡는다.
            float since = (craft.TickSerial - craft.LastDropTick + alpha) * config.TickInterval;
            float stay = 1f - Mathf.SmoothStep(0f, 1f, (since - DropHoverSimSeconds) / DropCatchUpSimSeconds);
            return stay > 0f ? Vector2.Lerp(at, craft.LastDropPoint, stay) : at;
        }

        /// <summary>물을 부은 헬기가 그 자리에 머무는 · 이어서 시뮬 자리를 따라잡는 시간(시뮬 초 — 1배속 실제로는 3배).</summary>
        private const float DropHoverSimSeconds = .35f, DropCatchUpSimSeconds = 1.2f;

        private Vector2 WaterShift(Aircraft craft, Visual visual, Vector2 sim, float half)
        {
            Vector2 key = craft.WaterPoint;
            ScoopRun run = craft.CurrentScoopRun;
            if (visual.shiftKey != key)
            {
                visual.shiftKey = key;
                if (craft.IsScooper) visual.runShift = Heights.RunShift(run.start, run.end, half + 12f);
                else visual.shiftWanted = Heights.WaterShift(key, half + 12f);
            }
            if (!craft.IsScooper) return visual.shiftWanted;
            Vector2 along = run.end - run.start;
            Vector2 side = new Vector2(-along.y, along.x).normalized;
            float t = craft.IsSkimming ? Mathf.Clamp01(Vector2.Dot(sim - run.start, along) / Mathf.Max(1e-4f, along.sqrMagnitude)) : 0f;
            return visual.shiftWanted = side * AirHeights.ShiftAt(visual.runShift, t);
        }

        /// <summary>옛 규칙 — 상태마다 정해진 높이(기지 0 · 물 푸기 8m · 스치기 2m · 나머지 45m), 틱 자리 그대로.</summary>
        private (Vector2 at, float bellyY) PlaceAircraftFlat(Aircraft craft, IReadOnlyList<Aircraft> all, SimConfig config, float deltaTime,
                                                             System.Func<float, float, float> surfaceHeight, Visual visual)
        {
            if (craft.IsScooper)
            {
                bool onGround = craft.Activity is AircraftActivity.Idle or AircraftActivity.Loading;
                bool low = craft.IsSkimming || craft.ScoopEntryDistance < DescentLeadCells;
                float wanted = onGround ? 0f : low ? SkimAltitude : CruiseAltitude;
                visual.altitude = float.IsNaN(visual.altitude) ? wanted : Mathf.MoveTowards(visual.altitude, wanted, deltaTime * ClimbRate);
            }
            else visual.altitude = AltitudeFor(craft.Activity);
            Vector2 at = craft.IsScooper && craft.IsSkimming
                ? craft.Position
                : craft.Position + Separation(craft, all, config.UnitSpacingCells, deltaTime, visual);
            return (at, AircraftGround(craft, at, surfaceHeight) + visual.altitude);
        }

        /// <summary>물이 떨어지기 시작하는 곳 — 마지막으로 그린 동체 바닥의 높이(세계 y)와 겹침 회피로 옆으로 밀린 양(칸).</summary>
        internal bool TryAircraftBelly(Aircraft craft, out float bellyY, out Vector2 nudge)
        {
            bellyY = 0f;
            nudge = default;
            if (!visuals.TryGetValue(craft, out Visual visual) || float.IsNaN(visual.altitude) || visual.lastDraw == Matrix4x4.identity) return false;
            bellyY = visual.lastDraw.m13;
            nudge = float.IsNaN(visual.airY) ? visual.nudge : visual.lastDrawnCell - visual.airAt;
            return true;
        }

        /// <summary>물보라 원반 개수. 선체 아래에서 뒤로 줄지어 번진다.</summary>
        private const int SplashDiscs = 5;

        /// <summary>원반 사이 간격(m). 표시 선체 길이 30m의 한 부분 안에서 이어져 한 덩어리 물보라로 읽힌다.</summary>
        private const float SplashSpacing = 7f;

        /// <summary>맨 앞 원반 반지름(m)과 뒤로 갈 때마다 커지는 양(m).</summary>
        private const float SplashRadius = 4f;
        private const float SplashGrowth = 2.2f;

        /// <summary>맨 앞 원반의 불투명도. 뒤로 갈수록 선형으로 옅어진다.</summary>
        private const float SplashOpacity = 0.7f;

        /// <summary>수면에서 물보라를 띄우는 높이(m). 0이면 물 셀과 같은 면에서 깜빡거린다(z-파이팅).</summary>
        private const float SplashLift = 0.5f;

        /// <summary>물보라 크기가 출렁이는 속도(라디안/초). 실시간.</summary>
        private const float SplashPulseRate = 13f;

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
                // IReadOnlyList에는 IndexOf가 없다. 기체는 많아야 수십이라
                // 훑어도 싸다.
                int self = 0;
                for (int i = 0; i < all.Count; i++)
                    if (ReferenceEquals(all[i], craft)) { self = i; break; }

                for (int index = 0; index < all.Count; index++)
                {
                    Aircraft other = all[index];
                    if (ReferenceEquals(other, craft) || other.Lost) continue;

                    Vector2 away = craft.Position - other.Position;
                    float distance = away.magnitude;
                    if (distance >= spacing) continue;

                    Vector2 direction = distance > 0.001f
                        ? away / distance
                        : DegenerateDirection(self, index);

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
        /// 두 기체가 <b>정확히</b> 겹쳤을 때 밀 방향. 뺄셈이 0이라 방향이 없다.
        ///
        /// 목록 순서로 가른다. 예전에는 이름 길이 홀짝을 썼는데, 같은 홀짝끼리는
        /// 같은 쪽으로 밀려 겹친 채로 남았다 — 실측에서 경헬기·중형헬기·LAT이
        /// 100% 겹쳤고 SEAT만 빠져나왔다. 대수가 늘어 이름에 번호가 붙으면
        /// (“SEAT” → “SEAT 1”) 누가 겹칠지가 통째로 뒤집히기까지 했다.
        /// <b>이름은 배치를 정하는 값이 아니다.</b>
        ///
        /// 목록 순서는 판이 도는 동안 안 바뀌고 난수도 아니라 프레임마다 흔들리지
        /// 않는다. 쌍마다 다른 축을 쓰되(황금각) 두 기체가 서로 <b>반대쪽</b>으로
        /// 가도록 부호를 순서로 정한다 — 같은 쪽으로 밀면 영원히 겹쳐 있다.
        /// </summary>
        private static Vector2 DegenerateDirection(int self, int other)
        {
            // 황금각(rad). 쌍이 여럿이어도 축이 고르게 흩어진다.
            float angle = Mathf.Min(self, other) * 2.39996323f;
            var axis = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));

            return self < other ? axis : -axis;
        }

        /// <summary>
        /// 착륙장에 주기 중인가. 이때만 멈춘 날개를 그린다.
        ///
        /// 착륙장은 아직 없다. 그래서 지금은 늘 false이고 로터는 항상 돈다 —
        /// 그게 실제로 맞는 그림이다. 착륙장이 생기면 여기 한 줄만 고치면
        /// 멈춘 날개 표현이 그대로 살아난다. 표현을 지우지 않고 남겨 둔 이유다.
        /// </summary>
        internal static bool ParkedAtPad(Aircraft craft) =>
            craft.HomeStation != null && craft.AtBase && craft.Activity is AircraftActivity.Idle or AircraftActivity.Loading;

        internal static float AircraftGround(Aircraft craft, Vector2 point, System.Func<float, float, float> surfaceHeight) =>
            ParkedAtPad(craft) ? AirDeckRange(craft.HomeStation, surfaceHeight).high : surfaceHeight(point.x, point.y);

        /// <summary>기수가 도는 속도(도/초). 90도 코너를 0.5초에 돈다.</summary>
        private const float TurnDegreesPerSecond = 180f;

        /// <summary>
        /// 틱 사이 보간 비율(2026-12-14 · 게임 러너가 매 프레임 넣는다 = 밀린 시뮬 시간 ÷ 틱). 0보다 작으면 보간하지 않는다(옛 그리기 · 숲 지도).
        /// 소방차는 둥근 선 위에서, 나머지 지상 장비는 직전 자리와 지금 자리 사이에서 메운다. 시뮬 좌표는 그대로다.
        /// </summary>
        public float InterpolationAlpha { get; set; } = -1f;

        /// <summary>그리기용 지상 자리(시뮬 좌표 · 차선 전). 보간이 꺼져 있으면 unit.Position.</summary>
        public Vector2 InterpolatedPosition(Unit unit)
        {
            if (InterpolationAlpha < 0f) return unit.Position;
            float alpha = Mathf.Clamp01(InterpolationAlpha);
            if (unit is FireTruck truck && truck.TryInterpolateDrive(alpha, out Vector2 onLine)) return onLine;
            Vector2 jump = unit.Position - unit.PreviousPosition;
            return jump.sqrMagnitude <= 9f ? unit.PreviousPosition + jump * alpha : unit.Position;   // 3칸 넘게 뛰었으면(순간 이동 · 새 판) 그대로
        }

        public void RetainHeading(Unit previous, Unit next)
        {
            if (!visuals.TryGetValue(previous, out Visual visual)) return;
            Visual retained = VisualFor(next, 0f);
            retained.heading = retained.headingTarget = visual.heading;
            retained.facing = visual.facing;
        }

        private static float LaneScale(Unit unit, FireGrid grid)
        {
            if (grid == null || !grid.CityControls) return 1f;
            if (unit is FireTruck { SmoothDriving: true } truck) return truck.DriveSpeedFraction;
            return (unit.Position - unit.PreviousPosition).sqrMagnitude > 1e-8f ? 1f : 0f;
        }

        private Visual VisualFor(Unit craft, float deltaTime) => VisualFor(craft, deltaTime, craft.Position, 1f);

        /// <summary>항공기는 이어 그린 자리로 기수를 정한다(물가로 민 만큼은 뺀다).</summary>
        private Visual VisualFor(Aircraft craft, float deltaTime, SimConfig config) => VisualFor(craft, deltaTime, AircraftPosition(craft, config), Heights != null ? 2f : 1f);

        private Visual VisualFor(Unit craft, float deltaTime, Vector2 at, float turnRateScale)
        {
            if (!visuals.TryGetValue(craft, out Visual visual))
            {
                // 처음 보는 기체는 로터가 이미 돌고 있는 상태로 시작한다.
                // 0에서 올리면 판이 시작될 때마다 1.3초 동안 날개가 서 있다.
                // 지상 유닛은 로터가 없으므로 이 값을 안 쓴다.
                visuals[craft] = visual = new Visual
                {
                    lastPosition = at,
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
            Vector2 delta = at - visual.lastPosition;
            if (delta.sqrMagnitude > 0.0001f)
            {
                visual.facing = delta.normalized;
                visual.headingTarget = Mathf.Atan2(delta.x, delta.y) * Mathf.Rad2Deg;
                visual.lastPosition = at;
            }

            // 회전은 자리가 바뀌었든 아니든 매 프레임 돌린다. 안 그러면 실제
            // 회전 속도가 틱 빈도에 묶여 6분의 1로 떨어진다. 보간 중(도시)에는 자리가 매 프레임 곡선을 따라 조금씩 바뀌므로 더 빨리 따라간다.
            visual.heading = Mathf.MoveTowardsAngle(visual.heading, visual.headingTarget,
                                                    deltaTime * TurnDegreesPerSecond * turnRateScale);

            visual.seen = true;
            return visual;
        }

        /// <summary>
        /// 가장 최근 <see cref="DrawGroundUnits"/>가 <b>실제로 그린</b> 자리와 방향.
        ///
        /// 계산값을 다시 계산해서 보면 화면과 다른 값을 볼 수 있다 — 차선이
        /// 프로브에서는 벌어지는데 화면에서는 안 벌어진 것이 그 경우였다.
        /// 그래서 그리기가 만든 행렬을 그대로 돌려준다.
        ///
        /// 진단만 쓰던 것을 이제 지면 표시(밑그림자·선택 원)도 쓴다 —
        /// <see cref="GroundMarkerCell"/>. 같은 프레임 값이 되려면 그쪽이
        /// DrawGroundUnits <b>뒤에</b> 불러야 한다(Refresh의 순서가 그렇다).
        /// </summary>
        public bool TryLastDraw(Unit unit, out Vector2 drawnCell, out Vector2 noseGrid,
                                out Vector2 travel)
        {
            drawnCell = default;
            noseGrid = default;
            travel = default;

            if (unit is FireTruck { IsStored: true } || !visuals.TryGetValue(unit, out Visual visual)) return false;

            drawnCell = visual.lastDrawnCell;
            travel = visual.facing;

            Vector3 nose = visual.lastDraw.MultiplyVector(Vector3.forward);
            noseGrid = new Vector2(nose.x, nose.z).normalized;

            return true;
        }

        internal bool TryBodyWorldCenter(Unit unit, out Vector3 world)
        {
            world = default;
            if (unit.Lost || unit is FireTruck { IsStored: true }) return false;
            if (unit is CrewSquad { IsAboard: true } crew)
            {
                if (crew.Carrier == null || crew.Carrier.IsStored || crew.Carrier.Lost) return false;
                foreach (DrawRecord part in groundDraws)
                    if (part.unit == crew)
                    {
                        world = part.matrix.MultiplyPoint3x4(part.mesh.bounds.center);
                        return true;
                    }
                return false;
            }
            if (!visuals.TryGetValue(unit, out Visual visual)) return false;
            world = visual.bodyWorldCenter;
            return true;
        }

        /// <summary>
        /// 지면 표시(밑그림자·선택 원)의 중심 — <b>유닛 몸통이 가장 최근에 실제로
        /// 그려진 격자 자리</b>. 도로 위 차량은 차선(RoadLanes)만큼 밀려 그려지므로
        /// unit.Position과 다르다. 그리기가 만든 값(<see cref="TryLastDraw"/>)을 그대로
        /// 받는다 — 따로 계산하면 다른 것을 재게 된다.
        ///
        /// <b>같은 프레임 값이 되려면 <see cref="DrawGroundUnits"/> 뒤에 불러야 한다.</b>
        /// FireGridRenderer.Refresh가 몸통을 먼저 그리고 지면 표시를 그리는 이유다.
        /// 순서를 거꾸로 두면 한 프레임 전 자리를 읽어, 틱(0.1초)마다 1셀씩 뛰는 차 뒤를
        /// 고리가 한 프레임 따라오게 된다.
        ///
        /// 아직 안 그려진 유닛(첫 프레임 · 탑승 중 대원 · 소실)은 unit.Position이다.
        /// </summary>
        public Vector2 GroundMarkerCell(Unit unit) =>
            TryLastDraw(unit, out Vector2 drawn, out _, out _) ? drawn : unit.Position;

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

        /// <summary>Meshy 모델을 쓰나(끄면 옛 메시 — 캡처 비교 · 되돌릴 자리).</summary>
        public static bool UseMeshyModels = true;

        /// <summary>
        /// Meshy 모델 하나(도시 다시 짓기 B1 · 2026-12-14). placement = 모델 좌표(바닥 가운데 · 앞 +Z) → 월드(배율 포함).
        /// 화면 크기로 단계(가까이 원본 · 중간 10% · 멀리 상자)를 고르고, 선택이면 발광. 모델이 없으면 거짓(부른 쪽이 옛 메시로).
        /// </summary>
        private bool TryDrawMeshy(string id, Matrix4x4 placement, Camera camera, Unit unit, System.Func<Unit, bool> isSelected,
                                  List<DrawRecord> records, string part, out Vector3 bodyCenter, FireStation station = null)
        {
            bodyCenter = default;
            MeshyModel model = UseMeshyModels ? MeshyLibrary.Get(id) : null;
            if (model == null || camera == null) return false;
            float scale = placement.lossyScale.x;
            Vector3 center = placement.MultiplyPoint3x4(Vector3.up * model.sizeMeters.y * .5f);
            int lod = MeshyLibrary.LodFor(model, MeshyLibrary.ProjectedPixels(camera.transform.position, camera.fieldOfView, camera.pixelHeight,
                center, model.sizeMeters.magnitude * scale));
            Mesh mesh = model.Lod(lod);
            Material source = model.Material(lod);
            if (mesh == null || source == null) return false;
            Material material = unit != null ? Lit(source, isSelected, unit) : source;
            Matrix4x4 matrix = placement * model.MeshToModel(lod);
            if (unit != null) records?.Add(new DrawRecord(unit, part, mesh, material, matrix));
            if (station != null) StationDrawAudit?.Add((station, mesh, material, matrix, 0));
            Draw(mesh, material, matrix, camera);
            bodyCenter = center;
            return true;
        }

        /// <summary>소방차 종류별 Meshy 모델 — 급수차 모델이 없으면 소방차 모델.</summary>
        private static string TruckModelId(FireTruck truck) => truck is LadderTruck ? "ladder_truck"
            : truck is WaterTender && MeshyLibrary.Get("water_tender") != null ? "water_tender" : "fire_engine";

        // ── 사다리차(2026-12-20) ─────────────────────────────────────────
        private readonly Dictionary<LadderTruck, (float yaw, float elevation, float extra)> ladderAims = new();
        private readonly Dictionary<FireTruck, Vector3> ladderTips = new();

        /// <summary>이번 프레임에 그린 사다리 끝(세계 · 물줄기가 나가는 점). 사다리를 다 펴지 않았거나 그리지 않았으면 거짓.</summary>
        /// <summary>사다리가 겨눌 점(세계) — 물줄기 겨냥(WaterLook)이 정한다.</summary>
        internal System.Func<FireTruck, (bool ok, Vector3 point)> LadderAimOverride;

        public bool TryLadderTip(FireTruck truck, out Vector3 tip) => ladderTips.TryGetValue(truck, out tip);

        /// <summary>사다리가 겨누는 불 자리(세계) — 그 건물에서 차에 가장 가까운 벽 점 · 불 난 층 높이.</summary>
        public static Vector3 LadderAimPoint(LadderTruck truck, Building building, Transform terrain, SimConfig config,
                                             System.Func<float, float, float> surfaceHeight)
        {
            Vector2 p = building.NearestPoint(truck.Position);
            float cell = config.CellSizeMeters;
            float y = surfaceHeight(p.x, p.y) + building.FireHeightMeters(config);
            var local = new Vector3(p.x * cell, y, p.y * cell);
            return terrain != null ? terrain.TransformPoint(local) : local;
        }


        private bool TryDrawLadderTruck(LadderTruck truck, Matrix4x4 placement, Camera camera, System.Func<Unit, bool> isSelected,
                                        Transform terrain, SimConfig config, FireGrid grid, System.Func<float, float, float> surfaceHeight,
                                        out Vector3 bodyCenter)
        {
            bodyCenter = default;
            ladderTips.Remove(truck);
            MeshyModel model = UseMeshyModels ? MeshyLibrary.Get("ladder_truck") : null;
            LadderTruckParts parts = LadderTruckParts.Get();
            if (model == null || parts == null || parts.body == null || parts.ladder == null || camera == null) return false;
            float scale = placement.lossyScale.x;
            Vector3 center = placement.MultiplyPoint3x4(Vector3.up * model.sizeMeters.y * .5f);
            int lod = MeshyLibrary.LodFor(model, MeshyLibrary.ProjectedPixels(camera.transform.position, camera.fieldOfView, camera.pixelHeight,
                center, model.sizeMeters.magnitude * scale));
            bodyCenter = center;
            if (lod > 0)
            {
                // 멀다(화면 6px 아래) — 다른 장비처럼 상자 하나.
                Mesh far = model.Lod(lod);
                Material farMaterial = Lit(model.Material(lod), isSelected, truck);
                Matrix4x4 farMatrix = placement * model.MeshToModel(lod);
                groundDraws.Add(new DrawRecord(truck, "몸통", far, farMaterial, farMatrix));
                Draw(far, farMaterial, farMatrix, camera);
                return true;
            }

            // 펴기 진행도는 틱 사이를 잇는다(일시정지면 시뮬이 멈춰 진행도도 멈춘다).
            float alpha = InterpolationAlpha >= 0f ? Mathf.Clamp01(InterpolationAlpha) : 1f;
            float progress = Mathf.Lerp(truck.PreviousDeployProgress, truck.DeployProgress, alpha);
            if (truck.DeployedOn != null && grid != null)
            {
                // 물줄기가 겨누는 점(건물 겉면의 불 자리)이 있으면 사다리 끝도 그쪽을 본다(2026-12-25).
                (bool ok, Vector3 point) sprayed = LadderAimOverride != null ? LadderAimOverride(truck) : (false, default);
                Vector3 target = sprayed.ok ? sprayed.point : LadderAimPoint(truck, truck.DeployedOn, terrain, config, surfaceHeight);
                LadderRig.Aim(parts, placement, target, config.LadderTipStandoffMeters, out float yaw, out float elevation, out float extra);
                ladderAims[truck] = (yaw, elevation, extra);
            }
            ladderAims.TryGetValue(truck, out var aim);
            LadderRig.Pose pose = LadderRig.PoseAt(progress, aim.yaw, aim.elevation, aim.extra);

            Material bodyMaterial = Lit(parts.material, isSelected, truck);
            groundDraws.Add(new DrawRecord(truck, "몸통", parts.body, bodyMaterial, placement));
            Draw(parts.body, bodyMaterial, placement, camera);
            for (int k = 0; k < LadderRig.Sections; k++)
            {
                if (!LadderRig.SectionVisible(pose, k)) continue;
                Matrix4x4 m = placement * LadderRig.SectionMatrix(parts, pose, k);
                groundDraws.Add(new DrawRecord(truck, "사다리", parts.ladder, bodyMaterial, m));
                Draw(parts.ladder, bodyMaterial, m, camera);
            }
            Material legMaterial = Lit(model.Material(2), isSelected, truck);
            for (int i = 0; i < 4; i++)
            {
                LadderRig.Outrigger(pose, i, out Matrix4x4 beam, out Matrix4x4 leg, out Matrix4x4 pad);
                Draw(LadderRig.Cube, legMaterial, placement * beam, camera);
                Draw(LadderRig.Cube, legMaterial, placement * leg, camera);
                Draw(LadderRig.Cube, legMaterial, placement * pad, camera);
            }
            if (truck.Ladder == LadderState.Deployed) ladderTips[truck] = placement.MultiplyPoint3x4(LadderRig.TipModel(parts, pose));
            return true;
        }

        /// <param name="subMesh">
        /// 넘길 서브메시. 코드로 만든 메시는 전부 0이고, 슬롯이 있는 애셋 메시만
        /// 슬롯마다 따로 부른다 — RenderMesh 호출 하나가 서브메시 하나다.
        /// </param>
        private void Draw(Mesh mesh, Material material, Matrix4x4 matrix,
                          Camera camera, float alpha = 1f, int subMesh = 0)
        {
            if (mesh == null || material == null) return;

            var parameters = new RenderParams(material)
            {
                camera = camera,
                // 장비도 해 그림자를 드리운다(B2). 투명(반투명 미리보기)은 그림자를 안 낸다.
                shadowCastingMode = alpha < 0.999f ? ShadowCastingMode.Off : ShadowCastingMode.On,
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

            Graphics.RenderMesh(parameters, mesh, subMesh, matrix);
        }
    }
}
