using System;
using System.Collections.Generic;

namespace RadioTray.Application.Logging
{
    /// <summary>
    /// Ограниченная очередь записей журнала с приоритетом.
    /// <para>
    /// Предупреждения и ошибки считаются важными, остальные записи — диагностическими.
    /// Важные записи никогда не вытесняются диагностическими: при переполнении сначала
    /// удаляется старейшая диагностическая запись. Если все места заняты важными,
    /// новое диагностическое сообщение отбрасывается.
    /// </para>
    /// <para>
    /// Добавление не ждёт освобождения места: очередь никогда не блокирует вызывающий поток,
    /// при переполнении удаляется старейшая запись соответствующего класса, а не новая.
    /// </para>
    /// </summary>
    public sealed class PrioritizedLogQueue
    {
        private readonly int _capacity;
        private readonly Queue<LogEntry> _important = new Queue<LogEntry>();
        private readonly Queue<LogEntry> _diagnostic = new Queue<LogEntry>();
        private readonly object _sync = new object();

        private long _droppedImportant;
        private long _droppedDiagnostic;

        public PrioritizedLogQueue(int capacity)
        {
            if (capacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(capacity), "Ёмкость очереди должна быть положительной.");

            _capacity = capacity;
        }

        public int Capacity
        {
            get { return _capacity; }
        }

        public int Count
        {
            get
            {
                lock (_sync)
                {
                    return _important.Count + _diagnostic.Count;
                }
            }
        }

        public bool IsEmpty
        {
            get
            {
                lock (_sync)
                {
                    return _important.Count == 0 && _diagnostic.Count == 0;
                }
            }
        }

        /// <summary>Сколько важных записей потеряно.</summary>
        public long DroppedImportantCount
        {
            get
            {
                lock (_sync)
                {
                    return _droppedImportant;
                }
            }
        }

        /// <summary>Сколько диагностических записей потеряно.</summary>
        public long DroppedDiagnosticCount
        {
            get
            {
                lock (_sync)
                {
                    return _droppedDiagnostic;
                }
            }
        }

        /// <summary>Все потери: важные и диагностические.</summary>
        public long DroppedCount
        {
            get
            {
                lock (_sync)
                {
                    return _droppedImportant + _droppedDiagnostic;
                }
            }
        }

        public static bool IsImportant(LogLevel level)
        {
            return level >= LogLevel.Warning;
        }

        /// <summary>
        /// Добавляет запись, не ожидая места. Возвращает <c>false</c> только если отброшена
        /// сама добавляемая запись (все места заняты важными сообщениями).
        /// </summary>
        public bool TryEnqueue(LogEntry entry)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));

            var isImportant = IsImportant(entry.Level);

            lock (_sync)
            {
                if (_important.Count + _diagnostic.Count >= _capacity)
                {
                    if (_diagnostic.Count > 0)
                    {
                        // Диагностические записи вытесняются первыми: и для важных, и для своих.
                        _diagnostic.Dequeue();
                        _droppedDiagnostic++;
                    }
                    else if (isImportant && _important.Count > 0)
                    {
                        // Все места заняты важными: вытесняем старейшую важную запись.
                        _important.Dequeue();
                        _droppedImportant++;
                    }
                    else
                    {
                        _droppedDiagnostic++;
                        return false;
                    }
                }

                if (isImportant)
                    _important.Enqueue(entry);
                else
                    _diagnostic.Enqueue(entry);

                return true;
            }
        }

        /// <summary>
        /// Забирает следующую запись: сначала важные (в порядке добавления), затем диагностические.
        /// </summary>
        public bool TryDequeue(out LogEntry? entry)
        {
            lock (_sync)
            {
                if (_important.Count > 0)
                {
                    entry = _important.Dequeue();
                    return true;
                }

                if (_diagnostic.Count > 0)
                {
                    entry = _diagnostic.Dequeue();
                    return true;
                }

                entry = null;
                return false;
            }
        }
    }
}
