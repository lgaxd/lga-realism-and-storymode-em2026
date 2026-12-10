using System.Text.Json.Nodes;
using HarmonyLib;
using Il2CppInterop.Runtime;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.Features;

/// Spoken languages. Every player speaks his country's language(s) natively, and English (and,
/// across the former Soviet Union, Russian) as well as his country's players usually do, give or
/// take a little for each player. Close languages are partly understood (Swedish and Norwegian,
/// Czech and Slovak, Spanish and Portuguese...).
///
/// Language Cohesion (the game's own measure of how well a lineup communicates, which counts in
/// every match's odds and shows on the squad screen) comes from these: each pair of the lineup
/// talks in the language both know best, and how well the weaker of the two speaks it is what
/// the pair gets; time together at the club adds the rest of the game's tenure effect, as a
/// smaller part. Its weight in the odds is raised (LanguageCohesionWeight).
///
/// Players learn: in a lineup with a core of three or more native speakers of one language, the
/// others learn it week by week (young players faster), to fluency in a year and a half or so;
/// a lineup without a core improves its common language slowly. The AI's clubs, choosing between
/// comparable players, take the one who speaks the language of their core, or of their country.
public static class Languages
{
    // ------------------------------------------------------------------ the world's languages

    static readonly Dictionary<string, (string En, string Pt)> Names = new()
    {
        ["en"] = ("English", "Inglês"), ["pt"] = ("Portuguese", "Português"), ["es"] = ("Spanish", "Espanhol"),
        ["ru"] = ("Russian", "Russo"), ["uk"] = ("Ukrainian", "Ucraniano"), ["be"] = ("Belarusian", "Bielorrusso"),
        ["de"] = ("German", "Alemão"), ["fr"] = ("French", "Francês"), ["sv"] = ("Swedish", "Sueco"),
        ["da"] = ("Danish", "Dinamarquês"), ["no"] = ("Norwegian", "Norueguês"), ["fi"] = ("Finnish", "Finlandês"),
        ["is"] = ("Icelandic", "Islandês"), ["fo"] = ("Faroese", "Feroês"), ["pl"] = ("Polish", "Polonês"),
        ["cs"] = ("Czech", "Tcheco"), ["sk"] = ("Slovak", "Eslovaco"), ["sh"] = ("Serbo-Croatian", "Servo-croata"),
        ["sl"] = ("Slovene", "Esloveno"), ["mk"] = ("Macedonian", "Macedônio"), ["bg"] = ("Bulgarian", "Búlgaro"),
        ["ro"] = ("Romanian", "Romeno"), ["hu"] = ("Hungarian", "Húngaro"), ["el"] = ("Greek", "Grego"),
        ["sq"] = ("Albanian", "Albanês"), ["tr"] = ("Turkish", "Turco"), ["az"] = ("Azerbaijani", "Azerbaijano"),
        ["ka"] = ("Georgian", "Georgiano"), ["hy"] = ("Armenian", "Armênio"), ["kk"] = ("Kazakh", "Cazaque"),
        ["uz"] = ("Uzbek", "Uzbeque"), ["ky"] = ("Kyrgyz", "Quirguiz"), ["tg"] = ("Tajik", "Tadjique"),
        ["tk"] = ("Turkmen", "Turcomeno"), ["mn"] = ("Mongolian", "Mongol"), ["lt"] = ("Lithuanian", "Lituano"),
        ["lv"] = ("Latvian", "Letão"), ["et"] = ("Estonian", "Estoniano"), ["nl"] = ("Dutch", "Holandês"),
        ["it"] = ("Italian", "Italiano"), ["mt"] = ("Maltese", "Maltês"), ["he"] = ("Hebrew", "Hebraico"),
        ["ar"] = ("Arabic", "Árabe"), ["fa"] = ("Persian", "Persa"), ["hi"] = ("Hindi", "Hindi"),
        ["ur"] = ("Urdu", "Urdu"), ["bn"] = ("Bengali", "Bengali"), ["zh"] = ("Chinese", "Chinês"),
        ["ko"] = ("Korean", "Coreano"), ["ja"] = ("Japanese", "Japonês"), ["vi"] = ("Vietnamese", "Vietnamita"),
        ["th"] = ("Thai", "Tailandês"), ["ms"] = ("Malay", "Malaio"), ["id"] = ("Indonesian", "Indonésio"),
        ["tl"] = ("Filipino", "Filipino"), ["km"] = ("Khmer", "Khmer"), ["lo"] = ("Lao", "Laosiano"),
        ["my"] = ("Burmese", "Birmanês"), ["ne"] = ("Nepali", "Nepalês"), ["si"] = ("Sinhala", "Cingalês"),
        ["af"] = ("Afrikaans", "Africâner"), ["sw"] = ("Swahili", "Suaíli"),
    };

