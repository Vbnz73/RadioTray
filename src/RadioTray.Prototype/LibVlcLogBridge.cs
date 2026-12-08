using AppLogLevel = RadioTray.Application.Logging.LogLevel;

namespace RadioTray.Prototype
{
    /// <summary>
    /// Переводит сообщения LibVLC в журнал RadioTray и отбрасывает всё, что ниже порога.
    /// В обычном режиме проходят только предупреждения и ошибки; подробный журнал
    /// включается диагностическим режимом (см. <see cref="RadioTray.Application.Logging.LogSettings"/>).
    /// </summary>
    internal static class LibVlcLogBridge
    {
        public static AppLogLevel Map(LibVLCSharp.Shared.LogLevel level)
        {
            switch (level)
            {
                case LibVLCSharp.Shared.LogLevel.Debug:
                    return AppLogLevel.Debug;
                case LibVLCSharp.Shared.LogLevel.Notice:
                    return AppLogLevel.Info;
                case LibVLCSharp.Shared.LogLevel.Warning:
                    return AppLogLevel.Warning;
                case LibVLCSharp.Shared.LogLevel.Error:
                    return AppLogLevel.Error;
                default:
                    return AppLogLevel.Debug;
            }
        }

        public static bool ShouldWrite(LibVLCSharp.Shared.LogLevel level, AppLogLevel minimum)
        {
            return Map(level) >= minimum;
        }
    }
}
