using System;
using System.Collections.Generic;
using UnityEngine;

namespace DereliktVR
{
    // A wireframe of the off-hand grab zones on the gun in hand, for tuning: the seated
    // magazine's reach box (green), the two-hand cone (yellow), the shotgun pump's reach
    // (cyan), the shotgun's shell loading port (magenta), the hip pouch (orange: the off hand out between those lines, below the upper ones) and the point the mod measures the off hand from (white). [Controllers]
    // ShowGrabZones, or VR Options.
    static class GrabZones
    {
        const float Thickness = 0.003f;
        static readonly List<GameObject> _bars = new List<GameObject>();
        static readonly Dictionary<string, Material> _materials = new Dictionary<string, Material>();
        static readonly Vector3[] _corners = new Vector3[8];
        static readonly int[] _edges = { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 };
        static int _used;
        static Mesh _cube;
        static Material _base;
        static int _layer;
        static IntPtr _weapon;

        static int _tickFrame = -10;

        // Zones not updated this frame (the game paused, the gun put away) are hidden, not left
        // hanging where they were.
        public static void HideIfStale()
        {
            if (_tickFrame >= Time.frameCount - 1)
                return;
            for (int i = 0; i < _bars.Count; i++)
                if (_bars[i] != null && _bars[i].activeSelf)
                    _bars[i].SetActive(false);
        }

        public static void Tick(object weapon, int offHand, bool active)
        {
            _tickFrame = Time.frameCount;
            _used = 0;
            try
            {
                if (Plugin.ShowGrabZones.Value && active && weapon is Component gun && gun != null && Prepare(gun))
                    DrawZones(weapon, offHand);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Grab zone display failed: " + ex.Message);
                Plugin.ShowGrabZones.Value = false;
            }

            for (int i = _used; i < _bars.Count; i++)
                if (_bars[i] != null && _bars[i].activeSelf)
                    _bars[i].SetActive(false);
        }

        static bool Prepare(Component gun)
        {
            if (_cube == null)
            {
                GameObject probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                _cube = probe.GetComponent<MeshFilter>().sharedMesh;
                UnityEngine.Object.Destroy(probe);
            }

            if (_base == null || _weapon != gun.Pointer)
            {
                _weapon = gun.Pointer;
                Renderer r = gun.GetComponentInChildren<Renderer>(false);
                if (r == null || r.sharedMaterial == null)
                    return _base != null;
                if (_base != r.sharedMaterial)
                {
                    _base = r.sharedMaterial;
                    _materials.Clear();
                }
                _layer = r.gameObject.layer;
            }
            return _base != null;
        }

