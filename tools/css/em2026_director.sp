// The bot director (included by em2026.sp): the bots play Esports Manager 2026's game plans.
//
// Counter-Strike: Source's own bot AI is good at fighting and poor at team play: left alone, the
// five rush together, hold odd spots and keep their grenades. The director takes over everything
// before contact and gives it back the moment a bot sees, hears or is shot by an enemy:
//
//   - the map: its navigation mesh (data/em2026/nav/<map>.txt, from tools/css/navdata.py), with its
//     named places (BombsiteA, Middle, Apartments...). From it: the bombsites, the routes from the
//     T spawn to each site (the shortest and a different second one) and through the middle, the
//     CT-side entrance of each site, and the spots to hold them from;
//   - CT: each bot goes to its Esports Manager 2026 CT Position on the map (A-site, B-site, AWP,
//     Mid, Apartments...) and watches the way the Ts come; the round's tactic (from the team's
//     strategy for its buy) can stack a site, push early or rotate on contact; after a plant, all
//     go to retake;
//   - T: the round's tactic sets the target site and the timing: a rush goes at once, a default
//     takes positions and executes late, a split comes from two routes, a fake shows on one site
//     and hits the other, contact play walks in silently and explodes on the first contact, a
//     lurker holds the other side; on the execute a smoke goes on the CT entrance and the entry
//     pops a flash over the site; the bomb carrier plants;
//   - the economy is the team's: pistol, full buy, semi, force or eco from the team's money, as in
//     Esports Manager 2026, and each bot gets the grenades its role uses.

#define MAX_AREAS 2048
#define MAX_LINKS 16
#define MAX_PLACES 48
#define MAX_ROUTE 400
#define ID_SPACE 32768
#define HEAP_MAX 32768

#define ROUTE_A1 0
#define ROUTE_A2 1
#define ROUTE_B1 2
#define ROUTE_B2 3
#define ROUTE_MID 4
#define ROUTE_COUNT 5

#define ROLE_ENTRY 0
#define ROLE_TRADER 1
#define ROLE_SUPPORT 2
#define ROLE_LURKER 3
#define ROLE_AWPER 4
#define ROLE_ANCHOR 5

#define TASK_FREE 0
#define TASK_GO 1
#define TASK_HOLD 2
#define TASK_PLANT 3
#define TASK_DEFUSE 4

// What a directed bot means to do (em2026_move.sp carries it out).
#define INTENT_NONE 0
#define INTENT_GOTO_POS 1
#define INTENT_HOLD 2
#define INTENT_ROTATE 3
#define INTENT_WAIT_UTILITY 4
#define INTENT_WAIT_PUSH 5
#define INTENT_LURK 6
#define INTENT_SAVE 7
#define INTENT_TAKE_CONTROL 8
#define INTENT_EXECUTE 9
#define INTENT_PLANT 10
#define INTENT_POSTPLANT 11
#define INTENT_RETAKE 12
#define INTENT_DEFUSE 13
#define INTENT_FETCH_BOMB 14
#define INTENT_TRADE 15

#define NADE_NONE 0
#define NADE_FLASH 1
#define NADE_SMOKE 2
#define NADE_HE 3

#define BUY_PISTOL 0
#define BUY_FULL 1
#define BUY_SEMI 2
#define BUY_FORCE 3
#define BUY_ECO 4

// Rules of a tactic (Esports Manager 2026's names), as bits.
#define R_RUSH_A        (1 << 0)
#define R_RUSH_B        (1 << 1)
#define R_FAST_MID      (1 << 2)
#define R_PUSH_EARLY    (1 << 3)
#define R_SPLIT_A       (1 << 4)
#define R_SPLIT_B       (1 << 5)
#define R_FAKE_A        (1 << 6)
#define R_FAKE_B        (1 << 7)
#define R_ENGAGE_A      (1 << 8)
#define R_ENGAGE_B      (1 << 9)
#define R_GROUP         (1 << 10)
#define R_CONTACT       (1 << 11)
#define R_LURK          (1 << 12)
#define R_SPLIT_DELAY   (1 << 13)
#define R_NO_SMOKE_WAIT (1 << 14)
#define R_SAVE_NADES    (1 << 15)
#define R_ZERO_BUY      (1 << 16)
#define R_PUSH_MID      (1 << 17)
#define R_SWITCH        (1 << 18)
#define R_CT_PUSH       (1 << 19)
#define R_CT_AGGRESSIVE (1 << 20)
#define R_CT_ROTATE     (1 << 21)
#define R_CT_STACK_A    (1 << 22)
#define R_CT_STACK_B    (1 << 23)
#define R_CT_LATE_STACK (1 << 24)
#define R_START_A       (1 << 25)
#define R_START_B       (1 << 26)
#define R_START_AB      (1 << 27)
#define R_NO_SNIPERS    (1 << 28)

ConVar g_cvDirector, g_cvDebug;

// ---- the map
bool g_navOk;
int g_areaCount, g_placeCount;
int g_areaId[MAX_AREAS], g_areaPlace[MAX_AREAS], g_linkCount[MAX_AREAS], g_areaFlags[MAX_AREAS];
int g_link[MAX_AREAS][MAX_LINKS];
float g_areaPos[MAX_AREAS][3], g_areaHide[MAX_AREAS][3], g_areaMin[MAX_AREAS][2], g_areaMax[MAX_AREAS][2];
int g_idToIdx[ID_SPACE];
char g_placeName[MAX_PLACES][32];

// pathfinding
float g_gScore[MAX_AREAS], g_extra[MAX_AREAS];
int g_cameFrom[MAX_AREAS], g_visit[MAX_AREAS], g_closed[MAX_AREAS], g_stamp;
int g_heapNode[HEAP_MAX], g_heapSize;
float g_heapKey[HEAP_MAX];
int g_tmpPath[MAX_ROUTE];

// what the map is made of
bool g_mapReady;
int g_sitePlace[2], g_siteArea[2], g_tSpawnArea, g_ctSpawnArea;
float g_siteCenter[2][3], g_ctEntryPos[2][3], g_tSpawn[3], g_ctSpawn[3];
// How far from its middle a site reaches: some maps name half the map after a site (de_train).
float g_siteRadius[2] = { 1.0e9, 1.0e9 };
// Where the bomb can go down on each site: the areas inside its func_bomb_target, nearest its middle first.
#define MAX_PLANT 32
int g_plantArea[2][MAX_PLANT], g_plantCount[2];
int g_route[ROUTE_COUNT][MAX_ROUTE], g_routeLen[ROUTE_COUNT], g_routeEntry[ROUTE_COUNT];
float g_routeCum[ROUTE_COUNT][MAX_ROUTE];
float g_anchorPos[2][3][3], g_anchorLook[2][3][3];
int g_anchorCount[2];
float g_midPos[3], g_midLook[3], g_midPushPos[3], g_rotPos[3], g_rotLook[3];
bool g_hasMid;

// ---- the bots
int g_task[MAXPLAYERS + 1], g_pathLen[MAXPLAYERS + 1], g_pathPos[MAXPLAYERS + 1];
int g_path[MAXPLAYERS + 1][MAX_ROUTE];
float g_goal[MAXPLAYERS + 1][3], g_look[MAXPLAYERS + 1][3];
bool g_walk[MAXPLAYERS + 1], g_arrivedShort[MAXPLAYERS + 1];
int g_intent[MAXPLAYERS + 1], g_repaths[MAXPLAYERS + 1];
float g_steer[MAXPLAYERS + 1][3], g_aimPoint[MAXPLAYERS + 1][3], g_nextSteer[MAXPLAYERS + 1];
bool g_jumpHere[MAXPLAYERS + 1], g_crouchHere[MAXPLAYERS + 1], g_wasEngaged[MAXPLAYERS + 1];
float g_duckUntil[MAXPLAYERS + 1];
float g_sidestepUntil[MAXPLAYERS + 1], g_sidestepDir[MAXPLAYERS + 1];
float g_holdLook[MAXPLAYERS + 1][3], g_bestRem[MAXPLAYERS + 1], g_progressAt[MAXPLAYERS + 1], g_nextOrder[MAXPLAYERS + 1];
int g_plantTry[MAXPLAYERS + 1]; // the carrier's tries for a plant spot this round
float g_plantStartAt[MAXPLAYERS + 1]; // when it started planting where it stands (0: not planting)
// The areas each bot got stuck at this round: every route it takes goes round them.
#define MAX_BLOCKED 6
int g_blocked[MAXPLAYERS + 1][MAX_BLOCKED], g_blockedFrom[MAXPLAYERS + 1][MAX_BLOCKED], g_blockedCount[MAXPLAYERS + 1];
// Steps from one area to the next that a bot gave up on (a railing or a gap the mesh doesn't show):
// every route avoids them for the rest of the map.
#define MAX_BAD_LINKS 64
int g_badFrom[MAX_BAD_LINKS], g_badTo[MAX_BAD_LINKS], g_badCount;
int g_strikeFrom[MAX_BAD_LINKS], g_strikeTo[MAX_BAD_LINKS], g_strikes[MAX_BAD_LINKS], g_strikeCount; // steps a bot got stuck on
bool g_hasBadLink[MAX_AREAS];
bool g_holdLookFixed[MAXPLAYERS + 1];
float g_engagedUntil[MAXPLAYERS + 1], g_nextSense[MAXPLAYERS + 1], g_startAt[MAXPLAYERS + 1];
float g_heard[MAXPLAYERS + 1][3], g_heardUntil[MAXPLAYERS + 1]; // an enemy's steps it heard: it looks there (em2026_move.sp)
float g_lastPos[MAXPLAYERS + 1][3], g_nextStuck[MAXPLAYERS + 1], g_deadline[MAXPLAYERS + 1];
int g_stuck[MAXPLAYERS + 1];
int g_role[MAXPLAYERS + 1], g_lane[MAXPLAYERS + 1];
int g_nade[MAXPLAYERS + 1], g_nadeStage[MAXPLAYERS + 1];
float g_nadeTarget[MAXPLAYERS + 1][3], g_nadeTime[MAXPLAYERS + 1];
// A throw from a recorded lineup: its spot, aim and jump; the order to go back to afterwards.
int g_nadeLineup[MAXPLAYERS + 1], g_luUsed, g_savedIntent[MAXPLAYERS + 1];
int g_luBad, g_luMiss[32]; // lineups that went off far from where they should, twice: not thrown again on this map
bool g_ctUtility[2];
// The order a bot sent to trade goes back to.
int g_resumeIntent[MAXPLAYERS + 1];
float g_resumeGoal[MAXPLAYERS + 1][3], g_resumeLook[MAXPLAYERS + 1][3];
bool g_resumeWalk[MAXPLAYERS + 1], g_resume[MAXPLAYERS + 1];
float g_nadeOrigin[MAXPLAYERS + 1][3], g_nadeAim[MAXPLAYERS + 1][3], g_nadeGiveUp[MAXPLAYERS + 1];
float g_savedGoal[MAXPLAYERS + 1][3], g_savedLook[MAXPLAYERS + 1][3];
bool g_nadeJump[MAXPLAYERS + 1], g_savedWalk[MAXPLAYERS + 1], g_savedGo[MAXPLAYERS + 1];
bool g_popFlash[MAXPLAYERS + 1], g_isLurker[MAXPLAYERS + 1], g_midCT[MAXPLAYERS + 1];
int g_stash[MAXPLAYERS + 1];
char g_ctPos[MAXPLAYERS + 1][24];

// ---- the round
float g_freezeEnd;
bool g_roundLive, g_bombPlanted;
int g_buy[2];                 // by team (0 A, 1 B)
int g_tFlags, g_ctFlags, g_tTarget;
bool g_tExecuted, g_tFaked, g_ctStacked, g_ctLateStacked, g_ctRotated[2];
float g_tExecAt, g_contactTime[2];
// What the CTs hear of each site (a teammate falling there, the Ts' shots): it fades in seconds.
float g_siteThreat[2], g_shotNoted[MAXPLAYERS + 1];
char g_tTactic[64], g_ctTactic[64];
char g_lastTactic[2][2][64];  // by team and side, not twice in a row
int g_lossStreak[2];

