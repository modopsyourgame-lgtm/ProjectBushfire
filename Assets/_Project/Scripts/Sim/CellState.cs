namespace Bushfire.Sim
{
    /// <summary>셀의 연소 상태 머신. 미착화 → 착화 → 연소중 → 소진 (역행 없음)</summary>
    public enum CellState : byte
    {
        /// <summary>미착화. 열을 받는 중이지만 아직 임계치 미달.</summary>
        Unburnt = 0,

        /// <summary>착화. 임계치를 넘은 직후 한 틱. 아직 이웃에 열을 주지 않는다.</summary>
        Igniting = 1,

        /// <summary>연소중. 이웃 8셀에 열을 전달한다.</summary>
        Burning = 2,

        /// <summary>소진. 연료가 다 탔다. 다시 타지 않는다.</summary>
        Burnt = 3,
    }
}
