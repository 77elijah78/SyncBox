using System;
using System.Runtime.InteropServices;

namespace SyncBox.Services
{
    /// <summary>
    /// GDI capture of the whole virtual desktop. Unlike desktop duplication it keeps
    /// working when a fullscreen game grabs the output, so it is the fallback the app
    /// switches to when DXGI drops out - and the engine a user can pick by hand.
    /// </summary>
    public sealed unsafe class CpuScreenCapture : IScreenSource
    {
        private const int SRCCOPY = 0x00CC0020;
        private const int CAPTUREBLT = 0x40000000;
        private const uint BI_RGB = 0;
        private const uint DIB_RGB_COLORS = 0;

        private const int SmXVirtualScreen = 76;
        private const int SmYVirtualScreen = 77;
        private const int SmCxVirtualScreen = 78;
        private const int SmCyVirtualScreen = 79;

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
            IntPtr hdcSrc, int xSrc, int ySrc, int rop);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors0;
            public uint bmiColors1;
            public uint bmiColors2;
        }

        private IntPtr _screenDc;
        private IntPtr _memoryDc;
        private IntPtr _bitmap;
        private IntPtr _previousBitmap;
        private byte* _bits;
        private CapturedSurface[] _surfaces = Array.Empty<CapturedSurface>();
        private bool _disposed;

        public CpuScreenCapture()
        {
            _screenDc = GetDC(IntPtr.Zero);
            if (_screenDc == IntPtr.Zero)
            {
                throw new InvalidOperationException("Could not obtain a device context for the desktop.");
            }

            if (!CreateBuffer())
            {
                string error = LastError ?? "Could not allocate a 32-bit capture buffer.";
                ReleaseBuffer();
                ReleaseDC(IntPtr.Zero, _screenDc);
                _screenDc = IntPtr.Zero;
                throw new InvalidOperationException(error);
            }

            LastError = null;
        }

        public string Name => "CPU (GDI BitBlt)";

        public string? LastError { get; private set; }

        public int OriginX { get; private set; }

        public int OriginY { get; private set; }

        public int Width { get; private set; }

        public int Height { get; private set; }

        public bool TryBeginFrame(out CapturedSurface[] surfaces)
        {
            surfaces = Array.Empty<CapturedSurface>();

            if (_disposed)
            {
                LastError = "The screen capture was closed.";
                return false;
            }

            // A game that changes resolution, or a monitor that is plugged in, moves the
            // virtual screen. The buffer has to follow it, otherwise BitBlt reads past the
            // old size and every frame fails.
            if (MetricsChanged())
            {
                RebuildBuffer();
            }

            if (_memoryDc == IntPtr.Zero || _bits is null)
            {
                LastError ??= "Capture buffer is not available.";
                return false;
            }

            bool copied = BitBlt(_memoryDc, 0, 0, Width, Height, _screenDc, OriginX, OriginY, SRCCOPY | CAPTUREBLT);
            if (!copied)
            {
                // CAPTUREBLT is refused by some drivers; plain SRCCOPY still gives the
                // composited desktop there.
                copied = BitBlt(_memoryDc, 0, 0, Width, Height, _screenDc, OriginX, OriginY, SRCCOPY);
            }

            if (!copied)
            {
                int error = Marshal.GetLastWin32Error();

                // One rebuild and one more attempt: the desktop can change size between the
                // check above and the copy, which is exactly what happens on alt-tab out of
                // a game that ran at a different resolution.
                RebuildBuffer();
                if (_memoryDc == IntPtr.Zero)
                {
                    return false;
                }

                if (!BitBlt(_memoryDc, 0, 0, Width, Height, _screenDc, OriginX, OriginY, SRCCOPY))
                {
                    LastError = $"BitBlt of the desktop failed (error {error}).";
                    return false;
                }
            }

            LastError = null;
            surfaces = _surfaces;
            return true;
        }

        public void EndFrame()
        {
        }

        private bool MetricsChanged() =>
            Width != GetSystemMetrics(SmCxVirtualScreen) ||
            Height != GetSystemMetrics(SmCyVirtualScreen) ||
            OriginX != GetSystemMetrics(SmXVirtualScreen) ||
            OriginY != GetSystemMetrics(SmYVirtualScreen);

        /// <summary>Builds a DIB section that matches the current virtual screen.</summary>
        private bool CreateBuffer()
        {
            ReleaseBuffer();

            if (_screenDc == IntPtr.Zero)
            {
                _screenDc = GetDC(IntPtr.Zero);
                if (_screenDc == IntPtr.Zero)
                {
                    LastError = "Could not obtain a device context for the desktop.";
                    return false;
                }
            }

            OriginX = GetSystemMetrics(SmXVirtualScreen);
            OriginY = GetSystemMetrics(SmYVirtualScreen);
            Width = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
            Height = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));

            _memoryDc = CreateCompatibleDC(_screenDc);
            if (_memoryDc == IntPtr.Zero)
            {
                LastError = "Could not create an off-screen device context.";
                return false;
            }

            var info = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = Width,
                    biHeight = -Height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB,
                    biSizeImage = (uint)(Width * Height * 4)
                }
            };

            _bitmap = CreateDIBSection(_memoryDc, ref info, DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero || bits == IntPtr.Zero)
            {
                LastError = "Could not allocate a 32-bit capture buffer.";
                ReleaseBuffer();
                return false;
            }

            _previousBitmap = SelectObject(_memoryDc, _bitmap);
            _bits = (byte*)bits;
            _surfaces = new[] { new CapturedSurface(_bits, Width * 4, OriginX, OriginY, Width, Height) };
            return true;
        }

        private void RebuildBuffer()
        {
            if (!CreateBuffer())
            {
                LastError ??= "Could not rebuild the capture buffer.";
            }
        }

        private void ReleaseBuffer()
        {
            if (_memoryDc != IntPtr.Zero && _previousBitmap != IntPtr.Zero)
            {
                SelectObject(_memoryDc, _previousBitmap);
                _previousBitmap = IntPtr.Zero;
            }

            if (_bitmap != IntPtr.Zero)
            {
                DeleteObject(_bitmap);
                _bitmap = IntPtr.Zero;
            }

            if (_memoryDc != IntPtr.Zero)
            {
                DeleteDC(_memoryDc);
                _memoryDc = IntPtr.Zero;
            }

            _bits = null;
            _surfaces = Array.Empty<CapturedSurface>();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ReleaseBuffer();

            if (_screenDc != IntPtr.Zero)
            {
                ReleaseDC(IntPtr.Zero, _screenDc);
                _screenDc = IntPtr.Zero;
            }
        }
    }
}
