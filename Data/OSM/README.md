# OpenStreetMap 원본 · 가공본 — 도시 생성기 v4 (2026-12-18)

도시 지도(생성기 v4)는 미국 워싱턴주 **스포캔(Spokane, WA)** 의 OpenStreetMap 데이터 조각 넷을 이어 붙여 만든다.

- **출처**: OpenStreetMap 기여자 — Overpass API(`https://overpass-api.de/api/interpreter`)
- **받은 날**: 2026-12-18 (한국 시간)
- **라이선스**: Open Database License 1.0 — <https://opendatacommons.org/licenses/odbl/1-0/> · 저작권 안내 <https://www.openstreetmap.org/copyright>
- **표기**: 게임 타이틀 화면 아래 · 설정 화면에 「지도 데이터 © OpenStreetMap 기여자 (ODbL)」 ([docs/OSM_LICENSE.md](../../docs/OSM_LICENSE.md))

## 조각 넷 (남 · 서 · 북 · 동, WGS84 · 1.2km 정사각)

| 조각 | 무엇 | 가운데 | S W N E |
|---|---|---|---|
| ① `1_downtown_river` | 도심 + 스포캔 강(리버프런트 공원) | 47.6590, -117.4230 | 47.653574 -117.431002 47.664426 -117.414998 |
| ② `2_grid_emerson` | 격자 주택가(에머슨-가필드) | 47.6850, -117.4220 | 47.679574 -117.430006 47.690426 -117.413994 |
| ③ `3_industrial_east_central` | 공업 · 철도 · 창고(이스트 센트럴) | 47.6560, -117.3620 | 47.650574 -117.370002 47.661426 -117.353998 |
| ④ `4_suburb_indian_trail` | 막다른 길 교외(인디언 트레일 북쪽) | 47.7440, -117.4870 | 47.738574 -117.495015 47.749426 -117.478985 |

교외 조각은 처음 후보(스포캔 밸리 47.625, -117.25)에 매핑된 건물이 77채뿐이라 북서쪽 인디언 트레일로 바꿨다.

## 무엇을 받았나 — 이름 · 상호는 안 받는다

Overpass 질의(`tools/osm/fetch.py`)는 `highway` · `building` · `landuse` · `waterway` · `natural=water` · `railway` 요소의 모양만 받고,
태그는 아래 목록만 남긴다. **`name` · 상호 · 주소 · 전화 등 다른 태그는 받은 뒤 바로 버려 파일에 없다.**

`highway service access motor_vehicle building building:levels height min_height landuse waterway natural water railway usage bridge tunnel layer area junction oneway`

## 파일

- `raw/<조각>.json` — Overpass 응답에서 위 태그만 남긴 것(`out body geom` · 요소마다 좌표 포함) + `bbox`.
- `processed/<조각>.json` — `tools/osm/process.py`가 칸 20m · 60×60칸으로 굳힌 것: 도로 줄(등급 3 간선 = motorway · trunk · primary · secondary · 연결로 /
  등급 2 보조 = tertiary · residential · unclassified · living_street · 차가 다니는 service · road. 보도 · 자전거길 · 오솔길 · 진입로 · 주차장 통로 · 사유 도로 · 터널은 뺌),
  철도 칸, 물 칸(natural=water · riverbank 다각형 + 강 · 운하 중심선), 칸 가운데의 토지 이용(r 주거 · c 상업 · i 공업 · g 녹지 · . 그 밖),
  건물(칸 목록 · 높이 m = height → building:levels × 3m · 모르면 -1 · 면적 m² · building 값 · 조각 경계에 잘렸나). 차고 · 헛간 · 카포트 · 지붕 · 오두막 · 40m² 미만은 뺐다.
- `raw/<조각>.extra.json` · `raw/<조각>.extra2.json` — 보충 추출(2026-12-18 · `tools/osm/fetch_extra.py` · `fetch_extra2.py` · 원본 raw는 그대로).
  extra = 주차장(`amenity=parking` · `landuse=parking`) · 녹지 외곽선 / extra2 = 학교 · 대학 · 유치원(`amenity`) · 운동장 · 경기장 · 트랙 · 체육 시설(`leisure`) · 묘지(`amenity=grave_yard` · `landuse=cemetery` · `landuse=education`).
  둘 다 위와 같은 태그 걸러내기(이름 없음). ① 도심은 extra2 요소가 0개였다(다른 Overpass 서버로도 확인).
- 가공본에 생성기 v5 · v6이 쓰는 칸을 더했다 — `parking` · `green` 칸(v5) · 건물 외곽선 `p`(여러 칸 건물 · 격자 좌표) · 주차장 외곽선 `lots`(지상 주차장만) ·
  열린 땅 `open`(p 공원 · t 운동장 · s 학교 · m 묘지 · 칸마다 한 글자). 옛 칸은 한 바이트도 안 바뀐다(가공본 SHA 2026-12-18 2차 358C6EB67E1F · 5FEBD16422E2 · 4200D0C243C9 · CA5381AE9FF6).
  2026-12-19에 다층 주차장 건물에 `pk`: 1을 달았다(생성기 v7 주차 타워 · ① 9채 · ③ 1채 — SHA 7CCB2CD02B4B · 5FEBD16422E2 · A46296AC0068 · CA5381AE9FF6).
