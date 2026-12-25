using System.Text.Json;
using HarmonyLib;
using UnityEngine;

namespace RealismOverhaul.StoryMode;

/// Team logos and player photos of a start pack (story/yyyy-MM-dd/logos/<team name>.png and
/// photos/<player nick>.png, made locally by tools/storydata/logos.py and never shipped).
///
/// The game looks images up in CustomAssets by team name or player nick. A Story Mode world answers
/// those lookups from its own pack instead, nothing is copied into CustomAssets: the same name needs
/// another logo in another year ("Counter Logic Gaming" in 2016 is not the team of that name today),
/// and the player's own CustomAssets stay exactly as he left them.
///   * Team logos: the world's logo first (it is the one of that year), CustomAssets otherwise.
///   * Player photos: the player's own photo when it is this very person (own_photos.json), else
///     the world's; a namesake of another decade never gets the player's photo.
///   * Players of invented clans are the game's own players: their CustomAssets photo, else the
///     game's picture of them (photos/, or the drawn faces in photos/generated).
[HarmonyPatch]
internal static class StoryLogos
{
    static string StoryDir => Path.Combine(BepInEx.Paths.PluginPath, "RealismOverhaul", "story");

    /// The Start Date whose pack answers lookups: the career being played, or the world just loaded.
    static string? Active => StoryStart.CareerStart ?? StoryStart.PendingStart;

    [HarmonyPatch(typeof(CustomAssetOverride), nameof(CustomAssetOverride.TryLoadOverride)), HarmonyPrefix]
    static bool TeamFromPack(ImageLoaderType type, string key, ref Sprite sprite, ref bool __result)
    {
        if (Active is not { } start || string.IsNullOrEmpty(key)) return true;
        if (type == ImageLoaderType.TOURNAMENT)
        {
            // The calendar's events (StoryCalendar), one folder for every pack.
            if (!FromFolder(Path.Combine(StoryDir, "tournaments"), key, ref sprite)) return true;
        }
        else if (type == ImageLoaderType.PLAYER)
        {
            // A real player who entered the career after its Start Date (StoryDebuts).
            if (StoryDebuts.DebutPhoto(key) is { } photo
                && FromFolder(Path.Combine(StoryDir, "debuts", "photos", Path.GetDirectoryName(photo) ?? ""), Path.GetFileName(photo), ref sprite))
            {
                __result = true;
                return false;
            }
            // A player of an invented clan is one of the game's own players (his name and picture
            // are the game's): a photo the player gave him in CustomAssets is of him; the
            // postfix gives him the game's face otherwise.
            if (Invented(start).Contains(key)) return true;
            // The player's own photo under this nick is used only when it is this very person
            // (own_photos.json): draken of 2005 is not the draken whose photo the player keeps.
            if (IsOwn(start, key)) return true;
            if (!FromPack(start, "photos", key, ref sprite))
            {
                if (OwnList(start) == null) return true; // an older pack without the list: as before
                __result = false;                        // a namesake: the game's default picture
                return false;
            }
        }
        else if (type != ImageLoaderType.TEAM) return true;
        // A team founded after the Start Date (StoryDebuts) has its logo in the shared folder.
        else if (!(StoryDebuts.IsDebutTeam(key) && FromFolder(Path.Combine(StoryDir, "debuts", "logos"), key, ref sprite))
                 && !FromPack(start, "logos", key, ref sprite)) return true;
        __result = true;
        return false;
    }

    static readonly Dictionary<string, HashSet<string>?> OwnLists = new();

    static HashSet<string>? OwnList(string start)
    {
        if (OwnLists.TryGetValue(start, out var list)) return list;
        var path = Path.Combine(StoryDir, start, "own_photos.json");
        try
        {
            list = File.Exists(path)
                ? new HashSet<string>(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? new(), StringComparer.OrdinalIgnoreCase)
                : null;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[StoryLogos] {path}: {e.Message}");
            list = null;
        }
        return OwnLists[start] = list;
    }

    static bool IsOwn(string start, string nick) => OwnList(start) is not { } own || own.Contains(nick);

    internal static bool HasEventLogo(string name) =>
        File.Exists(Path.Combine(StoryDir, "tournaments", Safe(name) + ".png"));

    static bool FromFolder(string dir, string key, ref Sprite sprite)
    {
        try
        {
            if (!File.Exists(Path.Combine(dir, Safe(key) + ".png"))) return false;
            if (!CustomAssetOverride.TryLoadFile(dir, Safe(key), out var found) || found == null) return false;
            sprite = found;
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[StoryLogos] tournaments/{key}: {e.Message}");
            return false;
        }
    }

    [HarmonyPatch(typeof(CustomAssetOverride), nameof(CustomAssetOverride.TryLoadOverride)), HarmonyPostfix]
    static void PhotoFromPack(ImageLoaderType type, string key, ref Sprite sprite, ref bool __result)
    {
        if (__result || type != ImageLoaderType.PLAYER || Active is not { } start || string.IsNullOrEmpty(key)) return;
        if (FromPack(start, "photos", key, ref sprite)
            || (Invented(start).Contains(key) && GameFace(key, ref sprite))) __result = true;
    }

