using System.Text;

namespace GLR.Tests
{
    public class GlkTests
    {
        [Theory]
        [InlineData("Straße", "STRASSE")]
        [InlineData("ﬃ", "FFI")]
        [InlineData("ΐ", "\u0399\u0308\u0301")]
        [InlineData("ᾀ", "ἈΙ")]
        [InlineData("ᾈ", "ἈΙ")]
        [InlineData("ᾷ", "\u0391\u0342\u0399")]
        [InlineData("ẘ", "W\u030A")]
        [InlineData("ӂ", "Ӂ")]
        [InlineData("😀ab", "😀AB")]
        public void UpperCase(string text, string expected) =>
            Assert.Equal(GlkCase.ToNumbers(expected), GlkCase.ToUpper(GlkCase.ToNumbers(text)));

        [Theory]
        [InlineData("ǆabc", "ǅabc")]
        [InlineData("ßABC", "SsABC")]
        [InlineData("ᾀ", "ᾈ")]
        public void TitleCase(string text, string expected) =>
            Assert.Equal(GlkCase.ToNumbers(expected), GlkCase.ToTitle(GlkCase.ToNumbers(text), lowersRest: false));

        [Fact]
        public void NormalForms()
        {
            Assert.Equal([0x65, 0x301], GlkCase.Normalize([0xE9], NormalizationForm.FormD));
            Assert.Equal([0xE9], GlkCase.Normalize([0x65, 0x301], NormalizationForm.FormC));
        }

        [Theory]
        [InlineData(0, 1970, 1, 1, 4)]
        [InlineData(-1, 1969, 12, 31, 3)]
        [InlineData(951782400, 2000, 2, 29, 2)]
        [InlineData(4107542400, 2100, 3, 1, 1)]
        [InlineData(-62135596800 - 86400, 0, 12, 31, 0)]
        public void Dates(long seconds, int year, int month, int day, int weekday)
        {
            GlkDate date = GlkClock.ToDate(seconds, 5, isLocal: false);

            Assert.Equal((year, month, day, weekday), (date.Year, date.Month, date.Day, date.Weekday));
            Assert.Equal((seconds, 5), GlkClock.ToTime(date, isLocal: false));
        }

        [Fact]
        public void DatesOutsideOfTheirRange()
        {
            GlkDate date = new(Year: 2023, Month: 14, Day: 0, Weekday: 0, Hour: 24, Minute: -1, Second: 60, Microsecond: -1);
            (long seconds, int microseconds) = GlkClock.ToTime(date, isLocal: false);

            // the 1st of February 2024, less a microsecond
            Assert.Equal(new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() - 1, seconds);
            Assert.Equal(999_999, microseconds);
        }

        [Theory]
        [InlineData("save", ".glkdata", "save.glkdata")]
        [InlineData("../a\\b:c.txt", ".glkdata", "null.glkdata")]
        [InlineData("a/b<>c", ".glkdata", "abc.glkdata")]
        public void FileNames(string name, string extension, string expected)
        {
            Assert.EndsWith(extension, expected);
            Assert.Equal(expected, GlkFileReference.CleanName(name, (uint)GlkFileUsage.Data));
        }
    }
}
