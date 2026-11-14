using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace DereliktVR
{
    // ProTubeVR ForceTube (ProBolter) recoil, through ForceTubeVR_API_x64.dll from
    // https://github.com/ProTubeVR/ForceTubeVR-Unity-Package (new/Assets/Plugins/Windows).
    // The DLL ships beside this plugin. Its own thread finds Bluetooth-paired ForceTubes and
    // reconnects them; this side only initialises it and sends a kick for every real shot.
    //
    // Kick power follows ProTube's weapon table: M16A4 = 105 (a 71 ms solenoid pulse). The
    // solenoid needs 30 ms between kicks, so faster fire scales the kick down with ProTube's
    // formula, kick = ((interval - 30 ms) / 100 ms) * 255, rather than losing shots.
    enum ForceTubeChannel
    {
        all,
        rifle,
        rifleButt,
        rifleBolt,
        pistol1,
        pistol2,
        other,
        vest
    }

    static class ForceTube
    {
        const string Library = "ForceTubeVR_API_x64";
        const float MinimumIntervalMs = 30f;

        [DllImport(Library, EntryPoint = "InitRifle")]
        static extern void InitRifle();

        [DllImport(Library, EntryPoint = "KickChannel")]
        static extern void KickChannel(byte power, ForceTubeChannel channel);

        // These return a pointer to text the DLL keeps owning. Declared as string, .NET frees
        // the returned pointer after copying it (CoTaskMemFree), which corrupts the DLL's
        // memory and crashed the game; ProTube's sample only got away with it under Mono.
        // Read the text and leave the memory alone.
        [DllImport(Library, EntryPoint = "ListConnectedForceTube")]
        static extern IntPtr ListConnectedForceTube();

        [DllImport(Library, EntryPoint = "ListChannels")]
        static extern IntPtr ListChannels();

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string path);

        static bool _ready;
        static bool _failed;
        static bool _loggedDevices;
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static double _lastKickMs = double.NegativeInfinity;

        public static void Start()
        {
            if (_ready || _failed || !Plugin.ForceTubeEnabled.Value)
                return;

            try
            {
                // Load it from the plugin folder by full path so the P/Invokes below bind to it
                // whatever the process's DLL search path is.
                string pluginDir = Path.GetDirectoryName(typeof(ForceTube).Assembly.Location) ?? "";
                string path = Path.Combine(pluginDir, Library + ".dll");
                if (!File.Exists(path))
                {
                    _failed = true;
                    Plugin.Logger.LogInfo("ForceTube: " + Library + ".dll is not installed; ProTube recoil is off.");
                    return;
                }

                if (LoadLibraryW(path) == IntPtr.Zero)
                {
                    _failed = true;
                    Plugin.Logger.LogWarning("ForceTube: could not load " + path + " (Win32 error " + Marshal.GetLastWin32Error() + ").");
                    return;
                }

                // Assigns paired ForceTubes in order rifleButt, rifleBolt, pistol1, pistol2,
                // other, vest, unless ProTube's own channel setup has placed them.
                InitRifle();
                _ready = true;
                Plugin.Logger.LogInfo("ForceTube initialised. Recoil " + Plugin.ForceTubeKickPower.Value + " on channel " + Plugin.ForceTubeChannelSetting.Value + ".");
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Logger.LogWarning("ForceTube could not start: " + ex.Message);
            }
        }

        // Called once per shot that actually fired.
        public static void Shot()
        {
            if (!_ready || !Plugin.ForceTubeEnabled.Value)
                return;

            try
            {
                LogDevicesOnce();

                double now = Clock.Elapsed.TotalMilliseconds;
                double interval = now - _lastKickMs;
                if (interval < MinimumIntervalMs)
                    return;

                int power = Math.Clamp(Plugin.ForceTubeKickPower.Value, 0, 255);
                int fastest = (int)((interval - MinimumIntervalMs) / 100.0 * 255.0);
                power = Math.Min(power, fastest);
                if (power <= 0)
                    return;

                KickChannel((byte)power, Plugin.ForceTubeChannelSetting.Value);
                _lastKickMs = now;
            }
            catch (Exception ex)
            {
                _ready = false;
                Plugin.Logger.LogWarning("ForceTube kick failed; ProTube recoil is off until restart: " + ex.Message);
            }
        }

        static string ReadText(IntPtr text)
        {
            string value = text != IntPtr.Zero ? Marshal.PtrToStringAnsi(text) : null;
            return string.IsNullOrEmpty(value) ? "(none)" : value;
        }

        // The devices connect on the API's own thread some time after InitRifle, so report
        // them at the first shot, when they have had time to appear.
        static void LogDevicesOnce()
        {
            if (_loggedDevices)
                return;
            _loggedDevices = true;
            try
            {
                Plugin.Logger.LogInfo("ForceTube connected: " + ReadText(ListConnectedForceTube()));
                Plugin.Logger.LogInfo("ForceTube channels: " + ReadText(ListChannels()));
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogInfo("ForceTube device list unavailable: " + ex.Message);
            }
        }
    }
}
