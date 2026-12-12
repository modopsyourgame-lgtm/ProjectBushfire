# 도시 화재 1단계 (2026-12-12 · 브랜치 `claude/city-fire-1`)

> 배경(2026-12-11 사용자 결정, 그대로): 「산불은 무조건 어려운 산불에 속하고 기본적으론 도심의 불을 끄는 걸 하자. 건물에 난 불을(단 초고층 건물 등은 어려움에 속함)」 「도심 속으로」 「꼭 호주가 아니어도 됨, 정 없으면 임의로 만들어도 좋음」 「지도는 처음부터 다 해금이 되어 있지만 나중에 항공기나 헬기를 사야 산불이 발생하는 걸로 하자」.

이 문서는 0단계 조사 보고 · 붙이는 계획 · 임시값 · 가정 목록 · 저장 이전 · 검사 결과를 한 곳에 둔다. 결정과 날짜는 [HANDOFF](HANDOFF.md) 4절.

## 0. 조사 보고 — 지금 구조가 어디서 어떻게 되나 (코드 변경 없음)

| 대상 | 파일 · 함수 | 지금 하는 일 |
|---|---|---|
| 지도 생성기 | `Sim/FireGrid.cs` `Generate()` → `GenerateBaseFuel` · `GenerateElevation` · `ComputeSlopes` · `StampForestPatches` · `StampRiver` · `StampRoads` · `StampVillages` | `config.Seed` 하나로 200×200 지도를 만든다(연료 밴드 Perlin → 고도 → 숲 덩어리 → 세로 하천 → 지도를 가로지르는 곧은 도로 → 마을 넷). 생성자 `FireGrid(config)`가 부른다. 벤치(`SimBench` 등)도 같은 생성자를 쓴다. `MapSignature()`가 연료 분포의 해시 — 이어하기가 지도를 대 본다 |
| 마을 건물 칸 | `FireGrid.StampVillages` · `FindAssetClusters` · `CountLostAssets`(892행) | 건물은 **연료 하나(`config.BuildingFuel`)인 보통 격자 칸**이다 — 산불 칸 모형으로 열이 쌓이면 붙고 타고 소진된다. 3D 건물 모형은 없고 지형 텍스처의 연료 색으로만 보인다 |
| 「마을 피해」 | `FireSimRunner.UiLeft.cs` `DrawUiSituation` · `MissionScore.Capture`(261행 `CountLostAssets`) · 영수증 「마을 소실」 | 상황 상자 셋째 칸은 탄 건물 칸 수(반 초마다 지도를 훑음). 정산은 탄 건물 칸 × 소실 단가 × 5를 상한 밖 감점(`AssetLossPenalty`)으로 뺀다 |
| 구역 해금 | `Game/RegionLayout.cs`(지도를 넷으로 자름) · `GameSession.Regions.cs`(`EligibleRegionMask` — 차고 · 헬기/비행기 보유로 열림) · `FireGrid.BindRegionRestrictions`/`IsRegionLocked` · `FireSimRunner.Regions.cs`(「새 구역이 열렸어요」 안내) · `FireGridRenderer.Regions.cs` · `Render/FireRegionSurface.cs`(덮개 · 경계) · `FireSimRunner.UiMinimap.cs`(잠긴 칸 표시) | 게임(`FireSimRunner.Awake`의 `regionUnlocks`)과 `region-unlocks` 검사에서만 켜진다. 잠긴 칸은 발화 후보 · 착화 · 명령 · 기지 인수 · 급수에서 빠진다. 저장 형식 6 `openedRegionMask` |
| 발화 스케줄러 | `Game/Mission.cs` `TickStandby` → `FireGrid.TryPickNaturalIgnition(rng)`(저수지 표집) · `SimConfig.FireScaleAtYear` · `SimultaneousIgnitionsAtYear` | 미션은 `Standby → Active → Report → (다음 화재 · 겨울)` 상태 기계다. 대기 2게임분 뒤 가연 칸 하나를 뽑아 붙이고 연차 표로 동시 발화를 더 뽑는다. 난수는 `CheckpointRandom`(저장됨). 겨울(`OffSeason`)은 발화 경로를 안 지난다. 비화는 `FireGrid.TrySpotFire`(별도 난수 `spotRng`) |
| 소방차 진화 | `Units/FireTruck.cs` `TickAuto`(담당 구역 안 가장 가까운 화선 칸 `TryFindSuppressibleCell`) → `SprayAt`(유량 = 셀당 물 ÷ 살수 시간 × 살수 속도 강화 × 훈련 배율) → `FireGrid.ApplySuppressionWater` | 우클릭(`UnitManager.CommandAt` → `OrderTruck`)이 불 칸이면 사거리(`StandoffFor`)에 세우고 도착하면 자동 살수 |
| 급수 | `Units/WaterPoint.cs` · `UnitManager.PlaceWaterPoints`(도로 · 하천 위 `WaterPointCount`개) · `AddWaterTank`(물탱크 시설) · `FireTruck.TickPlayerRefill`(`WaterPointRefillPerSecond`) · 자동 급수 `BeginAutoRefill`(가장 가까운 급수점) | 우클릭한 칸 근처에 급수점이 있으면 급수 명령. 지형 텍스처에 5×5 파란 사각 |
| 항공 투하 | `Units/Aircraft.cs` → `FireGrid.DropWater(center, radius, litres)`(반경 안 연소 칸에 물을 나눠 붓고, 맞은 칸이 0이면 다시 겨눈다) · 선 투하(대형 공중급수기 · 스쿠퍼 · SEAT) | 헬기는 지점 투하, 고정익은 선 |
| 정산 영수증 | `Mission.TickActive`(진압 · 판 제한) → `FireSettlement`(방치 그림자 끝나면 `Confirm` — 포인트 · 장부 한 번) · `GameSession.Advance`가 `publishReceipt` → `FireSimRunner.Receipt.cs` `IncidentReceipt`(알림 카드 · 보관함) · `UiReceipt.cs`(영수증 창: 받은 포인트 + 주요 세 줄 「진화한 셀 · 마을 소실 · 대원 생환」 + 세부) | PR #16의 비동기 확정 구조 |

