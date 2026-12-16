// Combat from the players' attributes (included by em2026.sp after the movement; milestone M8).
//
// Counter-Strike: Source's bot profile only takes Skill, Aggression, ReactionTime, AttackDelay and
// Teamwork (the mod and harness.py write them from the attributes). The rest is done here, on the
// command a fighting bot sends every tick; CCSBot still chooses what to shoot and when:
//   - the day's form: each round a bot plays a little above or below itself;
//   - the rating it fights with: its attribute for the weapon in its hands (rifle, AWP, pistol) with
//     its skill, plus the form, less fatigue (a second match on the day) and pressure (a clutch, the
//     match point or overtime weigh on a player with low stress resistance; the clutch attribute
//     helps in a clutch);
//   - where it aims: CCSBot goes for the head every time; a player puts the crosshair at head height
//     on some fights and on the chest on others, so each new enemy is a head or a chest aim (the
//     head the more often the better the rating; nearly never with a sniper rifle);
//   - the flick: the aim starts off the spot by some units at the enemy (more far away, more with a
//     low rating) and settles in a time that shrinks with the rating; on top of it a small shake of
//     the hand and a lag behind a moving enemy, so many first bullets miss or hit the body and most
//     kills take a few bullets, as in professional play;
//   - reaction: no shot for about 0.15 to 0.3 s after seeing an enemy (longer tired or under
//     pressure), whatever the profile's reaction time lets CCSBot do;
//   - spray: past the third bullet of a burst its aim drifts, the less the better its control.
// The view is set directly (CCSBot locks its own every frame, so a command's angles are ignored),
// only while CCSBot is looking at the same enemy, and never fed back into CCSBot's own aim, so the
// error cannot build up. em2026_combat 0 turns it off.
// Measured on de_dust2 (harness.py prints it): about half the kills headshots, most rifle kills
// taking two or more bullets, the first damage about half a second after seeing the enemy.

#define CB_MIN_REACTION 0.13

ConVar g_cvCombat;
float cb_form[MAXPLAYERS + 1], cb_seenAt[MAXPLAYERS + 1], cb_holdUntil[MAXPLAYERS + 1], cb_nextSense[MAXPLAYERS + 1];
float cb_errPitch[MAXPLAYERS + 1], cb_errYaw[MAXPLAYERS + 1], cb_tau[MAXPLAYERS + 1];
float cb_sprayPitch[MAXPLAYERS + 1], cb_sprayYaw[MAXPLAYERS + 1], cb_lastShot[MAXPLAYERS + 1];
int cb_target[MAXPLAYERS + 1], cb_burst[MAXPLAYERS + 1];
float cb_seenOf[MAXPLAYERS + 1][MAXPLAYERS + 1], cb_lastSeen[MAXPLAYERS + 1]; // when each enemy, and any, was last in its sights
float cb_err[MAXPLAYERS + 1][3], cb_jit[MAXPLAYERS + 1][3], cb_nextJit[MAXPLAYERS + 1], cb_zone[MAXPLAYERS + 1], cb_shake[MAXPLAYERS + 1], cb_lag[MAXPLAYERS + 1];
float cb_nadeCheck[MAXPLAYERS + 1], cb_unsafeSince[MAXPLAYERS + 1];
float cb_safeAng[MAXPLAYERS + 1][3], cb_safeUntil[MAXPLAYERS + 1], cb_pinSince[MAXPLAYERS + 1]; // a held grenade thrown away from the team
bool cb_nadeBlocked[MAXPLAYERS + 1];

void Combat_Init()
{
	g_cvCombat = CreateConVar("em2026_combat", "1", "Bots fight by their players' attributes (aim, reaction, spray, form, pressure)", _, true, 0.0, true, 1.0);
	HookEvent("weapon_fire", Combat_WeaponFire);
}

bool Combat_On() { return g_active && g_cvCombat.BoolValue && !g_tour; }

