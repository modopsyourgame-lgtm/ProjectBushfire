using System;
using System.Collections.Generic;

namespace Bushfire.Game
{
    /// <summary>「산 것」 한 줄 — 한 해 동안 품목 하나가 from → to 레벨로 올랐고 그 값어치가 얼마였나.</summary>
    [Serializable]
    public struct PurchaseLine
    {
        public UpgradeKind Kind;
        public string Name;
        public int FromLevel, ToLevel;

        /// <summary>from..to−1 레벨의 <c>ShopCatalog.PriceAt</c> 합. 실제로 낸 값과 같다(가격표가 그 해에 안 바뀌었다면).</summary>
        public int Cost;

        public PurchaseLine(UpgradeKind kind, string name, int fromLevel, int toLevel, int cost)
        {
            Kind = kind; Name = name; FromLevel = fromLevel; ToLevel = toLevel; Cost = cost;
        }
    }

    /// <summary>
    /// 한 해가 끝났을 때 한 해 결과 화면에 보이는 값. <see cref="YearLedger.Close"/>가 값 복사본으로 낸다 — 그 뒤 장부는
    /// 이미 새 해의 것이라 화면이 장부를 직접 읽으면 안 된다.
    /// </summary>
    [Serializable]
    public sealed class YearSummary
    {
        /// <summary>끝난 연차. 장부는 연차를 따로 들지 않고 닫는 순간의 <c>Season.Year</c>를 찍는다(이중 사실 방지).</summary>
        public int Year;

        /// <summary>불이 나서 정산까지 간 판 수. 불이 안 붙은 시작(phantom)은 안 센다.</summary>
        public int Fires;

        /// <summary>잃은 땅 — 판마다의 <c>MissionScore.LostCells</c> 합(발화점 둘레 반경 안, 건물 포함).</summary>
        public int LostCells;

        public int CrewDeaths;

        /// <summary>번 돈 — 판마다의 <c>MissionScore.Total</c> 합. <c>PlayerProfile.Earn</c>이 실제로 적립한 값과 같다(음수 판은 0).</summary>
        public float EarnedPoints;

        /// <summary>쓴 돈 — 그 해 <c>SpentPoints</c> 증가분. 「산 것」 가격 합과 검산한다.</summary>
        public float SpentPoints;

        public List<PurchaseLine> Purchases = new();
    }

    /// <summary>
    /// 한 해 장부 — <b>연차별 누계가 코드 어디에도 없어서</b> 한 해 결과 화면이 만들었다. <see cref="Mission"/>이 들고
    /// (판이 끝나는 순간과 연차가 오르는 순간을 둘 다 아는 곳이 거기뿐이다) 판이 끝날 때 <see cref="RecordFire"/>,
    /// 겨울이 끝나 새 해로 넘어갈 때 <see cref="Close"/>가 불린다.
    ///
    /// <b>「산 것」은 구매 로그가 아니라 연초 레벨과 연말 레벨의 차이로 낸다.</b> 레벨의 출처는 <c>PlayerProfile.levels</c>
    /// 하나뿐이어야 하고(로그를 따로 쌓으면 이중 사실이다), 상점 구매 호출 지점이 벤치에도 23곳 있다.
    ///
    /// <b>판 수는 <c>MissionIndex</c>가 아니라 정산 횟수다.</b> <c>MissionIndex</c>는 불이 안 붙은 시작(창이 닫혀 발화 대기 중
    /// 겨울로 넘어간 경우)과 개발용 시작(<c>BeginNextFire</c> 반복)에서도 오른다.
    /// </summary>
    public sealed class YearLedger
    {
        public int Fires { get; private set; }
        public int LostCells { get; private set; }
        public int CrewDeaths { get; private set; }
        public float EarnedPoints { get; private set; }

        private readonly Dictionary<UpgradeKind, int> levelsAtOpen = new();
        private float spentAtOpen;

        /// <summary>이 해를 열 때의 지출 누계. 한 해 지출 = 지금 <c>SpentPoints</c> − 이 값. (저장 왕복 비교기가 읽는다.)</summary>
        public float SpentAtOpen => spentAtOpen;

        /// <summary>이 해를 열 때의 품목 레벨(없으면 0). 「산 것」 = 닫을 때 레벨과의 차이. (저장 왕복 비교기가 읽는다.)</summary>
        public int LevelAtOpen(UpgradeKind kind) => levelsAtOpen.TryGetValue(kind, out int level) ? level : 0;

