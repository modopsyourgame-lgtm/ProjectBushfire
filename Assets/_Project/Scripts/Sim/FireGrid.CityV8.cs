using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 생성기 v8(2026-12-19 3차 — 사람 확인 「도로 옆 네모난 회색 포장 · 주차장 진입로 · 입구」) — v7 위에 얹는 것:
    ///   · 보도는 차도 옆 정해진 폭(<c>citySidewalkWidthMeters</c> 3m)의 띠만. 띠는 둥글린 아스팔트 가장자리를 따라가므로 교차로 모서리도 둥글다(<see cref="RoadField"/>).
    ///     회색 네모의 세 겹 — ① 도로 칸(20m) 전체의 보도 바닥 텍셀 ② 길 가운데에서 10m까지 가던 넓은 보도 메시 ③ 상가 · 공업 건물 칸 전체의 포장 — 을 걷어 낸다:
    ///     ①은 그리기가 풀 바닥으로 바꿔 칠하고(땅 종류 Sidewalk = 「도로 칸」이라는 뜻은 시뮬에 그대로 둔다 — 읽는 곳이 많다) ②는 띠 폭, ③은 여기 <see cref="PaintGroundV8"/>.
    ///   · 포장으로 남는 것 = 보행로 · 진입로 · 주차장 판(전부 메시) + 광장(OSM 보행 구역 외곽선대로) + 소방서 대지 · 철도.
    /// v7 이하 도시는 그대로다(띠 폭 0 = 옛 규칙).
    /// </summary>
    public partial class FireGrid
    {
        private sealed partial class CityV2Builder
        {
            /// <summary>보도 띠 폭(m) — v8만. v7 이하는 0(옛 규칙: 길 가운데에서 10m까지).</summary>
            private float SidewalkMetersV8 => version >= 8 ? config.CitySidewalkWidthMeters : 0f;

            private List<Vector2[]> plazaRings = new();
            /// <summary>도로로 안 만든 주차장 service 길(조각별 · v8만 센다).</summary>
            private readonly int[] lotRoadLines = new int[4], lotRoadCells = new int[4];
            /// <summary>칸 가운데가 광장 안인 칸 — 채움 건물을 안 세운다(v8만 · 그 밖은 null).</summary>
            private bool[] plazaCell;

            /// <summary>OSM 광장 외곽선(조각 좌표 → 격자 좌표) · 광장 칸.</summary>
            private void MarkPlazasV8(IReadOnlyList<OsmTile> tiles)
            {
                plazaCell = new bool[n];
                for (int k = 0; k < tiles.Count; k++)
                    foreach (Vector2[] ring in tiles[k].Plazas)
                    {
                        if (ring == null || ring.Length < 3) continue;
                        var outline = new Vector2[ring.Length];
                        Vector2 lo = ring[0] + tileOrigin[k], hi = lo;
                        for (int p = 0; p < ring.Length; p++)
                        {
                            outline[p] = ring[p] + tileOrigin[k];
                            lo = Vector2.Min(lo, outline[p]);
                            hi = Vector2.Max(hi, outline[p]);
                        }
                        plazaRings.Add(outline);
                        for (int y = Mathf.Max(0, Mathf.FloorToInt(lo.y)); y <= Mathf.Min(h - 1, Mathf.FloorToInt(hi.y)); y++)
                            for (int x = Mathf.Max(0, Mathf.FloorToInt(lo.x)); x <= Mathf.Min(w - 1, Mathf.FloorToInt(hi.x)); x++)
                                if (Inside(outline, new Vector2(x + .5f, y + .5f))) plazaCell[y * w + x] = true;
                    }
            }

            private static bool Inside(Vector2[] ring, Vector2 p)
            {
                bool inside = false;
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    Vector2 a = ring[i], b = ring[j];
                    if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
                }
                return inside;
            }

            /// <summary>
            /// 건물 칸의 포장(상가 · 사무 = Lot, 창고 · 공장 = IndustrialYard)을 잔디로 — 모델 · 외곽선보다 큰 20m 사각 받침이 「뜻 없는 네모 포장」이었다.
            /// 소방서 대지(예약 칸) · 철도는 그대로 둔다(본부 앞마당 · 자갈 마당은 뜻이 있다).
            /// </summary>
            private void PaintGroundV8()
            {
                for (int i = 0; i < n; i++)
                {
                    if (!occupied[i] || reserved[i] || rail[i]) continue;
                    if (ground[i] is (byte)CityGround.Lot or (byte)CityGround.IndustrialYard) ground[i] = (byte)CityGround.Lawn;
                }
            }
        }
    }
}
