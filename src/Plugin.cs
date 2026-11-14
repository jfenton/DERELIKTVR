using System;
using System.Collections;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // BepInEx 6 IL2CPP entry point. Unlike the Mono build's BaseUnityPlugin this is not a
    // MonoBehaviour, so the per-frame work lives in VrBehaviour, an injected Il2Cpp class.
    [BepInPlugin("visuwyg.derelikt.vr", "DERELIKT VR", "0.2.0")]
    public class Plugin : BasePlugin
    {
        internal static ManualLogSource Logger;
        internal static ManualLogSource Log => Logger;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> WorldScale;
        internal static ConfigEntry<bool> ApplyPosition;
        internal static ConfigEntry<bool> RoomScale;
        internal static ConfigEntry<float> HeightScale;
        internal static ConfigEntry<bool> SwapHands;
        internal static ConfigEntry<float> TriggerPress;
        internal static ConfigEntry<float> TriggerRelease;
        internal static ConfigEntry<float> GunPitch;
        internal static ConfigEntry<float> TurnSpeed;
        internal static ConfigEntry<float> SnapTurnDegrees;
        internal static ConfigEntry<bool> RightStickMove;
        internal static ConfigEntry<float> GunOffsetZ;
        internal static ConfigEntry<float> FireHaptics;
        internal static ConfigEntry<bool> VirtualScreen;
        internal static ConfigEntry<float> ScreenDistance;
        internal static ConfigEntry<float> ScreenWidth;
        internal static ConfigEntry<bool> FlipScreen;
        internal static ConfigEntry<bool> LaserPointer;
        internal static ConfigEntry<MenuTriggerAction> MenuTrigger;
        internal static ConfigEntry<int> RasterizationHeight;

        internal static Harmony HarmonyInstance;
        static bool _started;

        public override void Load()
        {
            Logger = base.Log;
            Enabled = Config.Bind("Tracking", "Enabled", true, "Apply OpenXR head tracking to the player camera.");
            WorldScale = Config.Bind("Tracking", "WorldScale", 1f, "Headset meters converted to Unity units.");
            ApplyPosition = Config.Bind("Tracking", "ApplyPosition", true, "Apply headset position as well as rotation.");
            RoomScale = Config.Bind("Tracking", "RoomScale", true, "Physically walking moves the player's body (with collision), so the body stays under the headset.");
            HeightScale = Config.Bind("Tracking", "HeightScale", 0.75f, "Scales the in-game eye height above the player's feet. 1 is the game's own height. In game, [ lowers and ] raises it in steps of 0.05.");
            SwapHands = Config.Bind("Controllers", "SwapHands", false, "Use the left controller as the dominant gun hand.");
            TriggerPress = Config.Bind("Controllers", "TriggerPress", 0.7f, "Trigger value that starts firing.");
            TriggerRelease = Config.Bind("Controllers", "TriggerRelease", 0.3f, "Trigger value that stops firing.");
            GunPitch = Config.Bind("Controllers", "GunPitch", 90f, "Degrees the held gun is pitched forward (muzzle down) relative to the controller grip.");
            TurnSpeed = Config.Bind("Locomotion", "TurnSpeed", 120f, "Smooth turn speed in degrees per second at full stick.");
            SnapTurnDegrees = Config.Bind("Locomotion", "SnapTurnDegrees", 0f, "Snap turn angle in degrees. 0 uses smooth turning.");
            RightStickMove = Config.Bind("Locomotion", "RightStickMove", false, "Move with the gun-hand stick (in the direction you look) and turn and flick weapons with the other stick. In game, F9 toggles it.");
            GunOffsetZ = Config.Bind("Controllers", "GunOffsetZ", 0f, "Moves the held gun along its barrel, in meters (positive is forward). In game, - and = adjust it in 1 cm steps.");
            FireHaptics = Config.Bind("Controllers", "FireHaptics", 0.8f, "Controller vibration strength when a shot fires, 0 to 1. 0 turns it off.");
            VirtualScreen = Config.Bind("Screen", "Enabled", true, "Show menus, inventory, pause, cinematics and loading on a floating screen in the headset.");
            ScreenDistance = Config.Bind("Screen", "Distance", 2.5f, "Distance from the head to the floating screen, in meters.");
            ScreenWidth = Config.Bind("Screen", "Width", 3f, "Width of the floating screen, in meters.");
            RasterizationHeight = Config.Bind("Graphics", "RasterizationHeight", 0, "PSX Camera Volume target rasterization resolution Y (vertical pixels the game renders at before upscaling; width follows the aspect ratio). 0 keeps the game's own value. Range 1-4096. In game, { lowers and } raises it in steps of 50.");
            FlipScreen = Config.Bind("Screen", "FlipVertical", false, "Flip the floating screen upside down, if it appears inverted.");
            LaserPointer = Config.Bind("Screen", "LaserPointer", true, "Controller laser pointers on the floating screen. Point to move the cursor; pulling the other hand's trigger switches hands.");
            MenuTrigger = Config.Bind("Screen", "MenuTrigger", MenuTriggerAction.Enter, "What the trigger does on the floating screen: Enter presses the Enter key (either hand), Click clicks the mouse where the pointer is (needed for mouse-only menus such as the battery puzzle).");

            HarmonyInstance = new Harmony("visuwyg.derelikt.vr");
            HeadPosePatch.Apply(HarmonyInstance);
            ControllerPose.Apply(HarmonyInstance);
            Locomotion.Apply(HarmonyInstance);
            StereoRig.Apply(HarmonyInstance);
            RasterResolution.Apply(HarmonyInstance);

            // Registers VrBehaviour with Il2CppInterop's class injector and adds it to a
            // persistent hidden GameObject.
            AddComponent<VrBehaviour>();
            Logger.LogInfo("VR behaviour attached.");
        }

        public override bool Unload()
        {
            StereoRig.Stop();
            OpenXr.OpenXrRuntime.Stop();
            HarmonyInstance?.UnpatchSelf();
            return true;
        }

        internal static void StartOpenXr()
        {
            if (_started)
                return;
            _started = true;

            // Shipped beside the plugin; the older layout kept it in <game>/DereliktVR/native.
            string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? Paths.PluginPath;
            string loader = Path.Combine(pluginDir, "openxr_loader.dll");
            if (!File.Exists(loader))
                loader = Path.Combine(Paths.GameRootPath, "DereliktVR", "native", "openxr_loader.dll");
            Logger.LogInfo("Starting OpenXR from " + loader);
            OpenXr.OpenXrRuntime.Start(loader, message => Logger.LogInfo(message));
        }

        // - and = move the held gun back and forward along its barrel in 1 cm steps. Setting
        // the entry saves the config file.
        internal static void AdjustGunOffset(int direction)
        {
            float next = Mathf.Round((GunOffsetZ.Value + direction * 0.01f) * 100f) / 100f;
            next = Mathf.Clamp(next, -0.5f, 0.5f);
            GunOffsetZ.Value = next;
            Logger.LogInfo("Gun offset Z " + next.ToString("0.00") + " m.");
        }

        // [ lowers and ] raises the in-game eye height in 0.05 steps of HeightScale, about 8 cm
        // at standing height. Setting the entry saves the config file.
        internal static void AdjustHeadHeight(int direction)
        {
            float next = Mathf.Round((HeightScale.Value + direction * 0.05f) * 20f) / 20f;
            next = Mathf.Clamp(next, 0.3f, 2f);
            HeightScale.Value = next;
            Logger.LogInfo("Head height scale " + next.ToString("0.00") + ".");
        }
    }

    // Injected into the Il2Cpp domain by BasePlugin.AddComponent; Il2Cpp needs the IntPtr
    // constructor to wrap the native object.
    public class VrBehaviour : MonoBehaviour
    {
        bool _loggedUpdate;

        public VrBehaviour(IntPtr pointer) : base(pointer)
        {
        }

        void Start()
        {
            StereoRig.Start();
            StartCoroutine(EndOfFrame().WrapToIl2Cpp());
            if (Plugin.Enabled.Value)
                Plugin.StartOpenXr();
        }

        void Update()
        {
            try
            {
                if (!_loggedUpdate)
                {
                    _loggedUpdate = true;
                    Plugin.Logger.LogInfo("First plugin Update. Eye " + OpenXr.OpenXrRuntime.EyeWidth + "x" + OpenXr.OpenXrRuntime.EyeHeight);
                }

                if (Plugin.Enabled.Value)
                    Plugin.StartOpenXr();

                OpenXr.OpenXrRuntime.LatchFrame();

                bool screen = Plugin.VirtualScreen.Value && OpenXr.OpenXrRuntime.IsRunning && !HeadPosePatch.InGameplayNow();
                StereoRig.ScreenMode = screen;
                OpenXr.OpenXrRuntime.SetScreenMode(screen);

                StereoRig.Tick();
                OpenXr.OpenXrControllers.SetThresholds(Plugin.TriggerPress.Value, Plugin.TriggerRelease.Value);
                MenuPointer.Tick();
                if (Input.GetKeyDown(KeyCode.F8))
                {
                    HeadPosePatch.Recenter();
                    OpenXr.OpenXrRuntime.RecenterScreen();
                }

                // { and } are Shift+[ and Shift+]: legacy KeyCodes are physical keys, and
                // KeyCode.LeftCurlyBracket does not fire on most layouts.
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                int bracket = Input.GetKeyDown(KeyCode.LeftBracket) ? -1 : Input.GetKeyDown(KeyCode.RightBracket) ? +1 : 0;
                if (bracket != 0 && shift)
                    RasterResolution.Adjust(bracket);
                else if (bracket != 0)
                    Plugin.AdjustHeadHeight(bracket);

                if (Input.GetKeyDown(KeyCode.Minus))
                    Plugin.AdjustGunOffset(-1);
                if (Input.GetKeyDown(KeyCode.Equals))
                    Plugin.AdjustGunOffset(+1);
                if (Input.GetKeyDown(KeyCode.F9))
                {
                    Plugin.RightStickMove.Value = !Plugin.RightStickMove.Value;
                    Plugin.Logger.LogInfo(Plugin.RightStickMove.Value
                        ? "Right stick moves (head-directed); left stick turns."
                        : "Left stick moves (head-directed); right stick turns.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning("DERELIKT VR update failed: " + ex.Message);
            }
        }

        // IMGUI draws before the end-of-frame capture, so the cursor shows on the virtual screen.
        void OnGUI()
        {
            try
            {
                GUI.depth = -1000;
                MenuPointer.DrawCursor();
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning("Laser pointer cursor failed: " + ex.Message);
            }
        }

        // The virtual screen captures the finished frame, after UI overlays are drawn.
        IEnumerator EndOfFrame()
        {
            var wait = new WaitForEndOfFrame();
            while (true)
            {
                yield return wait;
                try
                {
                    StereoRig.CaptureScreen();
                }
                catch (Exception ex)
                {
                    Plugin.Logger.LogWarning("Virtual screen capture failed: " + ex.Message);
                }
            }
        }
    }
}
