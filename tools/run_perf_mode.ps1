<#
성능 작업(2026-12-20)의 자체 검사 하나를 1920×1080 창으로 돌린다 — city-perf-zoom · city-perf-steady · city-perf-shots(FireSimRunner.PerfPass.cs).
결과 폴더에 selftest_result.txt · perf-*.csv · 캡처 · Player.log · running.txt(그때 켜져 있던 다른 프로그램)를 남긴다.

  powershell -ExecutionPolicy Bypass -File tools\run_perf_mode.ps1 -Build <빌드 폴더> -Mode city-perf-zoom -Out <결과 폴더> [-Extra "-ignitionseed 777"]
#>
param([string]$Build, [string]$Mode, [string]$Out, [string]$Extra = '', [int]$Width = 1920, [int]$Height = 1080)
Remove-Item $Out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $Out | Out-Null
[IO.File]::WriteAllText((Join-Path $Out 'settings.json'), "{ `"version`": 1, `"fullscreen`": false, `"windowedWidth`": $Width, `"windowedHeight`": $Height }")
Get-Process | Where-Object { $_.MainWindowTitle -or $_.ProcessName -match 'Roblox|Discord|steam|Kakao|chrome|msedge|Unity' } |
  Group-Object ProcessName | ForEach-Object { "$($_.Name) x$($_.Count)" } | Set-Content (Join-Path $Out 'running.txt') -Encoding utf8
$argList = @('-m1selftest', $Mode, '-m1savedir', $Out, '-screen-fullscreen', '0', '-screen-width', $Width, '-screen-height', $Height, '-logFile', (Join-Path $Out 'Player.log'))
if ($Extra) { $argList += ($Extra -split ' ') }
$sw = [Diagnostics.Stopwatch]::StartNew()
$p = Start-Process (Join-Path $Build 'ProjectBushfire.exe') -ArgumentList $argList -PassThru
if (-not $p.WaitForExit(1800000)) { Stop-Process -Id $p.Id -Force; $code = 'TIMEOUT' } else { $code = $p.ExitCode }
"$Mode exit=$code seconds=$([int]$sw.Elapsed.TotalSeconds)"