void Director_Init()
{
	g_cvDirector = CreateConVar("em2026_director", "1", "Bots play Esports Manager 2026's game plans");
	g_cvDebug = CreateConVar("em2026_debug", "0", "Log the director's decisions");
	HookEvent("round_freeze_end", Director_FreezeEnd);
	HookEvent("bomb_planted", Director_BombPlanted);
	HookEvent("weapon_fire", Director_WeaponFire);
}

bool Directing() { return g_active && g_navOk && g_mapReady && g_cvDirector.BoolValue; }

void Debug(const char[] format, any ...)
{
	if (!g_cvDebug.BoolValue) return;
	char buffer[256];
	VFormat(buffer, sizeof(buffer), format, 2);
	LogMessage("[director] %s", buffer);
}

// =============================================================================== the map

void Director_MapStart()
{
	g_mapReady = false;
	g_roundLive = false;
	g_luBad = 0;
	for (int i = 0; i < 32; i++) g_luMiss[i] = 0;
	g_buy[0] = BUY_PISTOL; g_buy[1] = BUY_PISTOL;
	g_lossStreak[0] = 0; g_lossStreak[1] = 0;
	char map[64];
	GetCurrentMap(map, sizeof(map));
	g_navOk = LoadNav(map);
	g_badCount = 0;
	g_strikeCount = 0;
	for (int a = 0; a < MAX_AREAS; a++) g_hasBadLink[a] = false;
	if (!g_navOk) LogMessage("[EM2026] no navigation data for %s: the game's own bots play it", map);
	for (int c = 1; c <= MaxClients; c++) ResetBot(c);
	if (g_navOk) CreateTimer(2.0, Timer_AnalyseMap, _, TIMER_FLAG_NO_MAPCHANGE);
	CreateTimer(0.5, Timer_Director, _, TIMER_REPEAT | TIMER_FLAG_NO_MAPCHANGE);
}

bool LoadNav(const char[] map)
{
	g_areaCount = 0;
	g_placeCount = 0;
	for (int i = 0; i < ID_SPACE; i++) g_idToIdx[i] = -1;
	char path[PLATFORM_MAX_PATH];
	BuildPath(Path_SM, path, sizeof(path), "data/em2026/nav/%s.txt", map);
	File f = OpenFile(path, "r");
	if (f == null) return false;
	char line[1024];
	char parts[48][16];
	int linksAt = 13; // format 1; format 2 has the area's attributes there
	while (!f.EndOfFile() && f.ReadLine(line, sizeof(line)))
	{
		TrimString(line);
		int n = ExplodeString(line, " ", parts, sizeof(parts), sizeof(parts[]));
		if (n == 2 && StrEqual(parts[0], "format")) { linksAt = StringToInt(parts[1]) >= 2 ? 14 : 13; continue; }
		if (n >= 3 && StrEqual(parts[0], "place"))
		{
			int i = StringToInt(parts[1]);
			if (i > 0 && i < MAX_PLACES)
			{
				strcopy(g_placeName[i], sizeof(g_placeName[]), parts[2]);
				if (i >= g_placeCount) g_placeCount = i + 1;
			}
			continue;
		}
		if (n < 13 || !StrEqual(parts[0], "area") || g_areaCount >= MAX_AREAS) continue;
		int a = g_areaCount++;
		int id = StringToInt(parts[1]);
		g_areaId[a] = id;
		if (id >= 0 && id < ID_SPACE) g_idToIdx[id] = a;
		for (int k = 0; k < 3; k++)
		{
			g_areaPos[a][k] = StringToFloat(parts[2 + k]);
			g_areaHide[a][k] = StringToFloat(parts[6 + k]);
		}
		g_areaPlace[a] = StringToInt(parts[5]);
		g_areaMin[a][0] = StringToFloat(parts[9]);
		g_areaMin[a][1] = StringToFloat(parts[10]);
		g_areaMax[a][0] = StringToFloat(parts[11]);
		g_areaMax[a][1] = StringToFloat(parts[12]);
		g_areaFlags[a] = linksAt == 14 ? StringToInt(parts[13]) : 0;
		g_linkCount[a] = 0;
		for (int k = linksAt; k < n && g_linkCount[a] < MAX_LINKS; k++) g_link[a][g_linkCount[a]++] = StringToInt(parts[k]);
	}
	delete f;
	for (int a = 0; a < g_areaCount; a++)
		for (int k = 0; k < g_linkCount[a]; k++)
		{
			int id = g_link[a][k];
			g_link[a][k] = (id >= 0 && id < ID_SPACE) ? g_idToIdx[id] : -1;
		}
	return g_areaCount > 0;
}

int PlaceIndex(const char[] name)
{
	for (int i = 1; i < g_placeCount; i++)
		if (StrEqual(g_placeName[i], name, false)) return i;
	return 0;
}

float AreaDist(int a, int b) { return GetVectorDistance(g_areaPos[a], g_areaPos[b]); }

bool BadLink(int from, int to)
{
	for (int k = 0; k < g_badCount; k++) if (g_badFrom[k] == from && g_badTo[k] == to) return true;
	return false;
}

void AddBadLink(int from, int to)
{
	if (from < 0 || to < 0 || from == to || BadLink(from, to) || g_badCount >= MAX_BAD_LINKS) return;
	g_badFrom[g_badCount] = from;
	g_badTo[g_badCount] = to;
	g_badCount++;
	g_hasBadLink[from] = true;
	Debug("the step from %.0f %.0f %.0f to %.0f %.0f %.0f is avoided from now on", g_areaPos[from][0], g_areaPos[from][1], g_areaPos[from][2],
		g_areaPos[to][0], g_areaPos[to][1], g_areaPos[to][2]);
}

// A bot stuck on a step of its route: the second time on the map (any bot), the step is avoided.
void StrikeLink(int from, int to)
{
	if (from < 0 || to < 0 || from == to || BadLink(from, to)) return;
	for (int k = 0; k < g_strikeCount; k++)
		if (g_strikeFrom[k] == from && g_strikeTo[k] == to)
		{
			if (++g_strikes[k] >= 2) AddBadLink(from, to);
			return;
		}
	if (g_strikeCount >= MAX_BAD_LINKS) return;
	g_strikeFrom[g_strikeCount] = from;
	g_strikeTo[g_strikeCount] = to;
	g_strikes[g_strikeCount] = 1;
	g_strikeCount++;
}

// An area less than 30 units across one way: a player (32 wide) barely fits.
bool Narrow(int a) { return g_areaMax[a][0] - g_areaMin[a][0] < 30.0 || g_areaMax[a][1] - g_areaMin[a][1] < 30.0; }

int AreaAt(const float pos[3])
{
	int best = -1;
	float bestZ = 1.0e9;
	for (int a = 0; a < g_areaCount; a++)
	{
		if (pos[0] < g_areaMin[a][0] - 8.0 || pos[0] > g_areaMax[a][0] + 8.0 || pos[1] < g_areaMin[a][1] - 8.0 || pos[1] > g_areaMax[a][1] + 8.0) continue;
		float dz = FloatAbs(pos[2] - g_areaPos[a][2]);
		if (dz < bestZ) { bestZ = dz; best = a; }
	}
	if (best != -1 && bestZ < 100.0) return best;
	// Off the mesh (a hiding spot on an area's edge, a ledge): the area whose edge is nearest, a
	// difference in height counting double (the nearest centre can be a floor below).
	float bestD = 1.0e12;
	for (int a = 0; a < g_areaCount; a++)
	{
		float dx = pos[0] < g_areaMin[a][0] ? g_areaMin[a][0] - pos[0] : pos[0] > g_areaMax[a][0] ? pos[0] - g_areaMax[a][0] : 0.0;
		float dy = pos[1] < g_areaMin[a][1] ? g_areaMin[a][1] - pos[1] : pos[1] > g_areaMax[a][1] ? pos[1] - g_areaMax[a][1] : 0.0;
		float dz = (pos[2] - g_areaPos[a][2]) * 2.0;
		float d = dx * dx + dy * dy + dz * dz;
		if (d < bestD) { bestD = d; best = a; }
	}
	return best;
}

void HeapPush(int node, float key)
{
	if (g_heapSize >= HEAP_MAX) return;
	int i = g_heapSize++;
	while (i > 0)
	{
		int p = (i - 1) / 2;
		if (g_heapKey[p] <= key) break;
		g_heapNode[i] = g_heapNode[p];
		g_heapKey[i] = g_heapKey[p];
		i = p;
	}
	g_heapNode[i] = node;
	g_heapKey[i] = key;
}

int HeapPop()
{
	int top = g_heapNode[0];
	g_heapSize--;
	if (g_heapSize > 0)
	{
		int node = g_heapNode[g_heapSize];
		float key = g_heapKey[g_heapSize];
		int i = 0;
		for (;;)
		{
			int l = 2 * i + 1;
			if (l >= g_heapSize) break;
			int r = l + 1;
			int c = (r < g_heapSize && g_heapKey[r] < g_heapKey[l]) ? r : l;
			if (g_heapKey[c] >= key) break;
			g_heapNode[i] = g_heapNode[c];
			g_heapKey[i] = g_heapKey[c];
			i = c;
		}
		g_heapNode[i] = node;
		g_heapKey[i] = key;
	}
	return top;
}

// A* over the areas; `penalised` adds g_extra. Returns the number of areas in path[].
int FindPath(int from, int to, int[] path, int maxLen, bool penalised)
{
	if (from < 0 || to < 0) return 0;
	g_stamp++;
	g_heapSize = 0;
	g_gScore[from] = 0.0;
	g_cameFrom[from] = -1;
	g_visit[from] = g_stamp;
	HeapPush(from, AreaDist(from, to));
	bool found = false;
	while (g_heapSize > 0)
	{
		int cur = HeapPop();
		if (g_closed[cur] == g_stamp) continue;
		g_closed[cur] = g_stamp;
		if (cur == to) { found = true; break; }
		for (int k = 0; k < g_linkCount[cur]; k++)
		{
			int nb = g_link[cur][k];
			if (nb < 0 || g_closed[nb] == g_stamp) continue;
			// Too high to climb: more than a jump between the centres, a ramp's slope allowed for (a long
			// sloped area's centre is far above its low edge: de_cbble's T spawn was cut off by its ramps).
			if (g_areaPos[nb][2] - g_areaPos[cur][2] > 64.0 + 0.5 * Dist2D(g_areaPos[nb], g_areaPos[cur])) continue;
			float step = AreaDist(cur, nb);
			if (penalised) step += g_extra[nb];
			if (g_areaFlags[nb] & 2) step += 800.0;   // a jump: a box hop the bots often miss; the floor unless it is much longer
			if (g_areaFlags[nb] & 1) step += 400.0;   // a crawl (under de_train's cars): slow, and the bots get caught in it
			if (Narrow(nb)) step *= 3.0;               // a gap narrower than a player (between de_train's cars): they get wedged
			if (g_hasBadLink[cur] && BadLink(cur, nb)) step += 5000.0;
			float g = g_gScore[cur] + step;
			if (g_visit[nb] != g_stamp || g < g_gScore[nb])
			{
				g_visit[nb] = g_stamp;
				g_gScore[nb] = g;
				g_cameFrom[nb] = cur;
				HeapPush(nb, g + AreaDist(nb, to));
			}
		}
	}
	if (!found) return 0;
	int n = 0;
	for (int a = to; a != -1 && n < MAX_ROUTE; a = g_cameFrom[a]) g_tmpPath[n++] = a;
	int len = n < maxLen ? n : maxLen;
	for (int i = 0; i < len; i++) path[i] = g_tmpPath[n - 1 - i];
	return len;
}

