using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.Features;

/// Bans and Permanent Leaves (GLOSSARY): rare things that take a player out of professional play.
///
/// On the 1st of each month every signed player has a small chance of:
///   - a ban: cheating at a LAN (for good), cheating online (two years; one before 2012, when the
///     online leagues ran their own anti-cheat), match-fixing or betting on their own matches
///     (one to five years; before ESIC, a quarter were lifetime bans), misconduct (one to six
///     months), doping (from 2015, three to twelve months). Lower-ranked teams see more fixing.
///   - a Permanent Leave: a wrist or hand injury, burnout, going back to studying (the young),
///     family or a business (the older). Death is never a random outcome.
///   - military service, for the young men of countries that conscript: they come back after it.
/// The player's contract ends without compensation either way, and while the case lasts the
/// player is retired as far as the game knows, so no club can sign them (nor bring them back as a
/// Comeback). When a ban or service ends they are a free agent again.
///
/// A fixing ban at the CEO's own club is a scandal (Fraud Watch, board); a club with a shady
/// bookmaker for a sponsor, or a player with an old gambling debt, is more exposed to it.
public static class Discipline
{
    sealed class Case
    {
        public string Player = "", Nick = "", Kind = "", Team = "";
        public DateTime From, Until; // Until: default for good
    }

    static readonly Dictionary<string, Case> _cases = new();
    static string _month = "";
    static readonly System.Random _rng = new();

    public static void Apply(Harmony harmony)
    {
        Sidecar.Register(new Section());
        Sidecar.Apply(harmony);
        harmony.PatchAll(typeof(Discipline));
        Plugin.Log.LogInfo("[Discipline] patches applied");
    }

    static DateTime Today { get { var d = GlobalValues.CurrentDate; return new DateTime(d.Year, d.Month, d.Day); } }

    static bool Pt => UiKit.IsPortuguese();

    /// True while a ban, a leave or a service keeps the player out (Comeback and coaching ask).
    internal static bool Blocks(string? id) => id != null && _cases.ContainsKey(id);

    /// A banned player can't coach either, nor one away on service; one who left the scene can.
    internal static bool MayCoach(string? id) => id == null || !_cases.TryGetValue(id, out var c) || c.Kind.StartsWith("leave_");

