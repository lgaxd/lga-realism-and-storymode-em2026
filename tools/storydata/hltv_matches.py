"""Team history for HLTV players whose profile has none, from the matches on that same profile.

HLTV's team-breakdown table lists only the rosters HLTV tracked; a third of its players have
none (5,090 of 16,420), yet their profile still lists their latest results ("Matches" tab): the
date, both teams and the event of each. A result is HLTV's own record of the player in that line-up,
so it is direct evidence of the team and the time (well over the 66% asked of this data).

Which side was his: the "recent matches" box on the same page names the opponent of each match,
so his team is the other one. Without it, the team he appears with in more results than any other
is his; a result that settles neither is left out rather than guessed.

His spell with a team runs from his first to his last result with it. Stored in his cached JSON
as "match_teams" (the "teams" field stays HLTV's own), and snapshot._merge_hltv reads either.

Pages are read again from the capture already known (no index query): hltv_fast's connections
and pause-together handling. A player whose page parsed without a nick is asked of the index
(hltv_second), as the page we have is not his profile.

Run:  .venv/Scripts/python hltv_matches.py [--workers=N] [--wait-for=hltv_second.py]
"""
from __future__ import annotations

import datetime as dt
import html as htmllib
import json
import re
import subprocess
import sys
import threading
import time
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor

import hltv_fast as f
import hltv_players
import hltv_second

RESULTS = re.compile(r'<h2 class="standard-headline">Latest results for.*?</table>', re.S)
EVENT = re.compile(r'<tr class="event-header-cell">\s*<th[^>]*>\s*(?:<a href="/events/\d+/[^"]*"[^>]*>)?([^<]+)<')
ROW = re.compile(r'<tr class="team-row">(.*?)</tr>', re.S)
UNIX = re.compile(r'data-unix="(\d+)"')
SIDE = re.compile(r'<a href="/team/(\d+)/[^"]*" class="team-name team-([12])">([^<]+)</a>')
# The layout before ~2021: a side is its name and its logo (by id), no link.
SIDE_NAME_OLD = re.compile(r'<span class="team-([12])">([^<]+)</span>')
LOGO_OLD = re.compile(r'/team/logo/(\d+)"')
STATS = re.compile(r'/stats/matches/(\d+)/')
BOX = re.compile(r'<a href="/stats/matches/(\d+)/[^"]*" class="playerpage-matchbox.*?<div class="text-ellipsis">([^<]+)</div>', re.S)


def results(page: str, current: int | None = None) -> list[dict]:
    """His results: date, the team he played for (id, name) and the event, oldest first.
    `current`: the id of his team on the day of the capture, which settles a result against another."""
    block = RESULTS.search(page)
    if not block:
        return []
    opponent = {mid: htmllib.unescape(name.strip()) for mid, name in BOX.findall(page)}
    rows = []
    # The event headers and rows interleave: each row belongs to the header above it.
    events = [(m.start(), htmllib.unescape(m.group(1).strip())) for m in EVENT.finditer(block.group(0))]
    for m in ROW.finditer(block.group(0)):
        stamp, sides = UNIX.search(m.group(1)), SIDE.findall(m.group(1))
        if len(sides) != 2:
            names, logos = SIDE_NAME_OLD.findall(m.group(1)), LOGO_OLD.findall(m.group(1))
            if len(names) == 2 and len(logos) == 2:
                sides = [(logos[0], "1", names[0][1]), (logos[1], "2", names[1][1])]
        if not stamp or len(sides) != 2:
            continue
        mid = STATS.search(m.group(1))
        event = next((name for at, name in reversed(events) if at < m.start()), None)
        rows.append({"date": dt.datetime.fromtimestamp(int(stamp.group(1)) / 1000, dt.UTC).date().isoformat(),
                     "sides": [(int(t), htmllib.unescape(n.strip())) for t, _, n in sides],
                     "opponent": opponent.get(mid.group(1)) if mid else None, "event": event})
    seen = Counter(t for r in rows for t, _ in r["sides"])
    out = []
    for r in rows:
        (a, an), (b, bn) = r["sides"]
        own = None
        if r["opponent"] and (r["opponent"] == an) != (r["opponent"] == bn):
            own = (b, bn) if r["opponent"] == an else (a, an)
        elif current in (a, b):
            own = (a, an) if current == a else (b, bn)
        elif seen[a] != seen[b] and max(seen[a], seen[b]) >= 2:
            own = (a, an) if seen[a] > seen[b] else (b, bn)
        if own:
            out.append({"date": r["date"], "team_id": own[0], "team": own[1], "event": r["event"]})
    return sorted(out, key=lambda r: r["date"])


