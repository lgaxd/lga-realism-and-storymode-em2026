// The map as data (included by em2026.sp): named positions and callouts recorded in the game.
//
// data/em2026/maps/<map>.json (schema 1; the repository keeps them in tools/css/maps/):
//   "callouts":  [{"name": "Long A", "pos": [x, y, z]}]: a point inside each callout; every area of
//                the navigation mesh takes the name of the nearest one (the bots' and the calls' names)
//   "positions": [{"name": "A Site Goose", "side": "ct", "callout": "A Site", "em": ["A-site"],
//                  "roles": ["Anchor"], "origin": [x, y, z], "angles": [pitch, yaw], "aim": [x, y, z],
//                  "stance": "stand", "fallback": ["A Site Car"]}]
//                where a player stands (origin), where he looks (angles) and the point his crosshair
//                holds at an enemy's head height (aim); the Esports Manager 2026 CT Positions and roles
//                it serves; the positions to take when it can't be taken.
//   "lineups":   [{"name": "Xbox smoke", "nade": "smoke", "side": "t", "purpose": "A execute",
//                  "origin": [x, y, z], "angles": [pitch, yaw], "jump": false, "land": [x, y, z]}]
//                a grenade thrown from a spot at an angle (a jump-throw or not) and where it landed;
//                the purpose names the site it serves first ("A ...", "B ...", "Mid ...").
//                Recorded by throwing it: em_lineup_rec <name> [purpose words], then throw.
//
// Found in the game by the survey (em2026_survey.sp: python tools/css/harness.py --survey), or
// recorded with the console commands below, standing in the spot and aiming (tools/css/record.py
// opens the game for it). em_map_validate checks every position: on the navigation mesh, reachable
// from both spawns, looking at something more than ~4 m away.

#define MD_MAX_POS 96
#define MD_MAX_CALLOUTS 64
#define MD_USEFUL_SIGHT 150.0

char md_posName[MD_MAX_POS][48], md_posCallout[MD_MAX_POS][32], md_posEm[MD_MAX_POS][96], md_posRoles[MD_MAX_POS][96];
char md_posFallback[MD_MAX_POS][160], md_posStance[MD_MAX_POS][8];
int md_posSide[MD_MAX_POS];       // CS_TEAM_T, CS_TEAM_CT, or 0 for both
float md_posOrigin[MD_MAX_POS][3], md_posAngles[MD_MAX_POS][2], md_posAim[MD_MAX_POS][3];
int md_posCount;
char md_calloutName[MD_MAX_CALLOUTS][32];
float md_calloutPos[MD_MAX_CALLOUTS][3];
int md_calloutCount;
char md_map[64];
bool md_show;

#define MD_MAX_LINEUPS 64
char md_luName[MD_MAX_LINEUPS][48], md_luPurpose[MD_MAX_LINEUPS][48];
int md_luNade[MD_MAX_LINEUPS], md_luSide[MD_MAX_LINEUPS], md_luCount;
float md_luOrigin[MD_MAX_LINEUPS][3], md_luAngles[MD_MAX_LINEUPS][2], md_luLand[MD_MAX_LINEUPS][3];
bool md_luJump[MD_MAX_LINEUPS];
// A lineup being recorded: by whom, its name, and the throw waiting for its landing.
int md_recClient, md_recNade, md_recSide;
char md_recName[48], md_recPurpose[48];
float md_recOrigin[3], md_recAngles[2];
bool md_recJump, md_recThrown;

void MapData_Init()
{
	RegConsoleCmd("em_pos_add", Cmd_PosAdd, "em_pos_add <name> <ct|t|any> [EM position, e.g. A-site] [role]: records the spot you stand in and the aim you hold");
	RegConsoleCmd("em_pos_set", Cmd_PosSet, "em_pos_set <name> <callout|em|roles|fallback|stance|side> <value>: changes a field (lists comma-separated)");
	RegConsoleCmd("em_pos_aim", Cmd_PosAim, "em_pos_aim <name>: records again where the position looks, from where you stand");
	RegConsoleCmd("em_pos_del", Cmd_PosDel, "em_pos_del <name>: deletes a position");
	RegConsoleCmd("em_pos_list", Cmd_PosList, "em_pos_list: lists the map's positions");
	RegConsoleCmd("em_pos_goto", Cmd_PosGoto, "em_pos_goto <name>: takes you to a position, looking where it looks");
	RegConsoleCmd("em_callout_add", Cmd_CalloutAdd, "em_callout_add <name>: records a callout at your feet");
	RegConsoleCmd("em_callout_del", Cmd_CalloutDel, "em_callout_del <name>: deletes a callout");
	RegConsoleCmd("em_callout_list", Cmd_CalloutList, "em_callout_list: lists the map's callouts");
	RegConsoleCmd("em_map_validate", Cmd_MapValidate, "em_map_validate: checks every position");
	RegConsoleCmd("em_map_show", Cmd_MapShow, "em_map_show: shows or hides the positions on the map");
	RegConsoleCmd("em_lineup_rec", Cmd_LineupRec, "em_lineup_rec <name> [purpose, e.g. A execute]: the next grenade you throw is recorded as this lineup");
	RegConsoleCmd("em_lineup_del", Cmd_LineupDel, "em_lineup_del <name>: deletes a lineup");
	RegConsoleCmd("em_lineup_list", Cmd_LineupList, "em_lineup_list: lists the map's lineups");
	RegConsoleCmd("em_lineup_goto", Cmd_LineupGoto, "em_lineup_goto <name>: takes you to a lineup, aiming as it was thrown");
	HookEvent("smokegrenade_detonate", MapData_Detonate);
	HookEvent("flashbang_detonate", MapData_Detonate);
	HookEvent("hegrenade_detonate", MapData_Detonate);
}

