// The map survey (included by em2026.sp): the map's positions and grenade lineups found by the
// plugin in the game, so that nobody has to record them by hand.
//
//     python tools/css/harness.py --survey [--map de_dust2]
//
// Two rounds with bots that don't fight (bot_zombie 1):
//  1. Positions. For each bombsite, the five spots that see the Ts' ways in best (300 to 1700 units
//     away, not on the Ts' routes, inside the site counting more); for the AWP, the three spots
//     with the longest sight lines down the Ts' routes; for mid, the three spots that watch the
//     middle route. Every one on the CT half: the CTs walk there in under 70% of the Ts' way. Then the tour (em2026_tour.sp) sends every CT bot to every
//     one of them; a spot that fewer than half of them reached is dropped, and the best that are left
//     are kept: three per site (Anchor, Support, Trader), two for the AWP and two for mid.
//  2. Lineups. For each site: the Ts' smoke on the CTs' way in, a smoke cutting the first site
//     position's view of the Ts' way in, a flash over the site and an HE on that position; the CTs' smoke, flash and HE on the Ts' way in; and a T smoke on mid. The
//     spots on and near the routes are tried in the flight model (SimulateFrom), and the best three
//     are thrown for real by bots put there (a miss once more from the same spot, aimed as far the
//     other way): a throw that goes off near enough its target is kept, with the spot, the angles and
//     where it really went off.
//
// The result replaces the map's positions and lineups in data/em2026/maps/<map>.json (its callouts
// are kept; without any, a spot is called by its navigation place), and harness.py copies the file
// to tools/css/maps/. A summary goes to data/em2026/telemetry/<label>/survey.json.

#define SV_JOBS 16
#define SV_CANDS 3

int sv_phase;                                  // 0 positions, 1 lineups, 2 done
float sv_score[MAX_AREAS], sv_aimAt[MAX_AREAS][3];
float sv_fromCT[MAX_AREAS], sv_fromT[MAX_AREAS];       // walking distance from each spawn

int sv_jobCount, sv_jobKind[SV_JOBS], sv_jobSide[SV_JOBS], sv_jobSite[SV_JOBS], sv_jobState[SV_JOBS]; // state: 0 waiting, 1 thrown by a bot, 2 kept, 3 failed
float sv_jobTarget[SV_JOBS][3], sv_jobTol[SV_JOBS], sv_jobBest[SV_JOBS];
char sv_jobName[SV_JOBS][48], sv_jobPurpose[SV_JOBS][48];
int sv_candArea[SV_JOBS][SV_CANDS], sv_candCount[SV_JOBS], sv_jobTry[SV_JOBS], sv_jobThrows[SV_JOBS];
int sv_prepared;
float sv_started;

int sv_job[MAXPLAYERS + 1], sv_stage[MAXPLAYERS + 1];
float sv_time[MAXPLAYERS + 1], sv_aim[MAXPLAYERS + 1][3], sv_aimTarget[MAXPLAYERS + 1][3], sv_origin[MAXPLAYERS + 1][3], sv_land[MAXPLAYERS + 1][3];
bool sv_landed[MAXPLAYERS + 1], sv_corrected[MAXPLAYERS + 1];

static const char sv_letter[2][] = { "A", "B" };

void Survey_Init()
{
	HookEvent("smokegrenade_detonate", Survey_Detonate);
	HookEvent("flashbang_detonate", Survey_Detonate);
	HookEvent("hegrenade_detonate", Survey_Detonate);
	for (int c = 0; c <= MaxClients; c++) sv_job[c] = -1;
}

// At the end of the freeze time, instead of the round's plan.
void Survey_RoundStart()
{
	if (sv_phase == 0)
	{
		Survey_Positions();
		Tour_Start();
	}
	else if (sv_phase == 1) Survey_LineupsStart();
}

// =============================================================================== positions

static void LookAngles(const float from[3], const float to[3], float ang[3])
{
	float d[3];
	SubtractVectors(to, from, d);
	GetVectorAngles(d, ang);
	if (ang[0] > 180.0) ang[0] -= 360.0;
	if (ang[1] > 180.0) ang[1] -= 360.0;
}

