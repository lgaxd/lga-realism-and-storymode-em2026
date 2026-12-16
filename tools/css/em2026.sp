// Esports Manager 2026 match server for Counter-Strike: Source (Realism Overhaul, Features/CsSource.cs).
//
// The mod writes addons/sourcemod/data/em2026/match.json (the match contract, docs/css-match-contract.md)
// and starts the game on the first map. This plugin plays the series the way a match is played:
// the bots are the two rosters (their botprofile.db, written by the mod), the human is the player
// the CEO chose, sides switch at half time, a tie goes to overtime, and the next map of the series
// follows. After every round it writes addons/sourcemod/data/em2026/result.json for the mod.
//
// A match file with a "harness" section is a test run (tools/css/harness.py): bots only, faster
// time, a telemetry file per round, and the game quits after the rounds asked for.
//
// Without a match.json (or with an old one) the plugin does nothing.

#include <sourcemod>
#include <sdktools>
#include <cstrike>
#include <sdkhooks>

#pragma semicolon 1
#pragma newdecls required
#pragma dynamic 1048576

#define SCHEMA_VERSION 1
#define MAX_MAPS 5
#define MAX_STATS 16
#define MAX_MAP_ROUNDS 64

#define ATTR_SKILL 0
#define ATTR_REACTION 1
#define ATTR_RIFLE 2
#define ATTR_AWP 3
#define ATTR_PISTOL 4
#define ATTR_GRENADES 5
#define ATTR_CLUTCH 6
#define ATTR_TEAMWORK 7
#define ATTR_CREATIVITY 8
#define ATTR_TACTIC 9
#define ATTR_VISION 10
#define ATTR_STRESS 11
#define ATTR_FATIGUE 12
#define ATTR_COUNT 13

public Plugin myinfo =
{
	name = "EM2026 match",
	author = "Realism Overhaul",
	description = "Plays an Esports Manager 2026 match with bots named after its players",
	version = "2.0",
	url = ""
};

static const char g_attrKey[ATTR_COUNT][] =
{
	"skill", "reaction", "rifle", "awp", "pistol", "grenades", "clutch", "teamwork", "creativity", "tactic", "vision", "stress", "fatigue"
};

bool g_active;
char g_id[64];
KeyValues g_match;            // the match file
char g_maps[MAX_MAPS][64];
char g_emMaps[MAX_MAPS][16];  // Esports Manager 2026's map ids (dust, inferno...)
int g_mapCount, g_mapIndex, g_winsNeeded, g_winsA, g_winsB;
int g_maxRounds, g_otRounds, g_startMoney, g_otMoney, g_freeze, g_c4;
float g_roundTime;
char g_human[64];
int g_humanTeam;              // 0: team A, 1: team B
int g_startSideA;             // CS_TEAM_T or CS_TEAM_CT on the first map
char g_teamName[2][64];
char g_igl[2][64], g_style[2][16];
char g_players[2][5][64];
char g_playerRole[2][5][16];
float g_attr[2][5][ATTR_COUNT];
int g_playerCount[2];

// A test run.
bool g_harness, g_tour, g_survey, g_hSeries; // g_hSeries: a test run of the whole series (maps end, the next one loads)
int g_hRounds, g_hPlayed;
float g_hTimescale;
char g_hLabel[64];

int g_sideA;                  // the side team A plays now
int g_avatarSideA;            // the side whose bot picture is team A's logo now (0: as the mod wrote it)
int g_scoreA, g_scoreB, g_rounds, g_target, g_blockStart;
bool g_live, g_mapOver, g_resetEquip, g_seriesOver, g_botsAdded;
int g_resetMoney;
char g_schemaError[160];

int g_mapScoreA[MAX_MAPS], g_mapScoreB[MAX_MAPS];
bool g_mapDone[MAX_MAPS];
int g_roundWinner[MAX_MAPS][MAX_MAP_ROUNDS], g_roundReason[MAX_MAPS][MAX_MAP_ROUNDS], g_roundCount[MAX_MAPS];

#include "em2026_json.sp"
#include "em2026_stats.sp"
#include "em2026_director.sp"
#include "em2026_move.sp"
#include "em2026_combat.sp"
#include "em2026_crowd.sp"
#include "em2026_telemetry.sp"
#include "em2026_debug.sp"
#include "em2026_mapdata.sp"
#include "em2026_tour.sp"
#include "em2026_survey.sp"
#include "em2026_bomb.sp"

