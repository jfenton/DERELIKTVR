using System;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace DereliktVR
{
    // Ladders, VR style: a held grip anchors that hand to the ladder. However the hand moves,
    // the body moves the opposite way so the hand stays put: pull down to go up, push up to
    // go down, move sideways to shift across the ladder (within its width). Hand over hand
    // works, since the hand that grabbed most recently is the anchor.
    //
    // The body is moved directly with the CharacterController, so its triggers still fire and
    // the game's own top exit happens. A slight climb input in the direction of travel keeps
    // the game's step sounds and its bottom release working; at the bottom, pushing down
    // hands over to the game's full climb-down so it steps you off.
    static class Climbing
    {
        const float NudgeInput = 0.05f;
        const float MovingSpeed = 0.05f;
        const float SideMargin = 0.05f;

        static Type _playerType;
        static Type _climbingType;
        static MemberRef _currentField;
        static MemberRef _climbingField;
        static MemberRef _normalField;
        static MemberRef _surfacePositionField;
        static MemberRef _surfaceWidthField;
        static MemberRef _transitioningField;
        static bool _resolved;
        static bool _loggedMissing;
        static bool _loggedClimb;
        static bool _loggedFailure;

        const float BlockedExitTime = 0.2f;

        static object _climbing;
        static float _blocked;
        static System.Reflection.MethodInfo _exitLadder;

        static readonly bool[] Held = new bool[2];
        static int _hand = -1;
        static Vector3 _anchorRaw;

        // On a ladder this frame.
        public static bool Active { get; private set; }

        // True while on a ladder; input is then the movement vector to send instead of the
        // stick's walking vector.
        public static bool Update(object player, Component character, OpenXr.ControllerHand left, OpenXr.ControllerHand right, Vector2 moveStick, out Vector2 input)
        {
            input = Vector2.zero;
            object climbing = OnLadder(player);
            if (climbing == null)
            {
                if (Active)
                    Reset();
                Active = false;
                return false;
            }

            if (!Active)
                Reset();
            Active = true;
            _climbing = climbing;

            // Most recent grab wins; letting go of it falls back to a hand still holding on.
            Grab(0, left);
            Grab(1, right);
            if (_hand >= 0 && !Held[_hand])
            {
                _hand = Held[1 - _hand] ? 1 - _hand : -1;
                if (_hand >= 0)
                    _anchorRaw = (_hand == 0 ? left : right).GripPosition;
            }

            if (_hand < 0)
            {
                // Not holding on: the stick still climbs, straight up and down the ladder.
                input = new Vector2(0f, Mathf.Abs(moveStick.y) > 0.15f ? moveStick.y : 0f);
                return true;
            }

            OpenXr.ControllerHand hand = _hand == 0 ? left : right;
            if (!hand.GripValid)
                return true;
            Vector3 previous = _anchorRaw;
            _anchorRaw = hand.GripPosition;

            try
            {
                if (_transitioningField != null && _transitioningField.GetValue(climbing) is bool transitioning && transitioning)
                    return true;
                CharacterController controller = character as CharacterController;
                if (controller == null)
                    return true;

                // Both ends mapped this frame, so the difference is the hand's motion in the
                // world, not the body's.
                if (!HeadPosePatch.TryMapTracked(previous, Quaternion.identity, out Vector3 from, out _)
                    || !HeadPosePatch.TryMapTracked(hand.GripPosition, Quaternion.identity, out Vector3 to, out _))
                    return true;
                Vector3 shift = from - to;

                Vector3 normal = _normalField != null && _normalField.GetValue(climbing) is Vector3 n ? n : Vector3.zero;
                normal.y = 0f;
                Vector3 move = new Vector3(0f, shift.y, 0f);
                if (normal.sqrMagnitude > 1e-4f)
                {
                    Vector3 across = Vector3.Cross(Vector3.up, normal.normalized);
                    float side = Vector3.Dot(shift, across);
                    if (_surfacePositionField != null && _surfaceWidthField != null
                        && _surfacePositionField.GetValue(climbing) is Vector3 centre && _surfaceWidthField.GetValue(climbing) is float width)
                    {
                        float half = Mathf.Max(0f, width * 0.5f - SideMargin);
                        float offset = Vector3.Dot(controller.transform.position - centre, across);
                        side = Mathf.Clamp(offset + side, -half, half) - offset;
                    }

                    move += across * side;
                }

                float dt = Mathf.Max(Time.deltaTime, 1e-4f);
                float vertical = shift.y / dt;
                if (vertical < 0f && controller.isGrounded)
                {
                    // At the bottom: let the game climb down and step off.
                    input = new Vector2(0f, -1f);
                    return true;
                }

                if (move.sqrMagnitude > 1e-8f)
                {
                    float before = controller.transform.position.y;
                    controller.Move(move);
                    float rose = controller.transform.position.y - before;

                    // Pulling up but not rising: the top of the ladder (a ledge or hatch edge).
                    // Climb off the way the game does.
                    if (move.y > 0.001f && rose < move.y * 0.3f)
                        _blocked += dt;
                    else if (move.y > 0.001f)
                        _blocked = 0f;
                    if (_blocked >= BlockedExitTime)
                    {
                        _blocked = 0f;
                        Exit();
                        return true;
                    }
                }
                if (Mathf.Abs(vertical) > MovingSpeed)
                    input = new Vector2(0f, Mathf.Sign(vertical) * NudgeInput);

                if (!_loggedClimb && move.sqrMagnitude > 1e-6f)
                {
                    _loggedClimb = true;
                    Plugin.Log.LogInfo("Grip anchors the player to the ladder.");
                }
            }
            catch (Exception ex)
            {
                if (!_loggedFailure)
                {
                    _loggedFailure = true;
                    Plugin.Log.LogWarning("Grip climbing failed: " + ex.Message);
                }
            }

            return true;
        }

        // Climb off with the game's own exit (up and over at the top). B on a ladder, where
        // the game itself ignores jump.
        public static bool Exit()
        {
            if (!Active || _climbing == null)
                return false;
            try
            {
                if (_exitLadder == null)
                    _exitLadder = HarmonyLib.AccessTools.Method(_climbingType, "ExitLadder");
                if (_exitLadder == null)
                    return false;
                _exitLadder.Invoke(_climbing, null);
                Plugin.Log.LogInfo("Climbed off the ladder.");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("ExitLadder failed: " + ex.Message);
                return false;
            }
        }

        static void Grab(int index, OpenXr.ControllerHand hand)
        {
            bool held = hand.SqueezeHeld && hand.GripValid;
            if (held && !Held[index])
            {
                _hand = index;
                _anchorRaw = hand.GripPosition;
                OpenXr.OpenXrControllers.Pulse(index, 0.03f, 0.35f);
            }

            Held[index] = held;
        }

        static void Reset()
        {
            _hand = -1;
            _blocked = 0f;
            _climbing = null;
            Held[0] = false;
            Held[1] = false;
        }

        // The climbing movement while it is the player's current movement, else null.
        static object OnLadder(object player)
        {
            if (player == null)
                return null;
            if (!_resolved)
            {
                _resolved = true;
                _playerType = Il2.FindType("Player.PlayerController");
                _climbingType = Il2.FindType("Player.PlayerMovementClimbing");
                _currentField = Il2.Field(_playerType, "_currentPlayerMovement");
                _climbingField = Il2.Field(_playerType, "_playerMovementClimbing");
                _normalField = Il2.Field(_climbingType, "_climbingSurfaceNormal");
                _surfacePositionField = Il2.Field(_climbingType, "_climbableSurfacePosition");
                _surfaceWidthField = Il2.Field(_climbingType, "_climbableSurfaceWidth");
                _transitioningField = Il2.Field(_climbingType, "_isTransitioning");
            }

            if (_currentField == null || _climbingField == null)
            {
                if (!_loggedMissing)
                {
                    _loggedMissing = true;
                    Plugin.Log.LogWarning("PlayerController climbing fields were not found. Grip climbing is disabled.");
                }

                return null;
            }

            try
            {
                if (_currentField.GetValue(player) is Il2CppObjectBase current && _climbingField.GetValue(player) is Il2CppObjectBase climbing
                    && current.Pointer != IntPtr.Zero && current.Pointer == climbing.Pointer)
                    return Il2.As(climbing, _climbingType);
            }
            catch (Exception)
            {
            }

            return null;
        }
    }
}
