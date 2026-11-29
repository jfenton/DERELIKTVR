using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using TMPro;
using UnityEngine;

namespace DereliktVR
{
    // VR Options as one of the game's own options submenus. Choosing it runs the game's own
    // "open the Sound panel" (UiOptionsPanel.OpenSoundPanel), so it opens, stacks, goes back
    // and closes exactly as Sound does; while it is VR Options, that panel's rows are swapped
    // for the VR settings (copies of its own dial and on/off rows) and its title reads VR
    // OPTIONS. Opening Sound normally shows the Sound rows again. A Section dial at the top
    // pages through the groups of settings.
    static class NativeVrOptions
    {
        sealed class Line
        {
            public VrOptions.Row Row;          // null: the section dial
            public GameObject Root;
            public global::UI.UiDeal Deal;
            public global::UI.UiSwitch Switch;
            public TMP_Text Value;
            public global::UI.UiNavigateElement[] Elements = Array.Empty<global::UI.UiNavigateElement>();
            public int Page = -1;
            public bool Fitted;
            public int ShownFrame = -1;
        }

        sealed class Dressing
        {
            public global::UI.UiSoundOptionsPanel Panel;
            public readonly List<GameObject> Originals = new List<GameObject>();
            public readonly List<Line> Lines = new List<Line>();
            public Line Section;
            public TMP_Text Title;
            public string TitleText;
            public global::UI.UiNavigateElement FirstSelected;
            public bool Dressed;
            public bool Upper;
            public float ShownAt;
            public bool LoggedIgnore;
            public string ShownVisibility;

            // The rows' layout group, and how the Sound panel had it.
            public Transform Container;
            public UnityEngine.UI.VerticalLayoutGroup Layout;
            public bool SavedExpand, SavedControl;
            public TextAnchor SavedAlignment;
            public float SavedSpacing;
        }

        // Rows sit from the top at a fixed height: the container split for this many rows,
        // so the most a page has (the section dial and six settings) stays clear of Back.

        const int Middle = 500;
        static bool _openingVr;
        static bool _vrMode;
        static bool _syncing;
        static int _page;
        static readonly Dictionary<IntPtr, Dressing> _panels = new Dictionary<IntPtr, Dressing>();
        static bool _loggedFailure;

        public static void Apply(Harmony harmony)
        {
            Patch(harmony, typeof(global::UI.UiOptionsPanel), "OpenSoundPanel", nameof(OpenSoundPrefix), true);
            Patch(harmony, typeof(global::UI.UiSoundOptionsPanel), "Init", nameof(SoundPostfix), false);
            Patch(harmony, typeof(global::UI.UiSoundOptionsPanel), "OnEnable", nameof(SoundPostfix), false);
            Patch(harmony, typeof(global::UI.UiSoundOptionsPanel), "OnBackButton", nameof(BackPrefix), true);
            Patch(harmony, typeof(global::UI.UiPanelWithButtonNavigation), "OnCancel", nameof(CancelPrefix), true);
        }

        static void Patch(Harmony harmony, Type type, string name, string method, bool prefix)
        {
            try
            {
                var target = AccessTools.Method(type, name);
                if (target == null)
                {
                    Plugin.Log.LogWarning(type.Name + "." + name + " not found; VR Options cannot use the game's submenu.");
                    return;
                }
                var patch = new HarmonyMethod(typeof(NativeVrOptions), method);
                if (prefix)
                    harmony.Patch(target, prefix: patch);
                else
                    harmony.Patch(target, postfix: patch);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not patch " + type.Name + "." + name + ": " + ex.Message);
            }
        }

        // The VR Options entry: the game opens its Sound panel, which is shown as VR Options.
        public static void Open(global::UI.UiPanelWithButtonNavigation from)
        {
            var options = from != null ? from.TryCast<global::UI.UiOptionsPanel>() : null;
            if (options == null)
            {
                VrOptions.OpenMenu();
                return;
            }
            _openingVr = true;
            try
            {
                options.OpenSoundPanel();
            }
            finally
            {
                _openingVr = false;
            }
            Plugin.Log.LogInfo("VR Options opened as a game submenu.");
        }

