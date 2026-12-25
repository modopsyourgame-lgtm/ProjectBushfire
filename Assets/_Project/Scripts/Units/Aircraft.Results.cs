using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 산불 투하 결과(2026-12-26 · claude/aircraft-power) — 투하 글씨와 장비 카드가 읽는다. 시뮬은 이 값을 읽지 않는다.
    /// 헬기는 한 번 부을 때마다, 선 투하는 그은 한 구간이 끝날 때 한 번 합계로 낸다.
    /// </summary>
    public partial class Aircraft
    {
        /// <summary>투하 한 번의 결과. Serial은 결과가 날 때마다 오른다(0 = 아직 없음). Point는 물을 맞은 불 칸들의 가운데(칸 좌표).</summary>
        public readonly struct AirResult
        {
            public readonly int Serial, Hit, Out;
            public readonly Vector2 Point;
            public AirResult(int serial, int hit, int cellsOut, Vector2 point) { Serial = serial; Hit = hit; Out = cellsOut; Point = point; }
        }

        public AirResult LastAirResult { get; private set; }
        /// <summary>이번 산불에서 이 기체가 끈 칸. 산불이 다 꺼진 뒤 다음 산불이 붙으면 0부터 다시 센다.</summary>
        public int WildfireCellsOut { get; private set; }
        private bool wildfireOver;
        private int passHit, passOut;
        private Vector2 passSum;

        private void NoteAirHits((int hit, int extinguished) drop, Vector2 at)
        {
            passHit += drop.hit;
            passOut += drop.extinguished;
            passSum += at * drop.hit;
            WildfireCellsOut += drop.extinguished;
        }

        private void EndAirPass()
        {
            if (passHit > 0) LastAirResult = new AirResult(LastAirResult.Serial + 1, passHit, passOut, passSum / passHit);
            passHit = passOut = 0;
            passSum = Vector2.zero;
        }

        private void TrackWildfire(FireGrid grid)
        {
            if (grid.BurningCount <= 0) wildfireOver = true;
            else if (wildfireOver) { wildfireOver = false; WildfireCellsOut = 0; }
        }
    }
}
