# Realism Overhaul & Story Mode for Esports Manager 2026

Two mods for Esports Manager 2026, in one plugin:

- **Realism Overhaul** makes the base game play more like professional CS2, and gives the CEO a career and a life of their own.
- **Story Mode** starts a career at a historical date, from the first CS tournaments in 2000 onward, and follows real history from there.

> **Status: active development.** Most features are verified in-game; the table says which are not yet. Expect breaking changes, and back up your saves.

Not affiliated with or endorsed by the game's developer.

## Features

✅ verified in-game · 🧪 built, not yet verified in-game

### Squad, matches and competition

| Feature | Status |
|---|---|
| **Overage Player:** an Academy may hold one player older than 23 (sign, refuse, move down); AI Academies sometimes keep one who aged out | ✅ |
| Register for a tournament while playing another; overlapping tournaments (at most 2, never 2 LANs), Double Match Days with fatigue | ✅ |
| Academy matches stop the calendar like Main Roster matches (watch or simulate) | ✅ |
| Retired players: 'Hire as coach' button, Comeback within 5 years (skills decay with time away) | ✅ |
| Former-player coach as Emergency Sub (instead of a forfeit) | 🧪 |
| Realistic Roles (Entry, Trader, Support, Lurker, AWPer, Anchor) with Role Balance in matches; CT Positions per map | ✅ |
| Map Familiarity and CT/T Side Bias (Maps panel on the profile) | ✅ |
| Coach Roster Suggestions when a player is in a Performance Slump | ✅ |
| Subregions and Regional Tournaments | ✅ |
| VRS invites from Valve's published Regional Standings formula, with a VRS view of the statistics table | ✅ |
| Round Swing on scoreboards, match history and the player's career stats | ✅ |
| Spoken languages (by %) drive Language Cohesion; players learn the language of a three-player core; AI clubs prefer players who speak their language | ✅ |
| Player relationships: rare Duos and Rivals that grow over months together | ✅ |
| Watched matches give Team Bond, a Coach Reading and a Video Review; simulated scrims; the IGL fills every map's playbook | ✅ |
| A live esports crowd at LAN matches (CC0 recordings fetched by `tools/crowd/fetch_crowd.py`) | ✅ |
| **Discipline:** rare bans (cheating, match-fixing, misconduct, doping), Permanent Leaves (injury, burnout, studies, family) and military service; never deaths | 🧪 |
| **Play in Counter-Strike: Source:** a button on the pre-match screen starts the match in CS:Source as the player you pick, against very hard bots named after the real players, with their team's logo as their picture (aim, reaction, aggression and buys from their attributes and roles). The bots play the teams' game plans: each CT goes to his CT Position on the map, the Ts play their strategy's tactics for the buy (rushes, defaults, splits, fakes, lurks, contact plays) with smokes, pop-flashes and a planned plant, and the economy is the team's (pistol, full, semi, force, eco). Out of fights every bot always has an intention (holding an angle, taking map control, executing, trading, retaking...), walks silently near the enemy, pre-aims corners and never stands stuck; in fights it aims, reacts and sprays by its attributes, its form on the day, fatigue and pressure. Each map's positions and grenade lineups are found in the game by the bots themselves (`python tools/css/harness.py --survey --map de_dust2`: they walk every spot and throw every lineup, and only what works is kept). MR12 (the era's MR15 with the `CsSourceEraRules` flag), half-time switch, overtime, the whole series; the maps you finish count, with their real scores and K/D. Set up once with `python tools/css/install.py` | 🧪 |

### The club and its money

| Feature | Status |
|---|---|
| Sponsor tiers ask for a club of their size (ranking, results), and say what they ask | ✅ |
| Bank loans against the club's income, repaid on the 1st; missed installments and defaults have consequences | ✅ |
| **Brand:** the starters' PR sets a Pay Band that multiplies sponsor income; the club's fans (from PR, ranking, results and the era) bring store and stream income, make players keener to sign and move the board; titles raise PR | 🧪 |
| **Headlines:** big news (top-20 bans, game versions, map pool changes, scandals, a loan default) comes on screen in a window on its day, not only as an email | 🧪 |

### The CEO

