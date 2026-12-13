using HarmonyLib;
using Il2CppInterop.Runtime;
using RealismOverhaul.Infrastructure;
using UnityEngine.UI;

namespace RealismOverhaul.Features;

/// Sponsors of each tier ask for a club of their size, and say what they ask: the game only
/// checks the team's rating (and a CEO roll), so a strong roster got an A-tier sponsor in its
/// first weeks. Each tier now has requirements, all to be met before an offer can be sent:
///
///   D  nothing
///   C  top 120 of the world ranking (VRS)
///   B  top 60; a top-4 finish at a C-tier event or bigger in the last 12 months; a C sponsor or better
///   A  top 25; a top-4 finish at a B-tier event or bigger in the last 12 months; a B sponsor or better
///   S  top 8; a final at an A-tier event or a Major in the last 12 months; an A sponsor
///
/// The sponsor's page lists them, met or not, and its offer button stays off until all are met.
/// The game's own rating check still applies after these.
public static class SponsorTiers
{
    sealed record Rule(int MaxRank, int EventLevel, int MaxPlace, Tier? Sponsor);

    // Event levels: 1 = C-tier (T3), 2 = B-tier (T2), 3 = A-tier (T1), 4 = Major. 0 = no event needed.
    static readonly Dictionary<Tier, Rule> Rules = new()
    {
        [Tier.D] = new(int.MaxValue, 0, 0, null),
        [Tier.C] = new(120, 0, 0, null),
        [Tier.B] = new(60, 1, 4, Tier.C),
        [Tier.A] = new(25, 2, 4, Tier.B),
        [Tier.S] = new(8, 3, 2, Tier.A),
    };

    public static void Apply(Harmony harmony)
    {
        harmony.PatchAll(typeof(SponsorTiers));
        Plugin.Log.LogInfo("[SponsorTiers] patches applied");
    }

    internal static int Level(TournamentType t) => t switch
    {
        TournamentType.Major => 4,
        TournamentType.T1 => 3,
        TournamentType.T2 => 2,
        TournamentType.T3 => 1,
        _ => 0,
    };

    static readonly string[] TierNames = { "D", "C", "B", "A", "S" };
    static string Name(Tier t) => (int)t >= 0 && (int)t < TierNames.Length ? TierNames[(int)t] : t.ToString();

    // ------------------------------------------------------------------ the team's standing

    sealed record Standing(int Rank, IReadOnlyList<(int Level, int Place)> Results, Tier? BestSponsor);

    static Standing? _cache;
    static string? _cacheKey;

    static Standing Of(DataTeam team)
    {
        var key = $"{team.Id}|{GlobalValues.CurrentDate.Ticks}";
        if (_cache != null && _cacheKey == key) return _cache;
        var rank = int.MaxValue;
        try { rank = Vrs.WorldRank(team); }
        catch (Exception e) { Plugin.Log.LogWarning($"[SponsorTiers] world rank: {e.Message}"); }
        _cache = new Standing(rank, Results(team.Id), BestSponsor(team));
        _cacheKey = key;
        return _cache;
    }

    /// The team's places at events that ended in the last 12 months.
    static List<(int, int)> Results(string teamId)
    {
        var d = GlobalValues.CurrentDate;
        var today = new DateTime(d.Year, d.Month, d.Day);
        return ResultsBetween(teamId, today.AddDays(-365), today).Select(r => (r.Level, r.Place)).ToList();
    }