// A position at `spot` (its floor), holding `aimFloor` (the floor where an enemy would stand).
static void SurveyAddPos(const char[] name, const char[] em, const char[] roles, const float spot[3], const float aimFloor[3])
{
	if (md_posCount >= MD_MAX_POS) return;
	int i = md_posCount++;
	strcopy(md_posName[i], sizeof(md_posName[]), name);
	CalloutAt(spot, md_posCallout[i], sizeof(md_posCallout[]));
	strcopy(md_posEm[i], sizeof(md_posEm[]), em);
	strcopy(md_posRoles[i], sizeof(md_posRoles[]), roles);
	md_posFallback[i][0] = '\0';
	strcopy(md_posStance[i], sizeof(md_posStance[]), "stand");
	md_posSide[i] = CS_TEAM_CT;
	md_posOrigin[i] = spot;
	md_posAim[i] = aimFloor;
	md_posAim[i][2] += 62.0;
	float eye[3], ang[3];
	eye = spot;
	eye[2] += 64.0;
	LookAngles(eye, md_posAim[i], ang);
	md_posAngles[i][0] = ang[0];
	md_posAngles[i][1] = ang[1];
}

static void SurveyRemovePos(int i)
{
	for (int j = i; j + 1 < md_posCount; j++)
	{
		strcopy(md_posName[j], sizeof(md_posName[]), md_posName[j + 1]);
		strcopy(md_posCallout[j], sizeof(md_posCallout[]), md_posCallout[j + 1]);
		strcopy(md_posEm[j], sizeof(md_posEm[]), md_posEm[j + 1]);
		strcopy(md_posRoles[j], sizeof(md_posRoles[]), md_posRoles[j + 1]);
		strcopy(md_posFallback[j], sizeof(md_posFallback[]), md_posFallback[j + 1]);
		strcopy(md_posStance[j], sizeof(md_posStance[]), md_posStance[j + 1]);
		md_posSide[j] = md_posSide[j + 1];
		md_posOrigin[j] = md_posOrigin[j + 1];
		md_posAim[j] = md_posAim[j + 1];
		md_posAngles[j][0] = md_posAngles[j + 1][0];
		md_posAngles[j][1] = md_posAngles[j + 1][1];
	}
	md_posCount--;
}

// The `count` areas that scored best (sv_score), their spots at least `spacing` apart.
static int SurveyPick(int count, float spacing, int[] picks)
{
	int n = 0;
	while (n < count)
	{
		int best = -1;
		float bestScore = 0.0;
		for (int a = 0; a < g_areaCount; a++)
		{
			if (sv_score[a] <= bestScore) continue;
			bool near = false;
			// Not a spot another position already has (a site's and the AWP's, say).
			for (int i = 0; i < md_posCount && !near; i++) if (GetVectorDistance(g_areaHide[a], md_posOrigin[i]) < 250.0) near = true;
			for (int k = 0; k < n && !near; k++) if (GetVectorDistance(g_areaHide[a], g_areaHide[picks[k]]) < spacing) near = true;
			if (near) continue;
			bestScore = sv_score[a];
			best = a;
		}
		if (best == -1) break;
		picks[n++] = best;
		sv_score[best] = 0.0;
	}
	return n;
}

static int RouteIndexOf(int area, int r)
{
	for (int i = 0; i < g_routeLen[r]; i++) if (g_route[r][i] == area) return i;
	return -1;
}

// Is area `a` within ~2 m of one of the first `upTo` areas of route `r` (on its floor)?
static bool NearRoute(int a, int r, int upTo)
{
	for (int i = 0; i < upTo && i < g_routeLen[r]; i++)
	{
		int b = g_route[r][i];
		if (Dist2D(g_areaPos[a], g_areaPos[b]) < 200.0 && FloatAbs(g_areaPos[a][2] - g_areaPos[b][2]) < 80.0) return true;
	}
	return false;
}

static bool OnTRoute(int a)
{
	for (int r = ROUTE_A1; r <= ROUTE_B2; r++) if (OnRoute(a, r)) return true;
	return false;
}

// Walking distance over the mesh from area `from` to every area (Dijkstra; unreachable 1e9).
void Flood(int from, float[] dist)
{
	static bool done[MAX_AREAS];
	for (int a = 0; a < g_areaCount; a++) { dist[a] = 1.0e9; done[a] = false; }
	dist[from] = 0.0;
	for (;;)
	{
		int u = -1;
		float best = 1.0e9;
		for (int a = 0; a < g_areaCount; a++) if (!done[a] && dist[a] < best) { best = dist[a]; u = a; }
		if (u == -1) break;
		done[u] = true;
		for (int k = 0; k < g_linkCount[u]; k++)
		{
			int v = g_link[u][k];
			if (v < 0 || done[v]) continue;
			float d = dist[u] + AreaDist(u, v);
			if (d < dist[v]) dist[v] = d;
		}
	}
}

