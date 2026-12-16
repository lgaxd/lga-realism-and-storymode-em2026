# CLAUDE.md

Mods for Esports Manager 2026: a BepInEx IL2CPP plugin (src/RealismOverhaul) and the tools around it. Domain words are in GLOSSARY.md, decisions in docs/adr/.

## Working rules

- Talk to the user in Brazilian Portuguese; code, docs and commit messages in English.
- Commit and push only after the user has checked the change in the game, or says to.
- Never commit the CPL/Top Players .txt files at the root, tools/keep_awake.ps1, logos, photos, sounds or caches.
- Never run `python -` (a script on stdin) in the shell: it hangs. Write the script to a file and run `python -I file </dev/null`.
- Never start the games from bash directly: a child of the shell dies with it. Use PowerShell `Start-Process` (tools/css/harness.py does).

## The mod

- Build and install into the game: `cd src/RealismOverhaul && dotnet build -c Release -p:Deploy=true` (the game must be closed: `tasklist | grep -i esports`).
- The game's log is new-log.txt at the repository root (the user refreshes it); BepInEx's own is in the game folder.

## Counter-Strike: Source bots (tools/css)

The match server is a SourceMod plugin; the plan for its bots is docs/css-bots-roadmap.md (milestones M0 to M12), the architecture docs/adr/0009-css-bots-extend-ccsbot.md, the file contract with the mod docs/css-match-contract.md.

- Files: `em2026.sp` (the match: rules, sides, overtime, result.json), `em2026_json.sp` (JSON into KeyValues), `em2026_stats.sp` (K/D, KAST, clutches, utility, trades), `em2026_director.sp` (the Tactical Director: navigation mesh, routes, the round's plan, intentions), `em2026_move.sp` (each bot's movement and aim out of fights, anti-stuck), `em2026_combat.sp` (aim, reaction and spray from the attributes, `em2026_combat 0` to compare), `em2026_mapdata.sp` (positions, callouts and grenade lineups: the map file), `em2026_tour.sp` (the bots walk every position), `em2026_survey.sp` (finds a map's positions and lineups in the game), `em2026_bomb.sp` (after the plant: one defuser and his cover, swings on the defuse, running from the blast), `em2026_crowd.sp` (the LAN crowd's sounds, `em2026_crowd 0` to mute), `em2026_telemetry.sp` (behaviour metrics), `em2026_debug.sp` (beams on the map, `em2026_beams 1`).
- A global must be declared before the file that uses it is included; functions can come in any order. State shared by several files lives in em2026.sp or em2026_director.sp.
- Build: SourceMod's compiler, `spcomp.exe em2026.sp` in `cstrike/addons/sourcemod/scripting` (harness.py and install.py copy every .sp there and compile).
- Install (once, and after changing the plugin for the user): `python tools/css/install.py` (Metamod, SourceMod, the plugin, the maps' navigation data via navdata.py).
- Test loop, never by eye: `python tools/css/harness.py --rounds 10 --label <name> [--director off] [--combat off] [--match tools/css/examples/<file>.json] [--crowd] [--debug] [--beams] [--save] [--compare baseline-dust2]`. It starts the game in a small window (a dedicated server hibernates without a human), plays the rounds with bots only at 3× speed, cleans up, and prints the metrics. `--tour` instead walks the bots over every position without fighting (movement and map data); `--series --rounds 99 --timeout 1500` with a match file of several short maps plays the whole series (map ends, map changes) and checks result.json. Runs over ~10 minutes (20 rounds) must be started detached (PowerShell `Start-Process`, output to a file), never as a Bash background task, which is killed at 600 s and leaves the game open. Baselines live in tools/css/metrics/.
- A map's data: `python tools/css/harness.py --survey [--map <map>]` finds the positions and lineups in the game (the user does not record by hand); `record.py <map>` is only for hand-made extras. The files land in tools/css/maps/; harness.py and install.py copy them into the game.
- Navigation data: `python tools/css/navdata.py` regenerates `data/em2026/nav/*.txt` from the game's .nav files (install.py runs it). Area flags: 1 crouch, 2 jump, 8 no jump; the hiding spots' own flags are different.
- Logs: `cstrike/addons/sourcemod/logs/L<date>.log` (the plugin's `[EM2026]` and, with em2026_debug 1, `[director]` lines) and `errors_<date>.log`; telemetry per round in `cstrike/addons/sourcemod/data/em2026/telemetry/<label>/`.
- Counter-Strike: Source is at `C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Source`; everything runs 64-bit (`cstrike_win64.exe`, Metamod `addons/metamod/bin/win64/server`).
- Map knowledge is data, never code: positions, angles and lineups come from the game (the survey, or a recording); never write coordinates by hand. Callout names: docs/css-callouts.md.
- Only Counter-Strike: Source's mechanics: HE, flashbang and smoke (at most 1 HE, 2 flashes, 1 smoke each); no molotov, decoy or CS:GO/CS2 weapons. No LLM features.
