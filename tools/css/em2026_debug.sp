// Visual debugging on the map (included by em2026.sp), switched on with "em2026_beams 1":
// for every bot the director drives, its planned route (a line through the areas ahead), the spot
// it is going to (a ring) and where it looks (a short line from its eyes); T orange, CT blue.
// The bot a spectator follows also shows its intention in the hint box.

ConVar g_cvBeams;
int g_beamSprite = -1, g_haloSprite = -1;

void DebugDraw_Init()
{
	g_cvBeams = CreateConVar("em2026_beams", "0", "Draw the bots' routes, spots and aim on the map");
}

void DebugDraw_MapStart()
{
	g_beamSprite = PrecacheModel("materials/sprites/laserbeam.vmt");
	g_haloSprite = PrecacheModel("materials/sprites/halo01.vmt");
	CreateTimer(0.5, Timer_DebugDraw, _, TIMER_REPEAT | TIMER_FLAG_NO_MAPCHANGE);
}

public Action Timer_DebugDraw(Handle timer)
{
	if (!g_cvBeams.BoolValue || !Directing() || !g_roundLive || g_beamSprite == -1) return Plugin_Continue;
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c) || !IsPlayerAlive(c) || g_task[c] == TASK_FREE) continue;
		int color[4];
		if (GetClientTeam(c) == CS_TEAM_T) { color[0] = 255; color[1] = 140; color[2] = 0; }
		else { color[0] = 60; color[1] = 140; color[2] = 255; }
		color[3] = 200;
		float pos[3];
		GetClientAbsOrigin(c, pos);
		pos[2] += 8.0;
		if (g_task[c] == TASK_GO)
		{
			// The route ahead, at most 24 areas.
			float from[3];
			from = pos;
			int end = g_pathLen[c] < g_pathPos[c] + 24 ? g_pathLen[c] : g_pathPos[c] + 24;
			for (int i = g_pathPos[c]; i < end; i++)
			{
				float to[3];
				to = g_areaPos[g_path[c][i]];
				to[2] += 8.0;
				TE_SetupBeamPoints(from, to, g_beamSprite, g_haloSprite, 0, 0, 0.55, 2.0, 2.0, 0, 0.0, color, 0);
				TE_SendToAll();
				from = to;
			}
		}
		float goal[3];
		goal = g_goal[c];
		goal[2] += 6.0;
		TE_SetupBeamRingPoint(goal, 30.0, 31.0, g_beamSprite, g_haloSprite, 0, 0, 0.55, 3.0, 0.0, color, 0, 0);
		TE_SendToAll();
		// Where it looks.
		float eye[3], ang[3], fwd[3], aim[3];
		GetClientEyePosition(c, eye);
		GetClientEyeAngles(c, ang);
		GetAngleVectors(ang, fwd, NULL_VECTOR, NULL_VECTOR);
		ScaleVector(fwd, 120.0);
		AddVectors(eye, fwd, aim);
		int white[4] = { 255, 255, 255, 220 };
		TE_SetupBeamPoints(eye, aim, g_beamSprite, g_haloSprite, 0, 0, 0.55, 1.0, 1.0, 0, 0.0, white, 0);
		TE_SendToAll();
	}
	// The intention of the bot each spectator follows.
	for (int s = 1; s <= MaxClients; s++)
	{
		if (!IsClientInGame(s) || IsFakeClient(s) || IsPlayerAlive(s)) continue;
		int target = GetEntPropEnt(s, Prop_Send, "m_hObserverTarget");
		if (target <= 0 || target > MaxClients || !IsClientInGame(target) || !IsFakeClient(target)) continue;
		char intent[128];
		IntentText(target, intent, sizeof(intent));
		PrintHintText(s, "%N: %s", target, intent);
	}
	return Plugin_Continue;
}
