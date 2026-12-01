"""HLTV portraits for the players the quick photo pass left without one, in hours instead of days.

The quick pass (logos.py photos --quick) takes the 2018-2019 portraits that two index queries
list. The rest (players HLTV only gave a portrait later, and nicks several players used) needed
hltv._profile: an index query per player (30-60 s) before reading his page. Here each page is read
at the capture hltv_fast.py already found (cache/hltv/players/<id>.json: its slug and timestamp),
one request per player over hltv_fast's 3 shared connections (a refusal or a 429 pauses them all),
and a portrait found is downloaded at once. Results go to the same caches hltv._profile and
hltv._image use (profiles/<id>.json, shots/), so `logos.py photos <pack>` then runs offline.

Players come in order of how many start packs they play in, so the ones you meet most go first.
The portrait is the one of that capture (mostly recent years): later than the world being
played, but the player himself.

Run:  .venv/Scripts/python hltv_photos.py      (then logos.py photos out/<pack> for each pack)
Progress: cache/hltv/photos_progress.json (hltv_photos_progress.ps1 shows it)
"""
from __future__ import annotations

import json
import re
import sys
import threading
import time
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import requests

import archive
import hltv
import hltv_fast as f
import hltv_players
import logos
from snapshot import title

PROGRESS = hltv.DIR / "photos_progress.json"
PROFILE_IMG = re.compile(r'<img[^>]*class="profile-img"[^>]*>')
OUT = Path(__file__).parent / "out"
_stats = {"read": 0, "with_photo": 0, "no_photo": 0, "no_page": 0, "errors": 0}


def todo() -> list[int]:
    """HLTV ids of the players still without a photo, most-played first."""
    before = set()
    for line in (archive.CACHE / "parsed" / "player.jsonl").read_text(encoding="utf-8").splitlines():
        r = json.loads(line)
        if str(r.get("active_to") or "9999")[:4] < "2018":
            before.add(title(r["page"]))  # retired before HLTV made portraits
    index = hltv.index()
    shots = hltv.static_shots()
    packs: Counter[int] = Counter()
    folder = logos.LOGOS / "players"
    for pack in OUT.iterdir():
        tsv = pack / "player_pages.tsv"
        if not tsv.exists():
            continue
        for line in tsv.read_text(encoding="utf-8").splitlines():
            nick, _, page = line.partition("\t")
            name = logos.safe(page)
            if ((folder / "hltv" / f"{name}.png").exists() or (folder / f"{name}.png").exists()
                    or (folder / "hltv" / f"{name}.none").exists() or title(page) in before):
                continue
            ids = [int(page[5:])] if page.startswith("hltv:") else index.get(nick.lower(), [])
            for pid in ids:
                if str(pid) not in shots and not hltv.profile_path(pid).exists():
                    packs[pid] += 1
    return [pid for pid, _ in packs.most_common()]


def fetch(pid: int, slugs: dict) -> None:
    rec_path = hltv_players.DIR / f"{pid}.json"
    rec = json.loads(rec_path.read_text(encoding="utf-8")) if rec_path.exists() else {}
    slug = rec.get("slug") or (slugs.get(str(pid)) or [None])[0]
    if not slug:
        _done(pid, {"real": None, "shots": []}, "no_page")
        return
    stamp = rec.get("captured") or "2030"
    url = f"https://web.archive.org/web/{stamp}id_/https://www.hltv.org/player/{pid}/{slug}"
    html = _get(url)
    if html is None:
        _done(pid, {"real": None, "shots": []}, "no_page")
        return
    if html is False:
        with f._lock:
            _stats["errors"] += 1  # not cached: the next run asks again
        return
    page = html.decode("utf-8", "replace")
    m = hltv.REAL.search(page)
    found = {"real": m.group(1).strip() if m else rec.get("name"), "shots": []}
    # The cut-out portrait; else the square profile photo HLTV shows players without one (a
    # gallery picture of him at an event, 200px: smaller, but him).
    for tag in hltv.SHOT.findall(page) + PROFILE_IMG.findall(page):
        src = hltv.SRC.search(tag)
        if src and ("bodyshot" in src.group(1) or "gallerypicture" in src.group(1)):
            shot = src.group(1).replace("&amp;", "&")
            shot = "https:" + shot if shot.startswith("//") else shot
            found["shots"].append((shot, stamp))
            break
    if found["shots"]:
        shot, _ = found["shots"][0]
        path = hltv.shot_path(shot)
        if not path.exists():
            data = _get(f"https://web.archive.org/web/{stamp}id_/{shot}")
            if data is False:
                with f._lock:
                    _stats["errors"] += 1
                return  # page and portrait asked again on the next run
            data = data or b""
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"" if data[:1] == b"<" else data)
    _done(pid, found, "with_photo" if found["shots"] and hltv.shot_path(found["shots"][0][0]).stat().st_size else "no_photo")


def _get(url: str) -> bytes | None | bool:
    """The bytes; None if the Archive has no such capture; False if it kept failing."""
    for attempt in range(6):
        f.wait_if_paused()
        try:
            r = f.session().get(url, timeout=60)
        except (requests.ConnectionError, requests.Timeout):
            f.pause("refused a connection")
            continue
        if r.status_code == 429:
            f.pause("asked to slow down (429)")
            continue
        if r.status_code in (403, 404):
            return None
        if r.status_code >= 500:
            time.sleep(5 * (attempt + 1))
            continue
        f.calm()
        return r.content
    return False


def _done(pid: int, found: dict, outcome: str) -> None:
    path = hltv.profile_path(pid)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(found), encoding="utf-8")
    with f._lock:
        _stats["read"] += 1
        _stats[outcome] += 1


def main() -> None:
    ids = todo()
    slugs = json.loads(f.SLUGS.read_text(encoding="utf-8")) if f.SLUGS.exists() else {}
    total, started, stop = len(ids), time.time(), threading.Event()

    def report() -> None:
        while not stop.wait(3):
            with f._lock:
                s = dict(_stats)
            elapsed = time.time() - started
            rate = (s["read"] + s["errors"]) / elapsed * 60 if elapsed > 0 else 0
            left = total - s["read"] - s["errors"]
            PROGRESS.write_text(json.dumps({**s, "total": total, "left": left, "rate_per_min": round(rate, 1),
                                            "eta_min": round(left / rate) if rate > 0 else None,
                                            "paused_now": max(0, round(f._pause_until - time.time())),
                                            "elapsed_min": round(elapsed / 60, 1), "phase": "pages",
                                            "updated": time.strftime("%H:%M:%S")}), encoding="utf-8")

    threading.Thread(target=report, daemon=True).start()
    print(f"{total} HLTV players to read; {f.WORKERS} connections", flush=True)
    with ThreadPoolExecutor(f.WORKERS) as ex:
        list(ex.map(lambda pid: fetch(pid, slugs), ids))
    stop.set()
    time.sleep(0.2)
    print(f"finished: {_stats}", flush=True)
    PROGRESS.write_text(json.dumps({**_stats, "total": total, "left": 0, "phase": "pages done",
                                    "updated": time.strftime("%H:%M:%S")}), encoding="utf-8")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
