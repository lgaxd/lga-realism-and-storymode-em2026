using System.Text.Json;
using HarmonyLib;
using Il2CppInterop.Runtime;

namespace RealismOverhaul.StoryMode;

/// The real tournament calendar in a Story Mode career (ADR 0002, 0006).
///
/// The game keeps one list of tournament templates (Tournaments.csv) and, each new year, copies it
/// and spreads the copies over the year by tier (TournamentEngine.CreateSchedule ->
/// TournamentYearScheduler.ScheduleYear). In a Story Mode career, a year that history has data
/// for gets that year's real events instead (story/calendar.json, built by
/// tools/storydata/tour_calendar.py): their names, tiers, end dates, venues and prize pools.
/// Formats stay the game's for each tier, and who plays comes from the career's own rankings.
/// Years after the data, and normal careers, keep the game's own calendar.
[HarmonyPatch]
internal static class StoryCalendar
{
    sealed record Event(string name, string tier, string start, string end, int prize, bool lan,
                        string country, string city, string page);

    sealed record Calendar(int last_year, List<Event> events, string? complete_until = null);

    static Calendar? _calendar;
    static bool _loaded;

    static Calendar? Data
    {
        get
        {
            if (_loaded) return _calendar;
            _loaded = true;
            var path = Path.Combine(BepInEx.Paths.PluginPath, "RealismOverhaul", "story", "calendar.json");
            try
            {
                if (File.Exists(path)) _calendar = JsonSerializer.Deserialize<Calendar>(File.ReadAllText(path));
                Plugin.Log.LogInfo($"[StoryCalendar] {_calendar?.events.Count ?? 0} historical events up to {_calendar?.last_year}");
            }
            catch (Exception e) { Plugin.Log.LogError($"[StoryCalendar] could not read {path}: {e.Message}"); }
            return _calendar;
        }
    }

    /// Real prize pools of the events just scheduled, for Setup (which otherwise prices by tier).
    static readonly Dictionary<IntPtr, int> RealPrize = new();

    /// The year whose real calendar the game's own calendar completes (complete_until), and the
    /// real events to put in it once the game has scheduled its own.
    static List<Event>? _bridge;

    [HarmonyPatch(typeof(TournamentYearScheduler), nameof(TournamentYearScheduler.ScheduleYear)), HarmonyPrefix]
    static bool RealYear(Il2CppSystem.Collections.Generic.IReadOnlyList<DataTournament> tournaments, int year)
    {
        _bridge = null;
        if (StoryStart.CareerStart is not { } start || Data is not { } cal || year > cal.last_year) return true;
        try
        {
            var list = tournaments.TryCast<Il2CppSystem.Collections.Generic.List<DataTournament>>();
            if (list == null) return true;
            // History before the Start Date is not replayed (ADR 0002). But the game always begins a
            // career early in the year: a world of September 2012 starts playing in January, and
            // with only September's events its first eight months were empty. The months the career
            // plays before its Start Date get that year's real events too.
            var from = start;
            if (year == int.Parse(start[..4]))
            {
                var today = GlobalValues.CurrentDate;
                var day = today.ToString("yyyy-MM-dd");
                from = today.Year != year ? $"{year}-01-01" : string.CompareOrdinal(day, start) < 0 ? day : start;
                if (from != start) Plugin.Log.LogInfo($"[StoryCalendar] career begins {(today.Year == year ? day : "early in " + year)}: real events from {from}");
            }
            var events = cal.events.Where(e => e.start[..4] == year.ToString() && string.CompareOrdinal(e.start, from) >= 0).ToList();
            RealPrize.Clear();

            // The last year of data was captured part-way through: the game schedules its own
            // calendar, and the months the archive knows in full get the real events instead.
            if (cal.complete_until is { } until && until[..4] == year.ToString())
            {
                _bridge = events;
                return true;
            }
            if (events.Count == 0) return true;

            var pool = new Pool(Enumerate(list).ToList());
            list.Clear();
            foreach (var e in events)
                if (pool.Take(TierOf(e.tier)) is { } t) list.Add(Real(t, e));
            Plugin.Log.LogInfo($"[StoryCalendar] {year}: {list.Count} real events ({Tiers(list)})");
            return false;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[StoryCalendar] {year}: {e}");
            return true;
        }
    }

