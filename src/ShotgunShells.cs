using System;
using UnityEngine;

namespace DereliktVR
{
    // Shotgun shells, one at a time. They are handled like magazines by GunMods (held,
    // dropped, lying where they fell, picked up again, pulled in with the gravity glove); this
    // is what is particular to them: the look, taking one from the pouch (its round leaves the
    // reserve then), how it sits in the fingers, and pushing it into the loading port under
    // the receiver, just behind the pump, which gives the shotgun that one round (no reload
    // animation). Pumping still chambers as before.
    static class ShotgunShells
    {
        public const string Name = "Shotgun_Shell";
        const float ShellLength = 0.07f;    // drawn length of a shell (before the weapon size)
        const float InsertReach = 0.06f;    // shell tip this close to the port goes in (scaled with the weapon size)
        const string ShellMesh = "Casing_shotgun_five_sided";
        const string InsertClip = "475195__sheyvan__metal-click";
        const string InsertLayer = "Shotgun_BenelliM3_ShellCasing_001";

        static Mesh _mesh;
        static Material _material;
        static AudioSource _audio;
        static AudioClip _click, _layer;
        static bool _searched;
        static float _loggedNearAt;
        static float _fullBuzzAt;

        public static Mesh Mesh => _mesh;

        // Shell size relative to the mesh, before the weapon size.
        public static float MeshScale => _mesh != null && _mesh.bounds.size.x > 1e-4f ? ShellLength / _mesh.bounds.size.x : 1f;

        public static Weapons.WeaponShotgun AsShotgun(object weapon)
        {
            return weapon is Component c && c != null ? c.TryCast<Weapons.WeaponShotgun>() : null;
        }

        // Pinched in the fingers, pointing forward out of the fist: the object's offset and
        // turn in hand space.
        public static void HeldPose(float size, out Vector3 position, out Quaternion rotation)
        {
            rotation = Quaternion.FromToRotation(Vector3.right, Vector3.forward);
            Vector3 tip = new Vector3(0f, -0.01f, 0.06f) * size;
            Vector3 centre = tip - Vector3.forward * (ShellLength * 0.5f * size);
            float scale = MeshScale * size;
            Vector3 meshCentre = _mesh != null ? _mesh.bounds.center : Vector3.zero;
            position = centre - rotation * (meshCentre * scale);
        }

        // A shell from the pouch, its round out of the reserve; null when there are none.
        public static GameObject TakeFromPouch(Weapons.WeaponShotgun shotgun, int offHand, out Weapons.WeaponType type)
        {
            type = shotgun.WeaponType;
            if (!Prepare(shotgun))
                return null;
            if (GunMods.TakeFromReserve(1, type) < 1)
            {
                Plugin.Log.LogInfo("No shotgun shells left in the reserve.");
                OpenXr.OpenXrControllers.Pulse(offHand, 0.01f, 0.15f);
                return null;
            }

            var go = new GameObject("DereliktVR.ShotgunShell");
            Renderer gunRenderer = shotgun.GetComponentInChildren<Renderer>(false);
            go.layer = gunRenderer != null ? gunRenderer.gameObject.layer : shotgun.gameObject.layer;
            go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            MeshRenderer renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material != null ? _material : gunRenderer != null ? gunRenderer.sharedMaterial : null;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            go.transform.localScale = Vector3.one * MeshScale * Mathf.Clamp(Plugin.WeaponScale.Value, 0.25f, 3f);
            OpenXr.OpenXrControllers.Pulse(offHand, 0.03f, 0.4f);
            Plugin.Log.LogInfo("Took a shotgun shell from the pouch (" + shotgun.CurrentAmmo + "/" + shotgun.ActualAmmoCapacity + " loaded).");
            return go;
        }