void MapData_MapStart()
{
	GetCurrentMap(md_map, sizeof(md_map));
	MapData_Load();
	CreateTimer(1.0, Timer_MapShow, _, TIMER_REPEAT | TIMER_FLAG_NO_MAPCHANGE);
}

void MapDataPath(char[] path, int size)
{
	char dir[PLATFORM_MAX_PATH];
	DataPath(dir, sizeof(dir), "maps");
	if (!DirExists(dir)) CreateDirectory(dir, 511);
	FormatEx(path, size, "%s/%s.json", dir, md_map);
}

void MapData_Load()
{
	md_posCount = 0;
	md_calloutCount = 0;
	md_luCount = 0;
	md_recClient = 0;
	char path[PLATFORM_MAX_PATH];
	MapDataPath(path, sizeof(path));
	if (!FileExists(path)) return;
	KeyValues kv = new KeyValues("map");
	char error[160];
	if (!JsonFileToKv(path, kv, error, sizeof(error))) { LogError("[EM2026] %s: %s", path, error); delete kv; return; }
	if (kv.GetNum("schema", 0) != 1) { LogError("[EM2026] %s: schema %d, this plugin reads 1", path, kv.GetNum("schema", 0)); delete kv; return; }
	char p[64], value[32];
	int n = JCount(kv, "callouts");
	for (int i = 0; i < n && md_calloutCount < MD_MAX_CALLOUTS; i++)
	{
		FormatEx(p, sizeof(p), "callouts/%d", i);
		JGet(kv, p, "name", md_calloutName[md_calloutCount], sizeof(md_calloutName[]));
		FormatEx(p, sizeof(p), "callouts/%d/pos", i);
		for (int k = 0; k < 3; k++) { IntToString(k, value, sizeof(value)); md_calloutPos[md_calloutCount][k] = JGetFloat(kv, p, value); }
		md_calloutCount++;
	}
	n = JCount(kv, "positions");
	for (int i = 0; i < n && md_posCount < MD_MAX_POS; i++)
	{
		int j = md_posCount++;
		FormatEx(p, sizeof(p), "positions/%d", i);
		JGet(kv, p, "name", md_posName[j], sizeof(md_posName[]));
		JGet(kv, p, "callout", md_posCallout[j], sizeof(md_posCallout[]));
		JGet(kv, p, "stance", md_posStance[j], sizeof(md_posStance[]), "stand");
		JGet(kv, p, "side", value, sizeof(value), "any");
		md_posSide[j] = SideFromText(value);
		ReadList(kv, i, "em", md_posEm[j], sizeof(md_posEm[]));
		ReadList(kv, i, "roles", md_posRoles[j], sizeof(md_posRoles[]));
		ReadList(kv, i, "fallback", md_posFallback[j], sizeof(md_posFallback[]));
		ReadVector(kv, i, "origin", md_posOrigin[j], 3);
		float ang[3];
		ReadVector(kv, i, "angles", ang, 2);
		md_posAngles[j][0] = ang[0];
		md_posAngles[j][1] = ang[1];
		ReadVector(kv, i, "aim", md_posAim[j], 3);
	}
	n = JCount(kv, "lineups");
	for (int i = 0; i < n && md_luCount < MD_MAX_LINEUPS; i++)
	{
		int j = md_luCount++;
		FormatEx(p, sizeof(p), "lineups/%d", i);
		JGet(kv, p, "name", md_luName[j], sizeof(md_luName[]));
		JGet(kv, p, "purpose", md_luPurpose[j], sizeof(md_luPurpose[]));
		JGet(kv, p, "nade", value, sizeof(value), "smoke");
		md_luNade[j] = StrEqual(value, "flash") ? NADE_FLASH : StrEqual(value, "he") ? NADE_HE : NADE_SMOKE;
		JGet(kv, p, "side", value, sizeof(value), "any");
		md_luSide[j] = SideFromText(value);
		md_luJump[j] = JGetInt(kv, p, "jump") != 0;
		char k[4];
		for (int a = 0; a < 3; a++)
		{
			IntToString(a, k, sizeof(k));
			FormatEx(p, sizeof(p), "lineups/%d/origin", i);
			md_luOrigin[j][a] = JGetFloat(kv, p, k);
			FormatEx(p, sizeof(p), "lineups/%d/land", i);
			md_luLand[j][a] = JGetFloat(kv, p, k);
			if (a < 2) { FormatEx(p, sizeof(p), "lineups/%d/angles", i); md_luAngles[j][a] = JGetFloat(kv, p, k); }
		}
	}
	delete kv;
	LogMessage("[EM2026] %s: %d recorded position(s), %d callout(s), %d lineup(s)", md_map, md_posCount, md_calloutCount, md_luCount);
}

