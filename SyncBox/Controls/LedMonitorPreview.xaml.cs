using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using SyncBox.ViewModels;

namespace SyncBox.Controls
{
    /// <summary>
    /// The LED ring drawn as it really is: a strip mounted around a monitor, four edges with the
    /// same clockwise order the firmware uses. Every cell is clickable while nothing streams.
    ///
    /// The cells are built here instead of in XAML because the size has to follow the LED count:
    /// a fixed layout inside a Viewbox shrinks the gaps below one pixel once the strip gets long,
    /// which is what made a big layout look like a smeared bar. Here the pitch is derived from the
    /// width, the cells stay whole pixels, and the gap/border are dropped when they no longer fit.
    /// </summary>
    public partial class LedMonitorPreview : UserControl
    {
        /// <summary>Biggest cell pitch, so a short strip does not turn into huge blocks.</summary>
        private const double MaxPitch = 22.0;

        /// <summary>The ring never grows wider or taller than this, whatever the card offers.</summary>
        private const double MaxRingWidth = 460.0;

        private const double MaxRingHeight = 330.0;

        private static readonly Brush CellBorder = CreateFrozen(0x27, 0x2D, 0x54);

        private MainViewModel? _viewModel;
        private string _signature = string.Empty;

        public LedMonitorPreview()
        {
            InitializeComponent();

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            SizeChanged += (_, _) => Rebuild(force: false);
            DataContextChanged += (_, _) => Attach();
        }

