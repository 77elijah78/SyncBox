using System;

namespace SyncBox.Localization
{
    /// <summary>
    /// The interface speaks Persian by default and English on request. The choice is
    /// stored in settings.json as "language" and is applied in App.OnStartup, before
    /// MainWindow.xaml is parsed, because every {loc:Loc ...} asks for its text while the
    /// window is being built.
    /// </summary>
    public static class Localization
    {
        public const string Persian = "fa";

        public const string English = "en";

        /// <summary>Current interface language; Persian until settings say otherwise.</summary>
        public static string Language { get; private set; } = Persian;

        public static bool IsRightToLeft => Language == Persian;

        public static void SetLanguage(string? language) => Language = Normalize(language);

        /// <summary>Only Persian and English exist; anything else falls back to Persian.</summary>
        public static string Normalize(string? language) =>
            string.Equals(language?.Trim(), English, StringComparison.OrdinalIgnoreCase) ? English : Persian;

        /// <summary>Text of a XAML string by id, see <see cref="UiStrings"/>.</summary>
        public static string T(string id) => UiStrings.Get(id, Language);

        /// <summary>
        /// Translates a status or log sentence the view model produced. A sentence that
        /// has no translation yet comes back unchanged, so a new message is never lost.
        /// </summary>
        public static string S(string? english) =>
            string.IsNullOrEmpty(english) ? string.Empty : Phrases.Translate(english, Language);

        /// <summary>Translated sentence with {0}, {1} ... filled in.</summary>
        public static string F(string english, params object?[] args) => string.Format(S(english), args);
    }
}