static void ReadList(KeyValues kv, int i, const char[] key, char[] out, int size)
{
	char p[64], value[64];
	FormatEx(p, sizeof(p), "positions/%d/%s", i, key);
	out[0] = '\0';
	if (JPath(kv, p) && kv.GotoFirstSubKey(false))
	{
		do
		{
			kv.GetString(NULL_STRING, value, sizeof(value));
			if (out[0] != '\0') StrCat(out, size, ",");
			StrCat(out, size, value);
		} while (kv.GotoNextKey(false));
	}
	kv.Rewind();
}

static void ReadVector(KeyValues kv, int i, const char[] key, float[] out, int n)
{
	char p[64], k[4];
	FormatEx(p, sizeof(p), "positions/%d/%s", i, key);
	for (int j = 0; j < n; j++) { IntToString(j, k, sizeof(k)); out[j] = JGetFloat(kv, p, k); }
}

int SideFromText(const char[] text)
{
	if (StrEqual(text, "ct", false)) return CS_TEAM_CT;
	if (StrEqual(text, "t", false)) return CS_TEAM_T;
	return 0;
}

static void WriteList(const char[] list, char[] out, int size)
{
	char items[12][48], q[64];
	int n = list[0] == '\0' ? 0 : ExplodeString(list, ",", items, sizeof(items), sizeof(items[]));
	strcopy(out, size, "[");
	for (int i = 0; i < n; i++)
	{
		TrimString(items[i]);
		JsonQuote(items[i], q, sizeof(q));
		if (i > 0) StrCat(out, size, ", ");
		StrCat(out, size, q);
	}
	StrCat(out, size, "]");
}

void MapData_Save()
{
	char path[PLATFORM_MAX_PATH], temp[PLATFORM_MAX_PATH];
	MapDataPath(path, sizeof(path));
	FormatEx(temp, sizeof(temp), "%s.tmp", path);
	File f = OpenFile(temp, "w");
	if (f == null) { LogError("[EM2026] cannot write %s", temp); return; }
	char q[96], q2[64], em[256], roles[256], fallback[384];
	JsonQuote(md_map, q, sizeof(q));
	f.WriteLine("{");
	f.WriteLine("  \"schema\": 1,");
	f.WriteLine("  \"map\": %s,", q);
	f.WriteLine("  \"callouts\": [");
	for (int i = 0; i < md_calloutCount; i++)
	{
		JsonQuote(md_calloutName[i], q, sizeof(q));
		f.WriteLine("    {\"name\": %s, \"pos\": [%.1f, %.1f, %.1f]}%s", q, md_calloutPos[i][0], md_calloutPos[i][1], md_calloutPos[i][2], i + 1 < md_calloutCount ? "," : "");
	}
	f.WriteLine("  ],");
	f.WriteLine("  \"positions\": [");
	for (int i = 0; i < md_posCount; i++)
	{
		JsonQuote(md_posName[i], q, sizeof(q));
		JsonQuote(md_posCallout[i], q2, sizeof(q2));
		WriteList(md_posEm[i], em, sizeof(em));
		WriteList(md_posRoles[i], roles, sizeof(roles));
		WriteList(md_posFallback[i], fallback, sizeof(fallback));
		f.WriteLine("    {\"name\": %s, \"side\": \"%s\", \"callout\": %s, \"em\": %s, \"roles\": %s, \"stance\": \"%s\",", q,
			md_posSide[i] == CS_TEAM_CT ? "ct" : md_posSide[i] == CS_TEAM_T ? "t" : "any", q2, em, roles, md_posStance[i]);
		f.WriteLine("     \"origin\": [%.1f, %.1f, %.1f], \"angles\": [%.2f, %.2f], \"aim\": [%.1f, %.1f, %.1f], \"fallback\": %s}%s",
			md_posOrigin[i][0], md_posOrigin[i][1], md_posOrigin[i][2], md_posAngles[i][0], md_posAngles[i][1],
			md_posAim[i][0], md_posAim[i][1], md_posAim[i][2], fallback, i + 1 < md_posCount ? "," : "");
	}
	f.WriteLine("  ],");
	f.WriteLine("  \"lineups\": [");
	for (int i = 0; i < md_luCount; i++)
	{
		JsonQuote(md_luName[i], q, sizeof(q));
		JsonQuote(md_luPurpose[i], q2, sizeof(q2));
		f.WriteLine("    {\"name\": %s, \"nade\": \"%s\", \"side\": \"%s\", \"purpose\": %s, \"jump\": %s,", q,
			md_luNade[i] == NADE_FLASH ? "flash" : md_luNade[i] == NADE_HE ? "he" : "smoke",
			md_luSide[i] == CS_TEAM_CT ? "ct" : md_luSide[i] == CS_TEAM_T ? "t" : "any", q2, md_luJump[i] ? "true" : "false");
		f.WriteLine("     \"origin\": [%.1f, %.1f, %.1f], \"angles\": [%.2f, %.2f], \"land\": [%.1f, %.1f, %.1f]}%s",
			md_luOrigin[i][0], md_luOrigin[i][1], md_luOrigin[i][2], md_luAngles[i][0], md_luAngles[i][1],
			md_luLand[i][0], md_luLand[i][1], md_luLand[i][2], i + 1 < md_luCount ? "," : "");
	}
	f.WriteLine("  ]");
	f.WriteLine("}");
	delete f;
	DeleteFile(path);
	RenameFile(path, temp);
}

