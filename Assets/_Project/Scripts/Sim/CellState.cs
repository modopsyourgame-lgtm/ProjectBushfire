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

        /// <summary>
        /// 진화됨. 물로 완전히 껐다. 연료가 침수되어 다시 붙지 않는다.
        /// 플레이어의 승리 단위다.
        /// </summary>
        Suppressed = 4,

        /// <summary>
        /// 잔불. 불길은 잡았지만 완전히 끄지 못했다.
        /// 열은 거의 안 뿜지만 방치하면 재발화한다. 추가 살수로 완전히 끌 수 있다.
        /// </summary>
        Smouldering = 5,
    }
}
