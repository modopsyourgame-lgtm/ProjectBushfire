using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 자동 측정이 화면을 움직이기 위해 필요한 것들. 게임과 배치모드가 각각 구현한다.
    /// </summary>
    public interface ITreeBenchHost
    {
        TreeScatter Trees { get; }

        /// <summary>격자 크기(셀). 측정 지점을 고르는 데 쓴다.</summary>
        Vector2 MapCells { get; }

        /// <summary>불이 번지는 곳. 없으면 지도 한가운데를 돌려준다.</summary>
        Vector2 FireFrontCell { get; }

        /// <summary>카메라를 그 셀·확대도로 옮긴다.</summary>
        void ApplyView(Vector2 focusCell, float zoomLevel);

        /// <summary>측정 전 상태를 기억한다.</summary>
        void SaveView();

        /// <summary>측정 후 원래 상태로 되돌린다.</summary>
        void RestoreView();
    }

    /// <summary>
    /// 나무 비용을 사람 손 없이 잰다.
    ///
    /// 손으로 재다가 세 번 연속 실패했다. 히스테리시스 때문에 확대도 70을 한 번
    /// 넘겨야 나무가 켜지는데, 나무를 끈 채로 확대하면 래치가 안 걸려 매번
    /// "표시중 False · 그루 0"으로 찍혔다. 나무 없는 값끼리 비교한 것이다.
    /// 게다가 나무 끈 값 자체가 11.55~13.98ms로 흔들려 2ms짜리 차이는 묻힌다.
    ///
    /// 그래서 세 가지를 자동으로 한다.
    ///   측정 중에는 히스테리시스를 무시하고 나무를 강제로 켠다(끝나면 되돌린다)
    ///   상황마다 재생성이 멎을 때까지 기다린 뒤에 잰다
    ///   상황마다 켠 값과 끈 값을 각각 충분한 프레임으로 잰다
    ///
    /// 프레임을 넘겨 가며 도는 상태 기계라 게임에서도 배치모드에서도 같은
    /// 순서로 돈다 — 측정 계획이 한 벌만 존재해야 두 결과를 대조할 수 있다.
    /// </summary>
    public class TreeBenchmark
    {
        /// <summary>한 구간에서 재는 프레임 수. 노이즈에 묻히지 않을 만큼.</summary>
        private const int MeasureFrames = 300;

        /// <summary>예열 상한. 이 안에 안 멎으면 그대로 재고 경고를 남긴다.</summary>
        private const int WarmupLimit = 600;

        /// <summary>재생성이 이만큼 연속으로 0이면 안정된 것으로 본다.</summary>
        private const int QuietFrames = 12;

        private enum Step { Idle, Warmup, TreesOn, TreesOff, Finished }

        private class Stage
        {
            public string name;
            public Vector2 focus;
            public float zoomLevel;
            public bool pan;
            public bool still;          // 정지 구간인지(최소·중앙·최대 집계 대상)

            // 화선은 계획을 세울 때가 아니라 그 구간에 들어갈 때 다시 잡는다.
            // 앞 구간을 도는 동안 불이 계속 번져서, 계획 시점의 좌표는 이미
            // 다 타 버린 자리다 — 그렇게 쟀더니 재생성이 0으로 나왔다.
            public bool useFireFront;

            public float onMs, offMs;
            public int trees, cells, rebuilds;
            public bool warmupTimedOut;
        }

        private readonly List<Stage> stages = new();
        private ITreeBenchHost host;

        private Step step = Step.Idle;
        private int stageIndex;
        private int frameInStep;
        private int quiet;
        private float accumulated;
        private int samples;

        // 측정 전 나무 표시 상태. 끝나면 그대로 되돌린다.
        private bool savedEnabled, savedForced;

        public bool Running => step != Step.Idle && step != Step.Finished;

        /// <summary>측정이 끝나면 채워진다. 한 번에 통째로 찍기 위한 것이다.</summary>
        public string Report { get; private set; }

        /// <summary>지금 무엇을 하고 있는지. 화면 구석에 띄운다.</summary>
        public string Status { get; private set; } = "";

        public void Begin(ITreeBenchHost benchHost)
        {
            host = benchHost;
            if (host?.Trees == null) return;

            stages.Clear();
            Vector2 map = host.MapCells;

            // 정지는 여러 곳에서 잰다. 카메라 자리에 따라 담기는 범위가 크게 갈려
            // 한 자리 값은 대표가 못 된다 — 배치모드에서 같은 함정에 걸렸다.
            var spots = new[]
            {
                new Vector2(map.x * 0.5f, map.y * 0.5f),
                new Vector2(map.x * 0.25f, map.y * 0.25f),
                new Vector2(map.x * 0.75f, map.y * 0.25f),
                new Vector2(map.x * 0.25f, map.y * 0.75f),
                new Vector2(map.x * 0.75f, map.y * 0.75f),
            };

            for (int i = 0; i < spots.Length; i++)
                stages.Add(new Stage
                {
                    name = $"정지 {i + 1}/{spots.Length}",
                    focus = spots[i],
                    zoomLevel = 68f,
                    still = true,
                });

            stages.Add(new Stage
            {
                name = "이동(패닝)",
                focus = spots[0],
                zoomLevel = 68f,
                pan = true,
            });

            stages.Add(new Stage
            {
                name = "화재 확산 중",
                zoomLevel = 68f,
                useFireFront = true,
            });

            for (int i = 0; i < 3; i++)
                stages.Add(new Stage
                {
                    name = $"확대도 40 · {i + 1}/3",
                    focus = spots[i],
                    zoomLevel = 40f,
                    still = true,
                });

            host.SaveView();
            savedEnabled = host.Trees.Enabled;
            savedForced = host.Trees.ForceShown;

            stageIndex = 0;
            Report = null;
            EnterStage();
        }

        /// <summary>프레임마다 한 번. frameMs는 그 프레임에 걸린 시간(ms).</summary>
        public void Tick(float frameMs)
        {
            if (!Running) return;

            Stage stage = stages[stageIndex];
            TreeScatter trees = host.Trees;

            // 패닝 구간은 매 프레임 화면을 민다. 한 셀씩 밀면 실제 조작보다 빠르다.
            if (stage.pan)
            {
                stage.focus += new Vector2(0.5f, 0f);
                if (stage.focus.x > host.MapCells.x - 20f) stage.focus.x = 20f;
                host.ApplyView(stage.focus, stage.zoomLevel);
            }

            frameInStep++;

            switch (step)
            {
                case Step.Warmup:
                    quiet = trees.RebuiltChunks == 0 ? quiet + 1 : 0;

                    // 재생성이 아주 멎기를 기다리면 안 되는 구간이 있다. 불이 번지는
                    // 중이거나 화면이 넓으면 매 프레임 뭔가는 변해서 영원히 0이 안 된다.
                    // 그건 아직 예열 중인 게 아니라 그게 정상 상태다 — 처음엔 그걸
                    // '예열 미완'으로 찍고 600프레임을 헛되이 돌았다.
                    // 멎으면 바로, 안 멎어도 2초쯤이면 충분히 자리를 잡는다.
                    bool settled = quiet >= QuietFrames || frameInStep >= QuietFrames * 10;

                    if (settled || frameInStep >= WarmupLimit)
                    {
                        stage.warmupTimedOut = !settled;
                        BeginMeasure(Step.TreesOn, true);
                    }
                    break;

                case Step.TreesOn:
                    accumulated += frameMs;
                    samples++;
                    stage.trees = Mathf.Max(stage.trees, trees.DrawnTrees);
                    stage.cells = Mathf.Max(stage.cells, trees.ScannedCells);
                    stage.rebuilds += trees.RebuiltChunks;

                    if (samples >= MeasureFrames)
                    {
                        stage.onMs = accumulated / samples;
                        BeginMeasure(Step.TreesOff, false);
                    }
                    break;

                case Step.TreesOff:
                    accumulated += frameMs;
                    samples++;

                    if (samples >= MeasureFrames)
                    {
                        stage.offMs = accumulated / samples;
                        NextStage();
                    }
                    break;
            }

            Status = $"[나무 측정] {stage.name} · {StepName(step)} {frameInStep}f";
        }

        private static string StepName(Step step) => step switch
        {
            Step.Warmup => "예열",
            Step.TreesOn => "나무 켬",
            Step.TreesOff => "나무 끔",
            _ => "",
        };

        private void EnterStage()
        {
            Stage stage = stages[stageIndex];

            if (stage.useFireFront) stage.focus = host.FireFrontCell;

            host.ApplyView(stage.focus, stage.zoomLevel);

            // 히스테리시스를 무시하고 강제로 켠다. 이게 이번 자동화의 핵심이다 —
            // 손으로는 확대도 70을 넘겼다 내리는 순서를 맞추기가 어렵다.
            host.Trees.Enabled = true;
            host.Trees.ForceShown = true;

            step = Step.Warmup;
            frameInStep = 0;
            quiet = 0;
        }

        private void BeginMeasure(Step next, bool treesOn)
        {
            host.Trees.Enabled = treesOn;
            host.Trees.ForceShown = treesOn;

            step = next;
            frameInStep = 0;
            accumulated = 0f;
            samples = 0;
        }

        private void NextStage()
        {
            stageIndex++;

            if (stageIndex < stages.Count) { EnterStage(); return; }

            step = Step.Finished;
            Status = "";

            host.Trees.Enabled = savedEnabled;
            host.Trees.ForceShown = savedForced;
            host.RestoreView();

            Report = BuildReport();
        }

        private string BuildReport()
        {
            var text = new StringBuilder();
            text.AppendLine($"[나무 자동 측정] 구간마다 예열 후 켬/끔 각 {MeasureFrames}프레임");
            text.AppendLine("측정 중에는 히스테리시스를 무시하고 강제로 켠다. 끝나면 되돌린다.");
            text.AppendLine();
            text.AppendLine("상황                켬ms    끔ms   나무ms |    그루   훑은셀  재생성 | 판정");

            var stillByZoom = new Dictionary<float, List<float>>();

            foreach (Stage stage in stages)
            {
                float delta = stage.onMs - stage.offMs;
                bool invalid = stage.trees <= 0;

                string verdict = invalid
                    ? "무효 — 그루 0"
                    : stage.warmupTimedOut ? "예열 미완" : "";

                if (!invalid && stage.still)
                {
                    if (!stillByZoom.TryGetValue(stage.zoomLevel, out List<float> list))
                        stillByZoom[stage.zoomLevel] = list = new List<float>();

                    list.Add(delta);
                }

                text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-16} {1,7:F2} {2,7:F2} {3,7:F2} | {4,7} {5,8} {6,7:F1} | {7}",
                    stage.name, stage.onMs, stage.offMs, delta,
                    stage.trees, stage.cells, stage.rebuilds / (float)MeasureFrames, verdict));
            }

            if (stillByZoom.Count > 0)
            {
                text.AppendLine();
                text.AppendLine("정지 구간 나무 비용 (확대도별. 섞으면 뜻이 없다)");

                var levels = new List<float>(stillByZoom.Keys);
                levels.Sort();
                levels.Reverse();

                foreach (float level in levels)
                {
                    List<float> list = stillByZoom[level];
                    list.Sort();

                    text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  확대도 {0,3:F0}   최소 {1,6:F2}ms · 중앙 {2,6:F2}ms · 최대 {3,6:F2}ms ({4}곳)",
                        level, list[0], list[list.Count / 2], list[list.Count - 1], list.Count));
                }
            }

            text.AppendLine();
            text.AppendLine("그루가 0인 줄은 나무 없는 값끼리 비교한 것이라 버릴 것.");

            return text.ToString();
        }
    }
}
