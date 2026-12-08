using System;
using System.Globalization;

namespace RadioTray.Application.Logging
{
    /// <summary>
    /// Одна запись журнала. Объект неизменяемый: его безопасно передавать между потоками
    /// (колбэк LibVLC, фоновый писатель файла, таймер интерфейса).
    /// </summary>
    public sealed class LogEntry
    {
        public LogEntry(DateTimeOffset timestamp, LogLevel level, string? source, string message)
        {
            Timestamp = timestamp;
            Level = level;
            Source = source;
            Message = message ?? string.Empty;
        }

        public DateTimeOffset Timestamp { get; }

        public LogLevel Level { get; }

        /// <summary>Источник записи: модуль LibVLC, имя класса приложения или null.</summary>
        public string? Source { get; }

        public string Message { get; }

        public string LevelTag => FormatLevel(Level);

        /// <summary>Создаёт запись с текущим местным временем.</summary>
        public static LogEntry Now(LogLevel level, string? source, string message)
        {
            return new LogEntry(DateTimeOffset.Now, level, source, message);
        }

        public static string FormatLevel(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Trace:
                    return "TRC";
                case LogLevel.Debug:
                    return "DBG";
                case LogLevel.Info:
                    return "INF";
                case LogLevel.Warning:
                    return "WRN";
                case LogLevel.Error:
                    return "ERR";
                default:
                    return "???";
            }
        }

        /// <summary>
        /// Строка для файла и для окна: время с миллисекундами, уровень, источник, текст.
        /// </summary>
        public string ToDisplayString()
        {
            var text = string.IsNullOrWhiteSpace(Source)
                ? Message
                : Source!.Trim() + ": " + Message;

            return string.Format(
                CultureInfo.InvariantCulture,
                "{0:yyyy-MM-dd HH:mm:ss.fff} [{1}] {2}",
                Timestamp,
                LevelTag,
                text);
        }

        public override string ToString()
        {
            return ToDisplayString();
        }
    }
}
