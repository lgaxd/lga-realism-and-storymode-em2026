# Counter-Strike: Source bots: a director on top of the game's own bot

A match played in Counter-Strike: Source needs bots that play like a professional team: positions, roles, strategies, utility and timings from Esports Manager 2026. The game's bot (CCSBot) aims and shoots well but plays as five individuals: they rush together, hold odd spots and keep their grenades. Something has to give them a team's plan.

## Decision

Keep the game's bot and drive it from a SourceMod plugin, in two layers:

- **Macro, a Tactical Director per team** (tools/css/em2026_director.sp): the IGL's strategy for the round, each player's position, rotations, utility and timings, from the match contract (docs/css-match-contract.md) and the map's data.
- **Micro, each bot**: out of a fight, the director moves the bot and points its view through the player command hook (OnPlayerRunCmd), on its own routes over the map's navigation mesh. As soon as the bot sees an enemy, is shot or hears one close, the command goes back to CCSBot, which aims and shoots for a few seconds.
- **Detours (DHooks)** only where no SourceMod API reaches, all in one module with a start-up check, since they break when the game updates. None so far.

## Considered Options

- **NavBot** (GPL-3.0, supports Counter-Strike: Source): a bot written from scratch with more control over every decision, but its combat would have to be adapted to match CCSBot's, its licence binds the plugin, and it is a large dependency to keep up with game updates.
- **Replacing CCSBot's decisions with detours**: the most control, the most fragile; every game update can move the functions.
- **Bot Mimic style recordings**: realistic movement for the first seconds of a round, but fixed: they break on the first contact and know nothing of the plan. Kept as an option for T defaults (milestone M5), never as the base.

## Consequences

- The fighting (aim, reaction, spray, weapon choice) stays CCSBot's, tuned by the bot profiles the mod writes from the players' attributes; milestone M8 adds what the profiles can't express.
- Everything the plugin knows about a map comes from data files (its navigation mesh, places and recorded positions), never from coordinates in the code.
- The bot's own state (what it means to do) is not visible to the plugin; the director keeps its own intention for each bot, and the telemetry measures behaviour from the outside (tools/css/em2026_telemetry.sp).