public void OnPluginStart()
{
	HookEvent("round_end", OnRoundEnd);
	HookEvent("round_start", OnRoundStart);
	HookEvent("player_death", OnPlayerDeath);
	HookEvent("player_hurt", OnPlayerHurt);
	AddCommandListener(OnJoinTeam, "jointeam");
	RegConsoleCmd("em_score", CmdScore, "Shows the series score");
	Stats_Init();
	Director_Init();
	Telemetry_Init();
	DebugDraw_Init();
	MapData_Init();
	Survey_Init();
	Bomb_Init();
	Combat_Init();
	Crowd_Init();
}

void DataPath(char[] buffer, int size, const char[] file)
{
	BuildPath(Path_SM, buffer, size, "data/em2026/%s", file);
}

bool LoadMatch()
{
	char path[PLATFORM_MAX_PATH];
	DataPath(path, sizeof(path), "match.json");
	if (!FileExists(path)) return false;
	KeyValues kv = new KeyValues("em2026");
	char error[160];
	if (!JsonFileToKv(path, kv, error, sizeof(error)))
	{
		LogError("[EM2026] match.json is not valid JSON: %s", error);
		delete kv;
		return false;
	}
	char id[64];
	kv.GetString("id", id, sizeof(id));
	int created = kv.GetNum("created", 0);
	if (id[0] == '\0' || GetTime() - created > 12 * 3600) { delete kv; return false; }
	int schema = kv.GetNum("schema", 0);
	if (schema != SCHEMA_VERSION)
	{
		// A mod and a plugin from different versions: say so, and play nothing.
		FormatEx(g_schemaError, sizeof(g_schemaError), "match.json has schema %d, this plugin reads schema %d: update the mod and run tools/css/install.py again", schema, SCHEMA_VERSION);
		LogError("[EM2026] %s", g_schemaError);
		strcopy(g_id, sizeof(g_id), id);
		WriteError();
		delete kv;
		return false;
	}
	g_schemaError[0] = '\0';
	if (g_active && StrEqual(id, g_id)) { delete kv; return true; } // the same series, next map
	strcopy(g_id, sizeof(g_id), id);
	delete g_match;
	g_match = kv;

	g_maxRounds = JGetInt(kv, "rules", "maxrounds", 24);
	g_otRounds = JGetInt(kv, "rules", "otrounds", 6);
	g_startMoney = JGetInt(kv, "rules", "startmoney", 800);
	g_otMoney = JGetInt(kv, "rules", "otmoney", 12500);
	g_freeze = JGetInt(kv, "rules", "freezetime", 15);
	g_c4 = JGetInt(kv, "rules", "c4timer", 40);
	g_roundTime = JGetFloat(kv, "rules", "roundtime", 1.92);
	g_winsNeeded = JGetInt(kv, "", "winsneeded", 1);
	g_humanTeam = JGetInt(kv, "human", "team", 0);
	JGet(kv, "human", "name", g_human, sizeof(g_human));
	char side[8];
	JGet(kv, "", "startside", side, sizeof(side), "t");
	g_startSideA = StrEqual(side, "ct", false) ? CS_TEAM_CT : CS_TEAM_T;

	g_mapCount = JCount(kv, "maps");
	if (g_mapCount > MAX_MAPS) g_mapCount = MAX_MAPS;
	char p[96];
	for (int m = 0; m < g_mapCount; m++)
	{
		FormatEx(p, sizeof(p), "maps/%d", m);
		JGet(kv, p, "css", g_maps[m], sizeof(g_maps[]));
		JGet(kv, p, "em", g_emMaps[m], sizeof(g_emMaps[]));
	}
	for (int t = 0; t < 2; t++)
	{
		FormatEx(p, sizeof(p), "teams/%d", t);
		JGet(kv, p, "name", g_teamName[t], sizeof(g_teamName[]));
		JGet(kv, p, "igl", g_igl[t], sizeof(g_igl[]));
		JGet(kv, p, "style", g_style[t], sizeof(g_style[]), "control");
		FormatEx(p, sizeof(p), "teams/%d/players", t);
		g_playerCount[t] = JCount(kv, p);
		if (g_playerCount[t] > 5) g_playerCount[t] = 5;
		for (int i = 0; i < g_playerCount[t]; i++)
		{
			FormatEx(p, sizeof(p), "teams/%d/players/%d", t, i);
			JGet(kv, p, "name", g_players[t][i], sizeof(g_players[][]));
			JGet(kv, p, "role", g_playerRole[t][i], sizeof(g_playerRole[][]), "Support");
			FormatEx(p, sizeof(p), "teams/%d/players/%d/attributes", t, i);
			for (int a = 0; a < ATTR_COUNT; a++) g_attr[t][i][a] = JGetFloat(kv, p, g_attrKey[a], a == ATTR_FATIGUE ? 0.0 : 0.5);
		}
	}

	Crowd_Load(kv);
	g_tour = false;
	g_survey = false;
	g_harness = JPath(kv, "harness");
	kv.Rewind();
	if (g_harness)
	{
		g_hRounds = JGetInt(kv, "harness", "rounds", 10);
		g_hTimescale = JGetFloat(kv, "harness", "timescale", 1.0);
		JGet(kv, "harness", "label", g_hLabel, sizeof(g_hLabel), "run");
		g_hPlayed = 0;
		g_hSeries = JGetInt(kv, "harness", "series", 0) != 0;
		g_human[0] = '\0';
		// Set now, not through the console: the first round must already play by them.
		g_cvDirector.SetBool(JGetInt(kv, "harness", "director", 1) != 0);
		g_cvDebug.SetBool(JGetInt(kv, "harness", "debug", 0) != 0);
		g_cvBeams.SetBool(JGetInt(kv, "harness", "beams", 0) != 0);
		g_tour = JGetInt(kv, "harness", "tour", 0) != 0;
		// The map survey (em2026_survey.sp): a tour first, so the same bots that don't fight.
		g_survey = JGetInt(kv, "harness", "survey", 0) != 0;
		if (g_survey) { g_tour = true; sv_phase = 0; }
		g_cvCombat.SetBool(JGetInt(kv, "harness", "combat", 1) != 0);
	}

	g_active = g_mapCount > 0;
	g_mapIndex = 0;
	g_winsA = 0;
	g_winsB = 0;
	g_seriesOver = false;
	for (int i = 0; i < MAX_MAPS; i++) { g_mapScoreA[i] = 0; g_mapScoreB[i] = 0; g_mapDone[i] = false; g_roundCount[i] = 0; }
	Stats_Reset();
	LogMessage("[EM2026] series %s: %d map(s), %s vs %s, human %s%s", g_id, g_mapCount, g_teamName[0], g_teamName[1], g_human, g_harness ? " (test run)" : "");
	return g_active;
}

