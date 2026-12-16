# The match contract: Esports Manager 2026 ↔ Counter-Strike: Source

The mod (src/RealismOverhaul/Features/CsSource.cs) and the SourceMod plugin (tools/css/em2026.sp) talk through two JSON files in `cstrike/addons/sourcemod/data/em2026/`, so either side can change without the other as long as the schema holds. Both carry `"schema": 1`; a file with another number is refused with a message saying which side to update, and the plugin answers it with a `result.json` holding an `"error"`.

An example match to test with, without Esports Manager 2026: [tools/css/examples/match_dust2.json](../tools/css/examples/match_dust2.json) (`python tools/css/harness.py` plays it).

## match.json (written by the mod)

| Key | What it holds |
|---|---|
| `schema` | 1 |
| `id` | the series, unique; result.json echoes it |
| `created` | Unix time; a file older than 12 hours is ignored |
| `rules` | `maxrounds` (24 = MR12), `otrounds`, `startmoney`, `otmoney`, `freezetime` (s), `roundtime` (min), `c4timer` (s) |
| `winsneeded` | maps to win the series |
| `startside` | `t` or `ct`: team 0's side on the first map (sides alternate map by map) |
| `human` | `{"team": 0 or 1, "name": "<player>"}` the player the CEO controls; `null` for bots only |
| `maps` | `[{"css": "de_dust2", "em": "dust"}]` the series' maps in Counter-Strike: Source and their Esports Manager 2026 ids |
| `teams` | two teams (0 and 1), below |
| `crowd` | only for a LAN: `{"size": 0 to 1, "home": 0, 1 or -1}` the crowd's size (the event's tier) and the home team; the sounds are in the game's sound/em2026/crowd/ (optional key: schema 1 still) |
| `harness` | only in test runs: `rounds`, `director`, `combat`, `timescale`, `label`, `beams`, `debug`, `tour` |

A team: `name`, `igl` (a player's name), `style` (`aggressive`, `defensive` or `control`: the IGL's style), `players` and `plans`.

A player: `name` (the bot's name, unique in the match), `role` (Entry, Trader, Support, Lurker, AWPer, Anchor) and `attributes`, each from 0 to 1: `skill`, `reaction`, `rifle`, `awp`, `pistol`, `grenades`, `clutch`, `teamwork`, `creativity`, `tactic`, `vision`, `stress` (stress resistance), and `fatigue` (0 rested; a Double Match Day's penalty).

`plans` has one entry per map of the series, in order: `ctpos` (player name → CT Position, e.g. `A-site`, `AWP`, `Mid`), `familiarity` (player name → Map Familiarity, 0 to 1), and `t` and `ct`: the strategy (`strategy`, its name) with its tactics for each buy: `pistol`, `full`, `semi`, `force`, `eco`. A tactic is `{"name", "start": ["toA" | "toB" | "toAB" | "customStart"], "rules": [...]}`, with Esports Manager 2026's rule names (`early_t_rushA`, `mid_ct_stackB`, `basic_t_lurkPlay`...).

## The bots' pictures (written by the mod, optional)

A bot has no Steam picture, so the game shows its side's default one. The mod writes each team's logo, as the pre-match screen shows it, as a 64×64 texture into `cstrike/custom/em2026/materials/vgui/`: `em2026_team0_64.vtf` and `em2026_team1_64.vtf`, and the same logos as `avatar_default_64.vtf` (the CTs' picture) and `avatar_default-t_64.vtf` (the Ts') for the first map's sides (`startside`). When the sides change (half time, the next map) the plugin copies the team files over the side files and reloads the textures. Without the team files (a test run) the bots keep the game's pictures.

## result.json (written by the plugin after every round)

| Key | What it holds |
|---|---|
| `schema` | 1 |
| `id` | match.json's |
| `error` | only when the match could not be played (a schema mismatch) |
| `maps` | the maps started so far, below |
| `end` | true once the series is over |

A map: `index`, `map`, `score` ([team 0, team 1]), `done`, `rounds` (`[{"winner": 0 or 1, "reason": <the game's round end reason>}]`) and `players`: `name`, `team`, `kills`, `deaths`, `assists` (41+ damage to an enemy a teammate killed), `headshots`, `damage`, `rounds`, `adr`, `kast` (% of rounds with a kill, an assist, survived or traded within 5 s), `clutches_won`, `clutches_played` (the last of the team alive against one or more) and `utility` (`he`, `flash`, `smoke` thrown, `he_damage`, `enemies_flashed`).
