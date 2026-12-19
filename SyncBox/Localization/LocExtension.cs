using System;
using System.Windows.Markup;

namespace SyncBox.Localization
{
    /// <summary>
    /// Looks a XAML string up in the current language: <c>Text="{loc:Loc L007}"</c>.
    /// The lookup happens while the window is parsed, which is why the language has to be
    /// chosen before MainWindow is created (App.OnStartup does that).
    /// </summary>
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class LocExtension : MarkupExtension
    {
        public LocExtension()
        {
        }

        public LocExtension(string key) => Key = key;

        [ConstructorArgument("key")]
        public string Key { get; set; } = string.Empty;

        public override object ProvideValue(IServiceProvider serviceProvider) =>
            string.IsNullOrEmpty(Key) ? string.Empty : Localization.T(Key);
    }
}