void PositionName(int i, char[] name, int size) { strcopy(name, size, md_posName[i]); }

int MapData_PositionCount() { return md_posCount; }

// Position i: its name, spot and aim (at floor level); returns its side (0 for both).
int MapData_Position(int i, char[] name, int size, float spot[3], float look[3])
{
	strcopy(name, size, md_posName[i]);
	spot = md_posOrigin[i];
	look = md_posAim[i];
	look[2] -= 62.0;
	return md_posSide[i];
}

// The positions serving a site (Esports Manager 2026's "A-site" or "B-site"), in the file's order.
int MapData_SiteSpots(int site, float[][] spots, int max)
{
	int n = 0;
	for (int i = 0; i < md_posCount && n < max; i++)
		if (InList(md_posEm[i], site == 0 ? "A-site" : "B-site")) { spots[n][0] = md_posOrigin[i][0]; spots[n][1] = md_posOrigin[i][1]; spots[n][2] = md_posOrigin[i][2]; n++; }
	return n;
}

int PositionIndex(const char[] name)
{
	for (int i = 0; i < md_posCount; i++) if (StrEqual(md_posName[i], name, false)) return i;
	return -1;
}

// Is `item` in the comma-separated `list` (case ignored)?
bool InList(const char[] list, const char[] item)
{
	char parts[8][48];
	int n = ExplodeString(list, ",", parts, sizeof(parts), sizeof(parts[]));
	for (int i = 0; i < n; i++)
	{
		TrimString(parts[i]);
		if (StrEqual(parts[i], item, false)) return true;
	}
	return false;
}

// A recorded position for a bot: of its side, serving its Esports Manager 2026 position (`em`, or
// any when empty), its role first, not already taken by a teammate. `look` is the point it aims at,
// at floor level (the mover adds the head height). Returns the position's index, or -1.
int RecordedSpot(int c, const char[] em, const char[] role, float spot[3], float look[3])
{
	int side = GetClientTeam(c), pick = -1, pickScore = -1;
	for (int i = 0; i < md_posCount; i++)
	{
		if (md_posSide[i] != 0 && md_posSide[i] != side) continue;
		if (em[0] != '\0' && !InList(md_posEm[i], em)) continue;
		bool taken = false;
		for (int o = 1; o <= MaxClients && !taken; o++)
			if (o != c && IsClientInGame(o) && IsFakeClient(o) && IsPlayerAlive(o) && GetClientTeam(o) == side && g_task[o] != TASK_FREE
				&& GetVectorDistance(g_goal[o], md_posOrigin[i]) < 24.0) taken = true;
		if (taken) continue;
		int score = (role[0] != '\0' && InList(md_posRoles[i], role) ? 2 : 0) + GetRandomInt(0, 1);
		if (score > pickScore) { pickScore = score; pick = i; }
	}
	if (pick == -1) return -1;
	spot = md_posOrigin[pick];
	look = md_posAim[pick];
	look[2] -= 62.0;
	return pick;
}

// The callout of a point: the nearest recorded one (on its floor), else the navigation mesh's place.
void CalloutAt(const float pos[3], char[] name, int size)
{
	float best = 1.0e12;
	int pick = -1;
	for (int i = 0; i < md_calloutCount; i++)
	{
		float d = GetVectorDistance(pos, md_calloutPos[i], true);
		if (FloatAbs(pos[2] - md_calloutPos[i][2]) > 160.0) d *= 4.0;
		if (d < best) { best = d; pick = i; }
	}
	if (pick >= 0) { strcopy(name, size, md_calloutName[pick]); return; }
	int a = g_navOk ? AreaAt(pos) : -1;
	strcopy(name, size, a >= 0 ? g_placeName[g_areaPlace[a]] : "");
}

// What the player at `client` sees: eye, angles and the point the crosshair rests on.
bool AimOf(int client, float eye[3], float ang[3], float aim[3])
{
	GetClientEyePosition(client, eye);
	GetClientEyeAngles(client, ang);
	float fwd[3], end[3];
	GetAngleVectors(ang, fwd, NULL_VECTOR, NULL_VECTOR);
	ScaleVector(fwd, 8192.0);
	AddVectors(eye, fwd, end);
	TR_TraceRayFilter(eye, end, MASK_SHOT, RayType_EndPoint, TmTraceWorld, client);
	TR_GetEndPosition(aim);
	return TR_DidHit();
}

bool Recorder(int client)
{
	if (client <= 0 || !IsClientInGame(client)) { ReplyToCommand(client, "[EM2026] only a player in the game can record"); return false; }
	return true;
}

