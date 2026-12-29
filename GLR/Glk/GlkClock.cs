namespace GLR
{
    /// <summary>A date and time in its parts, as Glk has them. When it comes from a game, the parts can be outside of their usual range.</summary>
    internal readonly record struct GlkDate(int Year, int Month, int Day, int Weekday, int Hour, int Minute, int Second, int Microsecond);

    /// <summary>
    /// Conversions between dates and Unix times. Our own, as games may use years that .NET's dates don't have.
    /// </summary>
    internal static class GlkClock
    {
        private const long SecondsPerDay = 24 * 60 * 60;
        private const int MicrosecondsPerSecond = 1_000_000;

        public static (long Seconds, int Microseconds) Now()
        {
            long ticks = DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks;

            return (ticks / TimeSpan.TicksPerSecond, (int)(ticks % TimeSpan.TicksPerSecond / TimeSpan.TicksPerMicrosecond));
        }

        public static GlkDate ToDate(long seconds, int microseconds, bool isLocal)
        {
            if (isLocal)
            {
                seconds += GetOffset(seconds);
            }

            long day = FloorDivide(seconds, SecondsPerDay);
            int rest = (int)(seconds - day * SecondsPerDay);

            (int year, int month, int dayOfMonth) = FromDayNumber(day);

            // The first day was a Thursday
            int weekday = (int)((day % 7 + 7 + 4) % 7);

            return new GlkDate(year, month, dayOfMonth, weekday, rest / 3600, rest / 60 % 60, rest % 60, microseconds);
        }

        public static (long Seconds, int Microseconds) ToTime(GlkDate date, bool isLocal)
        {
            long months = date.Year * 12L + date.Month - 1;
            long year = FloorDivide(months, 12);
            long extraSeconds = FloorDivide(date.Microsecond, MicrosecondsPerSecond);

            long seconds = (ToDayNumber(year, (int)(months - year * 12) + 1) + date.Day - 1) * SecondsPerDay +
                date.Hour * 3600L + date.Minute * 60L + date.Second + extraSeconds;

            if (isLocal)
            {
                // The offset is for the time itself, which is only known with it: the second try is right but for changes of the clock
                long guess = seconds - GetOffset(seconds);

                seconds -= GetOffset(guess);
            }

            return (seconds, (int)(date.Microsecond - extraSeconds * MicrosecondsPerSecond));
        }

        public static long FloorDivide(long value, long divisor)
        {
            long quotient = value / divisor;

            return value % divisor != 0 && value < 0 != divisor < 0 ? quotient - 1 : quotient;
        }

        private static long GetOffset(long seconds)
        {
            long min = DateTimeOffset.MinValue.ToUnixTimeSeconds() + SecondsPerDay;
            long max = DateTimeOffset.MaxValue.ToUnixTimeSeconds() - SecondsPerDay;

            DateTimeOffset time = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, min, max));

            return (long)TimeZoneInfo.Local.GetUtcOffset(time).TotalSeconds;
        }

        // The next two are days_from_civil and civil_from_days by Howard Hinnant (public domain,
        // https://howardhinnant.github.io/date_algorithms.html). Years start in March there, so that a leap day comes last.
        private static long ToDayNumber(long year, int month)
        {
            year -= month <= 2 ? 1 : 0;

            long era = FloorDivide(year, 400);
            long yearOfEra = year - era * 400;
            long dayOfYear = (153 * (month > 2 ? month - 3 : month + 9) + 2) / 5;
            long dayOfEra = yearOfEra * 365 + yearOfEra / 4 - yearOfEra / 100 + dayOfYear;

            return era * 146097 + dayOfEra - 719468;
        }

        private static (int Year, int Month, int Day) FromDayNumber(long number)
        {
            number += 719468;

            long era = FloorDivide(number, 146097);
            long dayOfEra = number - era * 146097;
            long yearOfEra = (dayOfEra - dayOfEra / 1460 + dayOfEra / 36524 - dayOfEra / 146096) / 365;
            long dayOfYear = dayOfEra - (365 * yearOfEra + yearOfEra / 4 - yearOfEra / 100);
            long month = (5 * dayOfYear + 2) / 153;
            int day = (int)(dayOfYear - (153 * month + 2) / 5 + 1);

            month = month < 10 ? month + 3 : month - 9;

            return ((int)(yearOfEra + era * 400 + (month <= 2 ? 1 : 0)), (int)month, day);
        }
    }
}
