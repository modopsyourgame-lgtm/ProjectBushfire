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

        // ── 주차장에 딸린 길 · 진입 지점 · 보행 광장(2026-12-19 · 생성기 v8 재료 · tools/osm/process.py의 rk · rl · access · plaza) ──
        // 옛 가공본에는 없다 — 그때는 RoadKind 전부 0 · RoadLot 전부 -1 · LotAccess · Plazas 빈 배열. 생성기 v4~v7은 이 칸들을 안 읽는다.

        /// <summary>원본 길이 highway=service였다.</summary>
        public const int RoadKindService = 1;
        /// <summary>조각 안 길이의 절반 이상이 주차장 다각형 하나 안에 있다(주차장 안 길 · service 길에만 선다).</summary>
        public const int RoadKindInsideParking = 2;
        /// <summary>길의 끝점이 주차장 다각형 안(외곽선 ±1m 포함)이다(주차장에서 끝나는 길 · service 길에만 선다).</summary>
        public const int RoadKindEndsInParking = 4;

        /// <summary>도로 줄마다 비트(<see cref="Roads"/>와 같은 길이 · 차례) — <see cref="RoadKindService"/> · <see cref="RoadKindInsideParking"/> · <see cref="RoadKindEndsInParking"/>. 한 길이 조각 경계에서 여러 줄로 끊겼으면 줄마다 같은 값.</summary>
        public int[] RoadKind = Array.Empty<int>();
        /// <summary>도로 줄이 딸린 지상 주차장(<see cref="Lots"/> 번호) — 비트 2 · 4가 안 섰거나 다층 · 건물 주차장이면 -1. <see cref="Roads"/>와 같은 길이 · 차례.</summary>
        public int[] RoadLot = Array.Empty<int>();
        /// <summary>
        /// 주차장의 통로 · 진입로가 공용 도로(도로 줄 중 비트 2 · 4가 없는 것)와 만나는 점 — 주차장 번호 차례. 한 주차장에 여럿일 수 있고 없는 주차장도 있다(OSM에 통로가 안 그려진 곳).
        /// 통로 묶음이 주차장 둘에 걸치면 만나는 점마다 두 주차장에 한 번씩 나온다.
        /// </summary>
        public OsmLotAccess[] LotAccess = Array.Empty<OsmLotAccess>();
        /// <summary>선로 중심선(생성기 v9 · 2026-12-23) — 조각 칸 좌표 꺾은선. 나란한 OSM railway 선을 가운데 한 묶음으로 합친 것(tools/osm/process.py의 tracks). v8 이하는 안 읽는다.</summary>
        public Vector2[][] Tracks = Array.Empty<Vector2[]>();
        /// <summary>보행 광장(highway=pedestrian · area=yes) 외곽선 — 조각 칸 좌표 · 바깥 고리 · 닫는 점 없음(<see cref="Lots"/>와 같은 규칙 · 조각 밖으로 나간 점도 그대로).</summary>
        public Vector2[][] Plazas = Array.Empty<Vector2[]>();

        /// <summary>도로 줄이 주차장에 딸린 길인가(비트 2 또는 4).</summary>
        public bool RoadServesParking(int road) => road >= 0 && road < RoadKind.Length && (RoadKind[road] & (RoadKindInsideParking | RoadKindEndsInParking)) != 0;

        public int Index(int x, int y) => y * Size + x;
        public bool Inside(int x, int y) => x >= 0 && y >= 0 && x < Size && y < Size;
        public char LanduseAt(int x, int y) => Inside(x, y) ? Landuse[Index(x, y)] : '.';
        public char OpenAt(int x, int y) => Inside(x, y) ? Open[Index(x, y)] : '.';
    }

    /// <summary>주차장 진입 지점에서 주차장 쪽으로 들어가는 길의 종류(OSM service 값 — 가공본의 "k").</summary>
    public enum OsmAccessKind
    {
        /// <summary>그 밖의 service 길(종류 없음 · 드라이브스루 · 사유 길 · 비트 2 · 4가 선 도로 줄).</summary>
        Service,
        /// <summary>주차장 통로(service=parking_aisle).</summary>
        Aisle,
        /// <summary>진입로(service=driveway).</summary>
        Driveway,
    }

    /// <summary>주차장 진입 지점 하나(가공본의 "access" · 2026-12-19) — 좌표는 조각 칸(1 = 20m · 왼쪽 아래 원점).</summary>
    public struct OsmLotAccess
    {
        /// <summary>주차장 번호(<see cref="OsmTile.Lots"/>).</summary>
        public int Lot;
        /// <summary>통로 · 진입로가 공용 도로와 점을 나누는 자리(도로 중심선 위 — 내림하면 그 도로 줄의 칸).</summary>
        public Vector2 Point;
        /// <summary>그 점에서 주차장 쪽으로 길을 따라 10m 간 자리를 향하는 단위 벡터.</summary>
        public Vector2 Direction;
        public OsmAccessKind Kind;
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

        [Serializable] private sealed class TileJson { public string id; public int size; public RoadJson[] roads; public int[] rail; public int[] water; public string landuse; public BuildingJson[] buildings; public int[] parking; public int[] green; public LotJson[] lots; public string open;
                                                     public int[] rk; public int[] rl; public AccessJson[] access; public LotJson[] plaza; public LotJson[] tracks; }
        [Serializable] private sealed class LotJson { public float[] p; }
        [Serializable] private sealed class AccessJson { public int l; public float x, y, dx, dy; public string k; }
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
            // 가공본의 주차장 번호 → Lots 번호. 고리가 3점 미만이면 Lots에 안 들어가 뒤 번호가 밀리므로(지금 가공본에는 없다) rl · access의 번호를 이 표로 옮긴다.
            int[] lotIndex = new int[j.lots?.Length ?? 0];
            for (int i = 0; i < lotIndex.Length; i++)
            {
                Vector2[] ring = Ring(j.lots[i].p);
                lotIndex[i] = ring != null ? tile.Lots.Count : -1;
                if (ring != null) tile.Lots.Add(ring);
            }
            foreach (RoadJson r in j.roads)
            {
                var cells = new Vector2Int[r.cells.Length / 2];
                for (int i = 0; i < cells.Length; i++) cells[i] = new Vector2Int(r.cells[2 * i], r.cells[2 * i + 1]);
                tile.Roads.Add((r.c >= 3 ? RoadClass.Arterial : RoadClass.Collector, cells));
            }
            // 주차장에 딸린 길 · 진입 지점 · 광장(2026-12-19) — 칸이 없거나(옛 가공본 · JsonUtility는 null 또는 빈 배열을 준다) 길이가 도로 줄 수와 다르면 「모른다」(0 · -1)로 둔다.
            int roads = tile.Roads.Count;
            tile.RoadKind = new int[roads];
            tile.RoadLot = new int[roads];
            bool kinds = j.rk != null && j.rk.Length == roads, owners = j.rl != null && j.rl.Length == roads;
            for (int i = 0; i < roads; i++)
            {
                tile.RoadKind[i] = kinds ? j.rk[i] : 0;
                tile.RoadLot[i] = owners && j.rl[i] >= 0 && j.rl[i] < lotIndex.Length ? lotIndex[j.rl[i]] : -1;
            }
            if (j.access != null && j.access.Length > 0)
            {
                var access = new List<OsmLotAccess>(j.access.Length);
                foreach (AccessJson a in j.access)
                {
                    if (a.l < 0 || a.l >= lotIndex.Length || lotIndex[a.l] < 0) continue;
                    access.Add(new OsmLotAccess { Lot = lotIndex[a.l], Point = new Vector2(a.x, a.y), Direction = new Vector2(a.dx, a.dy),
                                                  Kind = a.k == "aisle" ? OsmAccessKind.Aisle : a.k == "driveway" ? OsmAccessKind.Driveway : OsmAccessKind.Service });
                }
                tile.LotAccess = access.ToArray();
            }
            if (j.plaza != null && j.plaza.Length > 0)
            {
                var plazas = new List<Vector2[]>(j.plaza.Length);
                foreach (LotJson plaza in j.plaza) { Vector2[] ring = Ring(plaza.p); if (ring != null) plazas.Add(ring); }
                tile.Plazas = plazas.ToArray();
            }
            if (j.tracks != null && j.tracks.Length > 0)
            {
                var tracks = new List<Vector2[]>(j.tracks.Length);
                foreach (LotJson track in j.tracks)
                {
                    if (track.p == null || track.p.Length < 4) continue;
                    var line = new Vector2[track.p.Length / 2];
                    for (int i = 0; i < line.Length; i++) line[i] = new Vector2(track.p[2 * i], track.p[2 * i + 1]);
                    tracks.Add(line);
                }
                tile.Tracks = tracks.ToArray();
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
