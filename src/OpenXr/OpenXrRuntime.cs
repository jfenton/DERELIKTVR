using System;
using System.Runtime.InteropServices;
using System.Threading;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace DereliktVR.OpenXr
{
    public static partial class OpenXrRuntime
    {
        const int EnumAdapters1Slot = 12;
        const int GetDesc1Slot = 10;
        const int CreateRenderTargetViewSlot = 9;
        const int ClearRenderTargetViewSlot = 50;

        static readonly Guid IidIdxgiFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetD3D11GraphicsRequirementsDelegate(ulong instance, ulong systemId, ref OpenXrBindings.XrGraphicsRequirementsD3D11KHR requirements);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int EnumAdapters1Delegate(IntPtr self, uint index, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetDesc1Delegate(IntPtr self, ref OpenXrBindings.DxgiAdapterDesc1 desc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int CreateRenderTargetViewDelegate(IntPtr self, IntPtr resource, IntPtr desc, out IntPtr view);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void ClearRenderTargetViewDelegate(IntPtr self, IntPtr view, float[] color);

        // One xrLocateSpace + xrLocateViews result. Unity latches one per frame and renders
        // with it, and the same object travels with the eye image so the projection layer
        // is submitted with the pose the image was actually rendered from.
        sealed class Snapshot
        {
            public bool Valid;
            public Quaternion Rotation;
            public Vector3 Position;
            public OpenXrBindings.XrView[] Views;
            public EyeOffsets Eyes;
            public OpenXrBindings.XrPosef RawHead;
        }

        sealed class Eye
        {
            public ulong Swapchain;
            public uint Width;
            public uint Height;
            public OpenXrBindings.XrSwapchainImageD3D11KHR[] Images = Array.Empty<OpenXrBindings.XrSwapchainImageD3D11KHR>();
            public IntPtr[] RenderTargets = Array.Empty<IntPtr>();
            // What each swapchain image currently holds, so an image that is shown again
            // without a fresh copy is submitted with the pose it was actually rendered from.
            public bool[] Filled = Array.Empty<bool>();
            public Snapshot[] Contents = Array.Empty<Snapshot>();
        }

        static readonly object Gate = new object();
        static Thread _thread;
        static Action<string> _log = _ => { };
        static volatile bool _stop;
        static volatile Snapshot _pose = new Snapshot();
        static int _running;

        public static bool IsRunning => _running != 0;

        // True once the OpenXR thread has exited (no runtime, no headset, a failure, or Stop).
        // False while it is still starting, e.g. while SteamVR is launching.
        static volatile bool _stopped;
        public static bool HasStopped => _stopped;

        // True once the runtime has reported a headset (xrGetSystem succeeded).
        static volatile bool _headsetFound;
        public static bool HeadsetFound => _headsetFound;

        // Set once the first frame has gone to the headset, or the thread has given up.
        static readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);

        // Blocks the caller until the headset shows a frame (or OpenXR failed), at most
        // `timeout`. Returns true when it is ready.
        public static bool WaitUntilReady(TimeSpan timeout)
        {
            return _ready.Wait(timeout) && IsRunning;
        }

        public static string LastError { get; private set; } = string.Empty;

        public struct StereoEye
        {
            public bool Valid;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public float AngleLeft;
            public float AngleRight;
            public float AngleUp;
            public float AngleDown;
        }

        sealed class EyeOffsets
        {
            public StereoEye Left;
            public StereoEye Right;
        }

        sealed class SharedEyes
        {
            public IntPtr Left;
            public IntPtr Right;
            public int Width;
            public int Height;
            public int Format;
            public bool Keyed;
        }

        static volatile EyeOffsets _offsets = new EyeOffsets();
        static volatile SharedEyes _sharedEyes;
        static readonly IntPtr[] _openedShared = new IntPtr[2];
        static readonly IntPtr[] _sharedMutex = new IntPtr[2];
        static readonly long[] _openedHandle = new long[2];
        static long _formatOverride;
        static volatile int _appliedFormat;
        static bool _loggedStereo;
        static bool _loggedWaitingImage;
        static bool _loggedFormatSkip;
        static bool _loggedCopyFail;

        static volatile int _eyeWidth;
        static volatile int _eyeHeight;

        public static int EyeWidth { get { return _eyeWidth; } }
        public static int EyeHeight { get { return _eyeHeight; } }
        public static int AppliedFormat { get { return _appliedFormat; } }

        static volatile Snapshot _latched;
        static readonly Snapshot[] _pendingFrame = new Snapshot[2];
        static readonly Snapshot[] _shownFrame = new Snapshot[2];

        // Called once per Unity frame before any tracking is applied, so the head pose,
        // the eye cameras and the submitted layer all use the same OpenXR sample.
        public static void LatchFrame()
        {
            Snapshot pose = _pose;
            _latched = pose != null && pose.Valid ? pose : null;
        }

        public static object LatchedFrame => _latched;

        // Render thread, while holding the eye's keyed mutex.
        public static void PublishFrame(int eye, object frame)
        {
            if (eye >= 0 && eye < 2)
                _pendingFrame[eye] = frame as Snapshot;
        }

        static Snapshot Current()
        {
            return _latched ?? _pose;
        }

        public static bool TryGetRawPose(out Quaternion rotation, out Vector3 position)
        {
            Snapshot snapshot = Current();
            if (snapshot == null || !snapshot.Valid)
            {
                rotation = Quaternion.identity;
                position = Vector3.zero;
                return false;
            }

            rotation = snapshot.Rotation;
            position = snapshot.Position;
            return true;
        }

        public static bool TryGetStereoEyes(out StereoEye left, out StereoEye right)
        {
            Snapshot snapshot = Current();
            EyeOffsets offsets = snapshot != null && snapshot.Eyes != null ? snapshot.Eyes : _offsets;
            if (offsets == null)
            {
                left = default(StereoEye);
                right = default(StereoEye);
                return false;
            }

            left = offsets.Left;
            right = offsets.Right;
            return left.Valid && right.Valid;
        }

        public static void SetSharedEyes(IntPtr left, IntPtr right, int width, int height, int format, bool keyed)
        {
            _sharedEyes = new SharedEyes
            {
                Left = left,
                Right = right,
                Width = width,
                Height = height,
                Format = format,
                Keyed = keyed
            };
        }

        public static void NoteSourceFormat(int format)
        {
            if (format == 0 || SameFamily(format, _appliedFormat))
                return;
            Interlocked.Exchange(ref _formatOverride, format);
        }

        public static void Start(string loaderDllPath, Action<string> log)
        {
            lock (Gate)
            {
                if (_thread != null)
                    return;

                _log = log ?? (_ => { });
                _stop = false;
                LastError = string.Empty;
                _pose = new Snapshot();
                _ready.Reset();
                _thread = new Thread(() => ThreadMain(loaderDllPath))
                {
                    IsBackground = true,
                    Name = "DereliktVR.OpenXR"
                };
                _thread.Start();
            }
        }

        public static void Stop()
        {
            Thread thread;
            lock (Gate)
            {
                _stop = true;
                thread = _thread;
            }

            if (thread != null && thread.IsAlive && !thread.Join(TimeSpan.FromSeconds(5)))
                _log("OpenXR thread did not exit within 5 seconds.");

            lock (Gate)
            {
                if (_thread == thread)
                    _thread = null;
            }
        }

        static void ThreadMain(string loaderDllPath)
        {
            ulong instance = 0;
            ulong session = 0;
            ulong localSpace = 0;
            ulong viewSpace = 0;
            IntPtr device = IntPtr.Zero;
            IntPtr context = IntPtr.Zero;
            Eye[] eyes = Array.Empty<Eye>();
            bool sessionRunning = false;
            bool exitRequested = false;

            // Under IL2CPP even Vector3/Quaternion construction and math run through
            // Il2CppInterop wrappers that call into the Il2Cpp runtime, which crashes on a
            // thread the runtime has never seen. Register this thread with the Il2Cpp domain.
            IntPtr il2cppThread = IL2CPP.il2cpp_thread_attach(IL2CPP.il2cpp_domain_get());

            try
            {
                OpenXrBindings.AssertLayouts();
                if (OpenXrBindings.LoadLibraryW(loaderDllPath) == IntPtr.Zero)
                {
                    Fail("Could not load OpenXR loader at " + loaderDllPath + ". Win32 error " + Marshal.GetLastWin32Error() + ".");
                    return;
                }

                if (!CreateInstance(out instance))
                    return;

                Interlocked.Exchange(ref _running, 1);
                _log("OpenXR instance created.");
                LogRuntime(instance);
                OpenXrControllers.Create(instance, _log);

                if (!GetHeadset(instance, out ulong systemId))
                    return;
                _headsetFound = true;

                if (!CreateDevice(instance, systemId, out device, out context))
                    return;

                if (!CreateSession(instance, systemId, device, out session))
                    return;

                SetColorSpace(instance, session);
                OpenXrControllers.Attach(session, _log);
                localSpace = CreateSpace(session, OpenXrBindings.XrReferenceSpaceType.Local, "local");
                viewSpace = CreateSpace(session, OpenXrBindings.XrReferenceSpaceType.View, "view");
                if (localSpace == 0 || viewSpace == 0)
                    return;

                eyes = CreateEyes(instance, session, systemId, device);
                if (eyes.Length == 0)
                    return;

                _log("OpenXR session ready. Put on the headset. Head tracking recenters on the first pose, and F8 recenters again.");

                while (!_stop || sessionRunning)
                {
                    PollEvents(instance, session, ref sessionRunning);
                    if (_stop && sessionRunning && !exitRequested)
                    {
                        OpenXrBindings.xrRequestExitSession(session);
                        exitRequested = true;
                    }

                    if (sessionRunning)
                    {
                        MaybeRecreateSwapchains(instance, session, systemId, device, ref eyes);
                        Frame(session, device, context, localSpace, viewSpace, eyes);
                        if (!_ready.IsSet)
                            _ready.Set();
                    }
                    else if (_stop)
                        break;
                    else
                        Thread.Sleep(50);
                }
            }
            catch (Exception ex)
            {
                Fail("OpenXR thread stopped: " + ex.Message);
            }
            finally
            {
                // Before _ready, so a caller woken by it sees the thread as stopped.
                Interlocked.Exchange(ref _running, 0);
                _stopped = true;
                _ready.Set();
                _pose = new Snapshot();
                OpenXrControllers.ClearPublished();
                DestroyEyes(eyes);
                if (sessionRunning && session != 0)
                    OpenXrBindings.xrEndSession(session);
                OpenXrControllers.DestroySpaces();
                if (viewSpace != 0)
                    OpenXrBindings.xrDestroySpace(viewSpace);
                if (localSpace != 0)
                    OpenXrBindings.xrDestroySpace(localSpace);
                if (session != 0)
                    OpenXrBindings.xrDestroySession(session);
                OpenXrControllers.DestroyActions();
                ReleaseOpened(0);
                ReleaseOpened(1);
                DestroyScreen();
                if (context != IntPtr.Zero)
                    Marshal.Release(context);
                if (device != IntPtr.Zero)
                    Marshal.Release(device);
                if (instance != 0)
                    OpenXrBindings.xrDestroyInstance(instance);
                _log("OpenXR shut down.");
                if (il2cppThread != IntPtr.Zero)
                    IL2CPP.il2cpp_thread_detach(il2cppThread);
            }
        }

        // SteamVR hands out TYPELESS swapchain textures, and a render target view on a typeless
        // texture needs an explicit format: with a null description creation fails, which left
        // the laser beams black (never cleared) and eye clears doing nothing.
        internal static IntPtr CreateView(IntPtr device, IntPtr texture, int format)
        {
            if (device == IntPtr.Zero || texture == IntPtr.Zero)
                return IntPtr.Zero;
            IntPtr desc = Marshal.AllocHGlobal(20);
            try
            {
                for (int i = 0; i < 20; i += 4)
                    Marshal.WriteInt32(desc, i, 0);
                Marshal.WriteInt32(desc, 0, format);
                Marshal.WriteInt32(desc, 4, 4); // D3D11_RTV_DIMENSION_TEXTURE2D, mip 0
                CreateRenderTargetViewDelegate createView = Vtable<CreateRenderTargetViewDelegate>(device, CreateRenderTargetViewSlot);
                IntPtr view;
                if (createView(device, texture, desc, out view) >= 0 && view != IntPtr.Zero)
                    return view;
                return createView(device, texture, IntPtr.Zero, out view) >= 0 ? view : IntPtr.Zero;
            }
            finally
            {
                Marshal.FreeHGlobal(desc);
            }
        }

        static bool _loggedPose;
        static bool _loggedFrame;

        // ---- Virtual screen -------------------------------------------------------------
        // Outside live gameplay (menus, inventory, pause, cinematics, loading) Unity hands
        // over its finished flat frame, UI included, and it is shown on a quad layer that
        // floats in front of the player instead of the stereo projection layer.

        sealed class SharedScreen
        {
            public IntPtr Handle;
            public int Width;
            public int Height;
            public bool Keyed;
        }

        static volatile bool _screenMode;
        static volatile SharedScreen _sharedScreen;
        static bool _wasScreen;
        static Eye _screenEye;
        static IntPtr _screenOpened;
        static IntPtr _screenMutex;
        static long _screenOpenedHandle;
        static bool _screenCopied;
        static bool _screenPlaced;
        static volatile bool _screenRecenter;
        static OpenXrBindings.XrPosef _screenPose;
        static bool _loggedScreen;

        public static void SetScreenMode(bool active)
        {
            _screenMode = active;
        }

        public static void SetSharedScreen(IntPtr handle, int width, int height, bool keyed)
        {
            SharedScreen current = _sharedScreen;
            if (current != null && current.Handle == handle && current.Width == width && current.Height == height && current.Keyed == keyed)
                return;
            _sharedScreen = new SharedScreen { Handle = handle, Width = width, Height = height, Keyed = keyed };
        }

        const int EventDataReferenceSpaceChangePending = 22;
        static long _spaceChangeTime;
        static int _runtimeRecenters;
        static int _runtimeRecentersSeen;

        // True once after the runtime recentered its tracking space.
        public static bool ConsumeRuntimeRecenter()
        {
            int count = Volatile.Read(ref _runtimeRecenters);
            if (count == _runtimeRecentersSeen)
                return false;
            _runtimeRecentersSeen = count;
            return true;
        }

        // During gameplay the screen's shared texture carries the HUD instead, shown as a quad
        // locked to the head (view space) in front of the stereo image.
        static volatile bool _hudMode;
        static float _hudDistance = 1f;
        static float _hudWidth = 0.9f;
        static bool _loggedHudLayer;

        public static void SetHud(bool active, float distance, float width)
        {
            _hudDistance = Mathf.Max(0.2f, distance);
            _hudWidth = Mathf.Max(0.1f, width);
            _hudMode = active;
        }

        // Copies this frame's HUD into the screen swapchain; true when there is an image to show.
        static bool FrameHud(ulong session, IntPtr device, IntPtr context, bool render)
        {
            if (!_hudMode || !render || !SyncSharedScreen(device) || !EnsureScreenSwapchain(session))
                return false;
            bool held;
            uint index;
            bool ready = AcquireImage(_screenEye, out index, out held);
            bool shown = ready && CopyScreen(context, index);
            if (held)
            {
                var release = new OpenXrBindings.XrSwapchainImageReleaseInfo { Type = OpenXrBindings.XrStructureType.SwapchainImageReleaseInfo };
                OpenXrBindings.xrReleaseSwapchainImage(_screenEye.Swapchain, ref release);
            }

            return shown;
        }

        static OpenXrBindings.XrCompositionLayerQuad HudLayer(ulong viewSpace)
        {
            float width = _hudWidth;
            return new OpenXrBindings.XrCompositionLayerQuad
            {
                Type = OpenXrBindings.XrStructureType.CompositionLayerQuad,
                // Blend with the texture's alpha: the HUD texture is cleared transparent.
                LayerFlags = XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT,
                Space = viewSpace,
                EyeVisibility = 0,
                SubImage = new OpenXrBindings.XrSwapchainSubImage
                {
                    Swapchain = _screenEye.Swapchain,
                    ImageRect = new OpenXrBindings.XrRect2Di
                    {
                        Offset = new OpenXrBindings.XrOffset2Di(),
                        Extent = new OpenXrBindings.XrExtent2Di { Width = (int)_screenEye.Width, Height = (int)_screenEye.Height }
                    },
                    ImageArrayIndex = 0
                },
                Pose = new OpenXrBindings.XrPosef
                {
                    Orientation = new OpenXrBindings.XrQuaternionf { W = 1f },
                    Position = new OpenXrBindings.XrVector3f { Z = -_hudDistance }
                },
                Size = new OpenXrBindings.XrExtent2Df { Width = width, Height = width * _screenEye.Height / _screenEye.Width }
            };
        }

        const ulong XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT = 0x00000002;

        // F8: move the screen in front of the current view.
        public static void RecenterScreen()
        {
            _screenRecenter = true;
        }

        static void FrameScreen(ulong session, IntPtr device, IntPtr context, ulong localSpace, OpenXrBindings.XrFrameState state, bool render)
        {
            bool layer = false;
            if (render && SyncSharedScreen(device) && EnsureScreenSwapchain(session))
            {
                bool held;
                uint index;
                bool ready = AcquireImage(_screenEye, out index, out held);
                if (ready)
                    layer = CopyScreen(context, index);
                if (held)
                {
                    var release = new OpenXrBindings.XrSwapchainImageReleaseInfo { Type = OpenXrBindings.XrStructureType.SwapchainImageReleaseInfo };
                    OpenXrBindings.xrReleaseSwapchainImage(_screenEye.Swapchain, ref release);
                }
            }

            if (_screenRecenter)
            {
                _screenRecenter = false;
                _screenPlaced = false;
            }

            if (!_screenPlaced)
                _screenPlaced = PlaceScreen();

            bool beams = layer && _screenPlaced && EnsureBeam(session, device, context);
            UpdatePointers();
            int ended = SubmitScreen(session, state, localSpace, layer && _screenPlaced, beams);
            if (ended == OpenXrBindings.XR_SUCCESS && layer && _screenPlaced && !_loggedScreen)
            {
                _loggedScreen = true;
                _log("Virtual screen is being submitted to the headset.");
            }
            else if (ended != OpenXrBindings.XR_SUCCESS && !_loggedFrame)
            {
                _loggedFrame = true;
                _log("xrEndFrame (screen) returned " + ResultName(session, ended) + ".");
            }
        }

        // Level with the head, straight ahead along the current heading, facing the player.
        static bool PlaceScreen()
        {
            Snapshot pose = _pose;
            if (pose == null || !pose.Valid)
                return false;

            OpenXrBindings.XrQuaternionf q = pose.RawHead.Orientation;
            Vector3 forward = new Quaternion(q.X, q.Y, q.Z, q.W) * new Vector3(0f, 0f, -1f);
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f)
                forward = new Vector3(0f, 0f, -1f);
            forward.Normalize();

            // Rotating (0,0,-1) by angle a about +Y gives (-sin a, 0, -cos a); the quad's +Z
            // normal then points back at the player.
            float angle = Mathf.Atan2(-forward.x, -forward.z);
            float distance = Plugin.ScreenDistance.Value;
            OpenXrBindings.XrVector3f head = pose.RawHead.Position;
            _screenPose = new OpenXrBindings.XrPosef
            {
                Orientation = new OpenXrBindings.XrQuaternionf { X = 0f, Y = Mathf.Sin(angle * 0.5f), Z = 0f, W = Mathf.Cos(angle * 0.5f) },
                Position = new OpenXrBindings.XrVector3f
                {
                    X = head.X + forward.x * distance,
                    Y = head.Y,
                    Z = head.Z + forward.z * distance
                }
            };
            return true;
        }

        static bool SyncSharedScreen(IntPtr device)
        {
            SharedScreen shared = _sharedScreen;
            if (shared == null || shared.Handle == IntPtr.Zero || shared.Width <= 0 || shared.Height <= 0)
                return false;

            long handle = shared.Handle.ToInt64();
            if (handle == _screenOpenedHandle && _screenOpened != IntPtr.Zero)
                return true;

            ReleaseScreenOpened();
            Guid textureId = IidTexture2D;
            IntPtr texture;
            int hr = Vtable<OpenSharedDelegate>(device, 28)(device, shared.Handle, ref textureId, out texture);
            if (hr < 0 || texture == IntPtr.Zero)
            {
                if (!_loggedCopyFail)
                {
                    _loggedCopyFail = true;
                    _log("OpenSharedResource (screen) failed with HRESULT 0x" + hr.ToString("X8") + ".");
                }

                return false;
            }

            _screenOpened = texture;
            _screenOpenedHandle = handle;
            if (shared.Keyed)
            {
                Guid mutexId = IidKeyedMutex;
                Marshal.QueryInterface(texture, ref mutexId, out _screenMutex);
            }

            return true;
        }

        static bool EnsureScreenSwapchain(ulong session)
        {
            SharedScreen shared = _sharedScreen;
            if (shared == null)
                return false;
            if (_screenEye != null && _screenEye.Width == (uint)shared.Width && _screenEye.Height == (uint)shared.Height)
                return true;

            if (_screenEye != null)
            {
                DestroyEyes(new[] { _screenEye });
                _screenEye = null;
                _screenCopied = false;
            }

            var eye = new Eye { Width = (uint)shared.Width, Height = (uint)shared.Height };
            var createInfo = new OpenXrBindings.XrSwapchainCreateInfo
            {
                Type = OpenXrBindings.XrStructureType.SwapchainCreateInfo,
                UsageFlags = OpenXrBindings.XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT
                    | OpenXrBindings.XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT,
                Format = _appliedFormat != 0 ? _appliedFormat : OpenXrBindings.DXGI_FORMAT_R8G8B8A8_UNORM,
                SampleCount = 1,
                Width = eye.Width,
                Height = eye.Height,
                FaceCount = 1,
                ArraySize = 1,
                MipCount = 1
            };
            if (!Check(session, OpenXrBindings.xrCreateSwapchain(session, ref createInfo, out eye.Swapchain), "xrCreateSwapchain(screen)"))
                return false;

            uint imageCount;
            if (!Check(session, OpenXrBindings.xrEnumerateSwapchainImages(eye.Swapchain, 0, out imageCount, null), "xrEnumerateSwapchainImages(screen)") || imageCount == 0)
            {
                OpenXrBindings.xrDestroySwapchain(eye.Swapchain);
                return false;
            }

            eye.Images = new OpenXrBindings.XrSwapchainImageD3D11KHR[imageCount];
            for (int image = 0; image < eye.Images.Length; image++)
                eye.Images[image].Type = OpenXrBindings.XrStructureType.SwapchainImageD3D11Khr;
            if (!Check(session, OpenXrBindings.xrEnumerateSwapchainImages(eye.Swapchain, imageCount, out imageCount, eye.Images), "xrEnumerateSwapchainImages(screen)"))
            {
                OpenXrBindings.xrDestroySwapchain(eye.Swapchain);
                return false;
            }

            _screenEye = eye;
            _log("Virtual screen swapchain " + eye.Width + "x" + eye.Height + " format " + createInfo.Format + ".");
            return true;
        }

        // Same keyed-mutex protocol as the eyes: key 1 is a new Unity frame, key 0 the one
        // already shown. If Unity holds the lock, the swapchain keeps an earlier frame.
        static bool CopyScreen(IntPtr context, uint index)
        {
            if (_screenOpened == IntPtr.Zero || _screenEye == null || index >= _screenEye.Images.Length)
                return false;

            SharedScreen shared = _sharedScreen;
            bool keyed = shared != null && shared.Keyed && _screenMutex != IntPtr.Zero;
            if (keyed)
            {
                AcquireSyncDelegate acquire = Vtable<AcquireSyncDelegate>(_screenMutex, 8);
                if (acquire(_screenMutex, 1, 0) != 0 && acquire(_screenMutex, 0, 0) != 0)
                    return _screenCopied;
            }

            Vtable<CopySubresourceDelegate>(context, 46)(context, _screenEye.Images[index].Texture, 0, 0, 0, 0, _screenOpened, 0, IntPtr.Zero);
            Vtable<FlushDelegate>(context, 111)(context);
            if (keyed)
                Vtable<ReleaseSyncDelegate>(_screenMutex, 9)(_screenMutex, 0);

            _screenCopied = true;
            return true;
        }

        static int SubmitScreen(ulong session, OpenXrBindings.XrFrameState state, ulong localSpace, bool withLayer, bool withBeams)
        {
            var quads = new System.Collections.Generic.List<OpenXrBindings.XrCompositionLayerQuad>(3);
            var layerPtrs = new System.Collections.Generic.List<IntPtr>(3);
            IntPtr layerList = IntPtr.Zero;
            try
            {
                var end = new OpenXrBindings.XrFrameEndInfo
                {
                    Type = OpenXrBindings.XrStructureType.FrameEndInfo,
                    DisplayTime = state.PredictedDisplayTime,
                    EnvironmentBlendMode = OpenXrBindings.XrEnvironmentBlendMode.Opaque,
                    LayerCount = 0,
                    Layers = IntPtr.Zero
                };

                if (withLayer)
                {
                    float width = Plugin.ScreenWidth.Value;
                    var layer = new OpenXrBindings.XrCompositionLayerQuad
                    {
                        Type = OpenXrBindings.XrStructureType.CompositionLayerQuad,
                        LayerFlags = 0,
                        Space = localSpace,
                        EyeVisibility = 0,
                        SubImage = new OpenXrBindings.XrSwapchainSubImage
                        {
                            Swapchain = _screenEye.Swapchain,
                            ImageRect = new OpenXrBindings.XrRect2Di
                            {
                                Offset = new OpenXrBindings.XrOffset2Di(),
                                Extent = new OpenXrBindings.XrExtent2Di { Width = (int)_screenEye.Width, Height = (int)_screenEye.Height }
                            },
                            ImageArrayIndex = 0
                        },
                        Pose = _screenPose,
                        Size = new OpenXrBindings.XrExtent2Df { Width = width, Height = width * _screenEye.Height / _screenEye.Width }
                    };
                    quads.Add(layer);

                    // Laser beams composite after (on top of) the screen; they end at its surface.
                    if (withBeams)
                        AddBeamLayers(quads, localSpace);

                    int quadSize = Marshal.SizeOf<OpenXrBindings.XrCompositionLayerQuad>();
                    layerList = Marshal.AllocHGlobal(IntPtr.Size * quads.Count);
                    for (int i = 0; i < quads.Count; i++)
                    {
                        IntPtr quad = Marshal.AllocHGlobal(quadSize);
                        layerPtrs.Add(quad);
                        Marshal.StructureToPtr(quads[i], quad, false);
                        Marshal.WriteIntPtr(layerList, i * IntPtr.Size, quad);
                    }

                    end.LayerCount = (uint)quads.Count;
                    end.Layers = layerList;
                }

                return OpenXrBindings.xrEndFrame(session, ref end);
            }
            finally
            {
                if (layerList != IntPtr.Zero)
                    Marshal.FreeHGlobal(layerList);
                foreach (IntPtr quad in layerPtrs)
                    Marshal.FreeHGlobal(quad);
            }
        }

        static void ReleaseScreenOpened()
        {
            if (_screenMutex != IntPtr.Zero)
            {
                Marshal.Release(_screenMutex);
                _screenMutex = IntPtr.Zero;
            }

            if (_screenOpened != IntPtr.Zero)
            {
                Marshal.Release(_screenOpened);
                _screenOpened = IntPtr.Zero;
            }

            _screenOpenedHandle = 0;
            _screenCopied = false;
        }

        static void DestroyScreen()
        {
            if (_screenEye != null)
            {
                DestroyEyes(new[] { _screenEye });
                _screenEye = null;
            }

            ReleaseScreenOpened();
            DestroyBeam();
            _screenPlaced = false;
            _wasScreen = false;
        }

        static void Frame(ulong session, IntPtr device, IntPtr context, ulong localSpace, ulong viewSpace, Eye[] eyes)
        {
            var wait = new OpenXrBindings.XrFrameWaitInfo { Type = OpenXrBindings.XrStructureType.FrameWaitInfo };
            var state = new OpenXrBindings.XrFrameState { Type = OpenXrBindings.XrStructureType.FrameState };
            int waited = OpenXrBindings.xrWaitFrame(session, ref wait, ref state);
            if (waited != OpenXrBindings.XR_SUCCESS)
            {
                if (!_loggedFrame)
                {
                    _loggedFrame = true;
                    _log("xrWaitFrame returned " + ResultName(session, waited) + ".");
                }

                return;
            }

            var begin = new OpenXrBindings.XrFrameBeginInfo { Type = OpenXrBindings.XrStructureType.FrameBeginInfo };
            int begun = OpenXrBindings.xrBeginFrame(session, ref begin);
            if (begun != OpenXrBindings.XR_SUCCESS && begun != OpenXrBindings.XR_FRAME_DISCARDED)
            {
                if (!_loggedFrame)
                {
                    _loggedFrame = true;
                    _log("xrBeginFrame returned " + ResultName(session, begun) + ".");
                }

                return;
            }

            OpenXrControllers.Sync(session, state.PredictedDisplayTime, localSpace);
            var views = new OpenXrBindings.XrView[Math.Max(eyes.Length, 2)];
            bool located = begun == OpenXrBindings.XR_SUCCESS
                && Locate(session, localSpace, viewSpace, state.PredictedDisplayTime, views);
            if (located && _spaceChangeTime != 0 && state.PredictedDisplayTime >= _spaceChangeTime)
            {
                // The pose just published is in the new space: recenter the screen here and
                // let the Unity side recenter the head (and controllers) on its next frame.
                _spaceChangeTime = 0;
                _screenRecenter = true;
                Interlocked.Increment(ref _runtimeRecenters);
            }
            if (_screenMode)
            {
                _wasScreen = true;
                FrameScreen(session, device, context, localSpace, state, begun == OpenXrBindings.XR_SUCCESS);
                return;
            }

            if (_wasScreen)
            {
                // Place the screen afresh in front of wherever the player looks next time.
                _wasScreen = false;
                _screenPlaced = false;
                ClearPointers();
            }

            uint[] indices = new uint[eyes.Length];
            bool[] acquired = new bool[eyes.Length];
            var contents = new Snapshot[2];
            bool showStereo = false;
            if (located && eyes.Length >= 2 && SyncSharedTextures(device))
            {
                showStereo = true;
                for (int i = 0; i < 2; i++)
                {
                    bool held;
                    bool ready = AcquireImage(eyes[i], out indices[i], out held);
                    acquired[i] = held;
                    if (!ready || !CopySharedIntoEye(context, i, eyes[i], indices[i], out contents[i]))
                        showStereo = false;
                }
            }

            // xrEndFrame composites the last *released* image of each swapchain, so release
            // first. Releasing afterwards showed the previous frame's image (and the very
            // first submit failed with XR_ERROR_LAYER_INVALID).
            for (int i = 0; i < acquired.Length; i++)
            {
                if (!acquired[i])
                    continue;
                var release = new OpenXrBindings.XrSwapchainImageReleaseInfo { Type = OpenXrBindings.XrStructureType.SwapchainImageReleaseInfo };
                OpenXrBindings.xrReleaseSwapchainImage(eyes[i].Swapchain, ref release);
                acquired[i] = false;
            }

            // Submit each eye with the pose Unity rendered it from, not this frame's newer
            // pose, otherwise the compositor reprojects by the difference and the image swims.
            for (int i = 0; i < 2 && i < views.Length; i++)
            {
                Snapshot shown = contents[i];
                if (shown != null && shown.Views != null && shown.Views.Length > i)
                    views[i] = shown.Views[i];
            }

            bool hud = showStereo && located && FrameHud(session, device, context, begun == OpenXrBindings.XR_SUCCESS);
            if (hud && !_loggedHudLayer)
            {
                _loggedHudLayer = true;
                _log("HUD layer is being submitted to the headset.");
            }

            int ended = Submit(session, state, localSpace, eyes, views, showStereo && located, hud, viewSpace);
            if (!showStereo && !_loggedWaitingImage && _pose != null && _pose.Valid)
            {
                _loggedWaitingImage = true;
                _log(_sharedEyes == null
                    ? "Pose is valid, but no eye textures have been copied yet."
                    : "Eye textures are not ready to copy into the headset.");
            }
            if (ended == OpenXrBindings.XR_SUCCESS && showStereo && !_loggedStereo)
            {
                _loggedStereo = true;
                _log("Stereo frames are being submitted to the headset.");
            }
            else if (ended != OpenXrBindings.XR_SUCCESS && !_loggedFrame)
            {
                _loggedFrame = true;
                _log("xrEndFrame returned " + ResultName(session, ended) + ".");
            }

            for (int i = 0; i < acquired.Length; i++)
            {
                if (!acquired[i])
                    continue;
                var release = new OpenXrBindings.XrSwapchainImageReleaseInfo { Type = OpenXrBindings.XrStructureType.SwapchainImageReleaseInfo };
                OpenXrBindings.xrReleaseSwapchainImage(eyes[i].Swapchain, ref release);
            }
        }

        static bool AcquireImage(Eye eye, out uint index, out bool acquired)
        {
            index = 0;
            acquired = false;
            var acquire = new OpenXrBindings.XrSwapchainImageAcquireInfo { Type = OpenXrBindings.XrStructureType.SwapchainImageAcquireInfo };
            if (OpenXrBindings.xrAcquireSwapchainImage(eye.Swapchain, ref acquire, out index) != OpenXrBindings.XR_SUCCESS)
                return false;

            acquired = true;
            var wait = new OpenXrBindings.XrSwapchainImageWaitInfo
            {
                Type = OpenXrBindings.XrStructureType.SwapchainImageWaitInfo,
                Timeout = 100000000L
            };
            return OpenXrBindings.xrWaitSwapchainImage(eye.Swapchain, ref wait) == OpenXrBindings.XR_SUCCESS;
        }

        static bool Locate(ulong session, ulong localSpace, ulong viewSpace, long displayTime, OpenXrBindings.XrView[] views)
        {
            var location = new OpenXrBindings.XrSpaceLocation { Type = OpenXrBindings.XrStructureType.SpaceLocation };
            int located = OpenXrBindings.xrLocateSpace(viewSpace, localSpace, displayTime, ref location);
            bool orientationValid = located == OpenXrBindings.XR_SUCCESS
                && (location.LocationFlags & OpenXrBindings.XR_SPACE_LOCATION_ORIENTATION_VALID_BIT) != 0;
            bool positionValid = located == OpenXrBindings.XR_SUCCESS
                && (location.LocationFlags & OpenXrBindings.XR_SPACE_LOCATION_POSITION_VALID_BIT) != 0;

            var locate = new OpenXrBindings.XrViewLocateInfo
            {
                Type = OpenXrBindings.XrStructureType.ViewLocateInfo,
                ViewConfigurationType = OpenXrBindings.XrViewConfigurationType.PrimaryStereo,
                DisplayTime = displayTime,
                Space = localSpace
            };
            var viewState = new OpenXrBindings.XrViewState { Type = OpenXrBindings.XrStructureType.ViewState };
            for (int i = 0; i < views.Length; i++)
                views[i].Type = OpenXrBindings.XrStructureType.View;

            uint count;
            int result = OpenXrBindings.xrLocateViews(session, ref locate, ref viewState, (uint)views.Length, out count, views);
            EyeOffsets eyes = PublishRelativeEyes(session, viewSpace, displayTime);
            bool viewOrientationValid = (viewState.ViewStateFlags & OpenXrBindings.XR_VIEW_STATE_ORIENTATION_VALID_BIT) != 0;
            bool viewsValid = result == OpenXrBindings.XR_SUCCESS && count >= 2 && viewOrientationValid;

            if (orientationValid)
            {
                OpenXrBindings.XrVector3f position = location.Pose.Position;
                OpenXrBindings.XrQuaternionf rotation = location.Pose.Orientation;
                var snapshot = new Snapshot
                {
                    Valid = true,
                    Rotation = new Quaternion(rotation.X, rotation.Y, -rotation.Z, -rotation.W),
                    Position = positionValid
                        ? new Vector3(position.X, position.Y, -position.Z)
                        : Vector3.zero,
                    Views = viewsValid ? (OpenXrBindings.XrView[])views.Clone() : null,
                    Eyes = eyes,
                    RawHead = location.Pose
                };
                _pose = snapshot;
                if (!_loggedPose)
                {
                    _loggedPose = true;
                    _log("Headset pose valid. Unity rotation "
                        + snapshot.Rotation.x.ToString("0.00") + ", "
                        + snapshot.Rotation.y.ToString("0.00") + ", "
                        + snapshot.Rotation.z.ToString("0.00") + ", "
                        + snapshot.Rotation.w.ToString("0.00")
                        + " position "
                        + snapshot.Position.x.ToString("0.00") + ", "
                        + snapshot.Position.y.ToString("0.00") + ", "
                        + snapshot.Position.z.ToString("0.00"));
                }
            }

            return viewsValid;
        }

        static EyeOffsets PublishRelativeEyes(ulong session, ulong viewSpace, long displayTime)
        {
            var views = new OpenXrBindings.XrView[2];
            views[0].Type = OpenXrBindings.XrStructureType.View;
            views[1].Type = OpenXrBindings.XrStructureType.View;
            var locate = new OpenXrBindings.XrViewLocateInfo
            {
                Type = OpenXrBindings.XrStructureType.ViewLocateInfo,
                ViewConfigurationType = OpenXrBindings.XrViewConfigurationType.PrimaryStereo,
                DisplayTime = displayTime,
                Space = viewSpace
            };
            var viewState = new OpenXrBindings.XrViewState { Type = OpenXrBindings.XrStructureType.ViewState };
            uint count;
            int result = OpenXrBindings.xrLocateViews(session, ref locate, ref viewState, 2, out count, views);
            if (result != OpenXrBindings.XR_SUCCESS || count < 2)
            {
                _offsets = new EyeOffsets();
                return null;
            }

            var offsets = new EyeOffsets
            {
                Left = ToStereoEye(views[0]),
                Right = ToStereoEye(views[1])
            };
            _offsets = offsets;
            return offsets;
        }

        static StereoEye ToStereoEye(OpenXrBindings.XrView view)
        {
            OpenXrBindings.XrVector3f position = view.Pose.Position;
            OpenXrBindings.XrQuaternionf rotation = view.Pose.Orientation;
            return new StereoEye
            {
                Valid = true,
                LocalPosition = new Vector3(position.X, position.Y, -position.Z),
                LocalRotation = new Quaternion(rotation.X, rotation.Y, -rotation.Z, -rotation.W),
                AngleLeft = view.Fov.AngleLeft,
                AngleRight = view.Fov.AngleRight,
                AngleUp = view.Fov.AngleUp,
                AngleDown = view.Fov.AngleDown
            };
        }

        static bool AcquireAndClear(IntPtr context, Eye eye)
        {
            var acquire = new OpenXrBindings.XrSwapchainImageAcquireInfo { Type = OpenXrBindings.XrStructureType.SwapchainImageAcquireInfo };
            uint index;
            if (OpenXrBindings.xrAcquireSwapchainImage(eye.Swapchain, ref acquire, out index) != OpenXrBindings.XR_SUCCESS)
                return false;

            var wait = new OpenXrBindings.XrSwapchainImageWaitInfo
            {
                Type = OpenXrBindings.XrStructureType.SwapchainImageWaitInfo,
                Timeout = 100000000L
            };
            int waited = OpenXrBindings.xrWaitSwapchainImage(eye.Swapchain, ref wait);
            if (waited == OpenXrBindings.XR_SUCCESS && index < eye.RenderTargets.Length && eye.RenderTargets[index] != IntPtr.Zero)
            {
                ClearRenderTargetViewDelegate clear = Vtable<ClearRenderTargetViewDelegate>(context, ClearRenderTargetViewSlot);
                clear(context, eye.RenderTargets[index], new[] { 0f, 0f, 0f, 1f });
            }

            return true;
        }

        static int Submit(ulong session, OpenXrBindings.XrFrameState state, ulong localSpace, Eye[] eyes, OpenXrBindings.XrView[] views, bool withLayer, bool withHud, ulong viewSpace)
        {
            IntPtr viewPtr = IntPtr.Zero;
            IntPtr layerPtr = IntPtr.Zero;
            IntPtr layerList = IntPtr.Zero;
            IntPtr hudPtr = IntPtr.Zero;
            try
            {
                var end = new OpenXrBindings.XrFrameEndInfo
                {
                    Type = OpenXrBindings.XrStructureType.FrameEndInfo,
                    DisplayTime = state.PredictedDisplayTime,
                    EnvironmentBlendMode = OpenXrBindings.XrEnvironmentBlendMode.Opaque,
                    LayerCount = 0,
                    Layers = IntPtr.Zero
                };

                if (withLayer)
                {
                    int viewSize = Marshal.SizeOf<OpenXrBindings.XrCompositionLayerProjectionView>();
                    viewPtr = Marshal.AllocHGlobal(viewSize * eyes.Length);
                    for (int i = 0; i < eyes.Length; i++)
                    {
                        var projectionView = new OpenXrBindings.XrCompositionLayerProjectionView
                        {
                            Type = OpenXrBindings.XrStructureType.CompositionLayerProjectionView,
                            Pose = views[i].Pose,
                            Fov = views[i].Fov,
                            SubImage = new OpenXrBindings.XrSwapchainSubImage
                            {
                                Swapchain = eyes[i].Swapchain,
                                ImageRect = new OpenXrBindings.XrRect2Di
                                {
                                    Offset = new OpenXrBindings.XrOffset2Di(),
                                    Extent = new OpenXrBindings.XrExtent2Di
                                    {
                                        Width = (int)eyes[i].Width,
                                        Height = (int)eyes[i].Height
                                    }
                                },
                                ImageArrayIndex = 0
                            }
                        };
                        Marshal.StructureToPtr(projectionView, viewPtr + (i * viewSize), false);
                    }

                    var layer = new OpenXrBindings.XrCompositionLayerProjection
                    {
                        Type = OpenXrBindings.XrStructureType.CompositionLayerProjection,
                        LayerFlags = 0,
                        Space = localSpace,
                        ViewCount = (uint)eyes.Length,
                        Views = viewPtr
                    };
                    layerPtr = Marshal.AllocHGlobal(Marshal.SizeOf<OpenXrBindings.XrCompositionLayerProjection>());
                    Marshal.StructureToPtr(layer, layerPtr, false);
                    layerList = Marshal.AllocHGlobal(IntPtr.Size * 2);
                    Marshal.WriteIntPtr(layerList, layerPtr);
                    end.LayerCount = 1;
                    if (withHud && _screenEye != null)
                    {
                        hudPtr = Marshal.AllocHGlobal(Marshal.SizeOf<OpenXrBindings.XrCompositionLayerQuad>());
                        Marshal.StructureToPtr(HudLayer(viewSpace), hudPtr, false);
                        Marshal.WriteIntPtr(layerList, IntPtr.Size, hudPtr);
                        end.LayerCount = 2;
                    }

                    end.Layers = layerList;
                }

                return OpenXrBindings.xrEndFrame(session, ref end);
            }
            finally
            {
                if (layerList != IntPtr.Zero)
                    Marshal.FreeHGlobal(layerList);
                if (layerPtr != IntPtr.Zero)
                    Marshal.FreeHGlobal(layerPtr);
                if (hudPtr != IntPtr.Zero)
                    Marshal.FreeHGlobal(hudPtr);
                if (viewPtr != IntPtr.Zero)
                    Marshal.FreeHGlobal(viewPtr);
            }
        }

        static readonly Guid IidTexture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        static readonly Guid IidKeyedMutex = new Guid("9d8e1289-d7b3-465f-8126-250e349af85d");

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int OpenSharedDelegate(IntPtr self, IntPtr handle, ref Guid iid, out IntPtr resource);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int AcquireSyncDelegate(IntPtr self, ulong key, uint milliseconds);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int ReleaseSyncDelegate(IntPtr self, ulong key);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void CopySubresourceDelegate(IntPtr self, IntPtr destination, uint destinationSubresource, uint x, uint y, uint z, IntPtr source, uint sourceSubresource, IntPtr box);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void FlushDelegate(IntPtr self);

        static bool SyncSharedTextures(IntPtr device)
        {
            SharedEyes shared = _sharedEyes;
            if (shared == null || shared.Left == IntPtr.Zero || shared.Right == IntPtr.Zero)
                return false;
            if (shared.Width != EyeWidth || shared.Height != EyeHeight || EyeWidth == 0)
                return false;

            IntPtr[] handles = { shared.Left, shared.Right };
            for (int i = 0; i < 2; i++)
            {
                long handle = handles[i].ToInt64();
                if (handle == _openedHandle[i] && _openedShared[i] != IntPtr.Zero)
                    continue;

                ReleaseOpened(i);
                Guid textureId = IidTexture2D;
                IntPtr texture;
                OpenSharedDelegate open = Vtable<OpenSharedDelegate>(device, 28);
                int hr = open(device, handles[i], ref textureId, out texture);
                if (hr < 0 || texture == IntPtr.Zero)
                {
                    if (!_loggedCopyFail)
                    {
                        _loggedCopyFail = true;
                        _log("OpenSharedResource failed with HRESULT 0x" + hr.ToString("X8") + ".");
                    }

                    return false;
                }

                _openedShared[i] = texture;
                _openedHandle[i] = handle;
                if (shared.Keyed)
                {
                    Guid mutexId = IidKeyedMutex;
                    IntPtr mutex;
                    Marshal.QueryInterface(texture, ref mutexId, out mutex);
                    _sharedMutex[i] = mutex;
                }
            }

            return _openedShared[0] != IntPtr.Zero && _openedShared[1] != IntPtr.Zero;
        }

        // Unity holds an eye's keyed mutex only for one CopySubresource, then releases with
        // key 1, so a short wait almost always gets the fresh image.
        const uint BusyWaitMilliseconds = 3;

        // Copies the latest Unity image into the acquired swapchain image. content is the
        // snapshot the swapchain image holds afterwards, for submitting it with the right pose.
        static bool CopySharedIntoEye(IntPtr context, int eye, Eye target, uint index, out Snapshot content)
        {
            content = null;
            if (eye < 0 || eye > 1 || _openedShared[eye] == IntPtr.Zero || index >= target.Images.Length)
                return false;
            if (target.Filled.Length != target.Images.Length)
            {
                target.Filled = new bool[target.Images.Length];
                target.Contents = new Snapshot[target.Images.Length];
            }

            SharedEyes shared = _sharedEyes;
            bool keyed = shared != null && shared.Keyed && _sharedMutex[eye] != IntPtr.Zero;
            if (keyed)
            {
                // Key 1 is a new Unity image, key 0 is the one already shown, which is still
                // valid to copy again. AcquireSync returns WAIT_TIMEOUT (0x102), a success
                // HRESULT, when the lock is busy, so only S_OK means ownership.
                IntPtr mutex = _sharedMutex[eye];
                AcquireSyncDelegate acquire = Vtable<AcquireSyncDelegate>(mutex, 8);
                if (acquire(mutex, 1, 0) == 0)
                {
                    _shownFrame[eye] = _pendingFrame[eye];
                }
                else if (acquire(mutex, 0, 0) != 0)
                {
                    // Unity is mid-copy. Skipping the copy here used to submit whatever this
                    // swapchain image held from several frames ago with the newest pose,
                    // which showed as a one-frame jump when the head was moving.
                    if (acquire(mutex, 1, BusyWaitMilliseconds) == 0)
                    {
                        _shownFrame[eye] = _pendingFrame[eye];
                    }
                    else
                    {
                        // Still busy: show the image's existing contents with their own pose.
                        content = target.Contents[index];
                        return target.Filled[index];
                    }
                }
            }
            else
            {
                _shownFrame[eye] = _pendingFrame[eye];
            }

            CopySubresourceDelegate copy = Vtable<CopySubresourceDelegate>(context, 46);
            copy(context, target.Images[index].Texture, 0, 0, 0, 0, _openedShared[eye], 0, IntPtr.Zero);
            FlushDelegate flush = Vtable<FlushDelegate>(context, 111);
            flush(context);
            if (keyed)
            {
                ReleaseSyncDelegate release = Vtable<ReleaseSyncDelegate>(_sharedMutex[eye], 9);
                release(_sharedMutex[eye], 0);
            }

            target.Filled[index] = true;
            target.Contents[index] = _shownFrame[eye];
            content = _shownFrame[eye];
            return true;
        }

        static void ReleaseOpened(int eye)
        {
            if (_sharedMutex[eye] != IntPtr.Zero)
            {
                Marshal.Release(_sharedMutex[eye]);
                _sharedMutex[eye] = IntPtr.Zero;
            }

            if (_openedShared[eye] != IntPtr.Zero)
            {
                Marshal.Release(_openedShared[eye]);
                _openedShared[eye] = IntPtr.Zero;
            }

            _openedHandle[eye] = 0;
            _shownFrame[eye] = null;
        }

        static void MaybeRecreateSwapchains(ulong instance, ulong session, ulong systemId, IntPtr device, ref Eye[] eyes)
        {
            long want = Interlocked.Read(ref _formatOverride);
            if (want == 0 || want == _appliedFormat || eyes == null || eyes.Length == 0 || eyes[0] == null)
                return;
            if (!FormatSupported(session, want))
            {
                if (!_loggedFormatSkip)
                {
                    _loggedFormatSkip = true;
                    _log("Headset swapchain cannot use DXGI format " + want + ". Keeping " + _appliedFormat + ".");
                }

                Interlocked.Exchange(ref _formatOverride, 0);
                return;
            }

            _log("Recreating eye swapchains for DXGI format " + want + ".");
            Eye[] created = CreateEyes(instance, session, systemId, device, eyes[0].Width, eyes[0].Height, want);
            if (created.Length == 0)
            {
                Interlocked.Exchange(ref _formatOverride, 0);
                return;
            }

            DestroyEyes(eyes);
            eyes = created;
        }

        static bool FormatSupported(ulong session, long format)
        {
            uint count;
            if (OpenXrBindings.xrEnumerateSwapchainFormats(session, 0, out count, null) != OpenXrBindings.XR_SUCCESS || count == 0)
                return false;
            long[] formats = new long[count];
            if (OpenXrBindings.xrEnumerateSwapchainFormats(session, count, out count, formats) != OpenXrBindings.XR_SUCCESS)
                return false;
            for (int i = 0; i < formats.Length; i++)
            {
                if (formats[i] == format)
                    return true;
            }

            return false;
        }

        static bool SameFamily(int format, int other)
        {
            return FormatFamily(format) != 0 && FormatFamily(format) == FormatFamily(other);
        }

        static int FormatFamily(int format)
        {
            if (format == 27 || format == 28 || format == 29)
                return 1;
            if (format == 87 || format == 90 || format == 91)
                return 2;
            return format;
        }

        static void PollEvents(ulong instance, ulong session, ref bool sessionRunning)
        {
            int bufferSize = Marshal.SizeOf<OpenXrBindings.XrEventDataBuffer>();
            IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
            try
            {
                while (!_stop || sessionRunning)
                {
                    for (int i = 0; i < bufferSize; i++)
                        Marshal.WriteByte(buffer, i, 0);
                    Marshal.WriteInt32(buffer, (int)OpenXrBindings.XrStructureType.EventDataBuffer);

                    int result = OpenXrBindings.xrPollEvent(instance, buffer);
                    if (result == OpenXrBindings.XR_EVENT_UNAVAILABLE)
                        return;
                    if (result != OpenXrBindings.XR_SUCCESS)
                    {
                        _log("xrPollEvent failed: " + ResultName(instance, result));
                        return;
                    }

                    int type = Marshal.ReadInt32(buffer);
                    if (type == EventDataReferenceSpaceChangePending)
                    {
                        // The runtime's own recenter (e.g. holding the Meta / system button
                        // until its countdown finishes) moves the LOCAL space at changeTime.
                        // Our stored centre would be in the old space, so recenter again once
                        // the poses are in the new one.
                        int spaceType = Marshal.ReadInt32(buffer, 24);
                        long changeTime = Marshal.ReadInt64(buffer, 32);
                        if (spaceType == (int)OpenXrBindings.XrReferenceSpaceType.Local)
                        {
                            _spaceChangeTime = changeTime <= 0 ? 1 : changeTime;
                            _log("Headset recenter from the runtime; following it.");
                        }

                        continue;
                    }

                    if (type != (int)OpenXrBindings.XrStructureType.EventDataSessionStateChanged)
                        continue;

                    int state = Marshal.ReadInt32(buffer, 24);
                    _log("OpenXR session state " + ((OpenXrBindings.XrSessionState)state));
                    if (state == (int)OpenXrBindings.XrSessionState.Ready && !sessionRunning)
                    {
                        var begin = new OpenXrBindings.XrSessionBeginInfo
                        {
                            Type = OpenXrBindings.XrStructureType.SessionBeginInfo,
                            PrimaryViewConfigurationType = OpenXrBindings.XrViewConfigurationType.PrimaryStereo
                        };
                        if (Check(session, OpenXrBindings.xrBeginSession(session, ref begin), "xrBeginSession"))
                            sessionRunning = true;
                    }
                    else if (state == (int)OpenXrBindings.XrSessionState.Stopping && sessionRunning)
                    {
                        OpenXrBindings.xrEndSession(session);
                        sessionRunning = false;
                    }
                    else if (state == (int)OpenXrBindings.XrSessionState.Exiting || state == (int)OpenXrBindings.XrSessionState.LossPending)
                    {
                        _stop = true;
                        sessionRunning = false;
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        // Colour space. The game draws plain sRGB (Rec.709) colours. SteamVR shows them as
        // they are; Meta's runtime (Link, and Virtual Desktop's, which follows it) assumes an
        // app that says nothing was made for the Rift CV1 and converts its colours for the
        // Quest's panel, which made the picture brighter and its colours off. XR_FB_color_space
        // says Rec.709. [Graphics] ColorSpace picks another, or none.
        const string XR_FB_COLOR_SPACE_EXTENSION_NAME = "XR_FB_color_space";
        static bool _colorSpaceExtension;
        public static int ColorSpaceSetting = 2; // XR_COLOR_SPACE_REC709_FB; 0 leaves the runtime's own

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int SetColorSpaceDelegate(ulong session, int colorSpace);

        static void SetColorSpace(ulong instance, ulong session)
        {
            if (!_colorSpaceExtension)
            {
                _log("This OpenXR runtime has no colour space setting (XR_FB_color_space); colours go out as drawn.");
                return;
            }
            if (ColorSpaceSetting <= 0)
            {
                _log("Colour space left to the runtime.");
                return;
            }
            try
            {
                int result = OpenXrBindings.xrGetInstanceProcAddr(instance, "xrSetColorSpaceFB", out IntPtr function);
                if (result != OpenXrBindings.XR_SUCCESS || function == IntPtr.Zero)
                {
                    _log("xrSetColorSpaceFB is not available (" + result + ").");
                    return;
                }
                var set = Marshal.GetDelegateForFunctionPointer<SetColorSpaceDelegate>(function);
                result = set(session, ColorSpaceSetting);
                _log("Colour space set to " + ColorSpaceName(ColorSpaceSetting) + (result == OpenXrBindings.XR_SUCCESS ? "." : " failed (" + result + ")."));
            }
            catch (Exception ex)
            {
                _log("Setting the colour space failed: " + ex.Message);
            }
        }

        static string ColorSpaceName(int space)
        {
            switch (space)
            {
                case 1: return "Rec.2020";
                case 2: return "Rec.709";
                case 3: return "Rift CV1";
                case 4: return "Rift S";
                case 5: return "Quest";
                case 6: return "P3";
                case 7: return "Adobe RGB";
                default: return space.ToString();
            }
        }

        static void LogRuntime(ulong instance)
        {
            try
            {
                var properties = new OpenXrBindings.XrInstanceProperties { Type = OpenXrBindings.XrStructureType.InstanceProperties };
                if (OpenXrBindings.xrGetInstanceProperties(instance, ref properties) == OpenXrBindings.XR_SUCCESS)
                {
                    ulong v = properties.RuntimeVersion;
                    _log("OpenXR runtime: " + properties.RuntimeName + " " + ((v >> 48) & 0xffff) + "." + ((v >> 32) & 0xffff) + "." + (v & 0xffffffff)
                        + (_colorSpaceExtension ? ", with colour space control." : "."));
                }
            }
            catch (Exception)
            {
            }
        }

        static bool CreateInstance(out ulong instance)
        {
            instance = 0;
            IntPtr name = IntPtr.Zero;
            IntPtr names = IntPtr.Zero;
            IntPtr colorName = IntPtr.Zero;
            try
            {
                name = Marshal.StringToHGlobalAnsi(OpenXrBindings.XR_KHR_D3D11_ENABLE_EXTENSION_NAME);
                colorName = Marshal.StringToHGlobalAnsi(XR_FB_COLOR_SPACE_EXTENSION_NAME);
                names = Marshal.AllocHGlobal(IntPtr.Size * 2);
                Marshal.WriteIntPtr(names, name);
                Marshal.WriteIntPtr(names, IntPtr.Size, colorName);
                uint extensionCount = 2;

                // 1.1.0 first. A current SteamVR/Meta runtime can reject a 1.0 request,
                // and a 1.0 runtime rejects 1.1, so both are attempted.
                ulong[] versions =
                {
                    (1UL << 48) | (1UL << 32),
                    1UL << 48
                };

                int result = OpenXrBindings.XR_ERROR_API_VERSION_UNSUPPORTED;
                foreach (ulong version in versions)
                {
                    var createInfo = new OpenXrBindings.XrInstanceCreateInfo
                    {
                        Type = OpenXrBindings.XrStructureType.InstanceCreateInfo,
                        ApplicationInfo = new OpenXrBindings.XrApplicationInfo
                        {
                            ApplicationName = "DERELIKT",
                            ApplicationVersion = 1,
                            EngineName = "DereliktVR",
                            EngineVersion = 1,
                            ApiVersion = version
                        },
                        EnabledExtensionCount = extensionCount,
                        EnabledExtensionNames = names
                    };

                    result = OpenXrBindings.xrCreateInstance(ref createInfo, out instance);
                    if (result == -9 && extensionCount == 2)
                    {
                        // XR_ERROR_EXTENSION_NOT_PRESENT: this runtime has no colour space control.
                        extensionCount = 1;
                        createInfo.EnabledExtensionCount = 1;
                        result = OpenXrBindings.xrCreateInstance(ref createInfo, out instance);
                    }
                    _colorSpaceExtension = result == OpenXrBindings.XR_SUCCESS && extensionCount == 2;
                    if (result == OpenXrBindings.XR_SUCCESS)
                    {
                        _log("OpenXR API version " + ((version >> 48) & 0xffff) + "." + ((version >> 32) & 0xffff) + " accepted.");
                        return true;
                    }

                    instance = 0;
                    if (result == OpenXrBindings.XR_ERROR_RUNTIME_UNAVAILABLE)
                    {
                        Fail("No OpenXR runtime is active. Start SteamVR or Meta Quest Link, then launch the game again.");
                        return false;
                    }

                    if (result != OpenXrBindings.XR_ERROR_API_VERSION_UNSUPPORTED)
                        return Check(0, result, "xrCreateInstance");

                    _log("OpenXR API version " + ((version >> 48) & 0xffff) + "." + ((version >> 32) & 0xffff) + " was rejected.");
                }

                return Check(0, result, "xrCreateInstance");
            }
            finally
            {
                if (names != IntPtr.Zero)
                    Marshal.FreeHGlobal(names);
                if (name != IntPtr.Zero)
                    Marshal.FreeHGlobal(name);
                if (colorName != IntPtr.Zero)
                    Marshal.FreeHGlobal(colorName);
            }
        }

        static bool GetHeadset(ulong instance, out ulong systemId)
        {
            var info = new OpenXrBindings.XrSystemGetInfo
            {
                Type = OpenXrBindings.XrStructureType.SystemGetInfo,
                FormFactor = OpenXrBindings.XrFormFactor.HeadMountedDisplay
            };
            int result = OpenXrBindings.xrGetSystem(instance, ref info, out systemId);
            if (result == OpenXrBindings.XR_ERROR_FORM_FACTOR_UNAVAILABLE)
            {
                Fail("OpenXR is installed, but no headset is active.");
                return false;
            }

            return Check(instance, result, "xrGetSystem");
        }

        static bool CreateDevice(ulong instance, ulong systemId, out IntPtr device, out IntPtr context)
        {
            device = IntPtr.Zero;
            context = IntPtr.Zero;
            IntPtr function;
            int result = OpenXrBindings.xrGetInstanceProcAddr(instance, "xrGetD3D11GraphicsRequirementsKHR", out function);
            if (!Check(instance, result, "xrGetInstanceProcAddr(xrGetD3D11GraphicsRequirementsKHR)") || function == IntPtr.Zero)
                return false;

            var requirements = new OpenXrBindings.XrGraphicsRequirementsD3D11KHR
            {
                Type = OpenXrBindings.XrStructureType.GraphicsRequirementsD3D11Khr
            };
            var getRequirements = (GetD3D11GraphicsRequirementsDelegate)Marshal.GetDelegateForFunctionPointer(function, typeof(GetD3D11GraphicsRequirementsDelegate));
            if (!Check(instance, getRequirements(instance, systemId, ref requirements), "xrGetD3D11GraphicsRequirementsKHR"))
                return false;

            IntPtr adapter = FindAdapter(requirements.AdapterLuid);
            if (adapter == IntPtr.Zero)
            {
                Fail("The OpenXR runtime's graphics adapter was not found.");
                return false;
            }

            int level;
            int hr = OpenXrBindings.D3D11CreateDevice(
                adapter,
                OpenXrBindings.D3D_DRIVER_TYPE_UNKNOWN,
                IntPtr.Zero,
                OpenXrBindings.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                null,
                0,
                OpenXrBindings.D3D11_SDK_VERSION,
                out device,
                out level,
                out context);
            if (adapter != IntPtr.Zero)
                Marshal.Release(adapter);

            if (hr < 0 || device == IntPtr.Zero)
            {
                Fail("D3D11CreateDevice failed with HRESULT 0x" + hr.ToString("X8") + ".");
                return false;
            }

            if (level < requirements.MinFeatureLevel)
            {
                Fail("D3D11 feature level 0x" + level.ToString("X") + " is below the OpenXR minimum 0x" + requirements.MinFeatureLevel.ToString("X") + ".");
                return false;
            }

            return true;
        }

        static IntPtr FindAdapter(OpenXrBindings.Luid luid)
        {
            Guid iid = IidIdxgiFactory1;
            IntPtr factory;
            int hr = OpenXrBindings.CreateDXGIFactory1(ref iid, out factory);
            if (hr < 0 || factory == IntPtr.Zero)
            {
                _log("CreateDXGIFactory1 failed with HRESULT 0x" + hr.ToString("X8") + ".");
                return IntPtr.Zero;
            }

            try
            {
                EnumAdapters1Delegate enumAdapters = Vtable<EnumAdapters1Delegate>(factory, EnumAdapters1Slot);
                for (uint index = 0; index < 16; index++)
                {
                    IntPtr adapter;
                    int enumerated = enumAdapters(factory, index, out adapter);
                    if (enumerated < 0 || adapter == IntPtr.Zero)
                        break;

                    var desc = new OpenXrBindings.DxgiAdapterDesc1();
                    GetDesc1Delegate getDesc = Vtable<GetDesc1Delegate>(adapter, GetDesc1Slot);
                    if (getDesc(adapter, ref desc) >= 0 && desc.AdapterLuid.LowPart == luid.LowPart && desc.AdapterLuid.HighPart == luid.HighPart)
                    {
                        _log("OpenXR adapter: " + desc.Description);
                        return adapter;
                    }

                    Marshal.Release(adapter);
                }
            }
            finally
            {
                Marshal.Release(factory);
            }

            _log("OpenXR adapter LUID did not match a DXGI adapter.");
            return IntPtr.Zero;
        }

        static bool CreateSession(ulong instance, ulong systemId, IntPtr device, out ulong session)
        {
            session = 0;
            var binding = new OpenXrBindings.XrGraphicsBindingD3D11KHR
            {
                Type = OpenXrBindings.XrStructureType.GraphicsBindingD3D11Khr,
                Device = device
            };
            int bindingSize = Marshal.SizeOf<OpenXrBindings.XrGraphicsBindingD3D11KHR>();
            IntPtr bindingPtr = Marshal.AllocHGlobal(bindingSize);
            try
            {
                Marshal.StructureToPtr(binding, bindingPtr, false);
                var createInfo = new OpenXrBindings.XrSessionCreateInfo
                {
                    Type = OpenXrBindings.XrStructureType.SessionCreateInfo,
                    Next = bindingPtr,
                    SystemId = systemId
                };
                return Check(instance, OpenXrBindings.xrCreateSession(instance, ref createInfo, out session), "xrCreateSession");
            }
            finally
            {
                Marshal.FreeHGlobal(bindingPtr);
            }
        }

        static ulong CreateSpace(ulong session, OpenXrBindings.XrReferenceSpaceType type, string name)
        {
            var createInfo = new OpenXrBindings.XrReferenceSpaceCreateInfo
            {
                Type = OpenXrBindings.XrStructureType.ReferenceSpaceCreateInfo,
                ReferenceSpaceType = type,
                PoseInReferenceSpace = new OpenXrBindings.XrPosef
                {
                    Orientation = new OpenXrBindings.XrQuaternionf { W = 1f }
                }
            };
            ulong space;
            if (!Check(session, OpenXrBindings.xrCreateReferenceSpace(session, ref createInfo, out space), "xrCreateReferenceSpace(" + name + ")"))
                return 0;
            return space;
        }

        static Eye[] CreateEyes(ulong instance, ulong session, ulong systemId, IntPtr device, uint widthOverride = 0, uint heightOverride = 0, long formatOverride = 0)
        {
            uint viewCount;
            int result = OpenXrBindings.xrEnumerateViewConfigurationViews(
                instance, systemId, OpenXrBindings.XrViewConfigurationType.PrimaryStereo, 0, out viewCount, null);
            if (!Check(instance, result, "xrEnumerateViewConfigurationViews") || viewCount == 0)
                return Array.Empty<Eye>();

            var configs = new OpenXrBindings.XrViewConfigurationView[viewCount];
            for (int i = 0; i < configs.Length; i++)
                configs[i].Type = OpenXrBindings.XrStructureType.ViewConfigurationView;
            result = OpenXrBindings.xrEnumerateViewConfigurationViews(
                instance, systemId, OpenXrBindings.XrViewConfigurationType.PrimaryStereo, viewCount, out viewCount, configs);
            if (!Check(instance, result, "xrEnumerateViewConfigurationViews"))
                return Array.Empty<Eye>();

            long format = formatOverride != 0 ? formatOverride : ChooseFormat(session);
            var eyes = new Eye[viewCount];
            for (int i = 0; i < eyes.Length; i++)
            {
                var eye = new Eye
                {
                    Width = widthOverride != 0 ? widthOverride : configs[i].RecommendedImageRectWidth,
                    Height = heightOverride != 0 ? heightOverride : configs[i].RecommendedImageRectHeight
                };
                var createInfo = new OpenXrBindings.XrSwapchainCreateInfo
                {
                    Type = OpenXrBindings.XrStructureType.SwapchainCreateInfo,
                    UsageFlags = OpenXrBindings.XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT
                        | OpenXrBindings.XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT,
                    Format = format,
                    SampleCount = 1,
                    Width = eye.Width,
                    Height = eye.Height,
                    FaceCount = 1,
                    ArraySize = 1,
                    MipCount = 1
                };
                if (!Check(session, OpenXrBindings.xrCreateSwapchain(session, ref createInfo, out eye.Swapchain), "xrCreateSwapchain"))
                    return Array.Empty<Eye>();

                uint imageCount;
                result = OpenXrBindings.xrEnumerateSwapchainImages(eye.Swapchain, 0, out imageCount, null);
                if (!Check(session, result, "xrEnumerateSwapchainImages") || imageCount == 0)
                    return Array.Empty<Eye>();

                eye.Images = new OpenXrBindings.XrSwapchainImageD3D11KHR[imageCount];
                for (int image = 0; image < eye.Images.Length; image++)
                    eye.Images[image].Type = OpenXrBindings.XrStructureType.SwapchainImageD3D11Khr;
                result = OpenXrBindings.xrEnumerateSwapchainImages(eye.Swapchain, imageCount, out imageCount, eye.Images);
                if (!Check(session, result, "xrEnumerateSwapchainImages"))
                    return Array.Empty<Eye>();

                eye.RenderTargets = new IntPtr[eye.Images.Length];
                int created = 0;
                for (int image = 0; image < eye.Images.Length; image++)
                {
                    IntPtr view = CreateView(device, eye.Images[image].Texture, (int)format);
                    eye.RenderTargets[image] = view;
                    if (view != IntPtr.Zero)
                        created++;
                }

                IntPtr firstTexture = eye.Images.Length > 0 ? eye.Images[0].Texture : IntPtr.Zero;
                string nativeDesc = DescribeTexture(firstTexture);
                _log("Eye " + i + " swapchain " + eye.Width + "x" + eye.Height
                    + " format " + format
                    + " images " + eye.Images.Length
                    + " texture " + firstTexture.ToString("X")
                    + " " + nativeDesc
                    + " clear targets " + created + "/" + eye.Images.Length);

                eyes[i] = eye;
            }

            if (eyes.Length > 0 && eyes[0] != null)
            {
                _eyeWidth = (int)eyes[0].Width;
                _eyeHeight = (int)eyes[0].Height;
                _appliedFormat = (int)format;
            }

            return eyes;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TextureDesc2D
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

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void GetTextureDescDelegate(IntPtr self, out TextureDesc2D desc);

        static string DescribeTexture(IntPtr texture)
        {
            if (texture == IntPtr.Zero)
                return "no texture";
            try
            {
                TextureDesc2D desc;
                Vtable<GetTextureDescDelegate>(texture, 10)(texture, out desc);
                return "native " + desc.Width + "x" + desc.Height
                    + " array " + desc.ArraySize
                    + " mips " + desc.MipLevels
                    + " dxgi " + desc.Format
                    + " bind 0x" + desc.BindFlags.ToString("X")
                    + " misc 0x" + desc.MiscFlags.ToString("X");
            }
            catch (Exception ex)
            {
                return "desc failed: " + ex.Message;
            }
        }

        static long ChooseFormat(ulong session)
        {
            uint count;
            int result = OpenXrBindings.xrEnumerateSwapchainFormats(session, 0, out count, null);
            if (result != OpenXrBindings.XR_SUCCESS || count == 0)
                return OpenXrBindings.DXGI_FORMAT_R8G8B8A8_UNORM;

            long[] formats = new long[count];
            result = OpenXrBindings.xrEnumerateSwapchainFormats(session, count, out count, formats);
            if (result != OpenXrBindings.XR_SUCCESS)
                return OpenXrBindings.DXGI_FORMAT_R8G8B8A8_UNORM;

            long force = Interlocked.Read(ref _formatOverride);
            for (int i = 0; i < formats.Length; i++)
            {
                if (force != 0 && formats[i] == force)
                    return formats[i];
            }

            // The game draws in gamma space: its pixels are already sRGB-encoded, so the
            // swapchain must be an sRGB one for the runtime to read them as such. SteamVR only
            // offers sRGB first; Meta's runtime (Link) and Virtual Desktop's also offer plain
            // UNORM, which was picked there, and read as linear the picture came out bright and
            // washed out.
            for (int i = 0; i < formats.Length; i++)
            {
                if (formats[i] == OpenXrBindings.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB)
                    return formats[i];
            }

            for (int i = 0; i < formats.Length; i++)
            {
                if (formats[i] == OpenXrBindings.DXGI_FORMAT_R8G8B8A8_UNORM)
                    return formats[i];
            }

            return formats[0];
        }

        static void DestroyEyes(Eye[] eyes)
        {
            if (eyes == null)
                return;

            for (int i = 0; i < eyes.Length; i++)
            {
                Eye eye = eyes[i];
                if (eye == null)
                    continue;
                if (eye.RenderTargets != null)
                {
                    for (int image = 0; image < eye.RenderTargets.Length; image++)
                    {
                        if (eye.RenderTargets[image] != IntPtr.Zero)
                            Marshal.Release(eye.RenderTargets[image]);
                    }
                }

                if (eye.Swapchain != 0)
                    OpenXrBindings.xrDestroySwapchain(eye.Swapchain);
            }
        }

        static void Fail(string message)
        {
            LastError = message;
            _log(message);
        }

        static bool Check(ulong instance, int result, string action)
        {
            if (result == OpenXrBindings.XR_SUCCESS)
                return true;

            Fail(action + " failed: " + ResultName(instance, result) + ".");
            return false;
        }

        static string ResultName(ulong instance, int result)
        {
            if (instance == 0)
                return OpenXrBindings.ResultFallback(result);

            IntPtr buffer = Marshal.AllocHGlobal(OpenXrBindings.XR_MAX_RESULT_STRING_SIZE);
            try
            {
                if (OpenXrBindings.xrResultToString(instance, result, buffer) == OpenXrBindings.XR_SUCCESS)
                {
                    string name = Marshal.PtrToStringAnsi(buffer);
                    if (!string.IsNullOrEmpty(name))
                        return name;
                }
            }
            catch (DllNotFoundException)
            {
                return OpenXrBindings.ResultFallback(result);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return OpenXrBindings.ResultFallback(result);
        }

        static T Vtable<T>(IntPtr comObject, int slot) where T : class
        {
            IntPtr table = Marshal.ReadIntPtr(comObject);
            IntPtr method = Marshal.ReadIntPtr(table, slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(method, typeof(T));
        }
    }
}
