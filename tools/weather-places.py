"""Pack the offline settlement index. Run python tools/weather-places.py from the repository root.
Source: GeoNames cities500, https://www.geonames.org/ (CC BY 4.0).
https://creativecommons.org/licenses/by/4.0/
The source is updated daily. To repeat an earlier build, put its cities500.zip in out/wx-map.
"""
import gzip
import hashlib
import math
from collections import defaultdict
from pathlib import Path
import struct
from urllib.request import urlretrieve
import zipfile

archive = Path("out/wx-map/cities500.zip")
archive.parent.mkdir(exist_ok=True, parents=True)
if not archive.exists():
    urlretrieve("https://download.geonames.org/export/dump/cities500.zip", archive)
print("cities500.zip SHA-256", hashlib.sha256(archive.read_bytes()).hexdigest())

# Exclude neighbourhoods and abandoned or historical settlements. Keep
# official names when VGA can display them, otherwise use the ASCII form.
tiles = defaultdict(list)
with zipfile.ZipFile(archive) as source, source.open("cities500.txt") as stream:
    for row in stream:
        fields = row.decode().split("\t")
        kind = fields[7]
        if kind not in {"PPL", "PPLL", "PPLA", "PPLA2", "PPLA3", "PPLA4", "PPLA5", "PPLC", "PPLG", "STLMT"}:
            continue
        try:
            title = fields[1].encode("cp437")
        except UnicodeEncodeError:
            title = fields[2].encode("ascii", "ignore")
        if not title or len(title) > 48:
            continue
        lat, lon = map(float, fields[4:6])
        x, y = math.floor(lon / 2), math.floor(lat / 2)
        u = round((lon - 2 * x) * 32767)
        v = round((lat - 2 * y) * 32767)
        # One byte of logarithmic population rank. Prefer administrative
        # centres when the population is unavailable.
        minimum = {"PPLC": 100000, "PPLA": 20000, "PPLA2": 2000}.get(kind, 500)
        rank = round(8 * math.log2(max(minimum, int(fields[14]))))
        tiles[x, y].append((rank, u, v, title))

with gzip.GzipFile("src/T80/Assets/Weather.places.gz", "wb", mtime=0) as out:
    out.write(struct.pack("<H", len(tiles)))
    for (x, y), towns in sorted(tiles.items()):
        entries = bytearray()
        for rank, u, v, title in sorted(towns, reverse=True):
            entries.extend(struct.pack("<HHBB", u, v, rank, len(title)))
            entries.extend(title)
        out.write(struct.pack("<bbI", x, y, len(entries)) + entries)
print(len(tiles), "tiles,", sum(map(len, tiles.values())), "settlements")
