namespace RadioTray.Application.Logging
{
    /// <summary>
    /// Уровень важности записи журнала. Значения упорядочены по возрастанию важности,
    /// поэтому фильтрация сводится к сравнению: <c>level &gt;= MinimumLevel</c>.
    /// </summary>
    public enum LogLevel
    {
        /// <summary>Подробная трассировка. Только в диагностическом режиме.</summary>
        Trace = 0,

        /// <summary>Отладочные сведения LibVLC. Только в диагностическом режиме.</summary>
        Debug = 1,

        /// <summary>Обычные события приложения: запуск, смена станции, сохранение.</summary>
        Info = 2,

        /// <summary>Потенциальная ошибка, воспроизведение обычно продолжается.</summary>
        Warning = 3,

        /// <summary>Ошибка, требующая внимания пользователя.</summary>
        Error = 4
    }
}