        static void DrawZones(object weapon, int offHand)
        {
            if (GunMods.TryGetMagazineZone(weapon, out Transform clip, out Bounds bounds, out float reach, out Vector3 shift))
            {
                Vector3 s = clip.lossyScale;
                bounds.extents += new Vector3(reach / Mathf.Max(1e-4f, Mathf.Abs(s.x)),
                    reach / Mathf.Max(1e-4f, Mathf.Abs(s.y)), reach / Mathf.Max(1e-4f, Mathf.Abs(s.z)));
                Box(clip, bounds, shift, "green", new Color(0.2f, 1f, 0.2f));
            }

            if (ControllerPose.TryGetBarrel(out Vector3 grip, out Vector3 direction))
            {
                Color yellow = new Color(1f, 0.85f, 0.1f);
                float length = ControllerPose.TwoHandGrabDistance;
                Vector3 side = Vector3.Cross(direction, Vector3.up);
                if (side.sqrMagnitude < 1e-4f)
                    side = Vector3.Cross(direction, Vector3.right);
                side.Normalize();
                Vector3 up = Vector3.Cross(side, direction).normalized;
                float angle = ControllerPose.TwoHandGrabAngle;
                Bar(grip, grip + direction * length, "yellow", yellow);
                Bar(grip, grip + Quaternion.AngleAxis(angle, up) * direction * length, "yellow", yellow);
                Bar(grip, grip + Quaternion.AngleAxis(-angle, up) * direction * length, "yellow", yellow);
                Bar(grip, grip + Quaternion.AngleAxis(angle, side) * direction * length, "yellow", yellow);
                Bar(grip, grip + Quaternion.AngleAxis(-angle, side) * direction * length, "yellow", yellow);
            }

            if (ShotgunPump.TryGetPort(out Vector3 port))
                Box(null, new Bounds(port, Vector3.one * 0.02f), Vector3.zero, "magenta", new Color(1f, 0.2f, 0.9f));

            if (ShotgunPump.TryGetZoneSpace(out Transform pumpSpace, out Vector3 pumpLocal))
            {
                // The pump's reach (a sphere about its centre), as a box turned with the gun.
                Vector3 s = pumpSpace.lossyScale;
                Vector3 half = new Vector3(ShotgunPump.Reach / Mathf.Max(1e-4f, Mathf.Abs(s.x)),
                    ShotgunPump.Reach / Mathf.Max(1e-4f, Mathf.Abs(s.y)), ShotgunPump.Reach / Mathf.Max(1e-4f, Mathf.Abs(s.z)));
                Box(pumpSpace, new Bounds(pumpLocal, half * 2f), Vector3.zero, "cyan", new Color(0.1f, 0.9f, 1f));
            }

            if (GunMods.TryGetPouchZone(offHand, out Vector3 head, out Vector3 sideWay, out float drop, out float pouchReach, out float pouchAngle))
            {
                Color orange = new Color(1f, 0.5f, 0.05f);
                foreach (float depth in new[] { drop, drop + 0.35f })
                {
                    Vector3 centre = head + Vector3.down * depth;
                    float start = pouchReach / Mathf.Max(0.2f, Mathf.Cos(pouchAngle * Mathf.Deg2Rad));
                    for (int k = -1; k <= 1; k += 2)
                    {
                        Vector3 edge = Quaternion.AngleAxis(pouchAngle * k, Vector3.up) * sideWay;
                        RawBar(centre + edge * start, centre + edge * 0.6f, orange);
                    }
                    RawBar(centre + sideWay * pouchReach, centre + sideWay * 0.6f, orange);
                }
            }

            if (OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
            {
                OpenXr.ControllerHand off = offHand == 0 ? left : right;
                if (off.GripValid && HeadPosePatch.TryMapTracked(off.GripPosition, off.GripRotation, out Vector3 hand, out _))
                    Box(null, new Bounds(hand, Vector3.one * 0.025f), Vector3.zero, "white", Color.white);
            }
        }

        // A bar between two points in tracking space (where the head and hands are read).
        static void RawBar(Vector3 a, Vector3 b, Color color)
        {
            if (HeadPosePatch.TryMapTracked(a, Quaternion.identity, out Vector3 wa, out _)
                && HeadPosePatch.TryMapTracked(b, Quaternion.identity, out Vector3 wb, out _))
                Bar(wa, wb, "orange", color);
        }

        // The edges of a box: local to `t` (or world space without one), then shifted.
        static void Box(Transform t, Bounds b, Vector3 shift, string key, Color color)
        {
            for (int i = 0; i < 8; i++)
            {
                Vector3 local = b.center + Vector3.Scale(b.extents,
                    new Vector3((i & 1) != 0 ? 1f : -1f, (i & 2) != 0 ? 1f : -1f, (i & 4) != 0 ? 1f : -1f));
                _corners[i] = (t != null ? t.TransformPoint(local) : local) + shift;
            }
            for (int i = 0; i < _edges.Length; i += 2)
                Bar(_corners[_edges[i]], _corners[_edges[i + 1]], key, color);
        }

        static void Bar(Vector3 a, Vector3 b, string key, Color color)
        {
            Vector3 d = b - a;
            float length = d.magnitude;
            if (length < 1e-4f)
                return;
            GameObject bar;
            if (_used < _bars.Count && _bars[_used] != null)
            {
                bar = _bars[_used];
            }
            else
            {
                bar = new GameObject("DereliktVR.GrabZone");
                UnityEngine.Object.DontDestroyOnLoad(bar);
                bar.AddComponent<MeshFilter>().sharedMesh = _cube;
                bar.AddComponent<MeshRenderer>();
                if (_used < _bars.Count)
                    _bars[_used] = bar;
                else
                    _bars.Add(bar);
            }
            _used++;

            bar.layer = _layer;
            MeshRenderer renderer = bar.GetComponent<MeshRenderer>();
            Material material = MaterialFor(key, color);
            if (renderer.sharedMaterial != material)
                renderer.sharedMaterial = material;
            bar.transform.SetPositionAndRotation((a + b) * 0.5f, Quaternion.LookRotation(d / length));
            bar.transform.localScale = new Vector3(Thickness, Thickness, length);
            if (!bar.activeSelf)
                bar.SetActive(true);
        }

        static Material MaterialFor(string key, Color color)
        {
            if (_materials.TryGetValue(key, out Material m) && m != null)
                return m;
            m = new Material(_base);
            foreach (string property in new[] { "_Color", "_BaseColor", "_MainColor", "_Tint" })
                if (m.HasProperty(property))
                    m.SetColor(property, color);
            foreach (string texture in new[] { "_MainTex", "_BaseMap", "_AlbedoTexture" })
                if (m.HasProperty(texture))
                    m.SetTexture(texture, Texture2D.whiteTexture);
            _materials[key] = m;
            return m;
        }
    }
}
