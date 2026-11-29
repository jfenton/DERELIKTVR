using System;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace DereliktVR
{
    // Puzzles (the safe's dial, keypads, the battery, reactor and glyph puzzles, terminal
    // hacking) and terminals are game UI panels that open during live gameplay. The game
    // keeps open panels on UiManager's stack; the top one takes the input. While one of these
    // is on top it is shown on the floating screen, like the menus, so the laser clicks and
    // drags on it and the sticks and A / B navigate it (MenuPointer); the gun and movement
    // stop. On top of that:
    //   - The reactor and glyph puzzles pick their rod / glyph with an analog stick only, so
    //     a stick push also sends them that direction.
    //   - The reload and weapon buttons (X and Y; A and B left-handed) are the puzzles'
    //     extra actions (option X / option Y: the reactor's and battery puzzle's buttons).
    static class PuzzleInput
    {
        static readonly string[] Panels =
        {
            "UiSafePuzzle", "UiKeypad", "UiReactorPuzzle", "UiBatteryPuzzle", "UiGlyphPuzzle",
            "UiTerminalHackingPuzzleScreen", "UiTerminalKeypad", "UiTerminalPanel",
            // The developer level select (F10 five times).
            "UiDemoLoadLevelPanel"
        };

        static readonly string[] AnalogPanels = { "UiReactorPuzzle", "UiGlyphPuzzle" };

        // Panels found as the game's control receiver rather than on the UI stack.
        static readonly string[] ReceiverPanels = { "UiDialoguePanel" };

        const float StickPress = 0.6f;
        const float StickRelease = 0.35f;

        public static bool Active { get; private set; }

        static global::UI.UiManager _manager;
        static global::UI.UiPanel _top;
        static string _topName;
        static float _nextFind;
        static string _lastTop;
        static bool _loggedFailure;
        static bool _stickHeld;
        static bool _optionXHeld;
        static bool _optionYHeld;

        // Before the screen mode is decided each frame.
        public static void Tick()
        {
            Active = false;
            _top = null;
            _topName = null;
            try
            {
                if (!OpenXr.OpenXrRuntime.IsRunning || VrOptions.IsOpen || !HeadPosePatch.InGameplayNow())
                {
                    Note(null);
                    return;
                }

                if (_manager == null)
                {
                    if (Time.unscaledTime < _nextFind)
                        return;
                    _nextFind = Time.unscaledTime + 1f;
                    UnityEngine.Object found = UnityEngine.Object.FindFirstObjectByType(Il2CppType.Of<global::UI.UiManager>());
                    _manager = found != null ? found.TryCast<global::UI.UiManager>() : null;
                    if (_manager == null)
                        return;
                }

                var stack = _manager._uiStack;
                if (stack != null && stack.Count > 0)
                {
                    global::UI.UiPanel panel = stack.Peek();
                    if (panel != null && panel.gameObject.activeInHierarchy)
                    {
                        _top = panel;
                        _topName = Il2.ClassName(panel);
                    }
                }

                Active = _topName != null && (Array.IndexOf(Panels, _topName) >= 0 || _topName.Contains("Puzzle") || _topName.Contains("Keypad"));

                // A panel that takes the game's input without going on the stack: the dialogue
                // panel of a video call (vidcom). Shown on the floating screen too, so A
                // continues and chooses and the laser clicks; otherwise it sat in the HUD with
                // nothing able to drive it, and movement stopped.
                string receiver = Locomotion.ReceiverClass;
                if (!Active && receiver != null && Array.IndexOf(ReceiverPanels, receiver) >= 0)
                {
                    Active = true;
                    _top = null;
                    _topName = receiver;
                }

                Note(_topName);
                if (Active)
                    Buttons();
            }
            catch (Exception ex)
            {
                _manager = null;
                Active = false;
                if (!_loggedFailure)
                {
                    _loggedFailure = true;
                    Plugin.Log.LogWarning("Puzzle input check failed: " + ex.Message);
                }
            }
        }

        static void Buttons()
        {
            if (_top == null)
                return;
            if (!OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
                return;

            // Analog selection: one step per stick push, in the stick's direction.
            Vector2 stick = Vector2.ClampMagnitude(left.Stick + right.Stick, 1f);
            if (_stickHeld && stick.magnitude < StickRelease)
            {
                _stickHeld = false;
            }
            else if (!_stickHeld && stick.magnitude > StickPress)
            {
                _stickHeld = true;
                if (Array.IndexOf(AnalogPanels, _topName) >= 0)
                    _top.OnNavigateAnalog(stick.normalized);
            }

            bool optionX = left.ReloadHeld || right.ReloadHeld;
            bool optionY = left.WeaponHeld || right.WeaponHeld;
            if (optionX && !_optionXHeld)
                _top.OnOptionX();
            if (optionY && !_optionYHeld)
                _top.OnOptionY();
            _optionXHeld = optionX;
            _optionYHeld = optionY;
        }

        // Every panel that comes to the top during gameplay is logged once per change, so
        // puzzles not in the list show up by name.
        static void Note(string top)
        {
            if (top == _lastTop)
                return;
            _lastTop = top;
            if (top != null)
                Plugin.Log.LogInfo("UI panel open in gameplay: " + top + (Active ? " (shown on the floating screen: laser, sticks, A / B, X / Y)." : "."));
        }
    }
}
