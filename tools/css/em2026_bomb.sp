// The bomb once it is down (included by em2026.sp; milestone M9).
//
//  - One CT defuses: the nearest bot, a kit counting as 400 units nearer. The others cover him from
//    the site's positions nearest the bomb (the map file's, else the director's anchor spots),
//    watching the Ts' ways in. If the defuser dies, the next one takes over.
//  - A cover CT who can get to one of the Ts' ways into the site without crossing it (and not much
//    further) comes in that way: the site is taken back from two sides.
//  - The Ts hear a defuse start: those within ~22 m run at the bomb.
//  - Nobody waits for the explosion next to it: a T leaves when what is left of the timer is barely
//    what he needs to run 1500 units from the bomb; a CT does the same when the defuse can't be done
//    in time (he isn't defusing yet, or the defuse started too late), and saves.
// The bomb's damage falls off with distance (CS:S: 500 damage over a 1750-unit radius, almost
// nothing past ~1500).

#define BM_SAFE 1500.0

float bm_pos[3];
int bm_site, bm_defuser, bm_role[MAXPLAYERS + 1];   // role: 0 none, 1 defuser, 2 cover, 3 fled
float bm_nextAssign, bm_blowAt;
// A cover CT coming in through the Ts' way: that point first, then his spot.
bool bm_hasVia[MAXPLAYERS + 1];
float bm_via[MAXPLAYERS + 1][3], bm_spot[MAXPLAYERS + 1][3], bm_watch[MAXPLAYERS + 1][3];

void Bomb_Init()
{
	HookEvent("bomb_begindefuse", Bomb_BeginDefuse);
	HookEvent("bomb_exploded", Bomb_Exploded);
	HookEvent("player_death", Bomb_Death);
}

public void Bomb_Exploded(Event event, const char[] name, bool dontBroadcast) { bm_blowAt = GetGameTime(); }

// Killed by the blast (telemetry): a death with no killer right after it.
public void Bomb_Death(Event event, const char[] name, bool dontBroadcast)
{
	if (bm_blowAt > 0.0 && GetGameTime() - bm_blowAt < 1.0 && GetClientOfUserId(event.GetInt("attacker")) == 0) tm_blastDeaths++;
}

// From the director's bomb_planted: the CTs' retake set up.
void Bomb_Planted(int s, const float bomb[3])
{
	bm_pos = bomb;
	bm_site = s;
	bm_defuser = 0;
	bm_nextAssign = 0.0;
	bm_blowAt = 0.0;
	for (int c = 0; c <= MaxClients; c++) { bm_role[c] = 0; bm_hasVia[c] = false; }
	Bomb_AssignCT();
}

// The defuser (and so the cover) is not this one: busy with the bomb or out of its way.
bool Bomb_Busy(int c) { return g_bombPlanted && (bm_role[c] == 1 || bm_role[c] == 3); }

static bool HasKit(int c) { return HasEntProp(c, Prop_Send, "m_bHasDefuser") && GetEntProp(c, Prop_Send, "m_bHasDefuser") != 0; }

static bool DefuserAlive() { return bm_defuser > 0 && IsBot(bm_defuser, CS_TEAM_CT) && bm_role[bm_defuser] == 1; }

// The defuser, then a cover spot for every other CT bot.
void Bomb_AssignCT()
{
	if (!DefuserAlive())
	{
		bm_defuser = 0;
		float best = 1.0e9;
		for (int c = 1; c <= MaxClients; c++)
		{
			if (!IsBot(c, CS_TEAM_CT) || bm_role[c] == 3) continue;
			float p[3];
			GetClientAbsOrigin(c, p);
			float score = GetVectorDistance(p, bm_pos) - (HasKit(c) ? 400.0 : 0.0);
			if (score < best) { best = score; bm_defuser = c; }
		}
		if (bm_defuser == 0) return;
		bm_role[bm_defuser] = 1;
		Order(bm_defuser, INTENT_RETAKE, bm_pos, bm_pos, false, 0.0);
		Debug("%N retakes to defuse", bm_defuser);
	}
	// The cover: the spots around the bomb (the map's positions of the site, else the anchors).
	float all[12][3], spots[12][3];
	int found = SiteSpots(bm_site, all, 12), n = 0;
	for (int i = 0; i < found; i++) if (GetVectorDistance(all[i], bm_pos) < 1200.0) spots[n++] = all[i];
	float watch[3];
	TEntry(bm_site, 0, 1, watch);
	int next = 0, flank = 0;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsBot(c, CS_TEAM_CT) || c == bm_defuser || bm_role[c] == 2 || bm_role[c] == 3) continue;
		bm_role[c] = 2;
		// Every other cover CT: through one of the Ts' ways in, when that is a fair way round.
		if (flank++ % 2 == 0 && Bomb_Via(c))
		{
			int pick = n > 0 ? next++ % n : 0;
			if (n > 0) bm_spot[c] = spots[pick];
			else bm_spot[c] = bm_pos;
			bm_watch[c] = bm_pos;
			Order(c, INTENT_ROTATE, bm_via[c], bm_pos, false, 0.0);
			Debug("%N retakes through the Ts' way in", c);
			continue;
		}
		if (n == 0)
		{
			// No spot known: a few metres from the bomb towards the Ts' way in.
			float dir[3], spot[3];
			SubtractVectors(watch, bm_pos, dir);
			NormalizeVector(dir, dir);
			for (int k = 0; k < 3; k++) spot[k] = bm_pos[k] + dir[k] * 250.0;
			int a = AreaAt(spot);
			if (a >= 0) spot = g_areaPos[a];
			Order(c, INTENT_ROTATE, spot, watch, false, 0.0);
			continue;
		}
		// The nearest spot to the bomb not given yet.
		int pick = next++ % n;
		Order(c, INTENT_ROTATE, spots[pick], watch, false, 0.0);
		Debug("%N covers the defuse", c);
	}
}

