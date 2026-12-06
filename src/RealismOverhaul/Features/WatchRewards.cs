using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.Features;

/// What watching your own official match gives, over simulating it (ADR 0008).
///
/// A match counts as watched when it is played in the match scene from start to end: its rounds go
/// through the scene's MatchStatsRecorder (simulated matches never create one), and the user did not
/// leave it half way (MatchesEngine.FinishAbandonedMap). Scrims (TRAINING) never count. Each watched
/// match gives three things, told in one email from the coach:
///
/// - Team Bond: every player who played gains bond (more for a win, clutches won, a comeback). The
///   lineup's average bond makes the team up to BondMaxBonus stronger, in watched matches (as the
///   scene's attribute multiplier, the way home advantage works) and in simulated ones (MatchPower).
///   Bond fades a little every day, and a player who changes clubs starts again from zero.
/// - Coach Reading: the head coach gains experience. Each level makes the team's SIMULATED matches
///   CoachBonusPerLevel stronger (he already knows how the team plays) and raises one of his own
///   coaching attributes, so he trains better too.
/// - Video Review: the moments that cost rounds (clutches lost, opening deaths, pistol rounds lost)
///   become a week of faster training (x VodTrainingBoost) for that player in that attribute.
public static class WatchRewards
{
    const float BondMaxBonus = 0.03f;
    const float BondDecayPerDay = 0.1f;
    const float CoachBonusPerLevel = 0.005f;
    static readonly int[] CoachLevels = { 3, 8, 15, 25, 40 };
    const float VodTrainingBoost = 1.5f;
    const int VodDays = 7;

    sealed class Session
    {
        public string Key = "", TeamId = "";
        public bool OursIsTeam1, Abandoned;
        public int Rounds, ClutchesWon, MapsWon, Score, Against, WorstDeficit;
        public bool Comeback;
        public readonly HashSet<string> Players = new();
        public readonly Dictionary<string, int> ClutchesLost = new(), OpeningDeaths = new(), PistolDeaths = new();
    }

    static Session? _session;
    static readonly Dictionary<string, (string Team, float Bond)> _bond = new();
    static readonly Dictionary<string, int> _coachXp = new();
    static readonly Dictionary<(string Player, AttributeType Attr), DateTime> _vod = new();
    static DateTime _lastDay;

    public static void Apply(Harmony harmony)
    {
        Sidecar.Register(new Section());
        MatchPower.Apply(harmony);
        MatchPower.Register("TeamBond", BondContribution);
        MatchPower.Register("CoachReading", CoachContribution);
        harmony.PatchAll(typeof(WatchRewards));
    }

    // --- recording the watched match ---

    static Session? SessionFor(MatchStatsRecorder rec)
    {
        var match = rec._match;
        if (match == null || match.Type == TypeMatch.TRAINING) return null;
        var key = MatchPower.Key(match);
        if (_session?.Key == key) return _session;
        var t1 = DataTeams.Get(rec._team1Id);
        var t2 = DataTeams.Get(rec._team2Id);
        var ours1 = t1 != null && DataTeam.IsOwnedByUser(t1);
        var ours2 = t2 != null && DataTeam.IsOwnedByUser(t2);
        if (!ours1 && !ours2) return null; // watching other teams play: nothing to learn about ours
        _session = new Session { Key = key, TeamId = ours1 ? rec._team1Id : rec._team2Id, OursIsTeam1 = ours1 };
        Plugin.Log.LogInfo($"[WatchRewards] watching {match.Team1?.Name} vs {match.Team2?.Name}");
        return _session;
    }