public void OnMapStart()
{
	// The map's data works without a match too (recording positions: tools/css/record.py).
	cr_lan = false;
	bool match = LoadMatch();
	if (!match) g_active = false;
	Director_MapStart();
	Telemetry_MapStart();
	DebugDraw_MapStart();
	MapData_MapStart();
	if (!match) return;
	Crowd_MapStart();
	// The map we are on is the series' map still to play with its name; another one (the map cycle,
	// a vote, the console) is never played: the server changes to the series' next map.
	char map[64];
	GetCurrentMap(map, sizeof(map));
	int on = -1;
	for (int m = 0; m < g_mapCount; m++) if (!g_mapDone[m] && StrEqual(map, g_maps[m], false)) { on = m; break; }
	if (on == -1)
	{
		int next = NextSeriesMap();
		g_live = false;
		if (next == -1) return;
		g_mapIndex = next;
		LogMessage("[EM2026] %s is not the series' next map: changing to %s", map, g_maps[next]);
		CreateTimer(2.0, Timer_GoToSeriesMap, _, TIMER_FLAG_NO_MAPCHANGE);
		return;
	}
	g_mapIndex = on;
	g_live = false;
	g_mapOver = false;
	g_resetEquip = false;
	g_botsAdded = false;
	g_scoreA = 0;
	g_scoreB = 0;
	g_rounds = 0;
	g_target = g_maxRounds / 2 + 1;
	g_blockStart = 0;
	g_sideA = (g_mapIndex % 2 == 0) ? g_startSideA : Other(g_startSideA);
	CreateTimer(1.0, Timer_Setup, _, TIMER_FLAG_NO_MAPCHANGE);
}

int Other(int side) { return side == CS_TEAM_T ? CS_TEAM_CT : CS_TEAM_T; }

int SideOf(int team) { return team == 0 ? g_sideA : Other(g_sideA); }

// The team (0 A, 1 B) a client plays for, -1 for none.
int TeamOf(int client)
{
	if (client <= 0 || client > MaxClients || !IsClientInGame(client)) return -1;
	int side = GetClientTeam(client);
	if (side != CS_TEAM_T && side != CS_TEAM_CT) return -1;
	return side == g_sideA ? 0 : 1;
}

