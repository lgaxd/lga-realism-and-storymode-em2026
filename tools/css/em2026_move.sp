// The bots' movement and aim out of fights (included by em2026.sp after the director, milestone M3).
//
// Every bot the director drives always has an intention (go to its position, hold an angle,
// rotate, wait for the push, lurk, execute, plant, defuse, fetch the bomb...: INTENT_* in the
// director) and a motor task that carries it out:
//   - GO: along its route on the navigation mesh, steering to the furthest point of the route it
//     can walk to in a straight line; jumping only where the mesh says so or over a low obstacle,
//     crouching where it must; walking (silent) near the enemy unless the plan runs; the knife out
//     on a long run with nobody around; round a teammate in the way, or slower behind one;
//   - HOLD: still, aiming where an enemy would come from;
//   - PLANT / DEFUSE: the bomb.
// The view turns at a human speed: on the move it pre-aims the furthest point of the route it can
// see, at head height (corners as they open); holding, the position's angle, or, if that is a wall
// at arm's length, the most open direction towards the enemy.
// A watchdog keeps it from getting stuck: a jump or a step aside when it stops, a new route
// without the area that blocked it when the route stops getting shorter, and at last holding where
// it is: never standing there without a reason, never handed back to the game's AI.
// The moment it sees an enemy, is shot or hears one close, CCSBot fights; after the fight it takes
// its route again from where it is.

static const char g_intentName[][] =
{
	"native AI", "going to its position", "holding its angle", "rotating", "waiting for utility", "waiting for the push", "lurking",
	"saving", "taking map control", "executing", "planting", "post-plant", "retaking", "defusing", "fetching the bomb", "trading"
};

#define STEER_EVERY 0.2
#define TURN_MOVING 540.0
#define TURN_HOLDING 320.0
#define EYE_HEIGHT 62.0
#define HEAR_STEPS 900.0 // how far a running enemy's steps are heard (a walk is silent)

// The points the bot walks through: where each area of its path meets the next (the middle of the
// shared edge, kept off the walls), as the game's own bots do; then the goal.
float g_wp[MAXPLAYERS + 1][MAX_ROUTE][3];
// Unsticking: a point back on the mesh to walk to, until a time.
float g_backTo[MAXPLAYERS + 1][3], g_backUntil[MAXPLAYERS + 1];
// Holding: when the view was last checked, and whether the next aim must be searched for.
float g_holdCheck[MAXPLAYERS + 1];
// Holding: now and then a short step aside and, the next time, back (a player is never stock-still).
float g_shuffleAt[MAXPLAYERS + 1], g_shuffleUntil[MAXPLAYERS + 1], g_shuffleSide[MAXPLAYERS + 1];
// A teammate in the way: pass him on one side (-1 right, 1 left), or slow down behind him.
float g_avoidSide[MAXPLAYERS + 1];
bool g_avoidSlow[MAXPLAYERS + 1];
// Running with the knife out (far from any enemy, a long way to go).
bool g_knife[MAXPLAYERS + 1];
// An enemy seen out of the field of view (a defuser heard): the bot turns to him.
int g_faceEnemy[MAXPLAYERS + 1];
bool g_holdScan[MAXPLAYERS + 1];

void Portal(int a, int b, float out[3])
{
	float lo[2], hi[2];
	for (int k = 0; k < 2; k++)
	{
		lo[k] = g_areaMin[a][k] > g_areaMin[b][k] ? g_areaMin[a][k] : g_areaMin[b][k];
		hi[k] = g_areaMax[a][k] < g_areaMax[b][k] ? g_areaMax[a][k] : g_areaMax[b][k];
	}
	out[2] = (g_areaPos[a][2] + g_areaPos[b][2]) * 0.5;
	// Touching along x (an edge at one x) or along y; anything else: between the centres.
	int along = -1;
	if (hi[0] - lo[0] <= 4.0 && hi[1] - lo[1] > 4.0) along = 0;
	else if (hi[1] - lo[1] <= 4.0 && hi[0] - lo[0] > 4.0) along = 1;
	if (along == -1)
	{
		for (int k = 0; k < 2; k++) out[k] = (g_areaPos[a][k] + g_areaPos[b][k]) * 0.5;
		return;
	}
	int other = 1 - along;
	out[along] = (lo[along] + hi[along]) * 0.5;
	float l = lo[other], h = hi[other];
	if (h - l > 48.0) { l += 20.0; h -= 20.0; }
	// The point of the edge nearest the line between the two centres.
	float t = (g_areaPos[a][other] + g_areaPos[b][other]) * 0.5;
	out[other] = t < l ? l : t > h ? h : t;
}

void BuildWaypoints(int c)
{
	int n = g_pathLen[c];
	for (int k = 0; k < n; k++)
	{
		if (k == 0) g_wp[c][k] = g_areaPos[g_path[c][0]];
		else Portal(g_path[c][k - 1], g_path[c][k], g_wp[c][k]);
	}
}

// Sends the bot to `goal` along the mesh (then holds, looking at `look`). The intention stays.
void GoTo(int c, const float goal[3], const float look[3], bool walk, float delay)
{
	float pos[3];
	GetClientAbsOrigin(c, pos);
	g_pathLen[c] = FindPathFor(c, AreaAt(pos), AreaAt(goal));
	BuildWaypoints(c);
	g_pathPos[c] = 0;
	g_goal[c] = goal;
	g_look[c] = look;
	g_walk[c] = walk;
	g_stuck[c] = 0;
	g_backUntil[c] = 0.0;
	g_repaths[c] = 0;
	g_arrivedShort[c] = false;
	g_startAt[c] = GetGameTime() + delay;
	g_nextSteer[c] = 0.0;
	g_holdLookFixed[c] = false;
	g_holdScan[c] = false;
	g_lastPos[c] = pos;
	g_bestRem[c] = 1.0e9;
	g_progressAt[c] = g_startAt[c];
	g_nextStuck[c] = g_startAt[c] + 0.5;
	// Time enough to get there walking (it walks near the enemy even when told to run), and some:
	// past it, the bot holds where it got to.
	float length = Remaining(c, pos);
	g_deadline[c] = g_startAt[c] + length / 100.0 + 10.0;
	g_task[c] = TASK_GO;
	if (g_intent[c] == INTENT_NONE) g_intent[c] = INTENT_GOTO_POS;
}

void Order(int c, int intent, const float goal[3], const float look[3], bool walk, float delay)
{
	g_intent[c] = intent;
	GoTo(c, goal, look, walk, delay);
}

// Along route r from where the bot is, up to index `upto` (then holds looking further along).
void GoAlong(int c, int r, int upto, bool walk, float delay)
{
	if (g_routeLen[r] == 0) return;
	if (upto >= g_routeLen[r]) upto = g_routeLen[r] - 1;
	int lookAt = upto + 6 < g_routeLen[r] ? upto + 6 : g_routeLen[r] - 1;
	float look[3];
	look = g_areaPos[g_route[r][lookAt]];
	if (lookAt == upto) look = g_siteCenter[0];
	GoTo(c, g_areaHide[g_route[r][upto]], look, walk, delay);
	g_lane[c] = r;
}

