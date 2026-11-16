using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace DereliktVR.OpenXr
{
    // Laser pointers for the virtual screen. Each controller's aim ray is hit-tested against
    // the screen quad here on the OpenXR thread, with the freshest poses, and drawn as a thin
    // quad layer from the controller to the hit. The hits are published for MenuPointer,
    // which turns them into mouse input on the Unity side.
    //
    // Everything here is in OpenXR local space. Controller poses arrive in Unity handedness
    // (z flipped) and are converted back first.
    public static partial class OpenXrRuntime
    {
        // U runs left to right and V top to bottom across the screen, both 0..1.
        public struct PointerHit
        {
            public bool Valid;
            public float U;
            public float V;
        }

        sealed class PointerHits
        {
            public PointerHit Left;
            public PointerHit Right;
        }

        // Pixellated beam in the colours of the DERELIKT title: warm gold at the hand fading to
        // pale cream along the beam, in square "pixels" of a fixed world size. The PS1 look is
        // baked into the texture the way the console drew it: 15-bit colour (5 bits a channel)
        // with its 4x4 ordered dither. A two-core-pixel beam with a stepped, translucent glow
        // pixel each side. The texture holds the longest beam; each frame the quad shows only
        // the length it needs, from the hand end, so the pixels never stretch.
        const float BeamPixel = 0.003f;
        const int BeamCorePixels = 2;
        const int BeamGlowPixels = 2;
        const int BeamPixelsAcross = BeamCorePixels + 2 * BeamGlowPixels;
        const float BeamWidth = BeamPixel * BeamPixelsAcross;
        const float BeamGradientLength = 2.5f;
        const float BeamMissLength = 1.5f;
        const int BeamTexelsPerPixel = 6;
        const float BeamMaxLength = 8f;
        const uint BeamTextureWidth = BeamPixelsAcross * BeamTexelsPerPixel;
        static readonly uint BeamTextureHeight = (uint)(Mathf.CeilToInt(BeamMaxLength / BeamPixel) * BeamTexelsPerPixel);
        // sRGB colours taken from the title text: gold (left letters) to cream (right).
        static readonly Color32 BeamGold = new Color32(200, 164, 96, 255);
        static readonly Color32 BeamCream = new Color32(240, 232, 210, 255);
        // Glow opacity by pixel distance from the core: nearest first.
        static readonly float[] BeamGlowAlpha = { 0.32f, 0.1f };
        // The PlayStation's dither matrix, added before truncating to 5 bits.
        static readonly int[] PsxDither = { -4, 0, -3, 1, 2, -2, 3, -1, -3, 1, -4, 0, 3, -1, 2, -2 };

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void UpdateSubresourceDelegate(IntPtr self, IntPtr resource, uint subresource, IntPtr box, IntPtr data, uint rowPitch, uint depthPitch);
        const int UpdateSubresourceSlot = 48;

        static volatile PointerHits _pointerHits = new PointerHits();
        static Eye _beamEye;
        static bool _beamFailed;
        static readonly OpenXrBindings.XrPosef[] _beamPoses = new OpenXrBindings.XrPosef[2];
        static readonly float[] _beamLengths = new float[2];
        static readonly bool[] _beamVisible = new bool[2];

        // hand: 0 left, 1 right.
        public static bool TryGetPointerHit(int hand, out PointerHit hit)
        {
            PointerHits hits = _pointerHits;
            hit = hand == 0 ? hits.Left : hits.Right;
            return hit.Valid;
        }

        static void ClearPointers()
        {
            _pointerHits = new PointerHits();
            _beamVisible[0] = false;
            _beamVisible[1] = false;
        }

        static void UpdatePointers()
        {
            ControllerHand left;
            ControllerHand right;
            if (!Plugin.LaserPointer.Value || !_screenPlaced || _screenEye == null || !OpenXrControllers.TryRead(out left, out right))
            {
                ClearPointers();
                return;
            }

            float width = Plugin.ScreenWidth.Value;
            float height = width * _screenEye.Height / _screenEye.Width;
            Vector3 screenPosition = ToVector(_screenPose.Position);
            Quaternion screenRotation = ToQuaternion(_screenPose.Orientation);
            Snapshot pose = _pose;
            Vector3 head = pose != null && pose.Valid ? ToVector(pose.RawHead.Position) : screenPosition;

            var hits = new PointerHits
            {
                Left = Cast(0, left, screenPosition, screenRotation, width, height, head),
                Right = Cast(1, right, screenPosition, screenRotation, width, height, head)
            };
            _pointerHits = hits;
        }

        static PointerHit Cast(int index, ControllerHand hand, Vector3 screenPosition, Quaternion screenRotation, float width, float height, Vector3 head)
        {
            var hit = new PointerHit();
            _beamVisible[index] = false;
            if (!hand.AimValid)
                return hit;

            Vector3 origin = new Vector3(hand.AimPosition.x, hand.AimPosition.y, -hand.AimPosition.z);
            Vector3 forward = hand.AimRotation * Vector3.forward;
            Vector3 direction = new Vector3(forward.x, forward.y, -forward.z).normalized;

            // In the quad's frame the screen is the z = 0 plane, +Z facing the player.
            Quaternion inverse = Quaternion.Inverse(screenRotation);
            Vector3 localOrigin = inverse * (origin - screenPosition);
            Vector3 localDirection = inverse * direction;
            float length = BeamMissLength;
            if (localDirection.z < -1e-4f)
            {
                float distance = -localOrigin.z / localDirection.z;
                if (distance > 0f)
                {
                    Vector3 point = localOrigin + localDirection * distance;
                    float u = point.x / width + 0.5f;
                    float v = 0.5f - point.y / height;
                    if (u >= 0f && u <= 1f && v >= 0f && v <= 1f)
                    {
                        hit = new PointerHit { Valid = true, U = u, V = v };
                        length = distance;
                    }
                }
            }

            _beamPoses[index] = BeamPose(origin, direction, length, head);
            _beamLengths[index] = length;
            _beamVisible[index] = true;
            return hit;
        }

        // A quad whose +Y runs along the beam and whose face turns toward the head.
        static OpenXrBindings.XrPosef BeamPose(Vector3 origin, Vector3 direction, float length, Vector3 head)
        {
            Vector3 middle = origin + direction * (length * 0.5f);
            Vector3 toHead = head - middle;
            Vector3 normal = toHead - Vector3.Dot(toHead, direction) * direction;
            if (normal.sqrMagnitude < 1e-6f)
                normal = Vector3.Cross(direction, Mathf.Abs(direction.y) < 0.9f ? Vector3.up : Vector3.right);
            Quaternion rotation = Quaternion.LookRotation(normal.normalized, direction);
            return new OpenXrBindings.XrPosef
            {
                Orientation = new OpenXrBindings.XrQuaternionf { X = rotation.x, Y = rotation.y, Z = rotation.z, W = rotation.w },
                Position = new OpenXrBindings.XrVector3f { X = middle.x, Y = middle.y, Z = middle.z }
            };
        }

        // A tiny solid-colour swapchain, filled once, that every beam quad samples.
        static bool EnsureBeam(ulong session, IntPtr device, IntPtr context)
        {
            if (_beamEye != null)
                return true;
            if (_beamFailed)
                return false;

            var eye = new Eye { Width = BeamTextureWidth, Height = BeamTextureHeight };
            var createInfo = new OpenXrBindings.XrSwapchainCreateInfo
            {
                Type = OpenXrBindings.XrStructureType.SwapchainCreateInfo,
                UsageFlags = OpenXrBindings.XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | OpenXrBindings.XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT,
                Format = _appliedFormat != 0 ? _appliedFormat : OpenXrBindings.DXGI_FORMAT_R8G8B8A8_UNORM,
                SampleCount = 1,
                Width = eye.Width,
                Height = eye.Height,
                FaceCount = 1,
                ArraySize = 1,
                MipCount = 1
            };
            _beamFailed = true;
            if (!Check(session, OpenXrBindings.xrCreateSwapchain(session, ref createInfo, out eye.Swapchain), "xrCreateSwapchain(beam)"))
                return false;

            uint imageCount;
            if (!Check(session, OpenXrBindings.xrEnumerateSwapchainImages(eye.Swapchain, 0, out imageCount, null), "xrEnumerateSwapchainImages(beam)") || imageCount == 0)
            {
                OpenXrBindings.xrDestroySwapchain(eye.Swapchain);
                return false;
            }

            eye.Images = new OpenXrBindings.XrSwapchainImageD3D11KHR[imageCount];
            for (int image = 0; image < eye.Images.Length; image++)
                eye.Images[image].Type = OpenXrBindings.XrStructureType.SwapchainImageD3D11Khr;
            if (!Check(session, OpenXrBindings.xrEnumerateSwapchainImages(eye.Swapchain, imageCount, out imageCount, eye.Images), "xrEnumerateSwapchainImages(beam)"))
            {
                OpenXrBindings.xrDestroySwapchain(eye.Swapchain);
                return false;
            }

            eye.RenderTargets = new IntPtr[eye.Images.Length];
            for (int image = 0; image < eye.Images.Length; image++)
                eye.RenderTargets[image] = CreateView(device, eye.Images[image].Texture, (int)createInfo.Format);

            // Cycle through every image once so whichever one is current holds the pattern.
            IntPtr pattern = BeamPattern(out uint rowPitch);
            try
            {
                UpdateSubresourceDelegate upload = Vtable<UpdateSubresourceDelegate>(context, UpdateSubresourceSlot);
                for (int pass = 0; pass < eye.Images.Length; pass++)
                {
                    var acquire = new OpenXrBindings.XrSwapchainImageAcquireInfo { Type = OpenXrBindings.XrStructureType.SwapchainImageAcquireInfo };
                    uint index;
                    if (OpenXrBindings.xrAcquireSwapchainImage(eye.Swapchain, ref acquire, out index) != OpenXrBindings.XR_SUCCESS)
                        break;
                    var wait = new OpenXrBindings.XrSwapchainImageWaitInfo { Type = OpenXrBindings.XrStructureType.SwapchainImageWaitInfo, Timeout = 100000000L };
                    if (OpenXrBindings.xrWaitSwapchainImage(eye.Swapchain, ref wait) == OpenXrBindings.XR_SUCCESS && index < eye.Images.Length)
                        upload(context, eye.Images[index].Texture, 0, IntPtr.Zero, pattern, rowPitch, 0);
                    var release = new OpenXrBindings.XrSwapchainImageReleaseInfo { Type = OpenXrBindings.XrStructureType.SwapchainImageReleaseInfo };
                    OpenXrBindings.xrReleaseSwapchainImage(eye.Swapchain, ref release);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pattern);
            }

            Vtable<FlushDelegate>(context, 111)(context);
            _beamEye = eye;
            _beamFailed = false;
            _log("Laser pointer beam swapchain created.");
            return true;
        }

        // Gradient, dither and glow per beam pixel, BeamTexelsPerPixel texels each, row by
        // row. Row 0 is the far end; the bottom row is at the hand. Premultiplied alpha.
        static IntPtr BeamPattern(out uint rowPitch)
        {
            int width = (int)BeamTextureWidth;
            int height = (int)BeamTextureHeight;
            int pixelsLong = height / BeamTexelsPerPixel;
            rowPitch = (uint)(width * 4);
            var row = new byte[width * 4];
            var colours = new byte[BeamPixelsAcross * 4];
            IntPtr data = Marshal.AllocHGlobal(width * height * 4);
            for (int pixelY = 0; pixelY < pixelsLong; pixelY++)
            {
                float distance = (pixelsLong - 1 - pixelY) * BeamPixel;
                float t = Mathf.Clamp01(distance / BeamGradientLength);
                for (int pixelX = 0; pixelX < BeamPixelsAcross; pixelX++)
                {
                    int fromCore = pixelX < BeamGlowPixels ? BeamGlowPixels - pixelX
                        : pixelX >= BeamGlowPixels + BeamCorePixels ? pixelX - (BeamGlowPixels + BeamCorePixels) + 1 : 0;
                    float alpha = fromCore == 0 ? 1f : BeamGlowAlpha[Mathf.Min(fromCore, BeamGlowAlpha.Length) - 1];
                    int dither = PsxDither[(pixelY & 3) * 4 + (pixelX & 3)];
                    for (int c = 0; c < 3; c++)
                    {
                        float srgb = Mathf.Lerp(Channel(BeamGold, c), Channel(BeamCream, c), t);
                        int quantised = Mathf.Clamp(Mathf.RoundToInt(srgb) + dither, 0, 255) & 0xF8;
                        // Premultiply in linear light, then back to sRGB bytes.
                        float linear = Mathf.GammaToLinearSpace(quantised / 255f) * alpha;
                        colours[pixelX * 4 + c] = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.LinearToGammaSpace(linear) * 255f), 0, 255);
                    }

                    colours[pixelX * 4 + 3] = (byte)Mathf.RoundToInt(alpha * 255f);
                }

                for (int x = 0; x < width; x++)
                    Buffer.BlockCopy(colours, (x / BeamTexelsPerPixel) * 4, row, x * 4, 4);
                for (int y = pixelY * BeamTexelsPerPixel; y < (pixelY + 1) * BeamTexelsPerPixel; y++)
                    Marshal.Copy(row, 0, data + y * width * 4, row.Length);
            }

            return data;
        }

        static float Channel(Color32 colour, int index)
        {
            return index == 0 ? colour.r : index == 1 ? colour.g : colour.b;
        }

        static void DestroyBeam()
        {
            if (_beamEye != null)
            {
                DestroyEyes(new[] { _beamEye });
                _beamEye = null;
            }

            _beamFailed = false;
            ClearPointers();
        }

        static void AddBeamLayers(List<OpenXrBindings.XrCompositionLayerQuad> layers, ulong localSpace)
        {
            if (_beamEye == null)
                return;
            for (int i = 0; i < 2; i++)
            {
                if (!_beamVisible[i])
                    continue;
                layers.Add(new OpenXrBindings.XrCompositionLayerQuad
                {
                    Type = OpenXrBindings.XrStructureType.CompositionLayerQuad,
                    LayerFlags = XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT,
                    Space = localSpace,
                    EyeVisibility = 0,
                    SubImage = new OpenXrBindings.XrSwapchainSubImage
                    {
                        Swapchain = _beamEye.Swapchain,
                        ImageRect = BeamRect(_beamLengths[i]),
                        ImageArrayIndex = 0
                    },
                    Pose = _beamPoses[i],
                    Size = new OpenXrBindings.XrExtent2Df { Width = BeamWidth, Height = _beamLengths[i] }
                });
            }
        }

        // The bottom of the texture is the hand end (quad +Y runs towards the target).
        static OpenXrBindings.XrRect2Di BeamRect(float length)
        {
            int height = (int)_beamEye.Height;
            int shown = Mathf.Clamp(Mathf.RoundToInt(length / BeamPixel) * BeamTexelsPerPixel, BeamTexelsPerPixel, height);
            return new OpenXrBindings.XrRect2Di
            {
                Offset = new OpenXrBindings.XrOffset2Di { X = 0, Y = height - shown },
                Extent = new OpenXrBindings.XrExtent2Di { Width = (int)_beamEye.Width, Height = shown }
            };
        }

        static Vector3 ToVector(OpenXrBindings.XrVector3f v)
        {
            return new Vector3(v.X, v.Y, v.Z);
        }

        static Quaternion ToQuaternion(OpenXrBindings.XrQuaternionf q)
        {
            return new Quaternion(q.X, q.Y, q.Z, q.W);
        }
    }
}
