<#
Logs/ · Builds/ 정리 — 2026-12-11 사용자 결정(M3 정리)의 규칙을 그대로 되풀이한다. git 밖 폴더만 다룬다.

  미리 보기(아무것도 안 지움):  powershell -ExecutionPolicy Bypass -File tools\clean_artifacts.ps1
  실제로 지움:                   powershell -ExecutionPolicy Bypass -File tools\clean_artifacts.ps1 -Apply

규칙
  Logs/   docs/ 아래 문서(.md 등)가 가리키는 경로(「Logs/…」 글자를 앞부분으로 보고, {…} 묶음은 그 앞 폴더까지)에 들지 않고
          마지막 수정이 -Days일(기본 7)보다 오래된 파일을 지운다. 그 뒤 빈 폴더를 지운다(가리키는 폴더는 남긴다).
  Builds/ 가장 최근 실행기 빌드 폴더 -KeepBuilds개(기본 2)만 남긴다. 「최근」은 폴더 안 ProjectBushfire_Data\globalgamemanagers의
          수정 시각(빌드마다 새로 쓰인다). -Keep으로 남길 폴더 이름을 직접 줄 수도 있다(그때는 그 이름들만 남긴다).
  .git · Assets · ProjectSettings · Packages · docs와 그 밖의 경로는 절대 건드리지 않는다(지울 경로가 Logs\ · Builds\ 밖이면 멈춘다).
결과: 지울(지운) 파일 · 폴더 목록과 용량을 출력하고, -ListOut을 주면 그 파일에도 쓴다.
#>
param([switch]$Apply, [int]$Days = 7, [int]$KeepBuilds = 2, [string[]]$Keep = @(), [string]$ListOut = '')

$Keep = @($Keep | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })   # -File로 부르면 쉼표 목록이 문자열 하나로 온다
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$logs = Join-Path $root 'Logs'
$builds = Join-Path $root 'Builds'
$docs = Join-Path $root 'docs'
$lines = New-Object System.Collections.Generic.List[string]
function Say([string]$text) { $lines.Add($text); Write-Output $text }
function Assert-Inside([string]$path) {
  $full = [IO.Path]::GetFullPath($path)
  if (-not ($full.StartsWith($logs + '\', 'OrdinalIgnoreCase') -or $full.StartsWith($builds + '\', 'OrdinalIgnoreCase'))) {
    throw "정리 범위 밖 경로라 멈춘다: $full"
  }
}

# ── Logs ──────────────────────────────────────────────────────────
$prefixes = New-Object System.Collections.Generic.List[string]
if (Test-Path $docs) {
  foreach ($doc in Get-ChildItem $docs -Recurse -File) {
    $text = [IO.File]::ReadAllText($doc.FullName)
    foreach ($m in [regex]::Matches($text, "Logs[/\\][^\s)``'""|<>*,]+")) {
      $ref = $m.Value -replace '/', '\'
      $brace = $ref.IndexOf('{')
      if ($brace -ge 0) { $ref = $ref.Substring(0, $ref.LastIndexOf('\', $brace) + 1) }
      $ref = $ref.TrimEnd('.', ':', ';')
      if ($ref.Length -gt 5) { $prefixes.Add((Join-Path $root $ref)) }
    }
  }
}
function Test-Linked([string]$full) {
  foreach ($p in $prefixes) {
    if ($full.StartsWith($p, 'OrdinalIgnoreCase')) { return $true }
    # 가리키는 경로가 이 폴더 아래에 있으면 폴더도 남긴다
    if ($p.StartsWith($full.TrimEnd('\') + '\', 'OrdinalIgnoreCase')) { return $true }
  }
  return $false
}
$cutoff = (Get-Date).AddDays(-$Days)
$logBytes = 0L; $logFiles = 0
$topSizes = @{}
if (Test-Path $logs) {
  foreach ($f in Get-ChildItem $logs -Recurse -File -Force -ErrorAction SilentlyContinue) {
    if ($f.LastWriteTime -ge $cutoff -or (Test-Linked $f.FullName)) { continue }
    Assert-Inside $f.FullName
    $logBytes += $f.Length; $logFiles++
    $rel = $f.FullName.Substring($logs.Length + 1)
    $top = $rel.Split('\')[0]
    $topSizes[$top] = ($topSizes[$top] + $f.Length)
    if ($Apply) { try { Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop } catch { Say "  ! 못 지움 $rel — $($_.Exception.Message)" } }
  }
  if ($Apply) {
    Get-ChildItem $logs -Recurse -Directory -Force | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object {
      if (-not (Test-Linked $_.FullName) -and -not (Get-ChildItem $_.FullName -Force | Select-Object -First 1)) {
        Assert-Inside $_.FullName; Remove-Item -LiteralPath $_.FullName -Force
      }
    }
  }
}
Say ("Logs/ — 문서가 가리키는 경로 {0}개 · {1}일보다 오래된 그 밖 파일 {2}개 · {3:N2} GB {4}" -f $prefixes.Count, $Days, $logFiles, ($logBytes / 1GB), $(if ($Apply) { '지움' } else { '(미리 보기)' }))
foreach ($k in $topSizes.Keys | Sort-Object { -$topSizes[$_] }) { Say ("  {0,10:N1} MB  Logs\{1}" -f ($topSizes[$k] / 1MB), $k) }

# ── Builds ────────────────────────────────────────────────────────
$buildBytes = 0L
if (Test-Path $builds) {
  $folders = Get-ChildItem $builds -Directory -Force | ForEach-Object {
    $stamp = Join-Path $_.FullName 'ProjectBushfire_Data\globalgamemanagers'
    [pscustomobject]@{ Dir = $_; Time = $(if (Test-Path $stamp) { (Get-Item $stamp).LastWriteTime } else { $_.LastWriteTime }) }
  } | Sort-Object Time -Descending
  $kept = if ($Keep.Count) { $Keep } else { @($folders | Select-Object -First $KeepBuilds | ForEach-Object { $_.Dir.Name }) }
  Say ("Builds/ — 남김: {0}" -f ($kept -join ', '))
  foreach ($entry in $folders) {
    if ($kept -contains $entry.Dir.Name) { continue }
    Assert-Inside $entry.Dir.FullName
    $size = (Get-ChildItem $entry.Dir.FullName -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
    $buildBytes += $size
    Say ("  {0,10:N1} MB  Builds\{1}  ({2:yyyy-MM-dd HH:mm})" -f ($size / 1MB), $entry.Dir.Name, $entry.Time)
    if ($Apply) { try { Remove-Item -LiteralPath $entry.Dir.FullName -Recurse -Force -ErrorAction Stop } catch { Say "  ! 못 지움 Builds\$($entry.Dir.Name) — $($_.Exception.Message)" } }
  }
  foreach ($f in Get-ChildItem $builds -File -Force) {
    Assert-Inside $f.FullName; $buildBytes += $f.Length
    Say ("  {0,10:N1} MB  Builds\{1} (파일)" -f ($f.Length / 1MB), $f.Name)
    if ($Apply) { Remove-Item -LiteralPath $f.FullName -Force }
  }
}
Say ("Builds/ — {0:N2} GB {1}" -f ($buildBytes / 1GB), $(if ($Apply) { '지움' } else { '(미리 보기)' }))
Say ("합계 {0:N2} GB" -f (($logBytes + $buildBytes) / 1GB))
if ($ListOut) { [IO.File]::WriteAllLines($ListOut, $lines, (New-Object Text.UTF8Encoding($true))) }