    /// The team's places at events that ended between the two dates (level: Major 4, A 3, B 2, C 1).
    public static List<(int Level, int Place, string Event)> ResultsBetween(string teamId, DateTime from, DateTime to)
    {
        var list = new List<(int, int, string)>();
        try
        {
            var all = DataTournaments.GetByDateRange(Il(from.AddDays(-65)), Il(to),
                DelegateSupport.ConvertDelegate<Il2CppSystem.Predicate<DataTournament>>(new Func<DataTournament, bool>(t => t != null && t.State == TournamentState.Finished)));
            for (var i = 0; all != null && i < all.Count; i++)
            {
                var t = all[i];
                if (t == null) continue;
                var end = new DateTime(t.DateEnd.Year, t.DateEnd.Month, t.DateEnd.Day);
                if (end < from || end > to) continue;
                var places = DataTournaments.HistoryRow.Of(t)?.Places;
                if (places != null && places.ContainsKey(teamId)) list.Add((Level(t.Tier), places[teamId], t.Name ?? ""));
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[SponsorTiers] results: {e.Message}"); }
        return list;
    }

    static Il2CppSystem.DateTime Il(DateTime d) => new(d.Year, d.Month, d.Day);

    static Tier? BestSponsor(DataTeam team)
    {
        Tier? best = null;
        var ids = team.SponsorList;
        for (var i = 0; ids != null && i < ids.Count; i++)
            if (DataSponsors.Get(ids[i]) is { } s && s.Status == SponsorStatus.ContractSigned && (best == null || s.Tier > best))
                best = s.Tier;
        return best;
    }

    // ------------------------------------------------------------------ the requirements

    sealed record Check(bool Met, string Text);

    static List<Check> Checks(DataTeam team, Tier tier)
    {
        var pt = UiKit.IsPortuguese();
        var rule = Rules.TryGetValue(tier, out var r) ? r : Rules[Tier.S];
        var s = Of(team);
        var checks = new List<Check>();
        if (rule.MaxRank < int.MaxValue)
        {
            var you = s.Rank == int.MaxValue ? "-" : $"{s.Rank}";
            checks.Add(new(s.Rank <= rule.MaxRank, pt
                ? $"Top {rule.MaxRank} do ranking mundial (vocês: {you}º)"
                : $"Top {rule.MaxRank} of the world ranking (you: #{you})"));
        }
        if (rule.EventLevel > 0)
        {
            var met = s.Results.Any(x => x.Level >= rule.EventLevel && x.Place >= 1 && x.Place <= rule.MaxPlace);
            var events = rule.EventLevel switch { 1 => "C", 2 => "B", _ => "A" };
            checks.Add(new(met, (pt, rule.MaxPlace) switch
            {
                (true, 2) => $"Final de um evento {events} ou Major nos últimos 12 meses",
                (true, _) => $"Top {rule.MaxPlace} em um evento {events} ou maior nos últimos 12 meses",
                (false, 2) => $"A final at an {events}-tier event or a Major in the last 12 months",
                _ => $"Top {rule.MaxPlace} at a {events}-tier event or bigger in the last 12 months",
            }));
        }
        if (rule.Sponsor is { } need)
        {
            var met = s.BestSponsor is { } b && b >= need;
            checks.Add(new(met, pt
                ? $"Um patrocinador {Name(need)}{(need == Tier.A ? "" : " ou maior")} com contrato"
                : $"A {Name(need)}{(need == Tier.A ? "" : " or better")} sponsor under contract"));
        }
        if (tier >= Tier.B && BankLoans.SponsorWorry() is { } worry)
            checks.Add(new(false, worry));
        return checks;
    }

    static bool Meets(DataTeam team, Tier tier) => Checks(team, tier).All(c => c.Met);

    // ------------------------------------------------------------------ the offer

    /// An offer the sponsor would not read is not sent.
    [HarmonyPatch(typeof(SponsorsEventEngine), nameof(SponsorsEventEngine.SendOffer)), HarmonyPrefix]
    static bool SendOfferPrefix(DataSponsor sponsor)
    {
        try
        {
            var team = GlobalValues.DataTeam;
            if (sponsor == null || team == null || Meets(team, sponsor.Tier)) return true;
            Plugin.Log.LogInfo($"[SponsorTiers] offer to {sponsor.Name} ({Name(sponsor.Tier)}) not sent: requirements not met");
            return false;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[SponsorTiers] offer: {e}");
            return true;
        }
    }

    // ------------------------------------------------------------------ the sponsor's page

    [HarmonyPatch(typeof(ChooseOfSponsors), nameof(ChooseOfSponsors.ChooseSponor)), HarmonyPostfix]
    static void ChoosePostfix(ChooseOfSponsors __instance) => Show(__instance);

    [HarmonyPatch(typeof(ChooseOfSponsors), nameof(ChooseOfSponsors.RenewStatus)), HarmonyPostfix]
    static void RenewPostfix(ChooseOfSponsors __instance) => Show(__instance);

    const string Marker = "\n\n<size=85%><b>";
    const string BlockName = "RealismOverhaul.SponsorRequirements";
    const float BlockFontSize = 17f, BlockLineHeight = 24f;

    static void Show(ChooseOfSponsors view)
    {
        try
        {
            var sponsor = view._currentSponsor;
            var team = GlobalValues.DataTeam;
            var details = view._detailsTxt;
            if (sponsor == null || team == null || details == null) return;
            // Older versions wrote the list into the description: take it out.
            var text = details.text ?? "";
            var cut = text.IndexOf(Marker, StringComparison.Ordinal);
            if (cut >= 0) details.text = text[..cut];

            var checks = Checks(team, sponsor.Tier);
            var signed = sponsor.Status == SponsorStatus.ContractSigned;
            var visible = checks.Count > 0 && !signed;
            var body = "";
            if (visible)
            {
                var pt = UiKit.IsPortuguese();
                var lines = string.Join("\n", checks.Select(c =>
                    $"<color={(c.Met ? "#4CD964" : "#FF5A4F")}>{(c.Met ? "+" : "-")} {c.Text}</color>"));
                body = $"<b>{(pt ? $"Requisitos de um patrocinador {Name(sponsor.Tier)}" : $"{Name(sponsor.Tier)}-tier sponsor requirements")}</b>\n{lines}";
            }
            var block = Block(details);
            block.text = body;
            block.gameObject.SetActive(visible);
            Reflow(block, visible ? (checks.Count + 1) * BlockLineHeight + 14f : 0f);

            if (!signed && view._offerBtn?.GetComponent<Button>() is { } button && sponsor.Status == SponsorStatus.Available)
                button.interactable = checks.All(c => c.Met);
        }
        catch (Exception e) { Plugin.Log.LogError($"[SponsorTiers] sponsor page: {e}"); }
    }

    /// A text of its own, at a readable size, right under the description (whose box shrinks
    /// its font to fit). The info panel places its parts at fixed positions.
    static TMPro.TMP_Text Block(TMPro.TMP_Text details)
    {
        var panel = details.transform.parent;
        var found = panel.Find(BlockName);
        if (found != null) return found.GetComponent<TMPro.TMP_Text>();
        var desc = details.rectTransform;
        var (_, bottom) = Span(panel, desc);
        var rt = UiKit.Rect(panel, BlockName, new(0, 1), new(1, 1), new(0.5f, 1), UnityEngine.Vector2.zero, new(0, 120));
        // Under the logo and the description, as wide as the panel's lines.
        rt.anchoredPosition = new UnityEngine.Vector2(0, -(PanelTop(panel) - bottom) - 6f);
        rt.sizeDelta = new UnityEngine.Vector2(-60f, 120f);
        var t = rt.gameObject.AddComponent<TMPro.TextMeshProUGUI>();
        t.font = details.font;
        t.fontSharedMaterial = details.fontSharedMaterial;
        t.fontSize = BlockFontSize;
        t.enableAutoSizing = false;
        t.enableWordWrapping = true;
        t.color = UnityEngine.Color.white;
        t.alignment = TMPro.TextAlignmentOptions.TopLeft;
        t.raycastTarget = false;
        _below.Clear();
        for (var i = 0; i < panel.childCount; i++)
        {
            var c = panel.GetChild(i).GetComponent<UnityEngine.RectTransform>();
            if (c == null || c == rt || c == desc) continue;
            var (cTop, _) = Span(panel, c);
            if (cTop < bottom + 1f) _below.Add(c);
        }
        _shift = 0f;
        Plugin.Log.LogInfo($"[SponsorTiers] requirements under the description; {_below.Count} parts of the panel move down to make room");
        return t;
    }

    static readonly List<UnityEngine.RectTransform> _below = new();
    static float _shift;

    /// The parts under the description move down by the list's height (back up when it is hidden).
    static void Reflow(TMPro.TMP_Text block, float height)
    {
        var delta = height - _shift;
        if (Math.Abs(delta) < 0.5f) return;
        foreach (var c in _below)
            if (c != null) c.anchoredPosition -= new UnityEngine.Vector2(0, delta);
        _shift = height;
        block.rectTransform.sizeDelta = new UnityEngine.Vector2(block.rectTransform.sizeDelta.x, Math.Max(height, 1f));
    }

    /// Top and bottom of a part, in the panel's local space.
    static (float Top, float Bottom) Span(UnityEngine.Transform panel, UnityEngine.RectTransform part)
    {
        var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<UnityEngine.Vector3>(4);
        part.GetWorldCorners(corners);
        float top = float.MinValue, bottom = float.MaxValue;
        for (var i = 0; i < 4; i++)
        {
            var y = panel.InverseTransformPoint(corners[i]).y;
            top = Math.Max(top, y);
            bottom = Math.Min(bottom, y);
        }
        return (top, bottom);
    }

    static float PanelTop(UnityEngine.Transform panel)
    {
        var rt = panel.GetComponent<UnityEngine.RectTransform>();
        return rt.rect.yMax;
    }

    [HarmonyPatch(typeof(ChooseOfSponsors), nameof(ChooseOfSponsors.ChooseSponor)), HarmonyPostfix, HarmonyPriority(Priority.Last)]
    static void Dump(ChooseOfSponsors __instance)
    {
        if (!Plugin.Flags.DumpUi.Value) return;
        UiDump.Dump("Sponsors (ChooseOfSponsors)", __instance);
        if (__instance.infoGo != null)
        {
            var root = __instance.infoGo.transform;
            if (root.parent != null) root = root.parent;
            UiDump.Dump("Sponsor info panel (ChooseOfSponsors.infoGo)", root);
        }
    }
}