        private static Brush CreateFrozen(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Attach();
            Rebuild(force: true);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

        private void Attach()
        {
            if (ReferenceEquals(_viewModel, DataContext))
            {
                return;
            }

            Detach();
            _viewModel = DataContext as MainViewModel;
            if (_viewModel is null)
            {
                return;
            }

            _viewModel.TopPreviewItems.CollectionChanged += OnItemsChanged;
            _viewModel.RightPreviewItems.CollectionChanged += OnItemsChanged;
            _viewModel.BottomPreviewItems.CollectionChanged += OnItemsChanged;
            _viewModel.LeftPreviewItems.CollectionChanged += OnItemsChanged;
            _signature = string.Empty;
        }

        private void Detach()
        {
            if (_viewModel is null)
            {
                return;
            }

            _viewModel.TopPreviewItems.CollectionChanged -= OnItemsChanged;
            _viewModel.RightPreviewItems.CollectionChanged -= OnItemsChanged;
            _viewModel.BottomPreviewItems.CollectionChanged -= OnItemsChanged;
            _viewModel.LeftPreviewItems.CollectionChanged -= OnItemsChanged;
            _viewModel = null;
        }

        private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild(force: true);

        private void Rebuild(bool force)
        {
            MainViewModel? viewModel = _viewModel;
            if (viewModel is null)
            {
                return;
            }

            int horizontal = viewModel.HorizontalLedCount;
            int vertical = viewModel.VerticalLedCount;
            double available = ActualWidth;
            if (horizontal <= 0 || vertical <= 0 || available < 60)
            {
                return;
            }

            double inner = Math.Min(available - 8, MaxRingWidth);

            // Height matters as much as width: a tall layout (or many vertical LEDs) must not
            // stretch the card, so the pitch is the tightest of the two axes.
            double pitch = Math.Min(
                Math.Min(inner / (horizontal + 2), MaxRingHeight / (vertical + 2)),
                MaxPitch);
            double gap = pitch >= 10 ? 1.5 : pitch >= 6 ? 1.0 : 0.0;
            double cell = Math.Max(1.0, pitch - gap);
            if (gap <= 0)
            {
                // No room for a gap: whole pixels only, otherwise neighbouring cells leave
                // hairline seams and the strip looks striped instead of continuous.
                cell = Math.Max(1.0, Math.Floor(pitch));
                pitch = cell;
            }

            double ringWidth = (horizontal + 2) * pitch;
            double ringHeight = (vertical + 2) * pitch;

            string signature = $"{horizontal}x{vertical}@{Math.Round(ringWidth)}";
            if (!force && string.Equals(signature, _signature, StringComparison.Ordinal))
            {
                return;
            }

            _signature = signature;

            Host.Width = ringWidth;
            Host.Height = ringHeight;

            double radius = cell >= 8 ? 3 : cell >= 5 ? 2 : 0;
            Brush? border = cell >= 6 ? CellBorder : null;
            double borderThickness = cell >= 6 ? 1 : 0;

            Ring.Children.Clear();

            // Top: left to right. Right: top to bottom. Bottom: right to left. Left: bottom to top.
            AddEdge(viewModel.TopPreviewItems, i => new Point(Pitch(pitch, i + 1, gap), Offset(gap)),
                cell, radius, border, borderThickness);
            AddEdge(viewModel.RightPreviewItems, i => new Point(Pitch(pitch, horizontal + 1, gap), Pitch(pitch, i + 1, gap)),
                cell, radius, border, borderThickness);
            AddEdge(viewModel.BottomPreviewItems, i => new Point(Pitch(pitch, i + 1, gap), Pitch(pitch, vertical + 1, gap)),
                cell, radius, border, borderThickness);
            AddEdge(viewModel.LeftPreviewItems, i => new Point(Offset(gap), Pitch(pitch, i + 1, gap)),
                cell, radius, border, borderThickness);

            PlaceScreen(horizontal, vertical, pitch);
        }

        private static double Pitch(double pitch, int index, double gap) => (index * pitch) + (gap / 2.0);

        private static double Offset(double gap) => gap / 2.0;

        private void AddEdge(IList<LedPreviewItem> items, Func<int, Point> place, double cell, double radius,
            Brush? border, double borderThickness)
        {
            for (int i = 0; i < items.Count; i++)
            {
                Point position = place(i);
                var rectangle = new Rectangle
                {
                    Width = cell,
                    Height = cell,
                    RadiusX = radius,
                    RadiusY = radius,
                    Fill = items[i].Brush,
                    Stroke = border,
                    StrokeThickness = borderThickness,
                    SnapsToDevicePixels = true,
                    Tag = items[i],
                    Cursor = Cursors.Hand
                };

                rectangle.MouseLeftButtonUp += OnCellClick;
                Canvas.SetLeft(rectangle, position.X);
                Canvas.SetTop(rectangle, position.Y);
                Ring.Children.Add(rectangle);
            }
        }

        /// <summary>Puts the monitor between the strips, with the stand under the screen.</summary>
        private void PlaceScreen(int horizontal, int vertical, double pitch)
        {
            double frameLeft = pitch + 2;
            double frameTop = pitch + 2;
            double frameWidth = Math.Max(12, (horizontal * pitch) - 4);
            double standHeight = Math.Min(pitch * 0.75, 10);
            double frameHeight = Math.Max(12, (vertical * pitch) - standHeight - 6);

            ScreenFrame.Width = frameWidth;
            ScreenFrame.Height = frameHeight;
            ScreenFrame.Margin = new Thickness(frameLeft, frameTop, 0, 0);

            bool roomForText = frameWidth >= 130 && frameHeight >= 56;
            ScreenText.Visibility = roomForText ? Visibility.Visible : Visibility.Collapsed;
            if (roomForText)
            {
                double title = Math.Clamp(pitch * 0.75, 9, 13);
                ScreenTitle.FontSize = title;
                ScreenStatus.FontSize = Math.Max(8.5, title - 2.5);
                ScreenFps.FontSize = Math.Max(8.5, title - 2.5);
            }

            double standWidth = Math.Max(12, frameWidth * 0.3);
            ScreenStand.Width = standWidth;
            ScreenStand.Height = Math.Max(4, standHeight);
            ScreenStand.Margin = new Thickness(
                frameLeft + ((frameWidth - standWidth) / 2.0),
                frameTop + frameHeight + 2,
                0,
                0);
        }

        private void OnCellClick(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel is null ||
                sender is not FrameworkElement element ||
                element.Tag is not LedPreviewItem item)
            {
                return;
            }

            // The command itself refuses while the capture owns the strip and says why.
            if (_viewModel.TogglePreviewLedCommand.CanExecute(item))
            {
                _viewModel.TogglePreviewLedCommand.Execute(item);
            }
        }

        private void OnScreenClick(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (_viewModel.ClearPreviewLedsCommand.CanExecute(null))
            {
                _viewModel.ClearPreviewLedsCommand.Execute(null);
            }
        }
    }
}
