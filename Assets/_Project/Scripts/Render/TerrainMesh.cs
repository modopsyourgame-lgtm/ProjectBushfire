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
        public static Vector3[] Rebuild(Mesh mesh, FireGrid grid, float cellSize, float verticalExaggeration)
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

            var triangles = new int[grid.Width * grid.Height * 6];
            int t = 0;
            for (int j = 0; j < grid.Height; j++)
            {
                for (int i = 0; i < grid.Width; i++)
                {
                    int v00 = j * vertsX + i;
                    int v10 = v00 + 1;
                    int v01 = v00 + vertsX;
                    int v11 = v01 + 1;

                    // 이 순서라야 면 노멀이 +Y(위)를 향한다. 뒤집으면 조명이 밑에서 든다.
                    triangles[t++] = v00; triangles[t++] = v01; triangles[t++] = v11;
                    triangles[t++] = v00; triangles[t++] = v11; triangles[t++] = v10;
                }
            }

            mesh.Clear();

            // 인덱스 포맷은 정점·삼각형을 넣기 '전에' 정해야 한다. 나중에 바꾸면 이미 들어간
            // 인덱스 버퍼가 잘린다. 정점 4만 개는 16비트 한계(65535) 안이지만 삼각형 인덱스는
            // 24만 개라, 포맷을 명시하지 않으면 삼각형이 통째로 날아가 아무것도 안 그려진다.
            // 그때도 bounds는 정점만 보고 계산되므로 멀쩡해 보인다.
            mesh.indexFormat = IndexFormat.UInt32;

            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();   // 조명이 걸릴 대상이 바로 이것
            mesh.RecalculateBounds();
            return vertices;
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
