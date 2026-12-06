"""Fast collection of every HLTV player page from the Internet Archive (hltv_players.py, in hours).

What made the plain crawl take days was not the pages (a profile is 1-2 s, gzipped) but the
pacing: one request at a time, a fixed pause between requests, an index query before each page,
and long penalty waits whenever several jobs pushed the Archive at once. Measured: the Archive
serves about 200 pages a minute over 4 parallel connections and refuses connections at 10. So:

  * 3 connections at once (WORKERS), no pause between requests;
  * one request per player: the newest capture of his newest slug ("/web/2030id_/<url>" answers
    with the capture nearest to 2030); the newest slug of every id comes from one bulk index
    query per index page (slugs.json), not one query per player;
  * connections are kept open and reused (a page is read whole: dropping one mid-page closes it,
    and the Archive refuses clients that keep opening new connections);
  * a refused connection or a 429 pauses every worker together (60 s, doubling), so a block is
    waited out instead of hammered;
  * a player whose newest slug has no capture is retried by hltv_players.player() (index query).

Progress goes to cache/hltv/fast_progress.json; hltv_progress.py shows it in a terminal.

Run:  .venv/Scripts/python hltv_fast.py
"""
from __future__ import annotations

import json
import re
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor

import requests

import archive
import hltv
import hltv_players

WORKERS = 3
READ_BYTES = 450_000
SLUGS = hltv.DIR / "slugs.json"
PROGRESS = hltv.DIR / "fast_progress.json"
PAGE = re.compile(r"hltv\.org(?::80)?/player/(\d+)/([^/?&#'\"]+)", re.I)

_pause_until = 0.0
_cooldown = 60
_lock = threading.Lock()
_stats = {"done": 0, "fetched": 0, "with_teams": 0, "no_capture": 0, "retry": 0, "errors": 0, "paused": 0}
_local = threading.local()
DEFERRED: list[tuple[int, str]] = []


def session() -> requests.Session:
    if not hasattr(_local, "s"):
        s = requests.Session()
        s.headers.update({"User-Agent": archive.USER_AGENT, "Accept-Encoding": "gzip"})
        _local.s = s
    return _local.s


def wait_if_paused() -> None:
    while True:
        left = _pause_until - time.time()
        if left <= 0:
            return
        time.sleep(min(left, 5))


def pause(reason: str) -> None:
    global _pause_until, _cooldown
    with _lock:
        if time.time() < _pause_until:
            return
        _pause_until = time.time() + _cooldown
        _stats["paused"] += 1
        print(f"  Archive {reason}: everyone waits {_cooldown}s", flush=True)
        _cooldown = min(600, _cooldown * 2)


def calm() -> None:
    global _cooldown
    with _lock:
        _cooldown = 60


def slugs() -> dict[str, list]:
    """HLTV id -> [newest slug, its first capture]: the slug a player was last known by."""
    if SLUGS.exists():
        return json.loads(SLUGS.read_text(encoding="utf-8"))
    pages = int(archive.get("https://web.archive.org/cdx/search/cdx", params={
        "url": "hltv.org/player/", "matchType": "prefix", "showNumPages": "true"}).text.strip())
    # Page by page, kept as it goes: the index server fails now and then (503), and a rerun
    # starts from the first page it does not have.
    partial = hltv.DIR / "slugs_partial.json"
    state = json.loads(partial.read_text(encoding="utf-8")) if partial.exists() else {"pages": [], "out": {}}
    out: dict[str, list] = state["out"]
    for p in range(pages):
        if p in state["pages"]:
            continue
        for attempt in range(20):
            try:
                r = archive.get("https://web.archive.org/cdx/search/cdx", params={
                    "url": "hltv.org/player/", "matchType": "prefix", "fl": "original,timestamp",
                    "collapse": "urlkey", "page": str(p), "output": "json"})
                rows = r.json()[1:]
                break
            except Exception as e:
                print(f"  slugs: index page {p + 1} failed ({e.__class__.__name__}), retrying in 30s", flush=True)
                time.sleep(30)
        else:
            raise SystemExit("the index server keeps failing; run again later")
        for original, stamp in rows:
            m = PAGE.search(original)
            if not m or m.group(2).startswith(("$", "&", "%")) or m.group(2).lower() in ("_", "hltv.org"):
                continue
            pid = m.group(1)
            if pid not in out or stamp > out[pid][1]:
                out[pid] = [m.group(2), stamp]
        state["pages"].append(p)
        partial.write_text(json.dumps(state), encoding="utf-8")
        PROGRESS.write_text(json.dumps({"phase": "index", "page": len(state["pages"]), "pages": pages, "players": len(out),
                                        "updated": time.strftime("%H:%M:%S")}), encoding="utf-8")
        print(f"  slugs: index page {p + 1}/{pages}, {len(out)} players", flush=True)
    SLUGS.write_text(json.dumps(out), encoding="utf-8")
    partial.unlink(missing_ok=True)
    return out


