using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using RealismOverhaul.Infrastructure;
using UnityEngine;

namespace RealismOverhaul.Features;

/// The IGL's Playbook: the IGL fills in the strategies of every map, so none has empty slots.
///
/// The game ships three strategies per map and side (aggressive, defensive, control) and a fourth,
/// "custom", left empty for the player; on several maps (Ancient, Nuke, Overpass, Train, Anubis,
/// Cache) even the three come with empty round slots, which the player had to fill one by one.
///   * Empty slots of the shipped strategies get the map's tactics for that round type that suit
///     the IGL best (never one already in the strategy).
///   * The custom strategy of every map and side becomes the IGL's Playbook: built from scratch
///     around his style (aggressive, defensive or control, from his attributes), preferring the
///     tactics that have won for the team.
///   * Simulated matches then play the IGL's Playbook instead of a strategy drawn at random.
/// It runs when the strategies are loaded (only empty slots, and the Playbook if still empty) and
/// from the "IGL: build playbooks" button on the strategy screen (which rebuilds the Playbooks for
/// the current IGL). Strategies the player filled in himself are never touched.
public static class IglPlaybook
{
    public static void Apply(Harmony harmony) => harmony.PatchAll(typeof(IglPlaybook));

    static readonly BuyType[] Buys = { BuyType.Pistol, BuyType.FullBuy, BuyType.SemiBuy, BuyType.Force, BuyType.Eco };

    static Il2CppStringArray Slots(StrategyData s, BuyType b) => b switch
    {
        BuyType.Pistol => s.pistolRoundSetup,
        BuyType.FullBuy => s.fullBuyRoundSetup,
        BuyType.SemiBuy => s.semiBuyRoundSetup,
        BuyType.Force => s.forceRoundSetup,
        _ => s.ecoRoundSetup,
    };

    static void SetSlot(Il2CppStringArray a, int i, string id) => Il2CppWrite.SetString(a, i, id);

    static bool IsPlaybook(StrategyData s) => s.id != null && s.id.EndsWith("_0");

    /// 1 aggressive, 2 defensive, 3 control: the shipped strategies' numbers.
    internal static int StyleOf(DataPlayer? igl)
    {
        if (igl == null) return 3;
        float A(AttributeType t) => igl.Attributes.GetValue(t);
        var aggressive = A(AttributeType.Reaction) + A(AttributeType.Creativity);
        var defensive = A(AttributeType.Teamwork) + A(AttributeType.Grenades);
        var control = A(AttributeType.Tactic) + A(AttributeType.Leader);
        return aggressive >= defensive && aggressive >= control ? 1 : defensive >= control ? 2 : 3;
    }

    static DataPlayer? UserIgl()
    {
        var team = GlobalValues.DataTeam;
        var squad = team?.MainSquad;
        if (squad == null) return null;
        DataPlayer? first = null;
        for (var i = 0; i < squad.Count; i++)
        {
            var p = DataPlayers.Get(squad[i]);
            if (p == null) continue;
            first ??= p;
            if (p.IsIGL || p.Id == team!.StartIGLId) return p;
        }
        return first;
    }

