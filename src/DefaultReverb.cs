using System;
using System.Collections.Generic;
using UnityEngine;

namespace DereliktVR
{
    // A background reverb everywhere. The game only has a couple of small reverb zones per level
    // (a hangar, a sewer pipe), so most rooms sound dry. This is a reverb zone that follows the
    // audio listener, big enough that the listener is always inside it; the level's own zones
    // still blend in where they are. Music, UI and dialogue are kept dry.
    static class DefaultReverb
    {
        static readonly AudioReverbPreset[] Presets =
        {
            AudioReverbPreset.Off,
            AudioReverbPreset.Room,
            AudioReverbPreset.Stoneroom,
            AudioReverbPreset.Hallway,
            AudioReverbPreset.StoneCorridor,
            AudioReverbPreset.Generic,
            AudioReverbPreset.Auditorium,
            AudioReverbPreset.Cave,
            AudioReverbPreset.Hangar
        };

        static readonly string[] DryGroups = { "Music", "UI", "Dialogue" };

        static GameObject _object;
        static AudioReverbZone _zone;
        static AudioListener _listener;
        static AudioReverbPreset _applied = (AudioReverbPreset)(-1);
        static float _nextScan;
        static readonly Dictionary<IntPtr, KeyValuePair<AudioSource, float>> _dried = new Dictionary<IntPtr, KeyValuePair<AudioSource, float>>();

        public static void Cycle(int direction)
        {
            int index = Array.IndexOf(Presets, Plugin.DefaultReverbPreset.Value);
            if (index < 0)
                index = 0;
            index = (index + direction + Presets.Length) % Presets.Length;
            Plugin.DefaultReverbPreset.Value = Presets[index];
        }

        public static void Tick()
        {
            try
            {
                AudioReverbPreset preset = Plugin.DefaultReverbPreset.Value;
                if (preset == AudioReverbPreset.Off)
                {
                    if (_zone != null && _zone.enabled)
                        _zone.enabled = false;
                    if (_applied != preset)
                    {
                        Restore();
                        _applied = preset;
                        Plugin.Log.LogInfo("Default reverb off.");
                    }
                    return;
                }

                if (_object == null)
                {
                    _object = new GameObject("DereliktVR.DefaultReverb");
                    UnityEngine.Object.DontDestroyOnLoad(_object);
                    _zone = _object.AddComponent<AudioReverbZone>();
                    _zone.minDistance = 5000f;
                    _zone.maxDistance = 5001f;
                    _applied = (AudioReverbPreset)(-1);
                }

                if (_applied != preset)
                {
                    _zone.reverbPreset = preset;
                    _applied = preset;
                    Plugin.Log.LogInfo("Default reverb: " + preset + ".");
                }
                if (!_zone.enabled)
                    _zone.enabled = true;

                if (_listener == null || !_listener.isActiveAndEnabled)
                    _listener = UnityEngine.Object.FindFirstObjectByType<AudioListener>();
                if (_listener != null)
                    _object.transform.position = _listener.transform.position;

                if (Time.unscaledTime >= _nextScan)
                {
                    _nextScan = Time.unscaledTime + 1f;
                    KeepDry();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Default reverb failed: " + ex.Message);
                Plugin.DefaultReverbPreset.Value = AudioReverbPreset.Off;
            }
        }

        static void KeepDry()
        {
            var sources = UnityEngine.Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            for (int i = 0; i < sources.Length; i++)
            {
                AudioSource source = sources[i];
                if (source == null || _dried.ContainsKey(source.Pointer))
                    continue;
                var group = source.outputAudioMixerGroup;
                string name = group != null ? group.name : null;
                if (name == null || Array.IndexOf(DryGroups, name) < 0)
                    continue;
                _dried[source.Pointer] = new KeyValuePair<AudioSource, float>(source, source.reverbZoneMix);
                source.reverbZoneMix = 0f;
            }

            // Forget destroyed sources.
            if (_dried.Count > 256)
            {
                var dead = new List<IntPtr>();
                foreach (var pair in _dried)
                    if (pair.Value.Key == null)
                        dead.Add(pair.Key);
                foreach (IntPtr key in dead)
                    _dried.Remove(key);
            }
        }

        static void Restore()
        {
            foreach (var pair in _dried)
                if (pair.Value.Key != null)
                    pair.Value.Key.reverbZoneMix = pair.Value.Value;
            _dried.Clear();
        }
    }
}
