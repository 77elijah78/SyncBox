using System;
using System.IO;
using System.Runtime.InteropServices;
using SyncBox.Services;
using Xunit;

namespace SyncBox.Tests
{
    public class AudioEqualizerTests
    {
        [Fact]
        public void SilenceProducesZeroBandsAndBlackLeds()
        {
            var equalizer = new AudioEqualizer();
            var settings = FlatSettings();
            var bands = new double[AudioEqualizer.BandCount];
            var peaks = new double[AudioEqualizer.BandCount];

            equalizer.PushSamples(new float[AudioEqualizer.FftSize]);
            equalizer.Analyze(48000, settings, bands, peaks);

            Assert.All(bands, value => Assert.Equal(0.0, value));
            Assert.All(peaks, value => Assert.Equal(0.0, value));

            var leds = new byte[(8 + 6) * 2 * 3];
            Fill(leds, 99);
            equalizer.RenderLeds(8, 6, bands, peaks, settings, ReadOnlySpan<byte>.Empty, leds);

            Assert.All(leds, value => Assert.Equal(0, value));
        }

        [Theory]
        [InlineData(62.0, 1)]
        [InlineData(1000.0, 5)]
        [InlineData(8000.0, 8)]
        public void PureSineWavePeaksInItsMatchingOctaveBand(double frequencyHz, int expectedBandIndex)
        {
            var equalizer = new AudioEqualizer();
            var settings = FlatSettings();
            const int sampleRate = 48000;

            float[] samples = GenerateSine(frequencyHz, 0.5f, sampleRate, AudioEqualizer.FftSize * 2);
            equalizer.PushSamples(samples);

            var bands = new double[AudioEqualizer.BandCount];
            var peaks = new double[AudioEqualizer.BandCount];
            equalizer.Analyze(sampleRate, settings, bands, peaks);

            int strongestBand = IndexOfMax(bands);
            Assert.Equal(expectedBandIndex, strongestBand);
            Assert.True(bands[expectedBandIndex] > 0.2, "Expected significant energy in target band.");
        }

        [Fact]
        public void BandGainBoostAndCutShapeEqualizerOutput()
        {
            const int sampleRate = 48000;
            float[] samples = GenerateSine(250.0, 0.35f, sampleRate, AudioEqualizer.FftSize * 2);

            double cutLevel = MeasureBand(samples, sampleRate, bandIndex: 3, gainDb: -12.0);
            double flatLevel = MeasureBand(samples, sampleRate, bandIndex: 3, gainDb: 0.0);
            double boostLevel = MeasureBand(samples, sampleRate, bandIndex: 3, gainDb: 12.0);

            Assert.True(cutLevel < flatLevel, $"Expected -12 dB ({cutLevel:F3}) < 0 dB ({flatLevel:F3}).");
            Assert.True(boostLevel > flatLevel, $"Expected +12 dB ({boostLevel:F3}) > 0 dB ({flatLevel:F3}).");
        }

        [Theory]
        [InlineData(EqualizerVisualMode.SpectrumBars)]
        [InlineData(EqualizerVisualMode.FrequencyRing)]
        [InlineData(EqualizerVisualMode.BassPulse)]
        [InlineData(EqualizerVisualMode.ScreenAndAudio)]
        public void AllVisualModesRenderSymmetricValidLedFrames(EqualizerVisualMode mode)
        {
            var equalizer = new AudioEqualizer();
            var settings = FlatSettings();
            settings.VisualMode = mode;

            float[] samples = GenerateSine(125.0, 0.6f, 48000, AudioEqualizer.FftSize * 2);
            equalizer.PushSamples(samples);

            var bands = new double[AudioEqualizer.BandCount];
            var peaks = new double[AudioEqualizer.BandCount];
            equalizer.Analyze(48000, settings, bands, peaks);

            const int h = 6;
            const int v = 4;
            int ledCount = (h + v) * 2;
            var screen = new byte[ledCount * 3];
            Fill(screen, 180);

            var leds = new byte[ledCount * 3];
            equalizer.RenderLeds(h, v, bands, peaks, settings, screen, leds);

            Assert.Contains(leds, b => b > 0);

            // Top-left (index 0) and top-right (index h - 1) sit at the same climb height and must match.
            int topRightOffset = (h - 1) * 3;
            Assert.Equal(leds[0], leds[topRightOffset]);
            Assert.Equal(leds[1], leds[topRightOffset + 1]);
            Assert.Equal(leds[2], leds[topRightOffset + 2]);

            var frame = new byte[LedProtocol.FrameSize(ledCount)];
            LedProtocol.WriteFrame(frame, LedFrameKind.Pixels, ledCount, leds);
            Assert.True(LedProtocol.Verify(frame));
        }

