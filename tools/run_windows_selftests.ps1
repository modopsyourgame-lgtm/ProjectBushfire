<#
Windows 자체 검사 회귀 — 플레이어를 항목마다 하나씩 띄워 selftest_result.txt의 ✔/✘와 ▶ 판정을 summary.csv에 모은다.
2026-12-11 M3 정리에서 만들었다(PR #18의 Codex 검사 하네스는 저장소에 없다).

  powershell -ExecutionPolicy Bypass -File tools\run_windows_selftests.ps1 -Build <빌드 폴더> -Out <결과 폴더> -Fixtures <픽스처 폴더> [-Only <폴더 이름 정규식>]

픽스처 폴더에 미리 둘 것:
  garagefixture\save.json   — 에디터 배치 `Bushfire.EditorTools.ShellProbes.VerifyGarageStage -checksavedir <폴더>\garagefixture`
  winterfixture\save.json · settings.json — 플레이어 `-m3launch winter -m1savedir <폴더>\winterfixture -m3launchcheck <파일>` (check 파일이 생기면 닫는다)
  year6fixture\save.json   — 연차 6 여름 발화 대기 저장. 실행기 빌드의 IgnitionCheck\armed.json을 그대로 복사한다(autosave-frame)
주의:
  - 게임 설정(settings.json)이 명령줄 해상도를 덮는다(기본 전체 화면). 그래서 항목마다 창 모드 · 크기를 settings.json에 먼저 적는다.
  - receipt-ui · title-ready는 같은 폴더의 click_receipt_ui.ps1이 실제 마우스(SendInput)로 버튼을 누른다 — 도는 동안 마우스를 건드리지 말 것.
    결과 폴더의 clicker.txt에 누른 좌표가 남는다. 자체 검사 모드는 명령줄 해상도가 설정 파일보다 우선한다(2026-12-11부터).
  - wargame-camera -camera180audit는 검사 안에서 세 해상도를 스스로 바꾼다.
#>
param([string]$Build, [string]$Out, [string]$Fixtures, [string]$Only = '')
# 항목: 모드, 해상도, 결과 폴더, 덧붙일 인자
$entries = @(
  'village-traffic-identity,1440x900,village-traffic-identity,',
  'village-traffic,1440x900,village-traffic,',
  'air-bases,1440x900,air-bases,',
  'continuous-flow,1440x900,continuous-flow,',
  'field-flow,1440x900,field-flow,',
  'field-hud,1440x900,field-hud,',
  'fire-appearance,1440x900,fire-appearance,',
  'fire-transition,1440x900,fire-transition,',
  'garage-live-shop,1440x900,garage-live-shop,',
  'garage-storage,1440x900,garage-storage,',
  'long-frame-log,1440x900,long-frame-log,',
  'shots,1440x900,shots,',
  'station-card-orders,1440x900,station-card-orders,',
  'terrain-look,1440x900,terrain-look,',
  'unit-readability,1440x900,unit-readability,',
  'wargame-height,1440x900,wargame-height,',
  'wargame-icons,1440x900,wargame-icons,',
  'settle-freeze,1440x900,settle-freeze,',
  'station-acquisition,1440x900,station-acquisition,',
  'burn-tools,1440x900,burn-tools,',
  'fire-transitions,1440x900,fire-transitions,',
  'winter-look,1440x900,winter-look,',
  'winter-speed,1440x900,winter-speed,',
  'city-winter,1440x900,city-winter,',
  'city-shots,1920x1080,city-shots,',
  'city-boxes,1920x1080,city-boxes,-citygen 3',
  'city-control,1920x1080,city-control,-citygen 3',
  'city-rebuild,1920x1080,city-rebuild,',
  'city-look,1920x1080,city-look,',
  'city-polish,1920x1080,city-polish,',
  'city-blocks,1920x1080,city-blocks,-citygen 3',
  'city-firelook,1920x1080,city-firelook,',
  'city-firelook-perf,1920x1080,city-firelook-perf,',
  'city-firepace-perf,1920x1080,city-firepace-perf,',
  'city-osm-perf,1920x1080,city-osm-perf,',
  'city-osm-perf,1920x1080,city-osm-perf-oldspot,-perfspot 70:124',
  'city-perf-zoom,1920x1080,city-perf-zoom,',
  'city-perf-steady,1920x1080,city-perf-steady,',
  'city-ladder-shots,1920x1080,city-ladder-shots,',
  'city-ladder-perf,1920x1080,city-ladder-perf,',
  'city-osm-shots,1920x1080,city-osm-shots,',
  'city-osm-fill-shots,1920x1080,city-osm-fill-before,-citygen 4',
  'city-osm-fill-shots,1920x1080,city-osm-fill-after,',
  'city-osm-fill2-shots,1920x1080,city-osm-fill2-before,-citygen 5',
  'city-osm-fill2-shots,1920x1080,city-osm-fill2-after,',
  'city-osm-entrance-shots,1920x1080,city-osm-entrance-shots,',
  'city-osm-access-shots,1920x1080,city-osm-access-before,-citygen 6',
  'city-osm-access-shots,1920x1080,city-osm-access-after,',
  'city-firelook-rules,1920x1080,city-firelook-rules,',
  'm3-shots,1440x900,m3-shots,-m3winter',
  'garage-camera,1440x900,garage-camera,',
  'garage-reopen,1440x900,garage-reopen,',
  'write,1440x900,roundtrip,',
  'read,1440x900,roundtrip,',
  'wargame-camera,1280x720,camera-1280x720,',
  'wargame-camera,1440x900,camera-1440x900,',
  'wargame-camera,1920x1080,camera-1920x1080,',
  'wargame-camera,1280x720,camera180-1280x720,-camera180audit',
  'wargame-camera,1440x900,camera180-1440x900,-camera180audit',
  'wargame-camera,1920x1080,camera180-1920x1080,-camera180audit',
  'city-tutorial,1280x720,city-tutorial-1280x720,',
  'winter-guide,1280x720,winter-guide-1280x720,',
  'city-tutorial,1920x1080,city-tutorial-1920x1080,',
  'winter-guide,1920x1080,winter-guide-1920x1080,',
  'wargame-survey,1920x1080,wargame-survey,',
  'ui-layout,1280x720,ui-layout-1280x720,',
  'ui-layout,1440x900,ui-layout-1440x900,',
  'ui-layout,1920x1080,ui-layout-1920x1080,',
  'ui-layout,2560x1600,ui-layout-2560x1600,',
  'receipt-ui,1280x720,receipt-ui,',
  'title-ready,1440x900,title-ready,',
  'autosave-frame,1440x900,autosave-frame,',
  'save-interrupt,1440x900,save-interrupt,'
)
New-Item -ItemType Directory -Force $Out | Out-Null
$summary = Join-Path $Out 'summary.csv'
if (-not (Test-Path $summary)) { 'Mode,Resolution,Folder,Exit,Pass,Fail,Verdict,Seconds' | Set-Content $summary -Encoding utf8 }
foreach ($e in $entries) {
  $m, $res, $folder, $extra = $e.Split(',')
  if ($Only -and $folder -notmatch $Only) { continue }
  $w, $h = $res.Split('x')
  $dir = Join-Path $Out $folder
  if ($m -ne 'read') { Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $dir | Out-Null }
  $fixtures = $Fixtures
  if ($m -like 'garage-camera' -or $m -like 'garage-reopen') { Copy-Item "$fixtures\garagefixture\save.json" $dir }
  if ($m -eq 'autosave-frame') { Copy-Item "$fixtures\year6fixture\save.json" $dir }
  if ($m -eq 'm3-shots') { Copy-Item "$fixtures\winterfixture\save.json", "$fixtures\winterfixture\settings.json" $dir }
  # 게임 설정(settings.json)이 명령줄 해상도를 덮는다(기본 전체 화면) — 창 모드와 크기를 미리 적는다.
  $set = Join-Path $dir 'settings.json'
  $json = if (Test-Path $set) { Get-Content $set -Raw } else { '{ "version": 1, "fullscreen": false, "windowedWidth": 1280, "windowedHeight": 720 }' }
  $json = $json -replace '"fullscreen":\s*(true|false)', '"fullscreen": false' -replace '"windowedWidth":\s*\d+', "`"windowedWidth`": $w" -replace '"windowedHeight":\s*\d+', "`"windowedHeight`": $h"
  [IO.File]::WriteAllText($set, $json)
  $argList = @('-m1selftest', $m, '-m1savedir', $dir, '-screen-fullscreen', '0', '-screen-width', $w, '-screen-height', $h, '-logFile', (Join-Path $dir "Player-$m.log"))
  if ($extra) { $argList += $extra }
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $p = Start-Process (Join-Path $Build 'ProjectBushfire.exe') -ArgumentList $argList -PassThru
  $clicker = $null
  if ($m -eq 'receipt-ui' -or $m -eq 'title-ready') {
    $clickArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'click_receipt_ui.ps1'), '-ProcessId', $p.Id)
    if ($m -eq 'receipt-ui') { $clickArgs += @('-ReadyFile', (Join-Path $dir 'receipt_ui_ready.txt'), '-Steps', 'alert,expand,collapse,confirm') }
    else { $clickArgs += @('-ReadyFile', (Join-Path $dir 'title_ready.txt'), '-Steps', 'early,ready') }
    $clicker = Start-Process powershell -ArgumentList $clickArgs -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $dir 'clicker.txt')
  }
  if ($m -eq 'save-interrupt') {
    # 첫 실행: 백그라운드 저장이 임시 파일을 절반 쓰면 신호 파일을 남긴다 → 강제 종료 → 같은 모드로 다시 띄워 기존 저장을 본다.
    $signal = Join-Path $dir 'save_interrupt_ready.txt'
    $limit = (Get-Date).AddSeconds(120)
    while (-not (Test-Path $signal) -and -not $p.HasExited -and (Get-Date) -lt $limit) { Start-Sleep -Milliseconds 200 }
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; $p.WaitForExit() }
    Copy-Item (Join-Path $dir "Player-$m.log") (Join-Path $dir "Player-$m-killed.log") -Force -ErrorAction SilentlyContinue
    $p = Start-Process (Join-Path $Build 'ProjectBushfire.exe') -ArgumentList $argList -PassThru
  }
  $timeout = if ($m -eq 'wargame-survey') { 2400000 } else { 1200000 }
  if (-not $p.WaitForExit($timeout)) { Stop-Process -Id $p.Id -Force; $code = 'TIMEOUT' } else { $code = $p.ExitCode }
  if ($clicker -and -not $clicker.WaitForExit(30000)) { Stop-Process -Id $clicker.Id -Force }
  $result = Join-Path $dir 'selftest_result.txt'
  $text = if (Test-Path $result) { Get-Content $result -Raw -Encoding UTF8 } else { '' }
  if ($text) { Copy-Item $result (Join-Path $dir "result-$m.txt") -Force }
  $pass = ([regex]::Matches($text, '(?m)^\s*✔')).Count
  $fail = ([regex]::Matches($text, '(?m)^\s*✘')).Count
  $verdict = if ($text -match '▶ 통과') { 'PASS' } elseif ($text -match '▶ 실패') { 'FAIL' } else { 'NONE' }
  "$m,$res,$folder,$code,$pass,$fail,$verdict,$([int]$sw.Elapsed.TotalSeconds)" | Add-Content $summary -Encoding utf8
}
'DONE' | Add-Content $summary -Encoding utf8
