<#
런처 종료 검사 — 도시 다듬기(2026-12-16). 런처(.cmd)를 항목마다 N번: 띄우고 → 기다리고 → 창을 정상 종료(WM_CLOSE · 창 X와 같다) → 종료 코드 · 플레이어 로그의 오류 · 충돌 기록 · 오류 창(WerFault ·
UnityCrashHandler)이 남았는지 본다. 결과는 summary.csv.

  powershell -ExecutionPolicy Bypass -File tools\launcher_exit_check.ps1 -Build <빌드 폴더> -Out <결과 폴더> [-Launchers 05,06,07] [-Runs 3] [-WaitSeconds 60]

  - 런처는 Launchers\City에서 빌드 폴더 옆으로 복사해 돌린다(원본은 안 건드린다). **빌드 폴더의 .cmd 실행기는 지우지도 덮어쓰지도 않는다** —
    이미 있으면 그대로 쓰고(내용이 원본과 다르면 경고만), 없으면 원본을 놓고 검사 뒤에도 남긴다(2026-12-18 — 예전에는 검사 끝에 지워
    사람이 받는 빌드 폴더에 실행기가 없었다). 검사가 끝나면 검사 전에 있던 .cmd와 이번에 쓴 실행기가 모두 남았는지 확인하고, 하나라도 없으면 실패다. 저장 폴더는 결과 폴더 아래 임시(BUSHFIRE_CITY_LAUNCH_ROOT)로 돌려 사용자 저장을 안 덮는다.
  - 종료 코드는 플레이어 프로세스의 것이다(런처는 start로 띄워 바로 끝나므로 런처의 종료 코드는 뜻이 없다).
  - 판정: 종료 코드 0 · 정해진 시간 안에 닫힘 · 로그에 접근 위반 · 예외 · 충돌 문구 없음 · 오류 창 프로세스 없음 · 응용 프로그램 이벤트에 ProjectBushfire 오류 없음.
