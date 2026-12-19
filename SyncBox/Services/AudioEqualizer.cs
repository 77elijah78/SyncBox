using System;
using System.Collections.Generic;
using System.Threading;

namespace SyncBox.Services
{
    public enum EqualizerVisualMode
    {
        SpectrumBars = 0,
        FrequencyRing = 1,
        BassPulse = 2,
        ScreenAndAudio = 3
    }

    public enum EqualizerPalette
    {
        ClassicVu = 0,
        Neon = 1,
        Rainbow = 2,
        Fire = 3,
        Ocean = 4
    }

    public readonly struct EqualizerBandSpec
    {
        public EqualizerBandSpec(int index, string label, string description, double lowHz, double highHz)
        {
            Index = index;
            Label = label;
            Description = description;
            LowHz = lowHz;
            HighHz = highHz;
        }

        public int Index { get; }

        public string Label { get; }

        public string Description { get; }

        public double LowHz { get; }

        public double HighHz { get; }
    }

    public sealed class EqualizerPresetDefinition
    {
        public EqualizerPresetDefinition(string name, double[] gainsDb)
        {
            Name = name;
            GainsDb = gainsDb;
        }

        public string Name { get; }

        public IReadOnlyList<double> GainsDb { get; }
    }

    public static class EqualizerPresets
    {
        public const string CustomName = "Custom";
        public const string FlatName = "Flat";

        public static IReadOnlyList<EqualizerPresetDefinition> BuiltIn { get; } = new[]
        {
            new EqualizerPresetDefinition(FlatName, new double[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }),
            new EqualizerPresetDefinition("Bass Boost", new double[] { 9, 8, 6, 3, 0, -1, -1, 0, 1, 1 }),
            new EqualizerPresetDefinition("Electronic", new double[] { 8, 7, 3, 0, -2, 0, 2, 5, 7, 8 }),
            new EqualizerPresetDefinition("Rock", new double[] { 6, 5, 3, -1, -2, 1, 4, 6, 6, 5 }),
            new EqualizerPresetDefinition("Vocal", new double[] { -2, -1, 1, 4, 6, 6, 4, 2, 1, 0 }),
            new EqualizerPresetDefinition("Treble Boost", new double[] { -2, -2, -1, 0, 1, 3, 5, 7, 9, 10 }),
            new EqualizerPresetDefinition("V-Shape", new double[] { 7, 6, 3, -2, -4, -3, 1, 4, 7, 8 })
        };

        public static IReadOnlyList<string> AllNames { get; } = new[]
        {
            FlatName,
            "Bass Boost",
            "Electronic",
            "Rock",
            "Vocal",
            "Treble Boost",
            "V-Shape",
            CustomName
        };

        public static bool TryGetGains(string? presetName, out IReadOnlyList<double> gainsDb)
        {
            if (!string.IsNullOrWhiteSpace(presetName))
            {
                foreach (EqualizerPresetDefinition preset in BuiltIn)
                {
                    if (string.Equals(preset.Name, presetName.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        gainsDb = preset.GainsDb;
                        return true;
                    }
                }
            }

            gainsDb = Array.Empty<double>();
            return false;
        }
    }

    public sealed class EqualizerSettings
    {
        public const double MinGainDb = -12.0;
        public const double MaxGainDb = 12.0;

        private readonly double[] _bandGainsDb = new double[AudioEqualizer.BandCount];

        public EqualizerVisualMode VisualMode { get; set; } = EqualizerVisualMode.SpectrumBars;

        public EqualizerPalette Palette { get; set; } = EqualizerPalette.Neon;

        public double Sensitivity { get; set; } = 1.2;

        public double NoiseGate { get; set; } = 0.03;

        public double Smoothing { get; set; } = 0.65;

        public double Brightness { get; set; } = 0.85;

        public double Gamma { get; set; } = 1.0;

        public ReadOnlySpan<double> BandGainsDb => _bandGainsDb;

        public double GetBandGainDb(int index) =>
            (uint)index < AudioEqualizer.BandCount ? _bandGainsDb[index] : 0.0;

