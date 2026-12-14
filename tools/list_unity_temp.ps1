<#
D:\Unity 아래 「_」로 시작하는 임시 폴더를 크기와 함께 나눠 적는다 — 도시 다시 짓기 B1(2026-12-14). <b>아무것도 지우지 않는다.</b>

  powershell -ExecutionPolicy Bypass -File tools\list_unity_temp.ps1 [-Out D:\Unity\_BushfireTemp\temp_folders.txt]

나누는 근거(넷 중 하나라도 있으면 「이 프로젝트가 만든 것 — 확실」 — 폴더 이름에 Bushfire도 근거):
  ① 이 저장소의 문서 · 스크립트 · 메모리 · 커밋 메시지에 그 폴더 이름이 나온다(git log --all 전체 · docs · tools · Assets 스크립트 · CLAUDE.md).
  ② 폴더 안에 이 프로젝트의 흔적이 있다 — ProjectBushfire 실행 파일 · bushfire 이름의 파일 · 이 프로젝트 미러(Assets\_Project).
그 밖은 「다른 프로젝트일 수도 있음」(_ProjectMountain · _CargoCheck 같은 이름 포함).
지우는 일은 사람이 한다. 새 검사 · 캡처 임시 출력은 D:\Unity\_BushfireTemp\ 한 곳에 둔다(tools\clean_artifacts.ps1이 정리한다).
#>
param([string]$Out = '')
$root = 'D:\Unity'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$lines = New-Object System.Collections.Generic.List[string]
function Say([string]$t) { $lines.Add($t); Write-Output $t }

# ① 글 근거 — 문서 · 도구 · 스크립트 · 커밋 메시지 전체를 한 덩어리로.
$corpus = New-Object System.Text.StringBuilder
foreach ($dir in @('docs', 'tools', 'Assets\_Project\Scripts')) {
  $p = Join-Path $repo $dir
  if (Test-Path $p) {
    Get-ChildItem $p -Recurse -File -Include *.md, *.ps1, *.py, *.sh, *.cs -ErrorAction SilentlyContinue |
      Where-Object { $_.FullName -ne $PSCommandPath } |   # 이 스크립트 설명에 든 예시 이름은 근거가 아니다
      ForEach-Object { [void]$corpus.Append([IO.File]::ReadAllText($_.FullName)) }
  }
}
foreach ($f in @('CLAUDE.md', 'AGENTS.md')) { $p = Join-Path $repo $f; if (Test-Path $p) { [void]$corpus.Append([IO.File]::ReadAllText($p)) } }
$memory = Join-Path $env:USERPROFILE '.claude\projects\D--Unity-ProjectBushfire\memory'
if (Test-Path $memory) { Get-ChildItem $memory -File | ForEach-Object { [void]$corpus.Append([IO.File]::ReadAllText($_.FullName)) } }
Push-Location $repo
[void]$corpus.Append((git log --all --format=%B 2>$null) -join "`n")
Pop-Location
$text = $corpus.ToString()

$sure = New-Object System.Collections.Generic.List[object]
$maybe = New-Object System.Collections.Generic.List[object]
foreach ($d in Get-ChildItem $root -Directory -Force | Where-Object { $_.Name.StartsWith('_') } | Sort-Object Name) {
  $bytes = (Get-ChildItem $d.FullName -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
  if ($null -eq $bytes) { $bytes = 0 }
  $why = @()
  if ($d.Name -match 'Bushfire') { $why += '이름에 Bushfire' }
  if ($text.Contains($d.Name)) { $why += '문서·스크립트·커밋에 이름' }
  if (Test-Path (Join-Path $d.FullName 'Assets\_Project')) { $why += '이 프로젝트 미러(Assets\_Project)' }
  $trace = Get-ChildItem $d.FullName -Recurse -File -Force -Depth 3 -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -like 'ProjectBushfire*' -or $_.Name -like '*bushfire*' } | Select-Object -First 1
  if ($trace) { $why += "흔적 파일 $($trace.Name)" }
  $row = [pscustomobject]@{ Name = $d.Name; GB = [math]::Round($bytes / 1GB, 2); Why = ($why -join ' · ') }
  if ($why.Count -gt 0) { $sure.Add($row) } else { $maybe.Add($row) }
}
Say ("확실히 이 프로젝트가 만든 것 {0}개 · {1:N1} GB" -f $sure.Count, (($sure | Measure-Object GB -Sum).Sum))
foreach ($r in $sure) { Say ("  {0,8:N2} GB  {1}  — {2}" -f $r.GB, $r.Name, $r.Why) }
Say ("다른 프로젝트일 수도 있음 {0}개 · {1:N1} GB" -f $maybe.Count, (($maybe | Measure-Object GB -Sum).Sum))
foreach ($r in $maybe) { Say ("  {0,8:N2} GB  {1}" -f $r.GB, $r.Name) }
if ($Out) { New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null; $lines | Set-Content -Encoding UTF8 $Out }