def spells(rows: list[dict], current: dict | None = None, captured: str | None = None) -> list[dict]:
    by_team: dict[int, list[dict]] = defaultdict(list)
    for r in rows:
        by_team[r["team_id"]].append(r)
    if current and captured:  # HLTV named his team on the day of the capture: he was on it then
        day = f"{captured[:4]}-{captured[4:6]}-{captured[6:8]}"
        rs = by_team[current["team_id"]]
        rs.append({"date": day, "team_id": current["team_id"], "team": current["team"], "event": None})
        rs.sort(key=lambda r: r["date"])
    return sorted(({"team": rs[-1]["team"], "team_id": tid, "join": rs[0]["date"], "leave": rs[-1]["date"],
                    "results": len(rs)} for tid, rs in by_team.items()), key=lambda s: s["join"])


def one(path) -> None:
    h = json.loads(path.read_text(encoding="utf-8"))
    if h.get("teams") or ("match_teams" in h and not REDO(h)):
        return
    if not h.get("captured"):
        # No capture of his newest slug: ask the index for his captures under any slug.
        if "match_teams" in h:
            return  # asked already
        path.unlink()
        hltv_second.one(h["id"], h["slug"])
        if not path.exists():
            return
        h = json.loads(path.read_text(encoding="utf-8"))
        if h.get("teams"):
            return
    r = hltv_second.get(f"https://web.archive.org/web/{h['captured']}id_/https://www.hltv.org/player/{h['id']}/{h['slug']}")         if h.get("captured") else None
    page = r.content.decode("utf-8", "replace") if r is not None else ""
    # The team-breakdown table first (the older layout was not read the first time), then results.
    parsed = hltv_players.parse(page, h["captured"]) if page else {"teams": []}
    for k in ("nick", "name", "country", "born", "born_year"):
        if parsed.get(k) and not h.get(k):
            h[k] = parsed[k]  # the 2017-2020 layout was not read the first time
    h["teams"] = parsed["teams"]
    current = parsed.get("current")
    h["match_teams"] = [] if h["teams"] else spells(results(page, current and current["team_id"]), current, h["captured"])
    path.write_text(json.dumps(h, ensure_ascii=False), encoding="utf-8")
    with f._lock:
        f._stats["fetched"] += 1
        f._stats["with_teams"] += bool(h["teams"] or h["match_teams"])


def REDO(h: dict) -> bool:
    """A page in the layout before ~2021, read before both parsers knew it."""
    return "--redo-old" in sys.argv and (h.get("captured") or "9") < "2023"


def running(name: str) -> bool:
    """Whether a process other than this one (whose command line names it too) runs `name`."""
    query = (f"@(Get-CimInstance Win32_Process | Where-Object {{ $_.CommandLine -like '*{name}*' "
             f"-and $_.CommandLine -notlike '*hltv_matches*' -and $_.Name -eq 'python.exe' }}).Count")
    out = subprocess.run(["powershell", "-NoProfile", "-Command", query], capture_output=True, text=True).stdout.strip()
    return not out.isdigit() or int(out) > 0  # a failed query counts as still running


def main() -> None:
    wait = next((a.split("=", 1)[1] for a in sys.argv if a.startswith("--wait-for=")), None)
    if wait:
        print(f"waiting for {wait} to finish", flush=True)
        while running(wait):
            time.sleep(60)
    f.WORKERS = next((int(a.split("=", 1)[1]) for a in sys.argv if a.startswith("--workers=")), 6)
    todo = []
    for path in hltv_players.DIR.glob("*.json"):
        h = json.loads(path.read_text(encoding="utf-8"))
        if not h.get("teams") and ("match_teams" not in h or REDO(h)):
            todo.append(path)
    total = len(todo)
    started = time.time()
    stop = threading.Event()

    def report() -> None:
        while not stop.wait(5):
            with f._lock:
                s = dict(f._stats)
            elapsed = time.time() - started
            rate = s["fetched"] / elapsed * 60 if elapsed > 0 else 0
            left = total - s["fetched"]
            f.PROGRESS.write_text(json.dumps({**s, "done": 0, "total": total, "rate_per_min": round(rate, 1), "left": left,
                                              "eta_min": round(left / rate, 1) if rate > 0 else None,
                                              "paused_now": max(0, round(f._pause_until - time.time())),
                                              "elapsed_min": round(elapsed / 60, 1), "label": "step 3: teams from match results",
                                              "updated": time.strftime("%H:%M:%S")}), encoding="utf-8")

    threading.Thread(target=report, daemon=True).start()
    print(f"{total} players without a team history, {f.WORKERS} connections", flush=True)
    with ThreadPoolExecutor(f.WORKERS) as ex:
        list(ex.map(one, todo))
    stop.set()
    time.sleep(0.2)
    print(f"finished: {f._stats}", flush=True)
    f.PROGRESS.write_text(json.dumps({**f._stats, "done": 0, "total": total, "left": 0, "finished": True,
                                      "label": "step 3: teams from match results",
                                      "updated": time.strftime("%H:%M:%S")}), encoding="utf-8")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
