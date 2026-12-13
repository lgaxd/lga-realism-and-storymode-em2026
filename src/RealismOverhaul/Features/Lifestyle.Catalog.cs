using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RealismOverhaul.Features;

/// The catalog of life events: hundreds of them, bilingual, kept as JSON files embedded in the
/// DLL (Data/LifeEvents/*.json). Each event belongs to a window of years (a LAN house in 2002,
/// a skins-betting site in 2016, a robotaxi in 2033), may need a state of the CEO's life (health,
/// money, lifestyle, a partner, kids, a dog, a house, a loan at the club...), and happens once per
/// career or again after some years. The weekly roll draws from what fits today, avoiding the
/// kinds of event seen in the last weeks.
///
/// An event:
///   { "id": "dialup", "k": "home", "y": [2000, 2004], "rep": 0, "w": 1, "if": "life>=1 !house",
///     "t": ["Título", "Title"], "b": ["Corpo {s:0.4}", "Body {s:0.4}"],
///     "o": [ ["Opção", "Option", "w-0.4 h+2"],
///            ["Arriscar", "Risk it", "?0.4 w+1 | w-1", "Ganhou.|Perdeu.", "Won.|Lost."] ] }
///
/// Effects (amounts of money are in multiples of the salary the CEO started with):
///   w±x your money · h±n health · b±n board · o±x the club's money · c±n bills %/month
///   t±n the team's strength % for 7 days · l±n lifestyle step · r±x money in two months
///   d+x a cost on the next 1st · +flag / -flag remember something · "?p A | B" a coin with odds p.
/// Conditions: h, w (in salaries), life, hours, conf, bills, m (month), sal (salary step) with
///   < <= = >= >; flags (dog, !dog); squad (two players or more); loan; behind (a late loan payment).
/// Text: {s:x} money, {player} {player2} {rival} {team} {year}.
public static partial class Lifestyle
{
    sealed class LifeEvent
    {
        public string Id = "", Kicker = "";
        public int From = 2000, To = 2100, Repeat;
        public double Weight = 1;
        public string[] Conditions = Array.Empty<string>();
        public string[] Title = { "", "" }, Body = { "", "" };
        public List<EventOption> Options = new();
        public bool NeedsSquad, NeedsRival;
    }

    sealed class EventOption
    {
        public string[] Label = { "", "" };
        public string Effects = "";
        public string[]? Result;
    }

    sealed class Effect
    {
        public double W, O, R, D, S;
        public int H, B, C, T, L, I, F, M;
        public readonly List<string> Set = new(), Clear = new();
    }

    static List<LifeEvent>? _catalog;
    static readonly HashSet<string> _flags = new();
    static readonly List<string> _lastKinds = new();

    static List<LifeEvent> Catalog => _catalog ??= LoadCatalog();

    // ------------------------------------------------------------------ loading