        public void SetBandGainDb(int index, double gainDb)
        {
            if ((uint)index < AudioEqualizer.BandCount)
            {
                double safe = double.IsFinite(gainDb) ? gainDb : 0.0;
                _bandGainsDb[index] = Math.Clamp(safe, MinGainDb, MaxGainDb);
            }
        }

        public void SetAllBandGains(ReadOnlySpan<double> gainsDb)
        {
            int count = Math.Min(AudioEqualizer.BandCount, gainsDb.Length);
            for (int i = 0; i < count; i++)
            {
                SetBandGainDb(i, gainsDb[i]);
            }

            for (int i = count; i < AudioEqualizer.BandCount; i++)
            {
                _bandGainsDb[i] = 0.0;
            }
        }

        public double[] ExportBandGains()
        {
            var copy = new double[AudioEqualizer.BandCount];
            Array.Copy(_bandGainsDb, copy, AudioEqualizer.BandCount);
            return copy;
        }

        public EqualizerSettings Clone()
        {
            var clone = new EqualizerSettings();
            clone.CopyFrom(this);
            return clone;
        }

        public void CopyFrom(EqualizerSettings other)
        {
            VisualMode = other.VisualMode;
            Palette = other.Palette;
            Sensitivity = other.Sensitivity;
            NoiseGate = other.NoiseGate;
            Smoothing = other.Smoothing;
            Brightness = other.Brightness;
            Gamma = other.Gamma;
            Array.Copy(other._bandGainsDb, _bandGainsDb, AudioEqualizer.BandCount);
        }
    }

    public sealed class AudioEqualizer
    {
        public const int BandCount = 10;
        public const int FftSize = 2048;
        private const int FftBits = 11;
        private const int PeakHoldFrames = 10;

        public static IReadOnlyList<EqualizerBandSpec> Bands { get; } = new[]
        {
            new EqualizerBandSpec(0, "32", "32 Hz — Sub-bass", 20.0, 45.0),
            new EqualizerBandSpec(1, "64", "64 Hz — Deep bass", 45.0, 90.0),
            new EqualizerBandSpec(2, "125", "125 Hz — Upper bass", 90.0, 180.0),
            new EqualizerBandSpec(3, "250", "250 Hz — Low-mid", 180.0, 355.0),
            new EqualizerBandSpec(4, "500", "500 Hz — Midrange", 355.0, 710.0),
            new EqualizerBandSpec(5, "1k", "1 kHz — Vocals", 710.0, 1400.0),
            new EqualizerBandSpec(6, "2k", "2 kHz — Upper-mid", 1400.0, 2800.0),
            new EqualizerBandSpec(7, "4k", "4 kHz — Presence", 2800.0, 5600.0),
            new EqualizerBandSpec(8, "8k", "8 kHz — Brilliance", 5600.0, 11200.0),
            new EqualizerBandSpec(9, "16k", "16 kHz — Air", 11200.0, 20000.0)
        };

        private static readonly double[] HannWindow = BuildHannWindow();
        private static readonly int[] BitReversed = BuildBitReversalTable();
        private static readonly double[] SrgbToLinearLut = BuildSrgbToLinearLut();

        private readonly object _sampleLock = new();
        private readonly float[] _ringBuffer = new float[FftSize];
        private readonly double[] _fftReal = new double[FftSize];
        private readonly double[] _fftImag = new double[FftSize];
        private readonly double[] _magnitudes = new double[FftSize / 2];
        private readonly double[] _smoothedBands = new double[BandCount];
        private readonly double[] _peakBands = new double[BandCount];
        private readonly int[] _peakHoldCounters = new int[BandCount];

        private int _writeIndex;
        private int _resetRequested;
        private double _rollingReference = 0.16;
        private double _overallSmoothed;
        private double _overallPeak;
        private int _overallPeakHold;
        private double _wavePhase;
        private double _bassEnvelope;

