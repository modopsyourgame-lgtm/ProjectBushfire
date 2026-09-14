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
    /// ── 규약 (Deliverables/FireTruck_B/HANDOFF.md) ──
    ///   좌표 1 = 1m · 원점 = 바닥 수평 중심 · 바닥 y=0 · 앞 +Z · 위 +Y
    ///   표시 배율 1.5는 굽지 않았다 — UnitModels.DisplayScale이 한 번만 곱한다
    ///   슬롯 넷 = usemtl 이름 · 파일 순서 Body → Light → Dark → Beacon
    ///   면 노멀이 명시돼 있다(vn). 다시 계산하면 캡·탱크의 명암 경계가 달라진다
    /// </summary>
    public static class UnitModelImport
    {
        public const string TruckModelPath = "Assets/_Project/Art/Models/BrigadeTanker_B.obj";

        /// <summary>
        /// 슬롯 이름의 <b>파일 순서</b>. 서브메시 번호가 이 순서를 따른다.
        ///
        /// 렌더러가 슬롯을 색에 잇는 표가 생기면(연결 단계) 이 배열은 그쪽으로
        /// 옮기고 여기서는 그것을 읽어야 한다 — 같은 사실을 두 곳이 따로 알면
        /// 한쪽만 고쳐지는 날이 온다. 지금은 임포트 검사만 있어 여기가 유일한 곳이다.
        /// </summary>
        public static readonly string[] TruckSlotNames = { "Body", "Light", "Dark", "Beacon" };

        /// <summary>인계서의 실측 경계(m). 임포트가 축·단위를 안 건드렸는지의 기준이다.</summary>
        private static readonly Vector3 TruckExpectedSize = new(2.50f, 2.60f, 8.50f);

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
        /// 들어온 메시가 인계서와 맞는지. 경계·앞뒤·슬롯 순서·삼각형 수·노멀을 본다.
        ///
        /// <b>앞이 +Z인지는 캡으로 본다.</b> 파일에서 y ≥ 2.35m인 정점(캡 지붕·
        /// 경광등)이 전부 z &gt; 0에 있다. 임포터가 Z를 뒤집었으면 여기서 음수가 된다.
        /// X는 좌우 대칭이라 뒤집혀도 모양으로는 못 잡는다 — 그래서 감는 방향과
        /// 노멀이 일치하는지를 따로 센다. 유니티 OBJ 임포터는 X를 뒤집으면서
        /// 감는 방향도 같이 뒤집으므로 둘이 계속 맞아야 정상이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Truck Model")]
        public static void ProbeTruckModel()
        {
            var report = new StringBuilder();
            var problems = new List<string>();

            report.AppendLine("[유닛메시] BrigadeTanker_B 임포트 검사");

            var importer = AssetImporter.GetAtPath(TruckModelPath) as ModelImporter;
            Mesh mesh = LoadTruckMesh();

            if (importer == null || mesh == null)
            {
                Debug.LogError($"[유닛메시] {TruckModelPath} 를 못 열었다 (importer {importer != null} · mesh {mesh != null}).");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            report.AppendLine($"  임포트 설정  readable {importer.isReadable} · materials {importer.materialImportMode} · " +
                              $"normals {importer.importNormals} · tangents {importer.importTangents} · " +
                              $"scale {importer.globalScale} (file {importer.useFileScale})");

            // ── 서브애셋 목록 ──
            report.AppendLine("  서브애셋:");
            foreach (Object sub in AssetDatabase.LoadAllAssetsAtPath(TruckModelPath))
                report.AppendLine($"    {sub.GetType().Name,-12} {sub.name}");

            // ── 경계 ──
            Bounds bounds = mesh.bounds;
            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  경계  min ({0:F3}, {1:F3}, {2:F3})  max ({3:F3}, {4:F3}, {5:F3})  크기 {6:F2} × {7:F2} × {8:F2} m",
                bounds.min.x, bounds.min.y, bounds.min.z, bounds.max.x, bounds.max.y, bounds.max.z,
                bounds.size.x, bounds.size.y, bounds.size.z));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  기대  크기 {0:F2} × {1:F2} × {2:F2} m · 바닥 y=0 · 표시(×1.5) 길이 {3:F2} × 폭 {4:F2} × 높이 {5:F2} m",
                TruckExpectedSize.x, TruckExpectedSize.y, TruckExpectedSize.z,
                bounds.size.z * 1.5f, bounds.size.x * 1.5f, bounds.size.y * 1.5f));

            if ((bounds.size - TruckExpectedSize).magnitude > 0.005f)
                problems.Add("경계 크기가 인계서와 다르다 — 단위나 축이 바뀌었다.");
            if (Mathf.Abs(bounds.min.y) > 0.001f)
                problems.Add($"바닥이 y=0이 아니다 ({bounds.min.y:F3}). groundClearance가 어긋난다.");
            if (Mathf.Abs(bounds.center.x) > 0.001f || Mathf.Abs(bounds.center.z) > 0.001f)
                problems.Add("수평 중심이 원점이 아니다.");

            // ── 앞뒤 ──
            Vector3[] verts = mesh.vertices;
            float cabMinZ = float.MaxValue, cabMaxZ = float.MinValue;
            int cabCount = 0;
            foreach (Vector3 v in verts)
            {
                if (v.y < 2.35f) continue;
                cabCount++;
                cabMinZ = Mathf.Min(cabMinZ, v.z);
                cabMaxZ = Mathf.Max(cabMaxZ, v.z);
            }

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  앞뒤  y ≥ 2.35m 정점 {0}개의 z 범위 [{1:+0.00;-0.00}, {2:+0.00;-0.00}] — 캡이 {3}",
                cabCount, cabMinZ, cabMaxZ, cabMinZ > 0f ? "+Z 쪽이다 (앞 = +Z 유지)" : "+Z 쪽이 아니다"));
            if (cabCount == 0 || cabMinZ <= 0f)
                problems.Add("캡이 +Z에 있지 않다 — 임포터가 앞뒤를 뒤집었다.");

            // ── 슬롯 (서브메시) ↔ 파일의 usemtl ──
            List<(string name, int faces)> fileSlots = ReadObjSlots(TruckModelPath);

            report.AppendLine();
            report.AppendLine($"  서브메시 {mesh.subMeshCount}개 · 파일 usemtl {fileSlots.Count}개 · 기대 {TruckSlotNames.Length}개");
            report.AppendLine("  번호  기대명    파일명    파일면수  서브메시삼각형  판정");

            int slots = Mathf.Max(mesh.subMeshCount, Mathf.Max(fileSlots.Count, TruckSlotNames.Length));
            for (int i = 0; i < slots; i++)
            {
                string expected = i < TruckSlotNames.Length ? TruckSlotNames[i] : "—";
                string fileName = i < fileSlots.Count ? fileSlots[i].name : "—";
                int fileFaces = i < fileSlots.Count ? fileSlots[i].faces : -1;
                int meshTris = i < mesh.subMeshCount ? mesh.GetSubMesh(i).indexCount / 3 : -1;

                bool ok = expected == fileName && fileFaces == meshTris && meshTris > 0;
                if (!ok) problems.Add($"슬롯 {i}: 기대 {expected} · 파일 {fileName} · 면 {fileFaces} · 서브메시 {meshTris}");

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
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

            report.AppendLine();
            report.AppendLine($"  정점 {verts.Length}개 (파일 위치 정점 412 — 노멀 경계에서 갈라진 만큼 는다) · 삼각형 {tris.Length / 3} (기대 682)");
            report.AppendLine($"  노멀 {normals.Length}개 · 서로 다른 방향 {distinct.Count} (파일 vn 80) · " +
                              $"감는 방향과 노멀 일치 {agree} · 불일치 {disagree}");

            if (tris.Length / 3 != 682) problems.Add($"삼각형 수가 {tris.Length / 3}이다 (기대 682).");
            if (normals.Length != verts.Length) problems.Add("노멀이 정점 수와 안 맞는다 — 임포트가 노멀을 버렸다.");
            if (disagree > 0) problems.Add($"감는 방향과 노멀이 어긋난 삼각형 {disagree}개 — 뒷면 컬링에서 구멍으로 보인다.");
            if (distinct.Count > 120) problems.Add($"서로 다른 노멀 방향이 {distinct.Count}개다 — 파일의 면 노멀(80)이 아니라 다시 계산된 것 같다.");
            if (mesh.uv != null && mesh.uv.Length > 0) report.AppendLine("  (UV가 있다 — 인계서는 UV 없음이라고 적었다)");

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

        /// <summary>모델 애셋 안의 메시 하나. 오브젝트가 하나뿐이라 메시도 하나다.</summary>
        public static Mesh LoadTruckMesh()
        {
            foreach (Object sub in AssetDatabase.LoadAllAssetsAtPath(TruckModelPath))
                if (sub is Mesh mesh) return mesh;
            return null;
        }

        /// <summary>OBJ 본문의 usemtl 순서와 각 구간의 면 수. 임포터를 안 거친 파일 그대로의 사실이다.</summary>
        public static List<(string name, int faces)> ReadObjSlots(string assetPath)
        {
            var result = new List<(string name, int faces)>();
            string full = Path.GetFullPath(assetPath);
            if (!File.Exists(full)) return result;

            int current = -1;
            foreach (string raw in File.ReadLines(full))
            {
                string line = raw.Trim();
                if (line.StartsWith("usemtl "))
                {
                    result.Add((line.Substring(7).Trim(), 0));
                    current = result.Count - 1;
                }
                else if (line.StartsWith("f ") && current >= 0)
                {
                    result[current] = (result[current].name, result[current].faces + 1);
                }
            }

            return result;
        }
    }
}