        static void BackPrefix(global::UI.UiSoundOptionsPanel __instance)
        {
            _backFrame = Time.frameCount;
            if (_vrMode)
                Plugin.Log.LogInfo("VR Options: Back (ignoring input " + (__instance != null && __instance._ignoreInput) + ").");
        }

        static void CancelPrefix(global::UI.UiPanelWithButtonNavigation __instance)
        {
            if (__instance != null && __instance.TryCast<global::UI.UiSoundOptionsPanel>() != null)
                _backFrame = Time.frameCount;
            if (_vrMode && __instance != null && __instance.TryCast<global::UI.UiSoundOptionsPanel>() != null)
                Plugin.Log.LogInfo("VR Options: cancel pressed (ignoring input " + __instance._ignoreInput + ").");
        }

        // Back that never reaches the panel (Escape, the controller's back, or a click on its
        // Back button) is passed on to it here, one frame later, if the game has not acted.
        static int _backFrame = -10;
        static int _backAskedFrame = -10;
        static bool _backHooked;

        static void CheckBack(Dressing d)
        {
            if (!_backHooked && d.Panel.backButton != null)
            {
                _backHooked = true;
                d.Panel.backButton.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(
                    new Action(() => _backAskedFrame = Time.frameCount)));
            }

            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
                _backAskedFrame = Time.frameCount;

            if (_backAskedFrame >= 0 && Time.frameCount - _backAskedFrame >= 2)
            {
                bool handled = _backFrame >= _backAskedFrame;
                _backAskedFrame = -10;
                if (!handled && d.Panel.gameObject.activeInHierarchy)
                {
                    Plugin.Log.LogInfo("VR Options: Back did not reach the panel (ignoring input " + d.Panel._ignoreInput + "); closing it directly.");
                    d.Panel._ignoreInput = false;
                    d.Panel.OnBackButton();
                }
            }
        }

        static void OpenSoundPrefix()
        {
            _vrMode = _openingVr;
        }

        static void SoundPostfix(global::UI.UiSoundOptionsPanel __instance)
        {
            Guard(() => Apply(__instance));
        }

        public static void Tick()
        {
            if (_panels.Count == 0)
                return;
            Guard(() =>
            {
                foreach (Dressing d in _panels.Values)
                {
                    if (d.Panel == null || !d.Panel.gameObject.activeInHierarchy)
                        continue;
                    if (d.Dressed != _vrMode)
                        Apply(d.Panel);
                    if (d.Dressed)
                    {
                        Refresh(d);
                        CheckBack(d);
                    }
                }
            });
        }

