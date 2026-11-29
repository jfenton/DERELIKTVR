using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // The flashlight in the off hand. The game's Player.Flashlight aims each frame from its
    // mainCamera (a ray to find where the light lands, plus a real-time spotlight). While a
    // VR controller is driving, it is handed a disabled stand-in camera that follows the off
    // hand's pointing pose instead, and the spotlight is moved there too. The off-hand
    // trigger toggles it through the game's own flashlight-button message, so it still needs
    // the flashlight item.
    static class FlashlightPatch
    {
        static Type _flashlightType;
        static MemberRef _cameraField;
        static MemberRef _spotlightField;
        static Camera _proxy;
        static Camera _original;
        static bool _swapped;
        static bool _loggedAttach;
        static bool _loggedFailure;
        static Vector3 _position;
        static Quaternion _rotation;
        static bool _poseValid;

        public static void Apply(Harmony harmony)
        {
            _flashlightType = Il2.FindType("Player.Flashlight");
            MethodInfo update = _flashlightType != null ? AccessTools.Method(_flashlightType, "Update") : null;
            if (update == null)
            {
                Plugin.Log.LogWarning("Player.Flashlight.Update was not found. The flashlight stays on the head.");
                return;
            }

            _cameraField = Il2.Field(_flashlightType, "mainCamera");
            _spotlightField = Il2.Field(_flashlightType, "rtSpotlight");
            try
            {
                harmony.Patch(update,
                    prefix: new HarmonyMethod(typeof(FlashlightPatch), nameof(Prefix)),
                    postfix: new HarmonyMethod(typeof(FlashlightPatch), nameof(Postfix)));
                Plugin.Log.LogInfo("Patched the flashlight to follow the off-hand controller.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Flashlight could not be patched: " + ex.Message);
            }
        }

        // Off-hand trigger in gameplay.
        // Sends the game's own flashlight-button message, which is what its flashlight key ends
        // in. (Pressing F through the Input System was tried: the game ignored it.)
        public static void Toggle()
        {
            try
            {
                Type message = Il2.FindType("MessageSystem.OnFlashlightButtonMessage");
                Type manager = Il2.FindType("MessageSystem.MessageManager");
                MethodInfo send = manager != null ? AccessTools.Method(manager, "SendMessage") : null;
                if (message == null || send == null)
                    return;
                send.Invoke(null, new[] { Activator.CreateInstance(message) });
            }
            catch (Exception ex)
            {
                Fail("Flashlight toggle failed: " + ex.Message);
            }
        }

        static void Prefix(object __instance)
        {
            try
            {
                if (_cameraField == null)
                    return;
                _poseValid = TryOffHandPose(out _position, out _rotation);
                if (!_poseValid)
                {
                    Restore(__instance);
                    return;
                }

                Camera current = _cameraField.GetValue(__instance) as Camera;
                if (!_swapped || current != _proxy)
                {
                    if (current != null && current != _proxy)
                        _original = current;
                    Camera proxy = Proxy(_original);
                    _cameraField.SetValue(__instance, proxy);
                    _swapped = true;
                }

                _proxy.transform.SetPositionAndRotation(_position, _rotation);
                if (!_loggedAttach)
                {
                    _loggedAttach = true;
                    Plugin.Log.LogInfo("Flashlight attached to the off-hand controller.");
                }
            }
            catch (Exception ex)
            {
                Fail("Flashlight aim failed: " + ex.Message);
            }
        }

        static void Postfix(object __instance)
        {
            try
            {
                if (!_poseValid || _spotlightField == null)
                    return;
                if (_spotlightField.GetValue(__instance) is Light light && light != null)
                    light.transform.SetPositionAndRotation(_position, _rotation);
            }
            catch (Exception ex)
            {
                Fail("Flashlight spotlight failed: " + ex.Message);
            }
        }

        static void Restore(object instance)
        {
            if (!_swapped)
                return;
            _swapped = false;
            if (_original != null && _cameraField.GetValue(instance) as Camera == _proxy)
                _cameraField.SetValue(instance, _original);
        }

        static bool TryOffHandPose(out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (!Plugin.Enabled.Value || !OpenXr.OpenXrControllers.IsAttached || !HeadPosePatch.InGameplayNow()
                || !OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
                return false;
            OpenXr.ControllerHand off = Plugin.SwapHands.Value ? right : left;
            if (!off.AimValid)
                return false;
            return HeadPosePatch.TryMapTracked(off.AimPosition, off.AimRotation, out position, out rotation);
        }

        // Never renders (disabled); only its transform and lens are read for the aim ray.
        static Camera Proxy(Camera template)
        {
            if (_proxy == null)
            {
                var go = new GameObject("DereliktVR Flashlight Aim");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _proxy = go.AddComponent<Camera>();
                _proxy.enabled = false;
            }

            if (template != null)
            {
                _proxy.fieldOfView = template.fieldOfView;
                _proxy.nearClipPlane = template.nearClipPlane;
                _proxy.farClipPlane = template.farClipPlane;
                _proxy.cullingMask = 0;
            }

            return _proxy;
        }

        static void Fail(string message)
        {
            if (_loggedFailure)
                return;
            _loggedFailure = true;
            Plugin.Log.LogWarning(message);
        }
    }
}