    static readonly Dictionary<string, int> Service = new(StringComparer.OrdinalIgnoreCase)
    {
        ["South Korea"] = 18, ["Korea"] = 18, ["Israel"] = 24, ["Singapore"] = 24, ["Turkey"] = 6, ["Finland"] = 9,
        ["Estonia"] = 11, ["Greece"] = 9, ["Cyprus"] = 14, ["Switzerland"] = 5, ["Austria"] = 6,
    };

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        try
        {
            if (GlobalValues.DataTeam == null) return;
            var today = Today;
            Returns(today);
            if (Plugin.Flags.DisciplineTest.Value)
            {
                Plugin.Flags.DisciplineTest.Value = false;
                Test(GlobalValues.DataTeam, today);
            }
            var month = today.ToString("yyyy-MM");
            if (month == _month) return;
            var first = _month == "";
            _month = month;
            if (!first) Roll(today);
        }
        catch (Exception e) { Plugin.Log.LogError($"[Discipline] {e}"); }
    }

    static void Returns(DateTime today)
    {
        foreach (var c in _cases.Values.ToList())
        {
            var p = DataPlayers.Get(c.Player);
            if (p == null) { _cases.Remove(c.Player); continue; }
            if (c.Until == default || c.Until > today)
            {
                if (!p.Retired && !Comeback.IsTemporarilyUnflagged(p)) p.Retired = true; // keep him out
                continue;
            }
            _cases.Remove(c.Player);
            p.Retired = false;
            Plugin.Log.LogInfo($"[Discipline] {c.Nick} is back ({c.Kind})");
            if (Notable(c.Team) || IsMine(c.Team))
            {
                var pt = Pt;
                var service = c.Kind == "service";
                var subject = pt ? $"{c.Nick} está de volta" : $"{c.Nick} is back";
                var body = service ? (pt ? $"{c.Nick} terminou o serviço militar e procura um time. Está sem ritmo, mas livre para assinar."
                                         : $"{c.Nick} has finished military service and is looking for a team. Short of match practice, but free to sign.")
                                   : (pt ? $"A suspensão de {c.Nick} terminou. Está livre para assinar com qualquer clube."
                                         : $"{c.Nick}'s ban is over. They are free to sign with any club.");
                News(subject, body);
                if (IsMine(c.Team) || Rank(c.Team) <= 20) Headlines.Push(pt ? "MERCADO" : "MARKET", subject, body);
            }
        }
    }

    static int Months(int from, int to) => _rng.Next(from, to + 1);

    static void Roll(DateTime today)
    {
        var rate = Plugin.Flags.DisciplineRate.Value;
        if (rate <= 0) return;
        var players = DataPlayers.List;
        var n = players.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataPlayer>>().Count;
        var cases = 0;
        for (var i = 0; i < n; i++)
        {
            var p = players[i];
            if (p == null || p.Retired || p.WillRetire || string.IsNullOrEmpty(p.TeamId) || _cases.ContainsKey(p.Id)) continue;
            var team = DataTeams.Get(p.TeamId);
            if (team == null || team.IsDisbanded) continue;
            var age = p.Age;
            if (age < 16) continue;

            int rank;
            try { rank = Vrs.WorldRank(team); } catch { rank = 100; }
            var fixingRisk = (rank > 60 ? 1.6 : 1.0) * Lifestyle.FixingRisk(p.Id);
            // Yearly odds, spread over twelve rolls.
            var ban = 0.0015 * rate * (0.7 + 0.3 * fixingRisk);
            var leave = 0.0012 * rate * (age >= 27 ? 1.8 : age <= 21 ? 1.3 : 1.0);
            var serve = p.IsMale && age is >= 19 and <= 27 && Service.ContainsKey(p.Country ?? "") ? 0.03 * rate : 0;

            var roll = _rng.NextDouble() * 12;
            Case? c = null;
            if (roll < serve) c = Serve(p, today);
            else if (roll < serve + ban) c = Ban(p, today, fixingRisk);
            else if (roll < serve + ban + leave) c = Leave(p, today);
            if (c == null) continue;
            Take(p, team, c, today);
            cases++;
        }
        if (cases > 0) Plugin.Log.LogInfo($"[Discipline] {cases} case(s) this month among {n} players");
    }

    /// The DisciplineTest switch: a random player of the main roster is banned today.
    static void Test(DataTeam team, DateTime today)
    {
        var five = team.MainSquad;
        if (five == null || five.Count == 0) return;
        var p = DataPlayers.Get(five[_rng.Next(five.Count)]);
        if (p == null) return;
        var c = Ban(p, today, 1);
        Take(p, team, c, today);
    }

    static void Take(DataPlayer p, DataTeam team, Case c, DateTime today)
    {
        c.Team = team.Id;
        var mine = DataTeam.IsOwnedByUser(team);
        int rank;
        try { rank = Vrs.WorldRank(team); } catch { rank = 100; }
        try { ContractEngine.Instance?.EndContract(p, false, DepartureReason.ReleasedByClub); }
        catch (Exception e) { Plugin.Log.LogWarning($"[Discipline] contract of {p.Nick}: {e.Message}"); }
        p.Retired = true;
        _cases[p.Id] = c;
        Plugin.Log.LogInfo($"[Discipline] {p.Nick} ({team.Name}, #{rank}): {c.Kind} until {(c.Until == default ? "for good" : c.Until.ToString("yyyy-MM"))}");
        Tell(c, team, mine, rank);
    }

    static Case Serve(DataPlayer p, DateTime today) => new()
    {
        Player = p.Id, Nick = p.Nick, Kind = "service", From = today, Until = today.AddMonths(Service[p.Country]),
    };

    static Case Ban(DataPlayer p, DateTime today, double fixingRisk)
    {
        var year = today.Year;
        var kinds = new List<(string Kind, double Weight)>
        {
            ("ban_cheat_lan", 0.12), ("ban_cheat_online", 0.33), ("ban_fixing", 0.30 * fixingRisk), ("ban_conduct", 0.17),
        };
        if (year >= 2015) kinds.Add(("ban_doping", 0.08));
        var pick = _rng.NextDouble() * kinds.Sum(k => k.Weight);
        var kind = kinds[^1].Kind;
        foreach (var k in kinds) { pick -= k.Weight; if (pick <= 0) { kind = k.Kind; break; } }
        var until = kind switch
        {
            "ban_cheat_lan" => default,
            "ban_cheat_online" => today.AddMonths(year < 2012 ? 12 : 24),
            "ban_fixing" => year < 2016 && _rng.NextDouble() < 0.25 ? default : today.AddMonths(Months(12, 60)),
            "ban_conduct" => today.AddMonths(Months(1, 6)),
            _ => today.AddMonths(Months(3, 12)),
        };
        return new Case { Player = p.Id, Nick = p.Nick, Kind = kind, From = today, Until = until };
    }

    static Case Leave(DataPlayer p, DateTime today)
    {
        var age = p.Age;
        var kinds = new List<(string Kind, double Weight)> { ("leave_injury", 0.35), ("leave_burnout", 0.30) };
        if (age <= 22) kinds.Add(("leave_studies", 0.25));
        if (age >= 25) kinds.Add(("leave_family", 0.30));
        var pick = _rng.NextDouble() * kinds.Sum(k => k.Weight);
        var kind = kinds[^1].Kind;
        foreach (var k in kinds) { pick -= k.Weight; if (pick <= 0) { kind = k.Kind; break; } }
        return new Case { Player = p.Id, Nick = p.Nick, Kind = kind, From = today };
    }

    static bool IsMine(string teamId) => DataTeams.Get(teamId) is { } t && DataTeam.IsOwnedByUser(t);

    static int Rank(string teamId)
    {
        var t = DataTeams.Get(teamId);
        if (t == null) return int.MaxValue;
        try { return Vrs.WorldRank(t); } catch { return int.MaxValue; }
    }

    static bool Notable(string teamId)
    {
        var t = DataTeams.Get(teamId);
        if (t == null) return false;
        try { return Vrs.WorldRank(t) <= 30; } catch { return false; }
    }

    static string Until(Case c, bool pt) => c.Until == default
        ? (pt ? "para sempre" : "for life")
        : pt ? $"até {c.Until:MM/yyyy}" : $"until {c.Until:MMMM yyyy}";

    static void Tell(Case c, DataTeam team, bool mine, int rank)
    {
        if (!mine && rank > 30) return;
        var pt = Pt;
        var who = c.Nick;
        var club = team.Name;
        var (subject, body) = c.Kind switch
        {
            "ban_cheat_lan" => pt ? ($"{who} pego trapaceando numa LAN", $"Os admins encontraram um programa de trapaça no computador de {who} durante uma LAN. {who} foi banido de todas as competições para sempre e o {club} rescindiu o contrato.")
                : ($"{who} caught cheating at a LAN", $"Admins found a cheat on {who}'s computer during a LAN. {who} is banned from all competitions for life, and {club} ended the contract."),
            "ban_cheat_online" => pt ? ($"{who} banido pelo anti-cheat", $"O anti-cheat pegou {who} numa partida online. {who} está suspenso {Until(c, true)} e o {club} rescindiu o contrato.")
                : ($"{who} banned by anti-cheat", $"Anti-cheat caught {who} in an online match. {who} is banned {Until(c, false)}, and {club} ended the contract."),
            "ban_fixing" => pt ? ($"{who} suspenso por manipulação", $"Uma investigação ligou {who} a apostas nos próprios jogos. {who} está suspenso {Until(c, true)} e o {club} rescindiu o contrato.")
                : ($"{who} banned for match-fixing", $"An investigation tied {who} to bets on their own matches. {who} is banned {Until(c, false)}, and {club} ended the contract."),
            "ban_conduct" => pt ? ($"{who} suspenso por conduta", $"Depois de um episódio de agressão verbal num evento, {who} foi suspenso {Until(c, true)}. O {club} rescindiu o contrato.")
                : ($"{who} suspended for misconduct", $"After an abusive outburst at an event, {who} was suspended {Until(c, false)}. {club} ended the contract."),
            "ban_doping" => pt ? ($"{who} pego no antidoping", $"O teste antidoping de {who} deu positivo para estimulantes. Suspensão {Until(c, true)}; o {club} rescindiu o contrato.")
                : ($"{who} fails a doping test", $"{who} tested positive for stimulants. Banned {Until(c, false)}; {club} ended the contract."),
            "service" => pt ? ($"{who} vai servir o exército", $"{who} foi convocado para o serviço militar obrigatório e deixa o {club}. Volta a estar disponível {Until(c, true)}.")
                : ($"{who} leaves for military service", $"{who} has been called up for compulsory military service and leaves {club}. Available again {Until(c, false)}."),
            "leave_injury" => pt ? ($"{who} encerra a carreira por lesão", $"A tendinite no pulso de {who} não respondeu ao tratamento. Aos {DataPlayers.Get(c.Player)?.Age} anos, {who} deixa o cenário profissional.")
                : ($"{who} retires through injury", $"The tendinitis in {who}'s wrist didn't respond to treatment. At {DataPlayers.Get(c.Player)?.Age}, {who} leaves professional play."),
            "leave_burnout" => pt ? ($"{who} se afasta do cenário", $"{who} anunciou que vai parar de jogar profissionalmente para cuidar da saúde mental. O {club} disse que respeita a decisão.")
                : ($"{who} steps away", $"{who} announced they are stepping away from professional play to look after their mental health. {club} said it respects the decision."),
            "leave_studies" => pt ? ($"{who} troca o CS pela faculdade", $"{who} decidiu largar a carreira para estudar. 'Meus pais tinham razão', brincou na despedida.")
                : ($"{who} swaps CS for university", $"{who} has decided to leave the scene to study. 'My parents were right,' they joked on the way out."),
            _ => pt ? ($"{who} deixa o cenário", $"{who} vai cuidar dos negócios da família e encerra a carreira. O {club} agradeceu pelos anos juntos.")
                : ($"{who} leaves the scene", $"{who} is leaving to run the family business and ends their career. {club} thanked them for the years together."),
        };
        if (mine && c.Kind == "ban_fixing")
        {
            Lifestyle.ClubScandal(10, -3, pt ? $"{who} suspenso por manipulação" : $"{who} banned for match-fixing");
            body += pt ? "\n\nComo era um jogador do seu clube, a imprensa quer saber o que a diretoria sabia. Fraud Watch +10, diretoria −3."
                       : "\n\nAs it was one of your players, the press wants to know what the club knew. Fraud Watch +10, board −3.";
        }
        News(subject, body);
        if (mine || rank <= 20)
            Headlines.Push(c.Kind.StartsWith("ban_") ? (pt ? "BANIMENTO" : "BAN") : c.Kind == "service" ? (pt ? "SERVIÇO MILITAR" : "MILITARY SERVICE") : (pt ? "ADEUS AO CENÁRIO" : "LEAVING THE SCENE"),
                subject, body, bad: c.Kind.StartsWith("ban_") || mine);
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
        catch (Exception e) { Plugin.Log.LogWarning($"[Discipline] email: {e.Message}"); }
    }

    sealed class Section : Sidecar.ISection
    {
        public string Name => "discipline";

        public void Load(JsonNode? data)
        {
            _cases.Clear();
            _month = "";
            if (data is not JsonObject o) return;
            _month = o["month"]?.GetValue<string>() ?? "";
            if (o["cases"] is not JsonArray list) return;
            foreach (var x in list.OfType<JsonObject>())
            {
                var c = new Case
                {
                    Player = x["player"]?.GetValue<string>() ?? "", Nick = x["nick"]?.GetValue<string>() ?? "",
                    Kind = x["kind"]?.GetValue<string>() ?? "", Team = x["team"]?.GetValue<string>() ?? "",
                    From = DateTime.TryParse(x["from"]?.GetValue<string>(), out var f) ? f : default,
                    Until = DateTime.TryParse(x["until"]?.GetValue<string>(), out var u) ? u : default,
                };
                if (c.Player != "") _cases[c.Player] = c;
            }
        }

        public JsonNode? Save() => new JsonObject
        {
            ["month"] = _month,
            ["cases"] = new JsonArray(_cases.Values.Select(c => (JsonNode)new JsonObject
            {
                ["player"] = c.Player, ["nick"] = c.Nick, ["kind"] = c.Kind, ["team"] = c.Team,
                ["from"] = c.From.ToString("yyyy-MM-dd"), ["until"] = c.Until == default ? "" : c.Until.ToString("yyyy-MM-dd"),
            }).ToArray()),
        };
    }
}
