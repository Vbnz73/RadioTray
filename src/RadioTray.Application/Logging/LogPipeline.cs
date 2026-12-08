using System;
using System.Collections.Generic;
using System.IO;

namespace RadioTray.Application.Logging
{
    /// <summary>
    /// Единая точка журналирования приложения. Запись никогда не выполняется в потоке
    /// интерфейса: сообщение кладётся в ограниченный буфер для окна и в очередь фонового
    /// писателя файла. Окно забирает сообщения пачками по таймеру.
    /// </summary>
    public sealed class LogPipeline : IDisposable
    {
        private const int MaximumExceptionTextLength = 8 * 1024;

        private readonly BoundedLogBuffer _visualBuffer;
        private readonly RotatingLogFileWriter? _fileWriter;
        private readonly object _emergencySync = new object();
        private bool _disposed;

        public LogPipeline(LogSettings settings, string logFilePath)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (string.IsNullOrWhiteSpace(logFilePath))
                throw new ArgumentException("Не задан путь к файлу журнала.", nameof(logFilePath));

            LogFilePath = Path.GetFullPath(logFilePath);
            _visualBuffer = new BoundedLogBuffer(Settings.VisualCapacity);
            _fileWriter = new RotatingLogFileWriter(
                LogFilePath,
                Settings.MaxFileBytes,
                Settings.MaxRotatedFiles,
                Settings.FileQueueCapacity,
                Settings.FlushInterval,
                Settings.ShutdownTimeout);
        }

        public LogSettings Settings { get; }

        public string LogFilePath { get; }

        public string SettingsPath
        {
            get { return LogSettings.GetDefaultSettingsPath(); }
        }

        /// <summary>Работает ли запись в файл. Если нет — причина в <see cref="FileFailure"/>.</summary>
        public bool IsFileLoggingEnabled
        {
            get { return _fileWriter != null && _fileWriter.IsEnabled; }
        }

        public string? FileFailure
        {
            get { return _fileWriter?.Failure; }
        }

        public long DroppedCount
        {
            get
            {
                var dropped = _visualBuffer.DroppedCount;
                if (_fileWriter != null)
                    dropped += _fileWriter.DroppedCount;
                return dropped;
            }
        }

        /// <summary>Сколько важных записей (предупреждения и ошибки) не попало в файл.</summary>
        public long DroppedImportantCount
        {
            get { return _fileWriter == null ? 0 : _fileWriter.DroppedImportantCount; }
        }

        /// <summary>Сколько диагностических записей не попало в файл.</summary>
        public long DroppedDiagnosticCount
        {
            get { return _fileWriter == null ? 0 : _fileWriter.DroppedDiagnosticCount; }
        }

        /// <summary>Завершился ли фоновый писатель файла штатно.</summary>
        public bool IsShutdownCompleted
        {
            get { return _fileWriter == null || _fileWriter.IsShutdownCompleted; }
        }

        /// <summary>Был ли фоновый писатель оставлен из-за превышения времени ожидания при закрытии.</summary>
        public bool WorkerAbandoned
        {
            get { return _fileWriter != null && _fileWriter.WorkerAbandoned; }
        }

        public static string GetDefaultLogDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RadioTray");
        }

        public static string GetDefaultLogFilePath()
        {
            return Path.Combine(GetDefaultLogDirectory(), "prototype.log");
        }

        /// <summary>Создаёт журнал с настройками по умолчанию для текущего пользователя.</summary>
        public static LogPipeline CreateDefault()
        {
            var settings = LogSettings.Load(LogSettings.GetDefaultSettingsPath());
            return new LogPipeline(settings, GetDefaultLogFilePath());
        }

        public bool IsEnabled(LogLevel level)
        {
            return level >= Settings.MinimumLevel;
        }

        /// <summary>
        /// Добавляет запись. Не блокирует вызывающий поток, не обращается к Dispatcher
        /// и не выбрасывает исключений.
        /// </summary>
        public void Write(LogLevel level, string? source, string message)
        {
            try
            {
                if (_disposed || level < Settings.MinimumLevel)
                    return;

                var entry = LogEntry.Now(level, source, message);
                _visualBuffer.TryEnqueue(entry);
                _fileWriter?.TryEnqueue(entry);
            }
            catch
            {
                // Журналирование не должно влиять на работу приложения.
            }
        }

        public void Write(LogLevel level, string? source, string message, Exception? exception)
        {
            if (exception == null)
            {
                Write(level, source, message);
                return;
            }

            Write(level, source, message + Environment.NewLine + FormatException(exception));
        }

        /// <summary>Записывает исключение как ошибку с сохранением стека вызовов.</summary>
        public void WriteException(string? source, string context, Exception exception)
        {
            if (exception == null)
                return;

            Write(LogLevel.Error, source, context, exception);
        }

        /// <summary>Забирает пачку записей для отображения в окне.</summary>
        public IList<LogEntry> TakeBatch(int max)
        {
            try
            {
                return _visualBuffer.TakeBatch(max);
            }
            catch
            {
                return new List<LogEntry>();
            }
        }

        /// <summary>Ожидает сброса файла на диск. Возвращает <c>false</c>, если не удалось.</summary>
        public bool Flush(TimeSpan timeout)
        {
            if (_fileWriter == null)
                return false;

            return _fileWriter.Flush(timeout);
        }

        /// <summary>
        /// Аварийная запись в обход очереди: используется, когда процесс завершается
        /// и дождаться фонового потока нельзя. Не выбрасывает исключений.
        /// </summary>
        public void WriteEmergency(LogLevel level, string? source, string message, Exception? exception)
        {
            try
            {
                var entry = LogEntry.Now(level, source, message);
                var text = entry.ToDisplayString();

                if (exception != null)
                {
                    var formatted = FormatException(exception);
                    if (formatted.Length > MaximumExceptionTextLength)
                        formatted = formatted.Substring(0, MaximumExceptionTextLength);

                    text = text + Environment.NewLine + formatted;
                }

                lock (_emergencySync)
                {
                    _fileWriter?.WriteEmergency(text);
                }
            }
            catch
            {
                // Аварийная запись не должна порождать новое исключение.
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            try
            {
                // Бюджет закрытия задаётся теми же настройками, что и ожидание остановки писателя:
                // сброс и остановка вместе не превышают двух таких интервалов.
                _fileWriter?.Flush(Settings.ShutdownTimeout);
            }
            catch
            {
                // Сброс не критичен при выходе.
            }

            try
            {
                _fileWriter?.Dispose();
            }
            catch
            {
                // Освобождение не должно мешать завершению приложения.
            }
        }

        private static string FormatException(Exception exception)
        {
            var text = exception.ToString();
            if (text.Length > MaximumExceptionTextLength)
                text = text.Substring(0, MaximumExceptionTextLength) + "… (обрезано)";

            return text;
        }
    }
}