// The client's slot in its team's roster (by name), -1 if not in it.
int SlotOf(int client, int team)
{
	if (team < 0) return -1;
	char name[64];
	GetClientName(client, name, sizeof(name));
	for (int i = 0; i < g_playerCount[team]; i++) if (StrEqual(g_players[team][i], name)) return i;
	return -1;
}

float AttrOf(int client, int attr)
{
	int team = TeamOf(client);
	int slot = SlotOf(client, team);
	return slot < 0 ? 0.5 : g_attr[team][slot][attr];
}

public Action Timer_Setup(Handle timer)
{
	ServerCommand("mp_autoteambalance 0; mp_limitteams 0; mp_timelimit 0; mp_maxrounds 0; mp_winlimit 0; mp_fraglimit 0");
	ServerCommand("mp_startmoney %d; mp_freezetime %d; mp_roundtime %.2f; mp_c4timer %d; mp_buytime 0.25", g_startMoney, g_freeze, g_roundTime, g_c4);
	ServerCommand("mp_friendlyfire 1; mp_tkpunish 0; mp_autokick 0; mp_spawnprotectiontime 0; mp_forcecamera 1; mp_fadetoblack 0; sv_alltalk 0");
	ServerCommand("bot_quota_mode normal; bot_join_after_player 0; bot_auto_vacate 0; bot_defer_to_human 0; bot_allow_rogues 0; bot_difficulty 3; bot_chatter radio");
	ServerCommand("mp_humanteam %s", g_human[0] == '\0' ? "any" : SideOf(g_humanTeam) == CS_TEAM_T ? "t" : "ct");
	if (g_harness) ServerCommand("sv_cheats 1; host_timescale %.1f; mp_forcecamera 0", g_hTimescale);
	if (g_tour) ServerCommand("bot_zombie 1; mp_roundtime 9; mp_freezetime 2");
	ServerCommand("bot_kick; bot_quota 0");
	Avatars_Apply();
	CreateTimer(1.5, Timer_AddBots, _, TIMER_FLAG_NO_MAPCHANGE);
	return Plugin_Stop;
}

public Action Timer_AddBots(Handle timer)
{
	for (int t = 0; t < 2; t++)
		for (int i = 0; i < g_playerCount[t]; i++)
		{
			if (t == g_humanTeam && StrEqual(g_players[t][i], g_human)) continue;
			ServerCommand("bot_add_%s \"%s\"", SideOf(t) == CS_TEAM_T ? "t" : "ct", g_players[t][i]);
		}
	g_botsAdded = true;
	PrintToChatAll("\x04[EM2026]\x01 %s vs %s, mapa %d de %d (%s). Partida ao vivo quando você entrar no time.", g_teamName[0], g_teamName[1], g_mapIndex + 1, g_mapCount, g_maps[g_mapIndex]);
	CreateTimer(4.0, Timer_CheckRoster, _, TIMER_FLAG_NO_MAPCHANGE);
	if (g_human[0] == '\0')
	{
		// Bots only (a match to watch, or a test run).
		CreateTimer(5.0, Timer_GoLive, _, TIMER_FLAG_NO_MAPCHANGE);
		return Plugin_Stop;
	}
	for (int c = 1; c <= MaxClients; c++)
		if (IsClientInGame(c) && !IsFakeClient(c)) PlaceHuman(c);
	return Plugin_Stop;
}

// Every bot has its player's name and role (the check of the match contract).
public Action Timer_CheckRoster(Handle timer)
{
	int named = 0, missing = 0;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c)) continue;
		int team = TeamOf(c), slot = SlotOf(c, team);
		char name[64];
		GetClientName(c, name, sizeof(name));
		if (slot < 0) { missing++; LogMessage("[EM2026] roster: bot %s is not in %s's roster", name, team < 0 ? "any team" : g_teamName[team]); continue; }
		named++;
		LogMessage("[EM2026] roster: %s, %s (%s), %s", name, g_teamName[team], GetClientTeam(c) == CS_TEAM_T ? "T" : "CT", g_playerRole[team][slot]);
	}
	LogMessage("[EM2026] roster: %d bot(s) named after their players, %d not", named, missing);
	return Plugin_Stop;
}

public void OnClientPutInServer(int client)
{
	if (IsFakeClient(client)) return;
	if (g_schemaError[0] != '\0') { CreateTimer(5.0, Timer_SchemaError, GetClientUserId(client)); return; }
	if (!g_active || g_human[0] == '\0') return;
	CreateTimer(2.0, Timer_PlaceHuman, GetClientUserId(client), TIMER_FLAG_NO_MAPCHANGE);
}

