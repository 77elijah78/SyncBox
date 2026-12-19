using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using SyncBox.Localization;

namespace SyncBox.Services
{
    public sealed class AppSettings
    {
        /// <summary>Interface language: "fa" (the default) or "en".</summary>
        public string Language { get; set; } = Localization.Persian;

        public bool UseGpu { get; set; } = true;

        public bool UseWifi { get; set; }

        public bool CaptureWholeDesktop { get; set; } = true;

        public bool IsCinematicMode { get; set; } = true;

        public bool RequireAck { get; set; }

        public bool AutoDetectWifi { get; set; } = true;

        public bool AutoFindOnNetwork { get; set; } = true;

        /// <summary>Connect on its own as soon as the controller answers over Wi-Fi.</summary>
        public bool AutoConnectController { get; set; } = true;

        public string WifiPassword { get; set; } = string.Empty;

        public int HorizontalLedCount { get; set; } = 19;

        public int VerticalLedCount { get; set; } = 10;

        /// <summary>Port the handshake picked last time; never chosen by hand.</summary>
        public string ComPort { get; set; } = string.Empty;

        public int BaudRate { get; set; } = LedLimits.FixedBaudRate;

        public string IpAddress { get; set; } = "192.168.4.1";

        /// <summary>Telnet port the Wi-Fi link uses; the firmware listens on 23.</summary>
        public int Port { get; set; } = TcpDiscovery.DefaultPort;

        public double Brightness { get; set; } = 0.85;

        public double Gamma { get; set; } = 1.0;

        public double Saturation { get; set; } = 1.35;

        public double Smoothing { get; set; } = 0.7;

        public double BarThreshold { get; set; } = 0.06;

        public int AverageSize { get; set; } = 3;

        public int TargetFps { get; set; } = 60;

        public bool UseMusicMode { get; set; }

        public bool UseMicrophone { get; set; }

        public bool IsDarkTheme { get; set; }

        public EqualizerVisualMode EqualizerMode { get; set; } = EqualizerVisualMode.SpectrumBars;

        public EqualizerPalette EqualizerPalette { get; set; } = EqualizerPalette.Neon;

        public string EqualizerPreset { get; set; } = EqualizerPresets.FlatName;

        public double AudioSensitivity { get; set; } = 1.2;

        public double AudioNoiseGate { get; set; } = 0.03;

        public double AudioSmoothing { get; set; } = 0.65;

        public double[] EqualizerBandGains { get; set; } = new double[AudioEqualizer.BandCount];

        public AppSettings Sanitized()
        {
            Language = Localization.Normalize(Language);
            HorizontalLedCount = LedLimits.Clamp(HorizontalLedCount);
            VerticalLedCount = LedLimits.Clamp(VerticalLedCount);
            BaudRate = LedLimits.FixedBaudRate;
            // 1234 was the old UDP default; the controller speaks Telnet on port 23, so a
            // settings file from that version is migrated instead of failing to connect.
            if (Port == 1234)
            {
                Port = TcpDiscovery.DefaultPort;
            }

            Port = LedLimits.IsValidPort(Port) ? Port : TcpDiscovery.DefaultPort;
            Brightness = Math.Clamp(Brightness, 0.0, 1.0);
            Gamma = Math.Clamp(Gamma, 0.2, 5.0);
            Saturation = Math.Clamp(Saturation, 0.0, 3.0);
            Smoothing = Math.Clamp(Smoothing, 0.0, 0.98);
            BarThreshold = Math.Clamp(BarThreshold, 0.0, 0.5);
            AverageSize = Math.Clamp(AverageSize, 1, 5);
            TargetFps = Math.Clamp(TargetFps, 0, 240);
            ComPort = (ComPort ?? string.Empty).Trim();
            IpAddress = (IpAddress ?? string.Empty).Trim();
            WifiPassword = WifiPassword ?? string.Empty;
            if (WifiPassword.Length > 128)
            {
                WifiPassword = WifiPassword[..128];
            }

            if (!Enum.IsDefined(typeof(EqualizerVisualMode), EqualizerMode))
            {
                EqualizerMode = EqualizerVisualMode.SpectrumBars;
            }

            if (!Enum.IsDefined(typeof(EqualizerPalette), EqualizerPalette))
            {
                EqualizerPalette = EqualizerPalette.Neon;
            }

            AudioSensitivity = double.IsFinite(AudioSensitivity) ? Math.Clamp(AudioSensitivity, 0.2, 4.0) : 1.2;
            AudioNoiseGate = double.IsFinite(AudioNoiseGate) ? Math.Clamp(AudioNoiseGate, 0.0, 0.25) : 0.03;
            AudioSmoothing = double.IsFinite(AudioSmoothing) ? Math.Clamp(AudioSmoothing, 0.0, 0.95) : 0.65;

            var normalizedBands = new double[AudioEqualizer.BandCount];
            if (EqualizerBandGains is not null)
            {
                int copyCount = Math.Min(AudioEqualizer.BandCount, EqualizerBandGains.Length);
                for (int i = 0; i < copyCount; i++)
                {
                    double gain = EqualizerBandGains[i];
                    normalizedBands[i] = double.IsFinite(gain)
                        ? Math.Clamp(gain, EqualizerSettings.MinGainDb, EqualizerSettings.MaxGainDb)
                        : 0.0;
                }
            }

            EqualizerBandGains = normalizedBands;

            string preset = (EqualizerPreset ?? string.Empty).Trim();
            if (EqualizerPresets.TryGetGains(preset, out _))
            {
                foreach (EqualizerPresetDefinition def in EqualizerPresets.BuiltIn)
                {
                    if (string.Equals(def.Name, preset, StringComparison.OrdinalIgnoreCase))
                    {
                        preset = def.Name;
                        break;
                    }
                }

                EqualizerPreset = preset;
            }
            else
            {
                EqualizerPreset = EqualizerPresets.CustomName;
            }

            return this;
        }
    }

    public sealed class SettingsService
    {
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };

        private readonly string _filePath;

        public SettingsService(string? filePath = null)
        {
            _filePath = filePath ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SyncBox",
                "settings.json");
        }

        public string FilePath => _filePath;

        public AppSettings Load()
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return new AppSettings();
                }

                string json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new AppSettings();
                }

                return JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions)?.Sanitized() ?? new AppSettings();
            }
            catch
            {
                return new AppSettings();
            }
        }

        public bool TrySave(AppSettings settings)
        {
            try
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string json = JsonSerializer.Serialize(settings.Sanitized(), SerializerOptions);
                string temporary = _filePath + ".tmp";
                File.WriteAllText(temporary, json);
                File.Move(temporary, _filePath, overwrite: true);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}