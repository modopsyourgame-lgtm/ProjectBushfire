"""Redistribute the frozen shop budgets. Arithmetic only; no game/balance runs."""
import argparse
import ctypes
import json
import math
import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
ASSET = "Assets/_Project/Data/ShopCatalog.asset"
KINDS = ("ExtraTruck", "ExtraCrew", "ExtraDozer", "TankCapacity", "SprayRate", "MoveSpeed",
         "FirebreakSpeed", "LightHeli", "MediumHeli", "Seat", "Lat")
f32 = lambda value: ctypes.c_float(value).value


def items(text):
    result = []
    for block in re.split(r"(?m)^  - kind: ", text)[1:]:
        def value(key):
            return re.search(rf"(?m)^    {key}: (.+)$", block)[1].strip()
        result.append(dict(kind=int(block.splitlines()[0]), name=json.loads(value("displayName")),
                           base=int(value("basePrice")), growth=float(value("priceGrowth")), maxLevel=int(value("maxLevel"))))
    assert [item["kind"] for item in result] == list(range(11))
    return result


def old_price(base, growth, level):
    return round(f32(f32(base) * f32(math.pow(f32(growth), level))))


def plan():
    original = items(subprocess.check_output(["git", "-C", str(ROOT), "show", f"a206713^:{ASSET}"], encoding="utf-8"))
    current = items(subprocess.check_output(["git", "-C", str(ROOT), "show", f"a206713:{ASSET}"], encoding="utf-8"))
    rows = []
    for before, old in zip(current, original):
        count = before["maxLevel"]
        target = sum(old_price(before["base"], before["growth"], level) for level in range(count))
        base = old["base"] if count >= 2 else before["base"]
        root = before["growth"]
        if count >= 2:
            def total(growth): return sum(base * growth ** level for level in range(count))
            lo, hi = 1., 2.
            while total(hi) < target: hi *= 2
            for _ in range(100):
                mid = (lo + hi) / 2
                if total(mid) < target: lo = mid
                else: hi = mid
            root = (lo + hi) / 2
        literal = format(f32(root), ".9g") if count >= 2 else str(before["growth"])
        growth = f32(float(literal))
        prices = [base if level == 0 else round(f32(f32(base * f32(math.pow(growth, level))) / 100.)) * 100 for level in range(count)]
        after = sum(prices)
        rows.append(dict(kind=before["kind"], kindName=KINDS[before["kind"]], name=before["name"],
                         originalBase=old["base"], beforeBase=before["base"], beforeGrowth=before["growth"],
                         maxLevel=count, targetSum=target, basePrice=base, root=root, growth=growth,
                         growthLiteral=literal, prices=prices, afterSum=after, delta=after-target))
    return dict(history="a206713^", roundingUnit=100, items=rows,
                beforeTotal=sum(r["targetSum"] for r in rows), afterTotal=sum(r["afterSum"] for r in rows))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--apply", action="store_true")
    args = parser.parse_args()
    proposal = plan()
    if args.apply:
        path = ROOT / ASSET
        source = path.read_text(encoding="utf-8-sig")
        index = 0
        def replace_asset(match):
            nonlocal index
            row = proposal["items"][index]; index += 1
            return f'{match[1]}{row["basePrice"]}{match[3]}{row["growthLiteral"]}'
        source = re.sub(r"(    basePrice: )(\d+)(\n    priceGrowth: )([\d.]+)", replace_asset, source)
        assert index == 11
        path.write_text(source, encoding="utf-8")  # direct line edit; never Unity Resave
        path = ROOT / "Assets/_Project/Scripts/Game/ShopCatalog.cs"
        source = path.read_text(encoding="utf-8-sig")
        count = 0
        def replace_default(match):
            nonlocal count
            row = proposal["items"][KINDS.index(match[2])]; count += 1
            assert int(match[3]) in (row["beforeBase"], row["basePrice"])
            return f'{match[1]}{row["basePrice"]}, priceGrowth = {row["growthLiteral"]}f'
        source = re.sub(r"(kind = UpgradeKind\.(\w+),[\s\S]*?basePrice = )(\d+), priceGrowth = ([\d.]+)f", replace_default, source)
        assert count == 11
        path.write_text(source, encoding="utf-8")
        path = ROOT / "docs/validation/M1_SHOP_PRICES.json"
        path.write_text(json.dumps(proposal, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    lines = ["|품목|원래 base|새 g (float)|레벨별 가격|합계 전→후|차이|",
             "|---|---:|---:|---|---:|---:|"]
    for r in proposal["items"]:
        prices = " / ".join(f"{p:,}" for p in r["prices"]) or "판매 안 함 (maxLevel 0)"
        percent = 100 * r["delta"] / r["targetSum"] if r["targetSum"] else 0
        lines.append(f'|{r["name"]}|{r["originalBase"]:,}|{r["growthLiteral"]}|{prices}|{r["targetSum"]:,}→{r["afterSum"]:,}|{r["delta"]:+,} ({percent:+.4f}%)|')
    difference = proposal["afterTotal"] - proposal["beforeTotal"]
    lines.append(f'\n전체 {proposal["beforeTotal"]:,}→{proposal["afterTotal"]:,}점 ({difference:+,}점, {100*difference/proposal["beforeTotal"]:+.4f}%).')
    output = "\n".join(lines) + "\n"
    print(output)
    if args.apply:
        (ROOT / "Builds/M1Playtest_20261029/price-table.md").write_text(output, encoding="utf-8")


if __name__ == "__main__":
    main()
