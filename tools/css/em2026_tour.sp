// The tour (included by em2026.sp; milestones M2 and M3): a test run in which the bots, who don't
// fight (bot_zombie 1), walk the map's positions one after the other, and every trip is measured.
//
// The positions are the ones recorded for the map (em2026_mapdata.sp); a map with none yet tours the
// spots the director finds on its own (each site's anchor spots, mid, the rotation spot, each T
// route's staging spot, the sites). Every bot visits every position of its side, each bot starting
// at a different one. When all are done, data/em2026/telemetry/<label>/tour.json says, trip by trip,
// whether the bot got there, in how long and with how many new routes; then the round ends.
//
// python tools/css/harness.py --tour --label tour-dust2

#define TOUR_MAX 64
#define TOUR_TRIPS 1024

int tour_count[2];                       // 0 T, 1 CT
float tour_pos[2][TOUR_MAX][3], tour_look[2][TOUR_MAX][3];
char tour_name[2][TOUR_MAX][48];
int tour_next[MAXPLAYERS + 1], tour_done[MAXPLAYERS + 1];
float tour_tripStart[MAXPLAYERS + 1], tour_arrivedAt[MAXPLAYERS + 1];
bool tour_finished;
float tour_started;

char tour_tripBot[TOUR_TRIPS][32], tour_tripTarget[TOUR_TRIPS][48];
int tour_tripSide[TOUR_TRIPS], tour_tripRepaths[TOUR_TRIPS];
bool tour_tripReached[TOUR_TRIPS];
float tour_tripSeconds[TOUR_TRIPS], tour_tripShort[TOUR_TRIPS];
int tour_trips;

void Tour_Add(int s, const char[] name, const float pos[3], const float look[3])
{
	if (tour_count[s] >= TOUR_MAX) return;
	int i = tour_count[s]++;
	strcopy(tour_name[s][i], sizeof(tour_name[][]), name);
	tour_pos[s][i] = pos;
	tour_look[s][i] = look;
}

void Tour_Targets()
{
	tour_count[0] = 0;
	tour_count[1] = 0;
	float spot[3], look[3];
	char name[48];
	for (int i = 0; i < MapData_PositionCount(); i++)
	{
		int side = MapData_Position(i, name, sizeof(name), spot, look);
		if (side != CS_TEAM_CT) Tour_Add(0, name, spot, look);
		if (side != CS_TEAM_T) Tour_Add(1, name, spot, look);
	}
	if (tour_count[0] + tour_count[1] > 0) return;
	// Nothing recorded: the director's own spots, for both sides.
	for (int s = 0; s < 2; s++)
		for (int k = 0; k < g_anchorCount[s]; k++)
		{
			FormatEx(name, sizeof(name), "%s anchor %d", s == 0 ? "A" : "B", k + 1);
			for (int side = 0; side < 2; side++) Tour_Add(side, name, g_anchorPos[s][k], g_anchorLook[s][k]);
		}
	if (g_hasMid)
		for (int side = 0; side < 2; side++)
		{
			Tour_Add(side, "mid", g_midPos, g_midLook);
			Tour_Add(side, "mid push", g_midPushPos, g_midLook);
		}
	for (int side = 0; side < 2; side++) Tour_Add(side, "rotation", g_rotPos, g_rotLook);
	for (int r = 0; r < ROUTE_COUNT; r++)
	{
		if (g_routeLen[r] == 0) continue;
		int i = r == ROUTE_MID ? IndexAtFraction(r, 0.4) : StagingIndex(r, 900.0);
		int lookAt = i + 6 < g_routeLen[r] ? i + 6 : g_routeLen[r] - 1;
		FormatEx(name, sizeof(name), "route %d staging", r);
		for (int side = 0; side < 2; side++) Tour_Add(side, name, g_areaHide[g_route[r][i]], g_areaPos[g_route[r][lookAt]]);
	}
	for (int s = 0; s < 2; s++)
		for (int side = 0; side < 2; side++) Tour_Add(side, s == 0 ? "site A" : "site B", g_areaHide[g_siteArea[s]], g_ctEntryPos[s]);
}

// At the end of the freeze time, instead of the round's plan.
void Tour_Start()
{
	Tour_Targets();
	tour_trips = 0;
	tour_finished = false;
	tour_started = GetGameTime();
	int n = 0;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c) || !IsPlayerAlive(c)) continue;
		int s = GetClientTeam(c) == CS_TEAM_CT ? 1 : 0;
		tour_done[c] = 0;
		tour_next[c] = tour_count[s] > 0 ? (n++ * 3) % tour_count[s] : 0;
		tour_arrivedAt[c] = 0.0;
		Tour_Send(c);
	}
	LogMessage("[EM2026] tour: %d T and %d CT positions (%s)", tour_count[0], tour_count[1], MapData_PositionCount() > 0 ? "recorded" : "the director's own");
	CreateTimer(0.25, Timer_Tour, _, TIMER_REPEAT | TIMER_FLAG_NO_MAPCHANGE);
}

