using HarmonyLib;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RealismOverhaul.Features;

/// Round Swing: how much a player moves his team's chance to win a round, on average, in
/// percentage points per round (HLTV's stat of that name). The game keeps no round-by-round
/// win chances, so it is estimated from what each map record keeps: kills and deaths (a kill
/// is worth about 8 points of round win chance), opening duels (the most decisive), trades (a
/// trade kill is worth less, a death that gets traded costs less), clutches won, bomb plants
/// and defuses, and damage beyond the kills. It is 0 for an average player and from -5 to +5
/// for nearly everyone.
///
/// Shown as a column of each map's scoreboard (MatchPlayerStatRow) and on the player's statistics
/// page: the career average in Details, each match in the match history. Computed from records
/// the game already has, so every match ever played has it.
public static class RoundSwing
{
    const string CellName = "RealismOverhaul.Swing";
    const string HeaderName = "RealismOverhaul.SwingHeader";

    public static void Apply(Harmony harmony)
    {
        harmony.PatchAll(typeof(RoundSwing));
        Plugin.Log.LogInfo("[RoundSwing] patches applied");
    }

    /// Percentage points of round win chance per round.
    public static float Of(int rounds, int kills, int deaths, int entryKills, int entryDeaths, int tradeKills, int tradedDeaths,
        int clutchesWon, int plants, int defuses, int damage)
    {
        if (rounds <= 0) return 0f;
        float points = 8f * (kills - deaths)
                       + 6f * (entryKills - entryDeaths)
                       - 3f * tradeKills + 3f * tradedDeaths
                       + 18f * clutchesWon
                       + 2f * plants + 3f * defuses;
        var adr = (float)damage / rounds;
        // Damage that did not become kills still forces saves and wins later duels. The average
        // player's share of clutches, plants and defuses is taken out, so 0 is the average.
        return Math.Clamp(points / rounds + 0.04f * (adr - 75f) - 0.35f, -15f, 15f);
    }

    public static float Of(MapRecord r) =>
        Of(r.RoundCount, r.Kills, r.Deaths, Kills(r.EntryStats), Deaths(r.EntryStats), Kills(r.TradeStats), Deaths(r.TradeStats),
            Clutches(r._clutchStatsByType), r.BombPlants, r.BombDefuses, r.Damage);

    public static float Of(GameStats s) =>
        Of(s.RoundsPlayed, s.Kills, s.Deaths, Kills(s.EntryStats), Deaths(s.EntryStats), Kills(s.TradeStats), Deaths(s.TradeStats),
            Clutches(s._clutchStatsByType), s.BombPlants, s.BombDefuses, s.Damage);

    static int Kills(KDStatsBySide? s) { try { return s?.Kills ?? 0; } catch { return 0; } }
    static int Deaths(KDStatsBySide? s) { try { return s?.Deaths ?? 0; } catch { return 0; } }

    static int Clutches(Il2CppSystem.Collections.Generic.Dictionary<int, ClutchStats>? byType)
    {
        if (byType == null) return 0;
        var n = 0;
        try { foreach (var kv in byType) n += kv.Value?.Successes ?? 0; }
        catch { /* none counted */ }
        return n;
    }

    public static string Format(float swing) => $"{(swing >= 0 ? "+" : "")}{swing:0.00}%";

    // ------------------------------------------------------------------ the map scoreboard

    [HarmonyPatch(typeof(MatchPlayerStatRow), nameof(MatchPlayerStatRow.Init)), HarmonyPostfix]
    static void RowPostfix(MatchPlayerStatRow __instance, MapRecord record)
    {
        try
        {
            if (record == null || __instance._kast == null) return;
            var swing = Of(record);
            var cell = Column(__instance._kast, __instance._rating, CellName);
            cell.text = Format(swing);
            cell.color = swing > 0.5f ? __instance._positive : swing < -0.5f ? __instance._negative : __instance._neutral;
            Header(__instance);
        }
        catch (Exception e) { Plugin.Log.LogError($"[RoundSwing] scoreboard: {e}"); }
    }

