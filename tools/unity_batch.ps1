<#
유니티 배치모드로 편집기 메서드 하나(또는 여럿)를 차례로 돌린다 — 도시 다시 짓기 B1(2026-12-14)에서 만들었다.
결과 로그는 전부 D:\Unity\_BushfireTemp\<Out> 아래에 둔다(검사 · 캡처 임시 출력을 한 곳에 — clean_artifacts.ps1이 정리한다).

  powershell -ExecutionPolicy Bypass -File tools\unity_batch.ps1 -Out editor -Methods "validate=Bushfire.EditorTools.AssetValidator.Validate;citymap=Bushfire.EditorTools.CityFireProbes.RunCityMap"

  -Project  유니티 프로젝트(기본 이 저장소). 에디터가 열려 있으면 잠겨서 못 돈다 — 그때는 미러(robocopy /MIR)에서.
  -NoGraphics  그래픽 장치 없이(-nographics). 모델 가져오기 · 렌더 검사는 그래픽이 필요하다.
  -Extra  모든 메서드에 덧붙일 인자.
각 메서드의 종료 코드를 summary.txt에 적는다(0 = 통과). Start-Process -Wait 대신 -PassThru + WaitForExit(자손 프로세스를 기다리지 않게).
#>
param(
  [string]$Out = 'editor',
  [string]$Methods,   # 「이름=메서드」를 ; 로 잇는다
  [string]$Project = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path,
  [switch]$NoGraphics,
  [string]$Extra = '',
  [int]$TimeoutMinutes = 25
)
$unity = 'C:\Program Files\Unity\Hub\Editor\6000.3.21f1\Editor\Unity.exe'
$root = Join-Path 'D:\Unity\_BushfireTemp' $Out
New-Item -ItemType Directory -Force $root | Out-Null
$summary = Join-Path $root 'summary.txt'
foreach ($entry in ($Methods -split ';' | Where-Object { $_.Trim() })) {
  $name, $method = $entry.Trim() -split '=', 2
  $log = Join-Path $root "$name.log"
  $unityArgs = @('-batchmode', '-quit', '-projectPath', $Project, '-executeMethod', $method, '-logFile', $log)
  if ($NoGraphics) { $unityArgs += '-nographics' }
  if ($Extra) { $unityArgs += ($Extra -split ' ') }
  $p = Start-Process -FilePath $unity -ArgumentList $unityArgs -PassThru -WindowStyle Hidden
  if (-not $p.WaitForExit($TimeoutMinutes * 60000)) { try { $p.Kill() } catch {} ; "$name timeout" | Add-Content $summary -Encoding UTF8; continue }
  "$name exit=$($p.ExitCode)" | Add-Content $summary -Encoding UTF8
  "$name exit=$($p.ExitCode)"
}
"DONE" | Add-Content $summary -Encoding UTF8
