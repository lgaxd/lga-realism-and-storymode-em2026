"""Second pass of hltv_fast.py, in parallel: players whose newest slug has no capture.

Each player costs one index query (every capture under any of his slugs) and one page. The plain
second pass ran them one at a time through archive.get's adaptive pace, about one a minute; here
6 workers (--workers=N) share hltv_fast's pause-together handling. A player with no capture at all is cached as
empty, so no run asks for him again.

Run:  .venv/Scripts/python hltv_second.py
"""
from __future__ import annotations

import json
import re
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor

import requests

import hltv_fast as f
import hltv_players

CDX = "https://web.archive.org/cdx/search/cdx"


def get(url: str, params: dict | None = None) -> requests.Response | None:
    """A 200 answer, or None for a URL the Archive does not have."""
    for attempt in range(6):
        f.wait_if_paused()
        try:
            r = f.session().get(url, params=params, timeout=90)
        except (requests.ConnectionError, requests.Timeout):
            f.pause("refused a connection")
            continue
        if r.status_code == 200:
            f.calm()
            return r
        if r.status_code == 429:
            f.pause("asked to slow down (429)")
            continue
        if r.status_code in (403, 404):
            return None
        time.sleep(5 * (attempt + 1))
    raise RuntimeError(url)


def one(pid: int, slug: str) -> None:
    path = hltv_players.DIR / f"{pid}.json"
    if path.exists():
        return
    try:
        r = get(CDX, {"url": f"hltv.org/player/{pid}/", "matchType": "prefix", "filter": "statuscode:200",
                      "fl": "timestamp,original", "output": "json"})
        rows = (r.json()[1:] if r is not None and r.text.strip() else [])
        rows = [x for x in rows if f"/player/{pid}/" in x[1]]
        found = None
        for stamp, original in sorted(rows, reverse=True)[:2]:
            page = get(f"https://web.archive.org/web/{stamp}id_/{original}")
            if page is None:
                continue
            found = hltv_players.parse(page.content.decode("utf-8", "replace"), stamp)
            if found.get("nick"):
                break
    except Exception:
        with f._lock:
            f._stats["errors"] += 1
        return
    result = found or {"captured": None, "teams": []}
    result["id"], result["slug"] = pid, slug
    path.write_text(json.dumps(result, ensure_ascii=False), encoding="utf-8")
    with f._lock:
        f._stats["fetched"] += 1
        f._stats["with_teams"] += bool(result.get("teams"))


def main() -> None:
    f.WORKERS = next((int(a.split("=", 1)[1]) for a in sys.argv if a.startswith("--workers=")), 6)
    table = f.slugs()
    total = len(table)
    todo = sorted((int(pid), s[0]) for pid, s in table.items() if not (hltv_players.DIR / f"{pid}.json").exists())
    f._stats["done"] = total - len(todo)
    started = time.time()
    stop = threading.Event()

    def report() -> None:
        while not stop.wait(5):
            with f._lock:
                s = dict(f._stats)
            elapsed = time.time() - started
            rate = s["fetched"] / elapsed * 60 if elapsed > 0 else 0
            left = total - s["done"] - s["fetched"]
            f.PROGRESS.write_text(json.dumps({**s, "total": total, "rate_per_min": round(rate, 1), "left": left,
                                              "eta_min": round(left / rate, 1) if rate > 0 else None,
                                              "paused_now": max(0, round(f._pause_until - time.time())),
                                              "elapsed_min": round(elapsed / 60, 1), "second_pass": True,
                                              "updated": time.strftime("%H:%M:%S")}), encoding="utf-8")

    threading.Thread(target=report, daemon=True).start()
    print(f"second pass: {len(todo)} players, {f.WORKERS} connections", flush=True)
    with ThreadPoolExecutor(f.WORKERS) as ex:
        list(ex.map(lambda t: one(*t), todo))
    stop.set()
    time.sleep(0.2)
    print(f"finished: {f._stats}", flush=True)
    f.PROGRESS.write_text(json.dumps({**f._stats, "total": total, "left": 0, "finished": True, "second_pass": True,
                                      "updated": time.strftime("%H:%M:%S")}), encoding="utf-8")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