// A spot the CTs reach well before the Ts (in time to set up, not a fight on the way there).
static bool CtHalf(int a) { return sv_fromCT[a] < 3000.0 && sv_fromCT[a] < sv_fromT[a] * 0.7; }

// Where the Ts come into site `s`: the last areas of its routes before the site, `back` areas back.
void TEntry(int s, int k, int back, float out[3])
{
	int r = s == 0 ? (k == 0 ? ROUTE_A1 : ROUTE_A2) : (k == 0 ? ROUTE_B1 : ROUTE_B2);
	int i = g_routeEntry[r] - back;
	if (i < 0) i = 0;
	out = g_areaPos[g_route[r][i]];
}

void Survey_Positions()
{
	md_posCount = 0;
	md_luCount = 0;
	Flood(g_ctSpawnArea, sv_fromCT);
	Flood(g_tSpawnArea, sv_fromT);
	char name[48];
	int picks[5];
	for (int s = 0; s < 2; s++)
	{
		int r1 = s == 0 ? ROUTE_A1 : ROUTE_B1, r2 = s == 0 ? ROUTE_A2 : ROUTE_B2;
		float pts[4][3];
		for (int k = 0; k < 2; k++) { TEntry(s, k, 1, pts[k * 2]); TEntry(s, k, 5, pts[k * 2 + 1]); }
		for (int a = 0; a < g_areaCount; a++)
		{
			sv_score[a] = 0.0;
			if (!StandArea(a) || !CtHalf(a) || GetVectorDistance(g_areaPos[a], g_siteCenter[s]) > 900.0 || OnRoute(a, r1) || OnRoute(a, r2)) continue;
			float bestPart = 0.0;
			for (int p = 0; p < 4; p++)
			{
				float d = GetVectorDistance(g_areaHide[a], pts[p]);
				if (d < 300.0 || d > 1700.0 || !Visible(g_areaHide[a], pts[p])) continue;
				float part = 1000.0 - FloatAbs(d - 800.0);
				sv_score[a] += part;
				if (part > bestPart) { bestPart = part; sv_aimAt[a] = pts[p]; }
			}
			if (sv_score[a] > 0.0 && g_areaPlace[a] == g_sitePlace[s]) sv_score[a] += 200.0;
		}
		int n = SurveyPick(5, 300.0, picks);
		for (int k = 0; k < n; k++)
		{
			FormatEx(name, sizeof(name), "%s site %d", sv_letter[s], k + 1);
			SurveyAddPos(name, s == 0 ? "A-site" : "B-site", "", g_areaHide[picks[k]], sv_aimAt[picks[k]]);
		}
	}

	// The AWP: the longest sight lines down the Ts' routes, from the CT half.
	for (int a = 0; a < g_areaCount; a++)
	{
		sv_score[a] = 0.0;
		if (!StandArea(a) || !CtHalf(a) || OnTRoute(a)) continue;
		float best = 0.0;
		int seen = 0;
		for (int r = 0; r < ROUTE_COUNT; r++)
		{
			int len = g_routeLen[r];
			if (len == 0) continue;
			int from = len / 4, to = r == ROUTE_MID ? len * 3 / 5 : g_routeEntry[r];
			int step = (to - from) / 10 > 1 ? (to - from) / 10 : 1;
			bool sees = false;
			for (int i = from; i < to; i += step)
			{
				float d = GetVectorDistance(g_areaHide[a], g_areaPos[g_route[r][i]]);
				if (d < 1000.0 || d > 3200.0 || !Visible(g_areaHide[a], g_areaPos[g_route[r][i]])) continue;
				sees = true;
				if (d > best) { best = d; sv_aimAt[a] = g_areaPos[g_route[r][i]]; }
			}
			if (sees) seen++;
		}
		if (best > 0.0) sv_score[a] = best + 400.0 * float(seen);
	}
	int n = SurveyPick(3, 600.0, picks);
	for (int k = 0; k < n; k++)
	{
		FormatEx(name, sizeof(name), "AWP %d", k + 1);
		SurveyAddPos(name, "AWP", "AWPer", g_areaHide[picks[k]], sv_aimAt[picks[k]]);
	}

	// Mid: the CT half's spots that watch the middle route.
	int len = g_routeLen[ROUTE_MID];
	if (g_hasMid && len > 0)
	{
		int step = len / 20 > 1 ? len / 20 : 1;
		for (int a = 0; a < g_areaCount; a++)
		{
			sv_score[a] = 0.0;
			if (!StandArea(a) || !CtHalf(a) || OnTRoute(a)) continue;
			float bestPart = 0.0;
			for (int i = len / 4; i < len * 13 / 20; i += step)
			{
				float p[3];
				p = g_areaPos[g_route[ROUTE_MID][i]];
				float d = GetVectorDistance(g_areaHide[a], p);
				if (d < 400.0 || d > 1500.0 || !Visible(g_areaHide[a], p)) continue;
				float part = 1000.0 - FloatAbs(d - 800.0);
				sv_score[a] += part;
				if (part > bestPart) { bestPart = part; sv_aimAt[a] = p; }
			}
		}
		n = SurveyPick(3, 400.0, picks);
		for (int k = 0; k < n; k++)
		{
			FormatEx(name, sizeof(name), "Mid %d", k + 1);
			SurveyAddPos(name, "Mid,Arch/Mid,Short,Highway,Popdog,Connector", "", g_areaHide[picks[k]], sv_aimAt[picks[k]]);
		}
	}
	MapData_Save();
	LogMessage("[EM2026] survey: %d position(s) found; the tour walks them", md_posCount);
}

