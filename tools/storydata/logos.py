"""Team logos for Story Mode start packs, from archived Liquipedia pages (ADR 0004).

Logos are the trademarks of their organisations. They are fetched and kept on this machine only
(tools/storydata/logos, gitignored) and put in the game's start packs here; nothing is committed
or published. The publishable build simply never runs this script.

Every team gets a logo:
  1. the logo the team used closest to the Start Date: tournament pages show each team's icon,
     and the pages are dated, so Fnatic in 2016 gets its 2015 logo, not today's;
  2. fetched from the Archive as the full-size original, else the small icon;
  3. otherwise a monogram badge in the team's colour, drawn here.
Each start pack carries its own logos (story/<date>/logos/<team name>.png) and photos
(story/<date>/photos/<player nick>.png, the infobox photo cropped to the game's 400x417 portrait
with soft edges). The mod answers the game's image lookups from the pack of the world being played;
nothing is copied into CustomAssets, and an image you put there yourself is never touched.

A career keeps the teams of the pack build it began from. A team a rebuilt pack no longer has
("Team SoloMid" before the data said its players had left) can be kept in the pack's logos with
`legacy`: listed in logos/<date>/legacy.tsv, installed with the rest.

Run:  .venv/Scripts/python logos.py index                   (scan cached pages; quick, offline)
      .venv/Scripts/python logos.py fetch out/2016-01-01    (logos for a start pack's teams)
      .venv/Scripts/python logos.py install out/2016-01-01  (put them in the game's start pack)
      .venv/Scripts/python logos.py photos out/2016-01-01   (player photos: fetch and put in the pack;
                                                           --quick: no slow lookups; --offline: after hltv_photos.py;
                                                           --shared: only the nicks several real players had)
      .venv/Scripts/python logos.py sharpen out/2016-01-01  (redo stand-ins and small icons, then install)
      .venv/Scripts/python logos.py wikifiles [3/8]         (list the wiki's logo files the Archive has: lets
                                                           fetch find large copies of small icons; ~8 hours, resumes)
      .venv/Scripts/python logos.py events                  (logos of the calendar's events, story/tournaments)
      .venv/Scripts/python logos.py legacy out/2016-01-01 "Team SoloMid=TSM" "Games Academy"
                                                          (keep logos of teams older careers have:
                                                           name as the career shows it[=wiki page])
"""
from __future__ import annotations

import csv
import datetime as dt
import hashlib
import io
import json
import os
import re
import shutil
import sys
import urllib.parse
from collections import Counter, defaultdict
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

import archive

LOGOS = Path(__file__).parent / "logos"
INDEX = archive.CACHE / "logo_index.json"
GAME_STORY = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Esports Manager 2026\BepInEx\plugins\RealismOverhaul\story")
MANIFEST = GAME_STORY / "logos-installed.json"
PHOTO_MANIFEST = GAME_STORY / "photos-installed.json"
GAME_PLAYERS = Path(os.environ.get("LOCALAPPDATA", "")).parent / "LocalLow" / "NeuronaGames" / "EsportsManager" / "CustomAssets" / "Players"
PHOTO_W, PHOTO_H = 400, 417  # the game's player portraits
OLD_MANIFEST = LOGOS / "installed.json"  # before packs carried their logos
SIZE, BOX = 400, 360  # the game's team images are 400x400; keep a small transparent margin
ICON = re.compile(r'team-template-image-(?:icon|legacy)([^"]*)"[^>]*>\s*<a href="/counterstrike/([^"#]+)"[^>]*>\s*<img[^>]*?src="([^"]+)"', re.S)


def safe(name: str) -> str:
    return re.sub(r'[<>:"/\\|?*]', "_", name).strip()


def page_file(page: str, twins: set[str]) -> str:
    """The file name of a player's page. The wiki tells "Niko" (a Belgian) from "NiKo" and Windows
    does not: such twins get their capitals in the name. StoryDebuts.PageFile does the same."""
    name = safe(page)
    return name + "~" + "".join("1" if c.isupper() else "0" for c in name) if name.lower() in twins else name


def teams_of(pack: Path) -> list[tuple[str, str, dict]]:
    """(nick, wiki page, row) for each team of a start pack."""
    pages = {}
    tsv = pack / "team_pages.tsv"
    if tsv.exists():
        for line in tsv.read_text(encoding="utf-8").splitlines():
            nick, _, page = line.partition("\t")
            pages[nick] = page
    with (pack / "Teams.csv").open(encoding="utf-8", newline="") as f:
        rows = list(csv.DictReader(f, delimiter=";"))
    return [(r["Nick"], pages.get(r["Nick"], r["Name"]), r) for r in rows]


def norm(title: str) -> str:
    return title.replace("_", " ").strip().lower()


def original_of(src: str) -> str:
    """'/commons/images/thumb/a/a1/X.png/60px-X.png' -> '/commons/images/a/a1/X.png'."""
    m = re.match(r"(/commons/images)/thumb(/.+?\.(?:png|jpg|jpeg|gif))/", src, re.I)
    return m.group(1) + m.group(2) if m else src