void Tour_Send(int c)
{
	int s = GetClientTeam(c) == CS_TEAM_CT ? 1 : 0;
	if (tour_done[c] >= tour_count[s]) { g_task[c] = TASK_HOLD; g_intent[c] = INTENT_HOLD; return; }
	int i = tour_next[c];
	tour_tripStart[c] = GetGameTime();
	Order(c, INTENT_GOTO_POS, tour_pos[s][i], tour_look[s][i], false, 0.0);
}

public Action Timer_Tour(Handle timer)
{
	if (!g_tour || tour_finished || !g_roundLive) return Plugin_Stop;
	float now = GetGameTime();
	bool busy = false;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c) || !IsPlayerAlive(c)) continue;
		int s = GetClientTeam(c) == CS_TEAM_CT ? 1 : 0;
		if (tour_done[c] >= tour_count[s]) continue;
		busy = true;
		if (g_task[c] == TASK_GO) continue;
		// There (or as far as it got): a second looking around, then the next one.
		if (tour_arrivedAt[c] == 0.0)
		{
			tour_arrivedAt[c] = now;
			int i = tour_next[c];
			float pos[3];
			GetClientAbsOrigin(c, pos);
			if (tour_trips < TOUR_TRIPS)
			{
				int t = tour_trips++;
				GetClientName(c, tour_tripBot[t], sizeof(tour_tripBot[]));
				strcopy(tour_tripTarget[t], sizeof(tour_tripTarget[]), tour_name[s][i]);
				tour_tripSide[t] = s;
				tour_tripShort[t] = GetVectorDistance(pos, tour_pos[s][i]);
				tour_tripReached[t] = !g_arrivedShort[c] && tour_tripShort[t] < 80.0;
				tour_tripSeconds[t] = now - tour_tripStart[c];
				tour_tripRepaths[t] = g_repaths[c];
				if (!tour_tripReached[t]) LogMessage("[EM2026] tour: %N did not reach %s (%.0f units short)", c, tour_name[s][i], tour_tripShort[t]);
			}
			continue;
		}
		if (now - tour_arrivedAt[c] < 1.0) continue;
		tour_arrivedAt[c] = 0.0;
		tour_done[c]++;
		tour_next[c] = (tour_next[c] + 1) % tour_count[s];
		Tour_Send(c);
	}
	if (busy && now - tour_started < 500.0) return Plugin_Continue;
	tour_finished = true;
	Tour_Write();
	if (g_survey) Survey_TourDone();
	CS_TerminateRound(2.0, CSRoundEnd_CTWin, true);
	return Plugin_Stop;
}

void Tour_Write()
{
	char dir[PLATFORM_MAX_PATH], path[PLATFORM_MAX_PATH], q1[80], q2[110], map[64];
	TelemetryDir(dir, sizeof(dir));
	FormatEx(path, sizeof(path), "%s/tour.json", dir);
	File f = OpenFile(path, "w");
	if (f == null) return;
	GetCurrentMap(map, sizeof(map));
	int reached = 0;
	for (int t = 0; t < tour_trips; t++) if (tour_tripReached[t]) reached++;
	f.WriteLine("{");
	f.WriteLine("  \"map\": \"%s\", \"recorded\": %s, \"positions_t\": %d, \"positions_ct\": %d,", map, MapData_PositionCount() > 0 ? "true" : "false", tour_count[0], tour_count[1]);
	f.WriteLine("  \"seconds\": %.1f, \"trips\": %d, \"reached\": %d,", GetGameTime() - tour_started, tour_trips, reached);
	f.WriteLine("  \"list\": [");
	for (int t = 0; t < tour_trips; t++)
	{
		JsonQuote(tour_tripBot[t], q1, sizeof(q1));
		JsonQuote(tour_tripTarget[t], q2, sizeof(q2));
		f.WriteLine("    {\"bot\": %s, \"side\": \"%s\", \"target\": %s, \"reached\": %s, \"seconds\": %.1f, \"short\": %.0f, \"repaths\": %d}%s",
			q1, tour_tripSide[t] == 1 ? "CT" : "T", q2, tour_tripReached[t] ? "true" : "false", tour_tripSeconds[t], tour_tripShort[t],
			tour_tripRepaths[t], t + 1 < tour_trips ? "," : "");
	}
	f.WriteLine("  ]");
	f.WriteLine("}");
	delete f;
	LogMessage("[EM2026] tour over: %d of %d trips reached their position", reached, tour_trips);
}
