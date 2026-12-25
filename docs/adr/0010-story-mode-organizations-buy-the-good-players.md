# Story Mode: the organizations buy the good players

In a career started in 2000 and played to 2007, 14 of the 20 strongest teams were clans no one remembers, while fnatic, NiP and ALTERNATE aTTaX sat at the bottom. The game's market follows results only: whoever wins has the ranking, the money and the players' interest. A clan that got strong early stays on top, and an organization founded on its real day with a weak five never gets anywhere. In real life the stars of a clan are bought by an organization with money, and some organizations spend for years on players who never perform.

## Decision

- **Org Stature**: each real team has a size from 0 to 100 for each year, from its real results (tools/storydata/orgs.py, story/orgs.json). From 35 up it is an organization, under that a clan. A team history does not know is a clan.
- **Clans cannot sign the best players**: those at or above the level of the last player the organizations have room for (five each). The game's own AI negotiation says no, and the players that complete a clan's five stay under that level.
- **Organizations look for something better every week**, each on its own weekday: a **Lineup Pickup** (all five starters of a smaller team, with its ranking, at most once a year, with a news email) or one player for the weakest place. The bigger the Stature, the more often. They buy from teams at least 15 points smaller, inside their Subregion (inside their Region from 2015).
- **Scouting Eye**: how well an organization chooses, drawn for each one every four years: bad (a quarter), fair (a third), good (the rest). A bad eye knows few players, is wrong about them and about its own, and spends all the same.
- **The player's clubs are left alone**, as buyer and as seller; he meets the new market through his rivals.

## Considered Options

- **Giving each organization the players it really had**: plays history for the player (ADR 0002). Stature gives an organization its means, not its players.
- **More money for organizations, and the game's market does the rest**: the AI's interest follows the ranking before the budget; the clans would still win.
- **Making clans break up**: real teams never do in a career (ADR 0007).
- **The eye drawn once for the whole career**: an organization would be bad for thirty years. Drawn every year, none stays bad long enough to be known for it.

## Consequences

- It works in careers already under way: Stature is read by name and date, nothing has to be in the save but the dates of the pickups (sidecar section "orgs").
- A clan can still have a great year: its players are bought over months, not on the day they get good.
- After history ends the Statures of 2026 stay for good.
- The flag OrgMarket turns it off.