public Action Cmd_PosAdd(int client, int args)
{
	if (!Recorder(client)) return Plugin_Handled;
	if (args < 2) { ReplyToCommand(client, "[EM2026] em_pos_add <name> <ct|t|any> [EM position] [role]"); return Plugin_Handled; }
	char name[48], side[8];
	GetCmdArg(1, name, sizeof(name));
	GetCmdArg(2, side, sizeof(side));
	int i = PositionIndex(name);
	if (i < 0)
	{
		if (md_posCount >= MD_MAX_POS) { ReplyToCommand(client, "[EM2026] the map has %d positions already", MD_MAX_POS); return Plugin_Handled; }
		i = md_posCount++;
		md_posEm[i][0] = '\0';
		md_posRoles[i][0] = '\0';
		md_posFallback[i][0] = '\0';
	}
	strcopy(md_posName[i], sizeof(md_posName[]), name);
	md_posSide[i] = SideFromText(side);
	if (args >= 3) GetCmdArg(3, md_posEm[i], sizeof(md_posEm[]));
	if (args >= 4) GetCmdArg(4, md_posRoles[i], sizeof(md_posRoles[]));
	GetClientAbsOrigin(client, md_posOrigin[i]);
	strcopy(md_posStance[i], sizeof(md_posStance[]), (GetClientButtons(client) & IN_DUCK) || (GetEntityFlags(client) & FL_DUCKING) ? "crouch" : "stand");
	float eye[3], ang[3];
	AimOf(client, eye, ang, md_posAim[i]);
	md_posAngles[i][0] = ang[0];
	md_posAngles[i][1] = ang[1];
	CalloutAt(md_posOrigin[i], md_posCallout[i], sizeof(md_posCallout[]));
	MapData_Save();
	ReplyToCommand(client, "[EM2026] %s: %s (%s), callout %s, looks %.0f units away", name, md_posSide[i] == CS_TEAM_CT ? "CT" : md_posSide[i] == CS_TEAM_T ? "T" : "any side",
		md_posStance[i], md_posCallout[i], GetVectorDistance(eye, md_posAim[i]));
	ValidateOne(client, i);
	return Plugin_Handled;
}

public Action Cmd_PosAim(int client, int args)
{
	if (!Recorder(client) || args < 1) return Plugin_Handled;
	char name[48];
	GetCmdArg(1, name, sizeof(name));
	int i = PositionIndex(name);
	if (i < 0) { ReplyToCommand(client, "[EM2026] no position %s", name); return Plugin_Handled; }
	float eye[3], ang[3];
	AimOf(client, eye, ang, md_posAim[i]);
	md_posAngles[i][0] = ang[0];
	md_posAngles[i][1] = ang[1];
	MapData_Save();
	ReplyToCommand(client, "[EM2026] %s now looks at %.0f %.0f %.0f", name, md_posAim[i][0], md_posAim[i][1], md_posAim[i][2]);
	return Plugin_Handled;
}

public Action Cmd_PosSet(int client, int args)
{
	if (args < 3) { ReplyToCommand(client, "[EM2026] em_pos_set <name> <callout|em|roles|fallback|stance|side> <value>"); return Plugin_Handled; }
	char name[48], field[16], value[160];
	GetCmdArg(1, name, sizeof(name));
	GetCmdArg(2, field, sizeof(field));
	GetCmdArg(3, value, sizeof(value));
	int i = PositionIndex(name);
	if (i < 0) { ReplyToCommand(client, "[EM2026] no position %s", name); return Plugin_Handled; }
	if (StrEqual(field, "callout")) strcopy(md_posCallout[i], sizeof(md_posCallout[]), value);
	else if (StrEqual(field, "em")) strcopy(md_posEm[i], sizeof(md_posEm[]), value);
	else if (StrEqual(field, "roles")) strcopy(md_posRoles[i], sizeof(md_posRoles[]), value);
	else if (StrEqual(field, "fallback")) strcopy(md_posFallback[i], sizeof(md_posFallback[]), value);
	else if (StrEqual(field, "stance")) strcopy(md_posStance[i], sizeof(md_posStance[]), value);
	else if (StrEqual(field, "side")) md_posSide[i] = SideFromText(value);
	else { ReplyToCommand(client, "[EM2026] unknown field %s", field); return Plugin_Handled; }
	MapData_Save();
	ReplyToCommand(client, "[EM2026] %s: %s = %s", name, field, value);
	return Plugin_Handled;
}

public Action Cmd_PosDel(int client, int args)
{
	char name[48];
	GetCmdArg(1, name, sizeof(name));
	int i = PositionIndex(name);
	if (i < 0) { ReplyToCommand(client, "[EM2026] no position %s", name); return Plugin_Handled; }
	for (int j = i; j < md_posCount - 1; j++)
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
	MapData_Save();
	ReplyToCommand(client, "[EM2026] %s deleted", name);
	return Plugin_Handled;
}