void Combat_RoundStart()
{
	for (int c = 1; c <= MaxClients; c++)
	{
		// The day's form: a sum of three draws, so most rounds are close to the player's level.
		cb_form[c] = (GetRandomFloat(-1.0, 1.0) + GetRandomFloat(-1.0, 1.0) + GetRandomFloat(-1.0, 1.0)) / 3.0 * 0.10;
		cb_target[c] = 0;
		cb_lastSeen[c] = 0.0;
		for (int e = 0; e <= MaxClients; e++) cb_seenOf[c][e] = 0.0;
		cb_burst[c] = 0;
		cb_seenAt[c] = 0.0;
		cb_holdUntil[c] = 0.0;
		cb_errPitch[c] = 0.0;
		cb_errYaw[c] = 0.0;
		cb_sprayPitch[c] = 0.0;
		cb_sprayYaw[c] = 0.0;
	}
}

// How much the moment weighs on the bot (0 none).
float Pressure(int c)
{
	int side = GetClientTeam(c), mates = 0, enemies = 0;
	for (int o = 1; o <= MaxClients; o++)
	{
		if (o == c || !IsClientInGame(o) || !IsPlayerAlive(o)) continue;
		int s = GetClientTeam(o);
		if (s == side) mates++;
		else if (s == CS_TEAM_T || s == CS_TEAM_CT) enemies++;
	}
	float stress = AttrOf(c, ATTR_STRESS), p = 0.0;
	if (mates == 0 && enemies >= 1) p += (1.0 - AttrOf(c, ATTR_CLUTCH)) * 0.20 + (1.0 - stress) * 0.10 - 0.05 * AttrOf(c, ATTR_CLUTCH);
	int team = TeamOf(c);
	bool matchPoint = team >= 0 && g_target > 0 && (g_scoreA == g_target - 1 || g_scoreB == g_target - 1);
	if (matchPoint || g_rounds >= 2 * (g_target - 1)) p += (1.0 - stress) * 0.10;
	return p;
}

// The rating the bot fights with now, 0 to 1.
float Rating(int c)
{
	char weapon[32];
	GetClientWeapon(c, weapon, sizeof(weapon));
	float gun;
	if (StrEqual(weapon, "weapon_awp") || StrEqual(weapon, "weapon_scout") || StrEqual(weapon, "weapon_sg550") || StrEqual(weapon, "weapon_g3sg1"))
		gun = AttrOf(c, ATTR_AWP);
	else if (StrEqual(weapon, "weapon_glock") || StrEqual(weapon, "weapon_usp") || StrEqual(weapon, "weapon_p228") || StrEqual(weapon, "weapon_deagle")
		|| StrEqual(weapon, "weapon_elite") || StrEqual(weapon, "weapon_fiveseven"))
		gun = AttrOf(c, ATTR_PISTOL);
	else gun = AttrOf(c, ATTR_RIFLE);
	float r = 0.7 * gun + 0.3 * AttrOf(c, ATTR_SKILL) + cb_form[c] - 0.15 * AttrOf(c, ATTR_FATIGUE) - Pressure(c);
	return r < 0.0 ? 0.0 : r > 1.0 ? 1.0 : r;
}

// The nearest enemy the bot can see in front of it, or 0.
int VisibleEnemy(int c)
{
	float eye[3], ang[3], fwd[3];
	GetClientEyePosition(c, eye);
	GetClientEyeAngles(c, ang);
	GetAngleVectors(ang, fwd, NULL_VECTOR, NULL_VECTOR);
	int team = GetClientTeam(c), best = 0;
	float bestD = 1.0e9;
	for (int e = 1; e <= MaxClients; e++)
	{
		if (!IsClientInGame(e) || !IsPlayerAlive(e) || GetClientTeam(e) == team || GetClientTeam(e) < CS_TEAM_T) continue;
		float other[3], dir[3];
		GetClientEyePosition(e, other);
		float d = GetVectorDistance(eye, other);
		if (d > 4000.0 || d >= bestD) continue;
		SubtractVectors(other, eye, dir);
		NormalizeVector(dir, dir);
		if (GetVectorDotProduct(dir, fwd) < 0.5) continue;
		TR_TraceRayFilter(eye, other, MASK_VISIBLE, RayType_EndPoint, TraceWorldOnly);
		if (TR_DidHit()) continue;
		best = e;
		bestD = d;
	}
	return best;
}