def fetch(pid: int, slug: str) -> None:
    path = hltv_players.DIR / f"{pid}.json"
    if path.exists():
        return
    url = f"https://web.archive.org/web/2030id_/https://www.hltv.org/player/{pid}/{slug}"
    for attempt in range(6):
        wait_if_paused()
        try:
            r = session().get(url, stream=True, timeout=60)
        except (requests.ConnectionError, requests.Timeout):
            pause("refused a connection")
            continue
        if r.status_code == 429:
            r.close()
            pause("asked to slow down (429)")
            continue
        if r.status_code in (404, 403):
            _ = r.content  # read the short answer: the connection stays usable
            with _lock:
                _stats["retry"] += 1
                DEFERRED.append((pid, slug))  # asked of the index at the end, not while holding a connection
            return
        if r.status_code >= 500:
            r.close()
            time.sleep(5 * (attempt + 1))
            continue
        # The whole page is read: a connection dropped mid-page cannot be reused, and the Archive
        # refuses clients that keep opening new ones.
        try:
            buf = r.content
        except Exception:
            r.close()
            continue
        calm()
        stamp = re.search(r"/web/(\d{14})", r.url)
        data = hltv_players.parse(buf.decode("utf-8", "replace"), stamp.group(1) if stamp else "")
        data["id"], data["slug"] = pid, slug
        hltv_players.DIR.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
        with _lock:
            _stats["fetched"] += 1
            _stats["with_teams"] += bool(data.get("teams"))
        return
    with _lock:
        _stats["errors"] += 1


def main() -> None:
    table = slugs()
    todo = sorted((int(pid), s[0]) for pid, s in table.items())
    done_before = sum(1 for pid, _ in todo if (hltv_players.DIR / f"{pid}.json").exists())
    _stats["done"] = done_before
    total = len(todo)
    started = time.time()
    stop = threading.Event()

    def report() -> None:
        while not stop.wait(5):
            with _lock:
                s = dict(_stats)
            elapsed = time.time() - started
            rate = s["fetched"] / elapsed * 60 if elapsed > 0 else 0
            left = total - s["done"] - s["fetched"]
            PROGRESS.write_text(json.dumps({**s, "total": total, "rate_per_min": round(rate, 1), "left": left,
                                            "eta_min": round(left / rate, 1) if rate > 0 else None,
                                            "paused_now": max(0, round(_pause_until - time.time())),
                                            "elapsed_min": round(elapsed / 60, 1), "updated": time.strftime("%H:%M:%S")}),
                                encoding="utf-8")

    threading.Thread(target=report, daemon=True).start()
    print(f"{total} HLTV players, {done_before} already read; {WORKERS} connections", flush=True)
    with ThreadPoolExecutor(WORKERS) as ex:
        list(ex.map(lambda t: fetch(*t), [t for t in todo if not (hltv_players.DIR / f"{t[0]}.json").exists()]))
    # Second pass: players whose newest slug has no capture, one index query each.
    print(f"second pass: {len(DEFERRED)} players through the index", flush=True)
    for pid, slug in list(DEFERRED):
        try:
            hltv_players.player(pid, slug)
            with _lock:
                _stats["fetched"] += 1
                _stats["retry"] -= 1
        except Exception:
            with _lock:
                _stats["errors"] += 1
    stop.set()
    time.sleep(0.2)
    print(f"finished: {_stats}", flush=True)
    PROGRESS.write_text(json.dumps({**_stats, "total": total, "left": 0, "finished": True,
                                    "updated": time.strftime("%H:%M:%S")}), encoding="utf-8")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
