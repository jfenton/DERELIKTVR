using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace DereliktVR
{
    // Turns the controller laser hits on the virtual screen into mouse input. The game's
    // menus use the Input System UI module, so a queued Mouse state hovers and clicks them
    // like the real mouse, and InputFeature switches to its keyboard/mouse mode as it would
    // for a real mouse. The screen capture does not include the OS cursor, so a cursor dot is
    // drawn with IMGUI before the capture.
    enum MenuTriggerAction
    {
        Enter,
        Click
    }

    static class MenuPointer
    {
        static readonly bool[] _wasHeld = new bool[2];
        static int _activeHand = -1;
        static bool _pressed;
        static bool _hasCursor;
        static bool _sentAny;
        static Vector2 _position;
        static Vector2 _lastSent;
        static bool _focusSet;
        static Texture2D _dot;

        public static void Tick()
        {
            OpenXr.ControllerHand left;
            OpenXr.ControllerHand right;
            if (!Plugin.LaserPointer.Value || !StereoRig.ScreenMode || !OpenXr.OpenXrRuntime.IsRunning
                || !OpenXr.OpenXrControllers.TryRead(out left, out right))
            {
                Release();
                SetEnter(false);
                _hasCursor = false;
                _wasHeld[0] = false;
                _wasHeld[1] = false;
                return;
            }

            bool leftHeld = left.TriggerHeld;
            bool rightHeld = right.TriggerHeld;

            // Pulling a trigger makes that hand the pointer; until then it is the dominant hand.
            if (leftHeld && !_wasHeld[0])
                _activeHand = 0;
            if (rightHeld && !_wasHeld[1])
                _activeHand = 1;
            if (_activeHand < 0)
                _activeHand = Plugin.SwapHands.Value ? 0 : 1;
            _wasHeld[0] = leftHeld;
            _wasHeld[1] = rightHeld;

            // Enter mode: either trigger presses Enter and E (loading screens wait for E, the
            // use key; menus take Enter). It needs no pointing, and pointing
            // only moves the cursor. Click mode: the pointing hand's trigger is the left button.
            bool clicks = Plugin.MenuTrigger.Value == MenuTriggerAction.Click;
            bool held = _activeHand == 0 ? leftHeld : rightHeld;
            SetEnter(!clicks && (leftHeld || rightHeld));

            OpenXr.OpenXrRuntime.PointerHit hit;
            if (!OpenXr.OpenXrRuntime.TryGetPointerHit(_activeHand, out hit))
            {
                // Off the screen: let go of the button once the trigger is released.
                if (!held)
                    Release();
                _hasCursor = false;
                return;
            }

            _position = new Vector2(hit.U * Screen.width, (1f - hit.V) * Screen.height);
            _hasCursor = true;
            Send(_position, clicks && held);
        }

        static bool _enterDown;

        static void SetEnter(bool down)
        {
            if (down == _enterDown)
                return;
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
                return;
            AllowBackgroundInput();
            InputSystem.QueueStateEvent(keyboard, down ? new KeyboardState(Key.Enter, Key.E) : new KeyboardState());
            _enterDown = down;
        }

        static void Send(Vector2 position, bool pressed)
        {
            Mouse mouse = Mouse.current;
            if (mouse == null)
                return;
            AllowBackgroundInput();
            if (_sentAny && position == _lastSent && pressed == _pressed)
                return;

            var state = new MouseState
            {
                position = position,
                delta = _sentAny ? position - _lastSent : Vector2.zero
            };
            if (pressed)
                state = state.WithButton(MouseButton.Left, true);
            InputSystem.QueueStateEvent(mouse, state);
            _lastSent = position;
            _pressed = pressed;
            _sentAny = true;
        }

        static void Release()
        {
            if (!_pressed)
                return;
            _pressed = false;
            Mouse mouse = Mouse.current;
            if (mouse != null)
                InputSystem.QueueStateEvent(mouse, new MouseState { position = _lastSent });
        }

        // With the headset on, the game window often is not the focused window, and by default
        // the Input System drops mouse events for an unfocused app.
        static void AllowBackgroundInput()
        {
            if (_focusSet)
                return;
            _focusSet = true;
            try
            {
                if (InputSystem.settings.backgroundBehavior != InputSettings.BackgroundBehavior.IgnoreFocus)
                {
                    InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                    Plugin.Log.LogInfo("Input System set to keep input while the game window is unfocused, for the laser pointer.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not change Input System focus behaviour: " + ex.Message);
            }
        }

        // Called from the plugin's OnGUI, which draws before the end-of-frame screen capture.
        public static void DrawCursor()
        {
            if (!_hasCursor || Event.current.type != EventType.Repaint)
                return;
            if (_dot == null)
                _dot = MakeDot(32);

            float size = Mathf.Max(12f, Screen.height / 40f);
            var rect = new Rect(_position.x - size * 0.5f, Screen.height - _position.y - size * 0.5f, size, size);
            GUI.DrawTexture(rect, _dot);
        }

        // An amber dot with a darker amber outline, matching the beams.
        static Texture2D MakeDot(int size)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "DereliktVR Cursor",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var fill = new Color(1f, 0.75f, 0f, 1f);
            var outline = new Color(0.6f, 0.35f, 0f, 1f);
            float radius = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(radius, radius));
                    Color color = distance <= radius - 3f ? fill : distance <= radius - 0.5f ? outline : Color.clear;
                    texture.SetPixel(x, y, color);
                }
            }

            texture.Apply();
            return texture;
        }
    }
}
