using System;
using System.Globalization;

namespace Bushfire.Game
{
    /// <summary>Read-only presentation of the persisted score. Never awards or recalculates a score.</summary>
    public readonly struct ScoreReceipt
    {
        public readonly float Earned, Expense, Net;
        public readonly decimal DisplayEarned, DisplayExpense, DisplayNet;
        public readonly int Precision;
        public bool Negative => Net < 0f;
        private string NumberFormat => "N" + Precision;
        public string EarnedText => DisplayEarned.ToString(NumberFormat, CultureInfo.InvariantCulture);
        public string ExpenseText => DisplayExpense.ToString(NumberFormat, CultureInfo.InvariantCulture);
        public string NetText => DisplayNet.ToString(NumberFormat, CultureInfo.InvariantCulture).Replace("-", "−");

        public ScoreReceipt(in MissionScore score)
        {
            Earned = score.RawScore * score.Multiplier;
            Expense = score.LossPenalty; // existing aggregate includes the capped cost and all outside penalties
            Net = score.NetTotal;
            Precision = 0;
            // Do not hide a small negative result by rounding it to zero.
            while (Net < 0f && Round(Net, Precision) == 0m && Precision < 6) Precision++;
            DisplayEarned = Round(Earned, Precision);
            DisplayNet = Round(Net, Precision);
            // Presentation rounding only: keep all three printed numbers arithmetically consistent.
            DisplayExpense = DisplayEarned - DisplayNet;
        }

        private static decimal Round(float value, int digits) =>
            decimal.Round((decimal)(double)value, digits, MidpointRounding.ToEven);

        /// <summary>Independent contract check only; its arithmetic never feeds the game score.</summary>
        public static bool CheckIdentity(in MissionScore score, out string reason)
        {
            float earned = score.RawScore * score.Multiplier;
            if (!Finite(earned) || !Finite(score.NetTotal) || !Finite(score.LossPenalty))
            { reason = "유한하지 않은 점수"; return false; }
            double costs = (double)score.ScaleCost + score.CrewDeathPenalty + score.TruckLossPenalty + score.AssetLossPenalty + score.LostPenaltyBeforeCap;
            float magnitude = (float)Math.Max(1d, Math.Max(Math.Abs(earned), Math.Max(Math.Abs(costs), Math.Abs(score.NetTotal))));
            int bits = BitConverter.SingleToInt32Bits(magnitude);
            double tolerance = 4d * (BitConverter.Int32BitsToSingle(bits + 1) - magnitude) + .000001d;
            if (Math.Abs((double)earned - costs - score.NetTotal) > tolerance)
            { reason = "획득 − 상한 안 비용 − 상한 밖 감점 != NetTotal"; return false; }
            if (score.Total != Math.Max(0f, score.NetTotal))
            { reason = "상점 적립의 0 하한 불일치"; return false; }
            var receipt = new ScoreReceipt(score);
            if (receipt.DisplayEarned - receipt.DisplayExpense != receipt.DisplayNet || (receipt.Negative && receipt.DisplayNet >= 0m))
            { reason = "표시 숫자의 항등식/음수 부호 불일치"; return false; }
            reason = "";
            return true;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