    /// Country: its native languages and how well its CS players speak English (0..1).
    static readonly Dictionary<string, (string[] Native, float English)> Countries = Build();

    static Dictionary<string, (string[] Native, float English)> Build()
    {
        var d = new Dictionary<string, (string[], float)>(StringComparer.OrdinalIgnoreCase);
        void Add(float english, string langs, params string[] countries)
        {
            var native = langs.Split(',');
            foreach (var c in countries) d[c] = (native, english);
        }
        Add(1.00f, "en", "United States", "USA", "United Kingdom", "Wales", "England", "Scotland", "Australia", "New Zealand", "Ireland", "Canada", "Jamaica", "Trinidad and Tobago", "Fiji", "Solomon Islands", "Gibraltar");
        Add(0.95f, "en,af", "South Africa", "Namibia", "Zimbabwe", "Botswana");
        Add(0.90f, "en,ms,zh", "Singapore");
        Add(0.85f, "sv", "Sweden"); Add(0.85f, "no", "Norway"); Add(0.85f, "da", "Denmark"); Add(0.80f, "da,fo", "Faroe Islands", "Greenland");
        Add(0.75f, "fi", "Finland"); Add(0.85f, "nl", "Netherlands"); Add(0.80f, "is", "Iceland"); Add(0.85f, "mt,en", "Malta");
        Add(0.70f, "de", "Germany", "Austria"); Add(0.70f, "de,fr", "Switzerland"); Add(0.70f, "nl,fr", "Belgium"); Add(0.70f, "fr,de", "Luxembourg");
        Add(0.70f, "et,ru", "Estonia"); Add(0.60f, "lv,ru", "Latvia"); Add(0.60f, "lt", "Lithuania");
        Add(0.60f, "pl", "Poland"); Add(0.55f, "cs", "Czechia", "Czech Republic"); Add(0.55f, "sk", "Slovakia", "Slovak Republic");
        Add(0.50f, "hu", "Hungary"); Add(0.65f, "sl", "Slovenia"); Add(0.60f, "sh", "Croatia"); Add(0.55f, "sh", "Serbia", "Bosnia and Herzegovina", "Montenegro", "Yugoslavia");
        Add(0.55f, "mk", "North Macedonia", "Macedonia"); Add(0.55f, "sq", "Albania", "Kosovo"); Add(0.50f, "bg", "Bulgaria");
        Add(0.60f, "ro", "Romania"); Add(0.50f, "ro,ru", "Moldova"); Add(0.55f, "el", "Greece", "Cyprus");
        Add(0.65f, "pt", "Portugal"); Add(0.50f, "es", "Spain"); Add(0.45f, "it", "Italy"); Add(0.45f, "fr", "France", "Monaco");
        Add(0.70f, "he", "Israel"); Add(0.40f, "tr", "Turkey", "Türkiye");
        Add(0.35f, "ru", "Russia", "Non-representing Russia", "CIS"); Add(0.40f, "uk,ru", "Ukraine"); Add(0.30f, "be,ru", "Belarus", "Non-representing Belarus");
        Add(0.30f, "kk,ru", "Kazakhstan"); Add(0.25f, "uz,ru", "Uzbekistan"); Add(0.25f, "ky,ru", "Kyrgyzstan"); Add(0.25f, "tg,ru", "Tajikistan");
        Add(0.25f, "tk,ru", "Turkmenistan"); Add(0.40f, "az,ru", "Azerbaijan"); Add(0.45f, "ka,ru", "Georgia"); Add(0.45f, "hy,ru", "Armenia");
        Add(0.35f, "mn", "Mongolia");
        Add(0.35f, "pt", "Brazil"); Add(0.40f, "es", "Argentina", "Uruguay", "Mexico"); Add(0.35f, "es", "Chile", "Colombia", "Venezuela", "Paraguay", "Ecuador");
        Add(0.30f, "es", "Peru", "Bolivia", "Guatemala", "Honduras", "El Salvador", "Nicaragua", "Cuba", "Dominican Republic");
        Add(0.45f, "es", "Costa Rica", "Panama"); Add(0.50f, "es,en", "Puerto Rico"); Add(0.30f, "fr", "Haiti");
        Add(0.25f, "zh", "China", "Macau"); Add(0.60f, "zh,en", "Hong Kong"); Add(0.35f, "zh", "Taiwan");
        Add(0.35f, "ko", "South Korea", "Korea"); Add(0.25f, "ja", "Japan"); Add(0.35f, "vi", "Vietnam"); Add(0.30f, "th", "Thailand");
        Add(0.70f, "ms", "Malaysia", "Brunei"); Add(0.45f, "id", "Indonesia"); Add(0.75f, "tl,en", "Philippines");
        Add(0.25f, "km", "Cambodia"); Add(0.25f, "lo", "Laos"); Add(0.30f, "my", "Myanmar"); Add(0.30f, "tl", "Timor-Leste");
        Add(0.70f, "hi,en", "India"); Add(0.60f, "ur,en", "Pakistan"); Add(0.50f, "bn", "Bangladesh"); Add(0.45f, "ne", "Nepal");
        Add(0.55f, "si", "Sri Lanka"); Add(0.50f, "dv", "Maldives"); Add(0.40f, "ne", "Bhutan"); Add(0.40f, "fa", "Iran", "Afghanistan");
        Add(0.60f, "ar", "United Arab Emirates", "UAE", "Lebanon", "Bahrain", "Qatar", "Kuwait"); Add(0.55f, "ar", "Jordan", "Saudi Arabia", "Oman", "Palestine");
        Add(0.45f, "ar", "Egypt", "Iraq", "Syria", "Yemen", "Libya"); Add(0.40f, "ar,fr", "Tunisia", "Morocco", "Algeria");
        Add(0.60f, "en", "Nigeria", "Ghana", "Uganda", "Ethiopia", "Mauritius"); Add(0.60f, "sw,en", "Tanzania"); Add(0.30f, "pt", "Angola");
        Add(0.30f, "fr", "Ivory Coast");
        return d;
    }