// The tour is over: the positions that fewer than half of the bots reached go.
void Survey_TourDone()
{
	for (int i = 0; i < md_posCount;)
	{
		int trips = 0, reached = 0;
		for (int t = 0; t < tour_trips; t++)
		{
			if (!StrEqual(tour_tripTarget[t], md_posName[i])) continue;
			trips++;
			if (tour_tripReached[t]) reached++;
		}
		if (trips == 0 || reached * 2 < trips)
		{
			LogMessage("[EM2026] survey: %s dropped (%d of %d bots got there)", md_posName[i], reached, trips);
			SurveyRemovePos(i);
			continue;
		}
		i++;
	}
	static const char siteRoles[3][] = { "Anchor", "Support", "Trader" };
	for (int s = 0; s < 2; s++)
	{
		char label[16];
		FormatEx(label, sizeof(label), "%s site", sv_letter[s]);
		SurveyTrim(s == 0 ? "A-site" : "B-site", label, 3, siteRoles);
	}
	static const char awpRoles[3][] = { "AWPer", "AWPer", "AWPer" };
	SurveyTrim("AWP", "AWP", 2, awpRoles);
	static const char noRoles[3][] = { "", "", "" };
	SurveyTrim("Mid", "Mid", 2, noRoles);
	MapData_Save();
	sv_phase = 1;
	LogMessage("[EM2026] survey: %d position(s) kept; the lineups next round", md_posCount);
}

// The positions of Esports Manager 2026 position `em`: the first `keep` (the best found) stay,
// numbered again under `label`, with the roles in order.
static void SurveyTrim(const char[] em, const char[] label, int keep, const char[][] roles)
{
	int n = 0;
	for (int i = 0; i < md_posCount;)
	{
		if (!InList(md_posEm[i], em)) { i++; continue; }
		if (n >= keep) { SurveyRemovePos(i); continue; }
		FormatEx(md_posName[i], sizeof(md_posName[]), "%s %d", label, n + 1);
		strcopy(md_posRoles[i], sizeof(md_posRoles[]), roles[n]);
		n++;
		i++;
	}
}

// =============================================================================== lineups

static void SurveyAddJob(int kind, int side, int site, const float target[3], float tol, const char[] name, const char[] purpose)
{
	if (sv_jobCount >= SV_JOBS) return;
	int j = sv_jobCount++;
	sv_jobKind[j] = kind;
	sv_jobSide[j] = side;
	sv_jobSite[j] = site;
	sv_jobTarget[j] = target;
	sv_jobTol[j] = tol;
	sv_jobState[j] = 0;
	sv_jobTry[j] = 0;
	sv_jobThrows[j] = 0;
	sv_jobBest[j] = 1.0e9;
	sv_candCount[j] = 0;
	strcopy(sv_jobName[j], sizeof(sv_jobName[]), name);
	strcopy(sv_jobPurpose[j], sizeof(sv_jobPurpose[]), purpose);
}

