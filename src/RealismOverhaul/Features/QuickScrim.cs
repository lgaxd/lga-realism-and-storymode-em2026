using HarmonyLib;
using RealismOverhaul.Infrastructure;
using UnityEngine;

namespace RealismOverhaul.Features;

/// Simulated scrims: the home screen's scrim invite gets a "Simulate" button next to "Play".
///
/// A scrim is a TRAINING match the game creates (HomeSkrimInvite.StartMatch) and then plays in the
/// 3D match scene; at the end, the scene calls MatchesEngine.EndMatch, which grants the scrim's map
/// training. Simulate runs the same invite (with its checks: no official match today, five fit
/// players), but instead of loading the scene resolves the match the way the game's own "fast
/// result" does for official matches (MatchesEngine.FastSimulation), so the training is the same.
public static class QuickScrim
{
    static bool _simulateNext;

    public static void Apply(Harmony harmony) => harmony.PatchAll(typeof(QuickScrim));

    [HarmonyPatch(typeof(HomeSkrimInvite), nameof(HomeSkrimInvite.Setup)), HarmonyPostfix]
    static void AddButton(HomeSkrimInvite __instance)
    {
        try
        {
            var t = __instance.transform;
            if (t.Find("RO_SimulateScrim") != null) return;
            var invite = __instance;
            UiKit.TextButton(t, "RO_SimulateScrim", __instance.titleTxt, UiKit.IsPortuguese() ? "Simular" : "Simulate", 14,
                new Vector2(1, 0), new Vector2(1, 0), new Vector2(1, 0), new Vector2(-8, 8), new Vector2(96, 26),
                () => Simulate(invite));
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[QuickScrim] button: {e.Message}"); }
    }

    static void Simulate(HomeSkrimInvite invite)
    {
        _simulateNext = true;
        try { invite.ClickPlay(); }
        finally { _simulateNext = false; }
    }

    [HarmonyPatch(typeof(SceneController), nameof(SceneController.LoadScene)), HarmonyPrefix]
    static bool SkipScene()
    {
        if (!_simulateNext) return true;
        _simulateNext = false;
        try
        {
            var match = GlobalValues.CurrentMatch;
            var engine = MatchesEngine.Instance;
            if (match == null || engine == null) return true;
            _series = null;
            _capturing = true;
            try { engine.FastSimulation(); }
            finally { _capturing = false; }
            var us = GlobalValues.DataTeam;
            var weAreTeam1 = match.Team1Id == us?.Id;
            var ourId = weAreTeam1 ? match.Team1Id : match.Team2Id;
            var theirId = weAreTeam1 ? match.Team2Id : match.Team1Id;
            var opponent = (weAreTeam1 ? match.Team2 : match.Team1)?.Name ?? "";
            var pt = UiKit.IsPortuguese();
            var text = Result(match, ourId, theirId, weAreTeam1, pt);
            PopupCreator.Instance?.ShowNotification(
                pt ? $"Treino contra {opponent}: {text}. O ganho de treino nos mapas foi aplicado."
                   : $"Scrim against {opponent}: {text}. Map training was applied.",
                pt ? "Treino simulado" : "Scrim simulated");
            MainWindows.Instance?.RenewCurrentWindow();
            return false;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[QuickScrim] {e}");
            return true; // play it in the scene after all
        }
    }

    static bool _capturing;
    static SeriesResult? _series;

    /// The fast result of a scrim decides only who wins each map (MatchOddsCalculator): no rounds
    /// are played, and the match keeps no score or map stats. Keep that decision to report it.
    [HarmonyPatch(typeof(MatchOddsCalculator), nameof(MatchOddsCalculator.Resolve)), HarmonyPostfix]
    static void Resolved(SeriesResult __result) => Capture(__result);

    [HarmonyPatch(typeof(MatchOddsCalculator), nameof(MatchOddsCalculator.ResolveFrom)), HarmonyPostfix]
    static void ResolvedFrom(SeriesResult __result) => Capture(__result);

    [HarmonyPatch(typeof(MatchOddsCalculator), nameof(MatchOddsCalculator.ForcedResult)), HarmonyPostfix]
    static void Forced(SeriesResult __result) => Capture(__result);

    static readonly List<(int A, int B)> _rounds = new();

    /// Keeps the series and gives each map a round score: rounds drawn with the game's own round
    /// model (MatchAIGenerator.ContinueRoundWinners, no player stats) at the map's chance, redrawn
    /// until they agree with the winner the game decided. The scores go into the match before
    /// EndMatch, so the game's own result screens show them instead of 0 x 0.
    static void Capture(SeriesResult? series)
    {
        if (!_capturing || series == null) return;
        _series = series;
        _rounds.Clear();
        try
        {
            var plan = series.Plan;
            var winners = series.MapWinnersTeamOne;
            if (plan == null || winners == null) return;
            var match = GlobalValues.CurrentMatch;
            for (var i = 0; i < winners.Count; i++)
            {
                double chance;
                try { chance = plan.Team1MapChances[i]; } catch { chance = 0.5; }
                MapType map;
                try { map = plan.Maps[i]; } catch { map = default; }
                var winnerId = winners[i] ? plan.Team1Id : plan.Team2Id;
                // The map as the game generates it for AI matches (rounds, kills, MVP), attached to
                // the match so every screen shows it as a played map.
                var record = match == null ? null : GenerateMap(match, plan.Team1Id, plan.Team2Id, map, winnerId);
                if (record != null)
                {
                    match!.AddMapStats(record);
                    _rounds.Add((record.GetTeamScore(plan.Team1Id), record.GetTeamScore(plan.Team2Id)));
                    continue;
                }
                // Else only the rounds, at the round chance that gives this map chance.
                var roundChance = MatchAIGenerator.RoundChanceForMapChance(chance);
                int a = 0, b = 0;
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    a = 0; b = 0;
                    MatchAIGenerator.ContinueRoundWinners(plan.Team1Id, plan.Team2Id, ref a, ref b, roundChance, map, Side.CT, 1);
                    if (a > b == winners[i]) break;
                }
                if (a > b != winners[i]) (a, b) = (b, a);
                _rounds.Add((a, b));
            }
            if (match == null) return;
            if (winners.Count == 1) { match.Team1Score = _rounds[0].A; match.Team2Score = _rounds[0].B; }
            else { match.Team1Score = series.Team1Score; match.Team2Score = series.Team2Score; }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[QuickScrim] rounds: {e.Message}"); }
    }

    static MapOverallRecord? GenerateMap(DataMatch match, string team1Id, string team2Id, MapType map, string winnerId)
    {
        try
        {
            var t1 = match.Team1Id == team1Id ? match.Team1 : match.Team2;
            var t2 = match.Team1Id == team1Id ? match.Team2 : match.Team1;
            if (t1 == null || t2 == null) return null;
            var p1 = t1.GetMainSquadPlayers();
            var p2 = t2.GetMainSquadPlayers();
            if (p1 == null || p2 == null || p1.Count == 0 || p2.Count == 0) return null;
            return MatchAIGenerator.GenerateMapStats(GlobalValues.CurrentDate, map,
                team1Id, p1.Cast<Il2CppSystem.Collections.Generic.IReadOnlyList<DataPlayer>>(),
                team2Id, p2.Cast<Il2CppSystem.Collections.Generic.IReadOnlyList<DataPlayer>>(),
                t1.CalculateTeamPower(), t2.CalculateTeamPower(), winnerId,
                new Il2CppSystem.Nullable<float>(), 1f, 1f, null);
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[QuickScrim] map stats: {e.Message}");
            return null;
        }
    }

    /// "Win on Train (62% chance)": from the series the game drew; else from the match itself.
    static string Result(DataMatch match, string ourId, string theirId, bool weAreTeam1, bool pt)
    {
        var series = _series;
        _series = null;
        if (series != null)
        {
            try
            {
                var plan = series.Plan;
                var t1 = plan?.Team1Id;
                var usT1 = t1 == null ? weAreTeam1 : t1 == ourId;
                var wonSeries = series.IsTeamOneWon == usT1;
                var parts = new List<string>();
                var winners = series.MapWinnersTeamOne;
                for (var i = 0; winners != null && i < winners.Count; i++)
                {
                    // The plan's lists are Il2Cpp IReadOnlyLists (no Count): one entry per map played.
                    string map;
                    try { map = plan!.Maps[i].ToString(); } catch { map = $"#{i + 1}"; }
                    float chance;
                    try { chance = plan!.Team1MapChances[i]; } catch { chance = -1f; }
                    if (chance >= 0 && !usT1) chance = 1 - chance;
                    var mapWon = winners[i] == usT1;
                    var score = "";
                    if (i < _rounds.Count)
                    {
                        var (a, b) = _rounds[i];
                        score = usT1 ? $"{a} x {b} " : $"{b} x {a} ";
                    }
                    parts.Add((mapWon ? (pt ? "vitória " : "won ") : (pt ? "derrota " : "lost ")) + score + (pt ? "em " : "on ") + map +
                              (chance >= 0 ? (pt ? $" ({chance:P0} de chance)" : $" ({chance:P0} chance)") : ""));
                }
                Plugin.Log.LogInfo($"[QuickScrim] result: {(wonSeries ? "won" : "lost")} - {string.Join(", ", parts)}");
                if (parts.Count == 1) return parts[0].Substring(0, 1).ToUpper() + parts[0].Substring(1);
                int ours = usT1 ? series.Team1Score : series.Team2Score, theirs = usT1 ? series.Team2Score : series.Team1Score;
                return $"{(wonSeries ? (pt ? "Vitória" : "Win") : (pt ? "Derrota" : "Loss"))} {ours} x {theirs} ({string.Join(", ", parts)})";
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[QuickScrim] series: {e.Message}"); }
        }
        var maps = new List<string>();
        int mapsWon = 0, mapsLost = 0;
        var stats = match.MapStats;
        for (var i = 0; stats != null && i < stats.Count; i++)
        {
            var m = stats[i];
            if (m == null) continue;
            int ours = m.GetTeamScore(ourId), theirs = m.GetTeamScore(theirId);
            var mapWinner = m.WinnerTeamId;
            if (mapWinner == ourId || (string.IsNullOrEmpty(mapWinner) && ours > theirs)) mapsWon++;
            else if (mapWinner == theirId || ours < theirs) mapsLost++;
            maps.Add($"{ours} x {theirs} ({m.Map})");
        }
        var winner = match.WinnerId;
        bool? won = !string.IsNullOrEmpty(winner) ? winner == ourId
                  : mapsWon != mapsLost ? mapsWon > mapsLost
                  : match.Team1Score != match.Team2Score ? (match.Team1Score > match.Team2Score) == weAreTeam1
                  : null;
        Plugin.Log.LogInfo($"[QuickScrim] result: winner '{winner}', series {match.Team1Score}-{match.Team2Score}, " +
                           $"maps [{string.Join(", ", maps)}] (we are team {(weAreTeam1 ? 1 : 2)})");
        var verdict = won switch { true => pt ? "Vitória" : "Win", false => pt ? "Derrota" : "Loss", _ => pt ? "Resultado não registrado:" : "Result not recorded:" };
        if (maps.Count > 0) return $"{verdict} {string.Join(", ", maps)}";
        var ourSeries = weAreTeam1 ? match.Team1Score : match.Team2Score;
        var theirSeries = weAreTeam1 ? match.Team2Score : match.Team1Score;
        return ourSeries + theirSeries > 0 ? $"{verdict} {ourSeries} x {theirSeries}" : verdict.TrimEnd(':');
    }
}
