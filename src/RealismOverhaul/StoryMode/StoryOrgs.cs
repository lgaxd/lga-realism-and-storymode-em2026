using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Features;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.StoryMode;

/// The big organizations buy the good players (ADR 0010).
///
/// The game's market follows results only: whoever wins has the ranking, the money and the
/// players' interest, so a clan that got strong early stays on top for years, and fnatic, founded
/// on its real day with a weak five, never gets anywhere. Here every real team has an Org Stature
/// (story/orgs.json, tools/storydata/orgs.py: how big an organization it was that year in real
/// life), and:
///   * a clan (Stature under 35) cannot sign the players the organizations have room for (the
///     game's own negotiation, AiMarketRules.SilentAINegotiation, says no);
///   * once a week each organization the AI runs looks for something better than it has: a Lineup
///     Pickup (the whole five of a smaller team, with its ranking, as the game's own roster
///     buyout does it) or one player for its weakest place;
///   * how well it chooses is its Scouting Eye, drawn every four years: a quarter of the
///     organizations know few players and misjudge them, spend all the same, and stay behind.
/// A Stature is only means: nobody is given the players he had in real life (ADR 0002). The
/// player's own clubs are never touched, neither as buyer nor as seller.
[HarmonyPatch]
internal static class StoryOrgs
{
    /// From this Stature on a team is an organization; under it, a clan.
    internal const int Organization = 35;
    /// The Stature of a team history does not know.
    const int Clan = 3;
    /// An organization takes players from teams at least this much smaller.
    const int StepUp = 15;
    /// From this year on rosters cross borders inside a Region (before, inside a Subregion).
    const int InternationalYear = 2015;
    /// A newcomer is left alone this long.
    const int SettledDays = 120;
    const int PickupPauseDays = 365;

    sealed record OrgRow(string team, List<string> names, Dictionary<string, int> stature);

    sealed record OrgFile(List<OrgRow> teams);

    static Dictionary<string, OrgRow>? _byName;
    static readonly Dictionary<string, DateTime> LastPickup = new();
    static DateTime _lastDay;
    static float _reserved = float.MaxValue;
    static int _reservedDay = -1;
    static readonly System.Random Rng = new();

