using HarmonyLib;
using RealismOverhaul.Features;

namespace RealismOverhaul.StoryMode;

/// Every team of a Story Mode world fields five players (ADR 0007).
///
/// The world of a Story Mode career grows: about 270 real teams are founded from 2000 to 2003
/// alone, most of them with one or two of their real players, and the game's own market only
/// signs the free agents there are. The game invents a newcomer only for each player who retires
/// (RetirementRoll's births owed), and each Debut takes one of those places, so the players never
/// grew with the teams: by 2003 most teams had fewer than five, the game keeps such teams out of
/// every tournament (TournamentEngine.GetAvailableTeams needs a full squad), and events were left
/// with no one to play them.
///
/// Once a day, after the Debuts, every AI team short of five players (not the player's clubs, not
/// an academy, not a disbanded team, not in a tournament) completes its squad: first with a free
/// agent who fits (from its Subregion, at about its level), then with players the game itself
/// invents for it (PlayerGeneration.GeneratePlayer, the team's country, at the team's level).
[HarmonyPatch]
internal static class StoryRosters
{
    const int SquadSize = 5;
    /// A free agent fits a team whose level is at most this far from his.
    const float FitBelow = 4f, FitAbove = 2f;
    /// The level of a team nobody knows anything about: a small clan of the time.
    const float UnknownLevel = 8f;

    static DateTime _lastDay;

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    [HarmonyPriority(Priority.Low)] // after StoryDebuts founds today's teams
    static void Daily()
    {
        if (StoryStart.CareerStart == null) return;
        try
        {
            var d = GlobalValues.CurrentDate;
            var today = new DateTime(d.Year, d.Month, d.Day);
            if (today == _lastDay) return;
            _lastDay = today;
            Complete(today);
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryRosters] {e}"); }
    }

    static void Complete(DateTime today)
    {
        var short_ = new List<DataTeam>();
        var teams = DataTeams.List;
        var n = teams.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTeam>>().Count;
        for (var i = 0; i < n; i++)
        {
            var t = teams[i];
            if (t == null || t.IsDisbanded || t.IsAcademy || (t.FullSquad?.Count ?? 0) >= SquadSize) continue;
            if (DataTeam.IsOwnedByUser(t) || Busy(t)) continue;
            short_.Add(t);
        }
        if (short_.Count == 0) return;

        var free = FreeAgents();
        int signedFree = 0, made = 0, teamsDone = 0;
        var failed = new List<string>();
        foreach (var team in short_)
        {
            var level = LevelOf(team);
            var sub = Regions.SubregionOf(team);
            var missing = SquadSize - (team.FullSquad?.Count ?? 0);
            for (var k = 0; k < missing; k++)
            {
                var p = TakeFreeAgent(free, sub, team.Country, level);
                var invented = false;
                if (p == null)
                {
                    p = Invent(team, level);
                    invented = p != null;
                }
                if (p == null || !Sign(p, team))
                {
                    failed.Add(team.Name);
                    break;
                }
                if (invented) made++; else signedFree++;
            }
            if ((team.FullSquad?.Count ?? 0) >= SquadSize) teamsDone++;
        }
        Plugin.Log.LogInfo($"[StoryRosters] {today:yyyy-MM-dd}: {teamsDone} of {short_.Count} short-handed teams now have five players " +
                           $"({signedFree} free agents signed, {made} new players)" +
                           (failed.Count > 0 ? $"; could not complete {string.Join(", ", failed.Distinct().Take(10))}" : ""));
    }

    static bool Busy(DataTeam team)
    {
        try { return DataTournaments.IsTeamActiveInAnyTournament(team.Id); }
        catch { return true; }
    }

    static float Skill(DataPlayer p) => p.Attributes.GetValue(AttributeType.Skill);

    /// The level its new players come at: that of the players it has, or the level history gives
    /// the team, a little below it (the real players are its core).
    static float LevelOf(DataTeam team)
    {
        var skills = new List<float>();
        var squad = team.FullSquad;
        for (var i = 0; squad != null && i < squad.Count; i++)
            if (DataPlayers.Get(squad[i]) is { } p) skills.Add(Skill(p));
        float level;
        if (skills.Count > 0)
        {
            skills.Sort();
            level = skills[skills.Count / 2];
        }
        else if (StoryDebuts.HistoricalRating(team.Name) is { } rating) level = rating * StoryDebuts.Scale();
        else level = UnknownLevel;
        level = Math.Clamp(level - 1f, 3f, 18f);
        // A clan whose stars were bought does not find new ones: they are for the organizations.
        return StoryOrgs.IsClan(team) ? Math.Max(3f, Math.Min(level, StoryOrgs.Reserved - FitAbove - 0.5f)) : level;
    }

    sealed class Candidate(DataPlayer player, Subregion? sub)
    {
        public readonly DataPlayer Player = player;
        public readonly Subregion? Sub = sub;
        public readonly float Skill = StoryRosters.Skill(player);
        public bool Taken;
    }

    static List<Candidate> FreeAgents()
    {
        var list = new List<Candidate>();
        var players = DataPlayers.List;
        var n = players.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataPlayer>>().Count;
        for (var i = 0; i < n; i++)
        {
            var p = players[i];
            if (p == null || p.Retired || !string.IsNullOrEmpty(p.TeamId) || p.Age < 16) continue;
            list.Add(new Candidate(p, Regions.SubregionOfCountry(p.Country)));
        }
        return list;
    }

    /// A free agent of the team's Subregion near its level: of its country first, then the
    /// nearest level. Stars stay free for the teams that can afford them.
    static DataPlayer? TakeFreeAgent(List<Candidate> free, Subregion? sub, string? country, float level)
    {
        Candidate? best = null;
        var bestScore = float.MaxValue;
        foreach (var c in free)
        {
            if (c.Taken || c.Sub != sub || c.Skill > level + FitAbove || c.Skill < level - FitBelow) continue;
            var score = Math.Abs(c.Skill - level) + (c.Player.Country == country ? 0f : 3f);
            if (score < bestScore) { best = c; bestScore = score; }
        }
        if (best == null) return null;
        best.Taken = true;
        return best.Player;
    }

    /// A player the game invents for the team: its country, its level.
    static DataPlayer? Invent(DataTeam team, float level)
    {
        try
        {
            var country = string.IsNullOrEmpty(team.Country) || team.Country == "Europe" ? null : team.Country;
            var p = PlayerGeneration.GeneratePlayer(false, PlayerGeneration.Instance?._photoSO, new Il2CppSystem.Nullable<float>(level), country, false);
            if (p == null) return null;
            DataPlayers.Add(p);
            return p;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[StoryRosters] {team.Name}: could not make a player: {e.Message}");
            return null;
        }
    }

    static bool Sign(DataPlayer p, DataTeam team)
    {
        try
        {
            var offer = new ContractOffer(GlobalValues.CurrentDate, 24, p, team.Id, p.ComputeWage(team.Id, false), 0, TypeContract.FULLTIME, 0);
            ContractEngine.CreateNewContractPlayer(offer);
            return p.TeamId == team.Id;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[StoryRosters] {p.Nick} could not sign for {team.Name}: {e.Message}");
            return false;
        }
    }
}
