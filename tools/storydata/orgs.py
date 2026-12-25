"""Org Stature: how big an organization each real team was, year by year (ADR 0010).

In a career the best teams of the moment draw the best players, whoever they are, so a clan that
starts winning keeps its stars for ever. In real life those players were bought by the
organizations with the money and the name. This builds story/orgs.json, for the mod's transfer
market (StoryMode/StoryOrgs.cs): for each real team, its Stature (0-100) every year.

A year counts by the team's place among all teams by that year's results (tier of the event and
place in it). The Stature of a year adds:
  * the years before it, each a fifth lighter than the next: a name lasts longer than a line-up;
  * the two years after it: a new organization with means (fnatic in 2004) is on its way up;
and it halves with each year the team has stopped playing. So SK Gaming is big from 2002 to 2016,
bad years included, and Clan Z, first in 2000 and gone in 2002, is nobody by 2004.
A team with no logo in the archive never had more than a name: half.

Run:  .venv/Scripts/python orgs.py            (writes out/orgs.json and prints the biggest; ~1 minute)
      .venv/Scripts/python orgs.py --install  (and puts it in the game's story folder)
"""
from __future__ import annotations

import datetime as dt
import json
import math
import re
import sys
from collections import defaultdict

import logos
import snapshot
from debuts import GAME_STORY, SECOND_TEAMS

OUT = snapshot.OUT / "orgs.json"
FIRST, LAST = 1999, 2026
NOBODY = 150  # a place in the year's results from which a team counts for nothing
SMALLEST = 5  # a lower Stature is left out: the mod takes a team it does not know for a clan


def norm(name: str) -> str:
    """As StoryOrgs.Norm: letters and digits only."""
    return "".join(c for c in name.lower() if c.isalnum())


def places(arc: snapshot.Archive) -> dict[str, dict[int, int]]:
    """team -> year -> its place among all teams by the results of that year."""
    events: dict[str, dict[int, dict[str, float]]] = defaultdict(lambda: defaultdict(dict))
    for team, results in arc.results.items():
        key = arc.canonical(team)
        for tournament, (when, place, tier, _) in results.items():
            events[key][dt.date.fromordinal(when).year][tournament] = snapshot.tier_weight(tier) * snapshot.place_weight(place)
    out: dict[str, dict[int, int]] = defaultdict(dict)
    for year in range(FIRST, LAST + 1):
        scores = {t: sum(y[year].values()) for t, y in events.items() if year in y}
        for i, team in enumerate(sorted(scores, key=lambda t: (-scores[t], t)), 1):
            out[team][year] = i
    return out


def stature(by_year: dict[int, int], year: int) -> float:
    def worth(y: int) -> float:
        return max(0.0, 1 - math.log(by_year[y]) / math.log(NOBODY)) if y in by_year else 0.0

    before = sum(worth(year - k) * 0.8 ** k for k in range(12))
    idle = next((k for k in range(12) if year - k in by_year), None)
    if idle is not None and idle > 1:
        before *= 0.5 ** (idle - 1)
    after = sum(worth(year + k) * 0.6 ** k for k in (1, 2))
    return 1 - math.exp(-(before + after) / 2)


def main() -> None:
    arc = snapshot.Archive()
    by_team = places(arc)
    if not logos.INDEX.exists():
        logos.build_index()
    pictures = json.loads(logos.INDEX.read_text(encoding="utf-8"))

    # Every name a career may show a team under.
    names: dict[str, set[str]] = defaultdict(set)
    for team, used in arc.names.items():
        names[arc.canonical(team)] |= {n for _, n in used}
    for alias, team in arc.alias.items():
        if team in arc.teams:
            names[arc.canonical(team)].add(alias)
    for pack in snapshot.OUT.iterdir():
        teams = pack / "Teams.csv"
        pages = pack / "team_pages.tsv"
        if not teams.exists() or not pages.exists():
            continue
        page_of = dict(line.split("\t", 1) for line in pages.read_text(encoding="utf-8").splitlines() if "\t" in line)
        for row in snapshot.read_table(teams)[1]:
            page = page_of.get(row["Nick"])
            if page:
                names[arc.canonical(page)] |= {row["Name"], row["Nick"]}

    out, taken = [], {}
    order = sorted(by_team, key=lambda t: (-max(stature(by_team[t], y) for y in range(2000, LAST + 1)), t))
    for team in order:
        if SECOND_TEAMS.search(team) or arc.female(team):
            continue
        real_logo = bool((arc.teams.get(team) or {}).get("logo") or pictures.get(logos.norm(team)))
        series = {}
        for year in range(2000, LAST + 1):
            s = round(100 * stature(by_team[team], year) * (1 if real_logo else 0.5))
            if s >= SMALLEST:
                series[str(year)] = s
        # Two teams of one name: the bigger one has it (they are the same name in a career).
        mine = sorted({k for n in names[team] | {team, snapshot.display(team)} if (k := norm(n)) and k not in taken})
        if not series or not mine:
            continue
        taken.update(dict.fromkeys(mine, team))
        out.append({"team": team, "names": mine, "stature": series})
    OUT.write_text(json.dumps({"source": "Liquipedia (CC-BY-SA 3.0), via the Internet Archive", "teams": out},
                              ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    for year in (2001, 2004, 2007, 2010, 2013, 2016, 2020, 2025):
        top = sorted(((t["stature"].get(str(year), 0), t["team"]) for t in out), reverse=True)
        print(f"{year}: {sum(s >= 35 for s, _ in top)} organizations ({sum(s >= 60 for s, _ in top)} big): "
              + ", ".join(f"{n} {s}" for s, n in top[:20]))
    print(f"{len(out)} teams -> {OUT}")
    if "--install" in sys.argv:
        (GAME_STORY / "orgs.json").write_bytes(OUT.read_bytes())
        print(f"installed {GAME_STORY / 'orgs.json'}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
