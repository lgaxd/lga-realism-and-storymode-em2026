// Telemetry of the bots (included by em2026.sp): how they behave, measured, for test runs.
//
// Four times a second, for every bot alive after the freeze time:
//   - idle: standing (under 20 u/s) out of a fight without an intention: the director's bots have
//     one while they hold a spot, wait for their start, throw, plant or defuse; the game's own
//     bots never declare one, so every still moment of theirs out of a fight counts;
//   - wall: looking at a wall or a prop closer than about a metre (40 units), out of a fight; an
//     event is half a second or more of it;
//   - stuck: two seconds of trying to move (its own commands) for under 32 units of progress;
//   - plan: 20 seconds after the freeze time, how far each CT is from the spot it was sent to.
// The aim (M8), for every bot's gun: shots, hits and head hits, kills and headshot kills, how many
// bullets the kill took (automatic weapons only), and the time
// from seeing the enemy to the first damage on it, to the kill, and from the first shot to the kill.
// The bullets of a kill are those the killer fired in the fight (shots under a second apart): one
// (a one-tap), two or three (taps, a short burst), four or more (a spray).
// And per round: the deaths and how many were traded (the first one too), the director's
// grenades that landed within about four metres (150 units) of what they were thrown at, the own
// team flashed or hurt by a grenade, the tactics, the winner and why.
//
// In a test run each round is written to data/em2026/telemetry/<label>/round_NN.json, and "done"
// when the run is over (tools/css/harness.py reads them).

#define TM_STEP 0.25
#define TM_WALL 40.0
#define TM_ON_TARGET 150.0
#define TM_SETUP_TIME 20.0

float tm_idle[MAXPLAYERS + 1], tm_wall[MAXPLAYERS + 1], tm_wallRun[MAXPLAYERS + 1];
int tm_wallEvents[MAXPLAYERS + 1], tm_stuckEvents[MAXPLAYERS + 1];
float tm_winStart[MAXPLAYERS + 1], tm_winPos[MAXPLAYERS + 1][3], tm_winMove[MAXPLAYERS + 1];
bool tm_cmdMove[MAXPLAYERS + 1];
float tm_cmdVel[MAXPLAYERS + 1][2];
float tm_combatUntil[MAXPLAYERS + 1];
float tm_planDist[MAXPLAYERS + 1];
bool tm_planMeasured[MAXPLAYERS + 1];
int tm_pendingKind[MAXPLAYERS + 1], tm_pendingLineup[MAXPLAYERS + 1];
float tm_pinSince[MAXPLAYERS + 1];
float tm_pendingTarget[MAXPLAYERS + 1][3];
int tm_scripted, tm_onTarget;
// The bomb (em2026_bomb.sp, em2026_move.sp): deaths in its blast, the most CTs on it at once, plant spots changed;
// and how long the bots held a grenade with its pin out.
int tm_blastDeaths, tm_atBombMost, tm_plantRetries;
float tm_pinHeld;
bool tm_roundOn, tm_bombPlanted;
float tm_freezeEnd;
char tm_names[MAXPLAYERS + 1][64];
int tm_round;

// The aim.
#define TA_MAX 96
int ta_shots, ta_hits, ta_headHits, ta_kills, ta_hsKills, ta_autoKills, ta_burstKills[3];
int ta_burst[MAXPLAYERS + 1];
float ta_lastShot[MAXPLAYERS + 1], ta_chainStart[MAXPLAYERS + 1];
float ta_seen[MAXPLAYERS + 1][MAXPLAYERS + 1], ta_spot[MAXPLAYERS + 1][MAXPLAYERS + 1];
bool ta_damaged[MAXPLAYERS + 1][MAXPLAYERS + 1];
// An enemy in plain view for 1.5 s without a shot from the bot: an ignored sighting.
bool ta_flagged[MAXPLAYERS + 1][MAXPLAYERS + 1];
int ta_sightings, ta_ignored;
float ta_ttd[TA_MAX], ta_ttk[TA_MAX], ta_ftk[TA_MAX];
int ta_nTtd, ta_nTtk, ta_nFtk;

