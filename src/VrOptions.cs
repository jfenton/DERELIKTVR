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
    // The VR options menu: F7 or the left controller's menu button. A uGUI overlay with
    // - / + (or On/Off) per setting, shown on the floating screen so the laser, sticks and A
    // work on it, and on the monitor for the mouse. While it is open the game is paused,
    // its gameplay input is switched off, and the mod's own gun and movement input stop.
    // Every change saves the config file, exactly as the hotkeys do.
    static class VrOptions
    {
        sealed class Row
        {
            public string Label;
            public Func<string> Value;
            public Action<int> Change;
            public TMP_Text ValueText;
        }

        static readonly List<Row> Rows = new List<Row>();
        static GameObject _root;
        static GameObject _firstButton;
        static TMP_FontAsset _font;
        static bool _open;
        static bool _menuHeld;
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
                bool pressed = menuButton && !_menuHeld;
                _menuHeld = menuButton;

                Keyboard keyboard = Keyboard.current;
                bool escape = _open && keyboard != null && keyboard.escapeKey.wasPressedThisFrame;
                if (Input.GetKeyDown(KeyCode.F7) || pressed || escape)
                {
                    if (_open)
                        Close();
                    else
                        Open();
                }

                if (!_open)
                    return;

                // The game re-locks the cursor for gameplay every frame.
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                for (int i = 0; i < Rows.Count; i++)
                {
                    if (Rows[i].ValueText != null)
                        Rows[i].ValueText.text = Rows[i].Value();
                }
            }
            catch (Exception ex)
            {
                Fail("VR options menu failed: " + ex.Message);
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
            if (EventSystem.current != null && _firstButton != null)
                EventSystem.current.SetSelectedGameObject(_firstButton);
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

        // ---- Layout --------------------------------------------------------------------

        const float RowHeight = 34f;
        const float PanelWidth = 1000f;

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
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 1f;
            _root.AddComponent<GraphicRaycaster>();

            float height = 120f + Rows.Count * RowHeight + 70f;
            RectTransform panel = Box(_root.transform, "Panel", new Vector2(PanelWidth, height), Vector2.zero, new Color(0.04f, 0.04f, 0.05f, 0.92f));
            Label(panel, "Title", "DERELIKT VR OPTIONS", new Vector2(0f, height * 0.5f - 40f), new Vector2(PanelWidth - 60f, 50f), 34f, TextAlignmentOptions.Center);
            Label(panel, "Hint", "Point and pull the trigger, or use the sticks and A.  B, F7 or the menu button closes.",
                new Vector2(0f, height * 0.5f - 80f), new Vector2(PanelWidth - 60f, 30f), 18f, TextAlignmentOptions.Center);

            float top = height * 0.5f - 120f - RowHeight * 0.5f;
            for (int i = 0; i < Rows.Count; i++)
            {
                Row row = Rows[i];
                float y = top - i * RowHeight;
                if (row.Change == null)
                {
                    Label(panel, "Section", row.Label, new Vector2(-PanelWidth * 0.5f + 40f + 400f, y), new Vector2(800f, RowHeight), 22f, TextAlignmentOptions.Left)
                        .color = new Color(1f, 0.8f, 0.2f, 1f);
                    continue;
                }

                Label(panel, "Label", row.Label, new Vector2(-PanelWidth * 0.5f + 60f + 230f, y), new Vector2(460f, RowHeight), 22f, TextAlignmentOptions.Left);
                Row captured = row;
                GameObject minus = Button(panel, "-", new Vector2(150f, y), () => captured.Change(-1));
                row.ValueText = Label(panel, "Value", row.Value(), new Vector2(270f, y), new Vector2(160f, RowHeight), 22f, TextAlignmentOptions.Center);
                Button(panel, "+", new Vector2(390f, y), () => captured.Change(+1));
                if (_firstButton == null)
                    _firstButton = minus;
            }

            Button(panel, "Close", new Vector2(0f, -height * 0.5f + 40f), Close, 160f);
            _root.SetActive(false);
        }

        static void DefineRows()
        {
            Rows.Clear();
            Section("Tracking");
            Float("Eye height", Plugin.HeightScale, 0.05f, 0.3f, 2f, "0.00");
            Float("IPD scale", Plugin.IpdScale, 0.05f, 0.5f, 2f, "0.00");
            Toggle("Room-scale walking", Plugin.RoomScale);
            Section("Weapons");
            Float("Gun pitch", Plugin.GunPitch, 5f, 0f, 180f, "0", "°");
            Float("Gun forward / back", Plugin.GunOffsetZ, 0.01f, -0.5f, 0.5f, "0.00", " m");
            Float("Gun smoothing", Plugin.WeaponSmoothing, 0.01f, 0f, 0.2f, "0.00", " s");
            Float("Fire haptics", Plugin.FireHaptics, 0.1f, 0f, 1f, "0.0");
            Float("Holster height", Plugin.HolsterDrop, 0.05f, 0.2f, 1f, "0.00", " m");
            Toggle("Show holstered gun on hip", Plugin.HolsterOnHip);
            Toggle("Left-handed", Plugin.SwapHands);
            Toggle("Flashlight in hand", Plugin.FlashlightInHand);
            Section("Movement");
            Float("Turn speed", Plugin.TurnSpeed, 15f, 15f, 360f, "0", "°/s");
            Float("Snap turn (0 = smooth)", Plugin.SnapTurnDegrees, 15f, 0f, 90f, "0", "°");
            Toggle("Move with right stick", Plugin.RightStickMove);
            Section("HUD");
            Toggle("HUD in headset", Plugin.HudInHeadset);
            Float("HUD size", Plugin.HudWidth, 0.1f, 0.3f, 3f, "0.0", " m");
            Float("HUD distance", Plugin.HudDistance, 0.1f, 0.3f, 3f, "0.0", " m");
            Toggle("Reticle", Plugin.Reticle);
            Float("Reticle size", Plugin.ReticleScale, 0.1f, 0.2f, 4f, "0.0");
            Section("Screen and graphics");
            Float("Menu screen size", Plugin.ScreenWidth, 0.25f, 1f, 8f, "0.00", " m");
            Float("Menu screen distance", Plugin.ScreenDistance, 0.25f, 1f, 8f, "0.00", " m");
            Rows.Add(new Row
            {
                Label = "PSX render height",
                Value = () => Plugin.RasterizationHeight.Value <= 0 ? "Game" : Plugin.RasterizationHeight.Value.ToString(),
                Change = direction => RasterResolution.Adjust(direction)
            });
        }

        static void Section(string title)
        {
            Rows.Add(new Row { Label = title, Value = () => "" });
        }

        static void Float(string label, ConfigEntry<float> entry, float step, float min, float max, string format, string unit = "")
        {
            Rows.Add(new Row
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

        static void Toggle(string label, ConfigEntry<bool> entry)
        {
            Rows.Add(new Row
            {
                Label = label,
                Value = () => entry.Value ? "On" : "Off",
                Change = _ => entry.Value = !entry.Value
            });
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
            label.color = Color.white;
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
            Label(rect, "Text", text, Vector2.zero, rect.sizeDelta, 24f, TextAlignmentOptions.Center).color = new Color(0.95f, 0.95f, 0.95f, 1f);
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
