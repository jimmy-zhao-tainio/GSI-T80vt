"""Build the embedded T80 basemap from public domain Natural Earth vectors.
Run python tools/weather-map.py at the repository root with Shapely 2.x.
https://www.naturalearthdata.com/about/terms-of-use/
"""
import gzip
import json
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.request import urlretrieve

import shapely
import struct
import math
from collections import defaultdict

SOURCE = "https://raw.githubusercontent.com/nvkelso/natural-earth-vector/ca96624a56bd078437bca8184e78163e5039ad19/geojson/ne_10m_"
LAYERS = ["land", "lakes", "admin_0_boundary_lines_land", "rivers_lake_centerlines",
          "admin_1_states_provinces_lines", "populated_places"]
CACHE = Path("out/wx-map")
CACHE.mkdir(exist_ok=True, parents=True)


def fetch(layer):
    path = CACHE / (layer + ".geojson")
    if not path.exists():
        urlretrieve(SOURCE + path.name, path)
    return json.loads(path.read_bytes())["features"]


with ThreadPoolExecutor(4) as pool:
    layers = list(pool.map(fetch, LAYERS))

# Ten-degree geographic tiles. Subdivide long edges for projection. Lines
# along tile boundaries close the fill but are not part of the coast.
def clipped(g):
    west, south, east, north = g.bounds
    for x in range(math.floor(west / 10) * 10, math.ceil(east / 10) * 10, 10):
        for y in range(math.floor(south / 10) * 10, math.ceil(north / 10) * 10, 10):
            for part in shapely.get_parts(shapely.clip_by_rect(g, x, y, x + 10, y + 10)):
                if not part.is_empty:
                    yield x, y, part


def pack(points, x, y):
    data = bytearray()
    last_x = last_y = 0
    for lon, lat in points:
        u, v = round((lon - x) * 2000), round((lat - y) * 2000)
        if data and (u, v) == (last_x, last_y):
            continue
        du, dv = u - last_x, v - last_y
        pieces = max(1, math.ceil(max(abs(du), abs(dv)) / 2000)) if data else 1
        for i in range(1, pieces):
            a, b = round(u - du * (1 - i / pieces)), round(v - dv * (1 - i / pieces))
            data.extend(struct.pack("<hh", a - last_x, b - last_y))
            last_x, last_y = a, b
        data.extend(struct.pack("<hh", u - last_x, v - last_y))
        last_x, last_y = u, v
    return data


towns = sorted((t["properties"] for t in layers.pop() if t["properties"]["NAMEASCII"]),
               key=lambda p: (p["SCALERANK"], -p["POP_MAX"]))

features = []
for k, layer in enumerate(layers):
    for feature in layer:
        properties = feature["properties"]
        kind = properties.get("featurecla")
        if not feature["geometry"] or kind in ("Lake Centerline", "Null island"):
            continue
        geometry = shapely.from_geojson(json.dumps(feature["geometry"]))
        for part in shapely.get_parts(geometry):
            features.append((k, properties.get("scalerank", 0), part))

with gzip.GzipFile("src/T80/Assets/Weather.geo.gz", "wb", mtime=0) as out:
    out.write(struct.pack("<H", len(towns)))
    for town in towns:
        name = town["NAME_EN"] or town["NAME"]
        title = (name if name.encode("cp437", "ignore").decode("cp437") == name else town["NAMEASCII"]).encode()
        assert len(title) < 128
        out.write(struct.pack("<ffB", town["LATITUDE"], town["LONGITUDE"], len(title)) + title)
    for tolerance, river_rank in ((0.09, 3), (0.015, 6), (0.002, 10)):
        tiles = defaultdict(list)
        for k, rank, shape in features:
            if (k == 3 and rank > river_rank) or (k == 4 and river_rank < 6):
                continue
            precision = max(.016, tolerance * 2) if k == 4 else tolerance
            simplified = shapely.simplify(shape, precision, preserve_topology=False)
            if simplified.is_empty:
                continue
            for x, y, part in clipped(simplified):
                rings = shapely.get_rings(part) if k < 2 else [part]
                for line in rings:
                    data = pack(line.coords, x, y)
                    if len(data) >= (16 if k < 2 else 8):
                        tiles[x, y].append(struct.pack("<BH", k, len(data) // 4) + data)
        out.write(struct.pack("<H", len(tiles)))
        for (x, y), entries in sorted(tiles.items()):
            out.write(struct.pack("<hhHI", x, y, len(entries), sum(map(len, entries))))
            out.writelines(entries)
        print(tolerance, len(tiles), out.tell())
