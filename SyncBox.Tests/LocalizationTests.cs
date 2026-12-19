using System;
using SyncBox.Localization;
using SyncBox.Services;
using Xunit;

namespace SyncBox.Tests
{
    public class LocalizationTests
    {
        [Fact]
        public void PersianIsTheDefaultLanguage()
        {
            Assert.Equal(Localization.Persian, new AppSettings().Language);
            Assert.Equal("fa", new AppSettings().Sanitized().Language);
            Assert.True(Localization.IsRightToLeft);
        }

        [Fact]
        public void OnlyPersianAndEnglishExistAndUnknownValuesFallBackToPersian()
        {
            Assert.Equal(Localization.Persian, Localization.Normalize(null));
            Assert.Equal(Localization.Persian, Localization.Normalize("de"));
            Assert.Equal(Localization.Persian, Localization.Normalize(string.Empty));
            Assert.Equal(Localization.English, Localization.Normalize("EN"));
            Assert.Equal(Localization.English, Localization.Normalize(" en "));
        }

        [Fact]
        public void AStoredEnglishChoiceSurvivesSanitizing()
        {
            var settings = new AppSettings { Language = "en" }.Sanitized();

            Assert.Equal(Localization.English, settings.Language);
        }

        [Fact]
        public void EveryUiStringHasBothLanguages()
        {
            Assert.True(UiStrings.All.Count >= 150, "The window lost its string table.");

            foreach (var entry in UiStrings.All)
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.Value.En), entry.Key + " has no English text.");
                Assert.False(string.IsNullOrWhiteSpace(entry.Value.Fa), entry.Key + " has no Persian text.");
            }
        }

        [Fact]
        public void TheSameIdReadsInTheChosenLanguage()
        {
            string previous = Localization.Language;
            try
            {
                Localization.SetLanguage(Localization.Persian);
                Assert.Equal("خانه", Localization.T("L007"));
                Assert.Equal("وضعیت اتصال", Localization.T("L012"));

                Localization.SetLanguage(Localization.English);
                Assert.Equal("Home", Localization.T("L007"));
                Assert.Equal("Connection Status", Localization.T("L012"));
            }
            finally
            {
                Localization.SetLanguage(previous);
            }
        }

        [Fact]
        public void AnUnknownIdComesBackUnchangedInsteadOfThrowing()
        {
            Assert.Equal("L999", Localization.T("L999"));
        }

        [Fact]
        public void StatusSentencesAreTranslatedAndUnknownOnesSurvive()
        {
            string previous = Localization.Language;
            try
            {
                Localization.SetLanguage(Localization.Persian);

                Assert.Equal("متصل", Localization.S("Connected"));
                Assert.Equal("کنترلری پیدا نشد", Localization.S("No controller"));
                Assert.Equal("ضبط متوقف شد: boom", Localization.S("Capture stopped: boom"));
                Assert.Equal("two LEDs", Localization.S("two LEDs"));
                Assert.Equal(string.Empty, Localization.S(null));
            }
            finally
            {
                Localization.SetLanguage(previous);
            }
        }

        [Fact]
        public void EnglishLeavesSentencesAlone()
        {
            string previous = Localization.Language;
            try
            {
                Localization.SetLanguage(Localization.English);

                Assert.Equal("Connected", Localization.S("Connected"));
                Assert.Equal("USB serial · fixed 1,000,000 baud", Localization.S("USB serial · fixed 1,000,000 baud"));
                Assert.False(Localization.IsRightToLeft);
            }
            finally
            {
                Localization.SetLanguage(previous);
            }
        }

        [Fact]
        public void FormattedSentencesKeepTheirArguments()
        {
            string previous = Localization.Language;
            try
            {
                Localization.SetLanguage(Localization.Persian);

                Assert.Equal("3 LEDs", Localization.F("{0} LEDs", 3));
            }
            finally
            {
                Localization.SetLanguage(previous);
            }
        }
    }
}