int SpawnArea(const char[] classname, float centre[3])
{
	float sum[3], pos[3];
	int count = 0, ent = -1;
	while ((ent = FindEntityByClassname(ent, classname)) != -1)
	{
		GetEntPropVector(ent, Prop_Data, "m_vecOrigin", pos);
		AddVectors(sum, pos, sum);
		count++;
	}
	if (count == 0) return -1;
	ScaleVector(sum, 1.0 / float(count));
	centre = sum;
	return AreaAt(sum);
}

public bool TraceWorldOnly(int entity, int mask) { return entity <= 0 || entity > MaxClients; }

bool Visible(const float from[3], const float to[3])
{
	float a[3], b[3];
	a = from; b = to;
	a[2] += 64.0;
	b[2] += 48.0;
	TR_TraceRayFilter(a, b, MASK_VISIBLE, RayType_EndPoint, TraceWorldOnly);
	return !TR_DidHit();
}

void BuildRoute(int r, int from, int to, bool penalised)
{
	g_routeLen[r] = FindPath(from, to, g_route[r], MAX_ROUTE, penalised);
	g_routeCum[r][0] = 0.0;
	for (int i = 1; i < g_routeLen[r]; i++) g_routeCum[r][i] = g_routeCum[r][i - 1] + AreaDist(g_route[r][i - 1], g_route[r][i]);
	g_routeEntry[r] = g_routeLen[r] - 1;
	for (int s = 0; s < 2; s++)
		for (int i = 0; i < g_routeLen[r]; i++)
			if (InSite(g_route[r][i], s)) { if (i < g_routeEntry[r]) g_routeEntry[r] = i; break; }
}

// Is area `a` part of site `s`: its place, not too far from the bomb zone.
bool InSite(int a, int s)
{
	return g_sitePlace[s] != 0 && g_areaPlace[a] == g_sitePlace[s] && Dist2D(g_areaPos[a], g_siteCenter[s]) < g_siteRadius[s];
}

float RouteLength(int r) { return g_routeLen[r] > 0 ? g_routeCum[r][g_routeLen[r] - 1] : 0.0; }

// The second route to a site: the first one made expensive (but for the spawn and the site).
void AlternativeRoute(int r, int first, int from, int to)
{
	for (int a = 0; a < g_areaCount; a++) g_extra[a] = 0.0;
	int n = g_routeLen[first];
	for (int i = n / 4; i < g_routeEntry[first]; i++) g_extra[g_route[first][i]] = 900.0;
	BuildRoute(r, from, to, true);
	int shared = 0;
	for (int i = 0; i < g_routeLen[r]; i++)
		for (int j = 0; j < n; j++)
			if (g_route[r][i] == g_route[first][j]) { shared++; break; }
	if (g_routeLen[r] == 0 || shared > g_routeLen[r] * 7 / 10 || RouteLength(r) > RouteLength(first) * 1.5)
	{
		g_routeLen[r] = g_routeLen[first];
		g_routeEntry[r] = g_routeEntry[first];
		for (int i = 0; i < n; i++) { g_route[r][i] = g_route[first][i]; g_routeCum[r][i] = g_routeCum[first][i]; }
	}
}

public Action Timer_AnalyseMap(Handle timer)
{
	g_mapReady = AnalyseMap();
	char map[64];
	GetCurrentMap(map, sizeof(map));
	if (g_mapReady)
		LogMessage("[EM2026] %s: routes A %.0f/%.0f, B %.0f/%.0f, mid %.0f; anchors A %d, B %d", map,
			RouteLength(ROUTE_A1), RouteLength(ROUTE_A2), RouteLength(ROUTE_B1), RouteLength(ROUTE_B2), RouteLength(ROUTE_MID),
			g_anchorCount[0], g_anchorCount[1]);
	else LogMessage("[EM2026] %s: no bombsites or spawns found: the game's own bots play it", map);
	return Plugin_Stop;
}

// A spot a bot can stand on and walk off again: not a crouch, jump or no-jump area (a box top),
// and joined to the floor around it by an area it can walk to.
bool StandArea(int a)
{
	if ((g_areaFlags[a] & 11) != 0 || Narrow(a)) return false;
	for (int k = 0; k < g_linkCount[a]; k++)
	{
		int b = g_link[a][k];
		if (b >= 0 && (g_areaFlags[b] & 2) == 0 && FloatAbs(g_areaPos[b][2] - g_areaPos[a][2]) < 24.0) return true;
	}
	return false;
}

bool AnalyseMap()
{
	g_sitePlace[0] = PlaceIndex("BombsiteA");
	g_sitePlace[1] = PlaceIndex("BombsiteB");
	if (g_sitePlace[0] == 0 || g_sitePlace[1] == 0) return false;
	for (int s = 0; s < 2; s++)
	{
		float sum[3];
		int count = 0;
		for (int a = 0; a < g_areaCount; a++)
			if (g_areaPlace[a] == g_sitePlace[s]) { AddVectors(sum, g_areaPos[a], sum); count++; }
		ScaleVector(sum, 1.0 / float(count));
		g_siteCenter[s] = sum;
		float best = 1.0e12;
		for (int a = 0; a < g_areaCount; a++)
		{
			if (g_areaPlace[a] != g_sitePlace[s]) continue;
			float d = GetVectorDistance(sum, g_areaPos[a], true);
			if (d < best) { best = d; g_siteArea[s] = a; }
		}
	}
	FindPlantAreas();
	// The middle of the site is its bomb zone's (a place can be much bigger than the site).
	for (int s = 0; s < 2; s++)
	{
		if (g_plantCount[s] == 0) continue;
		g_siteArea[s] = g_plantArea[s][0];
		g_siteCenter[s] = g_areaPos[g_siteArea[s]];
	}
	g_tSpawnArea = SpawnArea("info_player_terrorist", g_tSpawn);
	g_ctSpawnArea = SpawnArea("info_player_counterterrorist", g_ctSpawn);
	if (g_tSpawnArea < 0 || g_ctSpawnArea < 0) return false;

	for (int a = 0; a < g_areaCount; a++) g_extra[a] = 0.0;
	BuildRoute(ROUTE_A1, g_tSpawnArea, g_siteArea[0], false);
	BuildRoute(ROUTE_B1, g_tSpawnArea, g_siteArea[1], false);
	BuildRoute(ROUTE_MID, g_tSpawnArea, g_ctSpawnArea, false);
	if (g_routeLen[ROUTE_A1] == 0 || g_routeLen[ROUTE_B1] == 0) return false;
	AlternativeRoute(ROUTE_A2, ROUTE_A1, g_tSpawnArea, g_siteArea[0]);
	AlternativeRoute(ROUTE_B2, ROUTE_B1, g_tSpawnArea, g_siteArea[1]);
	for (int a = 0; a < g_areaCount; a++) g_extra[a] = 0.0;

	// The CT side of each site: where the defenders and the retakes come in (smoke it on an execute).
	int path[MAX_ROUTE];
	for (int s = 0; s < 2; s++)
	{
		int n = FindPath(g_ctSpawnArea, g_siteArea[s], path, MAX_ROUTE, false);
		int entry = n - 1;
		for (int i = 0; i < n; i++) if (InSite(path[i], s)) { entry = i; break; }
		int at = entry - 2 < 0 ? 0 : entry - 2;
		g_ctEntryPos[s] = g_areaPos[path[at]];
	}

	// Anchors: inside the site (or close to it), watching the Ts' way in from cover, far enough.
	for (int s = 0; s < 2; s++)
	{
		g_anchorCount[s] = 0;
		int routes[2];
		routes[0] = s == 0 ? ROUTE_A1 : ROUTE_B1;
		routes[1] = s == 0 ? ROUTE_A2 : ROUTE_B2;
		for (int k = 0; k < 3; k++)
		{
			int r = routes[k % 2];
			int e = g_routeEntry[r] - 1 < 0 ? 0 : g_routeEntry[r] - 1;
			float entry[3];
			entry = g_areaPos[g_route[r][e]];
			float bestScore = -1.0;
			int bestArea = -1;
			for (int a = 0; a < g_areaCount; a++)
			{
				if (GetVectorDistance(g_areaPos[a], g_siteCenter[s]) > 750.0 || !StandArea(a)) continue;
				if (OnRoute(a, routes[0]) || OnRoute(a, routes[1])) continue;
				float d = GetVectorDistance(g_areaHide[a], entry);
				if (d < 350.0 || d > 1500.0) continue;
				bool taken = false;
				for (int j = 0; j < g_anchorCount[s]; j++) if (GetVectorDistance(g_anchorPos[s][j], g_areaHide[a]) < 220.0) taken = true;
				if (taken || !Visible(g_areaHide[a], entry)) continue;
				float score = 1000.0 - FloatAbs(d - 850.0) + (g_areaPlace[a] == g_sitePlace[s] ? 200.0 : 0.0);
				if (score > bestScore) { bestScore = score; bestArea = a; }
			}
			if (bestArea == -1) continue;
			g_anchorPos[s][g_anchorCount[s]] = g_areaHide[bestArea];
			g_anchorLook[s][g_anchorCount[s]] = entry;
			g_anchorCount[s]++;
		}
		if (g_anchorCount[s] == 0)
		{
			g_anchorPos[s][0] = g_areaPos[g_siteArea[s]];
			g_anchorLook[s][0] = g_areaPos[g_route[routes[0]][0]];
			g_anchorCount[s] = 1;
		}
	}

	// Mid: on the T-to-CT route, nearer the CTs, looking towards the Ts.
	g_hasMid = g_routeLen[ROUTE_MID] > 6;
	if (g_hasMid)
	{
		g_midPos = g_areaHide[g_route[ROUTE_MID][IndexAtFraction(ROUTE_MID, 0.62)]];
		g_midLook = g_areaPos[g_route[ROUTE_MID][IndexAtFraction(ROUTE_MID, 0.45)]];
		g_midPushPos = g_areaHide[g_route[ROUTE_MID][IndexAtFraction(ROUTE_MID, 0.50)]];
	}
	// The rotator: on the CT half, as far from one site as from the other.
	float best = 1.0e12;
	int rot = g_ctSpawnArea;
	for (int a = 0; a < g_areaCount; a++)
	{
		if (GetVectorDistance(g_areaPos[a], g_ctSpawn) > GetVectorDistance(g_areaPos[a], g_tSpawn) || !StandArea(a)) continue;
		float da = GetVectorDistance(g_areaPos[a], g_siteCenter[0]), db = GetVectorDistance(g_areaPos[a], g_siteCenter[1]);
		float score = FloatAbs(da - db) + 0.3 * (da + db);
		if (score < best) { best = score; rot = a; }
	}
	g_rotPos = g_areaHide[rot];
	g_rotLook = g_hasMid ? g_midLook : g_tSpawn;
	return true;
}

bool OnRoute(int area, int r)
{
	for (int i = 0; i < g_routeLen[r]; i++) if (g_route[r][i] == area) return true;
	return false;
}

int IndexAtFraction(int r, float f)
{
	float want = RouteLength(r) * f;
	for (int i = 0; i < g_routeLen[r]; i++) if (g_routeCum[r][i] >= want) return i;
	return g_routeLen[r] - 1;
}

// The point of route r `before` units short of its site entry (never in the first third).
int StagingIndex(int r, float before)
{
	int e = g_routeEntry[r];
	float want = g_routeCum[r][e] - before;
	float floor = RouteLength(r) * 0.33;
	if (want < floor) want = floor;
	for (int i = 0; i <= e; i++) if (g_routeCum[r][i] >= want) return i;
	return e;
}

// =============================================================================== the bots

void ResetBot(int c)
{
	g_task[c] = TASK_FREE;
	g_pathLen[c] = 0;
	g_pathPos[c] = 0;
	g_engagedUntil[c] = 0.0;
	g_heardUntil[c] = 0.0;
	g_nade[c] = NADE_NONE;
	g_popFlash[c] = false;
	g_isLurker[c] = false;
	g_stuck[c] = 0;
	g_startAt[c] = 0.0;
	g_walk[c] = false;
	g_intent[c] = INTENT_NONE;
	g_nadeLineup[c] = -1;
	g_resume[c] = false;
	g_plantTry[c] = 0;
	g_plantStartAt[c] = 0.0;
	g_blockedCount[c] = 0;
	g_wasEngaged[c] = false;
	g_sidestepUntil[c] = 0.0;
	g_holdLookFixed[c] = false;
	g_nextOrder[c] = 0.0;
}

