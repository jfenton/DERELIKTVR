using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace DereliktVR
{
    static class StereoRig
    {
        const int GetDeviceSlot = 3;
        const int CreateTextureSlot = 5;
        const int GetDescSlot = 10;
        const int GetSharedHandleSlot = 8;
        const int GetContextSlot = 40;
        const int CopySubresourceSlot = 46;
        const uint SharedKeyedMutex = 0x100;
        const uint BindFlags = 0x28;

        static readonly Guid IidResource = new Guid("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");
        static readonly Guid IidKeyedMutex = new Guid("9d8e1289-d7b3-465f-8126-250e349af85d");

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void RenderEvent(int id);

        // ID3D11DeviceChild::GetDevice is void GetDevice(ID3D11Device**), unlike the
        // DXGI GetDevice(REFIID, void**). The old signature wrote the device into the Guid.
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void GetDeviceDelegate(IntPtr self, out IntPtr device);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void GetDescDelegate(IntPtr self, out TextureDesc desc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int CreateTextureDelegate(IntPtr self, ref TextureDesc desc, IntPtr initial, out IntPtr texture);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetSharedHandleDelegate(IntPtr self, out IntPtr handle);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void GetContextDelegate(IntPtr self, out IntPtr context);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void CopySubresourceDelegate(IntPtr self, IntPtr destination, uint destinationSubresource, uint x, uint y, uint z, IntPtr source, uint sourceSubresource, IntPtr box);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int AcquireSyncDelegate(IntPtr self, ulong key, uint milliseconds);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int ReleaseSyncDelegate(IntPtr self, ulong key);

        [StructLayout(LayoutKind.Sequential)]
        struct TextureDesc
        {
            public uint Width;
            public uint Height;
            public uint MipLevels;
            public uint ArraySize;
            public int Format;
            public uint SampleCount;
            public uint SampleQuality;
            public int Usage;
            public uint BindFlags;
            public uint CpuAccess;
            public uint MiscFlags;
        }

        sealed class EyePair
        {
            public Camera Source;
            public Camera Left;
            public Camera Right;
            public RenderTexture LeftTarget;
            public RenderTexture RightTarget;
            public bool OwnsTargets;
        }

        static readonly Dictionary<int, EyePair> _pairs = new Dictionary<int, EyePair>();
        static readonly Dictionary<int, Matrix4x4> _projections = new Dictionary<int, Matrix4x4>();
        static readonly HashSet<int> _eyes = new HashSet<int>();
        static readonly RenderEvent _renderEvent = OnRenderThread;
        static readonly IntPtr _renderEventPtr = Marshal.GetFunctionPointerForDelegate(_renderEvent);

        static IntPtr _device;
        static IntPtr _context;
        static IntPtr _leftShared;
        static IntPtr _rightShared;
        static IntPtr _leftMutex;
        static IntPtr _rightMutex;
        static IntPtr _leftHandle;
        static IntPtr _rightHandle;
        static bool _keyed;
        static bool _formatNoted;
        static bool _loggedCameras;
        static MemberRef _cameraField;
        static Type _controllerType;
        static Camera _playerCamera;
        static Camera _weaponCamera;
        static Type _weaponsType;
        static MemberRef _weaponField;

        public static void Apply(Harmony harmony)
        {
            Type pipeline = Il2.FindType("HauntedPSX.RenderPipelines.PSX.Runtime.PSXRenderPipeline");
            MethodInfo push = pipeline != null ? AccessTools.Method(pipeline, "PushCameraParameters") : null;
            if (push == null)
            {
                Plugin.Log.LogError("PSXRenderPipeline.PushCameraParameters was not found. Stereo projection cannot be restored.");
                return;
            }

            harmony.Patch(push, postfix: new HarmonyMethod(typeof(StereoRig), nameof(RestoreProjection)));
            MethodInfo sky = AccessTools.Method(pipeline, "PushSkyParameters");
            if (sky != null)
                harmony.Patch(sky, postfix: new HarmonyMethod(typeof(StereoRig), nameof(FixSkyDirections)));
            else
                Plugin.Log.LogWarning("PSXRenderPipeline.PushSkyParameters was not found. The sky will keep the flatscreen field of view.");
            Plugin.Log.LogInfo("Patched PSX projection setup for stereo eyes.");
        }

        // Il2Cpp events take Il2CppSystem delegates; keep the converted ones to unsubscribe.
        static Il2CppSystem.Action<ScriptableRenderContext, Camera> _beginCamera;
        static Il2CppSystem.Action<ScriptableRenderContext, Camera> _endCamera;

        public static void Start()
        {
            _beginCamera = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<ScriptableRenderContext, Camera>>(
                new Action<ScriptableRenderContext, Camera>(OnBeginCamera));
            _endCamera = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<ScriptableRenderContext, Camera>>(
                new Action<ScriptableRenderContext, Camera>(OnEndCamera));
            RenderPipelineManager.beginCameraRendering += _beginCamera;
            RenderPipelineManager.endCameraRendering += _endCamera;
        }

        public static void Stop()
        {
            if (_beginCamera != null)
                RenderPipelineManager.beginCameraRendering -= _beginCamera;
            if (_endCamera != null)
                RenderPipelineManager.endCameraRendering -= _endCamera;
            foreach (EyePair pair in _pairs.Values)
                DestroyPair(pair);
            _pairs.Clear();
            _eyes.Clear();
            ReleaseNative();
            if (_leftFlipped != null)
                UnityEngine.Object.Destroy(_leftFlipped);
            if (_rightFlipped != null)
                UnityEngine.Object.Destroy(_rightFlipped);
            _leftFlipped = null;
            _rightFlipped = null;
            if (_screenTarget != null)
                UnityEngine.Object.Destroy(_screenTarget);
            if (_screenFlipped != null)
                UnityEngine.Object.Destroy(_screenFlipped);
            _screenTarget = null;
            _screenFlipped = null;
        }

        static int _ensuredFrame = -1;
        static Camera _fallbackCamera;

        public static void Tick()
        {
            EnsureStereo(null);
        }

        static void EnsureStereo(Camera candidate)
        {
            try
            {
                if (Time.frameCount == _ensuredFrame)
                    return;
                _ensuredFrame = Time.frameCount;

                int width = OpenXr.OpenXrRuntime.EyeWidth;
                int height = OpenXr.OpenXrRuntime.EyeHeight;
                if (width <= 0 || height <= 0)
                    return;

                EnsurePlayerCamera();
                if (!_loggedCameras)
                {
                    _loggedCameras = true;
                    Camera[] cameras = Camera.allCameras;
                    for (int i = 0; i < cameras.Length; i++)
                    {
                        Camera cam = cameras[i];
                        Plugin.Log.LogInfo("Camera " + cam.name
                            + " type " + cam.cameraType
                            + " depth " + cam.depth.ToString("0.00")
                            + " target " + (cam.targetTexture != null));
                    }
                }

                if (_playerCamera == null && candidate != null && !_eyes.Contains(candidate.GetInstanceID())
                    && candidate.cameraType == CameraType.Game && candidate.targetTexture == null)
                    _fallbackCamera = candidate;

                EnsureWeaponCamera();
                Camera view = _playerCamera != null ? _playerCamera : _fallbackCamera;
                var seen = new HashSet<int>();
                if (view != null)
                {
                    seen.Add(view.GetInstanceID());
                    EnsurePair(view, width, height, null, null);
                }

                if (_weaponCamera != null && _weaponCamera != view && view != null && _pairs.ContainsKey(view.GetInstanceID()))
                {
                    EyePair playerPair = _pairs[view.GetInstanceID()];
                    seen.Add(_weaponCamera.GetInstanceID());
                    EnsurePair(_weaponCamera, width, height, playerPair.LeftTarget, playerPair.RightTarget);
                }

                var stale = new List<int>();
                foreach (KeyValuePair<int, EyePair> pair in _pairs)
                {
                    if (!seen.Contains(pair.Key))
                        stale.Add(pair.Key);
                }

                for (int i = 0; i < stale.Count; i++)
                {
                    DestroyPair(_pairs[stale[i]]);
                    _pairs.Remove(stale[i]);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Stereo rig update failed: " + ex.Message);
            }
        }

        static bool _loggedBegin;

        static void OnBeginCamera(ScriptableRenderContext context, Camera camera)
        {
            try
            {
                if (!_loggedBegin)
                {
                    _loggedBegin = true;
                    Plugin.Log.LogInfo("First camera render " + (camera != null ? camera.name : "null")
                        + " eye " + OpenXr.OpenXrRuntime.EyeWidth + "x" + OpenXr.OpenXrRuntime.EyeHeight);
                }

                EnsureStereo(camera);
                if (camera == null || !_eyes.Contains(camera.GetInstanceID()))
                    return;

                OpenXr.OpenXrRuntime.StereoEye left;
                OpenXr.OpenXrRuntime.StereoEye right;
                if (!OpenXr.OpenXrRuntime.TryGetStereoEyes(out left, out right))
                    return;

                EyeSource source = FindSource(camera);
                if (source.Camera == null)
                    return;

                bool isLeft = source.Left == camera;
                OpenXr.OpenXrRuntime.StereoEye eye = isLeft ? left : right;
                Transform anchor = _playerCamera != null ? _playerCamera.transform : source.Camera.transform;
                // While the controller holds the gun it is placed in world space at the hand, so
                // the weapon eyes must see from exactly the player's eyes. The weapon camera's
                // own offset (moved by head tracking in a different parent, which goes wrong
                // as soon as eye height is adjusted) would draw the gun away from the hand.
                Matrix4x4 relative = source.Camera != _playerCamera && ControllerPose.DrivingNow
                    ? Matrix4x4.identity
                    : anchor.worldToLocalMatrix * source.Camera.transform.localToWorldMatrix;
                Matrix4x4 eyeWorld = anchor.localToWorldMatrix
                    * Matrix4x4.TRS(eye.LocalPosition * Plugin.IpdScale.Value, eye.LocalRotation, Vector3.one)
                    * relative;
                float near = Mathf.Max(0.01f, source.Camera.nearClipPlane);
                float far = Mathf.Max(near + 0.1f, source.Camera.farClipPlane);
                Matrix4x4 projection = EyeProjection(eye, near, far);
                camera.nearClipPlane = near;
                camera.farClipPlane = far;
                // The player eyes also draw the in-world reticle's layer.
                if (source.Camera == _weaponCamera && _weaponCamera != _playerCamera)
                    camera.cullingMask = source.Camera.cullingMask & ~VrHud.EyeLayerMask;
                else
                    camera.cullingMask = source.Camera.cullingMask | VrHud.EyeLayerMask;
                camera.usePhysicalProperties = false;
                camera.transform.SetPositionAndRotation(eyeWorld.GetColumn(3), eyeWorld.rotation);
                camera.worldToCameraMatrix = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * eyeWorld.inverse;
                camera.projectionMatrix = projection;
                _projections[camera.GetInstanceID()] = projection;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Stereo camera setup failed: " + ex.Message);
            }
        }

        static Matrix4x4 EyeProjection(OpenXr.OpenXrRuntime.StereoEye eye, float near, float far)
        {
            float left = Mathf.Tan(eye.AngleLeft) * near;
            float right = Mathf.Tan(eye.AngleRight) * near;
            float top = Mathf.Tan(eye.AngleUp) * near;
            float bottom = Mathf.Tan(eye.AngleDown) * near;
            return Matrix4x4.Frustum(left, right, bottom, top, near, far);
        }

        static void RestoreProjection(Camera camera)
        {
            Matrix4x4 projection;
            if (camera != null && _projections.TryGetValue(camera.GetInstanceID(), out projection))
                camera.projectionMatrix = projection;
        }

        static readonly int SkyDirectionId = Shader.PropertyToID("_SkyPixelCoordToWorldSpaceViewDirectionMatrix");
        static bool _loggedSky;

        static void FixSkyDirections(Camera camera, CommandBuffer cmd, int rasterizationWidth, int rasterizationHeight)
        {
            if (camera == null || cmd == null || !_eyes.Contains(camera.GetInstanceID()))
                return;
            if (rasterizationWidth <= 0 || rasterizationHeight <= 0)
                return;

            OpenXr.OpenXrRuntime.StereoEye left;
            OpenXr.OpenXrRuntime.StereoEye right;
            if (!OpenXr.OpenXrRuntime.TryGetStereoEyes(out left, out right))
                return;

            EyeSource source = FindSource(camera);
            if (source.Camera == null)
                return;

            OpenXr.OpenXrRuntime.StereoEye eye = source.Left == camera ? left : right;
            Matrix4x4 directions = SkyViewDirectionMatrix(
                Mathf.Tan(eye.AngleUp),
                Mathf.Tan(eye.AngleDown),
                Mathf.Tan(eye.AngleLeft),
                Mathf.Tan(eye.AngleRight),
                rasterizationWidth,
                rasterizationHeight,
                camera.worldToCameraMatrix);
            cmd.SetGlobalMatrix(SkyDirectionId, directions);
            if (_loggedSky)
                return;

            _loggedSky = true;
            Plugin.Log.LogInfo("Sky directions matched to the headset field of view.");
        }

        static Matrix4x4 SkyViewDirectionMatrix(float tanUp, float tanDown, float tanLeft, float tanRight, int width, int height, Matrix4x4 worldToView)
        {
            float tanHalfVert = Mathf.Max(0.0001f, (tanUp - tanDown) * 0.5f);
            float tanHalfHoriz = Mathf.Max(0.0001f, (tanRight - tanLeft) * 0.5f);
            float aspect = tanHalfHoriz / tanHalfVert;
            float verticalFoV = Mathf.Atan(tanHalfVert) * 2f;
            float shiftX = (tanRight + tanLeft) / (4f * tanHalfHoriz);
            float shiftY = (tanUp + tanDown) / (4f * tanHalfVert);
            float tanHalf = Mathf.Tan(0.5f * verticalFoV);
            float inverseWidth = 1f / width;
            float inverseHeight = 1f / height;
            var raster = new Matrix4x4(
                new Vector4(-2f * inverseWidth * tanHalf * aspect, 0f, 0f, 0f),
                new Vector4(0f, -2f * inverseHeight * tanHalf, 0f, 0f),
                new Vector4((1f - 2f * shiftX) * tanHalf * aspect, (1f - 2f * shiftY) * tanHalf, -1f, 0f),
                new Vector4(0f, 0f, 0f, 1f));

            worldToView.SetColumn(3, new Vector4(0f, 0f, 0f, 1f));
            worldToView.SetRow(2, -worldToView.GetRow(2));
            return Matrix4x4.Transpose(worldToView.transpose * raster);
        }

        static void OnEndCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera != null && VrHud.Active && camera == LastFlatCamera())
                RenderHud(context, camera);
            if (camera == null || !_eyes.Contains(camera.GetInstanceID()) || camera != LastEyeCamera())
                return;

            EyePair display = DisplayPair();
            if (display == null || display.LeftTarget == null || display.RightTarget == null)
                return;

            // Unity render textures are bottom-row-first, the OpenXR swapchain is
            // top-row-first, and a native copy cannot flip, so blit upside down first.
            _leftFlipped = EnsureFlipTarget(_leftFlipped, display.LeftTarget, "Left Flipped");
            _rightFlipped = EnsureFlipTarget(_rightFlipped, display.RightTarget, "Right Flipped");

            // GetNativeTexturePtr is main-thread only, so the render-thread copy reads these.
            _leftNative = _leftFlipped.GetNativeTexturePtr();
            _rightNative = _rightFlipped.GetNativeTexturePtr();

            // The render thread runs up to a frame behind, so the pose this frame was rendered
            // with travels in a small ring indexed by the plugin event id.
            int slot = Time.frameCount & (RenderedFrames.Length - 1);
            RenderedFrames[slot] = OpenXr.OpenXrRuntime.LatchedFrame;

            var buffer = new CommandBuffer { name = "DereliktVR stereo copy" };
            buffer.Blit(display.LeftTarget, _leftFlipped, new Vector2(1f, -1f), new Vector2(0f, 1f));
            buffer.Blit(display.RightTarget, _rightFlipped, new Vector2(1f, -1f), new Vector2(0f, 1f));
            buffer.IssuePluginEvent(_renderEventPtr, slot);
            Graphics.ExecuteCommandBuffer(buffer);
            buffer.Release();
        }

        static readonly object[] RenderedFrames = new object[8];
        static RenderTexture _leftFlipped;
        static RenderTexture _rightFlipped;
        static volatile IntPtr _leftNative;
        static volatile IntPtr _rightNative;
        static bool _loggedCopy;
        static bool _loggedPointer;
        static bool _loggedShared;

        // The player and weapon eye cameras draw into the same targets, so copy once
        // after whichever enabled eye camera renders last.
        static Camera LastEyeCamera()
        {
            Camera last = null;
            foreach (EyePair pair in _pairs.Values)
            {
                if (pair.Left != null && pair.Left.enabled && (last == null || pair.Left.depth > last.depth))
                    last = pair.Left;
                if (pair.Right != null && pair.Right.enabled && (last == null || pair.Right.depth > last.depth))
                    last = pair.Right;
            }

            return last;
        }
        static bool _loggedDevice;

        // ---- Virtual screen -------------------------------------------------------------
        const int ScreenEventId = 100;
        static RenderTexture _screenTarget;
        static RenderTexture _screenFlipped;
        static volatile IntPtr _screenNative;
        static IntPtr _screenShared;
        static IntPtr _screenMutex;
        static IntPtr _screenHandle;
        static uint _screenWidth;
        static uint _screenHeight;
        static bool _loggedScreen;

        // Set once per frame by the plugin: true outside live gameplay.
        public static bool ScreenMode;

        // Called after everything, UI overlays included, has been drawn for the frame.
        public static void CaptureScreen()
        {
            if (!ScreenMode || !OpenXr.OpenXrRuntime.IsRunning || Screen.width <= 0 || Screen.height <= 0)
                return;

            _screenTarget = EnsureScreenTarget(_screenTarget, "Screen");
            ScreenCapture.CaptureScreenshotIntoRenderTexture(_screenTarget);
            RenderTexture shown = _screenTarget;
            if (Plugin.FlipScreen.Value)
            {
                _screenFlipped = EnsureScreenTarget(_screenFlipped, "Screen Flipped");
                Graphics.Blit(_screenTarget, _screenFlipped, new Vector2(1f, -1f), new Vector2(0f, 1f));
                shown = _screenFlipped;
            }

            _screenNative = shown.GetNativeTexturePtr();
            GL.IssuePluginEvent(_renderEventPtr, ScreenEventId);
        }

        // ---- HUD layer -------------------------------------------------------------------
        // The overlay canvases (HUD) drawn again, at full monitor resolution, into a cleared
        // transparent texture, after the flat game camera that owns them. The texture goes
        // through the same shared-texture path as the virtual screen (idle during gameplay)
        // and the OpenXR thread shows it as a head-locked quad layer.
        static RenderTexture _hudTarget;
        static RenderTexture _hudFlipped;
        static bool _loggedHud;
        static bool _loggedHudFailure;

        static void RenderHud(ScriptableRenderContext context, Camera camera)
        {
            try
            {
                if (!OpenXr.OpenXrRuntime.IsRunning || Screen.width <= 0 || Screen.height <= 0)
                    return;
                _hudTarget = EnsureScreenTarget(_hudTarget, "HUD");
                _hudFlipped = EnsureScreenTarget(_hudFlipped, "HUD Flipped");

                var begin = new CommandBuffer { name = "DereliktVR HUD" };
                begin.SetRenderTarget(_hudTarget);
                begin.SetViewport(new Rect(0f, 0f, _hudTarget.width, _hudTarget.height));
                begin.ClearRenderTarget(true, true, new Color(0f, 0f, 0f, 0f));
                context.ExecuteCommandBuffer(begin);
                begin.Release();

                context.DrawUIOverlay(camera);

                // Rendered textures are bottom-row-first, the swapchain top-row-first.
                RenderTexture shown = _hudTarget;
                var end = new CommandBuffer { name = "DereliktVR HUD copy" };
                if (!Plugin.HudFlip.Value)
                {
                    end.Blit(_hudTarget, _hudFlipped, new Vector2(1f, -1f), new Vector2(0f, 1f));
                    shown = _hudFlipped;
                }

                _screenNative = shown.GetNativeTexturePtr();
                end.IssuePluginEvent(_renderEventPtr, ScreenEventId);
                // Drawing the overlay UI here counts as the frame's UI pass, so Unity then skips
                // it on the monitor; draw it to the camera's own target (the window) as well.
                end.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                end.SetViewport(new Rect(0f, 0f, Screen.width, Screen.height));
                context.ExecuteCommandBuffer(end);
                end.Release();
                context.DrawUIOverlay(camera);
                context.Submit();
                if (!_loggedHud)
                {
                    _loggedHud = true;
                    Plugin.Log.LogInfo("HUD rendered for the headset at " + _hudTarget.width + "x" + _hudTarget.height + ".");
                }
            }
            catch (Exception ex)
            {
                if (!_loggedHudFailure)
                {
                    _loggedHudFailure = true;
                    Plugin.Log.LogWarning("HUD render failed: " + ex.Message);
                }
            }
        }

        static RenderTexture EnsureScreenTarget(RenderTexture current, string name)
        {
            if (current != null && current.width == Screen.width && current.height == Screen.height)
                return current;
            if (current != null)
                UnityEngine.Object.Destroy(current);
            var texture = new RenderTexture(Screen.width, Screen.height, 0, GraphicsFormat.R8G8B8A8_UNorm)
            {
                name = "DereliktVR " + name,
                hideFlags = HideFlags.HideAndDontSave,
                antiAliasing = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            texture.Create();
            return texture;
        }

        static void CopyScreenOnRenderThread()
        {
            IntPtr source = _screenNative;
            if (source == IntPtr.Zero || !EnsureDevice(source))
                return;

            TextureDesc desc;
            Vtable<GetDescDelegate>(source, GetDescSlot)(source, out desc);
            if (_screenShared == IntPtr.Zero || desc.Width != _screenWidth || desc.Height != _screenHeight)
            {
                Release(ref _screenMutex);
                Release(ref _screenShared);
                _screenShared = CreateShared((int)desc.Width, (int)desc.Height, desc.Format, out _screenHandle, out _screenMutex);
                if (_screenShared == IntPtr.Zero)
                    return;
                _screenWidth = desc.Width;
                _screenHeight = desc.Height;
            }

            if (CopyOne(2, _screenMutex, _screenShared, source, null))
            {
                OpenXr.OpenXrRuntime.SetSharedScreen(_screenHandle, (int)_screenWidth, (int)_screenHeight, _screenMutex != IntPtr.Zero);
                if (!_loggedScreen)
                {
                    _loggedScreen = true;
                    Plugin.Log.LogInfo("Virtual screen capture " + _screenWidth + "x" + _screenHeight + " DXGI format " + desc.Format + ".");
                }
            }
        }

        // Set when the game quits: queued render-thread events then do nothing.
        public static volatile bool Quitting;

        static void OnRenderThread(int id)
        {
            if (Quitting)
                return;
            if (id == ScreenEventId)
            {
                try
                {
                    CopyScreenOnRenderThread();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning("Screen copy failed: " + ex.Message);
                }

                return;
            }

            try
            {
                if (!_loggedCopy)
                {
                    _loggedCopy = true;
                    Plugin.Log.LogInfo("Headset image copy is running.");
                }

                IntPtr left = _leftNative;
                IntPtr right = _rightNative;
                if (left == IntPtr.Zero || right == IntPtr.Zero)
                {
                    if (!_loggedPointer)
                    {
                        _loggedPointer = true;
                        Plugin.Log.LogWarning("Eye render texture has no D3D11 pointer yet.");
                    }

                    return;
                }

                if (!EnsureDevice(left))
                {
                    if (!_loggedDevice)
                    {
                        _loggedDevice = true;
                        Plugin.Log.LogWarning("Could not read the D3D11 device from the eye texture.");
                    }

                    return;
                }

                TextureDesc desc;
                Vtable<GetDescDelegate>(left, GetDescSlot)(left, out desc);
                if (!_formatNoted)
                {
                    _formatNoted = true;
                    OpenXr.OpenXrRuntime.NoteSourceFormat(desc.Format);
                    Plugin.Log.LogInfo("Eye texture DXGI format " + desc.Format + ".");
                }

                if (!EnsureShared(desc.Format))
                    return;

                object frame = RenderedFrames[id & (RenderedFrames.Length - 1)];
                bool copied = CopyOne(0, _leftMutex, _leftShared, left, frame);
                copied &= CopyOne(1, _rightMutex, _rightShared, right, frame);
                if (_leftHandle != IntPtr.Zero && _rightHandle != IntPtr.Zero)
                    OpenXr.OpenXrRuntime.SetSharedEyes(_leftHandle, _rightHandle, (int)desc.Width, (int)desc.Height, desc.Format, _keyed);
                if (copied && !_loggedShared)
                {
                    _loggedShared = true;
                    Plugin.Log.LogInfo("First eye images copied into the shared textures.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Stereo copy failed: " + ex.Message);
            }
        }

        // Keyed mutex protocol: key 0 means the headset has consumed the image, key 1
        // means a new image is waiting. Unity writes on either key (overwriting an unread
        // image is fine) and releases with 1. AcquireSync returns WAIT_TIMEOUT (0x102),
        // a success HRESULT, when the lock is busy, so only S_OK means ownership.
        static bool CopyOne(int eye, IntPtr mutex, IntPtr shared, IntPtr source, object frame)
        {
            if (shared == IntPtr.Zero || source == IntPtr.Zero || _context == IntPtr.Zero)
                return false;
            if (mutex != IntPtr.Zero)
            {
                AcquireSyncDelegate acquire = Vtable<AcquireSyncDelegate>(mutex, 8);
                if (acquire(mutex, 0, 0) != 0 && acquire(mutex, 1, 0) != 0)
                    return false;
            }

            Vtable<CopySubresourceDelegate>(_context, CopySubresourceSlot)(_context, shared, 0, 0, 0, 0, source, 0, IntPtr.Zero);
            OpenXr.OpenXrRuntime.PublishFrame(eye, frame);
            if (mutex != IntPtr.Zero)
                Vtable<ReleaseSyncDelegate>(mutex, 9)(mutex, 1);
            return true;
        }

        static bool EnsureDevice(IntPtr texture)
        {
            if (_device != IntPtr.Zero && _context != IntPtr.Zero)
                return true;

            IntPtr device;
            Vtable<GetDeviceDelegate>(texture, GetDeviceSlot)(texture, out device);
            if (device == IntPtr.Zero)
                return false;

            IntPtr context;
            Vtable<GetContextDelegate>(device, GetContextSlot)(device, out context);
            if (context == IntPtr.Zero)
            {
                Marshal.Release(device);
                return false;
            }

            _device = device;
            _context = context;
            return true;
        }

        static bool EnsureShared(int format)
        {
            if (_leftShared != IntPtr.Zero && _rightShared != IntPtr.Zero)
                return true;

            _leftShared = CreateShared(OpenXr.OpenXrRuntime.EyeWidth, OpenXr.OpenXrRuntime.EyeHeight, format, out _leftHandle, out _leftMutex);
            _rightShared = CreateShared(OpenXr.OpenXrRuntime.EyeWidth, OpenXr.OpenXrRuntime.EyeHeight, format, out _rightHandle, out _rightMutex);
            _keyed = _leftMutex != IntPtr.Zero && _rightMutex != IntPtr.Zero;
            bool ok = _leftShared != IntPtr.Zero && _rightShared != IntPtr.Zero;
            if (ok)
                Plugin.Log.LogInfo("Shared eye textures created, keyed mutex " + _keyed + ".");
            return ok;
        }

        static IntPtr CreateShared(int width, int height, int format, out IntPtr handle, out IntPtr mutex)
        {
            handle = IntPtr.Zero;
            mutex = IntPtr.Zero;
            var desc = new TextureDesc
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = format,
                SampleCount = 1,
                BindFlags = BindFlags,
                MiscFlags = SharedKeyedMutex
            };
            IntPtr texture;
            int hr = Vtable<CreateTextureDelegate>(_device, CreateTextureSlot)(_device, ref desc, IntPtr.Zero, out texture);
            if (hr < 0 || texture == IntPtr.Zero)
            {
                Plugin.Log.LogWarning("Shared eye texture create failed with HRESULT 0x" + hr.ToString("X8") + ".");
                return IntPtr.Zero;
            }

            Guid resourceId = IidResource;
            IntPtr resource;
            Marshal.QueryInterface(texture, ref resourceId, out resource);
            if (resource != IntPtr.Zero)
            {
                Vtable<GetSharedHandleDelegate>(resource, GetSharedHandleSlot)(resource, out handle);
                Marshal.Release(resource);
            }

            Guid mutexId = IidKeyedMutex;
            Marshal.QueryInterface(texture, ref mutexId, out mutex);
            if (handle == IntPtr.Zero)
            {
                Plugin.Log.LogWarning("Eye texture did not return a shared handle.");
                if (mutex != IntPtr.Zero)
                    Marshal.Release(mutex);
                mutex = IntPtr.Zero;
                Marshal.Release(texture);
                return IntPtr.Zero;
            }

            return texture;
        }

        static void EnsurePair(Camera source, int width, int height, RenderTexture sharedLeft, RenderTexture sharedRight)
        {
            int id = source.GetInstanceID();
            EyePair pair;
            if (!_pairs.TryGetValue(id, out pair))
            {
                pair = new EyePair();
                _pairs[id] = pair;
                Plugin.Log.LogInfo("Stereo pair for " + source.name + " at " + width + "x" + height + ".");
            }

            pair.Source = source;
            pair.OwnsTargets = sharedLeft == null;
            pair.LeftTarget = pair.OwnsTargets ? EnsureTarget(pair.LeftTarget, width, height, source.name + " Left") : sharedLeft;
            pair.RightTarget = pair.OwnsTargets ? EnsureTarget(pair.RightTarget, width, height, source.name + " Right") : sharedRight;
            float order = pair.OwnsTargets ? 0f : 1f;
            pair.Left = EnsureCamera(pair.Left, source, pair.LeftTarget, source.depth + 100f + order, source.name + " Left Eye");
            pair.Right = EnsureCamera(pair.Right, source, pair.RightTarget, source.depth + 200f + order, source.name + " Right Eye");
            bool show = source.enabled && OpenXr.OpenXrRuntime.IsRunning && !ScreenMode;
            if (pair.Left != null)
                pair.Left.enabled = show;
            if (pair.Right != null)
                pair.Right.enabled = show;
        }

        static RenderTexture EnsureTarget(RenderTexture current, int width, int height, string name)
        {
            GraphicsFormat format = EyeColorFormat();
            if (current != null && current.width == width && current.height == height && current.graphicsFormat == format)
                return current;
            if (current != null)
                UnityEngine.Object.Destroy(current);
            var texture = new RenderTexture(width, height, 24, format)
            {
                name = "DereliktVR " + name,
                hideFlags = HideFlags.HideAndDontSave,
                antiAliasing = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            texture.Create();
            return texture;
        }

        static RenderTexture EnsureFlipTarget(RenderTexture current, RenderTexture source, string name)
        {
            if (current != null && current.width == source.width && current.height == source.height
                && current.graphicsFormat == source.graphicsFormat)
                return current;
            if (current != null)
                UnityEngine.Object.Destroy(current);
            var texture = new RenderTexture(source.width, source.height, 0, source.graphicsFormat)
            {
                name = "DereliktVR " + name,
                hideFlags = HideFlags.HideAndDontSave,
                antiAliasing = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            texture.Create();
            return texture;
        }

        static GraphicsFormat EyeColorFormat()
        {
            // DERELIKT renders in gamma space, where Unity refuses sRGB render textures and
            // silently falls back to UNorm, so EnsureTarget saw a format mismatch and rebuilt
            // both eye targets every frame. Gamma-space shaders already write sRGB-encoded
            // values, which is exactly what the _SRGB swapchain expects, so UNorm is correct.
            bool gamma = QualitySettings.activeColorSpace == ColorSpace.Gamma;
            switch (OpenXr.OpenXrRuntime.AppliedFormat)
            {
                case 29:
                    return gamma ? GraphicsFormat.R8G8B8A8_UNorm : GraphicsFormat.R8G8B8A8_SRGB;
                case 91:
                    return gamma ? GraphicsFormat.B8G8R8A8_UNorm : GraphicsFormat.B8G8R8A8_SRGB;
            }

            switch (OpenXr.OpenXrRuntime.AppliedFormat)
            {
                case 29:
                    return GraphicsFormat.R8G8B8A8_SRGB;
                case 87:
                    return GraphicsFormat.B8G8R8A8_UNorm;
                case 91:
                    return GraphicsFormat.B8G8R8A8_SRGB;
                default:
                    return GraphicsFormat.R8G8B8A8_UNorm;
            }
        }

        static Camera EnsureCamera(Camera current, Camera source, RenderTexture target, float depth, string name)
        {
            if (current == null)
            {
                var go = new GameObject(name);
                go.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(go);
                current = go.AddComponent<Camera>();
                current.enabled = false;
                _eyes.Add(current.GetInstanceID());
            }

            current.CopyFrom(source);
            current.targetTexture = target;
            // No stereoTargetEye: under a scriptable pipeline its setter only logs "built-in
            // renderer only", and in this IL2CPP build that warning path (an unstripped
            // stand-in from BepInEx's Unity libraries) crashes with an access violation.
            current.depth = depth;
            current.allowMSAA = false;
            current.allowHDR = false;
            current.rect = new Rect(0f, 0f, 1f, 1f);
            return current;
        }

        static void EnsurePlayerCamera()
        {
            if (_playerCamera != null)
                return;
            if (_controllerType == null)
                _controllerType = Il2.FindType("Player.PlayerController");
            if (_controllerType == null)
                return;
            if (_cameraField == null)
                _cameraField = Il2.Field(_controllerType, "playerFpsCamera");
            object controller = Il2.As(UnityEngine.Object.FindFirstObjectByType(Il2.TypeOf(_controllerType)), _controllerType);
            if (controller == null || _cameraField == null)
                return;
            _playerCamera = _cameraField.GetValue(controller) as Camera;
        }

        // The last flat (window) game camera this frame: the weapon camera draws over the
        // player camera, so the UI must come after it.
        static Camera LastFlatCamera()
        {
            Camera last = _playerCamera;
            if (_weaponCamera != null && _weaponCamera.isActiveAndEnabled && _weaponCamera.targetTexture == null
                && (last == null || _weaponCamera.depth >= last.depth))
                last = _weaponCamera;
            return last;
        }

        static void EnsureWeaponCamera()
        {
            if (_weaponCamera != null || _playerCamera == null)
                return;
            if (_weaponsType == null)
                _weaponsType = Il2.FindType("Weapons.WeaponsController");
            if (_weaponsType == null)
                return;
            if (_weaponField == null)
                _weaponField = Il2.Field(_weaponsType, "weaponCamera");
            Component found = _playerCamera.GetComponent(Il2.TypeOf(_weaponsType));
            if (found == null)
                found = _playerCamera.GetComponentInParent(Il2.TypeOf(_weaponsType));
            object weapons = Il2.As(found, _weaponsType);
            if (weapons == null || _weaponField == null)
                return;
            _weaponCamera = _weaponField.GetValue(weapons) as Camera;
        }

        struct EyeSource
        {
            public Camera Camera;
            public Camera Left;
        }

        static EyeSource FindSource(Camera eye)
        {
            foreach (EyePair pair in _pairs.Values)
            {
                if (pair.Left == eye || pair.Right == eye)
                    return new EyeSource { Camera = pair.Source, Left = pair.Left };
            }

            return default(EyeSource);
        }

        static EyePair DisplayPair()
        {
            EyePair best = null;
            float depth = float.NegativeInfinity;
            foreach (EyePair pair in _pairs.Values)
            {
                if (pair.Source == _playerCamera)
                    return pair;
                if (pair.Source != null && pair.Source.depth >= depth)
                {
                    depth = pair.Source.depth;
                    best = pair;
                }
            }

            return best;
        }

        static void DestroyPair(EyePair pair)
        {
            DestroyCamera(pair.Left);
            DestroyCamera(pair.Right);
            if (pair.OwnsTargets)
            {
                if (pair.LeftTarget != null)
                    UnityEngine.Object.Destroy(pair.LeftTarget);
                if (pair.RightTarget != null)
                    UnityEngine.Object.Destroy(pair.RightTarget);
            }
        }

        static void DestroyCamera(Camera camera)
        {
            if (camera == null)
                return;
            _eyes.Remove(camera.GetInstanceID());
            _projections.Remove(camera.GetInstanceID());
            UnityEngine.Object.Destroy(camera.gameObject);
        }

        static void ReleaseNative()
        {
            Release(ref _leftMutex);
            Release(ref _rightMutex);
            Release(ref _leftShared);
            Release(ref _rightShared);
            Release(ref _screenMutex);
            Release(ref _screenShared);
            _screenHandle = IntPtr.Zero;
            _screenNative = IntPtr.Zero;
            Release(ref _context);
            Release(ref _device);
            _leftHandle = IntPtr.Zero;
            _rightHandle = IntPtr.Zero;
            _leftNative = IntPtr.Zero;
            _rightNative = IntPtr.Zero;
        }

        static void Release(ref IntPtr pointer)
        {
            if (pointer == IntPtr.Zero)
                return;
            Marshal.Release(pointer);
            pointer = IntPtr.Zero;
        }

        static T Vtable<T>(IntPtr comObject, int slot) where T : class
        {
            IntPtr table = Marshal.ReadIntPtr(comObject);
            IntPtr method = Marshal.ReadIntPtr(table, slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(method, typeof(T));
        }
    }
}
