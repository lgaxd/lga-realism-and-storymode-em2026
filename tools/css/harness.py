"""Test runs of the Counter-Strike: Source bots: N rounds of bots only, measured.

Installs the plugin from tools/css (compiled with SourceMod's compiler), writes a match from a
match file (tools/css/examples/match_dust2.json by default) with a "harness" section, starts the
game in a small window on a listen server (a dedicated server hibernates without a human), waits
for the rounds, then puts everything back as it was (Metamod's loader off, no match file, no bot
profiles) and reports what the telemetry measured (em2026_telemetry.sp):

    python tools/css/harness.py --rounds 10 --director off --label baseline-dust2 --save
    python tools/css/harness.py --rounds 10 --label m3 --compare baseline-dust2

--save keeps the report in tools/css/metrics/<label>.json (the baselines the next milestones are
compared with); --compare prints the change against a saved report.

--tour plays one round in which the bots don't fight and walk every position of the map (the
recorded ones, or the director's own spots on a map with none yet: em2026_tour.sp), and reports
how many trips reached their position and how often a bot got stuck:

    python tools/css/harness.py --tour --label tour-dust2

--survey finds the map's positions and grenade lineups in the game (em2026_survey.sp): a round in
which the bots walk the spots the plugin picked (the ones they can't reach are dropped), then a
round in which they throw the lineups the flight model found, keeping those that land on target.
The map file goes to tools/css/maps/<map>.json; every run copies that file into the game first.

    python tools/css/harness.py --survey --label survey-dust2
"""
from __future__ import annotations

import argparse
import json
import shutil
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).parent
DEFAULT_CSS = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Source")
METRICS = HERE / "metrics"

ROLE_AGGRESSION = {"Entry": 90, "Trader": 65, "Lurker": 55, "Support": 45, "AWPer": 35, "Anchor": 30}
ROLE_WEAPONS = {
    "AWPer": ["awp", "m4a1", "ak47"],
    "Entry": ["ak47", "m4a1", "famas", "galil"],
    "Support": ["m4a1", "ak47", "famas", "galil"],
}


def botprofile(match: dict) -> str:
    """The bots' profiles, the way the mod writes them (Features/CsSource.cs, BotProfiles)."""
    out = ["Default", "\tSkill = 100", "\tAggression = 50", "\tReactionTime = 0.2", "\tAttackDelay = 0", "\tTeamwork = 75",
           "\tWeaponPreference = none", "\tCost = 0", "\tDifficulty = EXPERT", "\tVoicePitch = 100", "\tSkin = 0", "End", "",
           "Template EM", "End", ""]
    for team in match["teams"]:
        for p in team["players"]:
            a = p.get("attributes", {})
            role = p.get("role", "Support")
            aim = max(a.get("awp", .5), a.get("rifle", .5)) if role == "AWPer" else a.get("rifle", .5)
            skill = min(100, max(1, int(70 + 15 * a.get("skill", .5) + 15 * aim)))
            aggression = min(100, max(0, ROLE_AGGRESSION.get(role, 30) + int((a.get("creativity", .5) - .5) * 20)))
            reaction = min(0.5, max(0.06, 0.30 - 0.20 * a.get("reaction", .5)))
            teamwork = min(100, max(0, int(40 + 60 * a.get("teamwork", .5)) - (30 if role == "Lurker" else 0)))
            out += [f"EM {p['name']}", f"\tSkill = {skill}", f"\tAggression = {aggression}", f"\tReactionTime = {reaction:.3f}",
                    f"\tAttackDelay = {0.12 * (1 - a.get('reaction', .5)):.3f}", f"\tTeamwork = {teamwork}"]
            out += [f"\tWeaponPreference = {w}" for w in ROLE_WEAPONS.get(role, ["ak47", "m4a1", "aug", "sg552"])]
            out += ["\tVoicePitch = 100", "End", ""]
    return "\n".join(out)


EM_CROWD = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Esports Manager 2026\BepInEx\plugins\RealismOverhaul\crowd")


def sync_crowd(cstrike: Path) -> int:
    """The mod's crowd sounds into the game's sound/em2026/crowd/<kind>/ (as Features/CsSource.cs does)."""
    count = 0
    for kind in ("ambience", "cheer", "roar", "applause", "ooh", "tension"):
        src, dst = EM_CROWD / kind, cstrike / "sound" / "em2026" / "crowd" / kind
        if not src.is_dir():
            continue
        dst.mkdir(parents=True, exist_ok=True)
        for wav in src.glob("*.wav"):
            target = dst / wav.name
            if not target.exists() or target.stat().st_size != wav.stat().st_size:
                shutil.copy2(wav, target)
            count += 1
    return count


