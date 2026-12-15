"""Record a map's positions, callouts and grenade lineups in Counter-Strike: Source (M2, M6).

Opens the game on the map with the plugin loaded (sv_cheats on, so noclip works) and no match:
you walk to each spot and record it from the console. When you close the game, the map's file
is copied into tools/css/maps/<map>.json (the repository's copy) and Metamod is switched off
again.

    python tools/css/record.py de_dust2

In the game's console (~):
    em_callout_add Long A                 a callout, at your feet (one inside every callout)
    em_pos_add "A Site Goose" ct A-site Anchor
                                          a position: stand in it, aim where an enemy's head
                                          would appear, then run the command
    em_pos_set "A Site Goose" fallback "A Site Car"
    em_pos_aim "A Site Goose"             aim again from where you stand
    em_pos_goto / em_pos_del / em_pos_list / em_callout_list
    em_map_show                           draws every position and its aim
    em_map_validate                       checks them all
    em_lineup_rec "Xbox smoke" A execute  then throw the grenade: where you stand, your aim, a
                                          jump-throw and where it lands are recorded; the purpose
                                          ("A ...", "B ...", "Mid ...") says which execute uses it
    em_lineup_goto / em_lineup_del / em_lineup_list
    (sv_infinite_ammo 1 and give weapon_smokegrenade help; a lineup thrown again replaces it)
"""
from __future__ import annotations

import argparse
import shutil
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
from harness import DEFAULT_CSS, HERE, compile_plugin, running  # noqa: E402

import subprocess  # noqa: E402

# What each map needs (names, not places: you choose the exact spots). The Esports Manager 2026
# CT Positions of the map come first: each needs at least one position.
CHECKLIST = {
    "de_dust2": {
        "ct": ["AWP: Mid Doors AWP, A Long AWP (from A Site), B Window AWP",
               "A-site: A Site Goose, A Site Car, A Ramp",
               "B-site: B Back Plat, B Car, B Window, B Doors",
               "Short: Short Stairs, Top of Short",
               "Mid: CT Mid, Mid Doors"],
        "t": ["Outside Long, Long Doors, Top Mid, Suicide, Lower Tunnels, Upper Tunnels, Outside B Tunnels"],
        "lineups": ["T: Xbox smoke (Mid), CT smoke and Long cross smoke (A execute), Short flash (A execute), "
                    "B doors smoke and B window smoke (B execute), Tunnels flash over B (B execute)",
                    "CT: Long doors smoke, Upper tunnels smoke, Mid doors smoke (retakes and delays)"],
        "callouts": ["T Spawn, Outside Long, Long Doors, Long A, Pit, A Car, A Site, Goose, A Ramp, Short, Short Stairs, "
                     "CT Spawn, CT Mid, Mid Doors, Xbox, Top Mid, Mid, Suicide, Lower Tunnels, Upper Tunnels, "
                     "B Doors, B Window, B Site, Back Plat, B Car"],
    },
}


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("map")
    ap.add_argument("--css", type=Path, default=DEFAULT_CSS)
    args = ap.parse_args()
    cstrike = args.css / "cstrike"
    sm = cstrike / "addons" / "sourcemod"
    maps = sm / "data" / "em2026" / "maps"
    maps.mkdir(parents=True, exist_ok=True)
    repo = HERE / "maps"
    repo.mkdir(exist_ok=True)
    game_file, repo_file = maps / f"{args.map}.json", repo / f"{args.map}.json"
    if repo_file.exists() and not game_file.exists():
        shutil.copy2(repo_file, game_file)

    compile_plugin(sm)
    # No match file: the plugin only offers the recording commands.
    (sm / "data" / "em2026" / "match.json").unlink(missing_ok=True)
    vdf, vdf_off = cstrike / "addons" / "metamod.vdf", cstrike / "addons" / "metamod.vdf.em2026"
    shutil.copy2(vdf_off, vdf)
    game_args = f"-game cstrike -insecure -novid -nojoy -nohltv -windowed -w 1280 -h 720 +sv_lan 1 +sv_cheats 1 +maxplayers 2 +map {args.map}"
    ps = (f"$p = Start-Process -FilePath '{args.css / 'cstrike_win64.exe'}' -WorkingDirectory '{args.css}' "
          f"-ArgumentList '{game_args}' -PassThru; $p.Id")
    out = subprocess.run(["powershell", "-NoProfile", "-Command", ps], capture_output=True, text=True, stdin=subprocess.DEVNULL)
    pid = int(out.stdout.strip().splitlines()[-1])
    print(__doc__[__doc__.index("In the game's console"):])
    for side, items in CHECKLIST.get(args.map, {}).items():
        print(f"{side}:")
        for item in items:
            print(f"  {item}")
    print(f"\nrecording {args.map} (game PID {pid}); close the game when you are done")
    try:
        while running(pid):
            time.sleep(3)
    finally:
        vdf.unlink(missing_ok=True)
        if game_file.exists():
            shutil.copy2(game_file, repo_file)
            print(f"saved: {repo_file}")


if __name__ == "__main__":
    main()
