using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 유닛 몸통 메시를 코드로 만든다. 애셋을 사지 않고 나무와 같은 방식으로 간다.
    ///
    /// 기울기 75도는 거의 탑다운이라 <b>위에서 본 실루엣</b>만 맞으면 된다.
    /// 옆면 디테일은 화면에 나타나지 않으므로 면을 쓰지 않는다.
    ///
    /// ── 감는 방향 ────────────────────────────────────────────────
    /// 나무에서 구 메시만 반대로 감겨 안팎이 뒤집혔던 적이 있다. 옆에서 볼 때는
    /// 티가 안 나다가 시점을 올리자 드러났다. 그 일을 반복하지 않으려고 여기서는
    /// 면을 직접 나열하지 않고 <see cref="AddQuad"/> 하나만 쓴다.
    /// 접선 두 개의 외적이 바깥 방향이 되도록 넘기면 감는 방향이 저절로 맞는다.
    /// </summary>
    public static class UnitMeshes
    {
        /// <summary>
        /// 면 하나. u × v 가 바깥 방향이 되도록 접선을 넘길 것.
        /// 네 꼭짓점은 (c-u-v, c+u-v, c+u+v, c-u+v) 순서로 놓인다.
        /// </summary>
        private static void AddQuad(List<Vector3> verts, List<int> tris,
                                    Vector3 centre, Vector3 u, Vector3 v)
        {
            int at = verts.Count;

            verts.Add(centre - u - v);
            verts.Add(centre + u - v);
            verts.Add(centre + u + v);
            verts.Add(centre - u + v);

            tris.Add(at); tris.Add(at + 1); tris.Add(at + 2);
            tris.Add(at); tris.Add(at + 2); tris.Add(at + 3);
        }

        /// <summary>
        /// 상자 하나. 여섯 면 전부 바깥을 향한다.
        /// 접선 짝은 외적이 그 면의 바깥 방향이 되도록 골라 뒀다 —
        /// Cross(Y,Z)=X · Cross(Z,X)=Y · Cross(X,Y)=Z 를 그대로 쓴다.
        /// </summary>
        private static void AddBox(List<Vector3> verts, List<int> tris,
                                   Vector3 centre, Vector3 half)
        {
            Vector3 x = Vector3.right * half.x;
            Vector3 y = Vector3.up * half.y;
            Vector3 z = Vector3.forward * half.z;

            AddQuad(verts, tris, centre + x, y, z);    // +X
            AddQuad(verts, tris, centre - x, z, y);    // -X
            AddQuad(verts, tris, centre + y, z, x);    // +Y
            AddQuad(verts, tris, centre - y, x, z);    // -Y
            AddQuad(verts, tris, centre + z, x, y);    // +Z
            AddQuad(verts, tris, centre - z, y, x);    // -Z
        }

        private static Mesh Finish(List<Vector3> verts, List<int> tris, string name)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// 헬기 몸통 — 동체 + 꼬리 붐. 위에서 보면 굵은 몸에 가는 꼬리가 붙은 모양이다.
        ///
        /// 꼬리 로터는 만들지 않는다. 세로로 선 원반이라 75도에서는 선 하나로
        /// 보여 화면에 나타나는 것이 없다.
        ///
        /// +Z를 기수 방향으로 만든다. 그려질 때 진행 방향으로 돌린다.
        /// </summary>
        /// <param name="bodyLength">동체 길이(m).</param>
        /// <param name="bodyWidth">동체 폭(m).</param>
        /// <param name="bodyHeight">동체 높이(m).</param>
        /// <param name="boomLength">꼬리 붐 길이(m).</param>
        public static Mesh BuildHelicopterBody(float bodyLength, float bodyWidth,
                                               float bodyHeight, float boomLength)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            // 동체. 무게중심이 앞쪽에 오도록 원점보다 앞으로 조금 밀어 둔다 —
            // 위에서 보면 꼬리가 길게 빠진 헬기 특유의 비대칭이 이 차이에서 나온다.
            AddBox(verts, tris,
                   new Vector3(0f, 0f, bodyLength * 0.15f),
                   new Vector3(bodyWidth * 0.5f, bodyHeight * 0.5f, bodyLength * 0.5f));

            // 기수. 동체보다 좁고 낮은 상자를 앞에 덧대 코가 뾰족해 보이게 한다.
            AddBox(verts, tris,
                   new Vector3(0f, -bodyHeight * 0.1f, bodyLength * 0.72f),
                   new Vector3(bodyWidth * 0.32f, bodyHeight * 0.3f, bodyLength * 0.22f));

            // 꼬리 붐. 동체 뒤에서 뒤로 뻗는다.
            float boomCentre = bodyLength * 0.15f - bodyLength * 0.5f - boomLength * 0.5f;
            AddBox(verts, tris,
                   new Vector3(0f, bodyHeight * 0.12f, boomCentre),
                   new Vector3(bodyWidth * 0.12f, bodyHeight * 0.12f, boomLength * 0.5f));

            // 수평 안정판. 꼬리 끝의 가로 막대다. 위에서 보면 꼬리 끝이 T자로
            // 보여 "여기가 뒤"라는 것이 한눈에 읽힌다.
            AddBox(verts, tris,
                   new Vector3(0f, bodyHeight * 0.12f, boomCentre - boomLength * 0.42f),
                   new Vector3(bodyWidth * 0.45f, bodyHeight * 0.05f, boomLength * 0.06f));

            return Finish(verts, tris, "HeliBody");
        }

        /// <summary>
        /// 소방차 — 물탱크를 실은 차라 길고 각진 상자다.
        ///
        /// 위에서 갈리는 축은 <b>길고 좁은 직사각형</b>이다. 불도저(짧고 앞에 가로판)
        /// 와도, 대원(작은 덩어리 여럿)과도 겹치지 않는다.
        ///
        /// 앞뒤는 운전실로 준다. 탱크보다 좁고 낮은 상자를 앞에 얹으면 위에서
        /// 폭이 한 번 좁아지는 것이 보인다. 사이렌·창문 같은 것은 붙이지 않는다.
        /// </summary>
        public static Mesh BuildFireTruck(float length, float width, float height)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            // 물탱크. 차체의 대부분이다.
            AddBox(verts, tris,
                   new Vector3(0f, 0f, -length * 0.12f),
                   new Vector3(width * 0.5f, height * 0.5f, length * 0.38f));

            // 운전실. 앞쪽에 좁고 낮게.
            AddBox(verts, tris,
                   new Vector3(0f, -height * 0.08f, length * 0.32f),
                   new Vector3(width * 0.40f, height * 0.42f, length * 0.18f));

            return Finish(verts, tris, "FireTruck");
        }

        /// <summary>
        /// 불도저 — 앞의 배토판이 위에서 가로로 튀어나온 판으로 읽힌다.
        ///
        /// 위에서 갈리는 축은 <b>짧은 몸통 + 앞의 가로 막대</b>다. 망치 모양이라
        /// 소방차의 긴 직사각형과 한눈에 갈린다. 배토판이 차체보다 넓은 것이
        /// 실제 불도저의 특징이자 이 실루엣의 핵심이다.
        ///
        /// 앞뒤는 배토판 자체가 준다 — 판이 있는 쪽이 앞이다.
        /// </summary>
        public static Mesh BuildBulldozer(float bodyLength, float bodyWidth, float height,
                                          float bladeWidth)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            // 차체. 소방차보다 짧고 뭉툭하다.
            AddBox(verts, tris,
                   new Vector3(0f, 0f, -bodyLength * 0.1f),
                   new Vector3(bodyWidth * 0.5f, height * 0.5f, bodyLength * 0.5f));

            // 배토판. 차체보다 넓고 얇다.
            AddBox(verts, tris,
                   new Vector3(0f, -height * 0.12f, bodyLength * 0.52f),
                   new Vector3(bladeWidth * 0.5f, height * 0.34f, bodyLength * 0.07f));

            // 배토판을 차체에 잇는 팔 둘. 위에서 보면 몸통과 판 사이가 비어
            // 있어야 판이 따로 붙은 것으로 읽힌다.
            for (int side = -1; side <= 1; side += 2)
            {
                AddBox(verts, tris,
                       new Vector3(side * bodyWidth * 0.32f, -height * 0.18f, bodyLength * 0.3f),
                       new Vector3(bodyWidth * 0.06f, height * 0.08f, bodyLength * 0.2f));
            }

            return Finish(verts, tris, "Bulldozer");
        }

        /// <summary>
        /// 대원 분대 — 차량이 아니라 사람 여럿이다.
        ///
        /// 위에서 갈리는 축은 <b>작은 덩어리 여럿</b>이다. 하나의 몸통이 아니라
        /// 흩어진 점들이라 차량 둘과 근본적으로 다르게 읽히고, 크기도 훨씬 작다.
        ///
        /// 앞뒤는 한 명을 앞에 세워 준다. 대형을 꾸미는 것이 아니라 방향을
        /// 읽히게 하는 최소한이다.
        /// </summary>
        public static Mesh BuildCrewSquad(float spread, float personWidth, float personHeight)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            // 앞선 한 명 + 뒤의 넷. 앞사람이 방향을 만든다.
            var spots = new[]
            {
                new Vector2(0f, 0.5f),
                new Vector2(-0.35f, -0.1f),
                new Vector2(0.35f, -0.1f),
                new Vector2(-0.25f, -0.5f),
                new Vector2(0.25f, -0.5f),
            };

            foreach (Vector2 spot in spots)
            {
                AddBox(verts, tris,
                       new Vector3(spot.x * spread, 0f, spot.y * spread),
                       new Vector3(personWidth * 0.5f, personHeight * 0.5f, personWidth * 0.5f));
            }

            return Finish(verts, tris, "CrewSquad");
        }

        /// <summary>
        /// 세로 배치 쌍발 동체. 로터가 앞뒤에 하나씩이라 꼬리 붐이 없다.
        /// 위에서 보면 굵은 몸통 하나에 원 두 개가 앞뒤로 얹힌 모양이다.
        /// </summary>
        public static Mesh BuildTandemBody(float bodyLength, float bodyWidth, float bodyHeight)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            // 몸통. 단발보다 굵고 길다 — 3,000L을 싣는 기체다.
            AddBox(verts, tris, Vector3.zero,
                   new Vector3(bodyWidth * 0.5f, bodyHeight * 0.5f, bodyLength * 0.5f));

            // 앞뒤 로터 받침. 뒤쪽이 높은 것이 탠덤의 옆모습 특징이고,
            // 위에서도 두 원의 크기 차이로 앞뒤가 읽힌다.
            AddBox(verts, tris,
                   new Vector3(0f, bodyHeight * 0.45f, bodyLength * 0.36f),
                   new Vector3(bodyWidth * 0.22f, bodyHeight * 0.22f, bodyLength * 0.1f));

            AddBox(verts, tris,
                   new Vector3(0f, bodyHeight * 0.72f, -bodyLength * 0.36f),
                   new Vector3(bodyWidth * 0.26f, bodyHeight * 0.42f, bodyLength * 0.12f));

            return Finish(verts, tris, "TandemBody");
        }

        /// <summary>
        /// 멈춰 있는 로터 날개. 원점에서 방사형으로 뻗는 납작한 막대들.
        /// 날 수가 기종을 가르는 실루엣 단서다 — 경헬기 2매, 중형 4매.
        /// </summary>
        public static Mesh BuildRotorBlades(int blades, float radius, float chord) =>
            BuildRotorBlades(blades, radius, chord, new[] { Vector3.zero });

        /// <param name="hubs">로터 축 위치들. 쌍발이면 둘을 넘긴다.</param>
        public static Mesh BuildRotorBlades(int blades, float radius, float chord,
                                            Vector3[] hubs)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            blades = Mathf.Max(1, blades);

            foreach (Vector3 hub in hubs)
            BuildOneRotor(verts, tris, blades, radius, chord, hub);

            return Finish(verts, tris, "RotorBlades");
        }

        private static void BuildOneRotor(List<Vector3> verts, List<int> tris,
                                          int blades, float radius, float chord, Vector3 hub)
        {
            for (int i = 0; i < blades; i++)
            {
                float angle = i / (float)blades * Mathf.PI * 2f;
                float sin = Mathf.Sin(angle), cos = Mathf.Cos(angle);

                // 날개 하나를 +Z 방향으로 만든 뒤 각도만큼 돌려 넣는다.
                var centre = new Vector3(0f, 0f, radius * 0.5f);
                var half = new Vector3(chord * 0.5f, chord * 0.08f, radius * 0.5f);

                int start = verts.Count;
                AddBox(verts, tris, centre, half);

                for (int v = start; v < verts.Count; v++)
                {
                    Vector3 p = verts[v];
                    verts[v] = new Vector3(p.x * cos + p.z * sin, p.y, -p.x * sin + p.z * cos) + hub;
                }
            }

            // 로터 헤드. 날개가 한 점에서 뻗어 나오게 가운데를 채운다.
            AddBox(verts, tris, hub,
                   new Vector3(chord * 0.6f, chord * 0.35f, chord * 0.6f));
        }

        /// <summary>
        /// 도는 로터를 대신할 원반. 반투명으로 얹는다.
        ///
        /// 실제로 돌리지 않는다. 회전 속도와 프레임이 맞물리면 멈춰 보이거나
        /// 거꾸로 도는 착시가 생긴다(웨건휠 현상). 실제 헬기 로터도 눈으로는
        /// 흐릿한 원반으로 보이므로 그쪽이 더 맞기도 하다.
        ///
        /// 한 면만 만든다. 재질에서 양면 그리기(Cull Off)를 켜 두었으므로 아래에서도
        /// 보인다. 메시를 양면으로 만들면 같은 자리에 두 번 그려져 반투명이 두 번
        /// 섞이고, 그만큼 진해진다.
        ///
        /// 평평한 판이라 테두리가 열린 모서리로 남는다. 부피가 없는 면이므로
        /// 그게 맞고, 메시 검사에서도 그렇게 읽으면 된다.
        /// </summary>
        public static Mesh BuildRotorDisc(int segments, float radius) =>
            BuildRotorDisc(segments, radius, new[] { Vector3.zero });

        /// <param name="hubs">원반 중심들. 쌍발이면 둘을 넘긴다.</param>
        public static Mesh BuildRotorDisc(int segments, float radius, Vector3[] hubs)
        {
            segments = Mathf.Max(6, segments);

            var verts = new List<Vector3>();
            var tris = new List<int>();

            foreach (Vector3 hub in hubs)
            for (int i = 0; i < segments; i++)
            {
                float a0 = i / (float)segments * Mathf.PI * 2f;
                float a1 = (i + 1) / (float)segments * Mathf.PI * 2f;

                var p0 = hub + new Vector3(Mathf.Cos(a0) * radius, 0f, Mathf.Sin(a0) * radius);
                var p1 = hub + new Vector3(Mathf.Cos(a1) * radius, 0f, Mathf.Sin(a1) * radius);

                // 법선이 +Y가 되도록 감는다.
                int at = verts.Count;
                verts.Add(hub); verts.Add(p1); verts.Add(p0);
                tris.Add(at); tris.Add(at + 1); tris.Add(at + 2);
            }

            return Finish(verts, tris, "RotorDisc");
        }
    }
}