## 1. 붙이는 계획 (명세와 충돌 없음)

- **세션 스위치 하나 — 「도시 화재 규칙」(`GameSession`의 `cityFires`).** 게임(`FireSimRunner`의 보통 실행)과 도시 검사에서만 켠다. 옛 구역 해금이 `regionUnlocks`로 그랬던 것과 같은 자리다.
  켜면 ① 새 게임이 **도시 지도**로 시작 ② **건물 화재 시스템**이 붙고 ③ **산불 조건**(항공 장비 보유 뒤 · 여름만)이 걸린다. 끄면(벤치 · 기존 검사) 지금과 똑같다.
- **지도 생성기는 둘.** `FireGrid`에 지도 종류(`MapKind` — 숲 · 도시)를 둔다. 숲(기본)은 지금 `Generate()` 그대로(벤치 · 기존 검사 · 옛 저장). 도시는 같은 숲 규칙으로 바탕을 깐 뒤 가운데를 평탄화하고 도심 · 주택가 · 격자 도로 · 소화전을 찍는다.
  도시 배치(건물 목록 · 소화전 · 구역 반지름 · 기지 후보 목표점)는 격자가 들고 있고(`CityLayout`), 소방서 후보 · 항공 기지 후보는 도시일 때만 그 목표점을 쓴다.
- **건물 화재는 별도 시스템**(`Sim/BuildingFires.cs`). 격자가 참조를 들고(`FireGrid.Buildings`, 기본 null) — 소방차는 격자만 알므로 거기서 찾는다(레이어 규칙 3). 건물 칸은 격자에서 **직접 착화하지 않는다** — 타는 산불 칸이 건물 칸에 열을 조금이라도 주면(맞닿으면) 그 건물에 불을 붙인다(지금 「마을 피해」 규칙을 이 시스템으로 옮김. 처음 계획은 착화 문턱이었는데 마당 풀 한 칸으로는 집에 안 붙어 명세의 「닿으면」과 어긋나 바꿨다 — 4단계). 벤치는 `Buildings`가 null이라 분기 하나 말고는 같은 경로다.
  난수는 미션 · 비화와 다른 별도 스트림(`CheckpointRandom`, 저장됨).
