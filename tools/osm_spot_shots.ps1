<#
자리 목록 캡처 — Windows 플레이어를 자체 검사 모드 city-osm-spots로 띄워 글 파일에 적은 자리마다 화면 한 장(<이름>.png)을 남긴다(2026-12-19).
캡처할 자리를 코드에 박지 않으므로 자리를 바꿔도 빌드를 다시 하지 않는다.

  powershell -ExecutionPolicy Bypass -File tools\osm_spot_shots.ps1 -Build <빌드 폴더> -Spots <자리 목록.txt> -Out <결과 폴더> [-CityGen N] [-Width 1920 -Height 1080]

자리 목록(UTF-8 글 파일) — 빈 줄과 # 줄은 건너뛴다. 한 줄 = 「이름 x y 확대 방위」(공백 · 탭으로 가른다)
  이름  파일 이름으로 그대로 쓴다(<이름>.png) — 공백 · 경로 글자 없이
  x y   격자 칸(소수 가능)
  확대  화면 세로에 보이는 칸 수(6 = 가장 가깝게)
  방위  도(0 = 북쪽이 위)
  예)   door-office 131.5 88.2 6 180

  -CityGen  새 게임의 도시 생성기 판(없으면 최신)
  -TimeoutSeconds  플레이어를 기다리는 시간(없으면 게임 안 시간 제한 max(330, 120 + 4 × 자리 수)초 + 180초)
결과 폴더에 selftest_result.txt(✔/✘ · ▶ 판정) · player.log · <이름>.png. 종료 코드 = 플레이어 종료 코드(0 = 통과 · 시간 초과면 124 · 인자 잘못이면 2).
주의: Start-Process -Wait 금지(자손 프로세스까지 기다려 멈춘다) — -PassThru + WaitForExit. 같은 결과 폴더로 다시 돌리면 같은 이름의 그림은 새로 찍힌다(목록에서 뺀 이름의 옛 그림은 남는다).
#>
param(
  [string]$Build,
  [string]$Spots,
  [string]$Out,
  [int]$CityGen = 0,
  [int]$Width = 1920,
  [int]$Height = 1080,
  [int]$TimeoutSeconds = 0
)
if (-not $Build -or -not $Spots -or -not $Out) {
  Write-Host '사용법: osm_spot_shots.ps1 -Build <빌드 폴더> -Spots <자리 목록.txt> -Out <결과 폴더> [-CityGen N] [-Width 1920 -Height 1080]'
  exit 2
}
$exe = Join-Path $Build 'ProjectBushfire.exe'
if (-not (Test-Path $exe)) { Write-Host "빌드가 없다: $exe"; exit 2 }
if (-not (Test-Path $Spots)) { Write-Host "자리 목록이 없다: $Spots"; exit 2 }
# 플레이어의 작업 폴더가 다를 수 있다 — 경로는 전부 절대 경로로 넘긴다.
$Spots = (Resolve-Path $Spots).Path
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
New-Item -ItemType Directory -Force $Out | Out-Null

# 자리 이름 — 게임과 같은 규칙으로 센다(빈 줄 · # 줄 제외 · 첫 칸이 이름)
$names = @(Get-Content $Spots -Encoding UTF8 | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') } | ForEach-Object { ($_ -split '\s+')[0] })
if ($names.Count -eq 0) { Write-Host "자리 목록에 읽을 줄이 없다: $Spots"; exit 2 }
if ($TimeoutSeconds -le 0) { $TimeoutSeconds = [Math]::Max(330, 120 + 4 * $names.Count) + 180 }

# 옛 판정이 이번 결과로 읽히지 않게 지운다(게임도 시작할 때 지운다 — 게임이 아예 못 뜬 경우를 위해 여기서도).
$result = Join-Path $Out 'selftest_result.txt'
Remove-Item $result -Force -ErrorAction SilentlyContinue

# 게임 설정(settings.json)이 명령줄 해상도를 덮던 때가 있었다 — run_windows_selftests.ps1처럼 창 모드와 크기를 미리 적는다.
$set = Join-Path $Out 'settings.json'
$json = if (Test-Path $set) { Get-Content $set -Raw } else { '{ "version": 1, "fullscreen": false, "windowedWidth": 1280, "windowedHeight": 720 }' }
$json = $json -replace '"fullscreen":\s*(true|false)', '"fullscreen": false' -replace '"windowedWidth":\s*\d+', "`"windowedWidth`": $Width" -replace '"windowedHeight":\s*\d+', "`"windowedHeight`": $Height"
[IO.File]::WriteAllText($set, $json)

# Start-Process는 인자 배열을 공백으로 이어 붙인다 — 공백이 든 경로만 따옴표로 싼다(공백 없는 경로는 run_windows_selftests.ps1과 같은 모양).
function Format-PlayerArg([string]$value) { if ($value -match '\s') { '"' + $value + '"' } else { $value } }
$log = Join-Path $Out 'player.log'
$argList = @('-m1selftest', 'city-osm-spots', '-m1savedir', (Format-PlayerArg $Out), '-shotspots', (Format-PlayerArg $Spots),
             '-screen-fullscreen', '0', '-screen-width', "$Width", '-screen-height', "$Height", '-logFile', (Format-PlayerArg $log))
if ($CityGen -gt 0) { $argList += @('-citygen', "$CityGen") }

$started = Get-Date
$sw = [Diagnostics.Stopwatch]::StartNew()
$p = Start-Process $exe -ArgumentList $argList -PassThru
$null = $p.Handle   # 핸들을 미리 잡아 둔다 — 안 잡으면 끝난 뒤 ExitCode가 비어 있을 수 있다(PowerShell 5.1)
if (-not $p.WaitForExit($TimeoutSeconds * 1000)) {
  Stop-Process -Id $p.Id -Force
  $code = 124
  Write-Host "시간 초과(${TimeoutSeconds}초) — 플레이어를 강제로 닫았다. $log 를 볼 것."
} else { $code = $p.ExitCode }
$seconds = [int]$sw.Elapsed.TotalSeconds

if (Test-Path $result) { Get-Content $result -Raw -Encoding UTF8 | Write-Host }
else { Write-Host "selftest_result.txt가 없다 — 게임이 검사를 못 끝냈다. $log 를 볼 것." }

# 이번에 찍힌 그림(시작 뒤에 쓰인 것)과 목록에 있는데 없는 이름
$fresh = @(Get-ChildItem $Out -Filter '*.png' -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $started } | Sort-Object Name)
foreach ($f in $fresh) { Write-Host ("  {0}  ({1:N0} KB)" -f $f.FullName, ($f.Length / 1KB)) }
$missing = @($names | Where-Object { $n = $_; -not ($fresh | Where-Object { $_.BaseName -eq $n }) })
Write-Host "PNG $($fresh.Count)/$($names.Count)장 · ${seconds}초 · 종료 코드 $code · $Out"
if ($missing.Count -gt 0) { Write-Host "안 찍힌 자리: $($missing -join ', ')" }
exit $code
