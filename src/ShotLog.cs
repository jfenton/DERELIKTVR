using UnityEngine;

namespace DereliktVR
{
    // Why a pull of the trigger did not fire: logged (at most every couple of seconds per
    // reason) so a gun that will not shoot can be traced in the log.
    static class ShotLog
    {
        static string _last;
        static float _lastAt = -10f;

        // The mod stopped the shot (no magazine, pump not worked).
        public static void Blocked(string reason)
        {
            Write("Shot blocked: " + reason + ".");
        }

        // The trigger was not passed on to the game at all.
        public static void Ignored(string reason)
        {
            Write("Trigger ignored: " + reason + ".");
        }

        static void Write(string line)
        {
            if (line == _last && Time.unscaledTime - _lastAt < 2f)
                return;
            _last = line;
            _lastAt = Time.unscaledTime;
            Plugin.Log.LogInfo(line);
        }
    }
}