        public void PushSamples(ReadOnlySpan<float> monoSamples)
        {
            if (monoSamples.Length == 0)
            {
                return;
            }

            lock (_sampleLock)
            {
                if (monoSamples.Length >= FftSize)
                {
                    ReadOnlySpan<float> tail = monoSamples.Slice(monoSamples.Length - FftSize, FftSize);
                    tail.CopyTo(_ringBuffer);
                    _writeIndex = 0;
                    return;
                }

                int remaining = monoSamples.Length;
                int sourceOffset = 0;
                while (remaining > 0)
                {
                    int chunk = Math.Min(remaining, FftSize - _writeIndex);
                    monoSamples.Slice(sourceOffset, chunk).CopyTo(_ringBuffer.AsSpan(_writeIndex, chunk));
                    _writeIndex = (_writeIndex + chunk) % FftSize;
                    sourceOffset += chunk;
                    remaining -= chunk;
                }
            }
        }

        public void Reset()
        {
            lock (_sampleLock)
            {
                Array.Clear(_ringBuffer);
                _writeIndex = 0;
            }

            ClearState();
        }

        public void RequestReset() => Interlocked.Exchange(ref _resetRequested, 1);

        public void Analyze(int sampleRate, EqualizerSettings settings, Span<double> bandLevels, Span<double> peakLevels)
        {
            if (bandLevels.Length < BandCount)
            {
                throw new ArgumentException($"Expected at least {BandCount} band elements.", nameof(bandLevels));
            }

            if (peakLevels.Length < BandCount)
            {
                throw new ArgumentException($"Expected at least {BandCount} peak elements.", nameof(peakLevels));
            }

            if (Interlocked.Exchange(ref _resetRequested, 0) == 1)
            {
                Reset();
            }

            int safeSampleRate = Math.Clamp(sampleRate <= 0 ? 48000 : sampleRate, 8000, 192000);
            double rms = CopyWindowedSamples();

            double decay = Math.Clamp(settings.Smoothing, 0.0, 0.95);
            double sensitivity = Math.Clamp(settings.Sensitivity, 0.2, 4.0);
            double gate = Math.Clamp(settings.NoiseGate, 0.0, 0.25);

            // Fast exit for near-total silence so noise floors decay cleanly to black.
            if (rms < 0.00015)
            {
                _rollingReference = Math.Max(0.10, _rollingReference * 0.992);
                ApplyBandSmoothing(ReadOnlySpan<double>.Empty, decay, bandLevels, peakLevels);
                UpdateOverallEnvelope(bandLevels, decay);
                return;
            }

            ExecuteFft();

            int nyquistBins = FftSize / 2;
            const double scale = 4.0 / FftSize;
            double framePeakMag = 0.0;

            for (int bin = 1; bin < nyquistBins; bin++)
            {
                double re = _fftReal[bin];
                double im = _fftImag[bin];
                double mag = Math.Sqrt((re * re) + (im * im)) * scale;
                _magnitudes[bin] = mag;
                if (mag > framePeakMag)
                {
                    framePeakMag = mag;
                }
            }

            // Gentle adaptive reference keeps low-volume listening lively without amplifying silence.
            if (framePeakMag > _rollingReference)
            {
                _rollingReference = (_rollingReference * 0.65) + (framePeakMag * 0.35);
            }
            else
            {
                _rollingReference = Math.Max(0.08, (_rollingReference * 0.992) + (framePeakMag * 0.008));
            }

            double normFactor = 0.22 / Math.Clamp(_rollingReference, 0.08, 0.75);
            normFactor = Math.Clamp(normFactor, 0.35, 2.6);

            Span<double> targets = stackalloc double[BandCount];
            double binHz = (double)safeSampleRate / FftSize;
            int previousHighBin = 0;

            for (int b = 0; b < BandCount; b++)
            {
                EqualizerBandSpec spec = Bands[b];
                int lowBin = Math.Max(previousHighBin + 1, (int)Math.Round(spec.LowHz / binHz));
                int highBin = Math.Max(lowBin, (int)Math.Floor(spec.HighHz / binHz));

                lowBin = Math.Clamp(lowBin, 1, nyquistBins - 1);
                highBin = Math.Clamp(highBin, lowBin, nyquistBins - 1);
                previousHighBin = Math.Min(nyquistBins - 2, highBin);

                double sumSq = 0.0;
                double maxBin = 0.0;
                int count = 0;

                for (int bin = lowBin; bin <= highBin; bin++)
                {
                    double m = _magnitudes[bin];
                    sumSq += m * m;
                    if (m > maxBin)
                    {
                        maxBin = m;
                    }

                    count++;
                }

                double bandRms = count > 0 ? Math.Sqrt(sumSq / count) : 0.0;
                double raw = (0.68 * maxBin) + (0.32 * bandRms);

                // Compensate for the natural 1/f spectral slope of music toward higher octaves.
                double tilt = 1.0 + (b * 0.16);
                double gainDb = settings.GetBandGainDb(b);
                double eqLinear = Math.Pow(10.0, gainDb / 20.0);

                double scaled = raw * tilt * normFactor * sensitivity * eqLinear * 1.85;
                double gated = scaled <= gate
                    ? 0.0
                    : (scaled - gate) / Math.Max(0.05, 1.0 - gate);

                // Perceptual soft-knee curve keeps dynamics punchy without flat-topping early.
                double shaped = gated <= 0.0 ? 0.0 : 1.0 - Math.Exp(-1.55 * gated);
                targets[b] = Math.Clamp(shaped, 0.0, 1.0);
            }

            ApplyBandSmoothing(targets, decay, bandLevels, peakLevels);
            UpdateOverallEnvelope(bandLevels, decay);
        }

