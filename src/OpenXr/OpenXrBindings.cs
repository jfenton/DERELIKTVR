using System;
using System.Runtime.InteropServices;

namespace DereliktVR.OpenXr
{
    // Layouts follow Khronos openxr.h / openxr_platform.h release-1.1.63.
    // Sequential packing on x64 matches MSVC natural alignment. AssertLayouts checks those sizes.
    public static class OpenXrBindings
    {
        internal const ulong XR_CURRENT_API_VERSION = (1UL << 48) | (1UL << 32) | 63UL;
        internal const int XR_MAX_APPLICATION_NAME_SIZE = 128;
        internal const int XR_MAX_ENGINE_NAME_SIZE = 128;
        internal const int XR_MAX_RUNTIME_NAME_SIZE = 128;
        internal const int XR_MAX_RESULT_STRING_SIZE = 64;
        internal const int XR_MAX_ACTION_SET_NAME_SIZE = 64;
        internal const int XR_MAX_LOCALIZED_ACTION_SET_NAME_SIZE = 128;
        internal const int XR_MAX_ACTION_NAME_SIZE = 64;
        internal const int XR_MAX_LOCALIZED_ACTION_NAME_SIZE = 128;
        internal const long XR_INFINITE_DURATION = 0x7FFFFFFFFFFFFFFF;

        internal const int XR_SUCCESS = 0;
        internal const int XR_SESSION_LOSS_PENDING = 3;
        internal const int XR_EVENT_UNAVAILABLE = 4;
        internal const int XR_SESSION_NOT_FOCUSED = 8;
        internal const int XR_FRAME_DISCARDED = 9;
        internal const int XR_ERROR_FORM_FACTOR_UNSUPPORTED = -34;
        internal const int XR_ERROR_FORM_FACTOR_UNAVAILABLE = -35;
        internal const int XR_ERROR_GRAPHICS_REQUIREMENTS_CALL_MISSING = -50;
        internal const int XR_ERROR_API_VERSION_UNSUPPORTED = -4;
        internal const int XR_ERROR_RUNTIME_UNAVAILABLE = -51;

        internal const ulong XR_SPACE_LOCATION_ORIENTATION_VALID_BIT = 0x00000001;
        internal const ulong XR_SPACE_LOCATION_POSITION_VALID_BIT = 0x00000002;
        internal const ulong XR_VIEW_STATE_ORIENTATION_VALID_BIT = 0x00000001;
        internal const ulong XR_VIEW_STATE_POSITION_VALID_BIT = 0x00000002;
        internal const ulong XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT = 0x00000001;
        internal const ulong XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT = 0x00000010;

        internal const string XR_KHR_D3D11_ENABLE_EXTENSION_NAME = "XR_KHR_D3D11_enable";

        internal const int D3D_DRIVER_TYPE_UNKNOWN = 0;
        internal const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
        internal const uint D3D11_SDK_VERSION = 7;
        internal const long DXGI_FORMAT_R8G8B8A8_UNORM = 28;
        internal const long DXGI_FORMAT_R8G8B8A8_UNORM_SRGB = 29;

        internal enum XrStructureType
        {
            Unknown = 0,
            InstanceCreateInfo = 3,
            SystemGetInfo = 4,
            ViewLocateInfo = 6,
            View = 7,
            SessionCreateInfo = 8,
            SwapchainCreateInfo = 9,
            SessionBeginInfo = 10,
            ViewState = 11,
            FrameEndInfo = 12,
            HapticVibration = 13,
            EventDataBuffer = 16,
            EventDataInstanceLossPending = 17,
            EventDataSessionStateChanged = 18,
            ActionStateBoolean = 23,
            ActionStateFloat = 24,
            ActionStateVector2f = 25,
            ActionStatePose = 27,
            ActionSetCreateInfo = 28,
            ActionCreateInfo = 29,
            InstanceProperties = 32,
            FrameWaitInfo = 33,
            CompositionLayerProjection = 35,
            CompositionLayerQuad = 36,
            ReferenceSpaceCreateInfo = 37,
            ActionSpaceCreateInfo = 38,
            ViewConfigurationView = 41,
            SpaceLocation = 42,
            FrameState = 44,
            FrameBeginInfo = 46,
            CompositionLayerProjectionView = 48,
            InteractionProfileSuggestedBinding = 51,
            SwapchainImageAcquireInfo = 55,
            SwapchainImageWaitInfo = 56,
            SwapchainImageReleaseInfo = 57,
            ActionStateGetInfo = 58,
            HapticActionInfo = 59,
            SessionActionSetsAttachInfo = 60,
            ActionsSyncInfo = 61,
            GraphicsBindingD3D11Khr = 1000027000,
            SwapchainImageD3D11Khr = 1000027001,
            GraphicsRequirementsD3D11Khr = 1000027002
        }