- **주차장에 딸린 길 · 진입 지점 · 보행 광장(2026-12-19 · 생성기 v8 재료)** — 가공본 맨 뒤에 칸 넷을 더했다. 생성기 v4~v7은 안 읽는다.
  옛 칸은 값도 바이트도 그대로다(옛 파일에서 닫는 중괄호만 뺀 것이 새 파일의 앞부분). 그때 가공본 SHA 797B3125B7AB · 6289FD5E5871 · 0F00596C60DD · 87FB724BFB68(① ② ③ ④).
- **선로 중심선 `tracks`(2026-12-23 · 생성기 v9)** — 가공본 맨 뒤에 `tracks`(`[{"p":[x,y,…]}]` · 조각 칸 실수)를 더했다. raw의 `railway`(rail · light_rail · siding · spur · yard · 터널 · 관광 선로 빼고)를
  나란한 줄(3칸 안)끼리 가운데 한 묶음으로 합치고 평행 도로에서 밀어낸 것(`tools/osm/process.py`의 `rail_tracks`). v8 이하는 안 읽는다. 옛 칸은 바이트까지 그대로.
  **지금 가공본 SHA 11753AA65867 · 4D4DCD4D10D1 · 55126404BB26 · 465D4E8C63A1**(① ② ③ ④).
  좌표는 `lots`와 같은 조각 칸 실수(1.0 = 20m · 조각 왼쪽 아래 원점 · x 동 · y 북).
  - `rk` — 도로 줄마다 비트 하나(`roads`와 같은 길이 · 차례). **1** 원본 길이 `highway=service` / **2** 조각 안 길이의 50% 이상이 주차장 다각형 **하나** 안 /
    **4** 길의 끝점(조각 안)이 주차장 다각형 안(외곽선 ±1m 포함 — 진입로는 흔히 외곽선 위의 점에서 끝난다). 2 · 4는 service 길에만 서고 그 밖의 길은 0.
    한 길이 조각 경계에서 여러 줄로 끊겼으면 줄마다 같은 값.
  - `rl` — 그 줄이 딸린 주차장 번호(`lots` 차례). 비트 2면 안에 든 길이가 가장 긴 다각형, 비트 4뿐이면 끝점이 든 다각형. 비트 2 · 4가 없거나 다층 · 건물 주차장이면 -1.
  - `access` — `{"l","x","y","dx","dy","k"}` 목록(주차장 번호 차례). 주차장에 딸린 길이 **공용 도로**(도로 줄이 있고 비트 2 · 4가 없는 길 — 일반 도로 · 깃발 없는 service · 골목)와 점(원본 한 파일 안의 점 번호)을 나누는 자리.
    딸린 길 = 도로에서 뺀 service 길(`parking_aisle` · `driveway` · 드라이브스루 · 사유 길 — 터널 · 건물 통과 · `access=no` · 비상 통로는 뺌) + 비트 2 · 4가 선 도로 줄.
    공용 도로의 점에서 길을 끊고, 공용이 아닌 점을 나누는 토막끼리 묶어, 묶음이 1m 넘게 들어간(또는 묶음의 길 끝점이 놓인) 주차장마다 묶음의 만나는 점을 전부 적는다.
    `x` · `y` 만나는 점(도로 중심선 위) · `dx` · `dy` 그 점에서 길을 따라 10m 간 자리를 향하는 단위 벡터 · `k` 만나는 길의 종류(`aisle` · `driveway` · `service`).
    같은 주차장의 점이 3m 안이면 하나로. 다층 · 건물 주차장(번호 -1)과 조각 밖의 만나는 점은 안 적는다. 통로가 OSM에 안 그려진 주차장은 항목이 없다.
  - `plaza` — `{"p": 바깥 고리}` 목록(`lots`와 같은 규칙 · 닫는 점 없음). `highway=pedestrian` · `area=yes` 닫힌 길. `place=square` · `leisure=plaza`는 받은 태그에 없다(이름도 없다). ①에만 13곳.
  - 주차장 다각형 = `lots` 전부 + 다층 · 건물 주차장(`parking=multi-storey` 또는 `building` 태그 · 번호 -1). 원본과 보충 추출을 따로 받았으므로 점 번호가 아니라 모양(점이 다각형 안인가)으로 댄다.
  - 숫자(2026-12-19): 도로 줄 274 · 185 · 226 · 117 중 비트 2 또는 4가 선 줄 48 · 22 · 8 · 12 / 진입 지점 161 · 40 · 39 · 21 / 진입 지점이 있는 주차장 77/95 · 17/27 · 17/20 · 7/7.
- 게임은 `processed`를 gzip + base64로 코드에 담은 `Assets/_Project/Scripts/Sim/OsmTileData.Generated.cs`(`tools/osm/gen_cs.py`)를 읽는다 —
  빌드에 파일을 따로 싣지 않는다. 검사 `Probe OSM City (v4)`가 코드 안 상수와 이 폴더 파일의 SHA-256이 같은지 매번 본다.

## 다시 만들기

```
python -I tools/osm/fetch.py Data/OSM/raw/1_downtown_river.json 47.653574 -117.431002 47.664426 -117.414998
python -I tools/osm/process.py Data/OSM/raw/1_downtown_river.json Data/OSM/processed/1_downtown_river.json 1_downtown_river 60
python -I tools/osm/gen_cs.py
```

Overpass는 같은 질의라도 받은 날의 OSM 편집 상태를 준다 — 다시 받으면 가공본과 지도가 바뀐다(그때는 이 README의 날짜 · 검사 기준을 같이 고친다).