int RoleOf(int client)
{
	int team = TeamOf(client), slot = SlotOf(client, team);
	if (slot < 0) return ROLE_SUPPORT;
	char role[16];
	strcopy(role, sizeof(role), g_playerRole[team][slot]);
	if (StrEqual(role, "Entry")) return ROLE_ENTRY;
	if (StrEqual(role, "Trader")) return ROLE_TRADER;
	if (StrEqual(role, "Lurker")) return ROLE_LURKER;
	if (StrEqual(role, "AWPer")) return ROLE_AWPER;
	if (StrEqual(role, "Anchor")) return ROLE_ANCHOR;
	return ROLE_SUPPORT;
}

// ---- grenades

int FindWeapon(int c, const char[] classname)
{
	int size = GetEntPropArraySize(c, Prop_Send, "m_hMyWeapons");
	char cls[32];
	for (int i = 0; i < size; i++)
	{
		int w = GetEntPropEnt(c, Prop_Send, "m_hMyWeapons", i);
		if (w == -1 || !IsValidEdict(w)) continue;
		GetEdictClassname(w, cls, sizeof(cls));
		if (StrEqual(cls, classname)) return w;
	}
	return -1;
}

bool HasWeapon(int c, const char[] classname) { return FindWeapon(c, classname) != -1; }

char g_nadeClass[4][] = { "", "weapon_flashbang", "weapon_smokegrenade", "weapon_hegrenade" };

void StartThrow(int c, int kind, const float target[3])
{
	// A lineup recorded for about that spot beats a throw by eye.
	int lu = Lineup_Find(kind, GetClientTeam(c), target, 600.0, g_luUsed | g_luBad);
	if (lu != -1 && StartLineup(c, lu)) return;
	g_nadeLineup[c] = -1;
	g_nade[c] = kind;
	g_nadeStage[c] = 0;
	g_nadeTarget[c] = target;
	Debug("%N throws a %s", c, kind == NADE_SMOKE ? "smoke" : kind == NADE_HE ? "HE" : "flash");
}

// To the lineup's spot, then the recorded throw, then back to what the bot was doing.
bool StartLineup(int c, int lu)
{
	float origin[3], aim[3], land[3], pos[3];
	bool jump;
	Lineup_Get(lu, origin, aim, jump, land);
	int kind = Lineup_Nade(lu);
	if (!HasWeapon(c, g_nadeClass[kind])) return false;
	GetClientAbsOrigin(c, pos);
	if (GetVectorDistance(pos, origin) > 2500.0) return false;
	g_luUsed |= 1 << lu;
	g_savedGo[c] = g_task[c] == TASK_GO || g_task[c] == TASK_HOLD;
	g_savedGoal[c] = g_goal[c];
	g_savedLook[c] = g_look[c];
	g_savedWalk[c] = g_walk[c];
	g_savedIntent[c] = g_intent[c];
	g_nadeLineup[c] = lu;
	g_nadeOrigin[c] = origin;
	g_nadeAim[c] = aim;
	g_nadeJump[c] = jump;
	g_nade[c] = kind;
	g_nadeStage[c] = -1;
	g_nadeTarget[c] = land;
	Order(c, INTENT_WAIT_UTILITY, origin, land, false, 0.0);
	g_nadeGiveUp[c] = g_deadline[c];
	Telemetry_ScriptedThrow(c, kind, land, lu);
	Debug("%N goes to throw the lineup %d", c, lu);
	return true;
}

// Where a grenade thrown by `c` (standing still) at view angles `pitch`, `yaw` goes off: after its
// 1.5 s fuse for a flash or an HE, where it comes to rest for a smoke. Counter-Strike: Source's
// throw: the view pitch is bent towards the sky, the speed is (90 - pitch) x 6 up to 750, the
// grenade falls at 0.4 of gravity and keeps 45% of its speed off a wall.
void SimulateThrow(int c, float pitch, float yaw, int kind, float out[3])
{
	float eye[3];
	GetClientEyePosition(c, eye);
	SimulateFrom(eye, pitch, yaw, kind, out);
}

// The same throw from an eye at `eye` (a spot no one stands in yet: the map survey).
void SimulateFrom(const float eye[3], float pitch, float yaw, int kind, float out[3])
{
	float ax = pitch < 0.0 ? -10.0 + pitch * 80.0 / 90.0 : -10.0 + pitch * 100.0 / 90.0;
	float speed = (90.0 - ax) * 6.0;
	if (speed > 750.0) speed = 750.0;
	float ang[3], fwd[3], p[3], v[3];
	ang[0] = ax;
	ang[1] = yaw;
	GetAngleVectors(ang, fwd, NULL_VECTOR, NULL_VECTOR);
	p = eye;
	for (int k = 0; k < 3; k++) { p[k] += fwd[k] * 16.0; v[k] = fwd[k] * speed; }
	float gravity = 0.4 * 800.0, dt = 0.05;
	float fuse = kind == NADE_SMOKE ? 5.0 : 1.5;
	float mins[3] = { -2.0, -2.0, -2.0 }, maxs[3] = { 2.0, 2.0, 2.0 };
	for (float t = 0.0; t < fuse; t += dt)
	{
		float next[3];
		for (int k = 0; k < 3; k++) next[k] = p[k] + v[k] * dt;
		next[2] -= 0.5 * gravity * dt * dt;
		v[2] -= gravity * dt;
		TR_TraceHullFilter(p, next, mins, maxs, MASK_SOLID, TraceWorldOnly);
		if (TR_DidHit())
		{
			float n[3];
			TR_GetEndPosition(p);
			TR_GetPlaneNormal(INVALID_HANDLE, n);
			float dot = GetVectorDotProduct(v, n);
			for (int k = 0; k < 3; k++) v[k] = (v[k] - 2.0 * dot * n[k]) * 0.45;
			if (n[2] > 0.7 && GetVectorLength(v) < 30.0) break; // at rest on the floor
		}
		else p = next;
	}
	out = p;
}

// The view angles that send a grenade of `kind` nearest `target`.
float SolveThrow(int c, int kind, const float target[3], float aim[3])
{
	float eye[3];
	GetClientEyePosition(c, eye);
	float best = SolveFrom(eye, kind, target, aim);
	Debug("%N aims a grenade %.0f units from its target", c, best);
	return best;
}

// The view angles from an eye at `eye` that send a grenade of `kind` nearest `target`, and how far
// from it that one goes off.
float SolveFrom(const float eye[3], int kind, const float target[3], float aim[3])
{
	float yaw = ArcTangent2(target[1] - eye[1], target[0] - eye[0]) * 57.29578;
	float best = 1.0e9, bestPitch = -20.0, end[3];
	for (float pitch = -70.0; pitch <= 40.0; pitch += 2.5)
	{
		SimulateFrom(eye, pitch, yaw, kind, end);
		float d = GetVectorDistance(end, target);
		if (d < best) { best = d; bestPitch = pitch; }
	}
	for (float pitch = bestPitch - 2.0; pitch <= bestPitch + 2.0; pitch += 0.5)
	{
		SimulateFrom(eye, pitch, yaw, kind, end);
		float d = GetVectorDistance(end, target);
		if (d < best) { best = d; bestPitch = pitch; }
	}
	aim[0] = bestPitch;
	aim[1] = yaw;
	aim[2] = 0.0;
	return best;
}

// A lineup that went off far from its recorded landing (something in the way in a real round, a
// teammate in front): twice, and it is not thrown again on this map.
void Director_LineupMissed(int lu, float by)
{
	if (lu < 0 || lu >= 32) return;
	if (++g_luMiss[lu] >= 2 && !(g_luBad & (1 << lu)))
	{
		g_luBad |= 1 << lu;
		LogMessage("[EM2026] lineup %d went off %.0f units from its landing twice: not thrown again on this map", lu, by);
	}
}

// An HE or a flash about to go off near a teammate (a smoke hurts no one).
bool TeamAtTarget(int c)
{
	if (g_nade[c] == NADE_SMOKE) return false;
	float radius = g_nade[c] == NADE_HE ? 350.0 : 300.0;
	for (int o = 1; o <= MaxClients; o++)
	{
		if (o == c || !IsClientInGame(o) || !IsPlayerAlive(o) || GetClientTeam(o) != GetClientTeam(c)) continue;
		float p[3];
		GetClientAbsOrigin(o, p);
		if (GetVectorDistance(p, g_nadeTarget[c]) < radius) return true;
	}
	return false;
}

// After a lineup (thrown or given up): the order the bot had.
void LineupDone(int c)
{
	g_nade[c] = NADE_NONE;
	g_nadeLineup[c] = -1;
	if (!g_savedGo[c]) return;
	Order(c, g_savedIntent[c] == INTENT_WAIT_UTILITY ? INTENT_HOLD : g_savedIntent[c], g_savedGoal[c], g_savedLook[c], g_savedWalk[c], 0.0);
}

// One tick of a throw; false once done (the bot moves on). The grenade is selected through the
// bot's own command (`weapon`), or the game's bot would switch back to its gun every tick.
bool ThrowStep(int c, int &buttons, float vel[3], float angles[3], int &weapon)
{
	float now = GetGameTime();
	float pos[3];
	GetClientAbsOrigin(c, pos);
	int nade = FindWeapon(c, g_nadeClass[g_nade[c]]);
	if (g_nadeStage[c] < 0)
	{
		// On the way to a lineup: the mover walks there; the last steps are slow and exact.
		if (nade == -1 || now > g_nadeGiveUp[c]) { Debug("%N gives up a lineup", c); LineupDone(c); return false; }
		float d = Dist2D(pos, g_nadeOrigin[c]);
		if (g_nadeStage[c] == -1 && d >= 40.0) return false;
		g_nadeStage[c] = -2;
		angles = g_nadeAim[c];
		TeleportEntity(c, NULL_VECTOR, angles, NULL_VECTOR);
		if (d < 3.0 || (d < 10.0 && now > g_nadeGiveUp[c] - 1.0))
		{
			g_nadeStage[c] = 0;
		}
		else
		{
			float yaw = ArcTangent2(g_nadeOrigin[c][1] - pos[1], g_nadeOrigin[c][0] - pos[0]) * 57.29578;
			float rel = AngleDiff(yaw, angles[1]) * 0.0174533, speed = d * 5.0 < 110.0 ? d * 5.0 : 110.0;
			vel[0] = Cosine(rel) * speed;
			vel[1] = -Sine(rel) * speed;
			vel[2] = 0.0;
			buttons = IN_SPEED;
			return true;
		}
	}
	vel[0] = 0.0; vel[1] = 0.0; vel[2] = 0.0;
	if (g_nadeStage[c] < 3)
	{
		if (nade == -1) { g_nade[c] = NADE_NONE; return false; }
		weapon = nade;
	}
	switch (g_nadeStage[c])
	{
		case 0:
		{
			if (TeamAtTarget(c))
			{
				Debug("%N keeps its grenade: a teammate is where it would go off", c);
				if (g_nadeLineup[c] != -1) LineupDone(c);
				g_nade[c] = NADE_NONE;
				return false;
			}
			FakeClientCommandEx(c, "use %s", g_nadeClass[g_nade[c]]);
			// By eye: the angle whose flight ends nearest the target, if one gets there at all.
			if (g_nadeLineup[c] == -1)
			{
				if (SolveThrow(c, g_nade[c], g_nadeTarget[c], g_nadeAim[c]) > 250.0)
				{
					Debug("%N keeps its grenade: no throw from here reaches the target", c);
					FakeClientCommandEx(c, "lastinv");
					g_nade[c] = NADE_NONE;
					return false;
				}
				Telemetry_ScriptedThrow(c, g_nade[c], g_nadeTarget[c]);
			}
			g_nadeStage[c] = 1;
			g_nadeTime[c] = now + 0.6;
			buttons = 0;
		}
		case 1, 2:
		{
			angles = g_nadeAim[c];
			TeleportEntity(c, NULL_VECTOR, angles, NULL_VECTOR);
			if (g_nadeStage[c] == 1)
			{
				buttons = 0;
				bool ready = GetEntPropEnt(c, Prop_Send, "m_hActiveWeapon") == nade;
				if (ready && now >= g_nadeTime[c]) { g_nadeStage[c] = 2; g_nadeTime[c] = now + 0.5; }
				else if (now >= g_nadeTime[c] + 2.0) { g_nade[c] = NADE_NONE; return false; } // never came up
			}
			else
			{
				buttons = IN_ATTACK;
				if (now >= g_nadeTime[c] && TeamAtTarget(c))
				{
					// A teammate walked in: put away, the pin back in.
					Debug("%N puts its grenade away: a teammate is where it would go off", c);
					FakeClientCommandEx(c, "lastinv");
					Telemetry_ScriptedCancel(c);
					if (g_nadeLineup[c] != -1) LineupDone(c);
					g_nade[c] = NADE_NONE;
					return false;
				}
				if (now >= g_nadeTime[c])
				{
					g_nadeStage[c] = 3;
					g_nadeTime[c] = now + 0.6;
					// A jump-throw: the jump on the tick the pin is let go.
					if (g_nadeLineup[c] != -1 && g_nadeJump[c]) buttons = IN_JUMP;
				}
			}
		}
		default:
		{
			buttons = 0; // the release throws it, along the aim (the game's bot writes its own look every frame)
			angles = g_nadeAim[c];
			TeleportEntity(c, NULL_VECTOR, angles, NULL_VECTOR);
			if (now >= g_nadeTime[c])
			{
				Debug("%N threw (%s left)", c, nade != -1 ? "one" : "none");
				FakeClientCommandEx(c, "lastinv");
				if (g_nadeLineup[c] != -1) LineupDone(c);
				g_nade[c] = NADE_NONE;
				return false;
			}
		}
	}
	return true;
}