    static string Norm(string name) => new(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    static Dictionary<string, OrgRow> ByName
    {
        get
        {
            if (_byName != null) return _byName;
            _byName = new();
            var path = Path.Combine(BepInEx.Paths.PluginPath, "RealismOverhaul", "story", "orgs.json");
            try
            {
                var file = File.Exists(path) ? JsonSerializer.Deserialize<OrgFile>(File.ReadAllText(path)) : null;
                foreach (var row in file?.teams ?? new())
                    foreach (var n in row.names) _byName.TryAdd(n, row);
                Plugin.Log.LogInfo($"[StoryOrgs] {file?.teams.Count ?? 0} real organizations and clans with a Stature");
            }
            catch (Exception e) { Plugin.Log.LogError($"[StoryOrgs] could not read {path}: {e.Message}"); }
            return _byName;
        }
    }

    static bool On => StoryStart.CareerStart != null && Plugin.Flags.OrgMarket.Value && ByName.Count > 0;

    /// How big an organization the team is this year (0-100). After history ends, its last year.
    static int Stature(DataTeam team)
    {
        if (!ByName.TryGetValue(Norm(team.Name ?? ""), out var row) && !ByName.TryGetValue(Norm(team.Nick ?? ""), out row)) return Clan;
        var year = Math.Clamp(GlobalValues.CurrentDate.Year, 2000, 2026);
        return row.stature.TryGetValue(year.ToString(), out var s) ? Math.Max(s, Clan) : Clan;
    }

    internal static bool IsClan(DataTeam team) => On && Stature(team) < Organization;

    // ---------------------------------------------------------------- the players organizations have room for

    /// The level of the last player the organizations have room for (five each): a clan's market
    /// ends under it. Measured once a week.
    internal static float Reserved
    {
        get
        {
            var day = Day(Today());
            if (_reservedDay >= 0 && day >= _reservedDay && day < _reservedDay + 7) return _reserved;
            _reservedDay = day;
            var orgs = Teams().Count(t => !t.IsAcademy && Stature(t) >= Organization);
            var skills = new List<float>();
            foreach (var p in Players()) if (!p.Retired) skills.Add(Skill(p));
            skills.Sort((a, b) => b.CompareTo(a));
            var places = orgs * 5;
            _reserved = places > 0 && places < skills.Count ? skills[places] : float.MaxValue;
            return _reserved;
        }
    }

    [HarmonyPatch(typeof(AiMarketRules), nameof(AiMarketRules.SilentAINegotiation)), HarmonyPostfix]
    static void ClansCannotAffordHim(DataPlayer player, DataTeam buyingTeam, ref bool __result)
    {
        if (!__result || player == null || buyingTeam == null) return;
        try
        {
            if (!On || DataTeam.IsOwnedByUser(buyingTeam) || Stature(buyingTeam) >= Organization) return;
            if (Skill(player) >= Reserved) __result = false;
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryOrgs] negotiation: {e}"); }
    }

    // ---------------------------------------------------------------- the organizations' week

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    [HarmonyPriority(Priority.LowerThanNormal)] // after StoryDebuts' teams, before StoryRosters completes the fives
    static void Daily()
    {
        if (!On) return;
        try
        {
            var today = Today();
            if (today == _lastDay) return;
            _lastDay = today;
            if (ContractEngine.AITransfersDisabled || AiMarketRules.AiMarketFrozen()) return;
            Market(today);
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryOrgs] {e}"); }
    }

    /// A team as the market sees it today.
    sealed class Club(DataTeam team, int stature)
    {
        public readonly DataTeam Team = team;
        public readonly int Stature = stature;
        public readonly Subregion? Sub = Regions.SubregionOf(team);
        public readonly bool Users = DataTeam.IsOwnedByUser(team);
        public readonly List<DataPlayer> Five = FiveOf(team);
        public float Level => Five.Count == 0 ? 0f : Five.Average(Skill);
        bool? _busy;
        public bool Busy => _busy ??= IsBusy(Team);
    }

    static void Market(DateTime today)
    {
        var buyers = new List<(DataTeam Team, int Stature)>();
        foreach (var t in Teams())
        {
            if (t.IsAcademy || t.IsFemale || DataTeam.IsOwnedByUser(t)) continue;
            if ((Hash(t.Id) & 0x7fffffff) % 7 != Day(today) % 7) continue; // its day of the week
            var s = Stature(t);
            if (s >= Organization) buyers.Add((t, s));
        }
        if (buyers.Count == 0) return;
        var clubs = Teams().Where(t => !t.IsAcademy && !t.IsFemale).Select(t => new Club(t, Stature(t))).ToDictionary(c => c.Team.Id);
        // The biggest choose first.
        foreach (var (team, stature) in buyers.OrderByDescending(b => b.Stature))
        {
            var club = clubs[team.Id];
            if (club.Busy) continue;
            var chance = stature / 100.0;
            var rested = !LastPickup.TryGetValue(team.Id, out var last) || (today - last).TotalDays >= PickupPauseDays;
            Club? seller = null;
            try
            {
                if (rested && Rng.NextDouble() < 0.08 * chance) seller = Pickup(club, clubs.Values, today);
                if (seller == null && Rng.NextDouble() < 0.30 * chance) seller = SignOne(club, clubs, today);
            }
            catch (Exception e) { Plugin.Log.LogError($"[StoryOrgs] {team.Name}: {e}"); }
            // Their fives changed: read them again for the next buyer.
            clubs[team.Id] = new Club(team, stature);
            if (seller != null) clubs[seller.Team.Id] = new Club(seller.Team, seller.Stature);
        }
    }

    /// A Scouting Eye: how far off it is about a player (levels), and the share of the market's
    /// players and lineups it knows of.
    sealed record Eye(string Name, double Error, double Players, double Lineups);

    static readonly Eye Bad = new("bad", 4.5, 0.004, 0.2), Fair = new("fair", 2.0, 0.05, 1), Good = new("good", 0.7, 1, 1);

    /// Drawn for the team and the four years: the same in a career however often it is opened.
    static Eye EyeOf(DataTeam team)
    {
        var u = (Hash($"{team.Id}|{GlobalValues.CurrentDate.Year / 4}|{StoryStart.CareerStart}|eye") & 0xffff) / 65536.0;
        return u < 0.25 ? Bad : u < 0.6 ? Fair : Good;
    }

    static double Gauss() => Math.Clamp(Math.Sqrt(-2 * Math.Log(1 - Rng.NextDouble())) * Math.Cos(2 * Math.PI * Rng.NextDouble()), -2, 2);

    static bool Reaches(Subregion? buyer, Subregion? seller) =>
        buyer is { } b && seller is { } s
        && (b == s || GlobalValues.CurrentDate.Year >= InternationalYear && Regions.RegionOf(b) == Regions.RegionOf(s));

    static bool Settled(DataPlayer p, DateTime today)
    {
        if (string.IsNullOrEmpty(p.TeamId)) return true;
        var joined = new DateTime(p.JoinDate.Ticks);
        return (today - joined).TotalDays >= SettledDays && new DateTime(p.TransferLockUntil.Ticks) <= today;
    }

    static bool MayLeave(DataPlayer p, DateTime today) =>
        !p.Retired && !p.WillRetire && !Discipline.Blocks(p.Id) && Settled(p, today)
        && MarketBook.MayAcquire(p) == MarketVerdict.Allowed
        && !AiMarketRules.HasActiveNegotiationsForUser(p.Id);

    // ---------------------------------------------------------------- one player

    /// The organization's weakest starter gives way to the best player it believes it can get:
    /// from a smaller team of its Subregion, or a free agent.
    static Club? SignOne(Club buyer, Dictionary<string, Club> clubs, DateTime today)
    {
        if (buyer.Five.Count < 5) return null; // StoryRosters' business first
        var eye = EyeOf(buyer.Team);
        // A bad eye is as wrong about its own players: the one it lets go may be its best.
        var weakest = buyer.Five.OrderBy(p => Skill(p) + eye.Error * 0.7 * Gauss()).First();
        var bar = Skill(weakest) + 1.5f;
        var awper = weakest.MainRole == PlayerMainRole.AWPer;
        DataPlayer? best = null;
        Club? from = null;
        var bestScore = 0.0;
        foreach (var p in Players())
        {
            var skill = Skill(p);
            if (skill < bar - 2 * eye.Error || Rng.NextDouble() > eye.Players || p.Retired || !p.IsMale || p.Age < 16) continue; // far from it, however wrong the eye
            Club? seller = null;
            if (!string.IsNullOrEmpty(p.TeamId))
            {
                if (!clubs.TryGetValue(p.TeamId, out seller) || seller.Users || seller == buyer) continue;
                if (seller.Stature > buyer.Stature - StepUp) continue;
            }
            if (!Reaches(buyer.Sub, Regions.SubregionOfCountry(p.Country))) continue;
            var seen = skill + eye.Error * Gauss();
            if (seen < bar) continue;
            var score = seen + (p.Country == buyer.Team.Country ? 2 : 0) + (seller == null ? 0.5 : 0)
                        - ((p.MainRole == PlayerMainRole.AWPer) == awper ? 0 : 3) - Math.Max(0, p.Age - 28) * 0.4;
            if (best != null && score <= bestScore) continue;
            if (seller is { Busy: true } || !MayLeave(p, today)) continue;
            (best, from, bestScore) = (p, seller, score);
        }
        if (best == null) return null;
        // He may say no: he likes it where he is, or the step up is small.
        var loyalty = best.Attributes.GetValue(AttributeType.Loyalty);
        var yes = from == null ? 0.9 : 0.6 + (buyer.Stature - from.Stature) / 200.0 - (loyalty - 10) * 0.02;
        if (Rng.NextDouble() > yes) return null;

        var (nick, level, old) = (best.Nick, Skill(best), Skill(weakest));
        if (Transfer(best, from?.Team, buyer.Team) is not { } offer) return null;
        AiAcquisitionPasses.BenchWeakestSameRoleAndList(buyer.Team, best, false);
        var squad = buyer.Team.FullSquad;
        // The one who lost his place goes, if the bench is full; a bad eye does not want him at all.
        if ((squad.Count > 6 || eye == Bad && squad.Count > 5) && weakest.TeamId == buyer.Team.Id) Release(weakest);
        buyer.Team.EnsureMainSquadFilled(false);
        ContractEngine.Instance?._dailyTransferNewsBuffer?.Add(offer);
        Plugin.Log.LogInfo($"[StoryOrgs] {today:yyyy-MM-dd}: {buyer.Team.Name} (Stature {buyer.Stature}, {eye.Name} eye) signs {nick} ({level:0.#}) " +
                           $"from {(from == null ? "free agency" : $"{from.Team.Name} ({from.Stature})")}; its weakest was {weakest.Nick} ({old:0.#})");
        return from;
    }

    // ---------------------------------------------------------------- a whole lineup

    /// The five of a smaller team, all at once, with their ranking: as RosterBuyout.Execute does
    /// for the player (contracts at once, results moved, both teams' ratings set to their place).
    static Club? Pickup(Club buyer, IEnumerable<Club> clubs, DateTime today)
    {
        var eye = EyeOf(buyer.Team);
        Club? best = null;
        var bestLevel = buyer.Level + 2.5;
        foreach (var c in clubs)
        {
            if (c.Users || c.Five.Count < 5 || c.Stature > buyer.Stature - StepUp || !Reaches(buyer.Sub, c.Sub)) continue;
            if (c.Level < buyer.Level + 1 || Rng.NextDouble() > eye.Lineups) continue;
            var seen = c.Level + eye.Error * 0.7 * Gauss();
            if (seen <= bestLevel || c.Busy || !c.Five.All(p => MayLeave(p, today))) continue;
            (best, bestLevel) = (c, seen);
        }
        if (best == null) return null;

        var (from, to) = (best.Team, buyer.Team);
        var (before, after) = (buyer.Level, best.Level);
        var lineup = best.Five;
        // Its old players go, but for one good enough for the new five's bench.
        var keep = Members(to).OrderByDescending(Skill).FirstOrDefault();
        if (keep != null && Skill(keep) < lineup.Min(Skill)) keep = null;
        foreach (var p in Members(to)) if (p.Id != keep?.Id) Release(p);
        var signed = lineup.Where(p => Transfer(p, from, to) != null).ToList();
        to.EnsureMainSquadFilled(true);
        LastPickup[to.Id] = today;
        if (signed.Count == lineup.Count) MoveRanking(from, to);
        var nicks = string.Join(", ", signed.Select(p => p.Nick));
        Plugin.Log.LogInfo($"[StoryOrgs] {today:yyyy-MM-dd}: {to.Name} (Stature {buyer.Stature}, {eye.Name} eye) picks up the lineup of " +
                           $"{from.Name} ({best.Stature}): {nicks}; its five go from {before:0.#} to {after:0.#}");
        News(from.Name, to.Name, nicks);
        return best;
    }

    static void MoveRanking(DataTeam from, DataTeam to)
    {
        try
        {
            DataStandings.MoveResults(from.Id, to.Id, $"{to.Id}|before|{Guid.NewGuid():N}");
            DataStandings.RecomputeAll(DataTeams.List, GlobalValues.CurrentDate);
            var count = DataTeams.List.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTeam>>().Count;
            TeamRatingDrift.RaiseToTargetNow(to, DataTeams.GetERSPlace(to), count);
            TeamRatingDrift.LowerToTargetNow(from, DataTeams.GetERSPlace(from), count);
            DataTeams.InvalidateMaxErsCache();
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryOrgs] ranking of {from.Name} to {to.Name}: {e.Message}"); }
        if (Plugin.Flags.Vrs.Value) Vrs.MoveResults(from.Id, to.Id);
    }

    static void News(string from, string to, string nicks)
    {
        try
        {
            var pt = UiKit.IsPortuguese();
            var email = new DataEmail(EmailAuthorFactory.CreateNews(), true, new AcknowledgementContent());
            email = DataEmailBuilder.WithSubject(email, pt ? $"{to} contrata a line-up de {from}" : $"{to} signs the lineup of {from}");
            email = DataEmailBuilder.WithBodyBeforeContent(email, pt
                ? $"A organização {to} contratou todos os titulares de {from}: {nicks}."
                : $"{to} has signed all five starters of {from}: {nicks}.");
            DataEmails.Add(email);
        }
        catch (Exception x) { Plugin.Log.LogWarning($"[StoryOrgs] news '{to}': {x.Message}"); }
    }

    // ---------------------------------------------------------------- contracts

    /// He changes clubs today: the fee between the clubs, the contract, the transfer history.
    static ContractOffer? Transfer(DataPlayer p, DataTeam? from, DataTeam to)
    {
        try
        {
            var fee = from == null ? 0 : Math.Max(0, TransferMarketMath.AITransferFee(p));
            var offer = new ContractOffer(GlobalValues.CurrentDate, 24, p, to.Id, p.ComputeWage(to.Id, false), fee, TypeContract.FULLTIME, 0);
            offer.IsActiveNegolations = false;
            ContractEngine.CreateNewContractPlayer(offer);
            if (p.TeamId != to.Id)
            {
                Plugin.Log.LogWarning($"[StoryOrgs] {p.Nick} did not move to {to.Name}");
                return null;
            }
            MarketBook.Book(offer);
            if (from != null)
            {
                to.TransferBudget = Math.Max(0, to.TransferBudget - fee); // its owners pay what is missing
                from.TransferBudget += fee;
            }
            return offer;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[StoryOrgs] {p.Nick} to {to.Name}: {e.Message}");
            return null;
        }
    }

    static void Release(DataPlayer p)
    {
        try { ContractEngine.Instance?.EndContract(p, false, DepartureReason.ReleasedByClub); }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryOrgs] releasing {p.Nick}: {e.Message}"); }
    }

