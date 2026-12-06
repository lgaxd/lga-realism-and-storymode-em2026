using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.StoryMode;

/// The invented clans of the first Story Mode worlds break up once the real scene has grown
/// (ADR 0007). Real teams never break up: one that folded in real life lives on in the career.
///
/// The 2000 and 2001 start packs fill a thin scene with invented clans of the game's own players
/// (snapshot.py invented_clans; their names are in the pack's invented_teams.json). Each one
/// breaks up on its own day, given by the pack ("leaves": as the real scene grows, from 2001 to
/// 2005, the weakest first; packs that give only names: a day of DissolveYear, from its name),
/// the way the game closes an academy (FinancesEventEngine.CloseOwnAcademy): every member's
/// contract ends, and the team is marked IsDisbanded, which the game already keeps out of
/// rankings, tournaments, the market and scrims. Its players retire with it: they were there to
/// fill a scene the real players now fill. The player's own club never breaks up, and a clan in
/// a tournament waits until it is out of it.
[HarmonyPatch]
internal static class StoryClans
{
    const int DissolveYear = 2002;

    static Dictionary<string, DateTime>? _clans;
    static readonly HashSet<string> Done = new(StringComparer.OrdinalIgnoreCase);
    static DateTime _lastDay;

    static string StoryDir => Path.Combine(BepInEx.Paths.PluginPath, "RealismOverhaul", "story");

    internal static void Register() => Sidecar.Register(new Section());

    /// Each invented clan and its day to break up.
    static Dictionary<string, DateTime> Clans(string start)
    {
        if (_clans != null) return _clans;
        _clans = new(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(StoryDir, start, "invented_teams.json");
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonArray list)
                foreach (var item in list)
                {
                    if (item is JsonValue v && v.TryGetValue<string>(out var name)) _clans[name] = DayOf(name);
                    else if (item is JsonObject o && o["name"]?.GetValue<string>() is { } n)
                        _clans[n] = DateTime.TryParse(o["leaves"]?.GetValue<string>(), out var d) ? d : DayOf(n);
                }
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryClans] could not read {path}: {e.Message}"); }
        if (_clans.Count > 0)
            Plugin.Log.LogInfo($"[StoryClans] {_clans.Count} invented clans break up from {_clans.Values.Min():yyyy-MM-dd} to {_clans.Values.Max():yyyy-MM-dd}");
        return _clans;
    }

    /// Its own day of the year, the same in every career.
    static DateTime DayOf(string name)
    {
        var h = 0;
        foreach (var c in name.ToLowerInvariant()) h = unchecked(h * 31 + c);
        return new DateTime(DissolveYear, 1, 10).AddDays(Math.Abs(h % 340));
    }

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        if (StoryStart.CareerStart is not { } start) return;
        try
        {
            var d = GlobalValues.CurrentDate;
            var today = new DateTime(d.Year, d.Month, d.Day);
            if (today == _lastDay) return;
            _lastDay = today;
            foreach (var (name, leaves) in Clans(start))
            {
                if (Done.Contains(name) || leaves > today) continue;
                var team = TeamByName(name);
                if (team == null || team.IsDisbanded) { Done.Add(name); continue; }
                if (DataTeam.IsOwnedByUser(team))
                {
                    Done.Add(name);
                    Plugin.Log.LogInfo($"[StoryClans] {name} is the player's club: it stays");
                    continue;
                }
                if (Busy(team)) continue; // after its tournament
                BreakUp(team);
                Done.Add(name);
            }
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryClans] {e}"); }
    }

    static bool Busy(DataTeam team)
    {
        try
        {
            return DataTournaments.IsTeamActiveInAnyTournament(team.Id)
                || (TournamentEngine.Instance?.HasActiveRegistrations(team) ?? false);
        }
        catch { return false; }
    }

    static void BreakUp(DataTeam team)
    {
        var released = new List<string>();
        var members = team.GetAllMembers();
        var engine = ContractEngine.Instance;
        if (members != null && engine != null)
        {
            var list = new List<DataUser>();
            for (var i = 0; i < members.Count; i++) if (members[i] != null) list.Add(members[i]);
            foreach (var m in list)
            {
                try
                {
                    engine.EndContract(m, false, DepartureReason.ReleasedByClub);
                    // Players retire with the clan (a coach only leaves it).
                    if (DataPlayers.Get(m.Id) is { } p && !p.Retired)
                    {
                        p.Retired = true;
                        p.RetirementLeaveDate = GlobalValues.CurrentDate;
                    }
                    if (!string.IsNullOrEmpty(m.Nick)) released.Add(m.Nick);
                }
                catch (Exception e) { Plugin.Log.LogWarning($"[StoryClans] {team.Name}: releasing {m.Nick}: {e.Message}"); }
            }
        }
        team.IsDisbanded = true;
        DataTeams.InvalidateMaxErsCache();
        Plugin.Log.LogInfo($"[StoryClans] {_lastDay:yyyy-MM-dd}: {team.Name} breaks up; retired: {string.Join(", ", released)}");
        News(team.Name);
    }

    static void News(string name)
    {
        try
        {
            var pt = (UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale?.Identifier.Code ?? "en").StartsWith("pt");
            var subject = pt ? $"{name} encerra as atividades" : $"{name} breaks up";
            var body = pt
                ? $"O clã {name} se desfez, e seus jogadores encerraram a carreira."
                : $"The {name} clan has broken up, and its players have retired.";
            var email = new DataEmail(EmailAuthorFactory.CreateNews(), true, new AcknowledgementContent());
            email = DataEmailBuilder.WithSubject(email, subject);
            email = DataEmailBuilder.WithBodyBeforeContent(email, body);
            DataEmails.Add(email);
        }
        catch (Exception x) { Plugin.Log.LogWarning($"[StoryClans] news '{name}': {x.Message}"); }
    }

    static DataTeam? TeamByName(string name)
    {
        var teams = DataTeams.List;
        var n = teams.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTeam>>().Count;
        for (var i = 0; i < n; i++)
            if (teams[i] is { } t && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) return t;
        return null;
    }

    sealed class Section : Sidecar.ISection
    {
        public string Name => "clans";

        public void Load(JsonNode? data)
        {
            Done.Clear();
            _clans = null;
            _lastDay = default;
            if (data is not JsonObject o) return;
            foreach (var n in o["done"] as JsonArray ?? new JsonArray()) if (n?.GetValue<string>() is { } s) Done.Add(s);
        }

        public JsonNode? Save() => StoryStart.CareerStart == null || Done.Count == 0 ? null : new JsonObject
        {
            ["done"] = new JsonArray(Done.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
        };
    }
}