# ---------------------------------------------------------------- the index

def build_index() -> None:
    """team -> [[date, src, mode], ...] from every cached page with a date (tournaments)."""
    starts = {}
    for line in (archive.CACHE / "parsed" / "tournament.jsonl").read_text(encoding="utf-8").splitlines():
        r = json.loads(line)
        if r.get("start"):
            starts[r["page"]] = r["start"]
    teams = {}
    for line in (archive.CACHE / "parsed" / "team.jsonl").read_text(encoding="utf-8").splitlines():
        r = json.loads(line)
        if r.get("logo"):
            teams[norm(r["page"])] = r["logo"]
    index: dict[str, list] = defaultdict(list)
    for f in (archive.CACHE / "pages").glob("*/*.json"):
        raw = f.read_text(encoding="utf-8")
        if "team-template-image" not in raw:
            continue
        d = json.loads(raw)
        when = starts.get(archive.title_of(d.get("url", "")))
        if not when:
            continue
        for mode, team, src in ICON.findall(d.get("html", "")):
            mode = "dark" if "darkmode" in mode else "light" if "lightmode" in mode else "all"
            index[norm(team)].append([when, src, mode])
    for team, logo in teams.items():  # the team page's own (current) logo, undated
        index[team].append(["", logo, "dark" if "darkmode" in logo else "all"])
    INDEX.write_text(json.dumps(index), encoding="utf-8")
    print(f"logo index: {len(index)} teams")


# The wiki's stand-ins for a team with no logo: the 1.6, CS:GO and CS2 silhouettes (and their old
# "_std" icons), the generic badge, and a country flag in place of a logo.
PLACEHOLDER = re.compile(r"(CS|CSGO|Counter-Strike(_2)?)_default|(^|/|px-)(Csgo|Cstrike|Css)logo|Generic_logo|"
                         r"Flag_of_|Liquipedia_logo|NoImage|Team_placeholder", re.I)


def choose(entries: list, at: str) -> list[str]:
    """Candidate logo files for a date: the file used nearest to it, dark/neutral versions first."""
    target = dt.date.fromisoformat(at).toordinal()
    # The wiki's stand-in for a team with no logo is not a logo: such a team gets a monogram.
    entries = [e for e in entries if not PLACEHOLDER.search(e[1])]
    score: dict[str, float] = defaultdict(float)
    for when, src, mode in entries:
        key = original_of(src)
        try:
            gap = abs(dt.date.fromisoformat(when[:10]).toordinal() - target) if len(when) >= 10 else 4000
        except ValueError:
            gap = 4000
        score[key] += 1.0 / (1 + gap / 120) + (0.3 if mode != "light" else 0)
    srcs = {original_of(s): s for _, s, _ in entries}
    ranked = sorted(score, key=lambda k: -score[k])
    out = []
    for key in ranked[:3]:
        out += [key, srcs[key]]  # the original first, then the icon it came from
    # The team page's own logo last: undated, but large where old icons were 50px "_std" files.
    out += [s for when, s, _ in entries if when == "" and s not in out]
    return out


# ---------------------------------------------------------------- images

