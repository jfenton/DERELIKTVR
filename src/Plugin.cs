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
        internal static ConfigEntry<float> HeightScale;
        internal static ConfigEntry<bool> SwapHands;
        internal static ConfigEntry<float> TriggerPress;
        internal static ConfigEntry<float> TriggerRelease;
        internal static ConfigEntry<float> GunPitch;
        internal static ConfigEntry<float> TurnSpeed;
        internal static ConfigEntry<float> SnapTurnDegrees;
        internal static ConfigEntry<bool> RightStickMove;
        internal static ConfigEntry<float> GunOffsetZ;
        internal static ConfigEntry<float> WeaponScale;
        internal static ConfigEntry<bool> ShowGrabZones;
        internal static ConfigEntry<float> TriggerHaptics;
        internal static ConfigEntry<bool> ForceTubeEnabled;
        internal static ConfigEntry<int> ForceTubeKickPower;
        internal static ConfigEntry<ForceTubeChannel> ForceTubeChannelSetting;
        internal static ConfigEntry<bool> VirtualScreen;
        internal static ConfigEntry<float> ScreenDistance;
        internal static ConfigEntry<float> ScreenWidth;
        internal static ConfigEntry<int> RasterizationHeight;
        internal static ConfigEntry<int> ColorSpace;
        internal static ConfigEntry<float> HolsterDrop;
        internal static ConfigEntry<float> WeaponSmoothing;
        internal static ConfigEntry<bool> HudInHeadset;
        internal static ConfigEntry<float> HudDistance;
        internal static ConfigEntry<float> HudWidth;
        internal static ConfigEntry<float> IpdScale;
        internal static ConfigEntry<bool> SpectatorEnabled;
        internal static ConfigEntry<AudioReverbPreset> DefaultReverbPreset;
        internal static ConfigEntry<float> ExplosionFullVolumeDistance;
        internal static ConfigEntry<SpectatorMode> SpectatorModeSetting;
        internal static ConfigEntry<float> SpectatorPositionSmoothing;
        internal static ConfigEntry<float> SpectatorRotationSmoothing;
        internal static ConfigEntry<float> SpectatorFov;
        internal static ConfigEntry<bool> SpectatorLockRoll;

        internal static Harmony HarmonyInstance;
        // Set at load when there is no VR headset (or the mod is turned off): nothing is
        // patched or attached for the rest of the session.
        internal static bool Disabled { get; private set; }
        static bool _started;

        // The release ships derelikt.vr.defaults.cfg next to the plugin. On the first launch it
        // becomes BepInEx\config\derelikt.vr.cfg; after that the player's own file is never
        // replaced, so updating the mod keeps their settings (new settings are added by Bind).
        void InstallDefaultSettings()
        {
            try
            {
                string target = Config.ConfigFilePath;
                string defaults = Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".", "derelikt.vr.defaults.cfg");
                if (File.Exists(target) || !File.Exists(defaults))
                    return;
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(defaults, target);
                Config.Reload();
                Logger.LogInfo("First launch: installed the default VR settings to " + target + ".");
            }
            catch (Exception ex)
            {
                Logger.LogWarning("Could not install the default VR settings: " + ex.Message);
            }
        }

        public override void Load()
        {
            Logger = base.Log;
            InstallDefaultSettings();
            Enabled = Config.Bind("Tracking", "Enabled", true, "Apply OpenXR head tracking to the player camera.");
            WorldScale = Config.Bind("Tracking", "WorldScale", 1f, "Headset meters converted to Unity units.");
            HeightScale = Config.Bind("Tracking", "HeightScale", 1f, "Scales the in-game eye height above the player's feet. 1 is the game's own height. In game, [ lowers and ] raises it in steps of 0.05.");
            SwapHands = Config.Bind("Controllers", "SwapHands", false, "Left-handed: the left controller holds the gun, and the face buttons and stick clicks mirror with it (reload and weapon switching on A and B, jump and use on X and Y).");
            TriggerPress = Config.Bind("Controllers", "TriggerPress", 0.7f, "Trigger value that starts firing.");
            TriggerRelease = Config.Bind("Controllers", "TriggerRelease", 0.3f, "Trigger value that stops firing.");
            GunPitch = Config.Bind("Controllers", "GunPitch", 90f, "Degrees the held gun is pitched forward (muzzle down) relative to the controller grip.");
            TurnSpeed = Config.Bind("Locomotion", "TurnSpeed", 120f, "Smooth turn speed in degrees per second at full stick.");
            SnapTurnDegrees = Config.Bind("Locomotion", "SnapTurnDegrees", 0f, "Snap turn angle in degrees. 0 uses smooth turning.");
            RightStickMove = Config.Bind("Locomotion", "RightStickMove", false, "Swap thumbsticks: move with the gun-hand stick (in the direction you look) and turn with the other.");
            GunOffsetZ = Config.Bind("Controllers", "GunOffsetZ", -0.26f, "Moves the held gun along its barrel, in meters (positive is forward). In game, - and = adjust it in 1 cm steps.");
            ShowGrabZones = Config.Bind("Controllers", "ShowGrabZones", false, "Draw the off-hand grab zones on the gun (green: magazine reach, yellow: two-hand cone, cyan: shotgun pump, magenta: shotgun loading port, orange: hip pouch, white: where the mod measures your off hand), for tuning.");
            WeaponScale = Config.Bind("Controllers", "WeaponScale", 1.3f, "Size of the held weapons, scaled about the grip. 1 is the game's own size.");
            TriggerHaptics = Config.Bind("Controllers", "TriggerHaptics", 0.8f, "Controller vibration strength in the gun hand when a shot fires, 0 to 1. 0 turns it off.");
            ForceTubeEnabled = Config.Bind("ForceTube", "Enabled", true, "ProTubeVR ForceTube / ProBolter recoil on every shot. Needs ForceTubeVR_API_x64.dll beside the plugin and the ForceTube paired over Bluetooth.");
            ForceTubeKickPower = Config.Bind("ForceTube", "KickPower", 105, "Recoil kick power 0-255. 105 is ProTube's M16A4 value (71 ms solenoid pulse). Fast automatic fire scales it down so no shot is lost.");
            ForceTubeChannelSetting = Config.Bind("ForceTube", "Channel", ForceTubeChannel.rifleBolt, "ForceTube channel to kick: rifleBolt, rifleButt, rifle (both), pistol1, pistol2, other, vest or all.");
            VirtualScreen = Config.Bind("Screen", "Enabled", true, "Show menus, inventory, pause, cinematics and loading on a floating screen in the headset.");
            ScreenDistance = Config.Bind("Screen", "Distance", 2.5f, "Distance from the head to the floating screen, in meters.");
            ScreenWidth = Config.Bind("Screen", "Width", 3f, "Width of the floating screen, in meters.");
            RasterizationHeight = Config.Bind("Graphics", "RasterizationHeight", 1850, "PSX Camera Volume target rasterization resolution Y (vertical pixels the game renders at before upscaling; width follows the aspect ratio). 0 keeps the game's own value. Range 1-4096. In game, { lowers and } raises it in steps of 50.");
            HolsterDrop = Config.Bind("Controllers", "HolsterDrop", 0.5f, "How far below the headset (meters) the gun hand must be to count as at your side. Release the grip there to holster; grip there to draw.");
            WeaponSmoothing = Config.Bind("Controllers", "WeaponSmoothing", 0.03f, "Smoothing of the held gun's tracking, as a time constant in seconds. 0 turns it off; 0.05 and up feels laggy.");
            HudInHeadset = Config.Bind("HUD", "Enabled", true, "Show the game's HUD (health, ammo, prompts) on a panel fixed in front of your view during gameplay.");
            HudDistance = Config.Bind("HUD", "Distance", 0.8f, "Distance of the HUD panel from your eyes, in meters.");
            HudWidth = Config.Bind("HUD", "Width", 1.3f, "Width of the HUD panel, in meters.");
            ColorSpace = Config.Bind("Graphics", "ColorSpace", 2, "Colour space the game's picture is declared in, for runtimes that convert colours (Meta Link, Virtual Desktop): 2 = Rec.709 (sRGB, what the game draws), 0 = leave it to the runtime, 1 = Rec.2020, 3 = Rift CV1, 4 = Rift S, 5 = Quest, 6 = P3, 7 = Adobe RGB. Applies at start-up.");
            OpenXr.OpenXrRuntime.ColorSpaceSetting = ColorSpace.Value;
            IpdScale = Config.Bind("Graphics", "IpdScale", 1.9f, "Multiplies the distance between the rendered eyes. 1 uses your headset's IPD; above 1 makes the world feel smaller, below 1 larger. In game, ; lowers and ' raises it in steps of 0.05.");
            ExplosionFullVolumeDistance = Config.Bind("Audio", "ExplosionFullVolumeDistance", 8f, "Explosions (grenades, charges) play at full volume within this many meters and fade beyond it. The game's is 1 m, which made nearby blasts quiet. 0 keeps the game's.");
            DefaultReverbPreset = Config.Bind("Audio", "DefaultReverb", AudioReverbPreset.Hallway, "A reverb heard everywhere, on top of the few reverb zones the levels have. Off, Room, Stoneroom, Hallway, StoneCorridor, Generic, Auditorium, Cave or Hangar. Music, UI and dialogue stay dry.");
            SpectatorEnabled = Config.Bind("Spectator", "Enabled", false, "Show a smoothed spectator view on the desktop window during VR gameplay, for recording. Menus and cutscenes stay as they are. In game, F9 toggles it.");
            SpectatorModeSetting = Config.Bind("Spectator", "Mode", SpectatorMode.Follow, "Follow trails your head smoothly. Tripod stays where it was dropped. In game, Shift+F9 switches mode (entering Tripod drops the camera where you are).");
            SpectatorPositionSmoothing = Config.Bind("Spectator", "PositionSmoothing", 0.25f, "Follow mode position smoothing, as a time constant in seconds. 0 follows exactly; 0.15 to 0.4 suits recording.");
            SpectatorRotationSmoothing = Config.Bind("Spectator", "RotationSmoothing", 0.3f, "Follow mode rotation smoothing, as a time constant in seconds. Looking up and down is smoothed twice as strongly.");
            SpectatorFov = Config.Bind("Spectator", "Fov", 80f, "Horizontal field of view of the spectator view, in degrees.");
            SpectatorLockRoll = Config.Bind("Spectator", "LockRoll", true, "Keep the horizon level: ignore head tilt.");

            // Without a VR runtime and headset the mod stays out of the game entirely: no
            // patches, no behaviour, no key bindings, so the game plays exactly as shipped.
            // Start OpenXR first and hold the game until the headset shows its first frame, so
            // the title screen (and its music) begins in the headset rather than part way
            // through. The OpenXR thread exits at once when there is no runtime (SteamVR, Meta
            // Link, Virtual Desktop, ALVR...) or the runtime reports no headset.
            if (!Enabled.Value)
            {
                Disabled = true;
                Logger.LogInfo("DERELIKT VR is turned off ([Tracking] Enabled = false); the game runs unmodified.");
                return;
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan timeout = TimeSpan.FromSeconds(20);
            GameFont.BeginLoad(); // For the waiting window; usually a cache read.
            StartOpenXr();
            // Most outcomes (no runtime, or a headset already showing frames) settle quickly;
            // only a longer wait gets the centred "waiting for headset" window.
            bool ready = OpenXr.OpenXrRuntime.WaitUntilReady(TimeSpan.FromMilliseconds(750));
            if (!ready && !OpenXr.OpenXrRuntime.HasStopped)
            {
                TimeSpan left = timeout - clock.Elapsed;
                using (WaitingSplash.Show(left, WaitStatus))
                    ready = OpenXr.OpenXrRuntime.WaitUntilReady(left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
            string elapsed = clock.Elapsed.TotalSeconds.ToString("0.0") + " s";
            if (OpenXr.OpenXrRuntime.HasStopped)
            {
                // The thread has exited: no runtime, no headset, or the session failed.
                Disabled = true;
                string reason = string.IsNullOrEmpty(OpenXr.OpenXrRuntime.LastError) ? "OpenXR stopped" : OpenXr.OpenXrRuntime.LastError.TrimEnd('.');
                Logger.LogWarning("No VR headset available (" + reason + "). DERELIKT VR disabled itself after " + elapsed
                    + "; the game runs unmodified. Start your VR runtime with the headset connected, then restart the game.");
                return;
            }

            Logger.LogInfo(ready
                ? "OpenXR ready after " + elapsed + "; the game continues."
                : "OpenXR still starting after " + elapsed + "; the game continues without waiting.");

            HarmonyInstance = new Harmony("derelikt.vr");
            HeadPosePatch.Apply(HarmonyInstance);
            ControllerPose.Apply(HarmonyInstance);
            Locomotion.Apply(HarmonyInstance);
            Tutorial.Apply(HarmonyInstance);
            ExplosionAudio.Apply(HarmonyInstance);
            Climbing.Apply(HarmonyInstance);
            GunMods.Apply(HarmonyInstance);
            ShotgunPump.Apply(HarmonyInstance);
            StereoRig.Apply(HarmonyInstance);
            RasterResolution.Apply(HarmonyInstance);
            DevTools.Apply(HarmonyInstance);
            FlashlightPatch.Apply(HarmonyInstance);
            OptionsMenuEntry.Apply(HarmonyInstance);
            NativeVrOptions.Apply(HarmonyInstance);

            // Registers VrBehaviour with Il2CppInterop's class injector and adds it to a
            // persistent hidden GameObject.
            AddComponent<VrBehaviour>();
            Logger.LogInfo("VR behaviour attached.");
        }

        // Second line of the waiting window; read on the window's thread.
        static string WaitStatus()
        {
            if (OpenXr.OpenXrRuntime.HeadsetFound)
                return "Headset found. Put it on to start.";
            if (OpenXr.OpenXrRuntime.IsRunning)
                return "VR runtime found. Looking for the headset...";
            return "Connecting to your VR runtime...";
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
            if (_shutDown || Disabled)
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
            ForceTube.Start();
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

                // The VR options menu and puzzles opened in gameplay are flat UI: they show on
                // the floating screen too.
                PuzzleInput.Tick();
                bool screen = Plugin.VirtualScreen.Value && OpenXr.OpenXrRuntime.IsRunning
                    && (!HeadPosePatch.InGameplayNow() || VrOptions.IsOpen || PuzzleInput.Active);
                StereoRig.ScreenMode = screen;
                OpenXr.OpenXrRuntime.SetScreenMode(screen);

                StereoRig.Tick();
                OpenXr.OpenXrControllers.SetThresholds(Plugin.TriggerPress.Value, Plugin.TriggerRelease.Value);
                MenuPointer.Tick();
                VrOptions.Tick();
                NativeVrOptions.Tick();
                GrabZones.HideIfStale();
                Spectator.Tick();
                DefaultReverb.Tick();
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
