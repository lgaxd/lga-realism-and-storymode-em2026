"""Step 3: build "the world on date D" in the game's database format (Story Mode start).

Reads the parsed archive records (reparse.py) and a reference database exported from the game
(EmdbExport), and writes Players.csv, Teams.csv, Staff.csv, roster_order.json (plus the reference
Tournaments.csv and Sponsors.csv, unchanged for now) and a report into out/<date>/.

How the world is decided:
  * Rosters: a player is on a team at D if a team page lists him with join <= D < leave; without
    that, his latest tournament roster or result in the 180 days before D decides.
  * Teams: every team with at least 4 known players at D (filled up to 5 with generated players).
  * Strength: placements weighted by tier and place, fading over the year before D (results in
    the 180 days after D count at half weight: they show the strength the roster already had).
    Team and player scores are mapped by quantile onto the reference database's Rating / Skill
    distribution, so every era plays on the game's familiar scale.
  * Attributes: a player in the reference database keeps his own profile, shifted to his skill at
    D; anyone else borrows the profile of a reference player with the same skill and role.

The output mixes CC-BY-SA facts with numbers from the reference database: it is built locally
and never published (ADR 0004).

Run:  .venv/Scripts/python snapshot.py 2013-08-01 [--reference DIR] [--out DIR]
      .venv/Scripts/python snapshot.py 2026-04-01 --calibrate   (compare with the reference)
"""
from __future__ import annotations

import argparse
import bisect
import csv
import datetime as dt
import hashlib
import json
import re
from collections import Counter, defaultdict
from pathlib import Path

import archive
from hltv import same_person as _same_person

PARSED = archive.CACHE / "parsed"
GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Esports Manager 2026\BepInEx")
DEFAULT_REFERENCE = GAME / "RealismOverhaul-emdb-luccaneta_s_GLOBAL_UPDATED"
OUT = Path(__file__).parent / "out"

TIER_WEIGHT = {"s": 1.0, "premier": 1.0, "major": 0.55, "a": 0.55, "b": 0.3, "minor": 0.3, "c": 0.15,
               "qualifier": 0.08, "monthly": 0.05, "weekly": 0.03}
# Attributes that measure playing ability (shifted with skill); the rest is personality/physique.
ABILITY = ["AWP", "Rifle", "Pistol", "Reaction", "Tactic", "Creativity", "Teamwork", "Grenades",
           "Clutch", "Perception"]
ROLES = {"awp": "AWPer", "sniper": "AWPer", "rifl": "Rifler", "entry": "Entry fragger", "lurk": "Lurker",
         "support": "Support", "in-game leader": "In-game leader", "igl": "In-game leader", "captain": "In-game leader"}
NOT_A_TEAM = {"TBD", "TBA", ""}


# ---------------------------------------------------------------- small helpers

def day(text: str | None) -> int | None:
    """'YYYY[-MM[-DD]]' -> ordinal day; unknown parts become the middle of the period."""
    if not text:
        return None
    m = re.match(r"(\d{4})(?:-(\d{2}))?(?:-(\d{2}))?", text)
    if not m:
        return None
    y, mo, d = int(m.group(1)), m.group(2), m.group(3)
    try:
        return dt.date(y, int(mo) if mo else 7, int(d) if d else (15 if mo else 1)).toordinal()
    except ValueError:
        return None


def place_of(text: str | None) -> int | None:
    m = re.search(r"\d+", text or "")
    return int(m.group()) if m else None


def place_weight(place: int | None) -> float:
    if place is None:
        return 0.05
    for limit, w in ((1, 1.0), (2, 0.7), (4, 0.5), (8, 0.32), (16, 0.18)):
        if place <= limit:
            return w
    return 0.08


# A stage of a tiered event ("Qualifier ( B-Tier )") counts for part of that tier.
STAGE_SHARE = {"qualifier": 0.35, "online stage": 0.6, "monthly": 0.4, "weekly": 0.25,
               "points": 0.0, "showmatch": 0.0}


def tier_weight(tier: str | None) -> float:
    t = (tier or "").lower()
    m = re.search(r"\(\s*([a-z]+)[- ]tier\s*\)", t)
    if m:
        return TIER_WEIGHT.get(m.group(1), 0.05) * STAGE_SHARE.get(t.split("(")[0].strip(), 0.5)
    t = t.replace("-tier", "").replace(" tier", "").strip()
    return TIER_WEIGHT.get(t, 0.05)


# How far after D results and line-ups still tell about the world at D (days). A world the archive
# knows almost nothing about before D (2000: the first big events were in December) looks further.
AHEAD = 180
THIN_WORLD = 16  # teams


def fade(when: int, at: int) -> float:
    """Weight of a result dated `when` for the world at `at` (the last 18 months count)."""
    if when <= at:
        return max(0.0, 1 - (at - when) / 540)
    return max(0.0, 0.5 * (1 - (when - at) / (AHEAD + 30)))


def stable(*parts: str) -> int:
    """Deterministic pseudo-random number from text (same input, same world)."""
    return int(hashlib.sha1("|".join(parts).encode("utf-8")).hexdigest()[:8], 16)


def clean_name(text: str | None) -> str:
    """'(Native script) Romanized Name' -> 'Romanized Name'."""
    t = re.sub(r"^\(.*?\)\s*", "", text or "").strip()
    return t.replace(";", ",")


DISAMBIG = re.compile(r"^(.+?) \(([^()]+)\)$")


def title(text: str) -> str:
    """A wiki title as a key: first letter upper (MediaWiki ignores its case), and a disambiguation
    in brackets lower case, so 'AdreN (American Player)' and 'AdreN (American player)' meet."""
    text = text[:1].upper() + text[1:]
    m = DISAMBIG.match(text)
    return f"{m.group(1)} ({m.group(2).lower()})" if m else text


def display(key: str) -> str:
    """'Astralis (finnish team)' -> 'Astralis': the brackets only tell wiki pages apart."""
    m = DISAMBIG.match(key)
    return m.group(1) if m and not m.group(2).startswith("female") else key


def short_team(title: str) -> str:
    title = display(title)
    t = re.sub(r"^Team ", "", title)
    t = re.sub(r" (Esports|eSports|e-Sports|Gaming|Clan|Esport|Club)$", "", t)
    return t.replace(";", ",")[:20]


def quantile_map(values: dict, target: list[int]) -> dict:
    """Map scores onto a target distribution by rank; equal scores get the same value."""
    if not values or not target:
        return {}
    tgt = sorted(target)
    ordered = sorted(set(values.values()))
    keys_by_score = defaultdict(list)
    for k, v in values.items():
        keys_by_score[v].append(k)
    n, below, out = len(values), 0, {}
    for v in ordered:
        group = keys_by_score[v]
        q = (below + len(group) / 2) / n
        out.update({k: tgt[min(len(tgt) - 1, int(q * len(tgt)))] for k in group})
        below += len(group)
    return out


def read_table(path: Path) -> tuple[list[str], list[dict]]:
    with path.open(encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f, delimiter=";")
        return list(reader.fieldnames or []), list(reader)


def write_table(path: Path, header: list[str], rows: list[dict]) -> None:
    with path.open("w", encoding="utf-8", newline="") as f:
        w = csv.writer(f, delimiter=";", lineterminator="\n")
        w.writerow(header)
        for r in rows:
            w.writerow([str(r.get(h, "") if r.get(h) is not None else "").replace(";", ",").replace("\n", " ")
                        for h in header])


def roles_from(text: str | None) -> list[str]:
    out = []
    for part in re.split(r"[,/]| and ", (text or "").lower()):
        for key, role in ROLES.items():
            if key in part and role not in out:
                out.append(role)
    return out


# ---------------------------------------------------------------- the archive, indexed

