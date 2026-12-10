"""Download the LAN crowd sounds (CC0 only, from Freesound) and install them into the game.

The sounds are a hand-picked list (PICKS): the big indoor audiences an esports arena sounds like
(concert and auditorium crowds, a convention hall), never a ball game (squeaking shoes, whistles,
buzzers, organ, announcers), no speech you can follow, no songs, nothing political. Long
recordings give several takes from different points. Each sound's public high-quality preview is
downloaded (no account needed) and converted with ffmpeg to 44.1 kHz mono 16-bit WAV at one
loudness (EBU R128), so no clip is louder than another, with short fades at both ends.

The preview addresses come from Freesound's search pages (SEARCHES, filtered to Creative Commons 0
and cached in cache/search); a pick whose license is not CC0 is refused.

The sounds stay on this machine: they go to the game's plugins/RealismOverhaul/crowd/<kind>/,
with CREDITS.txt listing every source. Rerun it at any time: files already there are kept, and
files no longer in PICKS are removed.

Run:  python tools/crowd/fetch_crowd.py
"""
from __future__ import annotations

import html
import re
import shutil
import subprocess
import sys
import time
import urllib.parse
from pathlib import Path

import requests

GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Esports Manager 2026\BepInEx")
TARGET = GAME / "plugins" / "RealismOverhaul" / "crowd"
CACHE = Path(__file__).parent / "cache"
UA = "EM2026-mod-crowd-fetch/0.1 (personal non-commercial game mod)"

SEARCHES = [
    "esports crowd", "esports", "esports arena", "gaming tournament crowd", "gaming event crowd", "lan party",
    "video game tournament", "game convention crowd", "concert crowd ambience", "concert crowd", "concert audience cheer",
    "crowd before concert", "audience murmur", "theater audience", "theatre audience murmur", "conference crowd",
    "convention hall crowd", "auditorium crowd", "auditorium audience", "large crowd murmur indoor", "crowd walla indoor",
    "audience cheering", "audience cheer", "audience gasp", "audience ooh", "audience reaction", "audience applause cheer",
    "crowd chant", "crowd chanting", "festival crowd cheer", "crowd scream excited", "audience scream", "show audience",
    "tv studio audience", "studio audience", "audience laugh cheer", "crowd hall ambience", "arena concert crowd",
    "crowd anticipation tension", "audience tension", "crowd whistle cheer",
    # the first list's searches, for the picks found there
    "crowd cheer", "crowd cheering", "crowd roar", "crowd applause", "audience applause", "applause cheer", "crowd ooh",
    "crowd gasp", "crowd aww", "crowd reaction",
]

# kind -> (seconds per take, [(freesound id, start second), ...])
# An esports arena sounds like a big indoor audience: concert and auditorium crowds, a convention
# hall, never a ball game (no squeaking shoes, whistles, buzzers, organ or announcer).
PICKS: dict[str, tuple[float, list[tuple[int, float]]]] = {
    "ambience": (90, [
        (360703, 0), (360699, 0), (353695, 0),            # large auditorium crowd, three distances
        (494492, 0),                                      # convention hall, loud
        (451599, 0), (451599, 120),                       # conference of young people
        (735471, 0), (735471, 90), (735472, 0), (735472, 200), (735472, 400),  # 500-1000 people before a concert
        (480728, 0), (340924, 0), (504648, 0), (772082, 0),
        (679743, 0), (679743, 90),                        # arena before the act comes on, cheers now and then
    ]),
    "cheer": (12, [
        (365132, 0), (397434, 0), (397435, 0), (346689, 0), (346689, 12), (184833, 0), (430046, 0), (182571, 0),
        (182572, 0), (264377, 0), (400590, 0), (162764, 0), (414985, 0), (823091, 0), (823092, 0), (773805, 0),
        (333404, 0),
    ]),
    "roar": (12, [
        (130568, 0), (160493, 0), (160493, 40), (480725, 20), (480725, 50), (727109, 0), (727109, 18),
        (752052, 20), (752053, 30), (645337, 20), (645337, 45),
    ]),
    "applause": (10, [
        (160493, 60), (135191, 0), (219241, 0), (334941, 0), (347547, 0), (324369, 10), (396549, 10), (458535, 0),
        (478414, 0), (391326, 0), (162764, 4), (795933, 30), (504647, 20), (26807, 30),
    ]),
    "ooh": (6, [
        (264499, 0), (264499, 9), (264499, 18), (264376, 0), (324898, 0), (106237, 0), (437667, 0), (353924, 0),
        (333412, 0), (124996, 0), (764309, 0), (764091, 0), (763865, 0), (763982, 0), (764200, 0), (333414, 0),
    ]),
    "tension": (12, [
        (211097, 0), (211097, 20), (207725, 0), (480728, 20), (480728, 50), (340924, 30), (453915, 60),
        (453915, 200), (735472, 100), (735472, 300),
    ]),
}