- **산불 조건.** 미션은 그대로 두고 `Standby`의 자연 발화만 막는다(항공 장비 보유 전 · 도시 칸은 후보에서 뺀다). 비화도 산불이 열리기 전에는 끈다. 건물 불이 초지 · 관목에 옮긴 불은 미션이 받아 `Active` 판으로 정산한다(기존 산불 정산 그대로).
- **구역 잠금 삭제.** `RegionLayout` · 구역 덮개 · 경계 · 명령 거부 · 인수 거부 · 「새 구역」 안내 · 미니맵 잠김 표시를 지운다. 안내 자리는 「산불 시작」 안내가 쓴다.
- **정산.** 건물 불 하나(번진 건물 포함)가 다 꺼지거나 무너지면 그 자리에서 정산한다(방치 그림자 없음 — 즉시 확정). 영수증은 기존 `IncidentReceipt`에 건물 정산을 담는 갈래를 더한다. 포인트는 정산에서 한 번만.
- **저장 형식 7.** 지도 종류 · 건물 상태 · 소화전은 지도에서 다시 만들고 상태만 저장 · 산불 열림. 형식 6 이하는 숲 지도로 불러오고 기존 마을 건물에 건물 화재를 붙인다.

## 2. 기본 시드 지도 (12345 · `Probe City Map`)

건물 1,690채(낮음 1,387 · 고층 298 · 초고층 5) · 건물 칸 2,497 · 유칼립투스림 16.7% · 도시 밖 가연지 96.6% · 소화전 363개.
같은 시드는 같은 도시(지도 서명 · 건물 · 소화전), 시드 777은 1,700채(낮음 1,366 · 고층 329 · 초고층 5) · 소화전 370개.
본부는 도심 안, 차고 후보 넷은 주택가, 헬기장 후보 셋은 도시 가장자리, 활주로 후보 둘은 도시 밖.

## 3. 임시값 (전부 M5에서 다시 정한다 · `SimConfig.asset` City 절)

| 항목 | 값 | 필드 |
|---|---|---|
| 도심 반지름 · 도시 반지름 | 30칸(600m · 지름 1.2km) · 70칸(1.4km) | `cityDowntownRadiusCells` · `cityRadiusCells` |
| 블록 · 도심 건물 · 도심 고층 비율 | 10칸 · 2×2 · 0.75 | `cityBlockCells` · `cityDowntownBuildingCells` · `cityDowntownHighFraction` |
| 초고층 | 5채 · 도심 한가운데 12칸 안 | `citySuperTallCount` · `citySuperTallRadiusCells` |
| 주택가 집 확률 · 고층 비율 · 공원 블록 | 0.6 · 0.08 · 0.12 | `cityHouseChance` · `cityResidentialHighFraction` · `cityParkBlockFraction` |
| 소화전 간격 | 도시 도로 8칸마다 | `cityHydrantSpacingCells` |
| 불 세기 | 붙을 때 5 · 게임 1분에 +2 · 세기 100으로 30게임분이면 무너짐 | `buildingFireStartIntensity` · `buildingFireGrowthPerGameMinute` · `buildingCollapseGameMinutes` |
| 번짐 | 가장자리 틈 3칸 안 · 게임분당 0.004 × 세기/100 × 바람 배수(1 + 1.5 × 바람 쪽 성분, 최소 0.25) | `buildingSpreadRangeCells` · `buildingSpreadChancePerGameMinute` · `buildingSpreadWindBoost` |
| 무작위 발화 | 평균 90게임분에 한 번 · 동시 1년 차 2곳 · 해마다 +1 · 최대 5 · 낮은 · 고층만 | `buildingFireMeanIntervalGameMinutes` · `buildingFireMaxActive*` |
| 첫 불 | 새 게임 게임 2분 · 본부에서 12~30칸 낮은 건물 | `firstBuildingFire*` |
| 건물 → 초지 · 관목 | 세기 80 이상 · 게임분당 0.02 · 여름만 | `buildingVegetationIgnite*` · `buildingIgnitesFuels` |
| 진압 | 소방차 1대 게임 1분에 −6(훈련 · 살수 속도 강화 배수) · 고층 절반 · 헬기 · 항공 투하 한 번 −25 | `truckBuildingSuppressionPerGameMinute` · `highRiseSuppressionFactor` · `aerialBuildingDropReduction` |
| 소화전 급수 | 급수 지점의 1.5배 빠름 | `hydrantRefillMultiplier` |
| 정산 | 끈 건물 +300 · 무너진 건물 −500 | `buildingExtinguishPoints` · `buildingCollapsePenalty` |