    [HarmonyPatch(typeof(MatchStatsRecorder), nameof(MatchStatsRecorder.StartRecordingNewMapInternal)), HarmonyPostfix]
    static void NewMap(MatchStatsRecorder __instance)
    {
        try
        {
            if (SessionFor(__instance) is not { } s) return;
            s.Score = s.Against = s.WorstDeficit = 0;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[WatchRewards] new map: {e.Message}"); }
    }

    [HarmonyPatch(typeof(MatchStatsRecorder), nameof(MatchStatsRecorder.FinishRecordingRoundInternal)), HarmonyPrefix]
    static void RoundOver(MatchStatsRecorder __instance, ResultType teamOneResult, ResultType teamTwoResult)
    {
        try
        {
            if (SessionFor(__instance) is not { } s) return;
            var won = (s.OursIsTeam1 ? teamOneResult : teamTwoResult) == ResultType.Win;
            s.Rounds++;
            if (won) s.Score++; else s.Against++;
            s.WorstDeficit = Math.Max(s.WorstDeficit, s.Against - s.Score);
            var ours = s.OursIsTeam1 ? __instance._team1PlayerIds : __instance._team2PlayerIds;
            var records = __instance._tempRoundRecods;
            if (ours == null || records == null) return;
            foreach (var id in records.Keys)
            {
                if (!ours.Contains(id)) continue;
                var r = records[id];
                if (r == null) continue;
                s.Players.Add(id);
                if (r.ClutchType > 0)
                {
                    if (won) s.ClutchesWon++;
                    else Count(s.ClutchesLost, id);
                }
                if (r.IsDeadFirst) Count(s.OpeningDeaths, id);
                if (!won && r.IsDead && r.RoundType == RoundType.Pistol) Count(s.PistolDeaths, id);
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[WatchRewards] round: {e.Message}"); }
    }

    static void Count(Dictionary<string, int> d, string id) => d[id] = d.TryGetValue(id, out var n) ? n + 1 : 1;

    [HarmonyPatch(typeof(MatchStatsRecorder), nameof(MatchStatsRecorder.FinishRecordingMapInternal)), HarmonyPrefix]
    static void MapOver(MatchStatsRecorder __instance, int teamOneScore, int teamTwoScore)
    {
        try
        {
            if (SessionFor(__instance) is not { } s) return;
            var ours = s.OursIsTeam1 ? teamOneScore : teamTwoScore;
            var theirs = s.OursIsTeam1 ? teamTwoScore : teamOneScore;
            if (ours <= theirs) return;
            s.MapsWon++;
            if (s.WorstDeficit >= 5) s.Comeback = true;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[WatchRewards] map: {e.Message}"); }
    }

    [HarmonyPatch(typeof(MatchesEngine), nameof(MatchesEngine.FinishAbandonedMap)), HarmonyPrefix]
    static void Abandoned(DataMatch match)
    {
        if (_session != null && match != null && _session.Key == MatchPower.Key(match)) _session.Abandoned = true;
    }

    [HarmonyPatch(typeof(MatchesEngine), nameof(MatchesEngine.EndMatch), typeof(DataMatch), typeof(SeriesResult), typeof(bool)), HarmonyPostfix]
    static void MatchOver(DataMatch match)
    {
        var s = _session;
        if (s == null || match == null || s.Key != MatchPower.Key(match)) return;
        _session = null;
        try
        {
            if (s.Abandoned || s.Rounds < 8)
            {
                Plugin.Log.LogInfo($"[WatchRewards] match left before the end ({s.Rounds} rounds watched): no reward");
                return;
            }
            Award(s, match);
        }
        catch (Exception e) { Plugin.Log.LogError($"[WatchRewards] {e}"); }
    }

    // --- the rewards ---

    static void Award(Session s, DataMatch match)
    {
        var team = DataTeams.Get(s.TeamId);
        if (team == null) return;
        var won = match.WinnerId == s.TeamId;
        var pt = UiKit.IsPortuguese();
        var lines = new List<string>();

        // Team Bond
        var gain = 2f + (won ? 2f : 0f) + Math.Min(3, s.ClutchesWon) + (s.Comeback ? 2f : 0f);
        gain = Math.Min(8f, gain);
        foreach (var id in s.Players)
        {
            var before = _bond.TryGetValue(id, out var b) && b.Team == s.TeamId ? b.Bond : 0f;
            _bond[id] = (s.TeamId, Math.Min(100f, before + gain));
        }
        var bond = LineupBond(team);
        var why = new List<string>();
        if (won) why.Add(pt ? "vitória" : "a win");
        if (s.ClutchesWon > 0) why.Add(pt ? $"{s.ClutchesWon} clutch(es) vencido(s)" : $"{s.ClutchesWon} clutch(es) won");
        if (s.Comeback) why.Add(pt ? "virada" : "a comeback");
        lines.Add(pt
            ? $"Coesão do elenco: +{gain:0} ({(why.Count > 0 ? string.Join(", ", why) : "vocês passaram por isso juntos")}). Coesão da equipe titular: {bond:0}/100, o que vale +{BondFactorOf(bond) * 100 - 100:0.0}% de força."
            : $"Team bond: +{gain:0} ({(why.Count > 0 ? string.Join(", ", why) : "you went through it together")}). Main lineup bond: {bond:0}/100, worth +{BondFactorOf(bond) * 100 - 100:0.0}% strength.");

        // Coach Reading
        var coach = DataStaffs.GetByRoleAndTeam(StaffRole.Coach, s.TeamId);
        if (coach != null)
        {
            var big = match.Type is TypeMatch.FINAL or TypeMatch.SEMI_FINAL or TypeMatch.UB_FINAL or TypeMatch.UB_GRAND_FINAL or TypeMatch.LB_FINAL;
            var before = CoachLevel(coach.Id);
            _coachXp[coach.Id] = (_coachXp.TryGetValue(coach.Id, out var xp) ? xp : 0) + (big ? 2 : 1);
            var level = CoachLevel(coach.Id);
            var next = level < CoachLevels.Length ? CoachLevels[level] - _coachXp[coach.Id] : 0;
            if (level > before)
            {
                var raised = RaiseCoach(coach);
                lines.Add(pt
                    ? $"Leitura de jogo do técnico subiu para o nível {level}: as partidas simuladas ficam +{level * CoachBonusPerLevel * 100:0.0}% mais fortes{(raised != null ? $", e o atributo {raised} dele melhorou" : "")}."
                    : $"The coach's game reading reached level {level}: simulated matches are +{level * CoachBonusPerLevel * 100:0.0}% stronger{(raised != null ? $", and his {raised} improved" : "")}.");
            }
            else
                lines.Add(pt
                    ? $"Leitura de jogo do técnico: nível {level}{(next > 0 ? $" (faltam {next} partida(s) assistida(s) para o próximo)" : " (máximo)")}."
                    : $"Coach's game reading: level {level}{(next > 0 ? $" ({next} more watched match(es) to the next)" : " (top level)")}.");
        }

        // Video Review
        var found = VideoReview(s);
        var until = Today().AddDays(VodDays);
        foreach (var (player, attr, reasonPt, reasonEn) in found)
        {
            _vod[(player, attr)] = until;
            var nick = DataPlayers.Get(player)?.Nick ?? player;
            lines.Add(pt
                ? $"Revisão de vídeo: {nick} {reasonPt}. Por {VodDays} dias, o treino de {attr} dele rende {VodTrainingBoost:0.0}x (inclua {attr} no plano de treino dele)."
                : $"Video review: {nick} {reasonEn}. For {VodDays} days his {attr} training gains {VodTrainingBoost:0.0}x (put {attr} in his training plan).");
        }
        if (found.Count == 0)
            lines.Add(pt ? "Revisão de vídeo: nenhum erro recorrente para corrigir nesta partida." : "Video review: no recurring mistake to work on from this match.");

        Plugin.Log.LogInfo($"[WatchRewards] {team.Name}: {s.Rounds} rounds watched; " + string.Join(" | ", lines));
        Email(coach, pt ? "Análise da partida assistida" : "Review of the watched match", string.Join("\n\n", lines));
    }

    static List<(string Player, AttributeType Attr, string Pt, string En)> VideoReview(Session s)
    {
        var all = new List<(float Score, string Player, AttributeType Attr, string Pt, string En)>();
        foreach (var (id, n) in s.ClutchesLost)
            all.Add((2f * n, id, AttributeType.Clutch, $"perdeu {n} clutch(es)", $"lost {n} clutch(es)"));
        var openingLimit = Math.Max(3, s.Rounds / 8);
        foreach (var (id, n) in s.OpeningDeaths)
            if (n >= openingLimit) all.Add((n, id, AttributeType.Skill, $"morreu primeiro em {n} rounds", $"died first in {n} rounds"));
        foreach (var (id, n) in s.PistolDeaths)
            if (n >= 2) all.Add((1.5f * n, id, AttributeType.Pistol, $"caiu em {n} rounds de pistol perdidos", $"fell in {n} lost pistol rounds"));
        var picked = new List<(string, AttributeType, string, string)>();
        var players = new HashSet<string>();
        foreach (var f in all.OrderByDescending(f => f.Score))
        {
            if (picked.Count == 2) break;
            if (players.Add(f.Player)) picked.Add((f.Player, f.Attr, f.Pt, f.En));
        }
        return picked;
    }

    static string? RaiseCoach(DataStaff coach)
    {
        var attrs = coach.Attributes;
        var pool = TrainingEventEngine.GetTrainablePool(StaffRole.Coach);
        if (attrs == null || pool == null) return null;
        AttributeType? low = null;
        var lowValue = float.MaxValue;
        for (var i = 0; i < pool.Length; i++)
        {
            var v = attrs.GetValue(pool[i]);
            if (v > 0 && v < lowValue) { lowValue = v; low = pool[i]; }
        }
        if (low is not { } type) return null;
        var max = Attributes.MaxValue;
        var step = max >= 50 ? 3f : 1f;
        attrs.SetValue(type, Math.Min(max, lowValue + step), false, false);
        Plugin.Log.LogInfo($"[WatchRewards] coach {coach.Nick}: {type} {lowValue:0.#} -> {Math.Min(max, lowValue + step):0.#}");
        return type.ToString();
    }

    static void Email(DataStaff? coach, string subject, string body)
    {
        try
        {
            var author = coach != null ? EmailAuthorFactory.Create(coach) : EmailAuthorFactory.CreateNews();
            var email = new DataEmail(author, true, new AcknowledgementContent());
            email = DataEmailBuilder.WithSubject(email, subject);
            email = DataEmailBuilder.WithBodyBeforeContent(email, body);
            DataEmails.Add(email);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[WatchRewards] email: {e.Message}"); }
    }

    // --- effects ---

    static List<DataPlayer> Lineup(DataTeam team)
    {
        var five = new List<DataPlayer>();
        var squad = team.MainSquad;
        if (squad == null) return five;
        for (var i = 0; i < squad.Count && five.Count < 5; i++)
            if (DataPlayers.Get(squad[i]) is { } p) five.Add(p);
        return five;
    }

    static float LineupBond(DataTeam team)
    {
        var five = Lineup(team);
        if (five.Count == 0) return 0f;
        return five.Sum(p => _bond.TryGetValue(p.Id, out var b) && b.Team == team.Id ? b.Bond : 0f) / five.Count;
    }

    static float BondFactorOf(float bond) => 1f + BondMaxBonus * bond / 100f;

    static IReadOnlyDictionary<string, float>? BondContribution(DataMatch match, DataTeam team)
    {
        if (!DataTeam.IsOwnedByUser(team)) return null;
        var factor = BondFactorOf(LineupBond(team));
        if (factor <= 1.0001f) return null;
        return Lineup(team).ToDictionary(p => p.Id, _ => factor);
    }

    static int CoachLevel(string staffId)
    {
        var xp = _coachXp.TryGetValue(staffId, out var x) ? x : 0;
        var level = 0;
        while (level < CoachLevels.Length && xp >= CoachLevels[level]) level++;
        return level;
    }

    static IReadOnlyDictionary<string, float>? CoachContribution(DataMatch match, DataTeam team)
    {
        if (!DataTeam.IsOwnedByUser(team)) return null;
        var coach = DataStaffs.GetByRoleAndTeam(StaffRole.Coach, team.Id);
        var level = coach == null ? 0 : CoachLevel(coach.Id);
        if (level == 0) return null;
        var factor = 1f + level * CoachBonusPerLevel;
        return Lineup(team).ToDictionary(p => p.Id, _ => factor);
    }

    // Watched matches read players through the scene's own attribute multiplier (home advantage).
    [HarmonyPatch(typeof(SimulationMod), nameof(SimulationMod.GetSkillFloat)), HarmonyPrefix]
    static void WatchedBond(DataPlayer playersData, ref float attributeMultiplier)
    {
        try
        {
            if (playersData == null || string.IsNullOrEmpty(playersData.TeamId)) return;
            if (!_bond.TryGetValue(playersData.Id, out var b) || b.Team != playersData.TeamId) return;
            var team = DataTeams.Get(playersData.TeamId);
            if (team == null || !DataTeam.IsOwnedByUser(team)) return;
            attributeMultiplier *= BondFactorOf(LineupBondCached(team));
        }
        catch { }
    }

    static (string Team, int Frame, float Bond) _bondCache;

    static float LineupBondCached(DataTeam team)
    {
        var frame = UnityEngine.Time.frameCount;
        if (_bondCache.Team == team.Id && _bondCache.Frame == frame) return _bondCache.Bond;
        _bondCache = (team.Id, frame, LineupBond(team));
        return _bondCache.Bond;
    }

    [HarmonyPatch(typeof(TrainingEventEngine), nameof(TrainingEventEngine.ComputeDailyTrainingDelta),
        typeof(DataPlayer), typeof(float), typeof(float), typeof(AttributeType), typeof(float)), HarmonyPostfix]
    static void VodTraining(DataPlayer player, AttributeType attribute, ref float __result)
    {
        if (__result <= 0f || player == null || _vod.Count == 0) return;
        if (_vod.TryGetValue((player.Id, attribute), out var until) && Today() <= until) __result *= VodTrainingBoost;
    }

    static DateTime Today()
    {
        var d = GlobalValues.CurrentDate;
        return new DateTime(d.Year, d.Month, d.Day);
    }

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        try
        {
            var today = Today();
            if (today == _lastDay) return;
            var days = _lastDay == default ? 1 : Math.Clamp((today - _lastDay).Days, 1, 30);
            _lastDay = today;
            foreach (var id in _bond.Keys.ToList())
            {
                var (team, bond) = _bond[id];
                var p = DataPlayers.Get(id);
                bond -= BondDecayPerDay * days;
                if (bond <= 0f || p == null || p.TeamId != team) _bond.Remove(id);
                else _bond[id] = (team, bond);
            }
            foreach (var key in _vod.Where(v => v.Value < today).Select(v => v.Key).ToList()) _vod.Remove(key);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[WatchRewards] daily: {e.Message}"); }
    }

    sealed class Section : Sidecar.ISection
    {
        public string Name => "watchRewards";

        public void Load(JsonNode? data)
        {
            _bond.Clear(); _coachXp.Clear(); _vod.Clear(); _session = null; _lastDay = default;
            if (data is not JsonObject o) return;
            foreach (var (id, n) in o["bond"] as JsonObject ?? new JsonObject())
                if (n is JsonObject b && b["t"]?.GetValue<string>() is { } t) _bond[id] = (t, b["b"]?.GetValue<float>() ?? 0f);
            foreach (var (id, n) in o["coach"] as JsonObject ?? new JsonObject())
                if (n != null) _coachXp[id] = n.GetValue<int>();
            foreach (var n in o["vod"] as JsonArray ?? new JsonArray())
                if (n is JsonObject v && v["p"]?.GetValue<string>() is { } p && Enum.TryParse<AttributeType>(v["a"]?.GetValue<string>(), out var a)
                    && DateTime.TryParse(v["u"]?.GetValue<string>(), out var u))
                    _vod[(p, a)] = u;
        }

        public JsonNode? Save()
        {
            if (_bond.Count == 0 && _coachXp.Count == 0 && _vod.Count == 0) return null;
            var bond = new JsonObject();
            foreach (var (id, (t, b)) in _bond) bond[id] = new JsonObject { ["t"] = t, ["b"] = MathF.Round(b, 2) };
            var coach = new JsonObject();
            foreach (var (id, xp) in _coachXp) coach[id] = xp;
            var vod = new JsonArray();
            foreach (var ((p, a), u) in _vod) vod.Add(new JsonObject { ["p"] = p, ["a"] = a.ToString(), ["u"] = u.ToString("yyyy-MM-dd") });
            return new JsonObject { ["bond"] = bond, ["coach"] = coach, ["vod"] = vod };
        }
    }
}