    /// The column's text: a copy of the KAST cell, placed after the last column (by the row's
    /// layout group when it has one, else one column step to the right of the rating).
    static TMP_Text Column(TMP_Text template, TMP_Text? last, string name)
    {
        var row = template.transform.parent;
        var found = row.Find(name);
        if (found != null) return found.GetComponent<TMP_Text>();
        var copy = UnityEngine.Object.Instantiate(template.gameObject, row);
        copy.name = name;
        var rt = copy.GetComponent<RectTransform>();
        if (row.GetComponent<HorizontalLayoutGroup>() == null && last != null && last.transform.parent == row)
        {
            var lastRt = last.GetComponent<RectTransform>();
            var step = Math.Abs(lastRt.anchoredPosition.x - template.GetComponent<RectTransform>().anchoredPosition.x);
            var oneColumn = Math.Max(rt.rect.width, step / Math.Max(1, Math.Abs(last.transform.GetSiblingIndex() - template.transform.GetSiblingIndex())));
            rt.anchoredPosition = lastRt.anchoredPosition + new Vector2(oneColumn, 0);
        }
        else if (last != null && last.transform.parent == row)
            copy.transform.SetSiblingIndex(last.transform.GetSiblingIndex() + 1);
        return copy.GetComponent<TMP_Text>();
    }

    /// The column's title, a copy of the scoreboard's "KAST" title, placed the same way.
    static void Header(MatchPlayerStatRow row)
    {
        for (var t = row.transform.parent; t != null; t = t.parent)
        {
            TMP_Text? kast = null, rating = null;
            foreach (var text in t.GetComponentsInChildren<TMP_Text>(true))
            {
                if (text.GetComponentInParent<MatchPlayerStatRow>() != null) continue;
                var s = text.text?.Trim().ToUpperInvariant();
                if (s == "KAST") kast = text;
                else if (s is "RATING" or "IR" or "IMPACT" or "IMPACT RATING") rating = text;
            }
            if (kast == null) continue;
            var title = Column(kast, rating, HeaderName);
            title.text = "SWING";
            DisableLocalizer(title.gameObject);
            return;
        }
    }

    /// A copied title keeps the game's localizer, which would put "KAST" back.
    static void DisableLocalizer(GameObject go)
    {
        foreach (var c in go.GetComponents<MonoBehaviour>())
            if (c != null && c.GetIl2CppType().Name.Contains("Locali")) c.enabled = false;
    }

    // ------------------------------------------------------------------ the statistics page

    const float DetailsHeight = 235.46f; // the Details list's height (UI dump)

    /// "Round Swing" as one more line of the Details list, a copy of its KD line.
    [HarmonyPatch(typeof(DetailedStatisticView), nameof(DetailedStatisticView.Setup)), HarmonyPostfix]
    static void DetailsPostfix(DetailedStatisticView __instance, GameStats stats)
    {
        try
        {
            if (stats == null || __instance._kdRatio == null) return;
            var kdRow = __instance._kdRatio.transform.parent;
            var list = kdRow.parent;
            var row = list.Find(CellName);
            if (row == null)
            {
                var copy = UnityEngine.Object.Instantiate(kdRow.gameObject, list);
                copy.name = CellName;
                row = copy.transform;
                row.SetAsLastSibling();
                var rows = 0;
                for (var i = 0; i < list.childCount; i++) if (list.GetChild(i).gameObject.activeSelf) rows++;
                var height = DetailsHeight / Math.Max(1, rows);
                for (var i = 0; i < list.childCount; i++)
                    if (list.GetChild(i).GetComponent<RectTransform>() is { } rt)
                        rt.sizeDelta = new Vector2(rt.sizeDelta.x, height);
                foreach (var t in row.GetComponentsInChildren<TMP_Text>(true))
                    if (t.gameObject.name != __instance._kdRatio.gameObject.name)
                    {
                        DisableLocalizer(t.gameObject);
                        t.text = "Round Swing";
                    }
            }
            foreach (var t in row.GetComponentsInChildren<TMP_Text>(true))
                if (t.gameObject.name == __instance._kdRatio.gameObject.name)
                    t.text = stats.RoundsPlayed > 0 ? Format(Of(stats)) : "-";
        }
        catch (Exception e) { Plugin.Log.LogError($"[RoundSwing] details: {e}"); }
    }

    const float NarrowColumn = 52f, NarrowSpacing = 6f; // nine columns where the game has eight

