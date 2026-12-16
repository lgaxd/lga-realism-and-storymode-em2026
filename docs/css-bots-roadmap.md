# Counter-Strike: Source bots: roadmap

The bots of a match played in Counter-Strike: Source should play like the professional teams they stand for. The game's bot is replaced, outside fights, by a Tactical Director in SourceMod (docs/adr/0009-css-bots-extend-ccsbot.md), built in 13 milestones. A milestone is done only when it passes its checks in the test harness (M0); the vertical slice is one map (de_dust2) before the others.

Principles: map knowledge is data recorded in the game by the user, never coordinates invented in code; every behaviour change is measured with bot-only runs, never judged by eye; only Counter-Strike: Source's mechanics (HE, flashbang, smoke; at most 1 HE, 2 flashes, 1 smoke); no LLM features.

Status: ✅ done · 🧪 built, waiting for its checks · ⏳ waiting for the user's data · ⬜ not started.

| | Milestone | Status |
|---|---|---|
| M0 | Foundation and test loop: harness, telemetry, beams, ADR, CLAUDE.md | ✅ |
| M1 | Match contract EM2026 ↔ CS:S (versioned JSON both ways) | 🧪 |
| M2 | Map as data: positions and lineups found in the game (survey), callouts, validation, tour | 🧪 |
| M3 | Director and movement: intentions, steering, purposeful aim, anti-stuck, sound | 🧪 |
| M4 | CT side: setups in data, positions by role, variation, rotations | 🧪 |
| M5 | T side: defaults, executes, rushes, fakes, spacing for trades, lurk timing | 🧪 |
| M6 | Utility: lineups in data, scripted and reactive, respecting the enemy's | 🧪 |
| M7 | Information and mid-round: no shared vision, delayed callouts, fake reading | ⬜ |
| M8 | Combat from attributes: reaction, accuracy, spray, flick, per-round variance | 🧪 |
| M9 | Round end and economy: post-plant, retakes, saves, team buys | 🧪 |
| M10 | Other maps and calibration | 🧪 |
| M11 | Results back to the save: stats, interrupted matches, Map Familiarity | 🧪 |
| M12 | LAN crowd in both games | 🧪 |

## M0 · Foundation and test loop

- `python tools/css/harness.py` plays N rounds of bots only (listen server in a small window, 3× speed: a dedicated server hibernates without a human), cleans up after itself and reports.
- Telemetry per bot and round (tools/css/em2026_telemetry.sp): seconds standing without an intention, seconds and events of looking at a wall closer than ~1 m, stuck events (2 s of trying to move for under 32 units), distance from the planned spot (CTs, 20 s into the round), utility on target (within 150 units), own team flashed or hurt by HE, trades (killer killed within 5 s), the first death and whether it was traded.
- Beams on the map (`em2026_beams 1`): route, target spot, view; a spectator's hint box shows the followed bot's intention.
- Baseline of the default bots: tools/css/metrics/baseline-dust2.json.

Done when: one command plays 10 rounds and reports (✅), the default bots' report is saved as the baseline, the ADR is written (✅).

## M1 · Match contract

docs/css-match-contract.md: match.json (teams, line-ups, roles, attributes, IGL and style, maps, sides, strategies, the human) and result.json (score per round, K/D, assists, ADR, KAST, clutches, utility), both with a schema number; an example match in tools/css/examples/.

- The end of a map: the game's own end of the match (a `game_end` entity), so every screen shows the final scoreboard and nobody plays a round more; the winner and the score in the chat (three times), the hint box and the centre of the screen; then the next map 10 s later, or back to Esports Manager 2026 after 12 s at the end of the series. The series' next map is set as the game's next level before the match ends (with `mp_chattime` set at once: through the console it was read a frame late, and the game went to its map cycle's next map, de_piranesi, whose rounds were then written over the map just played). A map that is not the series' next one is never played: the plugin changes to it. `harness.py --series` plays a whole series (short maps) and checks result.json.
- The bots' pictures on the scoreboard are their teams' logos: the mod writes them over the game's default bot pictures, and the plugin moves them to the other side at half time and on the next map (`mat_reloadallmaterials`).

Done when: the harness plays the example with every bot named after its player and with its role (✅: the plugin logs the roster check), and a schema change is refused with a clear message.

## M2 · Map as data

tools/css/em2026_mapdata.sp keeps each map's positions, callouts and lineups in `data/em2026/maps/<map>.json`; the repository's copies are in tools/css/maps/, and harness.py and install.py copy them into the game.

