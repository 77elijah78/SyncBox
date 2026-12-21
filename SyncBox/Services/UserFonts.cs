using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace SyncBox.Services
{
    /// <summary>
    /// The Farsi font the user can drop in without installing it. Any .ttf or .otf file placed
    /// in %LOCALAPPDATA%\SyncBox\Fonts - or in a Fonts folder next to SyncBox.exe - is used for
    /// the whole interface, so Persian text no longer depends on the Windows fonts.
    /// The SyncFont resource is a DynamicResource, which lets the swap happen at startup.
    /// </summary>
    public static class UserFonts
    {
        private const string DefaultFamilies = "Segoe UI, Tahoma";

        /// <summary>ARABIC LETTER BEH: a font without it cannot draw Persian.</summary>
        private const int PersianProbeCodePoint = 0x0628;

        public static string FolderPath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SyncBox",
            "Fonts");

        /// <summary>The font file that was picked up, or null when the built-in fonts are used.</summary>
        public static string? AppliedFilePath { get; private set; }

        /// <summary>The family name of the picked up font, for display in the UI.</summary>
        public static string? AppliedFamilyName { get; private set; }

        public static string DefaultFontFamilies => DefaultFamilies;

        /// <summary>Creates the folder so there is always somewhere to drop the font file.</summary>
        public static string EnsureFolder()
        {
            try
            {
                Directory.CreateDirectory(FolderPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return FolderPath;
        }

        /// <summary>
        /// Looks for a Persian font and, when one is found, points SyncFont at it. Returns true
        /// when the interface will draw with the user's font. Never throws: a broken font file
        /// must not stop the app from starting.
        /// </summary>
        public static bool TryApply()
        {
            try
            {
                foreach (string folder in CandidateFolders())
                {
                    foreach (string file in FontFiles(folder))
                    {
                        FontFamily? family = TryBuildFamily(file);
                        if (family is null)
                        {
                            continue;
                        }

                        if (!Apply(family))
                        {
                            return false;
                        }

                        AppliedFilePath = file;
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                // A font folder that cannot be read must never stop the app from starting.
            }

            return false;
        }

        private static IEnumerable<string> CandidateFolders()
        {
            // The user folder wins, so a portable copy with a bundled font can be overridden.
            yield return FolderPath;

            string bundled;
            try
            {
                bundled = Path.Combine(AppContext.BaseDirectory, "Fonts");
            }
            catch (ArgumentException)
            {
                yield break;
            }

            if (!string.Equals(bundled, FolderPath, StringComparison.OrdinalIgnoreCase))
            {
                yield return bundled;
            }
        }

        private static IEnumerable<string> FontFiles(string folder)
        {
            foreach (string pattern in new[] { "*.ttf", "*.otf" })
            {
                string[] files;
                try
                {
                    files = Directory.GetFiles(folder, pattern);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    yield return file;
                }
            }
        }

        private static FontFamily? TryBuildFamily(string file)
        {
            try
            {
                var fileUri = new Uri(file, UriKind.Absolute);
                var glyph = new GlyphTypeface(fileUri);
                if (!glyph.CharacterToGlyphMap.ContainsKey(PersianProbeCodePoint))
                {
                    return null;
                }

                string? name = null;
                foreach (KeyValuePair<System.Globalization.CultureInfo, string> pair in glyph.FamilyNames)
                {
                    name = pair.Value;
                    break;
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    return null;
                }

                string folder = Path.GetDirectoryName(file) ?? string.Empty;
                if (folder.Length > 0 && !folder.EndsWith(Path.DirectorySeparatorChar))
                {
                    folder += Path.DirectorySeparatorChar;
                }

                // A base URI plus "./#Family" is how WPF reads a font file that is not installed.
                var family = new FontFamily(new Uri(folder, UriKind.Absolute), "./#" + name);
                AppliedFamilyName = name;
                return family;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or FileFormatException or NotSupportedException or UriFormatException)
            {
                return null;
            }
        }

        private static bool Apply(FontFamily family)
        {
            ResourceDictionary? resources = Application.Current?.Resources;
            if (resources is null)
            {
                return false;
            }

            // The entry at application level feeds every {DynamicResource SyncFont}; patching the
            // merged theme dictionaries keeps lookups that happen before that consistent too.
            resources["SyncFont"] = family;
            Patch(resources, family);
            return true;
        }

        private static void Patch(ResourceDictionary dictionary, FontFamily family)
        {
            if (dictionary.Contains("SyncFont"))
            {
                dictionary["SyncFont"] = family;
            }

            foreach (ResourceDictionary merged in dictionary.MergedDictionaries)
            {
                Patch(merged, family);
            }
        }
    }
}
