using Il2CppInterop.Runtime;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace RealismOverhaul.Infrastructure;

/// A centered panel over a dimmed screen, drawn on its own canvas so it sits above every window,
/// with helpers for the texts and solid buttons inside it. Clicking the dimmed area closes it.
public static class Modal
{
    public static readonly Vector2 Mid = new(0.5f, 0.5f);

    public static readonly Color PanelColor = new(0.086f, 0.106f, 0.153f, 0.99f), CardColor = new(0.125f, 0.153f, 0.212f, 1f),
        Accent = new(0.27f, 0.85f, 0.95f, 1f), Muted = new(0.68f, 0.72f, 0.80f, 1f), Good = new(0.30f, 0.85f, 0.45f, 1f),
        Warn = new(1f, 0.78f, 0.24f, 1f), Bad = new(1f, 0.35f, 0.31f, 1f), GoButton = new(0.16f, 0.55f, 0.32f, 1f),
        ConfirmButton = new(0.85f, 0.55f, 0.12f, 1f), OffButton = new(0.25f, 0.27f, 0.32f, 1f);

    /// The root canvas to draw on: the hint's, or the biggest active one.
    public static Transform? Root(Component? hint)
    {
        if (hint != null && !hint.WasCollected && hint.GetComponentInParent<Canvas>() is { } c && c != null)
            return c.rootCanvas.transform;
        Canvas? best = null;
        foreach (var canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            if (canvas != null && canvas.isRootCanvas && canvas.isActiveAndEnabled &&
                (best == null || canvas.pixelRect.width * canvas.pixelRect.height > best.pixelRect.width * best.pixelRect.height))
                best = canvas;
        return best?.transform;
    }

    /// Opens the panel; returns (the whole overlay, the panel to fill).
    public static (GameObject Overlay, Transform Panel)? Open(Component? hint, string name, Vector2 size, Action onClose)
    {
        var root = Root(hint);
        if (root == null) return null;
        var dim = UiKit.Image(root, name, new Color(0f, 0f, 0f, 0.72f), Vector2.zero, Vector2.one, Mid, Vector2.zero, Vector2.zero);
        dim.raycastTarget = true;
        dim.transform.SetAsLastSibling();
        var canvas = dim.gameObject.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = 500;
        dim.gameObject.AddComponent<GraphicRaycaster>();
        var dimButton = dim.gameObject.AddComponent<Button>();
        dimButton.transition = Selectable.Transition.None;
        dimButton.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(onClose)));

        var panel = UiKit.Image(dim.transform, "Panel", PanelColor, Mid, Mid, Mid, Vector2.zero, size);
        panel.raycastTarget = true; // clicks on the panel don't close it
        var outline = panel.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color(Accent.r, Accent.g, Accent.b, 0.35f);
        outline.effectDistance = new Vector2(2f, -2f);
        UiKit.Image(panel.transform, "Accent", Accent, Mid, Mid, Mid, new Vector2(0f, size.y / 2f - 2f), new Vector2(size.x, 4f));
        return (dim.gameObject, panel.transform);
    }

    /// Any game text, to borrow its font.
    public static TMP_Text? Font(Component? hint)
    {
        if (hint != null && !hint.WasCollected && hint.GetComponentInChildren<TMP_Text>(true) is { } t && t != null) return t;
        foreach (var text in UnityEngine.Object.FindObjectsByType<TextMeshProUGUI>(FindObjectsSortMode.None))
            if (text != null && text.font != null) return text;
        return null;
    }

    public static TextMeshProUGUI Label(Transform parent, TMP_Text style, string text, float size, Color color, TextAlignmentOptions align,
        Vector2 pos, Vector2 rectSize, bool bold, bool wrap = false, float spacing = 0f)
    {
        var t = UiKit.Text(parent, "Text", style, text, size, color, align, Mid, Mid, Mid, pos, rectSize);
        t.richText = true;
        if (bold) t.fontStyle = FontStyles.Bold;
        if (wrap)
        {
            t.enableWordWrapping = true;
            t.overflowMode = TextOverflowModes.Overflow;
        }
        if (spacing != 0f) t.lineSpacing = spacing;
        return t;
    }

    public static Button Button(Transform parent, string name, TMP_Text style, string label, float size, Color color, Vector2 pos, Vector2 rectSize, Action onClick)
    {
        var bg = UiKit.Image(parent, name, color, Mid, Mid, Mid, pos, rectSize);
        bg.raycastTarget = true;
        var text = Label(bg.transform, style, label, size, Color.white, TextAlignmentOptions.Center, Vector2.zero, Vector2.zero, true);
        var rt = text.rectTransform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.sizeDelta = Vector2.zero;
        var button = bg.gameObject.AddComponent<Button>();
        button.targetGraphic = bg;
        var colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
        colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
        colors.selectedColor = Color.white;
        colors.disabledColor = new Color(0.8f, 0.8f, 0.8f, 0.7f);
        colors.colorMultiplier = 1.2f;
        button.colors = colors;
        button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(() =>
        {
            try { onClick(); }
            catch (Exception e) { Plugin.Log.LogError($"[Modal] {name}: {e}"); }
        })));
        return button;
    }
}
