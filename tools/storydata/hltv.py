"""HLTV's official player portraits (the "bodyshot": a cut-out photo in the team's jersey, made for
HLTV's player pages), taken from the Internet Archive.

Liquipedia's infobox photos are mostly taken on stage, mid-game, and often decades after the world
being played (f0rest "at IEM Dallas 2023" in a 2005 world). HLTV's bodyshots are posed portraits in
the jersey of the moment; the earliest archived one is the closest to an old world.

  * index(): every HLTV player page the Archive knows, nick -> HLTV ids (cache/hltv/index.json).
  * bodyshot(nick, real_name): the portrait of that very person, or None. A nick several players
    used (draken) is settled by the real name on the HLTV page.
"""
from __future__ import annotations

import difflib
import functools
import io
import json
import re
import unicodedata
from pathlib import Path

from PIL import Image

import archive

DIR = archive.CACHE / "hltv"
OFFLINE = False  # profiles from the cache only (hltv_photos.py has read them)
INDEX = DIR / "index.json"
PAGE = re.compile(r"hltv\.org(?::80)?/player/(\d+)[/-]([^/?&#'\"]+)", re.I)
# The page's own portrait: HLTV pages also show other players' bodyshots (player of the week,
# transfers), with other classes.
SHOT = re.compile(r'<img[^>]*class="bodyshot-img"[^>]*>')
SRC = re.compile(r'src="([^"]+)"')
REAL = re.compile(r'class="player-realname"[^>]*>(?:\s*<img[^>]*>)?\s*([^<]+)<')
TITLE = re.compile(r"<title>\s*[^<]*?'[^']+'\s+([^<|]+?)\s*(?:Counter-Strike|CS2|CS:GO|\|)", re.I)


@functools.cache
def index() -> dict[str, list[int]]:
    """nick (lower case) -> HLTV ids, from the Archive's list of captured player pages."""
    if INDEX.exists():
        return json.loads(INDEX.read_text(encoding="utf-8"))
    pages = int(archive.get("https://web.archive.org/cdx/search/cdx", params={
        "url": "hltv.org/player/", "matchType": "prefix", "showNumPages": "true"}).text.strip())
    ids: dict[str, set[int]] = {}
    for p in range(pages):
        r = archive.get("https://web.archive.org/cdx/search/cdx", params={
            "url": "hltv.org/player/", "matchType": "prefix", "fl": "original",
            "collapse": "urlkey", "page": str(p), "output": "json"})
        for row in r.json()[1:]:
            m = PAGE.search(row[0])
            if m and not m.group(2).startswith(("$", "&", "%")) and m.group(2).lower() not in ("_", "hltv.org"):
                ids.setdefault(m.group(2).lower(), set()).add(int(m.group(1)))
        print(f"  hltv index: page {p + 1}/{pages}, {len(ids)} nicks", flush=True)
    out = {k: sorted(v) for k, v in ids.items()}
    DIR.mkdir(parents=True, exist_ok=True)
    INDEX.write_text(json.dumps(out), encoding="utf-8")
    return out


STATIC = DIR / "static_shots.json"
STATIC_ID = re.compile(r"/bodyshot/compressed/(\d+)\.png")


@functools.cache
def static_shots() -> dict[str, list[str]]:
    """HLTV id -> [url, timestamp] of the earliest archived bodyshot of the 2018-2019 layout
    (static.hltv.org/.../compressed/<id>.png): two index queries list them all, so most players
    need no page fetch at all."""
    if STATIC.exists():
        return json.loads(STATIC.read_text(encoding="utf-8"))
    prefix = "static.hltv.org/images/playerprofile/bodyshot/compressed/"
    pages = int(archive.get("https://web.archive.org/cdx/search/cdx", params={
        "url": prefix, "matchType": "prefix", "showNumPages": "true"}).text.strip())
    out: dict[str, list[str]] = {}
    for p in range(pages):
        r = archive.get("https://web.archive.org/cdx/search/cdx", params={
            "url": prefix, "matchType": "prefix", "fl": "original,timestamp", "filter": "statuscode:200",
            "collapse": "urlkey", "page": str(p), "output": "json"})
        for original, stamp in r.json()[1:]:
            m = STATIC_ID.search(original)
            if m and (m.group(1) not in out or stamp < out[m.group(1)][1]):
                out[m.group(1)] = [original, stamp]
    DIR.mkdir(parents=True, exist_ok=True)
    STATIC.write_text(json.dumps(out), encoding="utf-8")
    return out


