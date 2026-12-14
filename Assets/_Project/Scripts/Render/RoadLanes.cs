using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Render
{
    /// <summary>
    /// 좌측통행. 호주 배경이므로 차량은 도로 중심선이 아니라 진행 방향 기준
    /// 왼쪽 차선으로 다닌다.
    ///
    /// <b>렌더 전용이다.</b> 시뮬 좌표는 건드리지 않는다 — 소방차 위치는 어디에
    /// 물을 뿌리느냐를 정하므로 흔들면 판 결과가 바뀐다. 헬기 겹침을 그리는
    /// 자리만 밀어서 푼 것과 같은 원칙이다.
    ///
    /// 차와 경로선이 <b>같은 함수</b>를 쓴다. 따로 계산하면 둘이 어긋나고,
    /// 그러면 선이 가리키는 차선과 차가 달리는 차선이 다르게 보인다.
    /// </summary>
    public static class RoadLanes
    {
        /// <summary>진입·이탈 램프를 잴 구간(셀). 앞뒤로 이만큼 훑는다.</summary>
        private const float RampCells = 1.5f;

        /// <summary>램프를 몇 점으로 재는가. 많을수록 계단이 잘다.</summary>
        private const int RampSamples = 7;

        /// <summary>
        /// 진행 방향 왼쪽으로 밀 양(셀). 도로 밖이면 <see cref="Vector2.zero"/>.
        /// </summary>
        public static Vector2 Offset(FireGrid grid, SimConfig config, Vector2 position,
                                     Vector2 direction)
        {
            if (grid == null || config == null) return Vector2.zero;

            // 도시 지도(게임)는 우측통행(2026-12-14 · 도로 가운데서 오른쪽으로). 숲 지도(벤치 · 옛 저장)는 옛 좌측통행 그대로.
            bool rightHand = grid.CityControls;
            float amount = rightHand ? config.CityLaneOffsetCells : config.RoadLaneOffsetCells;
            // 도시 v2(2026-12-14) — 도로 등급의 오른쪽 바깥 차로 가운데(일반 차 · 그려진 차선과 같은 자리 · CityStreets.RightLaneMeters).
            if (rightHand && grid.City is { GeneratorVersion: >= 2 } city &&
                city.RoadClassAt(Mathf.FloorToInt(position.x), Mathf.FloorToInt(position.y)) is var roadClass and not RoadClass.None)
                amount = CityStreets.RightLaneMeters(roadClass) / config.CellSizeMeters;
            if (amount <= 0f) return Vector2.zero;

            float length = direction.magnitude;
            if (length < 0.0001f) return Vector2.zero;
            direction /= length;

            float factor = RoadFactor(grid, position, direction);
            if (factor <= 0f) return Vector2.zero;

            // 격자 +x가 월드 +X, +y가 월드 +Z다. 위에서 봤을 때 (dx,dy)로
            // 나아가는 차의 왼쪽은 (-dy,dx)다.
            var left = new Vector2(-direction.y, direction.x);
            return (rightHand ? -left : left) * (amount * factor);
        }

        /// <summary>
        /// "지금 도로를 따라 달리는 중인가"를 0~1로 낸다.
        ///
        /// 발밑 한 셀만 보면 도로에 들고 날 때 차가 툭 튄다. 진행 방향으로 앞뒤
        /// <see cref="RampCells"/>셀을 같이 보면 그 구간에 걸쳐 서서히 옮겨간다.
        /// 표본이 7개라 한 계단이 오프셋의 1/7(0.25셀 기준 0.7m)이다.
        ///
        /// 도로를 <b>가로지를</b> 때는 표본 대부분이 도로 밖이라 값이 낮게 나와
        /// 차선이 거의 안 생긴다. 차선은 도로를 따라갈 때만 뜻이 있으므로 맞다.
        /// </summary>
        private static float RoadFactor(FireGrid grid, Vector2 position, Vector2 direction)
        {
            int on = 0;

            for (int i = 0; i < RampSamples; i++)
            {
                float t = Mathf.Lerp(-RampCells, RampCells, i / (float)(RampSamples - 1));
                Vector2 at = position + direction * t;

                if (grid.IsRoad(Mathf.FloorToInt(at.x), Mathf.FloorToInt(at.y))) on++;
            }

            return on / (float)RampSamples;
        }
    }
}
