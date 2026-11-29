using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace DereliktVR
{
    // The game's HUD and crosshair live on a Screen Space Overlay canvas, which Unity draws
    // straight onto the monitor after every camera, so the headset never saw them.
    //
    // In live VR gameplay StereoRig draws the overlay UI a second time, at full resolution,
    // into a transparent texture that the OpenXR thread shows as a head-locked quad layer.
    // (Drawing the canvas in the 3D scene instead put it through the game's low-resolution
    // PSX rasterizer, which turned small text into blocks.) The game's own crosshair is
    // hidden, because the screen centre means nothing when the gun is in your hand, and a
    // copy of it is placed in the world where the barrel points instead.
    static class VrHud
    {
        // Layer for the in-world reticle, which the player eye cameras add to their mask.
        const int ReticleLayer = 5;
        // Reticle world size per canvas unit, per metre of distance: about the angle one
        // pixel of the crosshair covers on a 1080p monitor.
        const float ReticleUnit = 0.0011f;
        const float ReticleMissDistance = 30f;
        const float ReticleMaxDistance = 80f;

        static Type _hudType;
        static MemberRef _hudRootField;
        static MemberRef _currentCrossHairField;
        static MemberRef _interactCrossHairField;
        static Type _crossHairType;
        static bool _resolved;
        static Component _hud;
        static float _nextSearch;

        static Canvas _canvas;
        static bool _active;
        static readonly List<KeyValuePair<Transform, Vector3>> _hiddenCrossHairs = new List<KeyValuePair<Transform, Vector3>>();

        static GameObject _reticleRoot;
        static GameObject _reticleClone;
        static IntPtr _reticleSource;
        static Transform _head;
        static bool _loggedHud;
        static bool _loggedReticle;
        static bool _loggedFailure;

        // Extra layer the player eye cameras must draw: the reticle.
        public static int EyeLayerMask => 1 << ReticleLayer;

        // True in live VR gameplay with the HUD enabled: StereoRig renders it for the headset.
        public static bool Active => _active;

        static readonly List<UnityEngine.UI.Graphic> _suppressed = new List<UnityEngine.UI.Graphic>();
        static float _nextSuppressScan;

        static void SuppressFullscreen()
        {
            if (Time.unscaledTime >= _nextSuppressScan)
            {
                _nextSuppressScan = Time.unscaledTime + 0.5f;
                var all = UnityEngine.Object.FindObjectsByType<UnityEngine.UI.Graphic>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                for (int i = 0; i < all.Length; i++)
                {
                    UnityEngine.UI.Graphic graphic = all[i];
                    if (graphic == null || graphic.TryCast<TMPro.TMP_Text>() != null || !IsFullscreenOverlay(graphic))
                        continue;
                    if (graphic.transform.root.name.StartsWith("DereliktVR"))
                        continue;
                    bool known = false;
                    for (int j = 0; j < _suppressed.Count && !known; j++)
                        known = _suppressed[j] == graphic;
                    if (!known)
                        _suppressed.Add(graphic);
                }
            }

            for (int i = 0; i < _suppressed.Count; i++)
            {
                if (_suppressed[i] != null && _suppressed[i].enabled)
                    _suppressed[i].enabled = false;
            }
        }

        static void RestoreFullscreen()
        {
            if (_suppressed.Count == 0)
                return;
            for (int i = 0; i < _suppressed.Count; i++)
            {
                if (_suppressed[i] != null)
                    _suppressed[i].enabled = true;
            }

            _suppressed.Clear();
            _nextSuppressScan = 0f;
        }

        static bool IsFullscreenOverlay(UnityEngine.UI.Graphic graphic)
        {
            Canvas canvas = graphic.GetComponentInParent<Canvas>(true);
            Canvas root = canvas != null ? canvas.rootCanvas : null;
            if (root == null || root.renderMode != RenderMode.ScreenSpaceOverlay)
                return false;
            RectTransform rootRect = root.GetComponent<RectTransform>();
            Rect area = rootRect != null ? rootRect.rect : new Rect(0f, 0f, 1f, 1f);
            Vector3 scale = graphic.rectTransform.lossyScale;
            Vector3 rootScale = root.transform.lossyScale;
            float width = graphic.rectTransform.rect.width * scale.x / Mathf.Max(1e-6f, rootScale.x);
            float height = graphic.rectTransform.rect.height * scale.y / Mathf.Max(1e-6f, rootScale.y);
            return width >= area.width * 0.9f && height >= area.height * 0.9f;
        }

        static readonly List<UnityEngine.UI.Graphic> _fades = new List<UnityEngine.UI.Graphic>();
        static float _nextFadeScan;

        // Strongest full-screen dark overlay graphic currently showing, 0 when none.
        static float FadeAlpha()
        {
            if (Time.unscaledTime >= _nextFadeScan)
            {
                _nextFadeScan = Time.unscaledTime + 0.5f;
                ScanFades();
            }

            float strongest = 0f;
            for (int i = 0; i < _fades.Count; i++)
            {
                UnityEngine.UI.Graphic graphic = _fades[i];
                if (graphic == null || !graphic.isActiveAndEnabled)
                    continue;
                Color color = graphic.color;
                if (Mathf.Max(color.r, Mathf.Max(color.g, color.b)) > 0.15f)
                    continue;
                float alpha = color.a * graphic.canvasRenderer.GetInheritedAlpha();
                if (alpha > strongest)
                    strongest = alpha;
            }

            return strongest;
        }

        static void ScanFades()
        {
            _fades.Clear();
            var all = UnityEngine.Object.FindObjectsByType<UnityEngine.UI.Graphic>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < all.Length; i++)
            {
                UnityEngine.UI.Graphic graphic = all[i];
                if (graphic == null || graphic.TryCast<TMPro.TMP_Text>() != null)
                    continue;
                // Fades are plain colour; vignettes and overlays (low health, hazmat) carry an
                // image and must not hide the HUD.
                UnityEngine.UI.Image image = graphic.TryCast<UnityEngine.UI.Image>();
                if (image != null && image.sprite != null && image.sprite.name != "UISprite")
                    continue;
                UnityEngine.UI.RawImage raw = graphic.TryCast<UnityEngine.UI.RawImage>();
                if (raw != null && raw.texture != null)
                    continue;
                Canvas canvas = graphic.GetComponentInParent<Canvas>(true);
                Canvas root = canvas != null ? canvas.rootCanvas : null;
                if (root == null || root.renderMode != RenderMode.ScreenSpaceOverlay)
                    continue;
                RectTransform rootRect = root.GetComponent<RectTransform>();
                Rect area = rootRect != null ? rootRect.rect : new Rect(0f, 0f, 1f, 1f);
                Vector3 scale = graphic.rectTransform.lossyScale;
                Vector3 rootScale = root.transform.lossyScale;
                float width = graphic.rectTransform.rect.width * scale.x / Mathf.Max(1e-6f, rootScale.x);
                float height = graphic.rectTransform.rect.height * scale.y / Mathf.Max(1e-6f, rootScale.y);
                if (width >= area.width * 0.9f && height >= area.height * 0.9f)
                    _fades.Add(graphic);
            }
        }

        // Once a frame from the plugin's Update.
        public static void Tick()
        {
            try
            {
                bool vr = OpenXr.OpenXrRuntime.IsRunning && !StereoRig.ScreenMode && HeadPosePatch.InGameplayNow();
                Component hud = vr ? FindHud() : null;
                Canvas canvas = hud != null ? RootCanvas(hud) : null;
                // A screen fade (level start, teleports) is a full-screen dark image on the
                // overlay UI; in the headset it would be a black panel hanging in front of you,
                // so the HUD layer waits until the fade has cleared.
                // Full-screen overlay images (damage and low-health vignettes, heal flash,
                // hazmat visor, fades) would be a dark or tinted panel behind the HUD in the
                // headset. They are switched off during VR gameplay and restored after.
                bool hudWanted = vr && Plugin.HudInHeadset.Value && canvas != null;
                if (hudWanted)
                    SuppressFullscreen();
                else
                    RestoreFullscreen();
                _active = hudWanted && FadeAlpha() < 0.03f;
                OpenXr.OpenXrRuntime.SetHud(_active, Plugin.HudDistance.Value, Plugin.HudWidth.Value);

                // The game's crosshair sits at the screen centre, which means nothing in a
                // headset: it is always hidden in VR gameplay, reticle or not.
                if (!vr || canvas == null)
                {
                    RestoreFullscreen();
                    RestoreScreenCrossHairs();
                    ShowReticle(false);
                    _canvas = null;
                    return;
                }

                if (_canvas != canvas)
                {
                    RestoreScreenCrossHairs();
                    _canvas = canvas;
                }

                HideScreenCrossHairs(canvas);
                if (!_loggedHud && _active)
                {
                    _loggedHud = true;
                    Plugin.Log.LogInfo("HUD shown in the headset as a full-resolution layer (canvas " + canvas.name + ").");
                }
            }
            catch (Exception ex)
            {
                Fail("HUD update failed: " + ex.Message);
            }
        }

        // From the head pose postfix, once the camera sits at the headset pose.
        public static void Place(Transform head)
        {
            _head = head;
        }

        // From the weapon code each frame, after the gun is placed. dot: no gun in hand, so a
        // plain dot marks where the hand points, unless the game is showing its interact
        // crosshair (something usable is targeted), which is shown instead.
        public static void SetReticle(bool visible, Vector3 origin, Vector3 direction, Component body, bool dot)
        {
            try
            {
                if (!visible || _canvas == null || _head == null || _hud == null)
                {
                    ShowReticle(false);
                    return;
                }

                // Follow the game's crosshair: the current weapon's shape, and hidden when the
                // game hides it (cutscenes, the HUD turned off).
                Component source = CurrentCrossHair();
                bool sourceShown = source != null && source.gameObject.activeInHierarchy;
                bool interact = sourceShown && IsInteractCrossHair(source);
                bool showDot = dot && !interact;
                if (!showDot && !sourceShown)
                {
                    ShowReticle(false);
                    return;
                }

                EnsureRoot();
                if (showDot)
                    EnsureDot();
                else if (!EnsureReticle(source))
                {
                    ShowReticle(false);
                    return;
                }

                if (_reticleClone != null)
                    _reticleClone.SetActive(!showDot);
                if (_dot != null)
                    _dot.SetActive(showDot);

                direction = direction.normalized;
                float hitDistance = ReticleMissDistance;
                RaycastHit[] hits = Physics.RaycastAll(origin, direction, ReticleMaxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                Transform bodyTransform = body != null ? body.transform : null;
                for (int i = 0; i < hits.Length; i++)
                {
                    Collider collider = hits[i].collider;
                    if (collider == null || hits[i].distance <= 0.01f)
                        continue;
                    if (bodyTransform != null && collider.transform.IsChildOf(bodyTransform))
                        continue;
                    if (hits[i].distance < hitDistance)
                        hitDistance = hits[i].distance;
                }

                // Just in front of the surface, facing the eyes, the same apparent size at any
                // distance.
                Vector3 point = origin + direction * Mathf.Max(0.05f, hitDistance - Mathf.Max(0.02f, hitDistance * 0.02f));
                Vector3 view = point - _head.position;
                float range = Mathf.Max(0.1f, view.magnitude);
                Transform reticle = _reticleRoot.transform;
                reticle.SetPositionAndRotation(point, Quaternion.LookRotation(view, _head.up));
                float scale = range * ReticleUnit;
                reticle.localScale = new Vector3(scale, scale, scale);
                ShowReticle(true);
                if (!_loggedReticle)
                {
                    _loggedReticle = true;
                    Plugin.Log.LogInfo("Reticle placed in the world at the gun's aim point.");
                }
            }
            catch (Exception ex)
            {
                ShowReticle(false);
                Fail("Reticle failed: " + ex.Message);
            }
        }

        // Scale, not active state: the game keeps switching crosshairs on and off, and the
        // reticle copies that.
        // Rescanned every second: the game creates and swaps crosshairs as weapons are picked
        // up, and a scan done only once missed those, leaving a reticle at the screen centre.
        static float _nextCrossHairScan;

        static void HideScreenCrossHairs(Canvas canvas)
        {
            if (_crossHairType == null)
                return;
            for (int i = 0; i < _hiddenCrossHairs.Count; i++)
            {
                Transform hidden = _hiddenCrossHairs[i].Key;
                if (hidden != null && hidden.localScale != Vector3.zero)
                    hidden.localScale = Vector3.zero;
            }

            if (Time.unscaledTime < _nextCrossHairScan)
                return;
            _nextCrossHairScan = Time.unscaledTime + 1f;
            var found = UnityEngine.Object.FindObjectsByType(Il2.TypeOf(_crossHairType), FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < found.Length; i++)
            {
                Component component = found[i] != null ? found[i].TryCast<Component>() : null;
                if (component == null)
                    continue;
                Transform transform = component.transform;
                if (_reticleRoot != null && transform.IsChildOf(_reticleRoot.transform))
                    continue;
                if (_markerRoot != null && transform.IsChildOf(_markerRoot.transform))
                    continue;
                bool known = false;
                for (int j = 0; j < _hiddenCrossHairs.Count && !known; j++)
                    known = _hiddenCrossHairs[j].Key == transform;
                if (known)
                    continue;
                _hiddenCrossHairs.Add(new KeyValuePair<Transform, Vector3>(transform, transform.localScale == Vector3.zero ? Vector3.one : transform.localScale));
                transform.localScale = Vector3.zero;
            }
        }

        static void RestoreScreenCrossHairs()
        {
            for (int i = 0; i < _hiddenCrossHairs.Count; i++)
            {
                Transform transform = _hiddenCrossHairs[i].Key;
                if (transform != null && transform.localScale == Vector3.zero)
                    transform.localScale = _hiddenCrossHairs[i].Value;
            }

            _hiddenCrossHairs.Clear();
            _nextCrossHairScan = 0f;
        }

        static GameObject _dot;

        // A small soft white dot, made once.
        static void EnsureDot()
        {
            if (_dot != null)
                return;
            const int size = 32;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "DereliktVR Dot",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            float radius = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(radius, radius));
                    float alpha = Mathf.Clamp01(radius - 1f - distance);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }

            texture.Apply();
            UnityEngine.Object.DontDestroyOnLoad(texture);
            _dot = new GameObject("Dot");
            _dot.layer = ReticleLayer;
            _dot.transform.SetParent(_reticleRoot.transform, false);
            var image = _dot.AddComponent<UnityEngine.UI.Image>();
            image.sprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
            image.color = new Color(1f, 1f, 1f, 0.85f);
            image.raycastTarget = false;
            image.rectTransform.sizeDelta = new Vector2(8f, 8f);
        }

        // The gravity glove's target: the game's interact crosshair (what it shows over usable
        // things) placed over the magazine the off hand points at.
        static GameObject _markerRoot;
        static GameObject _markerClone;

        public static void SetGravityMarker(bool visible, Vector3 point, float size)
        {
            try
            {
                if (!visible || _head == null || _hud == null || _interactCrossHairField == null)
                {
                    HideMarker();
                    return;
                }

                Component interact = _interactCrossHairField.GetValue(Il2.As(_hud, _hudType)) as Component;
                if (interact == null)
                {
                    HideMarker();
                    return;
                }

                if (_markerRoot == null)
                {
                    _markerRoot = new GameObject("DereliktVR GravityMarker");
                    UnityEngine.Object.DontDestroyOnLoad(_markerRoot);
                    Canvas canvas = _markerRoot.AddComponent<Canvas>();
                    canvas.renderMode = RenderMode.WorldSpace;
                    canvas.sortingOrder = 1001;
                    RectTransform rect = _markerRoot.GetComponent<RectTransform>();
                    if (rect != null)
                        rect.sizeDelta = new Vector2(100f, 100f);
                    _markerRoot.layer = ReticleLayer;
                }

                if (_markerClone == null)
                {
                    _markerClone = UnityEngine.Object.Instantiate(interact.gameObject, _markerRoot.transform, false);
                    _markerClone.name = "InteractCrosshair";
                    SetLayer(_markerClone.transform, ReticleLayer);
                    Vector3 originalScale = Vector3.one;
                    for (int i = 0; i < _hiddenCrossHairs.Count; i++)
                    {
                        if (_hiddenCrossHairs[i].Key == interact.transform)
                            originalScale = _hiddenCrossHairs[i].Value;
                    }

                    RectTransform cloneRect = _markerClone.GetComponent<RectTransform>();
                    if (cloneRect != null)
                    {
                        cloneRect.anchorMin = new Vector2(0.5f, 0.5f);
                        cloneRect.anchorMax = new Vector2(0.5f, 0.5f);
                        cloneRect.anchoredPosition = Vector2.zero;
                    }

                    _markerClone.transform.localPosition = Vector3.zero;
                    _markerClone.transform.localRotation = Quaternion.identity;
                    _markerClone.transform.localScale = originalScale == Vector3.zero ? Vector3.one : originalScale;
                }

                if (!_markerClone.activeSelf)
                    _markerClone.SetActive(true);

                // Just in front of the magazine, facing the eyes, the same apparent size at any
                // distance.
                Vector3 view = point - _head.position;
                float range = Mathf.Max(0.1f, view.magnitude);
                Vector3 at = point - view / range * Mathf.Min(0.06f, range * 0.5f);
                _markerRoot.transform.SetPositionAndRotation(at, Quaternion.LookRotation(view, _head.up));
                float scale = range * ReticleUnit * size;
                _markerRoot.transform.localScale = new Vector3(scale, scale, scale);
                if (!_markerRoot.activeSelf)
                    _markerRoot.SetActive(true);
            }
            catch (Exception ex)
            {
                HideMarker();
                Fail("Gravity marker failed: " + ex.Message);
            }
        }

        static void HideMarker()
        {
            if (_markerRoot != null && _markerRoot.activeSelf)
                _markerRoot.SetActive(false);
        }

        static bool IsInteractCrossHair(Component source)
        {
            if (_interactCrossHairField == null || _hud == null)
                return false;
            Component interact = _interactCrossHairField.GetValue(Il2.As(_hud, _hudType)) as Component;
            return interact != null && ((Il2CppObjectBase)interact).Pointer == ((Il2CppObjectBase)source).Pointer;
        }

        static void EnsureRoot()
        {
            if (_reticleRoot == null)
            {
                _reticleRoot = new GameObject("DereliktVR Reticle");
                UnityEngine.Object.DontDestroyOnLoad(_reticleRoot);
                Canvas canvas = _reticleRoot.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.sortingOrder = 1000;
                RectTransform rect = _reticleRoot.GetComponent<RectTransform>();
                if (rect != null)
                    rect.sizeDelta = new Vector2(100f, 100f);
                _reticleSource = IntPtr.Zero;
            }

            _reticleRoot.layer = ReticleLayer;
        }

        static bool EnsureReticle(Component source)
        {

            IntPtr pointer = ((Il2CppObjectBase)source).Pointer;
            if (_reticleClone != null && pointer == _reticleSource)
                return true;

            if (_reticleClone != null)
                UnityEngine.Object.Destroy(_reticleClone);
            _reticleClone = UnityEngine.Object.Instantiate(source.gameObject, _reticleRoot.transform, false);
            _reticleClone.name = "Crosshair";
            _reticleClone.SetActive(true);
            SetLayer(_reticleClone.transform, _reticleRoot.layer);
            Vector3 originalScale = Vector3.one;
            for (int i = 0; i < _hiddenCrossHairs.Count; i++)
            {
                if (_hiddenCrossHairs[i].Key == source.transform)
                    originalScale = _hiddenCrossHairs[i].Value;
            }

            RectTransform cloneRect = _reticleClone.GetComponent<RectTransform>();
            if (cloneRect != null)
            {
                cloneRect.anchorMin = new Vector2(0.5f, 0.5f);
                cloneRect.anchorMax = new Vector2(0.5f, 0.5f);
                cloneRect.anchoredPosition = Vector2.zero;
            }

            _reticleClone.transform.localPosition = Vector3.zero;
            _reticleClone.transform.localRotation = Quaternion.identity;
            _reticleClone.transform.localScale = originalScale == Vector3.zero ? Vector3.one : originalScale;
            _reticleSource = pointer;
            return true;
        }

        static void SetLayer(Transform transform, int layer)
        {
            transform.gameObject.layer = layer;
            for (int i = 0; i < transform.childCount; i++)
                SetLayer(transform.GetChild(i), layer);
        }

        static void ShowReticle(bool visible)
        {
            if (_reticleRoot != null && _reticleRoot.activeSelf != visible)
                _reticleRoot.SetActive(visible);
        }

        static Component CurrentCrossHair()
        {
            if (_hud == null || _currentCrossHairField == null)
                return null;
            return _currentCrossHairField.GetValue(Il2.As(_hud, _hudType)) as Component;
        }

        static Component FindHud()
        {
            if (!_resolved)
            {
                _resolved = true;
                _hudType = Il2.FindType("UI.HudController");
                _crossHairType = Il2.FindType("UI.CrossHair");
                if (_hudType != null)
                {
                    _hudRootField = Il2.Field(_hudType, "hudRoot");
                    _currentCrossHairField = Il2.Field(_hudType, "_currentCrossHair");
                    _interactCrossHairField = Il2.Field(_hudType, "interactCrossHair");
                }

                if (_hudType == null || _hudRootField == null)
                    Plugin.Log.LogWarning("UI.HudController was not found. The HUD stays on the monitor.");
            }

            if (_hudType == null)
                return null;
            if (_hud != null)
                return _hud;
            if (Time.unscaledTime < _nextSearch)
                return null;
            _nextSearch = Time.unscaledTime + 1f;
            _hud = Il2.As(UnityEngine.Object.FindFirstObjectByType(Il2.TypeOf(_hudType)), _hudType) as Component;
            return _hud;
        }

        static Canvas RootCanvas(Component hud)
        {
            GameObject root = _hudRootField != null ? _hudRootField.GetValue(Il2.As(hud, _hudType)) as GameObject : null;
            Canvas canvas = root != null ? root.GetComponentInParent<Canvas>() : hud.GetComponentInParent<Canvas>();
            return canvas != null ? canvas.rootCanvas : null;
        }

        static void Fail(string message)
        {
            if (_loggedFailure)
                return;
            _loggedFailure = true;
            Plugin.Log.LogWarning(message);
        }
    }
}