void GiveNades(int c, int role, int buy, int flags)
{
	if (buy == BUY_ECO || (flags & R_ZERO_BUY)) return;
	int money = GetEntProp(c, Prop_Send, "m_iAccount");
	char list[4][24];
	int n = 0;
	switch (role)
	{
		case ROLE_SUPPORT: { list[n++] = "weapon_smokegrenade"; list[n++] = "weapon_flashbang"; list[n++] = "weapon_hegrenade"; }
		case ROLE_ENTRY: { list[n++] = "weapon_flashbang"; list[n++] = "weapon_hegrenade"; }
		case ROLE_TRADER: { list[n++] = "weapon_flashbang"; list[n++] = "weapon_smokegrenade"; }
		case ROLE_LURKER: { list[n++] = "weapon_flashbang"; list[n++] = "weapon_smokegrenade"; }
		case ROLE_AWPER: { list[n++] = "weapon_flashbang"; }
		default: { list[n++] = "weapon_hegrenade"; list[n++] = "weapon_smokegrenade"; list[n++] = "weapon_flashbang"; }
	}
	if (buy == BUY_PISTOL || buy == BUY_FORCE || (flags & R_SAVE_NADES)) n = n > 1 ? 1 : n;
	for (int i = 0; i < n; i++)
	{
		int price = StrEqual(list[i], "weapon_flashbang") ? 200 : 300;
		if (money < price || HasWeapon(c, list[i])) continue;
		GivePlayerItem(c, list[i]);
		money -= price;
	}
	SetEntProp(c, Prop_Send, "m_iAccount", money);
}

// =============================================================================== the round

bool CtPositionOf(int team, const char[] name, char[] value, int size)
{
	if (team < 0 || g_match == null) return false;
	char path[64];
	FormatEx(path, sizeof(path), "teams/%d/plans/%d/ctpos", team, g_mapIndex);
	JGet(g_match, path, name, value, size);
	return value[0] != '\0';
}

static const char g_buyKey[5][] = { "pistol", "full", "semi", "force", "eco" };
static const char g_buyName[5][] = { "pistol", "full buy", "semi buy", "force buy", "eco" };

// The team's tactic for this round: one of its strategy's tactics for the buy, never twice in a row.
int PickTactic(int team, bool t, int buy, char[] name, int size)
{
	name[0] = '\0';
	if (g_match == null) return 0;
	char path[96];
	FormatEx(path, sizeof(path), "teams/%d/plans/%d/%s/%s", team, g_mapIndex, t ? "t" : "ct", g_buyKey[buy]);
	int n = JCount(g_match, path);
	if (n == 0) return 0;
	int pick = GetRandomInt(0, n - 1);
	char one[112];
	FormatEx(one, sizeof(one), "%s/%d", path, pick);
	JGet(g_match, one, "name", name, size);
	if (n > 1 && StrEqual(name, g_lastTactic[team][t ? 0 : 1]))
	{
		pick = (pick + 1) % n;
		FormatEx(one, sizeof(one), "%s/%d", path, pick);
		JGet(g_match, one, "name", name, size);
	}
	strcopy(g_lastTactic[team][t ? 0 : 1], 64, name);
	int flags = 0;
	char value[64], list[128];
	FormatEx(list, sizeof(list), "%s/start", one);
	if (JPath(g_match, list) && g_match.GotoFirstSubKey(false))
	{
		do
		{
			g_match.GetString(NULL_STRING, value, sizeof(value));
			if (StrEqual(value, "toAB")) flags |= R_START_AB;
			else if (StrEqual(value, "toA") && !(flags & R_START_AB)) flags |= R_START_A;
			else if (StrEqual(value, "toB") && !(flags & (R_START_AB | R_START_A))) flags |= R_START_B;
		} while (g_match.GotoNextKey(false));
	}
	g_match.Rewind();
	FormatEx(list, sizeof(list), "%s/rules", one);
	if (JPath(g_match, list) && g_match.GotoFirstSubKey(false))
	{
		do
		{
			g_match.GetString(NULL_STRING, value, sizeof(value));
			flags |= RuleBit(value);
		} while (g_match.GotoNextKey(false));
	}
	g_match.Rewind();
	return flags;
}

int RuleBit(const char[] r)
{
	if (StrEqual(r, "early_t_rushA")) return R_RUSH_A;
	if (StrEqual(r, "early_t_rushB")) return R_RUSH_B;
	if (StrEqual(r, "early_t_fastMid")) return R_FAST_MID;
	if (StrEqual(r, "early_t_pushPositions")) return R_PUSH_EARLY;
	if (StrEqual(r, "mid_t_pushPositions")) return R_PUSH_MID;
	if (StrEqual(r, "mid_t_splitA")) return R_SPLIT_A;
	if (StrEqual(r, "mid_t_splitB")) return R_SPLIT_B;
	if (StrEqual(r, "mid_t_fakeA")) return R_FAKE_A;
	if (StrEqual(r, "mid_t_fakeB")) return R_FAKE_B;
	if (StrEqual(r, "mid_t_switchPositions")) return R_SWITCH;
	if (StrEqual(r, "late_t_engageA")) return R_ENGAGE_A;
	if (StrEqual(r, "late_t_engageB")) return R_ENGAGE_B;
	if (StrEqual(r, "late_t_groupTogether")) return R_GROUP;
	if (StrEqual(r, "basic_t_contactPlay")) return R_CONTACT;
	if (StrEqual(r, "basic_t_lurkPlay")) return R_LURK;
	if (StrEqual(r, "basic_t_splitDelay")) return R_SPLIT_DELAY;
	if (StrEqual(r, "basic_t_doNotWaitSmoke") || StrEqual(r, "basic_ct_doNotWaitSmoke")) return R_NO_SMOKE_WAIT;
	if (StrEqual(r, "basic_t_saveGrenades") || StrEqual(r, "basic_ct_saveGrenades") || StrEqual(r, "basic_t_lessDefaultGrenades") || StrEqual(r, "basic_ct_lessDefaultGrenades")) return R_SAVE_NADES;
	if (StrEqual(r, "basic_t_zeroBuy") || StrEqual(r, "basic_ct_zeroBuy")) return R_ZERO_BUY;
	if (StrEqual(r, "basic_t_noSnipers") || StrEqual(r, "basic_ct_noSnipers")) return R_NO_SNIPERS;
	if (StrEqual(r, "early_ct_pushPositions") || StrEqual(r, "mid_ct_pushPositions")) return R_CT_PUSH;
	if (StrEqual(r, "early_ct_agressivePush")) return R_CT_AGGRESSIVE;
	if (StrEqual(r, "mid_ct_allowRotate")) return R_CT_ROTATE;
	if (StrEqual(r, "mid_ct_stackA")) return R_CT_STACK_A;
	if (StrEqual(r, "mid_ct_stackB")) return R_CT_STACK_B;
	if (StrEqual(r, "late_ct_stackOnPossiblePoint")) return R_CT_LATE_STACK;
	return 0;
}

// Money and buys: called at round start, before anyone buys.
void Director_RoundStart()
{
	g_roundLive = false;
	g_bombPlanted = false;
	for (int c = 1; c <= MaxClients; c++) { ResetBot(c); g_stash[c] = 0; }
	if (!g_active || !g_live) return;
	int roundInHalf = RoundInHalf();
	for (int team = 0; team < 2; team++)
	{
		int sum = 0, count = 0;
		for (int c = 1; c <= MaxClients; c++)
		{
			if (!IsClientInGame(c) || TeamOf(c) != team) continue;
			sum += GetEntProp(c, Prop_Send, "m_iAccount");
			count++;
		}
		int avg = count > 0 ? sum / count : 0;
		int buy;
		if (roundInHalf == 0 && g_rounds < g_maxRounds) buy = BUY_PISTOL;
		else if (avg >= 4100) buy = BUY_FULL;
		else if (avg >= 2700) buy = BUY_SEMI;
		else if (g_lossStreak[team] >= 2 && avg >= 1900) buy = BUY_FORCE;
		else if (LastRoundOfHalf() || MatchPointAgainst(team)) buy = BUY_FORCE;
		else buy = BUY_ECO;
		g_buy[team] = buy;
		if (buy != BUY_ECO) continue;
		// An eco: the bots keep their money for the next round (the human decides for himself).
		for (int c = 1; c <= MaxClients; c++)
		{
			if (!IsClientInGame(c) || !IsFakeClient(c) || TeamOf(c) != team) continue;
			g_stash[c] = GetEntProp(c, Prop_Send, "m_iAccount");
			SetEntProp(c, Prop_Send, "m_iAccount", 0);
		}
	}
	Debug("round %d: %s %s, %s %s", g_rounds + 1, g_teamName[0], g_buyName[g_buy[0]], g_teamName[1], g_buyName[g_buy[1]]);
}

int RoundInHalf()
{
	if (g_rounds < g_maxRounds) return g_rounds % (g_maxRounds / 2);
	return (g_rounds - g_maxRounds) % (g_otRounds / 2);
}

bool LastRoundOfHalf() { return g_rounds < g_maxRounds && RoundInHalf() == g_maxRounds / 2 - 1; }

bool MatchPointAgainst(int team) { return (team == 0 ? g_scoreB : g_scoreA) == g_target - 1; }

void Director_RoundEnd(int winnerTeam)
{
	g_roundLive = false;
	if (winnerTeam < 0) return;
	g_lossStreak[winnerTeam] = 0;
	g_lossStreak[1 - winnerTeam]++;
}

void Director_HalfSwitch() { g_lossStreak[0] = 0; g_lossStreak[1] = 0; }

public void Director_FreezeEnd(Event event, const char[] name, bool dontBroadcast)
{
	g_freezeEnd = GetGameTime();
	if (!g_active || !g_live) return;
	// The eco's money comes back once buying is over.
	CreateTimer(21.0, Timer_GiveBack, _, TIMER_FLAG_NO_MAPCHANGE);
	if (!Directing()) return;
	g_roundLive = true;
	PlanRound();
}

