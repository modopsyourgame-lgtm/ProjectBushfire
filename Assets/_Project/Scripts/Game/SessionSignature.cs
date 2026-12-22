using System;
using System.Collections.Generic;
using System.Globalization;
using System.Collections;
using System.Reflection;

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
            d["소방서.개수"] = p.Garages.Count.ToString();
            for (int i = 0; i < p.Garages.Count; i++)
                d[$"소방서.위치.{i + 1}"] = p.Garages[i].ToString();
            for (int truck = 0; truck < p.TruckCountFor(s.Config); truck++)
                d[$"소방차.배정.{truck + 1}"] = p.TruckStationOf(truck).ToString();
            foreach (int station in p.OwnedAirStationIds)
                d[$"항공기지.위치.{station}"] = p.AirStationCell(station).ToString();
            foreach (var kind in PlayerProfile.AircraftKinds)
                for (int ordinal = 0; ordinal < p.AircraftCount(kind); ordinal++)
                    d[$"항공기.배정.{kind}.{ordinal}"] = p.AircraftStationOf(kind, ordinal).ToString();

            d["달력.연차"] = m.Season.Year.ToString();
            d["달력.계절"] = m.Season.Season.ToString();
            d["달력.경과분"] = Bits(m.Season.ElapsedGameMinutes);
            d["달력.판번호"] = m.MissionIndex.ToString();
            d["달력.단계"] = m.Phase.ToString();
            d["달력.단계경과초"] = Bits(m.PhaseClockSeconds);
            d["달력.발화허가"] = m.IsArmed.ToString();
            d["난수.발화시드"] = s.IgnitionSeed.ToString(CultureInfo.InvariantCulture);
            AddFields(d, "난수.발화", m.ExportRandomState());
            AddFields(d, "난수.비화", s.Grid.ExportSpotRandomState());
            d["격자.시계"] = Bits(s.Grid.SimClock);
            d["격자.규모"] = Bits(s.Grid.FireScale);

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
            d["지도.시드"] = s.Config.Seed.ToString(CultureInfo.InvariantCulture);
            d["지도.폭"] = s.Grid.Width.ToString(CultureInfo.InvariantCulture);
            d["지도.높이"] = s.Grid.Height.ToString(CultureInfo.InvariantCulture);
            d["지도.종류"] = s.Grid.Kind.ToString();
            d["산불.열림"] = s.WildfireUnlocked ? "1" : "0";
            AddFields(d, "연말.미확인결과", m.LastYearSummary);

            if (m.Phase == MissionPhase.Report)
            {
                AddFields(d, "정산.점수", m.Score);
                AddFields(d, "정산.난이도", m.Difficulty);
                d["정산.통제"] = m.Contained.ToString();
                d["정산.통제시각"] = Bits(m.ContainedGameMinutes);
                d["정산.도달시각"] = Bits(m.ArrivalGameMinutes);
                d["정산.경과분"] = Bits(m.ReportGameMinutes);
                d["정산.통제율"] = Bits(m.ReportContainmentFraction);
                d["정산.발화X"] = m.IgnitionCell.x.ToString(CultureInfo.InvariantCulture);
                d["정산.발화Y"] = m.IgnitionCell.y.ToString(CultureInfo.InvariantCulture);
                d["정산.발화건수"] = m.IgnitionCount.ToString(CultureInfo.InvariantCulture);
                d["정산.규모"] = Bits(m.FireScale);
                d["정산.수익자"] = Bits(m.RevenueTimeScaleMinutes);
                d["정산.그림자사용"] = m.RevenueTimeScaleFromShadow.ToString();
            }

            // 파생값 — 저장하지 않지만 불러온 뒤 같아야 한다(레벨 · 계절에서 다시 서는지).
            d["파생.상점연차"] = p.CurrentYear.ToString();
            d["파생.소방차"] = s.Units.Trucks.Count.ToString();
            d["파생.대원분대"] = s.Units.Crews.Count.ToString();
            d["파생.항공기"] = s.Units.Aircraft.Count.ToString();
            d["파생.불도저"] = s.Units.Dozers.Count.ToString();
            d["파생.사다리차"] = s.Units.LadderTrucks.Count.ToString();
            d["파생.계획보존초"] = Bits(s.Units.PlanHoldSeconds);
            d["파생.대원방화선폭"] = s.Units.CrewFirebreakWidth.ToString();
            return d;
        }

        /// <summary>
        /// 저장 DTO를 읽지 않고 실제 공개 필드를 펼친다. 점수/난이도/연말 결과의 필드를 비교기에 손으로 복제하지 않아,
        /// 필드가 늘어도 그 항목이 비교에서 조용히 빠지지 않는다. 배열과 목록은 요소별로 비교한다.
        /// </summary>
        private static void AddFields(SortedDictionary<string, string> into, string path, object value)
        {
            if (value == null) { into[path] = "(없음)"; return; }
            if (value is float single) { into[path] = Bits(single); return; }
            if (value is double number) { into[path] = BitConverter.DoubleToInt64Bits(number).ToString(CultureInfo.InvariantCulture); return; }
            Type type = value.GetType();
            if (type.IsPrimitive || type.IsEnum || value is string)
            {
                into[path] = Convert.ToString(value, CultureInfo.InvariantCulture);
                return;
            }
            if (value is IList list)
            {
                into[path + ".개수"] = list.Count.ToString(CultureInfo.InvariantCulture);
                for (int i = 0; i < list.Count; i++) AddFields(into, path + "[" + i + "]", list[i]);
                return;
            }
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
                AddFields(into, path + "." + field.Name, field.GetValue(value));
        }

        /// <summary>형식 2는 Report도 그대로 복원한다. 옛 coreOnly 호출도 누락 없이 전 항목을 비교한다.</summary>
        public static bool IsCore(string key) => true;

        /// <summary>구매 직후에는 판 안의 유닛이 아직 구매 전 편성이다(「구매는 다음 화재부터 적용」). 그 넷은 그때 같지 않아도 된다.</summary>
        public static bool IsUnitCount(string key) =>
            key == "파생.소방차" || key == "파생.대원분대" || key == "파생.항공기" || key == "파생.불도저" || key == "파생.사다리차";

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
            int aircraft = 0;
            foreach (var kind in PlayerProfile.AircraftKinds)
                for (int ordinal = 0; ordinal < p.AircraftCount(kind); ordinal++)
                    if (!s.UsesAirBases || p.AircraftStationOf(kind, ordinal) != 0) aircraft++;
            if (s.Units.Trucks.Count != p.TruckCountFor(s.Config)) return $"소방차 {s.Units.Trucks.Count} ≠ 프로필 {p.TruckCountFor(s.Config)}";
            if (s.Units.Crews.Count != p.CrewSquadCount) return $"대원 분대 {s.Units.Crews.Count} ≠ 프로필 {p.CrewSquadCount}";
            if (s.Units.Dozers.Count != p.DozerCount) return $"불도저 {s.Units.Dozers.Count} ≠ 프로필 {p.DozerCount}";
            if (s.Units.Aircraft.Count != aircraft) return $"항공기 {s.Units.Aircraft.Count} ≠ 프로필 {aircraft}";
            return null;
        }
    }
}