void Telemetry_Init()
{
	HookEvent("round_freeze_end", Telemetry_FreezeEnd);
	HookEvent("flashbang_detonate", Telemetry_Detonate);
	HookEvent("hegrenade_detonate", Telemetry_Detonate);
	HookEvent("smokegrenade_detonate", Telemetry_Detonate);
	HookEvent("bomb_planted", Telemetry_Planted);
	HookEvent("weapon_fire", Telemetry_Fire);
	HookEvent("player_hurt", Telemetry_Hurt);
	HookEvent("player_death", Telemetry_Death);
}

void Telemetry_MapStart()
{
	Telemetry_RoundStart(); // the first round can start before the plugin sees it
	tm_round = 0;
	CreateTimer(TM_STEP, Timer_Telemetry, _, TIMER_REPEAT | TIMER_FLAG_NO_MAPCHANGE);
	CreateTimer(0.1, Timer_Spot, _, TIMER_REPEAT | TIMER_FLAG_NO_MAPCHANGE);
}

void Telemetry_RoundStart()
{
	tm_roundOn = false;
	tm_scripted = 0;
	tm_onTarget = 0;
	tm_bombPlanted = false;
	tm_blastDeaths = 0; tm_atBombMost = 0; tm_plantRetries = 0; tm_pinHeld = 0.0;
	ta_shots = 0; ta_hits = 0; ta_headHits = 0; ta_kills = 0; ta_hsKills = 0; ta_autoKills = 0;
	ta_burstKills[0] = 0; ta_burstKills[1] = 0; ta_burstKills[2] = 0;
	ta_nTtd = 0; ta_nTtk = 0; ta_nFtk = 0;
	ta_sightings = 0; ta_ignored = 0;
	for (int c = 0; c <= MaxClients; c++)
	{
		ta_burst[c] = 0; ta_lastShot[c] = 0.0; ta_chainStart[c] = 0.0;
		for (int e = 0; e <= MaxClients; e++) { ta_seen[c][e] = 0.0; ta_spot[c][e] = 0.0; ta_damaged[c][e] = false; ta_flagged[c][e] = false; }
		tm_idle[c] = 0.0; tm_wall[c] = 0.0; tm_wallRun[c] = 0.0;
		tm_wallEvents[c] = 0; tm_stuckEvents[c] = 0;
		tm_winStart[c] = 0.0; tm_winMove[c] = 0.0;
		tm_combatUntil[c] = 0.0;
		tm_planDist[c] = -1.0;
		tm_planMeasured[c] = false;
		tm_pendingKind[c] = 0;
	}
}

public void Telemetry_FreezeEnd(Event event, const char[] name, bool dontBroadcast)
{
	if (!g_active || !g_live) return;
	tm_roundOn = true;
	tm_freezeEnd = GetGameTime();
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c)) continue;
		GetClientName(c, tm_names[c], sizeof(tm_names[]));
		tm_winStart[c] = tm_freezeEnd;
		if (IsPlayerAlive(c)) GetClientAbsOrigin(c, tm_winPos[c]);
	}
}

public void Telemetry_Planted(Event event, const char[] name, bool dontBroadcast) { tm_bombPlanted = true; }

public void Telemetry_Fire(Event event, const char[] name, bool dontBroadcast)
{
	int c = GetClientOfUserId(event.GetInt("userid"));
	if (c <= 0) return;
	float now = GetGameTime();
	tm_combatUntil[c] = now + 2.0;
	char weapon[32];
	event.GetString("weapon", weapon, sizeof(weapon));
	if (!tm_roundOn || !IsFakeClient(c) || TaGunClass(weapon) == 0) return;
	ta_shots++;
	// A fight: shots under a second apart.
	if (now - ta_lastShot[c] > 1.0) { ta_chainStart[c] = now; ta_burst[c] = 0; }
	ta_burst[c]++;
	ta_lastShot[c] = now;
}

