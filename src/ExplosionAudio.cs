using System;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // Explosions (grenades, charges) play from the explosive's own 3D AudioSource with Unity's
    // logarithmic falloff from 1 m, so a blast 5 m away is at a fifth of its volume (-14 dB)
    // and one at 10 m at a tenth. The falloff now starts further out, so nearby blasts are at
    // full strength; [Audio] ExplosionFullVolumeDistance, 0 keeps the game's.
    static class ExplosionAudio
    {
        static bool _logged;

        public static void Apply(Harmony harmony)
        {
            try
            {
                var explode = AccessTools.Method(typeof(Weapons.Explosive), nameof(Weapons.Explosive.Explode));
                if (explode != null)
                    harmony.Patch(explode, prefix: new HarmonyMethod(typeof(ExplosionAudio), nameof(ExplodePrefix)));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Explosion sound was not patched: " + ex.Message);
            }
        }

        static void ExplodePrefix(Weapons.Explosive __instance)
        {
            try
            {
                float distance = Plugin.ExplosionFullVolumeDistance.Value;
                AudioSource audio = __instance != null ? __instance._audio : null;
                if (distance <= 0f || audio == null)
                    return;
                if (!_logged)
                {
                    _logged = true;
                    Plugin.Log.LogInfo("Explosion sound: full volume within " + distance.ToString("0") + " m (the game's was "
                        + audio.minDistance.ToString("0.0") + " m, " + audio.rolloffMode + ", max " + audio.maxDistance.ToString("0") + " m).");
                }
                audio.minDistance = distance;
                if (audio.maxDistance < distance * 20f)
                    audio.maxDistance = distance * 20f;
            }
            catch (Exception)
            {
            }
        }
    }
}
