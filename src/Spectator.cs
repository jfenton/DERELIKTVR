using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DereliktVR
{
    internal enum SpectatorMode
    {
        Follow,
        Tripod
    }

    // A smoothed spectator view on the desktop window, for recording footage. The game's own
    // flat cameras (player and weapon), which draw the window every frame anyway, are re-aimed
    // for the length of their own render: beginCameraRendering moves them to the spectator
    // pose and field of view, and endCameraRendering puts them back. So it costs no extra
    // render, everything that reads the player camera between renders (head tracking, the eye
    // cameras, aiming, game logic) sees the real head, and the pipeline's fog, sky and culling
    // follow the spectator pose naturally.
    //
    // It is only active in live VR gameplay. In menus, pauses and cutscenes the window shows
    // the normal flat frame, which is also what the floating screen in the headset captures.
    //
    // Modes: Follow trails the head with exponential smoothing (pitch smoothed twice as
    // strongly as yaw, roll removed by default); Tripod stays where it was dropped.
    internal static class Spectator
    {
        struct Saved
        {
            public Camera Camera;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public float FieldOfView;
            public int CullingMask;
        }

        static Saved _player;
        static Saved _weapon;

        static bool _have;
        static Vector3 _position;
        static float _yaw;
        static float _pitch;
        static float _roll;
        static int _poseFrame = -1;
        static int _lastActiveFrame = -100;

        static bool _tripodSet;
        static Vector3 _tripodPosition;
        static Quaternion _tripodRotation;
        static int _tripodScene;
        static bool _loggedActive;

        // From the plugin's Update: F9 toggles. (Tripod mode is off for now: with no player
        // body there is nothing to film from outside, so the mode stays Follow.)
        public static void Tick()
        {
            if (Plugin.SpectatorModeSetting.Value != SpectatorMode.Follow)
                Plugin.SpectatorModeSetting.Value = SpectatorMode.Follow;
            if (!Input.GetKeyDown(KeyCode.F9))
                return;
            Plugin.SpectatorEnabled.Value = !Plugin.SpectatorEnabled.Value;

            Plugin.Log.LogInfo("Spectator camera " + (Plugin.SpectatorEnabled.Value ? "on, " + Plugin.SpectatorModeSetting.Value : "off") + ".");
        }

        public static void CycleMode(int direction)
        {
            var modes = (SpectatorMode[])Enum.GetValues(typeof(SpectatorMode));
            int index = Array.IndexOf(modes, Plugin.SpectatorModeSetting.Value);
            Plugin.SpectatorModeSetting.Value = modes[((index + direction) % modes.Length + modes.Length) % modes.Length];
            // Entering Tripod drops the camera where the view is now.
            _tripodSet = false;
        }

        static bool Active()
        {
            return Plugin.SpectatorEnabled.Value && OpenXr.OpenXrRuntime.IsRunning && !StereoRig.ScreenMode
                && HeadPosePatch.InGameplayNow();
        }

        public static void BeginCamera(Camera camera)
        {
            try
            {
                Camera player = StereoRig.PlayerCamera;
                if (player == null || camera.targetTexture != null)
                    return;
                Camera weapon = StereoRig.WeaponCamera;
                bool isPlayer = camera == player;
                if (!isPlayer && camera != weapon)
                    return;
                if (!Active())
                    return;

                UpdatePose(player.transform);
                ViewPose(player.transform, out Vector3 viewPosition, out Quaternion viewRotation);

                Transform t = camera.transform;
                var saved = new Saved
                {
                    Camera = camera,
                    LocalPosition = t.localPosition,
                    LocalRotation = t.localRotation,
                    FieldOfView = camera.fieldOfView,
                    CullingMask = camera.cullingMask
                };

                if (isPlayer)
                {
                    t.SetPositionAndRotation(viewPosition, viewRotation);
                    // The in-world crosshair and interact marker, as the eyes see them.
                    camera.cullingMask |= VrHud.EyeLayerMask;
                    _player = saved;
                }
                else
                {
                    // A gun held in the hand is placed in world space, so the weapon camera
                    // must look from exactly the spectator view; otherwise keep its offset
                    // from the player camera (which is back in place: it rendered first).
                    Matrix4x4 relative = ControllerPose.DrivingNow
                        ? Matrix4x4.identity
                        : player.transform.worldToLocalMatrix * t.localToWorldMatrix;
                    Matrix4x4 world = Matrix4x4.TRS(viewPosition, viewRotation, Vector3.one) * relative;
                    t.SetPositionAndRotation(world.GetColumn(3), world.rotation);
                    _weapon = saved;
                }

                camera.fieldOfView = VerticalFov();
                if (!_loggedActive)
                {
                    _loggedActive = true;
                    Plugin.Log.LogInfo("Spectator camera drives the desktop window (" + Plugin.SpectatorModeSetting.Value + ", "
                        + Plugin.SpectatorFov.Value.ToString("0") + "° horizontal).");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Spectator camera setup failed: " + ex.Message);
            }
        }

        public static void EndCamera(Camera camera)
        {
            if (camera == null)
                return;
            if (_player.Camera == camera)
                Restore(ref _player);
            else if (_weapon.Camera == camera)
                Restore(ref _weapon);
        }

        static void Restore(ref Saved saved)
        {
            try
            {
                Camera camera = saved.Camera;
                if (camera != null)
                {
                    camera.transform.localPosition = saved.LocalPosition;
                    camera.transform.localRotation = saved.LocalRotation;
                    camera.fieldOfView = saved.FieldOfView;
                    camera.cullingMask = saved.CullingMask;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Spectator camera restore failed: " + ex.Message);
            }

            saved = default(Saved);
        }

        // Once a frame, at the first flat camera render, after head tracking has placed the
        // player camera for this frame.
        static void UpdatePose(Transform head)
        {
            int frame = Time.frameCount;
            if (frame == _poseFrame)
                return;
            bool resumed = frame - _lastActiveFrame > 2;
            _poseFrame = frame;
            _lastActiveFrame = frame;

            Vector3 target = head.position;
            Vector3 forward = head.forward;
            float yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            float pitch = -Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            float roll = Plugin.SpectatorLockRoll.Value ? 0f : Mathf.DeltaAngle(0f, head.eulerAngles.z);

            // First frame, back from a menu or loading, or a teleport: jump, don't glide.
            if (!_have || resumed || (target - _position).sqrMagnitude > 9f)
            {
                _have = true;
                _position = target;
                _yaw = yaw;
                _pitch = pitch;
                _roll = roll;
                return;
            }

            float dt = Mathf.Max(0f, Time.unscaledDeltaTime);
            float rotation = Plugin.SpectatorRotationSmoothing.Value;
            float aPosition = Blend(dt, Plugin.SpectatorPositionSmoothing.Value);
            float aYaw = Blend(dt, rotation);
            float aPitch = Blend(dt, rotation * 2f);
            _position += (target - _position) * aPosition;
            _yaw += Mathf.DeltaAngle(_yaw, yaw) * aYaw;
            _pitch += Mathf.DeltaAngle(_pitch, pitch) * aPitch;
            _roll += Mathf.DeltaAngle(_roll, roll) * aYaw;
        }

        // Exponential smoothing factor for a time constant; 0 follows exactly.
        static float Blend(float dt, float timeConstant)
        {
            return timeConstant <= 0.0001f ? 1f : 1f - Mathf.Exp(-dt / timeConstant);
        }

        static void ViewPose(Transform head, out Vector3 position, out Quaternion rotation)
        {
            position = _position;
            rotation = Quaternion.Euler(_pitch, _yaw, _roll);
            if (Plugin.SpectatorModeSetting.Value != SpectatorMode.Tripod)
                return;

            int scene = SceneManager.GetActiveScene().handle;
            if (!_tripodSet || scene != _tripodScene)
            {
                _tripodSet = true;
                _tripodScene = scene;
                _tripodPosition = position;
                // A tripod stands level whatever the head was doing.
                _tripodRotation = Quaternion.Euler(_pitch, _yaw, 0f);
                Plugin.Log.LogInfo("Spectator tripod placed.");
            }

            position = _tripodPosition;
            rotation = _tripodRotation;
        }

        // The setting is horizontal, as the recording frames it; Unity wants vertical.
        static float VerticalFov()
        {
            float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f;
            float horizontal = Mathf.Clamp(Plugin.SpectatorFov.Value, 20f, 150f) * Mathf.Deg2Rad;
            return 2f * Mathf.Atan(Mathf.Tan(horizontal * 0.5f) / aspect) * Mathf.Rad2Deg;
        }
    }
}