// 0 not a gun, 1 automatic (rifles, SMGs, the machine gun), 2 sniper rifle, 3 pistol, 4 shotgun.
int TaGunClass(const char[] weapon)
{
	if (StrContains(weapon, "knife") != -1 || StrContains(weapon, "grenade") != -1 || StrContains(weapon, "flashbang") != -1 || StrContains(weapon, "c4") != -1) return 0;
	if (StrContains(weapon, "awp") != -1 || StrContains(weapon, "scout") != -1 || StrContains(weapon, "g3sg1") != -1 || StrContains(weapon, "sg550") != -1) return 2;
	if (StrContains(weapon, "glock") != -1 || StrContains(weapon, "usp") != -1 || StrContains(weapon, "p228") != -1 || StrContains(weapon, "deagle") != -1
		|| StrContains(weapon, "elite") != -1 || StrContains(weapon, "fiveseven") != -1) return 3;
	if (StrContains(weapon, "m3") != -1 || StrContains(weapon, "xm1014") != -1) return 4;
	return 1;
}

bool TaEnemies(int a, int v)
{
	return a > 0 && v > 0 && a != v && IsClientInGame(a) && IsClientInGame(v) && IsFakeClient(a) && GetClientTeam(a) != GetClientTeam(v);
}

void TaPush(float[] list, int &n, float value) { if (n < TA_MAX) list[n++] = value; }

public void Telemetry_Hurt(Event event, const char[] name, bool dontBroadcast)
{
	if (!tm_roundOn) return;
	int v = GetClientOfUserId(event.GetInt("userid")), a = GetClientOfUserId(event.GetInt("attacker"));
	char weapon[32];
	event.GetString("weapon", weapon, sizeof(weapon));
	if (!TaEnemies(a, v) || TaGunClass(weapon) == 0) return;
	ta_hits++;
	if (event.GetInt("hitgroup") == 1) ta_headHits++;
	if (!ta_damaged[a][v] && ta_spot[a][v] > 0.0)
	{
		ta_damaged[a][v] = true;
		TaPush(ta_ttd, ta_nTtd, GetGameTime() - ta_spot[a][v]);
	}
}

public void Telemetry_Death(Event event, const char[] name, bool dontBroadcast)
{
	if (!tm_roundOn) return;
	int v = GetClientOfUserId(event.GetInt("userid")), a = GetClientOfUserId(event.GetInt("attacker"));
	char weapon[32];
	event.GetString("weapon", weapon, sizeof(weapon));
	int gun = TaGunClass(weapon);
	if (!TaEnemies(a, v) || gun == 0) return;
	float now = GetGameTime();
	ta_kills++;
	if (event.GetBool("headshot")) ta_hsKills++;
	if (gun == 1)
	{
		ta_autoKills++;
		int b = ta_burst[a];
		ta_burstKills[b <= 1 ? 0 : b <= 3 ? 1 : 2]++;
		ta_burst[a] = 0; // the next kill counts its own bullets
	}
	if (ta_spot[a][v] > 0.0) TaPush(ta_ttk, ta_nTtk, now - ta_spot[a][v]);
	if (ta_chainStart[a] > 0.0 && now - ta_lastShot[a] < 1.0) TaPush(ta_ftk, ta_nFtk, now - ta_chainStart[a]);
}

