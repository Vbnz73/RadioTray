using System;
using System.Collections.Generic;

namespace RadioTray.Application.Logging
{
    /// <summary>
    /// Кольцевой буфер фиксированной ёмкости для журнала, отображаемого в окне.
    /// При переполнении отбрасываются самые старые записи, поэтому память не растёт
    /// и время добавления записи не зависит от объёма накопленного текста.
    /// </summary>
    public sealed class BoundedLogBuffer
    {
        private readonly LogEntry?[] _items;
        private readonly object _sync = new object();
        private int _head;
        private int _count;
        private long _dropped;

        public BoundedLogBuffer(int capacity)
        {
            if (capacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(capacity), "Ёмкость буфера должна быть положительной.");

            _items = new LogEntry?[capacity];
        }

        public int Capacity
        {
            get { return _items.Length; }
        }

        public int Count
        {
            get
            {
                lock (_sync)
                {
                    return _count;
                }
            }
        }

        /// <summary>Сколько записей вытеснено из-за переполнения.</summary>
        public long DroppedCount
        {
            get
            {
                lock (_sync)
                {
                    return _dropped;
                }
            }
        }

        /// <summary>
        /// Добавляет запись. Возвращает <c>false</c>, если буфер был полон и пришлось
        /// вытеснить самую старую запись.
        /// </summary>
        public bool TryEnqueue(LogEntry entry)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));

            lock (_sync)
            {
                var stored = true;
                if (_count == _items.Length)
                {
                    _items[_head] = null;
                    _head = (_head + 1) % _items.Length;
                    _count--;
                    _dropped++;
                    stored = false;
                }

                _items[(_head + _count) % _items.Length] = entry;
                _count++;
                return stored;
            }
        }

        /// <summary>Забирает не более <paramref name="max"/> самых старых записей в порядке добавления.</summary>
        public IList<LogEntry> TakeBatch(int max)
        {
            var result = new List<LogEntry>();
            if (max <= 0)
                return result;

            lock (_sync)
            {
                var take = Math.Min(max, _count);
                for (var index = 0; index < take; index++)
                {
                    var position = (_head + index) % _items.Length;
                    result.Add(_items[position]!);
                    _items[position] = null;
                }

                if (take > 0)
                {
                    _head = (_head + take) % _items.Length;
                    _count -= take;
                }
            }

            return result;
        }

        /// <summary>Забирает всё содержимое буфера.</summary>
        public IList<LogEntry> Drain()
        {
            return TakeBatch(int.MaxValue);
        }
    }
}
