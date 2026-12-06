# Watching a match is worth it

Watching a match in the match scene took ten times longer than simulating it and gave nothing more: the result was the same either way. The player should have a reason to watch: rewards that grow over a career, without making watching compulsory, and a LAN that sounds like one.

## Decision

- **Watched Match**: an official match of the player's own club (any of his teams) played in the match scene to the end. Its rounds are read from the scene's own match recorder, which simulated matches never use; leaving half way (the game finishes the abandoned map) or watching fewer than 8 rounds gives nothing. Scrims never count. One email from the coach reports what the match gave.
- **Team Bond**: every player who played a Watched Match gains 2 bond, +2 for a win, +1 a clutch won (up to 3), +2 for a comeback from 5 rounds down (at most 8 a match, 100 in all). It fades by 0.1 a day, and a player who changes clubs starts again from zero. The five's average makes them up to 3% stronger in every match, watched (through the scene's attribute multiplier, the way home advantage works) or simulated (through MatchPower).
- **Coach Reading**: the head coach gains 1 experience a Watched Match (2 for a final or semi-final), and levels at 3, 8, 15, 25 and 40. Each level makes the club's simulated matches 0.5% stronger, the coach already knowing how the team plays, and raises his lowest coaching attribute, so he trains better too. It belongs to the coach: a new coach starts again.
- **Video Review**: from each Watched Match, up to two players (the biggest mistakes, one each): clutches lost (Clutch), dying first in at least one round in eight (Skill), falling in two or more lost pistol rounds (Pistol). For 7 days that attribute trains 1.5 times as fast for him, when it is in his training plan.
- **LAN Crowd**: watching a LAN match plays a crowd of CC0 recordings (tools/crowd/fetch_crowd.py, hand-picked sports crowds; kept on the machine, never in the repository): an ambience of two takes crossfading from random points, swelling with kills, the score and the event's tier; cheers for multi-kills, an "ooh" for a planted bomb, a tension layer in a clutch with every kill louder, a roar and applause for a clutch, a 4k or an ace; round wins louder for the home team (the game's home advantage) and at match point and overtime, polite applause for visitors. Each kind is drawn avoiding the last ones played, with random pitch, volume and delay. It follows the game's effects volume and pauses with the match.

## Considered Options

- **Live decisions in key moments** (timeouts, buys) for watchers: the most interactive, but it changes the match scene itself; left for later.
- **Bonuses to player attributes for being watched**: a reward for nothing the player did, and it would make watching compulsory.
- **Scouting the opponent while watching**: useful only against teams met again, and the game has no store for it.
- **The game's own match sounds for the crowd**: it has none for crowds.

## Consequences

- The rewards are small on purpose (3% and 2.5% at most): a career that simulates everything is not punished, one that watches gets a slowly growing edge.
- The coach's attribute rises are permanent; Team Bond and the Video Review fade.
- With no sounds installed the crowd stays silent; the rest works without them.
