using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace RadioTray.Application.Logging
{
    /// <summary>
    /// Настройки журналирования. По умолчанию включён обычный режим: LibVLC не пишет
    /// подробный журнал, в файл и в окно попадают предупреждения и ошибки.
    /// Диагностический режим включается файлом настроек или переменной среды.
    /// </summary>
    public sealed class LogSettings
    {
        /// <summary>Переменная среды, включающая диагностический режим: <c>1</c>, <c>on</c>, <c>debug</c>.</summary>
        public const string DiagnosticsEnvironmentVariable = "RADIOTRAY_DIAGNOSTICS";

        private const long BytesInMegabyte = 1024L * 1024L;

        public bool DiagnosticsEnabled { get; set; }

        /// <summary>Порог записи для всего журнала (файл и окно).</summary>
        public LogLevel MinimumLevel { get; set; } = LogLevel.Info;

        /// <summary>Сколько строк хранится в окне диагностики.</summary>
        public int MaxVisualLines { get; set; } = 300;

        /// <summary>Сколько записей забирает один тик таймера окна.</summary>
        public int VisualBatchSize { get; set; } = 200;

        /// <summary>Ёмкость буфера между фоновыми потоками и окном.</summary>
        public int VisualCapacity { get; set; } = 1024;

        /// <summary>Ёмкость очереди фонового писателя файла.</summary>
        public int FileQueueCapacity { get; set; } = 4096;

        public long MaxFileBytes { get; set; } = 4L * BytesInMegabyte;

        public int MaxRotatedFiles { get; set; } = 3;

        public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>Сколько ждать остановки фонового писателя при закрытии журнала.</summary>
        public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>Был ли уровень задан явно в настройках или переменной среды.</summary>
        internal bool MinimumLevelSpecified { get; set; }

        /// <summary>
        /// Порог для сообщений LibVLC. В обычном режиме пропускаются только предупреждения
        /// и ошибки, в диагностическом — всё, включая отладочные сообщения.
        /// </summary>
        public LogLevel LibVlcMinimumLevel
        {
            get { return DiagnosticsEnabled ? LogLevel.Trace : LogLevel.Warning; }
        }

        public static LogSettings CreateDefault()
        {
            return new LogSettings();
        }

        public static string GetDefaultSettingsPath()
        {
            return Path.Combine(LogPipeline.GetDefaultLogDirectory(), "diagnostics.txt");
        }

        /// <summary>
        /// Загружает настройки из файла и переменной среды. Никогда не выбрасывает исключений:
        /// при любой ошибке возвращаются значения по умолчанию.
        /// </summary>
        public static LogSettings Load(string? settingsPath)
        {
            var settings = new LogSettings();

            try
            {
                if (!string.IsNullOrWhiteSpace(settingsPath) && File.Exists(settingsPath))
                    ApplyLines(settings, File.ReadAllLines(settingsPath!));
            }
            catch
            {
                // Повреждённый файл настроек не должен мешать запуску приложения.
            }

            try
            {
                ApplyEnvironment(settings, Environment.GetEnvironmentVariable(DiagnosticsEnvironmentVariable));
            }
            catch
            {
                // Отсутствие доступа к переменным среды не является ошибкой.
            }

            settings.Normalize();
            return settings;
        }

        /// <summary>Применяет строки файла настроек вида <c>ключ=значение</c>. Неизвестные строки игнорируются.</summary>
        public static void ApplyLines(LogSettings settings, IEnumerable<string> lines)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (lines == null) return;

            foreach (var rawLine in lines)
            {
                if (string.IsNullOrWhiteSpace(rawLine))
                    continue;

                var line = rawLine.Trim();
                if (line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal))
                    continue;

                var separator = line.IndexOf('=');
                if (separator <= 0)
                    continue;

                var key = line.Substring(0, separator).Trim();
                var value = line.Substring(separator + 1).Trim();
                ApplySetting(settings, key, value);
            }
        }

        /// <summary>Применяет значение переменной среды диагностического режима.</summary>
        public static void ApplyEnvironment(LogSettings settings, string? value)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (string.IsNullOrWhiteSpace(value))
                return;

            var normalized = value!.Trim().ToLowerInvariant();
            switch (normalized)
            {
                case "1":
                case "true":
                case "on":
                case "yes":
                case "debug":
                    settings.DiagnosticsEnabled = true;
                    if (!settings.MinimumLevelSpecified)
                        settings.MinimumLevel = LogLevel.Debug;
                    break;
                case "trace":
                    settings.DiagnosticsEnabled = true;
                    settings.MinimumLevel = LogLevel.Trace;
                    settings.MinimumLevelSpecified = true;
                    break;
                case "0":
                case "false":
                case "off":
                case "no":
                    settings.DiagnosticsEnabled = false;
                    if (!settings.MinimumLevelSpecified)
                        settings.MinimumLevel = LogLevel.Info;
                    break;
            }
        }

        /// <summary>Приводит значения к безопасным пределам, чтобы опечатка в настройках не ломала приложение.</summary>
        public void Normalize()
        {
            if (!Enum.IsDefined(typeof(LogLevel), MinimumLevel))
                MinimumLevel = LogLevel.Info;

            MaxVisualLines = Clamp(MaxVisualLines, 50, 5000);
            VisualBatchSize = Clamp(VisualBatchSize, 25, 1000);
            VisualCapacity = Clamp(VisualCapacity, Math.Max(256, MaxVisualLines), 65536);
            FileQueueCapacity = Clamp(FileQueueCapacity, 256, 65536);
            MaxRotatedFiles = Clamp(MaxRotatedFiles, 0, 20);

            if (MaxFileBytes < 64 * 1024)
                MaxFileBytes = 64 * 1024;
            if (MaxFileBytes > 1024L * BytesInMegabyte)
                MaxFileBytes = 1024L * BytesInMegabyte;

            if (FlushInterval < TimeSpan.FromMilliseconds(100))
                FlushInterval = TimeSpan.FromMilliseconds(100);
            if (FlushInterval > TimeSpan.FromSeconds(30))
                FlushInterval = TimeSpan.FromSeconds(30);

            if (ShutdownTimeout < TimeSpan.FromMilliseconds(100))
                ShutdownTimeout = TimeSpan.FromMilliseconds(100);
            if (ShutdownTimeout > TimeSpan.FromSeconds(10))
                ShutdownTimeout = TimeSpan.FromSeconds(10);

            if (DiagnosticsEnabled && !MinimumLevelSpecified && MinimumLevel > LogLevel.Debug)
                MinimumLevel = LogLevel.Debug;
        }

        private static void ApplySetting(LogSettings settings, string key, string value)
        {
            switch (key.ToLowerInvariant())
            {
                case "diagnostics":
                case "diagnostic":
                    settings.DiagnosticsEnabled = IsTrue(value);
                    if (!settings.MinimumLevelSpecified)
                        settings.MinimumLevel = settings.DiagnosticsEnabled ? LogLevel.Debug : LogLevel.Info;
                    break;

                case "level":
                    if (TryParseLevel(value, out var level))
                    {
                        settings.MinimumLevel = level;
                        settings.MinimumLevelSpecified = true;
                    }
                    break;

                case "maxvisuallines":
                    settings.MaxVisualLines = ParseInt(value, settings.MaxVisualLines);
                    break;

                case "visualbatchsize":
                    settings.VisualBatchSize = ParseInt(value, settings.VisualBatchSize);
                    break;

                case "maxfilemb":
                    settings.MaxFileBytes = ParseMegabytes(value, settings.MaxFileBytes);
                    break;

                case "maxrotatedfiles":
                    settings.MaxRotatedFiles = ParseInt(value, settings.MaxRotatedFiles);
                    break;

                case "flushseconds":
                    settings.FlushInterval = ParseSeconds(value, settings.FlushInterval);
                    break;

                case "shutdowntimeoutseconds":
                    settings.ShutdownTimeout = ParseSeconds(value, settings.ShutdownTimeout);
                    break;
            }
        }

        private static bool IsTrue(string value)
        {
            var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
            return normalized == "1" || normalized == "true" || normalized == "on" ||
                   normalized == "yes" || normalized == "debug" || normalized == "trace";
        }

        private static bool TryParseLevel(string value, out LogLevel level)
        {
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "trace":
                    level = LogLevel.Trace;
                    return true;
                case "debug":
                    level = LogLevel.Debug;
                    return true;
                case "info":
                case "information":
                    level = LogLevel.Info;
                    return true;
                case "warning":
                case "warn":
                    level = LogLevel.Warning;
                    return true;
                case "error":
                    level = LogLevel.Error;
                    return true;
                default:
                    level = LogLevel.Info;
                    return false;
            }
        }

        private static int ParseInt(string value, int fallback)
        {
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : fallback;
        }

        private static long ParseMegabytes(string value, long fallback)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var megabytes) &&
                !double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out megabytes))
                return fallback;

            if (megabytes <= 0)
                return fallback;

            return (long)(megabytes * BytesInMegabyte);
        }

        private static TimeSpan ParseSeconds(string value, TimeSpan fallback)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                !double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out seconds))
                return fallback;

            if (seconds <= 0)
                return fallback;

            return TimeSpan.FromSeconds(seconds);
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            if (value < minimum) return minimum;
            if (value > maximum) return maximum;
            return value;
        }
    }
}
