using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.Features;

/// Player relationships: most teammates simply work together, but now and then two players click
/// (a Duo: they read each other, trade each other, cover each other's positions) or cannot stand
/// each other (Rivals). Which pairs could become what is fixed for each pair of players, and is
/// likelier for a Duo between players of one country (one language, one scene) and for Rivals
/// between players of different ones: about 7% and 1.5% of same-country pairs, 2% and 3.5% of
/// the others.
///
/// A relationship grows while the two share a Main Roster, to full strength in about five months
/// (one already together when a career starts begins three months in). At full strength, when
/// both are in the lineup, a Duo makes each of them 2.5% stronger and Rivals make each 3% weaker.
/// It shows in both players' profiles once it is noticeable (a third of its strength), and the
/// coach writes when one forms in the player's own club. Kept when the two split up.
public static class Relationships
{
    public enum Kind { None, Duo, Rivals }

    const float DuoBonus = 0.025f, RivalPenalty = 0.03f, MaxEffect = 0.06f;
    const int DaysToFull = 150, StartDays = 90;
    const float Noticeable = 0.33f;

    sealed class Pair
    {
        public int Days;
        public bool Told;
    }

    static readonly Dictionary<string, Pair> _pairs = new();
    static DateTime _lastScan;
    static bool _seeded;

    public static void Apply(Harmony harmony)
    {
        Sidecar.Register(new Section());
        Sidecar.Apply(harmony);
        MatchPower.Apply(harmony);
        MatchPower.Register("Relationships", Contribute);
        harmony.PatchAll(typeof(Relationships));
        Plugin.Log.LogInfo("[Relationships] patches applied");
    }

    // ------------------------------------------------------------------ who could become what

    static string Key(string a, string b) => string.CompareOrdinal(a, b) < 0 ? $"{a}|{b}" : $"{b}|{a}";