def compile_plugin(sm: Path) -> None:
    scripting = sm / "scripting"
    for source in HERE.glob("*.sp"):
        shutil.copy2(source, scripting / source.name)
    out = sm / "plugins" / "em2026.smx"
    result = subprocess.run([str(scripting / "spcomp.exe"), "em2026.sp", f"-o{out}"], cwd=scripting, capture_output=True, text=True)
    if result.returncode != 0:
        print(result.stdout)
        sys.exit("compiling the plugin failed")
    warnings = [l for l in result.stdout.splitlines() if "warning" in l]
    for w in warnings:
        print("  " + w)


def launch(css: Path, map_name: str) -> int:
    """Starts the game the way Windows does (a child of this shell would die with it); its PID."""
    args = f"-game cstrike -insecure -novid -nojoy -nohltv -windowed -w 640 -h 480 +sv_lan 1 +maxplayers 12 +map {map_name}"
    ps = (f"$p = Start-Process -FilePath '{css / 'cstrike_win64.exe'}' -WorkingDirectory '{css}' "
          f"-ArgumentList '{args}' -PassThru; $p.Id")
    out = subprocess.run(["powershell", "-NoProfile", "-Command", ps], capture_output=True, text=True, stdin=subprocess.DEVNULL)
    return int(out.stdout.strip().splitlines()[-1])


def running(pid: int) -> bool:
    out = subprocess.run(["tasklist", "/FI", f"PID eq {pid}", "/NH"], capture_output=True, text=True, stdin=subprocess.DEVNULL)
    return str(pid) in out.stdout


def kill(pid: int) -> None:
    subprocess.run(["taskkill", "/PID", str(pid), "/F"], capture_output=True, stdin=subprocess.DEVNULL)


def mean(values: list[float]) -> float:
    return sum(values) / len(values) if values else 0.0


