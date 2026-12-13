using System.Text.Json.Nodes;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.StoryMode;

/// Historical Events and Game Updates happening in a Story Mode career (ADR 0005, 0007), from
/// data/game_updates.json; after the last year of history, invented ones in the same spirit.
///
/// Each one arrives as news on its date, and its effects play:
///   * map_pool:   the competitive pool changes (the game's yearly random rotation waits until
///                 history runs out, then takes over);
///   * map_rework: every player's familiarity with the map drops;
///   * weights:    an attribute counts more or less in match strength, from then on (patches);
///   * form_shock: a new game version unsettles players for two months, some more than others,
///                 a few not at all;
///   * prize_scale: events the archive has no prize for pay more or less while it lasts.
/// Everything but the news follows from the date alone, so a loaded save is in the right state.
internal static class StoryHistory
{
    sealed record Entry(string Date, string Title, string Detail, JsonObject Effects, bool Invented);

    static List<Entry>? _real;
    static readonly Dictionary<int, List<Entry>> _invented = new();
    static string? _lastNews;
    static DateTime _lastDay;

    /// The last year history has data for; later years get invented events.
    const int LastHistoryYear = 2026;

    static List<Entry> Real
    {
        get
        {
            if (_real != null) return _real;
            _real = new();
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(Path.Combine(Eras.DataDir, "game_updates.json")));
                foreach (var n in root?["entries"] as JsonArray ?? new JsonArray())
                {
                    if (n is not JsonObject o || o["date"]?.GetValue<string>() is not { } date) continue;
                    _real.Add(new Entry(date, o["title"]?.GetValue<string>() ?? "", o["detail"]?.GetValue<string>() ?? "",
                                        o["effects"] as JsonObject ?? new JsonObject(), false));
                }
                _real.Sort((a, b) => string.CompareOrdinal(a.Date, b.Date));
                StartPool = (root?["start_pool"] as JsonObject)?.FirstOrDefault().Value as JsonArray is { } pool
                    ? pool.Select(m => m!.GetValue<string>()).ToList()
                    : new List<string> { "Dust", "Inferno", "Nuke", "Train" };
            }
            catch (Exception e) { Plugin.Log.LogError($"[StoryHistory] could not read game_updates.json: {e.Message}"); }
            return _real;
        }
    }

    static List<string> StartPool = new();

    /// Every entry up to and including a date, real and invented, in order.
    static IEnumerable<Entry> Until(string day)
    {
        foreach (var e in Real)
        {
            if (string.CompareOrdinal(e.Date, day) > 0) yield break;
            yield return e;
        }
        for (var y = LastHistoryYear + 1; y <= int.Parse(day[..4]); y++)
            foreach (var e in Invented(y))
                if (string.CompareOrdinal(e.Date, day) <= 0) yield return e;
    }

    public static void Apply(Harmony harmony)
    {
        Sidecar.Register(new Section());
        harmony.PatchAll(typeof(StoryHistory));
        MatchPower.Register("StoryHistory", Contribute);
        MatchPower.Apply(harmony);
    }

    static string Today()
    {
        var d = GlobalValues.CurrentDate;
        return $"{d.Year:0000}-{d.Month:00}-{d.Day:00}";
    }

    static bool Pt => (UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale?.Identifier.Code ?? "en").StartsWith("pt");

    // ---------------------------------------------------------------- the day

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void NextDay()
    {
        if (StoryStart.CareerStart == null) return;
        try
        {
            var today = Today();
            var d = DateTime.Parse(today);
            if (d == _lastDay) return;
            _lastDay = d;
            _cache = null;
            if (_lastNews == null) Begin();
            var last = _lastNews ?? today;
            foreach (var e in Until(today))
            {
                if (string.CompareOrdinal(e.Date, last) <= 0) continue;
                Happen(e);
            }
            _lastNews = today;
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryHistory] {e}"); }
    }

    static void Happen(Entry e)
    {
        Plugin.Log.LogInfo($"[StoryHistory] {e.Date}: {e.Title} {e.Effects.ToJsonString()}");
        var fx = e.Effects;
        if (fx["map_rework"] is JsonArray rework)
            foreach (var m in rework)
                if (Enum.TryParse<MapType>(m?.GetValue<string>(), out var map)) Features.MapFamiliarity.Rework(map, 0.6f);
        if (fx["map_pool"] is JsonObject && int.Parse(e.Date[..4]) <= LastHistoryYear)
        {
            var old = GlobalValues.MapPool;
            SetPool(PoolAt(e.Date));
            News(e, new MapPoolContent(GlobalValues.MapPool, old));
            return;
        }
        News(e, new AcknowledgementContent());
    }

    static void News(Entry e, EmailContent content)
    {
        try
        {
            var subject = e.Title;
            var body = string.IsNullOrEmpty(e.Detail) ? e.Title : e.Detail;
            var email = new DataEmail(EmailAuthorFactory.CreateNews(), true, content);
            email = DataEmailBuilder.WithSubject(email, subject);
            email = DataEmailBuilder.WithBodyBeforeContent(email, body + Effects(e.Effects));
            DataEmails.Add(email);
            Headlines.Push(Kicker(e.Effects), subject, body + Effects(e.Effects));
        }
        catch (Exception x) { Plugin.Log.LogWarning($"[StoryHistory] news '{e.Title}': {x.Message}"); }
    }

    static string Kicker(JsonObject fx)
    {
        var pt = Pt;
        if (fx["version"] != null) return pt ? "NOVA VERSÃO DO JOGO" : "NEW GAME VERSION";
        if (fx["map_pool"] != null || fx["map_rework"] != null) return pt ? "MAPAS" : "MAPS";
        if (fx["weights"] != null) return pt ? "ATUALIZAÇÃO DO JOGO" : "GAME UPDATE";
        if (fx["prize_scale"] != null) return pt ? "ECONOMIA" : "ECONOMY";
        return pt ? "A CENA" : "THE SCENE";
    }

    /// What the event changes, in a line the player can act on.
    static string Effects(JsonObject fx)
    {
        var pt = Pt;
        var parts = new List<string>();
        if (fx["version"]?.GetValue<string>() is { } v) parts.Add(pt ? $"O cenário passa a jogar {v}." : $"The scene now plays {v}.");
        if (fx["form_shock"] != null) parts.Add(pt ? "Os jogadores levam cerca de dois meses para se adaptar, uns mais que outros." : "Players need about two months to adapt, some more than others.");
        if (fx["weights"] is JsonObject w)
            parts.Add(string.Join(" ", w.Select(kv =>
            {
                var f = kv.Value!.GetValue<double>();
                var up = f > 1;
                return pt ? $"{kv.Key} passa a pesar {(up ? "mais" : "menos")} ({(f - 1) * 100:+0.#;-0.#}%)."
                          : $"{kv.Key} counts {(up ? "more" : "less")} ({(f - 1) * 100:+0.#;-0.#}%).";
            })));
        if (fx["map_rework"] is JsonArray r)
            parts.Add(pt ? $"Mapas alterados: {string.Join(", ", r)}. A familiaridade de todos com eles cai."
                         : $"Changed maps: {string.Join(", ", r)}. Everyone's familiarity with them drops.");
        if (fx["prize_scale"]?.GetValue<double>() is { } p)
            parts.Add(pt ? $"Premiações {(p > 1 ? "sobem" : "caem")} {Math.Abs(p - 1) * 100:0}%{(fx["until"] != null ? " por um tempo" : "")}."
                         : $"Prize money {(p > 1 ? "rises" : "falls")} {Math.Abs(p - 1) * 100:0}%{(fx["until"] != null ? " for a while" : "")}.");
        return parts.Count == 0 ? "" : "\n\n" + string.Join(" ", parts);
    }

    // ---------------------------------------------------------------- state from the date

    /// The competitive map pool on a date: the first pool of history, then each change.
    static List<MapType> PoolAt(string day)
    {
        _ = Real;
        var pool = new List<string>(StartPool);
        foreach (var e in Until(day))
        {
            if (e.Effects["map_pool"] is not JsonObject mp) continue;
            if (mp["set"] is JsonArray set) pool = set.Select(m => m!.GetValue<string>()).ToList();
            foreach (var m in mp["remove"] as JsonArray ?? new JsonArray()) pool.Remove(m!.GetValue<string>());
            foreach (var m in mp["add"] as JsonArray ?? new JsonArray())
                if (!pool.Contains(m!.GetValue<string>())) pool.Add(m!.GetValue<string>());
        }
        return pool.Select(m => Enum.TryParse<MapType>(m, out var t) ? (MapType?)t : null).Where(t => t != null).Select(t => t!.Value).ToList();
    }

    static void SetPool(List<MapType> pool)
    {
        if (pool.Count == 0) return;
        var arr = new Il2CppStructArray<MapType>(pool.Count);
        for (var i = 0; i < pool.Count; i++) arr[i] = pool[i];
        GlobalValues.MapPool = arr;
    }

    /// Until history runs out, the pool is history's, not the game's yearly draw.
    [HarmonyPatch(typeof(TournamentEngine), nameof(TournamentEngine.CreateNewMapPool)), HarmonyPrefix]
    static bool KeepHistoryPool()
    {
        if (StoryStart.CareerStart == null || GlobalValues.CurrentDate.Year > LastHistoryYear) return true;
        Plugin.Log.LogInfo("[StoryHistory] the game's yearly map pool draw waits: history sets the pool");
        return false;
    }

    sealed record State(Dictionary<AttributeType, float> Weights, List<(DateTime Date, float Shock)> Shocks, float PrizeScale);

    static State? _cache;

    static State Now()
    {
        if (_cache != null) return _cache;
        var today = Today();
        var now = DateTime.Parse(today);
        var weights = new Dictionary<AttributeType, float>();
        var shocks = new List<(DateTime, float)>();
        var prize = 1f;
        foreach (var e in Until(today))
        {
            var fx = e.Effects;
            if (fx["weights"] is JsonObject w)
                foreach (var (k, v) in w)
                    if (Attribute(k) is { } a) weights[a] = (weights.TryGetValue(a, out var f) ? f : 1f) * (float)v!.GetValue<double>();
            if (fx["form_shock"]?.GetValue<double>() is { } s) shocks.Add((DateTime.Parse(e.Date), (float)s));
            if (fx["prize_scale"]?.GetValue<double>() is { } p &&
                (fx["until"]?.GetValue<string>() is not { } until || string.CompareOrdinal(today, until) <= 0))
                prize *= (float)p;
        }
        shocks.RemoveAll(x => (now - x.Item1).TotalDays > ShockDays);
        return _cache = new State(weights, shocks, prize);
    }

    const double ShockDays = 60;

    static AttributeType? Attribute(string name) => name switch
    {
        "AWP" => AttributeType.Awp,
        "Rifle" => AttributeType.Rifle,
        "Pistol" => AttributeType.Pistol,
        "Reaction" => AttributeType.Reaction,
        "Grenades" => AttributeType.Grenades,
        "Teamwork" => AttributeType.Teamwork,
        "Tactic" => AttributeType.Tactic,
        "Clutch" => AttributeType.Clutch,
        "Creativity" => AttributeType.Creativity,
        _ => null,
    };

    static readonly AttributeType[] Ability =
    {
        AttributeType.Awp, AttributeType.Rifle, AttributeType.Pistol, AttributeType.Reaction, AttributeType.Grenades,
        AttributeType.Teamwork, AttributeType.Tactic, AttributeType.Clutch, AttributeType.Creativity,
    };

    /// Match strength under the patches of the day and the shock of a new version.
    static IReadOnlyDictionary<string, float>? Contribute(DataMatch match, DataTeam team)
    {
        if (StoryStart.CareerStart == null) return null;
        var state = Now();
        if (state.Weights.Count == 0 && state.Shocks.Count == 0) return null;
        var squad = team.MainSquad;
        if (squad == null) return null;
        var now = DateTime.Parse(Today());
        var result = new Dictionary<string, float>();
        for (var i = 0; i < squad.Count; i++)
        {
            var p = DataPlayers.Get(squad[i]);
            if (p == null) continue;
            var factor = 1f;
            if (state.Weights.Count > 0)
            {
                float sum = 0, weighted = 0;
                foreach (var a in Ability)
                {
                    var v = p.Attributes.GetValue(a);
                    sum += v;
                    weighted += v * (state.Weights.TryGetValue(a, out var w) ? w : 1f);
                }
                if (sum > 0) factor *= weighted / sum;
            }
            foreach (var (date, shock) in state.Shocks)
            {
                // How hard this player takes the change: most lose a little, a few gain.
                var roll = (Math.Abs(HashCode.Combine(p.Id, date.Year)) % 1000) / 1000f * 1.4f - 0.3f;
                var fade = 1f - (float)((now - date).TotalDays / ShockDays);
                factor *= 1f - 0.08f * shock * roll * fade;
            }
            if (Math.Abs(factor - 1f) > 0.0001f) result[p.Id] = factor;
        }
        return result.Count == 0 ? null : result;
    }

    /// Events the archive has no prize for are priced by the game: history scales them (this runs
    /// before StoryCalendar puts the real prize in, which then wins).
    [HarmonyPatch(typeof(DataTournament), nameof(DataTournament.Setup)), HarmonyPrefix, HarmonyPriority(Priority.High)]
    static void ScalePrize(ref int prizeFund)
    {
        if (StoryStart.CareerStart == null) return;
        var s = Now().PrizeScale;
        if (Math.Abs(s - 1f) > 0.001f) prizeFund = (int)(prizeFund * s);
    }

    // ---------------------------------------------------------------- after history

    /// The invented events of a year after history: one to three, the same kinds as history's,
    /// drawn the same way every time the year is asked for (seeded by the career and the year).
    /// Every 10 to 15 years, a new version of the game turns the scene upside down.
    static List<Entry> Invented(int year)
    {
        if (_invented.TryGetValue(year, out var list)) return list;
        list = new List<Entry>();
        var seed = HashCode.Combine(StoryStart.CareerStart ?? "", year);
        var rnd = new Random(seed);
        var pt = Pt;
        var maps = Enum.GetValues<MapType>();
        string Date(int monthFrom, int monthTo) => new DateTime(year, rnd.Next(monthFrom, monthTo + 1), rnd.Next(1, 28)).ToString("yyyy-MM-dd");

        if (IsNewVersionYear(year))
        {
            var n = VersionNumber(year);
            var rework = new JsonArray(maps.Select(m => (JsonNode)m.ToString()).ToArray());
            var fx = new JsonObject
            {
                ["version"] = $"Counter-Strike {n}",
                ["form_shock"] = 0.5,
                ["weights"] = new JsonObject { [Pick(rnd, "Grenades", "Teamwork", "Tactic")] = 1.04, [Pick(rnd, "Reaction", "AWP", "Pistol")] = 0.97 },
                ["map_rework"] = rework,
            };
            list.Add(new Entry(Date(6, 10), pt ? $"Counter-Strike {n} é lançado" : $"Counter-Strike {n} is released",
                pt ? "Uma nova versão do jogo substitui a anterior em todo o circuito: novo motor, nova movimentação, mapas refeitos."
                   : "A new version of the game replaces the old one across the circuit: new engine, new movement, remade maps.", fx, true));
        }
        var count = rnd.Next(1, 4);
        for (var i = 0; i < count; i++)
        {
            switch (rnd.Next(4))
            {
                case 0:
                {
                    var attr = Pick(rnd, "AWP", "Rifle", "Pistol", "Grenades", "Reaction");
                    var f = Math.Round(1 + (rnd.NextDouble() * 0.08 - 0.04), 2);
                    if (Math.Abs(f - 1) < 0.01) f = 1.02;
                    list.Add(new Entry(Date(1, 12), pt ? $"Grande patch de balanceamento: {attr} {(f > 1 ? "fortalecido" : "enfraquecido")}" : $"Major balance patch: {attr} {(f > 1 ? "buffed" : "nerfed")}",
                        pt ? "A Valve publica uma atualização que muda o equilíbrio das armas e do jogo." : "Valve ships an update that shifts the balance of weapons and play.",
                        new JsonObject { ["weights"] = new JsonObject { [attr] = f } }, true));
                    break;
                }
                case 1:
                {
                    var m = maps[rnd.Next(maps.Length)];
                    list.Add(new Entry(Date(1, 12), pt ? $"{m} é refeito" : $"{m} gets a rework",
                        pt ? "O mapa muda de visual e de layout; as equipes vão ter de reaprender o mapa." : "The map changes look and layout; teams will have to learn it again.",
                        new JsonObject { ["map_rework"] = new JsonArray(m.ToString()) }, true));
                    break;
                }
                case 2:
                {
                    var boom = rnd.NextDouble() < 0.55;
                    var p = boom ? 1 + 0.05 + rnd.NextDouble() * 0.15 : 1 - 0.05 - rnd.NextDouble() * 0.15;
                    var until = new DateTime(year + rnd.Next(1, 3), 12, 31).ToString("yyyy-MM-dd");
                    list.Add(new Entry(Date(1, 12),
                        boom ? (pt ? "Novo investimento entra no cenário" : "New money enters the scene") : (pt ? "Crise de patrocínio no cenário" : "Sponsorship crisis hits the scene"),
                        boom ? (pt ? "Uma onda de patrocinadores e direitos de transmissão aumenta as premiações." : "A wave of sponsors and broadcast deals raises prize pools.")
                             : (pt ? "Patrocinadores saem e organizadores cortam premiações." : "Sponsors pull out and organizers cut prize pools."),
                        new JsonObject { ["prize_scale"] = Math.Round(p, 2), ["until"] = until }, true));
                    break;
                }
                default:
                {
                    list.Add(new Entry(Date(1, 12), pt ? "Atualização de movimentação e netcode" : "Movement and netcode update",
                        pt ? "Uma atualização grande muda a sensação do jogo; os jogadores precisam de um tempo para se acostumar." : "A big update changes how the game feels; players need some time to get used to it.",
                        new JsonObject { ["form_shock"] = Math.Round(0.1 + rnd.NextDouble() * 0.15, 2) }, true));
                    break;
                }
            }
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Date, b.Date));
        _invented[year] = list;
        return list;
    }

    static string Pick(Random rnd, params string[] options) => options[rnd.Next(options.Length)];

    /// New versions after CS2 (2023): every 10 to 15 years, the same years for a given career.
    static bool IsNewVersionYear(int year) => VersionYears().Contains(year);

    static int VersionNumber(int year) => 3 + VersionYears().TakeWhile(y => y < year).Count();

    static List<int>? _versionYears;

    static List<int> VersionYears()
    {
        if (_versionYears != null) return _versionYears;
        var rnd = new Random(HashCode.Combine(StoryStart.CareerStart ?? "", "versions"));
        var years = new List<int>();
        for (var y = 2023 + rnd.Next(10, 16); y < 2300; y += rnd.Next(10, 16))
            if (y > LastHistoryYear) years.Add(y);
        return _versionYears = years;
    }

    /// The game version on a date after history (the Era panel), or null within history.
    internal static string? InventedVersionAt(DateTime date)
    {
        if (date.Year <= LastHistoryYear || StoryStart.CareerStart == null) return null;
        string? version = null;
        foreach (var y in VersionYears())
        {
            if (y > date.Year) break;
            var e = Invented(y).FirstOrDefault(x => x.Effects["version"] != null);
            if (e != null && string.CompareOrdinal(e.Date, date.ToString("yyyy-MM-dd")) <= 0) version = e.Effects["version"]!.GetValue<string>();
        }
        return version;
    }

    // ---------------------------------------------------------------- saved state

    /// A career opened or just started: the pool of its date; what happened before today (or
    /// before the Start Date) is the world it began in, not news.
    static void Begin()
    {
        try
        {
            var today = Today();
            _lastNews ??= string.CompareOrdinal(today, StoryStart.CareerStart!) > 0 ? today : StoryStart.CareerStart;
            if (int.Parse(today[..4]) <= LastHistoryYear) SetPool(PoolAt(today));
            Plugin.Log.LogInfo($"[StoryHistory] map pool {string.Join(", ", PoolAt(today))}; news after {_lastNews}");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryHistory] begin: {e.Message}"); }
    }

    sealed class Section : Sidecar.ISection
    {
        public string Name => "history";

        public void Load(JsonNode? data)
        {
            _invented.Clear();
            _versionYears = null;
            _cache = null;
            _lastDay = default;
            _lastNews = (data as JsonObject)?["news"]?.GetValue<string>();
            if (StoryStart.CareerStart != null) Begin();
        }

        public JsonNode? Save() => StoryStart.CareerStart == null || _lastNews == null ? null : new JsonObject { ["news"] = _lastNews };
    }
}