// From OnPlayerRunCmd: true when the command was changed.
bool Combat_RunCmd(int c, int &buttons, float angles[3])
{
	if (!Combat_On() || !IsFakeClient(c) || !IsPlayerAlive(c) || TeamOf(c) < 0) return false;
	float now = GetGameTime();
	char weapon[32];
	GetClientWeapon(c, weapon, sizeof(weapon));
	// Planting: the button stays down whatever it sees (a release starts the plant again).
	if (StrEqual(weapon, "weapon_c4")) return false;
	if (StrContains(weapon, "grenade") != -1 || StrEqual(weapon, "weapon_flashbang"))
		return g_nade[c] == NADE_NONE && TeamSafeGrenade(c, weapon, buttons, angles, now);
	if (now >= cb_nextSense[c])
	{
		cb_nextSense[c] = now + 0.1;
		int target = VisibleEnemy(c);
		// An enemy back in sight within a moment (a head behind a box, a crouch, a strafe, or the bot
		// looking from one enemy to another and back) is the same fight: the reaction and the aim go
		// on. A new one in the middle of a fight only takes a flick, not a whole reaction.
		if (target != 0 && target != cb_target[c] && now - cb_seenOf[c][target] > 1.0)
			NewEnemy(c, target, weapon, now, cb_lastSeen[c] > 0.0 && now - cb_lastSeen[c] < 1.0);
		if (target != 0) { cb_seenOf[c][target] = now; cb_lastSeen[c] = now; }
		cb_target[c] = target;
	}
	if (cb_target[c] == 0 && now - cb_lastShot[c] > 0.4) return false;
	bool changed = false;
	if ((buttons & IN_ATTACK) && now < cb_holdUntil[c])
	{
		buttons &= ~IN_ATTACK;
		changed = true;
	}
	int e = cb_target[c];
	if (e == 0 || !IsClientInGame(e) || !IsPlayerAlive(e)) return changed;
	// The spot it means to hit, as far as its hand gets it there.
	float eye[3], spot[3], vel[3];
	GetClientEyePosition(c, eye);
	GetClientEyePosition(e, spot);
	spot[2] += cb_zone[c];
	if (now >= cb_nextJit[c])
	{
		cb_nextJit[c] = now + 0.12;
		for (int k = 0; k < 3; k++) cb_jit[c][k] = Gauss() * cb_shake[c] * (k == 2 ? 0.7 : 1.0);
	}
	GetEntPropVector(e, Prop_Data, "m_vecAbsVelocity", vel);
	float settle = Exponential(-(now - cb_seenAt[c]) / cb_tau[c]);
	for (int k = 0; k < 3; k++) spot[k] += cb_err[c][k] * settle + cb_jit[c][k] - vel[k] * cb_lag[c];
	float dir[3];
	SubtractVectors(spot, eye, dir);
	float flat = SquareRoot(dir[0] * dir[0] + dir[1] * dir[1]);
	float pitch = -ArcTangent2(dir[2], flat) * 57.29578, yaw = ArcTangent2(dir[1], dir[0]) * 57.29578;
	// Only when CCSBot is on this enemy too (it may be turning to another), but for a defuser: the
	// game's bot can leave one be, and nobody lets a defuse go on in front of him.
	bool defuser = g_bombPlanted && HasEntProp(e, Prop_Send, "m_bIsDefusing") && GetEntProp(e, Prop_Send, "m_bIsDefusing") != 0;
	float dy = yaw - angles[1];
	while (dy > 180.0) dy -= 360.0;
	while (dy < -180.0) dy += 360.0;
	if (!defuser && (FloatAbs(dy) > 25.0 || FloatAbs(pitch - angles[0]) > 25.0)) return changed;
	angles[0] = pitch + cb_sprayPitch[c];
	angles[1] = yaw + cb_sprayYaw[c];
	angles[2] = 0.0;
	// The game's bot locks its own view every frame (the command's angles are then ignored): the
	// view is set directly, before the command fires the weapon.
	TeleportEntity(c, NULL_VECTOR, angles, NULL_VECTOR);
	// On a defuser, once its reaction is over, it fires itself (a tap every other tick: pistols too).
	if (defuser && now >= cb_holdUntil[c] && !(buttons & IN_ATTACK) && GetGameTickCount() % 2 == 0) buttons |= IN_ATTACK;
	return true;
}

