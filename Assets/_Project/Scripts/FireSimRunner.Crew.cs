using System.Collections.Generic;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 소방차 대원 화면(2026-12-23 claude/crew-entry) — 「건물 진입」 버튼 · 단축키 N · 건물 클릭 · 카드 한 줄 · 알림 · 입구 자리.
    /// 규칙은 <see cref="UnitManager"/>(Units/UnitManager.Crew.cs) — 여기는 화면과 입력만.
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>「건물 진입」을 눌렀는데 맡은 불이 없다 — 다음 건물 클릭.</summary>
        private bool crewPickMode;
        private readonly List<FireTruck> crewSelection = new();

        internal bool CrewPicking => crewPickMode;

        /// <summary>고른 것이 모두 대원이 타는 소방차면 그 목록(아니면 빈 목록).</summary>
        private List<FireTruck> CrewSelection()
        {
            crewSelection.Clear();
            if (grid == null || !grid.CityControls) return crewSelection;
            foreach (Unit unit in unitManager.Selected)
            {
                if (unit is not FireTruck { HasCrew: true, Lost: false, IsStored: false, IsTraining: false } truck)
                {
                    crewSelection.Clear();
                    return crewSelection;
                }
                crewSelection.Add(truck);
            }
            return crewSelection;
        }

        /// <summary>버튼 · 단축키의 지금 모양 — 이름 · 단축키 칸 글씨(못 하면 까닭) · 눌림 · 가능.</summary>
        internal bool CrewButtonState(out string hotkey, out bool active, out bool enabled)
        {
            hotkey = "N";
            active = enabled = false;
            List<FireTruck> trucks = CrewSelection();
            if (trucks.Count == 0) return false;
            if (trucks.Exists(t => t.Crew.Committed || t.Crew.Resume >= 0))
            {
                hotkey = "N · 다시 눌러 나오기";
                active = enabled = true;
                return true;
            }
            FireTruck first = trucks.Find(t => t.Crew.Injured <= 0f);
            if (first == null)
            {
                hotkey = $"부상 · {unitManager.InjuryText(trucks[0].Crew.Injured)}";
                return true;
            }
            if (first.BuildingJob is { } job)
            {
                string refusal = unitManager.CrewRefusal(first, job);
                hotkey = refusal ?? "N";
                enabled = refusal == null;
                return true;
            }
            hotkey = crewPickMode ? "건물을 누르세요" : "N · 건물 클릭";
            active = crewPickMode;
            enabled = true;
            return true;
        }

        /// <summary>「건물 진입」 버튼 · N.</summary>
        internal void ToggleCrewEntry()
        {
            List<FireTruck> trucks = CrewSelection();
            if (trucks.Count == 0) { ShowShellToast("일반 소방차를 고르고 누르세요"); return; }
            if (crewPickMode) { crewPickMode = false; return; }
            if (trucks.Exists(t => t.Crew.Committed || t.Crew.Resume >= 0))
            {
                foreach (FireTruck truck in trucks) unitManager.CancelEntry(grid, truck);
                ShowShellToast("대원이 나옵니다");
                return;
            }
            var messages = new List<string>();
            bool any = false, needPick = false;
            foreach (FireTruck truck in trucks)
            {
                if (truck.BuildingJob is not { } job) { needPick |= truck.Crew.Injured <= 0f; continue; }
                any |= unitManager.OrderEnter(grid, truck, job, out string message);
                messages.Add(message);
            }
            if (!any && needPick)
            {
                SetHudOrder(HudOrder.None);
                crewPickMode = true;
                ShowShellToast("진입할 불난 건물을 누르세요 · 우클릭 · Esc 취소");
                return;
            }
            if (messages.Count > 0) ShowShellToast(string.Join(" / ", messages), error: !any);
        }

        internal void CancelCrewPick() => crewPickMode = false;

        /// <summary>건물 고르기 중 왼쪽 클릭 — 참이면 이 클릭을 썼다.</summary>
        internal bool TryHandleCrewClick(Vector2 point)
        {
            if (!crewPickMode) return false;
            crewPickMode = false;
            Vector2Int cell = ToCell(point);
            Building building = grid.Buildings?.AtCell(cell.x, cell.y);
            if (building is not { IsBurning: true } && grid.Buildings?.SecondAtCell(cell.x, cell.y) is { IsBurning: true } second) building = second;
            var messages = new List<string>();
            bool any = false;
            foreach (FireTruck truck in CrewSelection())
            {
                any |= unitManager.OrderEnter(grid, truck, building, out string message);
                messages.Add(message);
            }
            if (messages.Count > 0) ShowShellToast(string.Join(" / ", messages), error: !any);
            if (any) NotifyCommandIssued();
            return true;
        }

        /// <summary>카드 한 줄 — 「대원 탑승 / 분사 중 / 진입 중 / 부상 1:20」.</summary>
        internal string CrewText(FireTruck truck)
        {
            CrewTeam crew = truck.Crew;
            if (crew.Injured > 0f) return $"부상 {unitManager.InjuryText(crew.Injured)}";
            if (crew.Committed) return "진입 중";
            if (crew.Resume >= 0) return "재진입 대기";
            return crew.State is CrewState.Deploying or CrewState.Spraying ? "분사 중" : "대원 탑승";
        }

        /// <summary>틱마다(그리기 앞) — 입구 자리 함수 · 알림.</summary>
        private void RefreshCrew()
        {
            if (unitManager == null || grid == null) return;
            unitManager.DoorFinder ??= FindCrewDoor;
            if (crewPickMode && CrewSelection().Count == 0) crewPickMode = false;
            if (unitManager.CrewMessages.Count == 0) return;
            ShowShellToast(string.Join(" / ", unitManager.CrewMessages), error: true);
            unitManager.CrewMessages.Clear();
        }

        /// <summary>그려진 입구(기록된 문) 가운데 from에 가장 가까운 것.</summary>
        private Vector2? FindCrewDoor(Building building, Vector2 from) =>
            CityWalkways.TryDoor(grid, config, building.Id, from, gridRenderer.SurfaceHeightAtGrid, out Vector2 door) ? door : null;
    }
}
