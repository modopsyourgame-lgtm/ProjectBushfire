using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>자리 목록 캡처 한 줄 — 「이름 x y 확대 방위」.</summary>
        private readonly struct OsmSpot
        {
            public readonly string Name;
            public readonly Vector2 At;
            public readonly float Zoom, Yaw;

            public OsmSpot(string name, Vector2 at, float zoom, float yaw)
            {
                Name = name;
                At = at;
                Zoom = zoom;
                Yaw = yaw;
            }
        }

        /// <summary>
        /// 자리 목록 파일을 읽는다(UTF-8 · 빈 줄과 「#」 줄은 건너뜀 · 칸은 공백 · 탭). 못 읽은 줄은 <paramref name="problems"/>에 이유를 남기고 뺀다 —
        /// 조용히 빼면 「80곳을 줬는데 79장」의 이유를 결과 파일에서 못 찾는다. 숫자는 문화권과 무관하게 점(.) 소수다.
        /// </summary>
        private static List<OsmSpot> ReadOsmSpots(string path, List<string> problems)
        {
            var spots = new List<OsmSpot>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return spots;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 윈도우 파일 이름은 대소문자를 안 가린다 — 같은 이름이면 뒤 장이 앞 장을 덮는다
            char[] invalid = Path.GetInvalidFileNameChars();
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] part = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                bool Number(int index, out float value)
                {
                    value = 0f;
                    return index < part.Length &&
                           float.TryParse(part[index], NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                           !float.IsNaN(value) && !float.IsInfinity(value);
                }
                if (part.Length < 5 || !Number(1, out float x) || !Number(2, out float y) || !Number(3, out float zoom) || !Number(4, out float yaw))
                {
                    problems?.Add($"{i + 1}번째 줄을 못 읽음(「이름 x y 확대 방위」가 아니다): {line}");
                    continue;
                }
                string name = part[0];
                if (name.IndexOfAny(invalid) >= 0 || name == "." || name == "..")
                {
                    problems?.Add($"{i + 1}번째 줄 — 파일 이름으로 못 쓰는 이름: {name}");
                    continue;
                }
                if (!seen.Add(name))
                {
                    problems?.Add($"{i + 1}번째 줄 — 이름이 겹친다(앞 장을 덮는다): {name}");
                    continue;
                }
                spots.Add(new OsmSpot(name, new Vector2(x, y), zoom, yaw));
            }
            return spots;
        }

        /// <summary>
        /// 자리 목록 캡처의 시간 제한(초) — 기본 330초로는 80곳을 못 돈다(곳마다 기다림 2초 + 캡처). 120초(글자 준비 · 새 게임 · 첫 장 6초) + 곳마다 4초,
        /// 다만 기본 제한보다 짧아지지는 않는다. 감시 코루틴이 부른다 — 파일을 못 읽으면 기본값이다(그때는 검사 쪽이 ✘로 끝낸다).
        /// </summary>
        private static float OsmSpotShotsTimeoutSeconds()
        {
            int count = 0;
            try { count = ReadOsmSpots(CommandLineValue("-shotspots"), null).Count; }
            catch { /* 못 읽으면 기본 제한 */ }
            return Mathf.Max(330f, 120f + 4f * count);
        }

        /// <summary>
        /// 자리 목록 캡처(2026-12-19 · <c>-m1selftest city-osm-spots -shotspots &lt;파일&gt;</c>) — 캡처할 자리를 코드에 박지 않고 글 파일로 준다
        /// (자리를 바꿀 때마다 빌드를 다시 하지 않게). 파일 한 줄 = 「이름 x y 확대 방위」: x · y는 격자 칸(소수), 확대는 화면 세로에 보이는 칸 수(6 = 가장 가깝게),
        /// 방위는 도(0 = 북쪽이 위). 줄마다 저장 폴더에 「이름.png」 한 장.
        /// 시작은 <c>city-osm-access-shots</c>의 「후」와 같다 — 새 게임(<c>-citygen N</c>이 없으면 최신 생성기) · 그래픽 품질 보통(1) · 건물 불 끔 · 멈춤 · HUD 그대로.
        /// 첫 장은 6초 기다린다(주차장 진입로 계획이 첫 그리기에서 4초쯤 든다), 그 뒤는 2초(메시 · 진입로가 자리 잡을 때까지).
        /// 판정이 아니라 사람이 볼 그림이다(파일이 생겼는지만 센다).
        /// </summary>
        private IEnumerator VerifyOsmSpotShots(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            string path = CommandLineValue("-shotspots");
            bool readable = !string.IsNullOrEmpty(path) && File.Exists(path);
            check(readable, $"자리 목록 파일 -shotspots {path ?? "(없음)"}");
            if (!readable) yield break;
            var problems = new List<string>();
            List<OsmSpot> spots = ReadOsmSpots(path, problems);
            foreach (string problem in problems) check(false, problem);
            check(spots.Count > 0, $"자리 {spots.Count}곳 · 시간 제한 {OsmSpotShotsTimeoutSeconds():0}초");
            if (spots.Count == 0) yield break;

            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            StartNewGame();
            SetSituationTipsDisabled(true);
            UserSettings.Current.graphicsQuality = 1;
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            check(city?.Bounds != null && fires != null, $"새 게임 = 도시 생성기 v{city?.GeneratorVersion} · 도시 사각 {city?.Bounds}");
            if (city?.Bounds == null || fires == null) yield break;
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            paused = true;
            float cell = config.CellSizeMeters;

            bool first = true;
            foreach (OsmSpot spot in spots)
            {
                if (spot.At.x < 0f || spot.At.y < 0f || spot.At.x > grid.Width || spot.At.y > grid.Height)
                {
                    check(false, $"{spot.Name} — 자리 ({spot.At.x:F1},{spot.At.y:F1})가 지도({grid.Width}×{grid.Height}) 밖");
                    continue;
                }
                zoomVisibleCells = Mathf.Clamp(spot.Zoom, config.ZoomMinCellsVisible, config.ZoomMaxCellsVisible);
                cameraYaw = Mathf.Repeat(spot.Yaw, 360f);
                CenterCameraOn(Vector2Int.FloorToInt(spot.At));
                MoveCamera(gridRenderer.transform.TransformPoint(new Vector3(spot.At.x * cell, 0f, spot.At.y * cell)) - cameraFocus);
                yield return new WaitForSecondsRealtime(first ? 6f : 2f);
                first = false;
                // 같은 폴더로 다시 돌리면 옛 그림이 남아 있다 — 캡처는 「파일이 있나」로 끝을 알므로 먼저 지워야 이번 장을 기다린다
                // (안 지우면 옛 파일을 보고 바로 다음 자리로 넘어가 카메라가 옮겨진 뒤에 찍힐 수 있다).
                string png = Path.Combine(SaveService.Directory, $"{spot.Name}.png");
                try { if (File.Exists(png)) File.Delete(png); } catch { /* 못 지우면 캡처 줄이 말해 준다 */ }
                yield return CaptureM3Frame(spot.Name, check);
            }
            cameraYaw = 0f;
        }
    }
}