public Action Cmd_PosList(int client, int args)
{
	ReplyToCommand(client, "[EM2026] %s: %d position(s)", md_map, md_posCount);
	for (int i = 0; i < md_posCount; i++)
		ReplyToCommand(client, "  %s [%s] %s, EM %s, roles %s, fallback %s", md_posName[i], md_posSide[i] == CS_TEAM_CT ? "CT" : md_posSide[i] == CS_TEAM_T ? "T" : "any",
			md_posCallout[i], md_posEm[i], md_posRoles[i], md_posFallback[i]);
	return Plugin_Handled;
}

public Action Cmd_PosGoto(int client, int args)
{
	if (!Recorder(client)) return Plugin_Handled;
	char name[48];
	GetCmdArg(1, name, sizeof(name));
	int i = PositionIndex(name);
	if (i < 0) { ReplyToCommand(client, "[EM2026] no position %s", name); return Plugin_Handled; }
	float ang[3];
	ang[0] = md_posAngles[i][0];
	ang[1] = md_posAngles[i][1];
	TeleportEntity(client, md_posOrigin[i], ang, NULL_VECTOR);
	return Plugin_Handled;
}

public Action Cmd_CalloutAdd(int client, int args)
{
	if (!Recorder(client) || args < 1) { ReplyToCommand(client, "[EM2026] em_callout_add <name>"); return Plugin_Handled; }
	char name[32];
	GetCmdArgString(name, sizeof(name));
	StripQuotes(name);
	TrimString(name);
	int i = -1;
	for (int j = 0; j < md_calloutCount; j++) if (StrEqual(md_calloutName[j], name, false)) i = j;
	if (i < 0)
	{
		if (md_calloutCount >= MD_MAX_CALLOUTS) { ReplyToCommand(client, "[EM2026] the map has %d callouts already", MD_MAX_CALLOUTS); return Plugin_Handled; }
		i = md_calloutCount++;
	}
	strcopy(md_calloutName[i], sizeof(md_calloutName[]), name);
	GetClientAbsOrigin(client, md_calloutPos[i]);
	MapData_Save();
	ReplyToCommand(client, "[EM2026] callout %s recorded", name);
	return Plugin_Handled;
}

public Action Cmd_CalloutDel(int client, int args)
{
	char name[32];
	GetCmdArgString(name, sizeof(name));
	StripQuotes(name);
	TrimString(name);
	for (int i = 0; i < md_calloutCount; i++)
	{
		if (!StrEqual(md_calloutName[i], name, false)) continue;
		for (int j = i; j < md_calloutCount - 1; j++) { strcopy(md_calloutName[j], sizeof(md_calloutName[]), md_calloutName[j + 1]); md_calloutPos[j] = md_calloutPos[j + 1]; }
		md_calloutCount--;
		MapData_Save();
		ReplyToCommand(client, "[EM2026] callout %s deleted", name);
		return Plugin_Handled;
	}
	ReplyToCommand(client, "[EM2026] no callout %s", name);
	return Plugin_Handled;
}

public Action Cmd_CalloutList(int client, int args)
{
	ReplyToCommand(client, "[EM2026] %s: %d callout(s)", md_map, md_calloutCount);
	for (int i = 0; i < md_calloutCount; i++)
		ReplyToCommand(client, "  %s at %.0f %.0f %.0f", md_calloutName[i], md_calloutPos[i][0], md_calloutPos[i][1], md_calloutPos[i][2]);
	return Plugin_Handled;
}

// One position's problems, or none: on the mesh, reachable from both spawns, a useful sight.
int ValidateOne(int client, int i, bool quiet = false)
{
	int problems = 0;
	char why[192];
	why[0] = '\0';
	if (!g_navOk || !g_mapReady) { if (!quiet) ReplyToCommand(client, "  %s: the map's navigation data is not loaded", md_posName[i]); return 1; }
	int a = AreaAt(md_posOrigin[i]);
	if (a < 0 || FloatAbs(g_areaPos[a][2] - md_posOrigin[i][2]) > 72.0) { StrCat(why, sizeof(why), " not on the navigation mesh;"); problems++; }
	else
	{
		int path[MAX_ROUTE];
		if (FindPath(g_ctSpawnArea, a, path, MAX_ROUTE, false) == 0) { StrCat(why, sizeof(why), " not reachable from the CT spawn;"); problems++; }
		if (FindPath(g_tSpawnArea, a, path, MAX_ROUTE, false) == 0) { StrCat(why, sizeof(why), " not reachable from the T spawn;"); problems++; }
	}
	float eye[3];
	eye = md_posOrigin[i];
	eye[2] += StrEqual(md_posStance[i], "crouch") ? 46.0 : 64.0;
	float sight = GetVectorDistance(eye, md_posAim[i]);
	if (sight < MD_USEFUL_SIGHT) { Format(why, sizeof(why), "%s looks at something %.0f units away (a wall?);", why, sight); problems++; }
	if (md_posSide[i] == 0) { StrCat(why, sizeof(why), " no side;"); problems++; }
	if (!quiet)
	{
		if (problems == 0) ReplyToCommand(client, "  %s: ok", md_posName[i]);
		else ReplyToCommand(client, "  %s:%s", md_posName[i], why);
	}
	return problems;
}

