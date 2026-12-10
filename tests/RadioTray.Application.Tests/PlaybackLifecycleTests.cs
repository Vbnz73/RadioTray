using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Application.Playback;

namespace RadioTray.Application.Tests
{
    /// <summary>
    /// Поведенческие тесты координатора жизненного цикла воспроизведения (RT-AUD-001):
    /// проверяется синхронизация операций с завершением работы, идемпотентность
    /// освобождения ресурсов и отклонение устаревших запросов, а не просто наличие
    /// отдельных методов или флагов. Операции с LibVLC изолированы за абстракцией
    /// <see cref="PlaybackLifecycle"/>: тесты не требуют WPF или нативного движка.
    /// </summary>
    [TestClass]
    public sealed class PlaybackLifecycleTests
    {
        private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

        private static PlaybackReleaseStep Step(string name, Action execute)
        {
            return new PlaybackReleaseStep(name, execute);
        }

        private static TaskCompletionSource<bool> NewSignal()
        {
            return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // 1. Закрытие при отсутствии воспроизведения.
        [TestMethod]
        public async Task ShutdownWithoutInFlightOperationsReleasesResourcesOnce()
        {
            var lifecycle = new PlaybackLifecycle();
            var released = false;

            var performed = await lifecycle.RunShutdownAsync(new[]
            {
                Step("Освобождение ресурсов", () => released = true)
            }).WaitAsync(TestTimeout);

            Assert.IsTrue(performed, "первая процедура завершения должна выполниться");
            Assert.IsTrue(released, "шаг освобождения должен выполниться");
            Assert.IsTrue(lifecycle.IsShutdownRequested);
            Assert.IsTrue(lifecycle.IsReleaseStarted);
            Assert.IsTrue(lifecycle.IsReleaseCompleted);
        }

        // 2. Закрытие во время выполнения Play.
        [TestMethod]
        public async Task ShutdownDuringPlayWaitsForOperationAndThenReleases()
        {
            var lifecycle = new PlaybackLifecycle();
            var playEntered = NewSignal();
            var allowPlayToFinish = NewSignal();
            var playFinished = false;
            var releaseObservedPlayFinished = false;

            var playTask = Task.Run(() =>
            {
                var requestId = lifecycle.NewRequestId();
                return lifecycle.RunPlaybackRequestAsync(requestId, () =>
                {
                    playEntered.TrySetResult(true);
                    allowPlayToFinish.Task.GetAwaiter().GetResult();
                    playFinished = true;
                });
            });

            await playEntered.Task.WaitAsync(TestTimeout);

            var shutdownTask = lifecycle.RunShutdownAsync(new[]
            {
                Step("Освобождение после Play", () => releaseObservedPlayFinished = playFinished)
            });

            Assert.IsFalse(shutdownTask.IsCompleted,
                "завершение не должно выполняться параллельно с Play");
            Assert.IsFalse(releaseObservedPlayFinished,
                "ресурсы не должны освобождаться, пока Play ещё выполняется");

            allowPlayToFinish.TrySetResult(true);

            var playRan = await playTask.WaitAsync(TestTimeout);
            var shutdownPerformed = await shutdownTask.WaitAsync(TestTimeout);

            Assert.IsTrue(playRan, "Play должен выполниться до начала освобождения ресурсов");
            Assert.IsTrue(playFinished);
            Assert.IsTrue(shutdownPerformed);
            Assert.IsTrue(releaseObservedPlayFinished,
                "освобождение должно выполниться только после завершения Play");
        }

        // 3. Закрытие во время Stop.
        [TestMethod]
        public async Task ShutdownDuringStopWaitsForOperationAndThenReleases()
        {
            var lifecycle = new PlaybackLifecycle();
            var stopEntered = NewSignal();
            var allowStopToFinish = NewSignal();
            var stopFinished = false;
            var releaseObservedStopFinished = false;

            var stopTask = Task.Run(() =>
            {
                var requestId = lifecycle.NewRequestId();
                return lifecycle.RunPlaybackRequestAsync(requestId, () =>
                {
                    stopEntered.TrySetResult(true);
                    allowStopToFinish.Task.GetAwaiter().GetResult();
                    stopFinished = true;
                });
            });

            await stopEntered.Task.WaitAsync(TestTimeout);

            var shutdownTask = lifecycle.RunShutdownAsync(new[]
            {
                Step("Освобождение после Stop", () => releaseObservedStopFinished = stopFinished)
            });

            Assert.IsFalse(shutdownTask.IsCompleted,
                "завершение не должно выполняться параллельно с Stop");
            Assert.IsFalse(releaseObservedStopFinished,
                "ресурсы не должны освобождаться, пока Stop ещё выполняется");

            allowStopToFinish.TrySetResult(true);

            var stopRan = await stopTask.WaitAsync(TestTimeout);
            var shutdownPerformed = await shutdownTask.WaitAsync(TestTimeout);

            Assert.IsTrue(stopRan, "Stop должен выполниться до начала освобождения ресурсов");
            Assert.IsTrue(stopFinished);
            Assert.IsTrue(shutdownPerformed);
            Assert.IsTrue(releaseObservedStopFinished,
                "освобождение должно выполниться только после завершения Stop");
        }

        // 4. Закрытие во время Pause / Resume.
        [TestMethod]
        public async Task ShutdownDuringPauseWaitsAndBlocksNewPauseCommands()
        {
            var lifecycle = new PlaybackLifecycle();
            var pauseEntered = NewSignal();
            var allowPauseToFinish = NewSignal();
            var pauseFinished = false;

            var pauseTask = Task.Run(() => lifecycle.RunIfActiveAsync(() =>
            {
                pauseEntered.TrySetResult(true);
                allowPauseToFinish.Task.GetAwaiter().GetResult();
                pauseFinished = true;
            }));

            await pauseEntered.Task.WaitAsync(TestTimeout);

            var releaseRan = false;
            var shutdownTask = lifecycle.RunShutdownAsync(new[]
            {
                Step("Освобождение после паузы", () => releaseRan = true)
            });

            // Новая пауза после начала завершения работы должна быть отклонена.
            var latePauseRan = false;
            var latePauseTask = lifecycle.RunIfActiveAsync(() => latePauseRan = true);

            Assert.IsFalse(shutdownTask.IsCompleted,
                "завершение не должно выполняться параллельно с паузой");
            Assert.IsFalse(releaseRan);

            allowPauseToFinish.TrySetResult(true);
            await pauseTask.WaitAsync(TestTimeout);
            var shutdownPerformed = await shutdownTask.WaitAsync(TestTimeout);
            var latePauseApplied = await latePauseTask.WaitAsync(TestTimeout);

            Assert.IsTrue(pauseFinished);
            Assert.IsTrue(shutdownPerformed);
            Assert.IsTrue(releaseRan);
            Assert.IsFalse(latePauseApplied, "пауза после начала завершения не должна выполняться");
            Assert.IsFalse(latePauseRan);
        }

        // 5. Закрытие при выполнении операции изменения громкости.
        [TestMethod]
        public async Task ShutdownDuringVolumeChangeWaitsAndBlocksNewVolumeCommands()
        {
            var lifecycle = new PlaybackLifecycle();
            var volumeEntered = NewSignal();
            var allowVolumeToFinish = NewSignal();
            var volumeFinished = false;

            var volumeTask = Task.Run(() => lifecycle.RunIfActiveAsync(() =>
            {
                volumeEntered.TrySetResult(true);
                allowVolumeToFinish.Task.GetAwaiter().GetResult();
                volumeFinished = true;
            }));

            await volumeEntered.Task.WaitAsync(TestTimeout);

            var releaseRan = false;
            var shutdownTask = lifecycle.RunShutdownAsync(new[]
            {
                Step("Освобождение после громкости", () => releaseRan = true)
            });

            // Новое изменение громкости после начала завершения должно быть отклонено.
            var lateVolumeRan = false;
            var lateVolumeTask = lifecycle.RunIfActiveAsync(() => lateVolumeRan = true);

            Assert.IsFalse(shutdownTask.IsCompleted,
                "завершение не должно выполняться параллельно с изменением громкости");
            Assert.IsFalse(releaseRan);

            allowVolumeToFinish.TrySetResult(true);
            await volumeTask.WaitAsync(TestTimeout);
            var shutdownPerformed = await shutdownTask.WaitAsync(TestTimeout);
            var lateVolumeApplied = await lateVolumeTask.WaitAsync(TestTimeout);

            Assert.IsTrue(volumeFinished);
            Assert.IsTrue(shutdownPerformed);
            Assert.IsTrue(releaseRan);
            Assert.IsFalse(lateVolumeApplied,
                "изменение громкости после начала завершения не должно выполняться");
            Assert.IsFalse(lateVolumeRan);
        }

        // 6а. Повторные запросы закрытия: одна процедура, одно освобождение.
        [TestMethod]
        public async Task RepeatedShutdownRequestsRunSingleReleaseProcedure()
        {
            var lifecycle = new PlaybackLifecycle();
            var releaseCount = 0;
            var steps = new[] { Step("Освобождение ресурсов", () => Interlocked.Increment(ref releaseCount)) };

            lifecycle.RequestShutdown();
            lifecycle.RequestShutdown();
            lifecycle.RequestShutdown();

            var first = await lifecycle.RunShutdownAsync(steps).WaitAsync(TestTimeout);
            var second = await lifecycle.RunShutdownAsync(steps).WaitAsync(TestTimeout);

            Assert.IsTrue(first, "первый запрос должен выполнить процедуру");
            Assert.IsFalse(second, "повторный запрос закрытия не должен запускать вторую процедуру");
            Assert.AreEqual(1, releaseCount, "ресурсы должны освобождаться ровно один раз");
            Assert.IsTrue(lifecycle.IsReleaseCompleted);
        }

        // 6б. Повторный запрос закрытия не инвалидирует запросы воспроизведения второй раз.
        [TestMethod]
        public void RepeatedRequestShutdownInvalidatesRequestsOnlyOnce()
        {
            var lifecycle = new PlaybackLifecycle();
            var pendingRequest = lifecycle.NewRequestId();

            lifecycle.RequestShutdown();
            var afterFirstShutdownRequest = lifecycle.NewRequestId();
            lifecycle.RequestShutdown();
            var afterRepeatedShutdownRequest = lifecycle.NewRequestId();

            Assert.IsFalse(lifecycle.IsCurrentRequest(pendingRequest),
                "отложенный запрос должен быть инвалидирован при начале завершения");
            Assert.AreEqual(afterFirstShutdownRequest + 1, afterRepeatedShutdownRequest,
                "повторный запрос закрытия не должен повторно инвалидировать запросы");
        }

        // 7. Новые команды после установки shutdown-флага не выполняются.
        [TestMethod]
        public async Task NewCommandsAfterShutdownFlagAreRejected()
        {
            var lifecycle = new PlaybackLifecycle();
            lifecycle.RequestShutdown();

            var playRan = false;
            var playApplied = await lifecycle.RunPlaybackRequestAsync(
                lifecycle.NewRequestId(), () => playRan = true);

            var pauseRan = false;
            var pauseApplied = await lifecycle.RunIfActiveAsync(() => pauseRan = true);

            Assert.IsFalse(playApplied, "Play после начала завершения должна быть отклонена");
            Assert.IsFalse(playRan);
            Assert.IsFalse(pauseApplied, "Pause после начала завершения должна быть отклонена");
            Assert.IsFalse(pauseRan);
        }

        // 8. Ошибка при остановке/освобождении одного из ресурсов не пропускает остальную очистку.
        [TestMethod]
        public async Task ReleaseContinuesWhenOneStepFails()
        {
            var lifecycle = new PlaybackLifecycle();
            var executed = new List<string>();
            var steps = new[]
            {
                Step("Остановка воспроизведения", () => executed.Add("Остановка воспроизведения")),
                Step("Сбойный шаг", () => throw new InvalidOperationException("тестовый сбой")),
                Step("Освобождение LibVLC", () => executed.Add("Освобождение LibVLC"))
            };

            AggregateException? caught = null;
            try
            {
                await lifecycle.RunShutdownAsync(steps).WaitAsync(TestTimeout);
            }
            catch (AggregateException ex)
            {
                caught = ex;
            }

            Assert.IsNotNull(caught, "ошибки шагов должны быть сообщены вызывающему коду");
            CollectionAssert.AreEqual(
                new[] { "Остановка воспроизведения", "Освобождение LibVLC" },
                executed,
                "сбой одного шага не должен оставлять остальные ресурсы неосвобождёнными");
            StringAssert.Contains(caught!.ToString(), "Сбойный шаг");
            Assert.IsTrue(lifecycle.IsReleaseCompleted);

            // Gate должен быть освобождён: повторный вызов возвращается, а не виснет.
            var again = await lifecycle.RunShutdownAsync(steps).WaitAsync(TestTimeout);
            Assert.IsFalse(again);
            Assert.AreEqual(2, executed.Count, "шаги не должны выполняться повторно");
        }

        // 9. Повторный вызов процедуры освобождения не выполняет шаги второй раз.
        [TestMethod]
        public async Task SecondShutdownInvocationDoesNotRunItsSteps()
        {
            var lifecycle = new PlaybackLifecycle();
            var firstRan = false;
            var secondRan = false;

            var first = await lifecycle.RunShutdownAsync(new[]
            {
                Step("Первая процедура", () => firstRan = true)
            }).WaitAsync(TestTimeout);

            var second = await lifecycle.RunShutdownAsync(new[]
            {
                Step("Вторая процедура", () => secondRan = true)
            }).WaitAsync(TestTimeout);

            Assert.IsTrue(first);
            Assert.IsFalse(second);
            Assert.IsTrue(firstRan);
            Assert.IsFalse(secondRan, "повторный вызов не должен освобождать ресурсы второй раз");
        }

        // 10. Устаревший асинхронный запрос, поставленный до начала shutdown,
        //     не выполняется после начала завершения работы.
        [TestMethod]
        public async Task StaleRequestQueuedBeforeShutdownDoesNotExecute()
        {
            var lifecycle = new PlaybackLifecycle();
            var holderEntered = NewSignal();
            var allowHolderToFinish = NewSignal();

            var holderTask = Task.Run(() => lifecycle.RunIfActiveAsync(() =>
            {
                holderEntered.TrySetResult(true);
                allowHolderToFinish.Task.GetAwaiter().GetResult();
            }));

            await holderEntered.Task.WaitAsync(TestTimeout);

            // Запрос ставится в очередь, пока gate занят другой операцией.
            var staleRequestId = lifecycle.NewRequestId();
            var staleRan = false;
            var staleTask = lifecycle.RunPlaybackRequestAsync(staleRequestId, () => staleRan = true);

            // Завершение работы начинается до того, как очередь дошла до запроса.
            lifecycle.RequestShutdown();
            var releaseRan = false;
            var shutdownTask = lifecycle.RunShutdownAsync(new[]
            {
                Step("Освобождение", () => releaseRan = true)
            });

            allowHolderToFinish.TrySetResult(true);
            await holderTask.WaitAsync(TestTimeout);
            var staleApplied = await staleTask.WaitAsync(TestTimeout);
            var shutdownPerformed = await shutdownTask.WaitAsync(TestTimeout);

            Assert.IsFalse(staleApplied,
                "запрос, поставленный до начала завершения, не должен выполниться после него");
            Assert.IsFalse(staleRan);
            Assert.IsTrue(shutdownPerformed);
            Assert.IsTrue(releaseRan);
        }

        // Дополнительно: сбой самой операции воспроизведения не оставляет gate
        // захваченным и не блокирует последующее завершение работы.
        [TestMethod]
        public async Task FailedOperationDoesNotBlockShutdown()
        {
            var lifecycle = new PlaybackLifecycle();
            var requestId = lifecycle.NewRequestId();

            var operationFailed = false;
            try
            {
                await Task.Run(() => lifecycle.RunPlaybackRequestAsync(
                    requestId, () => throw new InvalidOperationException("тестовый сбой операции")));
            }
            catch (InvalidOperationException)
            {
                operationFailed = true;
            }

            Assert.IsTrue(operationFailed, "исключение операции должно дойти до вызывающего кода");

            var performed = await lifecycle.RunShutdownAsync(new[]
            {
                Step("Освобождение", () => { })
            }).WaitAsync(TestTimeout);

            Assert.IsTrue(performed,
                "после сбоя операции gate должен остаться свободным для завершения работы");
        }
    }
}
