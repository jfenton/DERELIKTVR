using System;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // Swimming in VR. The game swims along the camera's pitch and the body's yaw, and climbs
    // you out of the water when the body faces an edge at the surface. In VR the head turns
    // without the body, so you swam off to one side of where you looked and could not climb
    // out by looking at the edge. While swimming the body is turned to face where the head
    // looks (the view does not move) and the game's camera pitch is set to the head's, so you
    // swim where you look, up and down included, and
    // swimming into an edge at the surface climbs out.
    static class Swimming
    {
        static MemberRef _transitioningField;
        static MemberRef _rigidBodyField;
        static MemberRef _cameraRootField;
        static bool _logged;
        static bool _loggedFailure;

        public static void Apply(Harmony harmony)
        {
            Type type = Il2.FindType("Player.PlayerMovementSwimming");
            var method = type != null ? AccessTools.Method(type, "HandleMovement") : null;
            if (method == null)
            {
                Plugin.Log.LogWarning("PlayerMovementSwimming.HandleMovement was not found; swimming follows the body, not the head.");
                return;
            }
            _transitioningField = Il2.Field(type, "_isTransitioning");
            _rigidBodyField = Il2.Field(type, "_swimmingRigidBody");
            _cameraRootField = Il2.Field(type, "_fpsCameraRoot");
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(Swimming), nameof(HandleMovementPrefix)));
        }

        static void HandleMovementPrefix(object __instance)
        {
            try
            {
                if (!Plugin.Enabled.Value || !OpenXr.OpenXrRuntime.IsRunning || __instance == null)
                    return;
                if (_transitioningField?.GetValue(__instance) is bool transitioning && transitioning)
                    return;
                if (!(_rigidBodyField?.GetValue(__instance) is Rigidbody body) || body == null)
                    return;
                // Up and down: the game swims along its camera pitch (the mouse's), so it is
                // given the head's.
                if (_cameraRootField?.GetValue(__instance) is Transform root && root != null)
                    root.localRotation = Quaternion.Euler(HeadPosePatch.HeadPitch, 0f, 0f);
                if (HeadPosePatch.FaceBodyToHead(body.transform) && !_logged)
                {
                    _logged = true;
                    Plugin.Log.LogInfo("Swimming follows the headset.");
                }
            }
            catch (Exception ex)
            {
                if (_loggedFailure)
                    return;
                _loggedFailure = true;
                Plugin.Log.LogWarning("Swimming direction failed: " + ex.Message);
            }
        }
    }
}
