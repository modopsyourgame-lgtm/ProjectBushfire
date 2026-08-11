namespace Bushfire.Render
{
    /// <summary>
    /// 분석 모드에서 볼 데이터 레이어.
    /// 경사도 레이어는 없앴다 — 등고선 밀도가 같은 정보를 더 잘 보여준다.
    /// (경사 데이터 자체는 확산 계산에 계속 쓰인다)
    /// </summary>
    public enum AnalysisLayer
    {
        Wind = 0,
        FireIntensity = 1,
        FuelType = 2,
    }
}
