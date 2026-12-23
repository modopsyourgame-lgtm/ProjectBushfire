using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 급수차(2026-12-23 · 사람 결정 · 브랜치 claude/supply-click). 불에는 안 쏘고 물 대주기만 한다.
    ///   · 멈춰 선 급수차 30m 안에서 쏘는 차에 호스를 3대까지 잇는다 — 사다리차(대주기 명단)가 먼저, 그다음 일반 소방차(한 대에 초당 600L까지).
    ///   · 우클릭으로 사다리차 · 일반 소방차를 찍으면 그 차 곁으로 가서 대주고 따라간다. 불난 건물 · 땅을 찍으면 그 근처에 서서 위 규칙대로.
    ///   · 소화전 자동 연결 · 물이 0이면 소화전이나 기지 · 근처에 불이 없으면 기지 — 일반 소방차 규칙 그대로. 도로로만 다니고 속도도 같다.
    /// 물 12,000L(물탱크 업그레이드는 안 붙는다) · 몸 길이 10m.
    /// </summary>
    public sealed class WaterTender : FireTruck
    {
        /// <summary>지금 호스를 이어 물을 받는 일반 소방차(틱마다 <see cref="UnitManager"/>가 정한다 · 저장 안 함). 사다리차는 대주기 명단으로 잇는다.</summary>
        internal readonly List<FireTruck> Served = new();

        /// <summary>지금 호스를 이은 일반 소방차(검사 · 화면용).</summary>
        public IReadOnlyList<FireTruck> ServedTrucks => Served;

        /// <summary>계기 — 일반 소방차에 넘긴 물(L · 사다리차 몫은 사다리차의 SuppliedLitres가 센다).</summary>
        public float LitresToTrucks { get; internal set; }

        public WaterTender(Vector2 startPosition, SimConfig config, System.Random rng,
                           IReadOnlyList<WaterPoint> waterPoints, RoadPathfinder pathfinder, int number,
                           Game.PlayerProfile profile = null, Game.FireStation homeGarage = null, Game.FireStation storageStation = null)
            : base(startPosition, config, rng, waterPoints, pathfinder, profile, homeGarage, storageStation)
        {
            Name = $"급수차 {number}";
            WaterCapacity = config.WaterTenderCapacity;
            Water = WaterCapacity;
        }

        public override float BodyLengthCells(SimConfig config) => config.WaterTenderLengthCells;
        public override float ParkSpacingCells(SimConfig config) => config.WaterTenderParkSpacingCells;
        public override bool IsSupplyingWater => base.IsSupplyingWater || Served.Count > 0;

        /// <summary>대주는 일반 소방차가 맡은 타는 건물(없으면 null).</summary>
        internal Building ServingFire
        {
            get
            {
                foreach (FireTruck q in Served)
                    if (q.BuildingJob is { } job) return job;
                return null;
            }
        }

        public override string StatusText => Lost ? "소실됨"
            : IsSupplyingWater ? $"물 대주는 중 {Water:F0}L"
            : IsHydrantFilling ? "소화전 급수 중"
            : base.StatusText;
    }
}
