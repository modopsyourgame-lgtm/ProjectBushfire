using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 건물 화재의 러너 쪽(도시 화재 1단계 · 2026-12-12) — 지도 위 세기 막대. 불꽃 · 연기는 렌더러가 산불과 같은 그리기로,
    /// 무너진 건물은 탄 색으로, 미니맵은 빨간 점으로 그린다. 새 모델 · 이펙트는 2단계다. docs/CITY_FIRE.md
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>건물 위 막대가 뜨는 높이(m) — 낮은 건물 · 고층. 초고층은 1단계에서 불이 안 난다.</summary>
        private const float BuildingBarLiftLow = 14f, BuildingBarLiftHigh = 34f;

        /// <summary>지금 화면에 그린 세기 막대 수(검사용).</summary>
        internal int DrawnBuildingFireBars { get; private set; }

        /// <summary>
        /// 타는 건물 위에 작은 빨간 막대 — 채운 길이가 불 세기(0~100)다. 화면 픽셀 그대로 그린다(지도 위 이름표와 같다).
        /// 화면 밖 · 카메라 뒤는 건너뛴다.
        /// </summary>
        private void DrawBuildingFireBars()
        {
            if (Event.current.type == EventType.Repaint) DrawnBuildingFireBars = 0;
            BuildingFires fires = session?.Buildings;
            if (fires == null || fires.BurningCount == 0 || viewCamera == null || gridRenderer == null ||
                Event.current.type != EventType.Repaint) return;

            float width = Mathf.Round(Mathf.Clamp(Screen.height * .03f, 22f, 48f));
            float height = Mathf.Round(Mathf.Clamp(Screen.height * .0055f, 4f, 8f));
            float size = config.CellSizeMeters;
            foreach (Building building in fires.All)
            {
                if (!building.IsBurning) continue;
                Vector2 c = building.Center;
                float lift = building.Height == BuildingHeight.Low ? BuildingBarLiftLow : BuildingBarLiftHigh;
                Vector3 world = gridRenderer.transform.TransformPoint(
                    new Vector3(c.x * size, gridRenderer.SurfaceHeightAtGrid(c.x, c.y) + lift, c.y * size));
                Vector3 screen = viewCamera.WorldToScreenPoint(world);
                if (screen.z <= 0f) continue;
                float x = screen.x, y = Screen.height - screen.y;
                if (x < -width || x > Screen.width + width || y < -height || y > Screen.height + height) continue;

                var back = new Rect(Mathf.Round(x - width * .5f) - 1f, Mathf.Round(y - height) - 1f, width + 2f, height + 2f);
                DrawFlat(back, HudBuildingFireBarBack);
                float fill = Mathf.Clamp01(building.Intensity / 100f) * width;
                if (fill >= .5f) DrawFlat(new Rect(back.x + 1f, back.y + 1f, Mathf.Max(1f, fill), height), HudBuildingFireBarFill);
                DrawnBuildingFireBars++;
            }
        }
    }
}
