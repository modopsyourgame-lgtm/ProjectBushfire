# 벤치 로그의 표 머리(「[이름] …」 줄)에 적힌 조건 글자 — 비화 · 판 제한 · 규모(미션) · 수익 · 상한 — 를
# 같은 로그의 「[설정 머리 — 자동]」 블록(NewGrid가 찍는 실제 적용값)과 대 본다. 어긋나면 표 머리가 거짓이다.
# 2026-09-16 「비화 끔」 거짓 머리(벤치 여덟)를 잡은 뒤 만든 것. 쓰는 법:
#   bash tools/sweep.sh <프로젝트 경로> <접두> <메서드…>   → sweep/<접두>_<메서드>.log
#   PYTHONIOENCODING=utf-8 python tools/check_headers.py [sweep 폴더]
# 블록이 없는 벤치는 판(격자)을 안 도는 것이다(Probe Score Guard · Measure Wind Curve). 「Exception occured while
# accepting client connection」은 유니티 라이선스 IPC 잡음이라 뺀다.
import re, glob, os, sys
out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "sweep")
skip_prefixes = ("[진행]", "[설정", "[발화", "[도달]", "[위험]", "[종료]", "[반응]", "[밸런스]", "[경고]", "[벤치]",
                 "[Licensing", "[Physics", "[Package", "[Subsystems", "[MODES]", "[UnityMemory", "[Project]",
                 "[usbmuxd", "[ScriptCompilation", "[Compiler]", "[LicensingClient", "[Licensing::", "[커버리지]")
rows = []
for f in sorted(glob.glob(os.path.join(out, "*.log"))):
    t = open(f, encoding="utf-8", errors="replace").read()
    name = os.path.basename(f)[:-4]
    titles = [l for l in t.splitlines()
              if re.match(r"^\[[^\]]+\] ", l) and not re.match(r"^\[\d+/\d+", l) and not l.startswith(skip_prefixes)]
    blocks = re.findall(r"\[설정 머리 — 자동\][^\n]*\n((?:[ \t]+\S[^\n]*\n)+)", t)
    def parse(block):
        d = {}
        m = re.search(r"비화\s+(켬|끔)", block); d["spot"] = m.group(1) if m else None
        m = re.search(r"판 제한\s+([\d.]+)게임시간", block); d["limit"] = float(m.group(1)) * 60 if m else None
        m = re.search(r"규모 계수\s+([\d.]+)\s+\(미션 (\d+)\)", block); d["scale"] = (float(m.group(1)), int(m.group(2))) if m else None
        m = re.search(r"수익 배율\s+([\d.]+)", block); d["rev"] = float(m.group(1)) if m else None
        m = re.search(r"상한 비율\s+([\d.]+)", block); d["cap"] = float(m.group(1)) if m else None
        return d
    settings = [parse(b) for b in blocks]
    problems = []
    notes = []
    checked = []
    if not settings:
        problems.append("설정 머리 없음")
    else:
        def anymatch(pred): return any(pred(d) for d in settings)
        for title in titles:
            hit = False
            m = re.search(r"비화 (끔|켬|없음)", title)
            if m:
                hit = True
                want = "끔" if m.group(1) == "없음" else m.group(1)
                if not anymatch(lambda d: d["spot"] == want): problems.append(f"비화 머리 {m.group(1)} ≠ 설정 {[d['spot'] for d in settings]} | {title[:70]}")
            m = re.search(r"판 제한 (\d+)분", title)
            if m:
                hit = True
                if not anymatch(lambda d: d["limit"] == float(m.group(1))): problems.append(f"판 제한 머리 {m.group(1)} ≠ 설정 {[d['limit'] for d in settings]} | {title[:70]}")
            m = re.search(r"규모 ×([\d.]+)\(미션 (\d+)\)", title)
            if m:
                hit = True
                if not anymatch(lambda d: d["scale"] and abs(d["scale"][0] - float(m.group(1))) < 0.01 and d["scale"][1] == int(m.group(2))): problems.append(f"규모 머리 {m.group(0)} ≠ 설정 {[d['scale'] for d in settings]} | {title[:70]}")
            m = re.search(r"수익 (?:×|배율 )([\d.]+)", title)
            if m:
                hit = True
                if not anymatch(lambda d: d["rev"] == float(m.group(1))): problems.append(f"수익 머리 {m.group(1)} ≠ 설정 {[d['rev'] for d in settings]} | {title[:70]}")
            m = re.search(r"상한 ([\d.]+)", title)
            if m:
                hit = True
                if not anymatch(lambda d: d["cap"] == float(m.group(1))): problems.append(f"상한 머리 {m.group(1)} ≠ 설정 {[d['cap'] for d in settings]} | {title[:70]}")
            # 「미션 N」만 적힌 머리 — 블록의 「규모 계수 X (미션 N)」과 번호를 댄다 (「규모 ×X(미션 N)」 꼴은 위에서 이미 봤다)
            m = re.search(r"미션 (\d+)(?![~·\d])", title)
            if m and not re.search(r"규모 ×", title):
                if not any(d["scale"] for d in settings):
                    # 블록에 미션 줄이 없다 — 그 벤치가 NewGrid(config)에 미션 번호를 안 넘긴 것. 어긋남이 아니라 미확인.
                    notes.append(f"미션 {m.group(1)} 미확인(블록에 미션 줄 없음 — NewGrid에 미션을 안 넘김) | {title[:60]}")
                else:
                    hit = True
                    if not anymatch(lambda d: d["scale"] and d["scale"][1] == int(m.group(1))): problems.append(f"미션 머리 {m.group(1)} ≠ 설정 {[d['scale'][1] if d['scale'] else None for d in settings]} | {title[:70]}")
            if hit: checked.append(title[:60])
    title = checked[0] if checked else (titles[-1] if titles else "(머리 없음)")
    clean = chr(10).join(l for l in t.splitlines() if "accepting client connection" not in l)
    errs = len(re.findall(r"error CS|Exception", clean))
    # 설정 블록은 있는데(판을 돌렸는데) 머리에 검사할 글자가 하나도 없으면 「빈 머리」 — 검사가 비어 있는 것이지 통과가 아니다.
    empty = bool(settings) and not checked
    rows.append((name, title[:100], len(settings), problems, errs, empty, notes))
for r in rows:
    flag = "✘" if r[3] else ("○" if r[5] else "✔")
    print(f"{flag} {r[0]:36} 설정 {r[2]:2}  err {r[4]:2}  {r[1]}" + ("   ← 빈 머리(검사할 글자 없음)" if r[5] else ""))
    for p in r[3]: print("      -", p)
    for p in r[6]: print("      △", p)
print()
print(f"✔ {sum(1 for r in rows if not r[3] and not r[5])} · ○ 빈 머리 {sum(1 for r in rows if r[5])} · ✘ {sum(1 for r in rows if r[3])} · 설정 블록 없음 {sum(1 for r in rows if r[2]==0)}")