void GoAlongAs(int c, int intent, int r, int upto, bool walk, float delay)
{
	g_intent[c] = intent;
	GoAlong(c, r, upto, walk, delay);
}

// The intention once the bot is where it was going.
void Arrived(int c)
{
	g_task[c] = TASK_HOLD;
	switch (g_intent[c])
	{
		case INTENT_GOTO_POS, INTENT_ROTATE: g_intent[c] = INTENT_HOLD;
		case INTENT_TRADE:
		{
			// The spot checked: back to the order it had, after a look.
			g_intent[c] = INTENT_HOLD;
			if (g_resume[c])
			{
				g_resume[c] = false;
				Order(c, g_resumeIntent[c] == INTENT_HOLD ? INTENT_GOTO_POS : g_resumeIntent[c], g_resumeGoal[c], g_resumeLook[c], g_resumeWalk[c], 1.5);
				return;
			}
		}
		case INTENT_TAKE_CONTROL: g_intent[c] = INTENT_WAIT_PUSH;
		case INTENT_RETAKE: g_intent[c] = INTENT_DEFUSE;
		case INTENT_FETCH_BOMB: g_intent[c] = INTENT_WAIT_PUSH;
	}
	// On the site after an execute, the carrier plants; short of the bomb zone, it tries another spot.
	if (g_tExecuted && GetClientTeam(c) == CS_TEAM_T && GetPlayerWeaponSlot(c, 4) != -1)
	{
		if (GetEntProp(c, Prop_Send, "m_bInBombZone"))
		{
			g_task[c] = TASK_PLANT;
			g_intent[c] = INTENT_PLANT;
			g_plantStartAt[c] = 0.0;
		}
		else if (g_intent[c] == INTENT_EXECUTE && !g_bombPlanted)
		{
			Debug("%N got to its plant spot outside the bomb zone: another spot", c);
			NextPlantSpot(c);
			return;
		}
	}
	if (g_intent[c] == INTENT_DEFUSE) g_task[c] = TASK_DEFUSE;
}

// A fight before the throw: the grenade put away, the gun out.
void DropThrow(int c)
{
	char weapon[32];
	GetClientWeapon(c, weapon, sizeof(weapon));
	if (StrContains(weapon, "grenade") != -1 || StrEqual(weapon, "weapon_flashbang")) FakeClientCommandEx(c, "lastinv");
	Debug("%N drops its throw for a fight", c);
	Telemetry_ScriptedCancel(c);
	if (g_nadeLineup[c] != -1) LineupDone(c);
	g_nade[c] = NADE_NONE;
	g_nadeLineup[c] = -1;
}

// The carrier's next plant spot on the site of the execute.
void NextPlantSpot(int c)
{
	int x = g_tTarget >= 0 ? g_tTarget : 0;
	float spot[3];
	g_plantStartAt[c] = 0.0;
	Telemetry_PlantRetry();
	PlantSpot(x, ++g_plantTry[c], spot);
	Order(c, INTENT_EXECUTE, spot, g_ctEntryPos[x], false, 0.0);
}

// What is left of the route: to its next area, then area to area, then to the goal.
float Remaining(int c, const float pos[3])
{
	int n = g_pathLen[c], i = g_pathPos[c];
	if (n == 0 || i >= n - 1) return GetVectorDistance(pos, g_goal[c]);
	float rem = GetVectorDistance(pos, g_wp[c][i + 1]);
	for (int k = i + 2; k < n; k++) rem += GetVectorDistance(g_wp[c][k - 1], g_wp[c][k]);
	return rem + GetVectorDistance(g_wp[c][n - 1], g_goal[c]);
}

float Dist2D(const float a[3], const float b[3])
{
	float dx = a[0] - b[0], dy = a[1] - b[1];
	return SquareRoot(dx * dx + dy * dy);
}

float AngleDiff(float a, float b)
{
	float d = a - b;
	while (d > 180.0) d -= 360.0;
	while (d < -180.0) d += 360.0;
	return d;
}

// The view the plugin last gave each bot: the game's own bot writes its look back every frame, so
// turning from the eye angles would never get more than a step away from where it wants to look.
float g_viewAng[MAXPLAYERS + 1][3], g_viewAt[MAXPLAYERS + 1];

// Turns the view towards `target` (eye to point) at most `rate` degrees a second.
void TurnTowards(int c, const float target[3], float rate, float angles[3])
{
	float eye[3], dir[3], cur[3];
	GetClientEyePosition(c, eye);
	float now = GetGameTime();
	if (now - g_viewAt[c] < 0.1) cur = g_viewAng[c];
	else GetClientEyeAngles(c, cur);
	SubtractVectors(target, eye, dir);
	float flat = SquareRoot(dir[0] * dir[0] + dir[1] * dir[1]);
	float wantPitch = -ArcTangent2(dir[2], flat) * 57.29578;
	float wantYaw = ArcTangent2(dir[1], dir[0]) * 57.29578;
	float step = rate * GetTickInterval();
	float dy = AngleDiff(wantYaw, cur[1]), dp = wantPitch - cur[0];
	if (dy > step) dy = step; else if (dy < -step) dy = -step;
	if (dp > step) dp = step; else if (dp < -step) dp = -step;
	angles[0] = cur[0] + dp;
	angles[1] = cur[1] + dy;
	if (angles[1] > 180.0) angles[1] -= 360.0; else if (angles[1] < -180.0) angles[1] += 360.0;
	angles[2] = 0.0;
	g_viewAng[c] = angles;
	g_viewAt[c] = now;
	TeleportEntity(c, NULL_VECTOR, angles, NULL_VECTOR);
}

// Everything but the players: the world and static props come with an index of 0 or below.
public bool TraceNoPlayers(int entity, int mask) { return entity <= 0 || entity > MaxClients; }

// Can a player walk straight from `a` to `b`: no wall at knee height, no drop on the way?
bool Walkable(const float a[3], const float b[3])
{
	if (FloatAbs(b[2] - a[2]) > 120.0) return false;
	float s[3], e[3];
	s = a; e = b;
	s[2] += 20.0;
	e[2] += 20.0;
	float mins[3] = { -16.0, -16.0, 0.0 }, maxs[3] = { 16.0, 16.0, 36.0 };
	TR_TraceHullFilter(s, e, mins, maxs, MASK_PLAYERSOLID, TraceNoPlayers);
	if (TR_DidHit()) return false;
	for (int k = 1; k <= 3; k++)
	{
		float f = float(k) * 0.25, p[3], down[3];
		for (int j = 0; j < 3; j++) p[j] = a[j] + (b[j] - a[j]) * f;
		p[2] += 20.0;
		down = p;
		down[2] -= 84.0;
		TR_TraceRayFilter(p, down, MASK_PLAYERSOLID, RayType_EndPoint, TraceNoPlayers);
		if (!TR_DidHit()) return false;
	}
	return true;
}

