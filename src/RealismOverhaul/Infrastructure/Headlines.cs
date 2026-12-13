using System.Text.Json.Nodes;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using TMPro;
using UnityEngine;

namespace RealismOverhaul.Infrastructure;

/// Headlines: big news that changes how the career plays (a top player banned, a new game version,
/// the map pool, a scandal at the club) comes on screen in a window on the day it happens, not only
/// as an email. Any feature pushes one; the window waits until the manager is on a management
/// screen, not watching a match, and no other window of the mod is open. Several on one day come
/// one after the other. Unread ones are kept with the save.
public static class Headlines
{
    sealed class Item
    {
        public string Kicker = "", Title = "", Body = "";
        public DateTime Date;
        public bool Bad;
    }

    static readonly List<Item> _queue = new();
    static GameObject? _window;
    static bool _applied;

    public static bool Showing => _window != null && !_window.WasCollected;

    public static bool Waiting => _queue.Count > 0;

    public static void Apply(Harmony harmony)
    {
        if (_applied) return;
        _applied = true;
        Sidecar.Register(new Section());
        Sidecar.Apply(harmony);
        harmony.PatchAll(typeof(Headlines));
        try
        {
            ClassInjector.RegisterTypeInIl2Cpp<HeadlinesBehaviour>();
            var go = new GameObject("RealismOverhaul.Headlines.Host");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<HeadlinesBehaviour>();
        }
        catch (Exception e) { Plugin.Log.LogError($"[Headlines] host: {e}"); }
    }

    /// Today's big news. `bad`: drawn in red (a ban, a scandal), else in the accent colour.
    public static void Push(string kicker, string title, string body, bool bad = false)
    {
        var d = GlobalValues.CurrentDate;
        _queue.Add(new Item { Kicker = kicker, Title = title, Body = body, Date = new DateTime(d.Year, d.Month, d.Day), Bad = bad });
        Plugin.Log.LogInfo($"[Headlines] {kicker}: {title}");
    }

    // ------------------------------------------------------------------ the game's own yearly map pool

    static List<MapType> Pool()
    {
        var list = new List<MapType>();
        var pool = GlobalValues.MapPool;
        for (var i = 0; pool != null && i < pool.Length; i++) list.Add(pool[i]);
        return list;
    }

    [HarmonyPatch(typeof(TournamentEngine), nameof(TournamentEngine.CreateNewMapPool)), HarmonyPrefix]
    static void PoolBefore(out List<MapType> __state) => __state = Pool();

    /// The game draws a new competitive pool (Story Mode keeps history's until it runs out).
    [HarmonyPatch(typeof(TournamentEngine), nameof(TournamentEngine.CreateNewMapPool)), HarmonyPostfix]
    static void PoolAfter(List<MapType> __state)
    {
        try
        {
            var now = Pool();
            if (__state.Count == 0 || GlobalValues.DataTeam == null) return;
            var gone = __state.Except(now).ToList();
            var added = now.Except(__state).ToList();
            if (gone.Count == 0 && added.Count == 0) return;
            var pt = UiKit.IsPortuguese();
            Push(pt ? "MAPAS" : "MAPS", pt ? "O pool competitivo mudou" : "The competitive map pool changed",
                (pt ? $"Sai: {string.Join(", ", gone)}. Entra: {string.Join(", ", added)}.\n\nPool agora: {string.Join(", ", now)}. Times que treinavam os mapas que saíram perdem a vantagem; os novos começam do zero para quase todos."
                    : $"Out: {string.Join(", ", gone)}. In: {string.Join(", ", added)}.\n\nPool now: {string.Join(", ", now)}. Teams that drilled the maps going out lose that edge; the new ones start from scratch for almost everyone."));
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Headlines] map pool: {e.Message}"); }
    }