public Action Timer_SchemaError(Handle timer, int userid)
{
	int client = GetClientOfUserId(userid);
	if (client > 0) PrintToChat(client, "\x04[EM2026]\x01 %s", g_schemaError);
	return Plugin_Stop;
}

public Action Timer_PlaceHuman(Handle timer, int userid)
{
	int client = GetClientOfUserId(userid);
	if (client > 0 && g_botsAdded) PlaceHuman(client);
	return Plugin_Stop;
}

void PlaceHuman(int client)
{
	if (g_human[0] != '\0') SetClientName(client, g_human);
	int side = SideOf(g_humanTeam);
	if (GetClientTeam(client) != side) ChangeClientTeam(client, side);
	if (!g_live) CreateTimer(3.0, Timer_GoLive, _, TIMER_FLAG_NO_MAPCHANGE);
}

public Action OnJoinTeam(int client, const char[] command, int argc)
{
	if (!g_active || client <= 0 || IsFakeClient(client)) return Plugin_Continue;
	char arg[8];
	GetCmdArg(1, arg, sizeof(arg));
	int team = StringToInt(arg);
	if (g_human[0] == '\0')
	{
		// Bots only: a human watches.
		if (team == CS_TEAM_SPECTATOR) return Plugin_Continue;
		ChangeClientTeam(client, CS_TEAM_SPECTATOR);
		return Plugin_Handled;
	}
	int side = SideOf(g_humanTeam);
	if (team == side) return Plugin_Continue;
	ChangeClientTeam(client, side);
	return Plugin_Handled;
}

public Action Timer_GoLive(Handle timer)
{
	if (g_live || !g_active) return Plugin_Stop;
	ServerCommand("mp_restartgame 3");
	CreateTimer(4.0, Timer_Live, _, TIMER_FLAG_NO_MAPCHANGE);
	return Plugin_Stop;
}

public Action Timer_Live(Handle timer)
{
	g_live = true;
	g_scoreA = 0;
	g_scoreB = 0;
	g_rounds = 0;
	g_roundCount[g_mapIndex] = 0;
	Stats_MapLive();
	UpdateTeamScores();
	PrintToChatAll("\x04[EM2026]\x01 AO VIVO! %s (%s) vs %s (%s). MR%d.", g_teamName[0], g_sideA == CS_TEAM_T ? "TR" : "CT", g_teamName[1], g_sideA == CS_TEAM_T ? "CT" : "TR", g_maxRounds / 2);
	PrintCenterTextAll("AO VIVO");
	WriteResult();
	return Plugin_Stop;
}

void UpdateTeamScores()
{
	SetTeamScore(g_sideA, g_scoreA);
	SetTeamScore(Other(g_sideA), g_scoreB);
}

public void OnPlayerDeath(Event event, const char[] name, bool dontBroadcast)
{
	if (!g_active || !g_live || g_mapOver) return;
	int victim = GetClientOfUserId(event.GetInt("userid")), attacker = GetClientOfUserId(event.GetInt("attacker"));
	Stats_Death(victim, attacker, event.GetBool("headshot"));
	Director_Death(victim, attacker);
	Crowd_Death(victim, attacker);
}

public void OnPlayerHurt(Event event, const char[] name, bool dontBroadcast)
{
	if (!g_active || !g_live || g_mapOver) return;
	int victim = GetClientOfUserId(event.GetInt("userid"));
	int attacker = GetClientOfUserId(event.GetInt("attacker"));
	Director_Hurt(victim);
	char weapon[32];
	event.GetString("weapon", weapon, sizeof(weapon));
	Stats_Hurt(victim, attacker, event.GetInt("dmg_health"), weapon);
}

