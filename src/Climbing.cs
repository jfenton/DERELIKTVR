using System;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace DereliktVR
{
    // Ladders, VR style: grab with either grip and pull. Hand-over-hand works, since the
    // hand that grabbed most recently is the one that moves you. Pulling down climbs up
    // and pushing up climbs down. The hand's speed becomes the game's own climb input
    // (forward/back on the movement vector), so the ladder's limits, sounds and exits
    // stay the game's. Climbing has a fixed top speed in the game; the hand-to-input scale
    // is measured from how fast the body actually moves at full input.
    static class Climbing
    {
        const float InitialSpeed = 1.5f;
        const float Smoothing = 0.06f;

        static Type _playerType;
        static MemberRef _currentField;
        static MemberRef _climbingField;
        static bool _resolved;
        static bool _loggedMissing;
        static bool _loggedClimb;

        static readonly bool[] Held = new bool[2];
        static int _hand = -1;
        static float _handY;
        static float _input;

        // Climb speed of the body at full input, up and down, learnt while climbing.
        static float _speedUp = InitialSpeed;
        static float _speedDown = InitialSpeed;
        static float _bodyY;
        static float _lastInput;
        static bool _bodySeeded;

        // On a ladder this frame.
        public static bool Active { get; private set; }

        // True while on a ladder; input is then the movement vector to send instead of the
        // stick's walking vector.
        public static bool Update(object player, Transform body, OpenXr.ControllerHand left, OpenXr.ControllerHand right, Vector2 moveStick, out Vector2 input)
        {
            input = Vector2.zero;
            bool onLadder = OnLadder(player);
            if (!onLadder)
            {
                if (Active)
                    Reset();
                Active = false;
                return false;
            }

            if (!Active)
                Reset();
            Active = true;

            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            Learn(body, dt);

            // Most recent grab wins; letting go of it falls back to a hand still holding on.
            Grab(0, left);
            Grab(1, right);
            if (_hand >= 0 && !Held[_hand])
            {
                _hand = Held[1 - _hand] ? 1 - _hand : -1;
                if (_hand >= 0)
                    _handY = (_hand == 0 ? left : right).GripPosition.y;
            }

            float target;
            if (_hand >= 0)
            {
                OpenXr.ControllerHand hand = _hand == 0 ? left : right;
                if (!hand.GripValid)
                {
                    target = 0f;
                }
                else
                {
                    // Raw tracking space: the hand's motion relative to the room, whatever the
                    // body is doing.
                    float velocity = (_handY - hand.GripPosition.y) / dt;
                    _handY = hand.GripPosition.y;
                    target = Mathf.Clamp(velocity / (velocity >= 0f ? _speedUp : _speedDown), -1f, 1f);
                }
            }
            else
            {
                // Not holding on: the stick still climbs, straight up and down the ladder.
                target = Mathf.Abs(moveStick.y) > 0.15f ? moveStick.y : 0f;
            }

            float k = 1f - Mathf.Exp(-dt / Smoothing);
            _input = Mathf.Lerp(_input, target, k);
            if (Mathf.Abs(_input) < 0.02f && target == 0f)
                _input = 0f;
            _lastInput = _input;
            input = new Vector2(0f, _input);

            if (!_loggedClimb && _hand >= 0 && Mathf.Abs(_input) > 0.3f)
            {
                _loggedClimb = true;
                Plugin.Log.LogInfo("Grip climbing is driving the ladder.");
            }

            return true;
        }

        static void Grab(int index, OpenXr.ControllerHand hand)
        {
            bool held = hand.SqueezeHeld && hand.GripValid;
            if (held && !Held[index])
            {
                _hand = index;
                _handY = hand.GripPosition.y;
                OpenXr.OpenXrControllers.Pulse(index, 0.03f, 0.35f);
            }

            Held[index] = held;
        }

        // Body speed at (near) full input refines the hand-to-input scale.
        static void Learn(Transform body, float dt)
        {
            if (body == null)
                return;
            float y = body.position.y;
            if (_bodySeeded && Mathf.Abs(_lastInput) > 0.9f)
            {
                float speed = Mathf.Abs(y - _bodyY) / dt / Mathf.Abs(_lastInput);
                if (speed > 0.3f && speed < 6f)
                {
                    if (_lastInput > 0f)
                        _speedUp = Mathf.Lerp(_speedUp, speed, 0.1f);
                    else
                        _speedDown = Mathf.Lerp(_speedDown, speed, 0.1f);
                }
            }

            _bodyY = y;
            _bodySeeded = true;
        }

        static void Reset()
        {
            _hand = -1;
            _input = 0f;
            _lastInput = 0f;
            _bodySeeded = false;
            Held[0] = false;
            Held[1] = false;
        }

        static bool OnLadder(object player)
        {
            if (player == null)
                return false;
            if (!_resolved)
            {
                _resolved = true;
                _playerType = Il2.FindType("Player.PlayerController");
                _currentField = Il2.Field(_playerType, "_currentPlayerMovement");
                _climbingField = Il2.Field(_playerType, "_playerMovementClimbing");
            }

            if (_currentField == null || _climbingField == null)
            {
                if (!_loggedMissing)
                {
                    _loggedMissing = true;
                    Plugin.Log.LogWarning("PlayerController climbing fields were not found. Grip climbing is disabled.");
                }

                return false;
            }

            try
            {
                return _currentField.GetValue(player) is Il2CppObjectBase current && _climbingField.GetValue(player) is Il2CppObjectBase climbing
                    && current.Pointer != IntPtr.Zero && current.Pointer == climbing.Pointer;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