public Action Timer_GiveBack(Handle timer)
{
	for (int c = 1; c <= MaxClients; c++)
	{
		if (g_stash[c] <= 0 || !IsClientInGame(c)) continue;
		SetEntProp(c, Prop_Send, "m_iAccount", GetEntProp(c, Prop_Send, "m_iAccount") + g_stash[c]);
		g_stash[c] = 0;
	}
	return Plugin_Stop;
}

void PlanRound()
{
	if (g_survey) { Survey_RoundStart(); return; }
	if (g_tour) { Tour_Start(); return; }
	int tTeam = g_sideA == CS_TEAM_T ? 0 : 1, ctTeam = 1 - tTeam;
	g_tFlags = PickTactic(tTeam, true, g_buy[tTeam], g_tTactic, sizeof(g_tTactic));
	g_ctFlags = PickTactic(ctTeam, false, g_buy[ctTeam], g_ctTactic, sizeof(g_ctTactic));
	g_tExecuted = false;
	g_luUsed = 0;
	g_ctUtility[0] = false;
	g_ctUtility[1] = false;
	g_tFaked = false;
	g_ctStacked = false;
	g_ctLateStacked = false;
	g_ctRotated[0] = false;
	g_ctRotated[1] = false;
	g_contactTime[0] = 0.0;
	g_contactTime[1] = 0.0;
	g_siteThreat[0] = 0.0;
	g_siteThreat[1] = 0.0;
	for (int c = 0; c <= MaxClients; c++) g_shotNoted[c] = 0.0;

	// The T side's target and timing.
	int f = g_tFlags;
	if (f & (R_RUSH_A | R_ENGAGE_A | R_SPLIT_A | R_FAKE_B)) g_tTarget = 0;
	else if (f & (R_RUSH_B | R_ENGAGE_B | R_SPLIT_B | R_FAKE_A)) g_tTarget = 1;
	else if (f & R_START_A) g_tTarget = 0;
	else if (f & R_START_B) g_tTarget = 1;
	else g_tTarget = -1; // read the map first
	float now = GetGameTime();
	if (f & (R_RUSH_A | R_RUSH_B)) g_tExecAt = now;
	else if (f & R_PUSH_EARLY) g_tExecAt = now + GetRandomFloat(28.0, 36.0);
	else g_tExecAt = now + GetRandomFloat(42.0, 58.0);
	if (f & R_SPLIT_DELAY) g_tExecAt += 8.0;

	// Who carries the bomb: never the lurker nor the AWPer.
	int carrier = -1, support = -1;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsPlayerAlive(c) || GetClientTeam(c) != CS_TEAM_T) continue;
		g_role[c] = RoleOf(c);
		if (GetPlayerWeaponSlot(c, 4) != -1) carrier = c;
		if (IsFakeClient(c) && (g_role[c] == ROLE_SUPPORT || g_role[c] == ROLE_TRADER || g_role[c] == ROLE_ANCHOR)) support = c;
	}
	if (carrier > 0 && IsFakeClient(carrier) && (g_role[carrier] == ROLE_LURKER || g_role[carrier] == ROLE_AWPER) && support > 0)
	{
		int bomb = GetPlayerWeaponSlot(carrier, 4);
		RemovePlayerItem(carrier, bomb);
		AcceptEntityInput(bomb, "Kill");
		GivePlayerItem(support, "weapon_c4");
	}

	int tTeamFlags = g_tFlags;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsPlayerAlive(c)) continue;
		int side = GetClientTeam(c);
		if (side == CS_TEAM_T) PlanT(c, tTeamFlags);
		else if (side == CS_TEAM_CT) { g_role[c] = RoleOf(c); PlanCT(c); }
		if (IsFakeClient(c)) GiveNades(c, g_role[c], g_buy[TeamOf(c)], side == CS_TEAM_T ? g_tFlags : g_ctFlags);
	}
	Debug("T %s: %s (target %d) | CT %s: %s", g_teamName[tTeam], g_tTactic, g_tTarget, g_teamName[ctTeam], g_ctTactic);
	TellHuman();
}

// Each T to his lane.
void PlanT(int c, int f)
{
	int role = g_role[c];
	int x = g_tTarget >= 0 ? g_tTarget : (role == ROLE_SUPPORT || role == ROLE_LURKER ? 1 : 0);
	int x1 = x == 0 ? ROUTE_A1 : ROUTE_B1, x2 = x == 0 ? ROUTE_A2 : ROUTE_B2;
	int y1 = x == 0 ? ROUTE_B1 : ROUTE_A1;
	int lane;
	bool rush = (f & (R_RUSH_A | R_RUSH_B)) != 0;
	g_isLurker[c] = false;
	if (rush) lane = (role == ROLE_AWPER || role == ROLE_LURKER) ? x2 : x1;
	else if (f & (R_SPLIT_A | R_SPLIT_B)) lane = (role == ROLE_ENTRY || role == ROLE_TRADER) ? x1 : (g_hasMid && role == ROLE_AWPER ? ROUTE_MID : x2);
	else if (f & (R_FAKE_A | R_FAKE_B)) lane = (role == ROLE_SUPPORT || role == ROLE_TRADER) ? y1 : x1;
	else if (g_tTarget >= 0)
	{
		if (role == ROLE_LURKER && (f & R_LURK)) { lane = y1; g_isLurker[c] = true; }
		else if (role == ROLE_AWPER && g_hasMid) lane = ROUTE_MID;
		else if (role == ROLE_SUPPORT || role == ROLE_LURKER) lane = x2;
		else lane = x1;
	}
	else
	{
		// A default: spread over the map, the lurker on the far side.
		switch (role)
		{
			case ROLE_ENTRY: lane = ROUTE_A1;
			case ROLE_TRADER: lane = g_hasMid ? ROUTE_MID : ROUTE_A2;
			case ROLE_AWPER: lane = (f & R_FAST_MID) && g_hasMid ? ROUTE_MID : ROUTE_A2;
			case ROLE_LURKER: { lane = ROUTE_B2; g_isLurker[c] = (f & R_LURK) != 0; }
			default: lane = ROUTE_B1;
		}
	}
	g_lane[c] = lane;
	if (!IsFakeClient(c)) return;
	g_popFlash[c] = role == ROLE_ENTRY || (role == ROLE_TRADER && !(f & R_SAVE_NADES));
	if (rush)
	{
		float eg[3];
		ExecuteGoal(c, x, eg);
		Order(c, INTENT_EXECUTE, eg, g_ctEntryPos[x], false, RoleDelay(role));
		return;
	}
	float before = (f & (R_PUSH_EARLY | R_PUSH_MID)) ? 550.0 : 900.0;
	before += 120.0 * float(role % 3);   // two on one lane don't stand on each other
	g_intent[c] = g_isLurker[c] ? INTENT_LURK : INTENT_TAKE_CONTROL;
	if (lane == ROUTE_MID) GoAlong(c, ROUTE_MID, IndexAtFraction(ROUTE_MID, (f & R_FAST_MID) ? 0.5 : 0.4), (f & R_CONTACT) != 0, 0.0);
	else GoAlong(c, lane, StagingIndex(lane, before), (f & R_CONTACT) != 0, 0.0);
}

float RoleDelay(int role)
{
	switch (role)
	{
		case ROLE_ENTRY: return 0.0;
		case ROLE_TRADER: return 0.5;
		case ROLE_SUPPORT, ROLE_ANCHOR: return 1.0;
		case ROLE_AWPER: return 1.6;
	}
	return 2.2;
}

// Each CT to his Esports Manager 2026 position.
void PlanCT(int c)
{
	char name[64], pos[24];
	GetClientName(c, name, sizeof(name));
	if (!CtPositionOf(TeamOf(c), name, pos, sizeof(pos))) strcopy(pos, sizeof(pos), g_role[c] == ROLE_AWPER ? "AWP" : "Mid");
	strcopy(g_ctPos[c], sizeof(g_ctPos[]), pos);
	if (!IsFakeClient(c)) return;
	int f = g_ctFlags;
	float spot[3], look[3];
	int site = -1, k = 0;
	g_midCT[c] = false;
	if (StrContains(pos, "A-site") == 0) site = 0;
	else if (StrContains(pos, "B-site") == 0) site = 1;
	// A stack set up from the start: everyone but the AWPer on one site.
	if ((f & R_START_A) && (f & R_CT_STACK_A) && !StrEqual(pos, "AWP")) site = 0;
	else if ((f & R_START_B) && (f & R_CT_STACK_B) && !StrEqual(pos, "AWP")) site = 1;
	if (site >= 0) k = CountOnSite(c, site);
	// A position the user recorded for this Esports Manager 2026 position comes first (a stack
	// from the start sends it to the stacked site's).
	char role[16], em[24];
	int team = TeamOf(c), slot = SlotOf(c, team);
	if (slot >= 0) strcopy(role, sizeof(role), g_playerRole[team][slot]);
	strcopy(em, sizeof(em), site == 0 ? "A-site" : site == 1 ? "B-site" : pos);
	int recorded = RecordedSpot(c, em, role, spot, look);
	if (recorded >= 0)
	{
		g_lane[c] = site;
		char posName[48];
		PositionName(recorded, posName, sizeof(posName));
		Debug("%N takes the recorded position %s (%s)", c, posName, em);
		Order(c, INTENT_GOTO_POS, spot, look, false, 0.0);
		return;
	}
	if (site >= 0)
	{
		int i = k % g_anchorCount[site];
		spot = g_anchorPos[site][i];
		look = g_anchorLook[site][i];
	}
	else if (StrEqual(pos, "AWP"))
	{
		// The longer way in is the AWPer's: its second anchor spot, or mid.
		int s = RouteLength(ROUTE_A1) >= RouteLength(ROUTE_B1) ? 0 : 1;
		int i = g_anchorCount[s] > 1 ? 1 : 0;
		spot = g_anchorPos[s][i];
		look = g_anchorLook[s][i];
	}
	else if (!NamedSpot(pos, spot, look))
	{
		if ((StrContains(pos, "Mid") != -1 || StrContains(pos, "Arch") != -1 || StrContains(pos, "Short") != -1) && g_hasMid)
		{
			spot = (f & (R_CT_PUSH | R_CT_AGGRESSIVE)) ? g_midPushPos : g_midPos;
			look = g_midLook;
			g_midCT[c] = true;
		}
		else { spot = g_rotPos; look = g_rotLook; }
	}
	g_lane[c] = site;
	Order(c, INTENT_GOTO_POS, spot, look, false, 0.0);
}

int CountOnSite(int self, int site)
{
	int n = 0;
	for (int c = 1; c < self; c++)
		if (IsClientInGame(c) && IsFakeClient(c) && GetClientTeam(c) == CS_TEAM_CT && g_lane[c] == site) n++;
	return n;
}

// Esports Manager 2026's position names on Counter-Strike: Source's places.
bool NamedSpot(const char[] position, float spot[3], float look[3])
{
	static const char aliases[][][] =
	{
		{ "Apartments", "Apartments", "Apartment" },
		{ "Arch/Mid", "Middle", "" },
		{ "Mid", "Middle", "" },
		{ "Outside", "SideYard", "Outside" },
		{ "Secret", "Underground", "BackWay" },
		{ "Connector", "SideHall", "Middle" },
		{ "Short", "Middle", "SideDoor" },
		{ "Ivy", "BackAlley", "SideAlley" },
		{ "Popdog", "Middle", "Stairs" },
		{ "Donut", "SideHall", "Courtyard" },
		{ "Highway", "Middle", "" },
	};
	for (int i = 0; i < sizeof(aliases); i++)
	{
		if (!StrEqual(position, aliases[i][0])) continue;
		for (int j = 1; j < 3; j++)
		{
			if (aliases[i][j][0] == '\0') continue;
			int place = PlaceIndex(aliases[i][j]);
			if (place == 0) continue;
			// Hold the place from its CT end, looking at its T end.
			int near = -1, far = -1;
			float bestNear = 1.0e12, bestFar = 1.0e12;
			for (int a = 0; a < g_areaCount; a++)
			{
				if (g_areaPlace[a] != place || !StandArea(a)) continue;
				float dc = GetVectorDistance(g_areaPos[a], g_ctSpawn), dt = GetVectorDistance(g_areaPos[a], g_tSpawn);
				if (dc < bestNear) { bestNear = dc; near = a; }
				if (dt < bestFar) { bestFar = dt; far = a; }
			}
			if (near == -1) continue;
			spot = g_areaHide[near];
			look = g_areaPos[far];
			return true;
		}
	}
	return false;
}

