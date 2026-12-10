using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyBurnTools(Action<bool, string> check)
        {
            StartNewGame();
            paused = true;
            mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            check(TickOnce(config.TickInterval) == CalendarStep.EnterOffSeason, "겨울 계획 소각 도구 준비");
            var crew = unitManager.Crews[0];
            Vector2Int center = (from y in Enumerable.Range(8, grid.Height - 18)
                                 from x in Enumerable.Range(8, grid.Width - 18)
                                 let cell = new Vector2Int(x, y)
                                 where grid.CanPrescribedBurn(cell) && grid.CanPrescribedBurn(cell + Vector2Int.right * 5) &&
                                       grid.CanPrescribedBurn(cell + new Vector2Int(4, 4))
                                 orderby (cell - crew.CurrentCell).sqrMagnitude
                                 select cell).First();
            crew.Position = (Vector2)center + Vector2.one * .5f;
            unitManager.SelectOnly(crew);
            SetCameraProbeView((Vector2)center + Vector2.one * .5f, 22f, 0f);
            BeginPrescribedBurnOrder();
            Rect toolbar = PrescribedBurnToolsRect();
            check(toolbar.width > 0f && BlocksFieldHudPointer(toolbar.center), "도구 버튼을 열면 클릭이 지도로 새지 않는다");

            var mouse = InputSystem.AddDevice<Mouse>();
            var previousBackground = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            Vector2 ScreenAt(Vector2Int cell) => viewCamera.WorldToScreenPoint(CameraProbeGround((Vector2)cell + Vector2.one * .5f));
            try
            {
                ChangeBurnBrushRadius(12);
                yield return GarageMouseFrame(mouse, ScreenAt(center));
                check(burnBrushRadius == 5 && gridRenderer.PrescribedBurnCursor?.Radius == 5, "붓 반경은 5칸에서 멈추고 원을 표시");
                yield return CaptureM3Frame("burn-tools-brush", check);

                ChangeBurnBrushRadius(-12);
                yield return GarageClick(mouse, ScreenAt(center));
                Vector2Int[] brush = crew.PlannedCells.ToArray();
                check(burnBrushRadius == 1 && brush.Contains(center) && brush.Length is >= 1 and <= 5 &&
                    brush.All(cell => (cell - center).sqrMagnitude <= 1), "반경 1의 클릭으로 중심과 상하좌우만 추가");
                check(hudOrder == HudOrder.PrescribedBurn && gridRenderer.PrescribedBurnPreview == null,
                    "작업을 지정해도 도구는 계속 열리고 이전 획의 미리보기는 지워진다");

                Vector2Int from = center + new Vector2Int(3, 3);
                Vector2Int to = from + new Vector2Int(2, 1);
                var added = new List<Vector2Int>();
                foreach (Vector2Int cell in BurnRange(from, to).allPositionsWithin)
                    if (grid.CanPrescribedBurn(cell)) added.Add(cell);
                SetBurnTool(range: true, remove: false);
                yield return GarageMouseFrame(mouse, ScreenAt(from), MouseButton.Left);
                yield return GarageMouseFrame(mouse, ScreenAt(to), MouseButton.Left);
                check(gridRenderer.PrescribedBurnRange == new RectInt(from, new Vector2Int(3, 2)) &&
                    gridRenderer.PrescribedBurnCursor == null, "범위 드래그는 양 끝을 포함한 사각 미리보기를 그린다");
                yield return CaptureM3Frame("burn-tools-range", check);
                yield return GarageMouseFrame(mouse, ScreenAt(to));
                check(added.Count > 0 && crew.PlannedCells.SequenceEqual(brush.Concat(added)), "범위 추가가 이전 붓 계획을 보존한다");

                SetBurnTool(range: true, remove: true);
                yield return GarageMouseFrame(mouse, ScreenAt(to), MouseButton.Left);
                yield return GarageMouseFrame(mouse, ScreenAt(from), MouseButton.Left);
                check(gridRenderer.PrescribedBurnRemoving, "범위 빼기 미리보기는 제거 표시를 사용한다");
                yield return GarageMouseFrame(mouse, ScreenAt(from));
                check(crew.PlannedCells.SequenceEqual(brush), "역방향 범위 빼기로 사각 안의 계획만 제거");

                SetBurnTool(range: false, remove: true);
                yield return GarageClick(mouse, ScreenAt(center));
                check(!crew.HasPrescribedBurnPlan && hudOrder == HudOrder.PrescribedBurn, "붓 빼기로 나머지 계획 제거");
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = previousBackground;
            }
        }
    }
}