        // The shell's mesh and look: the shotgun's own ejected casing, or the casing mesh by name.
        static bool Prepare(Weapons.WeaponShotgun shotgun)
        {
            if (_mesh != null)
                return true;
            try
            {
                Component casing = shotgun.casingPrefab;
                if (casing != null)
                {
                    MeshFilter filter = casing.GetComponentInChildren<MeshFilter>(true);
                    MeshRenderer renderer = casing.GetComponentInChildren<MeshRenderer>(true);
                    if (filter != null && filter.sharedMesh != null)
                    {
                        _mesh = filter.sharedMesh;
                        _material = renderer != null ? renderer.sharedMaterial : null;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("The shotgun's casing could not be read: " + ex.Message);
            }

            if (_mesh == null && !_searched)
            {
                _searched = true;
                var meshes = Resources.FindObjectsOfTypeAll<Mesh>();
                for (int i = 0; i < meshes.Length; i++)
                {
                    if (meshes[i] != null && meshes[i].name == ShellMesh)
                    {
                        _mesh = meshes[i];
                        break;
                    }
                }
            }

            if (_mesh == null)
            {
                Plugin.Log.LogWarning("No shotgun shell mesh found; shells from the hip are off.");
                return false;
            }
            Plugin.Log.LogInfo("Shotgun shells use mesh " + _mesh.name + (_material != null ? " with " + _material.name : "") + ".");
            return true;
        }

        // The held shell at the loading port: its round goes into the tube. True when it went in
        // (the shell is used up).
        public static bool TryInsert(object weapon, Transform shell, int offHand)
        {
            Weapons.WeaponShotgun shotgun = AsShotgun(weapon);
            if (shotgun == null || _mesh == null || !ShotgunPump.TryGetPort(out Vector3 port))
                return false;
            Bounds b = _mesh.bounds;
            Vector3 tip = shell.TransformPoint(new Vector3(b.max.x, b.center.y, b.center.z));
            float size = Mathf.Clamp(Plugin.WeaponScale.Value, 0.25f, 3f);
            float distance = (tip - port).magnitude;
            if (distance > InsertReach * size)
            {
                if (distance < InsertReach * size * 2f && Time.unscaledTime >= _loggedNearAt)
                {
                    _loggedNearAt = Time.unscaledTime + 1f;
                    Vector3 local = Quaternion.Inverse(shotgun.transform.rotation) * (tip - port);
                    Plugin.Log.LogInfo("Shell tip " + (distance * 100f).ToString("0") + " cm from the loading port ("
                        + (local.z * 100f).ToString("0") + " cm ahead, " + (local.y * 100f).ToString("0") + " cm up, "
                        + (local.x * 100f).ToString("0") + " cm right).");
                }
                return false;
            }

            int before = shotgun.CurrentAmmo;
            if (before >= shotgun.ActualAmmoCapacity)
            {
                // Full: the shell stays in the hand.
                if (Time.unscaledTime >= _fullBuzzAt)
                {
                    _fullBuzzAt = Time.unscaledTime + 0.6f;
                    OpenXr.OpenXrControllers.Pulse(offHand, 0.01f, 0.2f);
                    Plugin.Log.LogInfo("The shotgun is full (" + before + "); the shell stays in the hand.");
                }
                return false;
            }

            shotgun.AddBullet(1);
            if (shotgun.CurrentAmmo != before + 1)
                shotgun._currentAmmo = before + 1;
            Plugin.Log.LogInfo("Shell into " + shotgun.name + ": " + before + " -> " + shotgun.CurrentAmmo + " loaded.");
            OpenXr.OpenXrControllers.Pulse(offHand, 0.05f, 0.7f);
            OpenXr.OpenXrControllers.Pulse(1 - offHand, 0.04f, 0.45f);
            Click(shotgun, port);
            return true;
        }

        // A firm metal click with the shell's own clink under it, at full volume.
        static void Click(Weapons.WeaponShotgun shotgun, Vector3 port)
        {
            if (_click == null)
                _click = GunMods.FindClip(InsertClip);
            if (_layer == null)
                _layer = GunMods.FindClip(InsertLayer);
            if (_audio == null)
            {
                var go = new GameObject("DereliktVR.ShellSound");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _audio = go.AddComponent<AudioSource>();
                _audio.playOnAwake = false;
                AudioSource own = shotgun.audioSource;
                if (own != null)
                {
                    _audio.outputAudioMixerGroup = own.outputAudioMixerGroup;
                    _audio.spatialBlend = own.spatialBlend;
                    _audio.rolloffMode = own.rolloffMode;
                    _audio.maxDistance = own.maxDistance;
                }
                _audio.minDistance = 1f;
                _audio.volume = 1f;
            }
            _audio.transform.position = port;
            AudioClip main = _click != null ? _click : shotgun.noAmmoSound;
            if (main != null)
                _audio.PlayOneShot(main, 1f);
            if (_layer != null)
                _audio.PlayOneShot(_layer, 0.8f);
        }
    }
}
