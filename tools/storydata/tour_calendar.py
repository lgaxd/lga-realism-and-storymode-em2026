"""The historical tournament calendar for Story Mode (ADR 0006), from the parsed archive.

Every S, A, B and C-Tier event of the Main Circuit from 2000 to the last full year of data, with
its real dates, prize pool, LAN or online, and venue. The game's tiers: Valve Majors -> Major,
S -> T1, A -> T2, B -> T3, C -> T4 (old pages call the tiers Premier, Major and Minor).
Left out: CS:Source, national-team and female-only events (the game has no such restrictions),
qualifiers, weeklies and monthlies, showmatches, and events that were cancelled (listed by hand:
the archive cannot tell them from pages it failed to read).

Run:  .venv/Scripts/python tour_calendar.py            (writes out/calendar.json)
      .venv/Scripts/python tour_calendar.py --install  (and puts it in the game's story folder)
"""
from __future__ import annotations

import datetime as dt
import json
import re
import shutil
import sys
from collections import Counter
from pathlib import Path

HERE = Path(__file__).parent
PARSED = HERE / "cache" / "parsed" / "tournament.jsonl"
OUT = HERE / "out" / "calendar.json"
GAME_STORY = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Esports Manager 2026\BepInEx\plugins\RealismOverhaul\story")
LAST_YEAR = 2026

TIERS = {"s-tier": "T1", "premier": "T1", "a-tier": "T2", "major": "T2", "b-tier": "T3", "minor": "T3", "c-tier": "T4"}
# Valve Majors whose name does not say so.
EARLY_MAJORS = {"DreamHack Winter 2013", "ESL Major Series One Katowice 2014", "ESL One: Cologne 2014",
                "DreamHack Winter 2014", "ESL One: Katowice 2015", "ESL One: Cologne 2015",
                "DreamHack Open Cluj-Napoca 2015", "ESL One: Cologne 2016"}
# Announced, then called off (the archive cannot tell a cancelled event from a page it failed to read).
CANCELLED = {"ESL One: Rio Major 2020"}
# "CS2 Major Championship Winter 2025" pages only point at that season's Major.
OVERVIEW = re.compile(r"(CS:GO|CS2) Major Championship")


def is_major(r: dict) -> bool:
    name = r.get("name") or ""
    if name in EARLY_MAJORS:
        return True
    return (r.get("tier") == "S-Tier" and re.search(r"\bMajor\b", name) is not None
            and "Major Series" not in name)


def events() -> list[dict]:
    best: dict[tuple, dict] = {}
    for line in PARSED.read_text(encoding="utf-8").splitlines():
        r = json.loads(line)
        tier = TIERS.get((r.get("tier") or "").strip().lower())
        start, end = r.get("start") or "", r.get("end") or r.get("start") or ""
        if tier is None or len(start) != 10 or len(end) != 10 or not ("2000" <= start[:4] <= str(LAST_YEAR)):
            continue
        rules = (r.get("restrictions") or "").lower()
        if "source" in (r.get("game") or "").lower() or "national" in rules or "female" in rules:
            continue
        # Female events whose page does not list the restriction still say so in their name.
        if re.search(r"qualifier|showmatch|show match|female|women|ladies|girls", (r.get("name") or "") + " " + r["page"], re.I):
            continue
        if (r.get("name") or "") in CANCELLED or OVERVIEW.match(r.get("name") or ""):
            continue
        kind = (r.get("type") or "").lower()
        row = {
            "name": r.get("name") or r["page"].replace("/", " "),
            "tier": "Major" if is_major(r) else tier,
            "start": start, "end": max(start, end),
            "prize": int(r.get("prize_pool") or 0),
            "lan": "offline" in kind,
            "country": r.get("country") or "", "city": "" if "offline" not in kind else (r.get("location") or "").split(",")[0].strip(),
            "teams": int(re.sub(r"\D", "", str(r.get("teams") or "")) or 0) or None,
            "page": r["page"],
        }
        # One event, several pages (redirects, overview pages): keep the one with most data.
        # A LAN is one event per dates, city and tier ("IEM Oakland 2016" is "Intel Extreme Masters
        # Season XI Oakland"); online events go by name.
        key = ((start, row["end"], row["city"].lower(), row["tier"]) if row["lan"] and row["city"]
               else (re.sub(r"[^a-z0-9]", "", row["name"].lower()), start))
        score = (len(r.get("placements") or []), r.get("captured") or "")
        if key not in best or score > best[key][0]:
            best[key] = (score, row)
    rows = sorted((row for _, row in best.values()), key=lambda e: (e["start"], e["name"]))
    return rows


