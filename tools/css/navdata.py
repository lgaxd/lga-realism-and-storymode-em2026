"""Navigation data for the EM2026 bot director (tools/css/em2026.sp).

Reads each map's navigation mesh (.nav, from the game's VPK or cstrike/maps) and writes a compact
graph for the plugin: addons/sourcemod/data/em2026/nav/<map>.txt

    place <index> <name>
    area <id> <x> <y> <z> <place index> <hide x> <hide y> <hide z> <min x> <min y> <max x> <max y> <neighbour id> ...

(the area's centre, its place, its best hiding spot or the centre again, its extent, and the areas
it leads to). The plugin routes the bots over it and finds the named places (BombsiteA, LongA,
Apartments...) the EM2026 positions and tactics stand for.

    python tools/css/navdata.py [--css <Counter-Strike Source folder>] [--list]
"""
from __future__ import annotations

import argparse
import struct
import sys
from pathlib import Path

DEFAULT_CSS = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Source")


class Reader:
    def __init__(self, data: bytes):
        self.d, self.p = data, 0

    def take(self, fmt: str):
        v = struct.unpack_from("<" + fmt, self.d, self.p)
        self.p += struct.calcsize("<" + fmt)
        return v if len(v) > 1 else v[0]

    def cstr(self) -> str:
        end = self.d.index(b"\0", self.p)
        s = self.d[self.p:end].decode("latin-1")
        self.p = end + 1
        return s


def vpk_files(dir_vpk: Path, want) -> dict[str, bytes]:
    """The files of a VPK (v1/v2) whose path `want` accepts."""
    r = Reader(dir_vpk.read_bytes())
    sig, version, tree = r.take("III")
    if sig != 0x55AA1234:
        raise ValueError(f"{dir_vpk} is not a VPK directory")
    if version == 2:
        r.take("IIII")
    header = r.p
    out = {}
    while True:
        ext = r.cstr()
        if not ext:
            break
        while True:
            path = r.cstr()
            if not path:
                break
            while True:
                name = r.cstr()
                if not name:
                    break
                crc, preload, archive, offset, length, term = r.take("IHHIIH")
                pre = r.d[r.p:r.p + preload]
                r.p += preload
                full = f"{path}/{name}.{ext}" if path != " " else f"{name}.{ext}"
                if not want(full):
                    continue
                if archive == 0x7FFF:
                    body = r.d[header + tree + offset: header + tree + offset + length]
                else:
                    pak = dir_vpk.with_name(dir_vpk.name.replace("_dir.vpk", f"_{archive:03d}.vpk"))
                    with pak.open("rb") as f:
                        f.seek(offset)
                        body = f.read(length)
                out[full] = pre + body
    return out


def parse_nav(data: bytes):
    r = Reader(data)
    magic, version = r.take("II")
    if magic != 0xFEEDFACE:
        raise ValueError("not a nav file")
    if version >= 10:
        r.take("I")  # sub version
    if version >= 4:
        r.take("I")  # bsp size
    if version >= 14:
        r.take("B")  # analysed
    places = []
    if version >= 5:
        for _ in range(r.take("H")):
            n = r.take("H")
            places.append(r.d[r.p:r.p + n].rstrip(b"\0").decode("latin-1"))
            r.p += n
        if version > 11:
            r.take("B")  # has unnamed areas
    areas = []
    count = r.take("I")
    for _ in range(count):
        if len(areas) == count - 1:
            try:
                areas.append(_area(r, version))
            except struct.error:  # a few bytes short at the very end of some v16 meshes
                pass
            break
        areas.append(_area(r, version))
    return version, places, areas


def _area(r: Reader, version: int):
    if True:
        aid = r.take("I")
        # Attributes: 1 crouch, 2 jump, 4 precise, 8 no jump, 16 stop, 32 run, 64 walk, 128 avoid...
        if version <= 8:
            flags = r.take("B")
        elif version <= 12:
            flags = r.take("H")
        else:
            flags = r.take("I")
        nw = r.take("fff")
        se = r.take("fff")
        r.take("ff")  # ne z, sw z
        links = []
        for _ in range(4):
            links += [r.take("I") for _ in range(r.take("I"))]
        hides = []
        for _ in range(r.take("B")):
            r.take("I")
            pos = r.take("fff")
            hides.append((r.take("B"), pos))  # the spot's own flags (1 in cover...), not the area's
        if version < 15:
            for _ in range(r.take("B")):
                r.take("IIBIB")
        for _ in range(r.take("I")):
            r.take("IBIB")
            for _ in range(r.take("B")):
                r.take("IB")
        place = r.take("H") if version >= 5 else 0
        for _ in range(2):
            for _ in range(r.take("I")):
                r.take("I")
        r.take("ff")  # earliest occupy times
        if version >= 11:
            r.take("ffff")  # light intensity
        if version >= 16:
            for _ in range(r.take("I")):
                r.take("IB")
            r.take("I")  # inherit visibility from
            r.take("B")  # Counter-Strike's own byte
        centre = ((nw[0] + se[0]) / 2, (nw[1] + se[1]) / 2, (nw[2] + se[2]) / 2)
        # Prefer a spot with good cover (flag 1: in cover) to stand in.
        hides.sort(key=lambda h: -(h[0] & 1))
        hide = hides[0][1] if hides else centre
        box = (min(nw[0], se[0]), min(nw[1], se[1]), max(nw[0], se[0]), max(nw[1], se[1]))
        return aid, centre, place, hide, links, box, flags


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--css", type=Path, default=DEFAULT_CSS)
    ap.add_argument("--list", action="store_true", help="print each map's places")
    args = ap.parse_args()
    cstrike = args.css / "cstrike"
    navs = vpk_files(cstrike / "cstrike_pak_dir.vpk", lambda p: p.startswith("maps/") and p.endswith(".nav"))
    for loose in (cstrike / "maps").glob("*.nav"):
        navs[f"maps/{loose.name}"] = loose.read_bytes()
    out = cstrike / "addons" / "sourcemod" / "data" / "em2026" / "nav"
    out.mkdir(parents=True, exist_ok=True)
    for path, data in sorted(navs.items()):
        name = Path(path).stem
        try:
            version, places, areas = parse_nav(data)
        except Exception as e:  # a map with a format we don't read: the plugin falls back to the game's bots
            print(f"{name}: skipped ({e})")
            continue
        # Format 2: the area's attributes come after its extent, then its links.
        lines = ["format 2"] + [f"place {i + 1} {p}" for i, p in enumerate(places)]
        for aid, c, place, hide, links, box, flags in areas:
            lines.append(f"area {aid} {c[0]:.0f} {c[1]:.0f} {c[2]:.0f} {place} {hide[0]:.0f} {hide[1]:.0f} {hide[2]:.0f} "
                         f"{box[0]:.0f} {box[1]:.0f} {box[2]:.0f} {box[3]:.0f} {flags} "
                         + " ".join(str(l) for l in links))
        (out / f"{name}.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")
        print(f"{name}: nav v{version}, {len(areas)} areas, {len(places)} places")
        if args.list:
            print("   ", ", ".join(places))


if __name__ == "__main__":
    sys.exit(main())
