using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using RadioTray.Application.Logging;

namespace RadioTray.Prototype
{
    public partial class App : System.Windows.Application
    {
        private LogPipeline _log;

        private void App_Startup(object sender, StartupEventArgs e)
        {
            // Журнал создаётся до окна: ошибки запуска тоже должны попадать в файл.
            _log = CreateLogPipeline();
            InstallExceptionHandlers();

            _log.Write(
                LogLevel.Info,
                "App",
                "Запуск RadioTray. Диагностический режим: " +
                (_log.Settings.DiagnosticsEnabled ? "включён" : "выключен") +
                "; порог журнала: " + _log.Settings.MinimumLevel +
                "; файл: " + _log.LogFilePath +
                (_log.IsFileLoggingEnabled ? string.Empty : " (запись в файл недоступна: " + _log.FileFailure + ")"));

            ThemeManager.LoadSavedTheme();
            new MainWindow(_log).Show();
        }

        /// <summary>
        /// Создаёт журнал. Если каталог пользовательских данных недоступен,
        /// используется временный каталог: приложение должно запуститься в любом случае.
        /// </summary>
        private static LogPipeline CreateLogPipeline()
        {
            try
            {
                return LogPipeline.CreateDefault();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("RadioTray: не удалось создать журнал в профиле пользователя. " + ex);
            }

            var fallbackPath = Path.Combine(Path.GetTempPath(), "RadioTray", "prototype.log");
            return new LogPipeline(LogSettings.CreateDefault(), fallbackPath);
        }

        private void InstallExceptionHandlers()
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // Ошибка в обработчике интерфейса не должна закрывать плеер: фиксируем и продолжаем.
            LogFailure("UI", "Необработанное исключение в потоке интерфейса", e.Exception);
            e.Handled = true;
        }

        private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            LogFailure("AppDomain", "Необработанное исключение, процесс завершается", e.ExceptionObject as Exception);

            // Процесс завершается: фоновый поток может не успеть, пишем синхронно.
            try
            {
                _log?.Flush(TimeSpan.FromSeconds(1));
            }
            catch
            {
                // Ничего сделать нельзя.
            }
        }

        private void OnUnobservedTaskException(
            object sender,
            System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
        {
            LogFailure("Task", "Необработанное исключение в задаче", e.Exception);
            e.SetObserved();
        }

        /// <summary>
        /// Запись ошибки не должна сама выбрасывать исключения: всё обёрнуто,
        /// при сбое журнала остаётся только Trace.
        /// </summary>
        private void LogFailure(string source, string context, Exception exception)
        {
            try
            {
                if (exception == null)
                    _log?.Write(LogLevel.Error, source, context);
                else
                    _log?.WriteException(source, context, exception);
            }
            catch
            {
                // Журнал недоступен — не мешаем обработке исключения.
            }

            try
            {
                Trace.WriteLine("RadioTray [" + source + "]: " + context + " " + exception);
            }
            catch
            {
                // Trace может быть недоступен в усечённой среде.
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                _log?.Flush(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Сброс журнала не должен мешать выходу.
            }

            try
            {
                _log?.Dispose();
            }
            catch
            {
                // Освобождение журнала не должно мешать выходу.
            }

            _log = null;
            base.OnExit(e);
        }
    }
}