void Survey_LineupsStart()
{
	md_luCount = 0;
	sv_jobCount = 0;
	sv_prepared = 0;
	char name[48], purpose[48];
	for (int s = 0; s < 2; s++)
	{
		float entry[3], flash[3], anchor[3];
		TEntry(s, 0, 1, entry);
		// The first position found on the site, else its middle.
		anchor = g_siteCenter[s];
		for (int i = 0; i < md_posCount; i++) if (InList(md_posEm[i], s == 0 ? "A-site" : "B-site")) { anchor = md_posOrigin[i]; break; }

		FormatEx(purpose, sizeof(purpose), "%s execute", sv_letter[s]);
		FormatEx(name, sizeof(name), "%s CT entrance smoke", sv_letter[s]);
		SurveyAddJob(NADE_SMOKE, CS_TEAM_T, s, g_ctEntryPos[s], 110.0, name, purpose);
		// The anchor's view of the Ts' way in cut: a smoke two fifths of the way from him to it.
		if (GetVectorDistance(anchor, g_siteCenter[s]) > 1.0)
		{
			float cross[3];
			for (int k = 0; k < 3; k++) cross[k] = anchor[k] + (entry[k] - anchor[k]) * 0.4;
			int a = AreaAt(cross);
			if (a >= 0)
			{
				cross[2] = g_areaPos[a][2];
				FormatEx(name, sizeof(name), "%s anchor smoke", sv_letter[s]);
				SurveyAddJob(NADE_SMOKE, CS_TEAM_T, s, cross, 110.0, name, purpose);
			}
		}
		flash = g_siteCenter[s];
		flash[2] += 90.0;
		FormatEx(name, sizeof(name), "%s site flash", sv_letter[s]);
		SurveyAddJob(NADE_FLASH, CS_TEAM_T, s, flash, 170.0, name, purpose);
		FormatEx(name, sizeof(name), "%s site HE", sv_letter[s]);
		SurveyAddJob(NADE_HE, CS_TEAM_T, s, anchor, 160.0, name, purpose);

		FormatEx(purpose, sizeof(purpose), "%s hold", sv_letter[s]);
		FormatEx(name, sizeof(name), "%s T entrance smoke", sv_letter[s]);
		SurveyAddJob(NADE_SMOKE, CS_TEAM_CT, s, entry, 110.0, name, purpose);
		flash = entry;
		flash[2] += 90.0;
		FormatEx(name, sizeof(name), "%s entrance flash", sv_letter[s]);
		SurveyAddJob(NADE_FLASH, CS_TEAM_CT, s, flash, 170.0, name, purpose);
		FormatEx(name, sizeof(name), "%s entrance HE", sv_letter[s]);
		SurveyAddJob(NADE_HE, CS_TEAM_CT, s, entry, 160.0, name, purpose);
	}
	if (g_hasMid) SurveyAddJob(NADE_SMOKE, CS_TEAM_T, -1, g_midPos, 110.0, "Mid smoke", "Mid");

	for (int c = 1; c <= MaxClients; c++)
	{
		sv_job[c] = -1;
		if (!IsClientInGame(c) || !IsFakeClient(c) || !IsPlayerAlive(c)) continue;
		SetEntProp(c, Prop_Data, "m_takedamage", 0); // the HEs and flashes hit no one
	}
	sv_started = GetGameTime();
	LogMessage("[EM2026] survey: %d lineup(s) to find", sv_jobCount);
	CreateTimer(0.1, Timer_Survey, _, TIMER_REPEAT | TIMER_FLAG_NO_MAPCHANGE);
}

// Does a CT position of site `s` (mid's for -1) see area `a`?
static bool InCTPositionsSight(int a, int s)
{
	for (int i = 0; i < md_posCount; i++)
	{
		if (!InList(md_posEm[i], s == 0 ? "A-site" : s == 1 ? "B-site" : "Mid")) continue;
		if (Visible(md_posOrigin[i], g_areaPos[a])) return true;
	}
	return false;
}

