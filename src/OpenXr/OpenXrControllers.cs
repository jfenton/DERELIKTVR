using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace DereliktVR.OpenXr
{
    public struct ControllerHand
    {
        public bool GripValid;
        public Vector3 GripPosition;
        public Quaternion GripRotation;
        public bool AimValid;
        public Vector3 AimPosition;
        public Quaternion AimRotation;
        public bool SqueezeHeld;
        public bool FirePressed;
        public bool FireReleased;
        // Level, not an edge: ConsumeEdges cannot clear it, so the menu pointer can read it.
        public bool TriggerHeld;
        public bool AimPressed;
        public bool AimReleased;
        public bool ReloadPressed;
        public bool ReloadHeld;
        public bool WeaponPressed;
        public bool WeaponHeld;
        public bool StickNext;
        public bool StickPrevious;
        public Vector2 Stick;
        public bool UseHeld;
        public bool CrouchHeld;
        public bool JumpHeld;
        public bool SprintHeld;
        public bool OptionsHeld;
    }

    // Action set on the same OpenXR session as head tracking. Polling stays on the
    // OpenXR thread. Poses published here are raw Unity space, before the body transform.
    public static class OpenXrControllers
    {
        const float SqueezePress = 0.5f;
        const float SqueezeRelease = 0.3f;
        const float StickThreshold = 0.6f;
        const float HapticFrequency = 250f;

        struct HapticPulse
        {
            public int Hand;
            public long Duration;
            public float Amplitude;
        }

        sealed class Tracker
        {
            public bool TriggerHeld;
            public bool ClickHeld;
            public bool AimHeld;
            public bool SqueezeClickHeld;
            public bool ReloadHeld;
            public bool WeaponHeld;
            public bool StickSeeded;
            public float StickX;
        }

        static readonly object Gate = new object();
        static readonly Tracker LeftTracker = new Tracker();
        static readonly Tracker RightTracker = new Tracker();
        static readonly Queue<HapticPulse> Pulses = new Queue<HapticPulse>();
        static Action<string> _log = _ => { };
        static ControllerHand _left;
        static ControllerHand _right;
        static bool _attached;
        static bool _loggedPose;
        static bool _loggedSync;
        static float _triggerPress = 0.7f;
        static float _triggerRelease = 0.3f;

        static ulong _instance;
        static ulong _actionSet;
        static ulong _trigger;
        static ulong _triggerClick;
        static ulong _squeeze;
        static ulong _squeezeClick;
        static ulong _reload;
        static ulong _weapon;
        static ulong _use;
        static ulong _crouch;
        static ulong _jump;
        static ulong _sprint;
        static ulong _options;
        static ulong _stick;
        static ulong _grip;
        static ulong _aim;
        static ulong _haptic;
        static ulong _leftPath;
        static ulong _rightPath;
        static ulong _leftGripSpace;
        static ulong _rightGripSpace;
        static ulong _leftAimSpace;
        static ulong _rightAimSpace;
        static IntPtr _subactionPaths;
        static IntPtr _activeSet;

        public static bool IsAttached => _attached;

        public static void SetThresholds(float press, float release)
        {
            if (press < 0.05f)
                press = 0.05f;
            if (release < 0f)
                release = 0f;
            if (release >= press)
                release = press * 0.5f;
            _triggerPress = press;
            _triggerRelease = release;
        }

        public static void Create(ulong instance, Action<string> log)
        {
            _log = log ?? (_ => { });
            _instance = instance;
            try
            {
                if (!Path(instance, "/user/hand/left", out _leftPath) || !Path(instance, "/user/hand/right", out _rightPath))
                    return;

                _subactionPaths = Marshal.AllocHGlobal(16);
                Marshal.WriteInt64(_subactionPaths, 0, unchecked((long)_leftPath));
                Marshal.WriteInt64(_subactionPaths, 8, unchecked((long)_rightPath));

                var setInfo = new OpenXrBindings.XrActionSetCreateInfo
                {
                    Type = OpenXrBindings.XrStructureType.ActionSetCreateInfo,
                    ActionSetName = "derelikt",
                    LocalizedActionSetName = "DERELIKT",
                    Priority = 1
                };
                if (!Ok(OpenXrBindings.xrCreateActionSet(instance, ref setInfo, out _actionSet), "xrCreateActionSet"))
                    return;

                if (!MakeAction("trigger", "Trigger", OpenXrBindings.XrActionType.FloatInput, out _trigger))
                    return;
                if (!MakeAction("trigger_click", "Trigger Click", OpenXrBindings.XrActionType.BooleanInput, out _triggerClick))
                    return;
                if (!MakeAction("squeeze", "Squeeze", OpenXrBindings.XrActionType.FloatInput, out _squeeze))
                    return;
                if (!MakeAction("squeeze_click", "Squeeze Click", OpenXrBindings.XrActionType.BooleanInput, out _squeezeClick))
                    return;
                if (!MakeAction("reload", "Reload", OpenXrBindings.XrActionType.BooleanInput, out _reload))
                    return;
                if (!MakeAction("weapon", "Weapon", OpenXrBindings.XrActionType.BooleanInput, out _weapon))
                    return;
                if (!MakeAction("use", "Use", OpenXrBindings.XrActionType.BooleanInput, out _use))
                    return;
                if (!MakeAction("crouch", "Crouch", OpenXrBindings.XrActionType.BooleanInput, out _crouch))
                    return;
                if (!MakeAction("jump", "Jump", OpenXrBindings.XrActionType.BooleanInput, out _jump))
                    return;
                if (!MakeAction("sprint", "Sprint", OpenXrBindings.XrActionType.BooleanInput, out _sprint))
                    return;
                if (!MakeAction("options", "VR Options", OpenXrBindings.XrActionType.BooleanInput, out _options))
                    return;
                if (!MakeAction("stick", "Stick", OpenXrBindings.XrActionType.Vector2fInput, out _stick))
                    return;
                if (!MakeAction("grip_pose", "Grip", OpenXrBindings.XrActionType.PoseInput, out _grip))
                    return;
                if (!MakeAction("aim_pose", "Aim", OpenXrBindings.XrActionType.PoseInput, out _aim))
                    return;
                if (!MakeAction("haptic", "Haptic", OpenXrBindings.XrActionType.VibrationOutput, out _haptic))
                    return;

                SuggestAll(instance);
                _log("OpenXR controller actions created.");
            }
            catch (Exception ex)
            {
                _log("Controller actions were not created: " + ex.Message);
                DestroyActions();
            }
        }

        public static void Attach(ulong session, Action<string> log)
        {
            if (log != null)
                _log = log;
            if (_actionSet == 0 || session == 0)
                return;

            IntPtr sets = IntPtr.Zero;
            try
            {
                sets = Marshal.AllocHGlobal(8);
                Marshal.WriteInt64(sets, unchecked((long)_actionSet));
                var attach = new OpenXrBindings.XrSessionActionSetsAttachInfo
                {
                    Type = OpenXrBindings.XrStructureType.SessionActionSetsAttachInfo,
                    CountActionSets = 1,
                    ActionSets = sets
                };
                int result = OpenXrBindings.xrAttachSessionActionSets(session, ref attach);
                if (result != OpenXrBindings.XR_SUCCESS)
                {
                    _log("xrAttachSessionActionSets failed: " + Name(result) + ". Head tracking will continue without controllers.");
                    return;
                }

                _leftGripSpace = MakeSpace(session, _grip, _leftPath, "left grip");
                _rightGripSpace = MakeSpace(session, _grip, _rightPath, "right grip");
                _leftAimSpace = MakeSpace(session, _aim, _leftPath, "left aim");
                _rightAimSpace = MakeSpace(session, _aim, _rightPath, "right aim");

                _activeSet = Marshal.AllocHGlobal(Marshal.SizeOf<OpenXrBindings.XrActiveActionSet>());
                var active = new OpenXrBindings.XrActiveActionSet
                {
                    ActionSet = _actionSet,
                    SubactionPath = 0
                };
                Marshal.StructureToPtr(active, _activeSet, false);
                _attached = _leftGripSpace != 0 || _rightGripSpace != 0;
                _log("OpenXR controller actions attached.");
            }
            catch (Exception ex)
            {
                _log("Controller attach failed: " + ex.Message + ". Head tracking will continue.");
            }
            finally
            {
                if (sets != IntPtr.Zero)
                    Marshal.FreeHGlobal(sets);
            }
        }

        public static void Sync(ulong session, long displayTime, ulong localSpace)
        {
            if (!_attached || session == 0 || localSpace == 0)
                return;

            try
            {
                var sync = new OpenXrBindings.XrActionsSyncInfo
                {
                    Type = OpenXrBindings.XrStructureType.ActionsSyncInfo,
                    CountActiveActionSets = 1,
                    ActiveActionSets = _activeSet
                };
                int result = OpenXrBindings.xrSyncActions(session, ref sync);
                if (result != OpenXrBindings.XR_SUCCESS && result != OpenXrBindings.XR_SESSION_NOT_FOCUSED)
                {
                    if (!_loggedSync)
                    {
                        _loggedSync = true;
                        _log("xrSyncActions returned " + Name(result) + ".");
                    }

                    if (result < 0)
                        return;
                }

                ControllerHand left = ReadHand(session, displayTime, localSpace, _leftPath, _leftGripSpace, _leftAimSpace, LeftTracker);
                ControllerHand right = ReadHand(session, displayTime, localSpace, _rightPath, _rightGripSpace, _rightAimSpace, RightTracker);
                lock (Gate)
                {
                    Merge(ref _left, left);
                    Merge(ref _right, right);
                }

                if (!_loggedPose && (left.GripValid || right.GripValid))
                {
                    _loggedPose = true;
                    _log("Controller pose valid.");
                }

                ApplyPulses(session);
            }
            catch (Exception ex)
            {
                if (!_loggedSync)
                {
                    _loggedSync = true;
                    _log("Controller sync failed: " + ex.Message);
                }
            }
        }

        public static bool TryRead(out ControllerHand left, out ControllerHand right)
        {
            lock (Gate)
            {
                left = _left;
                right = _right;
                return _attached;
            }
        }

        public static void ConsumeEdges()
        {
            lock (Gate)
            {
                ClearEdges(ref _left);
                ClearEdges(ref _right);
            }
        }

        public static void Pulse(int hand, float durationSeconds, float amplitude)
        {
            if (!_attached || _haptic == 0 || amplitude <= 0f)
                return;
            if (amplitude > 1f)
                amplitude = 1f;

            long duration;
            if (durationSeconds <= 0f)
                duration = -1;
            else
            {
                double nanoseconds = durationSeconds * 1000000000.0;
                duration = nanoseconds >= long.MaxValue ? long.MaxValue : (long)nanoseconds;
            }

            lock (Gate)
            {
                while (Pulses.Count >= 8)
                    Pulses.Dequeue();
                Pulses.Enqueue(new HapticPulse { Hand = hand, Duration = duration, Amplitude = amplitude });
            }
        }

        public static void DestroySpaces()
        {
            _attached = false;
            DestroySpace(ref _leftGripSpace);
            DestroySpace(ref _rightGripSpace);
            DestroySpace(ref _leftAimSpace);
            DestroySpace(ref _rightAimSpace);
            if (_activeSet != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_activeSet);
                _activeSet = IntPtr.Zero;
            }

            ClearPublished();
        }

        public static void DestroyActions()
        {
            _attached = false;
            if (_actionSet != 0)
            {
                OpenXrBindings.xrDestroyActionSet(_actionSet);
                _actionSet = 0;
            }

            _trigger = _triggerClick = _squeeze = _squeezeClick = 0;
            _reload = _weapon = _stick = _grip = _aim = _haptic = 0;
            _use = _crouch = _jump = _sprint = _options = 0;
            if (_subactionPaths != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_subactionPaths);
                _subactionPaths = IntPtr.Zero;
            }

            ClearPublished();
        }

        public static void ClearPublished()
        {
            lock (Gate)
            {
                _left = default;
                _right = default;
                Pulses.Clear();
            }
        }

        static void Merge(ref ControllerHand published, ControllerHand sample)
        {
            sample.FirePressed |= published.FirePressed;
            sample.FireReleased |= published.FireReleased;
            sample.AimPressed |= published.AimPressed;
            sample.AimReleased |= published.AimReleased;
            sample.ReloadPressed |= published.ReloadPressed;
            sample.WeaponPressed |= published.WeaponPressed;
            sample.StickNext |= published.StickNext;
            sample.StickPrevious |= published.StickPrevious;
            published = sample;
        }

        static void ClearEdges(ref ControllerHand hand)
        {
            hand.FirePressed = false;
            hand.FireReleased = false;
            hand.AimPressed = false;
            hand.AimReleased = false;
            hand.ReloadPressed = false;
            hand.WeaponPressed = false;
            hand.StickNext = false;
            hand.StickPrevious = false;
        }

        static ControllerHand ReadHand(ulong session, long displayTime, ulong localSpace, ulong handPath, ulong gripSpace, ulong aimSpace, Tracker tracker)
        {
            var hand = new ControllerHand();

            // Left-handed: the face buttons and stick clicks mirror with the hands. Each
            // controller reads its partner's actions (X <-> A, Y <-> B, stick clicks), so
            // reload and weapon switching move to the right (support) hand and jump, use and
            // crouch to the left (gun) hand.
            bool mirror = Plugin.SwapHands != null && Plugin.SwapHands.Value;
            ulong reloadAction = mirror ? _jump : _reload;
            ulong weaponAction = mirror ? _use : _weapon;
            ulong useAction = mirror ? _weapon : _use;
            ulong jumpAction = mirror ? _reload : _jump;
            ulong crouchAction = mirror ? _sprint : _crouch;
            ulong sprintAction = mirror ? _crouch : _sprint;
            bool triggerActive;
            float trigger = ReadFloat(session, _trigger, handPath, out triggerActive);
            bool clickActive;
            bool click = ReadBool(session, _triggerClick, handPath, out clickActive);
            if (triggerActive)
                Level(ref tracker.TriggerHeld, trigger >= _triggerPress, trigger <= _triggerRelease, ref hand.FirePressed, ref hand.FireReleased);
            else if (clickActive)
                Click(ref tracker.ClickHeld, click, ref hand.FirePressed, ref hand.FireReleased);
            hand.TriggerHeld = triggerActive ? tracker.TriggerHeld : clickActive && tracker.ClickHeld;

            bool squeezeActive;
            float squeeze = ReadFloat(session, _squeeze, handPath, out squeezeActive);
            bool squeezeClickActive;
            bool squeezeClick = ReadBool(session, _squeezeClick, handPath, out squeezeClickActive);
            if (squeezeActive)
            {
                Level(ref tracker.AimHeld, squeeze >= SqueezePress, squeeze <= SqueezeRelease, ref hand.AimPressed, ref hand.AimReleased);
                hand.SqueezeHeld = tracker.AimHeld;
            }
            else if (squeezeClickActive)
            {
                Click(ref tracker.SqueezeClickHeld, squeezeClick, ref hand.AimPressed, ref hand.AimReleased);
                hand.SqueezeHeld = tracker.SqueezeClickHeld;
            }

            bool reloadActive;
            bool reload = ReadBool(session, reloadAction, handPath, out reloadActive);
            if (reloadActive)
                Rising(ref tracker.ReloadHeld, reload, ref hand.ReloadPressed);
            hand.ReloadHeld = reloadActive && tracker.ReloadHeld;

            bool weaponActive;
            bool weapon = ReadBool(session, weaponAction, handPath, out weaponActive);
            if (weaponActive)
                Rising(ref tracker.WeaponHeld, weapon, ref hand.WeaponPressed);
            hand.WeaponHeld = weaponActive && tracker.WeaponHeld;

            // Held levels, not edges: Locomotion edge-detects these on the Unity side, so
            // they do not depend on ConsumeEdges running after the weapon code.
            bool useActive;
            hand.UseHeld = ReadBool(session, useAction, handPath, out useActive) && useActive;
            bool crouchActive;
            hand.CrouchHeld = ReadBool(session, crouchAction, handPath, out crouchActive) && crouchActive;
            bool jumpActive;
            hand.JumpHeld = ReadBool(session, jumpAction, handPath, out jumpActive) && jumpActive;
            bool sprintActive;
            hand.SprintHeld = ReadBool(session, sprintAction, handPath, out sprintActive) && sprintActive;
            bool optionsActive;
            hand.OptionsHeld = ReadBool(session, _options, handPath, out optionsActive) && optionsActive;

            bool stickActive;
            OpenXrBindings.XrVector2f stick = ReadStick(session, handPath, out stickActive);
            if (stickActive)
            {
                hand.Stick = new Vector2(stick.X, stick.Y);

                // Weapon flicks use the vertical axis: horizontal is strafe on one stick and
                // turn on the other. StickX holds the last vertical value.
                if (!tracker.StickSeeded)
                {
                    tracker.StickSeeded = true;
                    tracker.StickX = stick.Y;
                }
                else
                {
                    bool inside = tracker.StickX <= StickThreshold && tracker.StickX >= -StickThreshold;
                    if (inside && stick.Y > StickThreshold)
                        hand.StickNext = true;
                    else if (inside && stick.Y < -StickThreshold)
                        hand.StickPrevious = true;
                    tracker.StickX = stick.Y;
                }
            }

            Locate(gripSpace, localSpace, displayTime, out hand.GripValid, out hand.GripPosition, out hand.GripRotation);
            Locate(aimSpace, localSpace, displayTime, out hand.AimValid, out hand.AimPosition, out hand.AimRotation);
            if (!PoseActive(session, _grip, handPath))
                hand.GripValid = false;
            if (!PoseActive(session, _aim, handPath))
                hand.AimValid = false;
            return hand;
        }

        static void Level(ref bool held, bool press, bool release, ref bool pressedEdge, ref bool releasedEdge)
        {
            if (!held && press)
            {
                held = true;
                pressedEdge = true;
            }
            else if (held && release)
            {
                held = false;
                releasedEdge = true;
            }
        }

        static void Click(ref bool held, bool down, ref bool pressedEdge, ref bool releasedEdge)
        {
            if (down && !held)
            {
                held = true;
                pressedEdge = true;
            }
            else if (!down && held)
            {
                held = false;
                releasedEdge = true;
            }
        }

        static void Rising(ref bool held, bool down, ref bool pressedEdge)
        {
            if (down && !held)
                pressedEdge = true;
            held = down;
        }

        static float ReadFloat(ulong session, ulong action, ulong handPath, out bool active)
        {
            active = false;
            var info = new OpenXrBindings.XrActionStateGetInfo
            {
                Type = OpenXrBindings.XrStructureType.ActionStateGetInfo,
                Action = action,
                SubactionPath = handPath
            };
            var state = new OpenXrBindings.XrActionStateFloat { Type = OpenXrBindings.XrStructureType.ActionStateFloat };
            if (OpenXrBindings.xrGetActionStateFloat(session, ref info, ref state) != OpenXrBindings.XR_SUCCESS)
                return 0f;
            active = state.IsActive != 0;
            return state.CurrentState;
        }

        static bool ReadBool(ulong session, ulong action, ulong handPath, out bool active)
        {
            active = false;
            var info = new OpenXrBindings.XrActionStateGetInfo
            {
                Type = OpenXrBindings.XrStructureType.ActionStateGetInfo,
                Action = action,
                SubactionPath = handPath
            };
            var state = new OpenXrBindings.XrActionStateBoolean { Type = OpenXrBindings.XrStructureType.ActionStateBoolean };
            if (OpenXrBindings.xrGetActionStateBoolean(session, ref info, ref state) != OpenXrBindings.XR_SUCCESS)
                return false;
            active = state.IsActive != 0;
            return state.CurrentState != 0;
        }

        static OpenXrBindings.XrVector2f ReadStick(ulong session, ulong handPath, out bool active)
        {
            active = false;
            var info = new OpenXrBindings.XrActionStateGetInfo
            {
                Type = OpenXrBindings.XrStructureType.ActionStateGetInfo,
                Action = _stick,
                SubactionPath = handPath
            };
            var state = new OpenXrBindings.XrActionStateVector2f { Type = OpenXrBindings.XrStructureType.ActionStateVector2f };
            if (OpenXrBindings.xrGetActionStateVector2f(session, ref info, ref state) != OpenXrBindings.XR_SUCCESS)
                return default;
            active = state.IsActive != 0;
            return state.CurrentState;
        }

        static bool PoseActive(ulong session, ulong action, ulong handPath)
        {
            var info = new OpenXrBindings.XrActionStateGetInfo
            {
                Type = OpenXrBindings.XrStructureType.ActionStateGetInfo,
                Action = action,
                SubactionPath = handPath
            };
            var state = new OpenXrBindings.XrActionStatePose { Type = OpenXrBindings.XrStructureType.ActionStatePose };
            if (OpenXrBindings.xrGetActionStatePose(session, ref info, ref state) != OpenXrBindings.XR_SUCCESS)
                return false;
            return state.IsActive != 0;
        }

        static void Locate(ulong space, ulong localSpace, long displayTime, out bool valid, out Vector3 position, out Quaternion rotation)
        {
            valid = false;
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (space == 0)
                return;

            var location = new OpenXrBindings.XrSpaceLocation { Type = OpenXrBindings.XrStructureType.SpaceLocation };
            int result = OpenXrBindings.xrLocateSpace(space, localSpace, displayTime, ref location);
            if (result != OpenXrBindings.XR_SUCCESS)
                return;

            bool orientation = (location.LocationFlags & OpenXrBindings.XR_SPACE_LOCATION_ORIENTATION_VALID_BIT) != 0;
            bool positionValid = (location.LocationFlags & OpenXrBindings.XR_SPACE_LOCATION_POSITION_VALID_BIT) != 0;
            if (!orientation || !positionValid)
                return;

            OpenXrBindings.XrQuaternionf quaternion = location.Pose.Orientation;
            OpenXrBindings.XrVector3f vector = location.Pose.Position;
            rotation = new Quaternion(quaternion.X, quaternion.Y, -quaternion.Z, -quaternion.W);
            position = new Vector3(vector.X, vector.Y, -vector.Z);
            valid = true;
        }

        static void ApplyPulses(ulong session)
        {
            HapticPulse[] pending;
            lock (Gate)
            {
                if (Pulses.Count == 0)
                    return;
                pending = Pulses.ToArray();
                Pulses.Clear();
            }

            for (int i = 0; i < pending.Length; i++)
            {
                ulong path = pending[i].Hand == 0 ? _leftPath : _rightPath;
                var info = new OpenXrBindings.XrHapticActionInfo
                {
                    Type = OpenXrBindings.XrStructureType.HapticActionInfo,
                    Action = _haptic,
                    SubactionPath = path
                };
                var vibration = new OpenXrBindings.XrHapticVibration
                {
                    Type = OpenXrBindings.XrStructureType.HapticVibration,
                    Duration = pending[i].Duration,
                    Frequency = HapticFrequency,
                    Amplitude = pending[i].Amplitude
                };
                int result = OpenXrBindings.xrApplyHapticFeedback(session, ref info, ref vibration);
                if (result != OpenXrBindings.XR_SUCCESS && result != OpenXrBindings.XR_SESSION_NOT_FOCUSED && !_loggedSync)
                {
                    _loggedSync = true;
                    _log("xrApplyHapticFeedback returned " + Name(result) + ".");
                }
            }
        }

        static void SuggestAll(ulong instance)
        {
            Suggest(instance, "/interaction_profiles/oculus/touch_controller", TouchBindings());
            Suggest(instance, "/interaction_profiles/valve/index_controller", IndexBindings());
            Suggest(instance, "/interaction_profiles/microsoft/motion_controller", WmrBindings());
            Suggest(instance, "/interaction_profiles/khr/simple_controller", SimpleBindings());
        }

        static List<KeyValuePair<ulong, string>> TouchBindings()
        {
            var list = new List<KeyValuePair<ulong, string>>();
            HandFloats(list, "left");
            list.Add(Pair(_reload, "/user/hand/left/input/x/click"));
            list.Add(Pair(_weapon, "/user/hand/left/input/y/click"));
            list.Add(Pair(_sprint, "/user/hand/left/input/thumbstick/click"));
            list.Add(Pair(_options, "/user/hand/left/input/menu/click"));
            HandFloats(list, "right");
            list.Add(Pair(_jump, "/user/hand/right/input/a/click"));
            list.Add(Pair(_use, "/user/hand/right/input/b/click"));
            list.Add(Pair(_crouch, "/user/hand/right/input/thumbstick/click"));
            return list;
        }

        static List<KeyValuePair<ulong, string>> IndexBindings()
        {
            var list = new List<KeyValuePair<ulong, string>>();
            foreach (string hand in new[] { "left", "right" })
            {
                HandFloats(list, hand);
                list.Add(Pair(hand == "right" ? _jump : _reload, "/user/hand/" + hand + "/input/a/click"));
                list.Add(Pair(hand == "right" ? _use : _weapon, "/user/hand/" + hand + "/input/b/click"));
            }

            list.Add(Pair(_crouch, "/user/hand/right/input/thumbstick/click"));
            list.Add(Pair(_sprint, "/user/hand/left/input/thumbstick/click"));

            return list;
        }

        static void HandFloats(List<KeyValuePair<ulong, string>> list, string hand)
        {
            string root = "/user/hand/" + hand;
            list.Add(Pair(_trigger, root + "/input/trigger/value"));
            list.Add(Pair(_squeeze, root + "/input/squeeze/value"));
            list.Add(Pair(_stick, root + "/input/thumbstick"));
            list.Add(Pair(_grip, root + "/input/grip/pose"));
            list.Add(Pair(_aim, root + "/input/aim/pose"));
            list.Add(Pair(_haptic, root + "/output/haptic"));
        }

        static List<KeyValuePair<ulong, string>> WmrBindings()
        {
            var list = new List<KeyValuePair<ulong, string>>();
            foreach (string hand in new[] { "left", "right" })
            {
                string root = "/user/hand/" + hand;
                list.Add(Pair(_trigger, root + "/input/trigger/value"));
                list.Add(Pair(_squeezeClick, root + "/input/squeeze/click"));
                list.Add(Pair(_stick, root + "/input/thumbstick"));
                list.Add(Pair(hand == "right" ? _crouch : _sprint, root + "/input/thumbstick/click"));
                list.Add(Pair(hand == "right" ? _use : _reload, root + "/input/menu/click"));
                list.Add(Pair(hand == "right" ? _jump : _weapon, root + "/input/trackpad/click"));
                list.Add(Pair(_grip, root + "/input/grip/pose"));
                list.Add(Pair(_aim, root + "/input/aim/pose"));
                list.Add(Pair(_haptic, root + "/output/haptic"));
            }

            return list;
        }

        static List<KeyValuePair<ulong, string>> SimpleBindings()
        {
            var list = new List<KeyValuePair<ulong, string>>();
            foreach (string hand in new[] { "left", "right" })
            {
                string root = "/user/hand/" + hand;
                list.Add(Pair(_triggerClick, root + "/input/select/click"));
                list.Add(Pair(_reload, root + "/input/menu/click"));
                list.Add(Pair(_grip, root + "/input/grip/pose"));
                list.Add(Pair(_aim, root + "/input/aim/pose"));
                list.Add(Pair(_haptic, root + "/output/haptic"));
            }

            return list;
        }

        static KeyValuePair<ulong, string> Pair(ulong action, string path)
        {
            return new KeyValuePair<ulong, string>(action, path);
        }

        static void Suggest(ulong instance, string profile, List<KeyValuePair<ulong, string>> bindings)
        {
            ulong profilePath;
            if (!Path(instance, profile, out profilePath))
                return;

            var resolved = new List<OpenXrBindings.XrActionSuggestedBinding>();
            for (int i = 0; i < bindings.Count; i++)
            {
                ulong binding;
                if (!Path(instance, bindings[i].Value, out binding))
                    continue;
                resolved.Add(new OpenXrBindings.XrActionSuggestedBinding
                {
                    Action = bindings[i].Key,
                    Binding = binding
                });
            }

            if (resolved.Count == 0)
                return;

            int size = Marshal.SizeOf<OpenXrBindings.XrActionSuggestedBinding>();
            IntPtr array = Marshal.AllocHGlobal(size * resolved.Count);
            try
            {
                for (int i = 0; i < resolved.Count; i++)
                    Marshal.StructureToPtr(resolved[i], array + (i * size), false);

                var suggested = new OpenXrBindings.XrInteractionProfileSuggestedBinding
                {
                    Type = OpenXrBindings.XrStructureType.InteractionProfileSuggestedBinding,
                    InteractionProfile = profilePath,
                    CountSuggestedBindings = (uint)resolved.Count,
                    SuggestedBindings = array
                };
                int result = OpenXrBindings.xrSuggestInteractionProfileBindings(instance, ref suggested);
                if (result == OpenXrBindings.XR_SUCCESS)
                    _log("Suggested " + profile + ".");
                else
                    _log("xrSuggestInteractionProfileBindings " + profile + " failed: " + Name(result) + ".");
            }
            finally
            {
                Marshal.FreeHGlobal(array);
            }
        }

        static bool MakeAction(string name, string localized, OpenXrBindings.XrActionType type, out ulong action)
        {
            var info = new OpenXrBindings.XrActionCreateInfo
            {
                Type = OpenXrBindings.XrStructureType.ActionCreateInfo,
                ActionName = name,
                ActionType = type,
                CountSubactionPaths = 2,
                SubactionPaths = _subactionPaths,
                LocalizedActionName = localized
            };
            return Ok(OpenXrBindings.xrCreateAction(_actionSet, ref info, out action), "xrCreateAction(" + name + ")");
        }

        static ulong MakeSpace(ulong session, ulong action, ulong subaction, string label)
        {
            var info = new OpenXrBindings.XrActionSpaceCreateInfo
            {
                Type = OpenXrBindings.XrStructureType.ActionSpaceCreateInfo,
                Action = action,
                SubactionPath = subaction,
                PoseInActionSpace = new OpenXrBindings.XrPosef
                {
                    Orientation = new OpenXrBindings.XrQuaternionf { W = 1f }
                }
            };
            ulong space;
            int result = OpenXrBindings.xrCreateActionSpace(session, ref info, out space);
            if (result != OpenXrBindings.XR_SUCCESS)
            {
                _log("xrCreateActionSpace " + label + " failed: " + Name(result) + ".");
                return 0;
            }

            return space;
        }

        static bool Path(ulong instance, string text, out ulong path)
        {
            int result = OpenXrBindings.xrStringToPath(instance, text, out path);
            if (result == OpenXrBindings.XR_SUCCESS)
                return true;
            path = 0;
            _log("xrStringToPath " + text + " failed: " + Name(result) + ".");
            return false;
        }

        static bool Ok(int result, string action)
        {
            if (result == OpenXrBindings.XR_SUCCESS)
                return true;
            _log(action + " failed: " + Name(result) + ". Head tracking will continue without controllers.");
            DestroyActions();
            return false;
        }

        static void DestroySpace(ref ulong space)
        {
            if (space == 0)
                return;
            OpenXrBindings.xrDestroySpace(space);
            space = 0;
        }

        static string Name(int result)
        {
            if (_instance == 0)
                return OpenXrBindings.ResultFallback(result);

            IntPtr buffer = Marshal.AllocHGlobal(OpenXrBindings.XR_MAX_RESULT_STRING_SIZE);
            try
            {
                if (OpenXrBindings.xrResultToString(_instance, result, buffer) == OpenXrBindings.XR_SUCCESS)
                {
                    string text = Marshal.PtrToStringAnsi(buffer);
                    if (!string.IsNullOrEmpty(text))
                        return text;
                }
            }
            catch (DllNotFoundException)
            {
                return OpenXrBindings.ResultFallback(result);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return OpenXrBindings.ResultFallback(result);
        }
    }
}
