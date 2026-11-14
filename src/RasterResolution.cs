using System;
using System.Reflection;
using HarmonyLib;

namespace DereliktVR
{
    // Overrides the PSX CameraVolume's targetRasterizationResolutionHeight from the config.
    // PushCameraParameters reads it from the blended volume stack for every camera, and in
    // the game's free/bleed aspect modes derives the width from it and the camera aspect,
    // so the height alone sets the low-res look. The stack is re-blended from the scene's
    // volumes every frame, so writing it just before the read never leaks into the asset.
    static class RasterResolution
    {
        static PropertyInfo _instance;
        static PropertyInfo _stack;
        static MethodInfo _getComponent;
        static Type _cameraVolume;
        static MemberRef _heightField;
        static PropertyInfo _valueProperty;
        static bool _loggedApply;
        static bool _loggedFailure;

        public static void Apply(Harmony harmony)
        {
            Type pipeline = Il2.FindType("HauntedPSX.RenderPipelines.PSX.Runtime.PSXRenderPipeline");
            MethodInfo push = pipeline != null ? AccessTools.Method(pipeline, "PushCameraParameters") : null;
            _cameraVolume = Il2.FindType("HauntedPSX.RenderPipelines.PSX.Runtime.CameraVolume");
            Type manager = Il2.FindType("UnityEngine.Rendering.VolumeManager");
            Type stack = Il2.FindType("UnityEngine.Rendering.VolumeStack");
            _instance = manager != null ? AccessTools.Property(manager, "instance") : null;
            _stack = manager != null ? AccessTools.Property(manager, "stack") : null;
            _getComponent = stack != null ? AccessTools.Method(stack, "GetComponent", new[] { typeof(Il2CppSystem.Type) }) : null;
            _heightField = _cameraVolume != null ? Il2.Field(_cameraVolume, "targetRasterizationResolutionHeight") : null;
            _valueProperty = _heightField != null ? AccessTools.Property(_heightField.FieldType, "value") : null;
            if (push == null || _instance == null || _stack == null || _getComponent == null || _heightField == null || _valueProperty == null)
            {
                Plugin.Log.LogError("PSX CameraVolume rasterization height was not found. RasterizationHeight in the config is ignored.");
                return;
            }

            harmony.Patch(push, prefix: new HarmonyMethod(typeof(RasterResolution), nameof(Prefix)));
            Plugin.Log.LogInfo("Patched PSX rasterization height.");
        }

        const int Step = 50;
        const int Max = 4096;
        static volatile int _gameHeight;

        // { lowers, } raises (Shift+[ / Shift+]). Values snap to multiples of 50, starting from the game's own
        // height when the config is still 0. Setting the entry saves the config file.
        public static void Adjust(int direction)
        {
            int current = Plugin.RasterizationHeight.Value;
            if (current <= 0)
                current = _gameHeight > 0 ? _gameHeight : 224;

            int next = direction > 0
                ? (current / Step + 1) * Step
                : ((current - 1) / Step) * Step;
            next = Math.Max(Step, Math.Min(Max - Max % Step, next));
            Plugin.RasterizationHeight.Value = next;
            Plugin.Log.LogInfo("PSX rasterization height " + next + ".");
        }

        static void Prefix()
        {
            try
            {
                object volumeStack = _stack.GetValue(_instance.GetValue(null, null), null);
                // GetComponent(Type) takes an Il2CppSystem.Type and returns the base
                // VolumeComponent wrapper; re-wrap it as CameraVolume for the field lookup.
                object volume = volumeStack != null ? Il2.As(_getComponent.Invoke(volumeStack, new object[] { Il2.TypeOf(_cameraVolume) }), _cameraVolume) : null;
                object parameter = volume != null ? _heightField.GetValue(volume) : null;
                if (parameter == null)
                    return;

                // The stack is re-blended each frame, so before writing this is still the
                // game's own value: the starting point for [ and ] when the config is 0.
                if (_valueProperty.GetValue(parameter, null) is int own)
                    _gameHeight = own;

                int height = Plugin.RasterizationHeight.Value;
                if (height <= 0)
                    return;

                // The parameter clamps to its 1..4096 range itself.
                _valueProperty.SetValue(parameter, height, null);
                if (!_loggedApply)
                {
                    _loggedApply = true;
                    Plugin.Log.LogInfo("PSX rasterization height set to " + _valueProperty.GetValue(parameter, null) + ".");
                }
            }
            catch (Exception ex)
            {
                if (!_loggedFailure)
                {
                    _loggedFailure = true;
                    Plugin.Log.LogWarning("Could not set the PSX rasterization height: " + ex.Message);
                }
            }
        }
    }
}