// Where job `j` can be thrown from: the spots of its side that the flight model says reach the
// target, nearest first, out of the target's sight counting as nearer.
static void SurveyCandidates(int j)
{
	int kind = sv_jobKind[j], s = sv_jobSite[j];
	float minD = 350.0, maxD = kind == NADE_SMOKE ? 1500.0 : 1100.0;
	static int list[MAX_AREAS];
	int n = 0;
	for (int a = 0; a < g_areaCount; a++)
	{
		if (!StandArea(a)) continue;
		float d = Dist2D(g_areaPos[a], sv_jobTarget[j]);
		if (d < minD || d > maxD) continue;
		bool ok;
		if (sv_jobSide[j] == CS_TEAM_T)
		{
			if (s < 0)
			{
				int i = RouteIndexOf(a, ROUTE_MID);
				ok = i >= 0 && i < g_routeLen[ROUTE_MID] * 9 / 20;
			}
			else
			{
				int r1 = s == 0 ? ROUTE_A1 : ROUTE_B1, r2 = s == 0 ? ROUTE_A2 : ROUTE_B2;
				ok = NearRoute(a, r1, g_routeEntry[r1] - 2) || NearRoute(a, r2, g_routeEntry[r2] - 2);
			}
		}
		else
		{
			// The CTs: behind the target, seen from their spawn, and off the Ts' way in.
			int r1 = s == 0 ? ROUTE_A1 : ROUTE_B1, r2 = s == 0 ? ROUTE_A2 : ROUTE_B2;
			int i1 = RouteIndexOf(a, r1), i2 = RouteIndexOf(a, r2);
			ok = (i1 == -1 || i1 >= g_routeEntry[r1]) && (i2 == -1 || i2 >= g_routeEntry[r2])
				&& GetVectorDistance(g_areaPos[a], g_ctSpawn) < GetVectorDistance(sv_jobTarget[j], g_ctSpawn)
				&& GetVectorDistance(g_areaPos[a], g_siteCenter[s]) < 1300.0;
		}
		if (ok) list[n++] = a;
	}
	// At most 24 tried in the flight model, spread over the list.
	int step = n > 24 ? n / 24 : 1;
	float candScore[SV_CANDS];
	sv_candCount[j] = 0;
	for (int k = 0; k < n; k += step)
	{
		int a = list[k];
		float eye[3], aim[3];
		eye = g_areaPos[a];
		eye[2] += 64.0;
		float err = SolveFrom(eye, kind, sv_jobTarget[j], aim);
		if (err > sv_jobTol[j] * 0.6) continue;
		// Thrown from cover: out of the target's sight, and for the Ts out of the CT positions' sight.
		float score = err + (Visible(g_areaPos[a], sv_jobTarget[j]) ? 250.0 : 0.0)
			+ (sv_jobSide[j] == CS_TEAM_T && InCTPositionsSight(a, s) ? 400.0 : 0.0);
		// Into the sorted short list.
		int at = sv_candCount[j];
		while (at > 0 && candScore[at - 1] > score) at--;
		if (at >= SV_CANDS) continue;
		for (int m = (sv_candCount[j] < SV_CANDS ? sv_candCount[j] : SV_CANDS - 1); m > at; m--)
		{
			sv_candArea[j][m] = sv_candArea[j][m - 1];
			candScore[m] = candScore[m - 1];
		}
		sv_candArea[j][at] = a;
		candScore[at] = score;
		if (sv_candCount[j] < SV_CANDS) sv_candCount[j]++;
	}
	if (sv_candCount[j] == 0)
	{
		sv_jobState[j] = 3;
		LogMessage("[EM2026] survey: %s: no spot of %d reaches it in the flight model", sv_jobName[j], n);
	}
	else LogMessage("[EM2026] survey: %s: %d spot(s) to throw from (of %d)", sv_jobName[j], sv_candCount[j], n);
}

public Action Timer_Survey(Handle timer)
{
	if (!g_survey || sv_phase != 1 || !g_roundLive) return Plugin_Stop;
	if (sv_prepared < sv_jobCount) { SurveyCandidates(sv_prepared++); return Plugin_Continue; }
	float now = GetGameTime();
	bool open = false;
	for (int j = 0; j < sv_jobCount; j++) if (sv_jobState[j] < 2) open = true;
	if (!open || now - sv_started > 420.0) { Survey_Finish(); return Plugin_Stop; }
	// Free bots take the waiting jobs of their side.
	for (int c = 1; c <= MaxClients; c++)
	{
		if (!IsClientInGame(c) || !IsFakeClient(c) || !IsPlayerAlive(c) || sv_job[c] != -1) continue;
		for (int j = 0; j < sv_jobCount; j++)
		{
			if (sv_jobState[j] != 0 || sv_jobSide[j] != GetClientTeam(c)) continue;
			sv_jobState[j] = 1;
			sv_job[c] = j;
			sv_stage[c] = 0;
			sv_aimTarget[c] = sv_jobTarget[j];
			sv_corrected[c] = false;
			break;
		}
	}
	return Plugin_Continue;
}

