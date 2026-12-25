using HarmonyLib;
using Il2CppInterop.Runtime;

namespace RealismOverhaul.Features;

/// Only champions keep their roster together.
///
/// The game freezes a club's roster for 45 days after a success and answers every offer with "they
/// have just won a title". But its success is a place, not a title: the last four of a Major and
/// both finalists of a T1 event (AiMarketRules.StampPostSuccessFreeze). A club that lost the final
/// refused to sell because of a title another club won. Here the freeze holds only for a club that
/// won a Major or a T1 event in those 45 days; freezes already in a save are checked the same way.
[HarmonyPatch]
internal static class TitleFreeze
{
    const int FreezeDays = 45;
    /// The longest a tournament lasts: the search goes by the day it began.
    const int LongestEvent = 65;

    /// One delegate for good: the market's passes ask from the game's own threads.
    static readonly Il2CppSystem.Predicate<DataTournament> Finished = DelegateSupport.ConvertDelegate<Il2CppSystem.Predicate<DataTournament>>(
        new Func<DataTournament, bool>(t => t != null && t.State == TournamentState.Finished && t.Tier is TournamentType.T1 or TournamentType.Major));

    /// Today's answers, by club and freeze: a title won today comes with a new freeze.
    static readonly Dictionary<(string, long), bool> Known = new();
    static long _knownDay;

    public static void Apply(Harmony harmony) => harmony.PatchAll(typeof(TitleFreeze));

    [HarmonyPatch(typeof(AiMarketRules), nameof(AiMarketRules.PostSuccessRosterFrozen)), HarmonyPostfix]
    static void OnlyAfterATitle(DataTeam team, ref bool __result)
    {
        if (!__result || team == null) return;
        try { __result = HasTitle(team); }
        catch (Exception e) { Plugin.Log.LogError($"[TitleFreeze] {e}"); }
    }

    static bool HasTitle(DataTeam team)
    {
        lock (Known)
        {
            var now = GlobalValues.CurrentDate;
            var today = new DateTime(now.Year, now.Month, now.Day);
            if (_knownDay != today.Ticks)
            {
                Known.Clear();
                _knownDay = today.Ticks;
            }
            var key = (team.Id, team.RosterFreezeUntil.Ticks);
            if (Known.TryGetValue(key, out var known)) return known;

            var title = TitleSince(team.Id, today.AddDays(-FreezeDays), today);
            Known[key] = title != null;
            if (title == null) Plugin.Log.LogInfo($"[TitleFreeze] {today:yyyy-MM-dd}: {team.Name} won no title in {FreezeDays} days: its players can leave");
            return title != null;
        }
    }

    static string? TitleSince(string teamId, DateTime from, DateTime today)
    {
        var events = DataTournaments.GetByDateRange(Il(from.AddDays(-LongestEvent)), Il(today), Finished);
        for (var i = 0; events != null && i < events.Count; i++)
        {
            var t = events[i];
            if (t == null || new DateTime(t.DateEnd.Year, t.DateEnd.Month, t.DateEnd.Day) < from) continue;
            var final = t.FinalList; // the prize list, which the game's own freeze reads
            for (var k = 0; final != null && k < final.Count; k++)
                if (final[k] is { Place: 1 } first && first.TeamId == teamId) return t.Name ?? "";
        }
        return null;
    }

    static Il2CppSystem.DateTime Il(DateTime d) => new(d.Year, d.Month, d.Day);
}
