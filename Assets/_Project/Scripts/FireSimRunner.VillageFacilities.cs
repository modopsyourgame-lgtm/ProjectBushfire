using Bushfire.Game;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private VillageFacilityKind? villageFacilityPlacement;
        private string villagePlacementRefusal;

        private void DrawVillageFacilityShop(Rect area)
        {
            Rect row = new(area.x, area.y, area.width, EquipmentCardHeight);
            DrawVillageFacilityCard(HudColumn(row, 0, 2), VillageFacilityKind.Sprinkler,
                $"반경 {config.SprinklerRadius}칸의 여름 지표를 적십니다.");
            DrawVillageFacilityCard(HudColumn(row, 1, 2), VillageFacilityKind.WaterTank,
                "소방차가 와서 물을 채웁니다.");
        }

        private void DrawVillageFacilityCard(Rect card, VillageFacilityKind kind, string description)
        {
            GUI.Box(card, GUIContent.none);
            Rect body = HudInset(card, 8f);
            int count = session.VillageFacilityCount(kind);
            int limit = session.VillageFacilityLimit(kind);
            int price = session.VillageFacilityCost(kind);
            HudLabel(HudRow(body, 0f), GameSession.VillageFacilityName(kind));
            HudLabel(HudRow(body, 27f), description);
            HudLabel(HudRow(body, 54f), $"{price:N0}점 · 설치 {count}/{limit}");
            bool affordable = profile.Points >= price;
            string label = count >= limit ? "최대 설치" : affordable ? "위치 고르기" : "포인트 부족";
            if (HudButton(HudRow(body, 85f), label, affordable && count < limit))
                BeginVillageFacilityPlacement(kind);
        }

        private void BeginVillageFacilityPlacement(VillageFacilityKind kind)
        {
            CloseShop();
            SetHudOrder(HudOrder.None);
            villageFacilityPlacement = kind;
            villagePlacementRefusal = null;
            ShowShellToast("마을 근처의 설치 위치를 고르세요. Esc로 취소.");
        }

        private void HandleVillageFacilityPlacement(Mouse mouse, bool onGround, Vector2Int cell)
        {
            if (mouse.rightButton.wasPressedThisFrame)
            {
                CancelVillageFacilityPlacement();
                return;
            }
            if (!onGround) return;

            VillageFacilityKind kind = villageFacilityPlacement.Value;
            string refusal = session.VillageFacilityRefusal(kind, cell);
            gridRenderer.VillageFacilityPreview = grid.InBounds(cell.x, cell.y) ? new VillageFacility(kind, cell) : null;
            gridRenderer.VillageFacilityPreviewAllowed = refusal == null;
            if (villagePlacementRefusal != refusal)
            {
                villagePlacementRefusal = refusal;
                ShowShellToast(refusal ?? $"{GameSession.VillageFacilityName(kind)} 설치 · 왼쪽 클릭", error: refusal != null);
            }
            if (!mouse.leftButton.wasPressedThisFrame) return;

            bool installed = session.TryInstallVillageFacility(kind, cell, out string message);
            if (installed)
            {
                CancelVillageFacilityPlacement();
                AdvanceWinterTutorial(WinterTutorialStep.PlaceFacility);
            }
            ShowShellToast(message, error: !installed);
        }

        private bool CancelVillageFacilityPlacement()
        {
            if (!villageFacilityPlacement.HasValue) return false;
            villageFacilityPlacement = null;
            villagePlacementRefusal = null;
            gridRenderer.VillageFacilityPreview = null;
            return true;
        }
    }
}
