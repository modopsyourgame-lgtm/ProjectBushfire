using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 건물 임포스터 아틀라스의 짜임(도시 블록 채우기 · 2026-12-17) — 굽는 쪽(<c>MeshyImpostorBake</c>) · 그리는 쪽(<c>BuildingImpostor.shader</c> — 재질 값으로 받는다) · 검사가
    /// 같은 숫자를 쓴다. 옛 짜임은 8방향(45°) × 높이각 3줄(35 · 57 · 78°)에 가장 가까운 한 장만 골라 입혀, 방향이 타일 사이(최대 22.5°)이거나 높이각이 줄 사이(최대 ±11°)일 때
    /// 건물이 실제와 다른 각도로 비틀려 보였다. 지금은 방향 24(15°) × 높이각 5줄(38 · 50 · 62 · 74 · 86° — 12° 간격)이고 <b>이웃한 네 장을 섞어</b> 입힌다(16 × 4는 실루엣 겹침 평균 0.915 · 최악 0.758이라 모자랐다 — 검사 ⑤).
    /// </summary>
    public static class BuildingImpostorAtlas
    {
        public const int Views = 24, Rows = 5, TilePixels = 128;
        public static readonly float[] ElevationDegrees = { 38f, 50f, 62f, 74f, 86f };

        public static float ElevationMinRadians => ElevationDegrees[0] * Mathf.Deg2Rad;
        public static float ElevationStepRadians => (ElevationDegrees[^1] - ElevationDegrees[0]) / (Rows - 1) * Mathf.Deg2Rad;

        /// <summary>셰이더와 같은 계산 — 카메라 방위(건물 정면 기준 · 라디안) · 높이각(라디안)에서 섞을 두 열 · 두 행과 가중치.</summary>
        public static void Blend(float azimuthRadians, float elevationRadians, out int column0, out int column1, out float columnWeight,
                                 out int row0, out int row1, out float rowWeight)
        {
            float a = azimuthRadians / (2f * Mathf.PI) * Views;
            a -= Views * Mathf.Floor(a / Views);
            column0 = Mathf.FloorToInt(a) % Views;
            columnWeight = a - Mathf.Floor(a);
            column1 = (column0 + 1) % Views;
            float e = Mathf.Clamp((elevationRadians - ElevationMinRadians) / ElevationStepRadians, 0f, Rows - 1);
            row0 = Mathf.Min(Mathf.FloorToInt(e), Rows - 1);
            row1 = Mathf.Min(row0 + 1, Rows - 1);
            rowWeight = e - row0;
        }
    }
}