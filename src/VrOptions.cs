using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Il2CppInterop.Runtime;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace DereliktVR
{
    // The standalone VR options menu (now only a fallback when VR Options cannot open as a game submenu) (the left controller's
    // menu button opens the game's pause menu, and closes this one). Pages built from the
    // game's own options rows (on / off choices and arrow dials) per setting, shown on the floating screen so the laser, sticks and A
    // work on it, and on the monitor for the mouse. While it is open the game is paused,
    // its gameplay input is switched off, and the mod's own gun and movement input stop.
    // Every change saves the config file, exactly as the hotkeys do.
    static class VrOptions
    {
        internal sealed class Row
        {
            public string Label;
            public Func<string> Value;
            public Action<int> Change;
            public ConfigEntry<bool> Flag;
            public Func<bool> Visible;

            // Built pieces.
            public TMP_Text LabelText;
            public TMP_Text ValueText;
            public GameObject Previous;
            public GameObject Next;
            public GameObject OnButton;
            public GameObject OffButton;
            public TMP_Text OnText;
            public TMP_Text OffText;
            public GameObject OnFrame;
            public GameObject OffFrame;
            public GameObject Selectable;

            public bool Owns(GameObject selected)
            {
                return selected != null && (selected == Previous || selected == Next || selected == OnButton || selected == OffButton);
            }

            public void Clear()
            {
                LabelText = ValueText = OnText = OffText = null;
                Previous = Next = OnButton = OffButton = OnFrame = OffFrame = Selectable = null;
            }
        }

        static GameObject _root;
        static TMP_FontAsset _font;
        static bool _open;
        static bool _menuHeld;
        static float _pauseCheckAt;
        static float _menuDownAt;
        static bool _menuUsed;
        const float MenuHold = 0.5f;
        static float _savedTimeScale = 1f;
        static bool _pausedTime;
        static CursorLockMode _savedLock;
        static bool _savedVisible;
        static InputActionMap _gameplayMap;
        static bool _disabledMap;
        static bool _loggedFailure;

        public static bool IsOpen => _open;

        // From the game's own Options menu entry.
        public static void OpenMenu()
        {
            if (!_open)
                Open();
        }

        public static void Tick()
        {
            try
            {
                bool menuButton = false;
                if (OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
                    menuButton = left.OptionsHeld || right.OptionsHeld;
                // The left menu button acts when held: on Quest under SteamVR a short press opens
                // SteamVR's dashboard and never reaches the game, while a held one does.
                if (menuButton && !_menuHeld)
                {
                    _menuDownAt = Time.unscaledTime;
                    _menuUsed = false;
                    Plugin.Log.LogInfo("Left menu button down.");
                }

                bool pressed = menuButton && !_menuUsed && Time.unscaledTime - _menuDownAt >= MenuHold;
                if (pressed)
                    _menuUsed = true;
                _menuHeld = menuButton;

                Keyboard keyboard = Keyboard.current;
                bool escape = _open && keyboard != null && keyboard.escapeKey.wasPressedThisFrame;
                if (escape || (pressed && _open))
                {
                    if (_open)
                        Close();
                    else
                        Open();
                }
                else if (pressed)
                {
                    // Where the runtime passes the menu button through, held it pauses too.
                    OpenPauseMenu();
                }

                CheckPause();

                if (!_open)
                    return;

                // The game re-locks the cursor for gameplay every frame.
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                FitStretch();
                UpdateRows();
            }
            catch (Exception ex)
            {
                Fail("VR options menu failed: " + ex.Message);
            }
        }

        // The game's pause menu (whose Options holds VR Options), from gameplay: the game's own
        // pause key (Escape) first; if the game has not paused shortly after, its pause panel
        // is shown directly.
        public static void OpenPauseMenu()
        {
            if (!HeadPosePatch.InGameplayNow())
                return;
            MenuPointer.TapKey(Key.Escape);
            _pauseCheckAt = Time.unscaledTime + 0.5f;
            Plugin.Log.LogInfo("Pause: pressing the game's pause key (Escape).");
        }

        static void CheckPause()
        {
            if (_pauseCheckAt <= 0f || Time.unscaledTime < _pauseCheckAt)
                return;
            _pauseCheckAt = 0f;
            if (Locomotion.ReceiverClass == "UiPausePanel" || !HeadPosePatch.InGameplayNow())
            {
                Plugin.Log.LogInfo("Pause: the pause menu is open (input to " + (Locomotion.ReceiverClass ?? "nothing") + ").");
                return;
            }

            try
            {
                var panelObject = UnityEngine.Object.FindFirstObjectByType(Il2CppType.Of<global::UI.UiPausePanel>(), FindObjectsInactive.Include);
                var panel = panelObject != null ? panelObject.TryCast<global::UI.UiPausePanel>() : null;
                var managerObject = UnityEngine.Object.FindFirstObjectByType(Il2CppType.Of<global::UI.UiManager>());
                var manager = managerObject != null ? managerObject.TryCast<global::UI.UiManager>() : null;
                if (panel == null || manager == null)
                {
                    Plugin.Log.LogWarning("Pause: the game ignored Escape and its pause panel was not found.");
                    return;
                }

                Core.PauseManager.PauseGame(true);
                if (!panel.gameObject.activeSelf)
                    panel.gameObject.SetActive(true);
                manager.AddPanelToStack(panel);
                panel.ShowPanel();
                // Opened this way the game's input still went to the player, so the pause menu
                // showed but did not respond: it is made the input receiver as the game does.
                bool routed = false;
                if (Locomotion.ReceiverClass != "UiPausePanel")
                {
                    var receiver = panel.TryCast<Gameplay.IControllable>();
                    if (receiver != null)
                    {
                        MessageSystem.MessageManager.SendMessage(new MessageSystem.SetInputReceiverMessage().SetData(receiver));
                        routed = true;
                    }
                }
                Plugin.Log.LogInfo("Pause: the game ignored Escape; its pause panel was opened directly"
                    + (routed ? " and given the game's input." : "."));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Pause: could not open the pause menu: " + ex.Message);
            }
        }

        static void Open()
        {
            if (_root == null)
                Build();
            if (_root == null)
                return;
            _open = true;
            _root.SetActive(true);

            _savedLock = Cursor.lockState;
            _savedVisible = Cursor.visible;
            if (Time.timeScale > 0f)
            {
                _savedTimeScale = Time.timeScale;
                Time.timeScale = 0f;
                _pausedTime = true;
            }

            _gameplayMap = GameplayMap();
            if (_gameplayMap != null && _gameplayMap.enabled)
            {
                _gameplayMap.Disable();
                _disabledMap = true;
            }

            EnsureEventSystem();
            SelectFirst();
            Plugin.Log.LogInfo("VR options opened.");
        }

        static void Close()
        {
            _open = false;
            if (_root != null)
                _root.SetActive(false);
            if (_pausedTime && Time.timeScale == 0f)
                Time.timeScale = _savedTimeScale;
            _pausedTime = false;
            if (_disabledMap && _gameplayMap != null)
                _gameplayMap.Enable();
            _disabledMap = false;
            Cursor.lockState = _savedLock;
            Cursor.visible = _savedVisible;
            OptionsMenuEntry.Closed();
            Plugin.Log.LogInfo("VR options closed.");
        }

        // The game's own "Player" action map (move, fire, use, pause...). Its UI map is left
        // alone so menus keep their navigation.
        static InputActionMap GameplayMap()
        {
            var actions = InputSystem.ListEnabledActions();
            for (int i = 0; i < actions.Count; i++)
            {
                InputActionMap map = actions[i].actionMap;
                if (map != null && map.name == "Player")
                    return map;
            }

            return null;
        }

        static void EnsureEventSystem()
        {
            if (EventSystem.current != null)
                return;
            var go = new GameObject("DereliktVR EventSystem");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<EventSystem>();
            go.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
        }

        // ---- Pages and rows --------------------------------------------------------------

        internal sealed class Page
        {
            public string Title;
            public string Short;
            public readonly List<Row> Rows = new List<Row>();
            public GameObject Root;
            public Row PageDial;
            public GameObject Back;
            public TMP_Text BackText;
        }

        static readonly List<Page> Pages = new List<Page>();

        // The settings, page by page, for the game-submenu version (NativeVrOptions).
        internal static List<Page> Model()
        {
            if (Pages.Count == 0)
                DefineRows();
            return Pages;
        }
        static int _page;

        static void DefineRows()
        {
            Pages.Clear();
            Section("Tracking");
            Float("Eye height", Plugin.HeightScale, 0.05f, 0.3f, 2f, "0.00");
            Float("IPD scale", Plugin.IpdScale, 0.05f, 0.5f, 2f, "0.00");
            Section("Weapons");
            Float("Weapon size", Plugin.WeaponScale, 0.05f, 0.5f, 2f, "0.00", "x");
            Toggle("Show grab zones", Plugin.ShowGrabZones);
            Section("Hands");
            Toggle("Left-handed", Plugin.SwapHands);
            Float("Holster height", Plugin.HolsterDrop, 0.05f, 0.2f, 1f, "0.00", " m");
            Section("Movement");
            Float("Turn speed", Plugin.TurnSpeed, 15f, 15f, 360f, "0", "°/s");
            Add(new Row
            {
                Label = "Snap turn",
                Value = () => Plugin.SnapTurnDegrees.Value > 0f ? Plugin.SnapTurnDegrees.Value.ToString("0") + "°" : "Off",
                Change = direction => Plugin.SnapTurnDegrees.Value = NextSnap(Plugin.SnapTurnDegrees.Value, direction)
            });
            Toggle("Swap thumbsticks", Plugin.RightStickMove);
            Section("HUD");
            Toggle("HUD in headset", Plugin.HudInHeadset);
            Float("HUD size", Plugin.HudWidth, 0.1f, 0.3f, 3f, "0.0", " m");
            Float("HUD distance", Plugin.HudDistance, 0.1f, 0.3f, 3f, "0.0", " m");
            Section("Screen and graphics", "Screen");
            Float("Menu screen size", Plugin.ScreenWidth, 0.25f, 1f, 8f, "0.00", " m");
            Float("Menu screen distance", Plugin.ScreenDistance, 0.25f, 1f, 8f, "0.00", " m");
            Add(new Row
            {
                Label = "PSX render height",
                Value = () => Plugin.RasterizationHeight.Value <= 0 ? "Game" : Plugin.RasterizationHeight.Value.ToString(),
                Change = direction => RasterResolution.Adjust(direction)
            });
            Section("Audio");
            Add(new Row
            {
                Label = "Default reverb",
                Value = () => Plugin.DefaultReverbPreset.Value.ToString(),
                Change = direction => DefaultReverb.Cycle(direction)
            });
            Section("Spectator camera", "Camera");
            Toggle("Spectator camera", Plugin.SpectatorEnabled);
            // The camera's settings show only while it is on.
            _visibleWhen = () => Plugin.SpectatorEnabled.Value;
            Float("Camera field of view", Plugin.SpectatorFov, 5f, 40f, 120f, "0", "°");
            Float("Position smoothing", Plugin.SpectatorPositionSmoothing, 0.05f, 0f, 1f, "0.00", " s");
            Float("Rotation smoothing", Plugin.SpectatorRotationSmoothing, 0.05f, 0f, 1f, "0.00", " s");
            Toggle("Level horizon", Plugin.SpectatorLockRoll);
            _visibleWhen = null;
        }

        // Rows added while this is set show only when it returns true (game submenu).
        static Func<bool> _visibleWhen;

        // Snap turn steps: off (smooth turning), 15, 30, 45 degrees. A value set by hand in the
        // config steps to the next one in that direction.
        static readonly float[] SnapSteps = { 0f, 15f, 30f, 45f };

        static float NextSnap(float current, int direction)
        {
            if (direction > 0)
            {
                for (int i = 0; i < SnapSteps.Length; i++)
                {
                    if (SnapSteps[i] > current + 0.01f)
                        return SnapSteps[i];
                }

                return SnapSteps[SnapSteps.Length - 1];
            }

            for (int i = SnapSteps.Length - 1; i >= 0; i--)
            {
                if (SnapSteps[i] < current - 0.01f)
                    return SnapSteps[i];
            }

            return SnapSteps[0];
        }

        static void Section(string title, string shortTitle = null)
        {
            Pages.Add(new Page { Title = title, Short = shortTitle });
        }

        static void Add(Row row)
        {
            if (row.Visible == null)
                row.Visible = _visibleWhen;
            Pages[Pages.Count - 1].Rows.Add(row);
        }

        static void Float(string label, ConfigEntry<float> entry, float step, float min, float max, string format, string unit = "")
        {
            Add(new Row
            {
                Label = label,
                Value = () => entry.Value.ToString(format) + unit,
                Change = direction =>
                {
                    float next = Mathf.Clamp(Mathf.Round((entry.Value + direction * step) / step) * step, min, max);
                    entry.Value = next;
                }
            });
        }

        // On/off settings are set, not flipped: "on" (or +) turns it on, "off" (or -) off.
        static void Toggle(string label, ConfigEntry<bool> entry)
        {
            Add(new Row
            {
                Label = label,
                Value = () => entry.Value ? "On" : "Off",
                Change = direction => entry.Value = direction > 0,
                Flag = entry
            });
        }

        static void ShowPage(int page)
        {
            if (Pages.Count == 0)
                return;
            _page = ((page % Pages.Count) + Pages.Count) % Pages.Count;
            for (int i = 0; i < Pages.Count; i++)
            {
                if (Pages[i].Root != null)
                    Pages[i].Root.SetActive(i == _page);
            }

            SelectFirst();
        }

        static void SelectFirst()
        {
            if (EventSystem.current == null || Pages.Count == 0)
                return;
            Page page = Pages[_page];
            GameObject first = page.Rows.Count > 0 && page.Rows[0].Selectable != null ? page.Rows[0].Selectable : page.PageDial?.Selectable;
            if (first != null)
                EventSystem.current.SetSelectedGameObject(first);
        }

        static void UpdateRows()
        {
            GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            Page page = Pages[_page];
            if (page.PageDial != null)
            {
                if (page.PageDial.ValueText != null)
                    page.PageDial.ValueText.text = Cased(page.Title);
                HighlightArrows(page.PageDial.Previous, page.PageDial.Next, selected);
            }

            for (int i = 0; i < page.Rows.Count; i++)
            {
                Row row = page.Rows[i];
                if (row.ValueText != null)
                    row.ValueText.text = row.Value();
                if (row.Flag != null && row.OnText != null)
                {
                    bool on = row.Flag.Value;
                    row.OnText.color = on ? Gold : Dim;
                    row.OffText.color = on ? Dim : Gold;
                    if (row.OnFrame != null)
                        row.OnFrame.SetActive(selected != null && selected == row.OnButton);
                    if (row.OffFrame != null)
                        row.OffFrame.SetActive(selected != null && selected == row.OffButton);
                }

                HighlightArrows(row.Previous, row.Next, selected);
                if (row.LabelText != null)
                    row.LabelText.color = row.Owns(selected) ? Bright : Gold;
            }

            if (page.BackText != null)
                page.BackText.color = selected != null && selected == page.Back ? Bright : Gold;
            UpdateTabs(selected);
        }

        static void HighlightArrows(GameObject previous, GameObject next, GameObject selected)
        {
            Tint(previous, selected);
            Tint(next, selected);
        }

        static void Tint(GameObject arrow, GameObject selected)
        {
            if (arrow == null)
                return;
            var graphics = arrow.GetComponentsInChildren<Graphic>(true);
            Color color = arrow == selected ? Bright : Gold;
            for (int i = 0; i < graphics.Length; i++)
            {
                if (graphics[i] != null && graphics[i].gameObject != arrow)
                    graphics[i].color = color;
            }
        }

        // The game's menu colours (its option rows): gold, dim for the unchosen option.
        static readonly Color Gold = new Color(1f, 0.8745098f, 0.5764706f, 1f);
        static readonly Color Dim = new Color(0.52156866f, 0.43137255f, 0.23921569f, 1f);
        static readonly Color Bright = new Color(1f, 1f, 1f, 1f);

        static bool _styled;
        static bool _upperCase;
        static RectTransform _stretch;
        static Vector2 _stretchSize;

        static void FitStretch()
        {
            if (_stretch == null || _stretchSize.x <= 0f || _stretchSize.y <= 0f)
                return;
            _stretch.localScale = new Vector3(Screen.width / _stretchSize.x, Screen.height / _stretchSize.y, 1f);
        }

        static string Cased(string text)
        {
            return _upperCase ? text.ToUpperInvariant() : text;
        }

        static void Build()
        {
            DefineRows();
            _font = FindFont();
            _root = new GameObject("DereliktVR Options");
            UnityEngine.Object.DontDestroyOnLoad(_root);
            Canvas canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            CanvasScaler scaler = _root.AddComponent<CanvasScaler>();
            _root.AddComponent<GraphicRaycaster>();

            // A screen of its own: an opaque backdrop, so the game's menu does not show through.
            RectTransform shade = Box(_root.transform, "Shade", Vector2.zero, Vector2.zero, new Color(0f, 0f, 0f, 1f));
            shade.anchorMin = Vector2.zero;
            shade.anchorMax = Vector2.one;
            shade.sizeDelta = Vector2.zero;

            _styled = false;
            try
            {
                _styled = BuildStyled(scaler);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("VR options could not use the game's menu style: " + ex.Message);
            }

            if (!_styled)
            {
                // Start again without any half-built styled pieces.
                for (int i = _root.transform.childCount - 1; i >= 1; i--)
                    UnityEngine.Object.DestroyImmediate(_root.transform.GetChild(i).gameObject);
                for (int i = 0; i < Pages.Count; i++)
                {
                    Pages[i].Root = null;
                    for (int j = 0; j < Pages[i].Rows.Count; j++)
                        Pages[i].Rows[j].Clear();
                }

                BuildPlain(scaler);
            }

            Plugin.Log.LogInfo("VR options built " + (_styled ? "in the game's menu style" : "plain") + ", " + Pages.Count + " pages.");
            ShowPage(_page);
            _root.SetActive(false);
        }

        // ---- In the game's style -----------------------------------------------------------
        // The game's own Controls options page and its rows are cloned (with the game's scripts
        // stripped, keeping only the UI graphics) and wired to the VR settings.

        static bool BuildStyled(CanvasScaler scaler)
        {
            RectTransform pageTemplate = FindUi("Menu_Options_Controls", null);
            RectTransform toggleTemplate = FindUi("Invert_Y_Axis", "UI_List");
            RectTransform dialTemplate = FindUi("Look_Sensitivity", "UI_List");
            if (pageTemplate == null || toggleTemplate == null || dialTemplate == null)
                return false;

            // The game draws its menus on a small canvas (PSX resolution) that is scaled up to
            // the screen. Ours is scaled so that the game's canvas size fills the screen
            // height, so a cloned page takes the same share of the screen as the game's.
            Canvas gameCanvas = null;
            for (Transform t = pageTemplate.parent; t != null; t = t.parent)
            {
                Canvas c = t.GetComponent<Canvas>();
                if (c != null)
                    gameCanvas = c;
            }

            Vector2 size = gameCanvas != null ? gameCanvas.transform.TryCast<RectTransform>().rect.size : Vector2.zero;
            CanvasScaler gameScaler = gameCanvas != null ? gameCanvas.GetComponent<CanvasScaler>() : null;
            if ((size.x < 10f || size.y < 10f) && gameScaler != null && gameScaler.uiScaleMode == CanvasScaler.ScaleMode.ScaleWithScreenSize)
                size = gameScaler.referenceResolution;
            if (size.x < 10f || size.y < 10f)
                size = new Vector2(426f, 240f);
            // The game stretches that canvas over the whole frame, width and height separately
            // (in VR the frame is nearly square); the pages sit in a container of the same
            // size stretched the same way, so they look exactly like the game's.
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            scaler.scaleFactor = 1f;
            if (gameScaler != null)
                scaler.referencePixelsPerUnit = gameScaler.referencePixelsPerUnit;
            var stretch = new GameObject("Stretch");
            stretch.transform.SetParent(_root.transform, false);
            _stretch = stretch.AddComponent<RectTransform>();
            _stretch.sizeDelta = size;
            _stretchSize = size;
            FitStretch();
            Plugin.Log.LogInfo("VR options use the game's menu canvas size " + size.x.ToString("0") + "x" + size.y.ToString("0") + ", stretched to the frame.");

            TMP_Text templateLabel = toggleTemplate.GetComponent<TMP_Text>();
            RectTransform headlineRect = null;
            RectTransform tooltipsRect = null;
            _upperCase = templateLabel != null && templateLabel.text == templateLabel.text.ToUpperInvariant();

            for (int p = 0; p < Pages.Count; p++)
            {
                Page page = Pages[p];
                GameObject root = Clone(pageTemplate.gameObject, _stretch, "Page " + page.Title);
                page.Root = root;
                // The game's page is sized at runtime to its own canvas; here it fills the
                // 426x240 container exactly, so its centred content is in the middle.
                RectTransform pageRect = root.GetComponent<RectTransform>();
                pageRect.anchorMin = Vector2.zero;
                pageRect.anchorMax = Vector2.one;
                pageRect.pivot = new Vector2(0.5f, 0.5f);
                pageRect.offsetMin = Vector2.zero;
                pageRect.offsetMax = Vector2.zero;
                pageRect.localScale = Vector3.one;
                pageRect.localRotation = Quaternion.identity;
                Canvas nested = root.GetComponent<Canvas>();
                if (nested != null)
                    nested.overrideSorting = false;

                Transform list = Find(root.transform, "UI_List");
                if (list == null)
                    return false;
                RectTransform listRect = list.TryCast<RectTransform>();
                if (listRect != null)
                    listRect.anchoredPosition -= new Vector2(0f, ListDrop);
                for (int i = list.childCount - 1; i >= 0; i--)
                    UnityEngine.Object.DestroyImmediate(list.GetChild(i).gameObject);
                if (list.GetComponent<LayoutGroup>() == null)
                {
                    VerticalLayoutGroup layout = list.gameObject.AddComponent<VerticalLayoutGroup>();
                    layout.childControlHeight = false;
                    layout.childControlWidth = false;
                    layout.childForceExpandHeight = false;
                    layout.childForceExpandWidth = false;
                    layout.spacing = 2f;
                }

                // The headline: the menu's title over the game's glow; the tabs go under it.
                Transform headline = Find(Find(root.transform, "Headline"), "Headline");
                if (headline != null)
                {
                    if (p == 0)
                        headlineRect = headline.TryCast<RectTransform>();
                    TMP_Text title = headline.GetComponent<TMP_Text>();
                    if (title != null)
                        title.text = Cased("VR Options");
                }

                for (int r = 0; r < page.Rows.Count; r++)
                {
                    Row row = page.Rows[r];
                    GameObject item = Clone((row.Flag != null ? toggleTemplate : dialTemplate).gameObject, list, row.Label);
                    row.LabelText = SetLabel(item, row.Label);
                    Row captured = row;
                    if (row.Flag != null)
                        WireToggle(item, row);
                    else
                        WireDial(item, row, () => captured.Change(-1), () => captured.Change(+1));
                }

                // The game's bottom bar (its buttons size themselves through the game's own
                // scripts, so the copies had no area to click) gives way to our Back.
                Transform tooltips = Find(root.transform, "Tooltips");
                if (tooltips != null)
                {
                    if (p == 0)
                        tooltipsRect = tooltips.TryCast<RectTransform>();
                    tooltips.gameObject.SetActive(false);
                }
            }

            BuildTabsAndBack(templateLabel, headlineRect, tooltipsRect);
            AlignToggles();

            return true;
        }

        // Once, on the first open: where the menu's pieces ended up on screen, to diagnose a
        // menu that does not show.
        static bool _dumped;

        static void DumpLayout()
        {
            if (_dumped || _root == null)
                return;
            try
            {
                Canvas.ForceUpdateCanvases();
                Canvas canvas = _root.GetComponent<Canvas>();
                Plugin.Log.LogInfo("VR options layout: screen " + Screen.width + "x" + Screen.height + ", canvas scale " + canvas.scaleFactor.ToString("0.000")
                    + ", canvas rect " + _root.transform.TryCast<RectTransform>().rect.size);
                var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
                var rects = _root.GetComponentsInChildren<RectTransform>(false);
                _dumped = true;
                for (int i = 0; i < rects.Length && i < 30; i++)
                {
                    RectTransform r = rects[i];
                    r.GetWorldCorners(corners);
                    Graphic g = r.GetComponent<Graphic>();
                    CanvasGroup group = r.GetComponent<CanvasGroup>();
                    Plugin.Log.LogInfo("  " + Path(r) + " screen (" + corners[0].x.ToString("0") + "," + corners[0].y.ToString("0") + ")-(" + corners[2].x.ToString("0") + "," + corners[2].y.ToString("0")
                        + ") scale " + r.localScale.x.ToString("0.00")
                        + (g != null ? " " + Il2.ClassName(g) + " colour " + g.color + (g.enabled ? "" : " disabled") : "")
                        + (group != null ? " group alpha " + group.alpha : ""));
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("VR options layout dump failed: " + ex.Message);
            }
        }

        static string Path(Transform t)
        {
            string path = t.name;
            for (Transform p = t.parent; p != null && p != _root.transform; p = p.parent)
                path = p.name + "/" + path;
            return path;
        }

        static GameObject Clone(GameObject template, Transform parent, string name)
        {
            GameObject clone = UnityEngine.Object.Instantiate(template, parent, false);
            clone.name = name;
            StripScripts(clone);
            clone.SetActive(true);
            return clone;
        }

        // Only the UI graphics stay (Image, text, layout); the game's menu, localization and
        // navigation scripts would fight the VR menu.
        static void StripScripts(GameObject go)
        {
            var behaviours = go.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = behaviours.Length - 1; i >= 0; i--)
            {
                MonoBehaviour behaviour = behaviours[i];
                if (behaviour == null)
                    continue;
                string ns = behaviour.GetIl2CppType().Namespace ?? "";
                if (ns == "UnityEngine.UI" || ns == "TMPro")
                    continue;
                try
                {
                    UnityEngine.Object.DestroyImmediate(behaviour);
                }
                catch
                {
                }
            }

            var inactive = go.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < inactive.Length; i++)
            {
                // Pieces the game shows only while its own script drives them stay as they are.
                if (inactive[i].name == "SelectFrame")
                    inactive[i].gameObject.SetActive(false);
            }
        }

        static TMP_Text SetLabel(GameObject row, string text)
        {
            TMP_Text label = row.GetComponent<TMP_Text>();
            if (label != null)
            {
                label.text = Cased(text);
                label.color = Gold;
            }

            return label;
        }

        static void WireToggle(GameObject item, Row row)
        {
            Transform on = Find(item.transform, "OnSelected");
            Transform off = Find(item.transform, "OffSelected");
            if (on == null || off == null)
                return;
            RectTransform group = on.parent != null ? on.parent.TryCast<RectTransform>() : null;
            if (group != null)
                _toggleGroups.Add(group);
            row.OnButton = MakeButton(on.gameObject, () => row.Flag.Value = true);
            row.OffButton = MakeButton(off.gameObject, () => row.Flag.Value = false);
            row.OnText = Find(on, "OnText")?.GetComponent<TMP_Text>();
            row.OffText = Find(off, "OffText")?.GetComponent<TMP_Text>();
            row.OnFrame = Find(on, "SelectFrame")?.gameObject;
            row.OffFrame = Find(off, "SelectFrame")?.gameObject;
            if (row.OnText != null)
                row.OnText.text = Cased("on");
            if (row.OffText != null)
                row.OffText.text = Cased("off");
            row.Selectable = row.OnButton;
        }

        static void WireDial(GameObject item, Row row, Action previous, Action next)
        {
            Transform left = Find(item.transform, "Arrow Left");
            Transform right = Find(item.transform, "Arrow Right");
            Transform number = Find(item.transform, "NUMBER");
            if (left != null)
                row.Previous = MakeButton(left.gameObject, previous);
            if (right != null)
                row.Next = MakeButton(right.gameObject, next);
            if (number != null)
            {
                row.ValueText = number.GetComponent<TMP_Text>();
                if (row.ValueText != null)
                {
                    row.ValueText.enableWordWrapping = false;
                    row.ValueText.color = Gold;
                    if (left != null && right != null)
                        FitNumber(left.TryCast<RectTransform>(), right.TryCast<RectTransform>(), number.TryCast<RectTransform>(), row.ValueText);
                }
            }

            row.Selectable = row.Previous ?? row.Next;
        }

        // The game's dial leaves room for one digit between its arrows; values like "0.90 m"
        // need more. The left arrow moves out and the value is centred between the arrows,
        // shrinking if it still does not fit.

        // The dial's own layout group places the left arrow, the number and the right arrow
        // in a row, sizing the number to its text; long values ran over the right arrow. The
        // number gets a fixed width through the layout (so every dial is the same width and
        // the arrows sit either side of it), with its text centred. Its vertical placement is
        // the game's.
        static void FitNumber(RectTransform left, RectTransform right, RectTransform number, TMP_Text text)
        {
            RectTransform dial = number.parent != null ? number.parent.TryCast<RectTransform>() : null;
            if (dial == null)
                return;
            LayoutElement element = number.GetComponent<LayoutElement>() ?? number.gameObject.AddComponent<LayoutElement>();
            element.minWidth = ValueWidth;
            element.preferredWidth = ValueWidth;
            element.flexibleWidth = 0f;
            number.sizeDelta = new Vector2(ValueWidth, number.sizeDelta.y);
            text.horizontalAlignment = HorizontalAlignmentOptions.Center;
            // Long values (preset names) shrink to fit between the arrows instead of running
            // over them.
            float size = text.fontSize;
            text.fontSizeMax = size;
            text.fontSizeMin = size * 0.45f;
            text.enableAutoSizing = true;
            text.overflowMode = TextOverflowModes.Truncate;

            bool laidOut = dial.GetComponent<HorizontalOrVerticalLayoutGroup>() != null;
            if (!laidOut && left != null && right != null)
            {
                // No layout group: the number goes right of the left arrow and the right arrow
                // after it, by hand.
                Rect l = AreaInParent(left, dial);
                Rect area = dial.rect;
                number.pivot = new Vector2(0.5f, number.pivot.y);
                float centre = l.xMax + 2f + ValueWidth * 0.5f;
                number.anchoredPosition = new Vector2(centre - (area.xMin + area.width * number.anchorMin.x), number.anchoredPosition.y);
                Rect r = AreaInParent(right, dial);
                right.anchoredPosition += new Vector2(centre + ValueWidth * 0.5f + 2f - r.xMin, 0f);
            }

            if (!_loggedDialLayout)
            {
                _loggedDialLayout = true;
                Plugin.Log.LogInfo("VR options dials are placed " + (laidOut ? "by the game's layout group." : "by hand."));
            }

            if (_columnDial == null)
            {
                _columnDial = dial;
                _columnLeft = left;
                _columnRight = right;
            }
        }

        const float ValueWidth = 46f;       // every dial value's width, in the game's menu units

        static bool _loggedDialLayout;
        static RectTransform _columnDial;
        static RectTransform _columnLeft;
        static RectTransform _columnRight;
        static readonly List<RectTransform> _toggleGroups = new List<RectTransform>();

        // On / off choices spread across the same column as a dial (arrow to arrow), measured
        // once the layout has placed it, so every row's value lines up. Only the horizontal
        // changes; the game's vertical placement stays.
        static void AlignToggles()
        {
            if (_columnDial == null || _columnLeft == null || _columnRight == null)
                return;
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_columnDial);
            RectTransform dialRow = _columnDial.parent != null ? _columnDial.parent.TryCast<RectTransform>() : null;
            if (dialRow == null)
                return;
            Rect l = AreaInParent(_columnLeft, dialRow);
            Rect r = AreaInParent(_columnRight, dialRow);
            float from = Mathf.Min(l.xMin, r.xMin);
            float to = Mathf.Max(l.xMax, r.xMax);
            float centre = (from + to) * 0.5f - dialRow.rect.center.x;
            for (int i = 0; i < _toggleGroups.Count; i++)
            {
                RectTransform group = _toggleGroups[i];
                RectTransform row = group != null && group.parent != null ? group.parent.TryCast<RectTransform>() : null;
                if (row == null)
                    continue;
                group.anchorMin = new Vector2(0.5f, group.anchorMin.y);
                group.anchorMax = new Vector2(0.5f, group.anchorMax.y);
                group.pivot = new Vector2(0.5f, group.pivot.y);
                group.sizeDelta = new Vector2(to - from, group.sizeDelta.y);
                group.anchoredPosition = new Vector2(centre, group.anchoredPosition.y);
            }
        }

        static Rect AreaInParent(RectTransform child, RectTransform parent)
        {
            var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
            child.GetWorldCorners(corners);
            Vector3 a = parent.InverseTransformPoint(corners[0]);
            Vector3 b = parent.InverseTransformPoint(corners[2]);
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        // An edge of a child's rectangle in its parent's space (arrows may be flipped with a
        // negative scale, so both corners are looked at). maxEdge: the right edge, else the
        // left one; centreY: the vertical centre instead.
        static float EdgeInParent(RectTransform child, RectTransform parent, bool maxEdge, bool centreY = false)
        {
            var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
            child.GetWorldCorners(corners);
            Vector3 a = parent.InverseTransformPoint(corners[0]);
            Vector3 b = parent.InverseTransformPoint(corners[2]);
            if (centreY)
                return (a.y + b.y) * 0.5f;
            return maxEdge ? Mathf.Max(a.x, b.x) : Mathf.Min(a.x, b.x);
        }

        // A clickable, selectable piece of a cloned row. Pointing at it selects it, so the
        // highlight follows the laser as well as the sticks.
        static GameObject MakeButton(GameObject go, Action onClick)
        {
            Graphic graphic = go.GetComponent<Graphic>();
            if (graphic == null)
            {
                Image hit = go.AddComponent<Image>();
                hit.color = new Color(0f, 0f, 0f, 0f);
                graphic = hit;
            }

            graphic.raycastTarget = true;
            Button button = go.GetComponent<Button>() ?? go.AddComponent<Button>();
            button.transition = Selectable.Transition.None;
            button.targetGraphic = graphic;
            button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(onClick));

            EventTrigger trigger = go.AddComponent<EventTrigger>();
            var entry = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            GameObject target = go;
            entry.callback.AddListener(DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction<BaseEventData>>(
                new Action<BaseEventData>(_ =>
                {
                    if (EventSystem.current != null)
                        EventSystem.current.SetSelectedGameObject(target);
                })));
            trigger.triggers.Add(entry);
            return go;
        }

        static RectTransform FindUi(string name, string parentName)
        {
            var all = Resources.FindObjectsOfTypeAll<RectTransform>();
            for (int i = 0; i < all.Length; i++)
            {
                RectTransform t = all[i];
                if (t == null || t.name != name)
                    continue;
                if (parentName != null && (t.parent == null || t.parent.name != parentName))
                    continue;
                // A scene object, not one of ours or a prefab asset.
                if (!t.gameObject.scene.IsValid() || t.name.StartsWith("DereliktVR", StringComparison.Ordinal))
                    continue;
                return t;
            }

            return null;
        }

        static Transform Find(Transform parent, string name)
        {
            if (parent == null)
                return null;
            var all = parent.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != parent && all[i].name == name)
                    return all[i];
            }

            return null;
        }

        // ---- Tabs and Back (styled) -------------------------------------------------------

        sealed class Tab
        {
            public int Page;
            public TMP_Text Text;
            public GameObject Button;
        }

        static readonly List<Tab> _tabs = new List<Tab>();
        static GameObject _back;
        static TMP_Text _backLabel;

        // Every page's name across the top, where the game's headline sits; the shown page's
        // is bright, the others dim. Back sits where the game's bottom bar was.
        const float TabsBelowTitle = 16f;   // first tab row under the title (game canvas units)
        const float TabRowHeight = 11f;
        const float ListDrop = 8f;          // the settings list moves down to make room for the tabs

        static void BuildTabsAndBack(TMP_Text style, RectTransform headline, RectTransform bottom)
        {
            _tabs.Clear();
            float tabsY = headline != null ? CentreIn(headline, _stretch).y : _stretchSize.y * 0.5f - 20f;
            float backY = bottom != null ? CentreIn(bottom, _stretch).y : -_stretchSize.y * 0.5f + 22f;

            int perRow = (Pages.Count + 1) / 2;
            for (int r = 0; r < 2; r++)
            {
                var bar = new GameObject("Tabs " + (r + 1));
                bar.transform.SetParent(_stretch, false);
                RectTransform barRect = bar.AddComponent<RectTransform>();
                barRect.sizeDelta = new Vector2(_stretchSize.x - 20f, 11f);
                barRect.anchoredPosition = new Vector2(0f, tabsY - TabsBelowTitle - r * TabRowHeight);
                HorizontalLayoutGroup layout = bar.AddComponent<HorizontalLayoutGroup>();
                layout.childAlignment = TextAnchor.MiddleCenter;
                layout.spacing = 14f;
                layout.childControlWidth = true;
                layout.childControlHeight = true;
                layout.childForceExpandWidth = false;
                layout.childForceExpandHeight = false;

                for (int i = r * perRow; i < Pages.Count && i < (r + 1) * perRow; i++)
                {
                    int page = i;
                    TMP_Text text = StyledText(bar.transform, "Tab " + Pages[i].Title, Pages[i].Short ?? Pages[i].Title, style);
                    GameObject button = MakeButton(text.gameObject, () => ShowPage(page));
                    _tabs.Add(new Tab { Page = page, Text = text, Button = button });
                }
            }

            TMP_Text back = StyledText(_stretch, "Back", "Back", style);
            back.rectTransform.sizeDelta = new Vector2(60f, 16f);
            back.rectTransform.anchoredPosition = new Vector2(0f, backY);
            back.alignment = TextAlignmentOptions.Center;
            _back = MakeButton(back.gameObject, Close);
            _backLabel = back;
            for (int i = 0; i < Pages.Count; i++)
            {
                Pages[i].Back = _back;
                Pages[i].BackText = _backLabel;
            }
        }

        static TMP_Text StyledText(Transform parent, string name, string text, TMP_Text style)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            TextMeshProUGUI label = go.AddComponent<TextMeshProUGUI>();
            if (style != null)
            {
                label.font = style.font;
                label.fontSharedMaterial = style.fontSharedMaterial;
                label.fontSize = style.fontSize;
            }
            else if (_font != null)
            {
                label.font = _font;
            }

            label.text = Cased(text);
            label.color = Gold;
            label.alignment = TextAlignmentOptions.Center;
            label.enableWordWrapping = false;
            label.raycastTarget = true;
            return label;
        }

        static Vector2 CentreIn(RectTransform child, RectTransform space)
        {
            var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
            child.GetWorldCorners(corners);
            Vector3 a = space.InverseTransformPoint(corners[0]);
            Vector3 b = space.InverseTransformPoint(corners[2]);
            return new Vector2((a.x + b.x) * 0.5f, (a.y + b.y) * 0.5f);
        }

        static void UpdateTabs(GameObject selected)
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                Tab tab = _tabs[i];
                if (tab.Text == null)
                    continue;
                tab.Text.color = tab.Page == _page ? Bright : tab.Button == selected ? Gold : Dim;
            }
        }

        // ---- Plain fallback ------------------------------------------------------------------

        const float RowHeight = 46f;
        const float PanelWidth = 1000f;

        static void BuildPlain(CanvasScaler scaler)
        {
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 1f;

            int most = 0;
            for (int i = 0; i < Pages.Count; i++)
                most = Mathf.Max(most, Pages[i].Rows.Count);
            float height = 120f + (most + 1) * RowHeight + 70f;
            RectTransform panel = Box(_root.transform, "Panel", new Vector2(PanelWidth, height), Vector2.zero, new Color(0.04f, 0.04f, 0.05f, 0.92f));
            Label(panel, "Title", "VR OPTIONS", new Vector2(0f, height * 0.5f - 40f), new Vector2(PanelWidth - 60f, 50f), 34f, TextAlignmentOptions.Center);
            Label(panel, "Hint", "Point and pull the trigger, or use the sticks and A.  B or the menu button closes.",
                new Vector2(0f, height * 0.5f - 80f), new Vector2(PanelWidth - 60f, 30f), 18f, TextAlignmentOptions.Center);

            float top = height * 0.5f - 120f - RowHeight * 0.5f;
            var dial = new Row();
            dial.Previous = Button(panel, "<", new Vector2(-200f, top), () => ShowPage(_page - 1));
            dial.ValueText = Label(panel, "Value", "", new Vector2(0f, top), new Vector2(330f, RowHeight), 26f, TextAlignmentOptions.Center);
            dial.Next = Button(panel, ">", new Vector2(200f, top), () => ShowPage(_page + 1));
            dial.Selectable = dial.Previous;

            for (int p = 0; p < Pages.Count; p++)
            {
                Page page = Pages[p];
                var holder = new GameObject("Page " + page.Title);
                holder.transform.SetParent(panel, false);
                holder.AddComponent<RectTransform>().sizeDelta = Vector2.zero;
                page.Root = holder;
                page.PageDial = dial;
                for (int i = 0; i < page.Rows.Count; i++)
                {
                    Row row = page.Rows[i];
                    float y = top - (i + 1) * RowHeight;
                    row.LabelText = Label(holder.transform, "Label", row.Label, new Vector2(-PanelWidth * 0.5f + 60f + 230f, y), new Vector2(460f, RowHeight), 22f, TextAlignmentOptions.Left);
                    Row captured = row;
                    row.Previous = Button(holder.transform, "-", new Vector2(150f, y), () => captured.Change(-1));
                    row.ValueText = Label(holder.transform, "Value", row.Value(), new Vector2(270f, y), new Vector2(160f, RowHeight), 22f, TextAlignmentOptions.Center);
                    row.Next = Button(holder.transform, "+", new Vector2(390f, y), () => captured.Change(+1));
                    row.Selectable = row.Previous;
                }
            }

            GameObject close = Button(panel, "Close", new Vector2(0f, -height * 0.5f + 40f), Close, 160f);
            for (int p = 0; p < Pages.Count; p++)
                Pages[p].Back = close;
        }

        static RectTransform Box(Transform parent, string name, Vector2 size, Vector2 position, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            Image image = go.AddComponent<Image>();
            image.color = color;
            RectTransform rect = image.rectTransform;
            rect.sizeDelta = size;
            rect.anchoredPosition = position;
            return rect;
        }

        static TMP_Text Label(Transform parent, string name, string text, Vector2 position, Vector2 size, float fontSize, TextAlignmentOptions alignment)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            TextMeshProUGUI label = go.AddComponent<TextMeshProUGUI>();
            if (_font != null)
                label.font = _font;
            label.text = text;
            label.fontSize = fontSize;
            label.alignment = alignment;
            label.color = Gold;
            label.raycastTarget = false;
            label.rectTransform.sizeDelta = size;
            label.rectTransform.anchoredPosition = position;
            return label;
        }

        static GameObject Button(Transform parent, string text, Vector2 position, Action onClick, float width = 70f)
        {
            RectTransform rect = Box(parent, "Button " + text, new Vector2(width, RowHeight - 6f), position, new Color(0.22f, 0.22f, 0.25f, 1f));
            Button button = rect.gameObject.AddComponent<Button>();
            ColorBlock colors = button.colors;
            colors.highlightedColor = new Color(1f, 0.8f, 0.2f, 1f);
            colors.selectedColor = new Color(1f, 0.8f, 0.2f, 1f);
            colors.pressedColor = new Color(1f, 0.6f, 0f, 1f);
            button.colors = colors;
            button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(onClick));
            Label(rect, "Text", text, Vector2.zero, rect.sizeDelta, 24f, TextAlignmentOptions.Center);
            return rect.gameObject;
        }

        // The game's own UI font, so the menu matches; TMP's default otherwise.
        static TMP_FontAsset FindFont()
        {
            var texts = UnityEngine.Object.FindObjectsByType(Il2CppType.Of<TMP_Text>(), FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text text = texts[i] != null ? texts[i].TryCast<TMP_Text>() : null;
                if (text != null && text.font != null)
                    return text.font;
            }

            return TMP_Settings.defaultFontAsset;
        }

        static void Fail(string message)
        {
            if (_loggedFailure)
                return;
            _loggedFailure = true;
            Plugin.Log.LogWarning(message);
        }
    }
}
