using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    static class HeadPosePatch
    {
        static readonly object Gate = new object();
        static bool _resolved;
        static bool _loggedApply;
        static bool _loggedResolveFailure;
        static MemberRef _cameraField;
        static MemberRef _rootField;
        static MemberRef _deadField;
        static MemberRef _weaponCameraField;
        static MemberRef _characterField;
        static MemberRef _movementField;
        static PropertyInfo _pausedProperty;
        static PropertyInfo _statusProperty;
        static PropertyInfo _cinematicProperty;
        static Type _weaponsType;

        static bool _rotationApplied;
        static Quaternion _cleanRotation = Quaternion.identity;
        static bool _fpsBaseCaptured;
        static Vector3 _fpsBasePosition;
        static bool _weaponBaseCaptured;
        static Vector3 _weaponBasePosition;
        static bool _recenterCaptured;
        static Quaternion _recenterRotation = Quaternion.identity;
        static Vector3 _recenterPosition;
        // Horizontal tracked movement (tracking space, meters) already handed to the body as
        // a character move, so the camera only keeps the part the body has not followed.
        static Vector3 _consumed;

        public static void Apply(Harmony harmony)
        {
            Type controller = Il2.FindType("Player.PlayerController");
            if (controller == null)
            {
                Plugin.Log.LogError("Player.PlayerController was not found. Head tracking will not attach.");
                return;
            }

            MethodInfo lateUpdate = AccessTools.Method(controller, "LateUpdate");
            if (lateUpdate == null)
            {
                Plugin.Log.LogError("Player.PlayerController.LateUpdate was not found.");
                return;
            }

            harmony.Patch(lateUpdate,
                prefix: new HarmonyMethod(typeof(HeadPosePatch), nameof(Prefix)),
                postfix: new HarmonyMethod(typeof(HeadPosePatch), nameof(Postfix)));
            Plugin.Log.LogInfo("Patched Player.PlayerController.LateUpdate.");

            MethodInfo move = AccessTools.Method(typeof(CharacterController), nameof(CharacterController.Move), new[] { typeof(Vector3) });
            try
            {
                harmony.Patch(move, prefix: new HarmonyMethod(typeof(HeadPosePatch), nameof(MovePrefix)));
                _movePatched = true;
                Plugin.Log.LogInfo("Patched CharacterController.Move for room-scale walking.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("CharacterController.Move could not be patched; room-scale walking is off: " + ex.Message);
            }
        }

        static bool _movePatched;
        static CharacterController _pendingCharacter;
        static Vector3 _pendingStep;
        static Vector3 _pendingWorld;

        // Adds the queued real-world step to the game's own move of the player, so collision,
        // grounding, gravity and fall damage all come from that single Move as usual.
        static void MovePrefix(CharacterController __instance, ref Vector3 motion)
        {
            lock (Gate)
            {
                if (_pendingCharacter == null || !ReferenceEquals(__instance, _pendingCharacter))
                    return;
                motion += _pendingWorld;
                _consumed += _pendingStep;
                _pendingCharacter = null;
            }
        }

        static volatile bool _recenterRequested;

        // F8, or the runtime's own recenter. In gameplay the request is applied in the
        // LateUpdate postfix with exactly the pose that frame renders with, so the head,
        // controllers and body all switch to the new centre together. Outside gameplay there
        // is no postfix, so it is applied straight away from the latest pose.
        public static void Recenter()
        {
            _recenterRequested = true;
            if (InGameplayNow())
                return;

            Quaternion rotation;
            Vector3 position;
            if (!OpenXr.OpenXrRuntime.TryGetRawPose(out rotation, out position))
            {
                Plugin.Log.LogInfo("Recenter ignored: headset pose is not valid yet.");
                return;
            }

            CaptureCenter(rotation, position);
            _recenterRequested = false;
            Plugin.Log.LogInfo("Headset recentered.");
        }

        static void CaptureCenter(Quaternion rotation, Vector3 position)
        {
            lock (Gate)
            {
                _recenterRotation = YawOnly(rotation);
                _recenterPosition = position;
                _recenterCaptured = true;
                _consumed = Vector3.zero;
                _pendingCharacter = null;
            }
        }

        // Recentering must only take heading. Capturing pitch and roll too made whatever
        // angle the head had at that moment the new "level", tilting the world all session.
        static Quaternion YawOnly(Quaternion rotation)
        {
            Vector3 forward = rotation * Vector3.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f)
            {
                forward = rotation * Vector3.up;
                forward.y = 0f;
            }

            return forward.sqrMagnitude < 1e-4f ? Quaternion.identity : Quaternion.LookRotation(forward.normalized, Vector3.up);
        }

        static bool _originValid;
        static Vector3 _originPosition;
        static Quaternion _originRotation = Quaternion.identity;
        static float _headYaw;

        // Heading of the headset relative to the body, for head-relative stick movement.
        public static float HeadYaw => _originValid ? _headYaw : 0f;
        // How far the head looks down (positive) or up (negative), in degrees.
        static float _headPitch;
        public static float HeadPitch => _originValid ? _headPitch : 0f;

        // Maps a pose in OpenXR local space (already converted to Unity handedness) to the
        // world, using the same origin the camera was placed from this frame.
        public static bool TryMapTracked(Vector3 trackedPosition, Quaternion trackedRotation, out Vector3 worldPosition, out Quaternion worldRotation)
        {
            worldPosition = Vector3.zero;
            worldRotation = Quaternion.identity;
            Quaternion recenterRotation;
            Vector3 recenterPosition;
            lock (Gate)
            {
                if (!_recenterCaptured || !_originValid)
                    return false;
                recenterRotation = _recenterRotation;
                recenterPosition = _recenterPosition;
            }

            Quaternion inverse = Quaternion.Inverse(recenterRotation);
            Vector3 local = inverse * (trackedPosition - recenterPosition) * Plugin.WorldScale.Value;
            worldPosition = _originPosition + _originRotation * local;
            worldRotation = _originRotation * inverse * trackedRotation;
            return true;
        }

        public static bool TryGetRecenter(out Quaternion rotation, out Vector3 position)
        {
            lock (Gate)
            {
                rotation = _recenterRotation;
                position = _recenterPosition;
                return _recenterCaptured;
            }
        }

        public static bool AllowsTracking(object controller)
        {
            try
            {
                return controller != null && EnsureResolved(controller) && InGameplay(controller);
            }
            catch (Exception)
            {
                return false;
            }
        }

        static UnityEngine.Object _controller;

        // False in the main menu and loading (no live player), and while paused (which
        // includes the inventory), in a cinematic, or dead.
        public static bool InGameplayNow()
        {
            try
            {
                return _controller != null && EnsureResolved(_controller) && InGameplay(_controller);
            }
            catch (Exception)
            {
                return false;
            }
        }

        static void Prefix(object __instance)
        {
            _controller = __instance as UnityEngine.Object;
            try
            {
                if (!EnsureResolved(__instance))
                    return;

                Transform root = Root(__instance);
                if (_rotationApplied && root != null)
                {
                    root.localRotation = _cleanRotation;
                    _rotationApplied = false;
                }

                if (!InGameplay(__instance))
                    RestorePositions(__instance);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Head tracking prefix failed: " + ex.Message);
            }
        }

        static void Postfix(object __instance)
        {
            try
            {
                _originValid = false;
                lock (Gate)
                    _pendingCharacter = null;
                if (!Plugin.Enabled.Value || !OpenXr.OpenXrRuntime.IsRunning || !EnsureResolved(__instance) || !InGameplay(__instance))
                    return;

                Transform root = Root(__instance);
                if (root == null)
                    return;

                Quaternion rawRotation;
                Vector3 rawPosition;
                if (!OpenXr.OpenXrRuntime.TryGetRawPose(out rawRotation, out rawPosition))
                    return;

                Quaternion deltaRotation;
                Vector3 deltaPosition;
                bool first;
                lock (Gate)
                    first = !_recenterCaptured;
                if (first || _recenterRequested)
                {
                    _recenterRequested = false;
                    CaptureCenter(rawRotation, rawPosition);
                    Plugin.Log.LogInfo(first ? "Headset recentered on the first pose." : "Headset recentered.");
                }

                lock (Gate)
                {
                    deltaRotation = Quaternion.Inverse(_recenterRotation) * rawRotation;
                    deltaPosition = Quaternion.Inverse(_recenterRotation) * (rawPosition - _recenterPosition);
                }

                // The headset owns pitch and roll outright. Stacking it on the game's own
                // mouse/stick pitch (frozen in _cleanRotation) tilted the horizon, and the
                // prefix still restores the game's value for its own logic next frame.
                _cleanRotation = root.localRotation;
                root.localRotation = deltaRotation;
                _rotationApplied = true;

                Transform fps = CameraTransform(__instance);
                Vector3 fpsBase = fps != null ? (_fpsBaseCaptured ? _fpsBasePosition : fps.localPosition) : Vector3.zero;
                Quaternion body = root.parent != null ? root.parent.rotation : Quaternion.identity;
                float scale = Plugin.WorldScale.Value;
                CharacterController character = Character(__instance);

                // Room scale: walking in the real room moves the body through the game's own
                // collision, so it stays under the headset. Otherwise the camera drifted away
                // from the body, stick movement and turning pivoted around a body left behind,
                // and walls did not stop you. Ladders, swimming and cutscenes keep the old
                // camera-only offset until normal movement resumes.
                //
                // The step is not moved here: a second CharacterController.Move after the game's
                // own overwrote isGrounded, so the game kept adding gravity and then applied fall
                // damage on "landing". It is queued and folded into the game's next Move instead
                // (MovePrefix), and the camera shows it until then.
                lock (Gate)
                {
                    _pendingCharacter = null;
                    if (_movePatched && character != null && character.enabled && BodyFollowsHead(__instance))
                    {
                        Vector3 step = new Vector3(deltaPosition.x - _consumed.x, 0f, deltaPosition.z - _consumed.z);
                        if (step.sqrMagnitude > 1e-8f)
                        {
                            _pendingCharacter = character;
                            _pendingStep = step;
                            _pendingWorld = YawOnly(body) * step * scale;
                        }
                    }
                }

                Vector3 remaining = deltaPosition - new Vector3(_consumed.x, 0f, _consumed.z);
                Vector3 offset = remaining * scale;

                // Height: lower (or raise) the eye's height above the feet by HeightScale.
                Vector3 heightAdjust = Vector3.zero;
                float heightScale = Plugin.HeightScale.Value;
                if (character != null && !Mathf.Approximately(heightScale, 1f))
                {
                    Transform characterTransform = character.transform;
                    float feet = characterTransform.TransformPoint(character.center).y
                        - character.height * 0.5f * characterTransform.lossyScale.y;
                    float eye = (root.position + body * (fpsBase + offset)).y;
                    float drop = (1f - heightScale) * Mathf.Max(0f, eye - feet);
                    heightAdjust = Quaternion.Inverse(body) * (Vector3.down * drop);
                    offset += heightAdjust;
                }

                // Camera local positions sit inside the root, which now carries deltaRotation.
                // Undoing it keeps the camera at baseline + tracked offset in body space, so the
                // rendered eye matches the headset pose exactly instead of swinging around the
                // root pivot like a neck.
                Quaternion undo = Quaternion.Inverse(deltaRotation);
                ApplyOffset(fps, ref _fpsBaseCaptured, ref _fpsBasePosition, offset, undo);
                Transform weapon = WeaponTransform(__instance);
                if (weapon != null && weapon != fps && !IsDescendant(weapon, fps))
                    ApplyOffset(weapon, ref _weaponBaseCaptured, ref _weaponBasePosition, offset, undo);
                VrHud.Place(fps);

                // Controllers map through the same origin as the head: the tracked movement the
                // body has already followed, and the height change, are part of it.
                _originRotation = body;
                _originPosition = root.position + body * (fpsBase + heightAdjust - new Vector3(_consumed.x, 0f, _consumed.z) * scale);
                _headYaw = YawOnly(deltaRotation).eulerAngles.y;
                _headPitch = Mathf.DeltaAngle(0f, (Quaternion.Inverse(YawOnly(deltaRotation)) * deltaRotation).eulerAngles.x);
                _originValid = true;

                if (!_loggedApply)
                {
                    _loggedApply = true;
                    Vector3 euler = deltaRotation.eulerAngles;
                    Plugin.Log.LogInfo("Head pose applied. Delta euler " + euler.x.ToString("0.0") + ", " + euler.y.ToString("0.0") + ", " + euler.z.ToString("0.0") + ".");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Head tracking postfix failed: " + ex.Message);
            }
        }

        static void ApplyOffset(Transform transform, ref bool captured, ref Vector3 baseline, Vector3 offset, Quaternion undo)
        {
            if (transform == null)
                return;
            if (!captured)
            {
                baseline = transform.localPosition;
                captured = true;
            }

            transform.localPosition = undo * (baseline + offset);
        }

        static void RestorePositions(object controller)
        {
            Restore(CameraTransform(controller), ref _fpsBaseCaptured, ref _fpsBasePosition);
            Restore(WeaponTransform(controller), ref _weaponBaseCaptured, ref _weaponBasePosition);
        }

        static void Restore(Transform transform, ref bool captured, ref Vector3 baseline)
        {
            if (!captured || transform == null)
                return;
            transform.localPosition = baseline;
        }

        static bool EnsureResolved(object controller)
        {
            if (_resolved)
                return _cameraField != null;

            _resolved = true;
            Type controllerType = controller.GetType();
            _cameraField = Il2.Field(controllerType, "playerFpsCamera");
            _rootField = Il2.Field(controllerType, "_fpsCameraRoot");
            _deadField = Il2.Field(controllerType, "_isDead");
            _characterField = Il2.Field(controllerType, "_characterController");
            _movementField = Il2.Field(controllerType, "_currentPlayerMovement");
            _weaponsType = Il2.FindType("Weapons.WeaponsController");
            if (_weaponsType != null)
                _weaponCameraField = Il2.Field(_weaponsType, "weaponCamera");

            Type pause = Il2.FindType("Core.PauseManager");
            if (pause != null)
                _pausedProperty = AccessTools.Property(pause, "IsPaused");

            Type container = Il2.FindType("GameData.GameDataContainer");
            if (container != null)
                _statusProperty = AccessTools.Property(container, "PlayerStatus");

            if (_cameraField == null || _rootField == null)
            {
                if (!_loggedResolveFailure)
                {
                    _loggedResolveFailure = true;
                    Plugin.Log.LogError("Player camera fields were not found. Head tracking will not attach.");
                }

                return false;
            }

            return true;
        }

        static bool InGameplay(object controller)
        {
            if (_deadField != null && _deadField.GetValue(controller) is bool dead && dead)
                return false;
            if (_pausedProperty != null && _pausedProperty.GetValue(null, null) is bool paused && paused)
                return false;

            object status = _statusProperty != null ? _statusProperty.GetValue(null, null) : null;
            if (status == null)
                return false;

            if (_cinematicProperty == null)
                _cinematicProperty = AccessTools.Property(status.GetType(), "IsInCinematic");
            if (_cinematicProperty != null && _cinematicProperty.GetValue(status, null) is bool cinematic && cinematic)
                return false;

            return true;
        }

        static Transform Root(object controller)
        {
            Transform root = _rootField.GetValue(controller) as Transform;
            if (root != null)
                return root;
            Transform camera = CameraTransform(controller);
            return camera != null ? camera.parent : null;
        }

        static CharacterController Character(object controller)
        {
            return _characterField != null ? _characterField.GetValue(controller) as CharacterController : null;
        }

        // Only regular walking and wading move the body freely; ladders, swimming, pushing and
        // cutscenes drive the character themselves.
        // Where the head faces, flat, in the world; false before the first tracked frame.
        public static bool TryGetHeadForward(out Vector3 forward)
        {
            forward = Vector3.zero;
            if (!_originValid)
                return false;
            forward = _originRotation * Quaternion.Euler(0f, _headYaw, 0f) * Vector3.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f)
                return false;
            forward.Normalize();
            return true;
        }

        // Turns the body to face where the head looks, without moving the view: the tracking
        // origin turns back by the same angle (and the tracked offset the body has already
        // followed with it), so the eye stays where it was in the world. True if it turned.
        public static bool FaceBodyToHead(Transform body)
        {
            if (!_originValid || body == null)
                return false;
            float yaw = Mathf.DeltaAngle(0f, _headYaw);
            if (Mathf.Abs(yaw) < 0.5f)
                return false;
            body.Rotate(0f, yaw, 0f, Space.World);
            Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
            lock (Gate)
            {
                _recenterRotation = _recenterRotation * turn;
                _consumed = Quaternion.Inverse(turn) * _consumed;
                _pendingCharacter = null;
            }
            _originRotation = turn * _originRotation;
            _headYaw = 0f;
            return true;
        }

        static bool BodyFollowsHead(object controller)
        {
            object movement = _movementField != null ? _movementField.GetValue(controller) : null;
            if (movement == null)
                return _movementField == null;
            // The field is typed PlayerMovement; the Il2Cpp class says which mode is active.
            string name = Il2.ClassName(movement);
            return name == "PlayerMovementRegular" || name == "PlayerMovementWading";
        }

        static Transform CameraTransform(object controller)
        {
            Camera camera = _cameraField.GetValue(controller) as Camera;
            return camera != null ? camera.transform : null;
        }

        static Transform WeaponTransform(object controller)
        {
            if (_weaponsType == null || _weaponCameraField == null)
                return null;

            object weapons = Il2.As(((Component)controller).GetComponent(Il2.TypeOf(_weaponsType)), _weaponsType);
            if (weapons == null)
                return null;
            Camera camera = _weaponCameraField.GetValue(weapons) as Camera;
            return camera != null ? camera.transform : null;
        }

        static bool IsDescendant(Transform child, Transform ancestor)
        {
            Transform cursor = child;
            while (cursor != null)
            {
                if (cursor == ancestor)
                    return true;
                cursor = cursor.parent;
            }

            return false;
        }
    }
}
