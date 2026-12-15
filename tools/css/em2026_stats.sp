// Match statistics (included by em2026.sp): what result.json carries back to Esports Manager 2026,
// and what the telemetry reads about each round.
//
// Per player and map: kills, deaths, assists (41+ damage to an enemy a teammate killed), headshots,
// damage, rounds, KAST (rounds with a kill, an assist, survived or traded), clutches (the last
// alive of the team against one or more) and utility (grenades thrown, HE damage, enemies flashed).
// A death is traded when its killer dies to the victim's team within five seconds.

#define TRADE_WINDOW 5.0
#define MAX_ROUND_DEATHS 16
#define STAT_SLOTS (2 * MAX_MAPS * MAX_STATS)

char g_statName[STAT_SLOTS][64];
int g_statTeam[STAT_SLOTS], g_statMap[STAT_SLOTS];
int g_kills[STAT_SLOTS], g_deaths[STAT_SLOTS], g_assists[STAT_SLOTS], g_hs[STAT_SLOTS], g_dmg[STAT_SLOTS];
int g_statRounds[STAT_SLOTS], g_kast[STAT_SLOTS], g_clutchWon[STAT_SLOTS], g_clutchPlayed[STAT_SLOTS];
int g_nadeHe[STAT_SLOTS], g_nadeFlash[STAT_SLOTS], g_nadeSmoke[STAT_SLOTS], g_heDmg[STAT_SLOTS], g_flashed[STAT_SLOTS];
int g_statCount;

// The round.
bool g_inRound[MAXPLAYERS + 1], g_rKill[MAXPLAYERS + 1], g_rAssist[MAXPLAYERS + 1];
int g_rDmg[MAXPLAYERS + 1][MAXPLAYERS + 1];
int g_dVictim[MAX_ROUND_DEATHS], g_dKiller[MAX_ROUND_DEATHS], g_dCount;
float g_dTime[MAX_ROUND_DEATHS];
bool g_dTraded[MAX_ROUND_DEATHS];
int g_clutcher[2], g_clutchVs[2];
int g_lastFlashThrower;
float g_lastFlashTime;
int g_teamFlashes, g_teamHeHits; // the telemetry's (own team blinded or hurt)

void Stats_Init()
{
	HookEvent("round_freeze_end", Stats_FreezeEnd);
	HookEvent("weapon_fire", Stats_WeaponFire);
	HookEvent("flashbang_detonate", Stats_FlashDetonate);
	HookEvent("player_blind", Stats_Blind);
}

void Stats_Reset() { g_statCount = 0; }

void Stats_MapLive() { Stats_RoundStart(); }

int StatIndex(int client)
{
	int team = TeamOf(client);
	if (team < 0) return -1;
	char name[64];
	GetClientName(client, name, sizeof(name));
	for (int i = 0; i < g_statCount; i++)
		if (g_statMap[i] == g_mapIndex && g_statTeam[i] == team && StrEqual(g_statName[i], name)) return i;
	if (g_statCount >= STAT_SLOTS) return -1;
	int i = g_statCount++;
	strcopy(g_statName[i], 64, name);
	g_statTeam[i] = team;
	g_statMap[i] = g_mapIndex;
	g_kills[i] = 0; g_deaths[i] = 0; g_assists[i] = 0; g_hs[i] = 0; g_dmg[i] = 0;
	g_statRounds[i] = 0; g_kast[i] = 0; g_clutchWon[i] = 0; g_clutchPlayed[i] = 0;
	g_nadeHe[i] = 0; g_nadeFlash[i] = 0; g_nadeSmoke[i] = 0; g_heDmg[i] = 0; g_flashed[i] = 0;
	return i;
}

void Stats_RoundStart()
{
	for (int c = 0; c <= MaxClients; c++)
	{
		g_inRound[c] = false;
		g_rKill[c] = false;
		g_rAssist[c] = false;
		for (int v = 0; v <= MaxClients; v++) g_rDmg[c][v] = 0;
	}
	g_dCount = 0;
	g_clutcher[0] = 0; g_clutcher[1] = 0;
	g_teamFlashes = 0;
	g_teamHeHits = 0;
}

