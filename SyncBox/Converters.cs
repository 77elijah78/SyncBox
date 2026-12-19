using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace SyncBox
{
    public sealed class InverseBoolConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is bool flag && !flag;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is bool flag ? !flag : Binding.DoNothing;
    }

    public sealed class BooleanToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            bool flag = value is bool b && b;
            if (string.Equals(parameter as string, "Inverse", StringComparison.OrdinalIgnoreCase))
            {
                flag = !flag;
            }

            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is Visibility visibility && visibility == Visibility.Visible;
    }

    public sealed class ConnectionColorConverter : IValueConverter
    {
        private static readonly SolidColorBrush Online = Frozen(Colors.SpringGreen);
        private static readonly SolidColorBrush Offline = Frozen(Colors.Crimson);

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is bool flag && flag ? Online : Offline;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Binding.DoNothing;

        private static SolidColorBrush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    public sealed class StringToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            bool hasText = !string.IsNullOrWhiteSpace(value as string);
            if (string.Equals(parameter as string, "Inverse", StringComparison.OrdinalIgnoreCase))
            {
                hasText = !hasText;
            }

            return hasText ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }

    public sealed class ConnectionTextBrushConverter : IValueConverter
    {
        private static readonly SolidColorBrush Online = Frozen(Color.FromRgb(0x16, 0xA3, 0x4A));
        private static readonly SolidColorBrush Offline = Frozen(Color.FromRgb(0xEF, 0x44, 0x44));

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is bool flag && flag ? Online : Offline;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Binding.DoNothing;

        private static SolidColorBrush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    public static class ThemePalette
    {
        public static void Apply(bool isDark)
        {
            ResourceDictionary? resources = Application.Current?.Resources;
            if (resources is null)
            {
                return;
            }

            if (isDark)
            {
                Set(resources, "SyncBgBrush", 0x0E, 0x10, 0x22);
                Set(resources, "SyncSurfaceBrush", 0x18, 0x1B, 0x34);
                Set(resources, "SyncSurfaceRaisedBrush", 0x23, 0x27, 0x48);
                Set(resources, "SyncFieldBrush", 0x12, 0x14, 0x28);
                Set(resources, "SyncBorderBrush", 0x2B, 0x30, 0x58);
                Set(resources, "SyncBorderHoverBrush", 0x43, 0x4A, 0x82);
                Set(resources, "SyncTextBrush", 0xF2, 0xF4, 0xFC);
                Set(resources, "SyncMutedBrush", 0xA3, 0xA9, 0xCC);
                Set(resources, "SyncFaintBrush", 0x78, 0x7F, 0xA8);
                Set(resources, "SyncTrackBrush", 0x2A, 0x2E, 0x52);
                Set(resources, "SyncPillBadgeBrush", 0x25, 0x29, 0x4E);
            }
            else
            {
                Set(resources, "SyncBgBrush", 0xCE, 0xD3, 0xEA);
                Set(resources, "SyncSurfaceBrush", 0xF6, 0xF7, 0xFD);
                Set(resources, "SyncSurfaceRaisedBrush", 0xE7, 0xEA, 0xF8);
                Set(resources, "SyncFieldBrush", 0xFF, 0xFF, 0xFF);
                Set(resources, "SyncBorderBrush", 0xDC, 0xE0, 0xF2);
                Set(resources, "SyncBorderHoverBrush", 0xB4, 0xBC, 0xE0);
                Set(resources, "SyncTextBrush", 0x17, 0x1A, 0x36);
                Set(resources, "SyncMutedBrush", 0x52, 0x58, 0x7A);
                Set(resources, "SyncFaintBrush", 0x74, 0x7A, 0x9C);
                Set(resources, "SyncTrackBrush", 0xDC, 0xDF, 0xF2);
                Set(resources, "SyncPillBadgeBrush", 0xEC, 0xEE, 0xFA);
            }
        }

        private static void Set(ResourceDictionary resources, string key, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            resources[key] = brush;
        }
    }
}