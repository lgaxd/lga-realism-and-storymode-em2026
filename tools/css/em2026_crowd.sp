// The LAN crowd in Counter-Strike: Source (included by em2026.sp; milestone M12).
//
// Only for a match the mod marks as a LAN ("crowd" in match.json: the event's size and the home
// team). The sounds are the mod's own crowd recordings (CC0, tools/crowd/fetch_crowd.py, credits in
// its CREDITS.txt), which the mod copies to sound/em2026/crowd/<kind>/: nothing plays without them.
// Only the human hears them, never positioned (the arena, not a spot on the map):
//   - a bed of arena ambience, one recording crossfading into the next, louder as the map gets
//     tense (a close score, the match point, overtime);
//   - an "ooh" for a planted bomb, a cheer for a third kill in a round and a roar for a fourth;
//   - a clutch (one left against two or more) brings a tension layer, and winning it a roar;
//   - the end of each round a cheer, louder for the home team, and applause after it.
// em2026_crowd 0 turns it off, em2026_crowd_volume sets its volume (0 to 1).

#define CR_KINDS 6
#define CR_MAX 32
#define CR_AMBIENCE 0
#define CR_CHEER 1
#define CR_ROAR 2
#define CR_APPLAUSE 3
#define CR_OOH 4
#define CR_TENSION 5

static const char cr_kind[CR_KINDS][] = { "ambience", "cheer", "roar", "applause", "ooh", "tension" };

ConVar g_cvCrowd, g_cvCrowdVolume;
bool cr_lan;
float cr_size;
int cr_home;                      // the home team (0 or 1), -1 for none
char cr_file[CR_KINDS][CR_MAX][96];
float cr_length[CR_KINDS][CR_MAX];
int cr_count[CR_KINDS], cr_last[CR_KINDS];
float cr_nextBed;
int cr_kills[MAXPLAYERS + 1];
int cr_clutcher;

void Crowd_Init()
{
	g_cvCrowd = CreateConVar("em2026_crowd", "1", "The LAN crowd's sounds in a match the mod marks as a LAN", _, true, 0.0, true, 1.0);
	g_cvCrowdVolume = CreateConVar("em2026_crowd_volume", "0.7", "The LAN crowd's volume", _, true, 0.0, true, 1.0);
	HookEvent("bomb_planted", Crowd_BombPlanted);
}

// From LoadMatch: the "crowd" section, if the match is a LAN.
void Crowd_Load(KeyValues kv)
{
	cr_lan = JPath(kv, "crowd");
	kv.Rewind();
	if (!cr_lan) return;
	cr_size = JGetFloat(kv, "crowd", "size", 0.7);
	cr_home = JGetInt(kv, "crowd", "home", -1);
}

void Crowd_MapStart()
{
	for (int k = 0; k < CR_KINDS; k++) { cr_count[k] = 0; cr_last[k] = -1; }
	if (!cr_lan) return;
	int total = 0;
	for (int k = 0; k < CR_KINDS; k++)
	{
		char dir[PLATFORM_MAX_PATH], name[64];
		FormatEx(dir, sizeof(dir), "sound/em2026/crowd/%s", cr_kind[k]);
		DirectoryListing list = OpenDirectory(dir, true);
		if (list == null) continue;
		FileType type;
		while (list.GetNext(name, sizeof(name), type) && cr_count[k] < CR_MAX)
		{
			if (type != FileType_File || StrContains(name, ".wav", false) == -1) continue;
			int i = cr_count[k]++;
			FormatEx(cr_file[k][i], sizeof(cr_file[][]), "em2026/crowd/%s/%s", cr_kind[k], name);
			PrecacheSound(cr_file[k][i], true);
			char path[PLATFORM_MAX_PATH];
			FormatEx(path, sizeof(path), "sound/%s", cr_file[k][i]);
			cr_length[k][i] = WavSeconds(path);
			total++;
		}
		delete list;
	}
	cr_nextBed = 0.0;
	if (total > 0) CreateTimer(1.0, Timer_Crowd, _, TIMER_REPEAT | TIMER_FLAG_NO_MAPCHANGE);
	LogMessage("[EM2026] LAN crowd: %d sound(s), size %.2f, home %d", total, cr_size, cr_home);
}

// A WAV's length from its header (16-bit PCM: the bytes per second at offset 28).
float WavSeconds(const char[] path)
{
	File f = OpenFile(path, "rb", true);
	if (f == null) return 10.0;
	int rate;
	f.Seek(28, SEEK_SET);
	f.ReadInt32(rate);
	delete f;
	int size = FileSize(path, true);
	return rate > 0 && size > 44 ? float(size - 44) / float(rate) : 10.0;
}

