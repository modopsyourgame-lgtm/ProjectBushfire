using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;

namespace Bushfire.EditorTools
{
    public static class ReceiptProbes
    {
        public static void Run()
        {
            AssetValidator.Validate();
            int count = 0, negatives = 0;
            void Check(MissionScore score)
            {
                if (!ScoreReceipt.CheckIdentity(score, out string why)) throw new InvalidOperationException(why);
                var receipt = new ScoreReceipt(score);
                // Compare persisted float32 values, not Mono's wider temporary arithmetic.
                if (BitConverter.SingleToInt32Bits(receipt.Earned) != BitConverter.SingleToInt32Bits(score.RawScore * score.Multiplier) ||
                    BitConverter.SingleToInt32Bits(receipt.Expense) != BitConverter.SingleToInt32Bits(score.LossPenalty) ||
                    BitConverter.SingleToInt32Bits(receipt.Net) != BitConverter.SingleToInt32Bits(score.NetTotal))
                    throw new InvalidOperationException("영수증이 원래 점수 값을 사용하지 않습니다.");
                if (receipt.DisplayEarned - receipt.DisplayExpense != receipt.DisplayNet)
                    throw new InvalidOperationException("표시 숫자 항등식 실패");
                var loaded = new ScoreReceipt(JsonUtility.FromJson<MissionScore>(JsonUtility.ToJson(score)));
                if (loaded.EarnedText != receipt.EarnedText || loaded.ExpenseText != receipt.ExpenseText || loaded.NetText != receipt.NetText || loaded.Negative != receipt.Negative)
                    throw new InvalidOperationException("영수증 저장 왕복 실패");
                count++; if (receipt.Negative) negatives++;
            }
            var random = new System.Random(971);
            for (int i = 0; i < 512; i++)
                Check(Make((float)random.NextDouble() * 40000f, .5f + (float)random.NextDouble() * 3f,
                    (float)random.NextDouble() * 12000f, (float)random.NextDouble() * 30000f,
                    (float)random.NextDouble() * 10000f, (float)random.NextDouble() * 25000f, (float)random.NextDouble() * 80000f));
            MissionScore capped = Make(10000f, 1.2f, 100f, 0f, 0f, 0f, 0f);
            Check(capped);
            if (Math.Abs(new ScoreReceipt(capped).Expense - 100f) > .01f) throw new InvalidOperationException("상한 전 물값/비용을 다시 더했습니다.");
            Check(Make(0f, 1f, .25f, 0f, 0f, 0f, 0f)); // a negative fraction must stay visibly negative
            Check(Make(0f, 1f, 0f, 0f, 0f, 0f, 0f));
            var corrupt = capped; corrupt.NetTotal += 10f;
            if (ScoreReceipt.CheckIdentity(corrupt, out _)) throw new InvalidOperationException("틀린 NetTotal 대조군을 못 잡았습니다.");
            Debug.Log($"[영수증 프로브] {count}건 항등식/표시/점수 직렬화 왕복 통과 · 음수 {negatives}건 · 손상 대조군 검출");
            ShellProbes.RunSaveRoundtrip();
            ShellProbes.RunShellFlow();
        }

        private static MissionScore Make(float performance, float multiplier, float capCost, float crew, float truck, float asset, float land)
        {
            // Use the production score constructor; the fixture does not copy its NetTotal rule.
            ConstructorInfo ctor = typeof(MissionScore).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
            var values = new Dictionary<string, float>
            {
                ["suppressedPoints"] = performance, ["multiplier"] = multiplier, ["scaleCost"] = capCost,
                ["scaleCostBeforeCap"] = 1000000f, ["waterCost"] = 500000f, ["dozerHireCost"] = 250000f, ["sortieCost"] = 250000f,
                ["crewDeathPenalty"] = crew, ["truckLossPenalty"] = truck, ["assetLossPenalty"] = asset, ["lostPenaltyBeforeCap"] = land,
            };
            object[] args = ctor.GetParameters().Select(p => p.ParameterType == typeof(int) ? (object)0 : values.TryGetValue(p.Name, out float value) ? (object)value : 0f).ToArray();
            return (MissionScore)ctor.Invoke(args);
        }
    }
}
