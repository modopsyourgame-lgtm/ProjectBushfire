using System;
using System.Collections.Generic;
using System.Globalization;

namespace Bushfire.Game
{
    /// <summary>
    /// 세션의 「판을 넘어 유지되는 것」을 <b>항목별 문자열</b>로 읽는다 — 저장 왕복 검사(<c>Probe Save Roundtrip</c> ·
    /// <c>Probe Shell Flow</c>)와 빌드한 플레이어의 자체 검사(<c>-m1selftest</c>)가 같은 비교기를 쓴다.
    ///
    /// <b>저장 코드(<see cref="GameSession.Capture"/>)를 부르지 않는다.</b> 공개 getter로만 읽는다 — 저장 목록에 빠진 필드는
    /// 캡처에도 비교에도 안 들어가므로, 같은 코드로 비교하면 누락이 양쪽에 있어도 통과한다. 부동소수는 비트로 비교한다.
    /// 항목 이름에서 <c>파생.</c>으로 시작하는 것은 저장하지 않는 값이다(불러온 뒤 레벨 · 계절에서 다시 서는지 본다).
    /// </summary>
    public static class SessionSignature
    {
        /// <summary>부동소수를 비트 그대로 문자열로(0.1f가 왕복에서 조금이라도 달라지면 잡는다).</summary>
        public static string Bits(float v) => BitConverter.SingleToInt32Bits(v).ToString(CultureInfo.InvariantCulture);

        public static SortedDictionary<string, string> Of(GameSession s)
        {
            var d = new SortedDictionary<string, string>();
            PlayerProfile p = s.Profile;
            Mission m = s.Mission;

            d["포인트.보유"] = Bits(p.Points);
            d["포인트.누적"] = Bits(p.LifetimePoints);
            d["포인트.지출"] = Bits(p.SpentPoints);
            foreach (UpgradeKind kind in Enum.GetValues(typeof(UpgradeKind)))
                d["상점레벨." + kind] = p.LevelOf(kind).ToString();

            d["달력.연차"] = m.Season.Year.ToString();
            d["달력.계절"] = m.Season.Season.ToString();
            d["달력.경과분"] = Bits(m.Season.ElapsedGameMinutes);
            d["달력.판번호"] = m.MissionIndex.ToString();
            d["달력.단계"] = m.Phase.ToString();

            d["장부.판수"] = m.Ledger.Fires.ToString();
            d["장부.잃은땅"] = m.Ledger.LostCells.ToString();
            d["장부.순직"] = m.Ledger.CrewDeaths.ToString();
            d["장부.번돈"] = Bits(m.Ledger.EarnedPoints);
            d["장부.연초지출"] = Bits(m.Ledger.SpentAtOpen);
            foreach (UpgradeKind kind in Enum.GetValues(typeof(UpgradeKind)))
                d["장부.연초레벨." + kind] = m.Ledger.LevelAtOpen(kind).ToString();

            uint hash = 2166136261u;
            int count = 0;
            for (int y = 0; y < s.Grid.Height; y++)
                for (int x = 0; x < s.Grid.Width; x++)
                    if (s.Grid.IsFirebreak(x, y)) { hash = (hash ^ (uint)(y * s.Grid.Width + x)) * 16777619u; count++; }
            d["방화선.셀수"] = count.ToString();
            d["방화선.해시"] = hash.ToString();
            d["방화선.카운터"] = s.Grid.FirebreakCount.ToString();   // 마스크에서 다시 센 값 — 위와 같아야 한다

            d["지도.서명"] = s.Grid.MapSignature().ToString();

            // 파생값 — 저장하지 않지만 불러온 뒤 같아야 한다(레벨 · 계절에서 다시 서는지).
            d["파생.상점연차"] = p.CurrentYear.ToString();
            d["파생.소방차"] = s.Units.Trucks.Count.ToString();
            d["파생.대원분대"] = s.Units.Crews.Count.ToString();
            d["파생.항공기"] = s.Units.Aircraft.Count.ToString();
            d["파생.불도저"] = s.Units.Dozers.Count.ToString();
            d["파생.계획보존초"] = Bits(s.Units.PlanHoldSeconds);
            d["파생.대원방화선폭"] = s.Units.CrewFirebreakWidth.ToString();
            return d;
        }

        /// <summary>정산 중에 저장한 경우 불러올 때 다음 단계로 넘어가 단계 · 경과분 · 판 번호가 달라진다 — 그때 대 보는 「핵심」.</summary>
        private static readonly string[] CoreKeyPrefixes =
        {
            "포인트.", "상점레벨.", "달력.연차", "장부.", "방화선.", "지도.",
        };

        public static bool IsCore(string key)
        {
            foreach (string prefix in CoreKeyPrefixes)
                if (key.StartsWith(prefix, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>구매 직후에는 판 안의 유닛이 아직 구매 전 편성이다(「구매는 다음 화재부터 적용」). 그 넷은 그때 같지 않아도 된다.</summary>
        public static bool IsUnitCount(string key) =>
            key == "파생.소방차" || key == "파생.대원분대" || key == "파생.항공기" || key == "파생.불도저";

        /// <summary>두 서명의 항목별 차이. 비어 있으면 같다.</summary>
        public static List<string> Diff(SortedDictionary<string, string> a, SortedDictionary<string, string> b,
                                        bool coreOnly = false, Func<string, bool> skip = null)
        {
            var diffs = new List<string>();
            foreach (var pair in a)
            {
                if (coreOnly && !IsCore(pair.Key)) continue;
                if (skip != null && skip(pair.Key)) continue;
                b.TryGetValue(pair.Key, out string other);
                if (pair.Value != other) diffs.Add($"{pair.Key}: 저장 전 {pair.Value} / 불러온 뒤 {other ?? "(없음)"}");
            }
            foreach (var pair in b)
                if (!a.ContainsKey(pair.Key) && (!coreOnly || IsCore(pair.Key)) && (skip == null || !skip(pair.Key)))
                    diffs.Add($"{pair.Key}: 저장 전 (없음) / 불러온 뒤 {pair.Value}");
            return diffs;
        }

        /// <summary>불러온 세션의 유닛 편성이 그 프로필의 능력치와 같은가(판을 다시 세울 때 프로필에서 파생되는지). 같으면 null.</summary>
        public static string UnitsMatchProfile(GameSession s)
        {
            PlayerProfile p = s.Profile;
            int aircraft = p.LightHeliCount + p.MediumHeliCount + p.SeatCount + p.LatCount;
            if (s.Units.Trucks.Count != p.TruckCountFor(s.Config)) return $"소방차 {s.Units.Trucks.Count} ≠ 프로필 {p.TruckCountFor(s.Config)}";
            if (s.Units.Crews.Count != p.CrewSquadCount) return $"대원 분대 {s.Units.Crews.Count} ≠ 프로필 {p.CrewSquadCount}";
            if (s.Units.Dozers.Count != p.DozerCount) return $"불도저 {s.Units.Dozers.Count} ≠ 프로필 {p.DozerCount}";
            if (s.Units.Aircraft.Count != aircraft) return $"항공기 {s.Units.Aircraft.Count} ≠ 프로필 {aircraft}";
            return null;
        }
    }
}