        public void RenderLeds(
            int horizontal,
            int vertical,
            ReadOnlySpan<double> bandLevels,
            ReadOnlySpan<double> peakLevels,
            EqualizerSettings settings,
            ReadOnlySpan<byte> screenPixels,
            Span<byte> destination)
        {
            int h = LedLimits.Clamp(horizontal);
            int v = LedLimits.Clamp(vertical);
            int total = (h + v) * 2;

            if (destination.Length < total * 3)
            {
                throw new ArgumentException($"Destination needs {total * 3} bytes, got {destination.Length}.", nameof(destination));
            }

            if (bandLevels.Length < BandCount)
            {
                throw new ArgumentException($"Expected {BandCount} band levels.", nameof(bandLevels));
            }

            double brightness = Math.Clamp(settings.Brightness, 0.0, 1.0);
            double gamma = Math.Clamp(settings.Gamma, 0.2, 5.0);
            double half = h + v;
            double bottomCenter = h + v + (h * 0.5);

            double bass = (bandLevels[0] + bandLevels[1] + (bandLevels[2] * 0.6)) / 2.6;
            double mids = (bandLevels[3] + bandLevels[4] + bandLevels[5] + bandLevels[6]) * 0.25;
            double highs = (bandLevels[7] + bandLevels[8] + bandLevels[9]) / 3.0;

            bool useScreenColors = settings.VisualMode == EqualizerVisualMode.ScreenAndAudio
                && screenPixels.Length >= total * 3;

            EqualizerVisualMode effectiveMode = settings.VisualMode == EqualizerVisualMode.ScreenAndAudio && !useScreenColors
                ? EqualizerVisualMode.FrequencyRing
                : settings.VisualMode;

            for (int i = 0; i < total; i++)
            {
                double ledPos = i + 0.5;
                double delta = Math.Abs(ledPos - bottomCenter);
                double distFromBottom = Math.Min(delta, total - delta);
                double climb = Math.Clamp(distFromBottom / half, 0.0, 1.0);

                double rLinear;
                double gLinear;
                double bLinear;

                switch (effectiveMode)
                {
                    case EqualizerVisualMode.SpectrumBars:
                    {
                        double fill = _overallSmoothed;
                        double edge = Math.Clamp(((fill - climb) * half) + 0.5, 0.0, 1.0);
                        double localBand = SampleBand(bandLevels, climb);
                        double barIntensity = fill <= 0.002 ? 0.0 : edge * (0.55 + (0.45 * localBand));

                        EvaluatePalette(settings.Palette, climb, Math.Max(barIntensity, 0.25), out rLinear, out gLinear, out bLinear);
                        rLinear *= barIntensity;
                        gLinear *= barIntensity;
                        bLinear *= barIntensity;

                        if (_overallPeak > 0.04)
                        {
                            double peakDist = Math.Abs(climb - _overallPeak) * half;
                            if (peakDist < 0.85)
                            {
                                double cap = (1.0 - (peakDist / 0.85)) * Math.Min(1.0, _overallPeak * 1.4);
                                EvaluatePalette(settings.Palette, Math.Min(1.0, _overallPeak + 0.1), 1.0, out double pr, out double pg, out double pb);
                                rLinear = Math.Max(rLinear, pr * cap);
                                gLinear = Math.Max(gLinear, pg * cap);
                                bLinear = Math.Max(bLinear, pb * cap);
                            }
                        }

                        break;
                    }

                    case EqualizerVisualMode.BassPulse:
                    {
                        double centerDist = Math.Abs(climb - 0.5) * 2.0;
                        double waveRadius = Math.Clamp(_bassEnvelope * 1.25, 0.0, 1.2);
                        double pulse = bass <= 0.003
                            ? 0.0
                            : Math.Clamp(1.0 - (Math.Abs(centerDist - (waveRadius * 0.65)) * 1.6), 0.0, 1.0) * bass;
                        double core = Math.Clamp(1.0 - (centerDist * 1.15), 0.0, 1.0) * (bass * 0.85);
                        double ripple = 0.5 + (0.5 * Math.Sin((climb * Math.PI * 3.0) - _wavePhase));
                        double sparkle = climb > 0.62 ? highs * ((climb - 0.62) / 0.38) : 0.0;

                        double energy = Math.Clamp(Math.Max(pulse, core) + (mids * ripple * 0.45) + (sparkle * 0.75), 0.0, 1.0);
                        double colorPos = Math.Clamp((climb * 0.7) + (ripple * 0.3), 0.0, 1.0);
                        EvaluatePalette(settings.Palette, colorPos, energy, out rLinear, out gLinear, out bLinear);
                        rLinear *= energy;
                        gLinear *= energy;
                        bLinear *= energy;
                        break;
                    }

                    case EqualizerVisualMode.ScreenAndAudio:
                    {
                        int offset = i * 3;
                        double sr = SrgbToLinearLut[screenPixels[offset]];
                        double sg = SrgbToLinearLut[screenPixels[offset + 1]];
                        double sb = SrgbToLinearLut[screenPixels[offset + 2]];

                        double localBand = SampleBand(bandLevels, climb);
                        double audioMod = Math.Clamp(0.16 + (0.84 * localBand) + (0.28 * bass), 0.0, 1.25);
                        rLinear = Math.Clamp(sr * audioMod, 0.0, 1.0);
                        gLinear = Math.Clamp(sg * audioMod, 0.0, 1.0);
                        bLinear = Math.Clamp(sb * audioMod, 0.0, 1.0);
                        break;
                    }

                    case EqualizerVisualMode.FrequencyRing:
                    default:
                    {
                        double bandLevel = SampleBand(bandLevels, climb);
                        double bandPeak = peakLevels.Length >= BandCount ? SampleBand(peakLevels, climb) : bandLevel;
                        double intensity = Math.Clamp((bandLevel * 0.92) + (bandPeak * 0.08), 0.0, 1.0);
                        EvaluatePalette(settings.Palette, climb, intensity, out rLinear, out gLinear, out bLinear);
                        rLinear *= intensity;
                        gLinear *= intensity;
                        bLinear *= intensity;
                        break;
                    }
                }

                int pixelOffset = i * 3;
                destination[pixelOffset] = EncodeSrgbByte(Math.Pow(Math.Clamp(rLinear, 0.0, 1.0) * brightness, gamma));
                destination[pixelOffset + 1] = EncodeSrgbByte(Math.Pow(Math.Clamp(gLinear, 0.0, 1.0) * brightness, gamma));
                destination[pixelOffset + 2] = EncodeSrgbByte(Math.Pow(Math.Clamp(bLinear, 0.0, 1.0) * brightness, gamma));
            }
        }

