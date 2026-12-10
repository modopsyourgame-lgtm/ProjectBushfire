using System.Collections.Generic;
using Bushfire.Game;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private const string RegionUnlockGuidance = "새 구역이 열렸어요. 이 구역엔 더 위험한 숲이 있어요.";
        private readonly List<int> regionGuidance = new();

        private void OnRegionUnlocked(int region)
        {
            regionGuidance.Add(region);
            placementNotices.Add(new PlacementNotice
            {
                Text = RegionUnlockGuidance,
                Station = -1,
                RegionUnlocked = true,
                VisibleUntil = Time.realtimeSinceStartupAsDouble + ReceiptToastSeconds,
            });
            unreadNotices++;
            GuideChanged();
        }

        private string RefuseLockedRegion()
        {
            ShowShellToast(GameSession.LockedRegionMessage, error: true);
            return GameSession.LockedRegionMessage;
        }
    }
}
