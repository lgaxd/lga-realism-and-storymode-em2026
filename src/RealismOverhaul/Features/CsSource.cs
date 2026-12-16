using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;

namespace RealismOverhaul.Features;

/// Play in Counter-Strike: Source: the pre-match screen of an official match of the CEO's club
/// gets a "Play in Counter-Strike: Source" button. The CEO picks which of the five they control;
/// the mod starts Counter-Strike: Source (64-bit, offline, -insecure) on the series' first map
/// with the other nine players as bots named after them, and the result counts.
///
/// - The bots (cstrike/custom/em2026/botprofile.db) are very hard and follow the players: Skill
///   and Reaction set their aim and reaction time, the role sets how aggressive they are and how
///   much they stick with the team, and what they buy (the AWPer the AWP, the others rifles).
///   Their pictures on the scoreboard are their team's logo (WriteLogos).
/// - The match server is a SourceMod plugin (tools/css/em2026.sp, installed with
///   tools/css/install.py): MR15 (MR12 from CS2), side switch at half time, MR3 overtime, the
///   next map of the series, and a result file after every round.
/// - Maps Counter-Strike: Source doesn't have are played on a look-alike (Ancient on Aztec...)
///   unless a community version is installed (de_mirage, de_cache...).
/// - The maps played decide those maps of the series, with their real scores and each player's
///   kills, deaths and headshots; if the game is closed mid-series, the rest is simulated as
///   usual. Closed before a map is finished: nothing happened, the match is still to play.
///
/// Metamod's loader (addons/metamod.vdf) is in place only while the match runs, so playing
/// Counter-Strike: Source on its own is never touched.
public static class CsSource
{
    sealed class Session
    {
        public string Id = "";
        public DataMatch Match = null!;
        public SeriesPlan Plan = null!;
        public PopupStartDebugMatch? Popup;
        public Process? Game;
        public List<string> Maps = new();
        public List<MapType> EmMaps = new();
        public Dictionary<string, string> PlayerOfName = new(StringComparer.Ordinal);
        public string Team1 = "", Team2 = "";
        public DateTime Started;
    }

    sealed class MapResult
    {
        public int Index, A, B;
        public string Map = "";
        public bool Done;
    }

    sealed class Line
    {
        public int Map, Kills, Deaths, Assists, Headshots, Damage, Rounds, ClutchesWon, ClutchesPlayed;
        public float Adr, Kast;
        public string Name = "";
    }

    /// The match contract's version (docs/css-match-contract.md), the same in tools/css/em2026.sp.
    const int Schema = 1;

    static Session? _session;
    static List<bool>? _forcedWinners;
    static SeriesPlan? _forcedPlan;
    static List<MapResult>? _applyMaps;
    static List<Line>? _applyLines;
    static Dictionary<string, string>? _applyIds;
    static GameObject? _waiting;
    static TextMeshProUGUI? _waitingText;

    static bool Pt => UiKit.IsPortuguese();

    static string CssDir
    {
        get
        {
            var custom = Plugin.Flags.CsSourcePath.Value;
            if (!string.IsNullOrWhiteSpace(custom)) return custom.Trim();
            return Path.GetFullPath(Path.Combine(BepInEx.Paths.GameRootPath, "..", "Counter-Strike Source"));
        }
    }

    static string Cstrike => Path.Combine(CssDir, "cstrike");
    static string DataDir => Path.Combine(Cstrike, "addons", "sourcemod", "data", "em2026");
    static string Vdf => Path.Combine(Cstrike, "addons", "metamod.vdf");
    static string VdfOff => Path.Combine(Cstrike, "addons", "metamod.vdf.em2026");

    static bool Ready =>
        File.Exists(Path.Combine(CssDir, "cstrike_win64.exe")) &&
        File.Exists(Path.Combine(Cstrike, "addons", "sourcemod", "plugins", "em2026.smx")) &&
        File.Exists(VdfOff);

    public static void Apply(Harmony harmony)
    {
        harmony.PatchAll(typeof(CsSource));
        SwitchLoader(false); // left on by a session the game didn't see end
        try
        {
            ClassInjector.RegisterTypeInIl2Cpp<CsSourceBehaviour>();
            var go = new GameObject("RealismOverhaul.CsSource.Host");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<CsSourceBehaviour>();
        }
        catch (Exception e) { Plugin.Log.LogError($"[CsSource] host: {e}"); }
        Plugin.Log.LogInfo($"[CsSource] patches applied; Counter-Strike: Source at {CssDir} ({(Ready ? "ready" : "not set up: run tools/css/install.py")})");
    }

