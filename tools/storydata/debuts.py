"""Debuts: the real players who enter a Story Mode career as history reaches them (ADR 0007).

A start pack holds the world on its Start Date. Without more, a career begun in 2005 never sees
s1mple or donk: the game only invents new players. This builds story/debuts.json, one record per
real player who was ever on a team, with:

  * debut:   the first day the archive shows him playing (a tournament or a team spell);
  * row:     his Players.csv row the first quarter he was on a team (nick, names, birth date,
             country, roles, attributes at that level), on the game's scale of the time;
  * skills:  his skill each quarter he was on a team, and peak, the best of them.

The mod adds a player to the career a while before his debut, as a free agent, at the level of
his row and with his peak as potential; what he becomes is up to the career. Players already in
the start pack are left alone.

Run:  .venv/Scripts/python debuts.py            (writes out/debuts.json)
      .venv/Scripts/python logos.py photos out/debuts  (their photos)
      .venv/Scripts/python debuts.py --install  (and puts it in the game's story folder)
"""
from __future__ import annotations

import datetime as dt
import re
import json
import sys

import snapshot

OUT = snapshot.OUT / "debuts.json"
GAME_STORY = snapshot.GAME / "plugins" / "RealismOverhaul" / "story"
FIRST, LAST = 2000, 2026
# A team enters a career only if it was ever among the best of its time.
NOTABLE_RANK = 60
SECOND_TEAMS = re.compile(r"\b(academy|junior|juniors|talent|youth|young|ladies|female|women|fe)\b", re.I)


def quarters():
    for year in range(FIRST, LAST + 1):
        for month in (1, 4, 7, 10):
            d = dt.date(year, month, 1)
            if d <= dt.date(LAST, 4, 1):
                yield d.isoformat()