        [Theory]
        [InlineData(EqualizerPalette.ClassicVu)]
        [InlineData(EqualizerPalette.Neon)]
        [InlineData(EqualizerPalette.Rainbow)]
        [InlineData(EqualizerPalette.Fire)]
        [InlineData(EqualizerPalette.Ocean)]
        public void AllPalettesProduceBoundedLinearComponents(EqualizerPalette palette)
        {
            for (int step = 0; step <= 10; step++)
            {
                AudioEqualizer.EvaluatePalette(palette, step / 10.0, 0.85, out double r, out double g, out double b);
                Assert.InRange(r, 0.0, 1.0);
                Assert.InRange(g, 0.0, 1.0);
                Assert.InRange(b, 0.0, 1.0);
                Assert.True(r + g + b > 0.01);
            }
        }

        [Fact]
        public void BuiltInPresetsMatchBandCountAndStayWithinLimits()
        {
            Assert.NotEmpty(EqualizerPresets.BuiltIn);
            foreach (EqualizerPresetDefinition preset in EqualizerPresets.BuiltIn)
            {
                Assert.Equal(AudioEqualizer.BandCount, preset.GainsDb.Count);
                Assert.True(EqualizerPresets.TryGetGains(preset.Name, out var resolved));
                Assert.Equal(AudioEqualizer.BandCount, resolved.Count);
                Assert.All(resolved, g => Assert.InRange(g, EqualizerSettings.MinGainDb, EqualizerSettings.MaxGainDb));
            }

            Assert.False(EqualizerPresets.TryGetGains(EqualizerPresets.CustomName, out _));
        }

        private static double MeasureBand(float[] samples, int sampleRate, int bandIndex, double gainDb)
        {
            var equalizer = new AudioEqualizer();
            var settings = FlatSettings();
            settings.SetBandGainDb(bandIndex, gainDb);

            equalizer.PushSamples(samples);
            var bands = new double[AudioEqualizer.BandCount];
            var peaks = new double[AudioEqualizer.BandCount];
            equalizer.Analyze(sampleRate, settings, bands, peaks);
            return bands[bandIndex];
        }

        private static EqualizerSettings FlatSettings() => new()
        {
            Sensitivity = 1.0,
            NoiseGate = 0.01,
            Smoothing = 0.0,
            Brightness = 1.0,
            Gamma = 1.0,
            Palette = EqualizerPalette.Neon,
            VisualMode = EqualizerVisualMode.FrequencyRing
        };

        private static float[] GenerateSine(double frequencyHz, float amplitude, int sampleRate, int count)
        {
            var data = new float[count];
            for (int i = 0; i < count; i++)
            {
                data[i] = (float)(amplitude * Math.Sin((2.0 * Math.PI * frequencyHz * i) / sampleRate));
            }

            return data;
        }

        private static int IndexOfMax(ReadOnlySpan<double> values)
        {
            int best = 0;
            for (int i = 1; i < values.Length; i++)
            {
                if (values[i] > values[best])
                {
                    best = i;
                }
            }

            return best;
        }