        /// <summary>새 해를 연다 — 카운터를 0으로 하고 지금 레벨 · 지출을 연초 값으로 붙든다. <paramref name="profile"/>이 null이면(벤치) 0으로 둔다.</summary>
        public void Open(PlayerProfile profile)
        {
            Fires = 0;
            LostCells = 0;
            CrewDeaths = 0;
            EarnedPoints = 0f;

            levelsAtOpen.Clear();
            spentAtOpen = profile != null ? profile.SpentPoints : 0f;
            if (profile == null) return;

            foreach (LevelEntry entry in profile.ExportLevels())
                levelsAtOpen[(UpgradeKind)entry.kind] = entry.level;
        }

        /// <summary>판 하나가 정산됐다. <b>정산 블록에서 한 번만</b> 부른다(<c>Mission.TickActive</c>의 <c>Earn</c> 바로 옆).</summary>
        public void RecordFire(in MissionScore score)
        {
            Fires++;
            LostCells += (int)Math.Round(score.LostCells);
            CrewDeaths += score.CrewDeaths;
            EarnedPoints += score.Total;
        }

        /// <summary>
        /// 건물 화재 사건 하나가 정산됐다(도시 화재 1단계) — 불 수에 하나를 더하고, 보유 포인트에 실제로 들어간 값(음수면 0)을 번 돈에 더한다.
        /// 잃은 땅 · 순직은 산불 판의 값이라 안 건드린다. 정산에서 한 번만 부른다(<c>GameSession.SettleBuildingIncident</c>).
        /// </summary>
        public void RecordBuildingIncident(float creditedPoints)
        {
            Fires++;
            EarnedPoints += Math.Max(0f, creditedPoints);
        }

        /// <summary>
        /// 한 해를 닫고 요약을 낸 뒤 새 해를 연다. <b>호출 순서가 규칙이다</b> — <c>Season.Advance()</c> 전에 불러야 한다
        /// (뒤에 부르면 연차가 N+1로 찍힌다). <paramref name="profile"/>이 null이어도 터지지 않는다(벤치).
        /// </summary>
        public YearSummary Close(int year, PlayerProfile profile)
        {
            var summary = new YearSummary
            {
                Year = year,
                Fires = Fires,
                LostCells = LostCells,
                CrewDeaths = CrewDeaths,
                EarnedPoints = EarnedPoints,
            };

            if (profile != null)
            {
                summary.SpentPoints = profile.SpentPoints - spentAtOpen;

                foreach (UpgradeKind kind in Enum.GetValues(typeof(UpgradeKind)))
                {
                    levelsAtOpen.TryGetValue(kind, out int from);
                    int to = profile.LevelOf(kind);
                    if (to <= from) continue;

                    ShopItem item = profile.Catalog != null ? profile.Catalog.Find(kind) : null;
                    int cost = 0;
                    for (int level = from; level < to; level++)
                        cost += item != null ? Math.Max(0, ShopCatalog.PriceAt(item, level)) : 0;

                    summary.Purchases.Add(new PurchaseLine(kind, item != null ? item.displayName : kind.ToString(), from, to, cost));
                }
            }

            Open(profile);
            return summary;
        }

        // ── 저장 · 불러오기 ─────────────────────────────────────────

        public LedgerState ExportState()
        {
            var state = new LedgerState
            {
                fires = Fires,
                lostCells = LostCells,
                crewDeaths = CrewDeaths,
                earnedPoints = EarnedPoints,
                spentAtOpen = spentAtOpen,
            };

            foreach (UpgradeKind kind in Enum.GetValues(typeof(UpgradeKind)))
                if (levelsAtOpen.TryGetValue(kind, out int level) && level > 0)
                    state.levelsAtOpen.Add(new LevelEntry { kind = (int)kind, name = kind.ToString(), level = level });
            return state;
        }

        private static float Sanitize(float v) =>
            float.IsNaN(v) || float.IsInfinity(v) ? 0f : Math.Max(0f, v);

        public void ImportState(LedgerState state)
        {
            Fires = Math.Max(0, state.fires);
            LostCells = Math.Max(0, state.lostCells);
            CrewDeaths = Math.Max(0, state.crewDeaths);
            EarnedPoints = Sanitize(state.earnedPoints);
            spentAtOpen = Sanitize(state.spentAtOpen);

            levelsAtOpen.Clear();
            if (state.levelsAtOpen == null) return;
            foreach (LevelEntry entry in state.levelsAtOpen)
                if (entry != null && Enum.IsDefined(typeof(UpgradeKind), entry.kind) && entry.level > 0)
                    levelsAtOpen[(UpgradeKind)entry.kind] = entry.level;
        }
    }
}
