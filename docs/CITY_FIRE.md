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

(이하 임시값 · 가정 · 검사는 각 단계를 마치며 채운다.)