// Ten times a second: which enemies each bot can see (in its 90-degree view, nothing in the way).
// Seen again after more than a second out of sight is a new sighting.
public Action Timer_Spot(Handle timer)
{
	if (!g_active || !g_live || !tm_roundOn) return Plugin_Continue;
	float now = GetGameTime();
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c) || !IsPlayerAlive(c)) continue;
		int team = GetClientTeam(c);
		if (team < CS_TEAM_T) continue;
		float eye[3], ang[3], fwd[3];
		GetClientEyePosition(c, eye);
		GetClientEyeAngles(c, ang);
		GetAngleVectors(ang, fwd, NULL_VECTOR, NULL_VECTOR);
		for (int e = 1; e <= MaxClients; e++)
		{
			if (!IsClientInGame(e) || !IsPlayerAlive(e) || GetClientTeam(e) == team || GetClientTeam(e) < CS_TEAM_T) continue;
			float other[3], dir[3];
			GetClientEyePosition(e, other);
			other[2] -= 12.0;
			SubtractVectors(other, eye, dir);
			if (GetVectorLength(dir) > 4000.0) continue;
			NormalizeVector(dir, dir);
			if (GetVectorDotProduct(dir, fwd) < 0.7) continue;
			TR_TraceRayFilter(eye, other, MASK_VISIBLE, RayType_EndPoint, TmTraceWorld, c);
			if (TR_DidHit()) continue;
			if (now - ta_seen[c][e] > 1.0) { ta_spot[c][e] = now; ta_damaged[c][e] = false; ta_flagged[c][e] = false; ta_sightings++; }
			ta_seen[c][e] = now;
			if (!ta_flagged[c][e] && now - ta_spot[c][e] >= 1.5 && ta_lastShot[c] < ta_spot[c][e])
			{
				ta_flagged[c][e] = true;
				ta_ignored++;
				char held[32];
				GetClientWeapon(c, held, sizeof(held));
				float at[3];
				GetClientAbsOrigin(c, at);
				Debug("%N ignores %N in view for 1.5 s at %.0f units: task %d intent %d, engaged %s, combat target %d, %s, at %.0f %.0f %.0f", c, e,
					GetVectorDistance(eye, other), g_task[c], g_intent[c], now < g_engagedUntil[c] ? "yes" : "no", cb_target[c], held, at[0], at[1], at[2]);
			}
		}
	}
	return Plugin_Continue;
}

// The director throws a grenade at a target.
void Telemetry_ScriptedThrow(int c, int kind, const float target[3], int lineup = -1)
{
	tm_pendingKind[c] = kind;
	tm_pendingTarget[c] = target;
	tm_pendingLineup[c] = lineup;
}

// A throw given up before it left the hand: no landing to measure.
void Telemetry_ScriptedCancel(int c) { tm_pendingKind[c] = 0; }

public void Telemetry_Detonate(Event event, const char[] name, bool dontBroadcast)
{
	int c = GetClientOfUserId(event.GetInt("userid"));
	if (c <= 0 || tm_pendingKind[c] == 0) return;
	int kind = StrContains(name, "smoke") == 0 ? NADE_SMOKE : StrContains(name, "flash") == 0 ? NADE_FLASH : NADE_HE;
	if (kind != tm_pendingKind[c]) return;
	tm_pendingKind[c] = 0;
	float at[3];
	at[0] = event.GetFloat("x");
	at[1] = event.GetFloat("y");
	at[2] = event.GetFloat("z");
	tm_scripted++;
	float d = GetVectorDistance(at, tm_pendingTarget[c]);
	if (d <= TM_ON_TARGET) tm_onTarget++;
	if (d > 400.0 && tm_pendingLineup[c] >= 0) Director_LineupMissed(tm_pendingLineup[c], d);
	Debug("%N's %s landed %.0f units from its target", c, kind == NADE_SMOKE ? "smoke" : kind == NADE_FLASH ? "flash" : "HE", d);
}

// The command a player sends this tick, as it finally is (from em2026_move.sp's OnPlayerRunCmd: the
// vel that OnPlayerRunCmdPost passes is garbage on this 64-bit SourceMod).
void Telemetry_Command(int client, const float vel[3])
{
	if (client <= 0 || client > MaxClients) return;
	tm_cmdMove[client] = FloatAbs(vel[0]) > 50.0 || FloatAbs(vel[1]) > 50.0;
	tm_cmdVel[client][0] = vel[0];
	tm_cmdVel[client][1] = vel[1];
}