    static List<LifeEvent> LoadCatalog()
    {
        var list = new List<LifeEvent>();
        var ids = new HashSet<string>();
        var asm = Assembly.GetExecutingAssembly();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.Contains(".LifeEvents.") && n.EndsWith(".json")).OrderBy(n => n))
        {
            try
            {
                using var stream = asm.GetManifestResourceStream(name);
                if (stream == null) continue;
                using var reader = new StreamReader(stream);
                var root = JsonNode.Parse(reader.ReadToEnd(), documentOptions: new System.Text.Json.JsonDocumentOptions
                {
                    AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                });
                if (root is not JsonArray array) continue;
                foreach (var node in array.OfType<JsonObject>())
                {
                    var e = ParseEvent(node, out var problem);
                    if (e == null || !ids.Add(e.Id))
                    {
                        Plugin.Log.LogWarning($"[Lifestyle] {name}: skipped event {node["id"]}: {problem ?? "duplicate id"}");
                        continue;
                    }
                    list.Add(e);
                }
            }
            catch (Exception ex) { Plugin.Log.LogError($"[Lifestyle] {name}: {ex.Message}"); }
        }
        var eras = new[] { (2000, 2006), (2007, 2012), (2013, 2019), (2020, 2025), (2026, 2035) };
        Plugin.Log.LogInfo($"[Lifestyle] {list.Count} life events; per era: " +
            string.Join(", ", eras.Select(r => $"{r.Item1}-{r.Item2}: {list.Count(e => e.From <= r.Item2 && e.To >= r.Item1)}")));
        return list;
    }

    static LifeEvent? ParseEvent(JsonObject n, out string? problem)
    {
        problem = null;
        var e = new LifeEvent
        {
            Id = n["id"]?.GetValue<string>() ?? "",
            Kicker = n["k"]?.GetValue<string>() ?? "life",
            Repeat = n["rep"]?.GetValue<int>() ?? 0,
            Weight = n["w"]?.GetValue<double>() ?? 1,
            Conditions = (n["if"]?.GetValue<string>() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
            Title = Pair(n["t"]),
            Body = Pair(n["b"]),
        };
        if (n["y"] is JsonArray y && y.Count == 2)
        {
            e.From = y[0]!.GetValue<int>();
            e.To = y[1]!.GetValue<int>();
        }
        if (n["o"] is JsonArray options)
            foreach (var o in options.OfType<JsonArray>())
            {
                if (o.Count < 3) { problem = "an option needs [pt, en, effects]"; return null; }
                var opt = new EventOption
                {
                    Label = new[] { o[0]!.GetValue<string>(), o[1]!.GetValue<string>() },
                    Effects = o[2]!.GetValue<string>(),
                    Result = o.Count >= 5 ? new[] { o[3]!.GetValue<string>(), o[4]!.GetValue<string>() } : null,
                };
                foreach (var part in Branches(opt.Effects, out _))
                    if (ParseEffect(part, out var bad) == null) { problem = $"bad effect '{bad}'"; return null; }
                e.Options.Add(opt);
            }
        if (e.Id == "" || e.Title[0] == "" || e.Options.Count < 2) { problem = "missing id, title or options"; return null; }
        foreach (var c in e.Conditions)
            if (!ValidCondition(c)) { problem = $"bad condition '{c}'"; return null; }
        var all = string.Join(" ", e.Title.Concat(e.Body).Concat(e.Options.SelectMany(o => o.Label.Concat(o.Result ?? Array.Empty<string>()))));
        e.NeedsSquad = all.Contains("{player");
        e.NeedsRival = all.Contains("{rival}");
        return e;
    }

    static string[] Pair(JsonNode? n) => n is JsonArray a && a.Count >= 2
        ? new[] { a[0]!.GetValue<string>(), a[1]!.GetValue<string>() }
        : new[] { n?.ToString() ?? "", n?.ToString() ?? "" };

    // ------------------------------------------------------------------ effects

    /// "w-0.2 ?0.4 w+1 | h-3" -> ["w-0.2 w+1", "w-0.2 h-3"], odds 0.4 (what comes before the
    /// '?' happens either way); anything else -> [itself], odds 1.
    static string[] Branches(string fx, out double odds)
    {
        odds = 1;
        fx = fx.Trim();
        var q = fx.IndexOf('?');
        if (q < 0) return new[] { fx };
        var common = fx[..q].Trim();
        var rest = fx[q..];
        var space = rest.IndexOf(' ');
        if (space < 0) return new[] { common };
        odds = double.Parse(rest[1..space], CultureInfo.InvariantCulture);
        return rest[(space + 1)..].Split('|').Select(s => (common + " " + s.Trim()).Trim()).ToArray();
    }

    static readonly Regex TokenRx = new(@"^([a-z])([+-]\d+(?:\.\d+)?)$", RegexOptions.Compiled);

    static Effect? ParseEffect(string text, out string bad)
    {
        bad = "";
        var e = new Effect();
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            bad = token;
            if (token[0] == '+' && token.Length > 1 && char.IsLetter(token[1])) { e.Set.Add(token[1..]); continue; }
            if (token[0] == '-' && token.Length > 1 && char.IsLetter(token[1])) { e.Clear.Add(token[1..]); continue; }
            var m = TokenRx.Match(token);
            if (!m.Success) return null;
            var v = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            switch (m.Groups[1].Value[0])
            {
                case 'w': e.W += v; break;
                case 'o': e.O += v; break;
                case 'r': e.R += v; break;
                case 'd': e.D += v; break;
                case 's': e.S += v; break;
                case 'i': e.I += (int)v; break;
                case 'f': e.F += (int)v; break;
                case 'h': e.H += (int)v; break;
                case 'b': e.B += (int)v; break;
                case 'c': e.C += (int)v; break;
                case 't': e.T += (int)v; break;
                case 'l': e.L += (int)v; break;
                case 'm': e.M += (int)v; break;
                default: return null;
            }
        }
        return e;
    }

    static int Salaries(double x) => (int)Math.Round(x * _baseSalary);

    static string EffectText(Effect e, bool pt)
    {
        var notes = new List<string>();
        if (e.L != 0) notes.Add(pt ? $"estilo de vida {(e.L > 0 ? "um nível acima" : "um nível abaixo")}" : $"lifestyle one step {(e.L > 0 ? "up" : "down")}");
        if (e.R > 0) notes.Add(pt ? $"<color=#4CD964>+{Money(Salaries(e.R))} em 2 meses</color>" : $"<color=#4CD964>+{Money(Salaries(e.R))} in 2 months</color>");
        if (e.R < 0) notes.Add(pt ? $"<color=#FF5A4F>−{Money(Salaries(-e.R))} em 2 meses</color>" : $"<color=#FF5A4F>−{Money(Salaries(-e.R))} in 2 months</color>");
        if (e.D > 0) notes.Add(pt ? $"<color=#FF5A4F>−{Money(Salaries(e.D))} no dia 1º</color>" : $"<color=#FF5A4F>−{Money(Salaries(e.D))} on the 1st</color>");
        if (e.M != 0) notes.Add(pt ? $"<color={(e.M > 0 ? "#4CD964" : "#FF5A4F")}>moral de {{player}} {e.M:+0;−0}%</color>" : $"<color={(e.M > 0 ? "#4CD964" : "#FF5A4F")}>{{player}}'s morale {e.M:+0;−0}%</color>");
        if (e.S > 0) notes.Add(pt ? $"<color=#4CD964>clube +{Money((int)Math.Round(e.S * ClubMonthly()))}/mês por 12 meses · Fraud Watch +5/mês</color>" : $"<color=#4CD964>club +{Money((int)Math.Round(e.S * ClubMonthly()))}/month for 12 months · Fraud Watch +5/month</color>");
        return Fx(pt, wallet: Salaries(e.W), health: e.H, board: e.B, org: Salaries(e.O), bills: e.C, team: e.T, integrity: e.I, fraud: e.F,
            note: notes.Count > 0 ? string.Join("   ·   ", notes) : null);
    }

    static string OptionText(string fx, bool pt)
    {
        var q = fx.IndexOf('?');
        if (q < 0) return EffectText(ParseEffect(fx, out _)!, pt);
        var common = fx[..q].Trim();
        var branches = Branches(fx[q..], out var odds);
        var a = ParseEffect(branches[0], out _)!;
        var b = ParseEffect(branches.Length > 1 ? branches[1] : "", out _)!;
        var head = common.Length > 0 ? EffectText(ParseEffect(common, out _)!, pt) + "   ·   " : "";
        return $"{head}<color=#FFC24D>{odds:P0}:</color> {EffectText(a, pt)}     <color=#FFC24D>{1 - odds:P0}:</color> {EffectText(b, pt)}";
    }

    static void ApplyEffect(Effect e, string text)
    {
        Note(Salaries(e.W), text);
        Heal(e.H);
        if (e.B != 0) CeoCareer.Nudge(e.B, text);
        if (e.O < 0) BankLoans.TakeFromOrg(Salaries(-e.O), text, FinanceType.WAGE);
        if (e.O > 0) BankLoans.GiveToOrg(Salaries(e.O), text, FinanceType.SPONSOR);
        if (e.C != 0) _billsExtra = Math.Clamp(_billsExtra + e.C, 0, 150);
        if (e.T != 0)
        {
            _tempPower = 1f + e.T / 100f;
            _tempPowerUntil = Today.AddDays(7);
        }
        if (e.L != 0) _life = Math.Clamp(_life + e.L, 0, 2);
        if (e.R != 0) _receivables.Add((Today.AddDays(60), Salaries(e.R), text));
        if (e.D > 0) _receivables.Add((Today.AddDays(1), -Salaries(e.D), text));
        if (e.I != 0) Integrity_(e.I);
        if (e.F != 0) Suspicion(e.F);
        if (e.S > 0) StartDeal(e.S, text, e.Set);
        foreach (var f in e.Set) _flags.Add(f);
        foreach (var f in e.Clear)
        {
            _flags.Remove(f);
            if (f.StartsWith("biz_")) _owned.RemoveAll(o => "biz_" + o.Id == f); // the event sold it
            if (f.StartsWith("shady_")) EndDeals(f); // the era's collapse ends the money
        }
    }

    // ------------------------------------------------------------------ conditions

    static readonly Regex CondRx = new(@"^([a-z]+)(<=|>=|<|>|=)(-?\d+(?:\.\d+)?)$", RegexOptions.Compiled);
    static readonly string[] CondKeys = { "h", "w", "life", "hours", "conf", "bills", "m", "sal", "int", "fw" };

    static bool ValidCondition(string c)
    {
        var m = CondRx.Match(c);
        if (m.Success) return CondKeys.Contains(m.Groups[1].Value);
        return Regex.IsMatch(c, @"^!?[a-z_0-9]+$");
    }

    static bool Holds(string c, DataTeam team, DateTime today)
    {
        var m = CondRx.Match(c);
        if (!m.Success)
        {
            var not = c.StartsWith("!");
            var word = not ? c[1..] : c;
            if (IsPlayerWord(word)) return true; // checked together, for one player, in Fits
            var value = word switch
            {
                "squad" => team.MainSquad != null && team.MainSquad.Count >= 2,
                "loan" => BankLoans.HasLoan,
                "behind" => BankLoans.Behind,
                "business" => _owned.Count > 0,
                _ => _flags.Contains(word),
            };
            return value != not;
        }
        double left = m.Groups[1].Value switch
        {
            "h" => _health,
            "w" => _baseSalary > 0 ? (double)_wallet / _baseSalary : 0,
            "life" => _life,
            "hours" => _hours,
            "conf" => CeoCareer.Confidence,
            "bills" => _billsExtra,
            "m" => today.Month,
            "int" => _integrity,
            "fw" => _fraud,
            _ => _salaryLevel,
        };
        var right = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        return m.Groups[2].Value switch
        {
            "<" => left < right,
            "<=" => left <= right,
            ">" => left > right,
            ">=" => left >= right,
            _ => Math.Abs(left - right) < 0.0001,
        };
    }

    // ------------------------------------------------------------------ the weekly draw

    static bool Fits(LifeEvent e, DataTeam team, DateTime today)
    {
        if (today.Year < e.From || today.Year > e.To) return false;
        if (_recent.TryGetValue("ev:" + e.Id, out var last) && (e.Repeat <= 0 || (today - last).Days < e.Repeat * 365)) return false;
        if (e.NeedsSquad && (team.MainSquad == null || team.MainSquad.Count < 2)) return false;
        if (!e.Conditions.All(c => Holds(c, team, today))) return false;
        return !HasPlayerWords(e) || Candidates(e.Conditions, team).Count > 0;
    }

    static bool DrawCatalogEvent(DataTeam team, DateTime today)
    {
        var pool = Catalog.Where(e => Fits(e, team, today)).ToList();
        if (pool.Count == 0) return false;
        double Weight(LifeEvent e)
        {
            var w = e.Weight;
            var span = e.To - e.From;
            if (span <= 1) w *= 4; else if (span <= 7) w *= 2.5; // what only this time has comes first
            if (_lastKinds.Contains(e.Kicker)) w *= 0.2;
            return w;
        }
        var total = pool.Sum(Weight);
        var roll = _rng.NextDouble() * total;
        var pick = pool[^1];
        foreach (var e in pool)
        {
            roll -= Weight(e);
            if (roll <= 0) { pick = e; break; }
        }
        var bound = Bind(pick, team);
        if (bound == null) return false;
        Ask(new Decision { Id = "ev:" + pick.Id, Text = bound, Date = today });
        _lastKinds.Add(pick.Kicker);
        if (_lastKinds.Count > 3) _lastKinds.RemoveAt(0);
        Plugin.Log.LogInfo($"[Lifestyle] life event: {pick.Id} ({pick.Kicker}, {pool.Count} fitting today)");
        return true;
    }

    /// Picks the names an event talks about, once, so they stay the same on screen and after a save.
    static string? Bind(LifeEvent e, DataTeam team)
    {
        var parts = new List<string> { $"team={team.Name}" };
        if (e.NeedsSquad)
        {
            var five = new List<string>();
            var squad = team.MainSquad;
            for (var i = 0; squad != null && i < squad.Count; i++)
                if (!string.IsNullOrEmpty(DataPlayers.Get(squad[i])?.Nick)) five.Add(squad[i]);
            if (five.Count < 2) return null;
            // An event about a story, a debt or an old loyalty is about the player who has it.
            var pool = HasPlayerWords(e) ? Candidates(e.Conditions, team) : five;
            if (pool.Count == 0) return null;
            var a = pool[_rng.Next(pool.Count)];
            var others = five.Where(x => x != a).ToList();
            var b = others[_rng.Next(others.Count)];
            parts.Add($"player={DataPlayers.Get(a)!.Nick}");
            parts.Add($"player2={DataPlayers.Get(b)!.Nick}");
            parts.Add($"pid={a}");
        }
        if (e.NeedsRival)
        {
            var rival = Rival(team);
            if (rival == null) return null;
            parts.Add($"rival={rival}");
        }
        return string.Join("\n", parts);
    }

    static string? Rival(DataTeam team)
    {
        var mine = Math.Min(Vrs.WorldRank(team), 300);
        var teams = DataTeams.List;
        var n = teams.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTeam>>().Count;
        var near = new List<string>();
        var any = new List<string>();
        for (var tries = 0; tries < 80 && n > 1; tries++)
        {
            var t = teams[_rng.Next(n)];
            if (t == null || t.IsDisbanded || t.IsAcademy || t.Id == team.Id || t.MainSquad == null || t.MainSquad.Count < 5) continue;
            any.Add(t.Name);
            if (Math.Abs(Vrs.WorldRank(t) - mine) <= 25) near.Add(t.Name);
            if (near.Count >= 3) break;
        }
        var from = near.Count > 0 ? near : any;
        return from.Count > 0 ? from[_rng.Next(from.Count)] : null;
    }

    static readonly Regex MoneyRx = new(@"\{s:(-?\d+(?:\.\d+)?)\}", RegexOptions.Compiled);

    static bool HasPlayerWords(LifeEvent e) => e.Conditions.Any(c => IsPlayerWord(c.TrimStart('!')));

    static string Field(Decision d, string key)
    {
        foreach (var line in d.Text.Split('\n'))
            if (line.StartsWith(key + "=")) return line[(key.Length + 1)..];
        return "";
    }

    static string Fill(string text, Decision d)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('{')) return text;
        text = MoneyRx.Replace(text, m => Money(Salaries(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))));
        foreach (var line in d.Text.Split('\n'))
        {
            var eq = line.IndexOf('=');
            if (eq > 0) text = text.Replace("{" + line[..eq] + "}", line[(eq + 1)..]);
        }
        return text.Replace("{year}", d.Date.Year.ToString());
    }

    static string KindName(string k, bool pt) => k switch
    {
        "family" => pt ? "FAMÍLIA" : "FAMILY",
        "love" => pt ? "AMOR" : "LOVE",
        "health" => pt ? "SAÚDE" : "HEALTH",
        "money" => pt ? "DINHEIRO" : "MONEY",
        "home" => pt ? "CASA" : "HOME",
        "scene" => pt ? "A CENA" : "THE SCENE",
        "media" => pt ? "MÍDIA" : "MEDIA",
        "squad" => pt ? "ELENCO" : "SQUAD",
        "temptation" => pt ? "TENTAÇÃO" : "TEMPTATION",
        "tech" => pt ? "TECNOLOGIA" : "TECH",
        "travel" => pt ? "VIAGEM" : "TRAVEL",
        "friends" => pt ? "AMIGOS" : "FRIENDS",
        "community" => pt ? "COMUNIDADE" : "COMMUNITY",
        "ethics" => pt ? "ÉTICA" : "ETHICS",
        "career" => pt ? "CARREIRA" : "CAREER",
        "mishap" => pt ? "IMPREVISTO" : "MISHAP",
        "world" => pt ? "O MUNDO" : "THE WORLD",
        "pet" => pt ? "BICHO DE ESTIMAÇÃO" : "PET",
        "season" => pt ? "ÉPOCA DO ANO" : "TIME OF YEAR",
        _ => pt ? "VIDA" : "LIFE",
    };

    static Def? DefineCatalog(Decision d, bool pt)
    {
        var e = Catalog.FirstOrDefault(x => "ev:" + x.Id == d.Id);
        if (e == null) return null;
        var lang = pt ? 0 : 1;
        var title = Fill(e.Title[lang], d);
        var options = e.Options.Select(o =>
        {
            var label = Fill(o.Label[lang], d);
            return new Option(label, Fill(OptionText(o.Effects, pt), d), () =>
            {
                var branches = Branches(o.Effects, out var odds);
                var lucky = branches.Length == 1 || _rng.NextDouble() < odds;
                var effect = ParseEffect(lucky ? branches[0] : branches.Length > 1 ? branches[1] : "", out _)!;
                ApplyEffect(effect, title);
                if (effect.M != 0 && Field(d, "pid") is { Length: > 0 } pid) Morale(DataPlayers.Get(pid), effect.M);
                var custom = o.Result != null ? Fill(o.Result[lang], d) : null;
                if (custom != null && custom.Contains('|')) custom = lucky ? custom[..custom.IndexOf('|')] : custom[(custom.IndexOf('|') + 1)..];
                if (branches.Length == 1) return string.IsNullOrWhiteSpace(custom) ? null : custom;
                var head = !string.IsNullOrWhiteSpace(custom) ? custom : lucky ? (pt ? "Deu certo." : "It worked out.") : (pt ? "Não deu certo." : "It didn't work out.");
                return $"{head}\n<size=18>{Fill(EffectText(effect, pt), d)}</size>";
            });
        }).ToList();
        return new Def(KindName(e.Kicker, pt), title, Fill(e.Body[lang], d), options);
    }

    static void LoadFlags(JsonObject o)
    {
        _flags.Clear();
        _lastKinds.Clear();
        if (o["flags"] is JsonArray flags)
            foreach (var f in flags) if (f?.GetValue<string>() is { Length: > 0 } s) _flags.Add(s);
    }

    static JsonArray SaveFlags() => new(_flags.Select(f => (JsonNode)f).ToArray());
}