        static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                if (_loggedFailure)
                    return;
                _loggedFailure = true;
                Plugin.Log.LogWarning("VR Options submenu failed: " + ex);
            }
        }

        static void Apply(global::UI.UiSoundOptionsPanel panel)
        {
            if (panel == null)
                return;
            if (!_panels.TryGetValue(panel.Pointer, out Dressing d))
            {
                if (!_vrMode)
                    return;
                d = Build(panel);
                if (d == null)
                    return;
                _panels[panel.Pointer] = d;
            }

            if (_vrMode)
                Dress(d);
            else
                Undress(d);
        }

        // ---- Building the VR rows from the panel's own rows -----------------------------

        static Dressing Build(global::UI.UiSoundOptionsPanel panel)
        {
            global::UI.UiDeal music = panel.musicVolumeDeal, sfx = panel.sfxVolumeDeal;
            global::UI.UiSwitch streamer = panel.streamerMode;
            if (music == null || sfx == null)
            {
                Plugin.Log.LogWarning("The Sound panel has no dials to copy; VR Options stays its own screen.");
                return null;
            }

            Transform dealRow = RowOf(music.transform, sfx.transform);
            if (dealRow == null || dealRow.parent == null)
                return null;
            Transform container = dealRow.parent;
            Transform switchRow = streamer != null ? RowUnder(streamer.transform, container) : null;

            var d = new Dressing { Panel = panel, Container = container };
            d.Layout = container.GetComponent<UnityEngine.UI.VerticalLayoutGroup>();
            if (d.Layout != null)
            {
                d.SavedExpand = d.Layout.childForceExpandHeight;
                d.SavedControl = d.Layout.childControlHeight;
                d.SavedAlignment = d.Layout.childAlignment;
                d.SavedSpacing = d.Layout.spacing;
            }
            for (int i = 0; i < container.childCount; i++)
                d.Originals.Add(container.GetChild(i).gameObject);

            TMP_Text labelSample = LabelIn(dealRow, music);
            d.Upper = labelSample != null && !string.IsNullOrEmpty(labelSample.text) && labelSample.text == labelSample.text.ToUpperInvariant();

            d.Section = MakeDeal(d, dealRow, container, music, "Section", null);
            List<VrOptions.Page> pages = VrOptions.Model();
            for (int p = 0; p < pages.Count; p++)
            {
                foreach (VrOptions.Row row in pages[p].Rows)
                {
                    Line line = row.Flag != null && switchRow != null && streamer != null
                        ? MakeSwitch(d, switchRow, container, streamer, row)
                        : MakeDeal(d, dealRow, container, music, row.Label, row);
                    if (line == null)
                        continue;
                    line.Page = p;
                    d.Lines.Add(line);
                }
            }

            d.Title = FindTitle(panel, container);
            if (d.Title != null)
                d.TitleText = d.Title.text;
            d.FirstSelected = panel.firstSelectedButton;
            Plugin.Log.LogInfo("VR Options built into the game's Sound panel: " + d.Lines.Count + " settings on " + pages.Count
                + " pages, title " + (d.Title != null ? "\"" + d.TitleText + "\"" : "not found") + ", rows "
                + (d.Layout != null ? "in a vertical layout" : "without a layout group") + ".");
            return d;
        }

        // The child of the rows' shared parent that holds `a` (and not `b`).
        static Transform RowOf(Transform a, Transform b)
        {
            for (Transform t = a; t != null && t.parent != null; t = t.parent)
            {
                if (b.IsChildOf(t.parent) && !b.IsChildOf(t))
                    return t;
            }
            return null;
        }

        static Transform RowUnder(Transform t, Transform container)
        {
            for (; t != null; t = t.parent)
            {
                if (t.parent == container)
                    return t;
            }
            return null;
        }

        static GameObject CloneRow(Transform row, Transform container, string name)
        {
            GameObject clone = UnityEngine.Object.Instantiate(row.gameObject, container, false);
            clone.name = "DereliktVR " + name;
            var behaviours = clone.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                if (behaviours[i] != null && Il2.ClassName(behaviours[i]).Contains("Localize"))
                    UnityEngine.Object.DestroyImmediate(behaviours[i]);
            }
            clone.SetActive(false);
            return clone;
        }

        static Line MakeDeal(Dressing d, Transform template, Transform container, global::UI.UiDeal sample, string label, VrOptions.Row row)
        {
            GameObject go = CloneRow(template, container, label);
            global::UI.UiDeal deal = go.GetComponentInChildren<global::UI.UiDeal>(true);
            if (deal == null)
            {
                UnityEngine.Object.Destroy(go);
                return null;
            }

            var line = new Line { Row = row, Root = go, Deal = deal };
            line.Value = ValueTextOf(deal);
            if (line.Value != null)
            {
                float size = line.Value.fontSize;
                line.Value.fontSizeMax = size;
                line.Value.fontSizeMin = size * 0.45f;
                line.Value.enableAutoSizing = true;
                line.Value.overflowMode = TextOverflowModes.Truncate;
            }
            SetLabel(go.transform, deal, line.Value, Cased(d, label));

            deal.minDealValue = 0;
            deal.maxDealValue = Middle * 2;
            deal.increment = 1;
            global::UI.UiSoundOptionsPanel panel = d.Panel;
            deal.Init(DelegateSupport.ConvertDelegate<Il2CppSystem.Action<int>>(new Action<int>(v => OnDeal(d, line, v))));
            Recentre(deal);

            var highlight = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<global::UI.UiNavigateElement>>(
                new Action<global::UI.UiNavigateElement>(e => panel.OnHighlighted(e)));
            var elements = new List<global::UI.UiNavigateElement>();
            if (deal.decreaseButton != null)
            {
                deal.decreaseButton.Init(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() => Step(d, line, -1))), highlight);
                elements.Add(deal.decreaseButton);
            }
            if (deal.increaseButton != null)
            {
                deal.increaseButton.Init(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() => Step(d, line, 1))), highlight);
                elements.Add(deal.increaseButton);
            }
            line.Elements = SortByX(elements);
            return line;
        }

        static Line MakeSwitch(Dressing d, Transform template, Transform container, global::UI.UiSwitch sample, VrOptions.Row row)
        {
            GameObject go = CloneRow(template, container, row.Label);
            global::UI.UiSwitch sw = go.GetComponentInChildren<global::UI.UiSwitch>(true);
            if (sw == null)
            {
                UnityEngine.Object.Destroy(go);
                return null;
            }

            var line = new Line { Row = row, Root = go, Switch = sw };
            SetLabel(go.transform, null, null, Cased(d, row.Label), sw);
            global::UI.UiSoundOptionsPanel panel = d.Panel;
            sw.Init(DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() => OnSwitch(line))),
                DelegateSupport.ConvertDelegate<Il2CppSystem.Action<global::UI.UiNavigateElement>>(
                    new Action<global::UI.UiNavigateElement>(e => panel.OnHighlighted(e))));
            sw.SetSwitch(row.Flag.Value);
            var elements = new List<global::UI.UiNavigateElement>();
            if (sw.onButton != null)
                elements.Add(sw.onButton);
            if (sw.offButton != null)
                elements.Add(sw.offButton);
            line.Elements = SortByX(elements);
            return line;
        }

        static int PathDepth(Transform t, Transform root)
        {
            int n = 0;
            for (; t != null && t != root; t = t.parent)
                n++;
            return n;
        }

        static global::UI.UiNavigateElement[] SortByX(List<global::UI.UiNavigateElement> list)
        {
            list.Sort((a, b) => a.transform.position.x.CompareTo(b.transform.position.x));
            return list.ToArray();
        }

        static TMP_Text ValueTextOf(global::UI.UiDeal deal)
        {
            try
            {
                object value = Il2.Field(typeof(global::UI.UiDeal), "valueText")?.GetValue(deal);
                if (value is Component c && c != null)
                    return c.TryCast<TMP_Text>();
            }
            catch (Exception)
            {
            }
            return null;
        }

        // The row's label: its text that is not the value and not on the arrows or switch buttons.
        static TMP_Text LabelIn(Transform row, global::UI.UiDeal deal, global::UI.UiSwitch sw = null)
        {
            TMP_Text value = deal != null ? ValueTextOf(deal) : null;
            var texts = row.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text t = texts[i];
                if (t == null || t == value)
                    continue;
                if (deal != null && ((deal.decreaseButton != null && t.transform.IsChildOf(deal.decreaseButton.transform))
                    || (deal.increaseButton != null && t.transform.IsChildOf(deal.increaseButton.transform))))
                    continue;
                if (sw != null && ((sw.onButton != null && t.transform.IsChildOf(sw.onButton.transform))
                    || (sw.offButton != null && t.transform.IsChildOf(sw.offButton.transform))))
                    continue;
                return t;
            }
            return null;
        }

        static void SetLabel(Transform row, global::UI.UiDeal deal, TMP_Text value, string text, global::UI.UiSwitch sw = null)
        {
            TMP_Text label = LabelIn(row, deal, sw);
            if (label != null)
                label.text = text;
        }

        static TMP_Text FindTitle(global::UI.UiSoundOptionsPanel panel, Transform container)
        {
            var texts = panel.GetComponentsInChildren<TMP_Text>(true);
            TMP_Text best = null;
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text t = texts[i];
                if (t == null || t.transform.IsChildOf(container) || string.IsNullOrEmpty(t.text))
                    continue;
                if (t.text.IndexOf("SOUND", StringComparison.OrdinalIgnoreCase) >= 0)
                    return t;
                if (best == null || t.fontSize > best.fontSize)
                    best = t;
            }
            return best;
        }

        static string Cased(Dressing d, string text)
        {
            return d.Upper ? text.ToUpperInvariant() : text;
        }

        // ---- Showing ---------------------------------------------------------------------

        static void Dress(Dressing d)
        {
            if (!d.Dressed)
            {
                for (int i = 0; i < d.Originals.Count; i++)
                {
                    if (d.Originals[i] != null)
                        d.Originals[i].SetActive(false);
                }
                d.Dressed = true;
                d.ShownAt = Time.unscaledTime;
                d.LoggedIgnore = false;
                PinRows(d);
                Plugin.Log.LogInfo("Sound panel shown as VR Options.");
            }

            ShowPage(d, _page);
        }

        static void Undress(Dressing d)
        {
            if (!d.Dressed)
                return;
            d.Dressed = false;
            if (d.Section?.Root != null)
                d.Section.Root.SetActive(false);
            foreach (Line line in d.Lines)
            {
                if (line.Root != null)
                    line.Root.SetActive(false);
            }
            for (int i = 0; i < d.Originals.Count; i++)
            {
                if (d.Originals[i] != null)
                    d.Originals[i].SetActive(true);
            }
            if (d.Title != null && d.TitleText != null)
                d.Title.text = d.TitleText;
            if (d.Layout != null)
            {
                d.Layout.childForceExpandHeight = d.SavedExpand;
                d.Layout.childControlHeight = d.SavedControl;
                d.Layout.childAlignment = d.SavedAlignment;
                d.Layout.spacing = d.SavedSpacing;
            }
            if (d.FirstSelected != null)
            {
                d.Panel.firstSelectedButton = d.FirstSelected;
                d.Panel.SelectAnotherButton(d.FirstSelected);
            }
            Plugin.Log.LogInfo("Sound panel shown as Sound again.");
        }

        static void ShowPage(Dressing d, int page)
        {
            int count = VrOptions.Model().Count;
            if (count == 0)
                return;
            _page = ((page % count) + count) % count;
            if (d.Section?.Root != null)
                d.Section.Root.SetActive(true);

            var shown = new List<Line>();
            if (d.Section != null)
                shown.Add(d.Section);
            d.ShownVisibility = Visibility(d);
            foreach (Line line in d.Lines)
            {
                bool on = line.Page == _page && (line.Row?.Visible == null || line.Row.Visible());
                if (line.Root != null && line.Root.activeSelf != on)
                    line.Root.SetActive(on);
                if (on)
                    shown.Add(line);
            }


            // Up and down run through the shown rows, column for column.
            for (int i = 0; i < shown.Count; i++)
            {
                Line above = i > 0 ? shown[i - 1] : null;
                Line below = i + 1 < shown.Count ? shown[i + 1] : null;
                for (int k = 0; k < shown[i].Elements.Length; k++)
                {
                    global::UI.UiNavigateElement e = shown[i].Elements[k];
                    e.SetTopNeighbour(above != null ? Column(above, k) : null);
                    e.SetBottomNeighbour(below != null ? Column(below, k) : null);
                }
            }

            global::UI.UiNavigateElement first = d.Section != null && d.Section.Elements.Length > 0 ? d.Section.Elements[d.Section.Elements.Length - 1] : null;
            if (first != null)
            {
                d.Panel.firstSelectedButton = first;
                var selected = d.Panel._selectedButton;
                bool stillShown = false;
                if (selected != null)
                {
                    foreach (Line line in shown)
                        foreach (var e in line.Elements)
                            if (e.Pointer == selected.Pointer)
                                stillShown = true;
                }
                if (!stillShown)
                    d.Panel.SelectAnotherButton(first);
            }
            Refresh(d);
        }

        // Rows stack from the top at their own height.
        static void PinRows(Dressing d)
        {
            if (d.Layout != null)
            {
                d.Layout.childForceExpandHeight = false;
                d.Layout.childControlHeight = true;
                d.Layout.spacing = 0f;
                d.Layout.childAlignment = Upper(d.SavedAlignment);
            }
        }

        static TextAnchor Upper(TextAnchor a)
        {
            switch (a)
            {
                case TextAnchor.MiddleLeft:
                case TextAnchor.LowerLeft:
                    return TextAnchor.UpperLeft;
                case TextAnchor.MiddleRight:
                case TextAnchor.LowerRight:
                    return TextAnchor.UpperRight;
                case TextAnchor.UpperLeft:
                case TextAnchor.UpperRight:
                case TextAnchor.UpperCenter:
                    return a;
                default:
                    return TextAnchor.UpperCenter;
            }
        }

        // The value text spans the gap between its arrows, so names (Weapons, Auditorium) fit
        // instead of being cut to a few letters.
        const float WidenBy = 0.7f;         // the arrows' gap grows by this share of itself

        // The right arrow moves out by a share of the gap (moved in world space, so it works
        // whatever its parent); the value box, centred on its own pivot as the game has it,
        // moves half as far and grows. Only relative moves: the value's place itself is the
        // game's (between the arrows).
        static void FitValue(Line line)
        {
            line.Fitted = true;
            if (line.Value == null || line.Deal == null || line.Deal.increaseButton == null || line.Deal.decreaseButton == null)
                return;
            Transform inc = line.Deal.increaseButton.transform, dec = line.Deal.decreaseButton.transform;
            Vector3 gap = inc.position - dec.position;
            if (gap.magnitude <= 1e-4f)
                return;
            Vector3 extra = gap * WidenBy;
            inc.position += extra;

            var value = line.Value.rectTransform;
            float width = value.rect.width;
            value.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width * 1.6f);
            value.position += extra * 0.5f;

            line.Value.alignment = TextAlignmentOptions.Center;
            // Down one of the pixel font's pixels (7 to its size), level with the labels.
            value.anchoredPosition -= new Vector2(0f, line.Value.fontSize / 7f);
            // The widened value sits over the left arrow and is drawn after it: it must not catch
            // the clicks meant for the arrow.
            line.Value.raycastTarget = false;
            // The game's own size; it only shrinks when a long value would not fit.
            line.Value.fontSizeMin = line.Value.fontSizeMax * 0.45f;
            if (!_loggedFit)
            {
                _loggedFit = true;
                Dump(line);
            }
        }

        static void Dump(Line line)
        {
            var sb = new System.Text.StringBuilder("VR Options dial row layout:");
            var all = line.Root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                RectTransform r = t.TryCast<RectTransform>();
                sb.Append("\n  ").Append(t.name).Append(" parent ").Append(t.parent != null ? t.parent.name : "-")
                  .Append(" local x ").Append(t.localPosition.x.ToString("0.0")).Append(" world x ").Append(t.position.x.ToString("0.000"))
                  .Append(" scale ").Append(t.lossyScale.x.ToString("0.000"));
                if (r != null)
                    sb.Append(" anchors ").Append(r.anchorMin.x.ToString("0.0")).Append('-').Append(r.anchorMax.x.ToString("0.0"))
                      .Append(" pivot ").Append(r.pivot.x.ToString("0.0")).Append(" size ").Append(r.rect.width.ToString("0"));
                var comps = t.GetComponents<Component>();
                for (int k = 0; k < comps.Length; k++)
                    if (comps[k] != null && !(comps[k] is Transform))
                        sb.Append(' ').Append(Il2.ClassName(comps[k]));
            }
            Plugin.Log.LogInfo(sb.ToString());
        }

        static bool _loggedFit;

        static void MaybeFit(Line line)
        {
            if (line == null || line.Fitted || line.Root == null)
                return;
            if (line.Switch != null && (_column == null || !_column.Fitted))
                return;
            if (!line.Root.activeInHierarchy)
            {
                line.ShownFrame = -1;
                return;
            }
            if (line.ShownFrame < 0)
                line.ShownFrame = Time.frameCount;
            else if (Time.frameCount - line.ShownFrame >= 2)
            {
                if (line.Switch != null)
                    CentreSwitch(line);
                else
                    FitValue(line);
            }
        }

        // The dial whose arrows mark the value column (the Section dial, once widened).
        static Line _column;

        // ON / OFF centred on the value column, like the dials' values.
        static void CentreSwitch(Line line)
        {
            line.Fitted = true;
            var deal = _column?.Deal;
            if (deal?.increaseButton == null || deal.decreaseButton == null || line.Switch.onButton == null || line.Switch.offButton == null)
                return;
            float column = (deal.increaseButton.transform.position.x + deal.decreaseButton.transform.position.x) * 0.5f;
            Transform on = line.Switch.onButton.transform, off = line.Switch.offButton.transform;
            float shift = column - (on.position.x + off.position.x) * 0.5f;
            on.position += new Vector3(shift, 0f, 0f);
            off.position += new Vector3(shift, 0f, 0f);
        }

        // Which rows of the page are shown, as a string, to notice when a toggle hides or shows
        // others (the spectator camera's settings).
        static string Visibility(Dressing d)
        {
            var sb = new System.Text.StringBuilder();
            foreach (Line line in d.Lines)
                if (line.Page == _page)
                    sb.Append(line.Row?.Visible == null || line.Row.Visible() ? '1' : '0');
            return sb.ToString();
        }

        static global::UI.UiNavigateElement Column(Line line, int k)
        {
            if (line.Elements.Length == 0)
                return null;
            return line.Elements[Mathf.Min(k, line.Elements.Length - 1)];
        }

        static void Refresh(Dressing d)
        {
            if (d.Title != null)
            {
                string title = Cased(d, "VR Options");
                if (d.Title.text != title)
                    d.Title.text = title;
            }

            for (int i = 0; i < d.Originals.Count; i++)
            {
                if (d.Originals[i] != null && d.Originals[i].activeSelf)
                    d.Originals[i].SetActive(false);
            }

            // The panel waits for its own rows before it takes input (Back, Escape, the
            // sticks); with them hidden it can wait for ever. Let go once it has had time.
            if (d.Panel._ignoreInput && Time.unscaledTime - d.ShownAt > 0.5f)
            {
                d.Panel._ignoreInput = false;
                if (!d.LoggedIgnore)
                {
                    d.LoggedIgnore = true;
                    Plugin.Log.LogInfo("VR Options: the panel was still ignoring input; switched it on.");
                }
            }

            if (d.ShownVisibility != null && d.ShownVisibility != Visibility(d))
                ShowPage(d, _page);
            List<VrOptions.Page> pages = VrOptions.Model();
            _column = d.Section;
            MaybeFit(d.Section);
            foreach (Line line in d.Lines)
                MaybeFit(line);
            if (d.Section?.Value != null && _page < pages.Count)
                SetText(d.Section.Value, Cased(d, pages[_page].Short ?? pages[_page].Title));
            foreach (Line line in d.Lines)
            {
                if (line.Page != _page || line.Row == null)
                    continue;
                if (line.Value != null)
                    SetText(line.Value, Cased(d, line.Row.Value()));
                if (line.Switch != null && line.Row.Flag != null && line.Switch._isOn != line.Row.Flag.Value)
                {
                    _syncing = true;
                    try
                    {
                        line.Switch.SetSwitch(line.Row.Flag.Value);
                    }
                    finally
                    {
                        _syncing = false;
                    }
                }
            }
        }

        static void SetText(TMP_Text text, string value)
        {
            if (text.text != value)
                text.text = value;
        }

        // ---- Changes -----------------------------------------------------------------------

        static void OnDeal(Dressing d, Line line, int value)
        {
            if (_syncing)
                return;
            int direction = value > Middle ? 1 : value < Middle ? -1 : 0;
            Recentre(line.Deal);
            if (direction == 0)
                return;
            if (line.Row == null)
                ShowPage(d, _page + direction);
            else
                line.Row.Change(direction);
            Refresh(d);
        }

        static void Step(Dressing d, Line line, int direction)
        {
            try
            {
                if (line.Row == null)
                    ShowPage(d, _page + direction);
                else
                    line.Row.Change(direction);
                Refresh(d);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("VR Options change failed: " + ex.Message);
            }
        }

        static void Recentre(global::UI.UiDeal deal)
        {
            _syncing = true;
            try
            {
                deal.SetValue(Middle);
            }
            finally
            {
                _syncing = false;
            }
        }

        static void OnSwitch(Line line)
        {
            if (_syncing || line.Row?.Flag == null)
                return;
            bool on = line.Switch._isOn;
            line.Row.Flag.Value = on != line.Row.Flag.Value ? on : !line.Row.Flag.Value;
        }
    }
}
