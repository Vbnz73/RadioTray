using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace RadioTray.Application.Logging
{
    /// <summary>
    /// Фоновый писатель файла журнала: один выделенный поток, ограниченная приоритетная
    /// очередь, ротация по размеру. Ни один публичный метод не выбрасывает исключений наружу:
    /// сбой записи ошибки не должен порождать новое исключение. При первой же ошибке
    /// файловая запись отключается и фиксируется причина.
    /// <para>
    /// Завершение согласовано: писатель закрывается и примитивы синхронизации освобождаются
    /// только после фактической остановки фонового потока. Если поток не успел завершиться
    /// за отведённое время, он помечается «оставленным»: писатель и примитивы не трогаются,
    /// поток доработает очередь и закроет файл сам в своём блоке finally.
    /// </para>
    /// </summary>
    public sealed class RotatingLogFileWriter : IDisposable
    {
        private const int MaximumEmergencyLineBytes = 64 * 1024;
        private static readonly TimeSpan DefaultShutdownTimeout = TimeSpan.FromSeconds(2);
        private const int WorkerWaitMilliseconds = 50;

        private readonly string _path;
        private readonly long _maxBytes;
        private readonly int _maxRotatedFiles;
        private readonly TimeSpan _flushInterval;
        private readonly TimeSpan _shutdownTimeout;
        private readonly PrioritizedLogQueue _queue;
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private readonly ManualResetEventSlim _flushRequested = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _flushCompleted = new ManualResetEventSlim(false);
        private readonly object _flushSync = new object();
        // Один шлюз защищает StreamWriter и операции ротации от фоновой и аварийной записи.
        private readonly object _writerSync = new object();

        private Thread? _worker;
        private StreamWriter? _writer;
        private long _currentLength;
        private DateTime _lastFlushUtc = DateTime.UtcNow;
        private volatile bool _enabled = true;
        private volatile bool _shutdownRequested;
        private volatile bool _disposed;
        private volatile bool _workerAbandoned;
        private volatile bool _shutdownCompleted;
        private bool _failureReported;
        private bool _abandonReported;
        private long _written;
        private long _disabledDrops;
        private long _disabledImportantDrops;
        private string? _failure;

        public RotatingLogFileWriter(
            string path,
            long maxBytes,
            int maxRotatedFiles,
            int queueCapacity,
            TimeSpan flushInterval,
            TimeSpan shutdownTimeout = default(TimeSpan))
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Не задан путь к файлу журнала.", nameof(path));

            _path = Path.GetFullPath(path);
            _maxBytes = Math.Max(64 * 1024, maxBytes);
            _maxRotatedFiles = Math.Max(0, maxRotatedFiles);
            _flushInterval = flushInterval < TimeSpan.FromMilliseconds(50)
                ? TimeSpan.FromMilliseconds(50)
                : flushInterval;
            _shutdownTimeout = shutdownTimeout <= TimeSpan.Zero
                ? DefaultShutdownTimeout
                : shutdownTimeout;
            _queue = new PrioritizedLogQueue(Math.Max(16, queueCapacity));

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
                _shutdownCompleted = true;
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

        /// <summary>Сколько записей не попало в файл.</summary>
        public long DroppedCount
        {
            get { return _queue.DroppedCount + Interlocked.Read(ref _disabledDrops); }
        }

        /// <summary>Сколько важных записей (предупреждения и ошибки) не попало в файл.</summary>
        public long DroppedImportantCount
        {
            get { return _queue.DroppedImportantCount + Interlocked.Read(ref _disabledImportantDrops); }
        }

        /// <summary>Сколько диагностических записей не попало в файл.</summary>
        public long DroppedDiagnosticCount
        {
            get { return _queue.DroppedDiagnosticCount + (DroppedCount - DroppedImportantCount); }
        }

        /// <summary>Текущее число записей, ожидающих записи.</summary>
        public int PendingCount
        {
            get { return _queue.Count; }
        }

        /// <summary>Фоновый поток завершился штатно и писатель закрыт.</summary>
        public bool IsShutdownCompleted
        {
            get { return _shutdownCompleted; }
        }

        /// <summary>Фоновый поток не успел завершиться за отведённое время и был оставлен.</summary>
        public bool WorkerAbandoned
        {
            get { return _workerAbandoned; }
        }

        /// <summary>
        /// Ставит запись в очередь файловой записи. Не блокирует вызывающий поток:
        /// при переполнении вытесняется старейшая диагностическая запись.
        /// </summary>
        public bool TryEnqueue(LogEntry entry)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));

            if (!_enabled || _disposed)
            {
                CountDisabledDrop(entry);
                return false;
            }

            var stored = _queue.TryEnqueue(entry);
            if (stored)
                Signal();

            return stored;
        }

        /// <summary>
        /// Ожидает, пока все записи из очереди будут записаны и сброшены на диск.
        /// Возвращает <c>false</c>, если запись отключена, писатель остановлен или не отвечает.
        /// </summary>
        public bool Flush(TimeSpan timeout)
        {
            if (_disposed || !_enabled || _worker == null || _workerAbandoned)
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

                Signal();
                return _flushCompleted.Wait(timeout);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Синхронная запись в обход очереди — для аварийного завершения процесса,
        /// когда ждать фоновый поток нельзя. Не выбрасывает исключений.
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
                lock (_writerSync)
                {
                    var directory = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);

                    var emergencyLine = line + Environment.NewLine;
                    var writer = _writer;
                    if (writer != null)
                    {
                        // Пока обычный писатель открыт, используем тот же поток:
                        // сначала сбрасываем его буфер, затем записываем и сбрасываем ошибку.
                        writer.Flush();
                        writer.Write(emergencyLine);
                        writer.Flush();
                        _currentLength += Encoding.UTF8.GetByteCount(emergencyLine);
                    }
                    else
                    {
                        // После Dispose/остановки worker отдельный append безопасен:
                        // все операции с прежним StreamWriter уже завершены.
                        var bytes = Encoding.UTF8.GetBytes(emergencyLine);
                        using (var stream = new FileStream(
                            _path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                        {
                            stream.Write(bytes, 0, bytes.Length);
                            stream.Flush();
                        }
                    }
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
            _shutdownRequested = true;
            Signal();

            var worker = _worker;
            var joined = true;

            if (worker != null)
            {
                try
                {
                    joined = worker.Join(_shutdownTimeout);
                }
                catch
                {
                    joined = false;
                }
            }

            _worker = null;

            if (!joined)
            {
                // Поток ещё работает: закрывать писатель и освобождать примитивы нельзя,
                // иначе возникает гонка. Поток сам закроет файл в блоке finally.
                _workerAbandoned = true;
                ReportAbandonOnce();
                return;
            }

            _shutdownCompleted = true;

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
                _signal.Dispose();
            }
            catch
            {
                // Освобождение примитивов синхронизации не критично при выходе.
            }
        }

        private void Signal()
        {
            try
            {
                _signal.Set();
            }
            catch (ObjectDisposedException)
            {
                // Писатель уже остановлен.
            }
        }

        private void WorkerLoop()
        {
            try
            {
                while (true)
                {
                    LogEntry? entry;
                    while (_queue.TryDequeue(out entry))
                    {
                        if (entry != null)
                            WriteEntrySafely(entry);
                    }

                    FlushIfDue(false);

                    if (_shutdownRequested && _queue.IsEmpty)
                        break;

                    try
                    {
                        _signal.WaitOne(WorkerWaitMilliseconds);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                }

                // Условие выхода гарантирует пустую очередь, но дочитываем на всякий случай.
                LogEntry? rest;
                while (_queue.TryDequeue(out rest))
                {
                    if (rest != null)
                        WriteEntrySafely(rest);
                }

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

                _shutdownCompleted = true;

                try
                {
                    lock (_flushSync)
                    {
                        _flushCompleted.Set();
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Примитив освобождён — ожидающие уже получили отказ по тайм-ауту.
                }
            }
        }

        private void WriteEntrySafely(LogEntry entry)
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

        private void WriteEntry(LogEntry entry)
        {
            lock (_writerSync)
            {
                var writer = _writer;
                if (!_enabled || writer == null)
                {
                    CountDisabledDrop(entry);
                    return;
                }

                var text = entry.ToDisplayString() + Environment.NewLine;
                var bytes = Encoding.UTF8.GetByteCount(text);

                // Ротация и сама запись выполняются под одной блокировкой:
                // аварийная запись не сможет попасть в файл в промежутке между Close и Open.
                if (_currentLength > 0 && _currentLength + bytes > _maxBytes)
                    Rotate();

                writer = _writer;
                if (writer == null)
                {
                    CountDisabledDrop(entry);
                    return;
                }

                writer.Write(text);
                _currentLength += bytes;
                Interlocked.Increment(ref _written);
            }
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
            lock (_writerSync)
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
            var requested = _flushRequested.IsSet && _queue.IsEmpty;
            if (!force && !requested && DateTime.UtcNow - _lastFlushUtc < _flushInterval)
                return;

            lock (_writerSync)
            {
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
            }

            if (!requested)
                return;

            CompleteFlushRequest();
        }

        private void CompleteFlushRequest()
        {
            try
            {
                lock (_flushSync)
                {
                    _flushRequested.Reset();
                    _flushCompleted.Set();
                }
            }
            catch (ObjectDisposedException)
            {
                // Примитив освобождён при выходе.
            }
        }

        private void CountDisabledDrop(LogEntry entry)
        {
            Interlocked.Increment(ref _disabledDrops);
            if (PrioritizedLogQueue.IsImportant(entry.Level))
                Interlocked.Increment(ref _disabledImportantDrops);
        }

        private void DisableAfterFailure(Exception ex)
        {
            _enabled = false;
            _failure = ex.Message;
            ReportFailureOnce(ex);

            try
            {
                lock (_flushSync)
                {
                    _flushRequested.Reset();
                    _flushCompleted.Set();
                }
            }
            catch (ObjectDisposedException)
            {
                // Примитив уже освобождён.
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

        private void ReportAbandonOnce()
        {
            if (_abandonReported)
                return;

            _abandonReported = true;

            try
            {
                Trace.WriteLine(
                    "RadioTray: фоновый писатель журнала не завершился за " +
                    _shutdownTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture) +
                    " с и оставлен работать до завершения процесса.");
            }
            catch
            {
                // Trace может быть недоступен.
            }
        }
    }
}