    internal static void ShowNext()
    {
        try
        {
            Close();
            if (_queue.Count == 0) return;
            var item = _queue[0];
            var style = Modal.Font(null);
            if (style == null) return;
            var pt = UiKit.IsPortuguese();
            var size = new Vector2(900f, 440f);
            var opened = Modal.Open(null, "RealismOverhaul.Headline", size, () => { });
            if (opened is not { } o) return;
            _window = o.Overlay;
            var p = o.Panel;
            var top = size.y / 2f;
            var color = item.Bad ? Modal.Bad : Modal.Accent;
            UiKit.Image(p, "Band", color, Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(0f, top - 2f), new Vector2(size.x, 6f));
            var more = _queue.Count > 1 ? (pt ? $"   ·   mais {_queue.Count - 1}" : $"   ·   {_queue.Count - 1} more") : "";
            Modal.Label(p, style, $"{(pt ? "URGENTE" : "BREAKING")}   ·   {item.Kicker}   ·   {item.Date:dd/MM/yyyy}{more}", 17, color,
                TextAlignmentOptions.Left, new Vector2(0f, top - 40f), new Vector2(820f, 26f), true);
            Modal.Label(p, style, item.Title, 32, Color.white, TextAlignmentOptions.Left, new Vector2(0f, top - 88f), new Vector2(820f, 50f), true, wrap: true);
            Modal.Label(p, style, item.Body, 19, Color.white, TextAlignmentOptions.TopLeft, new Vector2(0f, -10f), new Vector2(820f, 220f), false, wrap: true);
            Modal.Button(p, "Ok", style, _queue.Count > 1 ? (pt ? "PRÓXIMA NOTÍCIA" : "NEXT HEADLINE") : (pt ? "ENTENDI" : "GOT IT"), 20, Modal.GoButton,
                new Vector2(0f, -top + 46f), new Vector2(320f, 56f), () =>
                {
                    if (_queue.Count > 0) _queue.RemoveAt(0);
                    Close();
                    if (_queue.Count > 0) ShowNext();
                });
        }
        catch (Exception e) { Plugin.Log.LogError($"[Headlines] window: {e}"); }
    }

    static void Close()
    {
        if (_window != null && !_window.WasCollected) UnityEngine.Object.Destroy(_window);
        _window = null;
    }

    sealed class Section : Sidecar.ISection
    {
        public string Name => "headlines";

        public void Load(JsonNode? data)
        {
            _queue.Clear();
            Close();
            if (data is not JsonArray list) return;
            foreach (var x in list.OfType<JsonObject>())
                _queue.Add(new Item
                {
                    Kicker = x["kicker"]?.GetValue<string>() ?? "", Title = x["title"]?.GetValue<string>() ?? "",
                    Body = x["body"]?.GetValue<string>() ?? "", Bad = x["bad"]?.GetValue<bool>() ?? false,
                    Date = DateTime.TryParse(x["date"]?.GetValue<string>(), out var d) ? d : default,
                });
        }

        public JsonNode? Save() => _queue.Count == 0 ? null : new JsonArray(_queue.Select(i => (JsonNode)new JsonObject
        {
            ["kicker"] = i.Kicker, ["title"] = i.Title, ["body"] = i.Body, ["bad"] = i.Bad, ["date"] = i.Date.ToString("yyyy-MM-dd"),
        }).ToArray());
    }
}

/// Brings a waiting headline on screen once nothing else is in the way.
public class HeadlinesBehaviour : MonoBehaviour
{
    public HeadlinesBehaviour(IntPtr ptr) : base(ptr) { }

    float _next;

    void Update()
    {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 0.5f;
        try
        {
            if (!Headlines.Waiting || Headlines.Showing) return;
            var managing = SceneController.Instance != null && SceneController.Instance.CurrentState == GameState.Managing;
            if (!managing || GlobalValues.DataTeam == null || GlobalValues.WatchingMatch) return;
            if (Features.CeoCareer.PanelOpen || Features.Lifestyle.DecisionShown) return;
            Headlines.ShowNext();
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[Headlines] {e}");
            _next = Time.unscaledTime + 30f;
        }
    }
}
