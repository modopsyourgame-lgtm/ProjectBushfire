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

        /// <summary>Local +X follows the pad's long axis. Horizontal dimensions are scaled to its footprint.</summary>
        public static Mesh BuildAirFacility(bool runway)
        {
            var vertices = new List<Vector3>();
            var deck = new List<int>();
            var building = new List<int>();
            var paint = new List<int>();
            AddBox(vertices, deck, new Vector3(0f, -1.5f, 0f), new Vector3(100f, 1.5f, 50f));
            AddBox(vertices, building, new Vector3(71f, 4f, 39f), new Vector3(14f, 4f, 9f));
            if (runway)
            {
                for (int x = -72; x <= 72; x += 24)
                    AddBox(vertices, paint, new Vector3(x, .08f, 0f), new Vector3(7f, .08f, 1.5f));
            }
            else
            {
                AddBox(vertices, paint, new Vector3(-9f, .08f, -7f), new Vector3(2f, .08f, 11f));
                AddBox(vertices, paint, new Vector3(9f, .08f, -7f), new Vector3(2f, .08f, 11f));
                AddBox(vertices, paint, new Vector3(0f, .08f, -7f), new Vector3(7f, .08f, 2f));
            }
            var mesh = new Mesh { name = runway ? "Runway" : "Helipad", subMeshCount = 3 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(deck, 0);
            mesh.SetTriangles(building, 1);
            mesh.SetTriangles(paint, 2);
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
        ///
        /// <b>지금은 대체품이다.</b> 게임은 애셋 메시(Art/Models/BrigadeTanker_B)를
        /// 그리고, 이것은 그 애셋이 씬에 안 꽂혔을 때 UnitModels가 경고와 함께
        /// 대신 쓰는 상자이자 되돌릴 자리다. 원점이 몸통 한가운데(y −1.3~+1.3)라
        /// 애셋(바닥 y=0)과 다른데, groundClearance가 경계에서 나오므로 둘 다
        /// 지표에 앉는다. 언제 지울지는 육안 확인 뒤에 정한다.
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
        ///
        /// <b>여기 들어오는 치수는 실제 치수가 아니라 표시 치수다.</b> 이유는
        /// <c>UnitModels.EnsureGroundModels</c>에 적어 뒀다.
        ///
        /// 사람 사이 간격이 사람 폭보다 조금 넓게 잡혀 있다. 일반 줌에서는
        /// 붙어 한 덩어리로 읽히고 최대 확대에서는 다섯으로 갈리라는 뜻이다 —
        /// 간격이 폭보다 좁으면 어느 확대도에서도 갈리지 않아 "작은 소방차"가
        /// 되고, 훨씬 넓으면 일반 줌에서 다시 1~2px짜리 점 다섯으로 흩어진다.
        /// </summary>
        public static Mesh BuildCrewSquad(float spread, float personWidth, float personHeight)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            // 앞선 한 명 + 뒤의 넷. 앞사람이 방향을 만든다.
            var spots = new[]
            {
                new Vector2(0f, 0.5f),
                new Vector2(-0.30f, 0f),
                new Vector2(0.30f, 0f),
                new Vector2(-0.26f, -0.5f),
                new Vector2(0.26f, -0.5f),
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
        /// 안전헬멧 표식 — 대원을 태운 소방차에 붙는다.
        ///
        /// 위에서 <b>둥근 덩어리</b>로만 읽히면 된다. 기울기 75도에서는 챙도
        /// 옆면 굴곡도 화면에 나타나지 않으므로 만들지 않는다 — 낮은 돔 하나다.
        /// 고리 두 겹(밑동 → 어깨 → 꼭대기)이면 위에서 동심원으로 보여
        /// 상자와 갈린다. 그 이상은 이 크기에서 셀 수 없는 디테일이다.
        ///
        /// 바닥면도 만든다. 화면에 안 나오지만 열어 두면 메시 검사가 뚫린
        /// 것으로 잡고, 그 검사를 무디게 만들면 진짜 구멍을 놓친다.
        /// </summary>
        /// <param name="radius">밑동 반지름(m).</param>
        /// <param name="height">전체 높이(m).</param>
        /// <param name="segments">둘레 분할 수.</param>
        public static Mesh BuildCrewHelmet(float radius, float height, int segments)
        {
            segments = Mathf.Max(6, segments);

            var verts = new List<Vector3>();
            var tris = new List<int>();

            // 고리 세 겹. 위로 갈수록 좁아져 돔이 된다.
            float[] ringRadius = { radius, radius * 0.88f, radius * 0.52f };
            float[] ringHeight = { 0f, height * 0.55f, height };

            Vector3 At(int ring, int i)
            {
                float angle = i / (float)segments * Mathf.PI * 2f;
                return new Vector3(Mathf.Cos(angle) * ringRadius[ring],
                                   ringHeight[ring],
                                   Mathf.Sin(angle) * ringRadius[ring]);
            }

            for (int ring = 0; ring < 2; ring++)
            {
                for (int i = 0; i < segments; i++)
                {
                    Vector3 a = At(ring, i), b = At(ring, i + 1);
                    Vector3 c = At(ring + 1, i), d = At(ring + 1, i + 1);

                    // 바깥을 향하게 감는다. 아래 고리에서 위 고리로 올라가는
                    // 순서를 지키면 각이 커지는 쪽이 바깥이 된다.
                    int at = verts.Count;
                    verts.Add(a); verts.Add(c); verts.Add(d); verts.Add(b);

                    tris.Add(at); tris.Add(at + 1); tris.Add(at + 2);
                    tris.Add(at); tris.Add(at + 2); tris.Add(at + 3);
                }
            }

            // 꼭대기 뚜껑(법선 +Y)과 바닥(법선 -Y). 감는 방향이 서로 반대다.
            var top = new Vector3(0f, height, 0f);
            var bottom = Vector3.zero;

            // 감는 순서가 뚜껑과 바닥에서 서로 반대다. 처음에 둘을 맞바꿔 놓았다가
            // 메시 검사에서 "꼭대기면이아래향함 89"로 잡혔다 — 위에서 내려다보면
            // 뚜껑 속이 들여다보이는 상태였다. BuildRotorDisc와 같은 규약을 쓴다:
            // 각이 커지는 쪽으로 감으면 +Y, 반대로 감으면 -Y다.
            for (int i = 0; i < segments; i++)
            {
                int at = verts.Count;
                verts.Add(top); verts.Add(At(2, i + 1)); verts.Add(At(2, i));
                tris.Add(at); tris.Add(at + 1); tris.Add(at + 2);

                at = verts.Count;
                verts.Add(bottom); verts.Add(At(0, i)); verts.Add(At(0, i + 1));
                tris.Add(at); tris.Add(at + 1); tris.Add(at + 2);
            }

            return Finish(verts, tris, "CrewHelmet");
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
        /// 고정익 동체 — 위에서 보면 날개가 좌우로 뻗은 십자다.
        ///
        /// 헬기와 갈리는 축이 여기 있다. 헬기는 위에서 <b>원반</b>이 몸통을
        /// 덮지만 고정익은 <b>가로 막대</b>가 진행 방향과 직각으로 지난다.
        /// 확대도와 무관하게 갈리는 것은 이 하나뿐이다 — 크기나 엔진 수는
        /// 일반 줌에서 못 센다.
        ///
        /// 진행 방향은 세 가지가 같이 만든다.
        ///   · 기수가 좁고 앞으로 튀어나온다
        ///   · 주익이 동체 한가운데보다 <b>앞</b>에 있다
        ///   · 꼬리 날개가 뒤에 있고 주익보다 훨씬 짧다
        /// 넓은 쪽이 앞, 좁은 쪽이 뒤 — 위에서 화살표로 읽힌다.
        ///
        /// 수직 꼬리날개는 만들지 않는다. 꼬리 로터를 뺀 것과 같은 이유다 —
        /// 기울기 75도에서 세로로 선 판은 선 하나로 보여 화면에 나타나는 것이 없다.
        ///
        /// +Z가 기수다.
        /// </summary>
        /// <param name="length">동체 전체 길이(m). 기수 끝에서 꼬리까지.</param>
        /// <param name="width">동체 폭(m).</param>
        /// <param name="height">동체 높이(m).</param>
        /// <param name="wingSpan">주익 전폭(m).</param>
        /// <param name="wingChord">주익 앞뒤 길이(m).</param>
        /// <param name="wingAtZ">주익 중심의 z(m). 양수면 동체 중앙보다 앞이다.</param>
        /// <param name="tailSpan">꼬리 수평날개 전폭(m).</param>
        /// <param name="tailChord">꼬리 수평날개 앞뒤 길이(m).</param>
        /// <param name="nacelles">엔진 나셀 중심들(로컬 m). 기수 단발이면 비운다.</param>
        /// <param name="nacelleLength">나셀 길이(m).</param>
        /// <param name="nacelleWidth">나셀 폭(m).</param>
        public static Mesh BuildFixedWingBody(float length, float width, float height,
                                              float wingSpan, float wingChord, float wingAtZ,
                                              float tailSpan, float tailChord,
                                              Vector3[] nacelles,
                                              float nacelleLength, float nacelleWidth)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            // 동체. z는 -0.50L ~ +0.36L을 차지하고 나머지를 기수가 채운다.
            AddBox(verts, tris,
                   new Vector3(0f, 0f, -length * 0.07f),
                   new Vector3(width * 0.5f, height * 0.5f, length * 0.43f));

            // 기수. 동체보다 좁고 낮은 상자가 앞으로 튀어나온다.
            AddBox(verts, tris,
                   new Vector3(0f, -height * 0.06f, length * 0.40f),
                   new Vector3(width * 0.32f, height * 0.34f, length * 0.10f));

            // 주익. 얇고 넓다 — 위에서 이것이 실루엣을 정한다.
            AddBox(verts, tris,
                   new Vector3(0f, -height * 0.10f, wingAtZ),
                   new Vector3(wingSpan * 0.5f, height * 0.08f, wingChord * 0.5f));

            // 꼬리 수평날개. 주익보다 짧아서 앞뒤가 읽힌다.
            AddBox(verts, tris,
                   new Vector3(0f, height * 0.06f, -length * 0.44f),
                   new Vector3(tailSpan * 0.5f, height * 0.05f, tailChord * 0.5f));

            // 엔진 나셀. 위에서 세는 것은 이것이지 프로펠러 원반이 아니다 —
            // 원반은 수직이라 기수 방향에 따라 선 하나로 사라진다.
            if (nacelles != null)
            {
                foreach (Vector3 hub in nacelles)
                {
                    AddBox(verts, tris, hub,
                           new Vector3(nacelleWidth * 0.5f, nacelleWidth * 0.45f,
                                       nacelleLength * 0.5f));
                }
            }

            return Finish(verts, tris, "FixedWingBody");
        }

        /// <summary>
        /// 멈춰 있는 프로펠러 날개. 로터와 같은 것을 <b>세워서</b> 만든다 —
        /// 프로펠러는 회전축이 기수 방향(+Z)이라 원반이 XY 평면에 선다.
        /// </summary>
        /// <param name="hubs">프로펠러 축 위치들. 4발이면 넷을 넘긴다.</param>
        public static Mesh BuildPropBlades(int blades, float radius, float chord,
                                           Vector3[] hubs)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            blades = Mathf.Max(1, blades);

            foreach (Vector3 hub in hubs)
            for (int i = 0; i < blades; i++)
            {
                float angle = i / (float)blades * Mathf.PI * 2f;
                float sin = Mathf.Sin(angle), cos = Mathf.Cos(angle);

                // 날개 하나를 +Y로 만든 뒤 Z축 둘레로 돌려 넣는다.
                var centre = new Vector3(0f, radius * 0.5f, 0f);
                var half = new Vector3(chord * 0.5f, radius * 0.5f, chord * 0.08f);

                int start = verts.Count;
                AddBox(verts, tris, centre, half);

                for (int v = start; v < verts.Count; v++)
                {
                    Vector3 p = verts[v];
                    verts[v] = new Vector3(p.x * cos - p.y * sin,
                                           p.x * sin + p.y * cos, p.z) + hub;
                }
            }

            // 프로펠러 허브. 날개가 한 점에서 뻗어 나오게 가운데를 채운다.
            foreach (Vector3 hub in hubs)
                AddBox(verts, tris, hub,
                       new Vector3(chord * 0.6f, chord * 0.6f, chord * 0.35f));

            return Finish(verts, tris, "PropBlades");
        }

        /// <summary>
        /// 도는 프로펠러를 대신할 원반. <see cref="BuildRotorDisc"/>를 세운 것이다.
        ///
        /// 실제로 돌리지 않는 이유도 같다(웨건휠 현상). 다만 헬기 원반과 달리
        /// 이것은 <b>수직</b>이라 기울기 75도에서 거의 모로 선다 — 기수가
        /// 남북이면 지름의 26%만 보이고 동서면 선 하나가 된다. 엔진 수를 세는
        /// 단서는 나셀이 맡고 이 원반은 최대 확대에서만 보태는 정도다.
        /// </summary>
        /// <param name="hubs">원반 중심들.</param>
        public static Mesh BuildPropDisc(int segments, float radius, Vector3[] hubs)
        {
            segments = Mathf.Max(6, segments);

            var verts = new List<Vector3>();
            var tris = new List<int>();

            foreach (Vector3 hub in hubs)
            for (int i = 0; i < segments; i++)
            {
                float a0 = i / (float)segments * Mathf.PI * 2f;
                float a1 = (i + 1) / (float)segments * Mathf.PI * 2f;

                var p0 = hub + new Vector3(Mathf.Cos(a0) * radius, Mathf.Sin(a0) * radius, 0f);
                var p1 = hub + new Vector3(Mathf.Cos(a1) * radius, Mathf.Sin(a1) * radius, 0f);

                // 법선이 +Z가 되도록 감는다. 각이 커지는 쪽이 +Z에서 봤을 때
                // 반시계라 (허브, p0, p1) 순서가 곧 +Z다.
                int at = verts.Count;
                verts.Add(hub); verts.Add(p0); verts.Add(p1);
                tris.Add(at); tris.Add(at + 1); tris.Add(at + 2);
            }

            return Finish(verts, tris, "PropDisc");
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

        /// <summary>
        /// 임시 상자 — 폭 × 높이 × 길이, 바닥이 y=0이고 앞이 +Z다(애셋 메시와 같은 규약).
        /// 스쿠퍼 메시 애셋이 씬에 안 꽂혔을 때 <see cref="UnitModels"/>가 경고와 함께 대신 쓴다.
        /// 서브메시가 하나뿐이라 슬롯 재질 중 첫째(Body 색)로만 칠해진다.
        /// </summary>
        public static Mesh BuildPlaceholderBox(float width, float height, float length)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            AddBox(verts, tris,
                   new Vector3(0f, height * 0.5f, 0f),
                   new Vector3(width * 0.5f, height * 0.5f, length * 0.5f));

            return Finish(verts, tris, "PlaceholderBox");
        }
    }
}
