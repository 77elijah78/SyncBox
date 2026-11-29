using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBox.Services;

namespace SyncBox.ViewModels
{
    public sealed partial class MainViewModel : ObservableObject, IDisposable
    {
        private const int AckTimeoutMs = 12;
        private const int MaxConsecutiveAckMisses = 8;
        private const long FpsReportIntervalMs = 500;
        private const long PreviewIntervalMs = 50;
        private const long NoteIntervalMs = 2000;
        private const int CaptureRetryDelayMs = 5;
        private static readonly TimeSpan ScanProbeTimeout = TimeSpan.FromMilliseconds(600);
        private static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan WifiScanBudget = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan WifiJoinBudget = TimeSpan.FromSeconds(40);
        private static readonly TimeSpan LanScanBudget = TimeSpan.FromSeconds(12);

        private readonly SettingsService _settingsService;
        private readonly LedSampler _sampler = new();
        private readonly LedRenderSettings _render = new();
        private readonly AudioEqualizer _equalizer = new();
        private readonly EqualizerSettings _equalizerSettings = new();
        private readonly object _eqConfigLock = new();
        private readonly Stopwatch _frameClock = new();
        private readonly int _ownProcessId;

        private SemaphoreSlim _ackSignal = new(0, 1);
        private ISyncTransport? _transport;
        private CancellationTokenSource? _cancellation;
        private Task? _loop;
        private CancellationTokenSource? _audioPreviewCancellation;
        private Task? _audioPreviewLoop;
        private bool _disposed;
        private bool _initialized;
        private bool _applyingPreset;
        private long _lastNoteMs;
        private bool _ackAutoDisabled;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(StartCommand))]
        [NotifyCanExecuteChangedFor(nameof(ToggleConnectionCommand))]
        [NotifyPropertyChangedFor(nameof(ConnectButtonText))]
        private bool isConnected;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(StartCommand))]
        [NotifyCanExecuteChangedFor(nameof(StopCommand))]
        [NotifyCanExecuteChangedFor(nameof(ToggleConnectionCommand))]
        [NotifyCanExecuteChangedFor(nameof(ToggleAudioPreviewCommand))]
        private bool isStreaming;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(StartCommand))]
        [NotifyCanExecuteChangedFor(nameof(StopCommand))]
        [NotifyCanExecuteChangedFor(nameof(ToggleConnectionCommand))]
        [NotifyCanExecuteChangedFor(nameof(ToggleAudioPreviewCommand))]
        private bool isBusy;

        [ObservableProperty]
        private bool useGpu = true;

        [ObservableProperty]
        private bool useWifi;

        [ObservableProperty]
        private bool captureWholeDesktop = true;

        [ObservableProperty]
        private bool isCinematicMode = true;

        [ObservableProperty]
        private bool requireAck;

        [ObservableProperty]
        private bool autoDetectWifi = true;

        [ObservableProperty]
        private bool autoFindOnNetwork = true;

        [ObservableProperty]
        private string wifiPassword = string.Empty;

        [ObservableProperty]
        private string wifiStatusText = "Scan to list the Wi-Fi networks in range.";

        [ObservableProperty]
        private WifiNetwork? selectedWifiNetwork;

        [ObservableProperty]
        private string networkStatusText = "Scan to list the devices connected to your router.";

        [ObservableProperty]
        private LanDevice? selectedLanDevice;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ToggleConnectionCommand))]
        [NotifyCanExecuteChangedFor(nameof(DetectDeviceCommand))]
        [NotifyCanExecuteChangedFor(nameof(ScanWifiCommand))]
        [NotifyCanExecuteChangedFor(nameof(FindNetworkDevicesCommand))]
        private bool isNetworkBusy;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ToggleConnectionCommand))]
        [NotifyCanExecuteChangedFor(nameof(DetectDeviceCommand))]
        [NotifyCanExecuteChangedFor(nameof(ScanWifiCommand))]
        [NotifyCanExecuteChangedFor(nameof(FindNetworkDevicesCommand))]
        private bool isDetecting;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ControllerStatusText))]
        private bool isControllerDetected;

        [ObservableProperty]
        private string deviceVersionText = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TotalLedCount))]
        [NotifyPropertyChangedFor(nameof(FrameByteSize))]
        private int horizontalLedCount = 19;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TotalLedCount))]
        [NotifyPropertyChangedFor(nameof(FrameByteSize))]
        private int verticalLedCount = 10;

        [ObservableProperty]
        private string comPort = string.Empty;

        [ObservableProperty]
        private string ipAddress = "192.168.4.1";

        [ObservableProperty]
        private int port = 1234;

        [ObservableProperty]
        private double globalBrightness = 0.85;

        [ObservableProperty]
        private double gamma = 1.0;

        [ObservableProperty]
        private double saturation = 1.35;

        [ObservableProperty]
        private double smoothing = 0.7;

        [ObservableProperty]
        private double barThreshold = 0.06;

        [ObservableProperty]
        private int averageSize = 3;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TargetFpsText))]
        private int targetFps = 60;

        [ObservableProperty]
        private int fps;

        [ObservableProperty]
        private string statusText = "Ready";

        [ObservableProperty]
        private string messageText = string.Empty;

        [ObservableProperty]
        private bool hasError;

        [ObservableProperty]
        private string captureInfo = string.Empty;

        [ObservableProperty]
        private string connectionSummary = "Disconnected";

        [ObservableProperty]
        private WindowInfo? selectedWindow;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SyncModeDescription))]
        private bool useMusicMode;

        [ObservableProperty]
        private bool useMicrophone;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AudioPreviewButtonText))]
        private bool isAudioPreview;

        [ObservableProperty]
        private string audioStatusText = "Ready — press Live preview to test audio, or START to stream to LEDs.";

        [ObservableProperty]
        private EqualizerVisualModeOption? selectedVisualModeOption;

        [ObservableProperty]
        private EqualizerPaletteOption? selectedPaletteOption;

        [ObservableProperty]
        private string selectedEqualizerPreset = EqualizerPresets.FlatName;

        [ObservableProperty]
        private double audioSensitivity = 1.2;

        [ObservableProperty]
        private double audioNoiseGate = 0.03;

        [ObservableProperty]
        private double audioSmoothing = 0.65;

        public MainViewModel()
            : this(new SettingsService())
        {
        }

        public MainViewModel(SettingsService settingsService)
        {
            _settingsService = settingsService;
            _ownProcessId = Environment.ProcessId;

            LanDevices = new ObservableCollection<LanDevice>();
            AvailableWifiNetworks = new ObservableCollection<WifiNetwork>();
            ActiveWindows = new ObservableCollection<WindowInfo>();
            LedPreviewItems = new ObservableCollection<LedPreviewItem>();
            EqualizerBands = new ObservableCollection<EqualizerBandViewModel>();

            VisualModeOptions = new[]
            {
                new EqualizerVisualModeOption(EqualizerVisualMode.SpectrumBars, "Spectrum bars — symmetric VU climb"),
                new EqualizerVisualModeOption(EqualizerVisualMode.FrequencyRing, "Frequency ring — 10-band perimeter zones"),
                new EqualizerVisualModeOption(EqualizerVisualMode.BassPulse, "Bass pulse — beat wave & treble sparkle"),
                new EqualizerVisualModeOption(EqualizerVisualMode.ScreenAndAudio, "Screen + audio — screen colours with equalized beat")
            };

            PaletteOptions = new[]
            {
                new EqualizerPaletteOption(EqualizerPalette.Neon, "SyncBox Neon (Violet / Magenta / Cyan)"),
                new EqualizerPaletteOption(EqualizerPalette.ClassicVu, "Classic VU (Green / Amber / Red)"),
                new EqualizerPaletteOption(EqualizerPalette.Rainbow, "Spectrum Rainbow (Bass Red to High Violet)"),
                new EqualizerPaletteOption(EqualizerPalette.Fire, "Fire (Ember / Orange / Gold)"),
                new EqualizerPaletteOption(EqualizerPalette.Ocean, "Ocean (Deep Blue / Cyan / Mint)")
            };

            EqualizerPresetNames = EqualizerPresets.AllNames;

            foreach (EqualizerBandSpec spec in AudioEqualizer.Bands)
            {
                EqualizerBands.Add(new EqualizerBandViewModel(spec, OnBandGainChanged));
            }

            SelectedVisualModeOption = VisualModeOptions[0];
            SelectedPaletteOption = PaletteOptions[0];

            ApplySettings(_settingsService.Load());
            UpdateEqualizerBandPaletteColors();
            _sampler.Configure(HorizontalLedCount, VerticalLedCount);
            RebuildPreview();
            RefreshWindows();
            _initialized = true;

            // Populate the network list before the user presses Connect, exactly like the
            // serial port list is filled at startup. Only when a UI synchronization
            // context exists, so the awaited scan resumes on the thread that owns the
            // bound properties (a view model built on a bare thread has none).
            if (UseWifi && SynchronizationContext.Current is not null)
            {
                if (AutoFindOnNetwork)
                {
                    _ = FindNetworkDevicesCommand.ExecuteAsync(null);
                }

                if (AutoDetectWifi)
                {
                    _ = ScanWifiAsync();
                }
            }
        }

        public ObservableCollection<LanDevice> LanDevices { get; }

        public ObservableCollection<WifiNetwork> AvailableWifiNetworks { get; }

        public ObservableCollection<WindowInfo> ActiveWindows { get; }

        public ObservableCollection<LedPreviewItem> LedPreviewItems { get; }

        public ObservableCollection<EqualizerBandViewModel> EqualizerBands { get; }

        public IReadOnlyList<EqualizerVisualModeOption> VisualModeOptions { get; }

        public IReadOnlyList<EqualizerPaletteOption> PaletteOptions { get; }

        public IReadOnlyList<string> EqualizerPresetNames { get; }

        public bool HasWifiNetworks => AvailableWifiNetworks.Count > 0;

        public bool HasLanDevices => LanDevices.Count > 0;

        public int TotalLedCount => (HorizontalLedCount + VerticalLedCount) * 2;

        public int FrameByteSize => LedProtocol.FrameSize(TotalLedCount);

        public string SettingsPath => _settingsService.FilePath;

        public string ConnectButtonText => IsConnected ? "DISCONNECT" : "CONNECT";

        public string TargetFpsText => TargetFps <= 0 ? "Unlimited" : TargetFps + " FPS";

        public string SyncModeDescription => UseMusicMode
            ? "Equalizes live PC audio across 10 frequency bands and drives the LED ring."
            : "Captures the screen or an application window and streams its perimeter colours.";

        public string AudioPreviewButtonText => IsAudioPreview ? "Stop preview" : "Live preview";

        public string ControllerStatusText => !IsControllerDetected
            ? "No controller found"
            : string.IsNullOrWhiteSpace(ComPort)
                ? "Controller detected"
                : $"Sync Box on {ComPort}";

        public bool CanStart() => IsConnected && !IsStreaming && !IsBusy;

        public bool CanStop() => IsStreaming;

        public bool CanScanWifi() => !IsNetworkBusy && !IsDetecting;

        public bool CanFindNetworkDevices() => !IsNetworkBusy && !IsDetecting;

        public bool CanToggleAudioPreview() => !IsStreaming && !IsBusy;

        partial void OnHorizontalLedCountChanged(int value)
        {
            int clamped = LedLimits.Clamp(value);
            if (clamped != value)
            {
                HorizontalLedCount = clamped;
                return;
            }

            OnLayoutChanged();
        }

        partial void OnVerticalLedCountChanged(int value)
        {
            int clamped = LedLimits.Clamp(value);
            if (clamped != value)
            {
                VerticalLedCount = clamped;
                return;
            }

            OnLayoutChanged();
        }

        partial void OnGlobalBrightnessChanged(double value)
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            _render.Brightness = clamped;
            lock (_eqConfigLock)
            {
                _equalizerSettings.Brightness = clamped;
            }

            if (clamped != value)
            {
                GlobalBrightness = clamped;
            }
        }

        partial void OnGammaChanged(double value)
        {
            double clamped = Math.Clamp(value, 0.2, 5.0);
            _render.Gamma = clamped;
            lock (_eqConfigLock)
            {
                _equalizerSettings.Gamma = clamped;
            }

            if (clamped != value)
            {
                Gamma = clamped;
            }
        }

        partial void OnSaturationChanged(double value)
        {
            double clamped = Math.Clamp(value, 0.0, 3.0);
            _render.Saturation = clamped;
            if (clamped != value)
            {
                Saturation = clamped;
            }
        }

        partial void OnSmoothingChanged(double value)
        {
            double clamped = Math.Clamp(value, 0.0, 0.98);
            _render.Smoothing = clamped;
            if (clamped != value)
            {
                Smoothing = clamped;
            }
        }

        partial void OnBarThresholdChanged(double value)
        {
            double clamped = Math.Clamp(value, 0.0, 0.5);
            _render.BarThreshold = clamped;
            if (clamped != value)
            {
                BarThreshold = clamped;
            }
        }

        partial void OnAverageSizeChanged(int value)
        {
            int clamped = Math.Clamp(value, 1, 5);
            _render.AverageSize = clamped;
            if (clamped != value)
            {
                AverageSize = clamped;
            }
        }

        partial void OnTargetFpsChanged(int value)
        {
            int clamped = Math.Clamp(value, 0, 240);
            if (clamped != value)
            {
                TargetFps = clamped;
            }
        }

        partial void OnPortChanged(int value)
        {
            int clamped = LedLimits.IsValidPort(value) ? value : Math.Clamp(value, 1, 65535);
            if (clamped != value)
            {
                Port = clamped;
            }
        }

        partial void OnIsCinematicModeChanged(bool value) => _render.Cinematic = value;

        partial void OnComPortChanged(string value) => OnPropertyChanged(nameof(ControllerStatusText));

        partial void OnSelectedWindowChanged(WindowInfo? value) => _sampler.RequestReset();

        partial void OnWifiPasswordChanged(string value)
        {
            if (value.Length > 128)
            {
                WifiPassword = value[..128];
            }
        }

        partial void OnSelectedLanDeviceChanged(LanDevice? value)
        {
            if (value is not null)
            {
                IpAddress = value.AddressText;
            }
        }

        partial void OnSelectedVisualModeOptionChanged(EqualizerVisualModeOption? value)
        {
            if (value is null)
            {
                return;
            }

            lock (_eqConfigLock)
            {
                _equalizerSettings.VisualMode = value.Mode;
            }
        }

        partial void OnSelectedPaletteOptionChanged(EqualizerPaletteOption? value)
        {
            if (value is null)
            {
                return;
            }

            lock (_eqConfigLock)
            {
                _equalizerSettings.Palette = value.Palette;
            }

            if (_initialized)
            {
                UpdateEqualizerBandPaletteColors();
            }
        }

        partial void OnSelectedEqualizerPresetChanged(string value)
        {
            if (EqualizerPresets.TryGetGains(value, out IReadOnlyList<double> gains))
            {
                _applyingPreset = true;
                try
                {
                    int count = Math.Min(EqualizerBands.Count, gains.Count);
                    for (int i = 0; i < count; i++)
                    {
                        EqualizerBands[i].GainDb = gains[i];
                    }
                }
                finally
                {
                    _applyingPreset = false;
                }
            }
        }

        partial void OnAudioSensitivityChanged(double value)
        {
            double safe = double.IsFinite(value) ? value : 1.2;
            double clamped = Math.Clamp(safe, 0.2, 4.0);
            lock (_eqConfigLock)
            {
                _equalizerSettings.Sensitivity = clamped;
            }

            if (clamped != value)
            {
                AudioSensitivity = clamped;
            }
        }

        partial void OnAudioNoiseGateChanged(double value)
        {
            double safe = double.IsFinite(value) ? value : 0.03;
            double clamped = Math.Clamp(safe, 0.0, 0.25);
            lock (_eqConfigLock)
            {
                _equalizerSettings.NoiseGate = clamped;
            }

            if (clamped != value)
            {
                AudioNoiseGate = clamped;
            }
        }

        partial void OnAudioSmoothingChanged(double value)
        {
            double safe = double.IsFinite(value) ? value : 0.65;
            double clamped = Math.Clamp(safe, 0.0, 0.95);
            lock (_eqConfigLock)
            {
                _equalizerSettings.Smoothing = clamped;
            }

            if (clamped != value)
            {
                AudioSmoothing = clamped;
            }
        }

        partial void OnUseMicrophoneChanged(bool value) => _equalizer.RequestReset();

        private void OnBandGainChanged(int index, double gainDb)
        {
            lock (_eqConfigLock)
            {
                _equalizerSettings.SetBandGainDb(index, gainDb);
            }

            if (!_applyingPreset && _initialized &&
                !string.Equals(SelectedEqualizerPreset, EqualizerPresets.CustomName, StringComparison.Ordinal))
            {
                SelectedEqualizerPreset = EqualizerPresets.CustomName;
            }
        }

        partial void OnUseWifiChanged(bool value)
        {
            if (value && RequireAck)
            {
                RequireAck = false;
                Message("UDP has no acknowledgement channel, so ACK waiting was disabled.");
            }

            if (!value || !_initialized || IsConnected || IsNetworkBusy || IsDetecting)
            {
                return;
            }

            if (AutoFindOnNetwork)
            {
                _ = FindNetworkDevicesCommand.ExecuteAsync(null);
            }

            if (AutoDetectWifi)
            {
                _ = ScanWifiAsync();
            }
        }

        private void OnLayoutChanged()
        {
            _sampler.RequestReset();
            RebuildPreview();

            if (IsStreaming)
            {
                Message($"Layout is now {TotalLedCount} LEDs. The controller must match this layout.");
            }
        }

        private void ApplySettings(AppSettings settings)
        {
            AppSettings sanitized = settings.Sanitized();
            UseGpu = sanitized.UseGpu;
            UseWifi = sanitized.UseWifi;
            CaptureWholeDesktop = sanitized.CaptureWholeDesktop;
            IsCinematicMode = sanitized.IsCinematicMode;
            RequireAck = sanitized.RequireAck;
            AutoDetectWifi = sanitized.AutoDetectWifi;
            AutoFindOnNetwork = sanitized.AutoFindOnNetwork;
            WifiPassword = sanitized.WifiPassword;
            HorizontalLedCount = LedLimits.Clamp(sanitized.HorizontalLedCount);
            VerticalLedCount = LedLimits.Clamp(sanitized.VerticalLedCount);
            ComPort = sanitized.ComPort;
            IpAddress = sanitized.IpAddress;
            Port = LedLimits.IsValidPort(sanitized.Port) ? sanitized.Port : 1234;
            GlobalBrightness = Math.Clamp(sanitized.Brightness, 0.0, 1.0);
            Gamma = Math.Clamp(sanitized.Gamma, 0.2, 5.0);
            Saturation = Math.Clamp(sanitized.Saturation, 0.0, 3.0);
            Smoothing = Math.Clamp(sanitized.Smoothing, 0.0, 0.98);
            BarThreshold = Math.Clamp(sanitized.BarThreshold, 0.0, 0.5);
            AverageSize = Math.Clamp(sanitized.AverageSize, 1, 5);
            TargetFps = Math.Clamp(sanitized.TargetFps, 0, 240);

            UseMusicMode = sanitized.UseMusicMode;
            UseMicrophone = sanitized.UseMicrophone;
            AudioSensitivity = sanitized.AudioSensitivity;
            AudioNoiseGate = sanitized.AudioNoiseGate;
            AudioSmoothing = sanitized.AudioSmoothing;

            SelectedVisualModeOption = VisualModeOptions.FirstOrDefault(o => o.Mode == sanitized.EqualizerMode)
                ?? VisualModeOptions[0];
            SelectedPaletteOption = PaletteOptions.FirstOrDefault(o => o.Palette == sanitized.EqualizerPalette)
                ?? PaletteOptions[0];

            _applyingPreset = true;
            try
            {
                SelectedEqualizerPreset = sanitized.EqualizerPreset;
                for (int i = 0; i < EqualizerBands.Count && i < sanitized.EqualizerBandGains.Length; i++)
                {
                    EqualizerBands[i].GainDb = sanitized.EqualizerBandGains[i];
                }
            }
            finally
            {
                _applyingPreset = false;
            }
        }

        private AppSettings CaptureSettings()
        {
            double[] gains;
            EqualizerVisualMode mode;
            EqualizerPalette palette;

            lock (_eqConfigLock)
            {
                gains = _equalizerSettings.ExportBandGains();
                mode = _equalizerSettings.VisualMode;
                palette = _equalizerSettings.Palette;
            }

            return new AppSettings
            {
                UseGpu = UseGpu,
                UseWifi = UseWifi,
                CaptureWholeDesktop = CaptureWholeDesktop,
                IsCinematicMode = IsCinematicMode,
                RequireAck = RequireAck,
                AutoDetectWifi = AutoDetectWifi,
                AutoFindOnNetwork = AutoFindOnNetwork,
                WifiPassword = WifiPassword,
                HorizontalLedCount = HorizontalLedCount,
                VerticalLedCount = VerticalLedCount,
                ComPort = ComPort,
                BaudRate = LedLimits.FixedBaudRate,
                IpAddress = IpAddress,
                Port = Port,
                Brightness = GlobalBrightness,
                Gamma = Gamma,
                Saturation = Saturation,
                Smoothing = Smoothing,
                BarThreshold = BarThreshold,
                AverageSize = AverageSize,
                TargetFps = TargetFps,
                UseMusicMode = UseMusicMode,
                UseMicrophone = UseMicrophone,
                EqualizerMode = mode,
                EqualizerPalette = palette,
                EqualizerPreset = SelectedEqualizerPreset,
                AudioSensitivity = AudioSensitivity,
                AudioNoiseGate = AudioNoiseGate,
                AudioSmoothing = AudioSmoothing,
                EqualizerBandGains = gains
            };
        }

        private readonly struct DetectionOutcome
        {
            public DetectionOutcome(bool found, string summary, SyncBoxDevice? device = null)
            {
                Found = found;
                Summary = summary;
                Device = device;
            }

            public bool Found { get; }

            public string Summary { get; }

            public SyncBoxDevice? Device { get; }
        }

        [RelayCommand]
        private void RefreshWindows() => _ = Task.Run(RefreshWindowsCore);

        private void RefreshWindowsCore()
        {
            IReadOnlyList<WindowInfo> windows;
            try
            {
                windows = WindowCatalog.Enumerate(_ownProcessId);
            }
            catch (Exception ex)
            {
                Post(() => Message("Could not enumerate windows: " + ex.Message, isError: true));
                return;
            }

            Post(() =>
            {
                WindowInfo? previous = SelectedWindow;
                ActiveWindows.Clear();
                foreach (WindowInfo window in windows)
                {
                    ActiveWindows.Add(window);
                }

                SelectedWindow = previous is not null && ActiveWindows.Contains(previous) ? previous : null;
                Message($"{ActiveWindows.Count} window(s) available.");
            });
        }

        [RelayCommand(CanExecute = nameof(CanConnect))]
        private async Task ToggleConnectionAsync()
        {
            if (IsConnected)
            {
                CancelLoop();
                DisposeTransport();
                IsConnected = false;
                IsControllerDetected = false;
                ConnectionSummary = "Disconnected";
                StatusText = "Disconnected";
                SaveSettings();
                return;
            }

            if (UseWifi)
            {
                await ConnectUdpAsync();
                return;
            }

            await ConnectSerialAsync();
        }

        public bool CanConnect() => !IsDetecting && !IsNetworkBusy;

        private async Task ConnectUdpAsync()
        {
            string? networkNote = null;

            if (networkNote is null && AutoFindOnNetwork)
            {
                LanScanResult scan = await ScanNetworkAsync();
                if (scan.Scanned && scan.Devices.Count == 0)
                {
                    Message(scan.Summary + " Falling back to the configured controller address.");
                }
                else
                {
                    LanDevice? device = LanDiscovery.ChooseControllerDevice(
                        scan.Devices,
                        SelectedLanDevice?.AddressText ?? IpAddress);

                    if (device is not null)
                    {
                        SelectedLanDevice = device;
                        IpAddress = device.AddressText;
                        networkNote = $"Connected to the controller found on the network: {device.DisplayName}.";
                    }
                    else if (scan.Devices.Count > 0)
                    {
                        Message(scan.Summary + " Falling back to the configured controller address.");
                    }
                }
            }

            if (networkNote is null && AutoDetectWifi)
            {
                // Nothing on the router answered: the controller may be running its own
                // access point, so join the selected network when it is in range.
                WifiJoinOutcome outcome = await JoinControllerWifiAsync();
                if (outcome.Joined)
                {
                    networkNote = outcome.Summary;
                    if (!string.IsNullOrWhiteSpace(outcome.ControllerAddress))
                    {
                        IpAddress = outcome.ControllerAddress!;
                    }
                }
                else
                {
                    Message(outcome.Summary + " Falling back to the configured controller address.");
                }
            }

            if (!LedLimits.IsValidIp(IpAddress))
            {
                Message($"'{IpAddress}' is not a valid IP address.", isError: true);
                return;
            }

            ISyncTransport transport;
            try
            {
                transport = new UdpTransport(IpAddress, Port);
                transport.Open();
            }
            catch (Exception ex)
            {
                Message(ex.Message, isError: true);
                StatusText = "Connect failed";
                return;
            }

            string connectionNote = networkNote is null
                ? $"UDP is connectionless: the controller is assumed to listen on {IpAddress}:{Port}."
                : $"{networkNote} UDP is connectionless: the controller is assumed to listen on {IpAddress}:{Port}.";
            FinishConnect(transport, connectionNote);
        }

        [RelayCommand(CanExecute = nameof(CanFindNetworkDevices))]
        private async Task FindNetworkDevicesAsync()
        {
            LanScanResult result = await ScanNetworkAsync();
            Message(result.Summary);
        }

        /// <summary>
        /// Lists the devices the router has handed an address to and highlights the one
        /// that identifies as a SyncBox controller. Nothing is connected here.
        /// </summary>
        private async Task<LanScanResult> ScanNetworkAsync()
        {
            if (IsNetworkBusy || IsDetecting)
            {
                return new LanScanResult(
                    false,
                    "Another scan is already running.",
                    Array.Empty<LanDevice>(),
                    Array.Empty<string>());
            }

            IsNetworkBusy = true;
            NetworkStatusText = "Looking for devices on your network...";
            int port = Port;

            try
            {
                using var budget = new CancellationTokenSource(LanScanBudget);
                var progress = new Progress<string>(text => NetworkStatusText = text);
                LanScanResult result = await Task.Run(
                    () => LanDiscovery.Scan(port, progress, budget.Token));

                ApplyLanDevices(result.Devices);
                NetworkStatusText = result.Summary;
                return result;
            }
            catch (Exception ex)
            {
                NetworkStatusText = "The network scan failed: " + ex.Message;
                return new LanScanResult(false, NetworkStatusText, Array.Empty<LanDevice>(), Array.Empty<string>());
            }
            finally
            {
                IsNetworkBusy = false;
            }
        }

        private void ApplyLanDevices(IReadOnlyList<LanDevice> devices)
        {
            string? previous = SelectedLanDevice?.AddressText;

            LanDevices.Clear();
            foreach (LanDevice device in devices)
            {
                LanDevices.Add(device);
            }

            LanDevice? selection = previous is null
                ? null
                : LanDevices.FirstOrDefault(device =>
                    string.Equals(device.AddressText, previous, StringComparison.OrdinalIgnoreCase));

            SelectedLanDevice = selection ?? LanDiscovery.ChooseControllerDevice(LanDevices, null);
            OnPropertyChanged(nameof(HasLanDevices));
        }

        [RelayCommand(CanExecute = nameof(CanScanWifi))]
        private async Task ScanWifiAsync()
        {
            if (IsNetworkBusy || IsDetecting)
            {
                return;
            }

            IsNetworkBusy = true;
            WifiStatusText = "Scanning the Wi-Fi networks in range...";
            try
            {
                using var budget = new CancellationTokenSource(WifiScanBudget);
                WifiScanResult result = await Task.Run(() => WifiController.Scan(null, budget.Token));
                ApplyWifiNetworks(result.Networks);
                WifiStatusText = result.Summary;
                Message(result.Summary);
            }
            catch (Exception ex)
            {
                WifiStatusText = "The Wi-Fi scan failed: " + ex.Message;
                Message(WifiStatusText, isError: true);
            }
            finally
            {
                IsNetworkBusy = false;
            }
        }

        private async Task<WifiJoinOutcome> JoinControllerWifiAsync()
        {
            if (IsNetworkBusy)
            {
                return WifiJoinOutcome.Failed("Another Wi-Fi operation is already running.", Array.Empty<WifiNetwork>());
            }

            IsNetworkBusy = true;
            WifiStatusText = "Searching for the SyncBox Wi-Fi network...";
            string? preferredSsid = SelectedWifiNetwork?.Ssid;
            string password = WifiPassword;

            try
            {
                using var budget = new CancellationTokenSource(WifiJoinBudget);
                var progress = new Progress<string>(text => WifiStatusText = text);
                WifiJoinOutcome outcome = await Task.Run(
                    () => WifiController.JoinController(preferredSsid, password, progress, budget.Token));

                ApplyWifiNetworks(outcome.Networks);
                WifiStatusText = outcome.Summary;
                return outcome;
            }
            catch (Exception ex)
            {
                WifiStatusText = "The Wi-Fi connection failed: " + ex.Message;
                return WifiJoinOutcome.Failed(WifiStatusText, Array.Empty<WifiNetwork>());
            }
            finally
            {
                IsNetworkBusy = false;
            }
        }

        private void ApplyWifiNetworks(IReadOnlyList<WifiNetwork> networks)
        {
            // Every network in range is listed so the names are actually visible; the
            // SyncBox ones are sorted to the top and marked by WifiDiscovery.
            IReadOnlyList<WifiNetwork> ordered = WifiDiscovery.SortForDisplay(networks);
            string? previous = SelectedWifiNetwork?.Ssid;

            AvailableWifiNetworks.Clear();
            foreach (WifiNetwork network in ordered)
            {
                AvailableWifiNetworks.Add(network);
            }

            WifiNetwork? selection = previous is null
                ? null
                : AvailableWifiNetworks.FirstOrDefault(network =>
                    string.Equals(network.Ssid, previous, StringComparison.OrdinalIgnoreCase));

            SelectedWifiNetwork = selection
                ?? AvailableWifiNetworks.FirstOrDefault(network => network.LooksLikeController)
                ?? AvailableWifiNetworks.FirstOrDefault();

            OnPropertyChanged(nameof(HasWifiNetworks));
        }

        /// <summary>
        /// The port is never chosen by hand: connecting runs the same handshake as
        /// Detect, so the controller is identified (and remembered) automatically.
        /// </summary>
        private async Task ConnectSerialAsync()
        {
            DetectionOutcome outcome = await DetectControllerAsync();
            if (!outcome.Found)
            {
                Message(outcome.Summary, isError: true);
                StatusText = "No controller";
                return;
            }

            SyncBoxDevice device = outcome.Device!;
            ComPort = device.PortName;
            IsControllerDetected = true;

            ISyncTransport transport;
            try
            {
                transport = new SerialTransport(device.PortName, LedLimits.FixedBaudRate);
                transport.Open();
            }
            catch (Exception ex)
            {
                Message(ex.Message, isError: true);
                StatusText = "Connect failed";
                return;
            }

            FinishConnect(transport, $"Controller answered the handshake: {device.FirmwareVersion} on {device.PortName}.");
        }

        private void FinishConnect(ISyncTransport transport, string note)
        {
            if (transport is SerialTransport serial)
            {
                serial.FrameReceived += OnDeviceFrame;
                serial.TextAckReceived += OnTextAck;
            }

            DisposeTransport();
            _transport = transport;
            IsConnected = true;
            ConnectionSummary = UseWifi ? transport.Name + " (unverified)" : transport.Name;
            StatusText = "Connected";
            Message(note);
            SaveSettings();
        }

        [RelayCommand(CanExecute = nameof(CanConnect))]
        private async Task DetectDeviceAsync()
        {
            DetectionOutcome outcome = await DetectControllerAsync();
            if (!outcome.Found)
            {
                IsControllerDetected = false;
                Message(outcome.Summary, isError: true);
                StatusText = "No controller";
                return;
            }

            ComPort = outcome.Device!.PortName;
            IsControllerDetected = true;
            Message(outcome.Summary);
        }

        private async Task<DetectionOutcome> DetectControllerAsync()
        {
            if (IsDetecting)
            {
                return new DetectionOutcome(false, "A port scan is already running.");
            }

            IReadOnlyList<string> ports = SerialTransport.AvailablePorts();
            if (ports.Count == 0)
            {
                return new DetectionOutcome(false, "No serial ports were found. Plug the controller in and press Detect.");
            }

            IsDetecting = true;
            string? preferred = ComPort;

            // One baud rate only, the one the controller is known to speak.
            IReadOnlyList<int> attempts = new[] { LedLimits.FixedBaudRate };

            Post(() => Message($"Scanning {ports.Count} port(s) at {LedLimits.FixedBaudRate:N0} baud for a Sync Box controller..."));

            using var budget = new CancellationTokenSource(ScanBudget);
            try
            {
                IReadOnlyList<SyncBoxDevice> found = await Task.Run(() => DeviceDiscovery.Scan(
                    ports,
                    attempts,
                    preferred,
                    ScanProbeTimeout,
                    budget.Token));

                if (found.Count == 0)
                {
                    return new DetectionOutcome(false, budget.IsCancellationRequested
                        ? $"The port scan hit its {ScanBudget.TotalSeconds:0}s budget before a controller answered. Close other apps using the port and try again."
                        : $"No controller answered on {string.Join(", ", ports)} at {LedLimits.FixedBaudRate:N0} baud. Check the cable and that the firmware runs at 1,000,000 baud.");
                }

                SyncBoxDevice device = found[0];
                return new DetectionOutcome(true,
                    found.Count == 1
                        ? $"Found {device.FirmwareVersion} on {device.PortName} @ {device.BaudRate}."
                        : $"Found {string.Join(", ", found.Select(d => d.PortName))}; using {device.PortName}.",
                    device);
            }
            catch (Exception ex)
            {
                return new DetectionOutcome(false, "Port detection failed: " + ex.Message);
            }
            finally
            {
                Post(() => IsDetecting = false);
            }
        }

        private void OnDeviceFrame(LedFrame frame)
        {
            if (frame.Kind != LedFrameKind.Ack)
            {
                return;
            }

            ReleaseAckWait();
        }

        /// <summary>The controller answered with the plain letter O instead of a frame.</summary>
        private void OnTextAck() => ReleaseAckWait();

        private void ReleaseAckWait()
        {
            try
            {
                _ackSignal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        [RelayCommand(CanExecute = nameof(CanStart))]
        private void Start()
        {
            if (_transport is null || !_transport.IsOpen)
            {
                Message("Connect a device before starting.", isError: true);
                return;
            }

            if (IsStreaming || IsBusy)
            {
                return;
            }

            if (RequireAck && UseWifi)
            {
                RequireAck = false;
                Message("UDP cannot acknowledge frames, so ACK waiting was turned off.", isError: true);
            }

            _ackAutoDisabled = false;
            StopAudioPreview(waitForExit: true);
            SwapAckSignal();
            _sampler.Configure(HorizontalLedCount, VerticalLedCount);
            _sampler.RequestReset();
            _equalizer.RequestReset();

            var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            IsBusy = true;
            IsStreaming = true;
            StatusText = "Streaming";
            Fps = 0;
            _lastNoteMs = 0;
            _frameClock.Restart();
            _loop = Task.Run(() => RunCaptureLoop(cancellation.Token), cancellation.Token);
        }

        [RelayCommand(CanExecute = nameof(CanStop))]
        private void Stop() => CancelLoop();

        private void CancelLoop()
        {
            CancellationTokenSource? cancellation = _cancellation;
            if (cancellation is null)
            {
                return;
            }

            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            StatusText = "Stopping";
        }

        private void SwapAckSignal() => _ackSignal = new SemaphoreSlim(0, 1);

        private IScreenSource OpenScreenSource()
        {
            if (UseGpu)
            {
                try
                {
                    var gpu = new GpuScreenCapture();
                    Post(() => CaptureInfo = DescribeSource(gpu));
                    return gpu;
                }
                catch (Exception ex)
                {
                    Post(() =>
                    {
                        UseGpu = false;
                        Message($"GPU capture unavailable ({ex.Message}). Falling back to CPU capture.", isError: true);
                    });
                }
            }

            var cpu = new CpuScreenCapture();
            Post(() => CaptureInfo = DescribeSource(cpu));
            return cpu;
        }

        private void RunCaptureLoop(CancellationToken token)
        {
            IScreenSource? source = null;
            IAudioSource? audioSource = null;
            ISyncTransport? transport = _transport;

            try
            {
                if (transport is null || !transport.IsOpen)
                {
                    throw new InvalidOperationException("The device connection is closed.");
                }

                int ledCount = _sampler.LedCount;
                var pixels = new byte[ledCount * 3];
                var screenPixels = new byte[ledCount * 3];
                var frame = new byte[LedProtocol.FrameSize(ledCount)];
                var settings = _render.Clone();
                var screenRawSettings = _render.Clone();
                var eqSettings = new EqualizerSettings();
                var audioScratch = new float[4096];
                var bandLevels = new double[AudioEqualizer.BandCount];
                var peakLevels = new double[AudioEqualizer.BandCount];

                int frames = 0;
                int missedAcks = 0;
                long lastReport = 0;
                long lastPreview = 0;
                long nextFrameDueMs = 0;
                bool ackEnabled = RequireAck;
                bool metersActive = false;
                string? lastTransportError = null;

                while (!token.IsCancellationRequested)
                {
                    int hCount = HorizontalLedCount;
                    int vCount = VerticalLedCount;
                    int desiredLedCount = (hCount + vCount) * 2;
                    if (desiredLedCount != ledCount)
                    {
                        _sampler.Configure(hCount, vCount);
                        ledCount = _sampler.LedCount;
                        pixels = new byte[ledCount * 3];
                        screenPixels = new byte[ledCount * 3];
                        frame = new byte[LedProtocol.FrameSize(ledCount)];
                        _sampler.RequestReset();
                        Post(() => Message($"Layout is now {ledCount} LEDs ({frame.Length} bytes per frame)."));
                    }

                    if (RequireAck != ackEnabled)
                    {
                        ackEnabled = RequireAck;
                        missedAcks = 0;
                    }

                    settings.CopyFrom(_render);
                    lock (_eqConfigLock)
                    {
                        eqSettings.CopyFrom(_equalizerSettings);
                    }

                    bool musicMode = UseMusicMode;
                    bool needScreen = !musicMode || eqSettings.VisualMode == EqualizerVisualMode.ScreenAndAudio;
                    bool frameProduced = false;

                    if (needScreen && source is null)
                    {
                        source = OpenScreenSource();
                    }

                    if (musicMode)
                    {
                        AudioCaptureKind desiredKind = UseMicrophone
                            ? AudioCaptureKind.Microphone
                            : AudioCaptureKind.SystemLoopback;

                        if (audioSource is not null && audioSource.Kind != desiredKind)
                        {
                            audioSource.Dispose();
                            audioSource = null;
                            _equalizer.Reset();
                        }

                        if (audioSource is null)
                        {
                            audioSource = new WasapiAudioCapture(desiredKind);
                            string endpointLabel = $"Streaming {audioSource.Name} ({audioSource.SampleRate / 1000.0:0.#} kHz)";
                            Post(() => AudioStatusText = endpointLabel);
                        }

                        while (true)
                        {
                            int read = audioSource.ReadSamples(audioScratch);
                            if (read <= 0)
                            {
                                break;
                            }

                            _equalizer.PushSamples(audioScratch.AsSpan(0, read));
                        }

                        string? audioError = audioSource.LastError;
                        if (!string.IsNullOrEmpty(audioError))
                        {
                            throw new InvalidOperationException(audioError);
                        }

                        _equalizer.Analyze(audioSource.SampleRate, eqSettings, bandLevels, peakLevels);

                        bool haveScreenColors = false;
                        if (eqSettings.VisualMode == EqualizerVisualMode.ScreenAndAudio && source is not null)
                        {
                            screenRawSettings.CopyFrom(settings);
                            screenRawSettings.Brightness = 1.0;
                            screenRawSettings.Gamma = 1.0;
                            CaptureRegion region = ResolveRegion();
                            if (source.TryBeginFrame(out CapturedSurface[] surfaces))
                            {
                                haveScreenColors = _sampler.Sample(surfaces, region, screenRawSettings, screenPixels);
                                source.EndFrame();
                            }
                        }

                        _equalizer.RenderLeds(
                            hCount,
                            vCount,
                            bandLevels,
                            peakLevels,
                            eqSettings,
                            haveScreenColors ? screenPixels : ReadOnlySpan<byte>.Empty,
                            pixels);

                        frameProduced = true;
                        metersActive = true;
                    }
                    else
                    {
                        if (audioSource is not null)
                        {
                            audioSource.Dispose();
                            audioSource = null;
                        }

                        if (metersActive)
                        {
                            metersActive = false;
                            Post(() =>
                            {
                                ClearEqualizerMeters();
                                AudioStatusText = "Ready — press Live preview to test audio, or START to stream to LEDs.";
                            });
                        }

                        CaptureRegion region = ResolveRegion();
                        if (source!.TryBeginFrame(out CapturedSurface[] surfaces))
                        {
                            frameProduced = _sampler.Sample(surfaces, region, settings, pixels);
                            source.EndFrame();
                        }
                        else
                        {
                            string? failure = source.LastError;
                            if (!string.IsNullOrEmpty(failure))
                            {
                                Post(() => Message(failure, isError: true));
                            }

                            if (token.WaitHandle.WaitOne(CaptureRetryDelayMs))
                            {
                                break;
                            }
                        }
                    }

                    if (frameProduced)
                    {
                        LedProtocol.WriteFrame(frame, LedFrameKind.Pixels, ledCount, pixels);
                        transport.Send(frame);
                        frames++;

                        string? transportError = transport.LastError;
                        if (!string.IsNullOrEmpty(transportError) &&
                            !string.Equals(transportError, lastTransportError, StringComparison.Ordinal))
                        {
                            lastTransportError = transportError;
                            Post(() => Message(transportError, isError: true));
                        }

                        if (ackEnabled)
                        {
                            if (_ackSignal.Wait(AckTimeoutMs))
                            {
                                missedAcks = 0;
                            }
                            else if (++missedAcks >= MaxConsecutiveAckMisses && !_ackAutoDisabled)
                            {
                                _ackAutoDisabled = true;
                                Post(() =>
                                {
                                    RequireAck = false;
                                    Message("The controller stopped acknowledging frames, so ACK waiting was turned off. Expected the letter O after every frame.", isError: true);
                                });
                            }
                        }

                        long clock = _frameClock.ElapsedMilliseconds;
                        if (clock - lastPreview >= PreviewIntervalMs)
                        {
                            lastPreview = clock;
                            byte[] snapshot = (byte[])pixels.Clone();
                            if (musicMode)
                            {
                                double[] bandsCopy = (double[])bandLevels.Clone();
                                double[] peaksCopy = (double[])peakLevels.Clone();
                                EqualizerPalette palette = eqSettings.Palette;
                                Post(() =>
                                {
                                    UpdatePreview(snapshot);
                                    UpdateEqualizerMeters(bandsCopy, peaksCopy, palette);
                                });
                            }
                            else
                            {
                                Post(() => UpdatePreview(snapshot));
                            }
                        }
                    }

                    long elapsed = _frameClock.ElapsedMilliseconds;
                    if (elapsed - lastReport >= FpsReportIntervalMs)
                    {
                        int value = frames;
                        frames = 0;
                        lastReport = elapsed;
                        Post(() => Fps = value);
                    }

                    int limit = TargetFps > 0 ? TargetFps : (musicMode ? 120 : 0);
                    if (limit > 0)
                    {
                        long interval = Math.Max(1, 1000 / limit);
                        if (nextFrameDueMs == 0)
                        {
                            nextFrameDueMs = elapsed;
                        }

                        long wait = nextFrameDueMs - elapsed;
                        if (wait > 0)
                        {
                            if (token.WaitHandle.WaitOne((int)Math.Min(wait, 100)))
                            {
                                break;
                            }
                        }
                        else
                        {
                            nextFrameDueMs = elapsed;
                        }

                        nextFrameDueMs += interval;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Post(() =>
                {
                    Message("Capture stopped: " + ex.Message, isError: true);
                    StatusText = "Faulted";
                });
            }
            finally
            {
                audioSource?.Dispose();
                source?.Dispose();

                string? transportError = transport?.LastError;
                if (!string.IsNullOrEmpty(transportError))
                {
                    Post(() => Message(transportError, isError: true));
                }

                Post(() =>
                {
                    ClearEqualizerMeters();
                    AudioStatusText = "Ready — press Live preview to test audio, or START to stream to LEDs.";
                    IsStreaming = false;
                    IsBusy = false;
                    Fps = 0;
                    StatusText = "Stopped";
                });
            }
        }

        private CaptureRegion ResolveRegion()
        {
            if (CaptureWholeDesktop)
            {
                return default;
            }

            WindowInfo? window = SelectedWindow;
            if (window is not null && WindowCatalog.TryGetVisibleRegion(window, out CaptureRegion region))
            {
                return region;
            }

            ThrottledNote("The selected window is hidden, minimized or closed, so the whole desktop is captured instead.");
            return default;
        }

        private void ThrottledNote(string text)
        {
            long now = _frameClock.ElapsedMilliseconds;
            if (now - _lastNoteMs < NoteIntervalMs)
            {
                return;
            }

            _lastNoteMs = now;
            Post(() => Message(text));
        }

        private static string DescribeSource(IScreenSource source) => source switch
        {
            GpuScreenCapture gpu => $"{gpu.Name} - {gpu.OutputCount} output(s), {gpu.RecoveryCount} recovery event(s)",
            _ => source.Name
        };

        private void RebuildPreview()
        {
            int total = TotalLedCount;
            while (LedPreviewItems.Count > total)
            {
                LedPreviewItems.RemoveAt(LedPreviewItems.Count - 1);
            }

            while (LedPreviewItems.Count < total)
            {
                LedPreviewItems.Add(new LedPreviewItem(LedPreviewItems.Count));
            }
        }

        private void UpdatePreview(byte[] pixels)
        {
            int count = Math.Min(LedPreviewItems.Count, pixels.Length / 3);
            for (int i = 0; i < count; i++)
            {
                LedPreviewItems[i].SetColor(pixels[i * 3], pixels[(i * 3) + 1], pixels[(i * 3) + 2]);
            }
        }

        [RelayCommand]
        private void ResetTuning()
        {
            var defaults = new AppSettings();
            GlobalBrightness = defaults.Brightness;
            Gamma = defaults.Gamma;
            Saturation = defaults.Saturation;
            Smoothing = defaults.Smoothing;
            BarThreshold = defaults.BarThreshold;
            AverageSize = defaults.AverageSize;
            Message("Tuning reset to defaults.");
        }

        [RelayCommand]
        private void ResetEqualizer()
        {
            var defaults = new AppSettings();
            _applyingPreset = true;
            try
            {
                SelectedEqualizerPreset = EqualizerPresets.FlatName;
                for (int i = 0; i < EqualizerBands.Count; i++)
                {
                    EqualizerBands[i].GainDb = 0.0;
                }
            }
            finally
            {
                _applyingPreset = false;
            }

            AudioSensitivity = defaults.AudioSensitivity;
            AudioNoiseGate = defaults.AudioNoiseGate;
            AudioSmoothing = defaults.AudioSmoothing;
            _equalizer.RequestReset();
            Message("Equalizer reset to flat response.");
        }

        [RelayCommand(CanExecute = nameof(CanToggleAudioPreview))]
        private void ToggleAudioPreview()
        {
            if (IsAudioPreview)
            {
                StopAudioPreview(waitForExit: false);
                AudioStatusText = "Audio preview stopped.";
                return;
            }

            if (IsStreaming || IsBusy)
            {
                return;
            }

            StopAudioPreview(waitForExit: true);
            _equalizer.RequestReset();

            var cts = new CancellationTokenSource();
            _audioPreviewCancellation = cts;
            IsAudioPreview = true;
            AudioStatusText = "Opening Windows audio endpoint...";
            _audioPreviewLoop = Task.Run(() => RunAudioPreviewLoop(cts.Token), cts.Token);
        }

        private void StopAudioPreview(bool waitForExit)
        {
            CancellationTokenSource? cts = _audioPreviewCancellation;
            Task? loop = _audioPreviewLoop;
            _audioPreviewCancellation = null;
            _audioPreviewLoop = null;

            if (cts is not null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            if (waitForExit && loop is not null)
            {
                try
                {
                    loop.Wait(TimeSpan.FromMilliseconds(800));
                }
                catch
                {
                }
            }

            cts?.Dispose();
            IsAudioPreview = false;
            ClearEqualizerMeters();
        }

        private void RunAudioPreviewLoop(CancellationToken token)
        {
            IAudioSource? audioSource = null;
            var scratch = new float[4096];
            var bandLevels = new double[AudioEqualizer.BandCount];
            var peakLevels = new double[AudioEqualizer.BandCount];
            var eqSettings = new EqualizerSettings();

            try
            {
                while (!token.IsCancellationRequested)
                {
                    AudioCaptureKind desiredKind = UseMicrophone
                        ? AudioCaptureKind.Microphone
                        : AudioCaptureKind.SystemLoopback;

                    if (audioSource is not null && audioSource.Kind != desiredKind)
                    {
                        audioSource.Dispose();
                        audioSource = null;
                        _equalizer.Reset();
                    }

                    if (audioSource is null)
                    {
                        audioSource = new WasapiAudioCapture(desiredKind);
                        string label = $"Previewing {audioSource.Name} ({audioSource.SampleRate / 1000.0:0.#} kHz)";
                        Post(() => AudioStatusText = label);
                    }

                    while (true)
                    {
                        int read = audioSource.ReadSamples(scratch);
                        if (read <= 0)
                        {
                            break;
                        }

                        _equalizer.PushSamples(scratch.AsSpan(0, read));
                    }

                    string? audioError = audioSource.LastError;
                    if (!string.IsNullOrEmpty(audioError))
                    {
                        throw new InvalidOperationException(audioError);
                    }

                    lock (_eqConfigLock)
                    {
                        eqSettings.CopyFrom(_equalizerSettings);
                    }

                    int hCount = HorizontalLedCount;
                    int vCount = VerticalLedCount;
                    int ledCount = (hCount + vCount) * 2;
                    var pixels = new byte[ledCount * 3];

                    _equalizer.Analyze(audioSource.SampleRate, eqSettings, bandLevels, peakLevels);
                    _equalizer.RenderLeds(hCount, vCount, bandLevels, peakLevels, eqSettings, ReadOnlySpan<byte>.Empty, pixels);

                    double[] bandsCopy = (double[])bandLevels.Clone();
                    double[] peaksCopy = (double[])peakLevels.Clone();
                    EqualizerPalette palette = eqSettings.Palette;

                    Post(() =>
                    {
                        UpdatePreview(pixels);
                        UpdateEqualizerMeters(bandsCopy, peaksCopy, palette);
                    });

                    if (token.WaitHandle.WaitOne(33))
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Post(() =>
                {
                    IsAudioPreview = false;
                    ClearEqualizerMeters();
                    AudioStatusText = "Audio preview unavailable: " + ex.Message;
                    Message(AudioStatusText, isError: true);
                });
            }
            finally
            {
                audioSource?.Dispose();
            }
        }

        private void UpdateEqualizerMeters(double[] levels, double[] peaks, EqualizerPalette palette)
        {
            int count = Math.Min(EqualizerBands.Count, Math.Min(levels.Length, peaks.Length));
            for (int i = 0; i < count; i++)
            {
                double pos = count <= 1 ? 0.5 : (double)i / (count - 1);
                Color color = SamplePaletteSrgb(palette, pos, Math.Max(0.35, levels[i]));
                EqualizerBands[i].UpdateMeter(levels[i], peaks[i], color);
            }
        }

        private void ClearEqualizerMeters()
        {
            EqualizerPalette palette = SelectedPaletteOption?.Palette ?? EqualizerPalette.Neon;
            int count = EqualizerBands.Count;
            for (int i = 0; i < count; i++)
            {
                double pos = count <= 1 ? 0.5 : (double)i / (count - 1);
                Color color = SamplePaletteSrgb(palette, pos, 0.45);
                EqualizerBands[i].UpdateMeter(0.0, 0.0, color);
            }
        }

        private void UpdateEqualizerBandPaletteColors()
        {
            EqualizerPalette palette = SelectedPaletteOption?.Palette ?? EqualizerPalette.Neon;
            int count = EqualizerBands.Count;
            for (int i = 0; i < count; i++)
            {
                double pos = count <= 1 ? 0.5 : (double)i / (count - 1);
                Color color = SamplePaletteSrgb(palette, pos, 0.6);
                EqualizerBands[i].SetAccentColor(color);
            }
        }

        private static Color SamplePaletteSrgb(EqualizerPalette palette, double position, double intensity)
        {
            AudioEqualizer.EvaluatePalette(palette, position, intensity, out double rLin, out double gLin, out double bLin);
            return Color.FromRgb(LinearToSrgbByte(rLin), LinearToSrgbByte(gLin), LinearToSrgbByte(bLin));
        }

        private static byte LinearToSrgbByte(double linear)
        {
            double clamped = Math.Clamp(linear, 0.0, 1.0);
            double encoded = clamped <= 0.0031308
                ? clamped * 12.92
                : (1.055 * Math.Pow(clamped, 1.0 / 2.4)) - 0.055;
            return (byte)Math.Clamp((int)Math.Round(encoded * 255.0), 0, 255);
        }

        [RelayCommand]
        private void ResetSmoothing() => _sampler.RequestReset();

        [RelayCommand]
        private void PersistSettings()
        {
            StatusText = _settingsService.TrySave(CaptureSettings())
                ? "Settings saved."
                : "Settings could not be saved.";
        }

        private void SaveSettings() => _settingsService.TrySave(CaptureSettings());

        private void Message(string text, bool isError = false)
        {
            MessageText = text;
            HasError = isError;
            if (isError && !IsStreaming)
            {
                StatusText = "Error";
            }
        }

        private static void Post(Action action)
        {
            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
            {
                return;
            }

            if (dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                dispatcher.InvokeAsync(action);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopAudioPreview(waitForExit: true);
            CancelLoop();

            try
            {
                _loop?.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
            }

            DisposeTransport();
            _cancellation?.Dispose();
            _cancellation = null;
            SaveSettings();
        }

        private void DisposeTransport()
        {
            ISyncTransport? transport = _transport;
            _transport = null;
            if (transport is SerialTransport serial)
            {
                serial.FrameReceived -= OnDeviceFrame;
                serial.TextAckReceived -= OnTextAck;
            }

            transport?.Dispose();
        }
    }

    public sealed class LedPreviewItem : ObservableObject
    {
        public LedPreviewItem(int index)
        {
            Index = index;
            Brush = new SolidColorBrush(Colors.Black);
        }

        public int Index { get; }

        public SolidColorBrush Brush { get; }

        public void SetColor(byte red, byte green, byte blue)
        {
            Color color = Color.FromRgb(red, green, blue);
            if (Brush.Color != color)
            {
                Brush.Color = color;
                OnPropertyChanged(nameof(Brush));
            }
        }
    }

    public sealed class EqualizerVisualModeOption
    {
        public EqualizerVisualModeOption(EqualizerVisualMode mode, string displayName)
        {
            Mode = mode;
            DisplayName = displayName;
        }

        public EqualizerVisualMode Mode { get; }

        public string DisplayName { get; }

        public override string ToString() => DisplayName;
    }

    public sealed class EqualizerPaletteOption
    {
        public EqualizerPaletteOption(EqualizerPalette palette, string displayName)
        {
            Palette = palette;
            DisplayName = displayName;
        }

        public EqualizerPalette Palette { get; }

        public string DisplayName { get; }

        public override string ToString() => DisplayName;
    }

    public sealed class EqualizerBandViewModel : ObservableObject
    {
        public const double MaxMeterPixels = 96.0;

        private readonly Action<int, double> _onGainChanged;
        private double _gainDb;
        private double _level;
        private double _peak;

        public EqualizerBandViewModel(EqualizerBandSpec spec, Action<int, double> onGainChanged)
        {
            Index = spec.Index;
            FrequencyLabel = spec.Label;
            Description = spec.Description;
            _onGainChanged = onGainChanged;
            BarBrush = new SolidColorBrush(Color.FromRgb(168, 85, 247));
        }

        public int Index { get; }

        public string FrequencyLabel { get; }

        public string Description { get; }

        public SolidColorBrush BarBrush { get; }

        public double GainDb
        {
            get => _gainDb;
            set
            {
                double safe = double.IsFinite(value) ? value : 0.0;
                double clamped = Math.Round(Math.Clamp(safe, EqualizerSettings.MinGainDb, EqualizerSettings.MaxGainDb), 1);
                if (SetProperty(ref _gainDb, clamped))
                {
                    OnPropertyChanged(nameof(GainText));
                    _onGainChanged(Index, clamped);
                }
            }
        }

        public string GainText => _gainDb > 0.05
            ? $"+{_gainDb:0}"
            : _gainDb < -0.05
                ? $"{_gainDb:0}"
                : "0";

        public double Level => _level;

        public double Peak => _peak;

        public double BarHeight => Math.Round(_level * MaxMeterPixels, 1);

        public Thickness PeakMargin => new(
            2,
            0,
            2,
            Math.Clamp(Math.Round(_peak * (MaxMeterPixels - 3.0), 1), 0.0, MaxMeterPixels - 3.0));

        public Visibility PeakVisibility => _peak > 0.02 ? Visibility.Visible : Visibility.Collapsed;

        public void SetAccentColor(Color color)
        {
            if (BarBrush.Color != color)
            {
                BarBrush.Color = color;
                OnPropertyChanged(nameof(BarBrush));
            }
        }

        public void UpdateMeter(double level, double peak, Color color)
        {
            double clampedLevel = Math.Clamp(level, 0.0, 1.0);
            double clampedPeak = Math.Clamp(peak, 0.0, 1.0);

            if (Math.Abs(_level - clampedLevel) > 0.002)
            {
                _level = clampedLevel;
                OnPropertyChanged(nameof(Level));
                OnPropertyChanged(nameof(BarHeight));
            }

            if (Math.Abs(_peak - clampedPeak) > 0.002)
            {
                _peak = clampedPeak;
                OnPropertyChanged(nameof(Peak));
                OnPropertyChanged(nameof(PeakMargin));
                OnPropertyChanged(nameof(PeakVisibility));
            }

            SetAccentColor(color);
        }
    }
}