class Archive:
    def __init__(self) -> None:
        self.tournaments: dict[str, dict] = {}
        self.teams: dict[str, dict] = {}
        self.players: dict[str, dict] = {}
        for kind, store in (("tournament", self.tournaments), ("team", self.teams), ("player", self.players)):
            path = PARSED / f"{kind}.jsonl"
            if not path.exists():
                continue
            for line in path.read_text(encoding="utf-8").splitlines():
                r = json.loads(line)
                old = store.get(r["page"])
                if old is None or r.get("captured", "") > old.get("captured", ""):
                    store[r["page"]] = r
        # One entity can be stored under several titles (redirects): the page heading is canonical.
        self.alias: dict[str, str] = {}
        for store, field in ((self.teams, "name"), (self.players, "id")):
            for page, r in list(store.items()):
                # A heading is not unique: 'Astralis (Finnish team)' is headed 'Astralis' too.
                canon = title(page) if DISAMBIG.match(page) else title(r.get(field) or page)
                self.alias[title(page)] = canon
                if canon != page:
                    keep = store.get(canon)
                    if keep is None or r.get("captured", "") > keep.get("captured", ""):
                        store[canon] = r
                    del store[page]

        self.info: dict[str, dict] = defaultdict(dict)          # player -> nick, country, name
        self.spells: dict[str, list] = defaultdict(list)        # player -> (team, join, bench, leave)
        self.listed: dict[str, set] = defaultdict(set)          # team -> players its page lists
        self.evidence: dict[str, list] = defaultdict(list)      # player -> (day, team)
        self.results: dict[str, dict] = defaultdict(dict)       # team -> tournament -> (day, place, tier, prize)
        self.played: dict[str, dict] = defaultdict(dict)        # player -> tournament -> (day, team)
        self.staff: dict[str, list] = defaultdict(list)         # team -> staff spells
        self.names: dict[str, list] = defaultdict(list)         # team -> (day, name used then)
        self._index()
        self._merge_hltv()

    def _merge_hltv(self) -> None:
        """HLTV's players (hltv_players.py, hltv_matches.py): Liquipedia's archive knows a fifth of them.

        An HLTV player is the same person as a Liquipedia one with his nick (ignoring case and
        punctuation) when they share a birth date, a real name, or a team at the same time; or,
        for one whose HLTV page gives no team, when the nick is the only one of his country there.
          * a Liquipedia page gains what HLTV adds (team history if it has none, name, birth);
          * a player Liquipedia only saw on rosters ("id:<nick>", no page, so never a debut)
            becomes a real player, "hltv:<id>", keeping all of Liquipedia's evidence;
          * any other HLTV player with a team history becomes a real player "hltv:<id>".
        HLTV's team names are matched to Liquipedia's ignoring case, punctuation and a leading
        "Team" (loosely, also "Gaming", "eSports"... for "same team"). The nick and country alone
        match when only one Liquipedia player has both and his years are within two of HLTV's.
        What was matched and how goes to out/hltv_merge.tsv, with the near misses."""
        folder = archive.CACHE / "hltv" / "players"
        if not folder.exists():
            return
        def key(name: str) -> str:
            name = re.sub(r"\s*\(.*?\)", "", name.lower())
            return re.sub(r"[^a-z0-9]", "", re.sub(r"^team\s+", "", name))
        def nkey(nick: str) -> str:
            return re.sub(r"[^a-z0-9]", "", nick.lower()) or nick.lower()
        team_of = {}
        for t in list(self.teams) + list(self.results):
            team_of.setdefault(key(display(t)), t)
        by_nick: dict[str, list[str]] = defaultdict(list)  # Liquipedia: pages and roster-only players
        for page, rec in self.players.items():
            by_nick[nkey(rec.get("id") or page)].append(page)
        for k in set(self.evidence) | set(self.spells):
            if k.startswith("id:"):
                by_nick[nkey(self.info.get(k, {}).get("nick") or k[3:])].append(k)

        def country(k: str) -> str | None:
            return self.info.get(k, {}).get("country") or self.players.get(k, {}).get("nationality")

        tkeys: dict[str, str] = {}
        def tkey(name: str) -> str:
            """A team name compared loosely: "Fractals (filipino team)" = "FRactals", "Wild Gaming" = "Wild"."""
            if name not in tkeys:
                n = re.sub(r"\s*\(.*?\)", "", name.lower())
                n = re.sub(r"\b(team|gaming|e-?sports?|clan|club|gg|multigaming|female)\b", " ", n)
                tkeys[name] = re.sub(r"[^a-z0-9]", "", n) or key(name)
            return tkeys[name]

        def years(k: str) -> set[int]:
            ys = {dt.date.fromordinal(d).year for d, _ in self.evidence.get(k, []) if d}
            ys |= {dt.date.fromordinal(j).year for _, j, _, _ in self.spells.get(k, []) if j}
            return ys

        def same_time(k: str, spells: list[dict]) -> bool:
            """A team both sources put him on, at the same time (give or take a season)."""
            for s in spells:
                t, lo = tkey(s["team"]), day(s["join"])
                if not t or lo is None:
                    continue
                hi = (day(s["leave"]) if s.get("leave") else lo + 3 * 365) + 120
                lo -= 120
                if any(lo <= d <= hi and tkey(display(tt)) == t for d, tt in self.evidence.get(k, [])):
                    return True
                if any((j or lo) <= hi and (l or hi) >= lo and tkey(display(tt)) == t for tt, j, _, l in self.spells.get(k, [])):
                    return True
            return False

        def promote(old: str, new: str) -> None:
            """A roster-only player becomes a real one: every trace of him moves to his new key."""
            for store in (self.evidence, self.spells, self.played, self.info):
                if old in store:
                    store[new] = store.pop(old)
            for members in self.listed.values():
                if old in members:
                    members.discard(old)
                    members.add(new)

        report, taken = [], set()
        added = enriched = promoted = 0
        for path in sorted(folder.glob("*.json")):
            try:
                h = json.loads(path.read_text(encoding="utf-8"))
            except Exception:
                continue
            # HLTV's team history, or the teams of his results on the same page (hltv_matches.py).
            nick, spells = h.get("nick"), h.get("teams") or h.get("match_teams") or []
            if not nick:
                continue
            born, name, nat = h.get("born"), h.get("name"), h.get("country")
            match, how = None, None
            cands = [k for k in by_nick.get(nkey(nick), []) if k not in taken]
            for k in cands:
                rec = self.players.get(k, {})
                known = rec.get("name") or self.info.get(k, {}).get("name")
                if born and rec.get("born") == born:
                    match, how = k, "birth date"
                elif name and known and _same_person(name, known):
                    match, how = k, "real name"
                elif spells and same_time(k, spells):
                    match, how = k, "same team, same time"
                if match:
                    break
            if not match and nat:
                local = [k for k in cands if country(k) == nat and (self.evidence.get(k) or self.spells.get(k))]
                if spells and len(local) == 1:
                    # The only player of that nick and country, active in the same years.
                    mine = {int(x["join"][:4]) for x in spells if x.get("join")} |                            {int(x["leave"][:4]) for x in spells if x.get("leave")}
                    if any(abs(y - z) <= 2 for y in mine for z in years(local[0])):
                        match, how = local[0], "same nick, country and years"
                elif len(local) == 1:
                    match, how = local[0], "only one of his country"
            if not match and not spells:
                continue  # no team, no era: not placed in history (see hltv_matches.py)
            player = match
            if match is None or match.startswith("id:"):
                player = f"hltv:{h['id']}"
                self.players[player] = {"page": player, "id": nick, "name": name, "nationality": nat,
                                        "born": born or (f"{h['born_year']}-07-01" if h.get("born_year") else None),
                                        "source": "hltv", "results": [], "history": []}
                if match:
                    promote(match, player)
                    promoted += 1
                else:
                    added += 1
                self.info[player].update({k: v for k, v in (("nick", nick), ("country", nat), ("name", clean_name(name))) if v})
            else:
                rec = self.players[match]
                if not rec.get("born") and born:
                    rec["born"] = born
                if not rec.get("name") and name:
                    rec["name"] = name
                enriched += 1
            taken.add(match or player)
            if not self.spells.get(player):  # Liquipedia's own history stays when it has one
                for s in spells:
                    team = team_of.get(key(s["team"]), s["team"])
                    self.spells[player].append((team, day(s["join"]), None, day(s["leave"]) if s.get("leave") else None))
            near = "" if match else ",".join(k for k in by_nick.get(nkey(nick), []) if country(k) == nat)
            report.append((h["id"], nick, nat or "", how or ("new, same nick and country" if near else "new"), match or "", near))
        out = Path(__file__).parent / "out"
        out.mkdir(exist_ok=True)
        with open(out / "hltv_merge.tsv", "w", encoding="utf-8") as fh:
            fh.write("hltv_id\tnick\tcountry\thow\tliquipedia\tsame nick and country\n")
            for row in report:
                fh.write("\t".join(str(c) for c in row) + "\n")
        print(f"  HLTV: {added} players added, {promoted} roster-only players made real, "
              f"{enriched} Liquipedia players matched", flush=True)

    def _is_team(self, key: str) -> bool:
        """A roster entry that is really a team page (an icon link), not a player."""
        return key in self.teams or key in self.results or key in self.alias.values() and key in self.teams

    def female(self, team: str) -> bool:
        """A team that plays mostly in female-only events."""
        events = self.results.get(team, {})
        if not events:
            return False
        women = sum(1 for t in events if "female" in (self.tournaments.get(t, {}).get("restrictions") or "").lower())
        return women * 2 > len(events)

    def team_key(self, name: str | None) -> str | None:
        if not name or name in NOT_A_TEAM:
            return None
        key = title(name.replace("\\", ""))  # "We\'re..." on some pages
        return self.alias.get(key, key)

    def player_key(self, page: str | None, nick: str | None) -> str | None:
        if page:
            page = title(page)
            return self.alias.get(page, page)
        return f"id:{nick.lower()}" if nick else None

    def _note(self, key: str, nick: str | None, country: str | None = None, name: str | None = None) -> None:
        i = self.info[key]
        if nick:
            i.setdefault("nick", nick)
        if country and country != "Non-representing":
            i.setdefault("country", country)
        if name:
            i.setdefault("name", clean_name(name))

    def _index(self) -> None:
        # The Main Circuit is 1.x/1.6 -> CS:GO -> CS2: the parallel CS:Source scene does not count.
        # National teams are not clubs: nation cups give no club evidence.
        # Staff cups and showmatches (organisers, journalists, VIPs) give no club evidence either.
        self.off_circuit = {k for k, t in self.tournaments.items()
                            if "source" in (t.get("game") or "").lower() or "national" in (t.get("restrictions") or "").lower()
                            or "showmatch" in (t.get("tier") or "").lower()
                            or re.search(r"staff cup|\bvips?\b|all-?stars?|celebrit|charity", k, re.I)}
        for tkey, t in self.tournaments.items():
            if tkey in self.off_circuit:
                continue
            when = day(t.get("end")) or day(t.get("start"))
            if when is None:
                continue
            for p in t["placements"]:
                team = self.team_key(p.get("team"))
                if team:
                    self.names[team].append((when, display(title(p["team"].replace("\\", "")))))
                    self.results[team].setdefault(tkey, (when, place_of(p.get("place")), t.get("tier"), p.get("prize")))
            for card in t["rosters"]:
                team = self.team_key(card.get("team"))
                for p in card["players"]:
                    key = self.player_key(p.get("page"), p.get("id"))
                    if not key or not team or not p.get("id") or self._is_team(key):
                        continue
                    self._note(key, p.get("id"), p.get("country"))
                    self.evidence[key].append((day(t.get("start")) or when, team))
                    self.played[key].setdefault(tkey, (when, team))
        for team, r in self.teams.items():
            for m in r["members"]:
                # Staff can sit in the same tables (Organization section): players have no position,
                # or one that is still a playing role.
                pos = m.get("position") or ""
                if pos and not re.search(r"substitute|stand-in|loan|player|captain|leader|awp|rifler", pos, re.I):
                    self.staff[team].append(m)
                    continue
                key = self.player_key(m.get("page"), m.get("id"))
                if not key:
                    continue
                self._note(key, m.get("id"), m.get("country"), m.get("name"))
                self.listed[team].add(key)
                join, leave = day(m.get("join")), day(m.get("leave"))
                if leave is None and join is not None and (m.get("status") or "").lower() == "former":
                    leave = join + 180  # a former member whose leaving went unrecorded: not for ever
                self.spells[key].append((team, join, day(m.get("inactive")), leave))
            for s in r["staff"]:
                self.staff[team].append(s)
            for res in r.get("results", []):
                when = day(res.get("date"))
                if when and res.get("tournament") and res["tournament"] not in self.off_circuit:
                    self.results[team].setdefault(res["tournament"], (when, place_of(res.get("place")), res.get("tier"), res.get("prize")))
        for key, r in self.players.items():
            self._note(key, r.get("id"), r.get("nationality"), r.get("romanized") or r.get("name"))
            for h in r.get("history", []):  # the infobox team history: dated spells
                team = self.team_key(h.get("team"))
                if team:
                    self.spells[key].append((team, day(h.get("join")), None, day(h.get("leave"))))
            for res in r["results"]:
                team, when = self.team_key(res.get("team")), day(res.get("date"))
                if team and when and res.get("tournament") and res["tournament"] not in self.off_circuit:
                    self.evidence[key].append((when, team))
                    self.played[key].setdefault(res["tournament"], (when, team))
                    self.results[team].setdefault(res["tournament"], (when, place_of(res.get("place")), res.get("tier"), res.get("prize")))

    # -- the world at a date

    def name_at(self, team: str, at: int) -> str:
        """The name a team went by at day `at`: tournament pages keep the name of their day
        ("Team EnVyUs" in 2016, "Team Envy" since 2018), the team page only today's."""
        # The name of its last few events (a rename shows at once; one odd label does not win).
        used = sorted((d, n) for d, n in self.names.get(team, []) if d <= at)[-5:]
        if not used:
            return display(team)
        name = Counter(n for _, n in used).most_common(1)[0][0]
        # Only the capitals differ ("Mibr", "MIBR"): the team page spells it best.
        return display(team) if name.lower() == display(team).lower() else name

    def team_at(self, player: str, at: int) -> tuple[str, bool] | None:
        """(team, benched) for a player at day `at`, or None (see also from_page)."""
        best = None
        for team, join, bench, leave in self.spells.get(player, []):
            if join is not None and join <= at and (leave is None or leave > at):
                if best is None or join > best[1]:
                    best = (team, join, bench is not None and bench <= at, leave)
        recent = [(d, t) for d, t in self.evidence.get(player, []) if at - 180 <= d <= at]
        latest = max(recent) if recent else None
        if best is not None:
            # A stale open spell loses to newer evidence for another team; a spell with its
            # leaving date recorded does not (a mix or a stand-in appearance is not a transfer).
            if best[3] is None and latest and latest[1] != best[0] and latest[0] > best[1]:
                return self._unless_contradicted(player, latest[1], at)
            return best[0], best[2]
        if latest:
            return self._unless_contradicted(player, latest[1], at)
        if AHEAD > 180:
            # A thin world: the first line-up he is known in, within the year after D.
            ahead = [(d, t) for d, t in self.evidence.get(player, []) if at < d <= at + AHEAD]
            if ahead:
                return self.canonical(min(ahead, key=lambda x: (x[0], -len(self.results.get(x[1], {}))))[1]), False
        return None

    _canon: dict | None = None

    def canonical(self, team: str) -> str:
        """One key for one team spelled several ways in tournament rosters ("Xd" and "XD",
        "EYEBALLERS" and "Eyeballers (Counter-Strike team)"): the one with a team page, else most results."""
        if self._canon is None:
            groups: dict[str, list[str]] = defaultdict(list)
            for t in set(self.results) | {t for ev in self.evidence.values() for _, t in ev}:
                groups[re.sub(r"[^a-z0-9]", "", re.sub(r"\s*\(.*?\)", "", t.lower()))].append(t)
            self._canon = {}
            for keys in groups.values():
                best = max(keys, key=lambda k: (k in self.teams, len(self.results.get(k, {})), k))
                for k in keys:
                    self._canon[k] = best
        return self._canon.get(team, team)

    def _unless_contradicted(self, player: str, team: str, at: int) -> tuple[str, bool] | None:
        # The team's own page has the final word on who it had and when.
        if player in self.listed.get(team, ()):
            for t, join, _, leave in self.spells[player]:
                if t == team and join is not None and join <= at and (leave is None or leave > at):
                    return team, False
            return None
        return team, False

    def team_score(self, team: str, at: int) -> float:
        return sum(tier_weight(tier) * place_weight(place) * fade(when, at)
                   for when, place, tier, _ in self.results.get(team, {}).values())

    def player_score(self, player: str, at: int) -> float:
        total = 0.0
        for tour, (when, team) in self.played.get(player, {}).items():
            res = self.results.get(team, {}).get(tour)
            tier = res[2] if res else (self.tournaments.get(tour) or {}).get("tier")
            total += tier_weight(tier) * place_weight(res[1] if res else None) * fade(when, at)
        return total

    def earnings(self, team: str, at: int) -> int:
        return sum(prize or 0 for when, _, _, prize in self.results.get(team, {}).values() if when <= at)

    def last_seen(self, player: str) -> int | None:
        days = [d for d, _ in self.evidence.get(player, [])]
        days += [x for _, j, b, l in self.spells.get(player, []) for x in (j, b, l) if x]
        return max(days) if days else None


