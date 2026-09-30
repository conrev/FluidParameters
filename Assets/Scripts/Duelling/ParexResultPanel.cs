using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using TMPro;
using Parex;

// A fully code-built result panel for the "similarly convincing reconstructions" view. No prefab, no editor
// layout — call Show(ResolvedResult) and it builds a screen-space overlay panel with one card per scenario,
// a share bar, per-parameter ranges, and a View button that loads that scenario's run into the player.
//
// This is a reference implementation meant to be adapted or replaced. It reads only ParexResult / Resolved
// Result, so anything you build against the same schema drops straight in. It honours the RESULT_SCHEMA rules:
// whole-percent shares, no re-normalising, notes verbatim, the laplace-overconfident floor, and the
// insufficient-data / empty-scenario states. It is dimension-agnostic — a card shows however many parameters
// the scenario carries.

public class ParexResultPanel : MonoBehaviour
{
    [Tooltip("Player that View buttons load the chosen reconstruction into.")]
    [SerializeField] private ParexRunPlayer player;

    [Tooltip("Optional parent to build under. If empty, a screen-space overlay canvas is created automatically.")]
    [SerializeField] private RectTransform container;

    // --- palette (tweak freely) ---
    private static readonly Color BgPanel = new Color(0.09f, 0.11f, 0.12f, 0.98f);
    private static readonly Color BgCard  = new Color(0.15f, 0.18f, 0.19f, 1f);
    private static readonly Color Track   = new Color(1f, 1f, 1f, 0.10f);
    private static readonly Color Ink     = new Color(0.90f, 0.93f, 0.92f, 1f);
    private static readonly Color Muted   = new Color(0.90f, 0.93f, 0.92f, 0.55f);
    private static readonly Color Btn     = new Color(1f, 1f, 1f, 0.14f);
    private static readonly Color[] Badge =
    {
        new Color(0.13f, 0.66f, 0.75f), // teal
        new Color(0.79f, 0.57f, 0.25f), // amber
        new Color(0.55f, 0.45f, 0.78f), // violet
        new Color(0.40f, 0.70f, 0.45f), // green
    };

    private RectTransform root;

    private static TMP_FontAsset font;
    private static TMP_FontAsset Font => font != null ? font : (font = TMP_Settings.defaultFontAsset);

    // ---------------------------------------------------------------- public API

    public void Show(ResolvedResult resolved)
    {
        if (resolved == null || resolved.Result == null)
        {
            return;
        }

        EnsureRoot();
        Rebuild(resolved);
        root.gameObject.SetActive(true);
    }

    public void Hide()
    {
        if (root != null)
        {
            root.gameObject.SetActive(false);
        }
    }

    // ---------------------------------------------------------------- build

    private void EnsureRoot()
    {
        if (root != null)
        {
            return;
        }

        Transform parent = container;

        if (parent == null)
        {
            var canvasGo = new GameObject("ParexResultCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas   = canvasGo.GetComponent<Canvas>();
            canvas.renderMode  = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode        = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);

            parent = canvasGo.transform;
            EnsureEventSystem();
        }

        var panel = MakeImage("ParexResultPanel", parent, BgPanel).gameObject;
        root = (RectTransform)panel.transform;
        root.anchorMin = new Vector2(0.5f, 1f);
        root.anchorMax = new Vector2(0.5f, 1f);
        root.pivot     = new Vector2(0.5f, 1f);
        root.anchoredPosition = new Vector2(0f, -40f);
        root.sizeDelta = new Vector2(640f, 0f);           // width fixed; height driven by the fitter

        VLayout(panel, 18, 10);
        var fit = panel.AddComponent<ContentSizeFitter>();
        fit.verticalFit   = ContentSizeFitter.FitMode.PreferredSize;
        fit.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
    }

    private static void EnsureEventSystem()
    {
        // The scene normally already has one (the duel UI needs it). This is only a fallback.
        if (EventSystem.current == null)
        {
            new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
        }
    }

    private void Rebuild(ResolvedResult resolved)
    {
        for (var i = root.childCount - 1; i >= 0; i--)
        {
            DestroyImmediate(root.GetChild(i).gameObject);
        }

        var result = resolved.Result;
        var conv   = result.convergence;
        var distinct = conv != null ? conv.distinctScenarios : (result.scenarios != null ? result.scenarios.Count : 0);
        var status   = conv != null ? conv.status : "?";

        MakeText("Similarly convincing reconstructions", root, 22, Ink, FontStyles.Bold);
        MakeText($"{distinct} distinct · from {result.totalComparison} comparisons · {status}", root, 13, Muted);
        MakeText(Cta(status), root, 14, Ink);

        if (result.scenarios == null || result.scenarios.Count == 0)
        {
            MakeText("Not enough signal yet — more comparisons are needed.", root, 15, Muted);
        }
        else
        {
            for (var i = 0; i < resolved.Scenarios.Count; i++)
            {
                BuildCard(root, resolved.Scenarios[i], result, i);
            }
        }

        // Dropped mass (schema: hint when the posterior is diffuse).
        if (result.meta != null && result.meta.droppedShare > 0.15f)
        {
            MakeText($"{Mathf.RoundToInt(result.meta.droppedShare * 100)}% of the posterior sits in minor reconstructions not shown.",
                root, 12, Muted);
        }

        // Notes verbatim — the honesty contract.
        if (result.notes != null)
        {
            foreach (var n in result.notes)
            {
                MakeText("• " + n, root, 12, Muted);
            }
        }
        if (result.meta != null && result.meta.laplaceOverconfident)
        {
            MakeText("• Ranges are a floor — the true spread is wider.", root, 12, Muted);
        }
    }

