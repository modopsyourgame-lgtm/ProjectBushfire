using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 소방차 대원(2026-12-23 claude/crew-entry · 사람 결정) — 내려서 호스로 끄기(모습만) · 「건물 진입」(팀마다 소방차 1대 몫) ·
    /// 세기 80에서 스스로 철수(30% 부상 · 죽지 않는다). 무너지기 전에 늘 나와 있다. 틱 · 상태의 주인은 여기 하나.
    /// </summary>
    public partial class UnitManager
    {
        /// <summary>건물 입구(기록된 문) 자리를 그리기 쪽에서 받는다 — 없으면 건물 바닥에서 가장 가까운 점.</summary>
        public System.Func<Building, Vector2, Vector2?> DoorFinder;
        /// <summary>화면에 띄울 대원 알림(러너가 비운다).</summary>
        public readonly List<string> CrewMessages = new();
        /// <summary>검사용 — 스스로 나온 팀 수 · 다친 팀 수.</summary>
        public int CrewRetreats { get; private set; }
        public int CrewInjuries { get; private set; }
        /// <summary>검사용 — 물을 채우고 돌아와 자동으로 다시 들어간 횟수.</summary>
        public int CrewResumes { get; private set; }
        /// <summary>검사 전용 — 끄면 뿌리는 차에서 안 내린다(4단계 전후 비교).</summary>
        public bool CrewDeployEnabled { get; set; } = true;

        private float RealSeconds(float seconds) => seconds * config.PlaybackRate;

        /// <summary>그 건물에 들어갔거나 들어가라는 명령을 받은 팀 수.</summary>
        public int CrewTeamsIn(Building b, FireTruck except = null)
        {
            int count = 0;
            foreach (FireTruck q in trucks)
                if (q != except && !q.Lost && q.Crew.Committed && q.Crew.BuildingId == b.Id) count++;
            return count;
        }

        /// <summary>그 건물 안에서 불까지 닿아 끄고 있는 팀 수(불 글씨 「진입 1/2 · 효과 +2」).</summary>
        public int CrewTeamsWorking(Building b)
        {
            int count = 0;
            foreach (FireTruck q in trucks)
                if (!q.Lost && q.Crew.Working && q.Crew.BuildingId == b.Id) count++;
            return count;
        }

        /// <summary>지금 그 건물에 들어가는 · 들어간 팀 수.</summary>
        public int CrewTeamsInside(Building b)
        {
            int count = 0;
            foreach (FireTruck q in trucks)
                if (!q.Lost && q.Crew.State is CrewState.Entering or CrewState.Inside && q.Crew.BuildingId == b.Id) count++;
            return count;
        }

        /// <summary>그 차가 그 건물에 못 들어가는 까닭(들어갈 수 있으면 null) — 버튼 · 클릭 · 검사가 같은 글을 읽는다.</summary>
        public string CrewRefusal(FireTruck truck, Building b)
        {
            if (truck == null || !truck.HasCrew || truck.Lost || truck.IsStored || truck.IsTraining) return "일반 소방차만 진입할 수 있음";
            if (truck.Crew.Injured > 0f) return $"부상 · {InjuryText(truck.Crew.Injured)}";
            if (b == null) return "불난 건물을 누르세요";
            if (b.State == BuildingState.Collapsed) return "무너진 건물은 안 됨";
            if (b.NoFire) return "주차 타워는 안 됨";
            if (!b.IsBurning) return "불난 건물이 아님";
            if (b.Intensity > config.CrewEntryMaxIntensity) return $"불이 너무 셈 ({config.CrewEntryMaxIntensity:F0} 이하)";
            return CrewTeamsIn(b, truck) >= config.CrewTeamsPerBuilding ? $"{config.CrewTeamsPerBuilding}팀 진입 중" : null;
        }

        /// <summary>1배속 남은 부상 시간 「m:ss」.</summary>
        public string InjuryText(float simSeconds)
        {
            int left = Mathf.CeilToInt(simSeconds / Mathf.Max(1e-3f, config.PlaybackRate));
            return $"{left / 60}:{left % 60:00}";
        }

        /// <summary>「건물 진입」 — 그 앞에 서 있으면 바로, 아니면 차를 그 건물 앞으로 보낸 뒤 들어간다.</summary>
        public bool OrderEnter(FireGrid grid, FireTruck truck, Building b, out string message)
        {
            message = CrewRefusal(truck, b);
            if (message != null) return false;
            CrewTeam crew = truck.Crew;
            if (crew.State is CrewState.Entering or CrewState.Inside && crew.BuildingId == b.Id) { message = $"{truck.Name}: 이미 진입 중"; return false; }
            bool near = truck.ShownOrderSpot == null && truck.Velocity.sqrMagnitude < 1e-8f && grid.ReachesBuilding(truck.Position, b, grid.SprayRangeCells(config));
            if (!near)
            {
                var spots = AllocateParkSpots(grid, new List<FireTruck> { truck }, b, default, 0f, grid.SprayRangeCells(config), null);
                if (!spots.TryGetValue(truck, out ParkSpot spot)) { message = "그 앞에 설 자리가 없음"; return false; }
                OrderTruckToBuilding(grid, truck, b, spot);
            }
            crew.BuildingId = b.Id;
            crew.EntryOrdered = true;
            crew.Working = false;
            message = near ? $"{truck.Name}: 대원 진입" : $"{truck.Name}: 건물 앞에 가서 진입";
            return true;
        }

        /// <summary>진입을 그만둔다(버튼을 다시 누름 · 다른 명령) — 안에 있으면 입구로 나와 탄다.</summary>
        public void CancelEntry(FireGrid grid, FireTruck truck)
        {
            if (truck == null || !truck.HasCrew) return;
            CrewTeam crew = truck.Crew;
            crew.EntryOrdered = false;
            crew.Resume = -1;
            if (crew.State is CrewState.Entering or CrewState.Inside) truck.Recall(grid);
        }

        private Building BuildingOf(FireGrid grid, int id) => grid.Buildings != null && id >= 0 && id < grid.Buildings.All.Count ? grid.Buildings.All[id] : null;

        /// <summary>
        /// 유닛 틱 <b>앞</b> — 지난 불 틱에 세기가 80에 닿은 팀은 나온다. 살수 뒤에 보면 그 틱의 살수가 80을 79.9로 깎아 놓아 철수가 안 걸린다.
        /// </summary>
        public void CheckCrewDanger(FireGrid grid)
        {
            if (!grid.CityControls || grid.Buildings == null) return;
            foreach (FireTruck truck in trucks)
            {
                CrewTeam crew = truck.Crew;
                if (truck.Lost || crew.State is not (CrewState.Entering or CrewState.Inside)) continue;
                Building b = BuildingOf(grid, crew.BuildingId);
                if (b is { IsBurning: true } && b.Intensity >= config.CrewExitIntensity) Retreat(grid, truck, b);
            }
        }

        /// <summary>유닛 틱 뒤 · 건물 불 틱 앞 — 대원 자리 · 상태 · 진입 효과.</summary>
        public void UpdateCrews(FireGrid grid, float dt)
        {
            if (!grid.CityControls || grid.Buildings == null) return;
            foreach (FireTruck truck in trucks)
            {
                CrewTeam crew = truck.Crew;
                if (truck.Lost) { crew.Reset(); crew.Resume = -1; crew.Injured = 0f; continue; }
                if (crew.Injured > 0f) crew.Injured = Mathf.Max(0f, crew.Injured - dt);   // 차고에 들어가도 낫는 시간은 같다
                if (truck.IsTraining) crew.Resume = -1;
                if (crew.Resume >= 0 && BuildingOf(grid, crew.Resume) is not { IsBurning: true }) crew.Resume = -1;
                if (truck.IsStored || truck.IsTraining) { crew.Reset(); continue; }   // 차고에서 채우는 중 — Resume은 남는다
                crew.Moving = false;
                crew.Working = false;
                TryResumeEntry(grid, truck);   // BuildingId를 바꿀 수 있다 — 아래 b보다 먼저(타 있던 팀은 b가 비어 「진입 취소」가 났다)
                Building b = BuildingOf(grid, crew.BuildingId);

                // 「건물 진입」 — 차가 닿으면(또는 그 앞에 서 있으면) 입구로 뛴다.
                if (crew.EntryOrdered && crew.State is not CrewState.Returning)
                {
                    if (b is not { IsBurning: true } || b.Intensity > config.CrewEntryMaxIntensity || crew.Injured > 0f)
                    {
                        CrewMessages.Add(b is { IsBurning: true } ? $"{truck.Name}: 불이 너무 셈 — 진입 취소" : $"{truck.Name}: 진입 취소");
                        crew.EntryOrdered = false;
                    }
                    else if (truck.ShownOrderSpot == null && truck.Velocity.sqrMagnitude < 1e-8f)
                    {
                        Vector2 door = DoorFinder?.Invoke(b, truck.Position) ?? b.NearestPoint(truck.Position);
                        if (Vector2.Distance(door, truck.Position) * config.CellSizeMeters > 60f)
                        {
                            CrewMessages.Add($"{truck.Name}: 문 앞까지 갈 수 없음 — 진입 취소");
                            crew.EntryOrdered = false;
                        }
                        else
                        {
                            if (crew.State == CrewState.Aboard) PlaceAtDoorSide(truck);
                            crew.State = CrewState.Entering;
                            crew.EntryOrdered = false;
                            crew.GoalA = door + Across(truck) * (.4f / config.CellSizeMeters);
                            crew.GoalB = door - Across(truck) * (.4f / config.CellSizeMeters);
                        }
                    }
                }

                switch (crew.State)
                {
                    case CrewState.Aboard:
                        if (!crew.EntryOrdered) TryDeploy(grid, truck);
                        break;

                    case CrewState.Deploying:
                    case CrewState.Spraying:
                    {
                        bool shooting = truck.SprayedThisTick && truck.LastSprayBuildingId == crew.BuildingId;
                        crew.IdleTimer = shooting ? 0f : crew.IdleTimer + dt;
                        if (b is not { IsBurning: true } || crew.Injured > 0f || crew.IdleTimer > 1f) { truck.Recall(grid); break; }
                        if (Walk(crew, dt) && crew.State == CrewState.Deploying) crew.State = CrewState.Spraying;
                        break;
                    }

                    case CrewState.Returning:
                    {
                        Vector2 door = truck.Position + Across(truck) * (1.6f / config.CellSizeMeters);
                        crew.GoalA = door + Heading(truck) * (.6f / config.CellSizeMeters);
                        crew.GoalB = door - Heading(truck) * (.6f / config.CellSizeMeters);
                        crew.Timer += dt;
                        float limit = RealSeconds(crew.BoardFrom switch
                        {
                            1 => config.CrewExitBoardMaxSecondsLow,
                            2 => config.CrewExitBoardMaxSecondsHigh,
                            _ => config.CrewBoardMaxSeconds,
                        });
                        // 한 틱 반 여유 — 시뮬 틱(1배속 0.3초) 뒤 차가 움직이기 시작하는 틱까지 최대 시간 안에 들게.
                        if (Walk(crew, dt, config.CrewReturnRunMetersPerSecond) || crew.Timer >= limit - dt * 1.5f)
                        {
                            bool ordered = crew.EntryOrdered;
                            int building = crew.BuildingId;
                            crew.Reset();
                            if (ordered) { crew.EntryOrdered = true; crew.BuildingId = building; }
                        }
                        break;
                    }

                    case CrewState.Entering:
                        if (b is not { IsBurning: true }) { truck.Recall(grid); break; }
                        if (Walk(crew, dt)) { crew.State = CrewState.Inside; crew.Timer = 0f; }
                        break;

                    case CrewState.Inside:
                        if (b is not { IsBurning: true }) { truck.Recall(grid); break; }
                        crew.Timer += dt;
                        if (crew.Timer < RealSeconds(b.HighRise ? config.CrewEnterSecondsHigh : config.CrewEnterSecondsLow)) break;
                        crew.Working = true;
                        float power = config.CrewTeamPowerTrucks;
                        if (b.HighRise) grid.Buildings.AddFirePower(b, power);
                        else grid.Buildings.ApplyTruckSpray(b, truck.CrewSuppression(config, b, dt * config.FireTimeScale / 60f) * power);
                        break;
                }
            }
        }

        /// <summary>
        /// 물을 채우고 돌아온 차 — 그 불에 다시 뿌리기 시작했고 60 이하 · 빈자리가 있으면 「건물 진입」을 사람 대신 다시 건다.
        /// 60을 넘으면 밖에서 끄다가(내리기 규칙 그대로) 내려갈 때 들어간다.
        /// </summary>
        private void TryResumeEntry(FireGrid grid, FireTruck truck)
        {
            CrewTeam crew = truck.Crew;
            if (crew.Resume < 0 || crew.EntryOrdered || crew.Injured > 0f ||
                crew.State is not (CrewState.Aboard or CrewState.Deploying or CrewState.Spraying) ||
                !truck.SprayedThisTick || truck.LastSprayBuildingId != crew.Resume || truck.Velocity.sqrMagnitude > 1e-8f) return;
            Building b = BuildingOf(grid, crew.Resume);
            if (b is not { IsBurning: true } || b.Intensity > config.CrewEntryMaxIntensity || CrewTeamsIn(b, truck) >= config.CrewTeamsPerBuilding) return;
            crew.BuildingId = b.Id;
            crew.EntryOrdered = true;
            crew.Resume = -1;
            CrewResumes++;
        }

        private void Retreat(FireGrid grid, FireTruck truck, Building b)
        {
            truck.Crew.Resume = -1;
            truck.Recall(grid);
            CrewRetreats++;
            CrewMessages.Add("대원 철수 · 불이 너무 셈");
            if (!grid.Buildings.CrewRoll(config.CrewInjuryChance)) return;
            truck.Crew.Injured = RealSeconds(config.CrewInjurySeconds);
            CrewInjuries++;
            CrewMessages.Add($"대원 부상 · {truck.Name}");
        }

        private static Vector2 Heading(FireTruck truck) => truck.Heading.sqrMagnitude > .5f ? truck.Heading.normalized : Vector2.up;
        private static Vector2 Across(FireTruck truck) { Vector2 h = Heading(truck); return new Vector2(h.y, -h.x); }

        private void PlaceAtDoorSide(FireTruck truck)
        {
            Vector2 side = truck.Position + Across(truck) * (1.6f / config.CellSizeMeters);
            truck.Crew.A = side + Heading(truck) * (.6f / config.CellSizeMeters);
            truck.Crew.B = side - Heading(truck) * (.6f / config.CellSizeMeters);
        }

        /// <summary>두 사람이 가는 곳으로 한 틱 — 둘 다 닿았으면 참.</summary>
        private bool Walk(CrewTeam crew, float dt, float metersPerSecond = 0f)
        {
            if (metersPerSecond <= 0f) metersPerSecond = config.CrewRunMetersPerSecond;
            float step = metersPerSecond / config.CellSizeMeters / Mathf.Max(1e-3f, config.PlaybackRate) * dt;
            Vector2 a = Vector2.MoveTowards(crew.A, crew.GoalA, step), b = Vector2.MoveTowards(crew.B, crew.GoalB, step);
            crew.Moving = (a - crew.A).sqrMagnitude > 1e-10f || (b - crew.B).sqrMagnitude > 1e-10f;
            crew.A = a;
            crew.B = b;
            return (a - crew.GoalA).sqrMagnitude < 1e-8f && (b - crew.GoalB).sqrMagnitude < 1e-8f;
        }

        /// <summary>건물 불 앞에 멈춰 쏘기 시작하면 내린다 — 대주기 · 급수만 하는 차는 안 내린다.</summary>
        private void TryDeploy(FireGrid grid, FireTruck truck)
        {
            CrewTeam crew = truck.Crew;
            if (!CrewDeployEnabled || crew.Injured > 0f || !truck.SprayedThisTick || truck.LastSprayBuildingId < 0 || truck.Velocity.sqrMagnitude > 1e-8f ||
                truck.SupplyLadder != null || truck.SupplyingTo != null || truck.AssignedLadder != null || truck.AssignedTruck != null) return;
            Building b = BuildingOf(grid, truck.LastSprayBuildingId);
            if (b is not { IsBurning: true }) return;
            crew.BuildingId = b.Id;
            PlaceAtDoorSide(truck);
            if (b.HighRise || !TryStandSpots(grid, truck, b, out Vector2 first, out Vector2 second))
            {
                // 고층 불 — 소방차에서 쏘고 대원은 차 옆에 선다(도로 바깥쪽).
                Vector2 across = Across(truck) * (2.4f / config.CellSizeMeters), ahead = Heading(truck) * (1.1f / config.CellSizeMeters);
                Vector2 side = RoadDepth(grid, truck.Position + across) <= RoadDepth(grid, truck.Position - across) ? truck.Position + across : truck.Position - across;
                first = side + ahead;
                second = side - ahead;
            }
            crew.GoalA = first;
            crew.GoalB = second;
            crew.IdleTimer = 0f;
            crew.State = CrewState.Deploying;
        }

        /// <summary>차도 안쪽이면 그 깊이(m), 차도 밖이면 0.</summary>
        private float RoadDepth(FireGrid grid, Vector2 p)
        {
            if (grid.City == null) return 0f;
            RoadGeometry.FieldOf(grid.City, config.CellSizeMeters).Sample(p, out float asphalt, out _);
            return Mathf.Max(0f, .3f - asphalt);
        }

        /// <summary>낮은 건물 불 — 차에서 15m 안 · 불에서 약 8m 앞의 보도 · 마당. 건물 · 차 · 다른 대원과 안 겹치고 차도 가운데를 피한다.</summary>
        private bool TryStandSpots(FireGrid grid, FireTruck truck, Building b, out Vector2 first, out Vector2 second)
        {
            float cell = config.CellSizeMeters, reach = config.CrewMaxFromTruckMeters / cell, before = config.CrewStandBeforeFireMeters / cell;
            Vector2 fire = b.NearestPoint(truck.Position);
            var taken = new List<Vector2>();
            foreach (FireTruck q in trucks)
                if (q != truck && q.Crew.Outside) { taken.Add(q.Crew.GoalA); taken.Add(q.Crew.GoalB); }
            var candidates = new List<(float Score, Vector2 P)>();
            float step = 1f / cell;
            int n = Mathf.CeilToInt(reach / step);
            for (int y = -n; y <= n; y++)
                for (int x = -n; x <= n; x++)
                {
                    Vector2 p = truck.Position + new Vector2(x, y) * step;
                    float fromTruck = Vector2.Distance(p, truck.Position);
                    if (fromTruck > reach || fromTruck < 3.5f / cell) continue;
                    Vector2Int c = Vector2Int.FloorToInt(p);
                    if (!grid.InBounds(c.x, c.y) || grid.IsWater(c.x, c.y) || grid.Buildings.AtCell(c.x, c.y) != null) continue;
                    float fromFire = Vector2.Distance(p, fire);
                    if (fromFire < 3f / cell) continue;
                    candidates.Add((Mathf.Abs(fromFire - before) * cell + .3f * fromTruck * cell + 4f * RoadDepth(grid, p), p));
                }
            candidates.Sort((a, c) => a.Score.CompareTo(c.Score));
            first = second = default;
            int found = 0;
            foreach (var (_, p) in candidates)
            {
                bool clear = grid.SightClear(p, fire, b) && (found == 0 || Vector2.Distance(p, first) * cell >= 1.6f);
                foreach (Vector2 other in taken) clear &= Vector2.Distance(p, other) * cell >= 1.4f;
                foreach (FireTruck q in AllGroundTrucks) clear &= q == truck || q.Lost || q.IsStored || Vector2.Distance(p, q.Position) * cell >= 4.5f;
                if (!clear) continue;
                if (found++ == 0) first = p;
                else { second = p; return true; }
            }
            return false;
        }

        // ── 저장 · 불러오기 ──
        internal List<Game.CrewRecord> CaptureCrews()
        {
            var list = new List<Game.CrewRecord>();
            for (int i = 0; i < trucks.Count; i++)
            {
                CrewTeam c = trucks[i].Crew;
                if (c.State == CrewState.Aboard && !c.EntryOrdered && c.Injured <= 0f && c.Resume < 0) continue;
                list.Add(new Game.CrewRecord
                {
                    truck = i, state = (int)c.State, building = c.BuildingId, ordered = c.EntryOrdered, injured = c.Injured,
                    timer = c.Timer, idle = c.IdleTimer, boardFrom = c.BoardFrom, resumePlusOne = c.Resume + 1, a = c.A, b = c.B, goalA = c.GoalA, goalB = c.GoalB,
                });
            }
            return list;
        }

        internal void RestoreCrews(List<Game.CrewRecord> records)
        {
            if (records == null) return;
            foreach (Game.CrewRecord r in records)
            {
                if (r == null || r.truck < 0 || r.truck >= trucks.Count || !System.Enum.IsDefined(typeof(CrewState), r.state)) continue;
                CrewTeam c = trucks[r.truck].Crew;
                c.State = (CrewState)r.state;
                c.BuildingId = r.building;
                c.EntryOrdered = r.ordered;
                c.Injured = Mathf.Max(0f, r.injured);
                c.Timer = r.timer;
                c.IdleTimer = r.idle;
                c.BoardFrom = r.boardFrom;
                c.Resume = r.resumePlusOne - 1;
                c.A = r.a;
                c.B = r.b;
                c.GoalA = r.goalA;
                c.GoalB = r.goalB;
            }
        }
    }
}