    // ---------------------------------------------------------------- helpers

    static float Skill(DataPlayer p) => p.Attributes.GetValue(AttributeType.Skill);

    static DateTime Today()
    {
        var d = GlobalValues.CurrentDate;
        return new DateTime(d.Year, d.Month, d.Day);
    }

    static int Day(DateTime d) => (int)(d - DateTime.UnixEpoch).TotalDays;

    /// The same in every session (string.GetHashCode is not).
    static int Hash(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) h = unchecked((h ^ c) * 16777619u);
        return unchecked((int)(h ^ (h >> 15)));
    }

    static bool IsBusy(DataTeam team)
    {
        try { return DataTournaments.IsTeamActiveInAnyTournament(team.Id); }
        catch { return true; }
    }

    static List<DataTeam> Teams()
    {
        var all = DataTeams.List;
        var n = all.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTeam>>().Count;
        var list = new List<DataTeam>(n);
        for (var i = 0; i < n; i++) if (all[i] is { IsDisbanded: false } t) list.Add(t);
        return list;
    }

    static List<DataPlayer> Players()
    {
        var all = DataPlayers.List;
        var n = all.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataPlayer>>().Count;
        var list = new List<DataPlayer>(n);
        for (var i = 0; i < n; i++) if (all[i] is { } p) list.Add(p);
        return list;
    }

    static List<DataPlayer> FiveOf(DataTeam team) => Resolve(team.MainSquad).Take(5).ToList();

    static List<DataPlayer> Members(DataTeam team) => Resolve(team.FullSquad);

    static List<DataPlayer> Resolve(Il2CppSystem.Collections.Generic.List<string>? ids)
    {
        var list = new List<DataPlayer>();
        for (var i = 0; ids != null && i < ids.Count; i++) if (DataPlayers.Get(ids[i]) is { } p) list.Add(p);
        return list;
    }

    internal static void Register() => Sidecar.Register(new Section());

    sealed class Section : Sidecar.ISection
    {
        public string Name => "orgs";

        public void Load(JsonNode? data)
        {
            LastPickup.Clear();
            _lastDay = default;
            _reservedDay = -1;
            if (data is not JsonObject o) return;
            foreach (var (id, day) in o["pickups"] as JsonObject ?? new JsonObject())
                if (DateTime.TryParse(day?.GetValue<string>(), out var d)) LastPickup[id] = d;
        }

        public JsonNode? Save()
        {
            if (StoryStart.CareerStart == null || LastPickup.Count == 0) return null;
            var pickups = new JsonObject();
            foreach (var (id, day) in LastPickup) pickups[id] = day.ToString("yyyy-MM-dd");
            return new JsonObject { ["pickups"] = pickups };
        }
    }
}
