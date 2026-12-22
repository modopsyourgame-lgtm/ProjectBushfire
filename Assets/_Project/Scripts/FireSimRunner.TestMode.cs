using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 테스트 모드(2026-12-23 · 사람 결정) — 설정에서 켠다(새 게임은 끔 · 실행기는 켬). 건물을 왼쪽 더블클릭하면 그 건물에 세기 30의 불.
    /// 한 번 클릭(선택)과 더블 우클릭(직선 이동)은 그대로다.
    /// </summary>
    public partial class FireSimRunner
    {
        private float lastTestClickTime = -99f;
        private Vector2 lastTestClickScreen;
        private System.Random testFloorRng;

        /// <summary>계기 — 테스트 모드 더블클릭으로 낸 불 수.</summary>
        public int TestFiresStarted { get; private set; }

        private void TryTestModeClick(Vector2 screen)
        {
            if (!UserSettings.Current.testMode || session?.Buildings == null || stationCardOrderPending || pendingTransfer >= 0) return;
            bool isDouble = Time.unscaledTime - lastTestClickTime <= doubleClickSeconds &&
                            Vector2.Distance(screen, lastTestClickScreen) <= Mathf.Max(8f, dragThresholdPixels * 2f);
            lastTestClickTime = isDouble ? -99f : Time.unscaledTime;
            lastTestClickScreen = screen;
            if (!isDouble) return;
            Building building = BuildingAtScreen(screen);
            testFloorRng ??= new System.Random(System.Environment.TickCount);
            if (building != null && session.Buildings.IgniteTestMode(building, (float)testFloorRng.NextDouble())) TestFiresStarted++;
        }

        /// <summary>화면 점 아래의 건물 — 광선이 먼저 닿는 건물 상자(바닥 칸 × 그려지는 높이), 없으면 지면의 건물.</summary>
        public Building BuildingAtScreen(Vector2 screen)
        {
            if (session?.Buildings == null || viewCamera == null || gridRenderer == null) return null;
            Ray world = viewCamera.ScreenPointToRay(screen);
            Transform t = gridRenderer.transform;
            var local = new Ray(t.InverseTransformPoint(world.origin), t.InverseTransformDirection(world.direction));
            float cell = config.CellSizeMeters;
            Building best = null;
            float nearest = float.MaxValue;
            foreach (Building b in session.Buildings.All)
            {
                if (b.State == BuildingState.Collapsed) continue;
                Vector2 c = b.Center;
                float ground = gridRenderer.SurfaceHeightAtGrid(c.x, c.y);
                float height = Mathf.Max(3f, b.HeightMeters);
                foreach (RectInt r in b.Parts)
                {
                    var bounds = new Bounds();
                    bounds.SetMinMax(new Vector3(r.xMin * cell, ground - 1f, r.yMin * cell), new Vector3(r.xMax * cell, ground + height, r.yMax * cell));
                    if (bounds.IntersectRay(local, out float distance) && distance < nearest) { nearest = distance; best = b; }
                }
            }
            if (best != null) return best;
            return TryGetGridPoint(screen, out Vector2 point) ? session.Buildings.AtPoint(point) : null;
        }

        /// <summary>화면 왼쪽 위 구석의 작은 「테스트 모드」.</summary>
        private void DrawTestModeBadge()
        {
            if (!UserSettings.Current.testMode || Event.current.type != EventType.Repaint) return;
            EnsureHudStyles();
            var rect = new Rect(8f, Screen.height - 26f, 108f, 20f);
            HudBackground(rect, .8f);
            UiLabel(new Rect(rect.x + 8f, rect.y, rect.width - 8f, rect.height), "테스트 모드", UiYellow);   // 회색 글자는 안 보였다
        }
    }
}
