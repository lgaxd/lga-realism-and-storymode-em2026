"""In-game leaders lead: the Leader attribute of the real players who called for their teams.

A player the reference database does not know gets the profile of one of the same level
(snapshot.py, donor), and leading has nothing to do with level: pronax, who led fnatic to three
Majors, came with 2 of 20. Here every player the wiki shows as an in-game leader gets at least
the Leader of one, the higher the better he became. Three kinds of evidence, all from archived
pages (ADR 0004):
  * his role today, or the last he had;
  * what the introduction of his page says ("his long tenure as the in-game leader of Fnatic");
  * the wiki's category "In-game leaders" at the start of 2018: many of those who led then are
    coaches today, and their page says only that (gob b, gla1ve, Golden).

Run it after snapshot.py and debuts.py; it can run again, the result is the same.

Run:  .venv/Scripts/python leaders.py fetch [17]    (the 2018 pages of players whose peak was at least
                                                    this; ~4 s each, resumes)
      .venv/Scripts/python leaders.py [--install]   (out/debuts.json and every start pack of out/;
                                                    --install: the game's copies as well)
"""
from __future__ import annotations

import json
import re
import sys
from concurrent.futures import ThreadPoolExecutor
from html import unescape

import archive
import crawl
from snapshot import GAME, OUT, read_table, roles_from, stable, title, write_table

IGL = "In-game leader"
THEN = "20180101"
STORY = GAME / "plugins" / "RealismOverhaul" / "story"
# About him, not about a teammate ("caught the attention of Erik Sith, the in-game leader of...").
INTRO = re.compile(r"\b(?:as|being|became|become|was|is|role of|one of the most \w+)\s+(?:(?:an?|the)\s+)?(?:(?:first|main|former|popular)\s+)?in-?\s?game[\s-]leaders?\b"
                   r"|\bknown for leading\b|\bhaving led\b|\bwas the (?:leader of|strat caller)\b", re.I)
# He is remembered for it, not for six months of it.
DEFINING = re.compile(r"\bknown for leading\b|\bhaving led\b|\bone of the most \w+ in-?\s?game[\s-]leaders\b|\bwas the (?:leader of|strat caller)\b"
                      r"|\b(?:known|famous|tenure)\b[^.,]{0,70}\bin-?\s?game[\s-]leader\b", re.I)
CATEGORIES = re.compile(r'"wgCategories":\[(.*?)\]', re.S)


def _cached(page: str, before: str) -> str | None:
    path = archive._cache_path("pages", f"{crawl.page_url(page)}|{before}")
    return (json.loads(path.read_text(encoding="utf-8")) or {}).get("html") if path.exists() else None


def _category(html: str | None) -> bool:
    found = CATEGORIES.search(html or "")
    return bool(found) and "in-game leaders" in found.group(1).lower()


def _evidence(page: str, role: str | None) -> tuple[str, bool] | None:
    """How the wiki shows him as a leader, and whether he is remembered for it."""
    html = _cached(page, "2026")
    text = [re.sub(r"\s+", " ", unescape(re.sub(r"<[^>]+>", "", p))) for p in re.findall(r"<p[^>]*>(.*?)</p>", html or "", re.S)[:6]]
    defining = any(DEFINING.search(p) for p in text)
    if IGL in roles_from(role):
        return "role", defining
    if any(INTRO.search(p) for p in text):
        return "introduction", defining
    if _category(html) or _category(_cached(page, THEN)):
        return "category", defining
    return None


def wiki() -> dict[str, tuple[str, str | None]]:
    """Each player's page: (its title as captured, his role today)."""
    out = {}
    for line in (archive.CACHE / "parsed" / "player.jsonl").read_text(encoding="utf-8").splitlines():
        r = json.loads(line)
        out[title(r["page"])] = (r["page"], r.get("role"))
    return out


def leaders() -> dict[str, tuple[str, bool]]:
    pages = wiki()
    with ThreadPoolExecutor(8) as pool:
        found = pool.map(lambda kv: (kv[0], _evidence(*kv[1])), pages.items())
        return {page: how for page, how in found if how}