# ---------------------------------------------------------------- the reference database

class Reference:
    def __init__(self, folder: Path) -> None:
        self.folder = folder
        self.player_header, self.players = read_table(folder / "Players.csv")
        self.team_header, self.teams = read_table(folder / "Teams.csv")
        self.staff_header, self.staff = read_table(folder / "Staff.csv")
        self.by_page, nicks = {}, defaultdict(list)
        for r in self.players:
            if r["Liquipedia"]:
                self.by_page[archive.title_of(r["Liquipedia"])] = r
            nicks[r["Nick"].lower()].append(r)
        self.by_nick = {k: v[0] for k, v in nicks.items() if len(v) == 1}
        self.team_nick = {}
        for t in self.teams:
            for name in (t["Name"], t["Nick"], "Team " + t["Nick"]):
                self.team_nick.setdefault(name.lower(), t["Nick"])
        on_team = [r for r in self.players if r["Team"] and not r["Retired"] and r["Skill"].isdigit()]
        self.skills = [int(r["Skill"]) for r in on_team]
        live = [t for t in self.teams if not t["Disbanded"] and (t["Rating"] or "0") != "0"]
        self.ratings = [int(t["Rating"]) for t in live]
        self.ers = [int(t["ERS"]) for t in live if t["ERS"].isdigit()]
        # Donors: reference players by (skill, primary role), for profiles of unknown players.
        self.donors: dict[tuple, list] = defaultdict(list)
        for r in on_team:
            self.donors[(int(r["Skill"]), r["Role1"] or "Rifler")].append(r)
        self.coaches = [s for s in self.staff if s["Role"] == "Coach"]

    def find(self, page: str | None, nick: str, arc: "Archive | None" = None, at: dt.date | None = None) -> dict | None:
        """The reference's profile of a player: by his wiki page, else by a nick nobody else uses,
        unless that reference player is plainly someone else (another wiki page, another birth
        year, or a child at the date)."""
        hit = (self.by_page.get(page) if page else None) or self.by_nick.get(nick.lower())
        if hit is None or arc is None:
            return hit
        if page and self.by_page.get(page) is hit:
            return hit if not at or _age(hit["Birthdate"], at, 99) >= 14 else None
        if hit["Liquipedia"] and page and arc.player_key(archive.title_of(hit["Liquipedia"]), None) != page:
            return None
        born = (arc.players.get(page or "", {}) or {}).get("born")
        try:
            year = int(hit["Birthdate"].split(".")[2])
        except (IndexError, ValueError):
            return hit
        if born and abs(int(born[:4]) - year) > 1:
            return None
        if at and _age(hit["Birthdate"], at, 99) < 15:
            return None
        return hit

    def donor(self, skill: int, role: str, seed: str) -> dict:
        for spread in range(0, 20):
            pool = [d for s in (skill - spread, skill + spread) for d in self.donors.get((s, role), [])]
            if pool:
                return pool[stable(seed) % len(pool)]
        return self.players[stable(seed) % len(self.players)]


