using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Features;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.StoryMode;

/// Bans in force on a Story Mode career's start date (Historical Facts): the start pack's
/// bans.json, from the wiki's lists of banned players (tools/storydata events.py, snapshot.py).
///
/// Every banned player of a pack is on a team in it, because they really kept playing: a Valve
/// ban (VAC, or Valve's match-fixing bans) barred them from Valve's Majors only, and an
/// organiser's ban only from that organiser's events. So nobody is taken out of the scene here:
///   - a player with a Valve ban sits out every match of a Major until it ends (Valve lifted the
///     VAC rule in April 2021). For that match the best player of the bench takes the place in
///     the lineup (none: the game calls up from the academy, as for any team short of five);
///   - signing a player with a ban on record costs the club integrity, and a match-fixer also
///     draws the Fraud Watch's attention;
///   - when the career starts, one headline lists the players Valve keeps out of the Majors.
/// Bans that start after the career's start date are not forced: that future is the player's.
[HarmonyPatch]
internal static class StoryBans
{
    sealed class Ban
    {
        public string Nick = "", Reason = "", Issuer = "";
        public DateTime Until; // default: for good
    }

    sealed class Swap
    {
        public DataTeam Team = null!;
        public string MatchKey = "";
        public List<string> Lineup = new();
    }

    static Dictionary<string, Ban>? _bans;
    static readonly HashSet<string> Noted = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Told = new();
    static bool _seeded;
    static readonly List<Swap> _swaps = new();

    static string StoryDir => Path.Combine(BepInEx.Paths.PluginPath, "RealismOverhaul", "story");

    static bool Pt => UiKit.IsPortuguese();

    internal static void Register() => Sidecar.Register(new Section());