def level(page: str, peak: int, defining: bool) -> int:
    """17 or 18 for one who was among the best of his time, 19 if he is remembered for leading;
    about 11 for a small team's."""
    return max(1, min(20, round(4.6 + 0.6 * peak) + (2 if defining else stable(page, "leader") % 2)))


def raised(row: dict, page: str, peak: int, defining: bool) -> bool:
    """The reference's own number for a leader stays if it is one (10 or more)."""
    now, his = int(row.get("Leader") or 0), level(page, peak, defining)
    if now >= his or (now >= 10 and page in known()):
        return False
    row["Leader"] = str(his)
    return True


_known: set[str] | None = None


def known() -> set[str]:
    global _known
    if _known is None:
        from snapshot import DEFAULT_REFERENCE
        _known = {archive.title_of(r["Liquipedia"]) for r in read_table(DEFAULT_REFERENCE / "Players.csv")[1] if r["Liquipedia"]}
    return _known


def fetch(least: int) -> None:
    data = json.loads((OUT / "debuts.json").read_text(encoding="utf-8"))
    pages = wiki()
    todo = [(p["peak"], pages[p["page"]][0]) for p in data["players"]
            if p["peak"] >= least and p["page"] in pages and p["debut"] < "2018" and not roles_from(pages[p["page"]][1])
            and not archive._cache_path("pages", f"{crawl.page_url(pages[p['page']][0])}|{THEN}").exists()]
    todo.sort(reverse=True)
    print(f"{len(todo)} pages to fetch", flush=True)
    found = 0
    for i, (peak, page) in enumerate(todo, 1):
        try:
            archive.page(crawl.page_url(page), before=THEN)
        except Exception as e:
            print(f"  {page}: {e}", flush=True)
            continue
        if _category(_cached(page, THEN)):
            found += 1
            print(f"  {i}/{len(todo)} {page} ({peak}): led", flush=True)
    print(f"done: {found} more leaders", flush=True)


def main() -> None:
    install = "--install" in sys.argv
    who = leaders()
    path = OUT / "debuts.json"
    data = json.loads(path.read_text(encoding="utf-8"))
    peak, changed = {}, []
    for p in data["players"]:
        peak[p["page"]] = p["peak"]
        if p["page"] not in who:
            continue
        before = p["row"].get("Leader")
        if raised(p["row"], p["page"], p["peak"], who[p["page"]][1]):
            changed.append((p["peak"], p["row"]["Nick"], before, p["row"]["Leader"], who[p["page"]][0] + (", remembered for it" if who[p["page"]][1] else "")))
        p["leader"] = True  # the mod raises him in careers already under way
        if IGL not in (p["row"].get("Role1"), p["row"].get("Role2"), p["row"].get("Role3")):
            free = next((r for r in ("Role2", "Role3") if not p["row"].get(r)), None)
            if free:
                p["row"][free] = IGL
    path.write_text(json.dumps(data, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    print(f"{len(who)} leaders on the wiki; debuts.json: {len(changed)} raised")
    for c in sorted(changed, reverse=True)[:40]:
        print("  peak %s  %s: %s -> %s (%s)" % c)
    if install:
        (STORY / "debuts.json").write_bytes(path.read_bytes())
    for pack in sorted(OUT.glob("20*/Players.csv")):
        page_of = dict(line.split("\t", 1) for line in (pack.parent / "player_pages.tsv").read_text(encoding="utf-8").splitlines())
        # The game's copy is changed where it is: it can be of another run than out/'s.
        for table in [pack] + ([STORY / pack.parent.name / "Players.csv"] if install else []):
            if not table.exists():
                continue
            header, rows = read_table(table)
            n = 0
            for r in rows:
                page = page_of.get(r["Nick"])
                if page in who:
                    n += raised(r, page, max(peak.get(page, 0), int(r["Skill"] or 0)), who[page][1])
            if n:
                write_table(table, header, rows)
            print(f"  {pack.parent.name}{'' if table is pack else ' (game)'}: {n} raised")


if __name__ == "__main__":
    if len(sys.argv) >= 2 and sys.argv[1] == "fetch":
        fetch(int(sys.argv[2]) if len(sys.argv) > 2 else 17)
    else:
        main()