bool CrowdOn() { return cr_lan && g_cvCrowd.BoolValue && g_active; }

// How much the moment weighs: 1 normally, more at a close score, the match point, overtime.
float CrowdMoment()
{
	float m = 1.0;
	int diff = g_scoreA - g_scoreB;
	if (diff < 0) diff = -diff;
	if (diff <= 2 && g_rounds >= 8) m += 0.15;
	if (g_target > 0 && (g_scoreA == g_target - 1 || g_scoreB == g_target - 1)) m += 0.25;
	if (g_rounds >= 2 * (g_target - 1)) m += 0.2;
	return m;
}

// One sound of `kind` (never the last one of it), to every human, at `volume` before the cvar.
void CrowdPlay(int kind, float volume)
{
	int n = cr_count[kind];
	if (!CrowdOn() || n == 0) return;
	int i = GetRandomInt(0, n - 1);
	if (n > 1 && i == cr_last[kind]) i = (i + 1) % n;
	cr_last[kind] = i;
	float v = volume * cr_size * g_cvCrowdVolume.FloatValue;
	if (v > 1.0) v = 1.0;
	if (v <= 0.01) return;
	for (int c = 1; c <= MaxClients; c++)
		if (IsClientInGame(c) && !IsFakeClient(c))
			EmitSoundToClient(c, cr_file[kind][i], SOUND_FROM_PLAYER, SNDCHAN_AUTO, SNDLEVEL_NONE, SND_NOFLAGS, v, GetRandomInt(96, 104));
}

public Action Timer_Crowd(Handle timer)
{
	if (!CrowdOn()) return Plugin_Continue;
	float now = GetGameTime();
	if (now < cr_nextBed || cr_count[CR_AMBIENCE] == 0) return Plugin_Continue;
	CrowdPlay(CR_AMBIENCE, 0.30 * CrowdMoment());
	float length = cr_length[CR_AMBIENCE][cr_last[CR_AMBIENCE] < 0 ? 0 : cr_last[CR_AMBIENCE]];
	cr_nextBed = now + (length > 6.0 ? length - 3.0 : 6.0); // the next one comes in before this ends
	return Plugin_Continue;
}

void Crowd_RoundStart()
{
	for (int c = 0; c <= MaxClients; c++) cr_kills[c] = 0;
	cr_clutcher = 0;
}

public void Crowd_BombPlanted(Event event, const char[] name, bool dontBroadcast)
{
	CrowdPlay(CR_OOH, 0.7 * CrowdMoment());
}

// From OnPlayerDeath: multi-kills, and a clutch starting.
void Crowd_Death(int victim, int attacker)
{
	if (!CrowdOn()) return;
	if (attacker > 0 && attacker <= MaxClients && attacker != victim)
	{
		cr_kills[attacker]++;
		if (cr_kills[attacker] == 3) CrowdPlay(CR_CHEER, 0.8 * CrowdMoment());
		else if (cr_kills[attacker] >= 4) CrowdPlay(CR_ROAR, 0.9 * CrowdMoment());
	}
	if (cr_clutcher != 0) return;
	for (int side = CS_TEAM_T; side <= CS_TEAM_CT; side++)
	{
		int alive = 0, last = 0, enemies = 0;
		for (int c = 1; c <= MaxClients; c++)
		{
			if (!IsClientInGame(c) || !IsPlayerAlive(c)) continue;
			if (GetClientTeam(c) == side) { alive++; last = c; }
			else if (GetClientTeam(c) >= CS_TEAM_T) enemies++;
		}
		if (alive == 1 && enemies >= 2)
		{
			cr_clutcher = last;
			CrowdPlay(CR_TENSION, 0.6 * CrowdMoment());
			return;
		}
	}
}

// From OnRoundEnd: the round's winner (team 0 or 1).
void Crowd_RoundEnd(int winnerTeam)
{
	if (!CrowdOn()) return;
	float m = CrowdMoment();
	if (cr_clutcher != 0 && IsClientInGame(cr_clutcher) && TeamOf(cr_clutcher) == winnerTeam)
		CrowdPlay(CR_ROAR, 1.0 * m);
	else
		CrowdPlay(CR_CHEER, (cr_home == winnerTeam ? 0.85 : cr_home == -1 ? 0.65 : 0.45) * m);
	CreateTimer(1.5, Timer_Applause, _, TIMER_FLAG_NO_MAPCHANGE);
}

public Action Timer_Applause(Handle timer)
{
	CrowdPlay(CR_APPLAUSE, 0.5 * CrowdMoment());
	return Plugin_Stop;
}
