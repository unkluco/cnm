using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LightSouls.Game.Replay
{
    public readonly struct DailyRunSession
    {
        public string UtcDay { get; }
        public int Seed { get; }
        public string GameVersion { get; }
        public int SaveVersion { get; }

        public DailyRunSession(string utcDay, int seed, string gameVersion, int saveVersion)
        {
            if (!DailySeedProvider.IsValidUtcDay(utcDay))
                throw new ArgumentException("utcDay must be a valid YYYY-MM-DD calendar date.", nameof(utcDay));
            if (seed <= 0)
                throw new ArgumentOutOfRangeException(nameof(seed), "Seed must be a positive 31-bit integer.");
            if (saveVersion < 0)
                throw new ArgumentOutOfRangeException(nameof(saveVersion), "SaveVersion must be non-negative.");

            UtcDay = utcDay;
            Seed = seed;
            GameVersion = gameVersion ?? string.Empty;
            SaveVersion = saveVersion;
        }
    }

    public static class DailySeedProvider
    {
        public const string SeedPrefix = "light-souls:daily:v1:";

        public static string FormatUtcDay(DateTime utcDate)
        {
            DateTime normalized = utcDate.Kind == DateTimeKind.Utc
                ? utcDate
                : utcDate.ToUniversalTime();
            return normalized.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static bool IsValidUtcDay(string utcDayIso)
        {
            if (string.IsNullOrEmpty(utcDayIso) || utcDayIso.Length != 10)
                return false;

            if (utcDayIso[4] != '-' || utcDayIso[7] != '-')
                return false;

            for (int i = 0; i < 10; i++)
            {
                if (i == 4 || i == 7)
                    continue;
                char c = utcDayIso[i];
                if (c < '0' || c > '9')
                    return false;
            }

            int year = (utcDayIso[0] - '0') * 1000
                + (utcDayIso[1] - '0') * 100
                + (utcDayIso[2] - '0') * 10
                + (utcDayIso[3] - '0');
            int month = (utcDayIso[5] - '0') * 10 + (utcDayIso[6] - '0');
            int day = (utcDayIso[8] - '0') * 10 + (utcDayIso[9] - '0');

            if (year < 1 || month < 1 || month > 12)
                return false;

            return day >= 1 && day <= DateTime.DaysInMonth(year, month);
        }

        public static int DeriveDailySeed(DateTime utcDate)
        {
            return DeriveDailySeed(FormatUtcDay(utcDate));
        }

        public static int DeriveDailySeed(string utcDayIso)
        {
            if (!IsValidUtcDay(utcDayIso))
                throw new ArgumentException("utcDayIso must be a valid YYYY-MM-DD calendar date.", nameof(utcDayIso));

            byte[] input = Encoding.UTF8.GetBytes(SeedPrefix + utcDayIso);
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(input);
            }

            uint value = ((uint)hash[0] << 24)
                | ((uint)hash[1] << 16)
                | ((uint)hash[2] << 8)
                | hash[3];
            int seed = (int)(value & 0x7FFFFFFFu);
            return seed == 0 ? 1 : seed;
        }

        public static DailyRunSession CreateSession(DateTime utcDate, string gameVersion, int saveVersion)
        {
            string utcDay = FormatUtcDay(utcDate);
            int seed = DeriveDailySeed(utcDay);
            return new DailyRunSession(utcDay, seed, gameVersion, saveVersion);
        }
    }
}