## 4. 가정 목록 (명세에 없어 가장 단순하게 정한 것)

1. 동시 사건 상한은 무작위로 난 건물 불만 센다(산불이 붙인 건물 사건은 상한 밖).
2. 끈 건물은 다시 탈 수 있다. 다시 안 타는 것은 무너진 건물뿐이다.
3. 고층 진화 절반은 소방차에만 건다. 헬기 · 항공 투하는 고층도 한 번 −25.
4. 산불이 붙인 건물은 산불 하나당 사건 하나로 묶어 정산한다.
5. 「산불 칸이 건물에 닿으면」 = 타는 칸이 건물 칸에 열을 조금이라도 주면 붙는다(착화 문턱이 아니다 — 문턱이면 마당 풀 한 칸으로는 집에 안 붙었다).
6. 건물(세기 80 이상) → 초지 · 관목 착화는 여름에만, 산불 판을 연다(산불이 열리기 전에도 — 그래서 큰 불이 될 수 있다). 겨울은 안 붙는다.
7. 비화(불티)도 산불이 열리기 전에는 끈다.
8. 소방차는 담당 구역 안 타는 건물을 산불 화선보다 먼저 맡는다.
9. 고정익 선 투하가 같은 건물을 여러 칸 지나도 1.5시뮬초 안에는 한 번만 −25(저장하지 않는다).
10. 첫 불은 튜토리얼 유무와 무관하게 새 게임 게임 2분에 본부 12~30칸 낮은 건물.
11. 소화전은 도로 위 점이라 기지 자리를 막지 않는다. 숲 지도(옛 저장)에는 소화전이 없다.
12. 헬기 상점 해금은 기존대로 4년 차 — 그래서 산불은 빨라야 4년 차 여름부터다.
13. 무너진 건물은 탄 칸 색으로 어둡게만 그린다 — 3D 건물이 없어 「낮게」는 2단계(건물 겉모습)에서.
14. 「지킨 건물」 = 사건 건물 옆(번짐 거리 3칸 안)에 있었는데 끝까지 안 탄 건물(초고층 · 이미 무너진 건물 제외).
15. 정산이 음수면 보유 포인트에는 0으로 들어간다(산불 판과 같다). 알림 · 영수증의 「받은 포인트」는 순액(음수 포함)을 보여 준다 — 산불 영수증과 같은 모양.
16. 번짐 · 초지 착화 확률은 명세에 값이 없어 정했다. 결정성 검사에서 아무도 안 끄면 200게임분에 452채가 타 낮췄다(0.06 → 0.004, 0.05 → 0.02).
17. 건물 화재 사건은 한 해 장부의 「불」 수에 센다.
18. 상점 「분사량」 막대 = 셀당 물 ÷ 살수 시간 × 살수 속도 강화(L/초). 항공기는 「없음」.
19. 명령 칸 「급수」를 새로 만들었다(고른 소방차 → 가장 가까운 급수 지점 · 소화전 포함). 튜토리얼 6단계가 「명령 칸의 '급수'」를 가리켜서다. 본부 차고에 든 차는 대상이 아니다.
20. 불난 건물을 우클릭하면 근처에 소화전이 있어도 급수가 아니라 출동이다(불 우선).
21. 튜토리얼 진행 저장 값(정수)의 뜻이 바뀌었다 — 옛 진행 값은 새 단계로 읽힌다.
22. 산불 판이 열려 있는 동안 건물에 뿌린 물도 그 판의 물값에 들어간다(물 계기가 하나다).
23. 계절이 바뀌면 유닛은 기지로 돌아간다(옛 규칙 그대로) — 건물 불은 계절을 넘어 이어진다.
24. 확인용 실행기 ②~④는 새 게임 첫 불 예약을 지우고 정해 둔 불만 놓는다. ②의 세 곳은 본부 차가 명령 없이 가지 않는 22~50칸.

