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
            "WeaponGrenadeLauncher",
            "WeaponLightningRifle"
        };

        // Held in one hand only; every other gun can be steadied with the off hand.
        static readonly string[] OneHandOnly =
        {
            "WeaponWrench",
            "WeaponAlienArtifact",
            "WeaponRemoteCharges"
        };

        // The off hand must start within this cone (degrees) of the barrel and this distance
        // of the gun hand to take hold; once holding, it may drift a little further. Kept tight
        // so a grip meant for the gravity glove does not take hold of the gun instead.
        // The two-hand grip zone: a cone ahead of the gun hand around the barrel line. Decided
        // once when the off-hand grip is pressed and kept until it is let go. The magazine comes
        // first, and a grip just short of the magazine does nothing rather than two-hand.
        public const float TwoHandGrabAngle = 20f;
        public const float TwoHandGrabDistance = 0.8f;
        const float TwoHandHoldDistance = 0.95f;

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

        // Holster, two-handed hold and the smoothed controller poses.
        static bool _holstered;
        static bool _holsterArmed;
        static bool _twoHanded;
        static bool _aimSent;
        static bool _firing;
        static IntPtr _playerPointer;
        static int _smoothFrame = -1;
        static readonly bool[] _smoothValid = new bool[2];
        static readonly Vector3[] _smoothPosition = new Vector3[2];
        static readonly Quaternion[] _smoothRotation = new Quaternion[2];
        static int _gunFrame = -1;
        static Vector3 _gunPosition;
        static Quaternion _gunRotation = Quaternion.identity;

        public static object WeaponsController => _weapons;

        // The game's own reload of the current weapon.
        public static void Reload()
        {
            Call(_reload, "OnReload");
        }

        // True while the gun is holstered.
        public static bool Holstered => _holstered;

        // True when the controller placed the gun this frame or the last.
        public static bool DrivingNow => _gunFrame >= Time.frameCount - 1;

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
                // Looking at an NPC or something usable lowers the gun with a tween on the
                // weapon root, which fought the tracked pose and made the gun jitter. The hand
                // holds the gun, so the lowering is skipped while it is driving.
                foreach (string lower in new[] { "StartLookingAtNpc", "StopLookingAtNpc", "LowerWeapon", "RaiseWeapon" })
                    Patch(harmony, _weaponsType, lower, nameof(SkipCameraMotion), null);
                Patch(harmony, _weaponsType, "SwitchToWeaponWithIndex", null, nameof(SwitchPostfix));
                Patch(harmony, _weaponsType, "AimOn", null, nameof(AimPostfix));
                Patch(harmony, _weaponsType, "AimOff", null, nameof(AimPostfix));
                if (sway != null)
                    Patch(harmony, sway, "Update", nameof(SkipSway), null);

                MethodInfo aim = AccessTools.Method(weapon, "SetAimDirection");
                if (aim != null)
                    TryPatch(harmony, aim, nameof(AimDirectionPrefix), null);

                // Hitscan guns (pistol, rifle, shotgun, lightning) find their target with a ray
                // the game builds from the head camera; give them the barrel's ray instead.
                Type range = Il2.FindType("Weapons.RangeWeapon");
                MethodInfo aimingPoint = range != null ? AccessTools.Method(range, "GetAimingPoint") : null;
                if (aimingPoint != null)
                    TryPatch(harmony, aimingPoint, nameof(AimingRayPrefix), null);
                else
                    Plugin.Log.LogWarning("RangeWeapon.GetAimingPoint was not found. Hitscan guns will shoot where you look.");

                if (projectile != null)
                {
                    _cameraTransformField = Il2.Field(projectile, "_cameraTransform");
                    MethodInfo shoot = AccessTools.Method(projectile, "GetShootingDirection");
                    if (shoot != null)
                        TryPatch(harmony, shoot, nameof(ProjectilePrefix), null);
                }

                // Older builds aimed the wrench from an aimingOrigin; current ones have none (it
                // swings from the camera). Looked up quietly, so its absence is no warning.
                const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                if (wrench != null && (wrench.GetProperty("aimingOrigin", any) != null || wrench.GetField("aimingOrigin", any) != null))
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

                MethodInfo playerUpdate = AccessTools.Method(_playerType, "Update");
                if (playerUpdate != null)
                    TryPatch(harmony, playerUpdate, nameof(InteractionPrefix), nameof(InteractionPostfix));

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
                bool driving = Driving();
                if (driving)
                    Place();
                UpdateReticle(driving);
                GunMods.Update(CurrentWeapon(), Plugin.SwapHands.Value ? 1 : 0, driving, _holstered);
                ShotgunPump.Update(CurrentWeapon(), Plugin.SwapHands.Value ? 1 : 0, driving, _holstered);
                PickupGlove.Tick(CurrentWeapon(), Plugin.SwapHands.Value ? 1 : 0, driving, _holstered);
                GrabZones.Tick(CurrentWeapon(), Plugin.SwapHands.Value ? 1 : 0, driving && !_holstered);
                SuppressSwitchFlash();
                DisableGunColliders();
                if (Time.unscaledTime >= _muzzleCheckAt)
                {
                    _muzzleCheckAt = Time.unscaledTime + 1f;
                    QuietMuzzleFlashes();
                }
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

        static bool _loggedAimingRay;

        static void AimingRayPrefix(object __instance, ref Ray ray)
        {
            try
            {
                if (!Driving() || !TryDominantAim(out Vector3 position, out Quaternion rotation))
                    return;
                Transform muzzle = Muzzle(__instance);
                ray = new Ray(muzzle != null ? muzzle.position : position, rotation * Vector3.forward);
                if (!_loggedAimingRay)
                {
                    _loggedAimingRay = true;
                    Plugin.Log.LogInfo("Hitscan shots follow the gun barrel.");
                }
            }
            catch (Exception ex)
            {
                Warn("Controller hitscan aim failed: " + ex.Message);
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

                Transform muzzle = Muzzle(__instance);
                if (muzzle != null)
                    position = muzzle.position;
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
                float strength = Plugin.TriggerHaptics.Value;
                if (recoil <= 0f || strength <= 0f || !OpenXr.OpenXrControllers.IsAttached || !Driving())
                    return;

                // Recoil forces sit roughly in 0..10 across the arsenal; heavier guns kick harder.
                float amplitude = Mathf.Clamp01(strength * (0.5f + 0.5f * Mathf.Clamp01(recoil / 6f)));
                float duration = 0.04f + 0.04f * Mathf.Clamp01(recoil / 6f);
                bool swap = Plugin.SwapHands.Value;
                int gunHand = swap ? 0 : 1;
                OpenXr.OpenXrControllers.Pulse(gunHand, duration, amplitude);

                // A gun held in two hands kicks the steadying hand too, harder for rifles.
                if (_twoHanded)
                {
                    object weapon = CurrentWeapon();
                    float share = weapon != null && IsTwoHanded(Il2.ClassName(weapon)) ? 0.6f : 0.35f;
                    OpenXr.OpenXrControllers.Pulse(1 - gunHand, duration, amplitude * share);
                }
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
            if (_player == null || !HeadPosePatch.AllowsTracking(_player) || VrOptions.IsOpen || PuzzleInput.Active)
            {
                if (dominant.FirePressed)
                    ShotLog.Ignored(_player == null ? "no player yet" : VrOptions.IsOpen ? "VR options open" : PuzzleInput.Active ? "a puzzle is open"
                        : "not in gameplay (paused, menu, cinematic or dead)");
                HoldWeaponButtons(dominant, off);
                // X pressed or held over a menu is not a reload or a pause once play resumes.
                _reloadUsed = true;
                _reloadWas = dominant.ReloadHeld || off.ReloadHeld;
                if (_firing)
                {
                    Call(_fireOff, "OnFireOff");
                    _firing = false;
                }

                return;
            }

            // The gun-hand grip only matters at your side: let go there to holster, grab
            // there to draw. Elsewhere the gun stays in the hand without holding the grip.
            // After a draw the hand has to come up out of the hip zone before letting go there
            // holsters again; otherwise releasing the grip while still raising the gun put it
            // straight back.
            // On a ladder the grips climb (Climbing), so they neither holster nor draw.
            bool atHip = AtHip(dominant);
            if (!atHip)
                _holsterArmed = true;
            if (Climbing.Active)
                _holsterArmed = false;
            else if (!_holstered && _holsterArmed && dominant.AimReleased && atHip)
                Holster(swap ? 0 : 1);
            else if (_holstered && dominant.AimPressed && atHip)
                Draw(swap ? 0 : 1);

            // The reload button (X): a tap reloads when let go; held, it opens the game's pause
            // menu instead (the menu button is SteamVR's on Quest and never reaches the game).
            bool reloadHeld = dominant.ReloadHeld || off.ReloadHeld;
            bool reloadTap = false;
            float now = Time.unscaledTime;
            if (reloadHeld && !_reloadWas)
            {
                _reloadDownAt = now;
                _reloadUsed = false;
            }
            else if (reloadHeld && !_reloadUsed && now - _reloadDownAt >= PauseHold)
            {
                _reloadUsed = true;
                OpenXr.OpenXrControllers.Pulse(swap ? 1 : 0, 0.02f, 0.3f);
                VrOptions.OpenPauseMenu();
            }
            else if (!reloadHeld && _reloadWas && !_reloadUsed)
            {
                reloadTap = true;
            }

            _reloadWas = reloadHeld;

            if (_holstered && dominant.FirePressed)
                ShotLog.Ignored("the gun is holstered");
            if (!_holstered)
            {
                if (dominant.FirePressed)
                {
                    Call(_fireOn, "OnFireOn");
                    _firing = true;
                }

                // A gun with a removable magazine drops it; the rest reload as the game does.
                if (reloadTap && !GunMods.Eject(CurrentWeapon(), swap ? 0 : 1))
                    Call(_reload, "OnReload");
            }

            // The game's aim-down-sights is never triggered: its tweens move the gun mount and
            // camera, which fought the tracked gun. Two hands steady the gun physically.

            if (dominant.FireReleased && _firing)
            {
                Call(_fireOff, "OnFireOff");
                _firing = false;
            }
            // Weapons switch only from the weapon button; stick flicks do not switch.
            if (WeaponButton(0, dominant.WeaponHeld, swap ? 0 : 1))
                Call(_next, "OnNextWeapon");
            if (WeaponButton(1, off.WeaponHeld, swap ? 1 : 0))
                Call(_previous, "OnPreviousWeapon");
        }

        // The weapon button (left Y on Touch): a tap switches weapon on release; holding it
        // toggles the flashlight once the hold is long enough, with a tick in that hand.
        const float FlashlightHold = 0.4f;

        const float PauseHold = 0.6f;
        static bool _reloadWas;
        static bool _reloadUsed = true;
        static float _reloadDownAt;
        static readonly bool[] _weaponDown = new bool[2];
        static readonly bool[] _weaponUsed = new bool[2];
        static readonly float[] _weaponDownAt = new float[2];

        static bool WeaponButton(int slot, bool held, int hand)
        {
            bool tap = false;
            float now = Time.unscaledTime;
            if (held && !_weaponDown[slot])
            {
                _weaponDownAt[slot] = now;
                _weaponUsed[slot] = false;
            }
            else if (held && !_weaponUsed[slot] && now - _weaponDownAt[slot] >= FlashlightHold)
            {
                _weaponUsed[slot] = true;
                FlashlightPatch.Toggle();
                OpenXr.OpenXrControllers.Pulse(hand, 0.03f, 0.3f);
            }
            else if (!held && _weaponDown[slot] && !_weaponUsed[slot])
            {
                tap = true;
            }

            _weaponDown[slot] = held;
            return tap;
        }

        // While input is ignored a held weapon button must not count as a tap on release.
        static void HoldWeaponButtons(OpenXr.ControllerHand dominant, OpenXr.ControllerHand off)
        {
            _weaponDown[0] = dominant.WeaponHeld;
            _weaponDown[1] = off.WeaponHeld;
            _weaponUsed[0] = true;
            _weaponUsed[1] = true;
        }

        // The controller is well below the headset: hanging at your side or on your hip.
        static bool AtHip(OpenXr.ControllerHand hand)
        {
            if (!hand.GripValid || !OpenXr.OpenXrRuntime.TryGetRawPose(out _, out Vector3 head))
                return false;
            return head.y - hand.GripPosition.y >= Plugin.HolsterDrop.Value;
        }

        static void Holster(int hand)
        {
            if (_firing)
            {
                Call(_fireOff, "OnFireOff");
                _firing = false;
            }

            if (_aimSent)
            {
                Call(_aimOff, "OnAimOff");
                _aimSent = false;
            }

            _holstered = true;
            _twoHanded = false;
            PlayWeaponSound("holsterWeaponSound");
            OpenXr.OpenXrControllers.Pulse(hand, 0.03f, 0.35f);
            Plugin.Log.LogInfo("Weapon holstered.");
        }

        static void Draw(int hand)
        {
            _holstered = false;
            _holsterArmed = false;
            PlayWeaponSound("raiseWeaponSound");
            OpenXr.OpenXrControllers.Pulse(hand, 0.05f, 0.6f);
            Plugin.Log.LogInfo("Weapon drawn.");
        }

        // The current weapon's own holster / raise clip on its own audio source, as the game
        // plays when switching weapons.
        static void PlayWeaponSound(string clipField)
        {
            try
            {
                object weapon = CurrentWeapon();
                if (weapon == null)
                    return;
                AudioClip clip = Il2.Field(weapon.GetType(), clipField)?.GetValue(weapon) as AudioClip;
                AudioSource source = Il2.Field(weapon.GetType(), "audioSource")?.GetValue(weapon) as AudioSource;
                if (clip == null)
                    return;
                if (source != null && source.isActiveAndEnabled)
                    source.PlayOneShot(clip);
                else if (weapon is Component component)
                    AudioSource.PlayClipAtPoint(clip, component.transform.position);
            }
            catch (Exception ex)
            {
                Warn("Holster sound failed: " + ex.Message);
            }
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
            {
                method.Invoke(_player, null);
                Tutorial.Performed(name == "OnFireOn" ? Gameplay.InputActionType.Fire
                    : name == "OnAimOn" ? Gameplay.InputActionType.Aim
                    : name == "OnReload" ? Gameplay.InputActionType.Reload
                    : name == "OnNextWeapon" ? Gameplay.InputActionType.NextWeapon
                    : name == "OnPreviousWeapon" ? Gameplay.InputActionType.PreviousWeapon
                    : (Gameplay.InputActionType)(-1));
            }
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

            SmoothHands(left, right);
            int dominantIndex = swap ? 0 : 1;
            Vector3 gripPosition;
            Quaternion gripRotation;
            if (!_smoothValid[dominantIndex]
                || !Map(_smoothPosition[dominantIndex], _smoothRotation[dominantIndex], body, out gripPosition, out gripRotation))
                return;

            // The OpenXR grip pose points along the handle, which tilts the barrel up; pitch
            // it forward about the grip so the gun lines up with the hand. Positive X in Unity
            // tips the muzzle down.
            Quaternion rotation = gripRotation * Quaternion.Euler(Plugin.GunPitch.Value, 0f, 0f);
            if (_holstered && TryHipPose(swap, out Vector3 hipPosition, out Quaternion hipRotation))
            {
                gripPosition = hipPosition;
                rotation = hipRotation;
            }

            object weapon = CurrentWeapon();
            string weaponName = weapon != null ? Il2.ClassName(weapon) : null;

            // Two hands: holding the off-hand grip near the barrel points the gun from the gun
            // hand towards the off hand, keeping the gun hand's roll.
            bool twoHanded = false;
            int offIndex = 1 - dominantIndex;
            bool offPressed = OffPressedThisFrame(off.SqueezeHeld);
            if (!off.SqueezeHeld || GunMods.OffHandBusy)
                _offOnBarrel = false;
            float scale = Mathf.Clamp(Plugin.WeaponScale.Value, 0.25f, 3f);
            _zoneGrip = gripPosition;
            _zoneRotation = rotation;
            _zoneScale = scale;
            _zoneFrame = Time.frameCount;
            if (offPressed && !_holstered && !Climbing.Active && weaponName != null && !IsOneHandOnly(weaponName) && !GunMods.OffHandBusy
                && HeadPosePatch.TryMapTracked(off.GripPosition, off.GripRotation, out Vector3 rawOff, out _))
            {
                // The same hand position GunMods uses for the magazine, so the two never both
                // take one press.
                BarrelLocal(weapon, root);
                float toMagazine = GunMods.MagazineDistance(weapon, rawOff);
                bool onMagazine = toMagazine <= 0f;
                bool inCone = InCone(rawOff, out float coneDistance, out float coneAngle);
                bool pump = ShotgunPump.InReach(rawOff, out float toPump);
                _offOnBarrel = !onMagazine && toMagazine > GunMods.TwoHandDeadZone(weapon) && inCone;
                if (_offDecisionFrame != Time.frameCount)
                {
                    _offDecisionFrame = Time.frameCount;
                    Plugin.Log.LogInfo("Off-hand grip on " + weaponName + ": " + coneDistance.ToString("0.00") + " m ahead at "
                        + coneAngle.ToString("0") + " deg off the barrel, magazine "
                        + (float.IsPositiveInfinity(toMagazine) ? "none" : toMagazine.ToString("0.00") + " m past reach")
                        + (float.IsPositiveInfinity(toPump) ? "" : ", pump " + toPump.ToString("0.00") + " m" + (pump ? " (in reach)" : ""))
                        + " -> " + (onMagazine ? "magazine" : _offOnBarrel ? "two hands" : "nothing") + GunMods.MagazineOffset(weapon, rawOff) + ".");
                }
            }

            if (_offOnBarrel && !_holstered && !Climbing.Active && weaponName != null && !IsOneHandOnly(weaponName) && _smoothValid[offIndex]
                && Map(_smoothPosition[offIndex], _smoothRotation[offIndex], body, out Vector3 offPosition, out _))
            {
                Vector3 direction = offPosition - gripPosition;
                float distance = direction.magnitude;
                if (distance > 0.05f && distance <= TwoHandHoldDistance)
                {
                    // Turn the gun so its own barrel line, not the grip's forward axis, runs
                    // to the off hand. On guns whose barrel sits to one side of the grip, the
                    // forward axis put the off hand beside the gun, on whatever stuck out.
                    Quaternion aimed = Quaternion.LookRotation(direction, rotation * Vector3.up);
                    Vector3 barrel = BarrelLocal(weapon, root);
                    rotation = aimed * Quaternion.Inverse(Quaternion.FromToRotation(Vector3.forward, barrel));
                    twoHanded = true;
                }
            }

            _twoHanded = twoHanded;
            _gunPosition = gripPosition;
            _gunRotation = rotation;
            _gunFrame = Time.frameCount;

            Transform mount = _mountField != null ? _mountField.GetValue(_weapons) as Transform : null;
            if (!_holding)
            {
                _savedRootPosition = root.localPosition;
                _savedRootRotation = root.localRotation;
                _savedRootScale = root.localScale;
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

            // Bigger weapons read better in VR. Scaled about the gun's origin, which the shift
            // below puts on the grip, so the hand stays where it is.
            float size = Mathf.Clamp(Plugin.WeaponScale.Value, 0.25f, 3f);
            root.localScale = _savedRootScale * size;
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
                // Items held by their middle rather than a grip (the C4): their origin is far
                // from what is drawn, so the drawn middle goes on the hand.
                if (CentreHeld(weaponName) && TryDrawnCentre(held, out Vector3 drawnLocal))
                    root.position += (gripPosition - held.transform.TransformPoint(drawnLocal)) * 0.5f; // all the way overshot in play; half sits on the controller
                // Dialled in game with - and =, along the gun's own barrel axis.
                root.position += rotation * new Vector3(0f, 0f, Plugin.GunOffsetZ.Value);
                Vector3 recoil = _recoilField != null && _recoilField.GetValue(_weapons) is Vector3 kick ? kick : Vector3.zero;
                local.z = recoil.z;
                held.transform.localPosition = local;

                // Shots and the reticle follow the gun as drawn: its own forward axis, not the
                // weapon root's. The mount between them keeps the game's flat-screen hip turn,
                // which put the ray a few degrees to one side of the barrel.
                Vector3 barrelForward = held.transform.forward;
                _gunRotation = Quaternion.LookRotation(barrelForward, rotation * Vector3.up);
                if (held.Pointer != _loggedAimWeapon)
                {
                    _loggedAimWeapon = held.Pointer;
                    Plugin.Log.LogInfo("Aim for " + Il2.ClassName(weapon) + " follows the drawn barrel ("
                        + Vector3.Angle(rotation * Vector3.forward, barrelForward).ToString("0.0") + " degrees off the weapon root).");
                }
            }

            RestoreFov();
            KillZoom(ResetAccuracy: !_aiming());
            if (!_loggedPlace)
            {
                _loggedPlace = true;
                Plugin.Log.LogInfo("Controller grip is driving the weapon.");
            }
        }

        static IntPtr _loggedAimWeapon;

        static readonly string[] CentreHeldWeapons = { "WeaponRemoteCharges" };
        static IntPtr _drawnWeapon;
        static Vector3 _drawnLocal;
        static bool _drawnValid;

        static bool CentreHeld(string name)
        {
            return name != null && Array.IndexOf(CentreHeldWeapons, name) >= 0;
        }

        // The middle of an item's visible meshes, in its own space; measured once per item.
        static bool TryDrawnCentre(Component held, out Vector3 local)
        {
            local = Vector3.zero;
            if (_drawnWeapon == held.Pointer)
            {
                local = _drawnLocal;
                return _drawnValid;
            }

            var renderers = held.GetComponentsInChildren<Renderer>(false);
            bool any = false;
            Bounds bounds = default;
            string names = "";
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled || (r.TryCast<MeshRenderer>() == null && r.TryCast<SkinnedMeshRenderer>() == null))
                    continue;
                string n = r.gameObject.name;
                if (n.StartsWith("VFX", StringComparison.OrdinalIgnoreCase) || n.StartsWith("DereliktVR.", StringComparison.Ordinal))
                    continue;
                if (!any)
                    bounds = r.bounds;
                else
                    bounds.Encapsulate(r.bounds);
                any = true;
                names += (names.Length > 0 ? ", " : "") + n;
            }

            if (!any)
                return false;
            _drawnWeapon = held.Pointer;
            _drawnLocal = held.transform.InverseTransformPoint(bounds.center);
            _drawnValid = true;
            local = _drawnLocal;
            Plugin.Log.LogInfo("Holding " + held.name + " by its drawn middle (" + names + "), "
                + (bounds.center - held.transform.position).magnitude.ToString("0.00") + " m from its origin.");
            return true;
        }
        static bool _offOnBarrel;
        static bool _offSqueezeWas;
        static bool _offPressed;
        static int _offPressFrame = -1;
        static Vector3 _zoneGrip;
        static Quaternion _zoneRotation = Quaternion.identity;
        static float _zoneScale = 1f;
        static int _zoneFrame = -1;
        static float _barrelLength = 0.3f;

        // True while the off hand holds the barrel (decided when its grip was pressed).
        public static bool OffHandOnBarrel => _offOnBarrel;

        // Place runs several times a frame; the press is counted once.
        static bool OffPressedThisFrame(bool held)
        {
            if (_offPressFrame != Time.frameCount)
            {
                _offPressFrame = Time.frameCount;
                _offPressed = held && !_offSqueezeWas;
                _offSqueezeWas = held;
            }
            return _offPressed;
        }

        static int _offDecisionFrame = -1;

        // The barrel direction of the gun as placed this frame.
        public static bool TryGetBarrel(out Vector3 grip, out Vector3 direction)
        {
            grip = _zoneGrip;
            direction = (_zoneRotation * _barrelLocal).normalized;
            if (direction.sqrMagnitude < 0.5f)
                direction = _zoneRotation * Vector3.forward;
            return _zoneFrame >= Time.frameCount - 1 && !_holstered;
        }

        static bool InCone(Vector3 hand, out float distance, out float angle)
        {
            TryGetBarrel(out Vector3 grip, out Vector3 direction);
            Vector3 to = hand - grip;
            distance = to.magnitude;
            angle = Vector3.Angle(to, direction);
            return distance > 0.05f && distance <= TwoHandGrabDistance && angle <= TwoHandGrabAngle;
        }

        // Whether a hand is in the two-hand zone, for GunMods not to pick out loose magazines
        // when you reach for the barrel.
        public static bool InBarrelZone(Vector3 hand)
        {
            return _zoneFrame >= Time.frameCount - 1 && !_holstered && InCone(hand, out _, out _);
        }
        static Vector3 _savedRootScale = Vector3.one;

        static void Release()
        {
            if (!_holding)
                return;
            Transform root = _weapons != null && _weaponRootField != null ? _weaponRootField.GetValue(_weapons) as Transform : null;
            if (root != null)
            {
                root.localPosition = _savedRootPosition;
                root.localRotation = _savedRootRotation;
                root.localScale = _savedRootScale;
            }

            Transform mount = _weapons != null && _mountField != null ? _mountField.GetValue(_weapons) as Transform : null;
            if (_savedMount && mount != null)
            {
                mount.localPosition = _savedMountPosition;
                mount.localRotation = _savedMountRotation;
            }

            _holding = false;
        }

        // Shots follow the gun as drawn (its barrel), so the reticle, the muzzle and what you
        // see line up, one- or two-handed. Until the gun is placed, the aim pose stands in.
        static bool TryDominantAim(out Vector3 position, out Quaternion rotation)
        {
            if (_gunFrame >= Time.frameCount - 1)
            {
                position = _gunPosition;
                rotation = _gunRotation;
                return true;
            }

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
            // The gun's own barrel-tip point. (The grenade launcher's muzzle-flash effect sits
            // metres off to the side, which turned the gun 90 degrees in two hands.)
            if (weapon is Component gun)
            {
                Transform[] parts = gun.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i].name == "GunMuzzle")
                        return parts[i];
                }
            }

            Type weaponType = weapon.GetType();
            if (!_muzzleFields.TryGetValue(weaponType, out MemberRef[] fields))
            {
                fields = new[] { Il2.Field(weaponType, "muzzleFlash"), Il2.Field(weaponType, "projectileOrigin") };
                _muzzleFields[weaponType] = fields;
            }
            MemberRef flash = fields[0];
            if (flash != null && flash.GetValue(weapon) is Component particles && particles != null)
                return particles.transform;
            MemberRef origin = fields[1];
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

        static readonly System.Collections.Generic.Dictionary<Type, MemberRef[]> _muzzleFields = new System.Collections.Generic.Dictionary<Type, MemberRef[]>();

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

        // A light exponential filter on the raw controller poses, in tracking space so turning
        // and walking never lag. Computed once per frame; Place runs several times a frame.
        static void SmoothHands(OpenXr.ControllerHand left, OpenXr.ControllerHand right)
        {
            if (_smoothFrame == Time.frameCount)
                return;
            _smoothFrame = Time.frameCount;
            float tau = Mathf.Max(0f, Plugin.WeaponSmoothing.Value);
            float alpha = tau <= 0f ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime / tau);
            Smooth(0, left, alpha);
            Smooth(1, right, alpha);
        }

        static void Smooth(int index, OpenXr.ControllerHand hand, float alpha)
        {
            if (!hand.GripValid)
            {
                _smoothValid[index] = false;
                return;
            }

            if (!_smoothValid[index] || alpha >= 1f || (hand.GripPosition - _smoothPosition[index]).sqrMagnitude > 0.25f)
            {
                _smoothPosition[index] = hand.GripPosition;
                _smoothRotation[index] = hand.GripRotation;
            }
            else
            {
                _smoothPosition[index] = Vector3.Lerp(_smoothPosition[index], hand.GripPosition, alpha);
                _smoothRotation[index] = Quaternion.Slerp(_smoothRotation[index], hand.GripRotation, alpha);
            }

            _smoothValid[index] = true;
        }

        static IntPtr _barrelWeapon;
        static Vector3 _barrelLocal = Vector3.forward;

        // Direction from the grip to the muzzle in the gun root's frame, flattened to the
        // barrel's horizontal line (both hands hold below the barrel at a similar height).
        // Measured once per weapon from the placed gun.
        static Vector3 BarrelLocal(object weapon, Transform root)
        {
            if (!(weapon is Component gun) || root == null)
                return Vector3.forward;
            IntPtr pointer = gun.Pointer;
            if (pointer == _barrelWeapon)
                return _barrelLocal;
            Transform muzzle = Muzzle(weapon);
            if (muzzle == null)
                return Vector3.forward;
            Vector3 local = Quaternion.Inverse(root.rotation) * (muzzle.position - gun.transform.position);
            local.y = 0f;
            if (local.z < 0.05f)
                return Vector3.forward;
            _barrelWeapon = pointer;
            float rootScale = Mathf.Max(0.01f, root.lossyScale.x);
            _barrelLength = Mathf.Clamp(local.magnitude / rootScale, 0.1f, 1.2f);
            _barrelLocal = local.normalized;
            Plugin.Log.LogInfo("Two-hand barrel line for " + Il2.ClassName(weapon) + ": " + _barrelLocal.x.ToString("0.000") + ", " + _barrelLocal.z.ToString("0.000") + ".");
            return _barrelLocal;
        }

        // The holster: on the gun-hand side of the waist, below the head and turned with it,
        // muzzle down and grip back. Built in tracking space so it follows you around the room.
        const float HipSide = 0.2f;
        const float HipBelowHead = 0.65f;
        const float HipForward = 0.05f;

        static bool TryHipPose(bool leftHanded, out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (!OpenXr.OpenXrRuntime.TryGetRawPose(out Quaternion head, out Vector3 headPosition))
                return false;
            Vector3 forward = head * Vector3.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f)
                forward = Vector3.forward;
            Quaternion yaw = Quaternion.LookRotation(forward.normalized, Vector3.up);
            Vector3 local = new Vector3(leftHanded ? -HipSide : HipSide, -HipBelowHead, HipForward);
            return Map(headPosition + yaw * local, yaw * Quaternion.Euler(80f, 0f, 0f), null, out position, out rotation);
        }

        // Switching weapons starts the incoming gun's muzzle-flash particles as it is switched
        // on. On a monitor that happens off screen during the raise animation; in the hand it
        // shows as a flash without a shot. Clear them for a moment after each switch.
        const float SwitchFlashWindow = 0.4f;
        static IntPtr _flashWeapon;
        static float _switchedAt = -10f;

        // Switching weapons runs a sequence that lowers the old gun and raises the new one,
        // moving the gun away from the hand mid-switch. In the hand it is finished at once,
        // callbacks included, so the swap (and its sounds) happens straight away.
        static MemberRef _switchSequenceField;
        static bool _loggedSwitch;

        static void SwitchPostfix(object __instance)
        {
            try
            {
                Remember(__instance);
                if (!Driving())
                    return;
                if (_switchSequenceField == null)
                    _switchSequenceField = Il2.Field(_weaponsType, "_switchWeaponSequence");
                if (!(_switchSequenceField?.GetValue(__instance) is DG.Tweening.Tween sequence))
                    return;
                if (!DG.Tweening.TweenExtensions.IsActive(sequence))
                    return;
                DG.Tweening.TweenExtensions.Complete(sequence, true);
                QuietMuzzleFlashes();
                if (!_loggedSwitch)
                {
                    _loggedSwitch = true;
                    Plugin.Log.LogInfo("Weapon switches complete instantly in the hand.");
                }
            }
            catch (Exception ex)
            {
                Warn("Weapon switch finish failed: " + ex.Message);
            }
        }

        // The muzzle-flash particles play on awake, so switching a gun on flashed it. Firing
        // plays them explicitly, so play-on-awake is turned off on every gun's muzzle flash.
        static MemberRef _weaponListField;
        static float _muzzleCheckAt;

        static bool _muzzleQuietUnavailable;

        static void QuietMuzzleFlashes()
        {
            if (_weapons == null || _muzzleQuietUnavailable)
                return;
            try
            {
                QuietMuzzleFlashesNow();
            }
            catch (Exception ex)
            {
                // The game's build strips ParticleSystem play-on-awake access; the switch-flash
                // suppression covers it instead.
                _muzzleQuietUnavailable = true;
                Plugin.Log.LogInfo("Muzzle flash play-on-awake not available: " + ex.Message);
            }
        }

        static void QuietMuzzleFlashesNow()
        {
            if (_weaponListField == null)
                _weaponListField = Il2.Field(_weaponsType, "weapons");
            if (!(_weaponListField?.GetValue(_weapons) is Il2CppSystem.Collections.Generic.List<global::Weapons.Weapon> list))
                return;
            for (int i = 0; i < list.Count; i++)
            {
                global::Weapons.RangeWeapon range = list[i] != null ? list[i].TryCast<global::Weapons.RangeWeapon>() : null;
                ParticleSystem flash = range != null ? range.muzzleFlash : null;
                if (flash == null)
                    continue;
                var systems = flash.GetComponentsInChildren<ParticleSystem>(true);
                for (int j = 0; j < systems.Length; j++)
                {
                    if (systems[j] != null && systems[j].playOnAwake)
                        systems[j].playOnAwake = false;
                }
            }
        }

        static void SuppressSwitchFlash()
        {
            object weapon = CurrentWeapon();
            if (!(weapon is Component gun))
                return;
            if (gun.Pointer != _flashWeapon)
            {
                _flashWeapon = gun.Pointer;
                _switchedAt = Time.unscaledTime;
            }

            if (Time.unscaledTime - _switchedAt > SwitchFlashWindow)
                return;
            var particles = gun.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i] != null && particles[i].isPlaying)
                    particles[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }

        // The tracked gun goes wherever the hand does, through walls and props. Any solid
        // collider on it would shove physics objects about, so solid colliders on the held
        // weapon are switched off. Trigger colliders are left alone, and so is anything on the
        // player's own CharacterController. Rechecked on each switch and once a second, since
        // weapons can be swapped in or rebuilt.
        static IntPtr _colliderWeapon;
        static float _colliderCheckAt;

        static void DisableGunColliders()
        {
            object weapon = CurrentWeapon();
            if (!(weapon is Component gun))
                return;
            float now = Time.unscaledTime;
            if (gun.Pointer == _colliderWeapon && now < _colliderCheckAt)
                return;
            _colliderWeapon = gun.Pointer;
            _colliderCheckAt = now + 1f;

            var colliders = gun.GetComponentsInChildren<Collider>(true);
            int disabled = 0;
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider collider = colliders[i];
                if (collider == null || !collider.enabled || collider.isTrigger || collider.TryCast<CharacterController>() != null)
                    continue;
                collider.enabled = false;
                disabled++;
            }

            if (disabled > 0)
                Plugin.Log.LogInfo("Disabled " + disabled + " solid collider(s) on " + gun.name + ".");
        }

        static bool IsOneHandOnly(string name)
        {
            return Array.IndexOf(OneHandOnly, name) >= 0;
        }

        // The in-world reticle sits where the barrel points, from the muzzle.
        // The reticle ray: down the barrel with a gun drawn, otherwise along the gun hand's
        // pointing ray (a dot). The same ray decides what you are looking at for interaction.
        static void UpdateReticle(bool driving)
        {
            _rayValid = false;
            if (!driving)
            {
                VrHud.SetReticle(false, Vector3.zero, Vector3.forward, null, false);
                return;
            }

            object weapon = !_holstered && _gunFrame >= Time.frameCount - 1 ? CurrentWeapon() : null;
            string name = weapon != null ? Il2.ClassName(weapon) : null;
            bool gun = name != null && name != "WeaponWrench";
            if (gun)
            {
                Transform muzzle = Muzzle(weapon);
                _rayOrigin = muzzle != null ? muzzle.position : _gunPosition;
                _rayDirection = _gunRotation * Vector3.forward;
                _rayValid = true;
            }
            else if (OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
            {
                OpenXr.ControllerHand dominant = Plugin.SwapHands.Value ? left : right;
                if (dominant.AimValid && Map(dominant.AimPosition, dominant.AimRotation, null, out Vector3 position, out Quaternion rotation))
                {
                    _rayOrigin = position;
                    _rayDirection = rotation * Vector3.forward;
                    _rayValid = true;
                }
            }

            if (_rayValid)
                _rayFrame = Time.frameCount;
            Component body = _characterField != null && _player != null ? _characterField.GetValue(_player) as Component : null;
            VrHud.SetReticle(_rayValid, _rayOrigin, _rayDirection, body, !gun);
        }

        static bool _rayValid;
        static int _rayFrame = -1;
        static Vector3 _rayOrigin;
        static Vector3 _rayDirection = Vector3.forward;
        static MemberRef _fpsCameraField;
        static MemberRef _fpsRootField;

        sealed class SavedCamera
        {
            public Transform Camera;
            public Vector3 Position;
            public Quaternion Rotation;
            public Transform Root;
            public Vector3 RootPosition;
            public Quaternion RootRotation;
        }

        // PlayerController.Update decides what you are looking at (interactables, pickups,
        // buttons) from the head camera. For just that call the camera looks along the
        // reticle ray, then it is put back, so the rest of the game still sees the head.
        static void InteractionPrefix(object __instance, ref SavedCamera __state)
        {
            try
            {
                if (!Plugin.Enabled.Value || _rayFrame < Time.frameCount - 2 || !HeadPosePatch.AllowsTracking(__instance))
                    return;
                if (_fpsCameraField == null)
                {
                    _fpsCameraField = Il2.Field(__instance.GetType(), "playerFpsCamera");
                    _fpsRootField = Il2.Field(__instance.GetType(), "_fpsCameraRoot");
                }

                Camera camera = _fpsCameraField?.GetValue(__instance) as Camera;
                Transform root = _fpsRootField?.GetValue(__instance) as Transform;
                if (camera == null && root == null)
                    return;
                // The look check casts from the camera root (the movement state's
                // _fpsCameraRoot) or the camera; put both on the reticle ray.
                Quaternion look = Quaternion.LookRotation(_rayDirection, Vector3.up);
                __state = new SavedCamera();
                if (root != null)
                {
                    __state.Root = root;
                    __state.RootPosition = root.localPosition;
                    __state.RootRotation = root.localRotation;
                    root.SetPositionAndRotation(_rayOrigin, look);
                }

                if (camera != null)
                {
                    Transform transform = camera.transform;
                    __state.Camera = transform;
                    __state.Position = transform.localPosition;
                    __state.Rotation = transform.localRotation;
                    transform.SetPositionAndRotation(_rayOrigin, look);
                }
            }
            catch (Exception ex)
            {
                Warn("Interaction ray failed: " + ex.Message);
            }
        }

        static void InteractionPostfix(SavedCamera __state)
        {
            if (__state == null)
                return;
            if (__state.Root != null)
            {
                __state.Root.localPosition = __state.RootPosition;
                __state.Root.localRotation = __state.RootRotation;
            }

            if (__state.Camera != null)
            {
                __state.Camera.localPosition = __state.Position;
                __state.Camera.localRotation = __state.Rotation;
            }

            if (!_loggedInteraction && (__state.Root != null || __state.Camera != null))
            {
                _loggedInteraction = true;
                Plugin.Log.LogInfo("Interaction follows the reticle ray.");
            }
        }

        static bool _loggedInteraction;

        static bool IsTwoHanded(string name)
        {
            for (int i = 0; i < TwoHanded.Length; i++)
            {
                if (TwoHanded[i] == name)
                    return true;
            }

            return false;
        }

        // The player's body (its CharacterController object), for telling the player's own
        // colliders, on it and under it, apart from the world's.
        public static Transform PlayerBody => Body();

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
            {
                _player = Il2.As(player, _playerType);
                if (player.Pointer != _playerPointer)
                {
                    // A new level or a respawn: start with the gun in hand.
                    _playerPointer = player.Pointer;
                    _holstered = false;
                    _aimSent = false;
                    _firing = false;
                }
            }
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
