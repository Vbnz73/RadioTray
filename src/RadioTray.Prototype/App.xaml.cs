using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using RadioTray.Application.Diagnostics;
using RadioTray.Application.Logging;

namespace RadioTray.Prototype
{
    public partial class App : System.Windows.Application
    {
        private LogPipeline _log;
        private FatalExceptionPolicy _fatalPolicy;

        private void App_Startup(object sender, StartupEventArgs e)
        {
            // Журнал создаётся до окна: ошибки запуска тоже должны попадать в файл.
            _log = CreateLogPipeline();
            _fatalPolicy = new FatalExceptionPolicy(_log, RequestSafeShutdown, NotifyFatalError);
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
            // Ошибка не подавляется: приложение не продолжает работу в неизвестном состоянии.
            // Политика записывает исключение напрямую в файл и запрашивает штатное завершение.
            if (_fatalPolicy != null)
            {
                _fatalPolicy.Handle("UI", "Необработанное исключение в потоке интерфейса", e.Exception);

                // Диалог WPF подавляется только потому, что приложение уже завершается
                // управляемо и показывает собственное уведомление.
                e.Handled = _fatalPolicy.ShouldSuppressFrameworkDialog;
            }
            else
            {
                // Политика недоступна (сбой на самом раннем этапе запуска): завершение
                // всё равно запрашивается, работа с неизвестным состоянием не продолжается.
                LogFailure("UI", "Необработанное исключение в потоке интерфейса", e.Exception);
                RequestSafeShutdown();
                e.Handled = true;
            }
        }

        private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var exception = e.ExceptionObject as Exception;

            // Процесс уже завершается: пишем аварийным путём напрямую в файл,
            // не полагаясь на фоновую очередь и не пытаясь ничего flush-ить.
            if (_fatalPolicy != null)
                _fatalPolicy.LogEmergency(
                    "AppDomain",
                    "Необработанное критическое исключение, процесс завершается",
                    exception);
            else
                LogFailure("AppDomain", "Необработанное критическое исключение, процесс завершается", exception);
        }

        private void OnUnobservedTaskException(
            object sender,
            System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
        {
            // Необработанная задача не разрушает состояние процесса: регистрируем и наблюдаем.
            LogFailure("Task", "Необработанное исключение в задаче", e.Exception);
            e.SetObserved();
        }

        /// <summary>Штатное завершение: закрытие окон, сохранение журнала, код выхода 1.</summary>
        private void RequestSafeShutdown()
        {
            try
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                {
                    try
                    {
                        Shutdown(1);
                    }
                    catch
                    {
                        // Окно могло быть уже закрыто.
                    }
                }));
            }
            catch
            {
                try
                {
                    Shutdown(1);
                }
                catch
                {
                    // Даже в этом случае завершаем процесс штатным для WPF способом.
                }
            }
        }

        /// <summary>Однократное уведомление пользователя о критической ошибке. Не выбрасывает исключений.</summary>
        private void NotifyFatalError(Exception exception)
        {
            try
            {
                var details = exception == null ? string.Empty : exception.Message;
                var logPath = _log == null ? "журнал недоступен" : _log.LogFilePath;

                MessageBox.Show(
                    "RadioTray столкнулся с критической ошибкой и будет закрыт." +
                    (string.IsNullOrWhiteSpace(details) ? string.Empty : Environment.NewLine + Environment.NewLine + details) +
                    Environment.NewLine + Environment.NewLine + "Подробности сохранены в журнале:" +
                    Environment.NewLine + logPath,
                    "RadioTray — критическая ошибка",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch
            {
                // Уведомление не должно мешать завершению.
            }
        }

        /// <summary>
        /// Резервный путь записи (когда политика недоступна) и регистрация нефатальных ошибок.
        /// Не выбрасывает исключений.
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
                // Dispose сам делает ограниченный сброс и останавливает писатель:
                // повторный Flush здесь только удвоил бы ожидание при выходе.
                _log?.Dispose();
            }
            catch
            {
                // Освобождение журнала не должно мешать выходу.
            }

            _log = null;
            _fatalPolicy = null;
            base.OnExit(e);
        }
    }
}