    static Dictionary<string, Ban> Bans(string start)
    {
        if (_bans != null) return _bans;
        _bans = new(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(StoryDir, start, "bans.json");
        if (!File.Exists(path)) return _bans;
        try
        {
            foreach (var x in (JsonNode.Parse(File.ReadAllText(path)) as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var id = x["id"]?.GetValue<string>();
                if (string.IsNullOrEmpty(id)) continue;
                var until = x["until"]?.GetValue<string>() ?? "permanent";
                _bans[id] = new Ban
                {
                    Nick = x["nick"]?.GetValue<string>() ?? id, Reason = x["reason"]?.GetValue<string>() ?? "",
                    Issuer = x["issuer"]?.GetValue<string>() ?? "",
                    Until = until == "permanent" ? default : DateTime.TryParse(until, out var u) ? u : default,
                };
            }
            Plugin.Log.LogInfo($"[StoryBans] {_bans.Count} bans in force on {start} ({_bans.Values.Count(b => b.Issuer == "Valve")} by Valve)");
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryBans] could not read {path}: {e.Message}"); }
        return _bans;
    }

    static DateTime Today { get { var d = GlobalValues.CurrentDate; return new DateTime(d.Year, d.Month, d.Day); } }

    static bool InForce(Ban b, DateTime today) => b.Until == default || today < b.Until;

    /// Valve keeps this player out of its Majors today.
    static bool Barred(string id, DateTime today) =>
        StoryStart.CareerStart is { } start && Bans(start).TryGetValue(id, out var b) && b.Issuer == "Valve" && InForce(b, today);

    static bool Fixing(Ban b) => b.Reason.Contains("fix", StringComparison.OrdinalIgnoreCase) || b.Reason.Contains("bet", StringComparison.OrdinalIgnoreCase);

    static string UntilText(Ban b, bool pt) => b.Until == default
        ? (pt ? "para sempre" : "for life")
        : pt ? $"até {b.Until:MM/yyyy}" : $"until {b.Until:MMMM yyyy}";

    // ---- Majors -------------------------------------------------------------------------------

    // Before the game counts who can play (and before EmergencySub and the match window).
    [HarmonyPatch(typeof(MatchesEngine), nameof(MatchesEngine.PrepareSquadsForMatch)), HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    static void PrepareSquadsPrefix(DataMatch match)
    {
        if (match == null || StoryStart.CareerStart == null || string.IsNullOrEmpty(match.TournamentId)) return;
        try
        {
            var tournament = DataTournaments.Get(match.TournamentId);
            if (tournament == null || tournament.Tier != TournamentType.Major) return;
            var today = Today;
            foreach (var teamId in new[] { match.Team1Id, match.Team2Id })
            {
                var team = string.IsNullOrEmpty(teamId) ? null : DataTeams.Get(teamId);
                if (team?.MainSquad == null) continue;
                var barred = Ids(team.MainSquad).Where(id => Barred(id, today)).ToList();
                if (barred.Count > 0) SitOut(team, match, tournament, barred, today);
            }
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryBans] {e}"); }
    }

    static List<string> Ids(Il2CppSystem.Collections.Generic.List<string>? list)
    {
        var ids = new List<string>();
        if (list == null) return ids;
        for (var i = 0; i < list.Count; i++) if (list[i] is { } id) ids.Add(id);
        return ids;
    }

    static float Skill(DataPlayer p)
    {
        try { return p.Attributes?.GetValue(AttributeType.Skill) ?? 0; } catch { return 0; }
    }

    static void SitOut(DataTeam team, DataMatch match, DataTournament tournament, List<string> barred, DateTime today)
    {
        var main = team.MainSquad;
        var swap = new Swap { Team = team, MatchKey = MatchPower.Key(match), Lineup = Ids(main) };
        var bench = Ids(team.FullSquad)
            .Where(id => !main.Contains(id) && !Barred(id, today))
            .Select(DataPlayers.Get)
            .Where(p => p != null && !p.Retired)
            .OrderByDescending(p => Skill(p!))
            .Select(p => p!.Id)
            .ToList();
        var subs = new List<string>();
        foreach (var id in barred)
        {
            var i = main.IndexOf(id);
            if (i < 0) continue;
            if (bench.Count > 0)
            {
                main[i] = bench[0];
                subs.Add(bench[0]);
                bench.RemoveAt(0);
            }
            else main.RemoveAt(i);
        }
        _swaps.Add(swap);
        var nicks = barred.Select(id => DataPlayers.Get(id)?.Nick ?? id).ToList();
        Plugin.Log.LogInfo($"[StoryBans] {team.Name} at {tournament.Name}: {string.Join(", ", nicks)} sit out (Valve ban); in: {(subs.Count > 0 ? string.Join(", ", subs) : "academy call-up")}");

        if (!DataTeam.IsOwnedByUser(team) || !Told.Add($"{tournament.Id}:{team.Id}")) return;
        var pt = Pt;
        var who = string.Join(", ", nicks);
        var subject = pt ? $"{who} fora do {tournament.Name}" : $"{who} out of {tournament.Name}";
        var body = pt
            ? $"A Valve não deixa jogador com banimento dela disputar um Major. {who} não pode jogar nenhuma partida do {tournament.Name}"
              + (subs.Count > 0 ? $"; {string.Join(", ", subs.Select(s => DataPlayers.Get(s)?.Nick ?? s))} entra na escalação." : ", e não há reserva no elenco: a academia vai completar o time.")
            : $"Valve does not let a player it has banned play a Major. {who} cannot play any match of {tournament.Name}"
              + (subs.Count > 0 ? $"; {string.Join(", ", subs.Select(s => DataPlayers.Get(s)?.Nick ?? s))} comes into the lineup." : ", and there is nobody on the bench: the academy will make up the five.");
        Headlines.Push("MAJOR", subject, body, bad: true);
    }

    static void Restore(Swap s, string why)
    {
        var main = s.Team.MainSquad;
        if (main == null) return;
        main.Clear();
        foreach (var id in s.Lineup) main.Add(id);
        Plugin.Log.LogInfo($"[StoryBans] {s.Team.Name}: lineup restored ({why})");
    }

    [HarmonyPatch(typeof(MatchesEngine), nameof(MatchesEngine.EndMatch), typeof(DataMatch), typeof(SeriesResult), typeof(bool)), HarmonyPostfix]
    static void EndMatchPostfix(DataMatch match)
    {
        if (match == null || _swaps.Count == 0) return;
        var key = MatchPower.Key(match);
        foreach (var s in _swaps.Where(s => s.MatchKey == key).ToList())
        {
            Restore(s, "match over");
            _swaps.Remove(s);
        }
    }

    // ---- Daily: the start headline, signings --------------------------------------------------

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPrefix]
    static void NextDayPrefix()
    {
        foreach (var s in _swaps) Restore(s, "day change safety net");
        _swaps.Clear();
    }

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        if (StoryStart.CareerStart is not { } start || GlobalValues.DataTeam is not { } team) return;
        try
        {
            var bans = Bans(start);
            if (bans.Count == 0) return;
            var today = Today;
            var squad = Ids(team.FullSquad);
            if (!_seeded)
            {
                _seeded = true;
                foreach (var id in squad) Noted.Add(id); // the club the career starts at: not the CEO's doing
                Announce(today);
                return;
            }
            foreach (var id in squad)
            {
                if (Noted.Contains(id) || !bans.TryGetValue(id, out var b)) continue;
                Noted.Add(id);
                Signed(team, b, today);
            }
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryBans] {e}"); }
    }

    static void Announce(DateTime today)
    {
        var valve = _bans!.Where(kv => kv.Value.Issuer == "Valve" && InForce(kv.Value, today))
            .Select(kv => (Ban: kv.Value, Team: DataPlayers.Get(kv.Key) is { } p && !string.IsNullOrEmpty(p.TeamId) ? DataTeams.Get(p.TeamId)?.Name : null))
            .OrderBy(x => x.Ban.Nick, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (valve.Count == 0) return;
        var pt = Pt;
        var lines = string.Join("\n", valve.Take(12).Select(x => $"• {x.Ban.Nick}{(x.Team != null ? $" ({x.Team})" : "")}: {(Fixing(x.Ban) ? (pt ? "manipulação" : "match-fixing") : (pt ? "VAC" : "VAC"))}, {UntilText(x.Ban, pt)}"));
        if (valve.Count > 12) lines += pt ? $"\n…e mais {valve.Count - 12}." : $"\n…and {valve.Count - 12} more.";
        var subject = pt ? "Banidos pela Valve não jogam Majors" : "Valve-banned players can't play Majors";
        var body = pt
            ? $"Estes jogadores seguem no cenário, mas a Valve não os deixa disputar um Major. Um time que leve algum deles ao Major joga sem ele.\n\n{lines}"
            : $"These players are still on the scene, but Valve won't let them play a Major. A team that takes one of them to a Major plays without them.\n\n{lines}";
        Headlines.Push(pt ? "A CENA" : "THE SCENE", subject, body);
        News(subject, body);
    }

    static void Signed(DataTeam team, Ban b, DateTime today)
    {
        var pt = Pt;
        var fixing = Fixing(b);
        var (integrity, fraud) = fixing ? (-4, 5) : b.Issuer == "Valve" ? (-2, 0) : (-1, 0);
        Lifestyle.Stain(integrity, fraud);
        var inForce = InForce(b, today);
        var what = fixing ? (pt ? "manipulação de resultados" : "match-fixing")
                 : b.Reason.Contains("cheat", StringComparison.OrdinalIgnoreCase) ? (pt ? "trapaça" : "cheating")
                 : (pt ? "conduta" : "misconduct");
        var by = b.Issuer == "Valve" ? "Valve" : b.Issuer == "ESIC" ? "ESIC" : (pt ? "um organizador" : "an organiser");
        var subject = pt ? $"A contratação de {b.Nick} repercute" : $"Signing {b.Nick} draws attention";
        var body = (pt
                ? $"{b.Nick} tem um banimento por {what} aplicado por {by}" + (inForce ? $", em vigor {UntilText(b, true)}." : ".")
                : $"{b.Nick} has a ban for {what} from {by}" + (inForce ? $", in force {UntilText(b, false)}." : "."))
            + (b.Issuer == "Valve" && inForce ? (pt ? " Não pode jogar Majors enquanto durar." : " They can't play Majors while it lasts.") : "")
            + (pt ? $"\n\nIntegridade {integrity}" + (fraud > 0 ? $", Fraud Watch +{fraud}." : ".")
                  : $"\n\nIntegrity {integrity}" + (fraud > 0 ? $", Fraud Watch +{fraud}." : "."));
        Plugin.Log.LogInfo($"[StoryBans] {team.Name} signed {b.Nick} ({b.Issuer} ban: {b.Reason}); integrity {integrity}, fraud +{fraud}");
        News(subject, body);
        if (fixing) Headlines.Push(pt ? "ESCÂNDALO" : "SCANDAL", subject, body, bad: true);
    }

    static void News(string subject, string body)
    {
        try
        {
            var email = new DataEmail(EmailAuthorFactory.CreateNews(), true, new AcknowledgementContent());
            email = DataEmailBuilder.WithSubject(email, subject);
            email = DataEmailBuilder.WithBodyBeforeContent(email, body);
            DataEmails.Add(email);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryBans] email: {e.Message}"); }
    }

    sealed class Section : Sidecar.ISection
    {
        public string Name => "storybans";

        public void Load(JsonNode? data)
        {
            _bans = null;
            Noted.Clear();
            Told.Clear();
            _swaps.Clear();
            _seeded = false;
            if (data is not JsonObject o) return;
            _seeded = o["seeded"]?.GetValue<bool>() ?? false;
            foreach (var n in o["noted"] as JsonArray ?? new JsonArray()) if (n?.GetValue<string>() is { } s) Noted.Add(s);
            foreach (var n in o["told"] as JsonArray ?? new JsonArray()) if (n?.GetValue<string>() is { } s) Told.Add(s);
        }

        public JsonNode? Save() => StoryStart.CareerStart == null || !_seeded ? null : new JsonObject
        {
            ["seeded"] = true,
            ["noted"] = new JsonArray(Noted.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
            ["told"] = new JsonArray(Told.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
        };
    }
}