        public static void EvaluatePalette(EqualizerPalette palette, double position, double intensity,
            out double rLinear, out double gLinear, out double bLinear)
        {
            double t = Math.Clamp(position, 0.0, 1.0);
            double level = Math.Clamp(intensity, 0.0, 1.0);

            double sr;
            double sg;
            double sb;

            switch (palette)
            {
                case EqualizerPalette.ClassicVu:
                    if (t < 0.60)
                    {
                        LerpColor(0.08, 0.82, 0.32, 0.65, 0.92, 0.14, t / 0.60, out sr, out sg, out sb);
                    }
                    else if (t < 0.84)
                    {
                        LerpColor(0.65, 0.92, 0.14, 1.00, 0.68, 0.06, (t - 0.60) / 0.24, out sr, out sg, out sb);
                    }
                    else
                    {
                        LerpColor(1.00, 0.68, 0.06, 0.98, 0.16, 0.18, (t - 0.84) / 0.16, out sr, out sg, out sb);
                    }

                    break;

                case EqualizerPalette.Rainbow:
                    HsvToRgb(t * 285.0, 0.92, 1.0, out sr, out sg, out sb);
                    break;

                case EqualizerPalette.Fire:
                    if (t < 0.45)
                    {
                        LerpColor(0.85, 0.07, 0.04, 1.00, 0.38, 0.02, t / 0.45, out sr, out sg, out sb);
                    }
                    else if (t < 0.82)
                    {
                        LerpColor(1.00, 0.38, 0.02, 1.00, 0.82, 0.14, (t - 0.45) / 0.37, out sr, out sg, out sb);
                    }
                    else
                    {
                        LerpColor(1.00, 0.82, 0.14, 1.00, 0.96, 0.82, (t - 0.82) / 0.18, out sr, out sg, out sb);
                    }

                    break;

                case EqualizerPalette.Ocean:
                    if (t < 0.5)
                    {
                        LerpColor(0.06, 0.22, 0.92, 0.04, 0.68, 0.96, t / 0.5, out sr, out sg, out sb);
                    }
                    else
                    {
                        LerpColor(0.04, 0.68, 0.96, 0.24, 0.98, 0.78, (t - 0.5) / 0.5, out sr, out sg, out sb);
                    }

                    break;

                case EqualizerPalette.Neon:
                default:
                    if (t < 0.5)
                    {
                        LerpColor(0.55, 0.20, 0.98, 0.94, 0.24, 0.64, t / 0.5, out sr, out sg, out sb);
                    }
                    else
                    {
                        LerpColor(0.94, 0.24, 0.64, 0.08, 0.86, 0.96, (t - 0.5) / 0.5, out sr, out sg, out sb);
                    }

                    break;
            }

            // Slight hot highlight at maximum punch.
            if (level > 0.88)
            {
                double boost = (level - 0.88) / 0.12 * 0.22;
                sr = Math.Clamp(sr + boost, 0.0, 1.0);
                sg = Math.Clamp(sg + boost, 0.0, 1.0);
                sb = Math.Clamp(sb + boost, 0.0, 1.0);
            }

            rLinear = DecodeSrgb(sr);
            gLinear = DecodeSrgb(sg);
            bLinear = DecodeSrgb(sb);
        }