// A new enemy in sight: where the bot will aim on it, how far off the flick starts, how fast it
// settles, and when it may fire.
void NewEnemy(int c, int e, const char[] weapon, float now, bool inFight)
{
	float r = Rating(c);
	bool sniper = StrContains(weapon, "awp") != -1 || StrContains(weapon, "scout") != -1 || StrContains(weapon, "g3sg1") != -1 || StrContains(weapon, "sg550") != -1;
	float pHead = sniper ? 0.10 : 0.20 + 0.30 * r;
	cb_zone[c] = GetRandomFloat(0.0, 1.0) < pHead ? 0.0 : -17.0;
	float a[3], b[3];
	GetClientEyePosition(c, a);
	GetClientEyePosition(e, b);
	float dist = GetVectorDistance(a, b);
	float radius = 6.0 + 34.0 * (1.0 - r) + dist * (0.006 + 0.010 * (1.0 - r));
	float ang = GetRandomFloat(0.0, 6.2832);
	cb_err[c][0] = Cosine(ang) * radius;
	cb_err[c][1] = Sine(ang) * radius;
	cb_err[c][2] = GetRandomFloat(-0.6, 0.6) * radius;
	cb_tau[c] = 0.09 + 0.22 * (1.0 - r);
	cb_shake[c] = 1.5 + 4.5 * (1.0 - r) + dist * 0.002;
	cb_lag[c] = 0.03 + 0.08 * (1.0 - r);
	cb_nextJit[c] = 0.0;
	cb_seenAt[c] = now;
	if (inFight) { cb_holdUntil[c] = now + 0.06 + 0.08 * (1.0 - r); return; }
	float react = 0.13 + 0.12 * (1.0 - r) + GetRandomFloat(-0.02, 0.05) + 0.15 * AttrOf(c, ATTR_FATIGUE) + 0.6 * Pressure(c);
	cb_holdUntil[c] = now + (react > CB_MIN_REACTION ? react : CB_MIN_REACTION);
}

// About a normal draw (mean 0, spread 1).
float Gauss()
{
	return (GetRandomFloat(-1.0, 1.0) + GetRandomFloat(-1.0, 1.0) + GetRandomFloat(-1.0, 1.0)) * 1.0;
}

public void Combat_WeaponFire(Event event, const char[] name, bool dontBroadcast)
{
	if (!Combat_On()) return;
	int c = GetClientOfUserId(event.GetInt("userid"));
	if (c <= 0 || !IsClientInGame(c) || !IsFakeClient(c) || TeamOf(c) < 0) return;
	float now = GetGameTime();
	if (now - cb_lastShot[c] > 0.35) { cb_burst[c] = 0; cb_sprayPitch[c] = 0.0; cb_sprayYaw[c] = 0.0; }
	cb_lastShot[c] = now;
	if (++cb_burst[c] <= 3) return;
	// Spray: a drift per bullet, up and to a side, the less the better the control.
	float loose = 1.0 - Rating(c);
	cb_sprayPitch[c] -= GetRandomFloat(0.0, 0.35) * loose;
	cb_sprayYaw[c] += GetRandomFloat(-0.30, 0.30) * loose;
	if (cb_sprayPitch[c] < -4.0) cb_sprayPitch[c] = -4.0;
	if (cb_sprayYaw[c] > 3.0) cb_sprayYaw[c] = 3.0; else if (cb_sprayYaw[c] < -3.0) cb_sprayYaw[c] = -3.0;
}