# Invented LAN events (ADR 0006): the archive knows only the big events of the early years, and a
# career would sit idle for months between them (2000 had none before September). Before 2012,
# a gap of more than three weeks between events gets small LANs and cyber-cafe cups, about one a
# fortnight, in the cities the scene played in. Names are made up, never a real event's. From 2012
# on, the archive's calendar is full enough and nothing is invented.
INVENT_UNTIL = 2011
MAX_GAP = 21
SCENE = {  # country -> cities, and the first year it had a LAN scene worth the name
    "Sweden": (2000, ["Stockholm", "Gothenburg", "Malmö", "Jönköping"]),
    "Germany": (2000, ["Berlin", "Hamburg", "Munich", "Frankfurt", "Hanover"]),
    "Denmark": (2000, ["Copenhagen", "Aarhus"]),
    "Finland": (2000, ["Helsinki", "Tampere"]),
    "Norway": (2000, ["Oslo", "Bergen"]),
    "France": (2000, ["Paris", "Lyon"]),
    "Netherlands": (2000, ["Amsterdam", "Rotterdam"]),
    "United Kingdom": (2000, ["London", "Birmingham"]),
    "United States": (2000, ["Dallas", "Los Angeles", "Chicago", "New York", "Atlanta"]),
    "Canada": (2000, ["Toronto", "Montreal"]),
    "Brazil": (2001, ["São Paulo", "Rio de Janeiro", "Curitiba"]),
    "Poland": (2002, ["Warsaw", "Katowice"]),
    "Russia": (2003, ["Moscow", "Saint Petersburg"]),
    "Ukraine": (2004, ["Kyiv"]),
    "China": (2004, ["Beijing", "Shanghai"]),
    "South Korea": (2003, ["Seoul"]),
    "Australia": (2002, ["Sydney", "Melbourne"]),
}
STYLES = ["{city} LAN Party {year}", "Cyber {city} Cup {year}", "{city} Frag Fest {year}", "NetZone {city} Open {year}",
          "{city} Gaming Night {year}", "LANarena {city} {year}", "{city} Cyber Café Championship {year}",
          "Winter LAN {city} {year}", "Summer LAN {city} {year}", "{city} Clan Clash {year}"]


def invented(rows: list[dict]) -> list[dict]:
    import random
    out = []
    for year in range(2000, INVENT_UNTIL + 1):
        rnd = random.Random(f"invented-lans-{year}")
        starts = sorted(dt.date.fromisoformat(e["start"]) for e in rows if e["start"][:4] == str(year))
        points = [dt.date(year, 1, 1) - dt.timedelta(days=7)] + starts + [dt.date(year, 12, 31) + dt.timedelta(days=7)]
        used = set()
        for a, b in zip(points, points[1:]):
            gap = (b - a).days
            if gap <= MAX_GAP:
                continue
            count = gap // 14
            for k in range(1, count + 1):
                start = a + dt.timedelta(days=round(k * gap / (count + 1)) + rnd.randint(-2, 2))
                start -= dt.timedelta(days=(start.weekday() - 4) % 7)  # LANs start on a Friday
                if not (dt.date(year, 1, 1) <= start <= dt.date(year, 12, 29)):
                    continue
                countries = [c for c, (since, _) in SCENE.items() if since <= year]
                country = rnd.choice(countries)
                city = rnd.choice(SCENE[country][1])
                styles = [x for x in STYLES if not (x.startswith("Winter") and start.month not in (11, 12, 1, 2))
                          and not (x.startswith("Summer") and start.month not in (6, 7, 8))]
                for _ in range(20):
                    name = rnd.choice(styles).format(city=city, year=year)
                    if name not in used:
                        break
                used.add(name)
                tier = "T3" if rnd.random() < 0.25 else "T4"
                base = (1500 if tier == "T3" else 500) * (1 + 0.2 * (year - 2000))
                out.append({"name": name, "tier": tier, "start": start.isoformat(),
                            "end": (start + dt.timedelta(days=2)).isoformat(),
                            "prize": int(round(base * rnd.uniform(0.6, 1.6), -2)), "lan": True,
                            "country": country, "city": city, "teams": rnd.choice([8, 16]),
                            "page": "", "invented": True})
    return out


def complete_until(rows: list[dict]) -> str:
    """The last day the archive knows the calendar in full. The last year was captured part-way
    through: past that, only a few big events announced early are known, and the game fills the
    rest of the year with its own calendar. A month is complete while it holds at least 40% of the
    previous year's monthly average."""
    months = Counter(e["start"][:7] for e in rows)
    average = sum(n for m, n in months.items() if m[:4] == str(LAST_YEAR - 1)) / 12
    last = f"{LAST_YEAR - 1}-12"
    for month in range(1, 13):
        key = f"{LAST_YEAR}-{month:02d}"
        if months[key] < 0.4 * average:
            break
        last = key
    year, month = int(last[:4]), int(last[5:])
    nxt = dt.date(year + month // 12, month % 12 + 1, 1)
    return (nxt - dt.timedelta(days=1)).isoformat()


def main() -> None:
    rows = events()
    until = complete_until(rows)
    made = invented(rows)
    rows = sorted(rows + made, key=lambda e: (e["start"], e["name"]))
    print(f"{len(made)} invented LAN events before {INVENT_UNTIL + 1}")
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(json.dumps({"source": "Liquipedia (CC-BY-SA 3.0), via the Internet Archive",
                               "last_year": LAST_YEAR, "complete_until": until, "events": rows},
                              ensure_ascii=False, indent=0), encoding="utf-8")
    print(f"complete until {until}: later in {LAST_YEAR}, the game's calendar fills in")
    by_year = Counter((e["start"][:4], e["tier"]) for e in rows)
    for y in sorted({e["start"][:4] for e in rows}):
        print(y, " ".join(f"{t}:{by_year[(y, t)]}" for t in ("Major", "T1", "T2", "T3", "T4")))
    print(f"{len(rows)} events -> {OUT}")
    if "--install" in sys.argv:
        shutil.copyfile(OUT, GAME_STORY / "calendar.json")
        print(f"installed {GAME_STORY / 'calendar.json'}")


if __name__ == "__main__":
    main()