        private static double SampleBand(ReadOnlySpan<double> bands, double position)
        {
            double scaled = Math.Clamp(position, 0.0, 1.0) * (BandCount - 1);
            int low = (int)Math.Floor(scaled);
            int high = Math.Min(BandCount - 1, low + 1);
            double frac = scaled - low;
            return (bands[low] * (1.0 - frac)) + (bands[high] * frac);
        }

        private void ApplyBandSmoothing(ReadOnlySpan<double> targets, double decay,
            Span<double> bandLevels, Span<double> peakLevels)
        {
            double attackRetention = 0.22 * decay;

            for (int b = 0; b < BandCount; b++)
            {
                double target = targets.IsEmpty ? 0.0 : targets[b];
                double current = _smoothedBands[b];

                if (target >= current)
                {
                    current = (current * attackRetention) + (target * (1.0 - attackRetention));
                }
                else
                {
                    current = (current * decay) + (target * (1.0 - decay));
                    if (current < 0.002)
                    {
                        current = 0.0;
                    }
                }

                _smoothedBands[b] = current;
                bandLevels[b] = current;

                if (current >= _peakBands[b])
                {
                    _peakBands[b] = current;
                    _peakHoldCounters[b] = PeakHoldFrames;
                }
                else if (_peakHoldCounters[b] > 0)
                {
                    _peakHoldCounters[b]--;
                }
                else
                {
                    _peakBands[b] = Math.Max(current, _peakBands[b] - 0.022);
                    if (_peakBands[b] < 0.003)
                    {
                        _peakBands[b] = 0.0;
                    }
                }

                peakLevels[b] = _peakBands[b];
            }
        }

