using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace DereliktVR
{
    // Turns the controller laser hits on the virtual screen into mouse input. The game's
    // menus use the Input System UI module, so a queued Mouse state hovers and clicks them
    // like the real mouse, and InputFeature switches to its keyboard/mouse mode as it would
    // for a real mouse. The yellow beam ending on the screen shows where it points.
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

        // Trigger state decided when the trigger is pulled and kept until it is released, so a
        // press never turns into a different key or button halfway through.
        enum Press
        {
            None,
            Pointing,
            Keys
        }

        static Press _press;

        // Gameplay shortcuts sent as the game's own keys (its Player map): Escape pauses, Tab
        // opens the inventory. Held for a moment so the game sees a press and a release.
        public static void TapKey(Key key)
        {
            _tapKey = key;
            _tapUntil = Time.unscaledTime + 0.1f;
        }

        // A held to open the inventory must not also confirm the first item there: A does
        // not confirm on the floating screen until it has been let go.
        public static void BlockConfirmUntilReleased()
        {
            _confirmBlocked = true;
        }

        static Key _tapKey = Key.None;
        static float _tapUntil;
        static bool _confirmBlocked;

        public static void Tick()
        {
            if (_confirmBlocked && !(OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand rawLeft, out OpenXr.ControllerHand rawRight)
                && (rawLeft.JumpHeld || rawRight.JumpHeld)))
                _confirmBlocked = false;

            OpenXr.ControllerHand left = default;
            OpenXr.ControllerHand right = default;
            bool screen = StereoRig.ScreenMode && OpenXr.OpenXrRuntime.IsRunning
                && OpenXr.OpenXrControllers.TryRead(out left, out right);
            if (!screen)
            {
                left = default;
                right = default;
            }

            // Sticks and face buttons drive keyboard navigation on every menu, for screens
            // that ignore the mouse (the first-run language choice) and as a plain
            // controller alternative to the laser.
            Navigate(screen, left, right);
            if (!screen)
            {
                Release();
                SetKeys(false, false);
                _press = Press.None;
                _hasCursor = false;
                _cursorKnown = false;
                _wasHeld[0] = false;
                _wasHeld[1] = false;
                return;
            }

            bool leftHeld = left.TriggerHeld;
            bool rightHeld = right.TriggerHeld;
            bool leftPulled = leftHeld && !_wasHeld[0];
            bool rightPulled = rightHeld && !_wasHeld[1];

            // Pulling a trigger makes that hand the pointer; until then it is the dominant hand.
            if (leftPulled)
                _activeHand = 0;
            if (rightPulled)
                _activeHand = 1;
            if (_activeHand < 0)
                _activeHand = Plugin.SwapHands.Value ? 0 : 1;
            _wasHeld[0] = leftHeld;
            _wasHeld[1] = rightHeld;

            OpenXr.OpenXrRuntime.PointerHit hit;
            bool onScreen = OpenXr.OpenXrRuntime.TryGetPointerHit(_activeHand, out hit);
            if (onScreen)
            {
                _position = new Vector2(hit.U * Screen.width, (1f - hit.V) * Screen.height);
                _hasCursor = true;
            }
            else
            {
                _hasCursor = false;
            }

            // The real mouse takes over for a few seconds after it moves or clicks over the
            // game window, so it does not fight the laser for the cursor.
            if (MouseTakeover(leftPulled || rightPulled))
            {
                Release();
                SetKeys(false, false);
                _press = Press.None;
                return;
            }

            bool held = leftHeld || rightHeld;
            if (!held)
                _press = Press.None;
            else if (_press == Press.None && (leftPulled || rightPulled))
                _press = onScreen ? Press.Pointing : Press.Keys;

            // Pointing at the screen, the trigger clicks where it points (some screens, like
            // the memory card choice, only take a click) and also presses E, which loading
            // screens wait for. Pointing away, it presses Enter and E for the selected item.
            switch (_press)
            {
                case Press.Pointing:
                    SetKeys(false, true);
                    Send(_hasCursor ? _position : _lastSent, true);
                    break;
                case Press.Keys:
                    SetKeys(true, true);
                    if (_hasCursor)
                        Send(_position, false);
                    break;
                default:
                    SetKeys(false, false);
                    if (_hasCursor)
                        Send(_position, false);
                    else
                        Release();
                    break;
            }
        }

        const float MouseExclusiveSeconds = 3f;
        const float LaserResumePixels = 40f;
        static bool _mouseOwns;
        static float _mouseUntil;
        static Vector2 _laserAnchor;
        static bool _cursorKnown;
        static Point _lastCursor;
        static readonly uint _pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        // True while the real mouse has the cursor. It keeps it for MouseExclusiveSeconds after
        // its last movement or click; after that a trigger pull or a clear laser movement hands
        // the cursor back (a trigger pull does so at once).
        static bool MouseTakeover(bool triggerPulled)
        {
            float now = Time.unscaledTime;
            if (RealMouseUsed())
            {
                if (!_mouseOwns)
                    Plugin.Log.LogInfo("Mouse in use: the laser pointer pauses.");
                _mouseOwns = true;
                _mouseUntil = now + MouseExclusiveSeconds;
                _laserAnchor = _position;
                return true;
            }
            if (!_mouseOwns)
                return false;
            bool laserMoved = _hasCursor && now >= _mouseUntil
                && (_position - _laserAnchor).magnitude > LaserResumePixels;
            if (triggerPulled || laserMoved)
            {
                _mouseOwns = false;
                _sentAny = false;
                Plugin.Log.LogInfo("Laser pointer back in control.");
                return false;
            }
            return true;
        }

        static bool RealMouseUsed()
        {
            try
            {
                if (!GetCursorPos(out Point p))
                    return false;
                bool moved = _cursorKnown && (p.X != _lastCursor.X || p.Y != _lastCursor.Y);
                _lastCursor = p;
                _cursorKnown = true;
                bool button = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0
                    || (GetAsyncKeyState(0x04) & 0x8000) != 0;
                if (!moved && !button)
                    return false;
                IntPtr window = WindowFromPoint(p);
                if (window == IntPtr.Zero)
                    return false;
                GetWindowThreadProcessId(window, out uint pid);
                return pid == _pid;
            }
            catch (Exception)
            {
                return false;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Point
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out Point point);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(Point point);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        static bool _triggerEnter;
        static bool _triggerE;
        static Key _stickKey = Key.None;
        static bool _buttonEnter;
        static bool _buttonE;
        static bool _buttonEscape;
        static string _sentKeys = "";

        const float NavPress = 0.6f;
        const float NavRelease = 0.35f;

        // Either stick held in a direction holds that arrow key (the game repeats it, as for
        // a held d-pad); A is Enter and E (E advances dialogue and loading prompts), B is
        // Escape.
        static void Navigate(bool screen, OpenXr.ControllerHand left, OpenXr.ControllerHand right)
        {
            Vector2 stick = screen ? Vector2.ClampMagnitude(left.Stick + right.Stick, 1f) : Vector2.zero;
            if (_stickKey != Key.None && stick.magnitude < NavRelease)
                _stickKey = Key.None;
            else if (_stickKey == Key.None && stick.magnitude > NavPress)
                _stickKey = Mathf.Abs(stick.x) > Mathf.Abs(stick.y)
                    ? (stick.x > 0f ? Key.RightArrow : Key.LeftArrow)
                    : (stick.y > 0f ? Key.UpArrow : Key.DownArrow);

            bool swap = Plugin.SwapHands.Value;
            OpenXr.ControllerHand face = swap ? left : right;
            _buttonEnter = screen && face.JumpHeld && !_confirmBlocked;
            _buttonE = _buttonEnter;
            _buttonEscape = screen && face.UseHeld;
            FlushKeys();
        }

        static void SetKeys(bool enter, bool e)
        {
            _triggerEnter = enter;
            _triggerE = e;
            FlushKeys();
        }

        static void FlushKeys()
        {
            var keys = new System.Collections.Generic.List<Key>(4);
            if (_triggerEnter || _buttonEnter)
                keys.Add(Key.Enter);
            if (_triggerE || _buttonE)
                keys.Add(Key.E);
            if (_buttonEscape)
                keys.Add(Key.Escape);
            if (_stickKey != Key.None)
                keys.Add(_stickKey);
            if (_tapKey != Key.None)
            {
                if (Time.unscaledTime < _tapUntil)
                {
                    if (!keys.Contains(_tapKey))
                        keys.Add(_tapKey);
                }
                else
                {
                    _tapKey = Key.None;
                }
            }
            string signature = string.Join(",", keys);
            if (signature == _sentKeys)
                return;
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
                return;
            AllowBackgroundInput();
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys.ToArray()));
            if (_tapKey != Key.None && keys.Contains(_tapKey))
                Plugin.Log.LogInfo("Sent the game key " + _tapKey + ".");
            _sentKeys = signature;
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
    }
}
