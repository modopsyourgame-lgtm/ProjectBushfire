namespace Bushfire.Sim
{
    /// <summary>
    /// 화재선 강도 등급. 경계값은 SimConfig에서 조절한다.
    /// 실제 호주 기준으로 직접공격 한계가 대략 4,000 kW/m다.
    /// </summary>
    public enum FireIntensityGrade
    {
        Low = 0,
        Moderate = 1,
        High = 2,
        Extreme = 3,
    }

    public static class FireIntensityNames
    {
        public static string Of(FireIntensityGrade grade) => grade switch
        {
            FireIntensityGrade.Low => "낮음",
            FireIntensityGrade.Moderate => "중간",
            FireIntensityGrade.High => "높음",
            FireIntensityGrade.Extreme => "극한",
            _ => "?",
        };
    }
}
