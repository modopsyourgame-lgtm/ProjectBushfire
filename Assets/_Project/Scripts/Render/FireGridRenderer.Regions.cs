using System.Collections.Generic;
using Bushfire.Game;
using UnityEngine;

namespace Bushfire.Render
{
    public partial class FireGridRenderer
    {
        private const float LockedRegionBrightness = .52f;
        private static readonly Color32 RegionBorderColor = new(174, 181, 187, 255);
        private IReadOnlyList<RectInt> regionBounds;
        private int openRegions;
        internal int DrawnLockedRegionBorders { get; private set; }

        internal void SetRegions(RegionLayout layout, int openMask)
        {
            regionBounds = layout?.Bounds;
            openRegions = openMask;
        }

        private bool IsLockedRegion(int index) => (openRegions & (1 << index)) == 0;

        private void DrawRegionBorders()
        {
            DrawnLockedRegionBorders = 0;
            if (regionBounds == null) return;
            overlayLines.Layer(OverlayLines.LayerStation - 1);
            for (int i = 0; i < regionBounds.Count; i++)
            {
                if (!IsLockedRegion(i)) continue;
                RectInt bounds = regionBounds[i];
                overlayLines.AddRectOutline(RegionBorderColor, new Rect(bounds.position, bounds.size));
                DrawnLockedRegionBorders++;
            }
        }

        private void ShadeLockedRegions()
        {
            if (regionBounds == null) return;
            for (int i = 0; i < regionBounds.Count; i++)
            {
                if (!IsLockedRegion(i)) continue;
                RectInt bounds = regionBounds[i];
                for (int y = bounds.yMin; y < bounds.yMax; y++)
                for (int x = bounds.xMin; x < bounds.xMax; x++)
                {
                    int index = y * grid.Width + x;
                    Color32 color = buffer[index];
                    color.r = (byte)(color.r * LockedRegionBrightness);
                    color.g = (byte)(color.g * LockedRegionBrightness);
                    color.b = (byte)(color.b * LockedRegionBrightness);
                    buffer[index] = color;
                }
            }
        }
    }
}
