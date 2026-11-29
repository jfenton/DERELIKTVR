using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // Thumbstick locomotion. The off-hand stick is written into the game's own
    // InputFeature._movementVector just before it is handed to the player, so speed,
    // sprint, crouch and collision all stay the game's. The dominant stick turns the body.
    static class Locomotion
    {
        const float Deadzone = 0.15f;
        const float SnapPress = 0.7f;
        const float SnapRelease = 0.3f;

        static MemberRef _movementField;
        static MemberRef _receiverField;
        static MemberRef _actionHeldField;
        static MethodInfo _onAction;
        static MethodInfo _onActionOff;
        static MethodInfo _onCrouch;
        static MethodInfo _onJump;
        static MethodInfo _onSprintOn;
        static MethodInfo _onSprintOff;
        static bool _useHeld;
        static bool _crouchHeld;
        static bool _jumpHeld;
        static bool _sprintClickHeld;
        static bool _sprinting;
        static Type _playerType;
        static MemberRef _characterField;
        static Component _player;
        static bool _injecting;
        static bool _snapHeld;
        static bool _loggedMove;
        static bool _loggedFailure;

        public static void Apply(Harmony harmony)
        {
            Type input = Il2.FindType("Core.InputFeature");
            MethodInfo update = input != null ? AccessTools.Method(input, "Update") : null;
            _movementField = input != null ? Il2.Field(input, "_movementVector") : null;
            _receiverField = input != null ? Il2.Field(input, "_currentControlReceiver") : null;
            _actionHeldField = input != null ? Il2.Field(input, "_isActionHeld") : null;
            if (_receiverField == null)
                Plugin.Log.LogWarning("InputFeature._currentControlReceiver was not found. Use and crouch buttons are disabled.");
            _playerType = Il2.FindType("Player.PlayerController");
            _characterField = _playerType != null ? Il2.Field(_playerType, "_characterController") : null;
            if (update == null || _movementField == null)
            {
                Plugin.Log.LogError("Core.InputFeature.Update or _movementVector was not found. Thumbstick movement is disabled.");
                return;
            }

            harmony.Patch(update, prefix: new HarmonyMethod(typeof(Locomotion), nameof(UpdatePrefix)));
            Plugin.Log.LogInfo("Patched thumbstick locomotion.");
        }

        // Class name of the game's current control receiver (the player, or a UI panel that
        // has taken over input, such as a video call), as of the last InputFeature update.
        public static string ReceiverClass { get; private set; }

        static void UpdatePrefix(object __instance)
        {
            try
            {
                Tutorial.Remember(__instance);
                object current = _receiverField != null ? _receiverField.GetValue(__instance) : null;
                string receiverClass = current != null ? Il2.ClassName(current) : null;
                if (receiverClass != ReceiverClass)
                    Plugin.Log.LogInfo("Game input now goes to " + (receiverClass ?? "nothing") + ".");
                ReceiverClass = receiverClass;

                if (!Plugin.Enabled.Value || VrOptions.IsOpen || !OpenXr.OpenXrControllers.IsAttached
                    || !OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
                {
                    StopInjecting(__instance);
                    return;
                }

                // Default: off-hand stick moves, gun-hand stick turns. RightStickMove (swap thumbsticks)
                // swaps the sticks; movement follows the head either way.
                bool swap = Plugin.SwapHands.Value;
                OpenXr.ControllerHand offHand = swap ? right : left;
                OpenXr.ControllerHand gunHand = swap ? left : right;
                bool gunStickMoves = Plugin.RightStickMove.Value;
                OpenXr.ControllerHand move = gunStickMoves ? gunHand : offHand;
                OpenXr.ControllerHand turn = gunStickMoves ? offHand : gunHand;

                Transform body = Body();
                if (StereoRig.ScreenMode)
                    StopInjecting(__instance);
                else if (Climbing.Update(_player, body != null ? _characterField.GetValue(_player) as Component : null, left, right, move.Stick, out Vector2 climb))
                    Inject(__instance, climb);
                else
                    Move(__instance, move.Stick);
                if (!StereoRig.ScreenMode)
                {
                    Turn(turn.Stick.x);
                    if (Mathf.Abs(turn.Stick.x) > 0.5f)
                        Tutorial.Performed(Gameplay.InputActionType.Look);
                }
                // On the floating screen A and B navigate menus (MenuPointer) instead.
                bool menu = StereoRig.ScreenMode;
                if (menu)
                    _jumpUsed = true;   // A pressed as a screen came up is not a jump
                Buttons(__instance, !menu && (left.UseHeld || right.UseHeld), !menu && (left.CrouchHeld || right.CrouchHeld));
                JumpAndSprint(__instance, !menu && (left.JumpHeld || right.JumpHeld), !menu && (left.SprintHeld || right.SprintHeld), move.Stick);
            }
            catch (Exception ex)
            {
                if (!_loggedFailure)
                {
                    _loggedFailure = true;
                    Plugin.Log.LogWarning("Thumbstick locomotion failed: " + ex.Message);
                }
            }
        }

        static void Move(object input, Vector2 stick)
        {
            if (stick.magnitude < Deadzone)
            {
                StopInjecting(input);
                return;
            }

            // The game moves along the body's forward, but the headset turns only the camera,
            // so rotate the stick by the head's heading to walk where you are looking.
            Vector3 direction = Quaternion.Euler(0f, HeadPosePatch.HeadYaw, 0f) * new Vector3(stick.x, 0f, stick.y);
            _movementField.SetValue(input, Vector2.ClampMagnitude(new Vector2(direction.x, direction.z), 1f));
            _injecting = true;
            if (stick.magnitude > 0.5f)
            {
                Tutorial.Performed(Mathf.Abs(stick.y) >= Mathf.Abs(stick.x)
                    ? (stick.y > 0f ? Gameplay.InputActionType.Forward : Gameplay.InputActionType.Backward)
                    : (stick.x > 0f ? Gameplay.InputActionType.Right : Gameplay.InputActionType.Left));
            }
            if (!_loggedMove)
            {
                _loggedMove = true;
                Plugin.Log.LogInfo("Thumbstick is driving movement.");
            }
        }

        // A movement vector as-is, not turned by the head: on a ladder forward is up.
        static void Inject(object input, Vector2 vector)
        {
            if (vector.sqrMagnitude < 1e-6f)
            {
                StopInjecting(input);
                return;
            }

            _movementField.SetValue(input, vector);
            _injecting = true;
        }

        // Use and crouch go to the game's current control receiver, the same path as the
        // keyboard's E and crouch keys. _isActionHeld drives the receiver's OnActionHold
        // in InputFeature.Update, for hold-to-use interactions.
        static void Buttons(object input, bool use, bool crouch)
        {
            object receiver = _receiverField != null ? _receiverField.GetValue(input) : null;
            if (use && !_useHeld)
            {
                _actionHeldField?.SetValue(input, true);
                Invoke(receiver, ref _onAction, "OnAction");
            }
            else if (!use && _useHeld)
            {
                _actionHeldField?.SetValue(input, false);
                Invoke(receiver, ref _onActionOff, "OnActionOff");
            }

            if (crouch && !_crouchHeld)
                Invoke(receiver, ref _onCrouch, "OnCrouch");

            _useHeld = use;
            _crouchHeld = crouch;
        }

        // Jump is a tap of A: it jumps when let go. Held, A opens the inventory instead (the
        // game's Tab), with no jump. Sprint latches on a stick click, like a gamepad: it stays
        // on while the movement stick is pushed and ends when the stick returns to centre, or
        // on a second click.
        const float InventoryHold = 0.4f;
        static float _jumpPressedAt;
        static bool _jumpUsed;

        static void JumpAndSprint(object input, bool jump, bool sprintClick, Vector2 moveStick)
        {
            object receiver = _receiverField != null ? _receiverField.GetValue(input) : null;
            if (jump && !_jumpHeld)
            {
                _jumpPressedAt = Time.unscaledTime;
                _jumpUsed = false;
            }
            else if (jump && !_jumpUsed && Time.unscaledTime - _jumpPressedAt >= InventoryHold)
            {
                _jumpUsed = true;
                MenuPointer.TapKey(UnityEngine.InputSystem.Key.Tab);
                MenuPointer.BlockConfirmUntilReleased();
            }
            else if (!jump && _jumpHeld && !_jumpUsed)
            {
                Invoke(receiver, ref _onJump, "OnJump");
            }

            _jumpHeld = jump;

            bool sprint = _sprinting;
            if (sprintClick && !_sprintClickHeld)
                sprint = !_sprinting;
            if (moveStick.magnitude < Deadzone)
                sprint = false;
            _sprintClickHeld = sprintClick;

            if (sprint && !_sprinting)
                Invoke(receiver, ref _onSprintOn, "OnSprintOn");
            else if (!sprint && _sprinting)
                Invoke(receiver, ref _onSprintOff, "OnSprintOff");
            _sprinting = sprint;
        }

        // Looked up on the receiver interface so explicit implementations are found too.
        static void Invoke(object receiver, ref MethodInfo method, string name)
        {
            if (receiver == null || _receiverField == null)
                return;
            if (method == null)
                method = AccessTools.Method(_receiverField.FieldType, name) ?? AccessTools.Method(receiver.GetType(), name);
            method?.Invoke(receiver, null);
            if (method != null)
                Tutorial.Performed(name == "OnSprintOn" ? Gameplay.InputActionType.Sprint
                    : name == "OnJump" ? Gameplay.InputActionType.Jump
                    : name == "OnCrouch" ? Gameplay.InputActionType.Crouch
                    : name == "OnAction" ? Gameplay.InputActionType.Action
                    : (Gameplay.InputActionType)(-1));
        }

        // Only clears the vector the stick itself wrote, so keyboard and gamepad still work.
        static void StopInjecting(object input)
        {
            if (!_injecting)
                return;
            _movementField.SetValue(input, Vector2.zero);
            _injecting = false;
        }

        static void Turn(float x)
        {
            Transform body = Body();
            if (body == null || !HeadPosePatch.AllowsTracking(_player))
                return;

            float snap = Plugin.SnapTurnDegrees.Value;
            if (snap > 0f)
            {
                if (!_snapHeld && Mathf.Abs(x) > SnapPress)
                {
                    _snapHeld = true;
                    body.Rotate(0f, Mathf.Sign(x) * snap, 0f, Space.World);
                }
                else if (Mathf.Abs(x) < SnapRelease)
                {
                    _snapHeld = false;
                }

                return;
            }

            if (Mathf.Abs(x) < Deadzone)
                return;
            float scaled = Mathf.Sign(x) * (Mathf.Abs(x) - Deadzone) / (1f - Deadzone);
            body.Rotate(0f, scaled * Plugin.TurnSpeed.Value * Time.deltaTime, 0f, Space.World);
        }

        static Transform Body()
        {
            if (_playerType == null || _characterField == null)
                return null;
            if (_player == null)
                _player = Il2.As(UnityEngine.Object.FindFirstObjectByType(Il2.TypeOf(_playerType)), _playerType) as Component;
            if (_player == null)
                return null;
            Component character = _characterField.GetValue(_player) as Component;
            return character != null ? character.transform : null;
        }
    }
}