public void Survey_Detonate(Event event, const char[] name, bool dontBroadcast)
{
	if (!g_survey || sv_phase != 1) return;
	int c = GetClientOfUserId(event.GetInt("userid"));
	if (c == 0 || sv_job[c] == -1 || sv_stage[c] != 4 || sv_landed[c]) return;
	sv_land[c][0] = event.GetFloat("x");
	sv_land[c][1] = event.GetFloat("y");
	sv_land[c][2] = event.GetFloat("z");
	sv_landed[c] = true;
}

// One tick of a survey throw: put there, the grenade out, the pin, the release along the angles the
// flight model gives from the bot's own eye, then the wait for it to go off.
bool Survey_RunCmd(int c, int &buttons, float vel[3], float angles[3], int &weapon)
{
	if (!g_survey || sv_phase != 1 || c <= 0 || c > MaxClients || sv_job[c] == -1) return false;
	if (!IsPlayerAlive(c)) { sv_jobState[sv_job[c]] = 0; sv_job[c] = -1; return false; }
	int j = sv_job[c], kind = sv_jobKind[j];
	float now = GetGameTime();
	vel[0] = 0.0; vel[1] = 0.0; vel[2] = 0.0;
	buttons = 0;
	int nade = FindWeapon(c, g_nadeClass[kind]);
	switch (sv_stage[c])
	{
		case 0:
		{
			float pos[3], zero[3];
			pos = g_areaPos[sv_candArea[j][sv_jobTry[j]]];
			pos[2] += 4.0;
			TeleportEntity(c, pos, NULL_VECTOR, zero);
			if (nade == -1) GivePlayerItem(c, g_nadeClass[kind]);
			sv_stage[c] = 1;
			sv_time[c] = now + 0.5;
		}
		case 1:
		{
			if (now < sv_time[c]) return true;
			float eye[3];
			GetClientEyePosition(c, eye);
			GetClientAbsOrigin(c, sv_origin[c]);
			if (SolveFrom(eye, kind, sv_aimTarget[c], sv_aim[c]) > sv_jobTol[j] || nade == -1) { SurveyNext(c, j, "the flight model misses from where it stands"); return true; }
			FakeClientCommandEx(c, "use %s", g_nadeClass[kind]);
			sv_stage[c] = 2;
			sv_time[c] = now + 0.6;
		}
		case 2, 3:
		{
			if (nade == -1) { SurveyNext(c, j, "no grenade"); return true; }
			weapon = nade;
			angles = sv_aim[c];
			TeleportEntity(c, NULL_VECTOR, angles, NULL_VECTOR);
			if (sv_stage[c] == 2)
			{
				if (GetEntPropEnt(c, Prop_Send, "m_hActiveWeapon") == nade && now >= sv_time[c]) { sv_stage[c] = 3; sv_time[c] = now + 0.5; }
				else if (now > sv_time[c] + 2.0) SurveyNext(c, j, "the grenade never came up");
			}
			else
			{
				buttons = IN_ATTACK;
				if (now >= sv_time[c]) { sv_stage[c] = 4; sv_time[c] = now; sv_landed[c] = false; buttons = 0; }
			}
		}
		default:
		{
			// Released: the angles held a moment (the grenade leaves a little after), then the wait.
			if (now < sv_time[c] + 0.6)
			{
				angles = sv_aim[c];
				TeleportEntity(c, NULL_VECTOR, angles, NULL_VECTOR);
			}
			if (!sv_landed[c] && now < sv_time[c] + 8.0) return true;
			sv_jobThrows[j]++;
			float err = sv_landed[c] ? GetVectorDistance(sv_land[c], sv_jobTarget[j]) : 1.0e9;
			if (err < sv_jobBest[j]) sv_jobBest[j] = err;
			if (err <= sv_jobTol[j])
			{
				SurveyAddLineup(j, sv_origin[c], sv_aim[c], sv_land[c]);
				sv_jobState[j] = 2;
				sv_job[c] = -1;
				LogMessage("[EM2026] survey: %s kept (went off %.0f units from its target)", sv_jobName[j], err);
			}
			else if (sv_landed[c] && !sv_corrected[c] && err < sv_jobTol[j] * 5.0)
			{
				// The flight model's error from here, the other way: once more from the same spot.
				for (int k = 0; k < 3; k++) sv_aimTarget[c][k] += sv_jobTarget[j][k] - sv_land[c][k];
				sv_corrected[c] = true;
				LogMessage("[EM2026] survey: %s from spot %d went off %.0f units from its target: corrected once", sv_jobName[j], sv_jobTry[j] + 1, err);
				FakeClientCommandEx(c, "lastinv");
				sv_stage[c] = 0;
			}
			else
			{
				char why[64];
				if (sv_landed[c]) FormatEx(why, sizeof(why), "went off %.0f units from its target", err);
				else strcopy(why, sizeof(why), "never went off");
				SurveyNext(c, j, why);
			}
		}
	}
	return true;
}