public void OnRoundEnd(Event event, const char[] name, bool dontBroadcast)
{
	if (!g_active || !g_live || g_mapOver) return;
	int winner = event.GetInt("winner");
	if (winner != CS_TEAM_T && winner != CS_TEAM_CT) return;
	int winnerTeam = winner == g_sideA ? 0 : 1;
	int reason = event.GetInt("reason");
	Director_RoundEnd(winnerTeam);
	Crowd_RoundEnd(winnerTeam);
	Stats_RoundEnd(winnerTeam);
	Telemetry_RoundEnd(winner, reason);
	if (g_roundCount[g_mapIndex] < MAX_MAP_ROUNDS)
	{
		g_roundWinner[g_mapIndex][g_roundCount[g_mapIndex]] = winnerTeam;
		g_roundReason[g_mapIndex][g_roundCount[g_mapIndex]] = reason;
		g_roundCount[g_mapIndex]++;
	}
	if (winnerTeam == 0) g_scoreA++; else g_scoreB++;
	g_rounds++;
	g_mapScoreA[g_mapIndex] = g_scoreA;
	g_mapScoreB[g_mapIndex] = g_scoreB;
	CreateTimer(0.2, Timer_Scores, _, TIMER_FLAG_NO_MAPCHANGE);
	WriteResult();

	if (g_harness && ++g_hPlayed >= g_hRounds && !g_hSeries)
	{
		// The test run is over.
		g_mapOver = true;
		Telemetry_Done();
		CreateTimer(3.0, Timer_Quit);
		return;
	}
	if ((!g_harness || g_hSeries) && (g_scoreA >= g_target || g_scoreB >= g_target)) // a test run plays all its rounds, unless it plays the series
	{
		EndMap();
		return;
	}
	int half = g_rounds <= g_maxRounds ? g_maxRounds / 2 : g_blockStart + g_otRounds / 2;
	if (g_rounds == half)
	{
		PrintToChatAll("\x04[EM2026]\x01 Intervalo: %s %d x %d %s. Troca de lado.", g_teamName[0], g_scoreA, g_scoreB, g_teamName[1]);
		g_resetMoney = g_rounds <= g_maxRounds ? g_startMoney : g_otMoney;
		CreateTimer(3.0, Timer_Swap, _, TIMER_FLAG_NO_MAPCHANGE);
	}
	else if (g_rounds == (g_blockStart == 0 ? g_maxRounds : g_blockStart + g_otRounds))
	{
		// A tie: overtime, on the sides the teams finished on.
		g_blockStart = g_rounds;
		g_target += g_otRounds / 2;
		g_resetMoney = g_otMoney;
		g_resetEquip = true;
		PrintToChatAll("\x04[EM2026]\x01 Empate em %d x %d: prorrogação (MR%d, $%d).", g_scoreA, g_scoreB, g_otRounds / 2, g_otMoney);
	}
}

public Action Timer_Scores(Handle timer)
{
	UpdateTeamScores();
	return Plugin_Stop;
}

public Action Timer_Swap(Handle timer)
{
	g_sideA = Other(g_sideA);
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c)) continue;
		int side = GetClientTeam(c);
		if (side != CS_TEAM_T && side != CS_TEAM_CT) continue;
		CS_SwitchTeam(c, Other(side));
		CS_UpdateClientModel(c);
	}
	ServerCommand("mp_humanteam %s", g_human[0] == '\0' ? "any" : SideOf(g_humanTeam) == CS_TEAM_T ? "t" : "ct");
	UpdateTeamScores();
	g_resetEquip = true;
	Director_HalfSwitch();
	Avatars_Apply();
	WriteResult();
	return Plugin_Stop;
}

// The bots' pictures are the teams' logos. Counter-Strike: Source shows a bot with its side's
// default picture (materials/vgui/avatar_default_64 for a CT, avatar_default-t_64 for a T); the
// mod writes both logos (em2026_team0/1_64) and those two files in custom/em2026 for the first
// map's sides. When the sides change, the logos change files and the textures are reloaded.
// Nothing happens without the logos (a test run).
#define AVATAR_DIR "custom/em2026/materials/vgui"
void Avatars_Apply()
{
	if (g_avatarSideA == 0) g_avatarSideA = g_startSideA;
	if (g_avatarSideA == g_sideA) return;
	char team[2][PLATFORM_MAX_PATH];
	for (int t = 0; t < 2; t++)
	{
		Format(team[t], sizeof(team[]), "%s/em2026_team%d_64.vtf", AVATAR_DIR, t);
		if (!FileExists(team[t])) return;
	}
	int ctTeam = g_sideA == CS_TEAM_CT ? 0 : 1;
	if (!Avatars_Copy(team[ctTeam], AVATAR_DIR ... "/avatar_default_64.vtf")
		|| !Avatars_Copy(team[1 - ctTeam], AVATAR_DIR ... "/avatar_default-t_64.vtf"))
	{
		LogError("[EM2026] could not swap the bots' pictures");
		return;
	}
	g_avatarSideA = g_sideA;
	// The client keeps textures it has loaded; this command reloads them (a cheat in some builds).
	int flags = GetCommandFlags("mat_reloadallmaterials");
	if (flags != INVALID_FCVAR_FLAGS) SetCommandFlags("mat_reloadallmaterials", flags & ~FCVAR_CHEAT);
	ServerCommand("mat_reloadallmaterials");
	ServerExecute();
	if (flags != INVALID_FCVAR_FLAGS) SetCommandFlags("mat_reloadallmaterials", flags);
	LogMessage("[EM2026] bot pictures: %s on CT, %s on T", g_teamName[ctTeam], g_teamName[1 - ctTeam]);
}