    static uint Hash(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) h = (h ^ c) * 16777619u;
        h ^= h >> 15;
        h *= 0x2c1b3c6du;
        h ^= h >> 12;
        return h;
    }

    public static Kind PotentialOf(DataPlayer a, DataPlayer b)
    {
        if (a.Id == b.Id) return Kind.None;
        var roll = Hash(Key(a.Id, b.Id)) / (double)uint.MaxValue;
        var sameCountry = !string.IsNullOrEmpty(a.Country) && a.Country == b.Country;
        double duo = sameCountry ? 0.07 : 0.02, rivals = sameCountry ? 0.015 : 0.035;
        return roll < duo ? Kind.Duo : roll < duo + rivals ? Kind.Rivals : Kind.None;
    }

    /// 0..1: how far the relationship has grown.
    public static float StrengthOf(DataPlayer a, DataPlayer b) =>
        _pairs.TryGetValue(Key(a.Id, b.Id), out var p) ? Math.Clamp(p.Days / (float)DaysToFull, 0f, 1f) : 0f;

    // ------------------------------------------------------------------ growing, day by day

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        try
        {
            var d = GlobalValues.CurrentDate;
            var today = new DateTime(d.Year, d.Month, d.Day);
            if (_lastScan == default) _lastScan = today.AddDays(-7);
            var days = (today - _lastScan).Days;
            if (days < 7) return; // a week at a time: every Main Roster of the world
            _lastScan = today;
            Scan(Math.Min(days, 31));
        }
        catch (Exception e) { Plugin.Log.LogError($"[Relationships] {e}"); }
    }

    static void Scan(int days)
    {
        var teams = DataTeams.List;
        var n = teams.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTeam>>().Count;
        var seed = !_seeded; // a career's first look: those already together have history
        _seeded = true;
        for (var i = 0; i < n; i++)
        {
            var team = teams[i];
            if (team == null || team.IsDisbanded) continue;
            var five = Lineup(team);
            for (var x = 0; x < five.Count; x++)
                for (var y = x + 1; y < five.Count; y++)
                {
                    var kind = PotentialOf(five[x], five[y]);
                    if (kind == Kind.None) continue;
                    var key = Key(five[x].Id, five[y].Id);
                    if (!_pairs.TryGetValue(key, out var pair))
                        _pairs[key] = pair = new Pair { Days = seed ? StartDays : 0 };
                    pair.Days = Math.Min(DaysToFull, pair.Days + days);
                    if (!pair.Told && pair.Days >= DaysToFull * Noticeable)
                    {
                        pair.Told = true;
                        if (DataTeam.IsOwnedByUser(team)) Tell(team, five[x], five[y], kind);
                    }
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

    static void Tell(DataTeam team, DataPlayer a, DataPlayer b, Kind kind)
    {
        var pt = UiKit.IsPortuguese();
        var (subject, body) = (kind, pt) switch
        {
            (Kind.Duo, true) => ($"{a.Nick} e {b.Nick}: uma dupla",
                $"{a.Nick} e {b.Nick} estão se entendendo cada vez melhor: um troca o outro sem precisar falar, cobrem as posições um do outro e confiam nas calls um do outro. Juntos no time titular, os dois rendem mais."),
            (Kind.Duo, false) => ($"{a.Nick} and {b.Nick}: a duo",
                $"{a.Nick} and {b.Nick} are clicking more and more: they trade each other without a word, cover each other's positions and trust each other's calls. Together in the lineup, both play better."),
            (_, true) => ($"{a.Nick} e {b.Nick} não se dão bem",
                $"{a.Nick} e {b.Nick} não se suportam. Discutem nas reviews, ignoram as calls um do outro e o clima no servidor pesa. Juntos no time titular, os dois rendem menos; com o tempo isso só piora."),
            _ => ($"{a.Nick} and {b.Nick} don't get along",
                $"{a.Nick} and {b.Nick} can't stand each other. They argue in reviews, ignore each other's calls and the mood on the server is heavy. Together in the lineup, both play worse, and it only gets worse with time."),
        };
        try
        {
            var coach = DataStaffs.GetByRoleAndTeam(StaffRole.Coach, team.Id);
            var author = coach != null ? EmailAuthorFactory.Create(coach) : EmailAuthorFactory.CreateNews();
            var email = new DataEmail(author, true, new AcknowledgementContent());
            email = DataEmailBuilder.WithSubject(email, subject);
            email = DataEmailBuilder.WithBodyBeforeContent(email, body);
            DataEmails.Add(email);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Relationships] email: {e.Message}"); }
        Plugin.Log.LogInfo($"[Relationships] {team.Name}: {a.Nick} and {b.Nick} are {kind}");
    }

    // ------------------------------------------------------------------ in the match

    static IReadOnlyDictionary<string, float>? Contribute(DataMatch match, DataTeam team)
    {
        var five = Lineup(team);
        Dictionary<string, float>? result = null;
        for (var x = 0; x < five.Count; x++)
            for (var y = x + 1; y < five.Count; y++)
            {
                var kind = PotentialOf(five[x], five[y]);
                if (kind == Kind.None) continue;
                var strength = StrengthOf(five[x], five[y]);
                if (strength <= 0f) continue;
                var effect = kind == Kind.Duo ? DuoBonus * strength : -RivalPenalty * strength;
                result ??= new Dictionary<string, float>();
                foreach (var p in new[] { five[x], five[y] })
                    result[p.Id] = Math.Clamp((result.TryGetValue(p.Id, out var f) ? f : 1f) * (1f + effect), 1f - MaxEffect, 1f + MaxEffect);
            }
        return result;
    }

    // ------------------------------------------------------------------ in the profile

    [HarmonyPatch(typeof(PlayerOverview), nameof(PlayerOverview.Renew)), HarmonyPostfix, HarmonyPriority(Priority.Low)]
    static void ProfilePostfix(PlayerOverview __instance, DataUser user)
    {
        try
        {
            var p = user?.TryCast<DataPlayer>();
            var bio = __instance._biography;
            if (p == null || bio == null) return;
            var pt = UiKit.IsPortuguese();
            var marker = pt ? "\n\n<b>Relações</b>" : "\n\n<b>Relationships</b>";
            var text = bio.text ?? "";
            var cut = text.IndexOf(marker, StringComparison.Ordinal);
            if (cut >= 0) text = text[..cut];
            var lines = new List<string>();
            foreach (var (key, pair) in _pairs)
            {
                if (pair.Days < DaysToFull * Noticeable) continue;
                var ids = key.Split('|');
                if (ids.Length != 2 || (ids[0] != p.Id && ids[1] != p.Id)) continue;
                var other = DataPlayers.Get(ids[0] == p.Id ? ids[1] : ids[0]);
                if (other == null) continue;
                var kind = PotentialOf(p, other);
                var strong = pair.Days >= DaysToFull;
                lines.Add(kind == Kind.Duo
                    ? $"<color=#4CD964>{(pt ? "Dupla com" : "Duo with")} {other.Nick}{(strong ? "" : pt ? " (se formando)" : " (forming)")}</color>"
                    : $"<color=#FF5A4F>{(pt ? "Não se dá bem com" : "Doesn't get along with")} {other.Nick}{(strong ? "" : pt ? " (piorando)" : " (getting worse)")}</color>");
            }
            bio.text = lines.Count == 0 ? text : $"{text}{marker}\n{string.Join("\n", lines)}";
        }
        catch (Exception e) { Plugin.Log.LogError($"[Relationships] profile: {e}"); }
    }

    // ------------------------------------------------------------------ saved data

    sealed class Section : Sidecar.ISection
    {
        public string Name => "relationships";

        public void Load(JsonNode? data)
        {
            _pairs.Clear();
            _lastScan = default;
            _seeded = false;
            if (data is not JsonObject o) return;
            _seeded = true;
            if (o["last"]?.GetValue<string>() is { } last && DateTime.TryParse(last, out var d)) _lastScan = d;
            if (o["pairs"] is JsonObject pairs)
                foreach (var (key, node) in pairs)
                    if (node is JsonArray a && a.Count == 2)
                        _pairs[key] = new Pair { Days = a[0]!.GetValue<int>(), Told = a[1]!.GetValue<bool>() };
        }

        public JsonNode? Save()
        {
            var pairs = new JsonObject();
            foreach (var (key, p) in _pairs) pairs[key] = new JsonArray(p.Days, p.Told);
            return new JsonObject { ["last"] = _lastScan.ToString("yyyy-MM-dd"), ["pairs"] = pairs };
        }
    }
}