| Feature | Status |
|---|---|
| **CEO career:** the board reviews you every month and can fire you; other clubs can hire you | ✅ |
| **Personal life:** the CEO's own wallet, salary, bills, health and working hours, a cut of prize money, and about 470 life events across the eras | ✅ |
| **Businesses:** a LAN house, a peripherals brand, a gaming school and more, bought with the CEO's own money | ✅ |
| **Reputation:** Integrity and Fraud Watch; shady sponsors of each era (bingo halls, skins gambling, crypto, offshore bookmakers...) and their collapses | 🧪 |
| **Player loyalty:** every player has a backstory; dropping or selling an original, a veteran or one who took a pay cut costs integrity, and a mercenary CEO finds players less willing to sign | 🧪 |
| **Press day:** what you promise sponsors before a big event is held against the result | 🧪 |

### Story Mode

| Feature | Status |
|---|---|
| Start at historical dates from 2000 (a Story Mode panel on the Database screen), with era-accurate teams, rosters, rankings, logos and photos | ✅ |
| The real tournament calendar (every S/A/B/C event, with real prize money) until the present | ✅ |
| Game Updates on their real dates: game versions (1.6 → CS:GO → CS2), map pools and reworks, balance patches that change what counts in a match | ✅ |
| Real players debut on their real dates; the invented clans of 2000–2001 break up in 2002 | ✅ |
| The big organizations buy the good players: clans lose their stars to them, whole lineups are picked up, and some organizations spend badly for years | 🧪 |
| After the last year of history, invented events of the same kinds keep the career going | ✅ |
| Bans in force on the start date: Valve-banned players sit out every Major until the ban ends, and signing a player with a ban on record costs integrity (a match-fixer also draws the Fraud Watch) | 🧪 |

Story Mode start packs are built locally with [tools/storydata/](tools/storydata/) (`snapshot.py --install`) from archived pages; the raw cache, logos and photos stay on your machine and are never committed.

Terms are defined in [GLOSSARY.md](GLOSSARY.md); design decisions are in [docs/adr/](docs/adr/). Every feature has its own switch in the configuration file.

## Requirements