The survey finds them in the game, so nobody records a map by hand (`python tools/css/harness.py --survey [--map <map>]`, tools/css/em2026_survey.sp). Two rounds of bots that don't fight:

- Positions: for each site, the three spots that see the Ts' ways in best (300 to 1700 units away, off the Ts' routes, inside the site counting more), as `A-site`/`B-site` with the roles Anchor, Support and Trader; two AWP spots with the longest sight lines down the Ts' routes from the CT half; two mid spots watching the middle route. The tour then sends every CT bot to each one, and a spot fewer than half of them reached is dropped.
- Lineups: per site, the Ts' smoke on the CTs' way in, a smoke cutting the first site position's view of the Ts' way in, a flash over the site and an HE on that position (purpose "A execute", thrown from spots out of the CT positions' sight where there is one), and the CTs' smoke, flash and HE on the Ts' way in ("A hold"); a T smoke on mid. Spots on the routes are tried in the flight model, the best three are thrown for real by bots put there, and a throw is kept only if it went off near its target (~1.1 m for a smoke, ~1.6 m for a flash or HE), with where it really went off.
- Callouts stay the navigation mesh's place names unless some are recorded (they are only names).
- Every position is on the CT half: the CTs walk there (Dijkstra over the mesh from each spawn) in under 70% of the Ts' way, and no two groups share a spot.
- A site is its bomb zone: its middle is the zone's (the func_bomb_target), and the mesh's place of the site counts only within ~11 m of it (more for a big zone). de_train names half the map BombsiteA and BombsiteB, which put the Ts' ways in and the site's middle far from the site.

Measured on de_dust2: 10 positions (3 per site, 2 AWP, 2 mid), the tour 75 of 75 trips; 12 of 13 lineups kept, going off 4 to 59 units from their targets (no T flash over B: no spot near the Ts' routes reaches it). In 10 rounds with them: 46 positions taken from the file, 35 lineups thrown, utility on target 65% (37.5% before); the CTs within ~1 m of their spot at 20 s fell to 64% (96% with the director's own spots nearer the spawn): the survey's AWP and mid spots are further out, fights start on the way, and two ledge spots are missed when a whole team stacks a site.

`python tools/css/record.py <map>` still opens the game for recording extras by hand, prints the commands and the map's checklist, and copies the file into the repository when the game closes.

- Positions: `em_pos_add <name> <ct|t|any> [EM position] [role]` standing in the spot and aiming at the angle it holds; `em_pos_set`, `em_pos_aim`, `em_pos_del`, `em_pos_list`, `em_pos_goto`.
- Callouts: `em_callout_add <name>` at a point inside it; the callout of any spot is the nearest recorded one. Names: docs/css-callouts.md.
- `em_map_validate`: every position on the navigation mesh, reachable from both spawns, looking at something more than ~4 m away; `em_map_show` draws them.
- The director sends a CT to a recorded position of its Esports Manager 2026 position (its role first) before any spot it works out from the mesh.
- The tour (`harness.py --tour`, tools/css/em2026_tour.sp): the bots, not fighting, walk every position of their side and every trip is measured.

Done when: the survey gives de_dust2 positions for every Esports Manager 2026 CT position, and the tour reaches every position with no stuck event.

## M3 · Intentions and movement

tools/css/em2026_move.sp. Every directed bot has an intention (going to its position, holding, rotating, taking map control, waiting for the push, lurking, executing, planting, post-plant, retaking, defusing, fetching the bomb) and is never handed back to the game's AI outside a fight.

- Steering: along its route on the mesh, to the furthest point it can walk to in a straight line (a trace of the player's own 32-unit hull, and floor under the way); jumps only where the mesh marks a jump or over a low obstacle; crouches where the mesh marks it. Every trace keeps the world and static props (boxes, barrels, cars), which come to the trace filter with an index of 0 or below.
- Aim: the view turns at a human speed from the angle the plugin last gave it (the game's bot writes its own look back every frame, so turning from the eye angles never gets anywhere); moving, it pre-aims the furthest point of the route it can see, at head height, and past a near corner keeps looking the way it goes; holding, the position's angle at head height where an enemy would stand (on whatever floor that is), or the most open direction (the angle it was given counting most) when a wall blocks that angle within ~4 m and well short of the point, or the view once turned is a wall within ~3 m.
- Anti-stuck: a jump over a low obstacle where the route goes up (never onto boxes off the mesh), then by turns a step aside and a walk back to the middle of the area it should be in; blocked within ~2 m of its spot, it has arrived (not on a retake or for the bomb); a new route round every area it got stuck at this round when the route stops getting shorter for 2.5 s; after three, it holds where it is. Routes avoid the mesh's jump areas (box hops) unless the floor is much longer, crawls (crouch areas) and gaps narrower than a player (areas under 30 units across, where bots get wedged between de_train's cars), and positions worked out from the mesh are never on a box top or in such a gap. A bot still stuck without moving tries a crouch-jump. The areas a bot gave up getting past are avoided by every route for the rest of the map (a trap the mesh doesn't show). A bot that walked onto a ladder (the routes don't use them) climbs it if its way goes up, else jumps off.
- Hearing: an enemy running (not walking) within ~9 m, out of sight, turns the bot's view to his steps for 1.5 s, holding or moving, so it sees him as he shows; a shot within ~11 m hands the bot to the game's AI for a moment.
- Sound: a T walks (shift) only within ~9 m of a site's way in (~15 m on a slow, silent play); a CT walks in the Ts' half; everyone runs on executes, rotations, retakes, trades and rushes, after the plant, and once fewer than 40 s are left.
- The knife: running a long way (over 8 m left) early in the round (the Ts' first 12 s, the CTs' first 9) or on a rotation, with no enemy within 20 m, the bot runs with the knife out (faster) and takes the gun back before the end of the way, on holding, and in a fight.
- Teammates: one less than ~1 m ahead is passed on the side away from him (the other side if that is a wall); behind one going the same way, the bot slows down.
- Ladders: the routes never climb one; a ladder just ahead (a trace for ladder brushes) is passed along its side, a little away from it, and a bot caught on one jumps off and steps away from its face.
- Climbs: a route never steps up more than a jump between two areas' centres, a ramp's slope allowed for (64 units plus half the distance between the centres): with a flat 64, de_cbble's lower T spawn was cut off by its long ramps, and its bots walked straight into a wall all round.
- Learned steps: a step of a route any bot gets stuck on twice in a map (with no teammate in the way) is avoided by every route from then on, as is one a bot gave up on.
- Crouching only where the mesh marks it (the game's own bot can otherwise keep its crouch for a whole round).
- The bomb: on the execute the carrier goes to the middle of the site's bomb zone (the nav areas inside its func_bomb_target; a place named BombsiteB on the mesh is wider than where the bomb can go down) and the others spread over it; dropped, the nearest T fetches it; carried but short of the zone after the execute, the carrier tries the zone's next area; planted, the CTs go to the bomb and the first there defuses.
- Holding, a bot takes a short silent step aside every 2.5 to 5 s and back the next time (never stock-still), only where the step is clear and on the same floor. A group's meeting spot before an execute counts as reached within ~1.5 m, the spots ~1 m apart along the route.

Done when: idle and wall-staring seconds are down by 90% against the baseline, no stuck event in 20 rounds, and the debug hint matches what the bots do.

## M4 · CT side

- A CT goes first to a position in the map file (the survey's) for its Esports Manager 2026 position (its role first, never a spot a teammate already took); without one, to the spot the director works out from the mesh for the setup (stack, 2-1-2, passive hold, pushes).
- Measured 20 s into the round, out of fights: the share of CTs within ~1 m of their planned spot (93.9% on de_dust2 with the director's own spots; 59% with the survey's spots and the CTs' own lineups, the CTs that throw at the start not back on their spot by 20 s).
- Rotations: the other CTs come to a site when two or more Ts are seen within ~11 m of it, or on what they hear there: a teammate falling (2), the Ts' shots (0.7 a shooter a second) and each T seen (1) add up, fading by half in ~5 s; at 3 two come, at 5 three. A setup that rotates on contact (the tactic's rule) still sends two on the first T seen.

Done when: at least 90% of CTs are on their spot at 20 s (✅ measured), and the setups come from the map file (the survey's positions).

## M5 · T side

- Defaults, splits, contacts, rushes and fakes from the tactic; the group meets before the execute; the lurker comes in from the other side once the site is hit.
- Trades: when a bot dies, up to two teammates within ~9 m (not the AWPer or the lurker, not busy planting, defusing or throwing) run to where it fell, aiming where its killer was, then go back to their order.

Done when: at least 50% of the Ts' entry deaths are traded (measured: 27% of all deaths traded, up from 21% for the game's own bots; the entry still short).

## M6 · Utility

- Lineups are data (tools/css/em2026_mapdata.sp, in the map's file), found by the survey's real throws (M2); by hand, `em_lineup_rec <name> [purpose]` and a throw records the spot, the aim, a jump-throw and where it went off. `em_lineup_list`, `em_lineup_goto`, `em_lineup_del`.
- On an execute each T bot throws the lineups whose purpose names the site ("A ...", "B ..."), smokes first, each lineup once a round: it walks to the exact spot, takes the recorded aim, throws (jumping if it was a jump-throw), and goes back to its order.
- The CTs answer the first contact at a site with their own lineups for it, thrown by the nearest CT bot that has the grenade.
- A fight before the pin is out: the throw is dropped and the gun comes back; with the pin out, the throw is finished first. A grenade the game's own bot would throw onto its team is thrown where it hurts none of them, and one it holds with the pin out for over 1.2 s is let go: a pin is never held on.
- A lineup that goes off more than 4 m from its landing twice in real rounds (a teammate in front, something in the way) is not thrown again on that map.
- On an execute the Ts other than the carrier clear the site: each walks onto one of the spots a CT holds it from (the map's positions, else the director's anchors).
- Without a lineup the bot throws by eye: it simulates the flight (Counter-Strike: Source's throw speed, 0.4 gravity, 45% bounce, the 1.5 s fuse of flashes and HEs) for every angle and takes the one that goes off nearest the target.

Done when: with the survey's lineups, at least 90% of scripted grenades go off within ~1.5 m of their target and no team flash or HE hits its own side more than once in 20 rounds.

## M8 · Combat from attributes

Counter-Strike: Source's bot profile only reads Skill, Aggression, ReactionTime, AttackDelay and Teamwork; the mod writes them from the attributes. tools/css/em2026_combat.sp does the rest on a fighting bot's command (`em2026_combat 0` turns it off, `harness.py --combat off` compares):

- the rating it fights with: its attribute for the weapon in its hands (rifle, AWP, pistol) with its skill, plus the round's form (a small random swing), less fatigue (a second match on the day) and pressure (a clutch, the match point or overtime weigh on a low stress resistance; the clutch attribute helps in a clutch);
- where it aims: CCSBot goes for the head every time; each new enemy is a head aim (20–50% with the rating, ~10% with a sniper rifle) or a chest aim;
- the flick: the aim starts some units off that spot (more far away and with a low rating) and settles in 0.1–0.3 s; a small shake of the hand and a lag behind a moving enemy stay on top, so many first bullets miss or hit the body;
- reaction: no shot for ~0.15–0.3 s after seeing an enemy, longer tired or under pressure; an enemy seen in the last second (back from behind a box, or the bot looking from one enemy to another) keeps the fight going, and a new one in the middle of a fight takes only a flick (0.06–0.14 s): before, each change of target started the reaction over, and a bot facing two enemies could hold its fire for good;
- spray: past the third bullet the aim drifts, less with a better rating.

The view is set directly (CCSBot locks its own every frame, so a command's angles alone are ignored: before this, only the reaction delay had any effect), only while CCSBot looks at the same enemy, and never fed back into its aim.

The harness measures the aim: accuracy, head hits, headshot kills, the bullets each rifle kill took over the fight (one, two or three, four or more), the time from seeing an enemy to the first damage and to the kill, and from the first shot to the kill, and the ignored sightings (an enemy in plain view for 1.5 s without a shot, each one logged with the bot's state). On de_dust2 (10 rounds):

| | CCSBot | Now | Professionals |
|---|---|---|---|
| Headshot kills | 78% | 48% | ~50–60% (majors) |
| Rifle kills with one bullet | — | 23% | |
| Rifle kills with four or more | — | 30% | |
| Accuracy (hits per shot) | 25% | 32% | |
| Seeing to first damage | 0.64 s | 0.55 s | ~0.4–0.6 s for the best |
| Seeing to the kill | 0.95 s | 0.97 s | | tools/css/examples/match_dust2_spread.json (a strong team against a weak one) is the check.

Done when: on the strong-against-weak match the strong side wins most rounds and its K/D is clearly higher with combat on, and the gap is smaller with `--combat off`.

## M9 · Round end and economy

- Plant: the carrier plants inside the bomb zone; got to its spot outside the zone, out of the zone while planting, or no plant after 6 s, it moves on to the next spot. The combat module never releases the button while it plants (a release starts the plant again).
- Post-plant (tools/css/em2026_bomb.sp): the Ts hold the site from cover watching the CTs' way in, and those within ~22 m run at the bomb when they hear a defuse. One CT defuses (the nearest bot, a kit counting as 4 m nearer) while the others cover him from the site's positions nearest the bomb, watching the Ts' ways in; if he dies the next takes over. Every other cover CT comes in through one of the Ts' ways into the site when he can get there without crossing the site and the walk is at most 1.6 times the direct one: the site is taken back from two sides. A T who can see a defuser within ~20 m notices him wherever he looks, turns to him and fires even if the game's own bot would not. Nobody waits for the blast: a T leaves when what is left of the timer is what he needs to get 1500 units away, a CT too when the defuse can't be done in time.
- Measured on de_inferno (10 rounds): no death in the blast, never three CTs on the bomb at once.
- Economy: each team's buy (eco, force, semi, full) follows its money and the tactic; grenades by role.

## M10 · Other maps

Every map the mod plays has been surveyed (tools/css/maps/), positions kept / lineups kept:

| Map | Positions | Lineups |
|---|---|---|
| de_dust2 | 10 | 13 |
| de_inferno | 10 | 13 |
| de_nuke | 6 | 10 |
| de_aztec | 7 | 12 |
| de_dust | 6 | 10 |
| de_port | 6 | 8 |
| de_cbble | 6 | 4 |
| de_tides | 4 | 6 |
| de_train | 5 | 9 |

de_train was the hard one: its mesh names half the map after the sites, its B lanes between the cars are narrower than a player, and a few of its drops can't be walked. With the site at its bomb zone, those gaps avoided and the bots learning the steps they give up on, the tour reached 32 of 35 trips (17 of 60 before) and 10 rounds went from 34 stuck events to 16, 1.7 to 0.8 s standing without an intention per bot and round, and 50% to 73% of the CTs on their spot at 20 s. Its lineups on the B site itself and mid aren't found yet. The mesh's ladders are still not routes (de_train has 41, mostly on its cars; de_nuke 5; the sites are reachable without them).

Open: de_tides keeps only 4 positions (one on A) and no lineup on its sites yet.

## M11 · Results back to the save

Features/CsSource.cs reads result.json: the maps finished decide the series; each map keeps its real score; each player's kills, deaths, assists, headshots, damage and KAST rounds replace the simulated ones (and so feed the ratings that the Performance Slump reads). A map really played grows the players' Map Familiarity on top of the usual growth, more for a good ADR. A series stopped half-way counts only its finished maps; with none, the match is still to be played. A plugin with another schema is refused with a message.

## M12 · LAN crowd

At a LAN (the mod's LanCrowd: a big event, a home side), the match file carries `crowd` {size, home} and the mod copies its crowd sounds to `cstrike/sound/em2026/crowd/<kind>/`. tools/css/em2026_crowd.sp plays them to the humans in the server: an ambience bed that grows with the crowd's size, an "ooh" at the plant, cheers for a triple kill, a roar for a four or more or a won clutch, tension in a clutch, applause at the round's end (louder for the home side). `em2026_crowd 0` turns it off, `em2026_crowd_volume` sets its level; `harness.py --crowd` tests the loading.

## Measures (de_dust2, 20 rounds, against the game's own bots)

| | Game's bots | Director |
|---|---|---|
| Idle seconds per bot and round | 9.11 | 0.98 |
| Wall-staring seconds per bot and round | 0.91 | 0.17 |
| Stuck events (per 20 rounds) | 10 | 29 |
| CT on its spot at 20 s | | 95.8% |
| Deaths traded | 20.9% | 26.6% |
| T rounds won | 6 / 10 | 15 / 20 |
| Bombs planted | 7 / 10 | 17 / 20 |
| Own team hurt by an HE | 1 / 10 rounds | 0 / 20 rounds |
| Grenades by eye within 1.5 m of their target | | 38–75% (no lineups recorded yet) |

Runs of 20 rounds vary: stuck events went from 14 to 60 between runs while the code changed little; most come from one or two rounds where a CT retaking or rotating loops on the same passage (around 500 2340 and 1056 2340 on de_dust2's A side). Still open for M3.

M8 on tools/css/examples/match_dust2_spread.json (10 rounds): combat on, the strong side wins 9–1 with K/D 2.67 against 0.38; combat off, 7–3 with 2.05 against 0.49.

The tour (`--tour`, 150 trips over the director's spots): 97–99% reached, no stuck event.
