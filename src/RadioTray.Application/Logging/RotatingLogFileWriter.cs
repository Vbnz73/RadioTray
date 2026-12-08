using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace RadioTray.Application.Logging
{
    /// <summary>
    /// Фоновый писатель файла журнала: один выделенный поток, ограниченная очередь записей,
    /// ротация по размеру. Ни один публичный метод не выбрасывает исключений наружу:
    /// сбой записи ошибки не должен порождать новое исключение. При первой же ошибке
    /// файловая запись отключается и фиксируется причина.
    /// </summary>
    public sealed class RotatingLogFileWriter : IDisposable
    {
        private const int MaximumEmergencyLineBytes = 64 * 1024;

        private readonly string _path;
        private readonly long _maxBytes;
        private readonly int _maxRotatedFiles;
        private readonly TimeSpan _flushInterval;
        private readonly BlockingCollection<LogEntry> _queue;
        private readonly ManualResetEventSlim _flushRequested = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _flushCompleted = new ManualResetEventSlim(false);
        private readonly object _flushSync = new object();
        private readonly object _emergencySync = new object();
        private readonly object _writerSync = new object();

        private Thread? _worker;
        private StreamWriter? _writer;
        private long _currentLength;
        private DateTime _lastFlushUtc = DateTime.UtcNow;
        private volatile bool _enabled = true;
        private volatile bool _shutdownRequested;
        private volatile bool _disposed;
        private bool _failureReported;
        private long _written;
        private long _dropped;
        private string? _failure;

        public RotatingLogFileWriter(
            string path,
            long maxBytes,
            int maxRotatedFiles,
            int queueCapacity,
            TimeSpan flushInterval)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Не задан путь к файлу журнала.", nameof(path));

            _path = Path.GetFullPath(path);
            _maxBytes = Math.Max(64 * 1024, maxBytes);
            _maxRotatedFiles = Math.Max(0, maxRotatedFiles);
            _flushInterval = flushInterval < TimeSpan.FromMilliseconds(50)
                ? TimeSpan.FromMilliseconds(50)
                : flushInterval;
            _queue = new BlockingCollection<LogEntry>(Math.Max(16, queueCapacity));

            try
            {
                OpenWriter();
                _worker = new Thread(WorkerLoop)
                {
                    IsBackground = true,
                    Name = "RadioTray.LogWriter"
                };
                _worker.Start();
            }
            catch (Exception ex)
            {
                _enabled = false;
                _failure = ex.Message;
                ReportFailureOnce(ex);
            }
        }

        public string FilePath
        {
            get { return _path; }
        }

        /// <summary>Работает ли файловая запись. После первой ошибки становится <c>false</c>.</summary>
        public bool IsEnabled
        {
            get { return _enabled; }
        }

        /// <summary>Описание первой ошибки файловой записи, если она была.</summary>
        public string? Failure
        {
            get { return _failure; }
        }

        public long WrittenCount
        {
            get { return Interlocked.Read(ref _written); }
        }

        /// <summary>Сколько записей не попало в файл из-за переполнения очереди или отказа записи.</summary>
        public long DroppedCount
        {
            get { return Interlocked.Read(ref _dropped); }
        }

        /// <summary>Ставит запись в очередь файловой записи. Не блокирует вызывающий поток.</summary>
        public bool TryEnqueue(LogEntry entry)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));

            if (!_enabled || _disposed)
            {
                Interlocked.Increment(ref _dropped);
                return false;
            }

            try
            {
                if (_queue.TryAdd(entry))
                    return true;
            }
            catch
            {
                // Коллекция могла быть завершена во время остановки приложения.
            }

            Interlocked.Increment(ref _dropped);
            return false;
        }

        /// <summary>
        /// Ожидает, пока все записи из очереди будут записаны и сброшены на диск.
        /// Возвращает <c>false</c>, если дождаться не удалось или запись отключена.
        /// </summary>
        public bool Flush(TimeSpan timeout)
        {
            if (_disposed || !_enabled || _worker == null)
                return false;

            if (timeout <= TimeSpan.Zero)
                timeout = TimeSpan.FromSeconds(1);

            try
            {
                lock (_flushSync)
                {
                    _flushCompleted.Reset();
                    _flushRequested.Set();
                }

                return _flushCompleted.Wait(timeout);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Синхронная запись в обход очереди — только для аварийного завершения процесса,
        /// когда ждать фоновый поток нельзя. Работает один раз и не выбрасывает исключений.
        /// </summary>
        public void WriteEmergency(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            var line = text.Length > MaximumEmergencyLineBytes
                ? text.Substring(0, MaximumEmergencyLineBytes)
                : text;

            try
            {
                lock (_emergencySync)
                {
                    var directory = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);

                    File.AppendAllText(_path, line + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch
            {
                // Аварийная запись не должна выбрасывать исключений даже здесь.
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            try
            {
                _queue.CompleteAdding();
            }
            catch
            {
                // Игнорируем: остановка уже начата.
            }

            _shutdownRequested = true;

            try
            {
                var worker = _worker;
                if (worker != null && worker.IsAlive)
                    worker.Join(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // Поток мог уже завершиться.
            }

            _worker = null;

            try
            {
                CloseWriter();
            }
            catch
            {
                // Закрытие файла не должно мешать завершению приложения.
            }

            try
            {
                _flushRequested.Dispose();
                _flushCompleted.Dispose();
                _queue.Dispose();
            }
            catch
            {
                // Освобождение примитивов синхронизации не критично при выходе.
            }
        }

        private void WorkerLoop()
        {
            try
            {
                while (true)
                {
                    var taken = false;
                    LogEntry? entry = null;

                    try
                    {
                        taken = _queue.TryTake(out entry, 50);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (InvalidOperationException)
                    {
                        break;
                    }

                    if (taken && entry != null)
                    {
                        try
                        {
                            WriteEntry(entry);
                        }
                        catch (Exception ex)
                        {
                            DisableAfterFailure(ex);
                        }
                    }

                    FlushIfDue(false);

                    if (_shutdownRequested && _queue.Count == 0)
                        break;
                }

                DrainRemaining();
                FlushIfDue(true);
            }
            catch (Exception ex)
            {
                DisableAfterFailure(ex);
            }
            finally
            {
                try
                {
                    CloseWriter();
                }
                catch
                {
                    // Ничего сделать нельзя, файл уже недоступен.
                }

                try
                {
                    lock (_flushSync)
                    {
                        _flushCompleted.Set();
                    }
                }
                catch
                {
                    // Примитив мог быть освобождён при выходе.
                }
            }
        }

        private void DrainRemaining()
        {
            LogEntry? entry;
            while (_queue.TryTake(out entry))
            {
                if (entry == null)
                    continue;

                try
                {
                    WriteEntry(entry);
                }
                catch (Exception ex)
                {
                    DisableAfterFailure(ex);
                    return;
                }
            }
        }

        private void WriteEntry(LogEntry entry)
        {
            var writer = _writer;
            if (!_enabled || writer == null)
                return;

            var text = entry.ToDisplayString() + Environment.NewLine;
            var bytes = Encoding.UTF8.GetByteCount(text);

            if (_currentLength > 0 && _currentLength + bytes > _maxBytes)
                Rotate();

            writer = _writer;
            if (writer == null)
                return;

            writer.Write(text);
            _currentLength += bytes;
            Interlocked.Increment(ref _written);
        }

        private void Rotate()
        {
            CloseWriter();

            try
            {
                if (File.Exists(_path))
                {
                    if (_maxRotatedFiles == 0)
                    {
                        File.Delete(_path);
                    }
                    else
                    {
                        var oldest = GetRotatedPath(_maxRotatedFiles);
                        if (File.Exists(oldest))
                            File.Delete(oldest);

                        for (var index = _maxRotatedFiles - 1; index >= 1; index--)
                        {
                            var from = GetRotatedPath(index);
                            if (!File.Exists(from))
                                continue;

                            var to = GetRotatedPath(index + 1);
                            if (File.Exists(to))
                                File.Delete(to);
                            File.Move(from, to);
                        }

                        var first = GetRotatedPath(1);
                        if (File.Exists(first))
                            File.Delete(first);
                        File.Move(_path, first);
                    }
                }
            }
            catch (Exception ex)
            {
                // Ротация не удалась: продолжаем писать в текущий файл, чтобы не потерять журнал.
                _failure = ex.Message;
                ReportFailureOnce(ex);
            }

            OpenWriter();
        }

        private string GetRotatedPath(int index)
        {
            var directory = Path.GetDirectoryName(_path) ?? string.Empty;
            var name = Path.GetFileNameWithoutExtension(_path);
            var extension = Path.GetExtension(_path);
            return Path.Combine(
                directory,
                name + "." + index.ToString(CultureInfo.InvariantCulture) + extension);
        }

        private void OpenWriter()
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _currentLength = stream.Length;
            _writer = new StreamWriter(stream, new UTF8Encoding(false))
            {
                AutoFlush = false
            };
            _lastFlushUtc = DateTime.UtcNow;
        }

        private void CloseWriter()
        {
            lock (_writerSync)
            {
                if (_writer == null)
                    return;

                try
                {
                    _writer.Flush();
                }
                catch
                {
                    // Файл мог стать недоступным.
                }

                try
                {
                    _writer.Dispose();
                }
                catch
                {
                    // Освобождение уже недоступного файла не критично.
                }

                _writer = null;
            }
        }

        private void FlushIfDue(bool force)
        {
            // Запрос сброса удовлетворяется только после того, как очередь опустела:
            // иначе Flush() вернулся бы, не записав все ожидающие строки.
            var requested = _flushRequested.IsSet && _queue.Count == 0;
            if (!force && !requested && DateTime.UtcNow - _lastFlushUtc < _flushInterval)
                return;

            var writer = _writer;
            if (writer != null)
            {
                try
                {
                    writer.Flush();
                }
                catch (Exception ex)
                {
                    DisableAfterFailure(ex);
                }
            }

            _lastFlushUtc = DateTime.UtcNow;

            if (!requested)
                return;

            try
            {
                lock (_flushSync)
                {
                    _flushRequested.Reset();
                    _flushCompleted.Set();
                }
            }
            catch
            {
                // Примитив мог быть освобождён при выходе.
            }
        }

        private void DisableAfterFailure(Exception ex)
        {
            _enabled = false;
            _failure = ex.Message;
            ReportFailureOnce(ex);
            Interlocked.Increment(ref _dropped);

            try
            {
                lock (_flushSync)
                {
                    _flushRequested.Reset();
                    _flushCompleted.Set();
                }
            }
            catch
            {
                // Игнорируем: примитив уже освобождён.
            }
        }

        private void ReportFailureOnce(Exception ex)
        {
            if (_failureReported)
                return;

            _failureReported = true;

            try
            {
                // Никаких обращений к собственному журналу: только Trace,
                // чтобы диагностика сбоя не вызвала новое исключение.
                Trace.WriteLine("RadioTray: запись журнала в файл отключена. " + ex.GetType().Name + ": " + ex.Message);
            }
            catch
            {
                // Даже Trace может быть недоступен.
            }
        }
    }
}