bool SeeLine(const float a[3], const float b[3])
{
	TR_TraceRayFilter(a, b, MASK_VISIBLE, RayType_EndPoint, TraceNoPlayers);
	return !TR_DidHit();
}

// Is point k of the path a climb: a jump area, or a step higher than one can walk up?
bool Climb(int c, int k, const float pos[3])
{
	return (g_areaFlags[g_path[c][k]] & 2) != 0 || g_areaPos[g_path[c][k]][2] - pos[2] > 24.0 && Dist2D(pos, g_wp[c][k]) < 160.0;
}

// Where to steer and where to look, a few times a second.
void UpdateSteering(int c, const float pos[3])
{
	int n = g_pathLen[c];
	int i = g_pathPos[c];
	int here = AreaAt(pos);
	// The area it stands in, if it is further along the path; else past the next point once close.
	for (int k = i + 1; k < n && k <= i + 10; k++)
		if (g_path[c][k] == here) { i = k; break; }
	while (i < n - 1 && Dist2D(pos, g_wp[c][i + 1]) < 32.0) i++;
	g_pathPos[c] = i;
	// Steer: the furthest of the next points it can walk straight to.
	if (n == 0 || i >= n - 1) g_steer[c] = g_goal[c];
	else
	{
		g_steer[c] = g_wp[c][i + 1];
		bool clear = !Climb(c, i + 1, pos);
		for (int k = i + 2; clear && k < n && k <= i + 6; k++)
		{
			if (!Walkable(pos, g_wp[c][k])) { clear = false; break; }
			g_steer[c] = g_wp[c][k];
			// Never past a jump: it is taken from its edge.
			if (Climb(c, k, pos)) clear = false;
		}
		if (clear && i + 6 >= n - 1 && Walkable(pos, g_goal[c])) g_steer[c] = g_goal[c];
	}
	int next = n > 0 && i + 1 < n ? g_path[c][i + 1] : -1;
	g_jumpHere[c] = next >= 0 && Climb(c, i + 1, pos);
	g_crouchHere[c] = (here >= 0 && (g_areaFlags[here] & 1)) || (next >= 0 && (g_areaFlags[next] & 1) && Dist2D(pos, g_areaPos[next]) < 60.0);
	// Look: the furthest point of the route it can see, at head height (corners as they open).
	float eye[3], look[3];
	eye = pos;
	eye[2] += EYE_HEIGHT;
	look = g_steer[c];
	look[2] += EYE_HEIGHT;
	float travelled = 0.0;
	for (int k = i + 1; k < n && travelled < 900.0; k++)
	{
		travelled += AreaDist(g_path[c][k - 1], g_path[c][k]);
		float p[3];
		p = g_wp[c][k];
		p[2] += EYE_HEIGHT;
		if (SeeLine(eye, p)) look = p;
	}
	if (Remaining(c, pos) < 200.0)
	{
		// Nearly there: the angle it will hold.
		look = g_look[c];
		look[2] += EYE_HEIGHT;
	}
	else if (GetVectorDistance(eye, look) < 160.0)
	{
		// A corner just ahead: on past it the same way, not at the wall beside it.
		float d[3];
		MakeVectorFromPoints(eye, look, d);
		d[2] = 0.0;
		if (GetVectorLength(d) > 1.0)
		{
			NormalizeVector(d, d);
			ScaleVector(d, 400.0);
			AddVectors(eye, d, look);
		}
	}
	g_aimPoint[c] = look;
}

// The angle to hold: the position's, unless it is a wall at arm's length; then the most open
// direction towards the enemy's side.
void HoldAim(int c, const float pos[3], float aim[3])
{
	if (g_holdLookFixed[c]) { aim = g_holdLook[c]; return; }
	g_holdLookFixed[c] = true;
	float eye[3], hit[3];
	GetClientEyePosition(c, eye);
	// At head height where an enemy would stand (it may be on another floor than the bot).
	aim = g_look[c];
	aim[2] += EYE_HEIGHT - 8.0;
	if (!g_holdScan[c])
	{
		TR_TraceRayFilter(eye, aim, MASK_SOLID, RayType_EndPoint, TraceNoPlayers);
		TR_GetEndPosition(hit);
		float far = GetVectorDistance(eye, aim), seen = GetVectorDistance(eye, hit);
		// The angle is open, or blocked only close to the point it watches (a doorway's edge).
		if (!TR_DidHit() || seen > 400.0 || seen > far * 0.8) { g_holdLook[c] = aim; return; }
	}
	g_holdScan[c] = false;
	// A wall: the longest sight among sixteen directions, the way it was told to watch counting
	// more (else the enemy's side).
	float enemy[3];
	enemy = GetClientTeam(c) == CS_TEAM_CT ? g_tSpawn : g_ctSpawn;
	if (Dist2D(g_look[c], pos) > 64.0) enemy = g_look[c];
	float toward = ArcTangent2(enemy[1] - pos[1], enemy[0] - pos[0]);
	float best = -1.0;
	for (int k = 0; k < 16; k++)
	{
		float yaw = float(k) * 0.392699, end[3];
		end[0] = eye[0] + Cosine(yaw) * 2500.0;
		end[1] = eye[1] + Sine(yaw) * 2500.0;
		end[2] = eye[2];
		TR_TraceRayFilter(eye, end, MASK_SOLID, RayType_EndPoint, TraceNoPlayers);
		TR_GetEndPosition(hit);
		float score = GetVectorDistance(eye, hit) * (1.5 + Cosine(yaw - toward));
		if (score > best) { best = score; aim = hit; }
	}
	g_holdLook[c] = aim;
	Debug("%N holds at %.0f %.0f %.0f: a wall that way, looks %.0f units the other", c, pos[0], pos[1], pos[2], GetVectorDistance(eye, aim));
}

// Walk (silent) close to where the enemy can hear, unless the plan runs; never when time is short.
bool ShouldWalk(int c, const float pos[3])
{
	switch (g_intent[c])
	{
		case INTENT_EXECUTE, INTENT_ROTATE, INTENT_RETAKE, INTENT_FETCH_BOMB, INTENT_POSTPLANT, INTENT_DEFUSE, INTENT_TRADE, INTENT_SAVE: return false;
	}
	if (g_bombPlanted || g_roundTime * 60.0 - (GetGameTime() - g_freezeEnd) < 40.0) return false;
	if (GetClientTeam(c) == CS_TEAM_T)
	{
		// The Ts: near the sites' ways in (further out on a slow, silent play), not the whole way there.
		if (!g_walk[c] && (g_tFlags & (R_RUSH_A | R_RUSH_B))) return false;
		float zone = g_walk[c] ? 1500.0 : 900.0, e[3];
		for (int s = 0; s < 2; s++)
			for (int k = 0; k < 2; k++)
			{
				TEntry(s, k, 1, e);
				if (GetVectorDistance(pos, e) < zone) return true;
			}
		return false;
	}
	if (g_walk[c]) return true;
	// CTs walk when they push into the Ts' half.
	return GetVectorDistance(pos, g_tSpawn) < GetVectorDistance(pos, g_ctSpawn) * 0.9;
}