def median(values: list[float]) -> float | None:
    if not values:
        return None
    v = sorted(values)
    n = len(v)
    return v[n // 2] if n % 2 else (v[n // 2 - 1] + v[n // 2]) / 2


def aim_report(rounds: list[dict]) -> dict:
    """The bots' aim (M8): accuracy, headshots, what bursts the kills came from, how fast."""
    aims = [r["aim"] for r in rounds if "aim" in r]
    if not aims:
        return {}
    total = lambda k: sum(a[k] for a in aims)
    shots, hits, kills, auto = total("shots"), total("hits"), total("kills"), total("auto_kills")
    bursts = [sum(a["burst_kills"][i] for a in aims) for i in range(3)]
    pct = lambda x, n: round(100 * x / n, 1) if n else None
    sec = lambda k: round(median([t for a in aims for t in a[k]]) or 0, 2) if any(a[k] for a in aims) else None
    return {
        "shots": shots,
        "accuracy_pct": pct(hits, shots),
        "head_hit_pct": pct(total("head_hits"), hits),
        "hs_kill_pct": pct(total("hs_kills"), kills),
        "auto_one_tap_kill_pct": pct(bursts[0], auto),
        "auto_2_3_bullet_kill_pct": pct(bursts[1], auto),
        "auto_spray_kill_pct": pct(bursts[2], auto),
        "time_to_damage_s": sec("ttd"),
        "spot_to_kill_s": sec("ttk"),
        "first_shot_to_kill_s": sec("ftk"),
        # An enemy in plain view for 1.5 s without a shot (em2026_telemetry.sp).
        "ignored_sightings_pct": pct(sum(a.get("ignored", 0) for a in aims), sum(a.get("sightings", 0) for a in aims)),
    }


def report(rounds: list[dict]) -> dict:
    bots = [b for r in rounds for b in r["bots"]]
    plans = [b["plan_dist"] for b in bots if b["side"] == "CT" and b["plan_dist"] >= 0]
    deaths = sum(r["trades"]["deaths"] for r in rounds)
    traded = sum(r["trades"]["traded"] for r in rounds)
    entry = [r for r in rounds if r["trades"]["first_side"] == "T" and r["trades"]["first_role"] == "Entry"]
    scripted = sum(r["utility"]["scripted"] for r in rounds)
    on_target = sum(r["utility"]["on_target"] for r in rounds)
    return {
        "rounds": len(rounds),
        "director": rounds[0]["director"] if rounds else None,
        "map": rounds[0]["map"] if rounds else None,
        "idle_s_per_bot_round": round(mean([b["idle"] for b in bots]), 2),
        "wall_s_per_bot_round": round(mean([b["wall"] for b in bots]), 2),
        "wall_events": sum(b["wall_events"] for b in bots),
        "stuck_events": sum(b["stuck"] for b in bots),
        "ct_setup_measured": len(plans),
        "ct_setup_within_1m_pct": round(100 * sum(1 for d in plans if d <= 40) / len(plans), 1) if plans else None,
        "ct_setup_mean_dist": round(mean(plans), 1) if plans else None,
        "deaths": deaths,
        "traded_pct": round(100 * traded / deaths, 1) if deaths else None,
        "t_entry_first_deaths": len(entry),
        "t_entry_first_traded_pct": round(100 * sum(1 for r in entry if r["trades"]["first_traded"]) / len(entry), 1) if entry else None,
        "utility_scripted": scripted,
        "utility_on_target_pct": round(100 * on_target / scripted, 1) if scripted else None,
        "team_flashes": sum(r["utility"]["team_flashes"] for r in rounds),
        "team_he_hits": sum(r["utility"]["team_he_hits"] for r in rounds),
        "pin_held_s": round(sum(r["utility"].get("pin_held_s", 0) for r in rounds), 1),
        "blast_deaths": sum(r.get("bomb", {}).get("blast_deaths", 0) for r in rounds),
        "rounds_3plus_cts_on_bomb": sum(1 for r in rounds if r.get("bomb", {}).get("most_at_bomb", 0) >= 3),
        "plant_retries": sum(r.get("bomb", {}).get("plant_retries", 0) for r in rounds),
        "t_wins": sum(1 for r in rounds if r["winner"] == "T"),
        "bombs_planted": sum(1 for r in rounds if r["bomb_planted"]),
        "mean_round_s": round(mean([r["duration"] for r in rounds]), 1),
        **aim_report(rounds),
    }


def teams_report(path: Path, match: dict) -> dict:
    """The score and each team's K/D and headshots (how the attributes show in the fights: M8)."""
    if not path.exists():
        return {}
    try:
        res = json.loads(path.read_text(encoding="utf-8"))
        m = res["maps"][0]
    except (json.JSONDecodeError, KeyError, IndexError, OSError):
        return {}
    out = {"score": m["score"]}
    for t in (0, 1):
        ps = [p for p in m.get("players", []) if p["team"] == t]
        kills, deaths = sum(p["kills"] for p in ps), sum(p["deaths"] for p in ps)
        out[f"team{t}_kd"] = round(kills / deaths, 2) if deaths else None
        out[f"team{t}_hs_pct"] = round(100 * sum(p["headshots"] for p in ps) / kills, 1) if kills else None
    return out


def compare(now: dict, base: dict) -> None:
    print(f"\n{'metric':32} {'baseline':>10} {'now':>10} {'change':>9}")
    for key, value in now.items():
        old = base.get(key)
        if not isinstance(value, (int, float)) or isinstance(value, bool) or not isinstance(old, (int, float)) or isinstance(old, bool):
            continue
        change = f"{100 * (value - old) / old:+.0f}%" if old else ""
        print(f"{key:32} {old:>10} {value:>10} {change:>9}")


def sync_maps(data: Path) -> None:
    """The repository's map files (tools/css/maps) into the game, so every run plays by them."""
    maps = data / "maps"
    maps.mkdir(parents=True, exist_ok=True)
    for source in (HERE / "maps").glob("*.json"):
        shutil.copy2(source, maps / source.name)


def series_report(path: Path, match: dict) -> int:
    """A whole series (--series): every map played in the series' order, each one decided."""
    if not path.exists():
        print("series: no result.json")
        return 1
    result = json.loads(path.read_text(encoding="utf-8"))
    target = match["rules"]["maxrounds"] // 2 + 1
    wanted = [m["css"] for m in match["maps"]]
    ok = True
    for i, m in enumerate(result.get("maps", [])):
        a, b = m["score"]
        good = m["map"] == wanted[m["index"]] and m["index"] == i and m.get("done") and max(a, b) >= target and len(m["rounds"]) == a + b
        ok &= bool(good)
        print(f"map {m['index'] + 1}: {m['map']} {a}-{b}, {len(m['rounds'])} rounds{'' if good else '  <- WRONG'}")
    print("series: ok" if ok else "series: FAILED")
    return 0 if ok else 1


def survey_report(telemetry: Path, data: Path, map_name: str) -> int:
    survey_file = telemetry / "survey.json"
    if not survey_file.exists():
        print("the survey wrote nothing (see cstrike/addons/sourcemod/logs)")
        return 1
    survey = json.loads(survey_file.read_text(encoding="utf-8"))
    tour_file = telemetry / "tour.json"
    if tour_file.exists():
        tour = json.loads(tour_file.read_text(encoding="utf-8"))
        print(f"tour: {tour['reached']} of {tour['trips']} trips reached their position")
    print(f"{survey['map']}: {survey['positions']} position(s), {survey['lineups']} lineup(s)")
    for p in survey["position_list"]:
        print(f"  position {p['name']:12} {p['em']:44} {p['origin']}")
    for job in survey["lineup_jobs"]:
        state = "kept" if job["kept"] else "not found"
        print(f"  lineup {job['name']:22} {state:9} spots {job['spots']}, throws {job['throws']}, best {job['best_error']:.0f} units")
    game_file = data / "maps" / f"{map_name}.json"
    if game_file.exists():
        (HERE / "maps").mkdir(exist_ok=True)
        shutil.copy2(game_file, HERE / "maps" / game_file.name)
        print(f"saved to tools/css/maps/{game_file.name}")
    return 0 if survey["positions"] > 0 else 2


def tour_report(telemetry: Path, args) -> int:
    tour_file = telemetry / "tour.json"
    if not tour_file.exists():
        print("the tour wrote nothing (see cstrike/addons/sourcemod/logs)")
        return 1
    tour = json.loads(tour_file.read_text(encoding="utf-8"))
    rounds = [json.loads(p.read_text(encoding="utf-8")) for p in sorted(telemetry.glob("round_*.json"))]
    stuck = sum(b["stuck"] for r in rounds for b in r["bots"])
    wall = sum(b["wall_events"] for r in rounds for b in r["bots"])
    trips = tour["list"]
    result = {
        "label": args.label, "map": tour["map"], "recorded_positions": tour["recorded"],
        "positions_t": tour["positions_t"], "positions_ct": tour["positions_ct"],
        "trips": tour["trips"], "reached": tour["reached"],
        "reached_pct": round(100 * tour["reached"] / tour["trips"], 1) if tour["trips"] else None,
        "mean_trip_s": round(mean([t["seconds"] for t in trips]), 1),
        "repaths": sum(t["repaths"] for t in trips),
        "stuck_events": stuck, "wall_events": wall,
        "recorded": time.strftime("%Y-%m-%d %H:%M"),
    }
    print(json.dumps(result, indent=1))
    missed: dict[str, list[float]] = {}
    for t in trips:
        if not t["reached"]:
            missed.setdefault(f'{t["side"]} {t["target"]}', []).append(t["short"])
    for target, shorts in sorted(missed.items(), key=lambda kv: -len(kv[1])):
        print(f"  missed {target}: {len(shorts)} time(s), {mean(shorts):.0f} units short on average")
    if args.save:
        METRICS.mkdir(exist_ok=True)
        (METRICS / f"{args.label}.json").write_text(json.dumps(result, indent=1) + "\n", encoding="utf-8")
    return 0 if stuck == 0 and tour["reached"] == tour["trips"] else 2


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--css", type=Path, default=DEFAULT_CSS)
    ap.add_argument("--match", type=Path, default=HERE / "examples" / "match_dust2.json")
    ap.add_argument("--map", help="play this map instead of the match file's first")
    ap.add_argument("--rounds", type=int, default=10)
    ap.add_argument("--director", choices=["on", "off"], default="on")
    ap.add_argument("--combat", choices=["on", "off"], default="on", help="fighting by the attributes (em2026_combat.sp)")
    ap.add_argument("--timescale", type=float, default=3.0)
    ap.add_argument("--label", default="run")
    ap.add_argument("--beams", action="store_true", help="draw routes and spots (em2026_beams)")
    ap.add_argument("--debug", action="store_true", help="log the director's decisions (em2026_debug)")
    ap.add_argument("--save", action="store_true", help="keep the report in tools/css/metrics/<label>.json")
    ap.add_argument("--compare", help="a saved report to compare with")
    ap.add_argument("--timeout", type=float, help="seconds to wait (default from the rounds)")
    ap.add_argument("--crowd", action="store_true", help="a LAN match: the crowd sounds from the mod's folder (em2026_crowd.sp)")
    ap.add_argument("--tour", action="store_true", help="the bots walk every position of the map, without fighting")
    ap.add_argument("--survey", action="store_true", help="find the map's positions and lineups in the game (em2026_survey.sp)")
    ap.add_argument("--series", action="store_true", help="play the match file's whole series: maps end and the next one loads (checks result.json)")
    ap.add_argument("--schema", type=int, help="write the match with this schema number (to check that a mismatch is refused)")
    args = ap.parse_args()
    if args.tour:
        args.rounds = 1
    if args.survey:
        args.rounds = 2

    cstrike = args.css / "cstrike"
    sm = cstrike / "addons" / "sourcemod"
    data = sm / "data" / "em2026"
    if not (sm / "scripting" / "spcomp.exe").exists():
        sys.exit("SourceMod is not installed: run tools/css/install.py first")
    compile_plugin(sm)

    match = json.loads(args.match.read_text(encoding="utf-8"))
    if args.map:
        match["maps"] = [{"css": args.map, "em": match["maps"][0].get("em", "")}]
    match["id"] = f"harness-{args.label}-{int(time.time())}"
    match["created"] = int(time.time())
    match["human"] = None
    if args.schema is not None:
        match["schema"] = args.schema
    match["harness"] = {"rounds": args.rounds, "director": args.director == "on", "timescale": args.timescale,
                        "label": args.label, "beams": args.beams, "debug": args.debug, "tour": args.tour, "series": args.series,
                        "survey": args.survey, "combat": args.combat == "on"}
    if args.crowd:
        n = sync_crowd(cstrike)
        print(f"crowd: {n} sound(s) in sound/em2026/crowd")
        match["crowd"] = {"size": 0.85, "home": 0}
    data.mkdir(parents=True, exist_ok=True)
    sync_maps(data)
    telemetry = data / "telemetry" / args.label
    shutil.rmtree(telemetry, ignore_errors=True)
    for stale in ("result.json", "result.json.tmp"):
        (data / stale).unlink(missing_ok=True)
    (data / "match.json").write_text(json.dumps(match, indent=1), encoding="utf-8")
    bots = cstrike / "custom" / "em2026"
    bots.mkdir(parents=True, exist_ok=True)
    (bots / "botprofile.db").write_text(botprofile(match), encoding="utf-8")
    vdf, vdf_off = cstrike / "addons" / "metamod.vdf", cstrike / "addons" / "metamod.vdf.em2026"
    shutil.copy2(vdf_off, vdf)

    pid = launch(args.css, match["maps"][0]["css"])
    timeout = args.timeout or (90 + 1000 / max(1.0, args.timescale) if args.survey else 90 + 560 / max(1.0, args.timescale) if args.tour else 90 + args.rounds * (140 + 20) / max(1.0, args.timescale))
    print(f"game started (PID {pid}); {args.rounds} rounds, director {args.director}, timescale {args.timescale}; waiting up to {timeout:.0f} s")
    start = time.time()
    refused = None
    try:
        while time.time() - start < timeout:
            if (telemetry / "done").exists():
                break
            result_file = data / "result.json"
            if args.schema is not None and result_file.exists():
                try:
                    refused = json.loads(result_file.read_text(encoding="utf-8")).get("error")
                except (json.JSONDecodeError, OSError):
                    refused = None
                if refused:
                    break
            if not running(pid):
                print("the game closed before the run was over")
                break
            time.sleep(3)
        else:
            print("timed out")
        time.sleep(4)
    finally:
        if running(pid):
            kill(pid)
        vdf.unlink(missing_ok=True)
        shutil.rmtree(bots, ignore_errors=True)
        if (data / "result.json").exists() and telemetry.exists():
            shutil.copy2(data / "result.json", telemetry / "result.json")
        for name in ("match.json", "result.json"):
            (data / name).unlink(missing_ok=True)

    if args.schema is not None:
        print(f"refused: {refused}" if refused else "the plugin did not refuse the match")
        sys.exit(0 if refused else 1)
    if args.series:
        sys.exit(series_report(telemetry / "result.json", match))
    if args.survey:
        sys.exit(survey_report(telemetry, data, match["maps"][0]["css"]))
    if args.tour:
        sys.exit(tour_report(telemetry, args))
    rounds = [json.loads(p.read_text(encoding="utf-8")) for p in sorted(telemetry.glob("round_*.json"))]
    if not rounds:
        sys.exit("no round was recorded (see cstrike/addons/sourcemod/logs)")
    result = report(rounds)
    result.update(teams_report(telemetry / "result.json", match))
    result["label"] = args.label
    result["recorded"] = time.strftime("%Y-%m-%d %H:%M")
    print(json.dumps(result, indent=1))
    if args.save:
        METRICS.mkdir(exist_ok=True)
        (METRICS / f"{args.label}.json").write_text(json.dumps(result, indent=1) + "\n", encoding="utf-8")
        print(f"saved: {METRICS / (args.label + '.json')}")
    if args.compare:
        base = METRICS / f"{args.compare}.json"
        if base.exists():
            compare(result, json.loads(base.read_text(encoding="utf-8")))
        else:
            print(f"no saved report {base}")


if __name__ == "__main__":
    main()
