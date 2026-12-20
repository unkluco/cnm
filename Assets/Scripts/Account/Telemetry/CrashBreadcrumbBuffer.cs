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

        private static readonly Regex EmailPattern = new Regex(
            @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
            RegexOptions.Compiled);

        private static readonly Regex BearerOrJwtPattern = new Regex(
            @"(Bearer\s+[A-Za-z0-9\-._~+/]+=*|eyJ[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+|aio_[A-Za-z0-9_\-]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SecretKvPattern = new Regex(
            @"(password|passwd|secret|accessToken|api_key|token)\s*[:=]\s*""?[^\s,""&}]+""?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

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

            string redacted = BearerOrJwtPattern.Replace(input, "[REDACTED]");
            redacted = EmailPattern.Replace(redacted, "[REDACTED]");
            redacted = SecretKvPattern.Replace(redacted, "$1=[REDACTED]");
            return redacted;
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