        private void UpdateOverallEnvelope(ReadOnlySpan<double> bandLevels, double decay)
        {
            double sum = 0.0;
            double max = 0.0;
            for (int b = 0; b < BandCount; b++)
            {
                double level = bandLevels[b];
                sum += level;
                if (level > max)
                {
                    max = level;
                }
            }

            double avg = sum / BandCount;
            double combined = Math.Clamp((max * 0.62) + (avg * 0.55), 0.0, 1.0);

            if (combined >= _overallSmoothed)
            {
                _overallSmoothed = (_overallSmoothed * 0.18) + (combined * 0.82);
            }
            else
            {
                _overallSmoothed = (_overallSmoothed * decay) + (combined * (1.0 - decay));
                if (_overallSmoothed < 0.002)
                {
                    _overallSmoothed = 0.0;
                }
            }

            if (_overallSmoothed >= _overallPeak)
            {
                _overallPeak = _overallSmoothed;
                _overallPeakHold = PeakHoldFrames + 4;
            }
            else if (_overallPeakHold > 0)
            {
                _overallPeakHold--;
            }
            else
            {
                _overallPeak = Math.Max(_overallSmoothed, _overallPeak - 0.018);
                if (_overallPeak < 0.003)
                {
                    _overallPeak = 0.0;
                }
            }

            double bassInstant = (bandLevels[0] + bandLevels[1]) * 0.5;
            _bassEnvelope = bassInstant > _bassEnvelope
                ? (_bassEnvelope * 0.25) + (bassInstant * 0.75)
                : _bassEnvelope * 0.86;

            _wavePhase = (_wavePhase + 0.06 + (avg * 0.24)) % (Math.PI * 2.0);
        }

        private double CopyWindowedSamples()
        {
            double sumSq = 0.0;

            lock (_sampleLock)
            {
                int cursor = _writeIndex;
                for (int i = 0; i < FftSize; i++)
                {
                    double sample = _ringBuffer[cursor];
                    sumSq += sample * sample;
                    _fftReal[i] = sample * HannWindow[i];
                    _fftImag[i] = 0.0;

                    cursor++;
                    if (cursor == FftSize)
                    {
                        cursor = 0;
                    }
                }
            }

            return Math.Sqrt(sumSq / FftSize);
        }