// The game's own bots throw HEs and flashes in fights without looking where their team is: a throw
// whose burst would land near a teammate is held back (checked every 0.3 s). A grenade leaves the
// hand when the attack button is let go with the pin out, so before the pin the attack is held
// back, and with the pin out it is kept pressed (no throw); unsafe for 1.5 s, the bot puts it away.
bool TeamSafeGrenade(int c, const char[] weapon, int &buttons, float angles[3], float now)
{
	if (StrEqual(weapon, "weapon_smokegrenade")) return false;
	// Being thrown away from the team: the release, along the safe angles.
	if (now < cb_safeUntil[c])
	{
		angles = cb_safeAng[c];
		TeleportEntity(c, NULL_VECTOR, angles, NULL_VECTOR);
		buttons &= ~IN_ATTACK;
		return true;
	}
	int gren = GetEntPropEnt(c, Prop_Send, "m_hActiveWeapon");
	bool pin = gren > MaxClients && HasEntProp(gren, Prop_Send, "m_bPinPulled") && GetEntProp(gren, Prop_Send, "m_bPinPulled") != 0;
	if (!(buttons & IN_ATTACK) && !pin) { cb_unsafeSince[c] = 0.0; cb_pinSince[c] = 0.0; return false; }
	if (!pin) cb_pinSince[c] = 0.0;
	else if (cb_pinSince[c] == 0.0) cb_pinSince[c] = now;
	if (now >= cb_nadeCheck[c])
	{
		cb_nadeCheck[c] = now + 0.3;
		float ang[3], burst[3];
		GetClientEyeAngles(c, ang);
		int kind = StrEqual(weapon, "weapon_flashbang") ? NADE_FLASH : NADE_HE;
		SimulateThrow(c, ang[0], ang[1], kind, burst);
		cb_nadeBlocked[c] = false;
		float radius = kind == NADE_HE ? 350.0 : 500.0;
		for (int o = 1; o <= MaxClients && !cb_nadeBlocked[c]; o++)
		{
			if (o == c || !IsClientInGame(o) || !IsPlayerAlive(o) || GetClientTeam(o) != GetClientTeam(c)) continue;
			float p[3];
			GetClientEyePosition(o, p);
			if (GetVectorDistance(p, burst) < radius) cb_nadeBlocked[c] = true;
		}
	}
	if (!cb_nadeBlocked[c])
	{
		cb_unsafeSince[c] = 0.0;
		// The game's bot holds a grenade with its pin out in a fight: let go after 1.2 s.
		if (pin && now - cb_pinSince[c] > 1.2)
		{
			buttons &= ~IN_ATTACK;
			cb_pinSince[c] = 0.0;
			return true;
		}
		return false;
	}
	if (!pin)
	{
		buttons &= ~IN_ATTACK;
		return true;
	}
	// The pin is out and its team is where it would go off: held a moment (the team may move),
	// then thrown where it hurts none of them, or put away; never held on.
	buttons |= IN_ATTACK;
	if (cb_unsafeSince[c] == 0.0) cb_unsafeSince[c] = now;
	else if (now - cb_unsafeSince[c] > 0.4)
	{
		cb_unsafeSince[c] = 0.0;
		int kind = StrEqual(weapon, "weapon_flashbang") ? NADE_FLASH : NADE_HE;
		if (SafeThrow(c, kind, cb_safeAng[c]))
		{
			cb_safeUntil[c] = now + 0.4;
			Debug("%N throws its grenade away from its team", c);
		}
		else
		{
			FakeClientCommandEx(c, "lastinv");
			Debug("%N puts its grenade away: its team is where it would go off", c);
		}
	}
	return true;
}

// Angles near the bot's view whose throw goes off away from all its teammates (and from itself).
bool SafeThrow(int c, int kind, float out[3])
{
	static const float yaws[] = { 0.0, 30.0, -30.0, 60.0, -60.0, 90.0, -90.0, 135.0, -135.0, 180.0 };
	static const float pitches[] = { -15.0, 5.0, -35.0 };
	float ang[3], me[3], burst[3];
	GetClientEyeAngles(c, ang);
	GetClientEyePosition(c, me);
	float radius = kind == NADE_HE ? 350.0 : 500.0;
	for (int i = 0; i < sizeof(yaws); i++)
		for (int j = 0; j < sizeof(pitches); j++)
		{
			float yaw = ang[1] + yaws[i];
			SimulateThrow(c, pitches[j], yaw, kind, burst);
			if (GetVectorDistance(burst, me) < radius) continue;
			bool safe = true;
			for (int o = 1; o <= MaxClients && safe; o++)
			{
				if (o == c || !IsClientInGame(o) || !IsPlayerAlive(o) || GetClientTeam(o) != GetClientTeam(c)) continue;
				float p[3];
				GetClientEyePosition(o, p);
				if (GetVectorDistance(p, burst) < radius) safe = false;
			}
			if (!safe) continue;
			out[0] = pitches[j];
			out[1] = yaw;
			out[2] = 0.0;
			return true;
		}
	return false;
}