// Running far with nobody around: the knife out (a player runs faster with it). The gun comes back
// well before the end of the way, or the enemy.
bool WantKnife(int c, const float pos[3], bool walk, float now)
{
	if (walk || g_nade[c] != NADE_NONE || now - g_engagedUntil[c] < 4.0 || GetPlayerWeaponSlot(c, 2) == -1) return false;
	int side = GetClientTeam(c);
	float t = now - g_freezeEnd;
	bool early = t < (side == CS_TEAM_T ? 12.0 : 9.0);
	bool rotating = g_intent[c] == INTENT_ROTATE && !g_bombPlanted;
	if (!early && !rotating) return false;
	if (Remaining(c, pos) < 800.0) return false;
	for (int e = 1; e <= MaxClients; e++)
	{
		if (!IsClientInGame(e) || !IsPlayerAlive(e) || GetClientTeam(e) == side || GetClientTeam(e) < CS_TEAM_T) continue;
		float q[3];
		GetClientAbsOrigin(e, q);
		if (GetVectorDistance(q, pos) < 2000.0) return false;
	}
	return true;
}

// The knife out (true when the command was changed).
bool KnifeOut(int c, int &weapon)
{
	int knife = GetPlayerWeaponSlot(c, 2);
	if (knife == -1 || GetEntPropEnt(c, Prop_Send, "m_hActiveWeapon") == knife) return false;
	weapon = knife;
	Debug("%N runs with the knife out", c);
	return true;
}

// The gun back in the hand if the knife is out (true when the command was changed).
bool GunOut(int c, int &weapon)
{
	int knife = GetPlayerWeaponSlot(c, 2);
	if (knife == -1 || GetEntPropEnt(c, Prop_Send, "m_hActiveWeapon") != knife) return false;
	int gun = GetPlayerWeaponSlot(c, 0);
	if (gun == -1) gun = GetPlayerWeaponSlot(c, 1);
	if (gun == -1) return false;
	weapon = gun;
	return true;
}

// A teammate (or the human) less than ~1 m ahead: pass him on the side away from him, or, behind
// one going the same way, slow down. Checked with the steering.
void Avoid(int c, const float pos[3], float moveYaw)
{
	g_avoidSide[c] = 0.0;
	g_avoidSlow[c] = false;
	float r = moveYaw * 0.0174533, fx = Cosine(r), fy = Sine(r), best = 90.0;
	int team = GetClientTeam(c);
	for (int o = 1; o <= MaxClients; o++)
	{
		if (o == c || !IsClientInGame(o) || !IsPlayerAlive(o) || GetClientTeam(o) != team) continue;
		float q[3];
		GetClientAbsOrigin(o, q);
		if (FloatAbs(q[2] - pos[2]) > 60.0) continue;
		float dx = q[0] - pos[0], dy = q[1] - pos[1];
		float ahead = dx * fx + dy * fy, side = dy * fx - dx * fy; // side > 0: on the left
		if (ahead < 0.0 || ahead >= best || FloatAbs(side) > 40.0) continue;
		best = ahead;
		float v[3];
		GetEntPropVector(o, Prop_Data, "m_vecAbsVelocity", v);
		if (v[0] * fx + v[1] * fy > 110.0 && ahead > 36.0) { g_avoidSlow[c] = true; g_avoidSide[c] = 0.0; }
		else { g_avoidSlow[c] = false; g_avoidSide[c] = side > 0.0 ? -1.0 : 1.0; }
	}
	if (g_avoidSide[c] != 0.0 && !StepClear(pos, moveYaw + 90.0 * g_avoidSide[c]))
		g_avoidSide[c] = StepClear(pos, moveYaw - 90.0 * g_avoidSide[c]) ? -g_avoidSide[c] : 0.0;
}

void HoldStill(int c, const float pos[3], int &buttons, float vel[3], float angles[3])
{
	float aim[3];
	HoldAim(c, pos, aim);
	float now = GetGameTime();
	bool hearing = now < g_heardUntil[c];
	TurnTowards(c, hearing ? g_heard[c] : aim, hearing ? TURN_MOVING : TURN_HOLDING, angles);
	// A few times a second, once turned: a wall right in front of the eyes means another angle.
	if (!hearing && now >= g_holdCheck[c])
	{
		g_holdCheck[c] = now + 0.25;
		float eye[3], view[3], fwd[3], end[3];
		GetClientEyePosition(c, eye);
		view = angles;
		float want = ArcTangent2(aim[1] - eye[1], aim[0] - eye[0]) * 57.29578;
		if (FloatAbs(AngleDiff(want, view[1])) < 10.0)
		{
			GetAngleVectors(view, fwd, NULL_VECTOR, NULL_VECTOR);
			ScaleVector(fwd, 110.0);
			AddVectors(eye, fwd, end);
			TR_TraceRayFilter(eye, end, MASK_SOLID, RayType_EndPoint, TraceNoPlayers);
			if (TR_DidHit())
			{
				g_holdLookFixed[c] = false;
				g_holdScan[c] = true;
				Debug("%N faces a wall at %.0f %.0f %.0f (pitch %.0f): another angle", c, eye[0], eye[1], eye[2], view[0]);
			}
		}
	}
	vel[0] = 0.0; vel[1] = 0.0; vel[2] = 0.0;
	// Standing: the game's own bot can keep its crouch for the whole round otherwise.
	buttons &= IN_RELOAD;
	if (g_crouchHere[c]) buttons |= IN_DUCK;
	if (now >= g_shuffleAt[c])
	{
		g_shuffleAt[c] = now + GetRandomFloat(2.5, 5.0);
		g_shuffleSide[c] = g_shuffleSide[c] > 0.0 ? -1.0 : 1.0;
		if (StepClear(pos, angles[1] + 90.0 * g_shuffleSide[c])) g_shuffleUntil[c] = now + 0.3;
	}
	if (now < g_shuffleUntil[c])
	{
		vel[1] = -100.0 * g_shuffleSide[c]; // sideways, at a walk (silent)
		buttons |= IN_SPEED;
	}
}

// Is a step of ~32 units along `yaw` free (no wall at the knees) and on the same floor (no drop)?
bool StepClear(const float pos[3], float yaw)
{
	float r = yaw * 0.0174533, from[3], to[3], down[3];
	from = pos;
	from[2] += 20.0;
	to[0] = pos[0] + Cosine(r) * 40.0;
	to[1] = pos[1] + Sine(r) * 40.0;
	to[2] = from[2];
	TR_TraceRayFilter(from, to, MASK_PLAYERSOLID, RayType_EndPoint, TraceNoPlayers);
	if (TR_DidHit()) return false;
	down = to;
	down[2] = pos[2] - 24.0;
	TR_TraceRayFilter(to, down, MASK_PLAYERSOLID, RayType_EndPoint, TraceNoPlayers);
	return TR_DidHit();
}

