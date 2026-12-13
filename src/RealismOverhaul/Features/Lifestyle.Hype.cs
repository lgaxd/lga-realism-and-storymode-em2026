using System.Text.Json.Nodes;
using Il2CppInterop.Runtime;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.Features;

/// Hype: what the CEO promises sponsors before a big tournament, and what the scene makes of it.
///
/// A few days before a B-tier-or-better event the main roster plays, the press day comes as a
/// decision: promise the title (sponsors pay an exposure bonus now), talk about the playoffs, or
/// keep expectations low (the sponsors wanted more). When the event ends, the place is set against
/// the promise: a title promised and a group-stage exit is Fraud Watch, the board's patience, and
/// the bonus clawed back; a modest word and a deep run clears suspicion. Majors weigh more.
public static partial class Lifestyle
{
    sealed class Promise
    {
        public string Tournament = "", Team = "", Name = "";
        public int Kind, Level, Bonus;
    }

    static readonly List<Promise> _promises = new();

    const int PromiseTitle = 0, PromisePlayoffs = 1, PromiseHumble = 2;
    const int Won = 0, Final = 1, Playoffs = 2, Groups = 3;

    static double HypeWeight(int level) => level >= 4 ? 1.5 : level == 3 ? 1.0 : 0.6;

    /// The board and Fraud Watch after a result, by what was promised.
    static (int Board, int Fraud) Verdict(int kind, int result, int level)
    {
        var (board, fraud) = kind switch
        {
            PromiseTitle => result switch { Won => (3, -5), Final => (1, 0), Playoffs => (-2, 5), _ => (-4, 12) },
            PromisePlayoffs => result switch { Won or Final => (2, -3), Playoffs => (0, -2), _ => (-1, 4) },
            _ => result switch { Won => (3, -5), Final => (1, -3), _ => (0, 0) },
        };
        var w = HypeWeight(level);
        return ((int)Math.Round(board * w), (int)Math.Round(fraud * w));
    }

    static int HypeBonus(int level) => (int)Math.Round(ClubMonthly() * (level >= 4 ? 0.25 : level == 3 ? 0.15 : 0.08));