    static readonly Dictionary<string, HashSet<string>> InventedLists = new();

    /// Nicks of the invented clans' players of a start pack (Players.csv, CreatedBy
    /// StoryMode-invented): the game's own default players (tools/storydata/snapshot.py).
    static HashSet<string> Invented(string start)
    {
        if (InventedLists.TryGetValue(start, out var set)) return set;
        set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(StoryDir, start, "Players.csv");
        try
        {
            if (File.Exists(path))
            {
                var lines = File.ReadAllLines(path);
                var head = lines[0].Split(';');
                // Counted from the end: a biography may hold a ';' of its own.
                var fromEnd = head.Length - Array.IndexOf(head, "CreatedBy");
                if (fromEnd <= head.Length)
                    foreach (var line in lines.Skip(1))
                    {
                        var c = line.Split(';');
                        if (c.Length >= fromEnd && c[c.Length - fromEnd] == "StoryMode-invented") set.Add(c[0]);
                    }
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryLogos] {path}: {e.Message}"); }
        return InventedLists[start] = set;
    }

    /// The face the game drew for one of its players without a photo. The game keeps those in
    /// photos/generated, but looks a player's picture up in photos/ only.
    static bool GameFace(string key, ref Sprite sprite)
    {
        try
        {
            var found = Resources.Load("photos/generated/" + key, Il2CppInterop.Runtime.Il2CppType.Of<Sprite>())?.TryCast<Sprite>();
            if (found == null) return false;
            sprite = found;
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[StoryLogos] photos/generated/{key}: {e.Message}");
            return false;
        }
    }

    static bool FromPack(string start, string folder, string key, ref Sprite sprite)
    {
        try
        {
            var dir = Path.Combine(StoryDir, start, folder);
            var file = Safe(key) + ".png";
            if (!File.Exists(Path.Combine(dir, file)))
            {
                // A career keeps the names of the pack it began from; a rebuilt pack may spell a team
                // a little differently ("K1ck eSports Club" -> "K1CK"). Players are matched exactly.
                if (folder != "logos" || !Loose(dir).TryGetValue(Norm(key), out var near)) return false;
                file = near;
            }
            // TryLoadFile appends each supported extension itself: give it the bare name.
            if (!CustomAssetOverride.TryLoadFile(dir, Path.GetFileNameWithoutExtension(file), out var found) || found == null)
            {
                Plugin.Log.LogWarning($"[StoryLogos] {folder}/{file} is in the pack but the game could not load it");
                return false;
            }
            sprite = found;
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[StoryLogos] {folder}/{key}: {e.Message}");
            return false;
        }
    }

    static readonly Dictionary<string, Dictionary<string, string>> LooseIndex = new();

    static Dictionary<string, string> Loose(string dir)
    {
        if (LooseIndex.TryGetValue(dir, out var index)) return index;
        index = new Dictionary<string, string>();
        if (Directory.Exists(dir))
            foreach (var f in Directory.GetFiles(dir, "*.png"))
                index.TryAdd(Norm(Path.GetFileNameWithoutExtension(f)), Path.GetFileName(f));
        return LooseIndex[dir] = index;
    }

    static readonly System.Text.RegularExpressions.Regex Affixes =
        new(@"^(team|the)\s+|\s+(e-?sports?(\s+club)?|gaming|clan|club|gg|team)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    static string Norm(string name)
    {
        name = Affixes.Replace(Affixes.Replace(name.Trim(), ""), "");
        return new string(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }

    internal static string Safe(string name)
    {
        foreach (var c in "<>:\"/\\|?*") name = name.Replace(c, '_');
        return name.Trim();
    }

    /// A world was loaded or a career opened: images already shown belong to another world.
    internal static void Install(string start)
    {
        try
        {
            CustomAssetOverride.ClearCache();
            ImageLoader.RecordedSprites?.Clear();
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[StoryLogos] could not clear the image caches: {e.Message}"); }
        Plugin.Log.LogInfo($"[StoryLogos] team logos and player photos of {start} in use");
    }

    /// Earlier versions copied pack images into CustomAssets: take back exactly those files.
    internal static void RemoveCopies()
    {
        foreach (var (manifest, folder) in new[] { ("logos-installed.json", "Teams"), ("photos-installed.json", "Players") })
        {
            var path = Path.Combine(StoryDir, manifest);
            if (!File.Exists(path)) continue;
            try
            {
                var dir = Path.Combine(Application.persistentDataPath, "CustomAssets", folder);
                var removed = 0;
                foreach (var name in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? new())
                {
                    var file = Path.Combine(dir, Path.GetFileName(name));
                    if (!File.Exists(file)) continue;
                    File.Delete(file);
                    removed++;
                }
                File.Delete(path);
                Plugin.Log.LogInfo($"[StoryLogos] removed {removed} images earlier versions had copied into CustomAssets/{folder}");
            }
            catch (Exception e) { Plugin.Log.LogError($"[StoryLogos] cleaning CustomAssets/{folder}: {e.Message}"); }
        }
    }
}