public Action OnPlayerRunCmd(int client, int &buttons, int &impulse, float vel[3], float angles[3], int &weapon)
{
	// A survey throw (em2026_survey.sp) has the bot to itself.
	if (Survey_RunCmd(client, buttons, vel, angles, weapon)) { Telemetry_Command(client, vel); return Plugin_Changed; }
	Action action = Move_RunCmd(client, buttons, vel, angles, weapon);
	// In a fight, the attributes (em2026_combat.sp).
	if (Combat_RunCmd(client, buttons, angles)) action = Plugin_Changed;
	Telemetry_Command(client, vel);
	return action;
}

Action Move_RunCmd(int client, int &buttons, float vel[3], float angles[3], int &weapon)
{
	if (!Directing() || !g_roundLive || !IsFakeClient(client) || !IsPlayerAlive(client)) return Plugin_Continue;
	if (g_task[client] == TASK_FREE) return Plugin_Continue;
	float now = GetGameTime();
	if (now >= g_nextSense[client])
	{
		g_nextSense[client] = now + 0.1;
		if (!g_tour && SeesEnemy(client)) Engage(client, 2.5);
		else if (!g_tour) Hear(client, now);
	}
	if (now < g_engagedUntil[client] && g_task[client] != TASK_PLANT && g_task[client] != TASK_DEFUSE)
	{
		// A throw under way (the pin out) is finished first; one not started yet is dropped for the gun.
		if (g_nade[client] != NADE_NONE)
		{
			if (g_nadeStage[client] >= 2 && ThrowStep(client, buttons, vel, angles, weapon)) return Plugin_Changed;
			DropThrow(client);
		}
		g_wasEngaged[client] = true;
		bool changed = GunOut(client, weapon);
		// A defuser it can see but isn't looking at: it turns to him (then CCSBot sees him too).
		int e = g_faceEnemy[client];
		if (e > 0 && IsClientInGame(e) && IsPlayerAlive(e))
		{
			float body[3];
			GetClientAbsOrigin(e, body);
			body[2] += 36.0;
			float eye[3], ang[3], fwd[3], dir[3];
			GetClientEyePosition(client, eye);
			GetClientEyeAngles(client, ang);
			GetAngleVectors(ang, fwd, NULL_VECTOR, NULL_VECTOR);
			SubtractVectors(body, eye, dir);
			NormalizeVector(dir, dir);
			if (GetVectorDotProduct(dir, fwd) < 0.85)
			{
				TurnTowards(client, body, TURN_MOVING, angles);
				changed = true;
			}
			else g_faceEnemy[client] = 0;
		}
		return changed ? Plugin_Changed : Plugin_Continue;
	}
	if (g_wasEngaged[client])
	{
		// Back from a fight: the route again, from where it is now.
		g_wasEngaged[client] = false;
		if (g_task[client] == TASK_GO) GoTo(client, g_goal[client], g_look[client], g_walk[client], 0.0);
		g_holdLookFixed[client] = false;
	}

	float pos[3];
	GetClientAbsOrigin(client, pos);

	if (g_nade[client] != NADE_NONE && ThrowStep(client, buttons, vel, angles, weapon))
	{
		g_progressAt[client] = now; // throwing is not being stuck
		return Plugin_Changed;
	}

	if (g_task[client] == TASK_PLANT)
	{
		int c4 = GetPlayerWeaponSlot(client, 4);
		if (c4 == -1) { g_plantStartAt[client] = 0.0; g_task[client] = TASK_HOLD; g_intent[client] = INTENT_POSTPLANT; return Plugin_Continue; }
		// Out of the zone (its edge), or no plant after 6 s (blocked): another spot.
		if (g_plantStartAt[client] == 0.0) g_plantStartAt[client] = now;
		if (!GetEntProp(client, Prop_Send, "m_bInBombZone") || now - g_plantStartAt[client] > 6.0)
		{
			Debug("%N can't plant here (%s): another spot", client, GetEntProp(client, Prop_Send, "m_bInBombZone") ? "too long" : "out of the zone");
			NextPlantSpot(client);
			return Plugin_Continue;
		}
		weapon = c4;
		if (GetEntPropEnt(client, Prop_Send, "m_hActiveWeapon") != c4) FakeClientCommandEx(client, "use weapon_c4");
		vel[0] = 0.0; vel[1] = 0.0;
		buttons = IN_ATTACK | IN_DUCK;
		return Plugin_Changed;
	}
	if (g_task[client] == TASK_DEFUSE)
	{
		int bomb = FindEntityByClassname(-1, "planted_c4");
		if (bomb == -1) { g_task[client] = TASK_HOLD; g_intent[client] = INTENT_HOLD; return Plugin_Continue; }
		float at[3];
		GetEntPropVector(bomb, Prop_Data, "m_vecOrigin", at);
		if (GetVectorDistance(pos, at) > 72.0)
		{
			Order(client, INTENT_RETAKE, at, at, false, 0.0);
			return Plugin_Continue;
		}
		TurnTowards(client, at, TURN_MOVING, angles);
		vel[0] = 0.0; vel[1] = 0.0;
		buttons = IN_USE | IN_DUCK;
		return Plugin_Changed;
	}

	if (g_task[client] == TASK_HOLD || now < g_startAt[client])
	{
		GunOut(client, weapon);
		HoldStill(client, pos, buttons, vel, angles);
		return Plugin_Changed;
	}

	// TASK_GO.
	float arrive = g_intent[client] == INTENT_RETAKE ? 60.0 : 36.0;
	if ((Dist2D(pos, g_goal[client]) < arrive && FloatAbs(pos[2] - g_goal[client][2]) < 80.0) || now > g_deadline[client])
	{
		if (now > g_deadline[client]) g_arrivedShort[client] = true;
		if (now > g_deadline[client]) Debug("%N ran out of time %.0f units short of its spot: holds where it is", client, GetVectorDistance(pos, g_goal[client]));
		Arrived(client);
		GunOut(client, weapon);
		HoldStill(client, pos, buttons, vel, angles);
		return Plugin_Changed;
	}
	// The carrier plants on the site on an execute.
	if (g_tExecuted && g_intent[client] == INTENT_EXECUTE && GetPlayerWeaponSlot(client, 4) != -1 && GetEntProp(client, Prop_Send, "m_bInBombZone")
		&& Dist2D(pos, g_goal[client]) < 400.0)
	{
		g_task[client] = TASK_PLANT;
		g_intent[client] = INTENT_PLANT;
		Debug("%N plants", client);
		return Plugin_Continue;
	}
	// The entry pops a flash over the site just before going in.
	if (g_popFlash[client] && g_tExecuted && g_tTarget >= 0 && GetVectorDistance(pos, g_siteCenter[g_tTarget]) < 900.0)
	{
		g_popFlash[client] = false;
		if (HasWeapon(client, "weapon_flashbang")) StartThrow(client, NADE_FLASH, g_siteCenter[g_tTarget]);
	}

	bool walk = ShouldWalk(client, pos);
	if (now >= g_nextSteer[client])
	{
		g_nextSteer[client] = now + STEER_EVERY;
		UpdateSteering(client, pos);
		Avoid(client, pos, ArcTangent2(g_steer[client][1] - pos[1], g_steer[client][0] - pos[0]) * 57.29578);
		g_knife[client] = WantKnife(client, pos, walk, now);
	}
	if (g_knife[client]) KnifeOut(client, weapon);
	else GunOut(client, weapon);
	// On a ladder (walked onto one at a drop: the routes don't use them): up it looking up if the way
	// goes up, else off it with a jump.
	if (GetEntityMoveType(client) == MOVETYPE_LADDER)
	{
		float up[3];
		up = g_steer[client];
		if (up[2] > pos[2] + 24.0)
		{
			up[2] = pos[2] + 400.0;
			TurnTowards(client, up, TURN_MOVING, angles);
			vel[0] = 250.0; vel[1] = 0.0; vel[2] = 0.0;
			buttons &= IN_RELOAD;
		}
		else
		{
			vel[0] = 0.0; vel[1] = 0.0; vel[2] = 0.0;
			buttons = (buttons & IN_RELOAD) | IN_JUMP;
			// Then away from it, square to its face, before the route goes on.
			float normal[3];
			if (LadderNear(pos, ArcTangent2(g_steer[client][1] - pos[1], g_steer[client][0] - pos[0]) * 57.29578, 48.0, normal) || LadderNear(pos, angles[1], 48.0, normal))
			{
				g_backTo[client][0] = pos[0] + normal[0] * 80.0;
				g_backTo[client][1] = pos[1] + normal[1] * 80.0;
				g_backTo[client][2] = pos[2];
				g_backUntil[client] = now + 0.5;
			}
			Debug("%N jumps off a ladder at %.0f %.0f %.0f", client, pos[0], pos[1], pos[2]);
		}
		Watchdog(client, pos, 0.0, buttons, now);
		return Plugin_Changed;
	}
	// Move towards the steering point whatever the view: the command's direction is relative to it.
	TurnTowards(client, now < g_heardUntil[client] ? g_heard[client] : g_aimPoint[client], TURN_MOVING, angles);
	float moveYaw = ArcTangent2(g_steer[client][1] - pos[1], g_steer[client][0] - pos[0]) * 57.29578;
	// A ladder just ahead the route doesn't climb (a train car's, a wall's): along it, a little away
	// from it, not onto it (walking into one climbs it).
	float ladder[3];
	if (g_steer[client][2] < pos[2] + 24.0 && LadderNear(pos, moveYaw, 40.0, ladder))
	{
		float dir[3];
		dir[0] = Cosine(moveYaw * 0.0174533);
		dir[1] = Sine(moveYaw * 0.0174533);
		float into = dir[0] * ladder[0] + dir[1] * ladder[1];
		if (into < 0.0)
		{
			dir[0] += ladder[0] * (0.4 - into);
			dir[1] += ladder[1] * (0.4 - into);
			moveYaw = ArcTangent2(dir[1], dir[0]) * 57.29578;
		}
	}
	float rel = AngleDiff(moveYaw + 50.0 * g_avoidSide[client], angles[1]) * 0.0174533;
	float speed = walk ? 130.0 : 250.0;
	if (g_avoidSlow[client]) speed *= 0.5;
	vel[0] = Cosine(rel) * speed;
	vel[1] = -Sine(rel) * speed;
	vel[2] = 0.0;
	buttons &= IN_RELOAD;
	if (walk) buttons |= IN_SPEED;
	if (g_crouchHere[client]) buttons |= IN_DUCK;
	// A jump from the edge, crouching in the air to clear it (a crouch-jump).
	if (g_jumpHere[client] && (GetEntityFlags(client) & FL_ONGROUND) && Dist2D(pos, g_steer[client]) < 56.0)
	{
		buttons |= IN_JUMP;
		g_duckUntil[client] = now + 0.6;
	}
	if (now < g_duckUntil[client]) buttons |= IN_DUCK;
	if (now < g_backUntil[client])
	{
		// Back onto the mesh, away from what it is caught on.
		float backRel = AngleDiff(ArcTangent2(g_backTo[client][1] - pos[1], g_backTo[client][0] - pos[0]) * 57.29578, angles[1]) * 0.0174533;
		vel[0] = Cosine(backRel) * 250.0;
		vel[1] = -Sine(backRel) * 250.0;
	}
	else if (now < g_sidestepUntil[client])
	{
		// A step aside, square to the way it was going.
		float sideRel = AngleDiff(moveYaw + 90.0 * g_sidestepDir[client], angles[1]) * 0.0174533;
		vel[0] = Cosine(sideRel) * 250.0;
		vel[1] = -Sine(sideRel) * 250.0;
	}
	Watchdog(client, pos, moveYaw, buttons, now);
	return Plugin_Changed;
}