def _norm(s: str) -> list[str]:
    s = unicodedata.normalize("NFKD", s).encode("ascii", "ignore").decode().lower()
    return re.findall(r"[a-z]+", s)


def same_person(a: str, b: str) -> bool:
    """Two spellings of a real name: first and last name agree ("Patrik Lindberg")."""
    x, y = _norm(a), _norm(b)
    return bool(x and y) and x[0] == y[0] and x[-1] == y[-1]


def _profile(pid: int) -> dict:
    """The real name and the bodyshot URLs (oldest first) of one HLTV player, from the earliest
    captures of his page that carry a bodyshot (HLTV added them in 2018). Cached."""
    path = profile_path(pid)
    if path.exists():
        return json.loads(path.read_text(encoding="utf-8"))
    if OFFLINE:
        return {"real": None, "shots": []}  # not read yet: hltv_photos.py reads it, not an index query
    rows = archive.cdx({"url": f"hltv.org/player/{pid}/", "matchType": "prefix", "filter": "statuscode:200",
                        "fl": "timestamp,original", "from": "2018", "collapse": "timestamp:6"})
    found = {"real": None, "shots": []}
    for stamp, original in sorted(rows[1:] if rows else [])[:3]:  # the oldest jersey first
        if not PAGE.search(original) or "/player/%d/" % pid not in original.replace("-", "/"):
            continue
        try:
            html = archive.get(f"https://web.archive.org/web/{stamp}id_/{original}").content.decode("utf-8", "replace")
        except archive.FetchFailed:
            raise  # throttled: nothing is cached, the next run asks again
        except Exception:
            continue
        m = REAL.search(html)
        found["real"] = found["real"] or (m.group(1).strip() if m else None)
        for tag in SHOT.findall(html):
            src = SRC.search(tag)
            if not src or "bodyshot" not in src.group(1):
                continue  # a silhouette: HLTV had no portrait yet
            url = src.group(1).replace("&amp;", "&")
            url = "https:" + url if url.startswith("//") else url
            if url not in [u for u, _ in found["shots"]]:
                found["shots"].append((url, stamp))
        if found["shots"] and found["real"]:
            break
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(found), encoding="utf-8")
    return found


def shot_path(url: str) -> Path:
    """Where an archived portrait's bytes are cached (empty file: the Archive has none)."""
    return DIR / "shots" / (re.sub(r"[^\w.-]", "_", url.split("//", 1)[1])[:150] + ".bin")


def profile_path(pid: int) -> Path:
    return DIR / "profiles" / f"{pid}.json"


def _record_name(pid: int) -> str | None:
    """The real name on the player's HLTV record (hltv_fast.py), when his page was not read."""
    path = DIR / "players" / f"{pid}.json"
    try:
        return json.loads(path.read_text(encoding="utf-8")).get("name") or None
    except (OSError, ValueError):
        return None


def _image(url: str, stamp: str) -> Image.Image | None:
    path = shot_path(url)
    if path.exists():
        data = path.read_bytes()
    else:
        try:
            data = archive.get(f"https://web.archive.org/web/{stamp}id_/{url}").content
        except archive.FetchFailed:
            raise
        except Exception:
            data = b""
        if data[:1] == b"<":
            data = b""
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
    if not data:
        return None
    try:
        img = Image.open(io.BytesIO(data))
        img.load()
    except Exception:
        return None
    return img.convert("RGBA") if img.width >= 150 else None


