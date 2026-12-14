using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>지도 종류. 숲(옛 생성기 — 벤치 · 기존 검사 · 형식 6 이하 저장) · 도시(게임). 저장에 정수로 들어간다 — 끝에만 추가.</summary>
    public enum MapKind { Forest = 0, City = 1 }

    /// <summary>건물 높이 등급. 저장에 정수로 들어간다 — 끝에만 추가.</summary>
    public enum BuildingHeight { Low = 0, High = 1, SuperTall = 2 }

    /// <summary>도시 지도의 구역(알림의 지역 이름 · 자연 발화 후보).</summary>
    public enum CityZone { Forest = 0, Residential = 1, Downtown = 2 }

    /// <summary>건물 한 채의 자리와 높이 등급 — 지도가 정한다(시드마다 같다). 불 상태는 건물 화재 시스템(<c>BuildingFires</c>)이 따로 든다.</summary>
    public readonly struct BuildingPlan
    {
        public readonly RectInt Footprint;
        public readonly BuildingHeight Height;

        public BuildingPlan(RectInt footprint, BuildingHeight height)
        {
            Footprint = footprint;
            Height = height;
        }
    }

    /// <summary>
    /// 도시 지도가 생성 때 정한 것 — 건물 목록 · 소화전 · 구역 반지름 · 기지 후보 목표점. <b>불변</b>이라 방치 그림자 격자와 그대로 나눠 쓴다.
    /// 숲 지도에는 없다(<see cref="FireGrid.City"/>가 null).
    /// </summary>
    public sealed class CityLayout
    {
        public Vector2 Center { get; }
        public float DowntownRadius { get; }
        public float Radius { get; }
        public IReadOnlyList<BuildingPlan> Buildings { get; }
        public IReadOnlyList<Vector2Int> Hydrants { get; }

        /// <summary>차고형 소방서 후보를 찾을 네 목표점(주택가 · 사분면마다 하나).</summary>
        public IReadOnlyList<Vector2> GarageTargets { get; }

        /// <summary>헬기장 후보를 찾을 세 목표점(도시 가장자리).</summary>
        public IReadOnlyList<Vector2> HelipadAnchors { get; }

        internal CityLayout(Vector2 center, float downtownRadius, float radius, List<BuildingPlan> buildings,
            List<Vector2Int> hydrants, List<Vector2> garageTargets, List<Vector2> helipadAnchors)
        {
            Center = center;
            DowntownRadius = downtownRadius;
            Radius = radius;
            Buildings = buildings;
            Hydrants = hydrants;
            GarageTargets = garageTargets;
            HelipadAnchors = helipadAnchors;
        }

        public float DistanceFromCenter(int x, int y) => Vector2.Distance(new Vector2(x + .5f, y + .5f), Center);

        public bool InCity(int x, int y) => DistanceFromCenter(x, y) <= Radius;

        public CityZone ZoneAt(int x, int y)
        {
            float distance = DistanceFromCenter(x, y);
            return distance <= DowntownRadius ? CityZone.Downtown : distance <= Radius ? CityZone.Residential : CityZone.Forest;
        }

        public static string ZoneName(CityZone zone) => zone switch
        {
            CityZone.Downtown => "도심",
            CityZone.Residential => "주택가",
            _ => "숲",
        };

        /// <summary>등급별 건물 수(낮음 · 고층 · 초고층).</summary>
        public (int low, int high, int superTall) CountByHeight()
        {
            int low = 0, high = 0, superTall = 0;
            foreach (BuildingPlan plan in Buildings)
            {
                if (plan.Height == BuildingHeight.SuperTall) superTall++;
                else if (plan.Height == BuildingHeight.High) high++;
                else low++;
            }
            return (low, high, superTall);
        }
    }
}
