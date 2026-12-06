"""Download the LAN crowd sounds (CC0 only, from Freesound) and install them into the game.

The sounds are a hand-picked list (PICKS): sports crowds only (arenas, stadiums, gyms), no speech
you can follow, no songs, nothing political. Long recordings give several takes from different
points. Each sound's public high-quality preview is downloaded (no account needed) and converted
with ffmpeg to 44.1 kHz mono 16-bit WAV at one loudness (EBU R128), so no clip is louder than
another, with short fades at both ends.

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
    "arena crowd ambience", "stadium crowd ambience", "indoor crowd ambience", "basketball arena crowd",
    "hockey crowd ambience", "sports crowd ambience", "crowd walla large", "crowd cheer", "crowd cheering",
    "sports crowd cheer", "crowd yay", "crowd roar", "stadium crowd roar", "crowd goal", "crowd goes wild",
    "arena crowd cheer", "crowd applause", "audience applause", "applause cheer", "crowd ooh", "crowd gasp",
    "crowd aww", "crowd groan", "crowd reaction", "stadium crowd rhythmic clapping", "crowd clapping rhythm",
    "crowd stomp", "crowd drums stadium", "crowd anticipation", "crowd clapping",
]

# kind -> (seconds per take, [(freesound id, start second), ...])
PICKS: dict[str, tuple[float, list[tuple[int, float]]]] = {
    "ambience": (90, [
        (398258, 60), (398258, 420), (398258, 900), (398258, 1350),  # Madison Square Garden, NHL
        (424297, 0), (706497, 0), (829454, 0), (829454, 200), (868982, 0), (876564, 200), (876564, 1100),
        (360703, 0), (360699, 0), (412161, 0), (506454, 20), (343159, 30), (264291, 60), (264291, 330),
    ]),
    "cheer": (12, [
        (365132, 0), (397434, 0), (397435, 0), (221567, 0), (221568, 0), (346689, 0), (184833, 0), (430046, 0),
        (182571, 0), (182572, 0), (651646, 0), (649156, 0), (480925, 0), (486202, 0), (715224, 0), (480793, 0),
    ]),
    "roar": (12, [
        (130568, 0), (449915, 0), (480765, 0), (385920, 0), (348978, 0), (629884, 0), (829453, 0),
        (486218, 0), (494352, 0), (459101, 0), (113698, 0), (752052, 20),
    ]),
    "applause": (10, [
        (160493, 0), (160493, 40), (135191, 0), (219241, 0), (334941, 0), (347547, 0), (198320, 0), (261617, 0),
        (484513, 0), (458535, 0), (478414, 0), (391326, 0), (162764, 0), (455580, 0), (463371, 0),
    ]),
    "ooh": (6, [
        (264499, 0), (264499, 9), (264499, 18), (264376, 0), (870651, 0), (870628, 0), (870630, 0), (324898, 0),
        (635110, 0), (439258, 0), (439258, 9), (480774, 0), (480774, 16), (480774, 32), (764320, 0), (763880, 0),
        (324897, 0), (124996, 0), (207779, 0),
    ]),
    "tension": (12, [
        (513307, 0), (18364, 0), (444163, 0), (138114, 0), (500250, 20), (500250, 80), (500250, 150),
        (25316, 0), (829456, 30), (829456, 120), (486204, 0),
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