# HLTV's names for countries the wiki spells otherwise.
COUNTRY = {"korea": "south korea", "czech republic": "czechia", "bosnia and herzegovina": "bosnia", "macedonia": "north macedonia"}


def _country(name: str | None) -> str:
    name = (name or "").strip().lower()
    return COUNTRY.get(name, name)


def differs(real_name: str | None, country: str | None, its_name: str | None, its_country: str | None, shared: bool = False) -> bool:
    """Two records of one nick are plainly two people: another real name (spellings differ: no part
    of one is like a part of the other), or, where a name is not known, another country. A shared
    nick (GuardiaN the Finn) needs a country that agrees."""
    a, b = _norm(real_name or ""), _norm(its_name or "")
    if a and b:
        return not any(difflib.SequenceMatcher(None, x, y).ratio() >= 0.72
                       for x in a for y in b if len(x) > 2 and len(y) > 2)
    ours, its = _country(country), _country(its_country)
    if ours and its:
        return ours != its
    return shared


def someone_else(pid: int, real_name: str | None, country: str | None = None, shared: bool = False) -> bool:
    """The HLTV player is plainly not this person."""
    path = DIR / "players" / f"{pid}.json"
    try:
        rec = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        rec = {}
    return differs(real_name, country, rec.get("name"), rec.get("country"), shared)


def nobody(nick: str, real_name: str | None, country: str | None = None, shared: bool = False) -> bool:
    """HLTV has players of this nick, and every one of them is someone else."""
    ids = index().get(nick.lower(), [])
    return bool(ids) and all(someone_else(i, real_name, country, shared) for i in ids)


def quick_bodyshot(nick: str, real_name: str | None) -> Image.Image | None | bool:
    """The fast path: the nick's only HLTV id has a 2018-2019 bodyshot -> that image, no page.
    False when it cannot tell (namesakes, or only newer portraits): ask bodyshot(). It does not
    look at the name: ask nobody() first (draken of 2004 is not William Sundin)."""
    ids = index().get(nick.lower(), [])
    if not ids:
        return None
    shots = static_shots()
    with_shot = [i for i in ids if str(i) in shots]
    if len(ids) != 1 or not with_shot:
        return False
    url, stamp = shots[str(with_shot[0])]
    return _image(url, stamp)


def bodyshot(nick: str, real_name: str | None) -> Image.Image | None:
    """The earliest archived HLTV portrait of this player, or None.

    A nick used by one HLTV player only is taken unless the real names disagree; a nick several
    players used needs the real name to agree."""
    ids = index().get(nick.lower(), [])
    if not ids:
        return None
    static = static_shots()
    for pid in ids:
        prof = _profile(pid)
        # The 2018-2019 portrait first: the earliest, and the page read for the profile may be a
        # later capture that no longer shows one (TaZ as a coach).
        shots = [tuple(static[str(pid)])] if str(pid) in static else []
        for url, stamp in prof["shots"]:
            m = STATIC_ID.search(url)
            if not (shots and m and m.group(1) == str(pid)):  # else the same portrait again
                shots.append((url, stamp))
        if not shots:
            continue
        real = prof["real"] or _record_name(pid)
        if real and real_name:
            if not same_person(real, real_name):
                continue
        elif len(ids) > 1:
            continue  # cannot tell namesakes apart
        for url, stamp in shots:
            img = _image(url, stamp)
            if img is not None:
                return img
    return None


def bodyshot_of(pid: int, quick_only: bool = False) -> Image.Image | None | bool:
    """The portrait of the HLTV player with this id (no namesakes to tell apart): his 2018-2019
    one when known, else (unless quick_only, which answers False) the earliest archived one."""
    shots = static_shots()
    if str(pid) in shots:
        url, stamp = shots[str(pid)]
        img = _image(url, stamp)
        if img is not None:
            return img
    if quick_only:
        return False
    for url, stamp in _profile(pid)["shots"]:
        img = _image(url, stamp)
        if img is not None:
            return img
    return None