// Twice a second: has the bot moved, and is its route getting shorter?
void Watchdog(int c, const float pos[3], float moveYaw, int &buttons, float now)
{
	if (now < g_nextStuck[c]) return;
	g_nextStuck[c] = now + 0.5;
	bool still = GetVectorDistance(pos, g_lastPos[c]) < 16.0;
	g_lastPos[c] = pos;
	float rem = Remaining(c, pos);
	if (rem < g_bestRem[c] - 24.0) { g_bestRem[c] = rem; g_progressAt[c] = now; }
	bool exact = g_intent[c] == INTENT_RETAKE || g_intent[c] == INTENT_FETCH_BOMB;
	// A group's meeting spot is loose: within ~1.5 m with teammates around is there.
	float near = g_intent[c] == INTENT_TAKE_CONTROL ? 150.0 : 90.0;
	if (!exact && Dist2D(pos, g_goal[c]) < near && FloatAbs(pos[2] - g_goal[c][2]) < 40.0 && (still && g_stuck[c] >= 1 || now - g_progressAt[c] > 1.0))
	{
		// Blocked within reach of the spot (a corner, a box, a teammate on it): close enough.
		g_stuck[c] = 0;
		Arrived(c);
		return;
	}
	if (still)
	{
		g_stuck[c]++;
		// A jump only where the route goes up, or down over a ledge's lip: else it lands on boxes
		// off the mesh.
		int up = g_pathPos[c] + 1 < g_pathLen[c] ? g_path[c][g_pathPos[c] + 1] : -1;
		bool rising = up >= 0 && ((g_areaFlags[up] & 2) != 0 || g_areaPos[up][2] - pos[2] > 12.0);
		bool dropping = up >= 0 && pos[2] - g_areaPos[up][2] > 40.0;
		if (g_stuck[c] == 1 && (rising || dropping) && ObstacleAhead(pos, moveYaw)) { buttons |= IN_JUMP; g_duckUntil[c] = now + 0.6; }
		// Not moving at all whatever it tries (wedged in a gap): a crouch-jump out.
		else if (g_stuck[c] >= 3 && g_stuck[c] % 3 == 0) { buttons |= IN_JUMP; g_duckUntil[c] = now + 0.6; }
		else if (g_stuck[c] % 2 == 0)
		{
			// Caught on a corner: back to the middle of the area it should be in, or straight back.
			BackOnMesh(c, pos, moveYaw);
			g_backUntil[c] = now + 0.6;
		}
		else
		{
			// A teammate or a corner in the way: a step aside, the other side the next time.
			g_sidestepUntil[c] = now + 0.35;
			g_sidestepDir[c] = g_stuck[c] % 2 == 0 ? -1.0 : 1.0;
		}
	}
	else g_stuck[c] = 0;
	if (now - g_progressAt[c] < 2.5) return;
	if (++g_repaths[c] >= 3)
	{
		// It can't get there: it holds where it is, still with a reason; the areas it couldn't get
		// past are avoided by every route from now on.
		int n = g_blockedCount[c] < MAX_BLOCKED ? g_blockedCount[c] : MAX_BLOCKED;
		for (int k = 0; k < n; k++) AddBadLink(g_blockedFrom[c][k], g_blocked[c][k]);
		if (g_pathPos[c] + 1 < g_pathLen[c]) AddBadLink(g_path[c][g_pathPos[c]], g_path[c][g_pathPos[c] + 1]);
		g_arrivedShort[c] = true;
		Debug("%N can't reach its spot from %.0f %.0f %.0f: holds here", c, pos[0], pos[1], pos[2]);
		Arrived(c);
		return;
	}
	// A new route, without the area it could not get past.
	int at = AreaAt(pos);
	int next = g_pathPos[c] + 1 < g_pathLen[c] ? g_path[c][g_pathPos[c] + 1] : -1;
	if (next >= 0 && next != at && AreaAt(g_goal[c]) != next)
	{
		g_blockedFrom[c][g_blockedCount[c] % MAX_BLOCKED] = g_path[c][g_pathPos[c]];
		g_blocked[c][g_blockedCount[c] % MAX_BLOCKED] = next;
		g_blockedCount[c]++;
		if (!MateNear(c, pos, 90.0)) StrikeLink(g_path[c][g_pathPos[c]], next); // a teammate in the way is not the step's fault
	}
	g_pathLen[c] = FindPathFor(c, at, AreaAt(g_goal[c]));
	BuildWaypoints(c);
	g_pathPos[c] = 0;
	g_nextSteer[c] = 0.0;
	g_bestRem[c] = 1.0e9;
	g_progressAt[c] = now;
	Debug("%N stuck at %.0f %.0f %.0f: a new route", c, pos[0], pos[1], pos[2]);
}