def square(data: bytes) -> Image.Image:
    img = Image.open(io.BytesIO(data)).convert("RGBA")
    bbox = img.getbbox()  # trim transparent borders so every logo fills the box alike
    if bbox:
        img = img.crop(bbox)
    scale = min(BOX / img.width, BOX / img.height)
    img = img.resize((max(1, round(img.width * scale)), max(1, round(img.height * scale))), Image.LANCZOS)
    canvas = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    canvas.paste(img, ((SIZE - img.width) // 2, (SIZE - img.height) // 2), img)
    return canvas


def monogram(name: str, colour: str) -> Image.Image:
    """A badge with the team's initials, for teams the Archive has no logo of."""
    words = [w for w in re.split(r"[\s\-_.]+", re.sub(r"^(Team|The)\s+", "", name)) if w]
    letters = ("".join(w[0] for w in words[:3]) if len(words) > 1 else (words[0][:3] if words else "?")).upper()
    try:
        rgb = tuple(int(colour.lstrip("#")[i:i + 2], 16) for i in (0, 2, 4))
    except ValueError:
        rgb = (60, 70, 90)
    img = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.ellipse((20, 20, SIZE - 20, SIZE - 20), fill=rgb + (255,), outline=(255, 255, 255, 230), width=10)
    font_path = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts" / "arialbd.ttf"
    size = {1: 220, 2: 170, 3: 125}.get(len(letters), 110)
    font = ImageFont.truetype(str(font_path), size) if font_path.exists() else ImageFont.load_default()
    light = sum(rgb) / 3 > 150
    d.text((SIZE / 2, SIZE / 2 + 4), letters, font=font, anchor="mm", fill=(20, 20, 20, 255) if light else (255, 255, 255, 255))
    return img


THUMBS = archive.CACHE / "thumbs.json"
_thumbs: dict | None = None


def larger(original: str) -> list[str]:
    """Archived thumbnails of a wiki file, largest first. The Archive often never captured an
    original but kept the 600px or 150px copy a page showed; better than a 50px icon."""
    global _thumbs
    if _thumbs is None:
        _thumbs = json.loads(THUMBS.read_text(encoding="utf-8")) if THUMBS.exists() else {}
    m = re.match(r"/commons/images/(?!thumb/)(.+)$", original)
    if not m:
        return []
    if original not in _thumbs:
        rows = archive.cdx({"url": f"liquipedia.net/commons/images/thumb/{m.group(1)}/", "matchType": "prefix",
                            "filter": "statuscode:200", "fl": "original", "collapse": "urlkey"})
        found = []
        for row in rows[1:] if rows else []:
            px = re.search(r"/(\d+)px-[^/]+$", row[0])
            if px and int(px.group(1)) >= 100:
                found.append((int(px.group(1)), re.sub(r"^https?://(www\.)?liquipedia\.net(:\d+)?", "", row[0])))
        _thumbs[original] = [u for _, u in sorted(found, reverse=True)]
        THUMBS.write_text(json.dumps(_thumbs), encoding="utf-8")
    return _thumbs[original][:2]


def candidates(srcs: list[str]):
    """Each original, then its largest archived thumbnails, then the small icon it came from.

    Lazily: the index is asked for an original's thumbnails (an index query takes up to a
    minute) only once the caller has gone past every earlier candidate."""
    seen: set[str] = set()
    for src in srcs:
        if src.lower().endswith(".svg") or src in seen:
            continue
        seen.add(src)
        yield src
        if "/thumb/" not in src and not archive.binary("https://liquipedia.net" + src):
            for t in larger(src):
                if t not in seen:
                    seen.add(t)
                    yield t


SHARP = 150  # below this many pixels a logo looks blurred at the game's 400px
BETTER = 96  # still twice the old 50px icons: worth taking when nothing sharp exists


def image_from(srcs: list[str], fit=None, min_px: int = 0) -> Image.Image | None:
    """The first of `srcs` (in order of preference) that the Archive has at a usable size, fitted
    by `fit` (square() by default); if none is that large, the largest (None if smaller than `min_px`).
    Raises archive.FetchFailed when throttled, so the caller can try again later."""
    best, best_px = None, 0
    for src in candidates(srcs):
        data = archive.binary("https://liquipedia.net" + src)
        if not data:
            continue
        try:
            raw = Image.open(io.BytesIO(data)).convert("RGBA")
            box = raw.getbbox()
            px = max((raw.crop(box) if box else raw).size)
            image = (fit or square)(data)
        except Exception:
            continue
        if px >= SHARP:
            return image
        if px > best_px:
            best, best_px = image, px
    return best if best_px >= min_px else None


WIKI_FILES = archive.CACHE / "wikifiles"  # one listing per index page: logo files the Archive has
LOGO_FILE = re.compile(r"logo|allmode|darkmode|lightmode", re.I)
THUMB_PX = re.compile(r"/commons/images/thumb/(\w/\w\w/[^/]+)/(\d+)px-[^/]+$")
ORIGINAL = re.compile(r"/commons/images/(\w/\w\w/[^/]+)$")


def list_wiki_files(part: int = 0, parts: int = 1) -> None:
    """List every logo file of the wiki the Archive has captured (originals and thumbnails, all
    sizes), so a team's larger uploads are found by name without asking the index per team.
    About 1,400 index pages; each is saved as it comes, so this resumes where it stopped. An
    index page takes the Archive 30-60 s to scan, so the work splits into `parts` workers
    (`wikifiles 3/8`: the third of eight), each taking every eighth page."""
    WIKI_FILES.mkdir(parents=True, exist_ok=True)
    counts_file = WIKI_FILES / "pages.json"
    counts = json.loads(counts_file.read_text(encoding="utf-8")) if counts_file.exists() else {}
    folders = [f"thumb/{a}/" for a in "0123456789abcdef"] + [f"{a}/" for a in "0123456789abcdef"]
    for folder in folders:
        if folder not in counts:
            try:
                counts[folder] = int(archive.get("https://web.archive.org/cdx/search/cdx", params={
                    "url": "liquipedia.net/commons/images/" + folder, "matchType": "prefix",
                    "showNumPages": "true"}).text.strip())
            except archive.FetchFailed:
                continue  # this folder waits for the next run
            counts_file.write_text(json.dumps(counts), encoding="utf-8")
    units = [(folder, n) for folder in folders for n in range(counts.get(folder, 0))]
    mine = [u for i, u in enumerate(units) if i % parts == part
            and not (WIKI_FILES / f"{u[0].replace('/', '_')}{u[1]}.txt").exists()]
    print(f"worker {part + 1}/{parts}: {len(mine)} index pages to list", flush=True)
    for done, (folder, n) in enumerate(mine):
        out = WIKI_FILES / f"{folder.replace('/', '_')}{n}.txt"
        if out.exists():
            continue
        try:
            rows = archive.cdx({"url": "liquipedia.net/commons/images/" + folder, "matchType": "prefix",
                                "fl": "original", "filter": "statuscode:200", "collapse": "urlkey", "page": str(n)})
        except archive.FetchFailed:
            continue  # the next run asks again
        names = sorted({re.sub(r"^https?://(www\.)?liquipedia\.net(:\d+)?", "", r[0]).split("?")[0]
                        for r in rows[1:] if r and LOGO_FILE.search(r[0].rsplit("/", 1)[-1])})
        out.write_text("\n".join(names), encoding="utf-8")
        print(f"  {done + 1}/{len(mine)}: {folder} page {n}, {len(names)} logo files", flush=True)
    left = sum(not (WIKI_FILES / f"{f.replace('/', '_')}{n}.txt").exists() for f, n in units)
    print(f"worker {part + 1}/{parts} done; {left} index pages still unlisted (all workers)")


_wiki_files: dict | None = None


def wiki_files() -> dict[str, list[str]]:
    """squashed file stem -> sources, largest first (from list_wiki_files; empty if never run)."""
    global _wiki_files
    if _wiki_files is None:
        sizes: dict[str, dict[str, int]] = defaultdict(dict)
        for f in WIKI_FILES.glob("*.txt") if WIKI_FILES.exists() else []:
            for src in f.read_text(encoding="utf-8").splitlines():
                m = THUMB_PX.search(src)
                key, px = (m.group(1), int(m.group(2))) if m else (ORIGINAL.search(src).group(1) if ORIGINAL.search(src) else None, 10**6)
                if key and not src.lower().endswith(".svg"):
                    sizes[key][src] = px
        _wiki_files = {}
        for key, srcs in sizes.items():
            stem = squash(Path(urllib.parse.unquote(key)).stem)
            _wiki_files.setdefault(stem, [])
            _wiki_files[stem] += sorted(srcs, key=lambda s: -srcs[s])
    return _wiki_files


def squash(text: str) -> str:
    return re.sub(r"[^a-z0-9]", "", text.lower())


def listed(page: str, at: str) -> list[str]:
    """The team's logo files in the wiki file listing ("Team_logo", "Team_2016_allmode", ...):
    years up to the Start Date first, latest first, then later ones; each file largest first."""
    team = squash(page)
    found = []
    for stem, srcs in wiki_files().items():
        m = re.fullmatch(re.escape(team) + r"(\d{4})?(logo|allmode|darkmode|lightmode|full|alt|\d)*", stem)
        if m and team:
            year = int(m.group(1) or 0)
            # The game's UI is dark: a light-mode logo (dark ink) is a last resort; the compact
            # logo before the "full" one with the name written out.
            found.append((year > int(at[:4]), -year, "lightmode" in stem, "full" in stem, srcs))
    return [s for *_, srcs in sorted(found, key=lambda x: x[:4]) for s in srcs if THUMB_PX.search(s) is None
            or int(THUMB_PX.search(s).group(2)) >= BETTER]


def sharper(page: str, srcs: list[str], at: str) -> Image.Image | None:
    """A sharp copy of a team's logo: the era's logo (or the team page's, which choose() lists last)
    at a larger size, else a larger upload of the team's logo found in the wiki file listing
    (`wikifiles`): the old 50px "Xlogo_std.png" icons were often uploaded again as "X_logo.png"."""
    return image_from(srcs, min_px=SHARP) or image_from(listed(page, at), min_px=BETTER)


_placeholders: set[str] | None = None


def is_placeholder(path: Path, index: dict) -> bool:
    """A saved logo that is one of the wiki's stand-ins (saved before PLACEHOLDER knew them all)."""
    global _placeholders
    if _placeholders is None:
        _placeholders = set()
        srcs = {s for entries in index.values() for _, s, _ in entries if PLACEHOLDER.search(s)}
        srcs |= {original_of(s) for s in srcs}
        for src in srcs:
            cached = archive._cache_path("files", "https://liquipedia.net" + src).with_suffix(".bin")
            if cached.exists() and cached.stat().st_size:
                try:
                    buf = io.BytesIO()
                    square(cached.read_bytes()).save(buf, "PNG")
                    _placeholders.add(hashlib.md5(buf.getvalue()).hexdigest())
                except Exception:
                    pass
    return hashlib.md5(path.read_bytes()).hexdigest() in _placeholders


def low_res(path: Path) -> bool:
    """A logo drawn from a small icon: scaling it down and up again changes almost nothing."""
    from PIL import ImageChops, ImageStat
    im = Image.open(path).convert("RGBA")
    box = im.getbbox()
    if not box:
        return False
    im = im.crop(box)
    w, h = im.size
    small = im.resize((max(1, w // 5), max(1, h // 5)), Image.LANCZOS).resize((w, h), Image.LANCZOS)
    return sum(ImageStat.Stat(ImageChops.difference(im.convert("RGB"), small.convert("RGB"))).mean) / 3 < 4.0


def sharpen(pack: Path) -> None:
    """A finished pack again: wiki stand-ins become monograms, small-icon logos get sharp copies
    where the Archive has one (fetch does both on every run), then the pack is installed."""
    fetch(pack)
    install(pack)


def events() -> None:
    """Logos of the calendar's events (story/tournaments/<event name>.png), biggest events first.
    Events of one series often share a file: each file is fetched once."""
    cal = json.loads((Path(__file__).parent / "out" / "calendar.json").read_text(encoding="utf-8"))["events"]
    logo_of = {}
    for line in (archive.CACHE / "parsed" / "tournament.jsonl").read_text(encoding="utf-8").splitlines():
        r = json.loads(line)
        if r.get("logo"):
            logo_of[r["page"]] = r["logo"]
    cache, target = LOGOS / "events", GAME_STORY / "tournaments"
    cache.mkdir(parents=True, exist_ok=True)
    target.mkdir(parents=True, exist_ok=True)
    order = {"Major": 0, "T1": 1, "T2": 2, "T3": 3, "T4": 4}
    put = missing = 0
    for i, e in enumerate(sorted(cal, key=lambda e: (order[e["tier"]], e["start"]))):
        src = logo_of.get(e["page"])
        if not src:
            missing += 1
            continue
        file = cache / f"{safe(Path(original_of(src)).stem)}.png"
        if not file.exists():
            try:
                image = image_from([original_of(src), src])
            except archive.FetchFailed:
                continue  # throttled: the next run tries again
            if image is None:
                missing += 1
                continue
            image.save(file)
        shutil.copyfile(file, target / f"{safe(e['name'])}.png")
        put += 1
        if (i + 1) % 20 == 0:
            print(f"  {i + 1}/{len(cal)}: {put} event logos", flush=True)
    print(f"{put} event logos in {target}; {missing} events without one")


def fetch(pack: Path) -> None:
    if not INDEX.exists():
        build_index()
    index = json.loads(INDEX.read_text(encoding="utf-8"))
    at = pack.name if re.match(r"\d{4}-\d{2}-\d{2}$", pack.name) else dt.date.today().isoformat()
    folder = LOGOS / pack.name  # out/debuts: rows carry their own Date
    folder.mkdir(parents=True, exist_ok=True)
    rows = teams_of(pack)
    real = drawn = kept = sharpened = 0
    for i, (_, page, r) in enumerate(rows):
        target = folder / f"{safe(page)}.png"
        if r.get("CreatedBy") == "StoryMode-invented":
            # An invented clan: a real team of the same name ('Wolfpack') must not lend its logo.
            monogram(r["Name"], r.get("BgColor") or "").save(target)
            drawn += 1
            continue
        srcs = choose(index.get(norm(page), []), r.get("Date") or at)
        try:
            if target.exists() and not is_placeholder(target, index):
                # Done, unless drawn from a small icon: then look once more for a sharp copy.
                image = sharper(page, srcs, r.get("Date") or at) if srcs and low_res(target) else None
                if image is None:
                    kept += 1
                    continue
                sharpened += 1
            else:
                # A small icon is the last resort: first a sharp copy, or the team page's logo.
                image = (sharper(page, srcs, r.get("Date") or at) or image_from(srcs)) if srcs else None
                if image is None:
                    image = monogram(r["Name"], r.get("BgColor") or "")  # the shown name, without brackets
                    drawn += 1
                else:
                    real += 1
        except archive.FetchFailed:
            continue  # throttled: try this team again on the next run
        image.save(target)
        if (i + 1) % 25 == 0:
            print(f"  {i + 1}/{len(rows)}: {real} logos, {sharpened} sharpened, {drawn} monograms", flush=True)
    print(f"{at}: {real} archived logos, {sharpened} sharpened, {drawn} monograms, {kept} already done ({len(rows)} teams)")


def legacy_of(at: str) -> list[tuple[str, str]]:
    path = LOGOS / at / "legacy.tsv"
    if not path.exists():
        return []
    return [tuple(line.split("\t", 1)) for line in path.read_text(encoding="utf-8").splitlines() if "\t" in line]


def logo_for(page: str, at: str, index: dict) -> Image.Image | None:
    """The archived logo of a team page nearest to `at`; None if there is none (or throttled)."""
    for src in choose(index.get(norm(page), []), at):
        if src.lower().endswith(".svg"):
            continue
        try:
            data = archive.binary("https://liquipedia.net" + src)
            image = square(data) if data else None
        except archive.FetchFailed:
            return None
        except Exception:
            image = None
        if image is not None:
            return image
    return None


def legacy(pack: Path, entries: list[str]) -> None:
    """Keep logos for teams a career from an older build of this pack still has."""
    at = pack.name
    if not INDEX.exists():
        build_index()
    index = json.loads(INDEX.read_text(encoding="utf-8"))
    known = dict(legacy_of(at))
    for entry in entries:
        name, _, page = entry.partition("=")
        name, page = name.strip(), (page or name).strip()
        target = LOGOS / at / f"{safe(page)}.png"
        if not target.exists():
            image = logo_for(page, at, index)
            if image is None:
                print(f"  {name}: no archived logo for page '{page}' (or throttled: run again)")
                continue
            image.save(target)
        known[name] = page
        print(f"  {name}: logo of '{page}'")
    (LOGOS / at / "legacy.tsv").write_text("".join(f"{n}\t{p}\n" for n, p in sorted(known.items())), encoding="utf-8")
    install(pack)


def _retry(action, *args) -> bool:
    """Windows (the antivirus, Explorer's thumbnails) briefly locks files just written in the game
    folder: try again for a few seconds before giving up on one file."""
    import time
    for attempt in range(6):
        try:
            action(*args)
            return True
        except OSError:
            time.sleep(0.5 * (attempt + 1))
    return False


def install(pack: Path) -> None:
    """Make the game's copy of the pack's logos match logos/<date>: files that changed are copied,
    files no longer wanted are removed, the rest is left alone."""
    at = pack.name
    folder, target_dir = LOGOS / at, GAME_STORY / at / "logos"
    target_dir.mkdir(parents=True, exist_ok=True)
    want: dict[str, Path] = {}
    absent = 0
    teams = teams_of(pack)
    # The game asks for a team's image by its name ("Team EnVyUs"); a file under the nick helps
    # careers begun from an older pack, unless another team has that name (CLG Red's nick is not
    # CLG's name).
    names = {safe(row["Name"]).lower() for _, _, row in teams}
    copied = 0
    for nick, page, row in teams:
        source = folder / f"{safe(page)}.png"
        if not source.exists():
            absent += 1
            continue
        want[f"{safe(row['Name'])}.png"] = source
        if safe(nick).lower() not in names:
            want.setdefault(f"{safe(nick)}.png", source)
        copied += 1
    for name, page in legacy_of(at):
        source = folder / f"{safe(page)}.png"
        if source.exists() and f"{safe(name)}.png" not in want:
            want[f"{safe(name)}.png"] = source
            copied += 1
    failed = []
    for name, source in want.items():
        target = target_dir / name
        if target.exists() and target.stat().st_size == source.stat().st_size and target.read_bytes() == source.read_bytes():
            continue
        if not _retry(shutil.copyfile, source, target):
            failed.append(name)
    for old in target_dir.iterdir():
        if old.name not in want and not _retry(old.unlink):
            failed.append(old.name)
    note = f"; {len(failed)} files locked, run install again: {failed[:5]}" if failed else ""
    print(f"{at}: {copied} logos put in {target_dir}; the mod installs them when this world is loaded "
          f"({absent} missing - run fetch){note}")


def portrait(data: bytes) -> Image.Image:
    """Cover-crop a photo to the game's portrait frame, keeping the head (upper part) in view."""
    img = Image.open(io.BytesIO(data)).convert("RGBA")
    scale = max(PHOTO_W / img.width, PHOTO_H / img.height)
    img = img.resize((max(PHOTO_W, round(img.width * scale)), max(PHOTO_H, round(img.height * scale))), Image.LANCZOS)
    left = (img.width - PHOTO_W) // 2
    top = min(img.height - PHOTO_H, int((img.height - PHOTO_H) * 0.15))
    return img.crop((left, top, left + PHOTO_W, top + PHOTO_H))


def bodyshot_frame(img: Image.Image) -> Image.Image:
    """An HLTV cut-out portrait in the game's portrait frame: whole, centred, standing on the bottom
    edge. HLTV's square profile photo (no cut-out: opaque) is cover-cropped with soft edges instead."""
    img = img.convert("RGBA")
    if img.getchannel("A").getextrema()[0] == 255:
        buf = io.BytesIO()
        img.save(buf, "PNG")
        return faded(portrait(buf.getvalue()))
    bbox = img.getchannel("A").getbbox()
    if bbox:
        img = img.crop(bbox)
    scale = min(PHOTO_W / img.width, PHOTO_H / img.height)
    img = img.resize((max(1, round(img.width * scale)), max(1, round(img.height * scale))), Image.LANCZOS)
    out = Image.new("RGBA", (PHOTO_W, PHOTO_H), (0, 0, 0, 0))
    out.paste(img, ((PHOTO_W - img.width) // 2, PHOTO_H - img.height), img)
    return out


def faded(img: Image.Image) -> Image.Image:
    """A photo with soft transparent edges, like the game's cut-out portraits: the flag and the
    frame drawn around a portrait stay visible."""
    from PIL import ImageChops, ImageFilter
    img = img.convert("RGBA")
    mask = Image.new("L", img.size, 0)
    w, h = img.size
    ImageDraw.Draw(mask).ellipse((int(w * 0.10), int(h * 0.02), int(w * 0.90), int(h * 1.25)), fill=255)
    mask = mask.filter(ImageFilter.GaussianBlur(18))
    img.putalpha(ImageChops.multiply(img.getchannel("A"), mask))
    return img


def photos(pack: Path, quick_only: bool = False, shared_only: bool = False) -> None:
    """Fetch the wiki photo of every player of a start pack and put them in the game's pack.

    Out/debuts holds every real player there was, and many share a nick: the photo of a shared
    nick goes under his page (photos/pages/<page>.png), as StoryDebuts.PhotoOf looks for it."""
    from snapshot import title
    import hltv
    src_of, real_of, id_of, country_of, before_hltv = {}, {}, {}, {}, set()
    alias, wiki_pages = {}, set()
    for line in (archive.CACHE / "parsed" / "player.jsonl").read_text(encoding="utf-8").splitlines():
        r = json.loads(line)
        if r.get("romanized") or r.get("name"):
            real_of[title(r["page"])] = r.get("romanized") or r["name"]
        if r.get("nationality"):
            country_of[title(r["page"])] = r["nationality"]
        if r.get("id"):
            id_of[title(r["page"])] = r["id"]  # his nick on the wiki: the world's may be "NEO2"
        if str(r.get("active_to") or "9999")[:4] < "2018":
            before_hltv.add(title(r["page"]))  # retired before HLTV made portraits
        if r.get("photo") and "NoImage" not in r["photo"]:  # the wiki's silhouette is no photo
            src_of[title(r["page"])] = r["photo"]
            alias.setdefault(title(r.get("id") or r["page"]), []).append(
                (r["photo"], r.get("romanized") or r.get("name"), r.get("nationality")))
        wiki_pages.add(title(r["page"]))
    entries = []
    tsv = pack / "player_pages.tsv"
    for line in tsv.read_text(encoding="utf-8").splitlines():
        nick, _, page = line.partition("\t")
        entries.append((nick, page))
    by_page = pack.name == "debuts"
    everyone = pack.parent / "debuts.json"
    records = json.loads(everyone.read_text(encoding="utf-8"))["players"] if everyone.exists() else []
    if by_page:  # the pages of older runs are still listed: only the plugin's own records share a nick
        real = {p["page"] for p in records}
        entries = [e for e in entries if e[1] in real]
    twins = {n for n, count in Counter(safe(p["page"]).lower() for p in records).items() if count > 1}
    pages = dict(entries)
    # Windows does not tell "falleN.png" from "FalleN.png": neither do we.
    nicks = Counter(safe(nick).lower() for nick, _ in entries)
    shared_nicks = {n for n, count in nicks.items() if count > 1}
    if records:  # a start pack has one GuardiaN, but there were two
        known = Counter(safe(p["row"].get("Nick", "")).lower() for p in records)
        shared_nicks |= {n for n, count in known.items() if count > 1}
        # A player without a wiki page of his own is known from rosters: his country at least.
        for p in records:
            row = p["row"]
            if row.get("Surname"):
                real_of.setdefault(title(p["page"]), f"{row.get('Name', '')} {row['Surname']}")
            if row.get("Country"):
                country_of.setdefault(title(p["page"]), row["Country"])
    # A page the wiki has under a longer title ("Niko (danish player)"): found by nick, if it is him.
    namesake = set()
    for page, found in alias.items():
        if page in wiki_pages:
            continue
        his = [photo for photo, real_name, country in found
               if not hltv.differs(real_of.get(page), country_of.get(page), real_name, country, shared=True)]
        if his:
            src_of.setdefault(page, his[0])
        else:
            namesake.add(page)
    # Players whose photo in CustomAssets is really them (snapshot.py): the mod shows theirs first.
    own_file = pack / "own_photos.json"
    own = set(json.loads(own_file.read_text(encoding="utf-8"))) if own_file.exists() else set()
    folder, target_dir = LOGOS / "players", GAME_STORY / pack.name / "photos"
    folder.mkdir(parents=True, exist_ok=True)
    target_dir.mkdir(parents=True, exist_ok=True)  # replaced file by file: an interrupted run loses nothing
    written: set[str] = set()
    got = fetched = yours = none = hltv_got = rejected = 0
    for i, (nick, page) in enumerate(entries):
        name, own_name = f"{safe(nick)}.png", page_file(page, twins)
        shared = safe(nick).lower() in shared_nicks
        if shared_only and not shared:
            continue
        if by_page and nicks[safe(nick).lower()] > 1:
            (target_dir / name).unlink(missing_ok=True)  # whose was it? each has his own now
            (target_dir / "pages").mkdir(exist_ok=True)
            name = f"pages/{own_name}.png"
        if (GAME_PLAYERS / name).exists() and nick in own:
            yours += 1  # the player's own photo of this very person stays; nothing to fetch
            continue
        # HLTV's posed portrait in the jersey first; the wiki's photo (mostly on stage) otherwise.
        shot = folder / "hltv" / f"{own_name}.png"
        wiki_nick = id_of.get(title(page)) or nick
        # HLTV knows the nick, but as someone else: no portrait, and one saved before this was
        # checked is not his.
        if not page.startswith("hltv:") and hltv.nobody(wiki_nick, real_of.get(title(page)), country_of.get(title(page)), shared):
            if shot.exists():
                (folder / "hltv" / "rejected").mkdir(exist_ok=True)
                shot.replace(folder / "hltv" / "rejected" / shot.name)
                print(f"  {nick} ({page}): the HLTV portrait was of someone else")
                rejected += 1
            (target_dir / name).unlink(missing_ok=True)  # his wiki photo takes the place, if any
            (folder / "hltv" / f"{own_name}.none").touch()
        # A player the wiki says stopped before 2018 is asked only when HLTV has a portrait under
        # his nick (the wiki's dates can be wrong: nak, kNg).
        retired = title(page) in before_hltv and not any(
            str(i) in hltv.static_shots() for i in hltv.index().get(wiki_nick.lower(), []))
        if (not shot.exists() and not retired
                and not (folder / "hltv" / f"{own_name}.none").exists()):
            try:
                # A player from HLTV (snapshot._merge_hltv) is known by his id: no namesakes.
                image = (hltv.bodyshot_of(int(page[5:]), quick_only) if page.startswith("hltv:")
                         else hltv.quick_bodyshot(wiki_nick, real_of.get(title(page))))
                if image is False:  # namesakes or newer portraits only: the slow path, unless skipped
                    if quick_only:
                        raise archive.FetchFailed("deferred")  # leave no .none marker
                    image = hltv.bodyshot(wiki_nick, real_of.get(title(page)))
            except archive.FetchFailed:
                image = None  # throttled (or deferred): next run
            else:
                shot.parent.mkdir(parents=True, exist_ok=True)
                if image is None:
                    (folder / "hltv" / f"{own_name}.none").touch()
                else:
                    bodyshot_frame(image).save(shot)
                    fetched += 1
        if shot.exists():
            Image.open(shot).save(target_dir / name)
            written.add(name)
            got += 1
            hltv_got += 1
            continue
        cached = folder / f"{own_name}.png"
        if title(page) in namesake:  # the wiki has a photo of this nick, and it is someone else's
            if cached.exists():
                (folder / "rejected").mkdir(exist_ok=True)
                cached.replace(folder / "rejected" / cached.name)
                print(f"  {nick} ({page}): the wiki photo was of someone else")
                rejected += 1
            (target_dir / name).unlink(missing_ok=True)
            none += 1
            continue
        if not cached.exists():
            src = src_of.get(title(page))
            if not src or src.lower().endswith(".svg"):
                none += 1
                continue
            image = None
            for url in (original_of(src), src):
                try:
                    data = archive.binary("https://liquipedia.net" + url)
                    image = portrait(data) if data else None
                except archive.FetchFailed:
                    break  # throttled: next run
                except Exception:
                    image = None
                if image is not None:
                    break
            if image is None:
                none += 1
                continue
            image.save(cached)
            fetched += 1
        faded(Image.open(cached)).save(target_dir / name)
        written.add(name)
        got += 1
        if (i + 1) % 20 == 0:
            print(f"  {i + 1}/{len(pages)}: {got} photos ({fetched} fetched)", flush=True)
    for stale in target_dir.glob("*.png") if not shared_only else ():  # players no longer in this world
        if stale.name not in written and stale.stem not in pages:
            stale.unlink()
    print(f"{pack.name}: {got} photos put in {target_dir} ({fetched} fetched now, {hltv_got} HLTV portraits), {yours} of yours kept, {rejected} of someone else, "
          f"{none} without a wiki photo yet; {len(pages)} players with a wiki page")


if __name__ == "__main__":
    if len(sys.argv) >= 2 and sys.argv[1] == "index":
        build_index()
    elif len(sys.argv) >= 3 and sys.argv[1] == "photos":
        if "--offline" in sys.argv:  # HLTV profiles from the cache only (after hltv_photos.py)
            import hltv
            hltv.OFFLINE = True
        photos(Path(sys.argv[2]), quick_only="--quick" in sys.argv, shared_only="--shared" in sys.argv)
    elif len(sys.argv) >= 2 and sys.argv[1] == "events":
        events()
    elif len(sys.argv) >= 2 and sys.argv[1] == "wikifiles":
        part, _, parts = (sys.argv[2] if len(sys.argv) >= 3 else "1/1").partition("/")
        list_wiki_files(int(part) - 1, int(parts or 1))
    elif len(sys.argv) >= 3 and sys.argv[1] == "sharpen":
        sharpen(Path(sys.argv[2]))
    elif len(sys.argv) >= 4 and sys.argv[1] == "legacy":
        legacy(Path(sys.argv[2]), sys.argv[3:])
    elif len(sys.argv) >= 3 and sys.argv[1] in ("fetch", "install"):
        (fetch if sys.argv[1] == "fetch" else install)(Path(sys.argv[2]))
    else:
        print(__doc__)
