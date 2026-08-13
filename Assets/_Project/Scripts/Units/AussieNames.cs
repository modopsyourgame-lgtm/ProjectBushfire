namespace Bushfire.Units
{
    /// <summary>
    /// 호주식 대원 이름 생성기.
    /// 이름이 있어야 사망이 숫자가 아니라 사건으로 읽힌다.
    /// </summary>
    public static class AussieNames
    {
        private static readonly string[] First =
        {
            "Jack", "Liam", "Riley", "Cooper", "Hayden", "Mitchell", "Jarrah", "Kai",
            "Ned", "Angus", "Lachlan", "Darcy", "Flynn", "Beau", "Tobias", "Callum",
            "Shane", "Bryn", "Marlee", "Tess", "Nita", "Georgia", "Sienna", "Ruby",
        };

        private static readonly string[] Last =
        {
            "Whitlock", "Hargreaves", "Doyle", "Bannister", "Kelso", "Marchetti",
            "O'Dea", "Pritchard", "Rankin", "Sutcliffe", "Vaughan", "Nolan",
            "Boyd", "Carmody", "Traill", "Fenwick", "Mulvaney", "Aldridge",
        };

        public static string Next(System.Random rng) =>
            $"{First[rng.Next(First.Length)]} {Last[rng.Next(Last.Length)]}";

        /// <summary>소방차 호출부호. 예: "Tanker 7"</summary>
        public static string NextTanker(System.Random rng) => $"Tanker {rng.Next(1, 30)}";
    }
}
