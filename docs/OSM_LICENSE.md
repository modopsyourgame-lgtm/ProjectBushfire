# OpenStreetMap 데이터 사용 — 출처 표기 (2026-12-18)

도시 지도(도시 생성기 v4)는 **OpenStreetMap** 데이터로 만든다 — 미국 워싱턴주 스포캔의 도로 · 건물 모양 · 토지 이용 · 물 · 철도.

## 라이선스

- 데이터: © OpenStreetMap 기여자 — **Open Database License 1.0 (ODbL)**
  - 라이선스 원문: <https://opendatacommons.org/licenses/odbl/1-0/>
  - 저작권 · 출처 안내: <https://www.openstreetmap.org/copyright>
- 게임 지도는 이 데이터를 칸 20m로 굳히고 조각 넷을 이어 붙여 고친 「파생 데이터베이스」를 쓴다. 고친 내용 —
  도로 등급 둘로 묶기 · 보도 · 자전거길 · 진입로 빼기 · 건물을 칸에 맞춰 사각으로 · 조각 경계에 걸친 건물 지우기 · 길에 닿지 않는 건물 지우기 ·
  끊긴 길 잇기 · 강 이어 그리기. 가공 방법과 결과는 저장소에 그대로 공개한다(`tools/osm/` · `Data/OSM/` · [Data/OSM/README.md](../Data/OSM/README.md)).
- 이름 · 상호 · 주소 태그는 받지 않는다(받은 뒤 바로 버림 — 허용 목록은 README).

## 게임 안 표기 — 어디에 무엇을

| 자리 | 글자 |
|---|---|
| 타이틀(시작) 화면 아래 가운데, 늘 보임 | 지도 데이터 © OpenStreetMap 기여자 (ODbL) |
| 설정 화면 「닫기」 위 | 지도 데이터 © OpenStreetMap 기여자 (ODbL) · https://www.openstreetmap.org/copyright |

글자는 코드 한 곳(`Bushfire.Sim.OsmTiles.Attribution` · `CopyrightUrl`)에만 둔다 — 두 화면이 그것을 읽는다.

## 데이터를 다시 받거나 바꿀 때

받은 날 · 범위가 README에 적혀 있다. 다시 받으면 지도가 바뀌므로 README의 날짜와 `Probe OSM City (v4)`의 체크섬(코드 안 상수 = 가공본 파일)을 같이 고친다.
