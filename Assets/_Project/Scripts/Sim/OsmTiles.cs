using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 실제 미국 도시(워싱턴주 스포캔 · OpenStreetMap) 조각 넷 — 도시 생성기 v4(2026-12-18)의 재료. 가공은 tools/osm/process.py가 했다
    /// (위경도 → 칸 20m · 도로 등급 둘 · 물 · 철도 · 토지 이용 · 건물). 여기서는 <see cref="OsmTileData"/>의 상수를 한 번 풀어 둔다 — 불변이라 어느 스레드에서 읽어도 된다.
    /// 지도 데이터 © OpenStreetMap 기여자 (ODbL 1.0).
    /// </summary>
    public sealed class OsmTile
    {
        public string Id;
        public int Size;
        /// <summary>도로 줄(조각 좌표 · 4방향으로 이어진 칸 차례) · 등급(3 간선 · 2 보조).</summary>
        public List<(RoadClass cls, Vector2Int[] cells)> Roads = new();
        public bool[] Water, Rail;
        /// <summary>주차장(amenity=parking · landuse=parking · 지하 · 길가 제외) · 녹지(leisure=park · garden · playground · pitch) 칸 — 보충 추출(2026-12-18).</summary>
        public bool[] Parking, Green;
        /// <summary>칸 가운데의 토지 이용(r 주거 · c 상업 · i 공업 · g 녹지 · . 그 밖).</summary>
        public char[] Landuse;
        /// <summary>
        /// 열린 땅(빈 블록 채우기 2차 · 생성기 v6 · 2026-12-18) — p 공원 · 정원 · 놀이터 / t 운동장 · 경기장 · 체육 시설 / s 학교 · 대학 · 유치원 부지 / m 묘지 / . 그 밖.
        /// 옛 가공본이면 전부 '.'.
        /// </summary>
        public char[] Open;
        /// <summary>지상 주차장 외곽선(조각 칸 좌표 · 바깥 고리 · 닫는 점 없음 · 생성기 v6).</summary>
        public List<Vector2[]> Lots = new();
        public List<OsmBuilding> Buildings = new();

        public int Index(int x, int y) => y * Size + x;
        public bool Inside(int x, int y) => x >= 0 && y >= 0 && x < Size && y < Size;
        public char LanduseAt(int x, int y) => Inside(x, y) ? Landuse[Index(x, y)] : '.';
        public char OpenAt(int x, int y) => Inside(x, y) ? Open[Index(x, y)] : '.';
    }

    public sealed class OsmBuilding
    {
        public Vector2Int[] Cells;
        /// <summary>높이(m · height 또는 building:levels × 3m). 모르면 음수.</summary>
        public float Height;
        public int AreaSquareMeters;
        /// <summary>OSM building 값(yes · house · apartments · commercial · industrial …).</summary>
        public string Kind;
        /// <summary>조각 경계에 잘렸나(생성기가 지운다 — 이음매를 가로지르는 건물).</summary>
        public bool Cut;
        /// <summary>외곽선(조각 칸 좌표 · 바깥 고리 · 닫는 점 없음) — 2칸 이상 건물만(돌출 건물 · 생성기 v5 이상의 그리기). 없으면 null.</summary>
        public Vector2[] Outline;
        /// <summary>다층 주차장(OSM parking=multi-storey · 2026-12-19) — 생성기 v7은 주차 타워로 세운다(옛 생성기는 안 본다).</summary>
        public bool MultiStoreyParking;
    }

    public static class OsmTiles
    {
        /// <summary>ODbL 출처 표기(타이틀 화면 아래 · 설정 화면 — docs/OSM_LICENSE.md). 글자는 여기 한 곳에만 둔다.</summary>
        public const string Attribution = "지도 데이터 © OpenStreetMap 기여자 (ODbL)";
        public const string CopyrightUrl = "https://www.openstreetmap.org/copyright";

        [Serializable] private sealed class TileJson { public string id; public int size; public RoadJson[] roads; public int[] rail; public int[] water; public string landuse; public BuildingJson[] buildings; public int[] parking; public int[] green; public LotJson[] lots; public string open; }
        [Serializable] private sealed class LotJson { public float[] p; }
        [Serializable] private sealed class RoadJson { public int c; public int[] cells; }
        [Serializable] private sealed class BuildingJson { public int[] cells; public float h; public int a; public string k; public int cut; public float[] p; public int pk; }

        private static readonly object gate = new();
        private static OsmTile[] tiles;

        /// <summary>조각 넷(차례 = <see cref="OsmTileData.Ids"/>). 처음 부를 때 한 번 푼다.</summary>
        public static IReadOnlyList<OsmTile> All
        {
            get
            {
                lock (gate)
                {
                    if (tiles != null) return tiles;
                    var loaded = new OsmTile[OsmTileData.Ids.Length];
                    for (int t = 0; t < loaded.Length; t++) loaded[t] = Parse(Decompress(OsmTileData.GzipBase64[t]));
                    tiles = loaded;
                    return tiles;
                }
            }
        }

        /// <summary>가공본 JSON 문자열(검사가 SHA를 다시 잰다).</summary>
        public static string Decompress(string gzipBase64)
        {
            byte[] packed = Convert.FromBase64String(gzipBase64);
            using var input = new MemoryStream(packed);
            using var gz = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gz.CopyTo(output);
            return Encoding.UTF8.GetString(output.ToArray());
        }

        private static OsmTile Parse(string json)
        {
            TileJson j = JsonUtility.FromJson<TileJson>(json);
            int n = j.size;
            var tile = new OsmTile { Id = j.id, Size = n, Water = new bool[n * n], Rail = new bool[n * n], Parking = new bool[n * n], Green = new bool[n * n], Landuse = j.landuse.ToCharArray(),
                                     Open = !string.IsNullOrEmpty(j.open) && j.open.Length == n * n ? j.open.ToCharArray() : new string('.', n * n).ToCharArray() };
            if (j.lots != null) foreach (LotJson lot in j.lots) { Vector2[] ring = Ring(lot.p); if (ring != null) tile.Lots.Add(ring); }
            foreach (RoadJson r in j.roads)
            {
                var cells = new Vector2Int[r.cells.Length / 2];
                for (int i = 0; i < cells.Length; i++) cells[i] = new Vector2Int(r.cells[2 * i], r.cells[2 * i + 1]);
                tile.Roads.Add((r.c >= 3 ? RoadClass.Arterial : RoadClass.Collector, cells));
            }
            for (int i = 0; i + 1 < j.water.Length; i += 2) tile.Water[j.water[i + 1] * n + j.water[i]] = true;
            for (int i = 0; i + 1 < j.rail.Length; i += 2) tile.Rail[j.rail[i + 1] * n + j.rail[i]] = true;
            if (j.parking != null) for (int i = 0; i + 1 < j.parking.Length; i += 2) tile.Parking[j.parking[i + 1] * n + j.parking[i]] = true;
            if (j.green != null) for (int i = 0; i + 1 < j.green.Length; i += 2) tile.Green[j.green[i + 1] * n + j.green[i]] = true;
            foreach (BuildingJson b in j.buildings)
            {
                var cells = new Vector2Int[b.cells.Length / 2];
                for (int i = 0; i < cells.Length; i++) cells[i] = new Vector2Int(b.cells[2 * i], b.cells[2 * i + 1]);
                tile.Buildings.Add(new OsmBuilding { Cells = cells, Height = b.h, AreaSquareMeters = b.a, Kind = b.k ?? "yes", Cut = b.cut != 0, Outline = Ring(b.p), MultiStoreyParking = b.pk != 0 });
            }
            return tile;
        }

        /// <summary>평평한 [x0, y0, x1, y1, …] → 점 목록(3점 미만이면 null).</summary>
        private static Vector2[] Ring(float[] flat)
        {
            if (flat == null || flat.Length < 6) return null;
            var ring = new Vector2[flat.Length / 2];
            for (int i = 0; i < ring.Length; i++) ring[i] = new Vector2(flat[2 * i], flat[2 * i + 1]);
            return ring;
        }
    }
}
