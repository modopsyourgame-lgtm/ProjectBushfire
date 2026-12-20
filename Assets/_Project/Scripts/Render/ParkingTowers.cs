using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 주차 타워(생성기 v7 · 2026-12-19 · 사람 지시) 모양의 공통 계산 — 돌출 건물 메시(<see cref="ExtrudedBuildings"/>)와 주차장 그리기(<see cref="ParkingLots"/> — 옥상 주차칸 · 차)가 같이 쓴다.
    ///   · OSM 외곽선 그대로 · 층 <c>parkingTowerFloors</c> × <c>parkingTowerFloorMeters</c>(4 × 3m). 층마다 아래부터 난간 0.9m + 트인 틈 1.8m + 위층 바닥판(층 높이 − 난간 − 틈 = 0.3m · 가장자리 밝은 띠).
    ///   · 옥상 = 평지 주차장 규칙(<see cref="ParkingLayout.Build"/> — 가장자리 1.5m · 칸 2.5×5m · 통로 7m · 세운 차 <c>osmParkedCarFraction</c>) + 난간.
    ///   · 계단 · 승강기 코어 4×4m — 차 입구에서 가장 먼 바닥 사각형 모서리 · 옥상 위로 3m.
    ///   · 1층 차 입구(차도 쪽 · 폭 = 진입로 폭 · 높이 2.4m) — 자리는 생성기가 정한 <see cref="CityLayout.TowerRamps"/>.
    /// 2026-12-19 3차(사람 확인 「무엇인지 알아볼 수 없다 — 회색 판 더미 위에 차가 얹힌 것으로 보인다」) — <see cref="BuildShell"/>이 모양을 다시 만든다:
    ///   ① 층마다 바깥 한 줄 깊이(<c>parkingTowerDeckDepthMeters</c> 6m)의 실제 바닥판(그늘진 어두운 색) + 그 뒤 어두운 안벽, 그 위에 낮은 폴리 차(상자 둘 · 대당 삼각형 20)를 벽과 직각으로 세운다.
    ///     난간은 얇게(<c>parkingTowerParapetThicknessMeters</c> 0.2m) — 내려다보는 화면에서 틈으로 보이는 것은 난간 위 턱과 그 뒤 바닥뿐이라 턱이 넓으면 틈이 안 읽힌다
    ///   ② 한 면에 층과 층을 잇는 비스듬한 경사로 판(벽 밖으로 0.25m) ③ 파란 P 간판 둘(차 입구 벽 위쪽 3×3m · 코어 상자) ④ 밝은 콘크리트 + 더 밝은 바닥판 띠 ⑤ 옥상 가로등.
    /// 결정론 — 세운 차는 시드 · 건물 번호 · 칸 번호를 섞은 해시(산불 난수와 다른 흐름 · 공유 난수 없음).
    /// 2026-12-20 검토 반영(Unity 밖 하니스로 모양 33개 — 합성 6 · OSM 다층 주차장 10 · 도심 평지 주차장 근사 17 — 를 돌려 확인):
    ///   · 1층 안쪽 바닥판 · 1층 차를 땅 위로 띄운다(<see cref="GroundDeckLiftMeters"/> — 평평한 OSM 도시에서 지형과 같은 평면이라 깜빡였다).
    ///   · 안쪽 바닥판 깊이는 벽을 따라 구간마다 — 맞은편 벽 앞에서 자른다(<see cref="DeckSampleMeters"/> · 좁은 날개 · 좁은 돌출 · 오목 모퉁이 너머에서 외곽선 밖으로 나가던 것).
    ///   · 1m 미만 토막은 모퉁이를 나눌 때 건너뛴다(<see cref="StubMeters"/>) · 층 안 차는 어두운 안벽 · 끝 막이에 안 걸치게.
    ///   · 경사로는 바깥이 트인 벽 먼저(<see cref="RampBlockedShare"/> — 이웃 건물과 맞닿은 벽을 고르던 것) · 판마다 돌출을 조금 달리(<see cref="RampStaggerMeters"/> — 꺾이는 끝의 같은 평면 겹침).
    ///   · 코어 상자는 네 모서리가 다 외곽선 안일 때만 모서리에(<c>CoreRect</c> — 가운데만 보면 비스듬한 외곽선에서 벽 밖으로 걸쳤다).
    /// </summary>
    public static class ParkingTowers
    {
        /// <summary>코어를 바닥 사각형 가장자리에서 안쪽으로 띄우는 거리(m · 난간 안쪽).</summary>
        public const float CoreInsetMeters = .5f;

        // ── 메시 치수(코드 상수 · 임시 2026-12-19 3차) ─────────────────────────
        /// <summary>층 안 차 — 길이 · 폭 · 높이(m). 몸통 상자(땅에서 0.2~0.8m) + 지붕 상자(0.8~1.4m · 옆면은 유리 색). 높이가 난간(0.9)보다 커야 틈으로 보인다.</summary>
        public const float CarLengthMeters = 4.4f, CarWidthMeters = 1.8f, CarHeightMeters = 1.4f;
        private const float CarBodyBottom = .2f, CarBodyTop = .8f, CabinHalfLength = 1.15f, CabinHalfWidth = .78f, CabinBack = .25f;
        /// <summary>
        /// 바깥벽 바깥 면에서 차 앞(또는 뒤) 끝까지(m · 사람 지시 0.5~1) · 칸 간격(m · 평지 주차칸 폭과 같다).
        /// 0.6인 이유 — 위에서 내려다보는 화면이라 틈으로는 벽 가까운 곳만 보인다(위층 바닥판이 가린다 · 기울기 40°에서 차 몸통 높이로 벽 안 2.3m까지, 60°에서 1.1m까지).
        /// 범위 안에서 벽 쪽으로 붙일수록 보이는 줌이 넓다. 0.5까지 붙이면 난간 안쪽 면(두께 0.2)과 0.3m뿐이라 한 걸음 남겼다.
        /// </summary>
        public const float CarNearMeters = .6f, StallPitchMeters = ParkingLot.StallWidth;
        /// <summary>타워 하나의 층 안 차 상한(삼각형 예산 — 넘으면 비율을 고르게 낮춘다) · 타워 하나에 더하는 삼각형 상한(검사 기준).</summary>
        public const int MaxDeckCars = 600, ExtraTriangleLimit = 15000;
        /// <summary>경사로 — 층고를 오르는 데 이 배수보다 짧은 벽은 「너무 짧다」(기울기 1:4 · 사람 지시) · 벽 끝에서 띄우는 거리(m).</summary>
        public const float RampMinRunPerRise = 4f, RampEndMarginMeters = 1f;
        /// <summary>P 간판 — 파란 판이 벽에서 뜨는 거리 · 흰 글자가 판에서 더 뜨는 거리(m · 겹쳐 깜빡이지 않게) · 판 위 끝과 난간 위 끝 사이(m).</summary>
        public const float SignDepthMeters = .08f, SignGlyphLiftMeters = .03f, SignTopGapMeters = .15f;
        /// <summary>가로등 — 난간 안쪽으로 들이는 거리(옥상 주차칸은 가장자리에서 1.5m 넘게 안쪽이라 안 겹친다) · 벽 모퉁이에서 띄우는 거리 · 기둥 반폭 · 등 길이 · 폭 · 두께(m).</summary>
        public const float LampInsetMeters = .8f, LampCornerClearMeters = 1.5f, LampPoleHalf = .08f, LampHeadLength = 1.2f, LampHeadWidth = .3f, LampHeadThick = .12f;
        /// <summary>꺾임 각 상한(라디안 · 150°) — 아주 뾰족한 모퉁이에서 안쪽 바닥판 모서리가 끝없이 길어지지 않게.</summary>
        private const float MaxTurn = 2.618f;
        /// <summary>
        /// 1층 안쪽 바닥판 · 1층 차를 땅 위로 띄우는 높이(m · 2026-12-20 검토 1). OSM 도시는 한 높이로 평평해서(FlattenArea) 1층 바닥판이 지형과 정확히 같은 평면이 된다 — 틈 · 차 입구로 보이는 자리가 깜빡인다.
        /// 진입로 판(<see cref="ParkingLots.RampLift"/> 0.17) · 보도 포장(0.16) · 연석(0.18)보다 조금 위 — 입구에서 진입로 판과 3cm 단만 남는다.
        /// </summary>
        public const float GroundDeckLiftMeters = ParkingLots.RampLift + .03f;
        /// <summary>층 f(0 = 1층)의 안쪽 바닥판이 그 층 바닥 높이보다 얼마나 위인가(m) — 1층만 띄운다.</summary>
        public static float DeckLift(int floor) => floor == 0 ? GroundDeckLiftMeters : 0f;
        /// <summary>
        /// 토막(2026-12-20 검토 5) — 이보다 짧은 벽(m)은 모퉁이를 나눌 때 건너뛰고 앞뒤 긴 벽이 직접 나눈다(두 긴 벽의 연장선이 만나는 점이 모퉁이 · 그 점이 벽 끝에서 <see cref="StubReachMeters"/> 안일 때만).
        /// 칸 경계 자르기가 긴 벽 끝에 0.3m 토막을 남기는데, 토막 기준 각으로 모퉁이를 나누면 한쪽 벽만 비스듬히 잘리고 다른 벽은 곧게 들어가 바닥판이 겹치고 끝 막이 · 안벽이 차 줄을 가로지른다.
        /// </summary>
        public const float StubMeters = 1f, StubReachMeters = 3f;
        /// <summary>토막 건너뛰기 조건 — 두 긴 벽 방향의 사인이 이보다 커야(나란한 두 벽 사이의 단은 그대로) · 모퉁이 점이 벽 끝에서 「두 벽이 같이 닿는 깊이 × 이 값」 안이어야 한다.</summary>
        private const float StubMinSin = .05f, StubMaxShift = .25f;
        /// <summary>
        /// 안쪽 바닥판 깊이(2026-12-20 검토 3) — 벽을 따라 이 간격(m)마다 안쪽으로 선을 쏘아 맞은편 벽까지 거리를 재고, 깊이를 「그 거리 − 난간 두께 − <see cref="DeckClearMeters"/>」로 자른다(눈금 <see cref="DeckDepthStepMeters"/>로 내림).
        /// 안 자르면 좁은 날개 · 좁은 돌출(폭이 바닥판 깊이 6m 아래)에서 바닥판 · 천장 · 안벽이 맞은편 벽을 뚫고 외곽선 밖으로 나간다.
        /// </summary>
        public const float DeckSampleMeters = 1f, DeckDepthStepMeters = .25f, DeckClearMeters = .05f;
        /// <summary>경사로 판 — 홀수 판을 벽에서 이만큼(m) 더 내민다(2026-12-20 검토 4). 층마다 방향을 바꾸는 판이 전부 같은 평면이면 꺾이는 끝에서 아래 판의 난간 면과 위 판의 바닥 띠가 겹쳐 깜빡인다.</summary>
        public const float RampStaggerMeters = .03f;
        /// <summary>
        /// 경사로 벽 바깥이 트였나(2026-12-20 검토 2) — 판이 붙는 구간을 따라 <see cref="RampClearStepMeters"/>마다 벽 밖 이 두 거리(m)의 점을 본다. 막힌 점이 <see cref="RampBlockedShare"/> 이상이면 「막힌 벽」(뒤 순위).
        /// 이웃 건물과 맞닿은 벽에 0.25m 돌출 판을 붙이면 이웃 벽 안이거나 좁은 골목이라 바깥에서 안 보인다.
        /// </summary>
        public const float RampClearNearMeters = 1f, RampClearFarMeters = 2f, RampClearStepMeters = 2f, RampBlockedShare = .5f;

        /// <summary>
        /// 흰 P 글자 — 0.6m 판 기준 막대 넷(가로 x0 · x1 · 세로 y0 · y1 · 판 가운데가 원점 · +x = 보는 사람의 오른쪽). 크기는 판 한 변 ÷ <see cref="SignGlyphPlateMeters"/>로 늘린다.
        /// 진입로 표지판(<see cref="ParkingLots"/>의 AddBarrier)의 막대 넷과 같은 값이다 — 그쪽은 같은 때(3차) 다른 작업이 양면 표지판으로 다시 쓰고 있어 건드리지 않았다.
        /// 두 작업이 합쳐진 뒤 그쪽 막대 넷을 이 표로 바꾸면 아는 곳이 하나가 된다(지금은 둘 — 글자를 고칠 때 둘 다 볼 것).
        /// </summary>
        public static readonly (float X0, float X1, float Y0, float Y1)[] SignGlyph =
        {
            (-.15f, -.07f, -.22f, .22f),   // 세로 줄
            (-.07f, .12f, .14f, .22f),     // 위 가로
            (-.07f, .12f, -.02f, .06f),    // 가운데 가로
            (.12f, .20f, -.02f, .22f),     // 오른쪽 세로(고리)
        };
        public const float SignGlyphPlateMeters = .6f;

        /// <summary>차 입구가 없는 타워에서 「입구」 대신 쓰는 점(코어는 여기서 가장 먼 모서리) — 외곽선 첫 점 · 외곽선이 건물 칸과 안 겹쳐 없으면 첫 조각의 첫 점.</summary>
        public static Vector2 FallbackOpening(IReadOnlyList<(Vector2[] Piece, RectInt Rect)> pieces, Vector2[] ring) => ring != null && ring.Length > 0 ? ring[0] : pieces[0].Piece[0];

        /// <summary>타워 바닥 조각들(격자 · 반시계)과 테두리.</summary>
        public static List<(Vector2[] Piece, RectInt Rect)> PiecesOf(BuildingPlan plan, out Vector2[] ring) => ExtrudeGeometry.Pieces(plan, plan.AllParts(), out ring);

        /// <summary>옥상 높이(지형 m) — 바닥 꼭짓점 중 가장 높은 땅 + 층 수 × 층 높이(돌출 건물과 같은 식).</summary>
        public static float RoofY(List<(Vector2[] Piece, RectInt Rect)> pieces, SimConfig config, Func<float, float, float> surfaceAt)
        {
            float highest = float.MinValue;
            foreach (var (piece, _) in pieces)
                foreach (Vector2 v in piece) highest = Mathf.Max(highest, surfaceAt(v.x, v.y));
            return highest + config.ParkingTowerFloors * config.ParkingTowerFloorMeters;
        }

        /// <summary>
        /// 코어 사각형(격자 좌표 min · max) — 차 입구에서 가장 먼 바닥 사각형 모서리에서 안쪽으로.
        /// 2026-12-19 3차 — 모서리 넷이 다 외곽선 밖이면(비스듬한 외곽선) 조각 안을 1m 간격으로 훑어 입구에서 가장 먼 자리를 쓴다(코어에 P 간판이 붙는다 — 코어 없는 타워가 없게).
        /// </summary>
        public static (Vector2 Min, Vector2 Max) CoreRect(List<(Vector2[] Piece, RectInt Rect)> pieces, Vector2 opening, SimConfig config) =>
            CoreRect(pieces, opening, config.CellSizeMeters, config.ParkingTowerCoreMeters);

        public static (Vector2 Min, Vector2 Max) CoreRect(IReadOnlyList<(Vector2[] Piece, RectInt Rect)> pieces, Vector2 opening, float cell, float coreMeters)
        {
            float size = coreMeters / cell, inset = CoreInsetMeters / cell;
            float best = -1f;
            (Vector2, Vector2) result = default;
            foreach (var (piece, _) in pieces)
            {
                Vector2 lo = piece[0], hi = piece[0];
                foreach (Vector2 v in piece) { lo = Vector2.Min(lo, v); hi = Vector2.Max(hi, v); }
                if (hi.x - lo.x < size + inset * 2f || hi.y - lo.y < size + inset * 2f) continue;
                foreach (Vector2 corner in new[] { lo, new Vector2(hi.x, lo.y), hi, new Vector2(lo.x, hi.y) })
                {
                    float d = (corner - opening).sqrMagnitude;
                    if (d <= best) continue;
                    Vector2 inward = new(corner.x == lo.x ? 1f : -1f, corner.y == lo.y ? 1f : -1f);
                    Vector2 a = corner + inward * inset, b = corner + inward * (inset + size);
                    // 모서리 사각형이 조각 안(L자 조각이면 안 맞을 수 있다) — 가운데뿐 아니라 네 모서리도 본다(2026-12-20 검토: 가운데만 보면 비스듬한 외곽선에서 코어 상자가 벽 밖으로 0.5~2.2m 걸친다 · 코어에 P 간판이 붙어 눈에 띈다)
                    if (!ExtrudeGeometry.Inside(piece, (a + b) * .5f) || !ExtrudeGeometry.Inside(piece, a) || !ExtrudeGeometry.Inside(piece, b)
                        || !ExtrudeGeometry.Inside(piece, new Vector2(a.x, b.y)) || !ExtrudeGeometry.Inside(piece, new Vector2(b.x, a.y))) continue;
                    best = d;
                    result = (Vector2.Min(a, b), Vector2.Max(a, b));
                }
            }
            if (best >= 0f) return result;
            // 모서리에 못 놓았다 — 조각 안을 1m마다 훑는다(사각형 네 모서리 + 가운데가 조각 안에서 inset만큼 들어와 있어야 한다 · 차례가 정해져 있어 결정론).
            float step = 1f / cell;
            foreach (var (piece, _) in pieces)
            {
                Vector2 lo = piece[0], hi = piece[0];
                foreach (Vector2 v in piece) { lo = Vector2.Min(lo, v); hi = Vector2.Max(hi, v); }
                for (float y = lo.y; y + size + inset * 2f <= hi.y + 1e-5f; y += step)
                    for (float x = lo.x; x + size + inset * 2f <= hi.x + 1e-5f; x += step)
                    {
                        Vector2 o = new(x, y), a = o + Vector2.one * inset, b = a + Vector2.one * size, far = o + Vector2.one * (size + inset * 2f);
                        float d = ((a + b) * .5f - opening).sqrMagnitude;
                        if (d <= best) continue;
                        if (!ExtrudeGeometry.Inside(piece, (a + b) * .5f) || !ExtrudeGeometry.Inside(piece, o) || !ExtrudeGeometry.Inside(piece, far)
                            || !ExtrudeGeometry.Inside(piece, new Vector2(o.x, far.y)) || !ExtrudeGeometry.Inside(piece, new Vector2(far.x, o.y))) continue;
                        best = d;
                        result = (a, b);
                    }
            }
            return result;
        }

        /// <summary>옥상 주차장(평지 주차장 규칙 · 코어 자리 칸은 뺀다). 칸이 하나도 안 들어가면 null.</summary>
        public static ParkingLot RoofLot(int id, BuildingPlan plan, Vector2[] ring, (Vector2 Min, Vector2 Max) core, SimConfig config)
        {
            if (ring == null || ring.Length < 3) return null;
            bool Allowed(int x, int y)
            {
                foreach (RectInt r in plan.AllParts()) if (r.Contains(new Vector2Int(x, y))) return true;
                return false;
            }
            ParkingLot lot = ParkingLayout.Build(-1 - id, ring, config.CellSizeMeters, Allowed, (x, y) => 0f, config.OsmParkedCarFraction, config.Seed ^ 0x6F1AB10C ^ 0x2A11 ^ (id * 7919));
            if (lot == null) return null;
            float cell = config.CellSizeMeters, pad = .5f / cell;
            Vector2 lo = core.Min - Vector2.one * pad, hi = core.Max + Vector2.one * pad;
            lot.Stalls.RemoveAll(s =>
            {
                Vector2 side = new(-s.Front.y, s.Front.x);
                float hw = ParkingLot.StallWidth * .5f / cell, hd = ParkingLot.StallDepth * .5f / cell;
                Vector2 c0 = s.Center, ext = new(Mathf.Abs(side.x) * hw + Mathf.Abs(s.Front.x) * hd, Mathf.Abs(side.y) * hw + Mathf.Abs(s.Front.y) * hd);
                return c0.x + ext.x > lo.x && c0.x - ext.x < hi.x && c0.y + ext.y > lo.y && c0.y - ext.y < hi.y;
            });
            return lot.Stalls.Count > 0 ? lot : null;
        }

        // ── 타워 메시(2026-12-19 3차) ───────────────────────────────────────

        /// <summary>타워 모양의 숫자 · 색 묶음 — <see cref="LookOf"/>가 설정 · 팔레트에서 채운다(메시 만들기가 애셋 없이도 돌게 값으로 넘긴다).</summary>
        public struct TowerLook
        {
            public float Cell, FloorMeters, GapMeters, ParapetMeters, ParapetThickness, FrameThickness, RoofParapetThickness, DeckDepth, OpeningHalf, OpeningHeight, CoreRise;
            public float SignMeters, CarFraction, LampHeight, RampOutset, RampRunPerRise;
            public int Floors, LampCount, Seed;
            public Color Concrete, SlabEdge, Dark, InnerDeck, Core, SignBlue, SignWhite, CarGlass, Post;
            public Color[] CarColors;
        }

        public static TowerLook LookOf(SimConfig config, FirePalette palette) => new()
        {
            Cell = config.CellSizeMeters,
            Floors = config.ParkingTowerFloors,
            FloorMeters = config.ParkingTowerFloorMeters,
            GapMeters = config.ParkingTowerGapMeters,
            ParapetMeters = config.ParkingTowerParapetMeters,
            ParapetThickness = config.ParkingTowerParapetThicknessMeters,
            FrameThickness = config.ParkingTowerGapInsetMeters,
            RoofParapetThickness = config.ExtrudeParapetThicknessMeters,
            DeckDepth = config.ParkingTowerDeckDepthMeters,
            OpeningHalf = config.ParkingRampWidthMeters * .5f,
            OpeningHeight = config.ParkingTowerOpeningHeightMeters,
            CoreRise = config.ParkingTowerCoreRiseMeters,
            SignMeters = config.ParkingTowerSignMeters,
            CarFraction = config.ParkingTowerCarFraction,
            LampCount = config.ParkingTowerLampCount,
            LampHeight = config.ParkingTowerLampHeightMeters,
            RampOutset = config.ParkingTowerRampOutsetMeters,
            RampRunPerRise = config.ParkingTowerRampRunPerRise,
            Seed = config.Seed,
            Concrete = palette.ParkingTowerConcrete,
            SlabEdge = palette.ParkingTowerSlabEdge,
            Dark = palette.ParkingTowerGap,
            InnerDeck = palette.ParkingTowerInnerDeck,
            Core = palette.ParkingTowerCore,
            SignBlue = palette.ParkingSignBlue,
            SignWhite = palette.ParkingSignWhite,
            CarGlass = palette.ExtrudeDoorGlass,       // 어두운 유리 — 돌출 건물 유리문과 같은 색(새 색을 안 만든다)
            Post = palette.ParkingBarrierPost,         // 가로등 기둥 — 차단봉 · 표지판 기둥과 같은 회색
            CarColors = palette.ParkingTowerCarColors,
        };

        /// <summary>층 안에 세운 차 하나(검사용) — 가운데 · 차 앞 방향(격자 · 단위) · 층(0 = 1층) · 선 바닥 높이 · 차 위 끝 높이(지형 m).</summary>
        public readonly struct DeckCar
        {
            public readonly Vector2 Center, Nose;
            public readonly int Floor;
            public readonly float DeckY, TopY;
            public DeckCar(Vector2 center, Vector2 nose, int floor, float deckY, float topY) { Center = center; Nose = nose; Floor = floor; DeckY = deckY; TopY = topY; }
        }

        /// <summary>타워 하나의 메시가 무엇을 담았나(검사 · 로그용 · <see cref="ExtrudedBuildings.TowerStatsOf"/>).</summary>
        public sealed class TowerStats
        {
            public int Floors;
            /// <summary>층 안 주차칸(차를 세울 수 있는 자리) · 세운 차.</summary>
            public int DeckStalls, DeckCars;
            /// <summary>경사로 판 수(층 사이 + 맨 위층 → 옥상) · 그 벽의 길이 · 판 하나의 가로 길이(m) · 기울기가 1:4보다 가파른가(벽이 짧아서).</summary>
            public int RampPanels;
            public float RampWallMeters, RampRunMeters;
            public bool RampSteep;
            /// <summary>
            /// 경사로 벽 바깥(판이 붙는 구간 · 벽 밖 1 · 2m)에서 다른 건물 · 이 타워의 다른 날개에 막힌 점의 몫(0~1) · 경사로를 붙일 수 있는 벽 중 안 막힌 벽 수(차 입구 벽 제외).
            /// 몫이 <see cref="RampBlockedShare"/> 이상인데 안 막힌 벽이 있으면 고르는 규칙이 틀린 것이고, 안 막힌 벽이 0이면 사방이 막힌 타워다.
            /// </summary>
            public float RampOutsideBlocked;
            public int RampClearWalls;
            /// <summary>안쪽 바닥판 꼭짓점 중 외곽선 밖으로 0.3m 넘게 나간 것(한 층 · 목표 0).</summary>
            public int DeckOutside;
            /// <summary>어두운 안벽 · 끝 막이의 바닥 선분(격자 · 층마다 같다) — 층 안 차는 이 선분에 안 걸치게 세운다(검사가 다시 댄다).</summary>
            public readonly List<(Vector2 A, Vector2 B)> DarkFaces = new();
            /// <summary>P 간판 — 차 입구 벽 · 코어 상자.</summary>
            public int WallSigns, CoreSigns;
            public int Lamps;
            /// <summary>1층 차 입구를 벽에 뚫었나(생성기가 정한 자리가 그리는 벽 위에 있나).</summary>
            public bool OpeningDrawn;
            /// <summary>삼각형 — 타워 전체 · 그중 3차에 더한 것(안쪽 바닥판 · 안벽 · 차 · 경사로 · 간판 · 가로등).</summary>
            public int Triangles, ExtraTriangles;
            public readonly List<DeckCar> Cars = new();
            /// <summary>가로등 자리(격자).</summary>
            public readonly List<Vector2> LampAt = new();
        }

        /// <summary>네모 하나를 받는 쪽(a b c d · 법선 쪽이 앞) — 돌출 건물 메시가 꼭짓점 자료(UV · 부위 알파)를 붙인다.</summary>
        public delegate void QuadSink(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Color color);

        private struct Wall
        {
            public Vector3 A, B, T, N;      // 지형 좌표(y = 0) · 벽 방향 · 바깥 법선
            public float Len, Foot;
            public int Prev, Next;
            public int PrevE, NextE;        // 모퉁이를 나누는 이웃 — 보통 Prev · Next, 사이에 토막(1m 미만)이 끼면 그 너머의 긴 벽
            public Vector3 CornerA, CornerB; // 모퉁이 점 — 보통 A · B, 토막을 건너뛰면 두 긴 벽의 연장선이 만나는 점
            public bool ViaStubA, ViaStubB;
            public float TanA, TanB;        // 양 끝 경계선의 기울기(깊이 1m마다 벽 방향으로 들어오는 거리 · 볼록 + · 보통 꺾임 각의 반의 탄젠트)
            public float Depth;             // 안쪽 바닥판 깊이(짧은 벽은 줄어든다 · 맞은편 벽이 가까운 구간은 Sections에서 더 줄어든다)
            public float ExtA, ExtB;        // 양 끝 경계선을 따라 바닥판이 닿는 깊이(이웃보다 깊으면 그 차이만큼 끝 막이를 세운다)
            public bool Skip;
            public bool Stub;               // 앞뒤 긴 벽이 모퉁이를 직접 나누는 토막 — 난간은 그대로 세우고 바닥판은 모퉁이 점까지 세모로 메운다
            public int StubPrev, StubNext;
            public List<(float U0, float U1, float D)> Sections;   // 벽을 따라 구간마다 바닥판 깊이
        }

        /// <summary>볼록 다각형(u · s 평면)을 반평면 ku·u + ks·s + c ≥ 0 으로 자른다.</summary>
        private static void ClipHalf(List<Vector2> poly, List<Vector2> into, float ku, float ks, float c)
        {
            into.Clear();
            for (int k = 0; k < poly.Count; k++)
            {
                Vector2 p = poly[k], q = poly[(k + 1) % poly.Count];
                float fp = ku * p.x + ks * p.y + c, fq = ku * q.x + ks * q.y + c;
                if (fp >= 0f) into.Add(p);
                if ((fp >= 0f) != (fq >= 0f)) into.Add(p + (q - p) * (fp / (fp - fq)));
            }
        }

        /// <summary>
        /// 끝 경계선(u = from + slope × s · s = 깊이)을 따라 바닥판이 닿는 깊이 — 그 선이 지나는 구간의 깊이가 처음 모자라는 곳, 또는 구간이 끝나는 곳까지.
        /// atA = A 끝의 선(곧은 끝이면 from 바로 뒤 구간) · 아니면 B 끝의 선(from 바로 앞 구간). 볼록 모퉁이는 벽 안쪽으로, 오목 모퉁이는 벽 끝 너머로 간다.
        /// </summary>
        private static float ExtentOf(List<(float U0, float U1, float D)> sections, float from, float slope, bool atA)
        {
            int count = sections.Count;
            if (Mathf.Abs(slope) <= 1e-4f)
            {
                if (atA) { for (int k = 0; k < count; k++) if (sections[k].U1 > from + 1e-4f) return sections[k].D; }
                else for (int k = count - 1; k >= 0; k--) if (sections[k].U0 < from - 1e-4f) return sections[k].D;
                return 0f;
            }
            float reached = 0f;
            if (slope > 0f)
            {
                for (int k = 0; k < count; k++)
                {
                    var (u0, u1, d) = sections[k];
                    if (u1 <= from + 1e-4f) continue;
                    float sIn = Mathf.Max(0f, (u0 - from) / slope);
                    reached = (u1 - from) / slope;
                    if (d <= sIn) return sIn;
                    if (d <= reached) return d;
                }
                return reached;
            }
            for (int k = count - 1; k >= 0; k--)
            {
                var (u0, u1, d) = sections[k];
                if (u0 >= from - 1e-4f) continue;
                float sIn = Mathf.Max(0f, (u1 - from) / slope);
                reached = (u0 - from) / slope;
                if (d <= sIn) return sIn;
                if (d <= reached) return d;
            }
            return reached;
        }

        /// <summary>
        /// 타워 메시의 네모들(옥상 판만 빼고 전부)을 sink로 보낸다. walls = 그리기 벽(칸 경계에서 끊긴 것 — 여기서 한 줄로 잇는다 · 생성기가 차 입구를 정한 벽과 같아진다).
        ///   · 벽마다 · 층마다: 난간(바깥 면 · 위 턱 · 안쪽 면) + 틈 + 위층 바닥판 가장자리 띠, 안쪽으로 바닥판 · 천장 · 어두운 안벽(모퉁이는 이웃 벽과 각의 이등분선으로 나눈다 — 겹침 · 빈틈 없음).
        ///   · 층 안 차: 벽을 따라 2.5m마다 한 칸 · 벽과 직각 · 바깥 한 줄. 외곽선 밖 · 코어 · 1층 들어오는 길 · 다른 벽의 차와 겹치는 칸은 뺀다. 열 칸마다 해시 차례로 <c>CarFraction</c>만큼 세운다.
        ///   · 경사로: 차 입구 벽이 아닌 벽 하나(입구 벽에 직각이고 충분히 긴 것 중 가장 긴 것 → 충분히 긴 것 중 가장 긴 것 → 가장 긴 것)에 층마다 방향을 바꿔 가며 비스듬한 판.
        ///   · P 간판: 차 입구 벽 위쪽 · 코어 상자의 차도 쪽 면. 옥상 가로등: 난간 안쪽 둘레를 고르게.
        /// facing = 차 입구가 없을 때 「도로 쪽」(계획서 정면). roofStalls = 옥상 주차칸(가로등이 비킨다 · 없으면 null).
        /// blockedOutside = 점(격자)이 다른 건물에 막혔나(경사로 벽을 고를 때 벽 바깥을 본다 · null이면 이 타워의 다른 날개만 본다).
        /// 2026-12-20 검토 반영 — 1층 바닥판 · 차를 땅 위로 띄운다(<see cref="GroundDeckLiftMeters"/>) · 바닥판 깊이를 맞은편 벽 앞에서 자른다(구간마다) · 토막(1m 미만)은 모퉁이를 나눌 때 건너뛴다 ·
        /// 차는 어두운 안벽 · 끝 막이에 안 걸치게 · 경사로는 바깥이 트인 벽 먼저 · 판마다 돌출을 조금 달리.
        /// </summary>
        public static TowerStats BuildShell(int id, IReadOnlyList<(Vector2[] Piece, RectInt Rect)> pieces, IReadOnlyList<(Vector2 A, Vector2 B)> walls, float roofY,
                                            Func<float, float, float> surfaceAt, TowerRamp? ramp, Vector2 facing, (Vector2 Min, Vector2 Max) core,
                                            IReadOnlyList<ParkingStall> roofStalls, TowerLook look, QuadSink sink, Func<Vector2, bool> blockedOutside = null)
        {
            var stats = new TowerStats { Floors = look.Floors };
            float cell = look.Cell;
            int floors = look.Floors;
            float floorM = look.FloorMeters, par = look.ParapetMeters;
            float slab = Mathf.Max(.05f, floorM - par - look.GapMeters);   // 바닥판 두께(틈 위 · 위층 바닥)
            float clear = floorM - slab;                                    // 바닥에서 천장까지
            float thick = look.ParapetThickness;                           // 층 난간 두께
            float frame = Mathf.Max(thick, look.FrameThickness);           // 1층 차 입구 틀(옆 벽 · 인방 · 기둥) 두께
            float level0 = roofY - floors * floorM;
            bool extra = false;
            void Q(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, Color col)
            {
                sink(a, b, c, d, n, col);
                stats.Triangles += 2;
                if (extra) stats.ExtraTriangles += 2;
            }
            static Vector3 At(Vector3 v, float y) => new(v.x, y, v.z);
            void Face(Vector3 a, Vector3 b, float y0, float y1, Vector3 n, Color c) => Q(At(a, y0), At(b, y0), At(b, y1), At(a, y1), n, c);
            void Flat(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float y, Vector3 n, Color col) => Q(At(a, y), At(b, y), At(c, y), At(d, y), n, col);
            // 상자(바닥 없음) — 가운데 · 축 둘(단위) · 반길이 둘 · 높이 · 옆면 색 · 윗면 색
            void Box(Vector3 c, Vector3 ax, float hl, Vector3 ay, float hw, float y0, float y1, Color side, Color top)
            {
                Vector3 p00 = c - ax * hl - ay * hw, p10 = c + ax * hl - ay * hw, p11 = c + ax * hl + ay * hw, p01 = c - ax * hl + ay * hw;
                Face(p00, p10, y0, y1, -ay, side);
                Face(p10, p11, y0, y1, ax, side);
                Face(p11, p01, y0, y1, ay, side);
                Face(p01, p00, y0, y1, -ax, side);
                Flat(p00, p10, p11, p01, y1, Vector3.up, top);
            }
            bool InOutline(Vector3 p)
            {
                var g = new Vector2(p.x / cell, p.z / cell);
                foreach (var (piece, _) in pieces) if (ExtrudeGeometry.Inside(piece, g)) return true;
                return false;
            }

            // ── 벽(한 줄로 이은 것) · 이웃 · 모퉁이 ──
            List<(Vector2 A, Vector2 B)> merged = BuildingAccess.MergeWalls(walls);
            int count = merged.Count;
            var w = new Wall[count];
            for (int i = 0; i < count; i++)
            {
                var (ga, gb) = merged[i];
                Vector3 a = new(ga.x * cell, 0f, ga.y * cell), b = new(gb.x * cell, 0f, gb.y * cell), dir = b - a;
                float len = dir.magnitude;
                w[i].Prev = w[i].Next = w[i].PrevE = w[i].NextE = w[i].StubPrev = w[i].StubNext = -1;
                w[i].CornerA = a; w[i].CornerB = b;
                if (len < 1e-3f) { w[i].Skip = true; continue; }
                w[i].A = a; w[i].B = b; w[i].Len = len;
                w[i].T = dir / len;
                w[i].N = new Vector3(dir.z, 0f, -dir.x) / len;   // 반시계 조각의 바깥(시계 90°)
                w[i].Foot = Mathf.Min(surfaceAt(ga.x, ga.y), surfaceAt(gb.x, gb.y)) - .3f;
            }
            for (int i = 0; i < count; i++)
            {
                if (w[i].Skip) continue;
                for (int j = 0; j < count; j++)
                {
                    if (j == i || w[j].Skip || w[j].Prev >= 0 || (merged[j].A - merged[i].B).sqrMagnitude > 1e-6f) continue;
                    w[i].Next = j;
                    w[j].Prev = i;
                    break;
                }
            }
            // 격자 (x, y) = 지형 (x, z) — 반시계 고리에서 왼쪽으로 꺾이면(+) 볼록 모퉁이
            static float TanHalfTurn(Vector3 t0, Vector3 t1)
            {
                float turn = Mathf.Atan2(t0.x * t1.z - t0.z * t1.x, t0.x * t1.x + t0.z * t1.z);
                return Mathf.Tan(Mathf.Clamp(turn, -MaxTurn, MaxTurn) * .5f);
            }
            for (int i = 0; i < count; i++) { w[i].PrevE = w[i].Prev; w[i].NextE = w[i].Next; }
            // 토막(1m 미만) 건너뛰기 — 긴 벽 i 다음에 토막이 이어지고 그 너머 긴 벽 j의 연장선이 i의 연장선과 가까이에서 만나면, i와 j가 그 점을 모퉁이로 직접 나눈다(토막 기준 각을 안 쓴다).
            // 나란한 두 벽 사이의 짧은 단(연장선이 안 만난다)은 그대로 둔다 — 그런 단은 예전 식(벽마다 이등분선)이 맞다.
            for (int i = 0; i < count; i++)
            {
                if (w[i].Skip || w[i].Len < StubMeters) continue;
                int j = w[i].Next, between = 0;
                while (j >= 0 && j != i && w[j].Len < StubMeters && between < count) { j = w[j].Next; between++; }
                if (between == 0 || j < 0 || j == i || w[j].Len < StubMeters) continue;
                float cross = w[i].T.x * w[j].T.z - w[i].T.z * w[j].T.x;
                if (Mathf.Abs(cross) < StubMinSin) continue;
                Vector3 r = w[j].A - w[i].A;
                float onI = (r.x * w[j].T.z - r.z * w[j].T.x) / cross, onJ = (r.x * w[i].T.z - r.z * w[i].T.x) / cross;   // 만나는 점의 자리(벽 i의 A에서 · 벽 j의 A에서)
                if (Mathf.Abs(onI - w[i].Len) > StubReachMeters || Mathf.Abs(onJ) > StubReachMeters) continue;
                Vector3 corner = w[i].A + w[i].T * onI;
                w[i].NextE = j; w[i].CornerB = corner; w[i].ViaStubB = true;
                w[j].PrevE = i; w[j].CornerA = corner; w[j].ViaStubA = true;
                for (int k = w[i].Next; k != j; k = w[k].Next) { w[k].Stub = true; w[k].StubPrev = i; w[k].StubNext = j; }
            }
            for (int pass = 0; pass <= count; pass++)
            {
                for (int i = 0; i < count; i++)
                {
                    if (w[i].Skip || w[i].Stub) continue;
                    w[i].TanA = w[i].PrevE >= 0 ? TanHalfTurn(w[w[i].PrevE].T, w[i].T) : 0f;
                    w[i].TanB = w[i].NextE >= 0 ? TanHalfTurn(w[i].T, w[w[i].NextE].T) : 0f;
                    float span = Vector3.Dot(w[i].CornerB - w[i].CornerA, w[i].T);   // 모퉁이에서 모퉁이까지(토막을 건너뛴 벽은 벽 길이와 조금 다르다)
                    float d = Mathf.Max(look.DeckDepth, thick), sum = w[i].TanA + w[i].TanB;
                    if (sum > 1e-3f) d = Mathf.Min(d, Mathf.Max(0f, (span - .2f) / sum));   // 짧은 벽 — 두 이등분선이 만나기 전까지만
                    if (d < thick) { d = thick; w[i].TanA = w[i].TanB = 0f; }
                    w[i].Depth = d;
                }
                // 건너뛴 모퉁이가 두 벽이 닿는 깊이에 견주어 벽 끝에서 너무 멀면(얕은 바닥판 · 큰 단) 건너뛰기를 물린다 — 끝 경계선이 실제 모퉁이와 크게 어긋난다. 물리면 깊이가 달라지므로 다시 센다.
                bool revoked = false;
                for (int i = 0; i < count; i++)
                {
                    if (w[i].Skip || !w[i].ViaStubB) continue;
                    int j = w[i].NextE;
                    float dc = Mathf.Min(w[i].Depth, w[j].Depth);
                    float shiftI = Mathf.Abs(Vector3.Dot(w[i].CornerB - w[i].B, w[i].T)), shiftJ = Mathf.Abs(Vector3.Dot(w[j].CornerA - w[j].A, w[j].T));
                    if (dc > thick && shiftI <= StubMaxShift * dc && shiftJ <= StubMaxShift * dc) continue;
                    for (int k = w[i].Next; k != j; k = w[k].Next) { w[k].Stub = false; w[k].StubPrev = w[k].StubNext = -1; }
                    w[i].NextE = w[i].Next; w[i].CornerB = w[i].B; w[i].ViaStubB = false;
                    w[j].PrevE = w[j].Prev; w[j].CornerA = w[j].A; w[j].ViaStubA = false;
                    revoked = true;
                }
                if (!revoked) break;
            }
            // 토막을 건너뛴 모퉁이 — 끝 경계선을 「벽의 실제 끝 → 두 벽이 같이 닿는 깊이의 이등분선 위 점」으로 잡는다(두 벽의 경계선이 그 점에서 만나고, 사이의 세모는 토막이 메운다).
            float maxTan = Mathf.Tan(MaxTurn * .5f);
            for (int i = 0; i < count; i++)
            {
                if (w[i].Skip || w[i].Stub || w[i].Depth <= thick) continue;
                float tanA = w[i].TanA, tanB = w[i].TanB;
                if (w[i].ViaStubA)
                {
                    float dc = Mathf.Min(w[i].Depth, w[w[i].PrevE].Depth), at = Vector3.Dot(w[i].CornerA - w[i].A, w[i].T) + dc * tanA;
                    w[i].TanA = Mathf.Clamp(at / dc, -maxTan, maxTan);
                }
                if (w[i].ViaStubB)
                {
                    float dc = Mathf.Min(w[i].Depth, w[w[i].NextE].Depth), at = Vector3.Dot(w[i].CornerB - w[i].A, w[i].T) - dc * tanB;
                    w[i].TanB = Mathf.Clamp((w[i].Len - at) / dc, -maxTan, maxTan);
                }
            }
            // 벽 i에 딸린 점 o에서 dir로 곧게 쏜 선이 다른 벽에 닿는 거리(m) — 모퉁이를 나누는 이웃 · 사이 토막은 뺀다(그쪽은 끝 경계선이 자른다).
            float Ray(int i, Vector3 o, Vector3 dir)
            {
                float best = float.MaxValue;
                for (int j = 0; j < count; j++)
                {
                    if (j == i || w[j].Skip || j == w[i].Prev || j == w[i].Next || j == w[i].PrevE || j == w[i].NextE) continue;
                    if (w[j].Stub && (w[j].StubPrev == i || w[j].StubNext == i)) continue;
                    float den = dir.x * w[j].T.z - dir.z * w[j].T.x;
                    if (Mathf.Abs(den) < 1e-5f) continue;
                    Vector3 r = w[j].A - o;
                    float s = (r.x * w[j].T.z - r.z * w[j].T.x) / den, v = (r.x * dir.z - r.z * dir.x) / den;
                    if (s > .05f && v >= -.01f && v <= w[j].Len + .01f && s < best) best = s;   // 벽 끝 여유(1cm)는 표본을 벽 끝에서 들이는 거리(5cm)보다 작아야 한다 — 같으면 이웃의 이웃 벽 끝에 걸린다
                }
                return best;
            }
            // 구간마다 바닥판 깊이 — 표본 둘 사이는 둘 중 얕은 쪽(맞은편 벽이 시작하는 자리를 표본 간격 안에서 모르므로 얕은 쪽으로).
            // 오목 모퉁이에서는 바닥판이 벽 끝 너머(벽의 연장선 쪽)로 이어진다 — 구간도 거기까지 잡고, 그 길이도 연장선이 다른 벽에 닿기 전에서 자른다.
            float clearance = thick + DeckClearMeters;
            for (int i = 0; i < count; i++)
            {
                if (w[i].Skip || w[i].Stub) continue;
                float len = w[i].Len, nominal = w[i].Depth;
                var sections = new List<(float U0, float U1, float D)>();
                w[i].Sections = sections;
                if (nominal <= thick + .05f) sections.Add((0f, len, nominal));
                else
                {
                    Vector3 wallA = w[i].A, wallB = w[i].B, wallT = w[i].T, wallN = w[i].N;
                    float Beyond(Vector3 end, Vector3 dir) => Mathf.Max(0f, Mathf.Min(Ray(i, end - wallN * .1f, dir), Ray(i, end - wallN * (nominal - .1f), dir)) - clearance);
                    float from = w[i].TanA < -1e-4f ? Mathf.Max(nominal * w[i].TanA, -Beyond(wallA, -wallT)) : 0f;
                    float to = w[i].TanB < -1e-4f ? Mathf.Min(len - nominal * w[i].TanB, len + Beyond(wallB, wallT)) : len;
                    float edge = Mathf.Min(.05f, (to - from) * .25f);
                    float Allowed(float u)
                    {
                        float d = Ray(i, wallA + wallT * Mathf.Clamp(u, from + edge, to - edge), -wallN) - clearance;
                        return d >= nominal ? nominal : Mathf.Max(thick, Mathf.Floor(d / DeckDepthStepMeters) * DeckDepthStepMeters);
                    }
                    int n = Mathf.Max(1, Mathf.CeilToInt((to - from) / DeckSampleMeters));
                    float before = Allowed(from), start = from, run = -1f;
                    for (int k = 1; k <= n; k++)
                    {
                        float here = Allowed(from + (to - from) * k / n), d = Mathf.Min(before, here);
                        if (run < 0f) run = d;
                        else if (Mathf.Abs(d - run) > 1e-3f)
                        {
                            float at = from + (to - from) * (k - 1) / n;
                            sections.Add((start, at, run));
                            start = at;
                            run = d;
                        }
                        before = here;
                    }
                    sections.Add((start, to, run));
                }
                w[i].ExtA = ExtentOf(sections, 0f, w[i].TanA, true);
                w[i].ExtB = ExtentOf(sections, len, -w[i].TanB, false);
            }
            // 구간 [u0, u1]에서 가장 얕은 바닥판 깊이
            float DepthAt(int i, float u0, float u1)
            {
                float d = float.MaxValue;
                foreach (var (s0, s1, depth) in w[i].Sections) if (s1 > u0 && s0 < u1) d = Mathf.Min(d, depth);
                return d == float.MaxValue ? 0f : d;
            }

            // ── 차 입구가 난 벽 · 「도로 쪽」 ──
            float openHalf = look.OpeningHalf;
            int openWall = -1;
            float openU = 0f, openGround = 0f;
            Vector3 openAt = default;
            if (ramp is TowerRamp tr)
            {
                openAt = new Vector3(tr.Opening.x * cell, 0f, tr.Opening.y * cell);
                float nearest = float.MaxValue;
                int nearestWall = -1;
                float nearestU = 0f;
                for (int i = 0; i < count && openWall < 0; i++)
                {
                    if (w[i].Skip) continue;
                    float u = Vector3.Dot(openAt - w[i].A, w[i].T), off = Mathf.Abs(Vector3.Dot(openAt - w[i].A, w[i].N));
                    if (off < .05f && u > openHalf - .01f && u < w[i].Len - openHalf + .01f)
                    {
                        openWall = i;
                        openU = u;
                        openGround = surfaceAt(tr.Opening.x, tr.Opening.y);
                        stats.OpeningDrawn = true;
                        break;
                    }
                    float d = (openAt - (w[i].A + w[i].T * Mathf.Clamp(u, 0f, w[i].Len))).sqrMagnitude;
                    if (d < nearest) { nearest = d; nearestWall = i; nearestU = Mathf.Clamp(u, 0f, w[i].Len); }
                }
                if (openWall < 0) { openWall = nearestWall; openU = nearestU; }   // 입구는 못 뚫어도 간판 · 경사로는 그 벽 기준
            }
            Vector3 roadNormal;
            if (openWall >= 0 && ramp is TowerRamp tr2) roadNormal = new Vector3(tr2.Normal.x, 0f, tr2.Normal.y).normalized;
            else
            {
                // 차 입구가 없다 — 계획서 정면을 보는 벽 중 가장 긴 것(정면이 없으면 가장 긴 벽)
                Vector3 f = new(facing.x, 0f, facing.y);
                if (f.sqrMagnitude > 1e-6f) f.Normalize();
                float bestScore = float.MinValue;
                for (int i = 0; i < count; i++)
                {
                    if (w[i].Skip) continue;
                    float dot = Vector3.Dot(w[i].N, f);
                    float score = dot > .7f || f == Vector3.zero ? w[i].Len : dot - 10f;
                    if (score > bestScore) { bestScore = score; openWall = i; }
                }
                if (openWall >= 0) openU = w[openWall].Len * .5f;
                roadNormal = openWall >= 0 ? w[openWall].N : Vector3.forward;
            }

            // ── 벽 · 층 ──
            var deckPolys = new List<Vector3[]>();
            var darkWalls = new List<(Vector3 P, Vector3 Q, Vector3 Normal)>();
            List<Vector2> clipA = new(), clipB = new();
            for (int i = 0; i < count; i++)
            {
                if (w[i].Skip) continue;
                Vector3 a = w[i].A, b = w[i].B, t = w[i].T, n = w[i].N;
                float len = w[i].Len, foot = w[i].Foot;
                bool open = stats.OpeningDrawn && i == openWall;
                float o0 = openU - openHalf, o1 = openU + openHalf;
                Vector3 qa = a - n * thick, qb = b - n * thick;
                // 안쪽 바닥판(위에서 본 다각형들 · 층마다 같다) · 어두운 안벽 · 끝 막이(바닥 선분 · 보는 쪽)
                deckPolys.Clear();
                darkWalls.Clear();
                if (w[i].Stub)
                {
                    // 토막 — 앞뒤 긴 벽의 끝 경계선이 만나는 곳까지 세모로 메운다(두 벽이 닿는 깊이가 다르면 얕은 쪽까지 · 그 너머는 깊은 벽의 끝 막이가 닫는다)
                    Wall wp = w[w[i].StubPrev], wn = w[w[i].StubNext];
                    float reach = Mathf.Min(wp.ExtB, wn.ExtA);
                    Vector3 fromPrev = wp.A + wp.T * (wp.Len - reach * wp.TanB) - wp.N * reach, fromNext = wn.A + wn.T * (reach * wn.TanA) - wn.N * reach;
                    if (reach > thick && wp.Depth > thick && wn.Depth > thick)
                    {
                        deckPolys.Add(new[] { a, b, fromPrev });
                        if (w[i].Next == w[i].StubNext && (fromNext - fromPrev).sqrMagnitude > 1e-4f) deckPolys.Add(new[] { b, fromNext, fromPrev });
                    }
                }
                else
                {
                    Vector3 P(float u, float s) => a + t * u - n * s;
                    float tanA = w[i].TanA, tanB = w[i].TanB;
                    List<(float U0, float U1, float D)> sections = w[i].Sections;
                    int lastSection = sections.Count - 1;
                    for (int k = 0; k <= lastSection; k++)
                    {
                        var (u0, u1, d) = sections[k];
                        // 구간 네모를 양 끝 경계선(이웃 벽과 나누는 선)으로 자른다 — 오목 모퉁이에서는 첫 · 끝 구간이 벽 끝 너머까지 간다
                        clipA.Clear();
                        clipA.Add(new Vector2(u0, 0f)); clipA.Add(new Vector2(u1, 0f)); clipA.Add(new Vector2(u1, d)); clipA.Add(new Vector2(u0, d));
                        ClipHalf(clipA, clipB, 1f, -tanA, 0f);
                        ClipHalf(clipB, clipA, -1f, -tanB, len);
                        var corners = new List<Vector3>();
                        foreach (Vector2 c in clipA)
                        {
                            Vector3 p = P(c.x, c.y);
                            if (corners.Count > 0 && (corners[corners.Count - 1] - p).sqrMagnitude < 1e-6f) continue;
                            corners.Add(p);
                            if (c.y >= .5f && !InOutline(p + n * .3f)) stats.DeckOutside++;
                        }
                        if (corners.Count > 1 && (corners[0] - corners[corners.Count - 1]).sqrMagnitude < 1e-6f) corners.RemoveAt(corners.Count - 1);
                        if (corners.Count >= 3) deckPolys.Add(corners.ToArray());
                        float wallFrom = Mathf.Max(u0, d * tanA), wallTo = Mathf.Min(u1, len - d * tanB);
                        if (wallTo - wallFrom > .01f) darkWalls.Add((P(wallFrom, d), P(wallTo, d), n));
                        if (k < lastSection)
                        {
                            // 깊이가 바뀌는 자리 — 깊은 구간의 옆을 막는다(끝 경계선 안쪽까지만)
                            float next = sections[k + 1].D, lo = Mathf.Min(d, next), hi = Mathf.Max(d, next);
                            if (tanA > 1e-4f) hi = Mathf.Min(hi, u1 / tanA);
                            if (tanB > 1e-4f) hi = Mathf.Min(hi, (len - u1) / tanB);
                            if (hi - lo > .05f) darkWalls.Add((P(u1, lo), P(u1, hi), d > next ? -t : t));
                        }
                    }
                    // 오목 모퉁이 너머로 간 바닥판이 맞은편 벽 앞에서 잘린 끝 — 그 옆을 막는다
                    if (tanA < -1e-4f)
                    {
                        var (u0, _, d) = sections[0];
                        if (d - u0 / tanA > .05f) AddCap(P(u0, u0 / tanA), P(u0, d), t);
                    }
                    if (tanB < -1e-4f)
                    {
                        var (_, u1, d) = sections[lastSection];
                        if (d - (len - u1) / tanB > .05f) AddCap(P(u1, (len - u1) / tanB), P(u1, d), -t);
                    }
                    // 이웃 벽보다 깊이 닿는 끝 — 끝 경계선을 따라 막는다(이웃이 없으면 처음부터)
                    float extPrev = w[i].PrevE >= 0 ? w[w[i].PrevE].ExtB : 0f, extNext = w[i].NextE >= 0 ? w[w[i].NextE].ExtA : 0f;
                    if (extPrev < w[i].ExtA - .05f) AddCap(P(extPrev * tanA, extPrev), P(w[i].ExtA * tanA, w[i].ExtA), t);
                    if (extNext < w[i].ExtB - .05f) AddCap(P(len - extNext * tanB, extNext), P(len - w[i].ExtB * tanB, w[i].ExtB), -t);
                }
                foreach (var (p, q, _) in darkWalls) stats.DarkFaces.Add((new Vector2(p.x / cell, p.z / cell), new Vector2(q.x / cell, q.z / cell)));
                for (int f = 0; f < floors; f++)
                {
                    float bottom = level0 + f * floorM, parTop = bottom + par, ceiling = bottom + clear, top = bottom + floorM;
                    float deckY = bottom + DeckLift(f);   // 1층 바닥판은 땅 위로 띄운다(지형과 같은 평면이면 깜빡인다)
                    // 바깥 면 — 난간(1층은 땅 밑에서) · 위층 바닥판 가장자리 띠
                    extra = false;
                    if (f == 0 && open)
                    {
                        // 1층 차 입구 — 폭 = 진입로 폭 · 땅에서 2.4m까지 뚫는다(안은 1층 바닥판 · 어두운 안벽) · 그 위 콘크리트 인방
                        float openTop = Mathf.Min(openGround + look.OpeningHeight, ceiling - .1f);
                        Vector3 p0 = a + t * o0, p1 = a + t * o1, q0 = p0 - n * frame, q1 = p1 - n * frame;
                        if (o0 > 1e-3f) Parapet(a, p0, qa, p0 - n * thick, foot, deckY, parTop);
                        if (o1 < len - 1e-3f) Parapet(p1, b, p1 - n * thick, qb, foot, deckY, parTop);
                        Face(p0, p1, openTop, ceiling, n, look.Concrete);
                        Flat(p0, p1, q1, q0, openTop, Vector3.down, look.Concrete);
                        Face(q1, q0, openTop, ceiling, -n, look.Concrete);
                        Face(p0, q0, foot, openTop, t, look.Concrete);       // 입구 옆 벽 두께
                        Face(q1, p1, foot, openTop, -t, look.Concrete);
                        // 입구 양옆 기둥(바닥 ~ 천장 · 폭 = 깊이 = 틀 두께) — 없으면 옆 벽 두께 면이 난간 위로 한쪽에서만 보이는 종잇장이 되고 인방 끝이 뚫려 보인다
                        float postA = Mathf.Min(frame, o0), postB = Mathf.Min(frame, len - o1);
                        if (postA > .05f && ceiling > parTop + .05f)
                        {
                            Vector3 e = p0 - t * postA, eq = q0 - t * postA;
                            Face(e, p0, parTop, ceiling, n, look.Concrete);      // 앞(난간 아래는 난간 바깥 면이 이미 덮는다)
                            Face(q0, eq, deckY, ceiling, -n, look.Concrete);
                            Face(eq, e, deckY, ceiling, -t, look.Concrete);
                        }
                        if (postB > .05f && ceiling > parTop + .05f)
                        {
                            Vector3 e = p1 + t * postB, eq = q1 + t * postB;
                            Face(p1, e, parTop, ceiling, n, look.Concrete);
                            Face(eq, q1, deckY, ceiling, -n, look.Concrete);
                            Face(e, eq, deckY, ceiling, t, look.Concrete);
                        }
                        Face(q0, q1, foot, deckY, n, look.Dark);             // 문턱(땅에서 1층 바닥판까지)
                    }
                    else Parapet(a, b, qa, qb, f == 0 ? foot : bottom, deckY, parTop);
                    Face(a, b, ceiling, top, n, look.SlabEdge);
                    // 안쪽 — 바닥판 · 천장 · 어두운 안벽 · (이웃보다 깊은 쪽) 끝 막이
                    extra = true;
                    // 바닥판은 옥상 바닥보다 어두운 색 — 내려다보는 화면에서 틈으로 보이는 것은 안벽이 아니라 이 바닥이다(안벽은 기울기 24° 아래에서만 보인다). 밝으면 틈이 안 읽힌다.
                    foreach (Vector3[] poly in deckPolys)
                    {
                        Poly(poly, deckY, Vector3.up, look.InnerDeck);
                        Poly(poly, ceiling, Vector3.down, look.Dark);
                    }
                    foreach (var (p, q, normal) in darkWalls) Face(p, q, deckY, ceiling, normal, look.Dark);
                }
                // 옥상 난간
                extra = false;
                Face(a, b, roofY, roofY + par, n, look.Concrete);
                Vector3 ra = a - n * look.RoofParapetThickness, rb = b - n * look.RoofParapetThickness;
                Flat(a, b, rb, ra, roofY + par, Vector3.up, look.Concrete);
                Face(rb, ra, roofY, roofY + par, -n, look.Concrete);

                void Parapet(Vector3 p0, Vector3 p1, Vector3 q0, Vector3 q1, float fromY, float deckY, float topY)
                {
                    Face(p0, p1, fromY, topY, n, look.Concrete);              // 바깥 면
                    Flat(p0, p1, q1, q0, topY, Vector3.up, look.Concrete);   // 위 턱
                    bool was = extra;
                    extra = true;
                    Face(q1, q0, deckY, topY, -n, look.Concrete);            // 안쪽 면(이웃 벽의 틈으로 비스듬히 보인다)
                    extra = was;
                }
                void AddCap(Vector3 p, Vector3 q, Vector3 inside)
                {
                    Vector3 e = q - p;
                    if (e.sqrMagnitude < 1e-4f) return;
                    Vector3 normal = new Vector3(e.z, 0f, -e.x).normalized;
                    if (Vector3.Dot(normal, inside) < 0f) normal = -normal;
                    darkWalls.Add((p, q, normal));
                }
                // 볼록 다각형(위에서 본 것)을 높이 y에 — 네모 둘씩 부채꼴로(세모는 넷째 점을 셋째와 같게 · 감는 방향은 첫 세모로 정해진다)
                void Poly(Vector3[] poly, float y, Vector3 normal, Color col)
                {
                    int k = 1;
                    for (; k + 2 < poly.Length; k += 2) Q(At(poly[0], y), At(poly[k], y), At(poly[k + 1], y), At(poly[k + 2], y), normal, col);
                    if (k + 1 < poly.Length) Q(At(poly[0], y), At(poly[k], y), At(poly[k + 1], y), At(poly[k + 1], y), normal, col);
                }
            }

            // ── 코어 상자(옥상에서 위로) · P 간판 · 문 ──
            bool hasCore = core.Max.x > core.Min.x && core.Max.y > core.Min.y;
            Vector3 coreCenter = new((core.Min.x + core.Max.x) * .5f * cell, 0f, (core.Min.y + core.Max.y) * .5f * cell);
            float coreHalfX = (core.Max.x - core.Min.x) * .5f * cell, coreHalfZ = (core.Max.y - core.Min.y) * .5f * cell;
            if (hasCore)
            {
                extra = false;
                float y0 = roofY, y1 = roofY + look.CoreRise;
                Box(coreCenter, Vector3.right, coreHalfX, Vector3.forward, coreHalfZ, y0, y1, look.Core, look.Core);
                // 차도 쪽 면 = 네 면 중 차 입구 벽 법선과 가장 나란한 면
                Vector3[] faces = { Vector3.back, Vector3.right, Vector3.forward, Vector3.left };
                int signFace = 0;
                for (int k = 1; k < 4; k++) if (Vector3.Dot(faces[k], roadNormal) > Vector3.Dot(faces[signFace], roadNormal) + 1e-4f) signFace = k;
                float HalfAlong(Vector3 normal) => Mathf.Abs(normal.x) > .5f ? coreHalfX : coreHalfZ;      // 그 면까지 거리
                float HalfAcross(Vector3 normal) => Mathf.Abs(normal.x) > .5f ? coreHalfZ : coreHalfX;     // 그 면의 반폭
                float size = Mathf.Min(look.SignMeters, Mathf.Min(look.CoreRise - .3f, HalfAcross(faces[signFace]) * 2f - .5f));
                extra = true;
                if (size >= .6f)
                {
                    Sign(coreCenter + faces[signFace] * HalfAlong(faces[signFace]) + Vector3.up * (y0 + look.CoreRise * .5f), faces[signFace], size);
                    stats.CoreSigns++;
                }
                // 문(어둡게 · 1 × 2.1m) — 간판 면과 직각인 두 면 중 옥상 가운데를 보는 면(코어는 모서리에 있다 — 난간 쪽 면에 문이 나지 않게)
                Vector3 mid = Vector3.zero;
                int points = 0;
                foreach (var (piece, _) in pieces)
                    foreach (Vector2 v in piece) { mid += new Vector3(v.x * cell, 0f, v.y * cell); points++; }
                if (points > 0) mid /= points;
                Vector3 doorFace = faces[(signFace + 1) % 4];
                if (Vector3.Dot(doorFace, mid - coreCenter) < 0f) doorFace = -doorFace;
                Vector3 doorRight = new(-doorFace.z, 0f, doorFace.x);
                Vector3 doorAt = coreCenter + doorFace * (HalfAlong(doorFace) + .03f);
                float doorHalf = Mathf.Min(.5f, HalfAcross(doorFace) - .2f), doorTop = Mathf.Min(2.1f, look.CoreRise - .2f);
                if (doorHalf > .1f && doorTop > .5f) Face(doorAt - doorRight * doorHalf, doorAt + doorRight * doorHalf, y0, y0 + doorTop, doorFace, look.Dark);
            }

            // ── P 간판 — 차 입구 벽 위쪽(입구 바로 위 · 벽 끝을 안 넘게) ──
            extra = true;
            if (openWall >= 0)
            {
                ref Wall sw = ref w[openWall];
                float size = Mathf.Min(look.SignMeters, sw.Len - .6f);
                if (size >= .6f)
                {
                    float u = Mathf.Clamp(openU, size * .5f + .3f, sw.Len - size * .5f - .3f);
                    float topY = roofY + par - SignTopGapMeters;
                    Sign(sw.A + sw.T * u + Vector3.up * (topY - size * .5f), sw.N, size);
                    stats.WallSigns++;
                }
            }
            // 파란 판(벽에서 띄운 얇은 상자 — 앞면 + 옆 넷) + 흰 P. center = 벽 면 위 판 가운데 · normal = 벽 바깥 법선(수평).
            void Sign(Vector3 center, Vector3 normal, float size)
            {
                Vector3 right = new(-normal.z, 0f, normal.x);   // 벽을 마주 본 사람의 오른쪽
                float h = size * .5f;
                Vector3 front = center + normal * SignDepthMeters;
                Vector3 P(Vector3 o, float x, float y) => o + right * x + Vector3.up * y;
                Q(P(front, -h, -h), P(front, h, -h), P(front, h, h), P(front, -h, h), normal, look.SignBlue);
                Q(P(center, -h, -h), P(front, -h, -h), P(front, -h, h), P(center, -h, h), -right, look.SignBlue);
                Q(P(front, h, -h), P(center, h, -h), P(center, h, h), P(front, h, h), right, look.SignBlue);
                Q(P(center, -h, h), P(front, -h, h), P(front, h, h), P(center, h, h), Vector3.up, look.SignBlue);
                Q(P(center, -h, -h), P(front, -h, -h), P(front, h, -h), P(center, h, -h), Vector3.down, look.SignBlue);
                Vector3 glyph = front + normal * SignGlyphLiftMeters;
                float k = size / SignGlyphPlateMeters;
                foreach (var (x0, x1, y0, y1) in SignGlyph)
                    Q(P(glyph, x0 * k, y0 * k), P(glyph, x1 * k, y0 * k), P(glyph, x1 * k, y1 * k), P(glyph, x0 * k, y1 * k), normal, look.SignWhite);
            }

            // ── 경사로 — 한 면에 층과 층을 잇는 비스듬한 판(벽 밖으로 RampOutset) ──
            {
                float need = floorM * RampMinRunPerRise + RampEndMarginMeters * 2f;
                float RunOf(float wallLen) => Mathf.Min(wallLen - RampEndMarginMeters * 2f, floorM * look.RampRunPerRise);
                // 판이 붙는 구간의 벽 바깥(1 · 2m)이 다른 건물 · 이 타워의 다른 날개에 막힌 몫
                float BlockedShare(int i)
                {
                    float run = RunOf(w[i].Len), from = (w[i].Len - run) * .5f;
                    int steps = Mathf.Max(1, Mathf.CeilToInt(run / RampClearStepMeters)), hit = 0, total = 0;
                    for (int k = 0; k <= steps; k++)
                        for (int far = 0; far < 2; far++)
                        {
                            Vector3 p = w[i].A + w[i].T * (from + run * k / steps) + w[i].N * (far == 0 ? RampClearNearMeters : RampClearFarMeters);
                            total++;
                            if (InOutline(p) || (blockedOutside != null && blockedOutside(new Vector2(p.x / cell, p.z / cell)))) hit++;
                        }
                    return hit / (float)total;
                }
                int rampWall = -1, tier = int.MaxValue;
                float rampBlocked = 0f;
                for (int i = 0; i < count; i++)
                {
                    if (w[i].Skip || i == openWall || w[i].Len <= RampEndMarginMeters * 2f + 2f) continue;
                    bool fits = w[i].Len >= need, square = Mathf.Abs(Vector3.Dot(w[i].N, roadNormal)) < .35f;
                    float share = BlockedShare(i);
                    bool blocked = share >= RampBlockedShare;
                    if (!blocked) stats.RampClearWalls++;
                    // 바깥이 트인 벽 먼저(막힌 벽의 판은 바깥에서 안 보인다) → 입구 벽에 직각이고 충분히 긴 벽 → 충분히 긴 벽 → 가장 긴 벽(가파르게)
                    int rank = (blocked ? 3 : 0) + (fits && square ? 0 : fits ? 1 : 2);
                    if (rank < tier || (rank == tier && w[i].Len > w[rampWall].Len + 1e-3f)) { tier = rank; rampWall = i; rampBlocked = share; }
                }
                if (rampWall >= 0)
                {
                    ref Wall rw = ref w[rampWall];
                    float run = RunOf(rw.Len);
                    float u0 = (rw.Len - run) * .5f, u1 = u0 + run;
                    Vector3 n = rw.N, t = rw.T;
                    stats.RampOutsideBlocked = rampBlocked;
                    for (int k = 0; k < floors; k++)
                    {
                        float yA = level0 + k * floorM, yB = yA + floorM;
                        bool forward = k % 2 == 0;                 // 층마다 방향을 바꾼다(올라온 끝에서 다음 판이 시작한다)
                        float outset = look.RampOutset + (forward ? 0f : RampStaggerMeters);   // 홀수 판은 조금 더 내민다 — 꺾이는 끝에서 아래 판 난간 면과 위 판 바닥 띠가 같은 평면에 겹치지 않게
                        Vector3 pF = rw.A + t * (forward ? u0 : u1), pT = rw.A + t * (forward ? u1 : u0);
                        Vector3 oF = pF + n * outset, oT = pT + n * outset;
                        Vector3 along = (pT - pF) + Vector3.up * floorM;
                        Vector3 upward = Vector3.Cross(along, n).normalized;
                        if (upward.y < 0f) upward = -upward;
                        Vector3 endOut = forward ? -t : t;         // 아래 끝 면이 보는 쪽
                        // 앞면 — 바닥판 가장자리(밝은 띠) + 난간
                        Q(At(oF, yA - slab), At(oT, yB - slab), At(oT, yB), At(oF, yA), n, look.SlabEdge);
                        Q(At(oF, yA), At(oT, yB), At(oT, yB + par), At(oF, yA + par), n, look.Concrete);
                        // 위 · 밑 · 양 끝
                        Q(At(pF, yA + par), At(pT, yB + par), At(oT, yB + par), At(oF, yA + par), upward, look.SlabEdge);
                        Q(At(pF, yA - slab), At(pT, yB - slab), At(oT, yB - slab), At(oF, yA - slab), -upward, look.Concrete);
                        Q(At(pF, yA - slab), At(oF, yA - slab), At(oF, yA + par), At(pF, yA + par), endOut, look.Concrete);
                        Q(At(pT, yB - slab), At(oT, yB - slab), At(oT, yB + par), At(pT, yB + par), -endOut, look.Concrete);
                        stats.RampPanels++;
                    }
                    stats.RampWallMeters = rw.Len;
                    stats.RampRunMeters = run;
                    stats.RampSteep = run < floorM * RampMinRunPerRise - 1e-3f;
                }
            }

            // ── 층 안 차 ──
            {
                float halfL = CarLengthMeters * .5f, halfW = CarWidthMeters * .5f, centerDepth = CarNearMeters + halfL, far = CarNearMeters + CarLengthMeters;
                var slots = new List<(int Floor, int Wall, Vector3 Center)>();
                var placed = new List<(Vector2 C, Vector2 Axis, int Wall)>();
                // 1층 들어오는 길 — 차 입구에서 안으로 곧게(바닥판 깊이의 두 배)
                bool lane = stats.OpeningDrawn;
                Vector2 laneAxis = default, laneCenter = default;
                float laneHalf = look.DeckDepth;
                if (lane)
                {
                    Vector3 inward = -w[openWall].N;
                    laneAxis = new Vector2(inward.x, inward.z);
                    Vector3 c = openAt + inward * laneHalf;
                    laneCenter = new Vector2(c.x, c.z);
                }
                for (int f = 0; f < floors; f++)
                {
                    placed.Clear();
                    for (int i = 0; i < count; i++)
                    {
                        if (w[i].Skip || w[i].Stub || w[i].Depth < far + .2f) continue;
                        // 볼록 모퉁이 — 차가 닿는 깊이까지는 이웃 벽 차의 자리다(이등분선 밖)
                        float lo = Mathf.Max(0f, far * w[i].TanA) + .3f, hi = w[i].Len - Mathf.Max(0f, far * w[i].TanB) - .3f;
                        int stalls = Mathf.FloorToInt((hi - lo) / StallPitchMeters);
                        if (stalls <= 0) continue;
                        float start = lo + ((hi - lo) - stalls * StallPitchMeters) * .5f + StallPitchMeters * .5f;
                        Vector3 n = w[i].N, t = w[i].T;
                        var axis = new Vector2(n.x, n.z);
                        for (int s = 0; s < stalls; s++)
                        {
                            float along = start + s * StallPitchMeters;
                            if (DepthAt(i, along - halfW - .1f, along + halfW + .1f) < far + .2f) continue;   // 맞은편 벽이 가까워 바닥판이 얕은 구간
                            Vector3 center = w[i].A + t * along - n * centerDepth;
                            var c2 = new Vector2(center.x, center.z);
                            if (f == 0 && lane && RectsOverlap(c2, axis, halfL, halfW, laneCenter, laneAxis, laneHalf, openHalf + .3f)) continue;
                            if (!InOutline(center) || !InOutline(center + n * halfL + t * halfW) || !InOutline(center + n * halfL - t * halfW)
                                || !InOutline(center - n * halfL + t * halfW) || !InOutline(center - n * halfL - t * halfW)) continue;
                            // 좁은 날개(폭이 바닥판 깊이의 두 배 아래) — 맞은편 벽의 어두운 안벽이 이 차를 가른다
                            if (!InOutline(center - n * (look.DeckDepth * 2f - centerDepth))) continue;
                            if (hasCore && RectsOverlap(c2, axis, halfL, halfW, new Vector2(coreCenter.x, coreCenter.z), Vector2.right, coreHalfX + .3f, coreHalfZ + .3f)) continue;
                            bool clash = false;
                            foreach (var other in placed)
                                if (other.Wall != i && RectsOverlap(c2, axis, halfL + .1f, halfW + .1f, other.C, other.Axis, halfL, halfW)) { clash = true; break; }
                            if (clash) continue;
                            // 어두운 안벽 · 끝 막이(다른 벽의 것 — 오목 모퉁이 · 좁은 날개에서 이 벽의 차 줄까지 들어온다)에 걸치는 칸
                            bool pierced = false;
                            foreach (var (fa, fb) in stats.DarkFaces)
                            {
                                Vector2 ma = fa * cell, mb = fb * cell, span = mb - ma;
                                float half = span.magnitude * .5f;
                                if (half > 1e-3f && RectsOverlap(c2, axis, halfL + .05f, halfW + .05f, (ma + mb) * .5f, span / (half * 2f), half, .01f)) { pierced = true; break; }
                            }
                            if (pierced) continue;
                            placed.Add((c2, axis, i));
                            slots.Add((f, i, center));
                        }
                    }
                }
                stats.DeckStalls = slots.Count;
                float fraction = Mathf.Clamp01(look.CarFraction);
                bool capped = slots.Count * fraction > MaxDeckCars;
                if (capped) fraction = MaxDeckCars / (float)slots.Count;
                // 상한에 걸리면 내림 — 열 칸 단위로 반올림하면 상한을 조금 넘는다(칸 1,700이면 680대)
                int perTen = Mathf.Clamp(capped ? Mathf.FloorToInt(fraction * 10f) : Mathf.RoundToInt(fraction * 10f), 0, 10);
                uint salt = Mix((uint)look.Seed, (uint)id, 0x70E3u);
                Color[] palette = look.CarColors;
                for (int k = 0; k < slots.Count; k++)
                {
                    // 열 칸마다 해시 차례가 앞선 perTen 칸에 세운다 — 비율은 어느 타워에서나 거의 같고(작은 타워도) 어느 칸이 비는지는 고르지 않다
                    int block = k / 10, slot = k % 10, rank = 0;
                    uint mine = Mix(salt, (uint)block, (uint)slot);
                    for (int j = 0; j < 10; j++)
                    {
                        if (j == slot) continue;
                        uint other = Mix(salt, (uint)block, (uint)j);
                        if (other < mine || (other == mine && j < slot)) rank++;
                    }
                    if (rank >= perTen) continue;
                    var (floor, wall, center) = slots[k];
                    uint pick = Mix(salt, (uint)k, 0xC010u);
                    Color body = palette != null && palette.Length > 0 ? palette[pick % (uint)palette.Length] : look.SlabEdge;
                    Vector3 nose = ((pick >> 16) & 1u) == 0u ? w[wall].N : -w[wall].N;   // 코를 바깥 또는 안으로
                    float deckY = level0 + floor * floorM + DeckLift(floor);
                    Box(center, nose, halfL, w[wall].T, halfW, deckY + CarBodyBottom, deckY + CarBodyTop, body, body);
                    Box(center - nose * CabinBack, nose, CabinHalfLength, w[wall].T, CabinHalfWidth, deckY + CarBodyTop, deckY + CarHeightMeters, look.CarGlass, body);
                    stats.DeckCars++;
                    stats.Cars.Add(new DeckCar(new Vector2(center.x / cell, center.z / cell), new Vector2(nose.x, nose.z), floor, deckY, deckY + CarHeightMeters));
                }
            }

            // ── 옥상 가로등 — 난간 안쪽 둘레를 고르게(코어 · 주차칸 · 모퉁이는 비킨다 — 안 되면 2m씩 옆으로) ──
            if (look.LampCount > 0)
            {
                float perimeter = 0f;
                for (int i = 0; i < count; i++) if (!w[i].Skip) perimeter += w[i].Len;
                var lamps = new List<Vector3>();
                for (int k = 0; k < look.LampCount && perimeter > 1f; k++)
                {
                    float s = (k + .5f) / look.LampCount * perimeter;
                    for (int attempt = 0; attempt <= 12; attempt++)
                    {
                        float shift = attempt == 0 ? 0f : (attempt + 1) / 2 * 2f * (attempt % 2 == 1 ? 1f : -1f);
                        float at = Mathf.Repeat(s + shift, perimeter);
                        int wall = -1;
                        for (int i = 0; i < count; i++)
                        {
                            if (w[i].Skip) continue;
                            if (at <= w[i].Len) { wall = i; break; }
                            at -= w[i].Len;
                        }
                        if (wall < 0 || at < LampCornerClearMeters || at > w[wall].Len - LampCornerClearMeters) continue;
                        Vector3 n = w[wall].N, t = w[wall].T;
                        Vector3 p = w[wall].A + t * at - n * LampInsetMeters;
                        if (!InOutline(p) || !InOutline(p - n * LampHeadLength)) continue;
                        var p2 = new Vector2(p.x, p.z);
                        if (hasCore && Mathf.Abs(p.x - coreCenter.x) < coreHalfX + .5f && Mathf.Abs(p.z - coreCenter.z) < coreHalfZ + .5f) continue;
                        bool blocked = false;
                        foreach (Vector3 other in lamps) if ((other - p).sqrMagnitude < 9f) { blocked = true; break; }
                        if (!blocked && roofStalls != null)
                            foreach (ParkingStall stall in roofStalls)
                            {
                                Vector2 rel = p2 - stall.Center * cell, side = new(-stall.Front.y, stall.Front.x);
                                if (Mathf.Abs(Vector2.Dot(rel, stall.Front)) < ParkingLot.StallDepth * .5f + .3f && Mathf.Abs(Vector2.Dot(rel, side)) < ParkingLot.StallWidth * .5f + .3f) { blocked = true; break; }
                            }
                        if (blocked) continue;
                        float headY = roofY + look.LampHeight;
                        Box(p, t, LampPoleHalf, n, LampPoleHalf, roofY, headY - LampHeadThick, look.Post, look.Post);
                        Box(p - n * (LampHeadLength * .5f - LampPoleHalf), n, LampHeadLength * .5f, t, LampHeadWidth * .5f, headY - LampHeadThick, headY, look.Post, look.Post);
                        lamps.Add(p);
                        stats.Lamps++;
                        stats.LampAt.Add(new Vector2(p.x / cell, p.z / cell));
                        break;
                    }
                }
            }
            return stats;
        }

        /// <summary>정수 셋을 섞은 해시(결정론 · 공유 난수 없음).</summary>
        private static uint Mix(uint a, uint b, uint c)
        {
            uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA6Bu ^ (c + 0x165667B1u) * 0xC2B2AE35u;
            h ^= h >> 15; h *= 0x2C1B3C6Du;
            h ^= h >> 12; h *= 0x297A2D39u;
            h ^= h >> 15;
            return h;
        }

        /// <summary>두 직사각형(가운데 · 긴 축 단위 벡터 · 긴 축 반길이 · 다른 축 반길이 · 평면 m)이 겹치나 — 분리축 넷.</summary>
        public static bool RectsOverlap(Vector2 c0, Vector2 axis0, float halfLong0, float halfWide0, Vector2 c1, Vector2 axis1, float halfLong1, float halfWide1)
        {
            Vector2 side0 = new(-axis0.y, axis0.x), side1 = new(-axis1.y, axis1.x), d = c1 - c0;
            bool Separated(Vector2 axis)
            {
                float r0 = Mathf.Abs(Vector2.Dot(axis0, axis)) * halfLong0 + Mathf.Abs(Vector2.Dot(side0, axis)) * halfWide0;
                float r1 = Mathf.Abs(Vector2.Dot(axis1, axis)) * halfLong1 + Mathf.Abs(Vector2.Dot(side1, axis)) * halfWide1;
                return Mathf.Abs(Vector2.Dot(d, axis)) > r0 + r1;
            }
            return !(Separated(axis0) || Separated(side0) || Separated(axis1) || Separated(side1));
        }
    }
}
