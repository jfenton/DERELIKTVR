using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DereliktVR
{
    // A small borderless window in the centre of the primary monitor, shown while the plugin
    // holds the game at startup waiting for the VR headset. Plugin.Load blocks Unity's main
    // thread during that wait, so nothing can be drawn through Unity: this is a plain Win32
    // window with its own thread and message loop. It only calls user32/gdi32, never Unity or
    // Il2Cpp, so the thread needs no Il2Cpp attach.
    internal sealed class WaitingSplash : IDisposable
    {
        const int Width = 920;
        const int Height = 250;

        readonly Func<string> _status;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly TimeSpan _timeout;
        readonly ManualResetEventSlim _created = new ManualResetEventSlim(false);
        readonly Thread _thread;
        WndProc _wndProc; // Kept alive for as long as the window exists.
        IntPtr _hwnd;
        IntPtr _titleFont;
        IntPtr _bodyFont;

        WaitingSplash(TimeSpan timeout, Func<string> status)
        {
            _timeout = timeout;
            _status = status;
            _thread = new Thread(Run) { IsBackground = true, Name = "DereliktVR splash" };
            _thread.Start();
            _created.Wait(1000);
        }

        // Never throws: the splash is a courtesy, the wait goes ahead without it.
        public static WaitingSplash Show(TimeSpan timeout, Func<string> status)
        {
            try
            {
                return new WaitingSplash(timeout, status);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not show the waiting-for-headset window: " + ex.Message);
                return null;
            }
        }

        public void Dispose()
        {
            try
            {
                if (_hwnd != IntPtr.Zero)
                    PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                _thread.Join(1000);
            }
            catch (Exception)
            {
            }
        }

        void Run()
        {
            try
            {
                _wndProc = Proc;
                IntPtr module = GetModuleHandleW(null);
                string className = "DereliktVRSplash";
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                    hInstance = module,
                    hCursor = LoadCursorW(IntPtr.Zero, IDC_ARROW),
                    lpszClassName = className
                };
                RegisterClassExW(ref wc); // Fails harmlessly if already registered.

                int x = Math.Max(0, (GetSystemMetrics(SM_CXSCREEN) - Width) / 2);
                int y = Math.Max(0, (GetSystemMetrics(SM_CYSCREEN) - Height) / 2);
                if (GameFont.WaitLoaded(3000))
                {
                    // The game's pixel font, at whole multiples of its 6-unit em grid and
                    // without smoothing, so every font pixel is a sharp square.
                    _titleFont = CreateFontW(-GameFont.GridPerEm * 6, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, NONANTIALIASED_QUALITY, 0, GameFont.Face);
                    _bodyFont = CreateFontW(-GameFont.GridPerEm * 3, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, NONANTIALIASED_QUALITY, 0, GameFont.Face);
                }
                else
                {
                    _titleFont = CreateFontW(-34, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, CLEARTYPE_QUALITY, 0, "Segoe UI");
                    _bodyFont = CreateFontW(-19, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, CLEARTYPE_QUALITY, 0, "Segoe UI");
                }
                _hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, className, "DERELIKT VR",
                    WS_POPUP | WS_VISIBLE, x, y, Width, Height, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
                _created.Set();
                if (_hwnd == IntPtr.Zero)
                    return;

                SetTimer(_hwnd, (IntPtr)1, 250, IntPtr.Zero);
                while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                _created.Set();
                if (_titleFont != IntPtr.Zero)
                    DeleteObject(_titleFont);
                if (_bodyFont != IntPtr.Zero)
                    DeleteObject(_bodyFont);
            }
        }

        IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case WM_TIMER:
                    InvalidateRect(hwnd, IntPtr.Zero, false);
                    return IntPtr.Zero;
                case WM_ERASEBKGND:
                    return (IntPtr)1;
                case WM_PAINT:
                    Paint(hwnd);
                    return IntPtr.Zero;
                case WM_CLOSE:
                    DestroyWindow(hwnd);
                    return IntPtr.Zero;
                case WM_DESTROY:
                    KillTimer(hwnd, (IntPtr)1);
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }

            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        void Paint(IntPtr hwnd)
        {
            IntPtr ps = Marshal.AllocHGlobal(128);
            try
            {
                IntPtr dc = BeginPaint(hwnd, ps);
                GetClientRect(hwnd, out RECT client);

                IntPtr background = CreateSolidBrush(0x00080A0B) /* near-black, as the game's menus */;
                FillRect(dc, ref client, background);
                DeleteObject(background);
                SetBkMode(dc, TRANSPARENT);
                int dots = (int)(_clock.Elapsed.TotalSeconds * 2) % 4;
                int remaining = Math.Max(0, (int)Math.Ceiling((_timeout - _clock.Elapsed).TotalSeconds));
                string status = SafeStatus();

                SetTextColor(dc, 0x008CD4F2); // the game's menu gold
                IntPtr old = SelectObject(dc, _titleFont);
                var title = new RECT { Left = 24, Top = 20, Right = client.Right - 24, Bottom = 100 };
                DrawTextW(dc, "Waiting for VR headset" + new string('.', dots), -1, ref title, DT_CENTER | DT_SINGLELINE | DT_VCENTER);

                SelectObject(dc, _bodyFont);
                SetTextColor(dc, 0x0082BEDC); // softer gold
                var line = new RECT { Left = 24, Top = 104, Right = client.Right - 24, Bottom = 144 };
                DrawTextW(dc, status, -1, ref line, DT_CENTER | DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS);

                SetTextColor(dc, 0x0048768C); // the dim gold of unselected options
                line = new RECT { Left = 24, Top = 148, Right = client.Right - 24, Bottom = 188 };
                DrawTextW(dc, "Supported: SteamVR, Virtual Desktop, Meta Link, ALVR", -1, ref line, DT_CENTER | DT_SINGLELINE | DT_VCENTER);

                SelectObject(dc, old);
                EndPaint(hwnd, ps);
            }
            finally
            {
                Marshal.FreeHGlobal(ps);
            }
        }

        string SafeStatus()
        {
            try
            {
                return _status?.Invoke() ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        const uint WM_DESTROY = 0x0002;
        const uint WM_PAINT = 0x000F;
        const uint WM_CLOSE = 0x0010;
        const uint WM_ERASEBKGND = 0x0014;
        const uint WM_TIMER = 0x0113;
        const uint WS_POPUP = 0x80000000;
        const uint WS_VISIBLE = 0x10000000;
        const uint WS_EX_TOPMOST = 0x00000008;
        const uint WS_EX_TOOLWINDOW = 0x00000080;
        const int SM_CXSCREEN = 0;
        const int SM_CYSCREEN = 1;
        const int TRANSPARENT = 1;
        const uint NONANTIALIASED_QUALITY = 3;
        const uint CLEARTYPE_QUALITY = 5;
        const uint DT_CENTER = 0x0001;
        const uint DT_VCENTER = 0x0004;
        const uint DT_SINGLELINE = 0x0020;
        const uint DT_END_ELLIPSIS = 0x8000;
        static readonly IntPtr IDC_ARROW = (IntPtr)32512;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
            public uint lPrivate;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")]
        static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")]
        static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")]
        static extern IntPtr DispatchMessageW(ref MSG msg);
        [DllImport("user32.dll")]
        static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern void PostQuitMessage(int exitCode);
        [DllImport("user32.dll")]
        static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr func);
        [DllImport("user32.dll")]
        static extern bool KillTimer(IntPtr hwnd, IntPtr id);
        [DllImport("user32.dll")]
        static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
        [DllImport("user32.dll")]
        static extern IntPtr BeginPaint(IntPtr hwnd, IntPtr paint);
        [DllImport("user32.dll")]
        static extern bool EndPaint(IntPtr hwnd, IntPtr paint);
        [DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")]
        static extern int FillRect(IntPtr dc, ref RECT rect, IntPtr brush);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int DrawTextW(IntPtr dc, string text, int count, ref RECT rect, uint format);
        [DllImport("user32.dll")]
        static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")]
        static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandleW(string name);
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateSolidBrush(uint color);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")]
        static extern uint SetTextColor(IntPtr dc, uint color);
        [DllImport("gdi32.dll")]
        static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight,
            uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision,
            uint quality, uint pitchAndFamily, string face);
    }
}
