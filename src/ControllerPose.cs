using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    static class ControllerPose
    {
        static readonly string[] TwoHanded =
        {
            "WeaponAssaultRifle",
            "WeaponAlienRiffle",
            "WeaponShotgun",
            "WeaponGrenadeLauncher"
        };

        static bool _resolved;
        static bool _loggedPlace;
        static bool _loggedFailure;
        static Type _playerType;
        static Type _weaponsType;
        static MemberRef _characterField;
        static MemberRef _weaponRootField;
        static MemberRef _mountField;
        static MemberRef _weaponCameraField;
        static MemberRef _recoilField;
        static MemberRef _fovField;
        static MemberRef _zoomField;
        static MemberRef _aimAnimField;
        static MemberRef _aimingField;
        static MemberRef _switchingField;
        static MethodInfo _currentWeapon;
        static MethodInfo _fireOn;
        static MethodInfo _fireOff;
        static MethodInfo _aimOn;
        static MethodInfo _aimOff;
        static MethodInfo _reload;
        static MethodInfo _next;
        static MethodInfo _previous;
        static MemberRef _cameraTransformField;
        static MemberRef _aimingOriginField;

        static object _player;
        static object _weapons;
        static bool _holding;
        static Vector3 _savedRootPosition;
        static Quaternion _savedRootRotation;
        static Vector3 _savedMountPosition;
        static Quaternion _savedMountRotation;
        static bool _savedMount;
        static Transform _aimProxy;

        sealed class SavedOrigin
        {
            public Transform Origin;
            public Vector3 Position;
            public Quaternion Rotation;
        }

        public static void Apply(Harmony harmony)
        {
            try
            {
                _weaponsType = Il2.FindType("Weapons.WeaponsController");
                _playerType = Il2.FindType("Player.PlayerController");
                Type sway = Il2.FindType("Player.PlayerWeaponSwayReference");
                Type weapon = Il2.FindType("Weapons.Weapon");
                Type projectile = Il2.FindType("Weapons.ProjectileWeapon");
                Type wrench = Il2.FindType("Weapons.WeaponWrench");
                Type haptics = Il2.FindType("Core.HapticsFeature");
                if (_weaponsType == null || _playerType == null || weapon == null)
                {
                    Plugin.Log.LogError("Weapon types were not found. Controllers will not drive the guns.");
                    return;
                }

                Patch(harmony, _weaponsType, "Update", nameof(UpdatePrefix), null);
                Patch(harmony, _weaponsType, "LateUpdate", null, nameof(LatePrefix));
                Patch(harmony, _weaponsType, "HandleVerticalAngle", nameof(SkipCameraMotion), null);
                Patch(harmony, _weaponsType, "UpdateWeaponBob", nameof(SkipCameraMotion), null);
                Patch(harmony, _weaponsType, "AimOn", null, nameof(AimPostfix));
                Patch(harmony, _weaponsType, "AimOff", null, nameof(AimPostfix));
                if (sway != null)
                    Patch(harmony, sway, "Update", nameof(SkipSway), null);

                MethodInfo aim = AccessTools.Method(weapon, "SetAimDirection");
                if (aim != null)
                    TryPatch(harmony, aim, nameof(AimDirectionPrefix), null);

                if (projectile != null)
                {
                    _cameraTransformField = Il2.Field(projectile, "_cameraTransform");
                    MethodInfo shoot = AccessTools.Method(projectile, "GetShootingDirection");
                    if (shoot != null)
                        TryPatch(harmony, shoot, nameof(ProjectilePrefix), null);
                }

                if (wrench != null)
                    _aimingOriginField = Il2.Field(wrench, "aimingOrigin");

                const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                Type[] types;
                try
                {
                    types = weapon.Assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException load)
                {
                    types = load.Types;
                }

                int firePatches = 0;
                for (int typeIndex = 0; typeIndex < types.Length; typeIndex++)
                {
                    Type type = types[typeIndex];
                    if (type == null || type.IsAbstract || !weapon.IsAssignableFrom(type))
                        continue;
                    MethodInfo fire = type.GetMethod("TryToFire", declared);
                    if (fire == null || fire.IsAbstract)
                        continue;
                    string prefix = type == wrench ? nameof(WrenchPrefix) : nameof(BeforeShot);
                    string postfix = type == wrench ? nameof(WrenchPostfix) : nameof(AfterShot);
                    if (TryPatch(harmony, fire, prefix, postfix))
                        firePatches++;
                }

                Plugin.Log.LogInfo("Patched " + firePatches + " weapon fire methods.");

                if (haptics != null)
                {
                    MethodInfo received = AccessTools.Method(haptics, "MessageReceived");
                    if (received != null)
                        TryPatch(harmony, received, nameof(HapticPrefix), null);
                }

                MethodInfo late = AccessTools.Method(_playerType, "LateUpdate");
                if (late != null)
                    TryPatch(harmony, late, null, nameof(AfterHead));

                Plugin.Log.LogInfo("Patched controller weapon poses.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("Controller patches were not applied: " + ex.Message);
            }
        }

        static void Patch(Harmony harmony, Type type, string method, string prefix, string postfix)
        {
            MethodInfo target = AccessTools.Method(type, method);
            if (target == null)
            {
                Plugin.Log.LogWarning(type.Name + "." + method + " was not found.");
                return;
            }

            TryPatch(harmony, target, prefix, postfix);
        }

        static bool TryPatch(Harmony harmony, MethodInfo target, string prefix, string postfix)
        {
            try
            {
                harmony.Patch(target,
                    prefix: prefix != null ? new HarmonyMethod(typeof(ControllerPose), prefix) : null,
                    postfix: postfix != null ? new HarmonyMethod(typeof(ControllerPose), postfix) : null);
                return true;
            }
            catch (Exception ex)
            {
                Exception inner = ex;
                while (inner.InnerException != null)
                    inner = inner.InnerException;
                Plugin.Log.LogWarning("Could not patch " + target.DeclaringType.Name + "." + target.Name + ": " + inner.Message);
                return false;
            }
        }

        static void UpdatePrefix(object __instance)
        {
            try
            {
                Remember(__instance);
                if (!Driving())
                {
                    Release();
                    return;
                }

                ApplyInput();
                Place();
            }
            catch (Exception ex)
            {
                Warn("Controller update failed: " + ex.Message);
            }
        }

        static void LatePrefix(object __instance)
        {
            try
            {
                Remember(__instance);
                if (Driving())
                    Place();
                else
                    Release();
            }
            catch (Exception ex)
            {
                Warn("Controller late update failed: " + ex.Message);
            }
        }

        static void AfterHead(object __instance)
        {
            try
            {
                _player = __instance;
                if (Driving())
                    Place();
            }
            catch (Exception ex)
            {
                Warn("Controller pose after head tracking failed: " + ex.Message);
            }
        }

        static bool SkipCameraMotion(object __instance)
        {
            try
            {
                Remember(__instance);
                return !Driving();
            }
            catch (Exception ex)
            {
                Warn("Controller motion skip failed: " + ex.Message);
                return true;
            }
        }

        static bool SkipSway()
        {
            try
            {
                return !Driving();
            }
            catch (Exception ex)
            {
                Warn("Controller sway skip failed: " + ex.Message);
                return true;
            }
        }

        static void BeforeShot()
        {
            try
            {
                if (Driving())
                    Place();
            }
            catch (Exception ex)
            {
                Warn("Controller shot pose failed: " + ex.Message);
            }
        }

        static void AimPostfix(object __instance)
        {
            try
            {
                Remember(__instance);
                if (!Driving())
                    return;
                RestoreFov();
                KillZoom(ResetAccuracy: !_aiming());
            }
            catch (Exception ex)
            {
                Warn("Controller aim restore failed: " + ex.Message);
            }
        }

        static void AimDirectionPrefix(object __instance, ref Vector3 shootPosition, ref Vector3 forward, ref Vector3 right, ref Vector3 up)
        {
            try
            {
                if (!Driving())
                    return;
                Place();
                Vector3 position;
                Quaternion rotation;
                if (!TryDominantAim(out position, out rotation))
                    return;

                Transform muzzle = Muzzle(__instance);
                if (muzzle != null)
                    position = muzzle.position;
                shootPosition = position;
                forward = rotation * Vector3.forward;
                right = rotation * Vector3.right;
                up = rotation * Vector3.up;
            }
            catch (Exception ex)
            {
                Warn("Controller aim direction failed: " + ex.Message);
            }
        }

        static void ProjectilePrefix(object __instance)
        {
            try
            {
                if (_cameraTransformField == null)
                    return;
                if (!Driving() || !TryDominantAim(out Vector3 position, out Quaternion rotation))
                {
                    if (_aimProxy != null && _cameraTransformField.GetValue(__instance) as Transform == _aimProxy)
                        _cameraTransformField.SetValue(__instance, null);
                    return;
                }

                Transform proxy = AimProxy();
                proxy.SetPositionAndRotation(position, rotation);
                _cameraTransformField.SetValue(__instance, proxy);
            }
            catch (Exception ex)
            {
                Warn("Controller projectile aim failed: " + ex.Message);
            }
        }

        static void WrenchPrefix(object __instance, ref SavedOrigin __state)
        {
            try
            {
                if (Driving())
                    Place();
                if (_aimingOriginField == null || !Driving() || !TryDominantAim(out Vector3 position, out Quaternion rotation))
                    return;
                Transform origin = _aimingOriginField.GetValue(__instance) as Transform;
                Transform weapon = ((Component)__instance).transform;
                if (origin == null || weapon == null || IsDescendant(origin, weapon))
                    return;

                __state = new SavedOrigin
                {
                    Origin = origin,
                    Position = origin.position,
                    Rotation = origin.rotation
                };
                origin.SetPositionAndRotation(position, rotation);
            }
            catch (Exception ex)
            {
                Warn("Controller wrench aim failed: " + ex.Message);
            }
        }

        // TryToFire returns the weapon's recoil force when a shot actually fired and 0 when it
        // did not (empty, still cycling), so it is the signal for a fire haptic.
        static void AfterShot(float __result)
        {
            FireHaptic(__result);
        }

        static void FireHaptic(float recoil)
        {
            try
            {
                float strength = Plugin.FireHaptics.Value;
                if (recoil <= 0f || strength <= 0f || !OpenXr.OpenXrControllers.IsAttached || !Driving())
                    return;

                // Recoil forces sit roughly in 0..10 across the arsenal; heavier guns kick harder.
                float amplitude = Mathf.Clamp01(strength * (0.5f + 0.5f * Mathf.Clamp01(recoil / 6f)));
                float duration = 0.04f + 0.04f * Mathf.Clamp01(recoil / 6f);
                bool swap = Plugin.SwapHands.Value;
                int gunHand = swap ? 0 : 1;
                OpenXr.OpenXrControllers.Pulse(gunHand, duration, amplitude);

                // A two-handed gun kicks the steadying hand too.
                object weapon = CurrentWeapon();
                if (weapon != null && IsTwoHanded(Il2.ClassName(weapon))
                    && OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right)
                    && (swap ? right : left).SqueezeHeld)
                    OpenXr.OpenXrControllers.Pulse(1 - gunHand, duration, amplitude * 0.6f);
            }
            catch (Exception ex)
            {
                Warn("Fire haptic failed: " + ex.Message);
            }
        }

        static void WrenchPostfix(ref SavedOrigin __state, float __result)
        {
            FireHaptic(__result);
            try
            {
                if (__state == null || __state.Origin == null)
                    return;
                __state.Origin.SetPositionAndRotation(__state.Position, __state.Rotation);
            }
            catch (Exception ex)
            {
                Warn("Controller wrench restore failed: " + ex.Message);
            }
        }

        static void HapticPrefix(object message)
        {
            try
            {
                // The patched method's parameter is the base Message wrapper; reflection needs
                // the actual PlayHapticImpulseMessage class.
                if (message == null || Il2.ClassName(message) != "PlayHapticImpulseMessage" || !OpenXr.OpenXrControllers.IsAttached)
                    return;
                message = Il2.Actual(message);

                object impulse = message.GetType().GetProperty("Impulse")?.GetValue(message, null);
                if (impulse == null)
                    return;
                PropertyInfo valid = impulse.GetType().GetProperty("IsValid");
                if (valid != null && valid.GetValue(impulse, null) is bool ok && !ok)
                    return;

                float high = Value(impulse, "HighMotor");
                float duration = Value(impulse, "Duration");
                float intensity = Value(message, "Intensity");
                if (intensity <= 0f)
                    intensity = 1f;
                float amplitude = high > 0f ? high * intensity : intensity;
                if (amplitude <= 0f)
                    return;

                int hand = Plugin.SwapHands != null && Plugin.SwapHands.Value ? 0 : 1;
                OpenXr.OpenXrControllers.Pulse(hand, duration, Mathf.Clamp01(amplitude));
            }
            catch (Exception ex)
            {
                Warn("Controller haptics failed: " + ex.Message);
            }
        }

        static void ApplyInput()
        {
            OpenXr.ControllerHand left;
            OpenXr.ControllerHand right;
            if (!OpenXr.OpenXrControllers.TryRead(out left, out right))
                return;

            bool swap = Plugin.SwapHands != null && Plugin.SwapHands.Value;
            OpenXr.ControllerHand dominant = swap ? left : right;
            OpenXr.ControllerHand off = swap ? right : left;
            OpenXr.OpenXrControllers.ConsumeEdges();
            if (_player == null || !HeadPosePatch.AllowsTracking(_player))
                return;

            if (dominant.FirePressed)
                Call(_fireOn, "OnFireOn");
            if (dominant.FireReleased)
                Call(_fireOff, "OnFireOff");
            if (dominant.AimPressed)
                Call(_aimOn, "OnAimOn");
            if (dominant.AimReleased)
                Call(_aimOff, "OnAimOff");
            if (dominant.ReloadPressed || off.ReloadPressed)
                Call(_reload, "OnReload");
            // Only the turning stick flicks weapons: the movement stick's vertical axis is walking.
            OpenXr.ControllerHand turning = Plugin.RightStickMove.Value ? off : dominant;
            if (dominant.WeaponPressed || turning.StickNext)
                Call(_next, "OnNextWeapon");
            if (off.WeaponPressed || turning.StickPrevious)
                Call(_previous, "OnPreviousWeapon");
        }

        static void Call(MethodInfo method, string name)
        {
            if (method == null)
                method = AccessTools.Method(_playerType, name);
            if (name == "OnFireOn")
                _fireOn = method;
            else if (name == "OnFireOff")
                _fireOff = method;
            else if (name == "OnAimOn")
                _aimOn = method;
            else if (name == "OnAimOff")
                _aimOff = method;
            else if (name == "OnReload")
                _reload = method;
            else if (name == "OnNextWeapon")
                _next = method;
            else if (name == "OnPreviousWeapon")
                _previous = method;
            if (method != null && _player != null)
                method.Invoke(_player, null);
        }

        static bool Driving()
        {
            if (!Plugin.Enabled.Value || _player == null || _weapons == null)
                return false;
            if (!HeadPosePatch.AllowsTracking(_player) || !HeadPosePatch.TryGetRecenter(out _, out _))
                return false;
            OpenXr.ControllerHand left;
            OpenXr.ControllerHand right;
            if (!OpenXr.OpenXrControllers.TryRead(out left, out right))
                return false;
            bool swap = Plugin.SwapHands != null && Plugin.SwapHands.Value;
            return (swap ? left : right).GripValid;
        }

        static void Place()
        {
            if (!Resolve() || _weapons == null)
                return;
            Transform body = Body();
            Transform root = _weaponRootField.GetValue(_weapons) as Transform;
            if (body == null || root == null)
                return;

            OpenXr.ControllerHand left;
            OpenXr.ControllerHand right;
            if (!OpenXr.OpenXrControllers.TryRead(out left, out right))
                return;
            bool swap = Plugin.SwapHands != null && Plugin.SwapHands.Value;
            OpenXr.ControllerHand dominant = swap ? left : right;
            OpenXr.ControllerHand off = swap ? right : left;
            if (!dominant.GripValid)
                return;

            Vector3 gripPosition;
            Quaternion gripRotation;
            if (!Map(dominant.GripPosition, dominant.GripRotation, body, out gripPosition, out gripRotation))
                return;

            // The OpenXR grip pose points along the handle, which tilts the barrel up; pitch
            // it forward about the grip so the gun lines up with the hand. Positive X in Unity
            // tips the muzzle down.
            Quaternion rotation = gripRotation * Quaternion.Euler(Plugin.GunPitch.Value, 0f, 0f);
            object weapon = CurrentWeapon();
            if (weapon != null && IsTwoHanded(Il2.ClassName(weapon)))
            {
                Vector3 offPosition;
                Quaternion offRotation;
                if (off.SqueezeHeld && off.GripValid && Map(off.GripPosition, off.GripRotation, body, out offPosition, out offRotation))
                {
                    Vector3 direction = offPosition - gripPosition;
                    if (direction.sqrMagnitude > 0.0004f)
                        rotation = Quaternion.LookRotation(direction, gripRotation * Vector3.up);
                }
                else if (dominant.AimValid && Map(dominant.AimPosition, dominant.AimRotation, body, out _, out Quaternion aimRotation))
                {
                    rotation = aimRotation;
                }
            }

            Transform mount = _mountField != null ? _mountField.GetValue(_weapons) as Transform : null;
            if (!_holding)
            {
                _savedRootPosition = root.localPosition;
                _savedRootRotation = root.localRotation;
                if (mount != null)
                {
                    _savedMountPosition = mount.localPosition;
                    _savedMountRotation = mount.localRotation;
                    _savedMount = true;
                }

                _holding = true;
            }

            bool switching = _switchingField != null && _switchingField.GetValue(_weapons) is bool value && value;
            if (!switching && weapon is Component gun && mount != null && gun.transform.parent != mount)
                gun.transform.SetParent(mount, false);

            root.SetPositionAndRotation(gripPosition, rotation);
            if (mount != null && mount != root)
            {
                mount.localRotation = _savedMountRotation;
                mount.localPosition = _savedMountPosition;
            }

            if (weapon is Component held)
            {
                Vector3 local = held.transform.localPosition;
                local.x = 0f;
                local.y = 0f;
                local.z = 0f;
                held.transform.localPosition = local;

                // The mount keeps its flat-screen hip offset from the camera, which left the
                // gun hanging away from the hand and orbiting it. Shift the root so the gun's
                // own origin sits on the grip, then add recoil on top.
                root.position += gripPosition - held.transform.position;
                // Dialled in game with - and =, along the gun's own barrel axis.
                root.position += rotation * new Vector3(0f, 0f, Plugin.GunOffsetZ.Value);
                Vector3 recoil = _recoilField != null && _recoilField.GetValue(_weapons) is Vector3 kick ? kick : Vector3.zero;
                local.z = recoil.z;
                held.transform.localPosition = local;
            }

            RestoreFov();
            KillZoom(ResetAccuracy: !_aiming());
            if (!_loggedPlace)
            {
                _loggedPlace = true;
                Plugin.Log.LogInfo("Controller grip is driving the weapon.");
            }
        }

        static void Release()
        {
            if (!_holding)
                return;
            Transform root = _weapons != null && _weaponRootField != null ? _weaponRootField.GetValue(_weapons) as Transform : null;
            if (root != null)
            {
                root.localPosition = _savedRootPosition;
                root.localRotation = _savedRootRotation;
            }

            Transform mount = _weapons != null && _mountField != null ? _mountField.GetValue(_weapons) as Transform : null;
            if (_savedMount && mount != null)
            {
                mount.localPosition = _savedMountPosition;
                mount.localRotation = _savedMountRotation;
            }

            _holding = false;
        }

        static bool TryDominantAim(out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            Transform body = Body();
            if (body == null || !OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
                return false;
            bool swap = Plugin.SwapHands != null && Plugin.SwapHands.Value;
            OpenXr.ControllerHand dominant = swap ? left : right;
            if (!dominant.AimValid)
                return false;
            return Map(dominant.AimPosition, dominant.AimRotation, body, out position, out rotation);
        }

        // Controllers share the camera's tracking origin. Anchoring them to the character
        // controller put them relative to the capsule pivot (near the floor) and ignored
        // the recenter heading's effect on position.
        static bool Map(Vector3 trackedPosition, Quaternion trackedRotation, Transform body, out Vector3 worldPosition, out Quaternion worldRotation)
        {
            return HeadPosePatch.TryMapTracked(trackedPosition, trackedRotation, out worldPosition, out worldRotation);
        }

        static void RestoreFov()
        {
            if (_fovField == null || _weaponCameraField == null || _weapons == null)
                return;
            if (!(_fovField.GetValue(_weapons) is float fov) || fov < 1f)
                return;
            Camera camera = _weaponCameraField.GetValue(_weapons) as Camera;
            if (camera != null)
                camera.fieldOfView = fov;
        }

        static void KillZoom(bool ResetAccuracy)
        {
            if (_zoomField == null || _weapons == null)
                return;
            object sequence = _zoomField.GetValue(_weapons);
            if (sequence != null)
            {
                // DOTween's Kill is an extension method, so call it directly.
                if (sequence is DG.Tweening.Tween tween)
                    DG.Tweening.TweenExtensions.Kill(tween, false);
                _zoomField.SetValue(_weapons, null);
                if (ResetAccuracy)
                {
                    object weapon = CurrentWeapon();
                    AccessTools.Method(weapon != null ? weapon.GetType() : null, "ResetAccuracy")?.Invoke(weapon, null);
                }
            }

            if (_aimAnimField != null)
                _aimAnimField.SetValue(_weapons, false);
        }

        static bool _aiming()
        {
            return _aimingField != null && _weapons != null && _aimingField.GetValue(_weapons) is bool aiming && aiming;
        }

        static Transform Muzzle(object weapon)
        {
            if (weapon == null)
                return null;
            MemberRef flash = Il2.Field(weapon.GetType(), "muzzleFlash");
            if (flash != null && flash.GetValue(weapon) is Component particles && particles != null)
                return particles.transform;
            MemberRef origin = Il2.Field(weapon.GetType(), "projectileOrigin");
            if (origin != null && origin.GetValue(weapon) is Transform projectile && projectile != null)
                return projectile;
            if (weapon is Component component)
            {
                Transform[] children = component.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < children.Length; i++)
                {
                    string name = children[i].name;
                    if (name.IndexOf("muzzle", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("barrel", StringComparison.OrdinalIgnoreCase) >= 0)
                        return children[i];
                }
            }

            return null;
        }

        static Transform AimProxy()
        {
            if (_aimProxy != null)
                return _aimProxy;
            var proxy = new GameObject("DereliktVR.AimProxy");
            proxy.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(proxy);
            _aimProxy = proxy.transform;
            return _aimProxy;
        }

        static object CurrentWeapon()
        {
            if (_currentWeapon == null || _weapons == null)
                return null;
            // GetCurrentWeapon is declared to return Weapon; the actual class (WeaponShotgun,
            // RangeWeapon, ...) decides two-handed grips, muzzle lookup and ResetAccuracy.
            return Il2.Actual(_currentWeapon.Invoke(_weapons, null));
        }

        static bool IsTwoHanded(string name)
        {
            for (int i = 0; i < TwoHanded.Length; i++)
            {
                if (TwoHanded[i] == name)
                    return true;
            }

            return false;
        }

        static Transform Body()
        {
            if (_player == null || _characterField == null)
                return null;
            Component body = _characterField.GetValue(_player) as Component;
            return body != null ? body.transform : null;
        }

        static void Remember(object weapons)
        {
            if (weapons == null)
                return;
            _weapons = weapons;
            if (_playerType == null)
                _playerType = Il2.FindType("Player.PlayerController");
            if (_playerType == null || !(weapons is Component component))
                return;
            // Re-wrapped as PlayerController so reflection on its members works.
            Component player = component.GetComponent(Il2.TypeOf(_playerType));
            if (player != null)
                _player = Il2.As(player, _playerType);
        }

        static bool Resolve()
        {
            if (_resolved)
                return _weaponRootField != null;
            _resolved = true;
            if (_weaponsType == null)
                _weaponsType = Il2.FindType("Weapons.WeaponsController");
            if (_playerType == null)
                _playerType = Il2.FindType("Player.PlayerController");
            if (_weaponsType == null || _playerType == null)
                return false;

            _weaponRootField = Il2.Field(_weaponsType, "weaponRoot");
            _mountField = Il2.Field(_weaponsType, "defaultWeaponPosition");
            _weaponCameraField = Il2.Field(_weaponsType, "weaponCamera");
            _recoilField = Il2.Field(_weaponsType, "_accumulatedRecoilForce");
            _fovField = Il2.Field(_weaponsType, "_originalFov");
            _zoomField = Il2.Field(_weaponsType, "_zoomSequence");
            _aimAnimField = Il2.Field(_weaponsType, "_isAimingAnimationPlaying");
            _aimingField = Il2.Field(_weaponsType, "_isAiming");
            _switchingField = Il2.Field(_weaponsType, "_isSwitchingWeapon");
            _currentWeapon = AccessTools.Method(_weaponsType, "GetCurrentWeapon");
            _characterField = Il2.Field(_playerType, "_characterController");
            _fireOn = AccessTools.Method(_playerType, "OnFireOn");
            _fireOff = AccessTools.Method(_playerType, "OnFireOff");
            _aimOn = AccessTools.Method(_playerType, "OnAimOn");
            _aimOff = AccessTools.Method(_playerType, "OnAimOff");
            _reload = AccessTools.Method(_playerType, "OnReload");
            _next = AccessTools.Method(_playerType, "OnNextWeapon");
            _previous = AccessTools.Method(_playerType, "OnPreviousWeapon");
            return _weaponRootField != null;
        }

        static bool IsDescendant(Transform child, Transform ancestor)
        {
            Transform cursor = child;
            while (cursor != null)
            {
                if (cursor == ancestor)
                    return true;
                cursor = cursor.parent;
            }

            return false;
        }

        static float Value(object source, string property)
        {
            object raw = source.GetType().GetProperty(property)?.GetValue(source, null);
            return raw is float number ? number : 0f;
        }

        static void Warn(string message)
        {
            if (_loggedFailure)
                return;
            _loggedFailure = true;
            Plugin.Log.LogWarning(message);
        }
    }
}
