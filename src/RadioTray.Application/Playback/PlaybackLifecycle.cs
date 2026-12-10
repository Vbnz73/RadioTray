using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Application.Playback
{
    /// <summary>
    /// Координатор жизненного цикла воспроизведения: сериализует операции Play/Stop/
    /// Pause/Volume с процедурой освобождения ресурсов при завершении работы.
    /// <para>
    /// Все операции над ресурсами выполняются последовательно под одним gate
    /// (<see cref="SemaphoreSlim"/>). Завершение работы устанавливает единый флаг,
    /// инвалидирует отложенные запросы воспроизведения, асинхронно ожидает gate
    /// и выполняет шаги освобождения ровно один раз — повторные запросы закрытия
    /// не запускают вторую процедуру и не освобождают ресурсы повторно.
    /// </para>
    /// <para>
    /// Ожидание gate выполняется только асинхронно (<see cref="SemaphoreSlim.WaitAsync()"/>):
    /// класс не содержит синхронных ожиданий, пригодных для потока интерфейса.
    /// </para>
    /// </summary>
    public sealed class PlaybackLifecycle
    {
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        private int _shutdownRequested;
        private int _releaseStarted;
        private int _releaseCompleted;
        private int _requestId;

        /// <summary>Запрос завершения работы установлен: новые команды отклоняются.</summary>
        public bool IsShutdownRequested => Volatile.Read(ref _shutdownRequested) != 0;

        /// <summary>Процедура освобождения ресурсов запускалась (для идемпотентности).</summary>
        public bool IsReleaseStarted => Volatile.Read(ref _releaseStarted) != 0;

        /// <summary>Все шаги освобождения были выполнены (в том числе частично с ошибками).</summary>
        public bool IsReleaseCompleted => Volatile.Read(ref _releaseCompleted) != 0;

        /// <summary>Создаёт новый идентификатор запроса воспроизведения.</summary>
        public int NewRequestId() => Interlocked.Increment(ref _requestId);

        /// <summary>Проверяет, что запрос не вытеснен более новой командой.</summary>
        public bool IsCurrentRequest(int requestId) => requestId == Volatile.Read(ref _requestId);

        /// <summary>
        /// Устанавливает единый признак завершения работы и инвалидирует отложенные
        /// запросы воспроизведения. Идемпотентно: повторный вызов не увеличивает
        /// счётчик запросов второй раз.
        /// </summary>
        public void RequestShutdown()
        {
            if (Interlocked.Exchange(ref _shutdownRequested, 1) == 0)
                Interlocked.Increment(ref _requestId);
        }

        /// <summary>
        /// Выполняет операцию воспроизведения под gate: только если завершение работы
        /// ещё не начато и запрос не вытеснен более новой командой. Иначе тело
        /// не выполняется и метод возвращает <c>false</c>.
        /// </summary>
        public async Task<bool> RunPlaybackRequestAsync(int requestId, Action operation)
        {
            if (operation == null)
                throw new ArgumentNullException(nameof(operation));

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (IsShutdownRequested || !IsCurrentRequest(requestId))
                    return false;

                operation();
                return true;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Выполняет операцию (пауза, громкость, публикация нового плеера) под gate,
        /// только если завершение работы ещё не начато. Иначе тело не выполняется
        /// и метод возвращает <c>false</c>.
        /// </summary>
        public async Task<bool> RunIfActiveAsync(Action operation)
        {
            if (operation == null)
                throw new ArgumentNullException(nameof(operation));

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (IsShutdownRequested)
                    return false;

                operation();
                return true;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Процедура завершения работы: устанавливает флаг завершения, асинхронно
        /// ожидает освобождение gate (все выполняющиеся операции успевают завершиться
        /// или отклониться) и выполняет шаги освобождения ресурсов ровно один раз.
        /// <para>
        /// Каждый шаг выполняется в отдельной попытке: исключение одного шага не
        /// оставляет остальные ресурсы неосвобождёнными. Ошибки шагов собираются
        /// и после выполнения всех шагов выбрасываются как <see cref="AggregateException"/>,
        /// чтобы вызывающий код мог их залогировать. Gate в любом случае освобождается.
        /// </para>
        /// <para>
        /// Возвращает <c>true</c>, если именно этот вызов выполнил шаги освобождения;
        /// <c>false</c> — если процедура уже выполнялась (повторный запрос закрытия).
        /// </para>
        /// </summary>
        public async Task<bool> RunShutdownAsync(IReadOnlyList<PlaybackReleaseStep> releaseSteps)
        {
            if (releaseSteps == null)
                throw new ArgumentNullException(nameof(releaseSteps));

            // Флаг ставится до ожидания gate: новые команды отклоняются сразу,
            // не дожидаясь освобождения текущей операции.
            RequestShutdown();

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                // Идемпотентность: повторный запрос закрытия присоединяется
                // к уже выполненной процедуре, а не запускает вторую.
                if (Interlocked.Exchange(ref _releaseStarted, 1) != 0)
                    return false;

                var errors = new List<Exception>();
                foreach (var step in releaseSteps)
                {
                    try
                    {
                        step.Execute();
                    }
                    catch (Exception ex)
                    {
                        errors.Add(new InvalidOperationException(
                            "Шаг завершения работы «" + step.Name + "» не выполнен.", ex));
                    }
                }

                Volatile.Write(ref _releaseCompleted, 1);

                if (errors.Count > 0)
                    throw new AggregateException(
                        "Процедура освобождения ресурсов завершилась с ошибками.", errors);

                return true;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