    /// Fills the strategies; `rebuild` also remakes every Playbook for the current IGL.
    public static (int Slots, int Playbooks) Fill(bool rebuild)
    {
        var sm = StrategyPersistance.GetStrategyManager();
        if (sm?.strategies == null) return (0, 0);
        var igl = UserIgl();
        var style = StyleOf(igl);
        var pt = UiKit.IsPortuguese();
        var styleName = style switch { 1 => pt ? "agressivo" : "aggressive", 2 => pt ? "defensivo" : "defensive", _ => pt ? "de controle" : "control" };
        int slots = 0, books = 0;
        var stats = sm.usageStats;
        foreach (var s in sm.strategies)
        {
            if (s == null || string.IsNullOrEmpty(s.mapId) || s.id == "training" || s.isCustom) continue;
            var book = IsPlaybook(s);
            var empty = Buys.All(b => Slots(s, b) is not { } a || a.All(string.IsNullOrEmpty));
            if (book && (rebuild || empty))
            {
                foreach (var b in Buys)
                    if (Slots(s, b) is { } a)
                        for (var i = 0; i < a.Length; i++) SetSlot(a, i, "");
                s.name = igl != null ? (pt ? $"Playbook de {igl.Nick}" : $"{igl.Nick}'s playbook") : (pt ? "Playbook do IGL" : "IGL playbook");
                s.desc = pt ? $"Montado pelo IGL, no estilo {styleName}, com as táticas que mais funcionaram para o time."
                            : $"Built by the IGL in a {styleName} style, with the tactics that have worked best for the team.";
                s.iconNo = style switch { 1 => 5, 2 => 4, _ => 1 };
                books++;
            }
            else if (book) continue; // the player's own Playbook edits stay

            // The tactics of the strategy in the IGL's style, for this map and side.
            var side = s.teamSide == TeamSide.Attack ? "t" : "ct";
            var styled = sm.GetStrategyById($"default_strategy_{s.mapId}_{side}_{style}");
            foreach (var b in Buys)
            {
                var a = Slots(s, b);
                if (a == null) continue;
                var used = new HashSet<string>(a.Where(x => !string.IsNullOrEmpty(x)));
                var inStyle = styled != null && Slots(styled, b) is { } st ? new HashSet<string>(st.Where(x => !string.IsNullOrEmpty(x))) : new HashSet<string>();
                var list = sm.GetTactics(s.mapId, s.teamSide, b, false);
                var options = new List<(string Id, double Score)>();
                for (var i = 0; list != null && i < list.Count; i++)
                {
                    var t = list[i];
                    if (t?.id == null || used.Contains(t.id)) continue;
                    double score = inStyle.Contains(t.id) ? 2 : 0;
                    try
                    {
                        var sum = stats?.GetSummary(t.id);
                        if (sum is { } u && u.played >= 3) score += 2.0 * u.won / u.played;
                    }
                    catch { /* no record */ }
                    // A little of the IGL himself: two IGLs of one style still differ.
                    score += (Math.Abs(HashCode.Combine(igl?.Id ?? "", t.id)) % 100) / 200.0;
                    options.Add((t.id, score));
                }
                options.Sort((x, y) => y.Score.CompareTo(x.Score));
                var next = 0;
                for (var i = 0; i < a.Length && next < options.Count; i++)
                {
                    if (!string.IsNullOrEmpty(a[i])) continue;
                    SetSlot(a, i, options[next++].Id);
                    slots++;
                }
            }
        }
        if (slots > 0 || books > 0)
        {
            try { StrategyPersistance.Instance?.Save(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[IglPlaybook] save: {e.Message}"); }
        }
        Plugin.Log.LogInfo($"[IglPlaybook] {slots} empty slots filled, {books} playbooks built ({igl?.Nick ?? "no IGL"}, {styleName})");
        return (slots, books);
    }

    [HarmonyPatch(typeof(StrategyPersistance), nameof(StrategyPersistance.Load)), HarmonyPostfix]
    static void AfterLoad()
    {
        try { Fill(false); }
        catch (Exception e) { Plugin.Log.LogWarning($"[IglPlaybook] {e.Message}"); }
    }

    /// Simulated matches play the IGL's Playbook of the map, not a strategy drawn at random.
    [HarmonyPatch(typeof(QuickMatchTacticsRecorder), nameof(QuickMatchTacticsRecorder.StrategyFor)), HarmonyPrefix]
    static bool PlaybookFirst(QuickMatchTacticsRecorder __instance, TeamSide side, ref StrategyData __result)
    {
        try
        {
            var sm = __instance._strategyManager;
            var list = sm?.GetStrategies(__instance._mapId, side);
            for (var i = 0; list != null && i < list.Count; i++)
            {
                var s = list[i];
                if (s != null && IsPlaybook(s) && QuickMatchTacticsRecorder.IsFilled(s))
                {
                    __result = s;
                    return false;
                }
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[IglPlaybook] {e.Message}"); }
        return true;
    }

    [HarmonyPatch(typeof(StrateryManagmentUi), nameof(StrateryManagmentUi.Setup)), HarmonyPostfix]
    static void AddButton(StrateryManagmentUi __instance)
    {
        try
        {
            var holder = __instance.stratHolder;
            if (holder == null || holder.parent.Find("RO_IglPlaybook") != null) return;
            var ui = __instance;
            var pt = UiKit.IsPortuguese();
            UiKit.TextButton(holder.parent, "RO_IglPlaybook", __instance.stratNameTxt, pt ? "IGL: montar playbooks" : "IGL: build playbooks", 16,
                new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-12, -12), new Vector2(230, 34),
                () =>
                {
                    var (slots, books) = Fill(true);
                    try { ui.ShowStrategy(ui.currentStrategy, false, ui.currentRoundType, false); } catch { }
                    PopupCreator.Instance?.ShowNotification(
                        pt ? $"O IGL montou {books} playbooks e preencheu {slots} espaços vazios nas estratégias."
                           : $"The IGL built {books} playbooks and filled {slots} empty slots in the strategies.",
                        pt ? "Playbooks do IGL" : "IGL playbooks");
                });
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[IglPlaybook] button: {e.Message}"); }
    }
}