        internal enum XrFormFactor
        {
            HeadMountedDisplay = 1,
            HandheldDisplay = 2
        }

        internal enum XrViewConfigurationType
        {
            PrimaryMono = 1,
            PrimaryStereo = 2
        }

        internal enum XrEnvironmentBlendMode
        {
            Opaque = 1,
            Additive = 2,
            AlphaBlend = 3
        }

        internal enum XrReferenceSpaceType
        {
            View = 1,
            Local = 2,
            Stage = 3
        }

        internal enum XrSessionState
        {
            Unknown = 0,
            Idle = 1,
            Ready = 2,
            Synchronized = 3,
            Visible = 4,
            Focused = 5,
            Stopping = 6,
            LossPending = 7,
            Exiting = 8
        }

        internal enum XrActionType
        {
            BooleanInput = 1,
            FloatInput = 2,
            Vector2fInput = 3,
            PoseInput = 4,
            VibrationOutput = 100
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct DxgiAdapterDesc1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public Luid AdapterLuid;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrVector3f
        {
            public float X;
            public float Y;
            public float Z;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrQuaternionf
        {
            public float X;
            public float Y;
            public float Z;
            public float W;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrPosef
        {
            public XrQuaternionf Orientation;
            public XrVector3f Position;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrFovf
        {
            public float AngleLeft;
            public float AngleRight;
            public float AngleUp;
            public float AngleDown;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrOffset2Di
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrExtent2Di
        {
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrRect2Di
        {
            public XrOffset2Di Offset;
            public XrExtent2Di Extent;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        internal struct XrApplicationInfo
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = XR_MAX_APPLICATION_NAME_SIZE)]
            public string ApplicationName;
            public uint ApplicationVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = XR_MAX_ENGINE_NAME_SIZE)]
            public string EngineName;
            public uint EngineVersion;
            public ulong ApiVersion;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrInstanceCreateInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong CreateFlags;
            public XrApplicationInfo ApplicationInfo;
            public uint EnabledApiLayerCount;
            public IntPtr EnabledApiLayerNames;
            public uint EnabledExtensionCount;
            public IntPtr EnabledExtensionNames;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        internal struct XrInstanceProperties
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong RuntimeVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = XR_MAX_RUNTIME_NAME_SIZE)]
            public string RuntimeName;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSystemGetInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public XrFormFactor FormFactor;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSessionCreateInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong CreateFlags;
            public ulong SystemId;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrReferenceSpaceCreateInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public XrReferenceSpaceType ReferenceSpaceType;
            public XrPosef PoseInReferenceSpace;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSpaceLocation
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong LocationFlags;
            public XrPosef Pose;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrViewConfigurationView
        {
            public XrStructureType Type;
            public IntPtr Next;
            public uint RecommendedImageRectWidth;
            public uint MaxImageRectWidth;
            public uint RecommendedImageRectHeight;
            public uint MaxImageRectHeight;
            public uint RecommendedSwapchainSampleCount;
            public uint MaxSwapchainSampleCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSwapchainCreateInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong CreateFlags;
            public ulong UsageFlags;
            public long Format;
            public uint SampleCount;
            public uint Width;
            public uint Height;
            public uint FaceCount;
            public uint ArraySize;
            public uint MipCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSwapchainImageAcquireInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSwapchainImageWaitInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public long Timeout;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSwapchainImageReleaseInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSessionBeginInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public XrViewConfigurationType PrimaryViewConfigurationType;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrFrameWaitInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrFrameState
        {
            public XrStructureType Type;
            public IntPtr Next;
            public long PredictedDisplayTime;
            public long PredictedDisplayPeriod;
            public uint ShouldRender;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrFrameBeginInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrFrameEndInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public long DisplayTime;
            public XrEnvironmentBlendMode EnvironmentBlendMode;
            public uint LayerCount;
            public IntPtr Layers;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrViewLocateInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public XrViewConfigurationType ViewConfigurationType;
            public long DisplayTime;
            public ulong Space;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrViewState
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong ViewStateFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrView
        {
            public XrStructureType Type;
            public IntPtr Next;
            public XrPosef Pose;
            public XrFovf Fov;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSwapchainSubImage
        {
            public ulong Swapchain;
            public XrRect2Di ImageRect;
            public uint ImageArrayIndex;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrCompositionLayerProjectionView
        {
            public XrStructureType Type;
            public IntPtr Next;
            public XrPosef Pose;
            public XrFovf Fov;
            public XrSwapchainSubImage SubImage;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrCompositionLayerProjection
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong LayerFlags;
            public ulong Space;
            public uint ViewCount;
            public IntPtr Views;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrExtent2Df
        {
            public float Width;
            public float Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrCompositionLayerQuad
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong LayerFlags;
            public ulong Space;
            public int EyeVisibility;
            public XrSwapchainSubImage SubImage;
            public XrPosef Pose;
            public XrExtent2Df Size;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrEventDataBuffer
        {
            public XrStructureType Type;
            public IntPtr Next;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4000)]
            public byte[] Varying;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrEventDataSessionStateChanged
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong Session;
            public XrSessionState State;
            public long Time;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrGraphicsBindingD3D11KHR
        {
            public XrStructureType Type;
            public IntPtr Next;
            public IntPtr Device;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSwapchainImageD3D11KHR
        {
            public XrStructureType Type;
            public IntPtr Next;
            public IntPtr Texture;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrGraphicsRequirementsD3D11KHR
        {
            public XrStructureType Type;
            public IntPtr Next;
            public Luid AdapterLuid;
            public int MinFeatureLevel;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ClearColor
        {
            public float R;
            public float G;
            public float B;
            public float A;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrVector2f
        {
            public float X;
            public float Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        internal struct XrActionSetCreateInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = XR_MAX_ACTION_SET_NAME_SIZE)]
            public string ActionSetName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = XR_MAX_LOCALIZED_ACTION_SET_NAME_SIZE)]
            public string LocalizedActionSetName;
            public uint Priority;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        internal struct XrActionCreateInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = XR_MAX_ACTION_NAME_SIZE)]
            public string ActionName;
            public XrActionType ActionType;
            public uint CountSubactionPaths;
            public IntPtr SubactionPaths;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = XR_MAX_LOCALIZED_ACTION_NAME_SIZE)]
            public string LocalizedActionName;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrActionSuggestedBinding
        {
            public ulong Action;
            public ulong Binding;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrInteractionProfileSuggestedBinding
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong InteractionProfile;
            public uint CountSuggestedBindings;
            public IntPtr SuggestedBindings;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrSessionActionSetsAttachInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public uint CountActionSets;
            public IntPtr ActionSets;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrActionStateGetInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong Action;
            public ulong SubactionPath;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrActionStateBoolean
        {
            public XrStructureType Type;
            public IntPtr Next;
            public uint CurrentState;
            public uint ChangedSinceLastSync;
            public long LastChangeTime;
            public uint IsActive;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrActionStateFloat
        {
            public XrStructureType Type;
            public IntPtr Next;
            public float CurrentState;
            public uint ChangedSinceLastSync;
            public long LastChangeTime;
            public uint IsActive;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrActionStateVector2f
        {
            public XrStructureType Type;
            public IntPtr Next;
            public XrVector2f CurrentState;
            public uint ChangedSinceLastSync;
            public long LastChangeTime;
            public uint IsActive;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrActionStatePose
        {
            public XrStructureType Type;
            public IntPtr Next;
            public uint IsActive;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrActiveActionSet
        {
            public ulong ActionSet;
            public ulong SubactionPath;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrActionsSyncInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public uint CountActiveActionSets;
            public IntPtr ActiveActionSets;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrHapticActionInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong Action;
            public ulong SubactionPath;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrHapticVibration
        {
            public XrStructureType Type;
            public IntPtr Next;
            public long Duration;
            public float Frequency;
            public float Amplitude;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrActionSpaceCreateInfo
        {
            public XrStructureType Type;
            public IntPtr Next;
            public ulong Action;
            public ulong SubactionPath;
            public XrPosef PoseInActionSpace;
        }

        public static void AssertLayouts()
        {
            if (IntPtr.Size != 8)
                throw new InvalidOperationException("OpenXR structs were computed for x64.");

            Expect(typeof(Luid), 8);
            Expect(typeof(DxgiAdapterDesc1), 312);
            Expect(typeof(XrVector3f), 12);
            Expect(typeof(XrQuaternionf), 16);
            Expect(typeof(XrPosef), 28);
            Expect(typeof(XrFovf), 16);
            Expect(typeof(XrOffset2Di), 8);
            Expect(typeof(XrExtent2Di), 8);
            Expect(typeof(XrRect2Di), 16);
            Expect(typeof(XrApplicationInfo), 272);
            Expect(typeof(XrInstanceCreateInfo), 328);
            Expect(typeof(XrInstanceProperties), 152);
            Expect(typeof(XrSystemGetInfo), 24);
            Expect(typeof(XrSessionCreateInfo), 32);
            Expect(typeof(XrReferenceSpaceCreateInfo), 48);
            Expect(typeof(XrSpaceLocation), 56);
            Expect(typeof(XrViewConfigurationView), 40);
            Expect(typeof(XrSwapchainCreateInfo), 64);
            Expect(typeof(XrSwapchainImageAcquireInfo), 16);
            Expect(typeof(XrSwapchainImageWaitInfo), 24);
            Expect(typeof(XrSwapchainImageReleaseInfo), 16);
            Expect(typeof(XrSessionBeginInfo), 24);
            Expect(typeof(XrFrameWaitInfo), 16);
            Expect(typeof(XrFrameState), 40);
            Expect(typeof(XrFrameBeginInfo), 16);
            Expect(typeof(XrFrameEndInfo), 40);
            Expect(typeof(XrViewLocateInfo), 40);
            Expect(typeof(XrViewState), 24);
            Expect(typeof(XrView), 64);
            Expect(typeof(XrSwapchainSubImage), 32);
            Expect(typeof(XrCompositionLayerProjectionView), 96);
            Expect(typeof(XrCompositionLayerProjection), 48);
            Expect(typeof(XrExtent2Df), 8);
            Expect(typeof(XrCompositionLayerQuad), 112);
            Expect(typeof(XrEventDataBuffer), 4016);
            Expect(typeof(XrEventDataSessionStateChanged), 40);
            Expect(typeof(XrGraphicsBindingD3D11KHR), 24);
            Expect(typeof(XrSwapchainImageD3D11KHR), 24);
            Expect(typeof(XrGraphicsRequirementsD3D11KHR), 32);
            Expect(typeof(ClearColor), 16);
            Expect(typeof(XrVector2f), 8);
            Expect(typeof(XrActionSetCreateInfo), 216);
            Expect(typeof(XrActionCreateInfo), 224);
            Expect(typeof(XrActionSuggestedBinding), 16);
            Expect(typeof(XrInteractionProfileSuggestedBinding), 40);
            Expect(typeof(XrSessionActionSetsAttachInfo), 32);
            Expect(typeof(XrActionStateGetInfo), 32);
            Expect(typeof(XrActionStateBoolean), 40);
            Expect(typeof(XrActionStateFloat), 40);
            Expect(typeof(XrActionStateVector2f), 48);
            Expect(typeof(XrActionStatePose), 24);
            Expect(typeof(XrActiveActionSet), 16);
            Expect(typeof(XrActionsSyncInfo), 32);
            Expect(typeof(XrHapticActionInfo), 32);
            Expect(typeof(XrHapticVibration), 32);
            Expect(typeof(XrActionSpaceCreateInfo), 64);

            ExpectOffset(typeof(DxgiAdapterDesc1), "AdapterLuid", 296);
            ExpectOffset(typeof(XrPosef), "Position", 16);
            ExpectOffset(typeof(XrApplicationInfo), "ApiVersion", 264);
            ExpectOffset(typeof(XrInstanceCreateInfo), "ApplicationInfo", 24);
            ExpectOffset(typeof(XrInstanceCreateInfo), "EnabledExtensionNames", 320);
            ExpectOffset(typeof(XrInstanceProperties), "RuntimeName", 24);
            ExpectOffset(typeof(XrReferenceSpaceCreateInfo), "PoseInReferenceSpace", 20);
            ExpectOffset(typeof(XrSpaceLocation), "LocationFlags", 16);
            ExpectOffset(typeof(XrSpaceLocation), "Pose", 24);
            ExpectOffset(typeof(XrView), "Pose", 16);
            ExpectOffset(typeof(XrView), "Fov", 44);
            ExpectOffset(typeof(XrSwapchainSubImage), "ImageRect", 8);
            ExpectOffset(typeof(XrSwapchainSubImage), "ImageArrayIndex", 24);
            ExpectOffset(typeof(XrCompositionLayerProjectionView), "Fov", 44);
            ExpectOffset(typeof(XrCompositionLayerProjectionView), "SubImage", 64);
            ExpectOffset(typeof(XrCompositionLayerProjection), "Views", 40);
            ExpectOffset(typeof(XrCompositionLayerQuad), "Space", 24);
            ExpectOffset(typeof(XrCompositionLayerQuad), "EyeVisibility", 32);
            ExpectOffset(typeof(XrCompositionLayerQuad), "SubImage", 40);
            ExpectOffset(typeof(XrCompositionLayerQuad), "Pose", 72);
            ExpectOffset(typeof(XrCompositionLayerQuad), "Size", 100);
            ExpectOffset(typeof(XrFrameState), "ShouldRender", 32);
            ExpectOffset(typeof(XrFrameEndInfo), "Layers", 32);
            ExpectOffset(typeof(XrViewLocateInfo), "DisplayTime", 24);
            ExpectOffset(typeof(XrViewLocateInfo), "Space", 32);
            ExpectOffset(typeof(XrEventDataBuffer), "Varying", 16);
            ExpectOffset(typeof(XrEventDataSessionStateChanged), "State", 24);
            ExpectOffset(typeof(XrEventDataSessionStateChanged), "Time", 32);
            ExpectOffset(typeof(XrSwapchainCreateInfo), "Format", 32);
            ExpectOffset(typeof(XrGraphicsRequirementsD3D11KHR), "AdapterLuid", 16);
            ExpectOffset(typeof(XrGraphicsRequirementsD3D11KHR), "MinFeatureLevel", 24);
            ExpectOffset(typeof(XrSwapchainImageD3D11KHR), "Texture", 16);
            ExpectOffset(typeof(XrGraphicsBindingD3D11KHR), "Device", 16);
            ExpectOffset(typeof(XrActionSetCreateInfo), "Priority", 208);
            ExpectOffset(typeof(XrActionCreateInfo), "ActionType", 80);
            ExpectOffset(typeof(XrActionCreateInfo), "SubactionPaths", 88);
            ExpectOffset(typeof(XrActionCreateInfo), "LocalizedActionName", 96);
            ExpectOffset(typeof(XrActionStateBoolean), "LastChangeTime", 24);
            ExpectOffset(typeof(XrActionStateBoolean), "IsActive", 32);
            ExpectOffset(typeof(XrActionStateFloat), "CurrentState", 16);
            ExpectOffset(typeof(XrActionStateFloat), "IsActive", 32);
            ExpectOffset(typeof(XrActionStateVector2f), "CurrentState", 16);
            ExpectOffset(typeof(XrActionStateVector2f), "LastChangeTime", 32);
            ExpectOffset(typeof(XrActionStateVector2f), "IsActive", 40);
            ExpectOffset(typeof(XrActionStatePose), "IsActive", 16);
            ExpectOffset(typeof(XrHapticVibration), "Duration", 16);
            ExpectOffset(typeof(XrHapticVibration), "Frequency", 24);
            ExpectOffset(typeof(XrActionSpaceCreateInfo), "PoseInActionSpace", 32);
            ExpectOffset(typeof(XrInteractionProfileSuggestedBinding), "SuggestedBindings", 32);
            ExpectOffset(typeof(XrActionsSyncInfo), "ActiveActionSets", 24);
        }

        static void Expect(Type type, int size)
        {
            int actual = Marshal.SizeOf(type);
            if (actual != size)
                throw new InvalidOperationException(type.Name + " is " + actual + " bytes; the OpenXR header layout is " + size + " bytes.");
        }

        static void ExpectOffset(Type type, string field, int offset)
        {
            int actual = (int)Marshal.OffsetOf(type, field);
            if (actual != offset)
                throw new InvalidOperationException(type.Name + "." + field + " is at offset " + actual + "; the OpenXR header layout puts it at " + offset + ".");
        }

        internal static string ResultFallback(int result)
        {
            switch (result)
            {
                case 0: return "XR_SUCCESS";
                case 1: return "XR_TIMEOUT_EXPIRED";
                case 3: return "XR_SESSION_LOSS_PENDING";
                case 4: return "XR_EVENT_UNAVAILABLE";
                case 7: return "XR_SPACE_BOUNDS_UNAVAILABLE";
                case 8: return "XR_SESSION_NOT_FOCUSED";
                case 9: return "XR_FRAME_DISCARDED";
                case -1: return "XR_ERROR_VALIDATION_FAILURE";
                case -2: return "XR_ERROR_RUNTIME_FAILURE";
                case -3: return "XR_ERROR_OUT_OF_MEMORY";
                case -4: return "XR_ERROR_API_VERSION_UNSUPPORTED";
                case -6: return "XR_ERROR_INITIALIZATION_FAILED";
                case -7: return "XR_ERROR_FUNCTION_UNSUPPORTED";
                case -8: return "XR_ERROR_FEATURE_UNSUPPORTED";
                case -9: return "XR_ERROR_EXTENSION_NOT_PRESENT";
                case -10: return "XR_ERROR_LIMIT_REACHED";
                case -11: return "XR_ERROR_SIZE_INSUFFICIENT";
                case -12: return "XR_ERROR_HANDLE_INVALID";
                case -13: return "XR_ERROR_INSTANCE_LOST";
                case -14: return "XR_ERROR_SESSION_RUNNING";
                case -16: return "XR_ERROR_SESSION_NOT_RUNNING";
                case -17: return "XR_ERROR_SESSION_LOST";
                case -18: return "XR_ERROR_SYSTEM_INVALID";
                case -19: return "XR_ERROR_PATH_INVALID";
                case -20: return "XR_ERROR_PATH_COUNT_EXCEEDED";
                case -21: return "XR_ERROR_PATH_FORMAT_INVALID";
                case -22: return "XR_ERROR_PATH_UNSUPPORTED";
                case -23: return "XR_ERROR_LAYER_INVALID";
                case -24: return "XR_ERROR_LAYER_LIMIT_EXCEEDED";
                case -25: return "XR_ERROR_SWAPCHAIN_RECT_INVALID";
                case -26: return "XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED";
                case -27: return "XR_ERROR_ACTION_TYPE_MISMATCH";
                case -28: return "XR_ERROR_SESSION_NOT_READY";
                case -29: return "XR_ERROR_SESSION_NOT_STOPPING";
                case -30: return "XR_ERROR_TIME_INVALID";
                case -31: return "XR_ERROR_REFERENCE_SPACE_UNSUPPORTED";
                case -32: return "XR_ERROR_FILE_ACCESS_ERROR";
                case -33: return "XR_ERROR_FILE_CONTENTS_INVALID";
                case -34: return "XR_ERROR_FORM_FACTOR_UNSUPPORTED";
                case -35: return "XR_ERROR_FORM_FACTOR_UNAVAILABLE";
                case -36: return "XR_ERROR_API_LAYER_NOT_PRESENT";
                case -37: return "XR_ERROR_CALL_ORDER_INVALID";
                case -38: return "XR_ERROR_GRAPHICS_DEVICE_INVALID";
                case -39: return "XR_ERROR_POSE_INVALID";
                case -40: return "XR_ERROR_INDEX_OUT_OF_RANGE";
                case -41: return "XR_ERROR_VIEW_CONFIGURATION_TYPE_UNSUPPORTED";
                case -42: return "XR_ERROR_ENVIRONMENT_BLEND_MODE_UNSUPPORTED";
                case -44: return "XR_ERROR_NAME_DUPLICATED";
                case -45: return "XR_ERROR_NAME_INVALID";
                case -46: return "XR_ERROR_ACTIONSET_NOT_ATTACHED";
                case -47: return "XR_ERROR_ACTIONSETS_ALREADY_ATTACHED";
                case -48: return "XR_ERROR_LOCALIZED_NAME_DUPLICATED";
                case -49: return "XR_ERROR_LOCALIZED_NAME_INVALID";
                case -50: return "XR_ERROR_GRAPHICS_REQUIREMENTS_CALL_MISSING";
                case -51: return "XR_ERROR_RUNTIME_UNAVAILABLE";
                default: return "XrResult(" + result.ToString() + ")";
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "LoadLibraryW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr LoadLibraryW(string lpFileName);

        [DllImport("kernel32.dll", EntryPoint = "SetDllDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern bool SetDllDirectoryW(string lpPathName);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi, CharSet = CharSet.Ansi)]
        internal static extern int xrGetInstanceProcAddr(ulong instance, string name, out IntPtr function);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrCreateInstance(ref XrInstanceCreateInfo createInfo, out ulong instance);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrDestroyInstance(ulong instance);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrGetInstanceProperties(ulong instance, ref XrInstanceProperties instanceProperties);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrResultToString(ulong instance, int result, IntPtr buffer);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrPollEvent(ulong instance, IntPtr eventData);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrGetSystem(ulong instance, ref XrSystemGetInfo getInfo, out ulong systemId);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrCreateSession(ulong instance, ref XrSessionCreateInfo createInfo, out ulong session);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrDestroySession(ulong session);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrCreateReferenceSpace(ulong session, ref XrReferenceSpaceCreateInfo createInfo, out ulong space);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrDestroySpace(ulong space);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrLocateSpace(ulong space, ulong baseSpace, long time, ref XrSpaceLocation location);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrEnumerateViewConfigurationViews(
            ulong instance,
            ulong systemId,
            XrViewConfigurationType viewConfigurationType,
            uint viewCapacityInput,
            out uint viewCountOutput,
            [In, Out] XrViewConfigurationView[] views);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrEnumerateSwapchainFormats(
            ulong session,
            uint formatCapacityInput,
            out uint formatCountOutput,
            [Out] long[] formats);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrCreateSwapchain(ulong session, ref XrSwapchainCreateInfo createInfo, out ulong swapchain);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrDestroySwapchain(ulong swapchain);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrEnumerateSwapchainImages(
            ulong swapchain,
            uint imageCapacityInput,
            out uint imageCountOutput,
            [In, Out] XrSwapchainImageD3D11KHR[] images);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrAcquireSwapchainImage(ulong swapchain, ref XrSwapchainImageAcquireInfo acquireInfo, out uint index);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrWaitSwapchainImage(ulong swapchain, ref XrSwapchainImageWaitInfo waitInfo);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrReleaseSwapchainImage(ulong swapchain, ref XrSwapchainImageReleaseInfo releaseInfo);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrBeginSession(ulong session, ref XrSessionBeginInfo beginInfo);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrEndSession(ulong session);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrRequestExitSession(ulong session);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrWaitFrame(ulong session, ref XrFrameWaitInfo frameWaitInfo, ref XrFrameState frameState);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrBeginFrame(ulong session, ref XrFrameBeginInfo frameBeginInfo);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrEndFrame(ulong session, ref XrFrameEndInfo frameEndInfo);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrLocateViews(
            ulong session,
            ref XrViewLocateInfo viewLocateInfo,
            ref XrViewState viewState,
            uint viewCapacityInput,
            out uint viewCountOutput,
            [In, Out] XrView[] views);

        [DllImport("d3d11.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int D3D11CreateDevice(
            IntPtr adapter,
            int driverType,
            IntPtr software,
            uint flags,
            int[] featureLevels,
            uint featureLevelCount,
            uint sdkVersion,
            out IntPtr device,
            out int featureLevel,
            out IntPtr immediateContext);

        [DllImport("dxgi.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi, CharSet = CharSet.Ansi)]
        internal static extern int xrStringToPath(ulong instance, string pathString, out ulong path);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrCreateActionSet(ulong instance, ref XrActionSetCreateInfo createInfo, out ulong actionSet);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrDestroyActionSet(ulong actionSet);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrCreateAction(ulong actionSet, ref XrActionCreateInfo createInfo, out ulong action);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrSuggestInteractionProfileBindings(ulong instance, ref XrInteractionProfileSuggestedBinding suggestedBindings);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrAttachSessionActionSets(ulong session, ref XrSessionActionSetsAttachInfo attachInfo);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrSyncActions(ulong session, ref XrActionsSyncInfo syncInfo);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrGetActionStateBoolean(ulong session, ref XrActionStateGetInfo getInfo, ref XrActionStateBoolean state);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrGetActionStateFloat(ulong session, ref XrActionStateGetInfo getInfo, ref XrActionStateFloat state);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrGetActionStateVector2f(ulong session, ref XrActionStateGetInfo getInfo, ref XrActionStateVector2f state);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrGetActionStatePose(ulong session, ref XrActionStateGetInfo getInfo, ref XrActionStatePose state);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrCreateActionSpace(ulong session, ref XrActionSpaceCreateInfo createInfo, out ulong space);

        [DllImport("openxr_loader.dll", CallingConvention = CallingConvention.Winapi)]
        internal static extern int xrApplyHapticFeedback(ulong session, ref XrHapticActionInfo hapticActionInfo, ref XrHapticVibration hapticFeedback);
    }
}