    /// How much of language b a native speaker of a understands.
    static readonly Dictionary<(string, string), float> Close = BuildClose();

    static Dictionary<(string, string), float> BuildClose()
    {
        var d = new Dictionary<(string, string), float>();
        void Both(string a, string b, float v) { d[(a, b)] = v; d[(b, a)] = v; }
        Both("sv", "no", 0.75f); Both("da", "no", 0.75f); Both("sv", "da", 0.55f); Both("da", "fo", 0.4f); Both("is", "fo", 0.6f);
        Both("cs", "sk", 0.9f); Both("sh", "sl", 0.5f); Both("sh", "mk", 0.6f); Both("mk", "bg", 0.8f); Both("pl", "cs", 0.35f); Both("pl", "sk", 0.35f);
        Both("ru", "uk", 0.6f); Both("ru", "be", 0.7f); Both("uk", "be", 0.75f); Both("ru", "bg", 0.35f);
        Both("es", "pt", 0.45f); Both("es", "it", 0.4f); Both("pt", "it", 0.3f); Both("fr", "it", 0.25f); Both("es", "fr", 0.2f); Both("ro", "it", 0.25f);
        Both("de", "nl", 0.35f); Both("ms", "id", 0.85f); Both("tr", "az", 0.7f); Both("tr", "tk", 0.5f); Both("kk", "ky", 0.6f); Both("uz", "kk", 0.3f);
        Both("hi", "ur", 0.85f); Both("fi", "et", 0.4f);
        return d;
    }

    static string LanguageName(string code, bool pt) =>
        Names.TryGetValue(code, out var n) ? (pt ? n.Pt : n.En) : code;

    // ------------------------------------------------------------------ a player's languages

    static readonly Dictionary<string, Dictionary<string, float>> _learned = new();