    private void BuildCard(Transform parent, ResolvedScenario rs, ParexResult result, int index)
    {
        var s = rs.Scenario;
        var badge = Badge[index % Badge.Length];

        var card = MakeImage("Card", parent, BgCard).gameObject;
        VLayout(card, 12, 6);
        Fit(card);

        // Row: badge + share + spacer + View
        var row = MakeRow("Row", card.transform, 8);
        var isBest = result.best != null && s.id == result.best.scenarioId;
        MakeText(isBest ? $"{s.id} ★" : s.id, row.transform, 20, badge, FontStyles.Bold);
        MakeText($"{Mathf.RoundToInt(s.share * 100)}% share", row.transform, 16, Ink, FontStyles.Bold);
        Spacer(row);
        var view = MakeButton("View", row, () => OnView(rs));
        view.interactable = rs.Resolved;

        // Share bar (fraction expressed by anchors, so it's layout-width-independent)
        Bar(card.transform, s.share, badge);

        MakeText($"near-best {Mathf.RoundToInt(s.probNearBest * 100)}%", card.transform, 12, Muted);

        // One line per parameter — dimension-agnostic.
        if (s.parameters != null)
        {
            foreach (var p in s.parameters)
            {
                MakeText(p.Value.IsPoint
                    ? $"{p.Key} = {p.Value.value}"
                    : $"{p.Key} = {p.Value.value}   [{p.Value.lo}, {p.Value.hi}]",
                    card.transform, 14, Ink);
            }
        }

        if (!rs.Resolved)
        {
            MakeText("(no matching run in the library)", card.transform, 12, Muted);
        }
    }

    private void OnView(ResolvedScenario rs)
    {
        if (rs == null || !rs.Resolved || player == null)
        {
            return;
        }

        if (player.Open(rs.RunName))
        {
            player.ShowNormalized(1f);   // the settled state
        }
    }

    private static string Cta(string status)
    {
        switch (status)
        {
            case "converged":         return "One reconstruction clearly dominates.";
            case "competing":         return "Several reconstructions are comparably convincing — compare them.";
            case "refining":          return "Still refining — more comparisons would sharpen this.";
            case "insufficient_data": return "Not enough input yet.";
            default:                  return "";
        }
    }

    // ---------------------------------------------------------------- tiny UI helpers

    private static RectTransform MakeRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    private static Image MakeImage(string name, Transform parent, Color color)
    {
        var rt  = MakeRect(name, parent);
        var img = rt.gameObject.AddComponent<Image>();
        img.color = color;
        return img;
    }

    private static TextMeshProUGUI MakeText(string content, Transform parent, float size, Color color,
        FontStyles style = FontStyles.Normal, TextAlignmentOptions align = TextAlignmentOptions.Left)
    {
        var rt = MakeRect("Text", parent);
        var t  = rt.gameObject.AddComponent<TextMeshProUGUI>();
        if (Font != null) t.font = Font;
        t.text      = content;
        t.fontSize  = size;
        t.color     = color;
        t.fontStyle = style;
        t.alignment = align;
        return t;
    }

    private static GameObject MakeRow(string name, Transform parent, float spacing)
    {
        var go = MakeRect(name, parent).gameObject;
        var h  = go.AddComponent<HorizontalLayoutGroup>();
        h.spacing              = spacing;
        h.childControlWidth    = true;
        h.childControlHeight   = true;
        h.childForceExpandWidth  = false;
        h.childForceExpandHeight = false;
        h.childAlignment       = TextAnchor.MiddleLeft;
        return go;
    }

    private static void Spacer(GameObject row)
    {
        var rt = MakeRect("Spacer", row.transform);
        rt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
    }

    private static Button MakeButton(string label, GameObject row, UnityAction onClick)
    {
        var rt  = MakeRect("Button", row.transform);
        var img = rt.gameObject.AddComponent<Image>();
        img.color = Btn;

        var btn = rt.gameObject.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(onClick);

        var le = rt.gameObject.AddComponent<LayoutElement>();
        le.preferredWidth  = 84f;
        le.minWidth        = 84f;
        le.preferredHeight = 30f;

        var t   = MakeText(label, rt, 15, Ink, FontStyles.Normal, TextAlignmentOptions.Center);
        var trt = t.rectTransform;
        trt.anchorMin = Vector2.zero;
        trt.anchorMax = Vector2.one;
        trt.offsetMin = Vector2.zero;
        trt.offsetMax = Vector2.zero;

        return btn;
    }

    private static void Bar(Transform parent, float fraction, Color color)
    {
        var track = MakeImage("Bar", parent, Track);
        var le = track.gameObject.AddComponent<LayoutElement>();
        le.preferredHeight = 8f;
        le.minHeight       = 8f;

        var fill = MakeImage("Fill", track.transform, color);
        var frt  = fill.rectTransform;
        frt.anchorMin = new Vector2(0f, 0f);
        frt.anchorMax = new Vector2(Mathf.Clamp01(fraction), 1f);
        frt.offsetMin = Vector2.zero;
        frt.offsetMax = Vector2.zero;
    }

    private static void VLayout(GameObject go, int pad, float spacing)
    {
        var v = go.AddComponent<VerticalLayoutGroup>();
        v.padding = new RectOffset(pad, pad, pad, pad);
        v.spacing = spacing;
        v.childControlWidth    = true;
        v.childControlHeight   = true;
        v.childForceExpandWidth  = true;
        v.childForceExpandHeight = false;
    }

    private static void Fit(GameObject go)
    {
        go.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
    }
}