def main() -> None:
    ref, arc = snapshot.Reference(snapshot.DEFAULT_REFERENCE), snapshot.Archive()
    first_row: dict[str, tuple[str, dict]] = {}
    skills: dict[str, dict[str, int]] = {}
    # The wiki's birth date, when it has one: the start packs make a 13-year-old on an old roster
    # older (a namesake is likelier there), but a debut is the real person's (ZywOo played for
    # small teams at 13). He enters a career at 16 at the earliest.
    born = {}
    for page, rec in arc.players.items():
        b = snapshot.day(rec.get("born") or snapshot.born_in(rec.get("bio")))
        if b:
            born[page] = dt.date.fromordinal(b)
    teams: dict[str, dict] = {}  # team page -> first appearance, names over time, first roster
    for at in quarters():
        world = snapshot.build(at, ref, arc)
        page_of = {nick: page for nick, page in world["player_pages"].items()}
        for rank, row in enumerate(world["teams"], 1):  # strongest first
            key = world["pages"].get(row["Nick"])
            if not key:
                continue
            if key in teams:
                teams[key]["best_rank"] = min(teams[key]["best_rank"], rank)
            t = teams.get(key)
            if t is None:
                roster = [page_of[n] for n in world["order"].get(row["Nick"], []) if n in page_of]
                teams[key] = t = {"page": key, "first_on_team": at, "name": row["Name"], "country": row["Country"],
                                  "rating": int(row["Rating"]), "ers": int(row["ERS"]) if str(row["ERS"]).isdigit() else 0,
                                  "roster": roster, "names": [[at, row["Name"]]], "best_rank": rank}
            elif t["names"][-1][1] != row["Name"]:
                t["names"].append([at, row["Name"]])
        for row in world["players"]:
            page = page_of.get(row["Nick"])
            if not page:
                continue  # invented to fill a roster
            when = dt.date.fromisoformat(at)
            if page in born and (when - born[page]).days < 16 * 365:
                continue
            skills.setdefault(page, {})[at] = int(row["Skill"])
            if page not in first_row:
                row = {k: v for k, v in row.items() if not k.startswith("_")}
                row["Team"] = ""
                if page in born:
                    row["Birthdate"] = born[page].strftime("%d.%m.%Y")
                first_row[page] = (at, row)
        print(f"  {at}: {len(world['players'])} players, {len(first_row)} seen so far", flush=True)

    records = []
    for page, (at, row) in first_row.items():
        days = [d for d, _ in arc.evidence.get(page, [])]
        days += [join for _, join, _, _ in arc.spells.get(page, []) if join]
        debut = dt.date.fromordinal(min(days)).isoformat() if days else at
        series = skills[page]
        if page in born:  # history before 16 is not his career's start in the game
            debut = max(debut, (born[page] + dt.timedelta(days=16 * 365)).isoformat())
        records.append({"page": page, "debut": min(debut, at), "first_on_team": at,
                        "row": {k: "" if v is None else str(v) for k, v in row.items()},  # the mod reads text cells
                        "skills": series, "peak": max(series.values())})
    # Team debuts: the day the team was first seen playing (at most a quarter before the first
    # world it is in). A player of its first roster who debuted with it enters with it.
    team_records = []
    for key, t in teams.items():
        if t["best_rank"] > NOTABLE_RANK:
            continue  # one of a thousand small teams of its time: the game's own teams stand in
        if SECOND_TEAMS.search(t["name"]) or SECOND_TEAMS.search(key):
            continue  # academies and female teams: the game ties the first to a club and cannot restrict the second
        days = [d for p in t["roster"] for d, team in arc.evidence.get(p, []) if arc.canonical(team) == arc.canonical(key)]
        days += [j for p in t["roster"] for team, j, _, _ in arc.spells.get(p, []) if j and arc.canonical(team) == arc.canonical(key)]
        first = dt.date.fromisoformat(t["first_on_team"])
        seen = [d for d in days if d >= (first - dt.timedelta(days=92)).toordinal()]
        t["debut"] = dt.date.fromordinal(min(seen)).isoformat() if seen else t["first_on_team"]
        team_records.append(t)
    team_records.sort(key=lambda t: t["debut"])
    by_page = {r["page"]: r for r in records}
    for t in team_records:
        for p in t["roster"]:
            r = by_page.get(p)
            if r and r["first_on_team"] == t["first_on_team"] and "team" not in r:
                r["team"] = t["page"]  # he enters the scene with this team
    records.sort(key=lambda r: r["debut"])
    OUT.write_text(json.dumps({"source": "Liquipedia (CC-BY-SA 3.0), via the Internet Archive; levels from the reference database",
                               "players": records, "teams": team_records}, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    # A pack-like folder for logos.py: `logos.py photos out/debuts` fetches their photos into the
    # game's story/debuts/photos, where the mod looks for the players it added.
    folder = snapshot.OUT / "debuts"
    folder.mkdir(exist_ok=True)
    (folder / "player_pages.tsv").write_text("".join(f"{r['row']['Nick']}\t{r['page']}\n" for r in records), encoding="utf-8")
    (folder / "own_photos.json").write_text("[]", encoding="utf-8")
    # Their logos (logos.py fetch/install out/debuts): one row per name a team had, with the
    # date it took it, so each name gets the logo of its time.
    import csv
    with (folder / "Teams.csv").open("w", encoding="utf-8", newline="") as f:
        w = csv.writer(f, delimiter=";")
        w.writerow(["Nick", "Name", "BgColor", "Date"])
        pages = []
        for t in team_records:
            for when, name in t["names"]:
                w.writerow([name, name, "#%06x" % (snapshot.stable(t["page"]) & 0xFFFFFF), max(when, t["debut"]) if when == t["first_on_team"] else when])
                pages.append(f"{name}\t{t['page']}\n")
    (folder / "team_pages.tsv").write_text("".join(pages), encoding="utf-8")
    by_year: dict[str, int] = {}
    for r in records:
        by_year[r["debut"][:4]] = by_year.get(r["debut"][:4], 0) + 1
    print(" ".join(f"{y}:{n}" for y, n in sorted(by_year.items())))
    print(f"{len(records)} players, {len(team_records)} teams ({sum(1 for r in records if 'team' in r)} players enter with their first team) -> {OUT}")
    if "--install" in sys.argv:
        (GAME_STORY / "debuts.json").write_bytes(OUT.read_bytes())
        print(f"installed {GAME_STORY / 'debuts.json'}")


if __name__ == "__main__":
    main()
