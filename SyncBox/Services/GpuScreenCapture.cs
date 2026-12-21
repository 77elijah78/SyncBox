using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace SyncBox.Services
{
    public sealed unsafe class GpuScreenCapture : IScreenSource
    {
        // The HRESULTs a desktop duplication actually returns. ACCESS_LOST is the one a
        // fullscreen game or a display-mode change produces, and it has to trigger a
        // rebuild - treating it as "no new frame" left the capture dead until restart.
        private const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
        private const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
        private const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
        private const int DxgiErrorNotCurrentlyAvailable = unchecked((int)0x887A0022);
        private const int DxgiErrorAccessLost = unchecked((int)0x887A002A);
        private const int DxgiErrorWaitTimeout = unchecked((int)0x887A0027);

        // DuplicateOutput refuses with E_ACCESSDENIED while another process - or the secure
        // desktop - owns the output. It clears on its own, so it is worth retrying.
        private const int EAccessDenied = unchecked((int)0x80070005);

        // A fullscreen game can hold the output and answer WAIT_TIMEOUT forever. Rebuilding
        // the duplication after this long brings the stream back once the game lets go.
        private const long IdleRefreshMs = 5000;

        private sealed class OutputTarget : IDisposable
        {
            public IDXGIOutput1? Output;
            public IDXGIOutputDuplication? Duplication;
            public ID3D11Texture2D? Staging;
            public MappedSubresource Map;
            public int X;
            public int Y;
            public int Width;
            public int Height;
            public bool Mapped;

            public void Dispose()
            {
                Duplication?.Dispose();
                Duplication = null;
                Staging?.Dispose();
                Staging = null;
                Output?.Dispose();
                Output = null;
                Mapped = false;
            }
        }

        private readonly List<OutputTarget> _targets = new();
        private readonly List<CapturedSurface> _pending = new();
        private readonly uint _timeoutMs;
        private ID3D11Device? _device;
        private ID3D11DeviceContext? _context;
        private CapturedSurface[] _surfaces = Array.Empty<CapturedSurface>();
        private int _recoveries;
        private int _refreshes;
        private int _stalledRefreshes;
        private long _lastFrameTicks;
        private long _lastRefreshTicks;
        private bool _hasFrame;
        private bool _disposed;

        public GpuScreenCapture(uint timeoutMs = 8)
        {
            _timeoutMs = timeoutMs;
            _lastFrameTicks = Environment.TickCount64;
            _lastRefreshTicks = _lastFrameTicks;
            CreateDevice();
        }

        public string Name => "GPU (DXGI Desktop Duplication)";

        public string? LastError { get; private set; }

        public int RecoveryCount => _recoveries;

        public int OutputCount => _targets.Count;

        public int RefreshCount => _refreshes;

        /// <summary>
        /// True after two idle windows in a row went by without a frame even though the
        /// duplication was rebuilt. A fullscreen game is the usual cause.
        /// </summary>
        public bool IsStalled => _stalledRefreshes >= 2;

        public int OriginX { get; private set; }

        public int OriginY { get; private set; }

        public int Width { get; private set; }

        public int Height { get; private set; }

        public bool TryBeginFrame(out CapturedSurface[] surfaces)
        {
            surfaces = Array.Empty<CapturedSurface>();
            if (_disposed || _targets.Count == 0)
            {
                LastError = "No capturable DXGI output was found.";
                return false;
            }

            try
            {
                bool any = false;
                bool mustRecover = false;
                string? failure = null;

                foreach (OutputTarget target in _targets)
                {
                    if (target.Duplication is null || target.Staging is null)
                    {
                        continue;
                    }

                    var result = target.Duplication.AcquireNextFrame((int)_timeoutMs, out _, out IDXGIResource? resource);
                    int code = result.Code;

                    if (result.Failure || resource is null)
                    {
                        if (code == DxgiErrorWaitTimeout || code == DxgiErrorNotCurrentlyAvailable)
                        {
                            continue;
                        }

                        if (code is DxgiErrorAccessLost or DxgiErrorDeviceHung or
                            DxgiErrorDeviceRemoved or DxgiErrorDeviceReset)
                        {
                            mustRecover = true;
                            failure = code == DxgiErrorAccessLost
                                ? "The desktop changed (fullscreen game, resolution or display mode)."
                                : $"Desktop duplication reported 0x{code:X8}.";
                            break;
                        }

                        continue;
                    }

                    using (resource)
                    {
                        using ID3D11Texture2D? texture = resource.QueryInterface<ID3D11Texture2D>();
                        if (texture is null)
                        {
                            mustRecover = true;
                            failure = "Acquired frame did not expose a D3D11 texture.";
                            break;
                        }

                        _context!.CopyResource(target.Staging, texture);
                    }

                    target.Duplication.ReleaseFrame();
                    target.Mapped = true;
                    any = true;
                }

                if (mustRecover)
                {
                    UnmapAll();
                    _recoveries++;
                    bool rebuilt = TryRecreate();
                    LastError = (failure ?? "Desktop duplication was invalidated.") +
                        (rebuilt
                            ? " The capture device was recreated."
                            : " The capture device could not be recreated: " + LastError);
                    return false;
                }

                if (!any)
                {
                    LastError = null;
                    RefreshIfStalled();
                    return false;
                }

                _pending.Clear();
                foreach (OutputTarget target in _targets)
                {
                    if (!target.Mapped || target.Staging is null || _context is null)
                    {
                        continue;
                    }

                    target.Map = _context!.Map(target.Staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    _pending.Add(new CapturedSurface(
                        (byte*)target.Map.DataPointer,
                        (int)target.Map.RowPitch,
                        target.X,
                        target.Y,
                        target.Width,
                        target.Height));
                }

                if (_pending.Count == 0)
                {
                    LastError = "Desktop duplication returned no readable surface.";
                    return false;
                }

                if (_surfaces.Length != _pending.Count)
                {
                    _surfaces = new CapturedSurface[_pending.Count];
                }

                _pending.CopyTo(_surfaces);
                _hasFrame = true;
                _stalledRefreshes = 0;
                _lastFrameTicks = Environment.TickCount64;
                LastError = null;
                surfaces = _surfaces;
                return true;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or NullReferenceException or ArgumentException)
            {
                UnmapAll();
                _recoveries++;
                bool rebuilt = TryRecreate();
                LastError = "Desktop duplication failed (" + ex.Message + ")" +
                    (rebuilt ? ". The capture device was recreated." : ". The capture device could not be recreated.");
                return false;
            }
        }

        public void EndFrame() => UnmapAll();

        /// <summary>
        /// Drops every duplication and builds a new device plus outputs. Returns true when
        /// the capture is usable again; the caller simply carries on with the next frame.
        /// </summary>
        private bool TryRecreate()
        {
            ReleaseTargets();
            try
            {
                CreateDevice();
                return _targets.Count > 0;
            }
            catch (Exception ex)
            {
                LastError = "Could not recreate the GPU capture device: " + ex.Message;
                return false;
            }
        }

        private void CreateDevice()
        {
            ReleaseTargets();

            var createResult = D3D11.D3D11CreateDevice(
                null!,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                null!,
                out ID3D11Device? device,
                out ID3D11DeviceContext? context);

            if (createResult.Failure || device is null || context is null)
            {
                throw new InvalidOperationException($"D3D11CreateDevice failed with 0x{createResult.Code:X8}.");
            }

            _device = device;
            _context = context;

            using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
            using IDXGIAdapter adapter = dxgiDevice.GetAdapter();

            for (uint index = 0; index < 8; index++)
            {
                var enumResult = adapter.EnumOutputs((int)index, out IDXGIOutput? output);
                if (enumResult.Failure || output is null)
                {
                    break;
                }

                using (output)
                {
                    IDXGIOutput1? output1 = null;
                    try
                    {
                        output1 = output.QueryInterface<IDXGIOutput1>();
                        var desc = output1.Description;
                        int x = desc.DesktopCoordinates.Left;
                        int y = desc.DesktopCoordinates.Top;
                        int w = desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left;
                        int h = desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top;

                        if (w <= 0 || h <= 0)
                        {
                            output1.Dispose();
                            continue;
                        }

                        IDXGIOutputDuplication? duplication = TryDuplicateOutput(device, output1);
                        if (duplication is null)
                        {
                            output1.Dispose();
                            continue;
                        }

                        ID3D11Texture2D staging;
                        try
                        {
                            staging = CreateStaging(device, w, h);
                        }
                        catch
                        {
                            duplication.Dispose();
                            output1.Dispose();
                            continue;
                        }

                        _targets.Add(new OutputTarget
                        {
                            Output = output1,
                            Duplication = duplication,
                            Staging = staging,
                            X = x,
                            Y = y,
                            Width = w,
                            Height = h
                        });
                    }
                    catch
                    {
                        // One uncooperative output must not take the whole capture down.
                        output1?.Dispose();
                    }
                }
            }

            if (_targets.Count == 0)
            {
                throw new InvalidOperationException("The GPU reported no outputs that support desktop duplication.");
            }

            ApplyBounds();
            LastError = null;
        }

        private static ID3D11Texture2D CreateStaging(ID3D11Device device, int width, int height) =>
            device.CreateTexture2D(new Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                CPUAccessFlags = CpuAccessFlags.Read,
                BindFlags = BindFlags.None
            });

        /// <summary>
        /// DuplicateOutput gives up with E_ACCESSDENIED while another process holds the
        /// output - a fullscreen game that is closing, the lock screen, another capture app.
        /// That clears by itself, so retry briefly instead of dropping the monitor.
        /// </summary>
        private static IDXGIOutputDuplication? TryDuplicateOutput(ID3D11Device device, IDXGIOutput1 output)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                int waitMs = 150;
                try
                {
                    IDXGIOutputDuplication? duplication = output.DuplicateOutput(device);
                    if (duplication is not null)
                    {
                        return duplication;
                    }
                }
                catch (Exception ex) when (ex is COMException or SharpGen.Runtime.SharpGenException or InvalidOperationException)
                {
                    if (ex.HResult == EAccessDenied)
                    {
                        // The other duplication holder needs a moment to release the output.
                        waitMs = 400;
                    }
                }

                if (attempt < 2)
                {
                    Thread.Sleep(waitMs);
                }
            }

            return null;
        }

        private void ApplyBounds()
        {
            if (_targets.Count == 0)
            {
                return;
            }

            int left = int.MaxValue;
            int top = int.MaxValue;
            int right = int.MinValue;
            int bottom = int.MinValue;

            foreach (OutputTarget target in _targets)
            {
                left = Math.Min(left, target.X);
                top = Math.Min(top, target.Y);
                right = Math.Max(right, target.X + target.Width);
                bottom = Math.Max(bottom, target.Y + target.Height);
            }

            OriginX = left;
            OriginY = top;
            Width = right - left;
            Height = bottom - top;
        }

        /// <summary>
        /// Called when no output produced a frame for a while. A fullscreen game makes the
        /// duplication go silent without reporting an error, so the duplications are rebuilt
        /// here - cheaply first, with a full device rebuild as the last resort.
        /// </summary>
        private void RefreshIfStalled()
        {
            long now = Environment.TickCount64;
            if (now - _lastFrameTicks < IdleRefreshMs || now - _lastRefreshTicks < IdleRefreshMs)
            {
                return;
            }

            _lastRefreshTicks = now;
            _refreshes++;
            _stalledRefreshes++;
            LastError = null;
            bool hadFrame = _hasFrame;
            _hasFrame = false;

            if (hadFrame && TryRefreshOutputs())
            {
                return;
            }

            if (!TryRecreate())
            {
                LastError = "Desktop duplication stopped delivering frames and could not be rebuilt. Switch to CPU capture if this keeps happening.";
            }
        }

        /// <summary>
        /// Re-creates only the duplications and staging textures, keeping the device and the
        /// outputs. This is what a resolution change or a stuck game output needs.
        /// </summary>
        private bool TryRefreshOutputs()
        {
            if (_device is null || _context is null || _targets.Count == 0)
            {
                return false;
            }

            UnmapAll();

            foreach (OutputTarget target in _targets)
            {
                if (target.Output is null)
                {
                    return false;
                }

                try
                {
                    target.Duplication?.Dispose();
                    target.Duplication = null;
                    target.Staging?.Dispose();
                    target.Staging = null;

                    var desc = target.Output.Description;
                    int x = desc.DesktopCoordinates.Left;
                    int y = desc.DesktopCoordinates.Top;
                    int w = desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left;
                    int h = desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top;
                    if (w <= 0 || h <= 0)
                    {
                        return false;
                    }

                    IDXGIOutputDuplication? duplication = TryDuplicateOutput(_device, target.Output);
                    if (duplication is null)
                    {
                        return false;
                    }

                    target.Duplication = duplication;
                    target.Staging = CreateStaging(_device, w, h);
                    target.X = x;
                    target.Y = y;
                    target.Width = w;
                    target.Height = h;
                }
                catch (Exception ex) when (ex is COMException or SharpGen.Runtime.SharpGenException or InvalidOperationException)
                {
                    return false;
                }
            }

            ApplyBounds();
            LastError = null;
            return true;
        }

        private void UnmapAll()
        {
            foreach (OutputTarget target in _targets)
            {
                if (!target.Mapped)
                {
                    continue;
                }

                target.Mapped = false;
                try
                {
                    _context?.Unmap(target.Staging, 0);
                }
                catch
                {
                }
            }

            _pending.Clear();
        }

        private void ReleaseTargets()
        {
            UnmapAll();
            foreach (OutputTarget target in _targets)
            {
                target.Dispose();
            }

            _targets.Clear();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ReleaseTargets();
            _context?.Dispose();
            _context = null;
            _device?.Dispose();
            _device = null;
            _surfaces = Array.Empty<CapturedSurface>();
        }
    }
}