// What the plan asks of the human, in the chat.
void TellHuman()
{
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || IsFakeClient(c)) continue;
		int side = GetClientTeam(c);
		if (side == CS_TEAM_T)
		{
			char lane[64];
			LaneText(g_lane[c], lane, sizeof(lane));
			PrintToChat(c, "\x04[EM2026]\x01 Tática: \x03%s\x01 (%s). Você: %s%s.", g_tTactic, g_buyName[g_buy[TeamOf(c)]], lane,
				g_tTarget >= 0 ? (g_tTarget == 0 ? ", objetivo A" : ", objetivo B") : ", decidimos no meio do round");
		}
		else if (side == CS_TEAM_CT)
			PrintToChat(c, "\x04[EM2026]\x01 Tática: \x03%s\x01 (%s). Sua posição: \x03%s\x01.", g_ctTactic, g_buyName[g_buy[TeamOf(c)]], g_ctPos[c]);
	}
}

void LaneText(int r, char[] text, int size)
{
	if (r < 0 || r >= ROUTE_COUNT || g_routeLen[r] == 0) { strcopy(text, size, "com o time"); return; }
	// The places the route goes through, after the spawn and before the site.
	text[0] = '\0';
	int last = 0;
	for (int i = 0; i < g_routeEntry[r]; i++)
	{
		int p = g_areaPlace[g_route[r][i]];
		if (p == 0 || p == last || StrEqual(g_placeName[p], "TSpawn")) continue;
		last = p;
		if (text[0] != '\0') StrCat(text, size, " → ");
		StrCat(text, size, g_placeName[p]);
	}
	if (text[0] == '\0') strcopy(text, size, r == ROUTE_MID ? "meio" : "direto");
}

// =============================================================================== during the round

public Action Timer_Director(Handle timer)
{
	if (!Directing() || !g_roundLive || g_tour) return Plugin_Continue;
	float now = GetGameTime(), t = now - g_freezeEnd;
	if (g_cvDebug.BoolValue && RoundToFloor(t * 2.0) % 20 == 0) LogPositions(t);
	if (g_bombPlanted) { Bomb_Tick(now); return Plugin_Continue; }

	// T: the fake shows itself on one site, then the execute.
	if (!g_tFaked && (g_tFlags & (R_FAKE_A | R_FAKE_B)) && t > 22.0)
	{
		g_tFaked = true;
		int fakeSite = 1 - g_tTarget;
		for (int c = 1; c <= MaxClients; c++)
			if (IsBot(c, CS_TEAM_T) && (g_role[c] == ROLE_SUPPORT || g_role[c] == ROLE_TRADER))
			{
				if (HasWeapon(c, "weapon_smokegrenade")) StartThrow(c, NADE_SMOKE, g_ctEntryPos[fakeSite]);
				else if (HasWeapon(c, "weapon_flashbang")) StartThrow(c, NADE_FLASH, g_siteCenter[fakeSite]);
			}
		g_tExecAt = now + 8.0;
	}
	// T: switching lanes mid-round.
	if ((g_tFlags & R_SWITCH) && !g_tExecuted && t > 18.0 && t < 19.0)
		for (int c = 1; c <= MaxClients; c++)
			if (IsBot(c, CS_TEAM_T) && g_isLurker[c]) GoAlongAs(c, INTENT_LURK, ROUTE_A1, StagingIndex(ROUTE_A1, 900.0), true, 0.0);
	// T: the group meets before the execute.
	if ((g_tFlags & R_GROUP) && !g_tExecuted && now > g_tExecAt - 10.0 && now < g_tExecAt - 9.4)
	{
		int x = g_tTarget >= 0 ? g_tTarget : 0;
		int r = x == 0 ? ROUTE_A1 : ROUTE_B1;
		for (int c = 1; c <= MaxClients; c++)
			if (IsBot(c, CS_TEAM_T) && !g_isLurker[c]) GoAlongAs(c, INTENT_TAKE_CONTROL, r, StagingIndex(r, 650.0 + 110.0 * float(c % 4)), false, 0.0);
	}
	if (!g_tExecuted && now >= g_tExecAt) Execute();
	// The bomb: fetched when it is down, carried to the site when its carrier stopped short.
	if (g_tExecuted || !BombCarried()) MindTheBomb(now);

	// CT: a stack in the middle of the round, a late stack on the likely site.
	if (!g_ctStacked && (g_ctFlags & (R_CT_STACK_A | R_CT_STACK_B)) && t > 20.0)
	{
		g_ctStacked = true;
		Rotate((g_ctFlags & R_CT_STACK_A) ? 0 : 1, 2);
	}
	if (!g_ctLateStacked && (g_ctFlags & R_CT_LATE_STACK) && t > 60.0)
	{
		g_ctLateStacked = true;
		int site = g_contactTime[0] >= g_contactTime[1] ? 0 : 1;
		if (g_contactTime[0] > 0.0 || g_contactTime[1] > 0.0) Rotate(site, 2);
	}
	// CT: Ts on a site (seen, or heard: a teammate falling there, their shots): the others come.
	for (int s = 0; s < 2; s++)
	{
		g_siteThreat[s] *= 0.93;   // half of it gone in ~5 s
		if (g_ctRotated[s]) continue;
		int seen = TsNear(s, 1100.0);
		float threat = g_siteThreat[s] + float(seen);
		if (seen >= 2 || threat >= 3.0 || (seen >= 1 && (g_ctFlags & R_CT_ROTATE) && now - g_contactTime[s] < 3.0))
		{
			g_ctRotated[s] = true;
			Debug("CT rotation to %s: %d T seen, threat %.1f", s == 0 ? "A" : "B", seen, g_siteThreat[s]);
			Rotate(s, seen >= 3 || threat >= 5.0 ? 3 : 2);
		}
	}
	// A CT pushing early falls back to his spot.
	if ((g_ctFlags & (R_CT_PUSH | R_CT_AGGRESSIVE)) && t > 22.0 && t < 22.6)
		for (int c = 1; c <= MaxClients; c++)
			if (IsBot(c, CS_TEAM_CT) && g_midCT[c] && g_lane[c] < 0) Order(c, INTENT_GOTO_POS, g_midPos, g_midLook, false, 0.0);
	return Plugin_Continue;
}

bool IsBot(int c, int side) { return IsClientInGame(c) && IsFakeClient(c) && IsPlayerAlive(c) && GetClientTeam(c) == side; }

int TsNear(int site, float radius)
{
	int n = 0;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsPlayerAlive(c) || GetClientTeam(c) != CS_TEAM_T) continue;
		float p[3];
		GetClientAbsOrigin(c, p);
		if (GetVectorDistance(p, g_siteCenter[site]) < radius && SeenByCT(c)) n++;
	}
	return n;
}

bool SeenByCT(int t)
{
	float p[3];
	GetClientEyePosition(t, p);
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsPlayerAlive(c) || GetClientTeam(c) != CS_TEAM_CT) continue;
		float e[3];
		GetClientEyePosition(c, e);
		if (GetVectorDistance(e, p) > 2500.0) continue;
		TR_TraceRayFilter(e, p, MASK_VISIBLE, RayType_EndPoint, TraceWorldOnly);
		if (!TR_DidHit()) return true;
	}
	return false;
}

// Something heard near a site, for the CTs: `amount` more of threat on the nearest site.
void SiteThreat(const float at[3], float amount)
{
	for (int s = 0; s < 2; s++)
		if (GetVectorDistance(at, g_siteCenter[s]) < 1300.0 && GetVectorDistance(at, g_siteCenter[s]) <= GetVectorDistance(at, g_siteCenter[1 - s]))
			g_siteThreat[s] += amount;
}

// `count` CT bots not already there go to the site (the anchor of the other site stays).
void Rotate(int site, int count)
{
	int moved = 0;
	for (int c = 1; c <= MaxClients && moved < count; c++)
	{
		if (!IsBot(c, CS_TEAM_CT) || g_lane[c] == site) continue;
		if (g_lane[c] == 1 - site && CountLane(1 - site) <= 1) continue;
		int i = (moved + 1) % g_anchorCount[site];
		Order(c, INTENT_ROTATE, g_anchorPos[site][i], g_anchorLook[site][i], false, 0.0);
		g_lane[c] = site;
		moved++;
	}
	if (moved > 0) Debug("CT rotate %d to %s", moved, site == 0 ? "A" : "B");
}

int CountLane(int lane)
{
	int n = 0;
	for (int c = 1; c <= MaxClients; c++) if (IsBot(c, CS_TEAM_CT) && g_lane[c] == lane) n++;
	return n;
}

// A bot met an enemy: Ts on contact play go for that site; CTs note where the Ts are.
void OnContact(int c)
{
	if (!g_roundLive) return;
	float p[3];
	GetClientAbsOrigin(c, p);
	int site = GetVectorDistance(p, g_siteCenter[0]) <= GetVectorDistance(p, g_siteCenter[1]) ? 0 : 1;
	if (GetClientTeam(c) == CS_TEAM_CT) { g_contactTime[site] = GetGameTime(); CtUtility(site); return; }
	if (!g_tExecuted && (g_tFlags & R_CONTACT))
	{
		if (g_tTarget < 0) g_tTarget = site;
		g_tExecAt = GetGameTime();
	}
}

// The T execute: smoke the CT entrance, then everyone (but a lurker) into the site.
void Execute()
{
	g_tExecuted = true;
	if (g_tTarget < 0)
	{
		// Where the CTs were not seen.
		if (g_contactTime[0] != g_contactTime[1]) g_tTarget = g_contactTime[0] < g_contactTime[1] ? 0 : 1;
		else g_tTarget = GetRandomInt(0, 1);
	}
	int x = g_tTarget;
	bool smoke = false;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsBot(c, CS_TEAM_T)) continue;
		if (g_isLurker[c])
		{
			// The lurker comes from the other side once the site is being hit.
			float eg[3];
			ExecuteGoal(c, x, eg);
			Order(c, INTENT_EXECUTE, eg, g_ctEntryPos[x], false, 8.0);
			continue;
		}
		float delay = RoleDelay(g_role[c]);
		if (smoke && g_role[c] != ROLE_SUPPORT) delay += 1.5; // the smoke lands first
		// The order first: a throw (a lineup takes the bot to its spot) comes back to it.
		float eg[3];
		ExecuteGoal(c, x, eg);
		Order(c, INTENT_EXECUTE, eg, g_ctEntryPos[x], false, delay);
		if (g_tFlags & R_NO_SMOKE_WAIT) continue;
		// The site's recorded lineups (purpose "A ..." or "B ..."), smokes first.
		bool lineup = false;
		static const int kinds[3] = { NADE_SMOKE, NADE_FLASH, NADE_HE };
		for (int k = 0; k < 3 && !lineup; k++)
		{
			int lu = Lineup_ForSite(kinds[k], CS_TEAM_T, x, g_luUsed | g_luBad);
			if (lu != -1 && StartLineup(c, lu)) { lineup = true; if (kinds[k] == NADE_SMOKE) smoke = true; }
		}
		if (lineup || smoke || !HasWeapon(c, "weapon_smokegrenade")) continue;
		// None recorded: a smoke on the CT entrance, thrown by eye.
		float pos[3];
		GetClientAbsOrigin(c, pos);
		if (GetVectorDistance(pos, g_ctEntryPos[x]) < 2200.0)
		{
			StartThrow(c, NADE_SMOKE, g_ctEntryPos[x]);
			smoke = true;
		}
	}
	Debug("T execute on %s (%s)", x == 0 ? "A" : "B", g_tTactic);
}