public void Stats_FreezeEnd(Event event, const char[] name, bool dontBroadcast)
{
	if (!g_active || !g_live) return;
	for (int c = 1; c <= MaxClients; c++) g_inRound[c] = IsClientInGame(c) && IsPlayerAlive(c) && TeamOf(c) >= 0;
}

int AliveOf(int team, int &last)
{
	int n = 0;
	last = 0;
	for (int c = 1; c <= MaxClients; c++)
		if (IsClientInGame(c) && IsPlayerAlive(c) && TeamOf(c) == team) { n++; last = c; }
	return n;
}

void Stats_Death(int victim, int attacker, bool headshot)
{
	if (victim <= 0 || !IsClientInGame(victim)) return;
	int v = StatIndex(victim);
	if (v >= 0) g_deaths[v]++;
	int vTeam = TeamOf(victim);
	bool enemyKill = attacker > 0 && attacker != victim && IsClientInGame(attacker) && TeamOf(attacker) != vTeam;
	if (enemyKill)
	{
		int a = StatIndex(attacker);
		if (a >= 0) { g_kills[a]++; if (headshot) g_hs[a]++; }
		g_rKill[attacker] = true;
		// Assists: the victim's other damage dealers.
		for (int c = 1; c <= MaxClients; c++)
		{
			if (c == attacker || g_rDmg[c][victim] < 41 || !IsClientInGame(c) || TeamOf(c) != TeamOf(attacker)) continue;
			int s = StatIndex(c);
			if (s >= 0) g_assists[s]++;
			g_rAssist[c] = true;
		}
	}
	float now = GetGameTime();
	// This death trades earlier ones: the victim killed a player of the attacker's team.
	if (enemyKill)
		for (int d = 0; d < g_dCount; d++)
			if (g_dKiller[d] == victim && !g_dTraded[d] && now - g_dTime[d] <= TRADE_WINDOW && IsClientInGame(g_dVictim[d]) && TeamOf(g_dVictim[d]) == TeamOf(attacker))
				g_dTraded[d] = true;
	if (g_dCount < MAX_ROUND_DEATHS)
	{
		g_dVictim[g_dCount] = victim;
		g_dKiller[g_dCount] = enemyKill ? attacker : 0;
		g_dTime[g_dCount] = now;
		g_dTraded[g_dCount] = false;
		g_dCount++;
	}
	// A clutch: the last of a team against one or more.
	for (int team = 0; team < 2; team++)
	{
		if (g_clutcher[team] != 0) continue;
		int last, other;
		if (AliveOf(team, last) == 1)
		{
			int vs = AliveOf(1 - team, other);
			if (vs >= 1) { g_clutcher[team] = last; g_clutchVs[team] = vs; }
		}
	}
}

void Stats_Hurt(int victim, int attacker, int damage, const char[] weapon)
{
	if (victim <= 0 || attacker <= 0 || attacker == victim || !IsClientInGame(victim) || !IsClientInGame(attacker)) return;
	bool he = StrEqual(weapon, "hegrenade");
	if (TeamOf(attacker) == TeamOf(victim))
	{
		if (he) { g_teamHeHits++; Debug("team HE: %N hurt %N for %d", attacker, victim, damage); }
		return;
	}
	int a = StatIndex(attacker);
	if (a >= 0)
	{
		g_dmg[a] += damage;
		if (he) g_heDmg[a] += damage;
	}
	g_rDmg[attacker][victim] += damage;
}

public void Stats_WeaponFire(Event event, const char[] name, bool dontBroadcast)
{
	if (!g_active || !g_live || g_mapOver) return;
	int c = GetClientOfUserId(event.GetInt("userid"));
	if (c <= 0) return;
	char weapon[32];
	event.GetString("weapon", weapon, sizeof(weapon));
	int s = -1;
	if (StrEqual(weapon, "hegrenade")) { s = StatIndex(c); if (s >= 0) g_nadeHe[s]++; }
	else if (StrEqual(weapon, "flashbang")) { s = StatIndex(c); if (s >= 0) g_nadeFlash[s]++; }
	else if (StrEqual(weapon, "smokegrenade")) { s = StatIndex(c); if (s >= 0) g_nadeSmoke[s]++; }
}