## 5. 저장 형식 7과 옛 저장 이전

- **형식 7** · `GameSnapshot.buildings`(`BuildingFiresState`) — 타는 · 무너진 건물만(세기 · 세기 100에 머문 분 · 사건), 안 끝난 사건(건물 · 끈 · 무너진 목록), 건물 화재 난수 · 시계 · 첫 불 예약 · 누계. 지도 종류(`world.mapKind`) · 산불 열림(`wildfireUnlocked`).
  건물 목록과 소화전은 저장한 시드에서 지도를 다시 만들어 얻고, 저장한 높이 등급 · 소화전 자리와 대 본다 — 다르면 지도 서명과 같이 이어하기를 거부하고 지금 게임을 지킨다. 구역 해금 값은 없다(형식 6의 `openedRegionMask`는 읽지 않는다). 기본 시드 저장 약 10KB.
- **형식 3 · 4 · 5 · 6 → 7** · 옛 저장은 전부 숲 지도라 숲 지도 그대로 읽는다. 마을 건물(건물 연료 칸)을 칸마다 1×1 낮은 집으로 보아 건물 불을 붙인다(기본 시드 319채 · 전부 멀쩡한 채 · 첫 불 예약 없음). 헬기 · 고정익을 지금 가졌으면(상점 레벨 1 이상) 산불이 열린 채로 읽는다(알림 없이).
- **한계** · 옛 게임은 도시가 되지 않는다(도시는 새 게임만) · 옛 마을 집은 연료 칸 하나하나라 서로 붙어 있어 잘 번진다 · 소화전이 없다(옛 급수 지점 · 물탱크만) · 항공기를 잃은 옛 게임은 산불이 닫힌 채 시작한다(숲 지도인데 산불이 없다 — 헬기를 사면 다시 열린다) · 옛 진행 중 튜토리얼 값은 새 단계로 읽힌다.

## 6. 검사 (2026-12-12 · Unity 6000.3.21f1)