bool TmHasIntent(int c)
{
	if (GetEntProp(c, Prop_Send, "m_bIsDefusing")) return true;
	if (!Directing()) return false;
	float now = GetGameTime();
	if (g_nade[c] != NADE_NONE) return true;
	switch (g_task[c])
	{
		case TASK_HOLD, TASK_PLANT, TASK_DEFUSE: return true;
		case TASK_GO: return now < g_startAt[c];
	}
	return false;
}

public bool TmTraceWorld(int entity, int mask, int self) { return entity != self && (entity <= 0 || entity > MaxClients); }

public Action Timer_Telemetry(Handle timer)
{
	if (!g_active || !g_live || !tm_roundOn) return Plugin_Continue;
	float now = GetGameTime();
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c) || !IsPlayerAlive(c) || TeamOf(c) < 0) continue;
		bool fighting = now < tm_combatUntil[c] || (Directing() && now < g_engagedUntil[c]);
		if (!fighting && SeesEnemy(c)) { tm_combatUntil[c] = now + 1.0; fighting = true; }
		float pos[3], v[3];
		GetClientAbsOrigin(c, pos);
		GetEntPropVector(c, Prop_Data, "m_vecVelocity", v);
		float speed = SquareRoot(v[0] * v[0] + v[1] * v[1]);

		if (!fighting && speed < 20.0 && !TmHasIntent(c)) tm_idle[c] += TM_STEP;
		int held = GetEntPropEnt(c, Prop_Send, "m_hActiveWeapon");
		if (held > MaxClients && HasEntProp(held, Prop_Send, "m_bPinPulled") && GetEntProp(held, Prop_Send, "m_bPinPulled"))
		{
			tm_pinHeld += TM_STEP;
			if (tm_pinSince[c] == 0.0) tm_pinSince[c] = now;
			else if (now - tm_pinSince[c] >= 2.0 && now - tm_pinSince[c] < 2.0 + TM_STEP)
				Debug("%N has held a grenade's pin for 2 s (nade %d stage %d, task %d, intent %d%s)", c, g_nade[c], g_nadeStage[c], g_task[c], g_intent[c], fighting ? ", fighting" : "");
		}
		else tm_pinSince[c] = 0.0;

		// Looking at a wall.
		bool wall = false;
		float eye[3], ang[3], fwd[3], end[3], hit[3];
		if (!fighting)
		{
			GetClientEyePosition(c, eye);
			GetClientEyeAngles(c, ang);
			GetAngleVectors(ang, fwd, NULL_VECTOR, NULL_VECTOR);
			ScaleVector(fwd, TM_WALL);
			AddVectors(eye, fwd, end);
			TR_TraceRayFilter(eye, end, MASK_SOLID, RayType_EndPoint, TmTraceWorld, c);
			wall = TR_DidHit();
			TR_GetEndPosition(hit);
		}
		if (wall)
		{
			tm_wall[c] += TM_STEP;
			tm_wallRun[c] += TM_STEP;
			if (tm_wallRun[c] >= 0.5 && tm_wallRun[c] < 0.5 + TM_STEP)
			{
				tm_wallEvents[c]++;
				float want = ArcTangent2(g_holdLook[c][1] - eye[1], g_holdLook[c][0] - eye[0]) * 57.29578;
				Debug("wall: %N at %.0f %.0f %.0f (task %d, intent %d, nade %d/%d, speed %.0f) view %.0f/%.0f, hold yaw %.0f, wall %.0f away, hit entity %d",
					c, pos[0], pos[1], pos[2], g_task[c], g_intent[c], g_nade[c], g_nadeStage[c], speed, ang[0], ang[1], want, GetVectorDistance(eye, hit), TR_GetEntityIndex());
			}
		}
		else tm_wallRun[c] = 0.0;

		// Stuck: trying to move for two seconds without getting anywhere.
		if (tm_cmdMove[c] && !fighting) tm_winMove[c] += TM_STEP;
		if (now - tm_winStart[c] >= 2.0)
		{
			if (tm_winMove[c] >= 1.6 && GetVectorDistance(pos, tm_winPos[c]) < 32.0)
			{
				tm_stuckEvents[c]++;
				// What it was doing, and whether it is caught inside something solid.
				float mins[3] = { -16.0, -16.0, 0.0 }, maxs[3] = { 16.0, 16.0, 72.0 };
				TR_TraceHullFilter(pos, pos, mins, maxs, MASK_PLAYERSOLID, TmTraceWorld, c);
				int inside = TR_GetEntityIndex();
				char cls[32];
				if (inside > 0 && IsValidEntity(inside)) GetEntityClassname(inside, cls, sizeof(cls));
				Debug("stuck: %N at %.0f %.0f %.0f (task %d, intent %d, nade %d/%d, cmd %.0f %.0f%s%s)", c, pos[0], pos[1], pos[2],
					g_task[c], g_intent[c], g_nade[c], g_nadeStage[c], tm_cmdVel[c][0], tm_cmdVel[c][1], TR_StartSolid() ? ", in solid " : "", cls);
			}
			tm_winStart[c] = now;
			tm_winPos[c] = pos;
			tm_winMove[c] = 0.0;
		}

		// The setup: where each CT is against where it was sent, for those still on their setup (a CT
		// already rotating, trading or fighting is following the plan elsewhere: not measured).
		if (!tm_planMeasured[c] && now - tm_freezeEnd >= TM_SETUP_TIME && GetClientTeam(c) == CS_TEAM_CT)
		{
			tm_planMeasured[c] = true;
			if (Directing() && !fighting && (g_task[c] == TASK_HOLD || g_task[c] == TASK_GO) && (g_intent[c] == INTENT_HOLD || g_intent[c] == INTENT_GOTO_POS))
				tm_planDist[c] = GetVectorDistance(pos, g_goal[c]);
			else if (Directing()) Debug("setup: %N not measured (task %d, intent %d%s)", c, g_task[c], g_intent[c], fighting ? ", fighting" : "");
		}
	}
	return Plugin_Continue;
}