// A try that failed: the job's next spot, or the job given up.
static void SurveyNext(int c, int j, const char[] why)
{
	LogMessage("[EM2026] survey: %s from spot %d: %s", sv_jobName[j], sv_jobTry[j] + 1, why);
	FakeClientCommandEx(c, "lastinv");
	sv_aimTarget[c] = sv_jobTarget[j];
	sv_corrected[c] = false;
	if (++sv_jobTry[j] < sv_candCount[j]) { sv_stage[c] = 0; return; }
	sv_jobState[j] = 3;
	sv_job[c] = -1;
}

static void SurveyAddLineup(int j, const float origin[3], const float aim[3], const float land[3])
{
	if (md_luCount >= MD_MAX_LINEUPS) return;
	int i = md_luCount++;
	strcopy(md_luName[i], sizeof(md_luName[]), sv_jobName[j]);
	strcopy(md_luPurpose[i], sizeof(md_luPurpose[]), sv_jobPurpose[j]);
	md_luNade[i] = sv_jobKind[j];
	md_luSide[i] = sv_jobSide[j];
	md_luOrigin[i] = origin;
	md_luAngles[i][0] = aim[0];
	md_luAngles[i][1] = aim[1];
	md_luJump[i] = false;
	md_luLand[i] = land;
}

void Survey_Finish()
{
	sv_phase = 2;
	for (int c = 1; c <= MaxClients; c++)
	{
		sv_job[c] = -1;
		if (IsClientInGame(c) && IsPlayerAlive(c)) SetEntProp(c, Prop_Data, "m_takedamage", 2);
	}
	MapData_Save();
	char dir[PLATFORM_MAX_PATH], path[PLATFORM_MAX_PATH], q[110];
	TelemetryDir(dir, sizeof(dir));
	FormatEx(path, sizeof(path), "%s/survey.json", dir);
	File f = OpenFile(path, "w");
	if (f != null)
	{
		f.WriteLine("{");
		f.WriteLine("  \"map\": \"%s\", \"positions\": %d, \"lineups\": %d,", md_map, md_posCount, md_luCount);
		f.WriteLine("  \"position_list\": [");
		for (int i = 0; i < md_posCount; i++)
		{
			JsonQuote(md_posName[i], q, sizeof(q));
			f.WriteLine("    {\"name\": %s, \"em\": \"%s\", \"origin\": [%.0f, %.0f, %.0f]}%s", q, md_posEm[i],
				md_posOrigin[i][0], md_posOrigin[i][1], md_posOrigin[i][2], i + 1 < md_posCount ? "," : "");
		}
		f.WriteLine("  ],");
		f.WriteLine("  \"lineup_jobs\": [");
		for (int j = 0; j < sv_jobCount; j++)
		{
			JsonQuote(sv_jobName[j], q, sizeof(q));
			f.WriteLine("    {\"name\": %s, \"kept\": %s, \"spots\": %d, \"throws\": %d, \"best_error\": %.0f}%s", q,
				sv_jobState[j] == 2 ? "true" : "false", sv_candCount[j], sv_jobThrows[j], sv_jobBest[j] < 1.0e8 ? sv_jobBest[j] : -1.0,
				j + 1 < sv_jobCount ? "," : "");
		}
		f.WriteLine("  ]");
		f.WriteLine("}");
		delete f;
	}
	LogMessage("[EM2026] survey over: %d position(s), %d of %d lineup(s)", md_posCount, md_luCount, sv_jobCount);
	CS_TerminateRound(2.0, CSRoundEnd_CTWin, true);
}
