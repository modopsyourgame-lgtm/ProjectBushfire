using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Game
{
    /// <summary>
    /// 건물 화재 사건 하나의 정산(도시 화재 1단계 · 2026-12-12). 사건이 끝나는 순간(사건 건물이 모두 꺼지거나 무너짐) 한 번 만든다.
    /// 받은 포인트 = 끈 건물 × <see cref="SimConfig.BuildingExtinguishPoints"/> − 무너진 건물 × <see cref="SimConfig.BuildingCollapsePenalty"/>
    /// (값은 임시). 음수면 보유 포인트에는 0으로 들어간다 — 산불 판과 같다. 산불 정산(<see cref="FireSettlement"/>)과 달리 방치 계산이
    /// 없어 만드는 순간 확정이다. 영수증이 이것을 들고 있다. 저장하지 않는다(영수증은 세션 메모리에만 남는다).
    /// </summary>
    public sealed class BuildingSettlement
    {
        public int Number { get; }
        public string AreaName { get; }
        public bool FromWildfire { get; }
        public Vector2Int OriginCell { get; }

        /// <summary>끈 건물(서로 다른 건물 수 — 같은 건물을 두 번 꺼도 한 채).</summary>
        public int Extinguished { get; }

        /// <summary>지킨 건물 — 사건 건물 옆(번짐 거리 안)에 있었는데 끝까지 불이 안 붙은 건물.</summary>
        public int Protected { get; }

        public int Collapsed { get; }
        public float Earned { get; }
        public float Penalty { get; }
        public float Net => Earned - Penalty;

        /// <summary>보유 포인트에 실제로 들어간 값(음수면 0).</summary>
        public float Credited => Mathf.Max(0f, Net);

        public int Year { get; }
        public string SeasonName { get; }
        public float DurationGameMinutes { get; }

        /// <summary>정산을 반영한 뒤의 누적 포인트.</summary>
        public float LifetimePointsAfter { get; internal set; }

        /// <summary>끈 건물 중 고층(24m 이상 · 보상 × <see cref="SimConfig.SuperTallExtinguishMultiplier"/> · 2026-12-20, 고층 정의는 2026-12-23).</summary>
        public int ExtinguishedHighRise { get; }

        public BuildingSettlement(BuildingIncident incident, SimConfig config, int year, string seasonName, float endedGameMinute,
                                  int extinguishedHighRise = 0)
        {
            Number = incident.Id;
            AreaName = incident.AreaName;
            FromWildfire = incident.FromWildfire;
            OriginCell = incident.OriginCell;
            Extinguished = incident.Extinguished;
            Protected = incident.Protected;
            Collapsed = incident.Collapsed;
            ExtinguishedHighRise = Mathf.Clamp(extinguishedHighRise, 0, Extinguished);
            Earned = (Extinguished - ExtinguishedHighRise + ExtinguishedHighRise * config.SuperTallExtinguishMultiplier) * config.BuildingExtinguishPoints;
            Penalty = Collapsed * config.BuildingCollapsePenalty;
            Year = year;
            SeasonName = seasonName;
            DurationGameMinutes = Mathf.Max(0f, endedGameMinute - incident.StartedGameMinute);
        }

        /// <summary>영수증 · 알림 제목 — 「건물 화재 · 주택가 진화 완료」(무너진 건물이 있으면 「정리」).</summary>
        public string Title => $"건물 화재 · {AreaName} {(Collapsed == 0 ? "진화 완료" : "정리")}";
    }
}
