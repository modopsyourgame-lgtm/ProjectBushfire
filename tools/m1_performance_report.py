"""Summarize explicit M1 frame captures; never runs a simulation or balance bench."""
import argparse
import json
import math
import statistics
from pathlib import Path

METRICS = ("wallMs", "gridMs", "gridWorkerMs", "unitsMs", "cellsMs", "treesMs",
           "meshesMs", "overlaysMs", "uiMs", "gcBytes", "gcMs", "mainMs")
CASES = ("1배·무화재", "1배·큰 화재", "8배·무화재", "8배·큰 화재")


def summarize(path):
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    assert (data["width"], data["height"]) == (1920, 1080), path
    rows = []
    for scenario, case in enumerate(CASES):
        frames = [f for f in data["frames"] if f["scenario"] == scenario]
        assert len(frames) == 3 * data["samplesPerView"], (path, scenario, len(frames))
        assert all(f["focused"] for f in frames), path
        values = sorted(f["wallMs"] for f in frames)
        row = dict(case=case, frames=len(frames),
                   mean={k: statistics.mean(f[k] for f in frames) for k in METRICS},
                   frameP95Ms=values[math.ceil(len(values) * .95) - 1],
                   frameMedianMs=statistics.median(values),
                   burningMin=min(f["burning"] for f in frames),
                   burningMax=max(f["burning"] for f in frames),
                   simSeconds=sum(f["simSeconds"] for f in frames))
        row["meanFps"] = 1000 / row["mean"]["wallMs"]
        rows.append(row)
    return dict(source=str(path), metadata={k: data[k] for k in
                ("label", "environment", "unity", "cpu", "gpu", "width", "height", "seed", "availableCounters")}, rows=rows)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--identity-only", action="store_true")
    parser.add_argument("--markdown", type=Path)
    args = parser.parse_args()
    identity = []
    for fixture in range(2):
        names = [f"round-{fixture}.{suffix}" for suffix in ("cells", "hashes", "state.json")]
        for name in names[:2]:
            assert (args.root / "before" / "identity" / name).read_bytes() == (args.root / "after" / "identity" / name).read_bytes(), name
        states = [json.loads((args.root / label / "identity" / names[2]).read_text(encoding="utf-8-sig")) for label in ("before", "after")]
        for state in states:
            state.pop("savedAtUtc")  # wall-clock save metadata is intentionally different
        assert states[0] == states[1], names[2]
        checkpoint_count = len((args.root / "before" / "identity" / names[1]).read_text().splitlines())
        identity.append(dict(fixture=fixture, checkpoints=checkpoint_count, cells=40000, cellFields=19, exact=True))
    print("Cell/state identity:", identity)
    if args.identity_only:
        return
    captures = [summarize(args.root / label / f"{env}-{label}.json")
                for env in ("editor", "development") for label in ("before", "after")]
    table = ["|환경|전후|조건|평균/P95 ms|FPS|Grid|작업 Grid|유닛|셀|나무|메시|오버레이|UI|GC KB/frame|",
             "|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|"]
    for capture in captures:
        meta = capture["metadata"]
        print(f'\n{meta["environment"]} / {meta["label"]}')
        print("|조건|평균/P95 ms|FPS|Grid|작업 Grid|유닛|셀|나무|메시|오버레이|UI|GC KB/frame|")
        print("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
        for row in capture["rows"]:
            m = row["mean"]
            cpu = [m[k] for k in ("gridMs", "gridWorkerMs", "unitsMs", "cellsMs", "treesMs", "meshesMs", "overlaysMs", "uiMs")]
            values = f'|{row["case"]}|{m["wallMs"]:.2f}/{row["frameP95Ms"]:.2f}|{row["meanFps"]:.1f}|' + "|".join(f"{v:.2f}" for v in cpu) + f'|{m["gcBytes"]/1024:.1f}|'
            print(values)
            table.append(f'|{meta["environment"]}|{meta["label"]}' + values)
    if args.markdown:
        args.markdown.write_text("\n".join(table) + "\n", encoding="utf-8")
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(dict(identity=identity, captures=captures), ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