void BackOnMesh(int c, const float pos[3], float moveYaw)
{
	int a = g_pathLen[c] > 0 ? g_path[c][g_pathPos[c]] : AreaAt(pos);
	float p[3];
	p = pos;
	if (a >= 0)
	{
		// The nearest point of the area well inside its edges (a corner is where it gets caught),
		// else its centre.
		for (int k = 0; k < 2; k++)
		{
			float lo = g_areaMin[a][k] + 48.0, hi = g_areaMax[a][k] - 48.0;
			if (lo > hi) lo = hi = (g_areaMin[a][k] + g_areaMax[a][k]) * 0.5;
			if (p[k] < lo) p[k] = lo;
			if (p[k] > hi) p[k] = hi;
		}
		if (Dist2D(p, pos) < 24.0 || g_stuck[c] % 4 == 0) p = g_areaPos[a];
	}
	if (Dist2D(p, pos) < 12.0)
	{
		// Already there: straight back from where it was going.
		float r = moveYaw * 0.0174533;
		p[0] = pos[0] - Cosine(r) * 48.0;
		p[1] = pos[1] - Sine(r) * 48.0;
	}
	g_backTo[c] = p;
}

// A route for bot c, round the areas it got stuck at this round.
int FindPathFor(int c, int from, int to)
{
	for (int a = 0; a < g_areaCount; a++) g_extra[a] = 0.0;
	int n = g_blockedCount[c] < MAX_BLOCKED ? g_blockedCount[c] : MAX_BLOCKED;
	for (int k = 0; k < n; k++) if (g_blocked[c][k] != to) g_extra[g_blocked[c][k]] = 4000.0;
	int len = FindPath(from, to, g_path[c], MAX_ROUTE, n > 0);
	for (int a = 0; a < g_areaCount; a++) g_extra[a] = 0.0;
	return len;
}

// A low obstacle just ahead: blocked at the knees, clear at the eyes.
bool ObstacleAhead(const float pos[3], float yaw)
{
	float r = yaw * 0.0174533;
	float from[3], to[3];
	from = pos;
	from[2] += 24.0;
	to[0] = pos[0] + Cosine(r) * 40.0;
	to[1] = pos[1] + Sine(r) * 40.0;
	to[2] = from[2];
	if (SeeLine(from, to)) return false;
	from[2] += 40.0;
	to[2] += 40.0;
	return SeeLine(from, to);
}

void Engage(int c, float seconds)
{
	float until = GetGameTime() + seconds;
	if (until > g_engagedUntil[c]) g_engagedUntil[c] = until;
	OnContact(c);
}

bool SeesEnemy(int c)
{
	float eye[3], ang[3], fwd[3];
	GetClientEyePosition(c, eye);
	GetClientEyeAngles(c, ang);
	GetAngleVectors(ang, fwd, NULL_VECTOR, NULL_VECTOR);
	int team = GetClientTeam(c);
	for (int e = 1; e <= MaxClients; e++)
	{
		if (!IsClientInGame(e) || !IsPlayerAlive(e) || GetClientTeam(e) == team || GetClientTeam(e) < CS_TEAM_T) continue;
		float other[3], body[3];
		GetClientEyePosition(e, other);
		GetClientAbsOrigin(e, body);
		body[2] += 36.0;
		float d = GetVectorDistance(eye, other);
		if (d > 3500.0) continue;
		// A defuse is loud: a defuser in reach is noticed wherever the bot looks.
		bool defuser = g_bombPlanted && d < 2000.0 && HasEntProp(e, Prop_Send, "m_bIsDefusing") && GetEntProp(e, Prop_Send, "m_bIsDefusing") != 0;
		bool outside = false;
		if (d > 300.0)
		{
			float dir[3];
			SubtractVectors(other, eye, dir);
			NormalizeVector(dir, dir);
			outside = GetVectorDotProduct(dir, fwd) < 0.34; // outside the field of view
			if (outside && !defuser) continue;
		}
		// The head, else the body (a head behind a box, a crouched defuser).
		bool seen = SeeLineWorld(eye, other) || SeeLineWorld(eye, body);
		if (!seen) continue;
		g_faceEnemy[c] = outside ? e : 0;
		return true;
	}
	return false;
}