        private static void Fill(byte[] data, byte value)
        {
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = value;
            }
        }
    }

    public unsafe class WasapiFormatAndConverterTests
    {
        [Fact]
        public void WaveFormatStructuresMatchNativeMmregLayout()
        {
            Assert.Equal(18, Marshal.SizeOf<WaveFormatEx>());
            Assert.Equal(40, Marshal.SizeOf<WaveFormatExtensible>());
            Assert.Equal(new IntPtr(24), Marshal.OffsetOf<WaveFormatExtensible>(nameof(WaveFormatExtensible.SubFormat)));
        }

        [Fact]
        public void ExtensibleFloatFormatIsParsedCorrectly()
        {
            var ext = new WaveFormatExtensible
            {
                Format = new WaveFormatEx
                {
                    wFormatTag = AudioSampleConverter.WaveFormatExtensibleTag,
                    nChannels = 2,
                    nSamplesPerSec = 48000,
                    nAvgBytesPerSec = 48000 * 8,
                    nBlockAlign = 8,
                    wBitsPerSample = 32,
                    cbSize = 22
                },
                wValidBitsPerSample = 32,
                dwChannelMask = 0x3,
                SubFormat = AudioSampleConverter.SubtypeIeeeFloat
            };

            bool ok = AudioSampleConverter.TryParseWaveFormat(
                (IntPtr)(&ext),
                out int rate,
                out int channels,
                out int frameBytes,
                out AudioSampleEncoding encoding);

            Assert.True(ok);
            Assert.Equal(48000, rate);
            Assert.Equal(2, channels);
            Assert.Equal(8, frameBytes);
            Assert.Equal(AudioSampleEncoding.Float32, encoding);
        }

        [Fact]
        public void StereoFloat32AndPcm16DownmixToExpectedMonoValues()
        {
            float[] stereoFloats = { 0.5f, -0.1f, 1.5f, 1.5f };
            byte[] floatBytes = MemoryMarshal.AsBytes(stereoFloats.AsSpan()).ToArray();
            var mono = new float[2];

            int count = AudioSampleConverter.ConvertToMono(
                floatBytes,
                frameCount: 2,
                channels: 2,
                bytesPerFrame: 8,
                AudioSampleEncoding.Float32,
                silent: false,
                mono);

            Assert.Equal(2, count);
            Assert.Equal(0.2f, mono[0], 3);
            Assert.Equal(1.0f, mono[1], 3);

            short[] stereoPcm16 = { 16384, 16384, -32768, 0 };
            byte[] pcmBytes = MemoryMarshal.AsBytes(stereoPcm16.AsSpan()).ToArray();
            count = AudioSampleConverter.ConvertToMono(
                pcmBytes,
                frameCount: 2,
                channels: 2,
                bytesPerFrame: 4,
                AudioSampleEncoding.Pcm16,
                silent: false,
                mono);

            Assert.Equal(2, count);
            Assert.Equal(0.5f, mono[0], 3);
            Assert.Equal(-0.5f, mono[1], 3);
        }

        [Fact]
        public void SilentBufferFlagZeroesOutputRegardlessOfPayload()
        {
            byte[] garbage = { 0xFF, 0x7F, 0xFF, 0x7F, 0xFF, 0x7F, 0xFF, 0x7F };
            var mono = new float[] { 1.0f, 1.0f };

            int count = AudioSampleConverter.ConvertToMono(
                garbage,
                frameCount: 2,
                channels: 2,
                bytesPerFrame: 4,
                AudioSampleEncoding.Pcm16,
                silent: true,
                mono);

            Assert.Equal(2, count);
            Assert.All(mono, sample => Assert.Equal(0.0f, sample));
        }
    }

    public class EqualizerSettingsPersistenceTests : IDisposable
    {
        private readonly string _path = Path.Combine(
            Path.GetTempPath(),
            "syncbox-eq-tests",
            Guid.NewGuid().ToString("N"),
            "settings.json");

        [Fact]
        public void RoundTripAndClampingPreserveEqualizerConfiguration()
        {
            var service = new SettingsService(_path);
            var settings = new AppSettings
            {
                UseMusicMode = true,
                UseMicrophone = true,
                EqualizerMode = EqualizerVisualMode.BassPulse,
                EqualizerPalette = EqualizerPalette.Fire,
                EqualizerPreset = "Bass Boost",
                AudioSensitivity = 99.0,
                AudioNoiseGate = -5.0,
                AudioSmoothing = 4.0,
                EqualizerBandGains = new double[] { 20.0, -30.0, 4.5 }
            };

            Assert.True(service.TrySave(settings));
            AppSettings loaded = service.Load();

            Assert.True(loaded.UseMusicMode);
            Assert.True(loaded.UseMicrophone);
            Assert.Equal(EqualizerVisualMode.BassPulse, loaded.EqualizerMode);
            Assert.Equal(EqualizerPalette.Fire, loaded.EqualizerPalette);
            Assert.Equal("Bass Boost", loaded.EqualizerPreset);
            Assert.Equal(4.0, loaded.AudioSensitivity);
            Assert.Equal(0.0, loaded.AudioNoiseGate);
            Assert.Equal(0.95, loaded.AudioSmoothing);
            Assert.Equal(AudioEqualizer.BandCount, loaded.EqualizerBandGains.Length);
            Assert.Equal(12.0, loaded.EqualizerBandGains[0]);
            Assert.Equal(-12.0, loaded.EqualizerBandGains[1]);
            Assert.Equal(4.5, loaded.EqualizerBandGains[2]);
            Assert.Equal(0.0, loaded.EqualizerBandGains[9]);
        }

        public void Dispose()
        {
            string? directory = Path.GetDirectoryName(_path);
            if (directory is not null && Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
