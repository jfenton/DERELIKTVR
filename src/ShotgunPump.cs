using System;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // Pump action: after each shot the shotgun will not fire again until the off hand grips the
    // pump (the fore-end under the barrel), slides it back and pushes it forward again. The pump
    // follows the hand, with the rack sound; the game's own pump animation after a shot is replaced.
    static class ShotgunPump
    {
        // Hand to pump to take hold of it, and how far from it the hand lets go; both grow with
        // the weapon size (at 1.3x the old fixed 0.14 m missed most grips, made 0.16-0.21 m out).
        const float BaseReach = 0.15f;
        const float BaseLeave = 0.25f;
        static float Size => Mathf.Clamp(Plugin.WeaponScale.Value, 0.25f, 3f);
        public static float Reach => BaseReach * Size;
        static float Leave => BaseLeave * Size;
        const float Travel = 0.0405f;       // pump stroke in the shotgun's local units (from the game's animation)
        const float BackAt = 0.8f;          // fraction of the stroke that counts as fully back
        const float HomeAt = 0.5f;          // and as forward again

        static IntPtr _gun;
        static Transform _pump;
        static Vector3 _rest;
        // The rack: the slam near the start of the game's shotgun reload sound, played at each
        // end of the stroke (back, then forward) for the chuck-chuck.
        static AudioClip _rack;
        static AudioSource _audio;
        const float RackStart = 0.12f, RackLength = 0.3f;
        const float BackBoost = 1.05f;      // the back stroke: 5% louder and 5% higher
        const float BackStretch = 1.5f;     // and 1.5x longer at the same pitch (time-stretched)
        static AudioClip _rackBack;
        static float _volume = 1f;

        static bool _needsPump;
        static bool _holding;
        static float _anchor;
        static float _offset;
        static bool _back;
        static bool _backWhileNeeded;
        static bool _gripWas;
        // Pulled fully back: the pump is let go of and springs home by itself; it is not taken
        // again until the grip is released.
        static bool _waitRelease;
        static float _releasedAt;
        static float _dryClickAt;
        const float ReturnDelay = 0.1f;     // let go part way: the pump stays put this long,
        const float ReturnTime = 0.08f;     // then springs home over this long

        public static void Apply(Harmony harmony)
        {
            try
            {
                var fire = AccessTools.Method(typeof(Weapons.WeaponShotgun), nameof(Weapons.WeaponShotgun.TryToFire));
                harmony.Patch(fire, prefix: new HarmonyMethod(typeof(ShotgunPump), nameof(FirePrefix)),
                    postfix: new HarmonyMethod(typeof(ShotgunPump), nameof(FirePostfix)));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Shotgun pump action was not set up: " + ex.Message);
            }
        }

        // Called after the gun has been placed each frame (after the game's animation).
        // Distance from a hand to where the pump is taken hold of, for the grip log and the
        // grab-zone display; infinity without a shotgun in hand.
        public static bool InReach(Vector3 hand, out float distance)
        {
            distance = float.PositiveInfinity;
            if (!TryGetZone(out _))
                return false;
            distance = PumpDistance(hand, out _);
            return distance <= Reach;
        }

        public static bool TryGetZoneSpace(out Transform space, out Vector3 localCentre)
        {
            space = null;
            localCentre = _rest;
            if (_pump == null || _pump.parent == null || _gun == IntPtr.Zero || !_pump.gameObject.activeInHierarchy)
                return false;
            space = _pump.parent;
            return true;
        }

        public static bool TryGetZone(out Vector3 centre)
        {
            centre = Vector3.zero;
            if (_pump == null || _pump.parent == null || _gun == IntPtr.Zero || !_pump.gameObject.activeInHierarchy)
                return false;
            centre = _pump.parent.TransformPoint(_rest);
            return true;
        }

        // The loading port: under the receiver, just behind the pump's rear end at rest.
        static Bounds _pumpBounds;
        static IntPtr _boundsFor;
        const float PortBehindPump = 0.03f;

        public static bool TryGetPort(out Vector3 port)
        {
            port = Vector3.zero;
            if (_pump == null || _pump.parent == null || _gun == IntPtr.Zero || !_pump.gameObject.activeInHierarchy)
                return false;
            Transform parent = _pump.parent;
            if (!EnsureBounds())
                return false;

            Vector3 rear = parent.TransformPoint(new Vector3(_pumpBounds.center.x, _pumpBounds.min.y, _pumpBounds.min.z));
            Vector3 forward = parent.TransformDirection(Vector3.forward).normalized;
            port = rear - forward * PortBehindPump * Mathf.Clamp(Plugin.WeaponScale.Value, 0.25f, 3f);
            return true;
        }

        // The pump's mesh bounds in its parent's space, at its rest position.
        static bool EnsureBounds()
        {
            if (_boundsFor != _pump.Pointer)
            {
                MeshFilter filter = _pump.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null)
                    return false;
                Bounds b = filter.sharedMesh.bounds;
                // The pump's mesh bounds in its parent's space, at its rest position.
                Matrix4x4 m = Matrix4x4.TRS(_rest, _pump.localRotation, _pump.localScale);
                Bounds pb = new Bounds(m.MultiplyPoint3x4(b.center), Vector3.zero);
                for (int i = 0; i < 8; i++)
                    pb.Encapsulate(m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents,
                        new Vector3((i & 1) != 0 ? 1f : -1f, (i & 2) != 0 ? 1f : -1f, (i & 4) != 0 ? 1f : -1f))));
                _pumpBounds = pb;
                _boundsFor = _pump.Pointer;
                Plugin.Log.LogInfo("Shotgun loading port behind the pump (pump " + pb.min.z.ToString("0.000") + " to "
                    + pb.max.z.ToString("0.000") + " long, " + pb.min.y.ToString("0.000") + " to " + pb.max.y.ToString("0.000") + " high, local).");
            }
            return true;
        }

        // How far a hand is from the pump: from the line along its middle, end to end (at
        // rest), not from its centre point. The pump is long; measured from its centre, a grip
        // on either end of it missed. offset: where the hand is from that line, in the gun's
        // axes (x right, y up, z forward), for the log.
        static float PumpDistance(Vector3 hand, out Vector3 offset)
        {
            offset = Vector3.zero;
            if (_pump == null || _pump.parent == null || !EnsureBounds())
                return float.PositiveInfinity;
            Transform parent = _pump.parent;
            Vector3 a = parent.TransformPoint(new Vector3(_pumpBounds.center.x, _pumpBounds.center.y, _pumpBounds.min.z));
            Vector3 b = parent.TransformPoint(new Vector3(_pumpBounds.center.x, _pumpBounds.center.y, _pumpBounds.max.z));
            Vector3 ab = b - a;
            float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector3.Dot(hand - a, ab) / ab.sqrMagnitude) : 0.5f;
            Vector3 d = hand - (a + ab * t);
            offset = new Vector3(Vector3.Dot(d, parent.right.normalized), Vector3.Dot(d, parent.up.normalized), Vector3.Dot(d, parent.forward.normalized));
            return d.magnitude;
        }

        // The grab zone in the pump's parent space, for the grab-zone display: the pump's
        // length, grown by the reach all round.
        public static bool TryGetZoneBounds(out Transform space, out Bounds local)
        {
            space = null;
            local = default;
            if (_pump == null || _pump.parent == null || _gun == IntPtr.Zero || !_pump.gameObject.activeInHierarchy || !EnsureBounds())
                return false;
            space = _pump.parent;
            Vector3 s = space.lossyScale;
            Vector3 reach = new Vector3(Reach / Mathf.Max(1e-4f, Mathf.Abs(s.x)), Reach / Mathf.Max(1e-4f, Mathf.Abs(s.y)), Reach / Mathf.Max(1e-4f, Mathf.Abs(s.z)));
            local = new Bounds(new Vector3(_pumpBounds.center.x, _pumpBounds.center.y, _pumpBounds.center.z),
                new Vector3(0f, 0f, _pumpBounds.size.z) + reach * 2f);
            return true;
        }

        public static void Update(object weapon, int offHand, bool driving, bool holstered)
        {
            try
            {
                Tick(weapon, offHand, driving, holstered);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Shotgun pump update failed: " + ex.Message);
            }
        }

        static void Tick(object weapon, int offHand, bool driving, bool holstered)
        {
            if (!(weapon is Component component) || component == null)
            {
                _holding = false;
                return;
            }

            var shotgun = component.TryCast<Weapons.WeaponShotgun>();
            if (shotgun == null)
            {
                _holding = false;
                return;
            }

            if (!Find(shotgun))
                return;

            bool wasHolding = _holding;
            float offset = 0f;
            Diagnose(offHand, driving, holstered);
            if (driving && !holstered && !Climbing.Active
                && OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
            {
                OpenXr.ControllerHand off = offHand == 0 ? left : right;
                if (off.SqueezeHeld && off.GripValid && !GunMods.OffHandBusy
                    && HeadPosePatch.TryMapTracked(off.GripPosition, off.GripRotation, out Vector3 hand, out _))
                {
                    Transform parent = _pump.parent;
                    Vector3 rest = parent.TransformPoint(_rest);
                    float z = parent.InverseTransformPoint(hand).z;
                    float toPump = PumpDistance(hand, out _);
                    if (!_holding && !_waitRelease && toPump <= Reach)
                    {
                        Plugin.Log.LogInfo("Took hold of the pump " + toPump.ToString("0.00") + " m from it.");
                        _holding = true;
                        _anchor = z;
                    }
                    else if (_holding && (hand - parent.TransformPoint(_pump.localPosition)).magnitude > Leave)
                    {
                        Plugin.Log.LogInfo("Let go of the pump: the hand moved " + (hand - parent.TransformPoint(_pump.localPosition)).magnitude.ToString("0.00")
                            + " m from it (limit " + Leave.ToString("0.00") + ").");
                        _holding = false;
                    }

                    if (_holding)
                    {
                        // Forward of where it was taken just moves the anchor: the pump stops
                        // at its forward end.
                        if (z > _anchor)
                            _anchor = z;
                        offset = Mathf.Clamp(z - _anchor, -Travel, 0f);
                    }
                }
                else
                {
                    _holding = false;
                    if (!off.SqueezeHeld)
                        _waitRelease = false;
                }
            }
            else
            {
                _holding = false;
            }

            if (wasHolding && !_holding)
                _releasedAt = Time.unscaledTime;
            if (!_holding && _offset < 0f)
            {
                // Let go of part way: it stays a moment, then springs home.
                offset = Time.unscaledTime - _releasedAt < ReturnDelay
                    ? _offset
                    : Mathf.MoveTowards(_offset, 0f, Travel / ReturnTime * Time.unscaledDeltaTime);
            }

            _offset = offset;
            _pump.localPosition = _rest + new Vector3(0f, 0f, offset);

            if (!_back && offset <= -Travel * BackAt)
            {
                _back = true;
                _backWhileNeeded = _needsPump;
                // Cocked on the pull; the pump stays in the hand and must come at least halfway
                // forward before it can cock again.
                _needsPump = false;
                OpenXr.OpenXrControllers.Pulse(offHand, 0.03f, 0.5f);
                PlayBack();
            }
            else if (_back && offset >= -Travel * HomeAt)
            {
                _back = false;
                _needsPump = false;
                OpenXr.OpenXrControllers.Pulse(offHand, 0.04f, 0.7f);
                OpenXr.OpenXrControllers.Pulse(1 - offHand, 0.03f, 0.4f);
                // Already cocked: racking it again makes no forward clack.
                if (_backWhileNeeded)
                    PlayRack(RackStart, RackLength * ReturnLength);
            }
        }

        // Each off-hand grip press with the shotgun in hand: whether it took the pump, and if
        // not, why (logged once per press).
        static void Diagnose(int offHand, bool driving, bool holstered)
        {
            if (!OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
                return;
            OpenXr.ControllerHand off = offHand == 0 ? left : right;
            bool pressed = off.SqueezeHeld && !_gripWas;
            _gripWas = off.SqueezeHeld;
            if (!pressed || _holding)
                return;
            string distance = "untracked";
            if (off.GripValid && HeadPosePatch.TryMapTracked(off.GripPosition, off.GripRotation, out Vector3 hand, out _) && _pump != null && _pump.parent != null)
            {
                float d = PumpDistance(hand, out Vector3 o);
                distance = d.ToString("0.00") + " m (" + (o.z * 100f).ToString("0") + " cm ahead, " + (o.y * 100f).ToString("0") + " cm up, "
                    + (o.x * 100f).ToString("0") + " cm right)";
            }
            Plugin.Log.LogInfo("Pump check on grip: hand " + distance + " from the pump (reach " + Reach.ToString("0.00") + "), driving " + driving
                + ", holstered " + holstered + ", climbing " + Climbing.Active + ", off hand busy " + GunMods.OffHandBusy
                + ", needs pumping " + _needsPump + ", pump offset " + _offset.ToString("0.000") + ", time scale " + Time.timeScale.ToString("0.00") + ".");
        }

        // The pump is the shotgun model's "Cylinder", the part its pump animation moves.
        static bool Find(Weapons.WeaponShotgun shotgun)
        {
            if (_gun == shotgun.Pointer && _pump != null)
                return true;
            _gun = shotgun.Pointer;
            _pump = null;
            _needsPump = false;
            _back = false;
            _holding = false;
            var transforms = shotgun.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform t = transforms[i];
                if (t.name == "Cylinder" && t.parent != null && t.parent.name.Equals("shotgun", StringComparison.OrdinalIgnoreCase))
                {
                    _pump = t;
                    break;
                }
            }

            if (_pump == null)
            {
                Plugin.Log.LogWarning("No pump found on " + shotgun.name + "; pump action is off for it.");
                return false;
            }

            _rest = new Vector3(_pump.localPosition.x, _pump.localPosition.y, 0.09147821f);

            _rack = shotgun.reloadSound;
            _rackBack = StretchedRack(_rack);
            var go = new GameObject("DereliktVR.PumpSound");
            go.transform.SetParent(_pump, false);
            _audio = go.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            // Mixed like the gun's own sounds.
            AudioSource own = shotgun.GetComponentInChildren<AudioSource>(true);
            if (own != null)
            {
                _audio.outputAudioMixerGroup = own.outputAudioMixerGroup;
                _audio.spatialBlend = own.spatialBlend;
                _audio.volume = own.volume;
                _volume = own.volume;
                _audio.rolloffMode = own.rolloffMode;
                _audio.minDistance = own.minDistance;
                _audio.maxDistance = own.maxDistance;
            }

            Plugin.Log.LogInfo("Pump action on " + shotgun.name + (_rack != null ? " with rack sound " + _rack.name : " (no rack sound)") + ".");
            return true;
        }

        // The back stroke: the rack slice stretched in time, at the same pitch as before.
        static void PlayBack()
        {
            if (_audio == null || _rackBack == null)
            {
                PlayRack(RackStart, RackLength, BackBoost);
                return;
            }
            _audio.Stop();
            _audio.volume = Mathf.Min(_volume, 1f / BackBoost) * BackBoost;
            _audio.pitch = BackBoost;
            _audio.clip = _rackBack;
            _audio.time = 0f;
            _audio.Play();
        }

        static AudioClip StretchedRack(AudioClip rack)
        {
            if (rack == null)
                return null;
            try
            {
                rack.LoadAudioData();
                int channels = rack.channels;
                int frequency = rack.frequency;
                int start = (int)(RackStart * frequency);
                int frames = Mathf.Min((int)(RackLength * frequency), rack.samples - start);
                if (channels <= 0 || frames <= 0)
                    return null;
                var il2 = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float>(frames * channels);
                if (!rack.GetData(il2, start))
                {
                    Plugin.Log.LogWarning("Rack sound " + rack.name + " cannot be read (load type " + rack.loadType + "); back stroke keeps the plain sound.");
                    return null;
                }
                var source = new float[frames * channels];
                for (int i = 0; i < source.Length; i++)
                    source[i] = il2[i];
                float[] stretched = TimeStretch(source, channels, frequency, BackStretch);
                int outFrames = stretched.Length / channels;
                AudioClip clip = AudioClip.Create("DereliktVR.RackBack", outFrames, channels, frequency, false);
                var data = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float>(stretched.Length);
                for (int i = 0; i < stretched.Length; i++)
                    data[i] = stretched[i];
                clip.SetData(data, 0);
                clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                Plugin.Log.LogInfo("Pump back-stroke sound stretched " + BackStretch + "x (" + (frames / (float)frequency).ToString("0.00")
                    + " s to " + (outFrames / (float)frequency).ToString("0.00") + " s).");
                return clip;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Stretching the rack sound failed: " + ex.Message);
                return null;
            }
        }

        // WSOLA: overlap-adds windowed grains read at 1/factor speed, each nudged to the offset
        // that best continues the previous grain, so the length changes and the pitch does not.
        static float[] TimeStretch(float[] src, int channels, int frequency, float factor)
        {
            int frames = src.Length / channels;
            int n = Mathf.Max(64, (int)(0.025f * frequency) & ~1);
            int hs = n / 2;
            float ha = hs / factor;
            int tolerance = n / 4;
            int outFrames = (int)(frames * factor);
            var dst = new float[outFrames * channels];
            var weight = new float[outFrames];
            var window = new float[n];
            for (int i = 0; i < n; i++)
                window[i] = 0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * i / n);

            int previous = 0;
            for (int k = 0; k * hs < outFrames; k++)
            {
                int ideal = (int)(k * ha);
                int best = Mathf.Clamp(ideal, 0, frames - 1);
                if (k > 0)
                {
                    int natural = previous + hs;
                    float bestScore = float.MinValue;
                    for (int offset = -tolerance; offset <= tolerance; offset++)
                    {
                        int candidate = ideal + offset;
                        if (candidate < 0 || candidate >= frames)
                            continue;
                        float score = 0f;
                        for (int i = 0; i < n; i += 2)
                        {
                            int a = candidate + i;
                            int b = natural + i;
                            if (a >= frames || b >= frames)
                                break;
                            score += Mono(src, a, channels) * Mono(src, b, channels);
                        }
                        if (score > bestScore)
                        {
                            bestScore = score;
                            best = candidate;
                        }
                    }
                }

                for (int i = 0; i < n; i++)
                {
                    int o = k * hs + i;
                    int s = best + i;
                    if (o >= outFrames || s >= frames)
                        break;
                    float w = window[i];
                    for (int c = 0; c < channels; c++)
                        dst[o * channels + c] += src[s * channels + c] * w;
                    weight[o] += w;
                }
                previous = best;
            }

            for (int o = 0; o < outFrames; o++)
            {
                if (weight[o] > 1e-6f)
                    for (int c = 0; c < channels; c++)
                        dst[o * channels + c] /= weight[o];
            }
            return dst;
        }

        static float Mono(float[] src, int frame, int channels)
        {
            float sum = 0f;
            for (int c = 0; c < channels; c++)
                sum += src[frame * channels + c];
            return sum;
        }

        const float ReturnLength = 0.49f;   // the forward (return) clack, about half length

        static void PlayRack(float start, float length, float boost = 1f, float volume = 1f)
        {
            if (_audio == null || _rack == null || start >= _rack.length)
                return;
            _audio.Stop();
            // Volume tops out at 1: the base is kept low enough for the boost to show.
            _audio.volume = Mathf.Min(_volume, 1f / BackBoost) * boost * volume;
            _audio.pitch = boost;
            _audio.clip = _rack;
            _audio.time = start;
            _audio.Play();
            _audio.SetScheduledEndTime(AudioSettings.dspTime + length / boost);
        }

        // Not pumped (or the pump not home): the trigger just clicks.
        static bool FirePrefix(Weapons.WeaponShotgun __instance, ref float __result)
        {
            try
            {
                if (__instance == null || __instance.Pointer != _gun || _pump == null)
                    return true;
                if (!_needsPump)
                    return true;
                __result = 0f;
                ShotLog.Blocked(_needsPump ? "the shotgun needs pumping" : "the shotgun's pump is not home");
                if (Time.unscaledTime >= _dryClickAt)
                {
                    _dryClickAt = Time.unscaledTime + 0.35f;
                    __instance.PlayNoAmmoSound();
                }

                return false;
            }
            catch
            {
                return true;
            }
        }

        static void FirePostfix(Weapons.WeaponShotgun __instance, float __result)
        {
            if (__result > 0f && __instance != null && __instance.Pointer == _gun)
                _needsPump = true;
        }
    }
}
