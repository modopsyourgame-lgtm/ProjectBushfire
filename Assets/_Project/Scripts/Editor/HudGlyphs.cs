using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 화면 글자 미리 데우기의 글자 목록 — 게임 코드(Editor 폴더 밖)의 문자열 리터럴에 나오는 글자와 ASCII 인쇄 문자를
    /// <c>Resources/HudGlyphs.txt</c>에 모은다. 게임은 시작할 때 이 글자들을 글꼴 아틀라스에 미리 그려 둔다
    /// (<c>FireSimRunner.WarmHudGlyphs</c>). 새 게임 첫 프레임에 한글 글리프를 처음 그리느라 생기던 100ms쯤의 멈춤을 없애려는 것이다
    /// (2026-12-11 정산 검사의 첫 프레임 184~191ms 중 글자 맞춤 101~106ms).
    ///
    /// 빌드(<see cref="BuildTools"/>)가 매번 다시 만들고, <c>Validate Assets</c>가 파일이 코드보다 낡았는지 본다. 목록에 없는 글자는
    /// 예전처럼 처음 쓸 때 그려질 뿐이라 틀린 결과가 나지는 않는다.
    /// </summary>
    public static class HudGlyphs
    {
        public const string ResourcePath = "Assets/_Project/Resources/HudGlyphs.txt";
        private const string ScriptsRoot = "Assets/_Project/Scripts";

        // 일반 · 축자 · 보간 문자열 리터럴 한 줄 안에서. 주석 줄은 건너뛴다(주석 속 따옴표는 가끔 섞이지만 글자 몇 개 더 데울 뿐이다).
        private static readonly Regex Literal = new("\"(?:[^\"\\\\\\n]|\\\\.)*\"", RegexOptions.Compiled);

        [MenuItem("Tools/ProjectBushfire/Update HUD Glyphs")]
        public static void UpdateMenu() => Debug.Log(Refresh(out int count) ? $"[글자 목록] 갱신 — {count}자" : $"[글자 목록] 이미 최신 — {count}자");

        /// <summary>목록을 다시 모아 다르면 파일을 쓴다. 바꿨으면 참.</summary>
        public static bool Refresh(out int count)
        {
            string glyphs = Collect();
            count = glyphs.Length;
            string current = File.Exists(ResourcePath) ? File.ReadAllText(ResourcePath, Encoding.UTF8) : null;
            if (current == glyphs) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(ResourcePath));
            File.WriteAllText(ResourcePath, glyphs, new UTF8Encoding(false));
            AssetDatabase.ImportAsset(ResourcePath);
            return true;
        }

        /// <summary>파일에 빠진 글자들(없으면 빈 문자열). 파일이 없으면 null.</summary>
        public static string Missing()
        {
            if (!File.Exists(ResourcePath)) return null;
            var have = new HashSet<char>(File.ReadAllText(ResourcePath, Encoding.UTF8));
            var missing = new StringBuilder();
            foreach (char c in Collect()) if (!have.Contains(c)) missing.Append(c);
            return missing.ToString();
        }

        public static string Collect()
        {
            var set = new SortedSet<char>();
            for (char c = ' '; c <= '~'; c++) set.Add(c);
            foreach (string path in Directory.GetFiles(ScriptsRoot, "*.cs", SearchOption.AllDirectories))
            {
                string normalized = path.Replace('\\', '/');
                if (normalized.Contains("/Editor/")) continue;
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string trimmed = line.TrimStart();
                    if (trimmed.StartsWith("//")) continue;
                    foreach (Match match in Literal.Matches(line))
                        foreach (char c in match.Value)
                            if (c > '~' && !char.IsControl(c) && !char.IsSurrogate(c)) set.Add(c);
                }
            }
            var text = new StringBuilder(set.Count);
            foreach (char c in set) text.Append(c);
            return text.ToString();
        }
    }
}
