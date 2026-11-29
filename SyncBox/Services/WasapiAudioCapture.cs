using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace SyncBox.Services
{
    public enum AudioCaptureKind
    {
        SystemLoopback = 0,
        Microphone = 1
    }

    public enum AudioSampleEncoding
    {
        Float32 = 0,
        Pcm16 = 1,
        Pcm24 = 2,
        Pcm32 = 3
    }

    public interface IAudioSource : IDisposable
    {
        string Name { get; }

        AudioCaptureKind Kind { get; }

        int SampleRate { get; }

        int Channels { get; }

        string? LastError { get; }

        int ReadSamples(Span<float> destination);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WaveFormatExtensible
    {
        public WaveFormatEx Format;
        public ushort wValidBitsPerSample;
        public uint dwChannelMask;
        public Guid SubFormat;
    }

    public static class AudioSampleConverter
    {
        public const ushort WaveFormatPcm = 0x0001;
        public const ushort WaveFormatIeeeFloat = 0x0003;
        public const ushort WaveFormatExtensibleTag = 0xFFFE;

        public static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00AA00389B71");
        public static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");

        public static unsafe bool TryParseWaveFormat(
            IntPtr formatPtr,
            out int sampleRate,
            out int channels,
            out int bytesPerFrame,
            out AudioSampleEncoding encoding)
        {
            sampleRate = 48000;
            channels = 2;
            bytesPerFrame = 8;
            encoding = AudioSampleEncoding.Float32;

            if (formatPtr == IntPtr.Zero)
            {
                return false;
            }

            WaveFormatEx fmt = *(WaveFormatEx*)formatPtr;
            if (fmt.nChannels == 0 || fmt.nSamplesPerSec < 8000 || fmt.nSamplesPerSec > 384000)
            {
                return false;
            }

            ushort tag = fmt.wFormatTag;
            Guid subFormat = Guid.Empty;

            if (tag == WaveFormatExtensibleTag)
            {
                if (fmt.cbSize < 22)
                {
                    return false;
                }

                WaveFormatExtensible ext = *(WaveFormatExtensible*)formatPtr;
                subFormat = ext.SubFormat;
            }

            bool isFloat = tag == WaveFormatIeeeFloat
                || (tag == WaveFormatExtensibleTag && subFormat == SubtypeIeeeFloat);
            bool isPcm = tag == WaveFormatPcm
                || (tag == WaveFormatExtensibleTag && subFormat == SubtypePcm);

            if (isFloat && fmt.wBitsPerSample == 32)
            {
                encoding = AudioSampleEncoding.Float32;
            }
            else if (isPcm && fmt.wBitsPerSample == 16)
            {
                encoding = AudioSampleEncoding.Pcm16;
            }
            else if (isPcm && fmt.wBitsPerSample == 24)
            {
                encoding = AudioSampleEncoding.Pcm24;
            }
            else if (isPcm && fmt.wBitsPerSample == 32)
            {
                encoding = AudioSampleEncoding.Pcm32;
            }
            else
            {
                return false;
            }

            int expectedBytesPerSample = fmt.wBitsPerSample / 8;
            int minFrameBytes = fmt.nChannels * expectedBytesPerSample;
            sampleRate = (int)fmt.nSamplesPerSec;
            channels = fmt.nChannels;
            bytesPerFrame = Math.Max(minFrameBytes, (int)fmt.nBlockAlign);
            return true;
        }

        public static unsafe int ConvertToMono(
            ReadOnlySpan<byte> source,
            int frameCount,
            int channels,
            int bytesPerFrame,
            AudioSampleEncoding encoding,
            bool silent,
            Span<float> destination)
        {
            if (frameCount <= 0 || channels <= 0 || bytesPerFrame <= 0 || destination.Length == 0)
            {
                return 0;
            }

            int maxBySource = silent ? frameCount : source.Length / bytesPerFrame;
            int count = Math.Min(Math.Min(frameCount, maxBySource), destination.Length);
            if (count <= 0)
            {
                return 0;
            }

            if (silent)
            {
                destination.Slice(0, count).Clear();
                return count;
            }

            fixed (byte* ptr = source)
            {
                return ConvertToMono(ptr, count, channels, bytesPerFrame, encoding, silent: false, destination);
            }
        }

        public static unsafe int ConvertToMono(
            byte* source,
            int frameCount,
            int channels,
            int bytesPerFrame,
            AudioSampleEncoding encoding,
            bool silent,
            Span<float> destination)
        {
            if (frameCount <= 0 || channels <= 0 || bytesPerFrame <= 0 || destination.Length == 0)
            {
                return 0;
            }

            int count = Math.Min(frameCount, destination.Length);
            if (silent || source == null)
            {
                destination.Slice(0, count).Clear();
                return count;
            }

            // Mix at most the front stereo pair (or all channels when mono/stereo) so 5.1/7.1 empty LFE/rear channels don't dilute level.
            int mixChannels = Math.Min(channels, 2);
            float invChannels = 1.0f / mixChannels;

            for (int f = 0; f < count; f++)
            {
                byte* framePtr = source + ((long)f * bytesPerFrame);
                float sum = 0.0f;

                switch (encoding)
                {
                    case AudioSampleEncoding.Float32:
                    {
                        float* samples = (float*)framePtr;
                        for (int c = 0; c < mixChannels; c++)
                        {
                            float v = samples[c];
                            if (float.IsFinite(v))
                            {
                                sum += v;
                            }
                        }

                        break;
                    }

                    case AudioSampleEncoding.Pcm16:
                    {
                        short* samples = (short*)framePtr;
                        for (int c = 0; c < mixChannels; c++)
                        {
                            sum += samples[c] / 32768.0f;
                        }

                        break;
                    }

                    case AudioSampleEncoding.Pcm24:
                    {
                        for (int c = 0; c < mixChannels; c++)
                        {
                            byte* p = framePtr + (c * 3);
                            int s24 = p[0] | (p[1] << 8) | ((sbyte)p[2] << 16);
                            sum += s24 / 8388608.0f;
                        }

                        break;
                    }

                    case AudioSampleEncoding.Pcm32:
                    {
                        int* samples = (int*)framePtr;
                        for (int c = 0; c < mixChannels; c++)
                        {
                            sum += (float)(samples[c] / 2147483648.0);
                        }

                        break;
                    }
                }

                destination[f] = Math.Clamp(sum * invChannels, -1.0f, 1.0f);
            }

            return count;
        }
    }

    public sealed unsafe class WasapiAudioCapture : IAudioSource
    {
        private const uint CoInitMultiThreaded = 0x0;
        private const uint ClsCtxAll = 0x17;
        private const uint StgmRead = 0x0;
        private const int AudclntShareModeShared = 0;
        private const uint AudclntStreamFlagsLoopback = 0x00020000;
        private const uint AudclntBufferFlagsSilent = 0x00000002;
        private const long BufferDurationHns = 1_000_000; // 100 ms
        private const int RingCapacity = 16384;
        private const int PollIntervalMs = 6;
        private const long SilenceFallbackThresholdMs = 28;

        private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IidMmDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        private static readonly Guid IidAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
        private static readonly PropertyKey PkeyDeviceFriendlyName = new(
            new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
            14);

        private readonly object _ringLock = new();
        private readonly float[] _ring = new float[RingCapacity];
        private readonly ManualResetEventSlim _stopEvent = new(false);
        private readonly ManualResetEventSlim _readyEvent = new(false);
        private readonly Thread _thread;

        private int _ringRead;
        private int _ringCount;
        private Exception? _startupError;
        private bool _disposed;

        public WasapiAudioCapture(AudioCaptureKind kind = AudioCaptureKind.SystemLoopback)
        {
            Kind = kind;
            Name = kind == AudioCaptureKind.Microphone ? "Microphone" : "System Audio";

            _thread = new Thread(CaptureThreadMain)
            {
                IsBackground = true,
                Name = "SyncBox WASAPI Capture"
            };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();

            if (!_readyEvent.Wait(TimeSpan.FromSeconds(5)))
            {
                _stopEvent.Set();
                throw new InvalidOperationException("Timed out while opening the Windows audio device.");
            }

            if (_startupError is not null)
            {
                Dispose();
                throw new InvalidOperationException(_startupError.Message, _startupError);
            }
        }

        public string Name { get; private set; }

        public AudioCaptureKind Kind { get; }

        public int SampleRate { get; private set; } = 48000;

        public int Channels { get; private set; } = 2;

        public string? LastError { get; private set; }

        public int ReadSamples(Span<float> destination)
        {
            if (destination.Length == 0 || _disposed)
            {
                return 0;
            }

            lock (_ringLock)
            {
                int toRead = Math.Min(_ringCount, destination.Length);
                int copied = 0;

                while (copied < toRead)
                {
                    int contiguous = Math.Min(toRead - copied, RingCapacity - _ringRead);
                    _ring.AsSpan(_ringRead, contiguous).CopyTo(destination.Slice(copied, contiguous));
                    _ringRead = (_ringRead + contiguous) % RingCapacity;
                    copied += contiguous;
                }

                _ringCount -= toRead;
                return toRead;
            }
        }

        private void WriteSamples(ReadOnlySpan<float> samples)
        {
            if (samples.Length == 0)
            {
                return;
            }

            lock (_ringLock)
            {
                if (samples.Length >= RingCapacity)
                {
                    samples.Slice(samples.Length - RingCapacity, RingCapacity).CopyTo(_ring);
                    _ringRead = 0;
                    _ringCount = RingCapacity;
                    return;
                }

                int writeIndex = (_ringRead + _ringCount) % RingCapacity;
                int remaining = samples.Length;
                int offset = 0;

                while (remaining > 0)
                {
                    int chunk = Math.Min(remaining, RingCapacity - writeIndex);
                    samples.Slice(offset, chunk).CopyTo(_ring.AsSpan(writeIndex, chunk));
                    writeIndex = (writeIndex + chunk) % RingCapacity;
                    offset += chunk;
                    remaining -= chunk;
                }

                int overflow = (_ringCount + samples.Length) - RingCapacity;
                if (overflow > 0)
                {
                    _ringRead = (_ringRead + overflow) % RingCapacity;
                    _ringCount = RingCapacity;
                }
                else
                {
                    _ringCount += samples.Length;
                }
            }
        }

        private void CaptureThreadMain()
        {
            int coHr = CoInitializeEx(IntPtr.Zero, CoInitMultiThreaded);
            bool coInitialized = coHr >= 0;

            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioClient? audioClient = null;
            IAudioCaptureClient? captureClient = null;
            IntPtr mixFormatPtr = IntPtr.Zero;
            bool started = false;

            try
            {
                Guid clsid = ClsidMmDeviceEnumerator;
                Guid iidEnum = IidMmDeviceEnumerator;
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, ClsCtxAll, ref iidEnum, out object? enumObj);
                if (hr < 0 || enumObj is null)
                {
                    throw new InvalidOperationException($"Windows Core Audio is unavailable (0x{hr:X8}).");
                }

                enumerator = (IMMDeviceEnumerator)enumObj;
                EDataFlow flow = Kind == AudioCaptureKind.Microphone ? EDataFlow.eCapture : EDataFlow.eRender;

                hr = enumerator.GetDefaultAudioEndpoint(flow, ERole.eMultimedia, out device);
                if (hr < 0 || device is null)
                {
                    hr = enumerator.GetDefaultAudioEndpoint(flow, ERole.eConsole, out device);
                }

                if (hr < 0 || device is null)
                {
                    string target = Kind == AudioCaptureKind.Microphone ? "microphone" : "playback device";
                    throw new InvalidOperationException($"No active default {target} was found.");
                }

                string friendly = TryReadFriendlyName(device);
                string prefix = Kind == AudioCaptureKind.Microphone ? "Mic" : "Loopback";
                Name = string.IsNullOrWhiteSpace(friendly) ? prefix : $"{prefix}: {friendly}";

                Guid iidClient = IidAudioClient;
                hr = device.Activate(ref iidClient, ClsCtxAll, IntPtr.Zero, out object? clientObj);
                if (hr < 0 || clientObj is null)
                {
                    throw new InvalidOperationException($"Could not activate WASAPI audio client (0x{hr:X8}).");
                }

                audioClient = (IAudioClient)clientObj;
                hr = audioClient.GetMixFormat(out mixFormatPtr);
                if (hr < 0 || mixFormatPtr == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"Could not query audio device mix format (0x{hr:X8}).");
                }

                if (!AudioSampleConverter.TryParseWaveFormat(
                    mixFormatPtr,
                    out int sampleRate,
                    out int channels,
                    out int bytesPerFrame,
                    out AudioSampleEncoding encoding))
                {
                    throw new InvalidOperationException("The audio endpoint uses an unsupported sample format.");
                }

                SampleRate = sampleRate;
                Channels = channels;

                uint streamFlags = Kind == AudioCaptureKind.SystemLoopback ? AudclntStreamFlagsLoopback : 0u;
                hr = audioClient.Initialize(
                    AudclntShareModeShared,
                    streamFlags,
                    BufferDurationHns,
                    0,
                    mixFormatPtr,
                    IntPtr.Zero);

                if (hr < 0)
                {
                    throw new InvalidOperationException($"Could not initialize WASAPI stream (0x{hr:X8}).");
                }

                Guid iidCapture = IidAudioCaptureClient;
                hr = audioClient.GetService(ref iidCapture, out object? captureObj);
                if (hr < 0 || captureObj is null)
                {
                    throw new InvalidOperationException($"Could not open WASAPI capture service (0x{hr:X8}).");
                }

                captureClient = (IAudioCaptureClient)captureObj;
                hr = audioClient.Start();
                if (hr < 0)
                {
                    throw new InvalidOperationException($"Could not start audio capture (0x{hr:X8}).");
                }

                started = true;
                _readyEvent.Set();

                var scratch = new float[4096];
                var silence = new float[Math.Clamp(sampleRate / 100, 128, 1024)];
                var clock = Stopwatch.StartNew();
                long lastPacketMs = clock.ElapsedMilliseconds;

                while (!_stopEvent.Wait(PollIntervalMs))
                {
                    int packetHr = captureClient.GetNextPacketSize(out uint packetSize);
                    if (packetHr < 0)
                    {
                        LastError = $"Audio stream interrupted (0x{packetHr:X8}).";
                        break;
                    }

                    bool receivedAny = false;
                    while (packetSize > 0)
                    {
                        int bufHr = captureClient.GetBuffer(
                            out IntPtr dataPtr,
                            out uint numFrames,
                            out uint flags,
                            out _,
                            out _);

                        if (bufHr < 0)
                        {
                            break;
                        }

                        try
                        {
                            if (numFrames > 0)
                            {
                                receivedAny = true;
                                bool isSilent = (flags & AudclntBufferFlagsSilent) != 0;
                                int remainingFrames = (int)numFrames;
                                byte* cursor = (byte*)dataPtr;

                                while (remainingFrames > 0)
                                {
                                    int batch = Math.Min(remainingFrames, scratch.Length);
                                    int written = AudioSampleConverter.ConvertToMono(
                                        cursor,
                                        batch,
                                        channels,
                                        bytesPerFrame,
                                        encoding,
                                        isSilent,
                                        scratch);

                                    if (written > 0)
                                    {
                                        WriteSamples(scratch.AsSpan(0, written));
                                    }

                                    cursor += (long)batch * bytesPerFrame;
                                    remainingFrames -= batch;
                                }
                            }
                        }
                        finally
                        {
                            captureClient.ReleaseBuffer(numFrames);
                        }

                        if (captureClient.GetNextPacketSize(out packetSize) < 0)
                        {
                            break;
                        }
                    }

                    long nowMs = clock.ElapsedMilliseconds;
                    if (receivedAny)
                    {
                        lastPacketMs = nowMs;
                    }
                    else if (nowMs - lastPacketMs >= SilenceFallbackThresholdMs)
                    {
                        // WASAPI loopback stops delivering packets when all apps pause playback;
                        // feed zero frames so the FFT window clears and bars decay naturally.
                        WriteSamples(silence);
                        lastPacketMs = nowMs - (SilenceFallbackThresholdMs - PollIntervalMs);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!started)
                {
                    _startupError = ex;
                    if (!_disposed)
                    {
                        try
                        {
                            _readyEvent.Set();
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    }
                }
                else
                {
                    LastError = ex.Message;
                }
            }
            finally
            {
                if (started && audioClient is not null)
                {
                    try
                    {
                        audioClient.Stop();
                    }
                    catch
                    {
                    }
                }

                if (mixFormatPtr != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(mixFormatPtr);
                }

                ReleaseCom(captureClient);
                ReleaseCom(audioClient);
                ReleaseCom(device);
                ReleaseCom(enumerator);

                if (coInitialized)
                {
                    CoUninitialize();
                }
            }
        }

        private static string TryReadFriendlyName(IMMDevice device)
        {
            IPropertyStore? store = null;
            try
            {
                if (device.OpenPropertyStore(StgmRead, out store) < 0 || store is null)
                {
                    return string.Empty;
                }

                PropertyKey key = PkeyDeviceFriendlyName;
                if (store.GetValue(ref key, out PropVariant value) < 0)
                {
                    return string.Empty;
                }

                try
                {
                    if (value.vt == 31 && value.pointerValue != IntPtr.Zero)
                    {
                        return Marshal.PtrToStringUni(value.pointerValue)?.Trim() ?? string.Empty;
                    }
                }
                finally
                {
                    PropVariantClear(ref value);
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(store);
            }

            return string.Empty;
        }

        private static void ReleaseCom(object? instance)
        {
            if (instance is not null && Marshal.IsComObject(instance))
            {
                try
                {
                    Marshal.ReleaseComObject(instance);
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stopEvent.Set();

            try
            {
                if (_thread.IsAlive && Thread.CurrentThread != _thread)
                {
                    _thread.Join(TimeSpan.FromMilliseconds(1500));
                }
            }
            catch
            {
            }

            if (!_thread.IsAlive)
            {
                _stopEvent.Dispose();
                _readyEvent.Dispose();
            }
        }

        private enum EDataFlow
        {
            eRender = 0,
            eCapture = 1,
            eAll = 2
        }

        private enum ERole
        {
            eConsole = 0,
            eMultimedia = 1,
            eCommunications = 2
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid fmtid;
            public uint pid;

            public PropertyKey(Guid fmtid, uint pid)
            {
                this.fmtid = fmtid;
                this.pid = pid;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr pointerValue;
            public ulong padding;
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void CoUninitialize();

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoCreateInstance(
            ref Guid rclsid,
            IntPtr pUnkOuter,
            uint dwClsContext,
            ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int PropVariantClear(ref PropVariant pvar);

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IntPtr ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? ppEndpoint);

            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);

            [PreserveSig]
            int RegisterEndpointNotificationCallback(IntPtr pClient);

            [PreserveSig]
            int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(
                ref Guid iid,
                uint dwClsCtx,
                IntPtr pActivationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);

            [PreserveSig]
            int OpenPropertyStore(uint stgmAccess, out IPropertyStore? ppProperties);

            [PreserveSig]
            int GetId(out IntPtr ppstrId);

            [PreserveSig]
            int GetState(out uint pdwState);
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig]
            int GetCount(out uint cProps);

            [PreserveSig]
            int GetAt(uint iProp, out PropertyKey pkey);

            [PreserveSig]
            int GetValue(ref PropertyKey key, out PropVariant pv);

            [PreserveSig]
            int SetValue(ref PropertyKey key, ref PropVariant propvar);

            [PreserveSig]
            int Commit();
        }

        [ComImport]
        [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig]
            int Initialize(
                int shareMode,
                uint streamFlags,
                long hnsBufferDuration,
                long hnsPeriodicity,
                IntPtr pFormat,
                IntPtr audioSessionGuid);

            [PreserveSig]
            int GetBufferSize(out uint pNumBufferFrames);

            [PreserveSig]
            int GetStreamLatency(out long phnsLatency);

            [PreserveSig]
            int GetCurrentPadding(out uint pNumPaddingFrames);

            [PreserveSig]
            int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);

            [PreserveSig]
            int GetMixFormat(out IntPtr ppDeviceFormat);

            [PreserveSig]
            int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);

            [PreserveSig]
            int Start();

            [PreserveSig]
            int Stop();

            [PreserveSig]
            int Reset();

            [PreserveSig]
            int SetEventHandle(IntPtr eventHandle);

            [PreserveSig]
            int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);
        }

        [ComImport]
        [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig]
            int GetBuffer(
                out IntPtr ppData,
                out uint pNumFramesToRead,
                out uint pdwFlags,
                out ulong pu64DevicePosition,
                out ulong pu64QPCPosition);

            [PreserveSig]
            int ReleaseBuffer(uint numFramesRead);

            [PreserveSig]
            int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }
    }
}