    static void SwitchLoader(bool on)
    {
        try
        {
            if (on) { if (File.Exists(VdfOff)) File.Copy(VdfOff, Vdf, true); }
            else
            {
                if (File.Exists(Vdf) && File.Exists(VdfOff) && File.ReadAllText(Vdf) == File.ReadAllText(VdfOff)) File.Delete(Vdf);
                // The match's bots would otherwise be every offline bot game's bots too.
                var bots = Path.Combine(Cstrike, "custom", "em2026");
                if (Directory.Exists(bots)) Directory.Delete(bots, true);
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[CsSource] metamod loader: {e.Message}"); }
    }

    // ------------------------------------------------------------------ the button

    [HarmonyPatch(typeof(PopupStartDebugMatch), nameof(PopupStartDebugMatch.Init)), HarmonyPostfix]
    static void AddButton(PopupStartDebugMatch __instance)
    {
        try
        {
            if (Plugin.Flags.DumpUi.Value) UiDump.Dump("Pre-match popup (PopupStartDebugMatch)", __instance);
            var match = __instance._currentMatch ?? GlobalValues.CurrentMatch;
            var ours = Ours(match);
            // The popup's own canvas covers the screen; the component's object may not.
            var canvasGo = __instance._canvasGo;
            var host = canvasGo != null ? canvasGo.transform : Modal.Root(__instance) ?? __instance.transform;
            var old = host.Find("RO_PlayCss");
            if (old != null) UnityEngine.Object.Destroy(old.gameObject);
            Plugin.Log.LogInfo($"[CsSource] pre-match screen: {match?.Team1?.Name} vs {match?.Team2?.Name}; our team {ours?.Name ?? "none"}; " +
                               $"{(Ready ? "ready" : "not set up")}; button on '{host.name}'");
            if (match == null || ours == null || !Ready) return;

            // Its own canvas, drawn above the popup's.
            var layer = UiKit.Rect(host, "RO_PlayCss", Vector2.zero, Vector2.one, Modal.Mid, Vector2.zero, Vector2.zero);
            var canvas = layer.gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 300;
            layer.gameObject.AddComponent<UnityEngine.UI.GraphicRaycaster>();
            var popup = __instance;
            var style = __instance._title != null ? (TMP_Text)__instance._title : Modal.Font(__instance);
            if (style == null) return;
            Modal.Button(layer, "Play", style, Pt ? "JOGAR NO CS:SOURCE" : "PLAY IN CS:SOURCE", 18, Modal.ConfirmButton,
                Vector2.zero, new Vector2(280, 46), () => Choose(popup, match, ours));
            // Bottom left of the screen.
            var rt = layer.Find("Play").GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = rt.pivot = Vector2.zero;
            rt.anchoredPosition = new Vector2(28, 28);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[CsSource] button: {e}"); }
    }

    // Which pre-match popup the game uses (diagnostics): the button lives on PopupStartDebugMatch.
    [HarmonyPatch(typeof(PopupStartMatch), nameof(PopupStartMatch.Init)), HarmonyPostfix]
    static void OtherPopup(PopupStartMatch __instance, string team1, string team2)
    {
        try
        {
            Plugin.Log.LogInfo($"[CsSource] PopupStartMatch.Init({team1}, {team2}) on '{__instance.gameObject.name}'");
            if (Plugin.Flags.DumpUi.Value) UiDump.Dump("Pre-match popup (PopupStartMatch)", __instance);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[CsSource] PopupStartMatch: {e.Message}"); }
    }

    static DataTeam? Ours(DataMatch? match)
    {
        if (match == null) return null;
        foreach (var t in new[] { match.Team1, match.Team2 })
            if (t != null && DataTeam.IsOwnedByUser(t) && !t.IsAcademy) return t;
        return null;
    }

    static List<string> Ids(Il2CppSystem.Collections.Generic.List<string>? list)
    {
        var ids = new List<string>();
        if (list == null) return ids;
        for (var i = 0; i < list.Count; i++) if (list[i] is { } id) ids.Add(id);
        return ids;
    }

    static void Choose(PopupStartDebugMatch popup, DataMatch match, DataTeam ours)
    {
        if (_session != null) return;
        var pt = Pt;
        var five = Ids(ours.MainSquad).Select(DataPlayers.Get).Where(p => p != null).Select(p => p!).Take(5).ToList();
        if (five.Count == 0) return;
        var style = Modal.Font(popup);
        if (style == null) return;
        GameObject? overlay = null;
        var size = new Vector2(640f, 200f + 64f * five.Count);
        var opened = Modal.Open(popup, "RealismOverhaul.CsSourcePick", size, () => { if (overlay != null) UnityEngine.Object.Destroy(overlay); });
        if (opened is not { } o) return;
        overlay = o.Overlay;
        var top = size.y / 2f;
        Modal.Label(o.Panel, style, pt ? "JOGAR NO COUNTER-STRIKE: SOURCE" : "PLAY IN COUNTER-STRIKE: SOURCE", 26, Color.white,
            TextAlignmentOptions.Center, new Vector2(0f, top - 44f), new Vector2(600f, 40f), true);
        Modal.Label(o.Panel, style, pt ? "Quem você controla? Os outros nove são bots com o nome e o estilo de cada jogador. O resultado vale."
                                       : "Who do you control? The other nine are bots with each player's name and style. The result counts.",
            17, Modal.Muted, TextAlignmentOptions.Center, new Vector2(0f, top - 92f), new Vector2(580f, 50f), false, wrap: true);
        for (var i = 0; i < five.Count; i++)
        {
            var p = five[i];
            var role = Roles.RolesOf(p).Primary;
            Modal.Button(o.Panel, $"P{i}", style, $"{p.Nick}   ·   {role}", 20, Modal.CardColor,
                new Vector2(0f, top - 160f - 64f * i), new Vector2(520f, 52f), () =>
                {
                    UnityEngine.Object.Destroy(overlay);
                    Launch(popup, match, ours, p);
                });
        }
        Modal.Button(o.Panel, "Cancel", style, pt ? "CANCELAR" : "CANCEL", 18, Modal.OffButton,
            new Vector2(0f, -top + 40f), new Vector2(220f, 44f), () => UnityEngine.Object.Destroy(overlay));
    }

    // ------------------------------------------------------------------ starting a series

    static void Launch(PopupStartDebugMatch popup, DataMatch match, DataTeam ours, DataPlayer me)
    {
        try
        {
            var plan = MatchOddsCalculator.BuildPlan(match);
            var maps = new List<string>();
            var emMaps = new List<MapType>();
            var planMaps = plan.Maps;
            var count = planMaps.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<MapType>>().Count;
            for (var i = 0; i < count; i++) { maps.Add(CssMap(planMaps[i])); emMaps.Add(planMaps[i]); }
            if (maps.Count == 0) return;

            var s = new Session
            {
                Id = Guid.NewGuid().ToString("N")[..12], Match = match, Plan = plan, Popup = popup, Maps = maps, EmMaps = emMaps,
                Team1 = match.Team1Id, Team2 = match.Team2Id, Started = DateTime.Now,
            };
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var teams = new[] { match.Team1, match.Team2 };
            var rosters = new List<(DataTeam Team, List<(DataPlayer P, string Name)> Five)>();
            foreach (var team in teams)
            {
                var five = Ids(team.MainSquad).Select(DataPlayers.Get).Where(p => p != null).Select(p => p!).Take(5)
                    .Select(p => (p, Unique(Clean(p.Nick), names))).ToList();
                rosters.Add((team, five));
                foreach (var (p, name) in five) s.PlayerOfName[name] = p.Id;
            }
            var humanTeam = teams[0].Id == ours.Id ? 0 : 1;
            var human = s.PlayerOfName.First(kv => kv.Value == me.Id).Key;

            Directory.CreateDirectory(DataDir);
            var botDir = Path.Combine(Cstrike, "custom", "em2026");
            Directory.CreateDirectory(botDir);
            File.WriteAllText(Path.Combine(botDir, "botprofile.db"), BotProfiles(rosters.SelectMany(r => r.Five).Where(x => x.P.Id != me.Id)), new UTF8Encoding(false));
            var matchJson = MatchFile(s, rosters, humanTeam, human);
            File.WriteAllText(Path.Combine(DataDir, "match.json"), matchJson, new UTF8Encoding(false));
            WriteLogos(popup, match, botDir, (string?)JsonNode.Parse(matchJson)?["startside"] == "ct");
            foreach (var old in new[] { "result.json", "result.txt", "match.txt" })
                if (File.Exists(Path.Combine(DataDir, old))) File.Delete(Path.Combine(DataDir, old));
            SwitchLoader(true);

            var args = $"-game cstrike -insecure -novid -nojoy -nohltv +sv_lan 1 +maxplayers 12 +map {maps[0]}";
            s.Game = Process.Start(new ProcessStartInfo(Path.Combine(CssDir, "cstrike_win64.exe"), args) { WorkingDirectory = CssDir, UseShellExecute = true });
            _session = s;
            Plugin.Log.LogInfo($"[CsSource] {s.Id}: {teams[0].Name} vs {teams[1].Name}, maps {string.Join(", ", maps)}, you are {me.Nick}");
            ShowWaiting(popup);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[CsSource] launch: {e}");
            SwitchLoader(false);
            _session = null;
        }
    }

    // ------------------------------------------------------------------ the bots' pictures

    /// Counter-Strike: Source shows a player without a Steam picture (every bot) with its side's
    /// default picture: materials/vgui/avatar_default_64 for a CT, avatar_default-t_64 for a T.
    /// Each team's logo, as the pre-match screen shows it, replaces them (in custom/em2026, gone
    /// with the match). em2026_team0/1_64 keep both logos: the plugin puts them back on the right
    /// side when the sides change (half time, the next map).
    static void WriteLogos(PopupStartDebugMatch popup, DataMatch match, string botDir, bool team0Ct)
    {
        var dir = Path.Combine(botDir, "materials", "vgui");
        Directory.CreateDirectory(dir);
        var loaders = new[] { popup._logo1ImgLoader, popup._logo2ImgLoader };
        var ids = new[] { match.Team1Id, match.Team2Id };
        for (var i = 0; i < 2; i++)
        {
            try
            {
                // The loader showing this team (the popup's first logo is normally team 1).
                var loader = loaders.FirstOrDefault(l => l != null && l._lastId == ids[i]) ?? loaders[i];
                var sprite = loader?._logo?.sprite;
                if (sprite == null)
                {
                    Plugin.Log.LogWarning($"[CsSource] no logo on the pre-match screen for team {i + 1}: the bots keep the game's pictures");
                    continue;
                }
                var vtf = Vtf(sprite);
                File.WriteAllBytes(Path.Combine(dir, $"em2026_team{i}_64.vtf"), vtf);
                var ct = (i == 0) == team0Ct;
                File.WriteAllBytes(Path.Combine(dir, ct ? "avatar_default_64.vtf" : "avatar_default-t_64.vtf"), vtf);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[CsSource] logo of team {i + 1}: {e.Message}"); }
        }
    }

    /// A sprite as a 64x64 Valve texture (VTF 7.2, BGRA8888, one mip, alpha kept), centred with its
    /// proportions.
    static byte[] Vtf(Sprite sprite)
    {
        const int size = 64;
        var tex = sprite.texture;
        var r = sprite.textureRect;
        int w = size, h = size;
        if (r.width >= r.height) h = Math.Max(1, (int)Math.Round(size * r.height / r.width));
        else w = Math.Max(1, (int)Math.Round(size * r.width / r.height));
        // Down in halves: one bilinear step from a big logo would alias.
        int cw = Math.Min((int)r.width, w * 8), ch = Math.Min((int)r.height, h * 8);
        var cur = RenderTexture.GetTemporary(Math.Max(cw, 1), Math.Max(ch, 1), 0, RenderTextureFormat.ARGB32);
        cur.filterMode = FilterMode.Bilinear;
        Graphics.Blit(tex, cur, new Vector2(r.width / tex.width, r.height / tex.height), new Vector2(r.x / tex.width, r.y / tex.height));
        while (cw > w * 2 || ch > h * 2)
        {
            cw = Math.Max(w, cw / 2);
            ch = Math.Max(h, ch / 2);
            var next = RenderTexture.GetTemporary(cw, ch, 0, RenderTextureFormat.ARGB32);
            next.filterMode = FilterMode.Bilinear;
            Graphics.Blit(cur, next);
            RenderTexture.ReleaseTemporary(cur);
            cur = next;
        }
        var final = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(cur, final);
        RenderTexture.ReleaseTemporary(cur);
        var prev = RenderTexture.active;
        RenderTexture.active = final;
        var read = new Texture2D(w, h, TextureFormat.RGBA32, false);
        read.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        read.Apply();
        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(final);
        var px = read.GetPixels32();
        UnityEngine.Object.Destroy(read);

        var vtf = new byte[80 + size * size * 4];
        void U32(int at, uint v) => BitConverter.GetBytes(v).CopyTo(vtf, at);
        void F32(int at, float v) => BitConverter.GetBytes(v).CopyTo(vtf, at);
        void U16(int at, ushort v) => BitConverter.GetBytes(v).CopyTo(vtf, at);
        Encoding.ASCII.GetBytes("VTF").CopyTo(vtf, 0);
        U32(4, 7); U32(8, 2); U32(12, 80);
        U16(16, size); U16(18, size);
        U32(20, 0x2000 | 0x100 | 0x200 | 0x4 | 0x8); // eight-bit alpha, no mips, no LOD, clamp S and T
        U16(24, 1); U16(26, 0);                    // one frame
        F32(32, 0.5f); F32(36, 0.5f); F32(40, 0.5f); // reflectivity
        F32(48, 1f);                               // bump scale
        U32(52, 12);                               // BGRA8888
        vtf[56] = 1;                               // one mip
        U32(57, 0xFFFFFFFF);                       // no low-res image
        U16(63, 1);                                // depth
        // Unity's rows go up from the bottom; a VTF's go down from the top.
        int ox = (size - w) / 2, oy = (size - h) / 2;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var c = px[(h - 1 - y) * w + x];
                var at = 80 + ((oy + y) * size + ox + x) * 4;
                vtf[at] = c.b; vtf[at + 1] = c.g; vtf[at + 2] = c.r; vtf[at + 3] = c.a;
            }
        return vtf;
    }

    /// The map of the series on Counter-Strike: Source: the same map, a community version of it
    /// if one is installed, or a look-alike.
    static string CssMap(MapType map)
    {
        var (wanted, fallback) = map switch
        {
            MapType.Dust => (new[] { "de_dust2" }, "de_dust2"),
            MapType.Inferno => (new[] { "de_inferno" }, "de_inferno"),
            MapType.Nuke => (new[] { "de_nuke" }, "de_nuke"),
            MapType.Train => (new[] { "de_train" }, "de_train"),
            MapType.Mirage => (new[] { "de_mirage", "de_mirage_css", "de_mirage_csgo" }, "de_dust"),
            MapType.Overpass => (new[] { "de_overpass", "de_overpass_css" }, "de_port"),
            MapType.Ancient => (new[] { "de_ancient", "de_ancient_css" }, "de_aztec"),
            MapType.Anubis => (new[] { "de_anubis", "de_anubis_css" }, "de_tides"),
            MapType.Cache => (new[] { "de_cache", "de_cache_css" }, "de_cbble"),
            _ => (Array.Empty<string>(), "de_dust2"),
        };
        foreach (var name in wanted)
            if (MapInstalled(name)) return name;
        return fallback;
    }

    static bool MapInstalled(string name)
    {
        if (File.Exists(Path.Combine(Cstrike, "maps", name + ".bsp")) || File.Exists(Path.Combine(Cstrike, "download", "maps", name + ".bsp"))) return true;
        var custom = Path.Combine(Cstrike, "custom");
        return Directory.Exists(custom) && Directory.GetDirectories(custom).Any(d => File.Exists(Path.Combine(d, "maps", name + ".bsp")));
    }

    static string Clean(string nick)
    {
        var sb = new StringBuilder();
        foreach (var c in nick)
            sb.Append(char.IsLetterOrDigit(c) && c < 128 || "._-!$@*#?".IndexOf(c) >= 0 ? c : '_');
        var s = sb.ToString().Trim('_');
        if (s.Length == 0) s = "player";
        return s.Length > 24 ? s[..24] : s;
    }

    static string Unique(string name, HashSet<string> taken)
    {
        var n = name;
        for (var i = 2; !taken.Add(n); i++) n = $"{name}{i}";
        return n;
    }

    /// The match rules: Esports Manager 2026's (MR12, CS2) unless CsSourceEraRules asks for the
    /// era's: CS 1.6/Source until CS:GO (21 Aug 2012), then CS:GO, then CS2 (27 Sep 2023).
    static (int MaxRounds, int OtMoney, int Freeze, float RoundTime, int C4) Era(DateTime day) =>
        !Plugin.Flags.CsSourceEraRules.Value ? (24, 12500, 15, 1.92f, 40)
        : day < new DateTime(2012, 8, 21) ? (30, 16000, 6, 1.75f, 35)
        : day < new DateTime(2023, 9, 27) ? (30, 10000, 15, 1.92f, 40)
        : (24, 12500, 15, 1.92f, 40);

    // ------------------------------------------------------------------ the teams' game plans

    static readonly (BuyType Buy, string Key)[] BuyKeys =
        { (BuyType.Pistol, "pistol"), (BuyType.FullBuy, "full"), (BuyType.SemiBuy, "semi"), (BuyType.Force, "force"), (BuyType.Eco, "eco") };

    static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray? Slots(StrategyData s, BuyType b) => b switch
    {
        BuyType.Pistol => s.pistolRoundSetup,
        BuyType.FullBuy => s.fullBuyRoundSetup,
        BuyType.SemiBuy => s.semiBuyRoundSetup,
        BuyType.Force => s.forceRoundSetup,
        _ => s.ecoRoundSetup,
    };

    static DataPlayer? IglOf(DataTeam team)
    {
        DataPlayer? first = null;
        foreach (var id in Ids(team.MainSquad))
        {
            var p = DataPlayers.Get(id);
            if (p == null) continue;
            first ??= p;
            if (p.IsIGL || p.Id == team.StartIGLId) return p;
        }
        return first;
    }

    /// The strategy a team plays on a map and side: the CEO's club its IGL's Playbook, any other
    /// club the shipped strategy in its IGL's style.
    static StrategyData? StrategyOf(StrategyManager sm, DataTeam team, string mapId, string side)
    {
        if (DataTeam.IsOwnedByUser(team))
        {
            var book = sm.GetStrategyById($"default_strategy_{mapId}_{side}_0");
            if (book != null && BuyKeys.Any(b => Slots(book, b.Buy) is { } a && a.Any(x => !string.IsNullOrEmpty(x)))) return book;
        }
        return sm.GetStrategyById($"default_strategy_{mapId}_{side}_{IglPlaybook.StyleOf(IglOf(team))}")
               ?? sm.GetStrategyById($"default_strategy_{mapId}_{side}_1");
    }

    static JsonArray Strings(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray? a)
    {
        var list = new JsonArray();
        if (a != null) foreach (var x in a) if (!string.IsNullOrEmpty(x)) list.Add(x);
        return list;
    }

    /// A tactic for the plugin: its name, start points and rules (Esports Manager 2026's names).
    static JsonObject Tactic(TacticsData t)
    {
        var rules = new JsonArray();
        foreach (var part in new[] { t.basicRules, t.earlyTimingRules, t.midTimingRules, t.lateTimingRules, t.bombPlantedRules })
            foreach (var r in Strings(part)) rules.Add(r!.GetValue<string>());
        return new JsonObject { ["name"] = t.name ?? t.id, ["start"] = Strings(t.startPoints), ["rules"] = rules };
    }

    /// Each map's plan for a team: CT Positions, Map Familiarity, and its strategy's tactics per side and buy.
    static JsonArray Plans(Session s, DataTeam team, List<(DataPlayer P, string Name)> five, StrategyManager? sm)
    {
        var plans = new JsonArray();
        foreach (var map in s.EmMaps)
        {
            var mapId = map.ToString().ToLowerInvariant();
            var ctpos = new JsonObject();
            try
            {
                foreach (var (position, player) in MapFamiliarity.AssignCtPositions(five.Select(x => x.P).ToList(), map))
                {
                    var name = five.FirstOrDefault(x => x.P.Id == player.Id).Name;
                    if (name != null) ctpos[name] = position;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[CsSource] CT positions: {e.Message}"); }
            var familiarity = new JsonObject();
            foreach (var (p, name) in five)
                try { familiarity[name] = Math.Round(MapFamiliarity.Get(p, map) / 100f, 3); } catch { }
            var plan = new JsonObject { ["ctpos"] = ctpos, ["familiarity"] = familiarity };
            foreach (var side in new[] { "t", "ct" })
            {
                var strategy = sm == null ? null : StrategyOf(sm, team, mapId, side);
                var book = new JsonObject { ["strategy"] = strategy == null ? "" : strategy.name ?? strategy.id };
                foreach (var (buy, key) in BuyKeys)
                {
                    var tactics = new JsonArray();
                    if (strategy != null && Slots(strategy, buy) is { } ids)
                        foreach (var id in ids.Where(x => !string.IsNullOrEmpty(x)))
                            if (sm!.GetTacticsById(id) is { } tactic) tactics.Add(Tactic(tactic));
                    book[key] = tactics;
                }
                plan[side] = book;
            }
            plans.Add(plan);
        }
        return plans;
    }

    static readonly (string Key, AttributeType Type)[] Exported =
    {
        ("skill", AttributeType.Skill), ("reaction", AttributeType.Reaction), ("rifle", AttributeType.Rifle), ("awp", AttributeType.Awp),
        ("pistol", AttributeType.Pistol), ("grenades", AttributeType.Grenades), ("clutch", AttributeType.Clutch), ("teamwork", AttributeType.Teamwork),
        ("creativity", AttributeType.Creativity), ("tactic", AttributeType.Tactic), ("vision", AttributeType.Vision), ("stress", AttributeType.StressResistance),
    };

    /// The match contract (docs/css-match-contract.md, schema 1).
    static string MatchFile(Session s, List<(DataTeam Team, List<(DataPlayer P, string Name)> Five)> rosters, int humanTeam, string human)
    {
        var d = GlobalValues.CurrentDate;
        var era = Era(new DateTime(d.Year, d.Month, d.Day));
        StrategyManager? sm = null;
        try { sm = StrategyPersistance.GetStrategyManager(); } catch (Exception e) { Plugin.Log.LogWarning($"[CsSource] strategies: {e.Message}"); }
        var maps = new JsonArray();
        for (var i = 0; i < s.Maps.Count; i++) maps.Add(new JsonObject { ["css"] = s.Maps[i], ["em"] = s.EmMaps[i].ToString().ToLowerInvariant() });
        var teams = new JsonArray();
        foreach (var (team, five) in rosters)
        {
            var tired = DoubleMatchday.PlayedEarlierToday(team.Id, s.Match) ? Plugin.Flags.DoubleMatchdayFatigue.Value : 0f;
            var players = new JsonArray();
            foreach (var (p, name) in five)
            {
                var attributes = new JsonObject();
                foreach (var (key, type) in Exported) attributes[key] = Math.Round(Norm(p, type), 3);
                attributes["fatigue"] = Math.Round(tired, 3);
                players.Add(new JsonObject { ["name"] = name, ["role"] = Roles.RolesOf(p).Primary.ToString(), ["attributes"] = attributes });
            }
            var igl = IglOf(team);
            teams.Add(new JsonObject
            {
                ["name"] = team.Name,
                ["igl"] = five.FirstOrDefault(x => x.P.Id == igl?.Id).Name ?? "",
                ["style"] = IglPlaybook.StyleOf(igl) switch { 1 => "aggressive", 2 => "defensive", _ => "control" },
                ["players"] = players,
                ["plans"] = Plans(s, team, five, sm),
            });
        }
        var root = new JsonObject
        {
            ["schema"] = Schema,
            ["id"] = s.Id,
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["rules"] = new JsonObject
            {
                ["maxrounds"] = era.MaxRounds, ["otrounds"] = 6, ["startmoney"] = 800, ["otmoney"] = era.OtMoney,
                ["freezetime"] = era.Freeze, ["roundtime"] = era.RoundTime, ["c4timer"] = era.C4,
            },
            ["winsneeded"] = s.Plan.WinsNeeded,
            ["startside"] = new System.Random().Next(2) == 0 ? "t" : "ct",
            ["human"] = new JsonObject { ["team"] = humanTeam, ["name"] = human },
            ["maps"] = maps,
            ["teams"] = teams,
        };
        // A LAN has its crowd in Counter-Strike: Source too (em2026_crowd.sp), from the same sounds.
        var (lan, size, home) = LanCrowd.For(s.Match);
        if (lan && SyncCrowdSounds())
            root["crowd"] = new JsonObject
            {
                ["size"] = Math.Round(size, 2),
                ["home"] = home == null ? -1 : rosters.FindIndex(r => r.Team.Id == home),
            };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// The crowd sounds (tools/crowd/fetch_crowd.py) copied into the game's sound/em2026/crowd/<kind>/,
    /// kept in step; false when there are none.
    static bool SyncCrowdSounds()
    {
        try
        {
            if (!Directory.Exists(LanCrowd.Folder)) return false;
            var any = false;
            foreach (var kind in LanCrowd.KindNames)
            {
                var from = Path.Combine(LanCrowd.Folder, kind);
                var to = Path.Combine(Cstrike, "sound", "em2026", "crowd", kind);
                if (!Directory.Exists(from)) continue;
                Directory.CreateDirectory(to);
                var wanted = Directory.GetFiles(from, "*.wav").ToDictionary(f => Path.GetFileName(f), f => f);
                foreach (var old in Directory.GetFiles(to, "*.wav"))
                    if (!wanted.ContainsKey(Path.GetFileName(old))) File.Delete(old);
                foreach (var (name, path) in wanted)
                {
                    var dest = Path.Combine(to, name);
                    if (!File.Exists(dest) || new FileInfo(dest).Length != new FileInfo(path).Length) File.Copy(path, dest, true);
                    any = true;
                }
            }
            return any;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[CsSource] crowd sounds: {e.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ the bots

    static float Norm(DataPlayer p, AttributeType t)
    {
        try
        {
            var v = p.Attributes?.GetValue(t) ?? 0f;
            var min = (float)Attributes.MinValue;
            var max = (float)Attributes.MaxValue;
            return max > min ? Math.Clamp((v - min) / (max - min), 0f, 1f) : 0.5f;
        }
        catch { return 0.5f; }
    }

    static string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    static string BotProfiles(IEnumerable<(DataPlayer P, string Name)> bots)
    {
        var k = Math.Clamp(Plugin.Flags.CsSourceBotSkill.Value, 0.5f, 1.5f);
        var rng = new System.Random();
        var sb = new StringBuilder();
        sb.Append("// Written by Realism Overhaul (Features/CsSource.cs) for one Esports Manager 2026 match.\n\n");
        sb.Append("Default\n\tSkill = 100\n\tAggression = 50\n\tReactionTime = 0.2\n\tAttackDelay = 0\n\tTeamwork = 75\n");
        sb.Append("\tWeaponPreference = none\n\tCost = 0\n\tDifficulty = EXPERT\n\tVoicePitch = 100\n\tSkin = 0\n");
        sb.Append("End\n\n");
        sb.Append("Template EM\nEnd\n\n");
        foreach (var (p, name) in bots)
        {
            var role = Roles.RolesOf(p).Primary;
            var skill = Norm(p, AttributeType.Skill);
            var reaction = Norm(p, AttributeType.Reaction);
            var aim = role == Role.AWPer ? Math.Max(Norm(p, AttributeType.Awp), Norm(p, AttributeType.Rifle)) : Norm(p, AttributeType.Rifle);
            var teamwork = Norm(p, AttributeType.Teamwork);
            var creativity = Norm(p, AttributeType.Creativity);
            var aggression = role switch
            {
                Role.Entry => 90, Role.Trader => 65, Role.Lurker => 55, Role.Support => 45, Role.AWPer => 35, _ => 30,
            } + (int)((creativity - 0.5f) * 20);
            var team = (int)(40 + 60 * teamwork) - (role == Role.Lurker ? 30 : 0);
            var weapons = (role switch
            {
                Role.AWPer => new[] { "awp", "m4a1", "ak47" },
                Role.Entry => new[] { "ak47", "m4a1", "famas", "galil" },
                Role.Support => new[] { "m4a1", "ak47", "famas", "galil" },
                _ => new[] { "ak47", "m4a1", "aug", "sg552" },
            }).ToList();
            if (Norm(p, AttributeType.Pistol) > 0.7f) weapons.Add("deagle");

            sb.Append($"EM {name}\n");
            sb.Append($"\tSkill = {Math.Clamp((int)((70 + 15 * skill + 15 * aim) * k), 1, 100)}\n");
            sb.Append($"\tAggression = {Math.Clamp(aggression, 0, 100)}\n");
            sb.Append($"\tReactionTime = {F(Math.Clamp((0.30f - 0.20f * reaction) / k, 0.06f, 0.5f))}\n");
            sb.Append($"\tAttackDelay = {F(Math.Clamp(0.12f * (1f - reaction) / k, 0f, 0.3f))}\n");
            sb.Append($"\tTeamwork = {Math.Clamp(team, 0, 100)}\n");
            foreach (var w in weapons) sb.Append($"\tWeaponPreference = {w}\n");
            sb.Append($"\tVoicePitch = {rng.Next(90, 111)}\nEnd\n\n");
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ waiting for the series

    static void ShowWaiting(Component hint)
    {
        var pt = Pt;
        var style = Modal.Font(hint);
        if (style == null) return;
        var size = new Vector2(720f, 340f);
        var opened = Modal.Open(hint, "RealismOverhaul.CsSourceWait", size, () => { });
        if (opened is not { } o) return;
        _waiting = o.Overlay;
        var top = size.y / 2f;
        Modal.Label(o.Panel, style, pt ? "PARTIDA NO COUNTER-STRIKE: SOURCE" : "MATCH IN COUNTER-STRIKE: SOURCE", 26, Color.white,
            TextAlignmentOptions.Center, new Vector2(0f, top - 44f), new Vector2(680f, 40f), true);
        _waitingText = Modal.Label(o.Panel, style, pt ? "Abrindo o Counter-Strike: Source…" : "Starting Counter-Strike: Source…", 19, Modal.Muted,
            TextAlignmentOptions.Center, new Vector2(0f, 10f), new Vector2(660f, 140f), false, wrap: true);
        Modal.Button(o.Panel, "GiveUp", style, pt ? "VOLTAR SEM JOGAR" : "BACK WITHOUT PLAYING", 17, Modal.OffButton,
            new Vector2(0f, -top + 40f), new Vector2(300f, 44f), GiveUp);
    }

    /// Back to the pre-match screen; maps already finished in the game still count.
    static void GiveUp()
    {
        var s = _session;
        if (s == null) return;
        try { if (s.Game is { HasExited: false }) s.Game.Kill(); } catch { }
        Finish("given up");
    }

    internal static void Poll()
    {
        var s = _session;
        if (s == null) return;
        var (maps, lines, end) = Read(s.Id);
        if (_waitingText != null && !_waitingText.WasCollected)
            _waitingText.text = Status(s, maps);
        var exited = s.Game == null || s.Game.HasExited;
        if (end || exited) Finish(end ? "series over" : "game closed");
    }

    static string Status(Session s, List<MapResult> maps)
    {
        var pt = Pt;
        var t1 = s.Match.Team1?.Name ?? "";
        var t2 = s.Match.Team2?.Name ?? "";
        if (maps.Count == 0)
            return pt ? $"{t1} vs {t2}\nO jogo está aberto: entre no servidor e a partida começa quando você estiver no time. Ao fim da série o Counter-Strike: Source fecha sozinho."
                      : $"{t1} vs {t2}\nThe game is open: the match goes live once you are on your team. When the series is over, Counter-Strike: Source closes by itself.";
        var sb = new StringBuilder($"{t1} vs {t2}\n");
        foreach (var m in maps)
            sb.Append($"\n{m.Map}: {m.A} x {m.B}{(m.Done ? (pt ? "  (fim)" : "  (final)") : (pt ? "  (ao vivo)" : "  (live)"))}");
        return sb.ToString();
    }

    static string? _schemaError;

    /// result.json (docs/css-match-contract.md): the maps, each player's lines, whether the series is over.
    static (List<MapResult> Maps, List<Line> Lines, bool End) Read(string id)
    {
        var maps = new List<MapResult>();
        var lines = new List<Line>();
        var end = false;
        var path = Path.Combine(DataDir, "result.json");
        try
        {
            if (!File.Exists(path)) return (maps, lines, end);
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root || (string?)root["id"] != id) return (maps, lines, end);
            var schema = (int?)root["schema"] ?? 0;
            if (schema != Schema || root["error"] is not null)
            {
                _schemaError = (string?)root["error"] ?? $"result.json has schema {schema}, the mod reads schema {Schema}: run tools/css/install.py again";
                return (maps, lines, true);
            }
            end = (bool?)root["end"] ?? false;
            foreach (var m in root["maps"]?.AsArray() ?? new JsonArray())
            {
                if (m is not JsonObject map) continue;
                var index = (int?)map["index"] ?? 0;
                var score = map["score"]?.AsArray();
                maps.Add(new MapResult
                {
                    Index = index, Map = (string?)map["map"] ?? "", Done = (bool?)map["done"] ?? false,
                    A = (int?)score?[0] ?? 0, B = (int?)score?[1] ?? 0,
                });
                foreach (var pl in map["players"]?.AsArray() ?? new JsonArray())
                {
                    if (pl is not JsonObject p) continue;
                    lines.Add(new Line
                    {
                        Map = index, Name = (string?)p["name"] ?? "",
                        Kills = (int?)p["kills"] ?? 0, Deaths = (int?)p["deaths"] ?? 0, Assists = (int?)p["assists"] ?? 0,
                        Headshots = (int?)p["headshots"] ?? 0, Damage = (int?)p["damage"] ?? 0, Rounds = (int?)p["rounds"] ?? 0,
                        Adr = (float?)p["adr"] ?? 0f, Kast = (float?)p["kast"] ?? 0f,
                        ClutchesWon = (int?)p["clutches_won"] ?? 0, ClutchesPlayed = (int?)p["clutches_played"] ?? 0,
                    });
                }
            }
        }
        catch (IOException) { } // being written
        catch (JsonException) { } // half written
        catch (Exception e) { Plugin.Log.LogWarning($"[CsSource] result: {e.Message}"); }
        return (maps, lines, end);
    }

    static void Finish(string why)
    {
        var s = _session;
        if (s == null) return;
        _session = null;
        SwitchLoader(false);
        if (_waiting != null && !_waiting.WasCollected) UnityEngine.Object.Destroy(_waiting);
        _waiting = null;
        _waitingText = null;

        var (maps, lines, _) = Read(s.Id);
        try { File.Delete(Path.Combine(DataDir, "match.json")); } catch { }
        if (_schemaError is { } schemaError)
        {
            _schemaError = null;
            Plugin.Log.LogError($"[CsSource] {s.Id}: {schemaError}");
            PopupCreator.Instance?.ShowNotification(schemaError, "Counter-Strike: Source");
            return;
        }
        var done = maps.Where(m => m.Done).OrderBy(m => m.Index).ToList();
        Plugin.Log.LogInfo($"[CsSource] {s.Id} {why}: {string.Join(", ", maps.Select(m => $"{m.Map} {m.A}-{m.B}{(m.Done ? "" : " (unfinished)")}"))}");
        if (done.Count == 0)
        {
            var pt = Pt;
            PopupCreator.Instance?.ShowNotification(
                pt ? "Nenhum mapa foi terminado no Counter-Strike: Source. A partida continua por jogar." : "No map was finished in Counter-Strike: Source. The match is still to play.",
                "Counter-Strike: Source");
            return;
        }

        _forcedPlan = s.Plan;
        _forcedWinners = done.Select(m => m.A > m.B).ToList();
        _applyMaps = done;
        _applyLines = lines;
        _applyIds = s.PlayerOfName;
        try
        {
            if (s.Popup != null && !s.Popup.WasCollected) s.Popup.FastResult();
            else MatchesEngine.Instance?.FastSimulation();
        }
        catch (Exception e) { Plugin.Log.LogError($"[CsSource] result: {e}"); }
        finally
        {
            _forcedPlan = null;
            _forcedWinners = null;
            _applyMaps = null;
            _applyLines = null;
            _applyIds = null;
        }
    }

    // ------------------------------------------------------------------ the result counts

    [HarmonyPatch(typeof(MatchOddsCalculator), nameof(MatchOddsCalculator.Resolve)), HarmonyPrefix]
    static bool ResolvePrefix(SeriesType series, ref SeriesResult __result)
    {
        if (_forcedWinners is not { } winners || _forcedPlan is not { } plan) return true;
        _forcedWinners = null; // once, and not again from inside ResolveFrom
        try
        {
            var list = new Il2CppSystem.Collections.Generic.List<bool>();
            foreach (var w in winners) list.Add(w);
            __result = MatchOddsCalculator.ResolveFrom(plan, plan.SeriesType, list.Cast<Il2CppSystem.Collections.Generic.IReadOnlyList<bool>>());
            Plugin.Log.LogInfo($"[CsSource] series decided by the maps played: {string.Join(", ", winners.Select(w => w ? "team 1" : "team 2"))} -> {__result.Team1Score}-{__result.Team2Score}");
            return false;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[CsSource] resolve: {e}");
            return true;
        }
    }

    /// The maps played keep their real scores and each player's kills, deaths and headshots.
    [HarmonyPatch(typeof(MatchesEngine), nameof(MatchesEngine.GenerateSeriesMaps)), HarmonyPostfix]
    static void RealScores(DataMatch match, int startMapIndex, Il2CppSystem.Collections.Generic.List<MapOverallRecord> __result)
    {
        if (_applyMaps == null || __result == null || match == null) return;
        try
        {
            for (var i = 0; i < __result.Count; i++)
            {
                var index = startMapIndex + i;
                var real = _applyMaps.FirstOrDefault(m => m.Index == index);
                var rec = __result[i];
                if (real == null || rec == null) continue;
                rec.BindTeamStats();
                var teams = rec._teamStats;
                if (teams != null)
                {
                    if (teams.ContainsKey(match.Team1Id)) teams[match.Team1Id]._Score_k__BackingField = real.A;
                    if (teams.ContainsKey(match.Team2Id)) teams[match.Team2Id]._Score_k__BackingField = real.B;
                }
                var players = rec._playerStats;
                if (players == null || _applyLines == null || _applyIds == null) continue;
                foreach (var line in _applyLines.Where(l => l.Map == index))
                {
                    if (!_applyIds.TryGetValue(line.Name, out var id) || !players.ContainsKey(id)) continue;
                    var pr = players[id];
                    pr._Kills_k__BackingField = line.Kills;
                    pr._Deaths_k__BackingField = line.Deaths;
                    pr._Headshots_k__BackingField = line.Headshots;
                    pr._Damage_k__BackingField = line.Damage;
                    pr._Assists_k__BackingField = line.Assists;
                    pr._KASTCount_k__BackingField = (int)MathF.Round(line.Kast / 100f * line.Rounds);
                    // A map really played teaches more than a simulated one, the more the better it went.
                    if (DataPlayers.Get(id) is { } player)
                        MapFamiliarity.Played(player, rec.Map, Math.Clamp((line.Adr - 60f) / 40f, 0f, 1f) * 2f + 1f);
                }
                Plugin.Log.LogInfo($"[CsSource] map {index + 1} ({rec.Map}) recorded as {real.A}-{real.B}");
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[CsSource] real scores: {e.Message}"); }
    }
}

/// Follows the Counter-Strike: Source series: the result file and the game process.
public class CsSourceBehaviour : MonoBehaviour
{
    public CsSourceBehaviour(IntPtr ptr) : base(ptr) { }

    float _next;

    void Update()
    {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 1f;
        try { CsSource.Poll(); }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[CsSource] {e}");
            _next = Time.unscaledTime + 10f;
        }
    }
}
