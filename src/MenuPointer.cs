using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace DereliktVR
{
    // Turns the controller laser hits on the virtual screen into mouse input. The game's
    // menus use the Input System UI module, so a queued Mouse state hovers and clicks them
    // like the real mouse, and InputFeature switches to its keyboard/mouse mode as it would
    // for a real mouse. The yellow beam ending on the screen shows where it points.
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

        // Trigger state decided when the trigger is pulled and kept until it is released, so a
        // press never turns into a different key or button halfway through.
        enum Press
        {
            None,
            Pointing,
            Keys
        }

        static Press _press;

        public static void Tick()
        {
            OpenXr.ControllerHand left;
            OpenXr.ControllerHand right;
            if (!Plugin.LaserPointer.Value || !StereoRig.ScreenMode || !OpenXr.OpenXrRuntime.IsRunning
                || !OpenXr.OpenXrControllers.TryRead(out left, out right))
            {
                Release();
                SetKeys(false, false);
                _press = Press.None;
                _hasCursor = false;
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

            bool held = leftHeld || rightHeld;
            bool clicksOnly = Plugin.MenuTrigger.Value == MenuTriggerAction.Click;
            if (!held)
                _press = Press.None;
            else if (_press == Press.None && (leftPulled || rightPulled))
                _press = onScreen || clicksOnly ? Press.Pointing : Press.Keys;

            // Pointing at the screen, the trigger clicks where it points (some screens, like
            // the memory card choice, only take a click) and also presses E, which loading
            // screens wait for. Pointing away, it presses Enter and E for the selected item.
            switch (_press)
            {
                case Press.Pointing:
                    SetKeys(false, !clicksOnly);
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

        static bool _enterDown;
        static bool _eDown;

        static void SetKeys(bool enter, bool e)
        {
            if (enter == _enterDown && e == _eDown)
                return;
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
                return;
            AllowBackgroundInput();
            KeyboardState state;
            if (enter && e)
                state = new KeyboardState(Key.Enter, Key.E);
            else if (enter)
                state = new KeyboardState(Key.Enter);
            else if (e)
                state = new KeyboardState(Key.E);
            else
                state = new KeyboardState();
            InputSystem.QueueStateEvent(keyboard, state);
            _enterDown = enter;
            _eDown = e;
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