    /// A SWING column in the match history, after IR: the player's swing over the match's maps.
    [HarmonyPatch(typeof(MatchHistoryRowView), nameof(MatchHistoryRowView.Initialize)), HarmonyPostfix]
    static void HistoryPostfix(MatchHistoryRowView __instance, string entityId, DataMatch match)
    {
        try
        {
            if (__instance._rating == null) return;
            var cell = HistoryColumn(__instance._rating);
            var swing = match == null || string.IsNullOrEmpty(entityId) ? null : OfMatch(match, entityId);
            cell.text = swing is { } s ? Format(s) : "-";
            cell.color = swing is not { } v ? Color.white : v > 0.5f ? Positive : v < -0.5f ? Negative : Color.white;
            cell.gameObject.SetActive(__instance._rating.gameObject.activeSelf);
            if (HistoryHeader(__instance.transform)?.Find("IR")?.GetComponent<TMP_Text>() is { } ir)
            {
                var title = HistoryColumn(ir);
                title.text = "SWING";
                title.enableWordWrapping = false; // the narrower column would put the G on a line of its own
                title.overflowMode = TextOverflowModes.Overflow;
                DisableLocalizer(title.gameObject);
            }
        }
        catch (Exception e) { Plugin.Log.LogError($"[RoundSwing] match history: {e}"); }
    }

    // The game's green and red of these tables.
    static readonly Color Positive = new(0.30f, 0.85f, 0.33f), Negative = new(0.90f, 0.22f, 0.22f);

    /// The titles' columns: "FormTitle " (with a space, in the game) beside the rows' table.
    static Transform? HistoryHeader(Transform row)
    {
        var container = row.parent?.parent;
        if (container == null) return null;
        for (var i = 0; i < container.childCount; i++)
            if (container.GetChild(i) is { } c && c.name.Trim() == "FormTitle")
                return c.Find("Stats");
        return null;
    }

    static TMP_Text HistoryColumn(TMP_Text after)
    {
        var group = after.transform.parent;
        var found = group.Find(CellName);
        if (found != null) return found.GetComponent<TMP_Text>();
        var copy = UnityEngine.Object.Instantiate(after.gameObject, group);
        copy.name = CellName;
        copy.transform.SetSiblingIndex(after.transform.GetSiblingIndex() + 1);
        if (group.GetComponent<HorizontalLayoutGroup>() is { } h) h.spacing = Math.Min(h.spacing, NarrowSpacing);
        for (var i = 0; i < group.childCount; i++)
            if (group.GetChild(i).GetComponent<LayoutElement>() is { } le && le.preferredWidth > NarrowColumn + 1)
            {
                le.preferredWidth = NarrowColumn;
                if (le.minWidth > NarrowColumn) le.minWidth = NarrowColumn;
            }
        return copy.GetComponent<TMP_Text>();
    }

    /// The player's swing over all the maps of a match, from their summed records.
    static float? OfMatch(DataMatch match, string playerId)
    {
        var maps = match.MapStats;
        if (maps == null) return null;
        int r = 0, k = 0, d = 0, ek = 0, ed = 0, tk = 0, td = 0, cw = 0, pl = 0, df = 0, dmg = 0;
        for (var i = 0; i < maps.Count; i++)
        {
            var stats = maps[i]?._playerStats;
            if (stats == null || !stats.ContainsKey(playerId)) continue;
            var m = stats[playerId];
            if (m == null) continue;
            r += m.RoundCount; k += m.Kills; d += m.Deaths; dmg += m.Damage;
            ek += Kills(m.EntryStats); ed += Deaths(m.EntryStats);
            tk += Kills(m.TradeStats); td += Deaths(m.TradeStats);
            cw += Clutches(m._clutchStatsByType); pl += m.BombPlants; df += m.BombDefuses;
        }
        return r > 0 ? Of(r, k, d, ek, ed, tk, td, cw, pl, df, dmg) : null;
    }

    // ------------------------------------------------------------------ layouts, for placing the columns

    [HarmonyPatch(typeof(MatchPlayerStatRow), nameof(MatchPlayerStatRow.Init)), HarmonyPostfix, HarmonyPriority(Priority.Last)]
    static void DumpScoreboard(MatchPlayerStatRow __instance)
    {
        if (!Plugin.Flags.DumpUi.Value) return;
        var root = __instance.transform;
        for (var i = 0; i < 3 && root.parent != null; i++) root = root.parent;
        UiDump.Dump("Match scoreboard (MatchPlayerStatRow)", root);
    }

    [HarmonyPatch(typeof(OverallStatsView), nameof(OverallStatsView.Setup)), HarmonyPostfix, HarmonyPriority(Priority.Last)]
    static void DumpOverall(OverallStatsView __instance)
    {
        if (Plugin.Flags.DumpUi.Value) UiDump.Dump("Player statistics (OverallStatsView)", __instance.transform.parent ?? __instance.transform);
    }
}