public Action Cmd_MapValidate(int client, int args)
{
	int bad = 0;
	ReplyToCommand(client, "[EM2026] %s: checking %d position(s)", md_map, md_posCount);
	for (int i = 0; i < md_posCount; i++) if (ValidateOne(client, i) > 0) bad++;
	// The EM2026 CT Positions of the map the recorded ones cover.
	ReplyToCommand(client, "[EM2026] %d ok, %d with problems", md_posCount - bad, bad);
	LogMessage("[EM2026] %s validation: %d position(s), %d with problems", md_map, md_posCount, bad);
	return Plugin_Handled;
}

public Action Cmd_MapShow(int client, int args)
{
	md_show = !md_show;
	ReplyToCommand(client, "[EM2026] positions %s", md_show ? "shown" : "hidden");
	return Plugin_Handled;
}

public Action Timer_MapShow(Handle timer)
{
	if (!md_show || g_beamSprite == -1) return Plugin_Continue;
	for (int i = 0; i < md_posCount; i++)
	{
		int color[4];
		if (md_posSide[i] == CS_TEAM_T) { color[0] = 255; color[1] = 140; color[2] = 0; }
		else if (md_posSide[i] == CS_TEAM_CT) { color[0] = 60; color[1] = 140; color[2] = 255; }
		else { color[0] = 200; color[1] = 200; color[2] = 200; }
		color[3] = 255;
		float at[3], eye[3];
		at = md_posOrigin[i];
		at[2] += 4.0;
		TE_SetupBeamRingPoint(at, 24.0, 25.0, g_beamSprite, g_haloSprite, 0, 0, 1.05, 2.0, 0.0, color, 0, 0);
		TE_SendToAll();
		eye = md_posOrigin[i];
		eye[2] += StrEqual(md_posStance[i], "crouch") ? 46.0 : 64.0;
		TE_SetupBeamPoints(eye, md_posAim[i], g_beamSprite, g_haloSprite, 0, 0, 1.05, 1.0, 1.0, 0, 0.0, color, 0);
		TE_SendToAll();
	}
	return Plugin_Continue;
}

// ---- lineups

int LineupIndex(const char[] name)
{
	for (int i = 0; i < md_luCount; i++) if (StrEqual(md_luName[i], name, false)) return i;
	return -1;
}

public Action Cmd_LineupRec(int client, int args)
{
	if (!Recorder(client)) return Plugin_Handled;
	if (args < 1) { ReplyToCommand(client, "[EM2026] em_lineup_rec <name> [purpose, e.g. A execute]"); return Plugin_Handled; }
	GetCmdArg(1, md_recName, sizeof(md_recName));
	md_recPurpose[0] = '\0';
	char word[32];
	for (int a = 2; a <= args; a++)
	{
		GetCmdArg(a, word, sizeof(word));
		if (md_recPurpose[0] != '\0') StrCat(md_recPurpose, sizeof(md_recPurpose), " ");
		StrCat(md_recPurpose, sizeof(md_recPurpose), word);
	}
	md_recClient = client;
	md_recThrown = false;
	ReplyToCommand(client, "[EM2026] throw the grenade for \"%s\": where you stand, your aim and a jump-throw are recorded, then where it lands", md_recName);
	return Plugin_Handled;
}

// From the director's OnEntityCreated: a grenade leaves a hand.
void MapData_Projectile(int entity, const char[] classname)
{
	if (md_recClient == 0 || md_recThrown) return;
	int kind = StrContains(classname, "smoke") != -1 ? NADE_SMOKE : StrContains(classname, "flash") != -1 ? NADE_FLASH : StrContains(classname, "hegrenade") != -1 ? NADE_HE : NADE_NONE;
	if (kind == NADE_NONE) return;
	DataPack pack = new DataPack();
	pack.WriteCell(EntIndexToEntRef(entity));
	pack.WriteCell(kind);
	RequestFrame(Frame_Projectile, pack);
}

public void Frame_Projectile(DataPack pack)
{
	pack.Reset();
	int entity = EntRefToEntIndex(pack.ReadCell()), kind = pack.ReadCell();
	delete pack;
	int c = md_recClient;
	if (entity == INVALID_ENT_REFERENCE || c == 0 || !IsClientInGame(c)) return;
	if (GetEntPropEnt(entity, Prop_Send, "m_hOwnerEntity") != c) return;
	GetClientAbsOrigin(c, md_recOrigin);
	float ang[3];
	GetClientEyeAngles(c, ang);
	md_recAngles[0] = ang[0];
	md_recAngles[1] = ang[1];
	md_recJump = !(GetEntityFlags(c) & FL_ONGROUND);
	md_recNade = kind;
	md_recSide = GetClientTeam(c);
	md_recThrown = true;
	PrintToChat(c, "[EM2026] thrown%s; waiting for it to land", md_recJump ? " (jump-throw)" : "");
}

