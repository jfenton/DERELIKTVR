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
    [BepInPlugin("derelikt.vr", "DERELIKT VR", "0.3.0")]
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
        internal static ConfigEntry<float> HolsterDrop;
        internal static ConfigEntry<float> WeaponSmoothing;
        internal static ConfigEntry<bool> HudInHeadset;
        internal static ConfigEntry<float> HudDistance;
        internal static ConfigEntry<float> HudWidth;
        internal static ConfigEntry<bool> Reticle;
        internal static ConfigEntry<float> ReticleScale;
        internal static ConfigEntry<bool> HudFlip;
        internal static ConfigEntry<float> IpdScale;
        internal static ConfigEntry<bool> DevEnabled;
        internal static ConfigEntry<bool> FlashlightInHand;
        internal static ConfigEntry<bool> HolsterOnHip;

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
            MenuTrigger = Config.Bind("Screen", "MenuTrigger", MenuTriggerAction.Enter, "What the trigger does on the floating screen. Enter: pointing at the screen it clicks there and presses E (loading screens wait for E); pointing away it presses Enter and E. Click: it only ever clicks where the pointer is.");
            HolsterDrop = Config.Bind("Controllers", "HolsterDrop", 0.5f, "How far below the headset (meters) the gun hand must be to count as at your side. Release the grip there to holster; grip there to draw.");
            WeaponSmoothing = Config.Bind("Controllers", "WeaponSmoothing", 0.03f, "Smoothing of the held gun's tracking, as a time constant in seconds. 0 turns it off; 0.05 and up feels laggy.");
            HudInHeadset = Config.Bind("HUD", "Enabled", true, "Show the game's HUD (health, ammo, prompts) on a panel fixed in front of your view during gameplay.");
            HudDistance = Config.Bind("HUD", "Distance", 1.0f, "Distance of the HUD panel from your eyes, in meters.");
            HudWidth = Config.Bind("HUD", "Width", 0.9f, "Width of the HUD panel, in meters.");
            Reticle = Config.Bind("HUD", "Reticle", true, "Show the crosshair in the world where the gun is pointing.");
            IpdScale = Config.Bind("Graphics", "IpdScale", 1f, "Multiplies the distance between the rendered eyes. 1 uses your headset's IPD; above 1 makes the world feel smaller, below 1 larger. In game, ; lowers and ' raises it in steps of 0.05.");
            DevEnabled = Config.Bind("Developer", "Enabled", false, "Developer tools: F10 opens the game's level select. Leave off for normal play.");
            FlashlightInHand = Config.Bind("Controllers", "FlashlightInHand", true, "The flashlight shines from the off-hand controller (hold the weapon button, Y, to switch it on and off). false keeps it on the head.");
            HolsterOnHip = Config.Bind("Controllers", "HolsterOnHip", true, "A holstered gun hangs on your hip (gun-hand side), where you grab it to draw. false hides it instead.");
            HudFlip = Config.Bind("HUD", "FlipVertical", false, "Flip the HUD upside down, if it appears inverted.");
            ReticleScale = Config.Bind("HUD", "ReticleScale", 1f, "Size of the in-world crosshair. 1 is about the size it has on the monitor.");

            HarmonyInstance = new Harmony("derelikt.vr");
            HeadPosePatch.Apply(HarmonyInstance);
            ControllerPose.Apply(HarmonyInstance);
            Locomotion.Apply(HarmonyInstance);
            Climbing.Apply(HarmonyInstance);
            StereoRig.Apply(HarmonyInstance);
            RasterResolution.Apply(HarmonyInstance);
            DevTools.Apply(HarmonyInstance);
            FlashlightPatch.Apply(HarmonyInstance);
            OptionsMenuEntry.Apply(HarmonyInstance);

            // Registers VrBehaviour with Il2CppInterop's class injector and adds it to a
            // persistent hidden GameObject.
            AddComponent<VrBehaviour>();
            Logger.LogInfo("VR behaviour attached.");
        }

        public override bool Unload()
        {
            Shutdown("unload");
            HarmonyInstance?.UnpatchSelf();
            return true;
        }

        static bool _shutDown;

        internal static void Shutdown(string reason)
        {
            if (_shutDown)
                return;
            _shutDown = true;
            try
            {
                Logger.LogInfo("Shutting down VR (" + reason + ").");
                StereoRig.Quitting = true;
                StereoRig.Stop();
                OpenXr.OpenXrRuntime.Stop();
            }
            catch (Exception ex)
            {
                Logger.LogWarning("VR shutdown failed: " + ex.Message);
            }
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

        // , and . shrink and grow the HUD panel; with Shift they bring it nearer or push it
        // further away, in 0.1 m steps. Setting the entry saves the config file.
        internal static void AdjustHud(ConfigEntry<float> entry, float step, float min, float max, string label)
        {
            float next = Mathf.Clamp(Mathf.Round((entry.Value + step) * 10f) / 10f, min, max);
            entry.Value = next;
            Logger.LogInfo(label + " " + next.ToString("0.0") + " m.");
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

                // The VR options menu is a flat menu: show it on the floating screen.
                bool screen = Plugin.VirtualScreen.Value && OpenXr.OpenXrRuntime.IsRunning
                    && (!HeadPosePatch.InGameplayNow() || VrOptions.IsOpen);
                StereoRig.ScreenMode = screen;
                OpenXr.OpenXrRuntime.SetScreenMode(screen);

                StereoRig.Tick();
                OpenXr.OpenXrControllers.SetThresholds(Plugin.TriggerPress.Value, Plugin.TriggerRelease.Value);
                MenuPointer.Tick();
                VrOptions.Tick();
                VrHud.Tick();
                DevTools.Tick();
                if (Input.GetKeyDown(KeyCode.F8))
                {
                    HeadPosePatch.Recenter();
                    OpenXr.OpenXrRuntime.RecenterScreen();
                }

                // The headset's own recenter (hold the system button) moved the tracking space;
                // the screen already followed on the OpenXR thread.
                if (OpenXr.OpenXrRuntime.ConsumeRuntimeRecenter())
                    HeadPosePatch.Recenter();

                // { and } are Shift+[ and Shift+]: legacy KeyCodes are physical keys, and
                // KeyCode.LeftCurlyBracket does not fire on most layouts.
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                int bracket = Input.GetKeyDown(KeyCode.LeftBracket) ? -1 : Input.GetKeyDown(KeyCode.RightBracket) ? +1 : 0;
                if (bracket != 0 && shift)
                    RasterResolution.Adjust(bracket);
                else if (bracket != 0)
                    Plugin.AdjustHeadHeight(bracket);

                int hud = Input.GetKeyDown(KeyCode.Comma) ? -1 : Input.GetKeyDown(KeyCode.Period) ? +1 : 0;
                if (hud != 0 && shift)
                    Plugin.AdjustHud(Plugin.HudDistance, hud * 0.1f, 0.3f, 3f, "HUD distance");
                else if (hud != 0)
                    Plugin.AdjustHud(Plugin.HudWidth, hud * 0.1f, 0.3f, 3f, "HUD width");

                int ipd = Input.GetKeyDown(KeyCode.Semicolon) ? -1 : Input.GetKeyDown(KeyCode.Quote) ? +1 : 0;
                if (ipd != 0)
                {
                    float next = Mathf.Clamp(Mathf.Round((Plugin.IpdScale.Value + ipd * 0.05f) * 20f) / 20f, 0.5f, 2f);
                    Plugin.IpdScale.Value = next;
                    Plugin.Logger.LogInfo("IPD scale " + next.ToString("0.00") + ".");
                }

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

        // Quitting (menu or Alt+F4): stop the OpenXR thread and the render-thread copies
        // while the runtime is still alive. Left running, they were still in managed code when
        // the process tore .NET down, which crashed coreclr on every exit.
        void OnApplicationQuit()
        {
            Plugin.Shutdown("quit");
        }

        void OnDestroy()
        {
            Plugin.Shutdown("destroy");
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
