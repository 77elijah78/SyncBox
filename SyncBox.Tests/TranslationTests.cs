using System;
using SyncBox.I18n;
using SyncBox.Services;
using Xunit;

namespace SyncBox.Tests
{
    public class TranslationTests
    {
        [Fact]
        public void PersianIsTheDefaultLanguage()
        {
            Assert.Equal(Translator.Persian, new AppSettings().Language);
            Assert.Equal("fa", new AppSettings().Sanitized().Language);
            Assert.True(Translator.IsRightToLeft);
        }

        [Fact]
        public void OnlyPersianAndEnglishExistAndUnknownValuesFallBackToPersian()
        {
            Assert.Equal(Translator.Persian, Translator.Normalize(null));
            Assert.Equal(Translator.Persian, Translator.Normalize("de"));
            Assert.Equal(Translator.Persian, Translator.Normalize(string.Empty));
            Assert.Equal(Translator.English, Translator.Normalize("EN"));
            Assert.Equal(Translator.English, Translator.Normalize(" en "));
        }

        [Fact]
        public void AStoredEnglishChoiceSurvivesSanitizing()
        {
            var settings = new AppSettings { Language = "en" }.Sanitized();

            Assert.Equal(Translator.English, settings.Language);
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
            string previous = Translator.Language;
            try
            {
                Translator.SetLanguage(Translator.Persian);
                Assert.Equal("خانه", Translator.T("L007"));
                Assert.Equal("وضعیت اتصال", Translator.T("L012"));

                Translator.SetLanguage(Translator.English);
                Assert.Equal("Home", Translator.T("L007"));
                Assert.Equal("Connection Status", Translator.T("L012"));
            }
            finally
            {
                Translator.SetLanguage(previous);
            }
        }

        [Fact]
        public void AnUnknownIdComesBackUnchangedInsteadOfThrowing()
        {
            Assert.Equal("L999", Translator.T("L999"));
        }

        [Fact]
        public void StatusSentencesAreTranslatedAndUnknownOnesSurvive()
        {
            string previous = Translator.Language;
            try
            {
                Translator.SetLanguage(Translator.Persian);

                Assert.Equal("متصل", Translator.S("Connected"));
                Assert.Equal("کنترلری پیدا نشد", Translator.S("No controller"));
                Assert.Equal("ضبط متوقف شد: boom", Translator.S("Capture stopped: boom"));
                Assert.Equal("two LEDs", Translator.S("two LEDs"));
                Assert.Equal(string.Empty, Translator.S(null));
            }
            finally
            {
                Translator.SetLanguage(previous);
            }
        }

        [Fact]
        public void EnglishLeavesSentencesAlone()
        {
            string previous = Translator.Language;
            try
            {
                Translator.SetLanguage(Translator.English);

                Assert.Equal("Connected", Translator.S("Connected"));
                Assert.Equal("USB serial · fixed 1,000,000 baud", Translator.S("USB serial · fixed 1,000,000 baud"));
                Assert.False(Translator.IsRightToLeft);
            }
            finally
            {
                Translator.SetLanguage(previous);
            }
        }

        [Fact]
        public void FormattedSentencesKeepTheirArguments()
        {
            string previous = Translator.Language;
            try
            {
                Translator.SetLanguage(Translator.Persian);

                Assert.Equal("3 LEDs", Translator.F("{0} LEDs", 3));
            }
            finally
            {
                Translator.SetLanguage(previous);
            }
        }
    }
}
