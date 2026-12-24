using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Bushfire.Sim;

namespace Bushfire.Render
{
    /// <summary>
    /// 격자 고도로 지형 메시를 만든다. 200×200 셀 → 201×201 정점.
    /// 정점은 셀 중심이 아니라 셀 모서리에 놓이므로 고도는 인접 4셀의 평균을 쓴다.
    /// (셀 하나를 그냥 집으면 지형이 반 셀 밀린다)
    /// </summary>
    public static class TerrainMesh
    {
        /// <param name="verticalExaggeration">
        /// 표시용 수직 과장. 메시 높이만 부풀린다 — 확산 계산은 실제 고도를 쓰므로 영향이 없다.
        /// </param>
        /// <param name="holes">땅이 파이는 네모(격자 좌표 · 터널 내리막). 걸친 칸만 잘게 나눠 그 자리 삼각형을 뺀다.</param>
        /// <returns>격자 모서리 정점(구멍과 상관없이 그대로 — 표면 높이 · 마우스 광선이 읽는다).</returns>
        public static Vector3[] Rebuild(Mesh mesh, FireGrid grid, float cellSize, float verticalExaggeration, IReadOnlyList<Rect> holes = null)
        {
            int vertsX = grid.Width + 1;
            int vertsY = grid.Height + 1;

            var vertices = new Vector3[vertsX * vertsY];
            var uv = new Vector2[vertices.Length];

            for (int j = 0; j < vertsY; j++)
            {
                for (int i = 0; i < vertsX; i++)
                {
                    int index = j * vertsX + i;
                    float elevation = CornerElevation(grid, i, j) * verticalExaggeration;

                    vertices[index] = new Vector3(i * cellSize, elevation, j * cellSize);

                    // 텍스처 한 텍셀 = 셀 하나. 정점이 텍셀 경계에 정확히 떨어진다.
                    uv[index] = new Vector2(i / (float)grid.Width, j / (float)grid.Height);
                }
            }

            var triangles = new List<int>(grid.Width * grid.Height * 6);
            List<Vector3> extra = null;
            List<Vector2> extraUv = null;
            for (int j = 0; j < grid.Height; j++)
            {
                for (int i = 0; i < grid.Width; i++)
                {
                    int v00 = j * vertsX + i;
                    int v10 = v00 + 1;
                    int v01 = v00 + vertsX;
                    int v11 = v01 + 1;

                    if (TryHole(holes, i, j, out Rect hole))
                    {
                        extra ??= new List<Vector3>();
                        extraUv ??= new List<Vector2>();
                        // 구멍 아래 · 위(칸 폭 전부) · 왼쪽 · 오른쪽 — 넷 중 넓이가 있는 것만.
                        float x0 = i, x1 = i + 1, y0 = j, y1 = j + 1;
                        float hx0 = Mathf.Max(x0, hole.xMin), hx1 = Mathf.Min(x1, hole.xMax), hy0 = Mathf.Max(y0, hole.yMin), hy1 = Mathf.Min(y1, hole.yMax);
                        Patch(x0, y0, x1, hy0);
                        Patch(x0, hy1, x1, y1);
                        Patch(x0, hy0, hx0, hy1);
                        Patch(hx1, hy0, x1, hy1);
                        continue;

                        void Patch(float ax, float ay, float bx, float by)
                        {
                            if (bx - ax < 1e-4f || by - ay < 1e-4f) return;
                            int first = vertices.Length + extra.Count;
                            foreach (Vector2 p in new[] { new Vector2(ax, ay), new Vector2(ax, by), new Vector2(bx, by), new Vector2(bx, ay) })
                            {
                                float u = p.x - i, v = p.y - j;
                                float h00 = vertices[v00].y, h10 = vertices[v10].y, h01 = vertices[v01].y, h11 = vertices[v11].y;
                                float height = v >= u ? h00 + (h11 - h01) * u + (h01 - h00) * v : h00 + (h10 - h00) * u + (h11 - h10) * v;
                                extra.Add(new Vector3(p.x * cellSize, height, p.y * cellSize));
                                extraUv.Add(new Vector2(p.x / grid.Width, p.y / grid.Height));
                            }
                            triangles.Add(first); triangles.Add(first + 1); triangles.Add(first + 2);
                            triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 3);
                        }
                    }

                    // 이 순서라야 면 노멀이 +Y(위)를 향한다. 뒤집으면 조명이 밑에서 든다.
                    triangles.Add(v00); triangles.Add(v01); triangles.Add(v11);
                    triangles.Add(v00); triangles.Add(v11); triangles.Add(v10);
                }
            }

            mesh.Clear();

            // 인덱스 포맷은 정점·삼각형을 넣기 '전에' 정해야 한다. 나중에 바꾸면 이미 들어간
            // 인덱스 버퍼가 잘린다. 정점 4만 개는 16비트 한계(65535) 안이지만 삼각형 인덱스는
            // 24만 개라, 포맷을 명시하지 않으면 삼각형이 통째로 날아가 아무것도 안 그려진다.
            // 그때도 bounds는 정점만 보고 계산되므로 멀쩡해 보인다.
            mesh.indexFormat = IndexFormat.UInt32;

            if (extra == null)
            {
                mesh.vertices = vertices;
                mesh.uv = uv;
            }
            else
            {
                var all = new List<Vector3>(vertices);
                all.AddRange(extra);
                var allUv = new List<Vector2>(uv);
                allUv.AddRange(extraUv);
                mesh.SetVertices(all);
                mesh.SetUVs(0, allUv);
            }
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();   // 조명이 걸릴 대상이 바로 이것
            mesh.RecalculateBounds();
            return vertices;
        }

        /// <summary>칸 (i, j)에 겹치는 구멍(하나만 — 터널 하나).</summary>
        private static bool TryHole(IReadOnlyList<Rect> holes, int i, int j, out Rect hole)
        {
            hole = default;
            if (holes == null) return false;
            var cell = new Rect(i, j, 1f, 1f);
            foreach (Rect r in holes)
                if (r.Overlaps(cell)) { hole = r; return true; }
            return false;
        }

        private static float CornerElevation(FireGrid grid, int i, int j)
        {
            int x0 = Mathf.Clamp(i - 1, 0, grid.Width - 1);
            int x1 = Mathf.Clamp(i, 0, grid.Width - 1);
            int y0 = Mathf.Clamp(j - 1, 0, grid.Height - 1);
            int y1 = Mathf.Clamp(j, 0, grid.Height - 1);

            return (grid.GetCell(x0, y0).elevation + grid.GetCell(x1, y0).elevation +
                    grid.GetCell(x0, y1).elevation + grid.GetCell(x1, y1).elevation) * 0.25f;
        }
    }
}