    [HarmonyPatch(typeof(TournamentYearScheduler), nameof(TournamentYearScheduler.ScheduleYear)), HarmonyPostfix]
    static void BridgeYear(Il2CppSystem.Collections.Generic.IReadOnlyList<DataTournament> tournaments, int year)
    {
        if (_bridge is not { } events || Data?.complete_until is not { } until) return;
        _bridge = null;
        try
        {
            var list = tournaments.TryCast<Il2CppSystem.Collections.Generic.List<DataTournament>>();
            if (list == null) return;
            var cutoff = DateTime.Parse(until);
            static DateTime Sys(Il2CppSystem.DateTime d) => new(d.Year, d.Month, d.Day);
            // The game's events in the months history covers give way to the real ones; so do as
            // many of its Majors as the rest of the year has real ones.
            var realMajorsLater = events.Count(e => e.tier == "Major" && DateTime.Parse(e.start) > cutoff);
            var kept = new List<DataTournament>();
            foreach (var t in Enumerate(list))
            {
                if (Sys(t.DateStart) <= cutoff) continue;
                if (t.Tier == TournamentType.Major && realMajorsLater > 0) { realMajorsLater--; continue; }
                kept.Add(t);
            }
            list.Clear();
            var pool = new Pool();
            foreach (var e in events)
                if (pool.Take(TierOf(e.tier)) is { } t) list.Add(Real(t, e));
            var real = list.Count;
            foreach (var t in kept) list.Add(t);
            Plugin.Log.LogInfo($"[StoryCalendar] {year}: {real} real events up to {until} and after, {kept.Count} of the game's after it ({Tiers(list)})");
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryCalendar] {year} (bridge): {e}"); }
    }

    /// Unscheduled tournament templates by tier, refilled from the game's template list.
    sealed class Pool
    {
        readonly Dictionary<TournamentType, Queue<DataTournament>> _byTier = new();

        public Pool(IEnumerable<DataTournament>? first = null) => Refill(first);

        void Refill(IEnumerable<DataTournament>? first = null)
        {
            foreach (var t in first ?? Enumerate(DataTournamnetTemplates.GetNewTournaments()))
            {
                if (!_byTier.TryGetValue(t.Tier, out var q)) _byTier[t.Tier] = q = new Queue<DataTournament>();
                q.Enqueue(t);
            }
        }

        public DataTournament? Take(TournamentType tier)
        {
            if (!_byTier.TryGetValue(tier, out var q) || q.Count == 0) Refill();
            return _byTier.TryGetValue(tier, out q) && q.Count > 0 ? q.Dequeue() : null; // null: the game has no template of that tier
        }
    }

    /// A template made into a real event: its name, dates, venue, prize and logo.
    static DataTournament Real(DataTournament t, Event e)
    {
        var tier = TierOf(e.tier);
        t.Name = e.name;
        t.Description = "";
        t.CupId = Cup(e.name);
        t.IsLan = e.lan;
        t.Country = e.country;
        t.City = e.lan ? e.city : "";
        // Its real end; the game derives the start (and DayLength) from the stages Setup creates.
        var start = DateTime.Parse(e.start);
        var end = DateTime.Parse(e.end);
        if (end < start) end = start;
        // The game plays an event over about two weeks back from its end, so a season-long
        // league (EuroCup IV: 2001-10 to 2002-01) would start in the next year, and the game then
        // takes that year as scheduled and never creates it. It ends with its own year instead.
        if (end.Year > start.Year) end = new DateTime(start.Year, 12, 31);
        t.DateEnd = new Il2CppSystem.DateTime(end.Year, end.Month, end.Day);
        RealDates[t.Pointer] = (start, end);
        t.HasSchedule = true;
        // The event's own logo (story/tournaments), whichever key the game asks for it by;
        // without one, the template's logo stays.
        if (StoryLogos.HasEventLogo(e.name)) t.LogoKey = e.name;
        if (e.prize > 0) RealPrize[t.Pointer] = e.prize;
        if (t.Tier != tier)
        {
            Plugin.Log.LogWarning($"[StoryCalendar] '{e.name}': template tier {t.Tier}, real tier {tier}");
            t.Tier = tier;
        }
        RealTier[t.Pointer] = tier;
        return t;
    }