void Telemetry_RoundEnd(int winnerSide, int reason)
{
	tm_roundOn = false;
	tm_round++;
	if (!g_harness) return;
	char dir[PLATFORM_MAX_PATH], path[PLATFORM_MAX_PATH];
	TelemetryDir(dir, sizeof(dir));
	FormatEx(path, sizeof(path), "%s/round_%02d.json", dir, g_hPlayed + 1);
	File f = OpenFile(path, "w");
	if (f == null) { LogError("[EM2026] cannot write %s", path); return; }
	int deaths, traded, firstVictim;
	bool firstTraded;
	Stats_Trades(deaths, traded, firstVictim, firstTraded);
	char map[64], q[96], q2[96];
	GetCurrentMap(map, sizeof(map));
	f.WriteLine("{");
	f.WriteLine("  \"schema\": 1, \"map\": \"%s\", \"round\": %d, \"director\": %s,", map, g_hPlayed + 1, g_cvDirector.BoolValue ? "true" : "false");
	f.WriteLine("  \"winner\": \"%s\", \"reason\": %d, \"duration\": %.1f, \"bomb_planted\": %s,", winnerSide == CS_TEAM_T ? "T" : "CT", reason,
		GetGameTime() - tm_freezeEnd, tm_bombPlanted ? "true" : "false");
	JsonQuote(g_tTactic, q, sizeof(q));
	JsonQuote(g_ctTactic, q2, sizeof(q2));
	f.WriteLine("  \"tactic_t\": %s, \"tactic_ct\": %s,", q, q2);
	int firstSide = firstVictim > 0 && IsClientInGame(firstVictim) ? GetClientTeam(firstVictim) : 0;
	int firstTeam = TeamOf(firstVictim), firstSlot = SlotOf(firstVictim, firstTeam);
	f.WriteLine("  \"trades\": {\"deaths\": %d, \"traded\": %d, \"first_side\": \"%s\", \"first_role\": \"%s\", \"first_traded\": %s},", deaths, traded,
		firstSide == CS_TEAM_T ? "T" : firstSide == CS_TEAM_CT ? "CT" : "", firstSlot >= 0 ? g_playerRole[firstTeam][firstSlot] : "", firstTraded ? "true" : "false");
	f.WriteLine("  \"utility\": {\"scripted\": %d, \"on_target\": %d, \"team_flashes\": %d, \"team_he_hits\": %d, \"pin_held_s\": %.2f},", tm_scripted, tm_onTarget, g_teamFlashes, g_teamHeHits, tm_pinHeld);
	f.WriteLine("  \"bomb\": {\"blast_deaths\": %d, \"most_at_bomb\": %d, \"plant_retries\": %d},", tm_blastDeaths, tm_atBombMost, tm_plantRetries);
	f.WriteLine("  \"aim\": {\"shots\": %d, \"hits\": %d, \"head_hits\": %d, \"kills\": %d, \"hs_kills\": %d, \"auto_kills\": %d, \"burst_kills\": [%d, %d, %d], \"sightings\": %d, \"ignored\": %d,",
		ta_shots, ta_hits, ta_headHits, ta_kills, ta_hsKills, ta_autoKills, ta_burstKills[0], ta_burstKills[1], ta_burstKills[2], ta_sightings, ta_ignored);
	TaWriteList(f, "ttd", ta_ttd, ta_nTtd, ",");
	TaWriteList(f, "ttk", ta_ttk, ta_nTtk, ",");
	TaWriteList(f, "ftk", ta_ftk, ta_nFtk, "},");
	f.WriteLine("  \"bots\": [");
	int n = 0, total = 0;
	for (int c = 1; c <= MaxClients; c++) if (IsClientInGame(c) && IsFakeClient(c) && TeamOf(c) >= 0) total++;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c) || TeamOf(c) < 0) continue;
		int team = TeamOf(c), slot = SlotOf(c, team);
		JsonQuote(tm_names[c], q, sizeof(q));
		f.WriteLine("    {\"name\": %s, \"side\": \"%s\", \"role\": \"%s\", \"idle\": %.2f, \"wall\": %.2f, \"wall_events\": %d, \"stuck\": %d, \"plan_dist\": %.1f, \"alive\": %s}%s",
			q, GetClientTeam(c) == CS_TEAM_T ? "T" : "CT", slot >= 0 ? g_playerRole[team][slot] : "", tm_idle[c], tm_wall[c], tm_wallEvents[c], tm_stuckEvents[c],
			tm_planDist[c], IsPlayerAlive(c) ? "true" : "false", ++n < total ? "," : "");
	}
	f.WriteLine("  ]");
	f.WriteLine("}");
	delete f;
}

