using System;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace DereliktVR
{
    // Ladders, VR style: a held grip anchors that hand to the ladder. However the hand moves,
    // the body moves the opposite way so the hand stays put: pull down to go up, push up to
    // go down, move sideways or forward and back. Hand over hand works, since the hand that
    // grabbed most recently is the anchor. Pulling yourself far enough off the ladder line
    // (over a ledge at the top, back, or out past a side) lets go of the ladder there.
    //
    // The body is moved directly with the CharacterController, so its collisions and
    // triggers stay the game's. A slight climb input in the direction of travel keeps the
    // game's step sounds; at the bottom, pushing down hands over to the game's full
    // climb-down so it steps you off.
    static class Climbing
    {
        const float NudgeInput = 0.05f;
        const float MovingSpeed = 0.05f;
        // How far your hands pull you from the ladder line (forward or back), or past its side
        // edge, lets go.
        const float ExitDepth = 0.45f;
        const float ExitSide = 0.2f;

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

        static object _climbing;
        // The horizontal distance the hands have moved the body since getting on. Measured from
        // the body's position instead, the game's own pull onto the ladder line when a climb
        // starts (often more than ExitDepth) counted as pulling off, which dropped you again
        // right after grabbing on.
        static Vector3 _driven;
        static System.Reflection.MethodInfo _exitLadder;

        static readonly bool[] Held = new bool[2];
        static int _hand = -1;
        static Vector3 _anchorRaw;

        // The last ladder the game put the player on, so a grip near it can climb back on.
        static Transform _ladder;
        static float _ladderWidth;
        static float _ladderBottom;
        static MemberRef _regularField;
        static System.Reflection.MethodInfo _startAscending;
        static readonly bool[] MountHeld = new bool[2];
        const float MountReach = 0.35f;

        public static void Apply(HarmonyLib.Harmony harmony)
        {
            Type type = Il2.FindType("Player.PlayerMovementClimbing");
            var prefix = new HarmonyLib.HarmonyMethod(typeof(Climbing), nameof(StartPrefix));
            int patched = 0;
            foreach (string name in new[] { "StartAscending", "StartDescending" })
            {
                System.Reflection.MethodInfo method = type != null ? HarmonyLib.AccessTools.Method(type, name) : null;
                if (method == null)
                    continue;
                harmony.Patch(method, prefix: prefix);
                patched++;
            }

            if (patched == 0)
                Plugin.Log.LogWarning("Ladder start methods were not found. Gripping a ladder from the ground is disabled.");

            System.Reflection.MethodInfo canAscend = type != null ? HarmonyLib.AccessTools.Method(type, "CanAscend") : null;
            if (canAscend != null)
            {
                _canAscendTransitioning = Il2.Field(type, "_isTransitioning");
                harmony.Patch(canAscend, prefix: new HarmonyLib.HarmonyMethod(typeof(Climbing), nameof(CanAscendPrefix)));
            }
            else
            {
                Plugin.Log.LogWarning("PlayerMovementClimbing.CanAscend was not found; ladders start only when the body faces them.");
            }
        }

        // The game starts a climb only when the body faces the ladder, but in VR you face it
        // with your head while the body keeps the stick's heading, so walking up to a ladder
        // often did nothing. Facing it with the headset (within FacingAngle) counts too.
        const float FacingAngle = 60f;
        static MemberRef _canAscendTransitioning;
        static bool _loggedFacing;

        static bool CanAscendPrefix(object __instance, Transform climbableTransform, ref bool __result)
        {
            try
            {
                if (!Plugin.Enabled.Value || !OpenXr.OpenXrRuntime.IsRunning || climbableTransform == null)
                    return true;
                if (_canAscendTransitioning?.GetValue(__instance) is bool transitioning && transitioning)
                    return true;
                if (!HeadPosePatch.TryGetHeadForward(out Vector3 head))
                    return true;
                Vector3 ladder = climbableTransform.forward;
                ladder.y = 0f;
                if (ladder.sqrMagnitude < 1e-4f || Vector3.Angle(head, ladder) > FacingAngle)
                    return true;
                __result = true;
                if (!_loggedFacing)
                {
                    _loggedFacing = true;
                    Plugin.Log.LogInfo("Ladder: facing it with the headset starts the climb.");
                }
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        static void StartPrefix(Transform climbableTransform, float surfaceWidth, float bottomLimit)
        {
            _ladder = climbableTransform;
            _ladderWidth = surfaceWidth;
            _ladderBottom = bottomLimit;
        }

        // Off the ladder (fallen or let go), a fresh grip with that hand on the last ladder
        // puts you back on it, the way the game itself starts a climb.
        static void Mount(object player, OpenXr.ControllerHand left, OpenXr.ControllerHand right)
        {
            bool leftNew = left.SqueezeHeld && !MountHeld[0];
            bool rightNew = right.SqueezeHeld && !MountHeld[1];
            MountHeld[0] = left.SqueezeHeld;
            MountHeld[1] = right.SqueezeHeld;
            if (!leftNew && !rightNew || _ladder == null || player == null || !Plugin.Enabled.Value)
                return;

            try
            {
                if (_regularField == null)
                    _regularField = Il2.Field(_playerType, "_playerMovementRegular");
                object current = _currentField?.GetValue(player);
                object regular = _regularField?.GetValue(player);
                if (!(current is Il2CppObjectBase c) || !(regular is Il2CppObjectBase r) || c.Pointer != r.Pointer)
                    return;

                OpenXr.ControllerHand hand = rightNew ? right : left;
                if (!hand.GripValid || !HeadPosePatch.TryMapTracked(hand.GripPosition, Quaternion.identity, out Vector3 world, out _))
                    return;
                if (!NearLadder(world))
                    return;

                object climbing = Il2.As(_climbingField.GetValue(player), _climbingType);
                if (climbing == null)
                    return;
                if (_startAscending == null)
                    _startAscending = HarmonyLib.AccessTools.Method(_climbingType, "StartAscending");
                if (_startAscending == null)
                    return;
                _startAscending.Invoke(climbing, new object[] { _ladder, _ladderWidth, _ladderBottom, false });

                // If starting the climb did not switch the player over, switch it here.
                if (!(_currentField.GetValue(player) is Il2CppObjectBase now) || now.Pointer != ((Il2CppObjectBase)climbing).Pointer)
                {
                    Il2.Field(_playerType, "_previousPlayerMovement")?.SetValue(player, current);
                    _currentField.SetValue(player, _climbingField.GetValue(player));
                    Plugin.Log.LogInfo("Gripped back onto the ladder (movement switched by the mod).");
                }
                else
                {
                    Plugin.Log.LogInfo("Gripped back onto the ladder.");
                }

                OpenXr.OpenXrControllers.Pulse(rightNew ? 1 : 0, 0.03f, 0.35f);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Gripping onto the ladder failed: " + ex.Message);
            }
        }

        // Within reach of the ladder: inside its collider's bounds grown by MountReach, or
        // failing a collider, within a metre of it sideways.
        static bool NearLadder(Vector3 hand)
        {
            Collider collider = _ladder.GetComponent<Collider>();
            if (collider == null)
                collider = _ladder.GetComponentInChildren<Collider>();
            if (collider != null)
            {
                Bounds bounds = collider.bounds;
                bounds.Expand(MountReach * 2f);
                return bounds.Contains(hand);
            }

            Vector3 offset = hand - _ladder.position;
            offset.y = 0f;
            return offset.magnitude < Mathf.Max(1f, _ladderWidth);
        }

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
                Mount(player, left, right);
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

                // Full anchor: the body moves opposite the hand in every direction. Moving away
                // from the ladder line, onto a ledge at the top, back off it, or out past its
                // side, lets go of the ladder there, so you climb off by pulling yourself over.
                float dt = Mathf.Max(Time.deltaTime, 1e-4f);
                float vertical = shift.y / dt;
                if (vertical < 0f && controller.isGrounded)
                {
                    // At the bottom: let the game climb down and step off.
                    input = new Vector2(0f, -1f);
                    return true;
                }

                if (shift.sqrMagnitude > 1e-8f)
                {
                    Vector3 before = controller.transform.position;
                    controller.Move(shift);
                    Vector3 moved = controller.transform.position - before;
                    _driven += new Vector3(moved.x, 0f, moved.z);
                }

                if (OffTheLadder(climbing, controller.transform.position))
                {
                    Exit();
                    OpenXr.OpenXrControllers.Pulse(_hand, 0.05f, 0.5f);
                    return true;
                }

                if (Mathf.Abs(vertical) > MovingSpeed)
                    input = new Vector2(0f, Mathf.Sign(vertical) * NudgeInput);

                if (!_loggedClimb && shift.sqrMagnitude > 1e-6f)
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

        // Off the ladder line: pulled further than ExitDepth in front of or behind where you got
        // on, or ExitSide past either side of the ladder.
        static bool OffTheLadder(object climbing, Vector3 position)
        {
            Vector3 normal = _normalField != null && _normalField.GetValue(climbing) is Vector3 n ? n : Vector3.zero;
            normal.y = 0f;
            Vector3 from = _driven;
            if (normal.sqrMagnitude < 1e-4f)
                return from.magnitude > ExitDepth;
            normal.Normalize();
            float depth = Vector3.Dot(from, normal);
            if (Mathf.Abs(depth) > ExitDepth)
            {
                Plugin.Log.LogInfo("Pulled " + Mathf.Abs(depth).ToString("0.00") + " m off the ladder line (" + (depth > 0f ? "along" : "against") + " its normal); letting go.");
                return true;
            }

            Vector3 across = Vector3.Cross(Vector3.up, normal);
            if (_surfacePositionField != null && _surfaceWidthField != null
                && _surfacePositionField.GetValue(climbing) is Vector3 centre && _surfaceWidthField.GetValue(climbing) is float width)
            {
                float side = Mathf.Abs(Vector3.Dot(position - centre, across));
                if (side <= width * 0.5f + ExitSide)
                    return false;
                Plugin.Log.LogInfo("Pulled " + (side - width * 0.5f).ToString("0.00") + " m past the side of the ladder; letting go.");
                return true;
            }
            return Mathf.Abs(Vector3.Dot(from, across)) > ExitDepth + ExitSide;
        }

        // Lets go of the ladder: the game's ExitLadder hands back to normal movement, so you
        // drop onto whatever is under you.
        static bool Exit()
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
            MountHeld[0] = true;
            MountHeld[1] = true;
            _hand = -1;
            _climbing = null;
            _driven = Vector3.zero;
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
