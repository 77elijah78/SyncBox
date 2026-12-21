using System;
using System.Windows;
using System.Windows.Threading;
using SyncBox.I18n;
using SyncBox.Services;

namespace SyncBox
{
    public partial class App : System.Windows.Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // The language has to be known before MainWindow.xaml is parsed: every
            // {loc:Loc ...} asks for its text while the window is being built. Persian is
            // the default for a fresh settings file.
            AppSettings settings = new SettingsService().Load();
            Translator.SetLanguage(settings.Language);

            // Persian needs a font that carries the script. Any .ttf/.otf dropped into
            // %LOCALAPPDATA%\SyncBox\Fonts becomes the interface font without installing it;
            // without one the theme's Segoe UI, Tahoma list is used.
            UserFonts.EnsureFolder();
            UserFonts.TryApply();

            DispatcherUnhandledException += (_, args) => args.Handled = ReportFatal(args.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                {
                    ReportFatal(ex);
                }
            };
        }

        private static bool ReportFatal(Exception ex)
        {
            MessageBox.Show(
                $"SyncBox hit an unrecoverable error and will close.\n\n{ex.GetType().Name}: {ex.Message}\n\n{ex.StackTrace}",
                "SyncBox",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Current?.Shutdown(1);
            return true;
        }
    }
}