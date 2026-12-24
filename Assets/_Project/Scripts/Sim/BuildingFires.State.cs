using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 건물 화재의 저장 상태(형식 7 · 도시 화재 1단계 · 2026-12-12). 건물 목록 자체는 지도에서 다시 만든다 — 여기에는
    /// 대조용 높이 등급 · 소화전 자리와 「바뀐 건물」(타는 · 무너진)만 담는다. 멀쩡하고 세기 0인 건물은 안 적는다.
    /// <c>JsonUtility</c>는 null 객체를 기본값으로 되살리므로 <see cref="present"/>로 「저장된 상태가 있나」를 가른다.
    /// </summary>
    [Serializable]
    public sealed class BuildingFiresState
    {
        /// <summary>참이면 도시 화재 세션이 쓴 상태다. 거짓(형식 6 이하 · 숲 규칙 세션) = 건물은 전부 멀쩡한 채로 새로 시작.</summary>
        public bool present;

        public int buildingCount;

        /// <summary>건물 id 순서의 높이 등급(<see cref="BuildingHeight"/> 정수) — 불러올 때 다시 만든 지도와 대 본다.</summary>
        public int[] heights = Array.Empty<int>();

        /// <summary>소화전 칸(격자 인덱스 · 지도 순서) — 불러올 때 다시 만든 지도와 대 본다. 숲 지도면 비었다.</summary>
        public int[] hydrants = Array.Empty<int>();

        public float elapsedGameMinutes;
        public RandomState random;
        /// <summary>대원 부상 주사위(2026-12-23 · 도시 쪽 새 흐름). 옛 저장은 없다 — 새로 시작한다.</summary>
        public RandomState crewRandom;
        public int nextIncidentId = 1;
        public int wildfireIncident = -1;
        public float pendingFirstFireMinutes = -1f;

        /// <summary>다음 무작위 건물 불이 붙을 달력과 무관한 게임분(−1 = 아직 안 정함 · 옛 저장). 불 빈도(2026-12-17).</summary>
        public float nextRandomDueMinutes = -1f;

        /// <summary>직전 무작위 발화들의 블록 번호(오래된 것부터). 옛 저장은 비어 있다.</summary>
        public int[] recentBlocks = Array.Empty<int>();

        /// <summary>직전 무작위 발화 시각들(게임분 · 오래된 것부터 · 최대 분당 상한 건수). 옛 저장은 비어 있다. 2026-12-17.</summary>
        public float[] recentIgnitionMinutes = Array.Empty<float>();

        /// <summary>마지막 고층 불 시각(게임분 · −1 = 사다리차 없음 · 옛 저장). 2026-12-23 · 형식 12.</summary>
        public float lastHighRiseMinutes = -1f;

        public int totalIgnited;
        public int totalExtinguished;
        public int totalCollapsed;
        public int randomIgnitions;
        public int spreadIgnitions;
        public int wildfireIgnitions;
        public int vegetationIgnitions;

        /// <summary>멀쩡(세기 0)이 아닌 건물 — 타는 건물과 무너진 건물.</summary>
        public List<BuildingRecord> changed = new();

        /// <summary>아직 안 끝난 사건.</summary>
        public List<BuildingIncidentState> incidents = new();
    }

    [Serializable]
    public sealed class BuildingRecord
    {
        public int id;

        /// <summary><see cref="BuildingState"/> 정수.</summary>
        public int state;

        public float intensity;
        public float minutesAtFull;
        public int incident = -1;

        /// <summary>불 난 층(1~). 0 = 옛 저장(형식 9 이하) — 1층으로 읽는다. 2026-12-20 사다리차.</summary>
        public int fireFloor;

        /// <summary>테스트 모드로 낸 불(2026-12-23 · 형식 12).</summary>
        public bool testFire;
    }

    [Serializable]
    public sealed class BuildingIncidentState
    {
        public int id;
        public int origin;
        public string areaName = "";
        public bool fromWildfire;
        public float startedGameMinute;
        public Vector2Int originCell;
        public int[] buildings = Array.Empty<int>();
        public int[] extinguished = Array.Empty<int>();
        public int[] collapsed = Array.Empty<int>();
    }

    public sealed partial class BuildingFires
    {
        /// <summary>저장 상태 — 바뀐 건물 · 안 끝난 사건 · 난수 · 누계. 고층 화재 선 투하 중복 시각(1.5시뮬초)은 안 담는다.</summary>
        public BuildingFiresState ExportState()
        {
            var state = new BuildingFiresState
            {
                present = true,
                buildingCount = buildings.Count,
                heights = HeightsOf(),
                hydrants = HydrantIndices(),
                elapsedGameMinutes = ElapsedGameMinutes,
                random = rng.ExportState(),
                crewRandom = crewRng.ExportState(),
                nextIncidentId = nextIncidentId,
                wildfireIncident = wildfireIncident,
                pendingFirstFireMinutes = pendingFirstFireMinutes,
                nextRandomDueMinutes = nextRandomDueMinutes,
                recentBlocks = recentBlocks.ToArray(),
                recentIgnitionMinutes = recentIgnitionMinutes.ToArray(),
                lastHighRiseMinutes = lastHighRiseMinutes,
                totalIgnited = TotalIgnited,
                totalExtinguished = TotalExtinguished,
                totalCollapsed = TotalCollapsed,
                randomIgnitions = RandomIgnitions,
                spreadIgnitions = SpreadIgnitions,
                wildfireIgnitions = WildfireIgnitions,
                vegetationIgnitions = VegetationIgnitions,
            };
            foreach (Building b in buildings)
            {
                if (b.State == BuildingState.Intact && b.Intensity <= 0f && b.MinutesAtFull <= 0f && b.Incident < 0) continue;
                state.changed.Add(new BuildingRecord
                {
                    id = b.Id, state = (int)b.State, intensity = b.Intensity, minutesAtFull = b.MinutesAtFull, incident = b.Incident,
                    fireFloor = b.IsBurning ? b.FireFloor : 0,
                    testFire = b.IsBurning && b.TestFire,
                });
            }
            var ids = new List<int>(active.Keys);
            ids.Sort();
            foreach (int id in ids)
            {
                BuildingIncident incident = active[id];
                state.incidents.Add(new BuildingIncidentState
                {
                    id = incident.Id,
                    origin = incident.Origin,
                    areaName = incident.AreaName ?? "",
                    fromWildfire = incident.FromWildfire,
                    startedGameMinute = incident.StartedGameMinute,
                    originCell = incident.OriginCell,
                    buildings = incident.Buildings.ToArray(),
                    extinguished = Sorted(incident.ExtinguishedIds),
                    collapsed = Sorted(incident.CollapsedIds),
                });
            }
            return state;
        }

        /// <summary>
        /// 저장 상태가 이 지도 · 이 건물 목록에 맞나. 맞으면 null, 아니면 이유. 불러오기가 현재 게임을 바꾸기 전에 부른다
        /// (다시 만든 지도의 건물 높이 · 소화전이 저장과 다르면 이어하기를 거부한다 — 지도 서명과 같은 자리).
        /// </summary>
        public string StateMismatch(BuildingFiresState state)
        {
            if (state == null || !state.present) return null;
            if (state.buildingCount != buildings.Count || state.heights == null || state.heights.Length != buildings.Count)
                return $"저장한 건물 수({state.buildingCount})가 이 빌드의 지도({buildings.Count})와 다르다.";
            for (int i = 0; i < buildings.Count; i++)
                if (state.heights[i] != (int)buildings[i].Height)
                    return $"저장한 건물 {i}의 높이 등급이 이 빌드의 지도와 다르다.";
            int[] hydrants = HydrantIndices();
            if (state.hydrants == null || state.hydrants.Length != hydrants.Length)
                return "저장한 소화전 수가 이 빌드의 지도와 다르다.";
            for (int i = 0; i < hydrants.Length; i++)
                if (state.hydrants[i] != hydrants[i]) return "저장한 소화전 자리가 이 빌드의 지도와 다르다.";
            if (!CheckpointRandom.IsValid(state.random)) return "저장한 건물 화재 난수 상태를 읽을 수 없다.";
            if (state.elapsedGameMinutes < 0f || state.nextIncidentId < 1) return "저장한 건물 화재 시계가 비정상이다.";

            var incidentIds = new HashSet<int>();
            foreach (BuildingIncidentState incident in state.incidents ?? new List<BuildingIncidentState>())
            {
                if (incident == null || incident.id < 1 || incident.id >= state.nextIncidentId || !incidentIds.Add(incident.id) ||
                    !InRange(incident.origin) || !AllInRange(incident.buildings) || !AllInRange(incident.extinguished) ||
                    !AllInRange(incident.collapsed))
                    return "저장한 건물 화재 사건이 비정상이다.";
            }
            if (state.wildfireIncident >= 0 && !incidentIds.Contains(state.wildfireIncident))
                return "저장한 산불 건물 사건이 없다.";

            var seen = new HashSet<int>();
            var burningIncidents = new HashSet<int>();
            foreach (BuildingRecord record in state.changed ?? new List<BuildingRecord>())
            {
                if (record == null || !InRange(record.id) || !seen.Add(record.id) || !Enum.IsDefined(typeof(BuildingState), record.state) ||
                    record.intensity < 0f || record.intensity > 100f || record.minutesAtFull < 0f || record.fireFloor < 0 || record.fireFloor > 200)
                    return "저장한 건물 상태가 비정상이다.";
                var s = (BuildingState)record.state;
                if (s == BuildingState.Burning)
                {
                    if (!incidentIds.Contains(record.incident) || buildings[record.id].NoFire)
                        return "타는 건물의 사건이 저장에 없다.";
                    burningIncidents.Add(record.incident);
                }
                else if (record.incident >= 0) return "타지 않는 건물에 사건이 걸려 있다.";
            }
            // 안 끝난 사건은 타는 건물이 하나는 있어야 한다(없으면 영영 정산되지 않는다).
            foreach (int id in incidentIds)
                if (!burningIncidents.Contains(id)) return "타는 건물이 없는 건물 화재 사건이 저장돼 있다.";
            return null;
        }

        /// <summary>저장 상태를 덮는다. <see cref="StateMismatch"/>가 null인 상태만 넘길 것(불러오기가 먼저 대 본다).</summary>
        public void ImportState(BuildingFiresState state)
        {
            if (state == null || !state.present) return;
            string mismatch = StateMismatch(state);
            if (mismatch != null) throw new InvalidOperationException(mismatch);

            foreach (Building b in buildings)
            {
                b.State = BuildingState.Intact;
                b.Intensity = 0f;
                b.MinutesAtFull = 0f;
                b.Incident = -1;
                b.FireFloor = 1;
                b.FirePower = b.PendingFirePower = 0f;
                b.PendingReduction = b.TrendPerGameMinute = 0f;
                b.LastLineDropSimTime = float.NegativeInfinity;
                b.RandomOrigin = false;
                b.TestFire = false;
            }
            burning.Clear();
            active.Clear();

            ElapsedGameMinutes = state.elapsedGameMinutes;
            rng.ImportState(state.random);
            if (CheckpointRandom.IsValid(state.crewRandom)) crewRng.ImportState(state.crewRandom);
            nextIncidentId = state.nextIncidentId;
            wildfireIncident = state.wildfireIncident;
            pendingFirstFireMinutes = state.pendingFirstFireMinutes;
            nextRandomDueMinutes = state.nextRandomDueMinutes;
            recentBlocks.Clear();
            if (state.recentBlocks != null) recentBlocks.AddRange(state.recentBlocks);
            recentIgnitionMinutes.Clear();
            if (state.recentIgnitionMinutes != null) recentIgnitionMinutes.AddRange(state.recentIgnitionMinutes);
            lastHighRiseMinutes = state.lastHighRiseMinutes;
            TotalIgnited = state.totalIgnited;
            TotalExtinguished = state.totalExtinguished;
            TotalCollapsed = state.totalCollapsed;
            RandomIgnitions = state.randomIgnitions;
            SpreadIgnitions = state.spreadIgnitions;
            WildfireIgnitions = state.wildfireIgnitions;
            VegetationIgnitions = state.vegetationIgnitions;

            foreach (BuildingIncidentState saved in state.incidents)
            {
                var incident = new BuildingIncident
                {
                    Id = saved.id,
                    Origin = saved.origin,
                    AreaName = string.IsNullOrEmpty(saved.areaName) ? AreaNameOf(buildings[saved.origin]) : saved.areaName,
                    FromWildfire = saved.fromWildfire,
                    StartedGameMinute = saved.startedGameMinute,
                    OriginCell = saved.originCell,
                };
                incident.Buildings.AddRange(saved.buildings);
                incident.ExtinguishedIds.UnionWith(saved.extinguished);
                incident.CollapsedIds.UnionWith(saved.collapsed);
                active.Add(incident.Id, incident);
            }
            foreach (BuildingRecord record in state.changed)
            {
                Building b = buildings[record.id];
                b.State = (BuildingState)record.state;
                b.Intensity = record.intensity;
                b.MinutesAtFull = record.minutesAtFull;
                b.Incident = record.incident;
                b.FireFloor = b.IsBurning ? Mathf.Max(1, record.fireFloor) : 1;
                b.TestFire = b.IsBurning && record.testFire;
                b.RandomOrigin = !b.TestFire && b.IsBurning && active.TryGetValue(b.Incident, out BuildingIncident owner) && !owner.FromWildfire && owner.Origin == b.Id;
                if (b.IsBurning) InsertSorted(burning, b.Id);
            }
        }

        private int[] HeightsOf()
        {
            var heights = new int[buildings.Count];
            for (int i = 0; i < buildings.Count; i++) heights[i] = (int)buildings[i].Height;
            return heights;
        }

        private int[] HydrantIndices()
        {
            if (city == null) return Array.Empty<int>();
            var indices = new int[city.Hydrants.Count];
            for (int i = 0; i < indices.Length; i++) indices[i] = city.Hydrants[i].y * grid.Width + city.Hydrants[i].x;
            return indices;
        }

        private bool InRange(int id) => id >= 0 && id < buildings.Count;

        private bool AllInRange(int[] ids)
        {
            if (ids == null) return false;
            foreach (int id in ids) if (!InRange(id)) return false;
            return true;
        }

        private static int[] Sorted(HashSet<int> set)
        {
            var list = new List<int>(set);
            list.Sort();
            return list.ToArray();
        }
    }
}