- Esports Manager 2026 on Windows (tested on the build using Unity 6000.5.10f1).
- [BepInEx 6 Bleeding Edge build #785](https://builds.bepinex.dev/projects/bepinex_be), Unity IL2CPP x64.
- A patched Cpp2IL and a patched Il2CppInterop, because no official BepInEx build supports this game's Unity version (6000.5, IL2CPP metadata v107) yet. See [Patched Cpp2IL](#patched-cpp2il) and [Patched Il2CppInterop](#patched-il2cppinterop).

> Install BepInEx only from the official build server. Do not use third-party repacks: one repack for this game was quarantined by Nexus Mods for containing a trojan (November 2026).

## Installation

1. **Back up your saves:** `%USERPROFILE%\AppData\LocalLow\NeuronaGames\EsportsManager\Save`.
2. Download `BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.785+6abdba4.zip` from the [official build server](https://builds.bepinex.dev/projects/bepinex_be/785/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.785%2B6abdba4.zip) and extract it into the game folder (the one with `EsportsManager.exe`).
3. Build the patched Cpp2IL and the patched Il2CppInterop, and copy their DLLs into `BepInEx\core` (see below).
4. Launch the game once and wait for the main menu. The first launch generates interop assemblies and takes a few minutes.
5. Build the mod (see [Building](#building)) and copy `RealismOverhaul.dll` to `BepInEx\plugins\RealismOverhaul\`.

To uninstall, delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `changelog.txt`, and the `BepInEx` and `dotnet` folders from the game folder.

### Patched Cpp2IL

The patches in [patches/cpp2il-v107-backport/](patches/cpp2il-v107-backport/) add metadata v107 support to the exact Cpp2IL version that BepInEx #785 ships. The reasons are in [ADR 0001](docs/adr/0001-bepinex-plugin-plus-emdb-data.md).

Run from the folder that contains this repository (`<this-repo>` below):

```sh
git clone https://github.com/SamboyCoding/Cpp2IL.git
cd Cpp2IL
git checkout -b backport-v107 558ddd9
git am ../<this-repo>/patches/cpp2il-v107-backport/*.patch
dotnet build Cpp2IL.Core/Cpp2IL.Core.csproj -c Release -f netstandard2.0 -o out
```

Copy `Cpp2IL.Core.dll`, `LibCpp2IL.dll`, `StableNameDotNet.dll` and `WasmDisassembler.dll` from `out` into `BepInEx\core`, replacing the originals. Patch `0004` points `global.json` at .NET SDK 10.0.400; edit it if you use a different SDK.

### Patched Il2CppInterop

Il2CppInterop 1.5.3 (bundled with BepInEx #785) lacks Unity 6000.5's native struct layouts, which breaks class injection. The patch in [patches/il2cppinterop-6000.5/](patches/il2cppinterop-6000.5/) adds them, ported from [ds5678/Il2CppInterop](https://github.com/ds5678/Il2CppInterop).

```sh
git clone https://github.com/BepInEx/Il2CppInterop.git
cd Il2CppInterop
git checkout -b em2026 dbda1cb
git am ../<this-repo>/patches/il2cppinterop-6000.5/*.patch
dotnet build Il2CppInterop.Runtime/Il2CppInterop.Runtime.csproj -c Release -o out
```

Copy `Il2CppInterop.Runtime.dll` from `out` into `BepInEx\core`, replacing the original. On startup the mod logs `[SelfTest] class injection OK` when this works.

## Building

Requires the .NET SDK (6.0 or later) and a game folder where BepInEx has already generated its interop assemblies.

```sh
cd src/RealismOverhaul
dotnet build -c Release -p:Deploy=true
```

`Deploy=true` copies the DLL into the game's `BepInEx\plugins\RealismOverhaul\` folder. If the game is not in the default Steam location, add `-p:GameDir="<path to game folder>"`.

## Performance

The game ships with no frame-rate cap and vSync off, and keeps running in the background. The mod caps it at 60 FPS while focused (`ForegroundFpsCap`) and 10 FPS while unfocused or minimized (`BackgroundFps`), in `[Performance]`.

## Configuration

After the first launch with the mod, edit `BepInEx\config\lga.esportsmanager2026.realismoverhaul.cfg`. Every feature has its own on/off switch, plus tuning values such as `AiOverageRetentionChance` and `DisciplineRate`. The `[Debug]` section has switches that trigger a feature once to try it (`CeoTestFiring`, `DisciplineTest`) and then turn themselves off.

## Developer tools

- [tools/CodeMap](tools/CodeMap/): dumps type and member signatures from the game's assemblies.
- [tools/Disasm](tools/Disasm/): statically disassembles an IL2CPP method from `GameAssembly.dll` and names its call targets. Useful when a rule is compiled into native code and has no constant to change.

Both only read files. Their output is derived from the game and is not committed.

- [tools/css](tools/css/): the Counter-Strike: Source match server (a SourceMod plugin) and its installer, which downloads Metamod:Source and SourceMod into the game folder. `em2026_director.sp` makes the bots play the plans, on the maps' navigation meshes (`navdata.py` reads them from the game's files; `em2026_debug 1` logs its decisions); `em2026_move.sp` moves and aims them, `em2026_combat.sp` fights by the attributes. `harness.py` plays bot-only test runs and measures them against a baseline (tools/css/metrics/); `harness.py --survey` finds a map's positions and lineups in the game (tools/css/maps/), `record.py` opens a map to add some by hand. The plan is [docs/css-bots-roadmap.md](docs/css-bots-roadmap.md), the files exchanged with the mod [docs/css-match-contract.md](docs/css-match-contract.md). Metamod is switched on only while a match from the mod runs (`cstrike_win64.exe`, offline, `-insecure`).

## Credits

- [BepInEx](https://github.com/BepInEx/BepInEx), [Il2CppInterop](https://github.com/BepInEx/Il2CppInterop) and [HarmonyX](https://github.com/BepInEx/HarmonyX). The Unity 6000.5 struct layouts come from [ds5678/Il2CppInterop](https://github.com/ds5678/Il2CppInterop).
- [Cpp2IL](https://github.com/SamboyCoding/Cpp2IL) by Samboy063 and contributors (MIT). The backport patches are their work, applied to an older version.
- [Iced](https://github.com/icedland/iced), the x86 disassembler used by `tools/Disasm`.

## License

[MIT](LICENSE).