    static uint Hash(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) h = (h ^ c) * 16777619u;
        h ^= h >> 13;
        h *= 0x5bd1e995u;
        h ^= h >> 15;
        return h;
    }

    static float Roll(string id, string salt) => Hash(id + "|" + salt) / (float)uint.MaxValue;

    static (string[] Native, float English) CountryOf(DataPlayer p) =>
        !string.IsNullOrEmpty(p.Country) && Countries.TryGetValue(p.Country, out var c)
            ? c
            : (new[] { string.IsNullOrEmpty(p.Country) ? "en" : "x-" + p.Country }, 0.4f);

    /// The player's spoken languages, 0..1 each.
    public static Dictionary<string, float> Of(DataPlayer p)
    {
        var (native, english) = CountryOf(p);
        var langs = new Dictionary<string, float>();
        foreach (var n in native) langs[n] = 1f;
        if (!langs.ContainsKey("en"))
            langs["en"] = Math.Clamp(english + (Roll(p.Id, "en") - 0.5f) * 0.4f, 0.05f, 0.98f);
        // Russian across the former Soviet Union: native or close to it for most players there.
        if (native.Contains("ru") && !native[0].Equals("ru")) langs["ru"] = Math.Clamp(0.85f + Roll(p.Id, "ru") * 0.15f, 0f, 1f);
        if (_learned.TryGetValue(p.Id, out var learned))
            foreach (var (l, v) in learned)
                langs[l] = Math.Clamp((langs.TryGetValue(l, out var b) ? b : 0f) + v, 0f, 1f);
        return langs;
    }

    static bool IsNative(DataPlayer p, string lang) => CountryOf(p).Native.Contains(lang);

    /// How well the player speaks or understands a language, 0..1.
    static float Level(Dictionary<string, float> langs, string lang)
    {
        var best = langs.TryGetValue(lang, out var v) ? v : 0f;
        foreach (var (l, lv) in langs)
            if (Close.TryGetValue((l, lang), out var c)) best = Math.Max(best, lv * c);
        return best;
    }

    /// The language a pair talks in, and how well the weaker of the two speaks it.
    static (string Lang, float Level) PairTalk(Dictionary<string, float> a, Dictionary<string, float> b)
    {
        var best = ("en", 0f);
        foreach (var l in a.Keys.Concat(b.Keys).Distinct())
        {
            var v = Math.Min(Level(a, l), Level(b, l));
            if (v > best.Item2) best = (l, v);
        }
        return best;
    }

    // ------------------------------------------------------------------ Language Cohesion

    const float TalkShare = 0.8f; // the rest is time together at the club (the game's tenure)

    [HarmonyPatch(typeof(LanguageCohesion), nameof(LanguageCohesion.Calculate), typeof(Il2CppSystem.Collections.Generic.IEnumerable<DataPlayer>))]
    [HarmonyPrefix]
    static bool CalculatePrefix(Il2CppSystem.Collections.Generic.IEnumerable<DataPlayer> players, ref float __result)
    {
        try
        {
            var list = ToList(players);
            if (list.Count < 2) return true;
            __result = Cohesion(list);
            return false;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[Languages] cohesion: {e}");
            return true;
        }
    }

    public static float Cohesion(IReadOnlyList<DataPlayer> list)
    {
        var langs = list.Select(Of).ToList();
        var now = GlobalValues.CurrentDate;
        var full = Math.Max(1f, LanguageCohesion.TenureFullDays);
        float sum = 0f;
        var pairs = 0;
        for (var i = 0; i < list.Count; i++)
            for (var j = i + 1; j < list.Count; j++)
            {
                var talk = PairTalk(langs[i], langs[j]).Level;
                var days = Math.Min(LanguageCohesion.DaysAtClub(list[i], now), LanguageCohesion.DaysAtClub(list[j], now));
                var tenure = Math.Clamp(days / full, 0f, 1f);
                sum += talk * (TalkShare + (1f - TalkShare) * tenure);
                pairs++;
            }
        return pairs == 0 ? 1f : sum / pairs;
    }

    static List<DataPlayer> ToList(Il2CppSystem.Collections.Generic.IEnumerable<DataPlayer> players)
    {
        var list = new List<DataPlayer>();
        if (players == null) return list;
        // Read by index: the game passes a List, and a List's enumerator, a struct, does not
        // survive the trip through the interop (it reports the list as modified).
        if (players.TryCast<Il2CppSystem.Collections.Generic.List<DataPlayer>>() is { } l)
        {
            for (var i = 0; i < l.Count; i++) if (l[i] is { } p) list.Add(p);
            return list;
        }
        if (players.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<DataPlayer>>() is { } a)
        {
            for (var i = 0; i < a.Length; i++) if (a[i] is { } p) list.Add(p);
            return list;
        }
        var e = players.GetEnumerator();
        var it = e.Cast<Il2CppSystem.Collections.IEnumerator>();
        while (it.MoveNext())
            if (e.Current is { } p) list.Add(p);
        return list;
    }

    static readonly HashSet<string> _explained = new();

    /// For the player's matches, once each: both lineups' cohesion and what it does to the odds.
    [HarmonyPatch(typeof(MatchOddsCalculator), nameof(MatchOddsCalculator.SquadWideAdjustment)), HarmonyPostfix]
    static void SquadWidePostfix(DataTeam team1, DataTeam team2, Il2CppSystem.Collections.Generic.List<DataPlayer> squad1,
        Il2CppSystem.Collections.Generic.List<DataPlayer> squad2, DataMatch match, float __result)
    {
        try
        {
            if (team1 == null || team2 == null || match == null || squad1 == null || squad2 == null) return;
            if (!DataTeam.IsOwnedByUser(team1) && !DataTeam.IsOwnedByUser(team2)) return;
            if (!_explained.Add(MatchPower.Key(match))) return;
            float Points(float c) => (c - MatchOddsConfig.CohesionAnchor) * MatchOddsConfig.CohesionPointsPerUnit * Plugin.Flags.LanguageCohesionWeight.Value;
            var five1 = ToList(squad1.Cast<Il2CppSystem.Collections.Generic.IEnumerable<DataPlayer>>());
            var five2 = ToList(squad2.Cast<Il2CppSystem.Collections.Generic.IEnumerable<DataPlayer>>());
            float c1 = Cohesion(five1), c2 = Cohesion(five2);
            var diff = Points(c1) - Points(c2);
            var swing = (MatchOddsCalculator.RawMapChance(diff) - 0.5f) * 100f;
            string Core(List<DataPlayer> f) => CoreLanguage(f) ?? "-";
            Plugin.Log.LogInfo($"[Languages] {team1.Name} cohesion {c1:0.00} (core {Core(five1)}) vs {team2.Name} {c2:0.00} (core {Core(five2)}): " +
                               $"{diff:+0.0;-0.0} points for {team1.Name}, {swing:+0.0;-0.0} points of map win chance between equal teams " +
                               $"(squad-wide adjustment {__result:+0.0;-0.0}, power coefficient {MatchOddsConfig.PowerCoefficient})");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Languages] explain: {e.Message}"); }
    }

    static bool _loggedConfig;

    /// Cohesion counts for more in the match odds.
    [HarmonyPatch(typeof(MatchOddsCalculator), nameof(MatchOddsCalculator.CohesionPoints), typeof(Il2CppSystem.Collections.Generic.List<DataPlayer>))]
    [HarmonyPostfix]
    static void CohesionPointsPostfix(ref float __result)
    {
        if (!_loggedConfig)
        {
            _loggedConfig = true;
            try { Plugin.Log.LogInfo($"[Languages] the game's cohesion: anchor {MatchOddsConfig.CohesionAnchor}, {MatchOddsConfig.CohesionPointsPerUnit} points per unit, adjustments capped at {MatchOddsConfig.MaxAdjustmentDiff}; weight x{Plugin.Flags.LanguageCohesionWeight.Value}"); }
            catch { /* only a note */ }
        }
        __result *= Plugin.Flags.LanguageCohesionWeight.Value;
    }

    // ------------------------------------------------------------------ learning

    const float CoreWeekly = 0.012f, CommonWeekly = 0.004f, Fluent = 0.75f;
    static DateTime _lastWeek;

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        try
        {
            var d = GlobalValues.CurrentDate;
            var today = new DateTime(d.Year, d.Month, d.Day);
            if (_lastWeek == default) _lastWeek = today;
            var weeks = (today - _lastWeek).Days / 7;
            if (weeks < 1) return;
            _lastWeek = today;
            Learn(Math.Min(weeks, 5));
        }
        catch (Exception e) { Plugin.Log.LogError($"[Languages] learning: {e}"); }
    }

    /// The language three or more of the lineup speak natively, if any.
    public static string? CoreLanguage(IReadOnlyList<DataPlayer> five)
    {
        var counts = new Dictionary<string, int>();
        foreach (var p in five)
            foreach (var n in CountryOf(p).Native)
                counts[n] = counts.TryGetValue(n, out var c) ? c + 1 : 1;
        var best = counts.Where(kv => kv.Value >= 3).OrderByDescending(kv => kv.Value).FirstOrDefault();
        return best.Value >= 3 ? best.Key : null;
    }

    static void Learn(int weeks)
    {
        var teams = DataTeams.List;
        var n = teams.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTeam>>().Count;
        for (var i = 0; i < n; i++)
        {
            var team = teams[i];
            if (team == null || team.IsDisbanded) continue;
            var five = Lineup(team);
            if (five.Count < 2) continue;
            var core = CoreLanguage(five);
            string lang;
            float rate;
            if (core != null) (lang, rate) = (core, CoreWeekly);
            else
            {
                // No core: the lineup's common language, the one its weakest speaker knows best.
                var all = five.Select(Of).ToList();
                lang = all.SelectMany(l => l.Keys).Distinct().OrderByDescending(l => all.Min(x => Level(x, l))).First();
                rate = CommonWeekly;
            }
            foreach (var p in five)
            {
                if (IsNative(p, lang)) continue;
                var before = Level(Of(p), lang);
                if (before >= 0.98f) continue;
                var age = p.Age;
                var speed = age <= 20 ? 1.3f : age <= 24 ? 1.1f : age <= 28 ? 0.9f : 0.7f;
                var gain = Math.Min(rate * speed * weeks, 0.98f - before);
                if (!_learned.TryGetValue(p.Id, out var learned)) _learned[p.Id] = learned = new();
                learned[lang] = (learned.TryGetValue(lang, out var v) ? v : 0f) + gain;
                if (before < Fluent && before + gain >= Fluent && DataTeam.IsOwnedByUser(team)) TellFluent(team, p, lang);
            }
        }
    }

    static List<DataPlayer> Lineup(DataTeam team)
    {
        var five = new List<DataPlayer>();
        var squad = team.MainSquad;
        for (var i = 0; squad != null && i < squad.Count && five.Count < 5; i++)
            if (DataPlayers.Get(squad[i]) is { } p && !p.Retired) five.Add(p);
        return five;
    }

    static void TellFluent(DataTeam team, DataPlayer p, string lang)
    {
        var pt = UiKit.IsPortuguese();
        var name = LanguageName(lang, pt).ToLowerInvariant();
        var subject = pt ? $"{p.Nick} já se vira em {name}" : $"{p.Nick} now gets by in {name}";
        var body = pt
            ? $"{p.Nick} já entende as calls e consegue se comunicar bem em {name} com o resto do time. A comunicação da escalação melhorou."
            : $"{p.Nick} now follows the calls and talks well in {name} with the rest of the team. The lineup communicates better.";
        try
        {
            var coach = DataStaffs.GetByRoleAndTeam(StaffRole.Coach, team.Id);
            var author = coach != null ? EmailAuthorFactory.Create(coach) : EmailAuthorFactory.CreateNews();
            var email = new DataEmail(author, true, new AcknowledgementContent());
            email = DataEmailBuilder.WithSubject(email, subject);
            email = DataEmailBuilder.WithBodyBeforeContent(email, body);
            DataEmails.Add(email);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Languages] email: {e.Message}"); }
        Plugin.Log.LogInfo($"[Languages] {team.Name}: {p.Nick} is fluent in {lang}");
    }

    // ------------------------------------------------------------------ the AI's choices

    const float ComparablePower = 0.93f;
    static int _swaps;

    /// Between comparable players for the same need, an AI club takes the one who speaks the
    /// language of its core (or, without one, of its country).
    [HarmonyPatch(typeof(AiCandidateSelection), nameof(AiCandidateSelection.RoleAwarePickPlayer)), HarmonyPostfix]
    static void PickPostfix(DataTeam buyingTeam, Il2CppSystem.Collections.Generic.List<DataPlayer> pool, ref DataPlayer __result)
    {
        try
        {
            if (__result == null || buyingTeam == null || pool == null || DataTeam.IsOwnedByUser(buyingTeam)) return;
            var lang = CoreLanguage(Lineup(buyingTeam)) ?? (!string.IsNullOrEmpty(buyingTeam.Country) && Countries.TryGetValue(buyingTeam.Country, out var c) ? c.Native[0] : null);
            if (lang == null || IsNative(__result, lang)) return;
            var power = __result.CalculatePower(0f);
            var role = __result.MainRole;
            DataPlayer? best = null;
            var bestPower = power * ComparablePower;
            for (var i = 0; i < pool.Count; i++)
            {
                var p = pool[i];
                if (p == null || p == __result || p.MainRole != role || !IsNative(p, lang) || p.TeamId == buyingTeam.Id) continue;
                var pp = p.CalculatePower(0f);
                if (pp >= bestPower) { best = p; bestPower = pp; }
            }
            if (best == null) return;
            if (_swaps++ < 30)
                Plugin.Log.LogInfo($"[Languages] {buyingTeam.Name} ({lang}) takes {best.Nick} ({best.Country}) over {__result.Nick} ({__result.Country})");
            __result = best;
        }
        catch (Exception e) { Plugin.Log.LogError($"[Languages] AI pick: {e}"); }
    }

    // ------------------------------------------------------------------ the profile

    [HarmonyPatch(typeof(PlayerOverview), nameof(PlayerOverview.Renew)), HarmonyPostfix, HarmonyPriority(Priority.Low)]
    static void ProfilePostfix(PlayerOverview __instance, DataUser user)
    {
        try
        {
            var p = user?.TryCast<DataPlayer>();
            var bio = __instance._biography;
            if (p == null || bio == null) return;
            var pt = UiKit.IsPortuguese();
            var marker = pt ? "\n\n<b>Idiomas</b>" : "\n\n<b>Languages</b>";
            var text = bio.text ?? "";
            var cut = text.IndexOf(marker, StringComparison.Ordinal);
            var rest = "";
            if (cut >= 0)
            {
                // Keep what other features put after it (Relationships).
                var next = text.IndexOf("\n\n<b>", cut + marker.Length, StringComparison.Ordinal);
                rest = next >= 0 ? text[next..] : "";
                text = text[..cut];
            }
            var langs = Of(p).Where(kv => kv.Value >= 0.1f && !kv.Key.StartsWith("x-")).OrderByDescending(kv => kv.Value);
            var parts = langs.Select(kv => kv.Value >= 0.995f
                ? $"{LanguageName(kv.Key, pt)} ({(pt ? "nativo" : "native")})"
                : $"{LanguageName(kv.Key, pt)} {kv.Value * 100f:0}%");
            bio.text = $"{text}{marker}\n{string.Join(", ", parts)}{rest}";
        }
        catch (Exception e) { Plugin.Log.LogError($"[Languages] profile: {e}"); }
    }

    // ------------------------------------------------------------------ saved data

    public static void Apply(Harmony harmony)
    {
        Sidecar.Register(new Section());
        Sidecar.Apply(harmony);
        harmony.PatchAll(typeof(Languages));
        Plugin.Log.LogInfo("[Languages] patches applied");
    }

    sealed class Section : Sidecar.ISection
    {
        public string Name => "languages";

        public void Load(JsonNode? data)
        {
            _learned.Clear();
            _lastWeek = default;
            if (data is not JsonObject o) return;
            if (o["last"]?.GetValue<string>() is { } last && DateTime.TryParse(last, out var d)) _lastWeek = d;
            if (o["learned"] is JsonObject learned)
                foreach (var (id, node) in learned)
                    if (node is JsonObject langs)
                        _learned[id] = langs.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<float>());
        }

        public JsonNode? Save()
        {
            var learned = new JsonObject();
            foreach (var (id, langs) in _learned)
            {
                var o = new JsonObject();
                foreach (var (l, v) in langs) o[l] = MathF.Round(v, 4);
                learned[id] = o;
            }
            return new JsonObject { ["last"] = _lastWeek.ToString("yyyy-MM-dd"), ["learned"] = learned };
        }
    }
}