// Is there a way into the site from the Ts' side for bot c: the point a few areas out on one of
// their routes, a walk there that doesn't cross the site, at most 1.6 times the walk to the bomb?
static bool Bomb_Via(int c)
{
	static int path[MAX_ROUTE];
	float p[3];
	GetClientAbsOrigin(c, p);
	int from = AreaAt(p), to = AreaAt(bm_pos);
	if (from < 0 || to < 0 || FindPath(from, to, path, MAX_ROUTE, false) == 0) return false;
	float direct = g_gScore[to], bestCost = direct * 1.6;
	bool found = false;
	for (int k = 0; k < 2; k++)
	{
		float via[3];
		TEntry(bm_site, k, 5, via);
		int a = AreaAt(via);
		if (a < 0 || GetVectorDistance(via, bm_pos) < 500.0) continue;
		int n = FindPath(from, a, path, MAX_ROUTE, false);
		if (n == 0) continue;
		float cost = g_gScore[a] + GetVectorDistance(via, bm_pos);
		if (cost >= bestCost) continue;
		bool crosses = false;
		for (int i = 0; i < n && !crosses; i++) crosses = GetVectorDistance(g_areaPos[path[i]], bm_pos) < 700.0;
		if (crosses) continue;
		bestCost = cost;
		bm_via[c] = via;
		found = true;
	}
	bm_hasVia[c] = found;
	return found;
}

// Every half second after the plant (Timer_Director).
void Bomb_Tick(float now)
{
	int bomb = FindEntityByClassname(-1, "planted_c4");
	if (bomb == -1) return;
	float blow = GetEntPropFloat(bomb, Prop_Send, "m_flC4Blow"), left = blow - now;
	bool defusing = HasEntProp(bomb, Prop_Send, "m_flDefuseCountDown") && GetEntPropFloat(bomb, Prop_Send, "m_flDefuseCountDown") > now;
	bool willDefuse = defusing && GetEntPropFloat(bomb, Prop_Send, "m_flDefuseCountDown") < blow;
	if (!DefuserAlive() && now >= bm_nextAssign)
	{
		bm_nextAssign = now + 1.0;
		Bomb_AssignCT();
	}
	int atBomb = 0;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsBot(c, CS_TEAM_CT)) continue;
		float p[3];
		GetClientAbsOrigin(c, p);
		if (GetVectorDistance(p, bm_pos) < 100.0) atBomb++;
	}
	if (atBomb > tm_atBombMost) tm_atBombMost = atBomb;
	// The CTs coming in through the Ts' way: at that point (or stopped short), on to the site.
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!bm_hasVia[c] || !IsBot(c, CS_TEAM_CT) || bm_role[c] != 2) continue;
		float p[3];
		GetClientAbsOrigin(c, p);
		if (GetVectorDistance(p, bm_via[c]) > 160.0 && g_task[c] != TASK_HOLD) continue;
		bm_hasVia[c] = false;
		Order(c, INTENT_ROTATE, bm_spot[c], bm_watch[c], false, 0.0);
	}
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c) || !IsPlayerAlive(c) || bm_role[c] == 3) continue;
		int side = GetClientTeam(c);
		float p[3];
		GetClientAbsOrigin(c, p);
		float d = GetVectorDistance(p, bm_pos);
		if (d >= BM_SAFE) continue;
		float run = (BM_SAFE - d) / 220.0 + 1.5;
		bool flee;
		if (side == CS_TEAM_T) flee = left < run;
		else if (c == bm_defuser)
		{
			// Not defusing yet: the walk and the defuse must fit in what is left.
			float need = d / 230.0 + (HasKit(c) ? 5.0 : 10.0);
			bool busy = HasEntProp(c, Prop_Send, "m_bIsDefusing") && GetEntProp(c, Prop_Send, "m_bIsDefusing") != 0;
			flee = busy ? !willDefuse : left < need && left < run + 1.0;
		}
		else flee = !willDefuse && left < run;
		if (!flee) continue;
		Bomb_Flee(c, p);
	}
}

// Out of the blast: the spot 1600 to 2400 units from the bomb that is the shortest walk away.
static void Bomb_Flee(int c, const float p[3])
{
	bm_role[c] = 3;
	static float dist[MAX_AREAS];
	int from = AreaAt(p);
	if (from < 0) return;
	Flood(from, dist);
	int best = -1;
	float bestD = 1.0e9;
	for (int a = 0; a < g_areaCount; a++)
	{
		float b = GetVectorDistance(g_areaPos[a], bm_pos);
		if (b < 1600.0 || b > 2400.0 || dist[a] >= bestD || (g_areaFlags[a] & 3) != 0) continue;
		bestD = dist[a];
		best = a;
	}
	if (best == -1) return;
	g_nade[c] = NADE_NONE;
	Order(c, INTENT_ROTATE, g_areaPos[best], bm_pos, false, 0.0);
	Debug("%N runs from the bomb (%.0f units of walk)", c, bestD);
}

// A defuse heard: the Ts near enough swing on the bomb.
public void Bomb_BeginDefuse(Event event, const char[] name, bool dontBroadcast)
{
	if (!Directing() || !g_roundLive || !g_bombPlanted) return;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsBot(c, CS_TEAM_T) || bm_role[c] == 3) continue;
		float p[3];
		GetClientAbsOrigin(c, p);
		if (GetVectorDistance(p, bm_pos) > 2200.0) continue;
		g_nade[c] = NADE_NONE;
		Order(c, INTENT_POSTPLANT, bm_pos, bm_pos, false, 0.0);
		Debug("%N hears the defuse and goes at it", c);
	}
}