    /// Every day: a press day before a big event, and the verdict on events that ended.
    static void HypeDay(DataTeam team, DateTime today)
    {
        Judge(team);
        if (Recent("media", 10)) return;
        try
        {
            var soon = DataTournaments.GetByDateRange(Il(today.AddDays(-30)), Il(today.AddDays(5)),
                DelegateSupport.ConvertDelegate<Il2CppSystem.Predicate<DataTournament>>(new Func<DataTournament, bool>(t => t != null && t.State != TournamentState.Finished)));
            for (var i = 0; soon != null && i < soon.Count; i++)
            {
                var t = soon[i];
                var level = SponsorTiers.Level(t.Tier);
                if (level < 2 || t.Participants == null || !t.Participants.ContainsKey(team.Id)) continue;
                var start = new DateTime(t.DateStart.Year, t.DateStart.Month, t.DateStart.Day);
                if (start < today || (start - today).Days > 4 || _recent.ContainsKey("media:" + t.Id)) continue;
                Ask(new Decision { Id = "media:" + t.Id, Text = t.Name ?? "", A = HypeBonus(level), B = level, Date = today });
                _recent["media"] = today;
                Plugin.Log.LogInfo($"[Lifestyle] press day before {t.Name} (level {level})");
                return;
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Lifestyle] press day: {e.Message}"); }
    }

    static Il2CppSystem.DateTime Il(DateTime d) => new(d.Year, d.Month, d.Day);

    static void Judge(DataTeam team)
    {
        foreach (var p in _promises.ToList())
        {
            if (p.Team != team.Id) { _promises.Remove(p); continue; }
            var t = DataTournaments.Get(p.Tournament);
            if (t == null) { _promises.Remove(p); continue; }
            if (t.State != TournamentState.Finished) continue;
            _promises.Remove(p);

            var places = DataTournaments.HistoryRow.Of(t)?.Places;
            var count = t.Participants?.Count ?? 16;
            var place = places != null && places.ContainsKey(team.Id) ? places[team.Id] : count;
            var result = place == 1 ? Won : place == 2 ? Final : place <= Math.Max(2, count / 2) ? Playoffs : Groups;
            var (board, fraud) = Verdict(p.Kind, result, p.Level);
            var pt = Pt;
            var what = pt ? $"{p.Name}: {PlaceName(result, place, true)}" : $"{p.Name}: {PlaceName(result, place, false)}";
            if (board != 0) CeoCareer.Nudge(board, what);
            if (fraud != 0) Suspicion(fraud);
            var clawed = p.Kind == PromiseTitle && result == Groups && p.Bonus > 0
                ? BankLoans.TakeFromOrg(p.Bonus, pt ? $"Cláusula de desempenho: {p.Name}" : $"Performance clause: {p.Name}", FinanceType.SPONSOR) : 0;
            Plugin.Log.LogInfo($"[Lifestyle] {p.Name}: promise {p.Kind}, place {place}/{count} -> board {board}, fraud {fraud}, clawed {clawed}");
            if (board == 0 && fraud == 0) continue;

            var (subject, body) = (p.Kind, result) switch
            {
                (PromiseTitle, Won) => pt ? ("Promessa cumprida", $"Você prometeu o título de {p.Name} e entregou. Os patrocinadores renovam a confiança e a imprensa trata o clube como sério.")
                    : ("Promise kept", $"You promised the {p.Name} title and delivered. Sponsors trust you more and the press takes the club seriously."),
                (PromiseTitle, Groups) => pt ? ("A comunidade não perdoa", $"Você prometeu o título de {p.Name} e o time caiu na fase de grupos. Os clipes da coletiva viraram meme, e os patrocinadores acionaram a cláusula de desempenho{(clawed > 0 ? $" ({Money(clawed)})" : "")}.")
                    : ("The scene doesn't forgive", $"You promised the {p.Name} title and the team went out in the groups. The press-day clips became memes, and the sponsors triggered the performance clause{(clawed > 0 ? $" ({Money(clawed)})" : "")}."),
                (PromiseTitle, _) => pt ? ("Prometeu demais", $"Você prometeu o título de {p.Name} e o time parou em {place}º. Não foi vexame, mas a promessa pesou.")
                    : ("Promised too much", $"You promised the {p.Name} title and the team finished {Ordinal(place)}. Not a disaster, but the promise weighed."),
                (PromisePlayoffs, Groups) => pt ? ("Ficou devendo", $"Você falou em playoffs em {p.Name} e o time não passou dos grupos.")
                    : ("Fell short", $"You talked about the playoffs at {p.Name} and the team didn't get out of the groups."),
                (PromisePlayoffs, _) => pt ? ("Palavra cumprida", $"Você falou em playoffs em {p.Name} e o time chegou lá. Quem fala pouco e entrega ganha crédito.")
                    : ("As promised", $"You talked about the playoffs at {p.Name} and the team got there. Saying little and delivering earns credit."),
                _ => pt ? ("Surpresa boa", $"Ninguém esperava muito do time em {p.Name}, nem você. O resultado ({place}º) falou por si.")
                    : ("A good surprise", $"Nobody expected much of the team at {p.Name}, not even you. The result ({Ordinal(place)}) spoke for itself."),
            };
            var tail = pt ? $"\n\nDiretoria {Signed(board)} · Fraud Watch {Signed(fraud)}" : $"\n\nBoard {Signed(board)} · Fraud Watch {Signed(fraud)}";
            Mail(team, subject, body + tail);
            if (p.Kind == PromiseTitle && result is Won or Groups)
                Headlines.Push(pt ? "A CENA" : "THE SCENE", subject, body + tail, bad: result == Groups);
        }
    }

    static string Signed(int v) => v > 0 ? $"+{v}" : v < 0 ? $"−{-v}" : "0";

    static string Ordinal(int n) => n % 100 is 11 or 12 or 13 ? $"{n}th" : (n % 10) switch { 1 => $"{n}st", 2 => $"{n}nd", 3 => $"{n}rd", _ => $"{n}th" };

    static string PlaceName(int result, int place, bool pt) => result switch
    {
        Won => pt ? "campeão" : "champions",
        Final => pt ? "vice" : "runners-up",
        Playoffs => pt ? $"{place}º lugar" : $"{Ordinal(place)} place",
        _ => pt ? "eliminado nos grupos" : "out in the groups",
    };

    static Def DefineMedia(Decision d, bool pt)
    {
        var name = d.Text;
        var bonus = d.A;
        var level = d.B;
        var id = d.Id["media:".Length..];
        string Stakes(int kind)
        {
            var parts = new List<string>();
            foreach (var (result, label) in new[] { (Won, pt ? "título" : "title"), (Playoffs, "playoffs"), (Groups, pt ? "grupos" : "groups") })
            {
                var (b, f) = Verdict(kind, result, level);
                if (b == 0 && f == 0) continue;
                parts.Add($"{label}: {(pt ? "diretoria" : "board")} {Signed(b)}, FW {Signed(f)}");
            }
            if (kind == PromiseTitle) parts.Add(pt ? "nos grupos, o bônus volta" : "out in the groups, the bonus goes back");
            return string.Join("; ", parts);
        }
        Func<string?> Choose(int kind, int board, int org, string text) => () =>
        {
            // A promise made once the results are coming in is no promise.
            var t = DataTournaments.Get(id);
            if (t != null && (t.State == TournamentState.Finished || t.CurrentStageIndex > 0))
                return pt ? "Tarde demais: o torneio já está andando e ninguém mais quer ouvir promessas." : "Too late: the tournament is under way and nobody wants promises any more.";
            if (org > 0) BankLoans.GiveToOrg(org, text, FinanceType.SPONSOR);
            if (board != 0) CeoCareer.Nudge(board, text);
            _promises.RemoveAll(p => p.Tournament == id);
            _promises.Add(new Promise { Tournament = id, Team = GlobalValues.DataTeam?.Id ?? "", Name = name, Kind = kind, Level = level, Bonus = org });
            return null;
        };
        var title = pt ? $"Dia de mídia: {name}" : $"Press day: {name}";
        return new Def(pt ? "A CENA" : "THE SCENE", title,
            pt ? $"Antes de {name}, patrocinadores e imprensa querem saber o que esperar do time. O que você disser vai ser cobrado no fim do torneio."
               : $"Before {name}, sponsors and the press want to know what to expect from the team. Whatever you say will be held against you when it ends.",
            new()
            {
                new(pt ? "Prometer o título" : "Promise the title",
                    Fx(pt, board: 1, org: bonus, note: Stakes(PromiseTitle)), Choose(PromiseTitle, 1, bonus, pt ? $"Bônus de exposição: {name}" : $"Exposure bonus: {name}")),
                new(pt ? "Falar em chegar aos playoffs" : "Talk about reaching the playoffs",
                    Fx(pt, note: Stakes(PromisePlayoffs)), Choose(PromisePlayoffs, 0, 0, title)),
                new(pt ? "Pés no chão: sem promessas" : "Feet on the ground: no promises",
                    Fx(pt, board: -1, note: Stakes(PromiseHumble)), Choose(PromiseHumble, -1, 0, title)),
            });
    }

    static void LoadPromises(JsonObject o)
    {
        _promises.Clear();
        if (o["promises"] is not JsonArray list) return;
        foreach (var x in list.OfType<JsonObject>())
            _promises.Add(new Promise
            {
                Tournament = x["tournament"]?.GetValue<string>() ?? "", Team = x["team"]?.GetValue<string>() ?? "",
                Name = x["name"]?.GetValue<string>() ?? "", Kind = x["kind"]?.GetValue<int>() ?? 1,
                Level = x["level"]?.GetValue<int>() ?? 2, Bonus = x["bonus"]?.GetValue<int>() ?? 0,
            });
    }

    static void SavePromises(JsonObject o) => o["promises"] = new JsonArray(_promises.Select(p => (JsonNode)new JsonObject
    {
        ["tournament"] = p.Tournament, ["team"] = p.Team, ["name"] = p.Name, ["kind"] = p.Kind, ["level"] = p.Level, ["bonus"] = p.Bonus,
    }).ToArray());
}