public void Stats_FlashDetonate(Event event, const char[] name, bool dontBroadcast)
{
	g_lastFlashThrower = GetClientOfUserId(event.GetInt("userid"));
	g_lastFlashTime = GetGameTime();
}

public void Stats_Blind(Event event, const char[] name, bool dontBroadcast)
{
	if (!g_active || !g_live || g_mapOver) return;
	int c = GetClientOfUserId(event.GetInt("userid"));
	int thrower = g_lastFlashThrower;
	if (c <= 0 || thrower <= 0 || c == thrower || !IsClientInGame(thrower) || GetGameTime() - g_lastFlashTime > 0.2) return;
	if (GetEntPropFloat(c, Prop_Send, "m_flFlashDuration") < 1.0) return;
	if (TeamOf(c) == TeamOf(thrower)) { g_teamFlashes++; return; }
	int s = StatIndex(thrower);
	if (s >= 0) g_flashed[s]++;
}

void Stats_RoundEnd(int winnerTeam)
{
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!g_inRound[c] || !IsClientInGame(c)) continue;
		int s = StatIndex(c);
		if (s < 0) continue;
		g_statRounds[s]++;
		bool traded = false;
		for (int d = 0; d < g_dCount; d++) if (g_dVictim[d] == c && g_dTraded[d]) traded = true;
		if (g_rKill[c] || g_rAssist[c] || IsPlayerAlive(c) || traded) g_kast[s]++;
	}
	for (int team = 0; team < 2; team++)
	{
		int c = g_clutcher[team];
		if (c <= 0 || !IsClientInGame(c)) continue;
		int s = StatIndex(c);
		if (s < 0) continue;
		g_clutchPlayed[s]++;
		if (winnerTeam == team) g_clutchWon[s]++;
	}
}

// The trades of the round, for the telemetry: deaths, traded deaths, and whether the first one was traded.
void Stats_Trades(int &deaths, int &traded, int &firstVictim, bool &firstTraded)
{
	deaths = g_dCount;
	traded = 0;
	for (int d = 0; d < g_dCount; d++) if (g_dTraded[d]) traded++;
	firstVictim = g_dCount > 0 ? g_dVictim[0] : 0;
	firstTraded = g_dCount > 0 && g_dTraded[0];
}

void Stats_WritePlayers(File f, int map)
{
	int n = 0, last = -1;
	for (int i = 0; i < g_statCount; i++) if (g_statMap[i] == map) { n++; last = i; }
	for (int i = 0; i < g_statCount; i++)
	{
		if (g_statMap[i] != map) continue;
		char q[96];
		JsonQuote(g_statName[i], q, sizeof(q));
		float adr = g_statRounds[i] > 0 ? float(g_dmg[i]) / float(g_statRounds[i]) : 0.0;
		float kast = g_statRounds[i] > 0 ? 100.0 * float(g_kast[i]) / float(g_statRounds[i]) : 0.0;
		f.WriteLine("       {\"name\": %s, \"team\": %d, \"kills\": %d, \"deaths\": %d, \"assists\": %d, \"headshots\": %d, \"damage\": %d, \"rounds\": %d, \"adr\": %.1f, \"kast\": %.1f, \"clutches_won\": %d, \"clutches_played\": %d, \"utility\": {\"he\": %d, \"flash\": %d, \"smoke\": %d, \"he_damage\": %d, \"enemies_flashed\": %d}}%s",
			q, g_statTeam[i], g_kills[i], g_deaths[i], g_assists[i], g_hs[i], g_dmg[i], g_statRounds[i], adr, kast, g_clutchWon[i], g_clutchPlayed[i],
			g_nadeHe[i], g_nadeFlash[i], g_nadeSmoke[i], g_heDmg[i], g_flashed[i], i == last ? "" : ",");
	}
}