    static string Tiers(Il2CppSystem.Collections.Generic.List<DataTournament> list) =>
        string.Join(", ", Enumerate(list).GroupBy(t => t.Tier).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"));

    static bool _logosChecked;

    /// A career was opened: event logos fetched since its events were scheduled are checked again.
    internal static void RecheckLogos()
    {
        _logosChecked = false;
        _checkedYears.Clear(); // and whether its years were scheduled
        _brokenChecked = false; // and its events drawn with too few teams
    }

    /// Events scheduled before their logo was in story/tournaments kept the template's logo
    /// ("Nomadic Masters" on ESWC Brazil): once per opened career, every event of the coming year
    /// that now has its own logo is pointed at it.
    [HarmonyPatch(typeof(DataTournaments), nameof(DataTournaments.RefreshActiveTournamentsCache)), HarmonyPostfix]
    static void FixLogoKeys()
    {
        if (_logosChecked || StoryStart.CareerStart == null) return;
        _logosChecked = true;
        try
        {
            var today = GlobalValues.CurrentDate.Date;
            var all = DataTournaments.GetByDateRange(today.AddDays(-60), today.AddDays(400),
                DelegateSupport.ConvertDelegate<Il2CppSystem.Predicate<DataTournament>>(new Func<DataTournament, bool>(_ => true)));
            var fixedCount = 0;
            for (var i = 0; all != null && i < all.Count; i++)
            {
                var t = all[i];
                if (t == null || string.IsNullOrEmpty(t.Name) || t.LogoKey == t.Name || !StoryLogos.HasEventLogo(t.Name)) continue;
                t.LogoKey = t.Name;
                fixedCount++;
            }
            if (fixedCount > 0) Plugin.Log.LogInfo($"[StoryCalendar] {fixedCount} events now show their own logo");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryCalendar] could not update event logos: {e.Message}"); }
    }

    [HarmonyPatch(typeof(DataTournament), nameof(DataTournament.Setup)), HarmonyPrefix]
    static void RealMoney(DataTournament __instance, ref int prizeFund)
    {
        if (RealPrize.Remove(__instance.Pointer, out var prize)) prizeFund = prize;
    }

    /// The tier each real event was given, checked once the game has set it up.
    static readonly Dictionary<IntPtr, TournamentType> RealTier = new();

    /// The real dates of each event made from a template, compared after Setup.
    static readonly Dictionary<IntPtr, (DateTime Start, DateTime End)> RealDates = new();

    [HarmonyPatch(typeof(DataTournament), nameof(DataTournament.Setup)), HarmonyPostfix]
    static void KeepTier(DataTournament __instance)
    {
        if (RealDates.Remove(__instance.Pointer, out var dates))
        {
            static DateTime Sys(Il2CppSystem.DateTime d) => new(d.Year, d.Month, d.Day);
            DateTime s = Sys(__instance.DateStart), e = Sys(__instance.DateEnd);
            // An event the game's stages move into another year takes that year's place in its
            // count of scheduled years (CreateSchedule): say so.
            if (s.Year != dates.Start.Year)
                Plugin.Log.LogWarning($"[StoryCalendar] '{__instance.Name}': the game set it to {s:yyyy-MM-dd}..{e:yyyy-MM-dd}, really {dates.Start:yyyy-MM-dd}..{dates.End:yyyy-MM-dd}");
        }
        if (!RealTier.Remove(__instance.Pointer, out var tier) || __instance.Tier == tier) return;
        Plugin.Log.LogWarning($"[StoryCalendar] '{__instance.Name}' became {__instance.Tier} in Setup; kept {tier}");
        __instance.Tier = tier;
    }

    // --- A year the game did not schedule ---

    static readonly HashSet<int> _checkedYears = new();

    /// After the game schedules the coming year, and once a day for the current one: a year of
    /// history whose real events are not in the game gets them now. The game skips a year that
    /// already holds any event (an earlier year's event that runs into it is enough), and a
    /// career saved after that had no events at all for the year.
    [HarmonyPatch(typeof(TournamentEngine), nameof(TournamentEngine.CreateSchedule)), HarmonyPostfix]
    static void AfterCreateSchedule()
    {
        try { EnsureYear(GlobalValues.CurrentDate.Year + 1); }
        catch (Exception e) { Plugin.Log.LogError($"[StoryCalendar] next year: {e}"); }
    }

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void DailyCheck()
    {
        try { EnsureYear(GlobalValues.CurrentDate.Year); }
        catch (Exception e) { Plugin.Log.LogError($"[StoryCalendar] this year: {e}"); }
    }

    static void EnsureYear(int year)
    {
        if (StoryStart.CareerStart is not { } start || Data is not { } cal || year > cal.last_year) return;
        if (cal.complete_until is { } until && until[..4] == year.ToString()) return; // the game's own calendar runs that year
        if (!_checkedYears.Add(year)) return;
        var today = GlobalValues.CurrentDate;
        var todayText = today.ToString("yyyy-MM-dd");
        var from = string.CompareOrdinal(todayText, start) > 0 ? todayText : start;
        if (today.Year < year) from = $"{year}-01-01";
        var wanted = cal.events.Where(e => e.start[..4] == year.ToString()).ToList();
        if (wanted.Count == 0) return;

        var inGame = DataTournaments.GetByDateRange(new Il2CppSystem.DateTime(year, 1, 1), new Il2CppSystem.DateTime(year, 12, 31),
            DelegateSupport.ConvertDelegate<Il2CppSystem.Predicate<DataTournament>>(new Func<DataTournament, bool>(_ => true)));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var others = new List<string>();
        for (var i = 0; inGame != null && i < inGame.Count; i++)
            if (inGame[i] is { } t)
            {
                names.Add(t.Name ?? "");
                if (!wanted.Any(e => string.Equals(e.name, t.Name, StringComparison.OrdinalIgnoreCase)))
                    others.Add($"{t.Name} ({t.DateStart.ToString("yyyy-MM-dd")})");
            }
        if (wanted.Any(e => names.Contains(e.name))) return; // the year was scheduled
        if (others.Count > 0) Plugin.Log.LogInfo($"[StoryCalendar] {year} holds only other events: {string.Join(", ", others.Take(10))}");

        var events = wanted.Where(e => string.CompareOrdinal(e.start, from) >= 0).ToList();
        var engine = TournamentEngine.Instance;
        if (events.Count == 0 || engine == null) return;
        RealPrize.Clear();
        var pool = new Pool();
        var made = new Il2CppSystem.Collections.Generic.List<DataTournament>();
        foreach (var e in events)
        {
            if (pool.Take(TierOf(e.tier)) is not { } t) continue;
            t = Real(t, e);
            var config = engine.GetConfig(t.Tier);
            t.Setup(config?.CalculateMoney(t.Rating) ?? 0, config?.CalculateeERS(t.Rating) ?? 0);
            DataTournaments.Add(t);
            made.Add(t);
        }
        DataTournaments.RefreshActiveTournamentsCache(true);
        Plugin.Log.LogInfo($"[StoryCalendar] {year} had none of its real events (the game did not schedule it): " +
                           $"{made.Count} added from {from} ({Tiers(made)})");
    }

    static DateTime _lastWatch;

    /// A real event still running two weeks after its end ties its teams (transfers stay locked):
    /// log it, so the next report names it. One that never started and is past its end never will
    /// (the game starts an event only on its first day, and an event nobody could be found for
    /// stays in Qualification for good), and the teams registered for it count as playing it, so
    /// no other event may take them: it is taken away.
    [HarmonyPatch(typeof(DataTournaments), nameof(DataTournaments.RefreshActiveTournamentsCache)), HarmonyPostfix]
    static void WatchOverdue()
    {
        if (StoryStart.CareerStart == null) return;
        try
        {
            static DateTime Sys(Il2CppSystem.DateTime d) => new(d.Year, d.Month, d.Day);
            var today = Sys(GlobalValues.CurrentDate);
            if (today == _lastWatch) return;
            _lastWatch = today;
            var active = DataTournaments.ActiveTournaments;
            var count = active == null ? 0 : active.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTournament>>().Count;
            var list = active?.TryCast<Il2CppSystem.Collections.Generic.List<DataTournament>>();
            var dead = new List<DataTournament>();
            for (var i = 0; list != null && i < list.Count; i++)
            {
                var t = list[i];
                if (t == null || t.State == TournamentState.Finished) continue;
                var end = Sys(t.DateEnd);
                // Never started and past its end: it never will (careers saved before real events
                // kept to their own year had such leagues; events no team could be found for were
                // left in Qualification). Take it away, and its teams are free again.
                if (t.State is TournamentState.Upcoming or TournamentState.Registration or TournamentState.Qualification
                    && (today - end).TotalDays > 3)
                {
                    dead.Add(t);
                    continue;
                }
                // Still in progress two weeks after its end: it is stuck (the game failed to finish
                // a field of one, an academy, in 2003) and ties its teams. Called off.
                if ((today - end).TotalDays > 14)
                {
                    Plugin.Log.LogWarning($"[StoryCalendar] '{t.Name}' ({t.Tier}) is still {t.State} at {today:yyyy-MM-dd}, " +
                                          $"{(today - end).TotalDays:0} days after its end {end:yyyy-MM-dd}; stage {t.CurrentStageIndex}, {t.Participants?.Count ?? 0} teams: called off");
                    dead.Add(t);
                }
            }
            if (dead.Count > 0)
            {
                var names = dead.Select(t => $"{t.Name} ({t.State}, {t.Participants?.Count ?? 0} teams)").ToList();
                foreach (var t in dead) RemoveEvent(t);
                Plugin.Log.LogInfo($"[StoryCalendar] removed events that never finished and never will: {string.Join(", ", names)}");
                DataTournaments.RefreshActiveTournamentsCache(true);
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryCalendar] overdue check: {e.Message}"); }
    }

    /// The game looks at the events in progress only when something changes, so a dead event could
    /// sit for weeks: look once a day as well.
    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void DailyOverdue()
    {
        if (StoryStart.CareerStart == null) return;
        try { DataTournaments.RefreshActiveTournamentsCache(false); } // WatchOverdue follows it
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryCalendar] daily overdue check: {e.Message}"); }
    }

    // --- A full field ---

    /// An event is drawn (Seed) for the field it was made for: a Swiss stage of 16 with three teams
    /// in it gives byes the game never expects, and the game froze on such an event (2003 CPL
    /// Winter, filled while most teams of the world were short of players). Before the draw, a
    /// field short of its size is completed from the teams free to play, the way the game fills
    /// one (its ranking; a Regional Tournament's own teams first).
    [HarmonyPatch(typeof(DataTournament), nameof(DataTournament.Seed)), HarmonyPrefix]
    static void FullField(DataTournament __instance)
    {
        if (StoryStart.CareerStart == null) return;
        var t = __instance;
        try
        {
            var target = t.ParticipantCountTarget;
            var before = t.Participants?.Count ?? 0;
            if (target <= 0 || before >= target || TournamentEngine.Instance is not { } engine) return;
            var available = engine.GetAvailableTeams();
            var teams = new List<DataTeam>();
            for (var i = 0; available != null && i < available.Count; i++)
                if (available[i] is { } team && !t.Participants!.ContainsKey(team.Id)) teams.Add(team);
            var added = new List<string>();
            foreach (var team in Features.Regions.InPreferenceOrder(t, teams))
            {
                if (t.Participants!.Count >= target) break;
                t.AddParticipant(team.Id);
                added.Add(team.Name);
            }
            Plugin.Log.LogInfo($"[StoryCalendar] '{t.Name}' had {before} of {target} teams at the draw; {added.Count} added: {string.Join(", ", added)}" +
                               (t.Participants!.Count < target ? $" (still {t.Participants.Count}: no other team is free)" : ""));
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryCalendar] could not complete the field of '{t.Name}': {e}"); }
    }

    static bool _brokenChecked;

    /// Careers played before fields were completed have events drawn with a few teams and byes the
    /// game cannot play through. Once per opened career, before its next day is played, such an
    /// event (in progress, short of its size, a field no bracket halves evenly) is called off: its
    /// matches still to play go, and so does the event; its teams are free again.
    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.Start)), HarmonyPostfix]
    static void RepairOnOpen() => RepairBroken();

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.ClickContinue)), HarmonyPrefix]
    static void RepairBeforeDay() => RepairBroken();

    static void RepairBroken()
    {
        if (_brokenChecked || StoryStart.CareerStart == null) return;
        _brokenChecked = true;
        try
        {
            var today = GlobalValues.CurrentDate.Date;
            var all = DataTournaments.GetByDateRange(today.AddDays(-60), today.AddDays(60),
                DelegateSupport.ConvertDelegate<Il2CppSystem.Predicate<DataTournament>>(new Func<DataTournament, bool>(_ => true)));
            var broken = new List<DataTournament>();
            for (var i = 0; all != null && i < all.Count; i++)
            {
                var t = all[i];
                if (t == null || t.State != TournamentState.InProgress) continue;
                var count = t.Participants?.Count ?? 0;
                if (count < t.ParticipantCountTarget && count > 1 && (count & (count - 1)) != 0) broken.Add(t);
            }
            foreach (var t in broken) CallOff(t);
            if (broken.Count > 0) DataTournaments.RefreshActiveTournamentsCache(true);
            RemoveOrphanMatches(today);
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryCalendar] could not check for broken events: {e}"); }
    }

    static void CallOff(DataTournament t)
    {
        var name = t.Name;
        var count = t.Participants?.Count ?? 0;
        var ours = false;
        foreach (var key in Keys(t.Participants))
            if (DataTeams.Get(key) is { } team && DataTeam.IsOwnedByUser(team)) ours = true;
        var removed = RemoveEvent(t);
        Plugin.Log.LogWarning($"[StoryCalendar] '{name}' was drawn with {count} of {t.ParticipantCountTarget} teams and cannot be played through: " +
                              $"called off ({removed} of its matches removed)");
        if (ours) CalledOffNews(name, count);
    }

    /// An event taken away goes with all its matches, played or not, as the game takes away a ghost
    /// event (SlotController.RepairGhostSeasonTournaments): a match whose event is gone breaks the
    /// screens that show it (the home screen's results). Returns how many matches went.
    static int RemoveEvent(DataTournament t)
    {
        var id = t.Id;
        var ids = new HashSet<string>();
        try
        {
            var e = t.MatchIdList?.GetEnumerator();
            while (e != null && e.MoveNext()) if (!string.IsNullOrEmpty(e.Current)) ids.Add(e.Current);
            var from = t.DateEnd.AddDays(-120);
            var to = t.DateEnd.AddDays(60);
            var found = MatchStorage.GetByDateRange(from, to,
                DelegateSupport.ConvertDelegate<Il2CppSystem.Predicate<DataMatch>>(new Func<DataMatch, bool>(m => m.TournamentId == id)));
            for (var i = 0; found != null && i < found.Count; i++) if (found[i] is { } m) ids.Add(m.Id);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryCalendar] matches of '{t.Name}': {e.Message}"); }
        var removed = 0;
        foreach (var m in ids)
            try { if (MatchStorage.Remove(m)) removed++; }
            catch (Exception e) { Plugin.Log.LogWarning($"[StoryCalendar] match {m} of '{t.Name}': {e.Message}"); }
        DataTournaments.Remove(id);
        return removed;
    }

    /// Careers played while events were taken away without their matches kept those matches, and
    /// the home screen stopped at the first of them (HomeWindow.SetupMatches). They go now.
    static void RemoveOrphanMatches(Il2CppSystem.DateTime today)
    {
        var orphans = MatchStorage.GetByDateRange(new Il2CppSystem.DateTime(today.Year - 1, 1, 1), today.AddDays(400),
            DelegateSupport.ConvertDelegate<Il2CppSystem.Predicate<DataMatch>>(new Func<DataMatch, bool>(m =>
                !string.IsNullOrEmpty(m.TournamentId) && !DataTournaments.IsIndexed(m.TournamentId))));
        var removed = 0;
        for (var i = 0; orphans != null && i < orphans.Count; i++)
            if (orphans[i] is { } m && MatchStorage.Remove(m.Id)) removed++;
        if (removed > 0) Plugin.Log.LogInfo($"[StoryCalendar] removed {removed} matches whose event was gone");
    }

    static IEnumerable<string> Keys(Il2CppSystem.Collections.Generic.Dictionary<string, TeamTournamentState>? d)
    {
        if (d == null) yield break;
        var e = d.Keys.GetEnumerator();
        while (e.MoveNext()) yield return e.Current;
    }

    static void CalledOffNews(string name, int count)
    {
        try
        {
            var pt = (UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale?.Identifier.Code ?? "en").StartsWith("pt");
            var subject = pt ? $"{name} é cancelado" : $"{name} is called off";
            var body = pt
                ? $"O {name} não reuniu equipes suficientes (só {count}) e foi cancelado. As partidas que faltavam não serão disputadas."
                : $"{name} did not gather enough teams (only {count}) and has been called off. Its remaining matches will not be played.";
            var email = new DataEmail(EmailAuthorFactory.CreateNews(), true, new AcknowledgementContent());
            email = DataEmailBuilder.WithSubject(email, subject);
            email = DataEmailBuilder.WithBodyBeforeContent(email, body);
            DataEmails.Add(email);
        }
        catch (Exception x) { Plugin.Log.LogWarning($"[StoryCalendar] news '{name}': {x.Message}"); }
    }

    static TournamentType TierOf(string tier) => tier switch
    {
        "Major" => TournamentType.Major,
        "T1" => TournamentType.T1,
        "T2" => TournamentType.T2,
        "T3" => TournamentType.T3,
        _ => TournamentType.T4,
    };

    /// One cup across the years: the name without its year or season ("ESL One: Cologne 2016").
    static string Cup(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, @"\s*\b(19|20)\d\d\b|\s*-?\s*Season\s+\S+", "").Trim();

    static IEnumerable<DataTournament> Enumerate(Il2CppSystem.Collections.Generic.List<DataTournament> list)
    {
        for (var i = 0; i < list.Count; i++) yield return list[i];
    }
}
