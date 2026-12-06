using HarmonyLib;
using RealismOverhaul.Infrastructure;

namespace RealismOverhaul.Features;

/// The map veto of a watched match with a map pool smaller than seven (Story Mode's early years:
/// four maps in 2000).
///
/// The match scene's veto (MapBanScreenUi) runs a fixed queue of steps sized for a seven-map pool
/// (a best of three: ban, ban, pick, pick, ban, ban, decider). With fewer maps the bans run out
/// of maps, the scene throws (index out of range) and the veto never ends. For each map the pool
/// lacks, one ban step is dropped, the latest first, so a best of three on four maps is ban,
/// pick, pick, decider. If bans alone are not enough (a best of five on four maps), picks go too.
/// A veto opens with a ban in every format, so the first step's text is the ban step.
public static class SmallPoolVeto
{
    const int FullPool = 7;

    public static void Apply(Harmony harmony) => harmony.PatchAll(typeof(SmallPoolVeto));

    [HarmonyPatch(typeof(MapBanScreenUi), nameof(MapBanScreenUi.Init)), HarmonyPostfix]
    static void AfterInit(MapBanScreenUi __instance)
    {
        try
        {
            var queue = __instance.queue;
            var maps = __instance.avaliableMaps;
            if (queue == null || maps == null || queue.Length == 0) return;
            var steps = new List<string>();
            for (var i = 0; i < queue.Length; i++) steps.Add(queue[i] ?? "");
            var pool = maps.Count;
            var missing = FullPool - pool;
            Plugin.Log.LogInfo($"[SmallPoolVeto] veto [{string.Join(", ", steps)}] over {pool} maps");
            if (missing <= 0 || pool == 0) return;

            var ban = steps[0];
            var trimmed = new List<string>(steps);
            // The last step is the decider (or the last pick): it always stays.
            for (var cut = 0; cut < missing; cut++)
            {
                var at = trimmed.FindLastIndex(trimmed.Count - 2, s => s == ban);
                if (at < 0) at = trimmed.FindLastIndex(trimmed.Count - 2, s => s != ban);
                if (at < 0) break;
                trimmed.RemoveAt(at);
            }
            if (trimmed.Count == steps.Count) return;
            __instance.queue = Il2CppWrite.Strings(trimmed);
            Plugin.Log.LogInfo($"[SmallPoolVeto] {pool} maps in the pool: veto now [{string.Join(", ", trimmed)}]");
        }
        catch (Exception e) { Plugin.Log.LogError($"[SmallPoolVeto] {e}"); }
    }
}
