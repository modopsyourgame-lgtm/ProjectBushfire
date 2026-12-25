<#
편집기 검사 묶음 전체를 배치모드로 차례로 돌린다 — 도시 다시 짓기 B1(2026-12-14). 각 검사는 유니티를 따로 띄운다(검사 하나가 실패하면
그 프로세스만 종료 코드 1로 끝난다). 결과는 D:\Unity\_BushfireTemp\<Out>\ 아래 이름.log와 summary.txt.
벤치 셀 동일성(PerformanceIdentity)은 -identityout으로 따로 돌리고 SHA-256 앞 8자리를 찍는다 — main 기준은 F7AE6427 · C9D6CB85 · 7C16BE20 · 9C860575.

  powershell -ExecutionPolicy Bypass -File tools\run_editor_suite.ps1 -Out b1\suite

  -Only  「이름,이름」 — 이 이름만 돌린다(다시 돌릴 때).
#>
param([string]$Out = 'suite', [string]$Only = '', [string]$Project = '', [switch]$DryRun)
$checks = [ordered]@{
  glyphs            = 'Bushfire.EditorTools.HudGlyphs.UpdateMenu'
  validate          = 'Bushfire.EditorTools.AssetValidator.Validate'
  receipt           = 'Bushfire.EditorTools.ReceiptProbes.Run'
  settle            = 'Bushfire.EditorTools.SettleFreezeProbes.Run'
  saveroundtrip     = 'Bushfire.EditorTools.ShellProbes.RunSaveRoundtrip'
  shellflow         = 'Bushfire.EditorTools.ShellProbes.RunShellFlow'
  garagelayout      = 'Bushfire.EditorTools.ShellProbes.RunGarageLayout'
  garageaccess      = 'Bushfire.EditorTools.ShellProbes.RunGarageAccess'
  playclock         = 'Bushfire.EditorTools.PlaybackProbes.RunClock'
  playverify        = 'Bushfire.EditorTools.PlaybackProbes.RunVerification'
  cellid            = 'Bushfire.EditorTools.PlaybackProbes.RunCellIdentity'
  heightcellid      = 'Bushfire.EditorTools.PlaybackProbes.RunHeightCellIdentity'
  citymap           = 'Bushfire.EditorTools.CityFireProbes.RunCityMap'
  citynoregion      = 'Bushfire.EditorTools.CityFireProbes.RunNoRegions'
  citywildfire      = 'Bushfire.EditorTools.CityFireProbes.RunWildfireCondition'
  cityrules         = 'Bushfire.EditorTools.CityFireProbes.RunBuildingRules'
  citysuppress      = 'Bushfire.EditorTools.CityFireProbes.RunBuildingSuppression'
  cityhydrant       = 'Bushfire.EditorTools.CityFireProbes.RunHydrantRefill'
  citywildbuild     = 'Bushfire.EditorTools.CityFireProbes.RunWildfireBuildings'
  citydeterm        = 'Bushfire.EditorTools.CityFireProbes.RunCityDeterminism'
  citysettle        = 'Bushfire.EditorTools.CityFireProbes.RunBuildingSettlement'
  citywinter        = 'Bushfire.EditorTools.CityFireProbes.RunWinterBuildingFires'
  citywatermarks    = 'Bushfire.EditorTools.CityFireProbes.RunWaterSourceMarks'
  cityroads         = 'Bushfire.EditorTools.CityFireProbes.RunCityRoads'
  cityboxes         = 'Bushfire.EditorTools.CityFireProbes.RunBuildingBoxes'
  cityocclusion     = 'Bushfire.EditorTools.CityFireProbes.RunBuildingOcclusion'
  cityfrequency     = 'Bushfire.EditorTools.CityFireProbes.RunBuildingFrequency'
  cityrange         = 'Bushfire.EditorTools.CityFireProbes.RunRangeSight'
  citybuildtarget   = 'Bushfire.EditorTools.CityFireProbes.RunBuildingTarget'
  cityexact         = 'Bushfire.EditorTools.CityFireProbes.RunExactPoint'
  citysmooth        = 'Bushfire.EditorTools.CityFireProbes.RunSmoothDriving'
  citycontroldeterm = 'Bushfire.EditorTools.CityFireProbes.RunControlDeterminism'
  citysave          = 'Bushfire.EditorTools.CityFireProbes.RunCitySave'
  airsave           = 'Bushfire.EditorTools.AirSaveProbes.Run'
  wintersave        = 'Bushfire.EditorTools.M3WinterProbes.RunWinterSaveRoundtrip'
  scooper           = 'Bushfire.EditorTools.ScooperProbes.ProbeScooper'
  m3save            = 'Bushfire.EditorTools.M3FollowupSaveProbes.Run'
  smoke             = 'Bushfire.EditorTools.SimBench.RunPlayModeSmokeTest'
  # 도시 다시 짓기 B1(2026-12-14)
  meshy             = 'Bushfire.EditorTools.CityFireProbes.RunMeshyModels'
  v2city            = 'Bushfire.EditorTools.CityFireProbes.RunCityV2'
  v2reach           = 'Bushfire.EditorTools.CityFireProbes.RunBuildingReach'
  v2bridges         = 'Bushfire.EditorTools.CityFireProbes.RunBridges'
  v2stations        = 'Bushfire.EditorTools.CityFireProbes.RunStationsV2'
  v2hydrants        = 'Bushfire.EditorTools.CityFireProbes.RunHydrantsV2'
  v2traffic         = 'Bushfire.EditorTools.CityFireProbes.RunTrafficSignals'
  v2types           = 'Bushfire.EditorTools.CityFireProbes.RunBuildingTypeRules'
  v2save            = 'Bushfire.EditorTools.CityFireProbes.RunSaveGenerator'
  v2look_roads      = 'Bushfire.EditorTools.CityFireProbes.RunRoadGeometry'
  # 도시 다듬기(2026-12-16)
  polish_holes      = 'Bushfire.EditorTools.CityFireProbes.RunModelHoles'
  polish_v2source   = 'Bushfire.EditorTools.CityFireProbes.RunMeshyV2Source'
  polish_lot        = 'Bushfire.EditorTools.CityFireProbes.RunLotGround'
  polish_repeat     = 'Bushfire.EditorTools.CityFireProbes.RunBuildingRepetition'
  polish_signals    = 'Bushfire.EditorTools.CityFireProbes.RunAllSignals'
  polish_quality    = 'Bushfire.EditorTools.CityFireProbes.RunQualityLevels'
  # 도시 블록 채우기(2026-12-17)
  blocks_oldgen     = 'Bushfire.EditorTools.CityFireProbes.RunOldGeneratorsUnchanged'
  blocks_depth      = 'Bushfire.EditorTools.CityFireProbes.RunBlockDepth'
  blocks_fill       = 'Bushfire.EditorTools.CityFireProbes.RunBlockFill'
  blocks_v2save     = 'Bushfire.EditorTools.CityFireProbes.RunV2SaveRoundtrip'
  blocks_angles     = 'Bushfire.EditorTools.CityFireProbes.RunImpostorAngles'
  blocks_equipment  = 'Bushfire.EditorTools.CityFireProbes.RunEquipmentSize'
  # 불 · 연기 · 물 새 연출 B3(2026-12-17)
  firelook_anchors  = 'Bushfire.EditorTools.CityFireProbes.RunFireAnchors'
  firelook_jam      = 'Bushfire.EditorTools.CityFireProbes.RunIntersectionJam'
  # 불 빈도 · 소방차 거리 · 겹침(2026-12-17)
  pace_fires        = 'Bushfire.EditorTools.CityFireProbes.RunBuildingPace'
  pace_park         = 'Bushfire.EditorTools.CityFireProbes.RunTruckPark'
  ladder_rules      = 'Bushfire.EditorTools.CityFireProbes.RunLadderRules'
  ladder_supertall  = 'Bushfire.EditorTools.CityFireProbes.RunSuperTallFires'
  ladder_supply     = 'Bushfire.EditorTools.CityFireProbes.RunLadderSupply'
  ladder_three      = 'Bushfire.EditorTools.CityFireProbes.RunThreeSuppliers'
  hydrant           = 'Bushfire.EditorTools.CityFireProbes.RunHydrantWater'
  ladder_return     = 'Bushfire.EditorTools.CityFireProbes.RunReturnToFire'
  highrise          = 'Bushfire.EditorTools.CityFireProbes.RunHighRiseBuildings'
  highrise_power    = 'Bushfire.EditorTools.CityFireProbes.RunHighRisePowerTable'
  highrise_spawn    = 'Bushfire.EditorTools.CityFireProbes.RunHighRiseSpawn'
  # 대주기·분사 클릭 · 사다리차 5배 · 급수차(2026-12-23)
  supply_click      = 'Bushfire.EditorTools.CityFireProbes.RunSupplyClick'
  supply_power      = 'Bushfire.EditorTools.CityFireProbes.RunSupplyPower'
  water_tender      = 'Bushfire.EditorTools.CityFireProbes.RunWaterTender'
  testmode_fire     = 'Bushfire.EditorTools.CityFireProbes.RunTestModeFire'
  auto_clump        = 'Bushfire.EditorTools.CityFireProbes.RunFireClumpingDiagnosis'
  auto_next         = 'Bushfire.EditorTools.CityFireProbes.RunAutoNextFire'
  auto_return       = 'Bushfire.EditorTools.CityFireProbes.RunAutoReturnRecharge'
  auto_cards        = 'Bushfire.EditorTools.CityFireProbes.RunCardTextsAndNames'
  # OSM 도시(2026-12-18)
  osm_cap           = 'Bushfire.EditorTools.CityFireProbes.RunFireCapExcludesSpread'
  osm_city          = 'Bushfire.EditorTools.CityFireProbes.RunOsmCity'
  # OSM 빈 땅 · 큰 건물(2026-12-18 · 생성기 v5)
  osm_empty         = 'Bushfire.EditorTools.CityFireProbes.RunOsmEmptyLand'
  osm_big           = 'Bushfire.EditorTools.CityFireProbes.RunOsmBigBuildings'
  osm_parking       = 'Bushfire.EditorTools.CityFireProbes.RunOsmParking'
  # OSM 입구 · 출입구(2026-12-19)
  osm_entrances     = 'Bushfire.EditorTools.CityFireProbes.RunOsmEntrances'
  # 길 · 주차장 진입로 · 타워 · 입구(2026-12-19 2차)
  osm_walkways      = 'Bushfire.EditorTools.CityFireProbes.RunOsmWalkways'
  osm_ramps         = 'Bushfire.EditorTools.CityFireProbes.RunOsmParkingRamps'
  osm_doors         = 'Bushfire.EditorTools.CityFireProbes.RunOsmDoorAudit'
  osm_signatures    = 'Bushfire.EditorTools.CityFireProbes.RunOsmSignatures'
  osm_modeldecals   = 'Bushfire.EditorTools.CityFireProbes.RunOsmModelDecals'
  osm_reach         = 'Bushfire.EditorTools.CityFireProbes.RunOsmWaterReach'
  # 철길 · 건널목(2026-12-23 · 생성기 v9)
  rail              = 'Bushfire.EditorTools.CityFireProbes.RunRailway'
  # 호스 직접 연결(2026-12-23)
  manual_hoses      = 'Bushfire.EditorTools.CityFireProbes.RunManualHoses'
  # 도착 위치 · 소방차 대원(2026-12-23 · claude/crew-entry)
  click_point       = 'Bushfire.EditorTools.CityFireProbes.RunClickPoint'
  crew_entry        = 'Bushfire.EditorTools.CityFireProbes.RunCrewEntry'
  # 대원 다시 들어가기 · 화살표 · 고층 10건(2026-12-24 · claude/crew-tune)
  crew_resume       = 'Bushfire.EditorTools.CityFireProbes.RunCrewResume'
  crew_highrise     = 'Bushfire.EditorTools.CityFireProbes.RunCrewHighRise'
  # 물줄기가 건물 겉면에 닿는가(2026-12-25 · claude/spray-aim)
  spray_aim         = 'Bushfire.EditorTools.CityFireProbes.RunSprayAim'
  # 항공기 높이 · 명령(2026-12-25 · claude/aircraft-check) — 출동은 기종마다 300회(AIR_SORTIES로 줄일 수 있다)
  aircraft_sorties  = 'Bushfire.EditorTools.CityFireProbes.RunAircraftSorties'
  aircraft_orders   = 'Bushfire.EditorTools.CityFireProbes.RunAircraftOrders'
  # 항공 물 효과(2026-12-25 · claude/aircraft-power)
  aircraft_table    = 'Bushfire.EditorTools.CityFireProbes.RunAircraftDropTable'
  aircraft_compare  = 'Bushfire.EditorTools.CityFireProbes.RunAircraftWildfireCompare'
}
$tool = Join-Path $PSScriptRoot 'unity_batch.ps1'
$names = @($Only -split ',' | Where-Object { $_.Trim() } | ForEach-Object { $_.Trim() })
$methods = ($checks.Keys | Where-Object { $names.Count -eq 0 -or $names -contains $_ } | ForEach-Object { "$_=$($checks[$_])" }) -join ';'
if ($DryRun) { "names=$($names.Count) methods=$($methods.Length)"; $methods -split ';' | Select-Object -First 3; return }
# 같은 프로세스에서 스크립트로 부른다 — powershell.exe -File로 넘기면 「;」가 든 -Methods가 깨진다(2026-12-14 겪음).
$common = @{ Out = $Out }
if ($Project) { $common.Project = $Project }
if ($methods) { & $tool @common -Methods $methods | Out-Null }
if ($names.Count -eq 0 -or $names -contains 'identity') {
  $dir = Join-Path (Join-Path 'D:\Unity\_BushfireTemp' $Out) 'identity'
  New-Item -ItemType Directory -Force $dir | Out-Null
  & $tool @common -Methods 'identity=Bushfire.EditorTools.PerformanceIdentity.Capture' -Extra "-identityout $dir -identityticks 3060" | Out-Null
  Get-ChildItem $dir -File | Sort-Object Name | ForEach-Object { '{0} {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.Substring(0, 8), $_.Name } |
    Add-Content (Join-Path (Join-Path 'D:\Unity\_BushfireTemp' $Out) 'summary.txt')
}
Get-Content (Join-Path (Join-Path 'D:\Unity\_BushfireTemp' $Out) 'summary.txt')
