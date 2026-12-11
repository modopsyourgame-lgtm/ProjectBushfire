using Bushfire.Game;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private VillageFacilityKind? villageFacilityPlacement;
        private string villagePlacementRefusal;

        private void BeginVillageFacilityPlacement(VillageFacilityKind kind)
        {
            CloseShop();
            SetHudOrder(HudOrder.None);
            villageFacilityPlacement = kind;
            villagePlacementRefusal = null;
            ShowShellToast("시설을 놓을 빈 땅을 고르세요. Esc로 취소.");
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
