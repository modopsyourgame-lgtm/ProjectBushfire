using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 건물 모델의 네 면 표면 지도(2026-12-25 claude/spray-aim · 표시 전용). 모델 좌표(바닥 가운데 원점 · 앞 +Z · m)에서 면마다
    /// 「가로 × 높이」 칸 가운데로 바깥 → 안 광선을 쏴 처음 닿은 좌표를 담는다. 칸 가운데 점은 <b>실제 메시 표면 위의 점</b>이다.
    /// <c>Outer</c>는 같은 칸을 여러 높이로 쏜 것 가운데 가장 바깥 — 얇은 처마 · 현관 지붕이 칸 가운데 광선 사이로 빠지지 않게(가림 판정용).
    /// 편집기 <c>BuildingSurfaceBake</c>가 <c>Resources/FireLook/surfaces.bytes</c>로 굽는다. 파일에 없는 모델 · 옛 상자 건물은 경계 상자 면.
    /// </summary>
    public sealed class SurfaceModel
    {
        /// <summary>면 번호 0 = +X · 1 = −X · 2 = +Z · 3 = −Z.</summary>
        public static readonly Vector3[] Normals = { Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        public const ushort Miss = ushort.MaxValue;
        public const float Unit = .01f;

        public string Id;
        public Vector3 Min, Max;
        public float StepU, StepY;
        public int Rows;
        public readonly int[] Cols = new int[4];
        public readonly ushort[][] Depth = new ushort[4][];
        public readonly ushort[][] Outer = new ushort[4][];

        /// <summary>면의 깊이 축(0 = x · 2 = z) · 가로 축.</summary>
        public static int DepthAxis(int face) => face < 2 ? 0 : 2;
        public static int AcrossAxis(int face) => face < 2 ? 2 : 0;

        public float AcrossAt(int face, int col) => Min[AcrossAxis(face)] + (col + .5f) * StepU;
        public float HeightAt(int row) => Min.y + (row + .5f) * StepY;
        public int ColOf(int face, float across) => Mathf.FloorToInt((across - Min[AcrossAxis(face)]) / StepU);
        public int RowOf(float y) => Mathf.FloorToInt((y - Min.y) / StepY);

        public bool TryDepth(int face, int col, int row, out float depth)
        {
            depth = 0f;
            if (col < 0 || row < 0 || col >= Cols[face] || row >= Rows) return false;
            ushort v = Depth[face][row * Cols[face] + col];
            if (v == Miss) return false;
            depth = Min[DepthAxis(face)] + v * Unit;
            return true;
        }

        private bool TryOuter(int face, int col, int row, out float depth)
        {
            depth = 0f;
            if (col < 0 || row < 0 || col >= Cols[face] || row >= Rows) return false;
            ushort v = Outer[face][row * Cols[face] + col];
            if (v == Miss) return false;
            depth = Min[DepthAxis(face)] + v * Unit;
            return true;
        }

        /// <summary>표면 점(모델 좌표).</summary>
        public bool TrySample(int face, int col, int row, out Vector3 p)
        {
            p = default;
            if (!TryDepth(face, col, row, out float d)) return false;
            p = new Vector3(0f, HeightAt(row), 0f);
            p[DepthAxis(face)] = d;
            p[AcrossAxis(face)] = AcrossAt(face, col);
            return true;
        }

        /// <summary>모델 좌표 점이 건물 안인가 — 양쪽 면 지도 사이(시각 껍질 · 가림 판정용).</summary>
        public bool Inside(Vector3 p)
        {
            if (p.y < Min.y || p.y > Max.y) return false;
            int row = Mathf.Min(Rows - 1, RowOf(p.y));
            for (int pair = 0; pair < 4; pair += 2)
            {
                int plus = pair, minus = pair + 1;
                float across = p[AcrossAxis(plus)];
                if (!TryOuter(plus, ColOf(plus, across), row, out float high) || !TryOuter(minus, ColOf(minus, across), row, out float low)) return false;
                float v = p[DepthAxis(plus)];
                if (v > high || v < low) return false;
            }
            return true;
        }

        /// <summary>경계 상자 면 — 파일에 없는 모델 · 옛 상자 건물.</summary>
        public static SurfaceModel Box(string id, Vector3 size)
        {
            var m = new SurfaceModel { Id = id, Min = new Vector3(-size.x * .5f, 0f, -size.z * .5f), Max = new Vector3(size.x * .5f, Mathf.Max(2f, size.y), size.z * .5f) };
            m.Allocate(StepFor(size), StepYFor(m.Max.y));
            for (int face = 0; face < 4; face++)
            {
                float d = face == 0 ? m.Max.x : face == 1 ? m.Min.x : face == 2 ? m.Max.z : m.Min.z;
                ushort v = m.Quantize(face, d);
                for (int i = 0; i < m.Depth[face].Length; i++) m.Depth[face][i] = m.Outer[face][i] = v;
            }
            return m;
        }

        public static float StepFor(Vector3 size) => Mathf.Clamp(Mathf.Max(size.x, size.z) / 40f, .5f, 1.5f);
        public static float StepYFor(float height) => Mathf.Clamp(height / 80f, .6f, 1.6f);

        public void Allocate(float stepU, float stepY)
        {
            StepU = stepU;
            StepY = stepY;
            Rows = Mathf.Max(1, Mathf.CeilToInt((Max.y - Min.y) / stepY));
            for (int face = 0; face < 4; face++)
            {
                int axis = AcrossAxis(face);
                Cols[face] = Mathf.Max(1, Mathf.CeilToInt((Max[axis] - Min[axis]) / stepU));
                Depth[face] = new ushort[Cols[face] * Rows];
                Outer[face] = new ushort[Cols[face] * Rows];
                for (int i = 0; i < Depth[face].Length; i++) Depth[face][i] = Outer[face][i] = Miss;
            }
        }

        public ushort Quantize(int face, float depth) => (ushort)Mathf.Clamp(Mathf.RoundToInt((depth - Min[DepthAxis(face)]) / Unit), 0, Miss - 1);

        public static void Write(BinaryWriter w, IReadOnlyList<SurfaceModel> models)
        {
            w.Write(0x53524632);   // "SRF2"
            w.Write(models.Count);
            foreach (SurfaceModel m in models)
            {
                w.Write(m.Id);
                for (int i = 0; i < 3; i++) w.Write(m.Min[i]);
                for (int i = 0; i < 3; i++) w.Write(m.Max[i]);
                w.Write(m.StepU);
                w.Write(m.StepY);
                w.Write(m.Rows);
                for (int face = 0; face < 4; face++)
                {
                    w.Write(m.Cols[face]);
                    foreach (ushort v in m.Depth[face]) w.Write(v);
                    foreach (ushort v in m.Outer[face]) w.Write(v);
                }
            }
        }

        public static List<SurfaceModel> Read(byte[] bytes)
        {
            var list = new List<SurfaceModel>();
            using var r = new BinaryReader(new MemoryStream(bytes));
            if (r.ReadInt32() != 0x53524632) return list;
            int count = r.ReadInt32();
            for (int k = 0; k < count; k++)
            {
                var m = new SurfaceModel { Id = r.ReadString() };
                for (int i = 0; i < 3; i++) m.Min[i] = r.ReadSingle();
                for (int i = 0; i < 3; i++) m.Max[i] = r.ReadSingle();
                m.StepU = r.ReadSingle();
                m.StepY = r.ReadSingle();
                m.Rows = r.ReadInt32();
                for (int face = 0; face < 4; face++)
                {
                    m.Cols[face] = r.ReadInt32();
                    var d = new ushort[m.Cols[face] * m.Rows];
                    for (int i = 0; i < d.Length; i++) d[i] = r.ReadUInt16();
                    m.Depth[face] = d;
                    var o = new ushort[d.Length];
                    for (int i = 0; i < o.Length; i++) o[i] = r.ReadUInt16();
                    m.Outer[face] = o;
                }
                list.Add(m);
            }
            return list;
        }
    }

    /// <summary>구운 표면 지도 모음.</summary>
    public static class BuildingSurfaces
    {
        public const string Resource = "FireLook/surfaces";
        private static Dictionary<string, SurfaceModel> table;
        private static readonly Dictionary<string, SurfaceModel> boxes = new();

        public static void Reload() { table = null; boxes.Clear(); }
        public static int ModelCount { get { Load(); return table.Count; } }

        private static void Load()
        {
            if (table != null) return;
            table = new Dictionary<string, SurfaceModel>();
            TextAsset asset = Resources.Load<TextAsset>(Resource);
            if (asset == null) return;
            foreach (SurfaceModel m in SurfaceModel.Read(asset.bytes)) table[m.Id] = m;
        }

        public static SurfaceModel For(string modelId, Vector3 sizeMeters)
        {
            Load();
            if (modelId != null && table.TryGetValue(modelId, out SurfaceModel baked)) return baked;
            string key = modelId + "|" + sizeMeters.x.ToString("F1") + "|" + sizeMeters.y.ToString("F1") + "|" + sizeMeters.z.ToString("F1");
            if (!boxes.TryGetValue(key, out SurfaceModel box)) boxes[key] = box = SurfaceModel.Box(modelId, sizeMeters);
            return box;
        }
    }
}