public void MapData_Detonate(Event event, const char[] name, bool dontBroadcast)
{
	int c = GetClientOfUserId(event.GetInt("userid"));
	if (c == 0 || c != md_recClient || !md_recThrown) return;
	int i = LineupIndex(md_recName);
	if (i == -1)
	{
		if (md_luCount >= MD_MAX_LINEUPS) { PrintToChat(c, "[EM2026] no room for more lineups"); md_recClient = 0; return; }
		i = md_luCount++;
	}
	strcopy(md_luName[i], sizeof(md_luName[]), md_recName);
	strcopy(md_luPurpose[i], sizeof(md_luPurpose[]), md_recPurpose);
	md_luNade[i] = md_recNade;
	md_luSide[i] = md_recSide;
	md_luOrigin[i] = md_recOrigin;
	md_luAngles[i] = md_recAngles;
	md_luJump[i] = md_recJump;
	md_luLand[i][0] = event.GetFloat("x");
	md_luLand[i][1] = event.GetFloat("y");
	md_luLand[i][2] = event.GetFloat("z");
	md_recClient = 0;
	MapData_Save();
	char callout[32];
	CalloutAt(md_luLand[i], callout, sizeof(callout));
	PrintToChat(c, "[EM2026] lineup \"%s\" saved: lands at %s", md_luName[i], callout);
}

public Action Cmd_LineupDel(int client, int args)
{
	char name[48];
	GetCmdArg(1, name, sizeof(name));
	int i = LineupIndex(name);
	if (i == -1) { ReplyToCommand(client, "[EM2026] no lineup \"%s\"", name); return Plugin_Handled; }
	for (int j = i; j < md_luCount - 1; j++)
	{
		strcopy(md_luName[j], sizeof(md_luName[]), md_luName[j + 1]);
		strcopy(md_luPurpose[j], sizeof(md_luPurpose[]), md_luPurpose[j + 1]);
		md_luNade[j] = md_luNade[j + 1];
		md_luSide[j] = md_luSide[j + 1];
		md_luOrigin[j] = md_luOrigin[j + 1];
		md_luAngles[j] = md_luAngles[j + 1];
		md_luJump[j] = md_luJump[j + 1];
		md_luLand[j] = md_luLand[j + 1];
	}
	md_luCount--;
	MapData_Save();
	ReplyToCommand(client, "[EM2026] lineup \"%s\" deleted", name);
	return Plugin_Handled;
}

public Action Cmd_LineupList(int client, int args)
{
	char callout[32];
	for (int i = 0; i < md_luCount; i++)
	{
		CalloutAt(md_luLand[i], callout, sizeof(callout));
		ReplyToCommand(client, "%s: %s%s, %s side, \"%s\", lands at %s", md_luName[i], md_luNade[i] == NADE_FLASH ? "flash" : md_luNade[i] == NADE_HE ? "HE" : "smoke",
			md_luJump[i] ? " (jump-throw)" : "", md_luSide[i] == CS_TEAM_CT ? "CT" : md_luSide[i] == CS_TEAM_T ? "T" : "either", md_luPurpose[i], callout);
	}
	if (md_luCount == 0) ReplyToCommand(client, "[EM2026] no lineup recorded on %s", md_map);
	return Plugin_Handled;
}

public Action Cmd_LineupGoto(int client, int args)
{
	if (!Recorder(client)) return Plugin_Handled;
	char name[48];
	GetCmdArg(1, name, sizeof(name));
	int i = LineupIndex(name);
	if (i == -1) { ReplyToCommand(client, "[EM2026] no lineup \"%s\"", name); return Plugin_Handled; }
	float ang[3];
	ang[0] = md_luAngles[i][0];
	ang[1] = md_luAngles[i][1];
	TeleportEntity(client, md_luOrigin[i], ang, NULL_VECTOR);
	return Plugin_Handled;
}

// The lineup of grenade `kind` for side `side` landing nearest `target` (within `radius`), not in
// `used` (a bit per lineup), or -1.
int Lineup_Find(int kind, int side, const float target[3], float radius, int used = 0)
{
	int best = -1;
	float bestD = radius;
	for (int i = 0; i < md_luCount && i < 32; i++)
	{
		if (md_luNade[i] != kind || (md_luSide[i] != 0 && md_luSide[i] != side) || (used & (1 << i))) continue;
		float d = GetVectorDistance(md_luLand[i], target);
		if (d < bestD) { bestD = d; best = i; }
	}
	return best;
}

// The lineups for a site's execute: purpose starting with "A" or "B".
int Lineup_ForSite(int kind, int side, int site, int used)
{
	for (int i = 0; i < md_luCount && i < 32; i++)
	{
		if (md_luNade[i] != kind || (md_luSide[i] != 0 && md_luSide[i] != side) || (used & (1 << i))) continue;
		if (CharToUpper(md_luPurpose[i][0]) == (site == 0 ? 'A' : 'B') && (md_luPurpose[i][1] == ' ' || md_luPurpose[i][1] == '\0')) return i;
	}
	return -1;
}

void Lineup_Get(int i, float origin[3], float angles[3], bool &jump, float land[3])
{
	origin = md_luOrigin[i];
	angles[0] = md_luAngles[i][0];
	angles[1] = md_luAngles[i][1];
	angles[2] = 0.0;
	jump = md_luJump[i];
	land = md_luLand[i];
}

int Lineup_Nade(int i) { return md_luNade[i]; }