- **컴파일 · 빌드** — 경고 0 · 오류 0. Windows 릴리스 `Builds/WindowsCityFire_6000.3.21/ProjectBushfire.exe`(104MB). `Validate Assets` ✔(새 한글 문구는 `HudGlyphs` 글자 목록에 넣었다).
- **Windows 자동 회귀** `tools/run_windows_selftests.ps1` — 50/50 통과(새 `city-winter` · `city-shots` · `city-tutorial` 1280×720 · 1920×1080 포함, `ui-layout` 세 UI 크기 · `settle-freeze` 포함). 픽스처는 `D:\Unity\_uifixtures`(형식 6 저장 — 형식 7 이전 경로를 플레이어에서 지난다).
- **정산 · 발화 프레임** — `settle-freeze` 8배속 정산 · 확정 최장 18.93ms(PR #22 17.57ms · 기준 50ms). 자연 발화 5회(`IgnitionCheck` · 연차 6 형식 6 저장 · 1440×900 창) 28.22 · 14.48 · 14.21 · 15.18 · 13.76ms(전 34.51 · 17.92 · 17.30 · 21.52 · 17.89ms). 같은 실행에서 옛 숲 저장의 마을 집이 산불에서 붙어 정산됐다(`[건물 화재] 1번 · 마을 · 산불에서 붙음` → +300).
- **실행기 네 개** — `-m3launchcheck`로 넷 다 PASS(① 튜토리얼 첫 불 대기 ② 건물 불 3곳 ③ 4년 차 헬기 · 헬기장 직후 산불 열림 ④ 1년 차 겨울 건물 불 1곳 · 첫 겨울 안내).
- **에디터 검사 28개** 통과 — `Validate Assets` · 영수증 · 정산 멈춤 · 저장 왕복 · 셸 흐름 · 차고 배치 · 출입 · 재생 시계 · 셀 동일성 · 높이 셀 동일성 · 성능 동일성 · 도시 검사 ①~⑫ · 항공 · 겨울 · 형식 5 저장 · 스쿠퍼 · Play 연기. 명령은 `Bushfire.EditorTools.CityFireProbes.Run…`(메뉴 Tools > ProjectBushfire > City Fire).
- **벤치 경로 셀 동일성** — `PerformanceIdentity.Capture`의 네 파일(`round-0/1 .cells · .hashes`) SHA-256 앞 8자리 `F7AE6427 · C9D6CB85 · 7C16BE20 · 9C860575`, main(`e571cfb`)과 비트 단위로 같다. 벤치는 숲 지도 · 건물 화재 끔이다.
- **새 검사가 바꾸기 전 동작에서 실패하는가** — 검사마다 지키는 동작을 바꾸기 전 모습으로 되돌린 변이를 하나씩 넣어 돌렸다(옛 커밋에는 건물 화재 형식이 없어 검사가 컴파일되지 않는다). 13개 전부 ✘.

  | 검사 | 되돌린 동작 | 결과 |
  |---|---|---|
  | ① 도시 생성 | 게임도 숲 생성기 | ✘ 도시 배치 없음 |
  | ② 구역 잠금 없음 | 잠긴 구역 질의 · 명령 거부 | ✘ `GameSession.IsRegionLocked` 남음 · 명령 4/6 |
  | ③ 산불 조건 | 산불이 늘 남 | ✘ 항공 장비 없이 숲 산불 · 겨울 산불 |
  | ④ 커짐 · 번짐 · 무너짐 | 번짐 없음 | ✘ 이웃 번짐 0 · 바람 효과 0 |
  | ⑤ 진압 | 소방차 물이 세기를 안 내림 | ✘ 세기 +8(기대 −16) · 훈련 · 고층 절반 |
  | ⑥ 소화전 | 소화전 급수 지점 없음 | ✘ 소화전 0개 |
  | ⑦ 산불 ↔ 건물 | 산불이 집 칸을 그냥 태움(옛 마을 피해) | ✘ 건물 불 안 붙음 |
  | ⑧ 정산 | 포인트가 두 번 들어감 | ✘ 보유 +600 |
  | ⑨ 겨울 건물 불(에디터) | 겨울에는 건물 불 없음 | ✘ 0건 |
  | ⑨ 16배속 해제(Windows `city-winter`) | 불이 타도 16배속 | ✘ 1개 |
  | ⑩ 튜토리얼 · 첫 겨울(Windows `city-tutorial`) | 건물 불 알림이 안내를 안 넘김 · 첫 겨울에 소각 안내까지 | ✘ 17개 |
  | ⑪ 결정성 | 건물 화재 난수가 시각에서 | ✘ 같은 시드가 다름 |
  | ⑫ 저장 형식 7 | 형식 6처럼 건물 상태를 저장 안 함 | ✘ 바뀐 건물 0채 · 왕복 · 이어서 60분 |
- **캡처**(`D:\Unity\_cityregress\…` — 저장소 밖) — 도시 전체 `city-shots\city-overview.png` · 도심/주택가/숲 경계 `city-shots\city-boundary.png` · 타는 건물과 세기 막대 `city-shots\city-building-fire.png` · 무너진 건물 `city-shots\city-collapsed.png` · 소화전과 급수 중인 소방차 `city-shots\city-hydrant-refill.png` · 산불 시작 알림 `city-shots\city-wildfire-start.png` · 겨울 건물 불 `city-winter\city-winter-fire.png` · 튜토리얼 `city-tutorial-1920x1080\tutorial-*.png`.
- **확인용 실행기** — `Builds/WindowsCityFire_6000.3.21/` 옆에 넷(원본은 저장소 `Launchers/City/`). 저장은 `%LOCALAPPDATA%\ProjectBushfire\CityFire1\<이름>`(실제 저장과 따로).
  ① `01-NewGame-Tutorial.cmd` 새 게임 · 튜토리얼 켜짐 ② `02-Summer1-ThreeBuildingFires.cmd` 1년 차 여름 · 건물 불 3곳 ③ `03-Summer4-HeliJustBought.cmd` 4년 차 여름 · 헬기장과 경헬기를 막 산 상태(산불 열림 알림) ④ `04-Winter1-OneBuildingFire.cmd` 1년 차 첫 겨울 · 건물 불 1곳 · 첫 겨울 안내.
