"""Every HLTV player, from the Internet Archive: name, nationality, birth date and team history.

Liquipedia (the archive we build worlds from) has pages for some 4,500 Counter-Strike players;
HLTV knows over 20,000. HLTV's player page carries the whole team history with months (the
"team-breakdown" table), the real name, the nationality and the date of birth. This reads the
latest archived capture of every HLTV player page (hltv.index(): every page the Archive knows)
and keeps only what it parsed, one small JSON per player in cache/hltv/players/<id>.json.

snapshot.py merges them into its archive (ADR 0004): a player Liquipedia does not know becomes a
real player with HLTV's team history, and one it knows gains HLTV's spells where it has none.

Run:  .venv/Scripts/python hltv_players.py            (resumes where it stopped)
      .venv/Scripts/python hltv_players.py --shard=0/3 (one of three parallel runs)
      .venv/Scripts/python hltv_players.py --stats    (how many are done)
"""
from __future__ import annotations

import datetime as dt
import html as htmllib
import json
import re
import sys

import archive
import hltv

DIR = hltv.DIR / "players"
# Two layouts: "playerNickname" (2021 on) and "player-nick" (2017-2020).
NICK = re.compile(r'<h1 class="(?:playerNickname|player-nick)[^"]*"[^>]*>([^<]+)</h1>')
REAL = re.compile(r'<div class="(?:playerRealname|player-realname)"[^>]*>\s*(?:<img[^>]*>)?\s*([^<]*)</div>')
# The player's own flag: in the summary box (newer layout) or before the real name (older).
FLAG = re.compile(r'(?:stat-box-left-flag"><img|<div class="(?:playerRealname|player-realname)"[^>]*>\s*<img) alt="([^"]+)"')
# His team on the day of the capture: a link in the "Current team" cell ("-" or "No team" without one).
CURRENT = re.compile(r'Current team</(?:b|span)>(?:(?!</div>).)*?<a href="/team/(\d+)/[^"]*"[^>]*>\s*([^<]+)</a>', re.S)
BORN = re.compile(r'<span>Born</span><span>([^<]+)</span>')
AGE = re.compile(r'playerAge.*?<span itemprop="text">(\d+) years', re.S)
BREAKDOWN = re.compile(r'<table class="table-container team-breakdown">(.*?)</table>', re.S)
ROW = re.compile(r'<tr class="team[ "][^>]*>(.*?)</tr>', re.S)
UNIX = re.compile(r'data-unix="(\d+)"')
TEAM = re.compile(r'<a href="/team/(\d+)/[^"]*">.*?<span class="team-name[^"]*">([^<]+)</span>', re.S)
# The layout before ~2021: the team has no link, only its logo (by id) and its name.
TEAM_OLD = re.compile(r'/team/logo/(\d+)".*?<span class="gtSmartphone-only">([^<]+)</span>', re.S)


def parse(page: str, stamp: str) -> dict:
    out: dict = {"captured": stamp}
    if m := NICK.search(page):
        out["nick"] = htmllib.unescape(m.group(1).strip())
    if m := REAL.search(page):
        out["name"] = htmllib.unescape(m.group(1).strip()) or None
    if m := FLAG.search(page):
        out["country"] = htmllib.unescape(m.group(1))
    if m := BORN.search(page):
        try:
            out["born"] = dt.datetime.strptime(m.group(1).strip(), "%d %B %Y").date().isoformat()
        except ValueError:
            pass
    if "born" not in out and (m := AGE.search(page)):
        out["born_year"] = int(stamp[:4]) - int(m.group(1))
    teams = []
    if m := BREAKDOWN.search(page):
        for row in ROW.findall(m.group(1)):
            t = TEAM.search(row) or TEAM_OLD.search(row)
            stamps = UNIX.findall(row)
            if not t or not stamps:
                continue
            join = dt.datetime.utcfromtimestamp(int(stamps[0]) / 1000).date().isoformat()
            leave = dt.datetime.utcfromtimestamp(int(stamps[1]) / 1000).date().isoformat() if len(stamps) > 1 else None
            teams.append({"team": htmllib.unescape(t.group(2).strip()), "team_id": int(t.group(1)), "join": join, "leave": leave})
    out["teams"] = teams
    if m := CURRENT.search(page):
        out["current"] = {"team_id": int(m.group(1)), "team": htmllib.unescape(m.group(2).strip())}
    return out


def player(pid: int, slug: str) -> dict | None:
    """The parsed latest capture of one player page (cached), or None if there is none."""
    path = DIR / f"{pid}.json"
    if path.exists():
        return json.loads(path.read_text(encoding="utf-8"))
    found = None
    # The index gives the newest capture under any of the player's slugs (nicks change: s1mple's
    # page was once /baiter); only that page is read.
    rows = archive.cdx({"url": f"hltv.org/player/{pid}/", "matchType": "prefix", "filter": "statuscode:200",
                        "fl": "timestamp,original"})
    rows = [r for r in (rows[1:] if rows else []) if f"/player/{pid}/" in r[1]]
    for stamp, original in sorted(rows, reverse=True)[:2]:
        try:
            page = archive.get(f"https://web.archive.org/web/{stamp}id_/{original}").content.decode("utf-8", "replace")
        except archive.FetchFailed:
            raise  # throttled: nothing is cached, the next run asks again
        except Exception:
            continue
        found = parse(page, stamp)
        if found.get("nick"):
            break
    result = found or {"captured": None, "teams": []}
    result["id"] = pid
    result["slug"] = slug
    DIR.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(result, ensure_ascii=False), encoding="utf-8")
    return result


def ids() -> list[tuple[int, str]]:
    """Every HLTV player id with a slug, most likely relevant first (lower ids are older players)."""
    seen: dict[int, str] = {}
    for slug, pids in hltv.index().items():
        for pid in pids:
            seen.setdefault(pid, slug)
    return sorted(seen.items())


def main() -> None:
    todo = ids()
    if "--stats" in sys.argv:
        done = [json.loads(p.read_text(encoding="utf-8")) for p in DIR.glob("*.json")] if DIR.exists() else []
        with_teams = sum(1 for d in done if d.get("teams"))
        print(f"{len(done)}/{len(todo)} players read, {with_teams} with a team history")
        return
    shard = next((a.split("=", 1)[1] for a in sys.argv if a.startswith("--shard=")), "0/1")
    k, n = (int(x) for x in shard.split("/"))
    todo = [t for t in todo if t[0] % n == k]
    done = fetched = 0
    for i, (pid, slug) in enumerate(todo):
        if (DIR / f"{pid}.json").exists():
            done += 1
            continue
        try:
            player(pid, slug)
            fetched += 1
        except archive.FetchFailed:
            continue
        if fetched % 25 == 0:
            print(f"  {i + 1}/{len(todo)}: {done + fetched} read ({fetched} now)", flush=True)
    print(f"{done + fetched}/{len(todo)} players read")


if __name__ == "__main__":
    main()
