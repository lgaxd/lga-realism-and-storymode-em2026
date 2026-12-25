using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.StoryMode;

/// Real players entering a Story Mode career as history reaches them (ADR 0007).
///
/// A start pack is the world on its Start Date; the game itself only invents new players. Each
/// real player of story/debuts.json (tools/storydata/debuts.py) whose career began after the Start
/// Date joins the world a year before his real debut, as a free agent: his real name, birth date,
/// country and roles, the level he had when he first played, and the best level he ever reached as
/// potential. Where he goes and what he becomes is up to the career (ADR 0002: history is not
/// forced). Each one takes the place of a player the game would have invented for a retirement,
/// so the world does not grow; once history runs out (2026), the game's own players carry on.
///
/// Teams too: each notable real team (ever among the 60 best of its time) is founded on the day it
/// was first seen, with its real name, country, level and logo; the real players who came up with
/// it sign for it that day instead of entering a year earlier, and so do the players of its first
/// roster who are free. Later names come on their dates. Players on other teams are not taken.
[HarmonyPatch]
internal static class StoryDebuts
{
    /// Leader: the wiki shows him as an in-game leader (tools/storydata/leaders.py).
    sealed record Debut(string page, string debut, Dictionary<string, string> row, int peak, string? team = null, bool leader = false);

    /// A team history reaches: the day it was first seen, its name then (and later names), its
    /// level, and the players it was first seen with.
    sealed record TeamDebut(string page, string debut, string name, string country, int rating, int ers,
                            List<string> roster, List<List<string>> names);

    sealed record DebutFile(List<Debut> players, List<TeamDebut>? teams);

    /// How long before his real debut a player enters the world.
    const int LeadDays = 365;
    /// At most this many a day: a career started in 2016 meets a year of debuts at once.
    const int MaxPerDay = 25;

    static List<Debut>? _all;
    static List<TeamDebut> _teams = new();
    static Dictionary<string, Debut> _byPage = new();
    static int _nextTeam;
    static readonly HashSet<string> Added = new(StringComparer.OrdinalIgnoreCase);
    static DateTime _lastDay;
    static float? _scale;
    static int _next;

    static string StoryDir => Path.Combine(BepInEx.Paths.PluginPath, "RealismOverhaul", "story");

    /// Cells of a row are text; a number (snapshot.py writes some) is read as its text.
    static readonly JsonSerializerOptions ReadOptions = new() { Converters = { new CellText() } };

    sealed class CellText : System.Text.Json.Serialization.JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => r.TokenType switch
        {
            JsonTokenType.String => r.GetString(),
            JsonTokenType.Number => System.Text.Encoding.UTF8.GetString(r.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(r.ValueSequence) : r.ValueSpan.ToArray()),
            JsonTokenType.True => "true",
            JsonTokenType.False => "false",
            _ => null,
        };