bool Avatars_Copy(const char[] from, const char[] to)
{
	File src = OpenFile(from, "rb");
	if (src == null) return false;
	File dst = OpenFile(to, "wb");
	if (dst == null) { delete src; return false; }
	int buf[1024];
	int n;
	while ((n = src.Read(buf, sizeof(buf), 1)) > 0) dst.Write(buf, n, 1);
	delete src;
	delete dst;
	return true;
}

public void OnRoundStart(Event event, const char[] name, bool dontBroadcast)
{
	if (!g_active || !g_live) return;
	Stats_RoundStart();
	Telemetry_RoundStart();
	Combat_RoundStart();
	Crowd_RoundStart();
	if (!g_resetEquip) { Director_RoundStart(); return; }
	g_resetEquip = false;
	CreateTimer(0.1, Timer_Reset, _, TIMER_FLAG_NO_MAPCHANGE);
}

public Action Timer_Reset(Handle timer)
{
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsPlayerAlive(c)) continue;
		int side = GetClientTeam(c);
		if (side != CS_TEAM_T && side != CS_TEAM_CT) continue;
		for (int slot = 0; slot <= 3; slot++)
		{
			if (slot == 2) continue; // the knife stays
			int weapon;
			while ((weapon = GetPlayerWeaponSlot(c, slot)) != -1)
			{
				RemovePlayerItem(c, weapon);
				AcceptEntityInput(weapon, "Kill");
			}
		}
		GivePlayerItem(c, side == CS_TEAM_T ? "weapon_glock" : "weapon_usp");
		SetEntProp(c, Prop_Send, "m_ArmorValue", 0);
		SetEntProp(c, Prop_Send, "m_bHasHelmet", 0);
		if (side == CS_TEAM_CT) SetEntProp(c, Prop_Send, "m_bHasDefuser", 0);
		SetEntProp(c, Prop_Send, "m_iAccount", g_resetMoney);
	}
	Director_RoundStart();
	return Plugin_Stop;
}

void EndMap()
{
	g_mapOver = true;
	g_mapDone[g_mapIndex] = true;
	bool aWon = g_scoreA > g_scoreB;
	if (aWon) g_winsA++; else g_winsB++;
	g_seriesOver = g_winsA >= g_winsNeeded || g_winsB >= g_winsNeeded || NextSeriesMap() == -1;
	WriteResult();
	char winner[64];
	strcopy(winner, sizeof(winner), aWon ? g_teamName[0] : g_teamName[1]);
	int hi = aWon ? g_scoreA : g_scoreB, lo = aWon ? g_scoreB : g_scoreA;
	for (int k = 0; k < 3; k++)
		PrintToChatAll("\x04[EM2026]\x01 FIM DE MAPA: \x03%s\x01 vence %s por %d x %d. Série: %s %d x %d %s.", winner, g_maps[g_mapIndex], hi, lo,
			g_teamName[0], g_winsA, g_winsB, g_teamName[1]);
	for (int c = 1; c <= MaxClients; c++) if (IsClientInGame(c) && !IsFakeClient(c)) PrintHintText(c, "%s vence o mapa: %d x %d", winner, hi, lo);
	if (g_seriesOver) PrintCenterTextAll("%s VENCE O MAPA %d x %d. Fim da série: voltando ao Esports Manager.", winner, hi, lo);
	else PrintCenterTextAll("%s VENCE O MAPA %d x %d. Próximo mapa: %s.", winner, hi, lo, g_maps[NextSeriesMap()]);
	// The game's own end of a match: the final scoreboard on every screen, nobody plays on. The map
	// changes (or the game quits) from here, before the game's own intermission is over.
	// Set now: the game reads both when the match ends, and a ServerCommand runs a frame late (the
	// game then went to the map cycle's next map before ours).
	FindConVar("mp_chattime").IntValue = g_seriesOver ? 40 : 20;
	int next = NextSeriesMap();
	if (next != -1)
	{
		SetNextMap(g_maps[next]);
		ConVar level = FindConVar("nextlevel");
		if (level != null) level.SetString(g_maps[next]);
	}
	int end = CreateEntityByName("game_end");
	if (end != -1 && DispatchSpawn(end)) AcceptEntityInput(end, "EndGame");
	CreateTimer(g_seriesOver ? 12.0 : 10.0, g_seriesOver ? Timer_Quit : Timer_NextMap, _, TIMER_FLAG_NO_MAPCHANGE);
}