public void Director_BombPlanted(Event event, const char[] name, bool dontBroadcast)
{
	if (!Directing() || !g_roundLive) return;
	g_bombPlanted = true;
	int planter = GetClientOfUserId(event.GetInt("userid"));
	float p[3];
	if (planter > 0 && IsClientInGame(planter)) GetClientAbsOrigin(planter, p); else p = g_siteCenter[0];
	int s = GetVectorDistance(p, g_siteCenter[0]) <= GetVectorDistance(p, g_siteCenter[1]) ? 0 : 1;
	float bomb[3];
	bomb = g_siteCenter[s];
	int planted = FindEntityByClassname(-1, "planted_c4");
	if (planted != -1) GetEntPropVector(planted, Prop_Data, "m_vecOrigin", bomb);
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsBot(c, CS_TEAM_T) || g_task[c] == TASK_PLANT || g_anchorCount[s] == 0) continue;
		// Post-plant: hold the site from cover, watching the CT side.
		int i = c % g_anchorCount[s];
		Order(c, INTENT_POSTPLANT, g_anchorPos[s][i], g_ctEntryPos[s], false, 0.0);
	}
	// The retake: one CT defuses, the others cover him (em2026_bomb.sp).
	Bomb_Planted(s, bomb);
	Debug("bomb planted on %s", s == 0 ? "A" : "B");
}

// Where everyone is (em2026_debug 1), every ten seconds.
void LogPositions(float t)
{
	static const char tasks[][] = { "free", "go", "hold", "plant", "defuse" };
	char line[1024], name[32], entry[96];
	for (int side = CS_TEAM_T; side <= CS_TEAM_CT; side++)
	{
		FormatEx(line, sizeof(line), "%.0fs %s:", t, side == CS_TEAM_T ? "T" : "CT");
		for (int c = 1; c <= MaxClients; c++)
		{
			if (!IsClientInGame(c) || !IsPlayerAlive(c) || GetClientTeam(c) != side) continue;
			float pos[3];
			GetClientAbsOrigin(c, pos);
			int a = AreaAt(pos);
			GetClientName(c, name, sizeof(name));
			FormatEx(entry, sizeof(entry), " %s@%s(%s,%d%s)", name, a >= 0 ? g_placeName[g_areaPlace[a]] : "?", tasks[g_task[c]], g_intent[c],
				GetGameTime() < g_engagedUntil[c] ? ",fight" : "");
			StrCat(line, sizeof(line), entry);
		}
		Debug("%s", line);
	}
}

bool BombCarried()
{
	for (int c = 1; c <= MaxClients; c++)
		if (IsClientInGame(c) && IsPlayerAlive(c) && GetClientTeam(c) == CS_TEAM_T && GetPlayerWeaponSlot(c, 4) != -1) return true;
	return false;
}

public void OnEntityCreated(int entity, const char[] classname)
{
	if (StrContains(classname, "_projectile") == -1) return;
	if (g_cvDebug != null && g_cvDebug.BoolValue) Debug("%s in the air", classname);
	MapData_Projectile(entity, classname);
}

// The bomb on the ground: the nearest T goes for it. Carried but short of the site after the
// execute: the carrier is sent on to plant.
void MindTheBomb(float now)
{
	int c4 = -1;
	if (!BombCarried())
	{
		int e = -1;
		while ((e = FindEntityByClassname(e, "weapon_c4")) != -1)
			if (GetEntPropEnt(e, Prop_Send, "m_hOwnerEntity") == -1) { c4 = e; break; }
		if (c4 == -1) return;
		float at[3];
		GetEntPropVector(c4, Prop_Data, "m_vecOrigin", at);
		int best = -1;
		float bestD = 1.0e9;
		for (int c = 1; c <= MaxClients; c++)
		{
			if (!IsBot(c, CS_TEAM_T)) continue;
			if (g_intent[c] == INTENT_FETCH_BOMB) return; // already on its way
			float p[3];
			GetClientAbsOrigin(c, p);
			float d = GetVectorDistance(p, at);
			if (d < bestD) { bestD = d; best = c; }
		}
		if (best == -1 || now < g_nextOrder[best]) return;
		g_nextOrder[best] = now + 3.0;
		g_nade[best] = NADE_NONE;
		Order(best, INTENT_FETCH_BOMB, at, at, false, 0.0);
		Debug("%N goes for the bomb", best);
		return;
	}
	int x = g_tTarget >= 0 ? g_tTarget : 0;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsBot(c, CS_TEAM_T) || GetPlayerWeaponSlot(c, 4) == -1) continue;
		if (g_task[c] == TASK_PLANT || g_task[c] == TASK_GO && g_intent[c] == INTENT_EXECUTE) continue;
		if (now < g_nextOrder[c]) continue;
		g_nextOrder[c] = now + 6.0;
		// It got short of the spot (blocked, or the spot outside the bomb zone): another one.
		bool short = g_intent[c] == INTENT_EXECUTE || g_arrivedShort[c];
		if (short) g_plantTry[c]++;
		float spot[3];
		PlantSpot(x, g_plantTry[c], spot);
		Order(c, INTENT_EXECUTE, spot, g_ctEntryPos[x], false, 0.0);
		if (short) Debug("%N looks for another plant spot (try %d)", c, g_plantTry[c]);
	}
}

// The bomb zones (func_bomb_target): each site's areas inside the zone nearest it.
void FindPlantAreas()
{
	g_plantCount[0] = 0;
	g_siteRadius[0] = 1.0e9;
	g_siteRadius[1] = 1.0e9;
	g_plantCount[1] = 0;
	float zMin[4][3], zMax[4][3];
	int zones = 0, e = -1;
	while ((e = FindEntityByClassname(e, "func_bomb_target")) != -1 && zones < 4)
	{
		if (!HasEntProp(e, Prop_Data, "m_vecMins")) continue;
		float o[3];
		GetEntPropVector(e, Prop_Data, "m_vecOrigin", o);
		GetEntPropVector(e, Prop_Data, "m_vecMins", zMin[zones]);
		GetEntPropVector(e, Prop_Data, "m_vecMaxs", zMax[zones]);
		AddVectors(zMin[zones], o, zMin[zones]);
		AddVectors(zMax[zones], o, zMax[zones]);
		zones++;
	}
	for (int s = 0; s < 2 && zones > 0; s++)
	{
		int z = 0;
		float best = 1.0e12, mid[3];
		for (int k = 0; k < zones; k++)
		{
			float m[3];
			for (int j = 0; j < 3; j++) m[j] = (zMin[k][j] + zMax[k][j]) * 0.5;
			float d = GetVectorDistance(m, g_siteCenter[s]);
			if (d < best) { best = d; z = k; mid = m; }
		}
		float half = 0.5 * SquareRoot(Pow(zMax[z][0] - zMin[z][0], 2.0) + Pow(zMax[z][1] - zMin[z][1], 2.0));
		g_siteRadius[s] = half + 500.0 > 1100.0 ? half + 500.0 : 1100.0;
		// Inside the zone (a margin off its edges), sorted by distance to its middle.
		float dist[MAX_PLANT];
		for (int a = 0; a < g_areaCount; a++)
		{
			float p[3];
			p = g_areaPos[a];
			if ((g_areaFlags[a] & 3) != 0) continue;
			if (p[0] < zMin[z][0] + 16.0 || p[0] > zMax[z][0] - 16.0 || p[1] < zMin[z][1] + 16.0 || p[1] > zMax[z][1] - 16.0) continue;
			if (p[2] < zMin[z][2] - 16.0 || p[2] > zMax[z][2]) continue;
			float d = GetVectorDistance(p, mid);
			int n = g_plantCount[s];
			if (n == MAX_PLANT && d >= dist[n - 1]) continue;
			if (n < MAX_PLANT) n = ++g_plantCount[s];
			int i = n - 1;
			while (i > 0 && dist[i - 1] > d) { dist[i] = dist[i - 1]; g_plantArea[s][i] = g_plantArea[s][i - 1]; i--; }
			dist[i] = d;
			g_plantArea[s][i] = a;
		}
	}
	LogMessage("[EM2026] bomb zones: %d; plant areas A %d, B %d", zones, g_plantCount[0], g_plantCount[1]);
}

// Where a T goes on the execute: the carrier to the bomb zone, the others spread over it.
void ExecuteGoal(int c, int x, float out[3])
{
	if (GetPlayerWeaponSlot(c, 4) != -1) { PlantSpot(x, 0, out); return; }
	// The others clear the site: each walks onto one of the spots a CT holds it from (the map's
	// positions of the site, else the director's anchor spots), so every corner gets checked.
	float spots[8][3];
	int n = SiteSpots(x, spots, 8);
	int k = 0;
	for (int o = 1; o < c; o++) if (IsBot(o, CS_TEAM_T) && GetPlayerWeaponSlot(o, 4) == -1) k++;
	if (n > 0 && k < n) out = spots[k];
	else if (g_plantCount[x] > 0) out = g_areaPos[g_plantArea[x][(1 + 3 * (c % 5)) % g_plantCount[x]]];
	else out = g_areaHide[g_siteArea[x]];
}

// The spots CTs hold site x from: the map's positions of the site, then the director's anchors.
int SiteSpots(int x, float[][] spots, int max)
{
	int n = MapData_SiteSpots(x, spots, max);
	for (int k = 0; k < g_anchorCount[x] && n < max; k++) { spots[n][0] = g_anchorPos[x][k][0]; spots[n][1] = g_anchorPos[x][k][1]; spots[n][2] = g_anchorPos[x][k][2]; n++; }
	return n;
}

// A place to plant on site x: the k-th area of its bomb zone, else (no zone found) its hiding spot,
// its centre, then the site's other areas, nearest the centre first (no crouch or jump areas).
void PlantSpot(int x, int k, float out[3])
{
	if (g_plantCount[x] > 0) { out = g_areaPos[g_plantArea[x][k % g_plantCount[x]]]; return; }
	int site = g_siteArea[x];
	if (k <= 0) { out = g_areaHide[site]; return; }
	if (k == 1) { out = g_areaPos[site]; return; }
	float last = 0.0;
	int pick = site;
	for (int n = 1; n < k; n++)
	{
		int best = -1;
		float bestD = 1.0e9;
		for (int a = 0; a < g_areaCount; a++)
		{
			if (g_areaPlace[a] != g_sitePlace[x] || (g_areaFlags[a] & 3) != 0 || a == site) continue;
			float d = GetVectorDistance(g_areaPos[a], g_areaPos[site]);
			if (d > last && d < bestD) { bestD = d; best = a; }
		}
		if (best == -1) break;
		pick = best;
		last = bestD;
	}
	out = g_areaPos[pick];
}

// Ts met at a site: the CTs' recorded lineups for it (purpose "A ..." or "B ...") go out once a
// round, each thrown by the nearest CT bot that has the grenade and is not fighting.
void CtUtility(int site)
{
	if (g_ctUtility[site] || g_bombPlanted) return;
	g_ctUtility[site] = true;
	static const int kinds[3] = { NADE_SMOKE, NADE_FLASH, NADE_HE };
	float now = GetGameTime();
	for (int k = 0; k < 3; k++)
	{
		int lu = Lineup_ForSite(kinds[k], CS_TEAM_CT, site, g_luUsed | g_luBad);
		if (lu == -1) continue;
		float origin[3], aim[3], land[3];
		bool jump;
		Lineup_Get(lu, origin, aim, jump, land);
		int best = -1;
		float bestD = 1.0e9;
		for (int c = 1; c <= MaxClients; c++)
		{
			if (!IsBot(c, CS_TEAM_CT) || g_nade[c] != NADE_NONE || now < g_engagedUntil[c] || !HasWeapon(c, g_nadeClass[kinds[k]])) continue;
			float p[3];
			GetClientAbsOrigin(c, p);
			float d = GetVectorDistance(p, origin);
			if (d < bestD) { bestD = d; best = c; }
		}
		if (best != -1) StartLineup(best, lu);
	}
}