        private void ExecuteFft()
        {
            for (int i = 0; i < FftSize; i++)
            {
                int j = BitReversed[i];
                if (j > i)
                {
                    (_fftReal[i], _fftReal[j]) = (_fftReal[j], _fftReal[i]);
                    (_fftImag[i], _fftImag[j]) = (_fftImag[j], _fftImag[i]);
                }
            }

            for (int stage = 1; stage <= FftBits; stage++)
            {
                int m = 1 << stage;
                int halfM = m >> 1;
                double theta = -2.0 * Math.PI / m;
                double wStepRe = Math.Cos(theta);
                double wStepIm = Math.Sin(theta);

                for (int k = 0; k < FftSize; k += m)
                {
                    double wRe = 1.0;
                    double wIm = 0.0;

                    for (int j = 0; j < halfM; j++)
                    {
                        int even = k + j;
                        int odd = even + halfM;

                        double tRe = (wRe * _fftReal[odd]) - (wIm * _fftImag[odd]);
                        double tIm = (wRe * _fftImag[odd]) + (wIm * _fftReal[odd]);

                        _fftReal[odd] = _fftReal[even] - tRe;
                        _fftImag[odd] = _fftImag[even] - tIm;
                        _fftReal[even] += tRe;
                        _fftImag[even] += tIm;

                        double nextWRe = (wRe * wStepRe) - (wIm * wStepIm);
                        wIm = (wRe * wStepIm) + (wIm * wStepRe);
                        wRe = nextWRe;
                    }
                }
            }
        }

        private void ClearState()
        {
            Array.Clear(_fftReal);
            Array.Clear(_fftImag);
            Array.Clear(_magnitudes);
            Array.Clear(_smoothedBands);
            Array.Clear(_peakBands);
            Array.Clear(_peakHoldCounters);
            _rollingReference = 0.16;
            _overallSmoothed = 0.0;
            _overallPeak = 0.0;
            _overallPeakHold = 0;
            _wavePhase = 0.0;
            _bassEnvelope = 0.0;
        }

        private static void LerpColor(double r0, double g0, double b0, double r1, double g1, double b1, double t,
            out double r, out double g, out double b)
        {
            double clamped = Math.Clamp(t, 0.0, 1.0);
            r = r0 + ((r1 - r0) * clamped);
            g = g0 + ((g1 - g0) * clamped);
            b = b0 + ((b1 - b0) * clamped);
        }

        private static void HsvToRgb(double hueDegrees, double saturation, double value,
            out double r, out double g, out double b)
        {
            double h = ((hueDegrees % 360.0) + 360.0) % 360.0;
            double c = value * saturation;
            double x = c * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
            double m = value - c;

            (double r1, double g1, double b1) = h switch
            {
                < 60.0 => (c, x, 0.0),
                < 120.0 => (x, c, 0.0),
                < 180.0 => (0.0, c, x),
                < 240.0 => (0.0, x, c),
                < 300.0 => (x, 0.0, c),
                _ => (c, 0.0, x)
            };

            r = r1 + m;
            g = g1 + m;
            b = b1 + m;
        }

        private static double DecodeSrgb(double c) =>
            c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

        private static byte EncodeSrgbByte(double linear)
        {
            double clamped = Math.Clamp(linear, 0.0, 1.0);
            double encoded = clamped <= 0.0031308
                ? clamped * 12.92
                : (1.055 * Math.Pow(clamped, 1.0 / 2.4)) - 0.055;
            return (byte)Math.Clamp((int)Math.Round(encoded * 255.0), 0, 255);
        }

        private static double[] BuildHannWindow()
        {
            var window = new double[FftSize];
            for (int i = 0; i < FftSize; i++)
            {
                window[i] = 0.5 * (1.0 - Math.Cos((2.0 * Math.PI * i) / (FftSize - 1)));
            }

            return window;
        }

        private static int[] BuildBitReversalTable()
        {
            var table = new int[FftSize];
            for (int i = 0; i < FftSize; i++)
            {
                int reversed = 0;
                int value = i;
                for (int bit = 0; bit < FftBits; bit++)
                {
                    reversed = (reversed << 1) | (value & 1);
                    value >>= 1;
                }

                table[i] = reversed;
            }

            return table;
        }

        private static double[] BuildSrgbToLinearLut()
        {
            var lut = new double[256];
            for (int i = 0; i < 256; i++)
            {
                lut[i] = DecodeSrgb(i / 255.0);
            }

            return lut;
        }
    }
}
