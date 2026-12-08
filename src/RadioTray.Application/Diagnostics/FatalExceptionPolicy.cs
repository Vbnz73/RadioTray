using System;
using RadioTray.Application.Logging;

namespace RadioTray.Application.Diagnostics
{
    /// <summary>
    /// Политика обработки необработанных исключений.
    /// <para>
    /// Ошибка не подавляется: запись выполняется напрямую в файл (в обход очереди журнала),
    /// после чего однократно запрашивается штатное завершение приложения — пользователь
    /// получает уведомление, а не молчаливое продолжение работы в неизвестном состоянии.
    /// </para>
    /// <para>
    /// Повторные исключения во время завершения тоже регистрируются, но новое завершение
    /// не запрашивается. Ни один метод не выбрасывает исключений: сбой записи или
    /// уведомления не должен мешать остановке.
    /// </para>
    /// </summary>
    public sealed class FatalExceptionPolicy
    {
        private readonly LogPipeline _pipeline;
        private readonly Action _requestShutdown;
        private readonly Action<Exception?>? _notifyUser;
        private readonly object _sync = new object();

        private int _handledCount;
        private bool _shutdownRequested;

        public FatalExceptionPolicy(
            LogPipeline pipeline,
            Action requestShutdown,
            Action<Exception?>? notifyUser = null)
        {
            _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
            _requestShutdown = requestShutdown ?? throw new ArgumentNullException(nameof(requestShutdown));
            _notifyUser = notifyUser;
        }

        /// <summary>Сколько необработанных исключений прошло через политику.</summary>
        public int HandledCount
        {
            get
            {
                lock (_sync)
                {
                    return _handledCount;
                }
            }
        }

        /// <summary>Запрошено ли завершение приложения.</summary>
        public bool ShutdownRequested
        {
            get
            {
                lock (_sync)
                {
                    return _shutdownRequested;
                }
            }
        }

        /// <summary>
        /// Всегда <c>true</c> и только с одним обоснованием: обработчик помечает исключение
        /// обработанным, чтобы WPF не показал собственный диалог поверх управляемого
        /// завершения. Продолжения работы приложения при этом не происходит.
        /// </summary>
        public bool ShouldSuppressFrameworkDialog
        {
            get { return true; }
        }

        /// <summary>
        /// Регистрирует необработанное исключение и при первом вызове запрашивает завершение.
        /// Возвращает <c>true</c>, если завершение запрошено именно этим вызовом.
        /// </summary>
        public bool Handle(string source, string context, Exception? exception)
        {
            LogEmergency(source, context, exception);

            bool firstRequest;
            lock (_sync)
            {
                _handledCount++;
                firstRequest = !_shutdownRequested;
                _shutdownRequested = true;
            }

            if (!firstRequest)
                return false;

            try
            {
                _notifyUser?.Invoke(exception);
            }
            catch
            {
                // Сбой уведомления не должен отменять завершение.
            }

            try
            {
                _requestShutdown();
            }
            catch
            {
                // Сбой запроса завершения фиксировать некуда: журнал уже записан.
            }

            return true;
        }

        /// <summary>
        /// Записывает исключение напрямую в файл, не полагаясь на фоновую очередь.
        /// Используется и для повторных исключений, и для аварийного завершения процесса.
        /// </summary>
        public void LogEmergency(string source, string context, Exception? exception)
        {
            try
            {
                _pipeline.WriteEmergency(LogLevel.Error, source, context, exception);
            }
            catch
            {
                // Запись ошибки не должна выбрасывать исключений.
            }
        }
    }
}