// An enemy running near (its steps; a walk is silent, as in the game) and out of sight: the bot
// looks that way for a moment, so it sees him when he shows (then CCSBot fights him).
void Hear(int c, float now)
{
	float eye[3];
	GetClientEyePosition(c, eye);
	int team = GetClientTeam(c), heard = 0;
	float best = HEAR_STEPS, at[3];
	for (int e = 1; e <= MaxClients; e++)
	{
		if (!IsClientInGame(e) || !IsPlayerAlive(e) || GetClientTeam(e) == team || GetClientTeam(e) < CS_TEAM_T) continue;
		if (!(GetEntityFlags(e) & FL_ONGROUND)) continue;
		float v[3], other[3];
		GetEntPropVector(e, Prop_Data, "m_vecVelocity", v);
		if (v[0] * v[0] + v[1] * v[1] < 150.0 * 150.0) continue;
		GetClientEyePosition(e, other);
		float d = GetVectorDistance(eye, other);
		if (d >= best) continue;
		best = d;
		heard = e;
		at = other;
	}
	if (heard == 0) return;
	if (now >= g_heardUntil[c]) Debug("%N hears %N's steps %.0f units away", c, heard, best);
	g_heard[c] = at;
	g_heardUntil[c] = now + 1.5;
}

// A ladder within `reach` units along `yaw` (a hull at the body's height): its face's normal, flat.
bool LadderNear(const float pos[3], float yaw, float reach, float normal[3])
{
	float from[3], to[3];
	from = pos;
	from[2] += 4.0;
	to[0] = from[0] + Cosine(yaw * 0.0174533) * reach;
	to[1] = from[1] + Sine(yaw * 0.0174533) * reach;
	to[2] = from[2];
	TR_TraceHullFilter(from, to, view_as<float>({-16.0, -16.0, 0.0}), view_as<float>({16.0, 16.0, 60.0}), CONTENTS_LADDER, TraceNoPlayers);
	if (!TR_DidHit()) return false;
	TR_GetPlaneNormal(INVALID_HANDLE, normal);
	normal[2] = 0.0;
	if (GetVectorLength(normal) < 0.1) return false;
	NormalizeVector(normal, normal);
	return true;
}

// Another player (a teammate, the human) within reach.
bool MateNear(int c, const float pos[3], float reach)
{
	for (int o = 1; o <= MaxClients; o++)
	{
		if (o == c || !IsClientInGame(o) || !IsPlayerAlive(o) || GetClientTeam(o) != GetClientTeam(c)) continue;
		float q[3];
		GetClientAbsOrigin(o, q);
		if (GetVectorDistance(q, pos) < reach) return true;
	}
	return false;
}

bool SeeLineWorld(const float a[3], const float b[3])
{
	TR_TraceRayFilter(a, b, MASK_VISIBLE, RayType_EndPoint, TraceWorldOnly);
	return !TR_DidHit();
}

public void Director_WeaponFire(Event event, const char[] name, bool dontBroadcast)
{
	if (!Directing() || !g_roundLive) return;
	int shooter = GetClientOfUserId(event.GetInt("userid"));
	if (shooter <= 0 || !IsClientInGame(shooter)) return;
	char weapon[32];
	event.GetString("weapon", weapon, sizeof(weapon));
	if (StrContains(weapon, "grenade") != -1 || StrContains(weapon, "flash") != -1 || StrEqual(weapon, "knife")) return;
	float pos[3];
	GetClientAbsOrigin(shooter, pos);
	// Ts shooting on a site: the CTs hear it (once a second a shooter, a spray is one).
	float now = GetGameTime();
	if (GetClientTeam(shooter) == CS_TEAM_T && now - g_shotNoted[shooter] > 1.0)
	{
		g_shotNoted[shooter] = now;
		SiteThreat(pos, 0.7);
	}
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c) || !IsPlayerAlive(c) || GetClientTeam(c) == GetClientTeam(shooter)) continue;
		float p[3];
		GetClientAbsOrigin(c, p);
		if (GetVectorDistance(p, pos) < 1100.0) Engage(c, 1.5); // heard: turns to it
	}
}

void Director_Hurt(int victim)
{
	if (Directing() && g_roundLive && victim > 0 && IsFakeClient(victim)) Engage(victim, 3.0);
}

// What the bot means to do, in words (the debug hint).
void IntentText(int c, char[] text, int size)
{
	if (GetGameTime() < g_engagedUntil[c]) { strcopy(text, size, "fighting (CCSBot)"); return; }
	if (g_nade[c] != NADE_NONE) { FormatEx(text, size, "throwing a %s", g_nade[c] == NADE_SMOKE ? "smoke" : g_nade[c] == NADE_FLASH ? "flash" : "HE"); return; }
	if (g_task[c] == TASK_FREE) { strcopy(text, size, g_intentName[INTENT_NONE]); return; }
	strcopy(text, size, g_intentName[g_intent[c]]);
	if (GetClientTeam(c) == CS_TEAM_CT && g_ctPos[c][0] != '\0') Format(text, size, "%s (%s)", text, g_ctPos[c]);
	if (g_task[c] == TASK_GO && GetGameTime() < g_startAt[c]) Format(text, size, "%s, starts in %.0f s", text, g_startAt[c] - GetGameTime());
}

// A teammate fell: up to two bots near him (not fighting, planting, defusing, throwing, nor an AWPer
// or a lurker, who keep their angles) run to where he fell, aiming where his killer was: the trade.
void Director_Death(int victim, int attacker)
{
	if (!Directing() || !g_roundLive || g_tour || victim <= 0 || !IsClientInGame(victim)) return;
	if (attacker <= 0 || attacker == victim || !IsClientInGame(attacker) || GetClientTeam(attacker) == GetClientTeam(victim)) return;
	float at[3], killer[3];
	GetClientAbsOrigin(victim, at);
	GetClientAbsOrigin(attacker, killer);
	float now = GetGameTime();
	int side = GetClientTeam(victim), sent = 0;
	// A CT down on a site: the others know the Ts are there.
	if (side == CS_TEAM_CT) SiteThreat(at, 2.0);
	for (int pass = 0; pass < 2 && sent < 2; pass++)
	{
		int best = -1;
		float bestD = 900.0;
		for (int c = 1; c <= MaxClients; c++)
		{
			if (c == victim || !IsBot(c, side) || now < g_engagedUntil[c] || g_nade[c] != NADE_NONE) continue;
			if (g_task[c] == TASK_PLANT || g_task[c] == TASK_DEFUSE || g_intent[c] == INTENT_TRADE || Bomb_Busy(c)) continue;
			if (g_role[c] == ROLE_AWPER || g_isLurker[c]) continue;
			float p[3];
			GetClientAbsOrigin(c, p);
			float d = GetVectorDistance(p, at);
			if (d < bestD) { bestD = d; best = c; }
		}
		if (best == -1) break;
		g_resume[best] = g_task[best] == TASK_GO || g_task[best] == TASK_HOLD;
		g_resumeIntent[best] = g_intent[best];
		g_resumeGoal[best] = g_goal[best];
		g_resumeLook[best] = g_look[best];
		g_resumeWalk[best] = g_walk[best];
		Order(best, INTENT_TRADE, at, killer, false, 0.0);
		sent++;
		Debug("%N goes to trade %N", best, victim);
	}
}