# ---------------------------------------------------------------- building

def build(at_text: str, ref: Reference, arc: Archive) -> dict:
    """The world at a date; when the archive knows too few teams then, it is the scene as first
    seen in the year after (AHEAD)."""
    global AHEAD
    world = _build(at_text, ref, arc)
    if len(world["teams"]) >= THIN_WORLD:
        return world
    AHEAD = 365
    try:
        wider = _build(at_text, ref, arc)
    finally:
        AHEAD = 180
    return wider if len(wider["teams"]) > len(world["teams"]) else world


def _build(at_text: str, ref: Reference, arc: Archive) -> dict:
    at = day(at_text)
    at_date = dt.date.fromordinal(at)

    # Rosters at D.
    roster: dict[str, list] = defaultdict(list)
    for player in set(arc.spells) | set(arc.evidence):
        died = day((arc.players.get(player) or {}).get("died"))
        if died is not None and died <= at:
            continue
        hit = arc.team_at(player, at)
        if hit:
            roster[hit[0]].append((player, hit[1]))
    # A team's own page decides its roster: tournament appearances (redirected names, stand-ins)
    # only fill a team whose page gives fewer than five players on that date, and only up to
    # five, most frequent first (a stand-in plays once; a team with no roster on its page would
    # otherwise collect every line-up of its last six months).
    benchers: dict[str, list] = {}  # seen with the team, left out of its five
    for team, members in roster.items():
        listed = [m for m in members if m[0] in arc.listed.get(team, ())]
        if len(listed) >= 5:
            members[:] = listed
            continue
        def played_for(player: str) -> tuple[int, int]:
            if AHEAD > 180:  # a thin world: the first line-up after D, its regulars first
                dates = [d for d, t in arc.evidence.get(player, []) if arc.canonical(t) == team and at < d <= at + AHEAD]
                return -min(dates, default=at + AHEAD), len(dates)
            dates = [d for d, t in arc.evidence.get(player, []) if t == team and at - 180 <= d <= at]
            return len(dates), max(dates, default=0)
        others = sorted((m for m in members if m not in listed), key=lambda m: played_for(m[0]), reverse=True)
        members[:] = listed + others[:5 - len(listed)]
        benchers[team] = others[5 - len(listed):]
    # The same player can hide under two keys (a redirect we never fetched: "NBK" / "NBK-"):
    # teammates whose nicks match ignoring case and punctuation are one player.
    def norm(text: str) -> str:
        return re.sub(r"[^a-z0-9]", "", text.lower())
    # Alternate IDs on player pages ("pashaBiceps" was also "pasha") name the same player.
    alt: dict[str, str] = {}
    for key, rec in arc.players.items():
        for other in re.split(r"[,/;]", rec.get("alternate_ids") or ""):
            if norm(other):
                alt.setdefault(norm(other), norm(rec.get("id") or key))
    for team, members in roster.items():
        seen_nick: dict[str, tuple] = {}
        for player, benched in list(members):
            nick = norm(arc.info.get(player, {}).get("nick") or player.removeprefix("id:"))
            nick = alt.get(nick, nick)
            other = seen_nick.get(nick)
            if other is None:
                seen_nick[nick] = (player, benched)
                continue
            # keep the one with a player page (more data)
            drop = player if (other[0] in arc.players or player not in arc.players) else other[0]
            members[:] = [m for m in members if m[0] != drop]
            if drop == other[0]:
                seen_nick[nick] = (player, benched)
    # Redirected names ("Lucas" for "LUCAS1"): two members with similar nicks who never appear on
    # the same tournament roster are one player seen under two names (real teammates always do).
    def similar(a: str, b: str) -> bool:
        return bool(a and b) and (a.startswith(b) or b.startswith(a)) and abs(len(a) - len(b)) <= 3
    for team, members in roster.items():
        for p1, _ in list(members):
            for p2, _ in list(members):
                if p1 >= p2 or p1 not in [m[0] for m in members] or p2 not in [m[0] for m in members]:
                    continue
                n1 = norm(arc.info.get(p1, {}).get("nick") or p1.removeprefix("id:"))
                n2 = norm(arc.info.get(p2, {}).get("nick") or p2.removeprefix("id:"))
                if similar(n1, n2) and not (set(arc.played.get(p1, {})) & set(arc.played.get(p2, {}))):
                    keep_first = p1 in arc.players or (p2 not in arc.players and len(arc.spells.get(p1, [])) >= len(arc.spells.get(p2, [])))
                    drop = p2 if keep_first else p1
                    members[:] = [m for m in members if m[0] != drop]
    # A thin world gathers line-ups from a whole year: the same player can be seen under two
    # spellings in two teams ("CrashJack" of Spirit of Amiga and of "SoA"). He stays in the team
    # he was first seen with.
    if AHEAD > 180:
        first_seen = {}
        for team, members in roster.items():
            for player, _ in members:
                nick = norm(arc.info.get(player, {}).get("nick") or player.removeprefix("id:"))
                days = [d for d, t in arc.evidence.get(player, []) if arc.canonical(t) == team and d > at]
                when = min(days, default=at + AHEAD)
                key = (when, -arc.team_score(team, at + AHEAD))  # a tie: the team with the results
                if nick not in first_seen or key < first_seen[nick][0]:
                    first_seen[nick] = (key, team)
        def nick_of_player(player: str) -> str:
            return norm(arc.info.get(player, {}).get("nick") or player.removeprefix("id:"))
        for team, members in roster.items():
            members[:] = [m for m in members if first_seen.get(nick_of_player(m[0]), (0, team))[1] == team]
            # Two spellings of one player in the five: the next one seen with the team plays.
            have = {nick_of_player(m[0]) for m in members}
            for m in benchers.get(team, []):
                if len(members) >= 5:
                    break
                n = nick_of_player(m[0])
                if n not in have and first_seen.get(n, (0, team))[1] == team:
                    members.append(m)
                    have.add(n)
    # National teams are not clubs (a player history can still list one).
    countries = {r["Country"] for r in ref.players if r["Country"]} | {"Crotia"}  # sic, on the wiki
    # Nor are staff and VIP line-ups ("Fnatic Staff", "C9 VIPs").
    teams = {t: ps for t, ps in roster.items() if len(ps) >= 4 and re.sub(r"^Team ", "", display(t)) not in countries
             and not re.search(r"\b(staff|vips?)$", display(t), re.I)}

    # A team one player short signs a real player without a team at D rather than an invented
    # one: someone who played for it in the past year first, else an active player of its
    # country (the best first). Stronger teams sign first.
    taken = {p for ps in teams.values() for p, _ in ps}
    def active(player: str) -> bool:
        if player in taken or player.startswith("id:") or player not in arc.players:
            return False
        died = day(arc.players[player].get("died"))
        return (died is None or died > at) and any(at - 365 <= d <= at for d, _ in arc.evidence.get(player, []))
    pool = [p for p in set(arc.spells) | set(arc.evidence) if active(p)]
    pool_score = {p: arc.player_score(p, at) for p in pool}
    for team in sorted((t for t, ps in teams.items() if len(ps) < 5), key=lambda t: -arc.team_score(t, at)):
        home = Counter(arc.info.get(p, {}).get("country") for p, _ in teams[team]).most_common(1)[0][0]
        while len(teams[team]) < 5:
            def fit(p: str) -> tuple:
                former = sum(1 for d, t in arc.evidence.get(p, []) if t == team and at - 365 <= d <= at)
                return former, arc.info.get(p, {}).get("country") == home, pool_score[p]
            free = [p for p in pool if p not in taken]
            best = max(free, key=fit, default=None)
            if best is None or fit(best)[:2] == (0, False):
                break  # no one fits: an invented player, as before
            teams[team].append((best, False))
            taken.add(best)

    # Strength on the game's scale.
    team_raw = {t: arc.team_score(t, at) for t in teams}
    team_rating = quantile_map(team_raw, ref.ratings)
    team_ers = quantile_map(team_raw, ref.ers)
    players = {p: t for t, ps in teams.items() for p, _ in ps}
    tmax = max(team_raw.values(), default=0) or 1
    pmax = max((arc.player_score(p, at) for p in players), default=0) or 1
    player_raw = {p: 0.6 * arc.player_score(p, at) / pmax + 0.4 * team_raw[t] / tmax for p, t in players.items()}
    skill = quantile_map(player_raw, ref.skills)

    # Team nicks (the reference's short names where the team is known).
    name_of = {t: arc.name_at(t, at) for t in teams}
    nick_of, used = {}, set()
    names = {name_of[t].lower() for t in teams}
    for t in sorted(teams, key=lambda t: -team_raw[t]):
        # The reference's nick is today's: a team under another name then gets one from that name.
        n = base = (name_of[t] == display(t) and ref.team_nick.get(t.lower())) or short_team(name_of[t])
        if n.lower() in names and n.lower() != name_of[t].lower():
            # Another team's full name ("Counter Logic Gaming" for CLG Red): abbreviate instead.
            words = name_of[t].split()
            n = base = ("".join(w[0] for w in words[:-1]).upper() + " " + words[-1]) if len(words) > 1 else n
        k = 1
        while n in used:  # the game names image files after nicks: no symbols
            k += 1
            n = f"{base} {k}"
        used.add(n)
        nick_of[t] = n

    player_rows, player_nicks, order, player_pages = [], set(), {}, {}
    for team in sorted(teams, key=lambda t: -team_raw[t]):
        members = sorted(teams[team], key=lambda pb: (pb[1], -skill.get(pb[0], 0)))
        rows = [_player_row(p, team, skill[p], ref, arc, at_date, nick_of[team], player_nicks) for p, _ in members]
        player_pages.update({r["Nick"]: p for r, (p, _) in zip(rows, members) if not p.startswith("id:")})
        _fill_roles(rows)
        for i in range(len(rows), 5):  # a team needs five players
            rows.append(_generated_player(team, i, team_rating[team], ref, nick_of[team], player_nicks, at_date))
        player_rows += rows
        order[nick_of[team]] = [r["Nick"] for r in rows]
    own_photos = sorted(r["Nick"] for r in player_rows if r.pop("_own_photo", False))

    team_rows = []
    for team in sorted(teams, key=lambda t: -team_raw[t]):
        countries = Counter(r["Country"] for r in player_rows if r["Team"] == nick_of[team] and r["Country"])
        igl = next((r["Nick"] for r in player_rows if r["Team"] == nick_of[team] and "In-game leader" in (r["Role1"], r["Role2"], r["Role3"])), "")
        rec = arc.teams.get(team, {})
        team_rows.append({
            "Nick": nick_of[team], "Name": name_of[team], "Country": countries.most_common(1)[0][0] if countries else "",
            "Earnings": arc.earnings(team, at), "Rating": team_rating[team], "ERS": team_ers[team],
            "Description": "", "Academy": "", "BgColor": "#%06x" % (stable(team) & 0xFFFFFF), "StartIGL": igl,
            "Female": "1" if "female" in team.lower() or "female" in (rec.get("name") or "").lower() or arc.female(team) else "",
        })
    names = {t["Name"]: t["Nick"] for t in team_rows}
    for t in team_rows:  # academies: "X Academy" next to X
        base = re.sub(r" Academy$", "", t["Name"])
        if base != t["Name"] and base in names:
            next(r for r in team_rows if r["Nick"] == names[base])["Academy"] = t["Nick"]

    staff_rows = _coaches(teams, nick_of, arc, ref, at)
    return {"players": player_rows, "teams": team_rows, "staff": staff_rows, "order": order,
            "pages": {nick_of[t]: t for t in teams}, "player_pages": player_pages, "own_photos": own_photos,
            "raw": player_raw, "skill": skill, "team_raw": team_raw, "team_of": players}


