#!/bin/bash
# 벤치 한 벌을 순서대로 돌리고 시간을 기록한다. 인자: 프로젝트 경로, 로그 접두, 메서드들...
U="/c/Program Files/Unity/Hub/Editor/6000.3.14f1/Editor/Unity.exe"
PROJ="$1"; PREFIX="$2"; shift 2
OUT="$(cd "$(dirname "$0")/.." && pwd)/sweep"
mkdir -p "$OUT"
for m in "$@"; do
  start=$(date +%s)
  timeout 1500 "$U" -batchmode -nographics -quit -projectPath "$PROJ" -logFile "$OUT/${PREFIX}_${m}.log" -executeMethod "Bushfire.EditorTools.SimBench.${m}" >/dev/null 2>&1
  rc=$?
  end=$(date +%s)
  echo "$m rc=$rc sec=$((end-start))" >> "$OUT/${PREFIX}_times.txt"
done
echo "sweep $PREFIX done" >> "$OUT/${PREFIX}_times.txt"
