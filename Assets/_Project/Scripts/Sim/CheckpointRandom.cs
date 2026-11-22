using System;

namespace Bushfire.Sim
{
    /// <summary>Mono System.Random의 감산 방식 상태. 알고리즘과 수열은 바꾸지 않고 저장 가능한 표면만 제공한다.</summary>
    [Serializable]
    public sealed class RandomState
    {
        public int[] values;
        public int index;
        public int partner;
    }

    /// <summary>
    /// Unity Mono의 시드형 System.Random과 같은 수열을 내는 체크포인트 난수.
    /// 기존 발화/비화의 난수 수열을 바꾸지 않고 프로세스 경계를 넘겨 이어간다.
    /// 호환성은 게임 밸런스 측정 대신 System.Random API별 수열 대조 프로브가 검증한다.
    /// </summary>
    public sealed class CheckpointRandom : Random
    {
        private const int Modulus = int.MaxValue;
        private readonly int[] values = new int[56];
        private int index;
        private int partner;

        public CheckpointRandom(int seed) : base(seed) => Reset(seed);

        public void Reset(int seed)
        {
            int subtraction = seed == int.MinValue ? int.MaxValue : Math.Abs(seed);
            int previous = 161803398 - subtraction;
            values[55] = previous;
            int current = 1;
            for (int i = 1; i < 55; i++)
            {
                int slot = (21 * i) % 55;
                values[slot] = current;
                current = previous - current;
                if (current < 0) current += Modulus;
                previous = values[slot];
            }
            for (int pass = 0; pass < 4; pass++)
                for (int i = 1; i < 56; i++)
                {
                    values[i] -= values[1 + (i + 30) % 55];
                    if (values[i] < 0) values[i] += Modulus;
                }
            values[0] = 0;
            index = 0;
            partner = 21;
        }

        private int Draw()
        {
            if (++index >= 56) index = 1;
            if (++partner >= 56) partner = 1;
            int result = values[index] - values[partner];
            if (result == Modulus) result--;
            if (result < 0) result += Modulus;
            values[index] = result;
            return result;
        }

        protected override double Sample() => Draw() * (1.0 / Modulus);
        public override int Next() => Draw();
        public override double NextDouble() => Sample();

        public override int Next(int maxValue)
        {
            if (maxValue < 0) throw new ArgumentOutOfRangeException(nameof(maxValue));
            return (int)(Sample() * maxValue);
        }

        public override int Next(int minValue, int maxValue)
        {
            if (minValue > maxValue) throw new ArgumentOutOfRangeException(nameof(minValue));
            long range = (long)maxValue - minValue;
            if (range <= int.MaxValue) return (int)(Sample() * range) + minValue;
            int result = Draw();
            if (Draw() % 2 == 0) result = -result;
            double large = result;
            large += int.MaxValue - 1;
            large /= 2.0 * (uint)int.MaxValue - 1;
            return (int)((long)(large * range) + minValue);
        }

        public override void NextBytes(byte[] buffer)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            for (int i = 0; i < buffer.Length; i++) buffer[i] = (byte)(Draw() % 256);
        }

        public RandomState ExportState() => new()
        {
            values = (int[])values.Clone(), index = index, partner = partner,
        };

        public static bool IsValid(RandomState state)
        {
            if (state?.values == null || state.values.Length != 56
                || state.index < 0 || state.index > 55 || state.partner < 0 || state.partner > 55) return false;
            bool nonzero = false;
            for (int i = 1; i < state.values.Length; i++)
            {
                if (state.values[i] < 0 || state.values[i] >= Modulus) return false;
                nonzero |= state.values[i] != 0;
            }
            return nonzero;
        }

        public void ImportState(RandomState state)
        {
            if (!IsValid(state)) throw new ArgumentException("저장된 난수 상태가 비정상이다.", nameof(state));
            Array.Copy(state.values, values, values.Length);
            index = state.index;
            partner = state.partner;
        }
    }
}
