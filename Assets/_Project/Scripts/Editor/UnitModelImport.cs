using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 외부에서 납품받은 유닛 메시(OBJ)의 임포트 설정을 걸고, 들어온 것이
    /// 인계서의 규약과 맞는지 잰다.
    ///
    /// <b>메시는 여태 전부 코드로 만들었다</b>(<c>UnitMeshes</c>). 이 파일이
    /// 애셋 메시가 프로젝트에 들어오는 첫 자리다. 임포트 설정은 인스펙터에서
    /// 손으로 고르지 않고 여기서 건다 — 손으로 고른 설정은 .meta에만 남아 무엇을
    /// 왜 골랐는지가 안 보이고, 파일을 다시 받으면 조용히 기본값으로 돌아간다.
    ///
    /// ── 규약 (두 납품이 같다 — Deliverables/FireTruck_B/HANDOFF.md ·
    ///          Deliverables/FireTruck_B_RedRectangular/HANDOFF.md) ──
    ///   좌표 1 = 1m · 원점 = 바닥 수평 중심 · 바닥 y=0 · 앞 +Z · 위 +Y
    ///   표시 배율 1.5는 굽지 않았다 — UnitModels.DisplayScale이 한 번만 곱한다
    ///   슬롯 넷 = usemtl 이름 · 파일 순서 Body → Light → Dark → Beacon
    ///   면 노멀이 명시돼 있다(vn). 다시 계산하면 명암 경계가 달라진다
    ///
    /// 파일 자체가 아는 것(정점 수·노멀 수·usemtl 순서와 면 수·정점 좌표)은 파일에서
    /// 읽어 대조한다 — 납품이 바뀔 때마다 상수를 고치지 않게. 메시마다 다른 값 중
    /// 파일에서 못 읽는 것(열린 모서리 수)만 상수로 두고 어느 메시의 값인지를 붙인다.
    ///
    /// 슬롯 이름의 주인은 <see cref="Render.UnitModels.FireTruckSlotNames"/>다 —
    /// 렌더러가 그 순서로 재질을 붙이므로, 여기서는 그것을 읽어 파일과 대조만 한다.
    /// </summary>
    public static class UnitModelImport
    {
        public const string TruckModelPath = "Assets/_Project/Art/Models/BrigadeTanker_B.obj";

        /// <summary>인계서의 실측 경계(m). 임포트가 축·단위를 안 건드렸는지의 기준이다. 두 납품이 같다.</summary>
        private static readonly Vector3 TruckExpectedSize = new(2.50f, 2.60f, 8.50f);

        // ── 어느 메시의 값인지가 붙은 상수들 ─────────────────────────────
        // 삼각형 수·열린 모서리 수는 메시마다 다르다. 현재 메시의 기대값은
        // TruckExpected*이고, 옛 값은 지우지 않는다 — 실측이 옛 값과 맞으면
        // 「메시가 옛것으로 돌아갔다」를 이름으로 말할 수 있다. 0/24는 코드로 만든
        // 옛 상자(UnitMeshes.BuildFireTruck)의 값이라 씬 참조가 빠졌을 때의 신호다.

        /// <summary>현재 메시 — 빨간 직사각형 펌프차(Deliverables/FireTruck_B_RedRectangular). validation.json과 같다.</summary>
        private const int TruckExpectedTriangles = 662;

        /// <summary>
        /// 현재 메시의 열린 모서리 수. <b>0이 아닌 것이 정상이다.</b>
        ///
        /// 외피 바깥에 얹힌 <b>의도된 불투명 단면 패널</b>의 경계 합이다
        /// (validation.json parts의 intentional_surface_panel = true 아홉 종) —
        /// 그릴 4 · 앞유리 4 · 전조등 8 · 하단 띠 32 · 뒤 펌프 셔터 4 · 셔터 3구획 24 ·
        /// 셔터 홈 선 112 · 측면 창 8 · 창문 기둥 8 = 204. 나머지 16개 부품은 닫힌
        /// 셸(경계 0)이다. 그래서 Probe Meshes의 「열린모서리」 열에 204가 찍히는 것은
        /// 결함이 아니고, 204가 아니면 그때가 결함이거나 다른 메시다.
        /// </summary>
        public const int TruckExpectedBoundaryEdges = 204;

        /// <summary>
        /// 이전 메시 — 흰 물탱크판(Deliverables/FireTruck_B, e6fc240). 삼각형 682 ·
        /// 열린 모서리 36(창문 기둥·전조등·장비함 패널·측면 창 각 8 + 앞유리 4).
        /// 실측이 이 값이면 OBJ가 옛 납품으로 돌아간 것이다.
        /// </summary>
        public const int WhiteTankerTriangles = 682;
        public const int WhiteTankerBoundaryEdges = 36;

        /// <summary>
        /// 코드로 만든 옛 상자(UnitMeshes.BuildFireTruck). 상자 둘이라 삼각형 24 ·
        /// 열린 모서리 0. 실측이 이 값이면 씬의 fireTruckMesh가 비어 대체품으로 돌아간 것이다.
        /// </summary>
        public const int CodeBoxTriangles = 24;
        public const int CodeBoxBoundaryEdges = 0;

        /// <summary>실측 열린 모서리 수가 어느 메시의 값인지를 이름으로 말한다. 진단 출력용.</summary>
        public static string DescribeBoundaryEdges(int measured)
        {
            if (measured == TruckExpectedBoundaryEdges) return $"현재 메시(빨간 펌프차) 기대 {TruckExpectedBoundaryEdges} ✔";
            if (measured == WhiteTankerBoundaryEdges) return $"옛 납품(흰 물탱크판)의 값 {WhiteTankerBoundaryEdges} ✘ — OBJ가 옛것으로 돌아갔다";
            if (measured == CodeBoxBoundaryEdges) return $"옛 상자(UnitMeshes.BuildFireTruck)의 값 {CodeBoxBoundaryEdges} ✘ — 씬의 fireTruckMesh가 비었다";
            return $"기대 {TruckExpectedBoundaryEdges}와 다르고 아는 메시 어느 것과도 안 맞는다 ✘";
        }

        [MenuItem("Tools/ProjectBushfire/Import Unit Models")]
        public static void ApplyImportSettings()
        {
            var importer = AssetImporter.GetAtPath(TruckModelPath) as ModelImporter;
            if (importer == null)
            {
                Debug.LogError($"[유닛메시] {TruckModelPath} 를 ModelImporter로 못 열었다. 파일이 없거나 아직 임포트 전이다.");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            bool changed = false;

            void Set<T>(string label, T current, T wanted, System.Action<T> apply)
            {
                if (EqualityComparer<T>.Default.Equals(current, wanted)) return;
                apply(wanted);
                changed = true;
                Debug.Log($"[유닛메시] {label}: {current} → {wanted}");
            }

            // 프로브·벤치가 vertices/triangles를 읽는다. 정점 몇백 개라 메모리는 무시할 만하다.
            Set("isReadable", importer.isReadable, true, v => importer.isReadable = v);

            // 재질은 안 만든다. 최종 색의 소유자는 팔레트다 — MTL 색으로 재질을
            // 만들어 두면 색이 두 곳에 살게 된다. 서브메시 분할은 재질 없이도 남는다.
            Set("materialImportMode", importer.materialImportMode,
                ModelImporterMaterialImportMode.None, v => importer.materialImportMode = v);

            // 파일의 vn을 그대로 쓴다. 인계서가 재계산을 하지 말라고 적어 뒀다.
            Set("importNormals", importer.importNormals, ModelImporterNormals.Import,
                v => importer.importNormals = v);

            // UV가 없어 탄젠트를 만들 수 없다. 만들게 두면 경고만 남긴다.
            Set("importTangents", importer.importTangents, ModelImporterTangents.None,
                v => importer.importTangents = v);

            Set("globalScale", importer.globalScale, 1f, v => importer.globalScale = v);
            Set("useFileScale", importer.useFileScale, true, v => importer.useFileScale = v);
            Set("meshCompression", importer.meshCompression, ModelImporterMeshCompression.Off,
                v => importer.meshCompression = v);
            Set("addCollider", importer.addCollider, false, v => importer.addCollider = v);
            Set("generateSecondaryUV", importer.generateSecondaryUV, false,
                v => importer.generateSecondaryUV = v);
            Set("importBlendShapes", importer.importBlendShapes, false,
                v => importer.importBlendShapes = v);
            Set("importCameras", importer.importCameras, false, v => importer.importCameras = v);
            Set("importLights", importer.importLights, false, v => importer.importLights = v);
            Set("importAnimation", importer.importAnimation, false,
                v => importer.importAnimation = v);
            Set("animationType", importer.animationType, ModelImporterAnimationType.None,
                v => importer.animationType = v);

            if (changed)
            {
                importer.SaveAndReimport();
                Debug.Log($"[유닛메시] {TruckModelPath} 임포트 설정을 걸고 다시 들였다.");
            }
            else
            {
                Debug.Log($"[유닛메시] {TruckModelPath} 임포트 설정이 이미 맞다.");
            }
        }

        /// <summary>
        /// 들어온 메시가 인계서와 맞는지. 경계·축·슬롯 순서·삼각형 수·노멀을 본다.
        ///
        /// <b>축은 파일의 정점과 대조해서 본다.</b> 파일의 위치 정점 하나하나가
        /// 들어온 메시에 (x, y, z) 또는 (−x, y, z)로 있어야 한다 — y·z가 그대로면
        /// 앞(+Z)·위(+Y)가 보존된 것이다. 「높은 정점은 전부 캡」 같은 모양 가정은
        /// 안 쓴다 — 빨간 펌프차는 사다리가 뒤쪽에도 높은 정점을 만든다.
        /// X는 유니티 OBJ 임포터가 뒤집는다(오른손 → 왼손). 좌우 대칭 메시에서는
        /// 모양으로 못 잡으므로 감는 방향과 노멀이 일치하는지를 따로 센다 —
        /// 임포터가 X와 함께 감는 방향도 뒤집으므로 둘이 계속 맞아야 정상이다.
        ///
        /// 검사 본체는 <see cref="CheckTruckModel"/>에 있고 Validate Assets도 같은
        /// 것을 부른다. 여기는 표를 찍는 자리다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Truck Model")]
        public static void ProbeTruckModel()
        {
            var detail = new StringBuilder();
            List<string> problems = CheckTruckModel(detail);

            var report = new StringBuilder();
            report.AppendLine("[유닛메시] BrigadeTanker_B 임포트 검사");
            report.Append(detail);
            report.AppendLine();

            if (problems.Count == 0)
            {
                report.AppendLine("  ✔ 인계서 규약과 맞는다");
                Debug.Log(report.ToString());
                return;
            }

            foreach (string problem in problems) report.AppendLine($"  ✘ {problem}");
            Debug.LogError(report.ToString());
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }

        /// <summary>
        /// 임포트 결과를 인계서 규약과 대조한다. 문제를 돌려주고, 표는 <paramref name="detail"/>에 쓴다.
        /// 프로브(표까지)와 검증기(문제만)가 같은 검사를 지난다.
        /// </summary>
        public static List<string> CheckTruckModel(StringBuilder detail)
        {
            var problems = new List<string>();

            var importer = AssetImporter.GetAtPath(TruckModelPath) as ModelImporter;
            Mesh mesh = LoadTruckMesh();

            if (importer == null || mesh == null)
            {
                problems.Add($"{TruckModelPath} 를 못 열었다 (importer {importer != null} · mesh {mesh != null}).");
                return problems;
            }

            detail.AppendLine($"  임포트 설정  readable {importer.isReadable} · materials {importer.materialImportMode} · " +
                              $"normals {importer.importNormals} · tangents {importer.importTangents} · " +
                              $"scale {importer.globalScale} (file {importer.useFileScale})");

            if (!importer.isReadable) problems.Add("isReadable이 꺼져 있다 — 프로브가 정점을 못 읽는다. Import Unit Models를 돌릴 것.");
            if (importer.materialImportMode != ModelImporterMaterialImportMode.None)
                problems.Add("재질을 임포트하고 있다 — 색이 팔레트와 MTL 두 곳에 산다. Import Unit Models를 돌릴 것.");
            if (importer.importNormals != ModelImporterNormals.Import)
                problems.Add("노멀을 파일에서 안 읽고 있다 — 캡·탱크의 명암 경계가 달라진다. Import Unit Models를 돌릴 것.");

            // ── 서브애셋 목록 ──
            detail.AppendLine("  서브애셋:");
            foreach (Object sub in AssetDatabase.LoadAllAssetsAtPath(TruckModelPath))
                detail.AppendLine($"    {sub.GetType().Name,-12} {sub.name}");

            // ── 경계 ──
            Bounds bounds = mesh.bounds;
            detail.AppendLine();
            detail.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  경계  min ({0:F3}, {1:F3}, {2:F3})  max ({3:F3}, {4:F3}, {5:F3})  크기 {6:F2} × {7:F2} × {8:F2} m",
                bounds.min.x, bounds.min.y, bounds.min.z, bounds.max.x, bounds.max.y, bounds.max.z,
                bounds.size.x, bounds.size.y, bounds.size.z));
            detail.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  기대  크기 {0:F2} × {1:F2} × {2:F2} m · 바닥 y=0 · 표시(×1.5) 길이 {3:F2} × 폭 {4:F2} × 높이 {5:F2} m",
                TruckExpectedSize.x, TruckExpectedSize.y, TruckExpectedSize.z,
                bounds.size.z * 1.5f, bounds.size.x * 1.5f, bounds.size.y * 1.5f));

            if ((bounds.size - TruckExpectedSize).magnitude > 0.005f)
                problems.Add("경계 크기가 인계서와 다르다 — 단위나 축이 바뀌었다.");
            if (Mathf.Abs(bounds.min.y) > 0.001f)
                problems.Add($"바닥이 y=0이 아니다 ({bounds.min.y:F3}). groundClearance가 어긋난다.");
            if (Mathf.Abs(bounds.center.x) > 0.001f || Mathf.Abs(bounds.center.z) > 0.001f)
                problems.Add("수평 중심이 원점이 아니다.");

            // ── 축 — 파일 정점 대 들어온 정점 ──
            // 파일의 위치 정점마다 들어온 메시에 (x,y,z) 또는 (−x,y,z)가 있어야 한다.
            // y·z가 그대로면 앞(+Z)·위(+Y)가 보존된 것이다. 모양 가정을 안 쓰므로
            // 어떤 납품에도 그대로 쓴다.
            Vector3[] verts = mesh.vertices;
            ObjFacts file = ReadObjFacts(TruckModelPath);

            var imported = new HashSet<Vector3Int>();
            foreach (Vector3 v in verts) imported.Add(Quantise(v));

            int same = 0, mirroredX = 0, missing = 0;
            foreach (Vector3 v in file.positions)
            {
                if (imported.Contains(Quantise(v))) same++;
                else if (imported.Contains(Quantise(new Vector3(-v.x, v.y, v.z)))) mirroredX++;
                else missing++;
            }

            detail.AppendLine($"  축    파일 위치 정점 {file.positions.Count}개 중 그대로 {same} · X만 뒤집힘 {mirroredX} · 못 찾음 {missing} " +
                              $"— {(missing == 0 ? "앞 +Z · 위 +Y 유지" : "y 또는 z가 바뀌었다")}" +
                              $"{(mirroredX > 0 && same < file.positions.Count ? " (임포터가 X를 뒤집었다 — 감는 방향도 같이 뒤집혀야 한다, 아래)" : "")}");
            if (file.positions.Count == 0) problems.Add("OBJ에서 위치 정점을 못 읽었다.");
            if (missing > 0) problems.Add($"파일 정점 {missing}개가 들어온 메시에 없다 — 임포터가 앞뒤(Z)나 위(Y)를 바꿨거나 정점을 합쳤다.");

            // ── 슬롯 (서브메시) ↔ 파일의 usemtl ↔ 렌더러의 슬롯표 ──
            string[] expectedSlots = Render.UnitModels.FireTruckSlotNames;
            List<(string name, int faces)> fileSlots = file.slots;

            detail.AppendLine();
            detail.AppendLine($"  서브메시 {mesh.subMeshCount}개 · 파일 usemtl {fileSlots.Count}개 · 렌더러 슬롯표 {expectedSlots.Length}개");
            detail.AppendLine("  번호  슬롯표    파일명    파일면수  서브메시삼각형  판정");

            int slots = Mathf.Max(mesh.subMeshCount, Mathf.Max(fileSlots.Count, expectedSlots.Length));
            for (int i = 0; i < slots; i++)
            {
                string expected = i < expectedSlots.Length ? expectedSlots[i] : "—";
                string fileName = i < fileSlots.Count ? fileSlots[i].name : "—";
                int fileFaces = i < fileSlots.Count ? fileSlots[i].faces : -1;
                int meshTris = i < mesh.subMeshCount ? mesh.GetSubMesh(i).indexCount / 3 : -1;

                bool ok = expected == fileName && fileFaces == meshTris && meshTris > 0;
                if (!ok) problems.Add($"슬롯 {i}: 슬롯표 {expected} · 파일 {fileName} · 면 {fileFaces} · 서브메시 {meshTris}");

                detail.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}  {1,-8}  {2,-8}  {3,8}  {4,14}  {5}",
                    i, expected, fileName, fileFaces, meshTris, ok ? "✔" : "✘"));
            }

            // ── 노멀 · 감는 방향 ──
            Vector3[] normals = mesh.normals;
            int[] tris = mesh.triangles;
            int agree = 0, disagree = 0;
            for (int t = 0; t < tris.Length; t += 3)
            {
                Vector3 a = verts[tris[t]], b = verts[tris[t + 1]], c = verts[tris[t + 2]];
                Vector3 geometric = Vector3.Cross(b - a, c - a);
                Vector3 stated = normals.Length == verts.Length
                    ? normals[tris[t]] + normals[tris[t + 1]] + normals[tris[t + 2]]
                    : Vector3.zero;
                if (Vector3.Dot(geometric, stated) >= 0f) agree++; else disagree++;
            }

            var distinct = new HashSet<Vector3Int>();
            foreach (Vector3 n in normals)
                distinct.Add(new Vector3Int(Mathf.RoundToInt(n.x * 1000f),
                                            Mathf.RoundToInt(n.y * 1000f),
                                            Mathf.RoundToInt(n.z * 1000f)));

            int meshTriangles = tris.Length / 3;

            detail.AppendLine();
            detail.AppendLine($"  정점 {verts.Length}개 (파일 위치 정점 {file.positions.Count} — 노멀 경계에서 갈라진 만큼 는다) · " +
                              $"삼각형 {meshTriangles} (파일 면 {file.faces} · 현재 메시 기대 {TruckExpectedTriangles})");
            detail.AppendLine($"  노멀 {normals.Length}개 · 서로 다른 방향 {distinct.Count} (파일 vn {file.normals}) · " +
                              $"감는 방향과 노멀 일치 {agree} · 불일치 {disagree}");

            if (meshTriangles != file.faces)
                problems.Add($"삼각형 수 {meshTriangles}가 파일 면 수 {file.faces}와 다르다 — 임포터가 면을 버리거나 쪼갰다.");
            if (meshTriangles != TruckExpectedTriangles)
                problems.Add($"삼각형 수가 {meshTriangles}이다 (현재 메시 기대 {TruckExpectedTriangles}" +
                             $"{(meshTriangles == WhiteTankerTriangles ? " — 옛 납품(흰 물탱크판)의 값이다" : meshTriangles == CodeBoxTriangles ? " — 옛 상자의 값이다" : "")}).");
            if (normals.Length != verts.Length) problems.Add("노멀이 정점 수와 안 맞는다 — 임포트가 노멀을 버렸다.");
            if (disagree > 0) problems.Add($"감는 방향과 노멀이 어긋난 삼각형 {disagree}개 — 뒷면 컬링에서 구멍으로 보인다.");
            if (distinct.Count > file.normals * 3 / 2 + 8)
                problems.Add($"서로 다른 노멀 방향이 {distinct.Count}개다 — 파일의 면 노멀({file.normals})이 아니라 다시 계산된 것 같다.");
            if (mesh.uv != null && mesh.uv.Length > 0) detail.AppendLine("  (UV가 있다 — 인계서는 UV 없음이라고 적었다)");

            return problems;
        }

        /// <summary>정점 좌표를 0.1mm 격자로 눌러 사전 키로 쓴다. 파일과 임포트의 부동소수 차이를 무시한다.</summary>
        private static Vector3Int Quantise(Vector3 v) =>
            new(Mathf.RoundToInt(v.x * 10000f), Mathf.RoundToInt(v.y * 10000f), Mathf.RoundToInt(v.z * 10000f));

        /// <summary>OBJ 파일이 스스로 아는 것. 임포터를 안 거친 파일 그대로의 사실이다.</summary>
        public sealed class ObjFacts
        {
            public readonly List<Vector3> positions = new();
            public int normals;
            public int faces;
            public readonly List<(string name, int faces)> slots = new();
        }

        public static ObjFacts ReadObjFacts(string assetPath)
        {
            var facts = new ObjFacts();
            string full = Path.GetFullPath(assetPath);
            if (!File.Exists(full)) return facts;

            int current = -1;
            foreach (string raw in File.ReadLines(full))
            {
                string line = raw.Trim();
                if (line.StartsWith("v "))
                {
                    string[] parts = line.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 4 &&
                        float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                        float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                        float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                        facts.positions.Add(new Vector3(x, y, z));
                }
                else if (line.StartsWith("vn ")) facts.normals++;
                else if (line.StartsWith("usemtl "))
                {
                    facts.slots.Add((line.Substring(7).Trim(), 0));
                    current = facts.slots.Count - 1;
                }
                else if (line.StartsWith("f "))
                {
                    facts.faces++;
                    if (current >= 0) facts.slots[current] = (facts.slots[current].name, facts.slots[current].faces + 1);
                }
            }

            return facts;
        }

        /// <summary>모델 애셋 안의 메시 하나. 오브젝트가 하나뿐이라 메시도 하나다.</summary>
        public static Mesh LoadTruckMesh()
        {
            foreach (Object sub in AssetDatabase.LoadAllAssetsAtPath(TruckModelPath))
                if (sub is Mesh mesh) return mesh;
            return null;
        }
    }
}
