using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBox.I18n;
using SyncBox.Services;

namespace SyncBox.ViewModels
{
    public sealed partial class MainViewModel : ObservableObject, IDisposable
    {
        private const int AckTimeoutMs = 12;
        private const int WifiAckTimeoutMs = 40;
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

        /// <summary>Handshake wait when a specific candidate address is probed.</summary>
        private static readonly TimeSpan WifiProbeTimeout = TimeSpan.FromMilliseconds(700);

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
        private bool _wifiAutoConnectRunning;
        private readonly CancellationTokenSource _wifiAutoConnectCancellation = new();

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(StartCommand))]
        [NotifyCanExecuteChangedFor(nameof(ToggleConnectionCommand))]
        [NotifyPropertyChangedFor(nameof(ConnectButtonText))]
        [NotifyPropertyChangedFor(nameof(ConnectionStatusShort))]
        [NotifyPropertyChangedFor(nameof(SidebarDeviceName))]
        [NotifyPropertyChangedFor(nameof(SidebarDeviceAddress))]
        private bool isConnected;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(StartCommand))]
        [NotifyCanExecuteChangedFor(nameof(StopCommand))]
        [NotifyCanExecuteChangedFor(nameof(ToggleConnectionCommand))]
        [NotifyCanExecuteChangedFor(nameof(ToggleAudioPreviewCommand))]
        [NotifyPropertyChangedFor(nameof(IsSyncActive))]
        [NotifyPropertyChangedFor(nameof(HeroSyncButtonText))]
        [NotifyPropertyChangedFor(nameof(HeroSyncIcon))]
        [NotifyPropertyChangedFor(nameof(CanClickPreviewLeds))]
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

        /// <summary>
        /// Connect the moment the controller answers on the Wi-Fi network, the way USB
        /// connects as soon as the serial handshake comes back.
        /// </summary>
        [ObservableProperty]
        private bool autoConnectController = true;

        [ObservableProperty]
        private string wifiPassword = string.Empty;

        [ObservableProperty]
        private string wifiStatusText = Translator.S("Scan to list the Wi-Fi networks in range.");

        [ObservableProperty]
        private WifiNetwork? selectedWifiNetwork;

        [ObservableProperty]
        private string networkStatusText = Translator.S("Scan to list the devices connected to your router.");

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
        private int port = TcpDiscovery.DefaultPort;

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
        [NotifyPropertyChangedFor(nameof(LedModeShort))]
        private bool useMusicMode;

        [ObservableProperty]
        private bool useMicrophone;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AudioPreviewButtonText))]
        [NotifyPropertyChangedFor(nameof(IsSyncActive))]
        [NotifyPropertyChangedFor(nameof(HeroSyncButtonText))]
        [NotifyPropertyChangedFor(nameof(HeroSyncIcon))]
        private bool isAudioPreview;

        [ObservableProperty]
        private int selectedTabIndex;

        [ObservableProperty]
        private bool isDarkTheme;

        /// <summary>
        /// True while the interface is Persian, which is the default. The text of the
        /// window is built once, at load time, so a change takes effect on the next start.
        /// </summary>
        [ObservableProperty]
        private bool usePersianLanguage = true;

        [ObservableProperty]
        private string selectedHomeColorMode = "Auto";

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
            VisualizerPreviewBars = new ObservableCollection<VisualizerBarItem>();

            for (int i = 0; i < VisualizerBarCount; i++)
            {
                VisualizerPreviewBars.Add(new VisualizerBarItem(i));
            }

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

            HomeColorModes = new[]
            {
                "Auto",
                "SyncBox Neon",
                "Classic VU",
                "Spectrum Rainbow",
                "Fire",
                "Ocean"
            };

            EqualizerPresetNames = EqualizerPresets.AllNames;

            foreach (EqualizerBandSpec spec in AudioEqualizer.Bands)
            {
                EqualizerBands.Add(new EqualizerBandViewModel(spec, OnBandGainChanged));
            }

            SelectedVisualModeOption = VisualModeOptions[0];
            SelectedPaletteOption = PaletteOptions[0];

            ApplySettings(_settingsService.Load());
            ThemePalette.Apply(IsDarkTheme);
            UpdateEqualizerBandPaletteColors();
            SetIdleVisualizerWave();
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
                if (AutoConnectController)
                {
                    // The automatic connect runs the same scan, so one search is enough.
                    ScheduleWifiAutoConnect();
                }
                else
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
        }

        public ObservableCollection<LanDevice> LanDevices { get; }

        public ObservableCollection<WifiNetwork> AvailableWifiNetworks { get; }

        public ObservableCollection<WindowInfo> ActiveWindows { get; }

        public ObservableCollection<LedPreviewItem> LedPreviewItems { get; }

        // The preview is drawn as a monitor with the strip around it, so each edge reads its
        // own slice of LedPreviewItems. Bottom and left are reversed because the strip runs
        // clockwise: their leftmost/topmost cell is the highest index.
        public ObservableCollection<LedPreviewItem> TopPreviewItems { get; } = new();

        public ObservableCollection<LedPreviewItem> RightPreviewItems { get; } = new();

        public ObservableCollection<LedPreviewItem> BottomPreviewItems { get; } = new();

        public ObservableCollection<LedPreviewItem> LeftPreviewItems { get; } = new();

        public const int PreviewBarCount = 28;

        /// <summary>Bars drawn by the Home visualizer strip.</summary>
        public const int VisualizerBarCount = 28;

        public ObservableCollection<EqualizerBandViewModel> EqualizerBands { get; }

        public ObservableCollection<VisualizerBarItem> VisualizerPreviewBars { get; }

        public IReadOnlyList<EqualizerVisualModeOption> VisualModeOptions { get; }

        public IReadOnlyList<EqualizerPaletteOption> PaletteOptions { get; }

        public IReadOnlyList<string> HomeColorModes { get; }

        public IReadOnlyList<string> EqualizerPresetNames { get; }

        public bool HasWifiNetworks => AvailableWifiNetworks.Count > 0;

        public bool HasLanDevices => LanDevices.Count > 0;

        public int TotalLedCount => (HorizontalLedCount + VerticalLedCount) * 2;

        public int FrameByteSize => LedProtocol.FrameSize(TotalLedCount);

        public string SettingsPath => _settingsService.FilePath;

        public string ConnectButtonText => IsConnected ? "DISCONNECT" : "CONNECT";

        public string ConnectionStatusShort => IsConnected ? "Connected" : "Disconnected";

        public string ConnectionTypeShort => UseWifi ? "Wi-Fi" : "USB Serial";

        public string DeviceEndpointLabel => UseWifi ? "Controller IP" : "Serial Port";

        public string DeviceEndpointValue => UseWifi
            ? (string.IsNullOrWhiteSpace(IpAddress) ? "Auto-find" : $"{IpAddress}:{Port}")
            : (string.IsNullOrWhiteSpace(ComPort) ? "Auto (1M)" : ComPort);

        /// <summary>
        /// One line that explains the link. Wi-Fi is the firmware's Telnet server on TCP
        /// port 23, so there is no baud rate at all in that mode; only the serial link has
        /// the fixed 2,000,000 rate.
        /// </summary>
        public string TransportHint => UseWifi
            ? Translator.S("Wi-Fi / Telnet (TCP 23) \u00B7 no baud rate \u2014 frames go at network speed")
            : Translator.S("USB serial \u00B7 fixed 2,000,000 baud");

        public string SidebarDeviceName => !string.IsNullOrWhiteSpace(DeviceVersionText)
            ? DeviceVersionText
            : (UseWifi ? "ESP Device" : "Sync Box");

        public string SidebarDeviceAddress => UseWifi
            ? DeviceEndpointValue
            : (string.IsNullOrWhiteSpace(ComPort) ? "USB 1M baud" : ComPort);

        public string LedModeShort => UseMusicMode ? "Music Equalizer" : "Screen Capture";

        public bool IsSyncActive => IsStreaming || IsAudioPreview;

        public string HeroSyncButtonText => IsStreaming
            ? "Stop Syncing"
            : (IsAudioPreview ? "Stop Preview" : "Start Syncing");

        public string HeroSyncIcon => IsSyncActive ? "\u25A0" : "\u25B6";

        public string BrightnessPercentText => $"{(int)Math.Round(GlobalBrightness * 100.0)}%";

        public int SpeedPercent
        {
            get => Math.Clamp((int)Math.Round((1.0 - Smoothing) * 100.0), 5, 100);
            set
            {
                int clamped = Math.Clamp(value, 5, 100);
                double targetSmoothing = Math.Clamp(1.0 - (clamped / 100.0), 0.0, 0.95);
                Smoothing = targetSmoothing;
                AudioSmoothing = targetSmoothing;
                OnPropertyChanged(nameof(SpeedPercent));
                OnPropertyChanged(nameof(SpeedPercentText));
            }
        }

        public string SpeedPercentText => $"{SpeedPercent}%";

        public string TargetFpsText => TargetFps <= 0 ? "Unlimited" : TargetFps + " FPS";

        public string SyncModeDescription => UseMusicMode
            ? "Equalizes live PC audio across 10 frequency bands and drives the LED ring."
            : "Captures the screen or an application window and streams its perimeter colours.";

        public string AudioPreviewButtonText => IsAudioPreview ? "Stop preview" : "Live preview";

        public string ControllerStatusText => !IsControllerDetected
            ? "No controller found"
            : UseWifi
                ? (string.IsNullOrWhiteSpace(IpAddress) ? "Controller detected" : $"Sync Box on {IpAddress}")
                : string.IsNullOrWhiteSpace(ComPort)
                    ? "Controller detected"
                    : $"Sync Box on {ComPort}";

        /// <summary>The preview cells are only clickable while the capture is not driving them.</summary>
        public bool CanClickPreviewLeds => !IsStreaming;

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
                return;
            }

            OnPropertyChanged(nameof(BrightnessPercentText));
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
                return;
            }

            OnPropertyChanged(nameof(SpeedPercent));
            OnPropertyChanged(nameof(SpeedPercentText));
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
                return;
            }

            OnPropertyChanged(nameof(DeviceEndpointValue));
        }

        partial void OnIsCinematicModeChanged(bool value) => _render.Cinematic = value;

        partial void OnComPortChanged(string value)
        {
            OnPropertyChanged(nameof(ControllerStatusText));
            OnPropertyChanged(nameof(DeviceEndpointValue));
            OnPropertyChanged(nameof(SidebarDeviceAddress));
        }

        partial void OnIpAddressChanged(string value)
        {
            OnPropertyChanged(nameof(DeviceEndpointValue));
            OnPropertyChanged(nameof(SidebarDeviceAddress));
            OnPropertyChanged(nameof(ControllerStatusText));
        }

        partial void OnDeviceVersionTextChanged(string value) => OnPropertyChanged(nameof(SidebarDeviceName));

        partial void OnUsePersianLanguageChanged(bool value)
        {
            if (!_initialized)
            {
                return;
            }

            SaveSettings();
            Message("Language saved. Restart SyncBox to see the new language.");
        }

        partial void OnIsDarkThemeChanged(bool value)
        {
            ThemePalette.Apply(value);
            if (_initialized)
            {
                SaveSettings();
            }
        }

        partial void OnSelectedHomeColorModeChanged(string value)
        {
            EqualizerPalette? targetPalette = value switch
            {
                "SyncBox Neon" => EqualizerPalette.Neon,
                "Classic VU" => EqualizerPalette.ClassicVu,
                "Spectrum Rainbow" => EqualizerPalette.Rainbow,
                "Fire" => EqualizerPalette.Fire,
                "Ocean" => EqualizerPalette.Ocean,
                _ => null
            };

            if (targetPalette.HasValue)
            {
                EqualizerPaletteOption? match = PaletteOptions.FirstOrDefault(p => p.Palette == targetPalette.Value);
                if (match is not null && SelectedPaletteOption != match)
                {
                    SelectedPaletteOption = match;
                }

                if (_initialized && !IsStreaming && !IsAudioPreview)
                {
                    SetIdleVisualizerWave();
                }
            }
            else if (_initialized && !IsStreaming && !IsAudioPreview)
            {
                SetIdleVisualizerWave();
            }
        }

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
                if (!IsStreaming && !IsAudioPreview && !string.Equals(SelectedHomeColorMode, "Auto", StringComparison.Ordinal))
                {
                    SetIdleVisualizerWave();
                }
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
            OnPropertyChanged(nameof(ConnectionTypeShort));
            OnPropertyChanged(nameof(DeviceEndpointLabel));
            OnPropertyChanged(nameof(DeviceEndpointValue));
            OnPropertyChanged(nameof(TransportHint));
            OnPropertyChanged(nameof(ControllerStatusText));
            OnPropertyChanged(nameof(SidebarDeviceName));
            OnPropertyChanged(nameof(SidebarDeviceAddress));

            if (!value || !_initialized || IsConnected || IsNetworkBusy || IsDetecting)
            {
                return;
            }

            if (AutoConnectController)
            {
                // One automatic search finds the controller and fills the lists.
                ScheduleWifiAutoConnect();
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
            AutoConnectController = sanitized.AutoConnectController;
            UsePersianLanguage = Translator.Normalize(sanitized.Language) == Translator.Persian;
            WifiPassword = sanitized.WifiPassword;
            HorizontalLedCount = LedLimits.Clamp(sanitized.HorizontalLedCount);
            VerticalLedCount = LedLimits.Clamp(sanitized.VerticalLedCount);
            ComPort = sanitized.ComPort;
            IpAddress = sanitized.IpAddress;
            // There is no port field any more: the firmware serves its Telnet server on 23, so
            // a stale value in an old settings file must not block the automatic connect.
            Port = TcpDiscovery.DefaultPort;
            GlobalBrightness = Math.Clamp(sanitized.Brightness, 0.0, 1.0);
            Gamma = Math.Clamp(sanitized.Gamma, 0.2, 5.0);
            Saturation = Math.Clamp(sanitized.Saturation, 0.0, 3.0);
            Smoothing = Math.Clamp(sanitized.Smoothing, 0.0, 0.98);
            BarThreshold = Math.Clamp(sanitized.BarThreshold, 0.0, 0.5);
            AverageSize = Math.Clamp(sanitized.AverageSize, 1, 5);
            TargetFps = Math.Clamp(sanitized.TargetFps, 0, 240);

            UseMusicMode = sanitized.UseMusicMode;
            UseMicrophone = sanitized.UseMicrophone;
            IsDarkTheme = sanitized.IsDarkTheme;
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
                AutoConnectController = AutoConnectController,
                Language = UsePersianLanguage ? Translator.Persian : Translator.English,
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
                IsDarkTheme = IsDarkTheme,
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
                ConnectionSummary = Translator.S("Disconnected");
                StatusText = Translator.S("Disconnected");
                SaveSettings();
                return;
            }

            if (UseWifi)
            {
                await ConnectWifiAsync();
                return;
            }

            await ConnectSerialAsync();
        }

        public bool CanConnect() => !IsDetecting && !IsNetworkBusy;

        private async Task ConnectWifiAsync(bool automatic = false)
        {
            if (!LedLimits.IsValidPort(Port))
            {
                Message($"{Port} is not a valid port.", isError: true);
                return;
            }

            if (automatic)
            {
                StatusText = Translator.S("Searching on Wi-Fi...");
            }

            CancellationToken token = _wifiAutoConnectCancellation.Token;
            WifiControllerTarget? target;
            try
            {
                target = await FindWifiControllerAsync(
                    allowConfiguredAddress: !automatic,
                    allowAccessPointJoin: !automatic,
                    token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (target is null)
            {
                // The address is never typed in: the search tries the remembered address, the
                // network sweep and the controller's own access point before giving up.
                string message = "No Sync Box answered. Check that the controller is powered on and on the same router, then press CONNECT again.";
                NetworkStatusText = message;
                StatusText = Translator.S("No controller");
                Message(message, isError: true);
                return;
            }

            IpAddress = target.Address;
            Port = target.Port;
            IsControllerDetected = target.Confirmed;
            DeviceVersionText = target.FirmwareVersion ?? string.Empty;
            RememberWifiController(target);

            if (!LedLimits.IsValidIp(target.Address))
            {
                Message($"'{target.Address}' is not a valid IP address.", isError: true);
                return;
            }

            TcpTransport transport;
            try
            {
                transport = new TcpTransport(target.Address, target.Port);
                transport.Open();
            }
            catch (Exception ex)
            {
                Message(ex.Message, isError: true);
                StatusText = Translator.S("Connect failed");
                return;
            }

            // Repeat the status question on the streaming socket. TCP is a real connection,
            // so this says whether the Telnet server is the Sync Box firmware instead of
            // assuming it.
            NetworkStatusText = $"Talking to {target.Address}:{target.Port}...";
            HandshakeProbe link = await Task.Run(() => transport.Handshake(WifiProbeTimeout));
            bool verified = link.Answered || target.Confirmed;
            string? linkedVersion = link.FirmwareVersion ?? transport.ControllerVersion;
            if (!string.IsNullOrWhiteSpace(linkedVersion))
            {
                DeviceVersionText = linkedVersion!;
            }

            string note;
            if (link.FirmwareVersion is not null)
            {
                note = $"{target.Summary} The Telnet socket answered the status question with \"{link.FirmwareVersion}\" " +
                       $"and a dim-white test frame was sent; Wi-Fi has no baud rate.";
            }
            else if (link.Acknowledged)
            {
                note = $"{target.Summary} The Telnet socket answered the status question and a dim-white test frame " +
                       "was sent; Wi-Fi has no baud rate.";
            }
            else if (link.Answered)
            {
                note = $"{target.Summary} The Telnet socket answered, but not with the Sync Box banner. " +
                       "A dim-white test frame was still sent.";
            }
            else
            {
                note = $"{target.Summary} The Telnet socket is open on {target.Address}:{target.Port}, but the " +
                       "controller did not answer the status question. A dim-white test frame was sent anyway.";
            }

            FinishConnect(transport, note, verified);

            // One dim-white frame, sent after the receiver thread started so a firmware
            // acknowledgement is counted like any other frame. This is the visible proof
            // that the LED path works, not just the socket.
            transport.SendTestFrame(TotalLedCount);
        }

        /// <summary>
        /// Puts the address the controller answered from into the Device tab list, so the
        /// combo shows what was found even when it was reached without a full sweep.
        /// </summary>
        private void RememberWifiController(WifiControllerTarget target)
        {
            if (!IPAddress.TryParse(target.Address, out IPAddress? address))
            {
                return;
            }

            LanDevice? existing = LanDevices.FirstOrDefault(
                device => string.Equals(device.AddressText, target.Address, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                existing = new LanDevice(
                    address,
                    hostName: null,
                    macAddress: null,
                    vendor: null,
                    handshake: target.FirmwareVersion,
                    ledPortOpen: true,
                    service: null,
                    responded: true,
                    controllerAnswered: target.Confirmed);
                LanDevices.Add(existing);
                OnPropertyChanged(nameof(HasLanDevices));
            }

            SelectedLanDevice = existing;
        }

        /// <summary>
        /// The Wi-Fi version of USB Detect. The firmware exposes a Telnet server on TCP
        /// port 23 and answers the same <c>AF 05 D1</c> status question as the serial port
        /// with <c>Sync Box V1.0</c>, so every stage simply asks that exact question:
        /// first the address used last time, then the network sweep (names, MACs, ARP)
        /// with its best candidates probed in parallel, then the controller's own access
        /// point - and only on CONNECT, never automatically. No baud rate exists here.
        /// </summary>
        private async Task<WifiControllerTarget?> FindWifiControllerAsync(
            bool allowConfiguredAddress,
            bool allowAccessPointJoin,
            CancellationToken token)
        {
            int port = Port;

            // 1. The address used last time: a DHCP lease usually survives a restart.
            if (IPAddress.TryParse(IpAddress, out IPAddress? remembered))
            {
                NetworkStatusText = $"Asking {IpAddress}:{port} for the Sync Box status banner...";
                HandshakeProbe probe = await TcpDiscovery.ProbeAsync(remembered, port, WifiProbeTimeout, token);
                if (probe.Answered)
                {
                    return WifiControllerTarget.FromProbe(IpAddress, port, $"The controller at {IpAddress}", probe);
                }
            }

            token.ThrowIfCancellationRequested();

            // 2. TCP has no broadcast, so the sweep supplies the candidates: the controller
            //    by name when it is visible, otherwise the few rows that could be an ESP.
            if (AutoFindOnNetwork)
            {
                LanScanResult scan = await ScanNetworkAsync(token);
                LanDevice? device = LanDiscovery.ChooseControllerDevice(
                    scan.Devices,
                    SelectedLanDevice?.AddressText ?? IpAddress);

                if (device is not null)
                {
                    SelectedLanDevice = device;
                    IpAddress = device.AddressText;
                    NetworkStatusText = $"Asking {device.AddressText}:{port} for the Sync Box status banner...";

                    HandshakeProbe probe = await TcpDiscovery.ProbeAsync(
                        device.Address, port, WifiProbeTimeout, token);

                    if (probe.Answered)
                    {
                        return WifiControllerTarget.FromLanDevice(device, probe, port);
                    }
                }

                // No name/MAC match, or the named row stayed silent: ask the plausible
                // rows directly. Only a real banner reply counts, so another ESP device
                // is never mistaken for the controller.
                WifiControllerTarget? answered = await ProbeLanCandidatesAsync(scan.Devices, port, token);
                if (answered is not null)
                {
                    return answered;
                }

                if (scan.Devices.Count > 0)
                {
                    NetworkStatusText = scan.Summary + " None of those devices answered the Sync Box status question.";
                }
            }

            token.ThrowIfCancellationRequested();

            // 3. Nothing on the router answered: the controller may be running its own
            //    access point instead. Joining a network changes this PC's connection, so
            //    it only happens on a manual CONNECT.
            if (allowAccessPointJoin && AutoDetectWifi)
            {
                WifiJoinOutcome outcome = await JoinControllerWifiAsync();
                if (outcome.Joined && LedLimits.IsValidIp(outcome.ControllerAddress))
                {
                    string address = outcome.ControllerAddress!;
                    IpAddress = address;
                    HandshakeProbe probe = IPAddress.TryParse(address, out IPAddress? apAddress)
                        ? await TcpDiscovery.ProbeAsync(apAddress, port, WifiProbeTimeout, token)
                        : HandshakeProbe.Silent;

                    return WifiControllerTarget.FromProbe(address, port, outcome.Summary, probe);
                }
            }

            if (!allowConfiguredAddress || !IPAddress.TryParse(IpAddress, out IPAddress? configured))
            {
                return null;
            }

            // Manual CONNECT always tries the configured address, answered or not, so a
            // slow controller still gets a socket instead of a refusal.
            HandshakeProbe lastChance = await TcpDiscovery.ProbeAsync(configured, port, WifiProbeTimeout, token);
            return WifiControllerTarget.FromProbe(IpAddress, port, $"The configured address {IpAddress}", lastChance);
        }

        /// <summary>
        /// Asks up to twelve devices at once - an open TCP 23 port first, then Espressif
        /// hardware and SyncBox-style names - to answer the status question. Parallel probes keep the
        /// search under a couple of seconds even when several rows are silent.
        /// </summary>
        private async Task<WifiControllerTarget?> ProbeLanCandidatesAsync(
            IReadOnlyList<LanDevice> devices,
            int port,
            CancellationToken token)
        {
            // An open Telnet port is the strongest sign available without the banner, so
            // those rows are asked first; Espressif hardware and SyncBox-style names follow.
            List<LanDevice> candidates = devices
                .Where(device => !device.IsGateway && !device.IsLocalMachine)
                .Where(device => device.Score >= 40 || device.LedPortOpen)
                .OrderByDescending(device => (device.LedPortOpen ? 1000 : 0) + device.Score)
                .Take(12)
                .ToList();

            if (candidates.Count == 0)
            {
                return null;
            }

            NetworkStatusText = $"Asking {candidates.Count} devices for the Sync Box status banner...";

            Task<HandshakeProbe>[] probes = candidates
                .Select(candidate => TcpDiscovery.ProbeAsync(candidate.Address, port, WifiProbeTimeout, token))
                .ToArray();

            HandshakeProbe[] replies = await Task.WhenAll(probes);

            for (int index = 0; index < candidates.Count; index++)
            {
                HandshakeProbe reply = replies[index];
                if (!reply.Answered)
                {
                    continue;
                }

                LanDevice candidate = candidates[index];
                SelectedLanDevice = candidate;
                IpAddress = candidate.AddressText;
                return WifiControllerTarget.FromLanDevice(candidate, reply, port);
            }

            return null;
        }

        /// <summary>
        /// Starts the automatic Wi-Fi connect in the background. Called when Wi-Fi mode is
        /// picked and when the window opens still in Wi-Fi mode; never runs twice at once.
        /// </summary>
        private void ScheduleWifiAutoConnect()
        {
            if (!UseWifi || !AutoConnectController || !_initialized || IsConnected ||
                IsNetworkBusy || IsDetecting || _wifiAutoConnectRunning || _disposed)
            {
                return;
            }

            _wifiAutoConnectRunning = true;
            _ = AutoConnectWifiAsync();
        }

        private async Task AutoConnectWifiAsync()
        {
            try
            {
                // Let the scans that started with the radio toggle finish first.
                for (int attempt = 0; attempt < 80; attempt++)
                {
                    if (_disposed || !UseWifi || IsConnected)
                    {
                        return;
                    }

                    if (!IsNetworkBusy && !IsDetecting)
                    {
                        break;
                    }

                    await Task.Delay(250);
                }

                if (_disposed || !UseWifi || IsConnected || IsNetworkBusy || IsDetecting)
                {
                    return;
                }

                await ConnectWifiAsync(automatic: true);
            }
            catch (OperationCanceledException)
            {
                // Closing the app or leaving Wi-Fi mode cancels the automatic search.
            }
            catch (Exception ex)
            {
                Message("Automatic Wi-Fi connect failed: " + ex.Message, isError: true);
            }
            finally
            {
                _wifiAutoConnectRunning = false;
            }
        }

        /// <summary>Where a Wi-Fi search found the controller, on which port, and how sure it is.</summary>
        private sealed class WifiControllerTarget
        {
            private WifiControllerTarget(
                string address,
                int port,
                string? firmwareVersion,
                string summary,
                bool confirmed,
                bool acknowledged)
            {
                Address = address;
                Port = port;
                FirmwareVersion = firmwareVersion;
                Summary = summary;
                Confirmed = confirmed;
                Acknowledged = acknowledged;
            }

            public string Address { get; }

            public int Port { get; }

            public string? FirmwareVersion { get; }

            /// <summary>Sentence that explains where the address came from.</summary>
            public string Summary { get; }

            /// <summary>True when the address answered or the LAN scan identified it.</summary>
            public bool Confirmed { get; }

            /// <summary>True when the address answered the status question itself.</summary>
            public bool Acknowledged { get; }

            public static WifiControllerTarget FromProbe(
                string address,
                int port,
                string origin,
                HandshakeProbe probe)
            {
                string summary;
                if (probe.FirmwareVersion is not null)
                {
                    summary = $"{origin} answered the status question with \"{probe.FirmwareVersion}\" on port {port}.";
                }
                else if (probe.Acknowledged)
                {
                    summary = $"{origin} answered the status question on port {port}.";
                }
                else if (probe.Answered)
                {
                    summary = $"{origin} answered on port {port}.";
                }
                else
                {
                    summary = $"Using {address}:{port}.";
                }

                return new WifiControllerTarget(
                    address,
                    port,
                    probe.FirmwareVersion,
                    summary,
                    probe.Answered,
                    probe.Acknowledged);
            }

            public static WifiControllerTarget FromLanDevice(LanDevice device, HandshakeProbe probe, int port)
            {
                string summary = probe.FirmwareVersion is not null
                    ? $"{device.DisplayName} answered the status question with \"{probe.FirmwareVersion}\"."
                    : probe.Answered
                        ? $"{device.DisplayName} answered the status question on port {port}."
                        : $"Picked {device.DisplayName} from the network scan.";
                return new WifiControllerTarget(
                    device.AddressText,
                    port,
                    probe.FirmwareVersion ?? device.Handshake,
                    summary,
                    true,
                    probe.Acknowledged);
            }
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
        private async Task<LanScanResult> ScanNetworkAsync(CancellationToken token = default)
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
            NetworkStatusText = Translator.S("Looking for devices on your network...");
            int port = Port;

            try
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
                budget.CancelAfter(LanScanBudget);
                var progress = new Progress<string>(text => NetworkStatusText = text);
                LanScanResult result = await Task.Run(
                    () => LanDiscovery.Scan(port, progress, budget.Token));

                ApplyLanDevices(result.Devices);
                NetworkStatusText = result.Summary;
                return result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                NetworkStatusText = Translator.S("The network scan failed: ") + ex.Message;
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
            WifiStatusText = Translator.S("Scanning the Wi-Fi networks in range...");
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
                WifiStatusText = Translator.S("The Wi-Fi scan failed: ") + ex.Message;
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
            WifiStatusText = Translator.S("Searching for the SyncBox Wi-Fi network...");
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
                WifiStatusText = Translator.S("The Wi-Fi connection failed: ") + ex.Message;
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
                StatusText = Translator.S("No controller");
                return;
            }

            SyncBoxDevice device = outcome.Device!;
            ComPort = device.PortName;
            DeviceVersionText = device.FirmwareVersion;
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
                StatusText = Translator.S("Connect failed");
                return;
            }

            FinishConnect(
                transport,
                $"Controller answered the handshake: {device.FirmwareVersion} on {device.PortName} at {device.BaudRate:N0} baud.",
                verified: true);
        }

        private void FinishConnect(ISyncTransport transport, string note, bool verified = false)
        {
            if (transport is SerialTransport serial)
            {
                serial.FrameReceived += OnDeviceFrame;
                serial.TextAckReceived += OnTextAck;
            }
            else if (transport is TcpTransport tcp)
            {
                tcp.FrameReceived += OnDeviceFrame;
                tcp.TextAckReceived += OnTextAck;
                tcp.StartListening();
            }

            DisposeTransport();
            _transport = transport;
            IsConnected = true;
            ConnectionSummary = UseWifi
                ? transport.Name + (verified ? " (verified)" : " (unverified)")
                : transport.Name;
            StatusText = Translator.S("Connected");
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
                StatusText = Translator.S("No controller");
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
                        : $"No controller answered on {string.Join(", ", ports)} at {LedLimits.FixedBaudRate:N0} baud. Check the cable and that the firmware uses the same baud rate.");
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

            _ackAutoDisabled = false;
            StopAudioPreview(waitForExit: true);
            SwapAckSignal();
            _sampler.Configure(HorizontalLedCount, VerticalLedCount);
            _sampler.RequestReset();
            _equalizer.RequestReset();
            ClearManualPreviewLeds();

            var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            IsBusy = true;
            IsStreaming = true;
            StatusText = Translator.S("Streaming");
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

            StatusText = Translator.S("Stopping");
        }

        private void SwapAckSignal() => _ackSignal = new SemaphoreSlim(0, 1);

        public string FontsFolderPath => UserFonts.FolderPath;

        public string ActiveFontText => UserFonts.AppliedFamilyName ?? UserFonts.DefaultFontFamilies;

        [RelayCommand]
        private void OpenFontsFolder()
        {
            string folder = UserFonts.EnsureFolder();
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Message("Could not open " + folder + ": " + ex.Message, isError: true);
            }
        }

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

        /// <summary>
        /// Replaces a stalled GPU capture with GDI capture for the rest of this stream. The GPU
        /// setting itself is untouched, so starting the stream again tries the GPU first.
        /// </summary>
        private void TrySwitchToCpuCapture(ref IScreenSource? source, ref string? lastCaptureError)
        {
            CpuScreenCapture cpu;
            try
            {
                source?.Dispose();
                cpu = new CpuScreenCapture();
            }
            catch (Exception ex)
            {
                lastCaptureError = "CPU capture is unavailable: " + ex.Message;
                string failure = lastCaptureError;
                Post(() => Message(failure, isError: true));
                return;
            }

            source = cpu;
            lastCaptureError = null;
            string label = DescribeSource(cpu);
            Post(() =>
            {
                CaptureInfo = label;
                Message(
                    "A fullscreen game hid the desktop from GPU capture, so this stream switched to CPU capture. Start and stop streaming to go back to the GPU.",
                    isError: true);
            });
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
                bool havePixels = false;
                bool cpuFallbackTried = false;
                long lastSendMs = 0;
                string? lastTransportError = null;
                string? lastCaptureError = null;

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
                            havePixels |= frameProduced;
                            lastCaptureError = null;
                        }
                        else
                        {
                            // A single dropped frame used to leave the LEDs frozen. Re-sending
                            // the last colours keeps the strip alive until capture returns.
                            if (havePixels)
                            {
                                long minGap = TargetFps > 0 ? Math.Max(1, 1000 / TargetFps) : 33;
                                frameProduced = _frameClock.ElapsedMilliseconds - lastSendMs >= minGap;
                            }

                            string? failure = source.LastError;
                            if (!string.IsNullOrEmpty(failure) &&
                                !string.Equals(failure, lastCaptureError, StringComparison.Ordinal))
                            {
                                lastCaptureError = failure;
                                Post(() => Message(failure, isError: true));
                            }

                            // An exclusive-fullscreen game hides the desktop from DXGI. GDI
                            // still sees it, so drop to CPU capture rather than stall.
                            if (!cpuFallbackTried &&
                                source is GpuScreenCapture gpu &&
                                gpu.IsStalled &&
                                WindowCatalog.IsForegroundFullscreen())
                            {
                                cpuFallbackTried = true;
                                TrySwitchToCpuCapture(ref source, ref lastCaptureError);
                            }

                            if (!frameProduced && token.WaitHandle.WaitOne(CaptureRetryDelayMs))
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
                        lastSendMs = _frameClock.ElapsedMilliseconds;

                        string? transportError = transport.LastError;
                        if (!string.IsNullOrEmpty(transportError) &&
                            !string.Equals(transportError, lastTransportError, StringComparison.Ordinal))
                        {
                            lastTransportError = transportError;
                            Post(() => Message(transportError, isError: true));
                        }

                        if (ackEnabled)
                        {
                            // Wi-Fi round trips are longer than a serial echo.
                            if (_ackSignal.Wait(UseWifi ? WifiAckTimeoutMs : AckTimeoutMs))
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
                                    UpdateVisualizerFromBands(bandsCopy, palette);
                                });
                            }
                            else
                            {
                                Post(() =>
                                {
                                    UpdatePreview(snapshot);
                                    UpdateVisualizerFromPixels(snapshot);
                                });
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
                    StatusText = Translator.S("Faulted");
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
                    SetIdleVisualizerWave();
                    AudioStatusText = "Ready — press Live preview to test audio, or START to stream to LEDs.";
                    IsStreaming = false;
                    IsBusy = false;
                    Fps = 0;
                    StatusText = Translator.S("Stopped");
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

            RebuildPreviewEdges();
        }

        /// <summary>Splits the flat clockwise list into the four strips drawn around the monitor.</summary>
        private void RebuildPreviewEdges()
        {
            int horizontal = Math.Max(0, HorizontalLedCount);
            int vertical = Math.Max(0, VerticalLedCount);

            FillEdge(TopPreviewItems, 0, horizontal, reverse: false);
            FillEdge(RightPreviewItems, horizontal, vertical, reverse: false);
            FillEdge(BottomPreviewItems, horizontal + vertical, horizontal, reverse: true);
            FillEdge(LeftPreviewItems, (2 * horizontal) + vertical, vertical, reverse: true);
        }

        private void FillEdge(ObservableCollection<LedPreviewItem> target, int start, int count, bool reverse)
        {
            target.Clear();

            int end = Math.Min(LedPreviewItems.Count, start + count);
            for (int i = start; i < end; i++)
            {
                int source = reverse ? start + (end - 1 - i) : i;
                target.Add(LedPreviewItems[source]);
            }
        }

        /// <summary>Drops the hand-lit LEDs before the capture takes the strip over.</summary>
        private void ClearManualPreviewLeds()
        {
            foreach (LedPreviewItem item in LedPreviewItems)
            {
                if (!item.IsLit)
                {
                    continue;
                }

                item.IsLit = false;
                item.SetColor(0, 0, 0);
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

        /// <summary>
        /// Lights one LED by hand while nothing is streaming, so the strip can be checked
        /// segment by segment - click it again and it goes dark.
        /// </summary>
        [RelayCommand]
        private void TogglePreviewLed(LedPreviewItem? item)
        {
            if (item is null)
            {
                return;
            }

            if (IsStreaming)
            {
                Message("Stop syncing before testing single LEDs - the capture is driving the strip.", isError: true);
                return;
            }

            item.IsLit = !item.IsLit;
            if (item.IsLit)
            {
                item.SetColor(200, 200, 200);
            }
            else
            {
                item.SetColor(0, 0, 0);
            }

            SendManualPreviewFrame();
        }

        /// <summary>Clears every LED that was lit by hand. The monitor screen does this when clicked.</summary>
        [RelayCommand]
        private void ClearPreviewLeds()
        {
            if (IsStreaming)
            {
                return;
            }

            foreach (LedPreviewItem item in LedPreviewItems)
            {
                item.IsLit = false;
                item.SetColor(0, 0, 0);
            }

            SendManualPreviewFrame();
        }

        private void SendManualPreviewFrame()
        {
            ISyncTransport? transport = _transport;
            if (!IsConnected || transport is null || IsStreaming)
            {
                return;
            }

            int ledCount = TotalLedCount;
            if (ledCount <= 0)
            {
                return;
            }

            var pixels = new byte[ledCount * 3];
            int count = Math.Min(ledCount, LedPreviewItems.Count);
            for (int i = 0; i < count; i++)
            {
                if (!LedPreviewItems[i].IsLit)
                {
                    continue;
                }

                pixels[i * 3] = 200;
                pixels[(i * 3) + 1] = 200;
                pixels[(i * 3) + 2] = 200;
            }

            var frame = new byte[LedProtocol.FrameSize(ledCount)];
            LedProtocol.WriteFrame(frame, LedFrameKind.Pixels, ledCount, pixels);
            transport.Send(frame);
        }

        [RelayCommand]
        private void OpenDeviceTab() => SelectedTabIndex = 1;

        [RelayCommand]
        private void OpenEqualizerTab() => SelectedTabIndex = 2;

        [RelayCommand]
        private void OpenSettingsTab() => SelectedTabIndex = 3;

        [RelayCommand]
        private void CycleLedMode() => UseMusicMode = !UseMusicMode;

        [RelayCommand]
        private void SwitchConnectionType() => UseWifi = !UseWifi;

        /// <summary>
        /// Flashes the strip white and clears it again. This is the fastest way to see
        /// whether the LED path itself works - over USB and over the Wi-Fi Telnet link -
        /// without starting the screen capture.
        /// </summary>
        [RelayCommand]
        private async Task TestLedsAsync()
        {
            if (!IsConnected)
            {
                Message("Connect to the controller first - USB Detect or the Wi-Fi find - then press Test LEDs.", isError: true);
                return;
            }

            if (IsStreaming)
            {
                Message("The strip is already showing the capture. Stop syncing, then press Test LEDs.", isError: true);
                return;
            }

            ISyncTransport? transport = _transport;
            if (transport is null)
            {
                return;
            }

            int ledCount = TotalLedCount;
            var pixels = new byte[ledCount * 3];
            var frame = new byte[LedProtocol.FrameSize(ledCount)];

            // Black, white, black: a blink that cannot be mistaken for capture output.
            foreach (byte level in new byte[] { 0, 200, 0 })
            {
                pixels.AsSpan().Fill(level);
                LedProtocol.WriteFrame(frame, LedFrameKind.Pixels, ledCount, pixels);
                transport.Send(frame);
                await Task.Delay(350);
            }

            Message($"Test pattern sent to {transport.Name}: {ledCount} LEDs flashed white and cleared.");
        }

        [RelayCommand]
        private void ApplyControls()
        {
            PersistSettings();
            Message("Sync controls applied and saved.");
        }

        [RelayCommand]
        private void ResetControls()
        {
            ResetTuning();
            ResetEqualizer();
            SelectedHomeColorMode = "Auto";
            if (!IsStreaming && !IsAudioPreview)
            {
                SetIdleVisualizerWave();
            }

            Message("Sync controls reset to defaults.");
        }

        [RelayCommand]
        private async Task ToggleSyncHeroAsync()
        {
            if (IsStreaming)
            {
                Stop();
                return;
            }

            if (IsAudioPreview)
            {
                StopAudioPreview(waitForExit: false);
                AudioStatusText = Translator.S("Audio preview stopped.");
                return;
            }

            if (!IsConnected && !IsDetecting && !IsNetworkBusy)
            {
                await ToggleConnectionAsync();
            }

            if (IsConnected)
            {
                Start();
            }
            else if (!IsStreaming && !IsBusy)
            {
                ToggleAudioPreview();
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
                AudioStatusText = Translator.S("Audio preview stopped.");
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
            AudioStatusText = Translator.S("Opening Windows audio endpoint...");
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
            if (!IsStreaming)
            {
                SetIdleVisualizerWave();
            }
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
                        UpdateVisualizerFromBands(bandsCopy, palette);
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
                    SetIdleVisualizerWave();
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

        private static readonly double[] IdleWaveShape = new[]
        {
            0.22, 0.30, 0.42, 0.35, 0.54, 0.78, 0.60, 0.44, 0.52, 0.34,
            0.48, 0.62, 0.50, 0.74, 0.94, 0.80, 0.66, 0.72, 0.56, 0.40,
            0.52, 0.68, 0.86, 0.64, 0.48, 0.58, 0.36, 0.24
        };

        private void SetIdleVisualizerWave()
        {
            bool useRainbow = string.Equals(SelectedHomeColorMode, "Auto", StringComparison.Ordinal)
                || SelectedPaletteOption?.Palette == EqualizerPalette.Rainbow;
            EqualizerPalette palette = useRainbow
                ? EqualizerPalette.Rainbow
                : (SelectedPaletteOption?.Palette ?? EqualizerPalette.Neon);

            int count = VisualizerPreviewBars.Count;
            for (int i = 0; i < count; i++)
            {
                double t = count <= 1 ? 0.5 : (double)i / (count - 1);
                double shape = IdleWaveShape[i % IdleWaveShape.Length];
                Color color = useRainbow
                    ? EvaluateDashboardSpectrumColor(t)
                    : SamplePaletteSrgb(palette, t, Math.Max(0.45, shape));
                VisualizerPreviewBars[i].SetBar(shape, color);
            }
        }

        private void UpdateVisualizerFromBands(double[] bands, EqualizerPalette palette)
        {
            if (bands.Length == 0 || VisualizerPreviewBars.Count == 0)
            {
                return;
            }

            bool useDashboardSpectrum = string.Equals(SelectedHomeColorMode, "Auto", StringComparison.Ordinal);
            int count = VisualizerPreviewBars.Count;
            int bandMax = bands.Length - 1;

            for (int i = 0; i < count; i++)
            {
                double t = count <= 1 ? 0.5 : (double)i / (count - 1);
                double scaled = t * bandMax;
                int low = (int)Math.Floor(scaled);
                int high = Math.Min(bandMax, low + 1);
                double frac = scaled - low;
                double interp = (bands[low] * (1.0 - frac)) + (bands[high] * frac);
                double contour = 0.86 + (0.14 * Math.Sin((i * 1.35) + 0.4));
                double level = Math.Clamp(interp * contour, 0.04, 1.0);

                Color color = useDashboardSpectrum
                    ? EvaluateDashboardSpectrumColor(t)
                    : SamplePaletteSrgb(palette, t, Math.Max(0.4, level));
                VisualizerPreviewBars[i].SetBar(level, color);
            }
        }

        private void UpdateVisualizerFromPixels(byte[] pixels)
        {
            int ledCount = pixels.Length / 3;
            int barCount = VisualizerPreviewBars.Count;
            if (ledCount <= 0 || barCount == 0)
            {
                return;
            }

            for (int i = 0; i < barCount; i++)
            {
                int ledIndex = Math.Clamp((i * ledCount) / barCount, 0, ledCount - 1);
                byte r = pixels[ledIndex * 3];
                byte g = pixels[(ledIndex * 3) + 1];
                byte b = pixels[(ledIndex * 3) + 2];
                double luma = ((0.299 * r) + (0.587 * g) + (0.114 * b)) / 255.0;
                Color color = (r + g + b) < 12
                    ? EvaluateDashboardSpectrumColor(barCount <= 1 ? 0.5 : (double)i / (barCount - 1))
                    : Color.FromRgb(r, g, b);
                VisualizerPreviewBars[i].SetBar(Math.Clamp(0.08 + (luma * 0.92), 0.08, 1.0), color);
            }
        }

        private static Color EvaluateDashboardSpectrumColor(double t)
        {
            // Blue -> Cyan -> Emerald -> Amber/Gold -> Hot Pink -> Violet (matching the reference preview).
            t = Math.Clamp(t, 0.0, 1.0);
            if (t < 0.22)
            {
                return LerpRgb(0x25, 0x63, 0xEB, 0x06, 0xB6, 0xD4, t / 0.22);
            }

            if (t < 0.42)
            {
                return LerpRgb(0x06, 0xB6, 0xD4, 0x22, 0xC5, 0x5E, (t - 0.22) / 0.20);
            }

            if (t < 0.64)
            {
                return LerpRgb(0x22, 0xC5, 0x5E, 0xF5, 0x9E, 0x0B, (t - 0.42) / 0.22);
            }

            if (t < 0.84)
            {
                return LerpRgb(0xF5, 0x9E, 0x0B, 0xEC, 0x48, 0x99, (t - 0.64) / 0.20);
            }

            return LerpRgb(0xEC, 0x48, 0x99, 0x8B, 0x5C, 0xF6, (t - 0.84) / 0.16);
        }

        private static Color LerpRgb(byte r0, byte g0, byte b0, byte r1, byte g1, byte b1, double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            byte r = (byte)Math.Round(r0 + ((r1 - r0) * t));
            byte g = (byte)Math.Round(g0 + ((g1 - g0) * t));
            byte b = (byte)Math.Round(b0 + ((b1 - b0) * t));
            return Color.FromRgb(r, g, b);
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
                ? Translator.S("Settings saved.")
                : Translator.S("Settings could not be saved.");
        }

        private void SaveSettings() => _settingsService.TrySave(CaptureSettings());

        private void Message(string text, bool isError = false)
        {
            MessageText = Translator.S(text);
            HasError = isError;
            if (isError && !IsStreaming)
            {
                StatusText = Translator.S("Error");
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

            _wifiAutoConnectCancellation.Cancel();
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
            else if (transport is TcpTransport tcp)
            {
                tcp.FrameReceived -= OnDeviceFrame;
                tcp.TextAckReceived -= OnTextAck;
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

        /// <summary>True when the LED was lit by clicking it in the preview.</summary>
        public bool IsLit { get; set; }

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

    public sealed class VisualizerBarItem : ObservableObject
    {
        public const double MaxBarHeight = 104.0;

        private readonly GradientStop _reflectionTop;
        private readonly GradientStop _reflectionBottom;
        private double _level = 0.25;

        public VisualizerBarItem(int index)
        {
            Index = index;
            Color initial = Color.FromRgb(0x7C, 0x3A, 0xED);
            BarBrush = new SolidColorBrush(initial);
            _reflectionTop = new GradientStop(Color.FromArgb(140, initial.R, initial.G, initial.B), 0.0);
            _reflectionBottom = new GradientStop(Color.FromArgb(0, initial.R, initial.G, initial.B), 1.0);
            ReflectionBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0.0),
                EndPoint = new Point(0.5, 1.0),
                GradientStops = new GradientStopCollection
                {
                    _reflectionTop,
                    _reflectionBottom
                }
            };
        }

        public int Index { get; }

        public SolidColorBrush BarBrush { get; }

        public LinearGradientBrush ReflectionBrush { get; }

        public double MainHeight => Math.Max(6.0, Math.Round(_level * MaxBarHeight, 1));

        public double GlowHeight => Math.Min(MaxBarHeight + 8.0, MainHeight + 6.0);

        public double ReflectionHeight => Math.Max(3.0, Math.Round(MainHeight * 0.26, 1));

        public void SetBar(double level, Color color)
        {
            double clamped = Math.Clamp(level, 0.04, 1.0);
            if (Math.Abs(_level - clamped) > 0.003)
            {
                _level = clamped;
                OnPropertyChanged(nameof(MainHeight));
                OnPropertyChanged(nameof(GlowHeight));
                OnPropertyChanged(nameof(ReflectionHeight));
            }

            if (BarBrush.Color != color)
            {
                BarBrush.Color = color;
                _reflectionTop.Color = Color.FromArgb(145, color.R, color.G, color.B);
                _reflectionBottom.Color = Color.FromArgb(0, color.R, color.G, color.B);
                OnPropertyChanged(nameof(BarBrush));
                OnPropertyChanged(nameof(ReflectionBrush));
            }
        }
    }
}