ITEM = re.compile(r'data-mp3="(?P<mp3>[^"]+)".*?data-ogg="(?P<ogg>[^"]+)".*?title="(?P<title>[^"]*)".*?'
                  r'data-duration="(?P<dur>[\d.]+)".*?title="License: (?P<lic>[^"]+)"', re.S)


def search(query: str, page: int = 1) -> list[dict]:
    url = "https://freesound.org/search/?" + urllib.parse.urlencode({
        "q": query, "f": 'license:"Creative Commons 0"', "s": "Downloads (most first)", "page": page})
    path = CACHE / "search" / (re.sub(r"\W+", "_", f"{query}_{page}") + ".html")
    if path.exists():
        text = path.read_text(encoding="utf-8")
    else:
        time.sleep(2)
        r = requests.get(url, headers={"User-Agent": UA}, timeout=60)
        r.raise_for_status()
        text = r.text
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")
    out = []
    for m in ITEM.finditer(text):
        sid = re.search(r"/previews/\d+/(\d+)_", m["ogg"])
        if sid:
            out.append({"id": int(sid.group(1)), "title": html.unescape(m["title"]), "seconds": float(m["dur"]),
                        "license": m["lic"], "ogg": m["ogg"].replace("-lq.", "-hq.")})
    return out


def convert(src: Path, dst: Path, start: float, length: float, kind: str) -> bool:
    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg:
        sys.exit("ffmpeg is needed (winget install Gyan.FFmpeg)")
    tail = 1.5 if kind == "ambience" else 0.3
    fade = f"afade=t=in:d={0.6 if kind == 'ambience' else 0.02},areverse,afade=t=in:d={tail},areverse"
    r = subprocess.run([ffmpeg, "-v", "error", "-y", "-ss", str(start), "-i", str(src), "-t", str(length),
                        "-ac", "1", "-ar", "44100", "-af", f"loudnorm=I=-20:TP=-2:LRA=11,{fade}",
                        "-c:a", "pcm_s16le", str(dst)], capture_output=True, text=True)
    if r.returncode:
        print(f"    ffmpeg failed: {r.stderr.strip()[:200]}")
    return r.returncode == 0


def main() -> None:
    known: dict[int, dict] = {}
    for q in SEARCHES:
        for page in (1, 2):
            for item in search(q, page):
                known.setdefault(item["id"], item)
    credits = []
    for kind, (length, picks) in PICKS.items():
        folder = TARGET / kind
        folder.mkdir(parents=True, exist_ok=True)
        keep = set()
        for sid, start in picks:
            item = known.get(sid)
            if item is None or item["license"] != "Creative Commons 0":
                print(f"  {kind}: {sid} not found as CC0 in the searches; skipped")
                continue
            if start >= item["seconds"] - 1:
                start = 0
            dst = folder / f"fs{sid}_{int(start)}.wav"
            keep.add(dst.name)
            credits.append(f"{kind}/{dst.name}\t\"{item['title']}\" from {int(start)}s\thttps://freesound.org/s/{sid}/\tCC0")
            if dst.exists():
                continue
            raw = CACHE / "raw" / f"{sid}.ogg"
            if not raw.exists():
                time.sleep(1)
                r = requests.get(item["ogg"], headers={"User-Agent": UA}, timeout=300)
                if r.status_code != 200:
                    print(f"  {sid}: HTTP {r.status_code}")
                    continue
                raw.parent.mkdir(parents=True, exist_ok=True)
                raw.write_bytes(r.content)
            if convert(raw, dst, start, length, kind):
                print(f"  {kind}/{dst.name}  {item['title']}")
        for old in folder.glob("*.wav"):
            if old.name not in keep:
                old.unlink()
        print(f"{kind}: {len(keep)} takes")
    (TARGET / "CREDITS.txt").write_text(
        "LAN crowd sounds, all Creative Commons 0 (public domain) from freesound.org.\n\n" + "\n".join(credits) + "\n",
        encoding="utf-8")
    print(f"\ninstalled in {TARGET}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
