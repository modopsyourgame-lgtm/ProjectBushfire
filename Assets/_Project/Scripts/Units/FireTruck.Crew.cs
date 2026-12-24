using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>소방차 대원의 상태(2026-12-23 claude/crew-entry). 저장은 정수 — 끝에만 덧붙일 것.</summary>
    public enum CrewState { Aboard = 0, Deploying = 1, Spraying = 2, Returning = 3, Entering = 4, Inside = 5 }

    /// <summary>
    /// 일반 소방차의 대원 2명(2026-12-23 claude/crew-entry · 사람 결정). 건물 불 앞에서 쏘면 스스로 내려 호스로 끄는 모습(끄는 힘 · 물은 그대로),
    /// 「건물 진입」은 사람이 명령 — 안에서는 팀마다 소방차 1대 몫. 규칙은 <see cref="UnitManager.UpdateCrews"/>.
    /// </summary>
    public sealed class CrewTeam
    {
        public CrewState State { get; internal set; }
        /// <summary>두 사람 자리(격자 좌표) · 가는 곳.</summary>
        public Vector2 A { get; internal set; }
        public Vector2 B { get; internal set; }
        internal Vector2 GoalA, GoalB;
        /// <summary>뿌리러 내렸거나 들어가는 건물(없으면 −1).</summary>
        public int BuildingId { get; internal set; } = -1;
        /// <summary>「건물 진입」 명령 — 차가 그 앞까지 가는 중.</summary>
        public bool EntryOrdered { get; internal set; }
        /// <summary>
        /// 물이 떨어져 진입을 접었다 — 차가 같은 불로 돌아와 다시 뿌리면 자동으로 들어갈 건물(없으면 −1 · 2026-12-24).
        /// 사람 명령 · 버튼 · 부상 · 80 철수 · 불 꺼짐이면 잊는다. 차고에서 채우는 동안에는 <see cref="Reset"/>해도 남는다.
        /// </summary>
        public int Resume { get; internal set; } = -1;
        /// <summary>타러 오는 팀이 어디서 오나 — 0 밖 · 1 낮은 건물 안 · 2 고층 안(기다리는 최대 시간이 다르다 · 2026-12-24).</summary>
        internal int BoardFrom;
        /// <summary>안에 들어선 뒤 지난 시간 · 타러 돌아오는 시간 · 마지막으로 그 건물에 뿌린 뒤 지난 시간(시뮬 초).</summary>
        internal float Timer, IdleTimer;
        /// <summary>부상 — 남은 시뮬 초. 그동안 못 내리고 못 들어간다(차에서는 쏜다).</summary>
        public float Injured { get; internal set; }
        /// <summary>안에서 불까지 닿아 지금 끄는 힘을 보탠다.</summary>
        public bool Working { get; internal set; }
        /// <summary>지금 뛰는가(그리기 · 동작).</summary>
        public bool Moving { get; internal set; }

        public bool Outside => State is CrewState.Deploying or CrewState.Spraying or CrewState.Returning or CrewState.Entering;
        /// <summary>진입 중이던 팀이 물 때문에 나간다 — 돌아와 다시 들어가게 적는다.</summary>
        internal void RememberEntry()
        {
            if (!Committed || BuildingId < 0) return;
            Resume = BuildingId;
            EntryOrdered = false;
        }

        /// <summary>진입 명령을 받았거나 안에 있는 팀 — 건물당 팀 수를 센다.</summary>
        public bool Committed => EntryOrdered || State is CrewState.Entering or CrewState.Inside;

        internal void Reset()
        {
            State = CrewState.Aboard;
            BuildingId = -1;
            EntryOrdered = false;
            Timer = IdleTimer = 0f;
            BoardFrom = 0;
            Working = Moving = false;
        }
    }

    public partial class FireTruck
    {
        /// <summary>대원 2명이 타는 차 — 일반 소방차만(사다리차 · 급수차는 없다).</summary>
        public bool HasCrew => this is not LadderTruck && this is not WaterTender;
        public CrewTeam Crew { get; } = new();
        /// <summary>대원이 안에서 보태는 힘 — 소방차 1대가 뿌리는 것과 같다(물은 안 쓴다 · 2026-12-23).</summary>
        internal float CrewSuppression(SimConfig config, Building building, float gameMinutes) =>
            config.TruckBuildingSuppressionPerGameMinute * gameMinutes * TrainingWorkMultiplier * sprayRateMultiplier * SprayMultiplier(config, building);

        /// <summary>대원이 밖 · 안에 있는데 차가 떠나려 한다 — 대원을 부르고 탈 때까지(1배속 밖 1초 · 낮은 건물 안 3초 · 고층 안 5초) 서 있는다.</summary>
        protected virtual bool HoldInPlace(float dt, FireGrid grid, SimConfig config)
        {
            if (!HasCrew) return false;
            if (Water <= 0f && !HasWaterSupply && mode == Mode.Auto) Crew.RememberEntry();   // 내리기 전에 적는다 — 부르면 「진입 중」이 아니게 된다
            if (Crew.State == CrewState.Aboard) return false;
            if (mode == Mode.Evacuating) { Crew.Reset(); return false; }   // 대피는 안 기다린다
            if (!CrewWantsToLeave(grid, config)) return false;
            if (Crew.State != CrewState.Returning) Recall(grid);
            return true;
        }

        private bool CrewWantsToLeave(FireGrid grid, SimConfig config)
        {
            if (mode is Mode.PlayerMove or Mode.PlayerRefill or Mode.AutoRefill or Mode.ReturningToGarage or Mode.PreventiveSpray) return true;
            if (mode != Mode.Auto) return false;
            if (Water <= 0f && !HasWaterSupply) return true;   // 곧 급수하러 간다
            Building b = Crew.BuildingId >= 0 ? grid.Buildings?.All[Crew.BuildingId] : null;
            return b is not { IsBurning: true } || !grid.ReachesBuilding(Position, b, grid.SprayRangeCells(config));
        }

        /// <summary>대원을 차로 부른다 — 안에 있었으면 입구에서 나온다.</summary>
        internal void Recall(FireGrid grid)
        {
            CrewTeam crew = Crew;
            if (crew.State == CrewState.Aboard) return;
            if (crew.State == CrewState.Returning) return;
            crew.BoardFrom = 0;
            if (crew.State == CrewState.Inside)
            {
                crew.A = crew.GoalA;
                crew.B = crew.GoalB;
                crew.BoardFrom = crew.BuildingId >= 0 && grid.Buildings != null && grid.Buildings.All[crew.BuildingId].HighRise ? 2 : 1;
            }
            crew.State = CrewState.Returning;
            crew.Working = false;
            crew.Timer = 0f;
        }
    }
}