public Action Timer_NextMap(Handle timer)
{
	int next = NextSeriesMap();
	if (next == -1) { ServerCommand("quit"); return Plugin_Stop; }
	g_mapIndex = next;
	ForceChangeLevel(g_maps[next], "EM2026: the series' next map");
	return Plugin_Stop;
}

public Action Timer_GoToSeriesMap(Handle timer)
{
	ForceChangeLevel(g_maps[g_mapIndex], "EM2026: the series' next map");
	return Plugin_Stop;
}

// The first map of the series not played yet, -1 when none is left.
int NextSeriesMap()
{
	for (int m = 0; m < g_mapCount; m++) if (!g_mapDone[m]) return m;
	return -1;
}

public Action Timer_Quit(Handle timer)
{
	ServerCommand("quit");
	return Plugin_Stop;
}

public Action CmdScore(int client, int args)
{
	if (!g_active) return Plugin_Handled;
	ReplyToCommand(client, "[EM2026] %s %d x %d %s (mapa %d), série %d x %d", g_teamName[0], g_scoreA, g_scoreB, g_teamName[1], g_mapIndex + 1, g_winsA, g_winsB);
	return Plugin_Handled;
}

// ---- result.json (schema in docs/css-match-contract.md)

File OpenTemp(char[] path, int size, char[] temp, int tempSize, const char[] name)
{
	char file[64];
	DataPath(path, size, name);
	FormatEx(file, sizeof(file), "%s.tmp", name);
	DataPath(temp, tempSize, file);
	return OpenFile(temp, "w");
}

void CommitTemp(const char[] path, const char[] temp)
{
	DeleteFile(path);
	RenameFile(path, temp);
}

void WriteError()
{
	char path[PLATFORM_MAX_PATH], temp[PLATFORM_MAX_PATH], q[192], idq[96];
	File f = OpenTemp(path, sizeof(path), temp, sizeof(temp), "result.json");
	if (f == null) return;
	JsonQuote(g_schemaError, q, sizeof(q));
	JsonQuote(g_id, idq, sizeof(idq));
	f.WriteLine("{\"schema\": %d, \"id\": %s, \"error\": %s, \"maps\": [], \"end\": true}", SCHEMA_VERSION, idq, q);
	delete f;
	CommitTemp(path, temp);
}

void WriteResult()
{
	char path[PLATFORM_MAX_PATH], temp[PLATFORM_MAX_PATH], q[160];
	File f = OpenTemp(path, sizeof(path), temp, sizeof(temp), "result.json");
	if (f == null) return;
	JsonQuote(g_id, q, sizeof(q));
	f.WriteLine("{");
	f.WriteLine("  \"schema\": %d,", SCHEMA_VERSION);
	f.WriteLine("  \"id\": %s,", q);
	f.WriteLine("  \"maps\": [");
	int last = g_mapIndex < g_mapCount ? g_mapIndex : g_mapCount - 1;
	for (int m = 0; m <= last; m++)
	{
		JsonQuote(g_maps[m], q, sizeof(q));
		f.WriteLine("    {\"index\": %d, \"map\": %s, \"score\": [%d, %d], \"done\": %s,", m, q, g_mapScoreA[m], g_mapScoreB[m], g_mapDone[m] ? "true" : "false");
		f.WriteLine("     \"rounds\": [");
		for (int r = 0; r < g_roundCount[m]; r++)
			f.WriteLine("       {\"winner\": %d, \"reason\": %d}%s", g_roundWinner[m][r], g_roundReason[m][r], r + 1 < g_roundCount[m] ? "," : "");
		f.WriteLine("     ],");
		f.WriteLine("     \"players\": [");
		Stats_WritePlayers(f, m);
		f.WriteLine("     ]}%s", m < last ? "," : "");
	}
	f.WriteLine("  ],");
	f.WriteLine("  \"end\": %s", g_seriesOver ? "true" : "false");
	f.WriteLine("}");
	delete f;
	CommitTemp(path, temp);
}
