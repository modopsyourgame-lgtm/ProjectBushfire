"""
Meshy 모델의 중간 단계(LOD1) 만들기 — 도시 다시 짓기 B1(2026-12-14).

    python tools/meshy_lod.py <원본 glb 폴더> <출력 폴더> [비율 0.10]

원본 glb(메시 1 · 프리미티브 1 · 노드 변환 없음 — Meshy 게임용 판)를 읽어 **꼭짓점 묶기(vertex clustering)** 로 면 수를 줄인 glb를 쓴다.
  - 모델의 가장 긴 변을 n칸으로 나눈 격자에서 같은 칸의 꼭짓점을 하나로 묶는다. 묶음의 자리는 평균, 노멀 · UV는 평균에 가장 가까운
    실제 꼭짓점의 값(UV를 평균하면 텍스처 이음매가 뭉개진다). 같은 묶음끼리 이은 면(납작한 면) · 겹친 면은 버린다.
  - n을 이분 탐색해 면 수가 원본의 비율(기본 10%)에 가장 가깝게 한다.
  - 출력은 기하만(POSITION · NORMAL · TEXCOORD_0 · 색인) — 재질 · 텍스처는 Unity가 LOD0과 같은 재질을 쓴다(UV가 같은 좌표계).
  - numpy만 쓴다(외부 패키지 설치 없음). 원본 폴더는 읽기만 한다.
나무 두 개(street_tree · eucalyptus_tree)는 중간 거리부터 빌보드라 만들지 않는다.
"""
import glob
import json
import os
import struct
import sys

import numpy as np

SKIP = {"street_tree", "eucalyptus_tree"}
COMPONENT = {5121: np.uint8, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
WIDTH = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}


def read_glb(path):
    data = open(path, "rb").read()
    magic, version, length = struct.unpack("<III", data[:12])
    assert magic == 0x46546C67, path
    json_len, json_type = struct.unpack("<II", data[12:20])
    doc = json.loads(data[20:20 + json_len])
    offset = 20 + json_len
    bin_len, bin_type = struct.unpack("<II", data[offset:offset + 8])
    binary = data[offset + 8:offset + 8 + bin_len]
    return doc, binary


def accessor(doc, binary, index):
    acc = doc["accessors"][index]
    view = doc["bufferViews"][acc["bufferView"]]
    dtype = COMPONENT[acc["componentType"]]
    width = WIDTH[acc["type"]]
    start = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
    stride = view.get("byteStride", 0)
    count = acc["count"]
    item = np.dtype(dtype).itemsize * width
    if stride and stride != item:
        raw = np.frombuffer(binary, dtype=np.uint8, count=stride * count, offset=start).reshape(count, stride)[:, :item]
        array = np.frombuffer(raw.tobytes(), dtype=dtype)
    else:
        array = np.frombuffer(binary, dtype=dtype, count=count * width, offset=start)
    return array.reshape(count, width) if width > 1 else array.copy()


def cluster(positions, normals, uvs, tris, cells):
    lo = positions.min(axis=0)
    span = (positions.max(axis=0) - lo).max()
    size = span / cells
    keys = np.floor((positions - lo) / size).astype(np.int64)
    keys = np.minimum(keys, cells)
    flat = (keys[:, 0] * (cells + 1) + keys[:, 1]) * (cells + 1) + keys[:, 2]
    unique, inverse = np.unique(flat, return_inverse=True)
    groups = len(unique)
    counts = np.bincount(inverse, minlength=groups).astype(np.float64)
    mean = np.zeros((groups, 3))
    for axis in range(3):
        mean[:, axis] = np.bincount(inverse, weights=positions[:, axis], minlength=groups) / counts
    # 묶음마다 평균에 가장 가까운 실제 꼭짓점 — 노멀 · UV를 그 꼭짓점에서 가져온다.
    distance = ((positions - mean[inverse]) ** 2).sum(axis=1)
    order = np.lexsort((distance, inverse))
    first = np.ones(len(order), dtype=bool)
    first[1:] = inverse[order][1:] != inverse[order][:-1]
    representative = np.empty(groups, dtype=np.int64)
    representative[inverse[order][first]] = order[first]

    mapped = inverse[tris]
    keep = (mapped[:, 0] != mapped[:, 1]) & (mapped[:, 1] != mapped[:, 2]) & (mapped[:, 0] != mapped[:, 2])
    mapped = mapped[keep]
    canonical = np.sort(mapped, axis=1)
    _, first_tri = np.unique(canonical, axis=0, return_index=True)
    mapped = mapped[np.sort(first_tri)]

    used, remap = np.unique(mapped, return_inverse=True)
    new_tris = remap.reshape(-1, 3).astype(np.uint32)
    new_positions = mean[used].astype(np.float32)
    new_normals = normals[representative[used]].astype(np.float32)
    lengths = np.linalg.norm(new_normals, axis=1, keepdims=True)
    new_normals = new_normals / np.maximum(lengths, 1e-8)
    new_uvs = uvs[representative[used]].astype(np.float32)
    return new_positions, new_normals, new_uvs, new_tris