void TaWriteList(File f, const char[] key, const float[] list, int n, const char[] tail)
{
	char line[1024];
	FormatEx(line, sizeof(line), "    \"%s\": [", key);
	for (int i = 0; i < n; i++) Format(line, sizeof(line), "%s%s%.2f", line, i > 0 ? ", " : "", list[i]);
	Format(line, sizeof(line), "%s]%s", line, tail);
	f.WriteLine("%s", line);
}

void TelemetryDir(char[] dir, int size)
{
	char base[PLATFORM_MAX_PATH];
	DataPath(base, sizeof(base), "telemetry");
	if (!DirExists(base)) CreateDirectory(base, 511);
	FormatEx(dir, size, "%s/%s", base, g_hLabel);
	if (!DirExists(dir)) CreateDirectory(dir, 511);
}

void Telemetry_Done()
{
	char dir[PLATFORM_MAX_PATH], path[PLATFORM_MAX_PATH];
	TelemetryDir(dir, sizeof(dir));
	FormatEx(path, sizeof(path), "%s/done", dir);
	File f = OpenFile(path, "w");
	if (f != null) { f.WriteLine("%d", g_hPlayed); delete f; }
	LogMessage("[EM2026] test run %s: %d round(s) written", g_hLabel, g_hPlayed);
}

void Telemetry_PlantRetry() { tm_plantRetries++; }
