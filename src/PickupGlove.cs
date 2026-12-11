using System;
using System.Collections.Generic;
using UnityEngine;

namespace DereliktVR
{
    // Force grab for the game's own pickups lying in a level (ammo boxes, medkits, weapons...),
    // like the one for dropped magazines: point the empty off hand at one (it is marked), grip,
    // and flick the hand back towards you. The pickup then does what pressing B on it does: the
    // game flies it to you and adds it to the inventory (or leaves it if there is no room).
    // Within arm's reach a grip takes it straight away. Dropped magazines and shells, the
    // pouch at your side, the gun in hand and the shotgun's pump all come first.
    static class PickupGlove
    {
        const float Range = 10f;            // how far a pickup can be pulled from
        const float Angle = 35f;            // and how close to the pointing line it must be,
        const float Radius = 0.6f;          // or this close to it (generous for far pickups)
        const float CloseReach = 0.65f;     // closer than this, a grip takes it at once
        const float FlickSpeed = 1.1f;      // hand speed back towards you (m/s) that pulls it in
        const float BlockClearance = 0.25f; // hits this close to the pickup do not block it
        const float ScanInterval = 0.5f;

        static readonly List<Pickups.Pickup> _pickups = new List<Pickups.Pickup>();
        static float _scanAt;
        static Pickups.Pickup _target;
        static Pickups.Pickup _locked;
        static bool _gripWas;
        static bool _failed;

        // True while the off hand points at or holds a pickup, so its grip is the glove's.
        public static bool Busy => _locked != null;

        public static void Tick(object weapon, int offHand, bool driving, bool holstered)
        {
            if (_failed)
                return;
            try
            {
                Run(weapon, offHand, driving, holstered);
            }
            catch (Exception ex)
            {
                _failed = true;
                _target = _locked = null;
                Plugin.Log.LogWarning("Force grab for pickups is off: " + ex.Message);
            }
        }

        static void Run(object weapon, int offHand, bool driving, bool holstered)
        {
            if (!driving || Climbing.Active || !OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
            {
                _target = _locked = null;
                _gripWas = false;
                return;
            }

            OpenXr.ControllerHand off = offHand == 0 ? left : right;
            bool grip = off.SqueezeHeld;
            bool pressed = grip && !_gripWas;
            _gripWas = grip;
            if (!off.GripValid || !HeadPosePatch.TryMapTracked(off.GripPosition, off.GripRotation, out Vector3 hand, out Quaternion handRotation))
            {
                _target = _locked = null;
                return;
            }

            if (_locked != null)
            {
                if (!grip || !Usable(_locked))
                {
                    _locked = null;
                    return;
                }
                VrHud.SetGravityMarker(true, Centre(_locked), 0.85f + 0.1f * Mathf.Sin(Time.unscaledTime * 14f));
                // The flick: the hand snapping back towards you along the line from the
                // pickup, back against where it points, or up.
                Vector3 velocity = GunMods.HandVelocity;
                Vector3 toHand = hand - Centre(_locked);
                Vector3 back = -(handRotation * Quaternion.Euler(Plugin.GunPitch.Value, 0f, 0f) * Vector3.forward);
                back.y = Mathf.Max(0f, back.y);
                float flick = Mathf.Max(Vector3.Dot(velocity, toHand.normalized),
                    Mathf.Max(back.sqrMagnitude > 1e-4f ? Vector3.Dot(velocity, back.normalized) : 0f, velocity.y / 1.1f));
                if (flick >= FlickSpeed)
                {
                    Take(_locked, offHand, toHand.magnitude);
                    _locked = null;
                }
                return;
            }

            // The off hand is someone else's: holding or pointing at a magazine, at the pouch,
            // steadying the gun, or on the pump.
            bool elsewhere = GunMods.OffHandBusy || GunMods.PointingAtMagazine
                || (!holstered && (GunMods.AtSide(off, offHand) || ControllerPose.InBarrelZone(hand) || ShotgunPump.InReach(hand, out _)));
            if (elsewhere)
            {
                _target = null;
                return;
            }

            if (!grip)
            {
                Pickups.Pickup aimed = Aimed(hand, handRotation);
                if (aimed != null && (_target == null || aimed.Pointer != _target.Pointer))
                    OpenXr.OpenXrControllers.Pulse(offHand, 0.01f, 0.15f);
                _target = aimed;
            }

            if (_target == null || !Usable(_target))
            {
                _target = null;
                return;
            }

            VrHud.SetGravityMarker(true, Centre(_target), 1f);
            if (!pressed)
                return;

            float distance = (Centre(_target) - hand).magnitude;
            if (distance <= CloseReach)
            {
                Take(_target, offHand, distance);
                _target = null;
                return;
            }

            _locked = _target;
            _target = null;
            OpenXr.OpenXrControllers.Pulse(offHand, 0.03f, 0.5f);
        }

        // As pressing B on it: the game flies it in and adds it to the inventory.
        static void Take(Pickups.Pickup pickup, int offHand, float distance)
        {
            string name = pickup.gameObject.name;
            pickup.Interact();
            OpenXr.OpenXrControllers.Pulse(offHand, 0.04f, 0.6f);
            Plugin.Log.LogInfo("Force grab: took " + name + " from " + distance.ToString("0.00") + " m.");
        }

        static Pickups.Pickup Aimed(Vector3 hand, Quaternion handRotation)
        {
            if (Time.unscaledTime >= _scanAt)
            {
                _scanAt = Time.unscaledTime + ScanInterval;
                _pickups.Clear();
                var found = UnityEngine.Object.FindObjectsByType<Pickups.Pickup>(FindObjectsSortMode.None);
                for (int i = 0; i < found.Length; i++)
                    if (found[i] != null)
                        _pickups.Add(found[i]);
            }

            Vector3 direction = handRotation * Quaternion.Euler(Plugin.GunPitch.Value, 0f, 0f) * Vector3.forward;
            Pickups.Pickup best = null;
            float bestScore = float.MaxValue;
            for (int i = 0; i < _pickups.Count; i++)
            {
                Pickups.Pickup p = _pickups[i];
                if (!Usable(p))
                    continue;
                Vector3 to = Centre(p) - hand;
                float distance = to.magnitude;
                if (distance > Range)
                    continue;
                float score;
                if (distance <= CloseReach)
                {
                    score = distance / CloseReach - 1f;
                }
                else
                {
                    float angle = Vector3.Angle(direction, to);
                    float along = Vector3.Dot(to, direction);
                    float off = along > 0f ? (to - direction * along).magnitude : float.MaxValue;
                    if (angle > Angle && off > Radius)
                        continue;
                    score = angle;
                }
                if (score < bestScore && (distance <= CloseReach || !Blocked(hand, Centre(p))))
                {
                    best = p;
                    bestScore = score;
                }
            }
            return best;
        }

        static bool Usable(Pickups.Pickup p)
        {
            return p != null && p.gameObject != null && p.gameObject.activeInHierarchy && !p.WasPickedUp && !p.IsDestroyed;
        }

        static Vector3 Centre(Pickups.Pickup p)
        {
            Renderer r = p.GetComponentInChildren<Renderer>(false);
            return r != null ? r.bounds.center : p.transform.position;
        }

        static bool Blocked(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float distance = d.magnitude;
            if (distance <= 0.01f)
                return false;
            var hits = Physics.RaycastAll(from, d / distance, distance, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c != null && !c.CompareTag("Player") && (hits[i].point - to).magnitude > BlockClearance)
                    return true;
            }
            return false;
        }
    }
}
