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
- 게임은 `processed`를 gzip + base64로 코드에 담은 `Assets/_Project/Scripts/Sim/OsmTileData.Generated.cs`(`tools/osm/gen_cs.py`)를 읽는다 —
  빌드에 파일을 따로 싣지 않는다. 검사 `Probe OSM City (v4)`가 코드 안 상수와 이 폴더 파일의 SHA-256이 같은지 매번 본다.

## 다시 만들기

```
python -I tools/osm/fetch.py Data/OSM/raw/1_downtown_river.json 47.653574 -117.431002 47.664426 -117.414998
python -I tools/osm/process.py Data/OSM/raw/1_downtown_river.json Data/OSM/processed/1_downtown_river.json 1_downtown_river 60
python -I tools/osm/gen_cs.py
```

Overpass는 같은 질의라도 받은 날의 OSM 편집 상태를 준다 — 다시 받으면 가공본과 지도가 바뀐다(그때는 이 README의 날짜 · 검사 기준을 같이 고친다).
