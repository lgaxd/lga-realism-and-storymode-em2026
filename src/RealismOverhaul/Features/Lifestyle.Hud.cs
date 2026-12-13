using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace RealismOverhaul.Features;

public static partial class Lifestyle
{
    static void StartHud()
    {
        try
        {
            ClassInjector.RegisterTypeInIl2Cpp<CeoBadgeBehaviour>();
            var go = new GameObject("RealismOverhaul.CeoBadge.Host");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<CeoBadgeBehaviour>();
        }
        catch (Exception e) { Plugin.Log.LogError($"[Lifestyle] badge: {e}"); }
    }

    internal static bool Started => _started;
    internal static int PendingDecisions => _decisions.Count;
    internal static bool DecisionShown => DecisionOpen;
    internal static void ShowPending() => ShowDecision();

    internal static string BadgeTop(bool pt)
    {
        var ceo = Ceo;
        var name = ceo?.Nick is { Length: > 0 } n ? n : ceo?.Name ?? "CEO";
        return $"<b>{name}</b>   <color={(_wallet < 0 ? "#FF5A4F" : "#FFFFFF")}>{Money(_wallet)}</color>";
    }

    internal static string BadgeBottom(bool pt)
    {
        if (_decisions.Count > 0)
            return pt ? $"<color=#FFC83D><b>⚠ {_decisions.Count} DECISÃO(ÕES) PESSOAL(IS)</b></color>" : $"<color=#FFC83D><b>⚠ {_decisions.Count} PERSONAL DECISION(S)</b></color>";
        var hc = _health >= 60 ? "#4CD964" : _health >= 35 ? "#FFC83D" : "#FF5A4F";
        var bc = CeoCareer.Confidence >= 60 ? "#4CD964" : CeoCareer.Confidence >= 45 ? "#FFC83D" : "#FF5A4F";
        var line = $"{(pt ? "Saúde" : "Health")} <color={hc}>{_health}%</color>   ·   {(pt ? "Diretoria" : "Board")} <color={bc}>{CeoCareer.Confidence}%</color>";
        if (_fraud >= 40) line += $"   ·   Fraud Watch <color={(_fraud >= 70 ? "#FF5A4F" : "#FFC83D")}>{_fraud}</color>";
        return line;
    }

    internal static Color BadgeAccent => _decisions.Count > 0 ? Modal.Warn : _health >= 60 ? Modal.Good : _health >= 35 ? Modal.Warn : Modal.Bad;
}

/// The CEO's badge in the top bar, on every screen of a career: name, personal money, health and
/// the board's confidence; amber with a count when personal decisions wait. Clicking it opens the
/// waiting decision, or the PERSONAL LIFE tab. It also brings a waiting decision on screen.
public class CeoBadgeBehaviour : MonoBehaviour
{
    public CeoBadgeBehaviour(IntPtr ptr) : base(ptr) { }

    float _next;
    GameObject? _badge;
    Image? _bg, _accent;
    TMP_Text? _top, _bottom;

    void Update()
    {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 0.3f;
        try { Refresh(); }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[Lifestyle] badge: {e}");
            _next = Time.unscaledTime + 30f;
        }
    }

    void Refresh()
    {
        var managing = SceneController.Instance != null && SceneController.Instance.CurrentState == GameState.Managing;
        if (!managing || !Lifestyle.Started || GlobalValues.DataTeam == null)
        {
            if (_badge != null && !_badge.WasCollected) _badge.SetActive(false);
            return;
        }
        if (_badge == null || _badge.WasCollected)
        {
            var top = GameObject.Find("Canvas/MainWindows/TopMenu");
            if (top == null) return;
            Build(top.transform);
            if (_badge == null) return;
        }
        _badge.SetActive(true);
        var pt = UiKit.IsPortuguese();
        _top!.text = Lifestyle.BadgeTop(pt);
        _bottom!.text = Lifestyle.BadgeBottom(pt);
        var pending = Lifestyle.PendingDecisions > 0;
        _bg!.color = pending ? new Color(1f, 0.6f, 0.1f, 0.28f) : new Color(1f, 1f, 1f, 0.06f);
        _accent!.color = Lifestyle.BadgeAccent;

        // A decision waiting comes on screen by itself (not over a match or the CEO panel).
        if (pending && !Lifestyle.DecisionShown && !CeoCareer.PanelOpen && !GlobalValues.WatchingMatch && !Headlines.Showing && !Headlines.Waiting)
            Lifestyle.ShowPending();
    }

    void Build(Transform topBar)
    {
        var style = topBar.GetComponentInChildren<TMP_Text>(true);
        if (style == null) return;
        var bg = UiKit.Image(topBar, "RealismOverhaul.CeoBadge", new Color(1f, 1f, 1f, 0.06f),
            new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-460f, 0f), new Vector2(300f, 62f));
        bg.raycastTarget = true;
        _accent = UiKit.Image(bg.transform, "Accent", Modal.Good, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(5f, 0f));
        TMP_Text Line(string name, float size, float top, float height)
        {
            var t = UiKit.Text(bg.transform, name, style, "", size, Color.white, TextAlignmentOptions.Left,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), new Vector2(16f, -top), new Vector2(-24f, height));
            t.richText = true;
            t.raycastTarget = false;
            return t;
        }
        _top = Line("Top", 19f, 6f, 26f);
        _bottom = Line("Bottom", 15f, 34f, 22f);
        var button = bg.gameObject.AddComponent<Button>();
        button.targetGraphic = bg;
        button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(() =>
        {
            try
            {
                if (Lifestyle.PendingDecisions > 0) Lifestyle.ShowPending();
                else CeoCareer.Open("life");
            }
            catch (Exception e) { Plugin.Log.LogError($"[Lifestyle] badge click: {e}"); }
        })));
        _bg = bg;
        _badge = bg.gameObject;
        Plugin.Log.LogInfo("[Lifestyle] CEO badge added to the top bar");
    }
}
