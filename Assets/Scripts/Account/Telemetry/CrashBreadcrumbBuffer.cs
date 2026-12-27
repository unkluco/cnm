using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace LightSouls.Account.Telemetry
{
    public readonly struct CrashBreadcrumb
    {
        public readonly LogType Type;
        public readonly string Message;
        public readonly string StackTrace;
        public readonly string TimestampUtc;

        public CrashBreadcrumb(LogType type, string message, string stackTrace, string timestampUtc)
        {
            Type = type;
            Message = message ?? string.Empty;
            StackTrace = stackTrace ?? string.Empty;
            TimestampUtc = timestampUtc ?? string.Empty;
        }
    }

    /// <summary>
    /// Thread-safe fixed-capacity ring buffer capturing runtime errors/exceptions with stack truncation
    /// and automatic PII/secret redaction. Never logs raw stroke coordinates or credentials.
    /// </summary>
    public sealed class CrashBreadcrumbBuffer : IDisposable
    {
        public const int DefaultCapacity = 32;
        public const int MaxMessageLength = 256;
        public const int MaxStackLength = 512;

        private static readonly Regex PemPrivateKeyPattern = new Regex(
            @"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY-----|$)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex EmailPattern = new Regex(
            @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
            RegexOptions.Compiled);

        private static readonly Regex BearerOrJwtPattern = new Regex(
            @"(Bearer\s+[A-Za-z0-9\-._~+/]+=*|eyJ[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+|aio_[A-Za-z0-9_\-]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SecretKvPattern = new Regex(
            @"(password|passwd|secret|accessToken|authorization|cookie|api_key|private_key|token)\s*[:=]\s*""?[^\s,""&}]+""?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex Ipv4Pattern = new Regex(
            @"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b",
            RegexOptions.Compiled);

        private static readonly Regex CardCandidatePattern = new Regex(
            @"(?<!\d)(?:\d[ -]?){12,18}\d(?!\d)",
            RegexOptions.Compiled);

        private static readonly Regex PhonePattern = new Regex(
            @"(?<!\w)\+?\d[\d\s\-().]{7,}\d(?!\w)",
            RegexOptions.Compiled);

        [ThreadStatic]
        private static bool _inHandler;

        private readonly object _gate = new object();
        private readonly CrashBreadcrumb[] _ring;
        private int _nextIndex;
        private int _count;
        private bool _listening;
        private bool _disposed;

        public int Capacity => _ring.Length;

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _count;
                }
            }
        }

        public CrashBreadcrumbBuffer(int capacity = DefaultCapacity)
        {
            int safeCap = Math.Max(1, capacity);
            _ring = new CrashBreadcrumb[safeCap];
        }

        public static string RedactSensitiveText(string input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return string.Empty;
            }

            string redacted = PemPrivateKeyPattern.Replace(input, "[REDACTED]");
            redacted = BearerOrJwtPattern.Replace(redacted, "[REDACTED]");
            redacted = EmailPattern.Replace(redacted, "[REDACTED]");
            redacted = SecretKvPattern.Replace(redacted, "$1=[REDACTED]");
            redacted = CardCandidatePattern.Replace(redacted, match =>
            {
                string digits = ExtractDigits(match.Value);
                return digits.Length >= 13 && digits.Length <= 19 && PassesLuhn(digits)
                    ? "[REDACTED]"
                    : match.Value;
            });
            redacted = Ipv4Pattern.Replace(redacted, "[REDACTED]");
            redacted = PhonePattern.Replace(redacted, match =>
            {
                string digits = ExtractDigits(match.Value);
                return digits.Length >= 9 && digits.Length <= 15
                    ? "[REDACTED]"
                    : match.Value;
            });
            return redacted;
        }

        private static string ExtractDigits(string text)
        {
            var chars = new char[text.Length];
            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= '0' && c <= '9')
                {
                    chars[count++] = c;
                }
            }
            return new string(chars, 0, count);
        }

        private static bool PassesLuhn(string digits)
        {
            int sum = 0;
            bool doubleDigit = false;
            for (int i = digits.Length - 1; i >= 0; i--)
            {
                int d = digits[i] - '0';
                if (doubleDigit)
                {
                    d *= 2;
                    if (d > 9) d -= 9;
                }
                sum += d;
                doubleDigit = !doubleDigit;
            }
            return sum % 10 == 0;
        }

        public void StartListening()
        {
            if (_listening || _disposed)
            {
                return;
            }

            Application.logMessageReceivedThreaded += HandleLogThreaded;
            Application.quitting += StopListening;
            _listening = true;
        }

        public void StopListening()
        {
            if (!_listening)
            {
                return;
            }

            Application.logMessageReceivedThreaded -= HandleLogThreaded;
            Application.quitting -= StopListening;
            _listening = false;
        }

        public void RecordManual(string message, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Assert && type != LogType.Exception)
            {
                return;
            }

            string cleanMessage = Truncate(RedactSensitiveText(message), MaxMessageLength);
            string cleanStack = Truncate(RedactSensitiveText(stackTrace), MaxStackLength);
            var entry = new CrashBreadcrumb(type, cleanMessage, cleanStack, DateTime.UtcNow.ToString("O"));

            lock (_gate)
            {
                _ring[_nextIndex] = entry;
                _nextIndex = (_nextIndex + 1) % _ring.Length;
                if (_count < _ring.Length)
                {
                    _count++;
                }
            }
        }

        public CrashBreadcrumb[] Snapshot()
        {
            lock (_gate)
            {
                var result = new CrashBreadcrumb[_count];
                if (_count == 0)
                {
                    return result;
                }

                int start = (_nextIndex - _count + _ring.Length) % _ring.Length;
                for (int i = 0; i < _count; i++)
                {
                    result[i] = _ring[(start + i) % _ring.Length];
                }
                return result;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopListening();
        }

        private void HandleLogThreaded(string condition, string stackTrace, LogType type)
        {
            if (_inHandler)
            {
                return;
            }
            if (!string.IsNullOrEmpty(condition) && condition.StartsWith("[Telemetry]", StringComparison.Ordinal))
            {
                return;
            }

            try
            {
                _inHandler = true;
                RecordManual(condition, stackTrace, type);
            }
            finally
            {
                _inHandler = false;
            }
        }

        private static string Truncate(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
            {
                return text ?? string.Empty;
            }
            return text.Substring(0, maxLength);
        }
    }
}