def _player_row(player: str, team: str, skill: int, ref: Reference, arc: Archive, at_date: dt.date,
                team_nick: str, used: set) -> dict:
    info, page_rec = arc.info.get(player, {}), arc.players.get(player, {})
    nick = (info.get("nick") or player.removeprefix("id:")).replace(";", ",")
    page = None if player.startswith("id:") else player
    known = ref.find(page, nick, arc, at_date)
    roles = roles_from(page_rec.get("role")) or ([known["Role1"], known["Role2"], known["Role3"]] if known else [])
    roles = [r for r in roles if r][:3]
    if known:
        row = dict(known)
        shift = skill - int(known["Skill"] or skill)
    else:
        row = dict(ref.donor(skill, roles[0] if roles else "Rifler", player))
        shift = skill - int(row["Skill"] or skill)
        name = clean_name(page_rec.get("romanized") or page_rec.get("name") or info.get("name"))
        first, _, last = name.partition(" ")
        row.update({"Name": first, "Surname": last, "Bio": "", "HLTV": "", "Faceit": "", "PhotoUrl": "",
                    "Liquipedia": f"https://liquipedia.net/counterstrike/{page.replace(' ', '_')}" if page else "",
                    "Birthdate": "", "Country": ""})
    for a in ABILITY:
        if str(row.get(a, "")).isdigit():
            row[a] = max(1, min(20, int(row[a]) + shift))
    # The wiki's birth date first: the reference has day and month swapped now and then; its
    # bio sentence ("born June 2, 1994") is right more often than its date field.
    born = page_rec.get("born") or born_in(row.get("Bio"))
    if born:
        b = dt.date.fromordinal(day(born))
        row["Birthdate"] = b.strftime("%d.%m.%Y")
    # No date, or one that makes him a child at D (an old roster linked to a namesake's page):
    # about 19 at his first known event.
    if not row.get("Birthdate") or _age(row["Birthdate"], at_date, 0) < 14:
        first = min((d for d, _ in arc.evidence.get(player, [])), default=at_date.toordinal())
        row["Birthdate"] = dt.date(min(dt.date.fromordinal(first).year, at_date.year) - 19, 7, 1).strftime("%d.%m.%Y")
    age = _age(row["Birthdate"], at_date)
    row["Skill"] = skill
    row["Potential"] = min(20, skill + max(0, 23 - age) // 2) if age < 23 else skill
    row["Country"] = info.get("country") or row.get("Country") or ""
    nick = unique(nick, used)
    row.update({"Nick": nick, "Team": team_nick, "Retired": "", "Earnings": 0, "Id": nick,
                "Role1": roles[0] if roles else row.get("Role1", "Rifler"),
                "Role2": roles[1] if len(roles) > 1 else "", "Role3": roles[2] if len(roles) > 2 else "",
                "CreatedBy": "StoryMode", "CreatedAt": ""})
    # The game's own player of this nick is this very person: a photo the player keeps under the
    # nick shows him (not a namesake of another decade, like draken of 2005 and of today).
    row["_own_photo"] = bool(known) and (known.get("Nick") or "").lower() == nick.lower()
    return row


def unique(nick: str, used: set) -> str:
    """Nicks name the game's image files, so duplicates get a number, never a symbol."""
    out, k = nick, 1
    while out.lower() in used:
        k += 1
        out = f"{nick}{k}"
    used.add(out.lower())
    return out


MONTHS = {m: i for i, m in enumerate(("january february march april may june july august september "
                                      "october november december").split(), 1)}


def born_in(bio: str | None) -> str | None:
    """'... (born June 2, 1994) ...' -> '1994-06-02'."""
    m = re.search(r"born (\w+) (\d{1,2}), (\d{4})", bio or "")
    if m and m.group(1).lower() in MONTHS:
        return f"{m.group(3)}-{MONTHS[m.group(1).lower()]:02d}-{int(m.group(2)):02d}"
    return None


def _age(birth: str, at: dt.date, default: int | None = None) -> int:
    try:
        d, m, y = (int(x) for x in birth.split("."))
    except ValueError:
        if default is None:
            raise
        return default
    return at.year - y - ((at.month, at.day) < (m, d))


def _fill_roles(rows: list[dict]) -> None:
    """Every team gets one AWPer and one in-game leader (historical roles are often unknown)."""
    def has(role):
        return any(role in (r["Role1"], r["Role2"]) for r in rows)
    if rows and not has("AWPer"):
        best = max(rows[:5], key=lambda r: int(r.get("AWP") or 0))
        best["Role2"], best["Role1"] = best["Role1"] if best["Role1"] != "AWPer" else "", "AWPer"
    if rows and not has("In-game leader"):
        cands = [r for r in rows[:5] if r["Role1"] != "AWPer"] or rows[:5]
        lead = max(cands, key=lambda r: int(r.get("Leader") or 0) + int(r.get("Tactic") or 0))
        lead["Role2"] = "In-game leader"


def _generated_player(team: str, i: int, rating: int, ref: Reference, team_nick: str, used: set, at: dt.date) -> dict:
    seed = f"{team}#{i}"
    skill = max(1, min(20, rating - 2 + stable(seed) % 3))
    row = dict(ref.donor(skill, "Rifler", seed))
    nick = unique(f"{team_nick[:6]}_{i + 1}", used)
    row.update({"Nick": nick, "Name": "", "Surname": "", "Team": team_nick, "Skill": skill, "Potential": skill,
                "Bio": "", "Id": nick, "HLTV": "", "Liquipedia": "", "Faceit": "", "PhotoUrl": "", "Retired": "",
                "Earnings": 0, "Role1": "Rifler", "Role2": "", "Role3": "",
                "Birthdate": dt.date(at.year - 20 - stable(seed, "age") % 6, 1 + stable(seed, "m") % 12, 1).strftime("%d.%m.%Y"),
                "CreatedBy": "StoryMode-generated", "CreatedAt": ""})
    return row


# Invented clans (ADR 0002): the archive knows about twenty teams in 2000 and 2001, too few for a
# year of events. These worlds are completed with made-up local clans, weaker than every real
# team, whose players are the game's own default players that come with a picture (the game finds
# it by their nick: cache/builtin_faces.json, listed from the game's resources). Their names,
# nationality and picture are the game's; age and level are made to fit the time.
INVENTED_CLANS_UNTIL = 2001
# Enough teams for every lower-tier event to fill (between the 2002 and 2004 real worlds' sizes).
# The clans then leave one by one as the real scene grows (clan_departures).
CLAN_TARGET = 100
CLAN_NAMES = ["Frag Unit", "Dark Legion", "Northern Wolves", "Headshot Heroes", "Cyber Knights", "Team Overdrive",
              "LAN Rats", "Pixel Assassins", "Silent Strike", "Iron Clan", "Night Raiders", "Black Ravens",
              "Lost Bullets", "Rocket Squad", "Phantom Five", "Red Vipers", "Frozen Fury", "Steel Hawks",
              "Clan Chaos", "Rapid Response", "Blue Thunder", "Dead Silence", "Shadow Ops", "Grim Reapers Club",
              "Last Stand", "Neon Ninjas", "Ice Breakers", "Urban Legends", "Fragmasters", "Sudden Impact",
              "Wild Cards", "Alpha Strike", "Total Chaos", "Midnight Express", "Team Bunker", "Crimson Tide",
              "Ghost Recon Clan", "Stormbringers", "The Outlaws", "Lucky Shots", "Death Squad", "Royal Flush",
              "Cold Steel", "Dust Devils", "Mad Hatters", "Short Fuse", "Twin Peaks", "Silver Bullets",
              "Bad Company", "Killer Bees", "Lone Wolves", "Rusty Nails", "Thunderstruck", "Pure Skill",
              "Hidden Agenda", "Full Metal", "Dark Horse", "Night Shift", "Blood Brothers", "Wolfpack",
              "Backstabbers", "No Mercy", "Point Blank", "Insane Clan", "Hellfire", "Clan Vortex",
              "Fast Hands", "Bullet Proof", "The Usual Suspects", "Clan Fusion", "Zero Gravity", "Overkill",
              "Red Alert", "Final Fantasy Clan", "Dirty Dozen", "Iron Fist", "Cyber Pirates", "Clan Revolt",
              "Black Sheep", "Deadly Force", "The Clan", "Night Owls", "Ruthless", "Tactical Nukes",
              "Spray and Pray", "Camping Kings", "Clan Rampage", "Frag Factory", "Clan Sinister",
              "Mean Machine", "Kill Zone", "Shell Shock"]
CLAN_COUNTRIES = {2000: ["Sweden", "Germany", "Denmark", "Finland", "Norway", "France", "Netherlands",
                         "United Kingdom", "United States", "Canada", "Brazil", "Poland", "Belgium",
                         "Spain", "Australia"],
                  2001: ["Sweden", "Germany", "Denmark", "Finland", "Norway", "France", "Netherlands",
                         "United Kingdom", "United States", "Canada", "Brazil", "Poland", "Belgium",
                         "Spain", "Australia"]}


def invented_clans(world: dict, at_text: str, ref: Reference, arc: Archive) -> None:
    at_date = dt.date.fromisoformat(at_text)
    missing = CLAN_TARGET - len(world["teams"])
    if at_date.year > INVENTED_CLANS_UNTIL or missing <= 0:
        return
    faces_file = archive.CACHE / "builtin_faces.json"
    if not faces_file.exists():
        print("no cache/builtin_faces.json: no invented clans")
        return
    faces = set(json.loads(faces_file.read_text(encoding="utf-8")))
    real_nicks = {(i.get("nick") or "").lower() for i in arc.info.values()} | {r["Nick"].lower() for r in world["players"]}
    real_teams = {display(t).lower() for t in arc.teams} | {t["Name"].lower() for t in world["teams"]}
    _, defaults = read_table(GAME / "RealismOverhaul-emdb" / "Players.csv")
    by_country: dict[str, list[dict]] = defaultdict(list)
    for r in defaults:
        if r["Nick"].lower() in faces and r["Nick"].lower() not in real_nicks and r.get("Gender", "MALE") != "FEMALE":
            by_country[r["Country"]].append(r)
    for rows in by_country.values():
        rows.sort(key=lambda r: stable(r["Nick"]))
    anyone = sorted((r for rs in by_country.values() for r in rs), key=lambda r: stable(r["Nick"], "any"))
    countries = CLAN_COUNTRIES[at_date.year]
    names = [n for n in CLAN_NAMES if n.lower() not in real_teams]
    floor = min((int(t["Rating"]) for t in world["teams"]), default=6)
    ers_floor = min((int(t["ERS"]) for t in world["teams"] if str(t["ERS"]).isdigit()), default=400)
    used, taken = {r["Nick"] for r in world["players"]}, set()
    made = 0
    for i in range(min(missing, len(names))):
        country = countries[i % len(countries)]
        # Mostly players of the clan's country; a mixed clan where the game has too few of them.
        pool = [r for r in by_country.get(country, []) if r["Nick"] not in taken][:5]
        pool += [r for r in anyone if r["Nick"] not in taken and r not in pool][:5 - len(pool)]
        if len(pool) < 5:
            break
        name = names[i]
        nick_team = short_team(name)
        rating = max(1, floor - 1 - stable(name) % 3)
        squad = pool[:5]
        rows = []
        for k, d in enumerate(squad):
            taken.add(d["Nick"])
            skill = max(1, min(20, rating - 1 + stable(d["Nick"], "skill") % 3))
            role = "AWPer" if k == 0 else "Rifler"
            row = dict(ref.donor(skill, role, d["Nick"]))
            age = 17 + stable(d["Nick"], "age") % 8
            row.update({"Nick": d["Nick"], "Name": d["Name"], "Surname": d["Surname"], "Country": d["Country"] or country,
                        "Team": nick_team, "Skill": skill, "Potential": min(20, skill + stable(d["Nick"], "pot") % 4),
                        "Bio": "", "Id": d["Nick"], "HLTV": "", "Liquipedia": "", "Faceit": "", "PhotoUrl": "",
                        "Retired": "", "Earnings": 0, "Role1": role, "Role2": "", "Role3": "",
                        "Birthdate": dt.date(at_date.year - age, 1 + stable(d["Nick"], "m") % 12, 1 + stable(d["Nick"], "d") % 28).strftime("%d.%m.%Y"),
                        "CreatedBy": "StoryMode-invented", "CreatedAt": ""})
            used.add(d["Nick"])
            rows.append(row)
        _fill_roles(rows)
        world["players"] += rows
        world["order"][nick_team] = [r["Nick"] for r in rows]
        world["teams"].append({"Nick": nick_team, "Name": name, "Country": country, "Earnings": 0, "Rating": rating,
                               "ERS": max(50, ers_floor - 40 - stable(name) % 200),
                               "Description": "", "Academy": "", "BgColor": "#%06x" % (stable(name) & 0xFFFFFF),
                               "StartIGL": "", "Female": "", "CreatedBy": "StoryMode-invented"})
        world.setdefault("invented_teams", []).append(name)
        made += 1
    real = len(world["teams"]) - made
    leaves = clan_departures(world["invented_teams"], {t["Name"]: int(t["Rating"]) for t in world["teams"]}, real, at_date)
    world["invented_teams"] = [{"name": n, "leaves": leaves[n]} for n in world["invented_teams"]]
    print(f"{made} invented clans with the game's own players ({len(world['teams'])} teams); "
          f"they leave from {min(leaves.values(), default='-')} to {max(leaves.values(), default='-')}")


def real_teams_by_date(at_date: dt.date, real_now: int) -> list[tuple[dt.date, int]]:
    """How many real teams the later start packs have (out/<year>-01-01), the scene's growth."""
    points = [(at_date, real_now)]
    for year in range(at_date.year + 1, at_date.year + 8):
        pack = OUT / f"{year}-01-01"
        if not (pack / "Teams.csv").exists():
            continue
        _, rows = read_table(pack / "Teams.csv")
        invented_file = pack / "invented_teams.json"
        invented = json.loads(invented_file.read_text(encoding="utf-8")) if invented_file.exists() else []
        names = {(n["name"] if isinstance(n, dict) else n).lower() for n in invented}
        points.append((dt.date(year, 1, 1), sum(1 for r in rows if r["Name"].lower() not in names)))
    return points


def clan_departures(names: list[str], rating: dict[str, int], real_now: int, at_date: dt.date) -> dict[str, str]:
    """Each clan's day to break up: when the real scene has grown by one more team than the clans
    gone before it, so the world keeps about CLAN_TARGET teams while the real ones replace them.
    The weakest go first; none before March 2001, all by the end of 2005."""
    points = real_teams_by_date(at_date, real_now)

    def day_reaching(count: int) -> dt.date:
        for (d0, c0), (d1, c1) in zip(points, points[1:]):
            if c1 >= count > c0:
                return d0 + dt.timedelta(days=round((d1 - d0).days * (count - c0) / (c1 - c0)))
            if c0 >= count:
                return d0
        return dt.date(2005, 12, 31)

    order = sorted(names, key=lambda n: (rating.get(n, 0), stable(n, "leave")))
    earliest, latest = max(at_date + dt.timedelta(days=60), dt.date(2001, 3, 1)), dt.date(2005, 12, 31)
    result = {}
    for j, name in enumerate(order):
        # Spread over the days around the target date, so clans leave on different days.
        target = day_reaching(real_now + j + 1) + dt.timedelta(days=stable(name, "day") % 30)
        result[name] = min(latest, max(earliest, target)).isoformat()
    return result


def _coaches(teams: dict, nick_of: dict, arc: Archive, ref: Reference, at: int) -> list[dict]:
    rows = []
    for team in teams:
        for s in arc.staff.get(team, []):
            join, leave = day(s.get("join")), day(s.get("leave"))
            if "coach" not in (s.get("position") or "").lower() or join is None or join > at or (leave and leave <= at):
                continue
            donor = dict(ref.coaches[stable(s["id"]) % len(ref.coaches)]) if ref.coaches else {}
            first, _, last = clean_name(s.get("name")).partition(" ")
            donor.update({"Nick": s["id"], "Name": first, "Surname": last, "Role": "Coach",
                          "Country": s.get("country") or "", "Team": nick_of[team], "Generated": "0",
                          "Liquipedia": "", "HLTV": "", "PhotoUrl": "", "Id": s["id"], "CreatedBy": "StoryMode", "CreatedAt": ""})
            rows.append(donor)
            break  # one head coach per team
    return rows


# ---------------------------------------------------------------- main

def spearman(xs: list[float], ys: list[float]) -> float:
    def ranks(v):
        order = sorted(range(len(v)), key=lambda i: v[i])
        r = [0.0] * len(v)
        i = 0
        while i < len(order):
            j = i
            while j + 1 < len(order) and v[order[j + 1]] == v[order[i]]:
                j += 1
            for k in range(i, j + 1):
                r[order[k]] = (i + j) / 2
            i = j + 1
        return r
    rx, ry = ranks(xs), ranks(ys)
    n = len(xs)
    mx, my = sum(rx) / n, sum(ry) / n
    cov = sum((a - mx) * (b - my) for a, b in zip(rx, ry))
    var = (sum((a - mx) ** 2 for a in rx) * sum((b - my) ** 2 for b in ry)) ** 0.5
    return cov / var if var else 0.0


def _ban_day(text: str | None, end: bool) -> dt.date | None:
    """'2012', '2011-09' or '2011-09-14' as a day; a bare year or month counts from its middle."""
    if not text or text == "permanent":
        return None
    parts = [int(x) for x in text.split("-")]
    if len(parts) == 1:
        return dt.date(parts[0], 7, 1) if end else dt.date(parts[0], 1, 1)
    if len(parts) == 2:
        return dt.date(parts[0], parts[1], 15) if end else dt.date(parts[0], parts[1], 1)
    return dt.date(*parts)


def active_bans(world: dict, at_date: dt.date) -> list[dict]:
    """Bans in force on the world's date (events.py's list), as historical facts for the pack.

    Each is matched to a player of the pack by wiki page, or by nick for players without one.
    A ban with no end ('Indefinite') is taken to last a year. Bans that start later are not
    included: the future is the player's to change (no forced moves)."""
    src = OUT / "events.generated.json"
    if not src.exists():
        print("no events.generated.json (run events.py): no historical bans in the pack")
        return []
    by_page, by_nick = {}, {}
    for r in world["players"]:
        if r.get("Liquipedia"):
            by_page[archive.title_of(r["Liquipedia"]).lower()] = r
        else:
            by_nick.setdefault(r["Nick"].lower(), r)
    found: dict[str, dict] = {}
    for b in json.loads(src.read_text(encoding="utf-8")):
        if b.get("type") != "ban" or not b.get("date"):
            continue
        since = _ban_day(b["date"], False)
        if since is None or since > at_date:
            continue
        until = b.get("until")
        end = None if until == "permanent" else _ban_day(until, True) if until else dt.date(since.year + 1, since.month, 1)
        if end is not None and end <= at_date:
            continue
        row = by_page.get((b.get("page") or "").lower()) if b.get("page") else None
        if row is None:
            # A nick alone is common to many players: only when the team agrees too.
            row = by_nick.get((b.get("player") or "").lower())
            if row is not None and (b.get("team") or "").lower() != (row.get("Team") or "").lower():
                row = None
        if row is None:
            continue
        entry = {"id": row["Id"], "nick": row["Nick"], "since": since.isoformat(),
                 "until": "permanent" if end is None else end.isoformat(),
                 "reason": b.get("reason") or "", "issuer": b.get("issuer") or ""}
        old = found.get(row["Id"])
        if old is None or old["until"] != "permanent" and (entry["until"] == "permanent" or entry["until"] > old["until"]):
            found[row["Id"]] = entry
    return sorted(found.values(), key=lambda e: e["nick"].lower())


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("date", help="world date, YYYY-MM-DD")
    ap.add_argument("--reference", type=Path, default=DEFAULT_REFERENCE)
    ap.add_argument("--out", type=Path)
    ap.add_argument("--calibrate", action="store_true", help="compare skills with the reference database")
    ap.add_argument("--install", action="store_true", help="also install the world as a Story Mode start pack in the game")
    args = ap.parse_args()

    ref, arc = Reference(args.reference), Archive()
    world = build(args.date, ref, arc)
    invented_clans(world, args.date, ref, arc)
    out = args.out or OUT / args.date
    out.mkdir(parents=True, exist_ok=True)
    write_table(out / "Players.csv", ref.player_header, world["players"])
    write_table(out / "Teams.csv", ref.team_header, world["teams"])
    write_table(out / "Staff.csv", ref.staff_header, world["staff"])
    # Which wiki page each team is (logos.py): names alone are ambiguous ('Astralis' of 2004 and 2016).
    (out / "team_pages.tsv").write_text("".join(f"{n}\t{k}\n" for n, k in world["pages"].items()), encoding="utf-8")
    (out / "player_pages.tsv").write_text("".join(f"{n}\t{k}\n" for n, k in world["player_pages"].items()), encoding="utf-8")
    # Players whose photo in the game's CustomAssets is really them (the mod shows the rest the pack's).
    (out / "own_photos.json").write_text(json.dumps(world["own_photos"], ensure_ascii=False), encoding="utf-8")
    (out / "roster_order.json").write_text(json.dumps(world["order"], ensure_ascii=False), encoding="utf-8")
    # The invented clans, which break up once the real scene has grown (StoryClans.cs).
    (out / "invented_teams.json").write_text(json.dumps(world.get("invented_teams", []), ensure_ascii=False), encoding="utf-8")
    # Bans in force on the start date (StoryMode: Discipline applies them when the career starts).
    bans = active_bans(world, dt.date.fromisoformat(args.date))
    (out / "bans.json").write_text(json.dumps(bans, ensure_ascii=False, indent=1), encoding="utf-8")
    for name in ("Tournaments.csv", "Sponsors.csv"):
        (out / name).write_bytes((args.reference / name).read_bytes())

    lines = [f"world on {args.date}: {len(world['teams'])} teams, {len(world['players'])} players, {len(world['staff'])} coaches",
             f"archive: {len(arc.tournaments)} tournaments, {len(arc.teams)} teams, {len(arc.players)} player pages"]
    lines.append(f"bans in force: {len(bans)}" + (f" ({', '.join(b['nick'] for b in bans[:12])}{', ...' if len(bans) > 12 else ''})" if bans else ""))
    lines += [f"  {t['Rating']:>2} {t['ERS']:>5}  {t['Name']}  ({', '.join(world['order'][t['Nick']][:5])})" for t in world["teams"][:25]]
    if args.calibrate:
        pairs = []
        for p, s in world["skill"].items():
            info = arc.info.get(p, {})
            known = ref.find(None if p.startswith("id:") else p, info.get("nick") or "", arc)
            if known and known["Skill"].isdigit():
                pairs.append((s, int(known["Skill"]), info.get("nick")))
        if len(pairs) > 2:
            mae = sum(abs(a - b) for a, b, _ in pairs) / len(pairs)
            lines.append(f"calibration: {len(pairs)} matched players, Spearman {spearman([a for a, _, _ in pairs], [b for _, b, _ in pairs]):.2f}, mean abs error {mae:.2f}")
            worst = sorted(pairs, key=lambda x: -abs(x[0] - x[1]))[:10]
            lines.append("  worst: " + ", ".join(f"{n} {a} vs {b}" for a, b, n in worst))
    report = "\n".join(lines)
    (out / "report.txt").write_text(report, encoding="utf-8")
    print(report)
    if args.install:
        pack = GAME / "plugins" / "RealismOverhaul" / "story" / args.date
        pack.mkdir(parents=True, exist_ok=True)
        for f in out.iterdir():
            if f.suffix in (".csv", ".json"):
                (pack / f.name).write_bytes(f.read_bytes())
        print(f"installed start pack {pack}")


if __name__ == "__main__":
    main()