def simplify(positions, normals, uvs, tris, ratio):
    target = len(tris) * ratio
    lo, hi = 4, 600
    best = None
    while lo <= hi:
        mid = (lo + hi) // 2
        result = cluster(positions, normals, uvs, tris, mid)
        count = len(result[3])
        if best is None or abs(count - target) < abs(len(best[3]) - target):
            best = result
        if count < target:
            lo = mid + 1
        else:
            hi = mid - 1
    return best


def write_glb(path, positions, normals, uvs, tris):
    index_type = 5123 if len(positions) < 65535 else 5125
    indices = tris.astype(np.uint16 if index_type == 5123 else np.uint32).reshape(-1)
    chunks = [positions.tobytes(), normals.tobytes(), uvs.tobytes(), indices.tobytes()]
    views, offset, binary = [], 0, b""
    for i, chunk in enumerate(chunks):
        pad = (-len(binary)) % 4
        binary += b"\0" * pad
        offset = len(binary)
        view = {"buffer": 0, "byteOffset": offset, "byteLength": len(chunk)}
        view["target"] = 34963 if i == 3 else 34962
        views.append(view)
        binary += chunk
    binary += b"\0" * ((-len(binary)) % 4)
    doc = {
        "asset": {"version": "2.0", "generator": "ProjectBushfire tools/meshy_lod.py"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"mesh": 0}],
        "meshes": [{"primitives": [{"attributes": {"POSITION": 0, "NORMAL": 1, "TEXCOORD_0": 2}, "indices": 3, "mode": 4}]}],
        "buffers": [{"byteLength": len(binary)}],
        "bufferViews": views,
        "accessors": [
            {"bufferView": 0, "componentType": 5126, "count": len(positions), "type": "VEC3",
             "min": positions.min(axis=0).tolist(), "max": positions.max(axis=0).tolist()},
            {"bufferView": 1, "componentType": 5126, "count": len(normals), "type": "VEC3"},
            {"bufferView": 2, "componentType": 5126, "count": len(uvs), "type": "VEC2"},
            {"bufferView": 3, "componentType": index_type, "count": len(indices), "type": "SCALAR"},
        ],
    }
    text = json.dumps(doc, separators=(",", ":")).encode("utf-8")
    text += b" " * ((-len(text)) % 4)
    total = 12 + 8 + len(text) + 8 + len(binary)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, total))
        f.write(struct.pack("<II", len(text), 0x4E4F534A))
        f.write(text)
        f.write(struct.pack("<II", len(binary), 0x004E4942))
        f.write(binary)


def main():
    source, output = sys.argv[1], sys.argv[2]
    ratio = float(sys.argv[3]) if len(sys.argv) > 3 else 0.10
    os.makedirs(output, exist_ok=True)
    print(f"{'모델':24} {'원본 면':>8} {'LOD1 면':>8} {'비율':>6}")
    for path in sorted(glob.glob(os.path.join(source, "*.glb"))):
        name = os.path.splitext(os.path.basename(path))[0]
        if name in SKIP:
            print(f"{name:24} {'(나무 · 빌보드)':>24}")
            continue
        doc, binary = read_glb(path)
        primitive = doc["meshes"][0]["primitives"][0]
        attributes = primitive["attributes"]
        positions = accessor(doc, binary, attributes["POSITION"]).astype(np.float64)
        normals = accessor(doc, binary, attributes["NORMAL"]).astype(np.float64)
        uvs = accessor(doc, binary, attributes["TEXCOORD_0"]).astype(np.float64)
        tris = accessor(doc, binary, primitive["indices"]).astype(np.int64).reshape(-1, 3)
        p, n, u, t = simplify(positions, normals, uvs, tris, ratio)
        write_glb(os.path.join(output, f"{name}_lod1.glb"), p, n, u, t)
        print(f"{name:24} {len(tris):8d} {len(t):8d} {len(t) / len(tris):6.1%}")


if __name__ == "__main__":
    main()
