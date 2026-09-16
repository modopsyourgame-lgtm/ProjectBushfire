#!/bin/bash
# 벤치 한 벌을 순서대로 돌리고 시간을 기록한다. 인자: 프로젝트 경로, 로그 접두, 메서드들...
# 벤치 하나의 시간 한도(초). 기본 25분. 사다리·한 해 길이처럼 두 시간 넘게 도는 것은
# SWEEP_TIMEOUT=18000 bash tools/sweep.sh … 처럼 넘긴다 — rc=124가 곧 「한도에 잘렸다」다.
U="/c/Program Files/Unity/Hub/Editor/6000.3.14f1/Editor/Unity.exe"
LIMIT="${SWEEP_TIMEOUT:-1500}"
PROJ="$1"; PREFIX="$2"; shift 2
OUT="$(cd "$(dirname "$0")/.." && pwd)/sweep"
mkdir -p "$OUT"
for m in "$@"; do
  start=$(date +%s)
  timeout "$LIMIT" "$U" -batchmode -nographics -quit -projectPath "$PROJ" -logFile "$OUT/${PREFIX}_${m}.log" -executeMethod "Bushfire.EditorTools.SimBench.${m}" >/dev/null 2>&1
  rc=$?
  end=$(date +%s)
  echo "$m rc=$rc sec=$((end-start))" >> "$OUT/${PREFIX}_times.txt"
done
echo "sweep $PREFIX done" >> "$OUT/${PREFIX}_times.txt"