#>
param(
  [string]$Build,
  [string]$Out,
  [string[]]$Launchers = @('05', '06', '07'),
  [int]$Runs = 3,
  [int]$WaitSeconds = 60,
  [int]$CloseSeconds = 40
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms | Out-Null
New-Item -ItemType Directory -Force $Out | Out-Null
$summary = Join-Path $Out 'summary.csv'
'Launcher,Run,Exit,ClosedInSeconds,LogErrors,CrashFolder,ErrorWindow,EventErrors,Verdict' | Set-Content $summary -Encoding utf8
$exe = Join-Path $Build 'ProjectBushfire.exe'
if (-not (Test-Path $exe)) { throw "빌드 폴더에 ProjectBushfire.exe가 없다: $Build" }
$repo = Resolve-Path (Join-Path $PSScriptRoot '..')
$failWords = 'Access violation|EXCEPTION_ACCESS_VIOLATION|Unhandled Exception|NullReferenceException|Crash!!!|Fatal Error|D3D12Core|DXGI_ERROR'
$total = 0; $bad = 0
# 검사 전 빌드 폴더의 실행기 목록 — 검사 뒤에 하나도 빠지면 안 된다
$cmdBefore = @(Get-ChildItem $Build -Filter '*.cmd' -File -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
$cmdUsed = @()
foreach ($id in $Launchers) {
  $src = Get-ChildItem (Join-Path $repo 'Launchers\City') -Filter "$id-*.cmd" | Select-Object -First 1
  if (-not $src) { throw "런처 $id 를 못 찾았다" }
  $dst = Join-Path $Build $src.Name
  if (Test-Path $dst) {
    if ((Get-FileHash $dst).Hash -ne (Get-FileHash $src.FullName).Hash) { Write-Warning "빌드 폴더의 $($src.Name)가 Launchers\City 원본과 다르다 — 덮어쓰지 않고 빌드 폴더 것으로 검사한다" }
  } else {
    Copy-Item $src.FullName $dst   # 없을 때만 놓는다(덮어쓰기 없음) · 검사 뒤에도 남긴다
  }
  $cmdUsed += $src.Name
  for ($run = 1; $run -le $Runs; $run++) {
    $root = Join-Path $Out "$id-run$run"
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $root | Out-Null
    $env:BUSHFIRE_CITY_LAUNCH_ROOT = $root
    $env:BUSHFIRE_M3_LAUNCH_CHECK = ''
    $started = Get-Date
    Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', "`"$(Join-Path $Build $src.Name)`"" -WindowStyle Hidden | Out-Null
    $game = $null
    for ($i = 0; $i -lt 60 -and -not $game; $i++) {
      Start-Sleep -Milliseconds 500
      $game = Get-Process -Name ProjectBushfire -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -ge $started.AddSeconds(-2) } | Select-Object -First 1
    }
    if (-not $game) { "$id,$run,-,-,-,-,-,-,FAIL(안 떴다)" | Add-Content $summary; $bad++; $total++; continue }
    $handle = $game.Handle   # 종료 코드를 읽으려면 핸들을 쥐고 있어야 한다
    Start-Sleep -Seconds $WaitSeconds
    $alive = -not $game.HasExited
    $closeStart = Get-Date
    if ($alive) { [void]$game.CloseMainWindow() }
    $closed = $game.WaitForExit($CloseSeconds * 1000)
    $closedIn = [math]::Round(((Get-Date) - $closeStart).TotalSeconds, 1)
    $exit = if ($closed) { $game.ExitCode } else { 'timeout' }
    if (-not $closed) { try { $game.Kill() } catch {} }
    Start-Sleep -Seconds 3
    $logFile = Join-Path $root 'mixed3\Player.log'
    if (-not (Test-Path $logFile)) { $logFile = Get-ChildItem $root -Recurse -Filter 'Player.log' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName }
    $logErrors = if ($logFile) { @(Select-String -Path $logFile -Pattern $failWords -ErrorAction SilentlyContinue).Count } else { -1 }
    $crash = @(Get-ChildItem $root -Recurse -Include 'crash.dmp', 'error.log', 'Crashes' -ErrorAction SilentlyContinue).Count
    # 충돌 처리기는 이 빌드 폴더의 것만 센다 — 검사 도중 다른 프로젝트의 유니티가 켜지면 그 처리기까지 세어 헛 FAIL이 났다(2026-12-23 · 12-25).
    $errWin = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -ge $started -and ($_.ProcessName -match 'WerFault' -or
      ($_.ProcessName -match 'UnityCrashHandler' -and (-not $_.Path -or $_.Path -like "$((Resolve-Path $Build).Path)*"))) }).Count
    $events = 0
    try {
      $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $started; Level = 2 } -ErrorAction Stop | Where-Object { $_.Message -match 'ProjectBushfire' }).Count
    } catch { $events = 0 }
    $ok = $alive -and $closed -and $exit -eq 0 -and $logErrors -eq 0 -and $crash -eq 0 -and $errWin -eq 0 -and $events -eq 0
    "$id,$run,$exit,$closedIn,$logErrors,$crash,$errWin,$events,$(if ($ok) { 'PASS' } else { 'FAIL' })" | Add-Content $summary
    $total++
    if (-not $ok) { $bad++ }
  }
}
Remove-Item Env:BUSHFIRE_CITY_LAUNCH_ROOT -ErrorAction SilentlyContinue
# 검사 뒤 실행기 확인 — 검사 전에 있던 것 + 이번에 쓴 것이 전부 빌드 폴더에 남아 있어야 한다
$missing = @(($cmdBefore + $cmdUsed) | Sort-Object -Unique | Where-Object { -not (Test-Path (Join-Path $Build $_)) })
if ($missing.Count -gt 0) { "실행기 사라짐: $($missing -join ', ') — FAIL" | Add-Content $summary; $bad++ }
else { "실행기 남음: $((($cmdBefore + $cmdUsed) | Sort-Object -Unique) -join ', ')" | Add-Content $summary }
"합계 $total 회 중 실패 $bad" | Add-Content $summary
Get-Content $summary
if ($bad -gt 0) { exit 1 }