        public override void Write(Utf8JsonWriter w, string v, JsonSerializerOptions o) => w.WriteStringValue(v);
    }

    static List<Debut> All
    {
        get
        {
            if (_all != null) return _all;
            var path = Path.Combine(StoryDir, "debuts.json");
            try
            {
                var file = File.Exists(path) ? JsonSerializer.Deserialize<DebutFile>(File.ReadAllText(path), ReadOptions) : null;
                _all = file?.players ?? new();
                _all.Sort((a, b) => string.CompareOrdinal(a.debut, b.debut));
                _teams = file?.teams ?? new();
                _teams.Sort((a, b) => string.CompareOrdinal(a.debut, b.debut));
                _byPage = _all.GroupBy(x => x.page).ToDictionary(g => g.Key, g => g.First());
                Plugin.Log.LogInfo($"[StoryDebuts] {_all.Count} real players and {_teams.Count} teams with a debut date");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[StoryDebuts] could not read {path}: {e.Message}");
                _all = new();
            }
            return _all;
        }
    }

    internal static void Register() => Sidecar.Register(new Section());

    /// Nicks of the real players this career added (their photos come from story/debuts/photos).
    internal static bool IsDebut(string nick) => AddedNicks.Contains(nick);

    static readonly HashSet<string> AddedNicks = new(StringComparer.OrdinalIgnoreCase);

    static Dictionary<string, string>? _photoOfId;
    static int _photoOfIdFor = -1;

    /// The photo (under story/debuts/photos) of the real player this career added that the game
    /// asks a photo for. The game asks by the player's id and photo key, never by his nick, and a
    /// debut keeps the id and the face key the game's generator gave him (Create). Photo keys are
    /// not matched: the generator gives the same face to several players.
    internal static string? DebutPhoto(string key)
    {
        if (AddedNicks.Count == 0) return null;
        if (_photoOfId == null || _photoOfIdFor != AddedNicks.Count)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var players = DataPlayers.List;
                for (int i = 0, n = Count(players); i < n; i++)
                    if (players[i] is { } p && !string.IsNullOrEmpty(p.Id) && p.Nick != null && AddedNicks.Contains(p.Nick)
                        && PhotoOf(p) is { } photo)
                        map[p.Id] = photo;
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[StoryDebuts] debut ids: {e.Message}"); }
            _photoOfId = map;
            _photoOfIdFor = AddedNicks.Count;
        }
        return _photoOfId.TryGetValue(key, out var his) ? his : null;
    }

    static readonly System.Text.RegularExpressions.Regex Numbered = new(@"^(.+) \d{1,2}$");

    static Dictionary<string, List<Debut>>? _byNick;

    /// His photo's file. Real players share nicks (FalleN of 2005 is a German, Gabriel Toledo is
    /// "FalleN 2" in a career that has both): the photo of a shared nick is kept under the page of
    /// each one (logos.py photos: photos/pages), and he is told apart by name, birth and country.
    /// None for a player the game invented who happens to have a real one's nick.
    static string? PhotoOf(DataPlayer p)
    {
        if (SameNick(p) is not { } same) return StoryLogos.Safe(p.Nick);
        if (RecordOf(p, same) is not { } him) return null;
        return same.Count == 1 ? StoryLogos.Safe(him.row["Nick"]) : "pages/" + PageFile(him.page);
    }

    /// The real players who had his nick ("FalleN 2": those who were FalleN).
    static List<Debut>? SameNick(DataPlayer p)
    {
        _byNick ??= All.GroupBy(d => d.row.GetValueOrDefault("Nick", ""), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        if (!_byNick.TryGetValue(p.Nick, out var same)
            && !(Numbered.Match(p.Nick) is { Success: true } m && _byNick.TryGetValue(m.Groups[1].Value, out same))) return null;
        return same;
    }

    /// Which of them he is: the same name or the same birth date. None: the game invented him.
    static Debut? RecordOf(DataPlayer p, List<Debut> same)
    {
        var born = new DateTime(p.BirthDate.Year, p.BirthDate.Month, p.BirthDate.Day);
        var name = Fold($"{p.Name} {p.Surname}");
        int Likeness(Debut d)
        {
            var its = Fold($"{d.row.GetValueOrDefault("Name", "")} {d.row.GetValueOrDefault("Surname", "")}");
            return (its.Length > 0 && its == name ? 4 : 0) + (Birth(d) == born ? 2 : 0) + (d.row.GetValueOrDefault("Country", "") == p.Country ? 1 : 0);
        }
        var him = same.OrderByDescending(Likeness).First();
        return Likeness(him) < 2 ? null : him;
    }

    static HashSet<string>? _twins;

    /// The wiki tells "Niko" from "NiKo" and Windows does not: such pages have their capitals in the
    /// file name (logos.py page_file does the same).
    static string PageFile(string page)
    {
        _twins ??= All.GroupBy(d => StoryLogos.Safe(d.page).ToLowerInvariant()).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var name = StoryLogos.Safe(page);
        return _twins.Contains(name.ToLowerInvariant()) ? name + "~" + string.Concat(name.Select(c => char.IsUpper(c) ? '1' : '0')) : name;
    }

    /// Each new day: the real players whose debut is a year away enter the scene.
    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void DailyDebuts()
    {
        if (StoryStart.CareerStart is not { } start) return;
        try
        {
            var d = GlobalValues.CurrentDate;
            var today = new DateTime(d.Year, d.Month, d.Day);
            if (today == _lastDay) return;
            _lastDay = today;
            var until = today.AddDays(LeadDays).ToString("yyyy-MM-dd");
            var list = All;
            if (_next == 0) Skip(start);
            var todayText = today.ToString("yyyy-MM-dd");
            if (!_recovered)
            {
                _recovered = true;
                RecoverTeams(start, todayText);
                ReplaceDuplicates();
                RaiseLeaders();
            }
            TeamDebuts(start, todayText);
            Renames(start, todayText);
            var made = new List<string>();
            while (_next < list.Count && made.Count < MaxPerDay && string.CompareOrdinal(list[_next].debut, until) <= 0)
            {
                var debut = list[_next++];
                if (Added.Contains(debut.page)) continue;
                // He enters with his first team, on its day, unless that team was already there.
                if (debut.team != null && TeamComesLater(debut.team, start)) continue;
                Added.Add(debut.page);
                if (InWorld(debut)) continue;
                if (Create(debut) is { } p) made.Add(p.Nick);
            }
            if (made.Count > 0)
                Plugin.Log.LogInfo($"[StoryDebuts] {today:yyyy-MM-dd}: {made.Count} real players enter the scene: {string.Join(", ", made)}");
        }
        catch (Exception e) { Plugin.Log.LogError($"[StoryDebuts] {e}"); }
    }

    /// Players whose career began before the Start Date are the pack's business (ADR 0002).
    static void Skip(string start)
    {
        var list = All;
        while (_next < list.Count && string.CompareOrdinal(list[_next].debut, start) <= 0) _next++;
    }

    sealed record Known(int Year, string Country, string FullName);

    static Dictionary<string, Known>? _worldNicks;

    static Known KnownOf(DataPlayer p) => new(p.BirthDate.Year, p.Country ?? "", $"{p.Name} {p.Surname}".Trim());

    /// Already in the world (the pack has him, or a save already does): the same nick, and the
    /// same real name, or the same country and a birth year at most two apart (birth years are
    /// often guessed from the debut).
    static bool InWorld(Debut d)
    {
        if (_worldNicks == null)
        {
            _worldNicks = new(StringComparer.OrdinalIgnoreCase);
            var players = DataPlayers.List;
            for (int i = 0, n = Count(players); i < n; i++)
            {
                var p = players[i];
                if (p?.Nick != null) _worldNicks[p.Nick] = KnownOf(p);
            }
        }
        if (!d.row.TryGetValue("Nick", out var nick) || !_worldNicks.TryGetValue(nick, out var known)) return false;
        string Cell(string k) => d.row.TryGetValue(k, out var v) ? v : "";
        return SamePerson(known, Birth(d)?.Year, Cell("Country"), $"{Cell("Name")} {Cell("Surname")}".Trim());
    }

    static bool SamePerson(Known a, int? year, string country, string fullName)
    {
        if (a.FullName.Length > 0 && fullName.Length > 0)
            return string.Equals(Fold(a.FullName), Fold(fullName), StringComparison.Ordinal);
        return (string.IsNullOrEmpty(country) || a.Country == country) && (year is not { } y || Math.Abs(y - a.Year) <= 2);
    }

    static string Fold(string s) =>
        new(s.Normalize(System.Text.NormalizationForm.FormD).Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());

    /// Careers played before debuts.json knew a player twice (his Liquipedia page and his HLTV
    /// page) have him twice: the second time as "nick 2". That copy becomes a player the game
    /// invents (name, nick and photo of its own) and keeps his team, contract and level.
    static void ReplaceDuplicates()
    {
        var players = DataPlayers.List;
        var byNick = new Dictionary<string, DataPlayer>(StringComparer.OrdinalIgnoreCase);
        var copies = new List<(DataPlayer copy, string root)>();
        for (int i = 0, n = Count(players); i < n; i++)
        {
            if (players[i] is not { } p || string.IsNullOrEmpty(p.Nick)) continue;
            byNick.TryAdd(p.Nick, p);
            var m = System.Text.RegularExpressions.Regex.Match(p.Nick, @"^(.+) (\d{1,2})$");
            if (m.Success && AddedNicks.Contains(p.Nick)) copies.Add((p, m.Groups[1].Value));
        }
        var replaced = new List<string>();
        foreach (var (copy, root) in copies)
        {
            if (!byNick.TryGetValue(root, out var original) || original == copy) continue;
            if (!SamePerson(KnownOf(original), copy.BirthDate.Year, copy.Country ?? "", $"{copy.Name} {copy.Surname}".Trim())) continue;
            var old = copy.Nick;
            try
            {
                var fake = PlayerGeneration.GeneratePlayer(false, PlayerGeneration.Instance?._photoSO, new Il2CppSystem.Nullable<float>(0.3f), copy.Country, false);
                if (fake == null) continue;
                var nick = fake.Nick;
                for (var k = 2; byNick.ContainsKey(nick); k++) nick = $"{fake.Nick}{k}";
                copy.Nick = nick;
                copy.Name = fake.Name;
                copy.Surname = fake.Surname;
                copy.PhotoKey = fake.PhotoKey;
                copy.IsCustomPhoto = false;
                AddedNicks.Remove(old);
                byNick.Remove(old);
                byNick[nick] = copy;
                _worldNicks?.Remove(old);
                replaced.Add($"{old} -> {nick}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[StoryDebuts] {old}: {e.Message}"); }
        }
        if (replaced.Count > 0)
            Plugin.Log.LogInfo($"[StoryDebuts] {replaced.Count} players who were in the world twice are replaced by invented ones: {string.Join(", ", replaced)}");
    }

    static bool _leadersRaised;

    /// Once per career: careers begun before leaders.py have the great in-game leaders with the
    /// Leader of anybody (pronax: 2 of 20). They get the one the data gives them now.
    static void RaiseLeaders()
    {
        if (_leadersRaised) return;
        if (!All.Any(d => d.leader)) return; // the data is still the old one
        var scale = Scale();
        var raised = new List<string>();
        var players = DataPlayers.List;
        for (int i = 0, n = Count(players); i < n; i++)
        {
            if (players[i] is not { Retired: false } p || string.IsNullOrEmpty(p.Nick)) continue;
            if (SameNick(p) is not { } same || RecordOf(p, same) is not { leader: true } him) continue;
            if (!int.TryParse(him.row.GetValueOrDefault("Leader", ""), out var level)) continue;
            var now = p.Attributes.GetValue(AttributeType.Leader);
            if (now >= level * scale) continue;
            p.Attributes.SetValue(AttributeType.Leader, level * scale, false, false);
            raised.Add($"{p.Nick} {now:0.#} -> {level * scale:0.#}");
        }
        _leadersRaised = true;
        Plugin.Log.LogInfo($"[StoryDebuts] {raised.Count} in-game leaders lead as they did: {string.Join(", ", raised)}");
    }

    static DateTime? Birth(Debut d) =>
        d.row.TryGetValue("Birthdate", out var s) && DateTime.TryParseExact(s, "dd.MM.yyyy", null, System.Globalization.DateTimeStyles.None, out var b)
            ? b : null;

    static readonly (string Column, AttributeType Type)[] Columns =
    {
        ("Skill", AttributeType.Skill), ("AWP", AttributeType.Awp), ("Rifle", AttributeType.Rifle),
        ("Pistol", AttributeType.Pistol), ("Reaction", AttributeType.Reaction), ("Tactic", AttributeType.Tactic),
        ("Leader", AttributeType.Leader), ("Creativity", AttributeType.Creativity), ("Teamwork", AttributeType.Teamwork),
        ("Conflict", AttributeType.Conflict), ("Morale", AttributeType.Morale), ("Loyalty", AttributeType.Loyalty),
        ("Grenades", AttributeType.Grenades), ("Clutch", AttributeType.Clutch), ("Productivity", AttributeType.Productivity),
        ("Stress Resistance", AttributeType.StressResistance), ("Perception", AttributeType.Eyesight),
        ("Strength", AttributeType.Strength), ("Endurance", AttributeType.Endurance),
    };

    static DataPlayer? Create(Debut d)
    {
        var row = d.row;
        string Cell(string k) => row.TryGetValue(k, out var v) ? v : "";
        var nick = Cell("Nick");
        if (string.IsNullOrEmpty(nick)) return null;
        var gen = PlayerGeneration.Instance;
        var p = PlayerGeneration.GeneratePlayer(false, gen?._photoSO, new Il2CppSystem.Nullable<float>(0.3f), Cell("Country"), false);
        if (p == null) return null;

        p.Nick = Unique(nick);
        p.Name = Cell("Name");
        p.Surname = Cell("Surname");
        if (!string.IsNullOrEmpty(Cell("Country"))) p.Country = Cell("Country");
        if (Birth(d) is { } b) p.BirthDate = new Il2CppSystem.DateTime(b.Year, b.Month, b.Day);
        p.IsMale = true;

        var scale = Scale();
        var attrs = p.Attributes;
        foreach (var (column, type) in Columns)
            if (int.TryParse(Cell(column), out var v) && v > 0)
                attrs.SetValue(type, v * scale, true, false);
        if (int.TryParse(Cell("PR"), out var pr) && pr > 0) p.PrRating = pr;

        // Potential: the best he ever was, give or take a little (ADR 0007): the same talent can
        // become more or less, by where he plays and how he is trained.
        var rnd = new Random(d.page.GetHashCode());
        var peak = Math.Clamp(d.peak * (0.9 + 0.2 * rnd.NextDouble()), 1, 20);
        p.SetAuthoredPotential(Potential01((float)peak));

        var roles = new[] { Cell("Role1"), Cell("Role2"), Cell("Role3") };
        bool Has(string r) => roles.Any(x => x.Equals(r, StringComparison.OrdinalIgnoreCase));
        p.SetMainRole(Has("AWPer") ? PlayerMainRole.AWPer : PlayerMainRole.Rifler);
        p.SetSecondaryRole(Has("Support") ? PlayerSecondaryRole.Support : Has("Lurker") ? PlayerSecondaryRole.Lurker : PlayerSecondaryRole.None);
        p.IsIGL = Has("In-game leader");

        DataPlayers.Add(p);
        RetirementRoll.TakeBirthsOwed(1); // he is the newcomer the game owed for a retirement
        AddedNicks.Add(p.Nick);
        _worldNicks?.TryAdd(p.Nick, KnownOf(p));
        return p;
    }

    // ---------------------------------------------------------------- teams

    static readonly HashSet<string> AddedTeams = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> TeamLogos = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> RenamedOnce = new();

    /// Team names whose logo comes from story/debuts/logos.
    internal static bool IsDebutTeam(string name) => TeamLogos.Contains(name);

    static Dictionary<string, int>? _ratingByName;

    /// The level history gives a real team (1-20, on the database's scale), by any of its names.
    internal static int? HistoricalRating(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (_ratingByName == null)
        {
            _ = All;
            _ratingByName = new(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _teams)
            {
                if (t.rating <= 0) continue;
                _ratingByName.TryAdd(t.name, t.rating);
                foreach (var n in t.names) if (n.Count > 1) _ratingByName.TryAdd(n[1], t.rating);
            }
        }
        return _ratingByName.TryGetValue(name, out var r) ? r : null;
    }

    static bool TeamComesLater(string page, string start) =>
        _teams.FirstOrDefault(t => t.page == page) is { } t && string.CompareOrdinal(t.debut, start) > 0 && !AddedTeams.Contains(page);

    static DataTeam? TeamByName(string name)
    {
        var teams = DataTeams.List;
        var n = teams.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTeam>>().Count;
        for (var i = 0; i < n; i++)
            if (teams[i] is { } t && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) return t;
        return null;
    }

    /// The teams history reaches today: the organization is founded with its real name and level,
    /// and its first players sign for it (the real ones who came up with it, and those of its first
    /// roster who are free); StoryRosters completes the five the same day.
    static void TeamDebuts(string start, string today)
    {
        while (_nextTeam < _teams.Count && string.CompareOrdinal(_teams[_nextTeam].debut, today) <= 0)
        {
            var t = _teams[_nextTeam++];
            if (string.CompareOrdinal(t.debut, start) <= 0 || AddedTeams.Contains(t.page)) continue;
            if (TeamByName(t.name) != null) { AddedTeams.Add(t.page); continue; } // the pack, or the career, already has it
            // Done only once founded: a team that failed is founded when the career is next opened.
            try { if (Found(t)) AddedTeams.Add(t.page); }
            catch (Exception e) { Plugin.Log.LogError($"[StoryDebuts] team '{t.name}': {e}"); }
        }
    }

    static bool _recovered;

    /// Once per opened career: every real team whose day has come but which is not in the world
    /// under any of its names is founded now, under its name of today. Careers played while
    /// founding failed (the game's spare team logos had run out) marked such teams done anyway,
    /// and the real players who were to come with them never entered.
    static void RecoverTeams(string start, string today)
    {
        var founded = new List<string>();
        foreach (var t in _teams)
        {
            if (string.CompareOrdinal(t.debut, today) > 0) break; // sorted by debut
            if (string.CompareOrdinal(t.debut, start) <= 0) continue;
            var names = new List<string> { t.name };
            names.AddRange(t.names.Where(n => n.Count > 1).Select(n => n[1]));
            if (names.Any(n => TeamByName(n) != null)) { AddedTeams.Add(t.page); continue; }
            var current = t.names.Where(n => n.Count > 1 && string.CompareOrdinal(n[0], today) <= 0).Select(n => n[1]).LastOrDefault() ?? t.name;
            try
            {
                if (Found(t with { name = current }))
                {
                    AddedTeams.Add(t.page);
                    founded.Add(current);
                }
            }
            catch (Exception e) { Plugin.Log.LogError($"[StoryDebuts] team '{current}' (late): {e}"); }
        }
        if (founded.Count > 0)
            Plugin.Log.LogInfo($"[StoryDebuts] {founded.Count} real teams whose day had passed are founded now: {string.Join(", ", founded)}");
    }

    static bool Found(TeamDebut t)
    {
        var generator = TeamGeneration.Instance;
        if (generator == null) return false;
        // The game gives each new team one of its spare logos, taken out of _logoSprites, and
        // throws once they are all used. It first takes out the player's own club's logo, so a
        // list holding only that one is empty too. The real team gets its own logo below: lend
        // it a name when no other spare is left.
        var spare = generator._logoSprites;
        if (spare != null)
        {
            var own = GlobalValues.DataTeam?.LogoKey;
            var others = 0;
            for (var i = 0; i < spare.Count; i++) if (spare[i] != own) others++;
            if (others == 0) spare.Add(t.name);
        }
        DataTeam? team;
        if (_generatorFailed) team = NewTeam(t.name, t.country);
        else try { team = generator.GenerateNewTeam(); }
        catch (Exception e)
        {
            // The game's generator fails in some careers (an index out of range inside it, after
            // its spare logos); build the team the way it does instead.
            if (!_generatorFailed) Plugin.Log.LogWarning($"[StoryDebuts] the game's team generator failed ({e.Message.Split('\n')[0]}); teams are built by the mod");
            _generatorFailed = true;
            team = NewTeam(t.name, t.country);
        }
        if (team == null) return false;
        team.Name = t.name;
        team.Nick = t.name.Length <= 20 ? t.name : t.name[..20];
        if (!string.IsNullOrEmpty(t.country) && t.country != "Europe") team.Country = t.country;
        team.Rating = t.rating;
        team.LogoKey = t.name;
        try { if (t.ers > 0 && team.ERSData != null) team.ERSData.CurrentValue = t.ers; } catch { /* the game's own ERS stays */ }
        DataTeams.Add(team);
        DataTeams.InvalidateMaxErsCache();
        TeamLogos.Add(t.name);

        var signed = new List<string>();
        foreach (var page in t.roster)
        {
            if (signed.Count >= 5) break;
            DataPlayer? p = null;
            if (_byPage.TryGetValue(page, out var d))
            {
                var nick = d.row.GetValueOrDefault("Nick", "");
                if (d.team == t.page && !Added.Contains(d.page))
                {
                    Added.Add(d.page);
                    p = InWorld(d) ? FindFree(nick) : Create(d);
                }
                else p = FindFree(nick);
            }
            if (p == null || !string.IsNullOrEmpty(p.TeamId)) continue;
            if (Sign(p, team)) signed.Add(p.Nick);
        }
        Plugin.Log.LogInfo($"[StoryDebuts] {t.debut}: {t.name} is founded ({t.country}, rating {t.rating}); signs {(signed.Count == 0 ? "nobody yet" : string.Join(", ", signed))}");
        return true;
    }

    static bool _generatorFailed;

    /// A new club, as TeamGeneration.GenerateNewTeam makes one (its steps, read from the game):
    /// id, name and nick, country, the map veto lists, budgets drawn in the generator's limits,
    /// marked as an organisation the game made, empty squads, DPC filled, and staff hired.
    static DataTeam NewTeam(string name, string country)
    {
        var id = name;
        for (var k = 2; DataTeams.Get(id) != null; k++) id = $"{name} {k}";
        var team = new DataTeam();
        team.Id = id;
        team.Name = name;
        team.Nick = name.Length <= 20 ? name : name[..20];
        team.Country = !string.IsNullOrEmpty(country) && country != "Europe" ? country : "Germany";
        MapTrainingEngine.SeedVetoMapsIfEmpty(team);
        var limits = TeamGeneration._budgetLimits;
        int Budget() => (int)UnityEngine.Random.Range(limits.x, limits.y);
        team.OperationalBudget = Budget();
        team.TransferBudget = Budget();
        team.WageBudget = Budget();
        team.IsCustomOrg = true;
        team._MainSquad_k__BackingField = new Il2CppSystem.Collections.Generic.List<string>();
        team.FullSquad = new Il2CppSystem.Collections.Generic.List<string>();
        team._FullStaff_k__BackingField = new Il2CppSystem.Collections.Generic.List<string>();
        team.FillEmptyDpc();
        try { StaffGeneration.FillTeamWithStaff(team, true); }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryDebuts] {name}: staff: {e.Message}"); }
        return team;
    }

    static DataPlayer? FindFree(string nick)
    {
        if (string.IsNullOrEmpty(nick)) return null;
        var players = DataPlayers.List;
        for (int i = 0, n = Count(players); i < n; i++)
            if (players[i] is { } p && !p.Retired && string.IsNullOrEmpty(p.TeamId) && string.Equals(p.Nick, nick, StringComparison.OrdinalIgnoreCase))
                return p;
        return null;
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
            Plugin.Log.LogWarning($"[StoryDebuts] {p.Nick} could not sign for {team.Name}: {e.Message}");
            return false;
        }
    }

    /// A team takes its new name on the day history gave it, unless it is the player's own club.
    static void Renames(string start, string today)
    {
        foreach (var t in _teams)
        {
            if (t.names.Count < 2 || string.CompareOrdinal(t.names[1][0], today) > 0) continue;
            for (var i = 1; i < t.names.Count; i++)
            {
                var (when, name) = (t.names[i][0], t.names[i][1]);
                if (string.CompareOrdinal(when, today) > 0) break;
                if (string.CompareOrdinal(when, start) <= 0 || !RenamedOnce.Add($"{t.page}|{when}")) continue;
                var team = TeamByName(t.names[i - 1][1]);
                if (team == null || DataTeam.IsOwnedByUser(team) || TeamByName(name) != null) continue;
                Plugin.Log.LogInfo($"[StoryDebuts] {when}: {team.Name} becomes {name}");
                team.Name = name;
                team.LogoKey = name;
                TeamLogos.Add(name);
            }
        }
    }

    static string Unique(string nick)
    {
        var name = nick;
        for (var k = 2; _worldNicks != null && _worldNicks.ContainsKey(name); k++) name = $"{nick} {k}";
        return name;
    }

    /// The database's 1-20 potential as the game's 0..1.
    static float Potential01(float value)
    {
        float lo = PotentialImportParser.DbScaleMin, hi = PotentialImportParser.DbScaleMax;
        return hi > lo ? Math.Clamp((value - lo) / (hi - lo), 0f, 1f) : value / 20f;
    }

    /// The game's attribute value for 1 on the database's scale, measured on the career's own
    /// players against the start pack they were loaded from.
    internal static float Scale()
    {
        if (_scale is { } s) return s;
        var ratios = new List<float>();
        try
        {
            var path = Path.Combine(StoryDir, StoryStart.CareerStart ?? "", "Players.csv");
            var rifle = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var lines = File.ReadAllLines(path);
            var head = lines[0].Split(';');
            int iNick = Array.IndexOf(head, "Nick"), iRifle = Array.IndexOf(head, "Rifle");
            foreach (var line in lines.Skip(1))
            {
                var c = line.Split(';');
                if (c.Length > iRifle && int.TryParse(c[iRifle], out var v) && v > 0) rifle[c[iNick]] = v;
            }
            var players = DataPlayers.List;
            for (int i = 0, n = Count(players); i < n && ratios.Count < 400; i++)
            {
                var p = players[i];
                if (p?.Nick != null && rifle.TryGetValue(p.Nick, out var v))
                {
                    var g = p.Attributes.GetValue(AttributeType.Rifle);
                    if (g > 0) ratios.Add(g / v);
                }
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryDebuts] attribute scale: {e.Message}"); }
        ratios.Sort();
        _scale = ratios.Count >= 20 ? ratios[ratios.Count / 2] : 1f;
        Plugin.Log.LogInfo($"[StoryDebuts] attribute scale {_scale.Value:0.###} (from {ratios.Count} players of the pack)");
        return _scale.Value;
    }

    static int Count(Il2CppSystem.Collections.Generic.IReadOnlyList<DataPlayer> list) =>
        list.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataPlayer>>().Count;

    sealed class Section : Sidecar.ISection
    {
        public string Name => "debuts";

        public void Load(JsonNode? data)
        {
            Added.Clear();
            AddedNicks.Clear();
            AddedTeams.Clear();
            TeamLogos.Clear();
            RenamedOnce.Clear();
            _next = 0;
            _nextTeam = 0;
            _recovered = false;
            _leadersRaised = false;
            _lastDay = default;
            _scale = null;
            _worldNicks = null;
            _photoOfId = null;
            if (data is not JsonObject o) return;
            _leadersRaised = o["leaders"]?.GetValue<bool>() ?? false;
            foreach (var n in o["pages"] as JsonArray ?? new JsonArray()) if (n?.GetValue<string>() is { } s) Added.Add(s);
            foreach (var n in o["nicks"] as JsonArray ?? new JsonArray()) if (n?.GetValue<string>() is { } s) AddedNicks.Add(s);
            foreach (var n in o["teams"] as JsonArray ?? new JsonArray()) if (n?.GetValue<string>() is { } s) AddedTeams.Add(s);
            foreach (var n in o["logos"] as JsonArray ?? new JsonArray()) if (n?.GetValue<string>() is { } s) TeamLogos.Add(s);
            foreach (var n in o["renamed"] as JsonArray ?? new JsonArray()) if (n?.GetValue<string>() is { } s) RenamedOnce.Add(s);
        }

        public JsonNode? Save() => StoryStart.CareerStart == null || Added.Count == 0 ? null : new JsonObject
        {
            ["pages"] = new JsonArray(Added.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
            ["nicks"] = new JsonArray(AddedNicks.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
            ["teams"] = new JsonArray(AddedTeams.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
            ["logos"] = new JsonArray(TeamLogos.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
            ["leaders"] = _leadersRaised,
            ["renamed"] = new JsonArray(RenamedOnce.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
        };
    }
}
