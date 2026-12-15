# Counter-Strike: Source callouts

The names the bots, the debug output and the map files (`tools/css/maps/<map>.json`) use for places on a map. They are only names. Where each one is on the map is data that the user records in the game (`python tools/css/record.py <map>`, then `em_callout_add <name>` standing there). Nobody types coordinates by hand.

The navigation mesh has its own place names (`place` lines in `data/em2026/nav/<map>.txt`), but they are coarse: de_dust2 has nine. A recorded callout is a point. The callout of any spot on the map is the nearest recorded one (`CalloutAt` in em2026_mapdata.sp).

## Esports Manager 2026's CT positions

The game gives each CT one of the following positions per map. A recorded position (`em_pos_add <name> ct <em>`) answers to it, and a bot is sent to the positions recorded under its own.

| Map | Positions |
|---|---|
| de_dust2 | AWP, A-site, B-site, Short, Mid |

## de_dust2

Written as in the commands: one word per callout, words joined by `_` (`em_callout_add Long_Doors`). The debug output shows them with spaces.

| Callout | Where | Nav place |
|---|---|---|
| T_Spawn | Terrorist spawn | TSpawn |
| Outside_Long | Between T spawn and the long doors | Side |
| Long_Doors | The double doors to Long A | DoubleDoors |
| Long_A | The long corridor to A | Side |
| Pit | The drop at the end of Long A | Side |
| A_Car | The car on Long A, before the site | Side |
| A_Site | Bombsite A | BombsiteA |
| Goose | The corner at the back of A site | BombsiteA |
| A_Ramp | The ramp from Long A up to the site | BombsiteA |
| Short | Catwalk, from mid to A | Middle |
| Short_Stairs | The stairs from short to A site | Middle |
| CT_Spawn | Counter-terrorist spawn | CTSpawn |
| CT_Mid | Mid, on the CT side of the doors | Middle |
| Mid_Doors | The doors between mid and CT mid | SideDoor |
| Xbox | The box at the bottom of short | Middle |
| Top_Mid | Mid, at the T end | Middle |
| Mid | The middle corridor | Middle |
| Suicide | The ramp from T spawn down to mid | Middle |
| Lower_Tunnels | The tunnel from mid to the B tunnels | Tunnel |
| Upper_Tunnels | The tunnels to B from the T side | Tunnel |
| Outside_B_Tunnels | The T end of the upper tunnels | Tunnel |
| B_Doors | The doors from CT side to B | BombsiteB |
| B_Window | The window over B site | BombsiteB |
| B_Site | Bombsite B | BombsiteB |
| Back_Plat | The platform at the back of B | BombsiteB |
| B_Car | The car on B site | BombsiteB |

The CT positions to record for each Esports Manager 2026 position, and the T positions (record.py prints this list too):

| Side | EM position | Positions |
|---|---|---|
| CT | AWP | Mid_Doors_AWP, Long_AWP (from A site), B_Window_AWP |
| CT | A-site | Goose, A_Car, A_Ramp |
| CT | B-site | Back_Plat, B_Car, B_Window, B_Doors |
| CT | Short | Short_Stairs, Top_of_Short |
| CT | Mid | CT_Mid, Mid_Doors |
| T | — | Outside_Long, Long_Doors, Top_Mid, Suicide, Lower_Tunnels, Upper_Tunnels, Outside_B_Tunnels |

Other maps are added here in milestone M10.
