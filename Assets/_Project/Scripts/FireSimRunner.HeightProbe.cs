using System;
using System.Collections;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyWargameHeight(Action<bool, string> check)
        {
            StartNewGame();
            HoldMission();
            profile.Earn(60000f);
            FireStation garage = session.GarageSites[0];
            bool bought = session.TryBuyGarage(garage.Cell, out _, allowDuringSeason: true);
            check(bought, "지표 부착 검사용 차고 구매");
            if (!bought) yield break;
            RebuildForNewFire();
            HoldMission();
            paused = true;

            // 움직이는 차량을 자연 지형 위에 둔 뒤 셀을 복사한다. 이후 입력은 F3/F5뿐이다.
            var truck = unitManager.Trucks[0];
            Vector2 center = garage.GarageBounds.center;
            Vector2 start = center + new Vector2(5.5f, 5.5f);
            truck.TeleportForTest(start);
            Vector2Int target = ToCell(start + Vector2.right * 4f);
            truck.OrderMove(target, new[] { target }, 0f);
            truck.Tick(.1f, grid, config);
            check(truck.Position != start && !truck.IsStored, "출동 중 지상 차량 표본이 이동함");
            SetCameraProbeView(center, 12f, 90f);
            var cells = new Cell[grid.Width * grid.Height];
            for (int z = 0; z < grid.Height; z++)
                for (int x = 0; x < grid.Width; x++) cells[z * grid.Width + x] = grid.GetCell(x, z);

            Keyboard keyboard = InputSystem.AddDevice<Keyboard>();
            var previous = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            void Press(Key key)
            {
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(key));
                InputSystem.Update();
                keyboard.MakeCurrent();
                HandleKeys();
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                InputSystem.Update();
            }
            try
            {
                Press(Key.F3);
                check(UsesFieldHud && showHudDebug, "실제 F3 입력으로 현장 진단 패널 열림");
                float[] stages = { .4f, .8f, .1f, .4f };
                for (int stage = 0; stage < stages.Length; stage++)
                {
                    if (stage > 0) Press(Key.F5);
                    float expected = stages[stage];
                    gridRenderer.Refresh();
                    float actual = config.TerrainExaggeration;
                    check(Mathf.Approximately(actual, expected), $"기본값과 F5 순환 {stage}회: {actual:F1} (기대 {expected:F1})");
                    string hud = DescribeView();
                    check(hud.Contains($"과장 {expected:F1}") &&
                        hud.Contains($"기울기 {viewCamera.transform.eulerAngles.x:F1}") && hud.Contains("회전 90"),
                        $"F3에 현재 과장·기울기·방위 표시: {hud}");
                    VerifyTerrainAttachments(garage, truck, expected, check);
                    int different = 0;
                    for (int z = 0; z < grid.Height; z++)
                        for (int x = 0; x < grid.Width; x++)
                            if (!cells[z * grid.Width + x].Equals(grid.GetCell(x, z))) different++;
                    check(different == 0, $"표시 과장 {expected:F1}에서 시뮬레이션 {cells.Length}셀의 모든 필드 비교: {different}셀 변경");
                }
            }
            finally
            {
                InputSystem.RemoveDevice(keyboard);
                InputSystem.settings.backgroundBehavior = previous;
            }
        }

        private void VerifyTerrainAttachments(FireStation garage, FireTruck truck, float expected, Action<bool, string> check)
        {
            // 실제 렌더 메시의 정점 세 개로 만든 평면을 세로로 관통한다. SurfaceHeightAtGrid와 독립된 기준이다.
            Mesh terrain = gridRenderer.TerrainMeshInstance;
            Vector3[] vertices = terrain.vertices;
            int[] triangles = terrain.triangles;
            float size = config.CellSizeMeters;
            float MeshHeight(Vector3 local)
            {
                float gx = Mathf.Clamp(local.x / size, 0f, grid.Width);
                float gz = Mathf.Clamp(local.z / size, 0f, grid.Height);
                int x = Mathf.Min((int)gx, grid.Width - 1), z = Mathf.Min((int)gz, grid.Height - 1);
                int i = (z * grid.Width + x) * 6 + (gz - z >= gx - x ? 0 : 3);
                var plane = new Plane(vertices[triangles[i]], vertices[triangles[i + 1]], vertices[triangles[i + 2]]);
                var ray = new Ray(new Vector3(gx * size, terrain.bounds.max.y + 10f, gz * size), Vector3.down);
                return plane.Raycast(ray, out float distance) ? ray.GetPoint(distance).y : float.NaN;
            }
            float meshError = 0f;
            for (int z = 1; z < grid.Height; z += 13)
                for (int x = 1; x < grid.Width; x += 13)
                {
                    float source = (grid.GetCell(x - 1, z - 1).elevation + grid.GetCell(x - 1, z).elevation +
                        grid.GetCell(x, z - 1).elevation + grid.GetCell(x, z).elevation) * .25f;
                    meshError = Mathf.Max(meshError, Mathf.Abs(vertices[z * (grid.Width + 1) + x].y - source * expected));
                }
            check(meshError < .002f, $"과장 {expected:F1} 원래 셀 고도와 실제 지형 메시의 최대 오차 {meshError:F4}m");

            int ribbons = 0, wrong = 0;
            foreach (var (_, mesh) in gridRenderer.OverlayLines.DebugMeshes())
            {
                if (mesh == null) continue;
                foreach (Vector3 v in mesh.vertices)
                {
                    float offset = v.y - MeshHeight(v);
                    // 모든 오버레이는 GroundBias + 소속 LayerStep만큼 띄운다.
                    if (offset < .59f || offset > 1.61f || float.IsNaN(offset)) wrong++;
                    ribbons++;
                }
            }
            check(ribbons > 0 && wrong == 0, $"과장 {expected:F1} 오버레이 정점 {ribbons}개 중 기존 층 높이를 벗어남 {wrong}개");

            float truckError = float.PositiveInfinity;
            foreach (var draw in gridRenderer.UnitModels.LastGroundDraws)
            {
                if (draw.unit != truck || draw.part != "몸통") continue;
                Vector3 bottom = gridRenderer.transform.InverseTransformPoint(draw.matrix.MultiplyPoint3x4(
                    new Vector3(0f, draw.mesh.bounds.min.y, 0f)));
                truckError = Mathf.Abs(bottom.y - MeshHeight(bottom));
                break;
            }
            check(truckError < .01f, $"과장 {expected:F1} 출동 중 차량 메시 바닥 오차 {truckError:F3}m");

            Vector2 c = garage.GarageBounds.center;
            Vector3 at = new(c.x * size, 0f, c.y * size);
            at.y = MeshHeight(at);
            bool GarageAt(float dy) => gridRenderer.GarageBuildingContainsRay(garage,
                new Ray(gridRenderer.transform.TransformPoint(at + Vector3.up * dy - Vector3.right * (10f * size)),
                    gridRenderer.transform.right));
            check(GarageAt(.05f) && !GarageAt(-.05f),
                $"과장 {expected:F1} 구매 차고 바닥은 지표 ±0.05m 수평 레이 사이");

            // 일반 렌더러와 같은 RebuildChunk가 산출한 나무 인스턴스의 바닥을 검사한다. 그루터기는 가운데가 원점인 원기둥,
            // 나무 모델(B2)은 바닥이 원점이다 — 모델 메시 자체도 원점 위로 떠 있으면 안 된다.
            var trees = gridRenderer.Trees;
            int middleX = grid.Width / 2, middleZ = grid.Height / 2;
            trees.BuildForTest(middleX - 16, middleZ - 16, middleX + 16, middleZ + 16, 1f);
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            object scratch = trees.GetType().GetField("scratch", fields)?.GetValue(trees);
            Array groups = scratch?.GetType().GetField("groups", fields)?.GetValue(scratch) as Array;
            int trunks = 0;
            float treeError = 0f, modelFloat = 0f;
            if (groups != null)
                foreach (var group in groups)
                {
                    if (group == null) continue;
                    Type type = group.GetType();
                    if (type.GetField("mesh", fields)?.GetValue(group) is not Mesh mesh) continue;
                    bool stump = mesh.name == "TreeTrunk";
                    var matrices = (Matrix4x4[])type.GetField("matrices", fields).GetValue(group);
                    int count = (int)type.GetField("count", fields).GetValue(group);
                    if (!stump && count > 0) modelFloat = Mathf.Max(modelFloat, mesh.bounds.min.y);
                    for (int i = 0; i < count; i++)
                    {
                        Vector3 bottom = gridRenderer.transform.InverseTransformPoint(matrices[i].MultiplyPoint3x4(
                            stump ? new Vector3(0f, mesh.bounds.min.y, 0f) : Vector3.zero));
                        treeError = Mathf.Max(treeError, Mathf.Abs(bottom.y - MeshHeight(bottom)));
                        trunks++;
                    }
                }
            check(trunks > 0 && treeError < .01f && modelFloat <= .02f,
                $"과장 {expected:F1} 나무 {trunks}그루 바닥 최대 오차 {treeError:F4}m · 모델 바닥 높이 {modelFloat:F3}(단위 높이)");
        }
    }
}
