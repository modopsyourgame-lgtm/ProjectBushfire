namespace Bushfire
{
    /// <summary>
    /// 산불 시작 안내(도시 화재 1단계 · 2026-12-12). 옛 「새 구역이 열렸어요」 안내 자리를 그대로 쓴다 — 알림 하나와 안내 패널의 강조 줄 하나.
    /// 팁 끄기와 무관하게 보인다(<see cref="PlacementNotice.Essential"/>). docs/CITY_FIRE.md
    /// </summary>
    public partial class FireSimRunner
    {
        private const string WildfireStartGuidance = "이제 도시 밖 숲에서 산불이 나기 시작해요. 산불은 훨씬 크고 빨리 번져요.";

        /// <summary>안내 패널에 산불 시작 줄을 띄운다. 알림 기록을 비울 때(<c>ClearIncidentMessages</c>) 같이 내린다.</summary>
        private bool wildfireGuidance;

        /// <summary>산불이 처음 열렸다 — 알림 하나와 안내 패널 줄. 팁 끄기와 무관하게 보인다.</summary>
        private void OnWildfireStarted()
        {
            wildfireGuidance = true;
            placementNotices.Add(new PlacementNotice
            {
                Text = WildfireStartGuidance,
                Station = -1,
                Essential = true,
                VisibleUntil = UnityEngine.Time.realtimeSinceStartupAsDouble + ReceiptToastSeconds,
            });
            unreadNotices++;
            GuideChanged();
            UnityEngine.Debug.Log("[산불 시작] 항공 장비를 갖춰 숲 산불이 열렸다");
        }
    }
}
