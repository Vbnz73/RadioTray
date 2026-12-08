using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Application.Diagnostics;
using RadioTray.Application.Logging;

namespace RadioTray.Application.Tests
{
    /// <summary>
    /// Проверки исправлений ревизии 2 Этапа 0: приоритетная очередь журнала,
    /// неблокирующая запись, согласованное завершение писателя и политика
    /// обработки необработанных исключений.
    /// </summary>
    [TestClass]
    [DoNotParallelize]
    public sealed class LogPriorityAndFailureTests
    {
        // ---------- Приоритетная очередь ----------

        [TestMethod]
        public void Queue_ImportantEntriesAreNotEvictedByDiagnosticFlood()
        {
            var queue = new PrioritizedLogQueue(capacity: 8);

            for (var index = 0; index < 5; index++)
                Assert.IsTrue(queue.TryEnqueue(Entry(LogLevel.Error, "ошибка " + index)));

            for (var index = 0; index < 5000; index++)
                queue.TryEnqueue(Entry(LogLevel.Info, "диагностика " + index));

            var messages = Drain(queue);

            Assert.AreEqual(8, messages.Count, "Число записей ограничено ёмкостью.");
            Assert.AreEqual(5, messages.Count(item => item.Level == LogLevel.Error),
                "Ни одна ошибка не должна быть вытеснена диагностическими сообщениями.");
            Assert.AreEqual(0, queue.DroppedImportantCount, "Важные записи не должны теряться.");
            Assert.IsTrue(queue.DroppedDiagnosticCount > 0, "Потери диагностических записей должны учитываться.");
        }

        [TestMethod]
        public void Queue_DropsOldestDiagnosticInsteadOfNewest()
        {
            var queue = new PrioritizedLogQueue(capacity: 3);

            for (var index = 1; index <= 5; index++)
                queue.TryEnqueue(Entry(LogLevel.Info, "строка " + index));

            var messages = Drain(queue).Select(item => item.Message).ToArray();

            CollectionAssert.AreEqual(
                new[] { "строка 3", "строка 4", "строка 5" },
                messages,
                "При переполнении вытесняется старейшая запись, новые сохраняются.");
            Assert.AreEqual(2L, queue.DroppedCount);
        }

        [TestMethod]
        public void Queue_DequeuesImportantBeforeDiagnostic()
        {
            var queue = new PrioritizedLogQueue(capacity: 10);

            queue.TryEnqueue(Entry(LogLevel.Info, "информация"));
            queue.TryEnqueue(Entry(LogLevel.Debug, "отладка"));
            queue.TryEnqueue(Entry(LogLevel.Warning, "предупреждение"));
            queue.TryEnqueue(Entry(LogLevel.Error, "ошибка"));

            var messages = Drain(queue).Select(item => item.Message).ToArray();

            CollectionAssert.AreEqual(
                new[] { "предупреждение", "ошибка", "информация", "отладка" },
                messages,
                "Предупреждения и ошибки записываются раньше диагностических сообщений.");
        }

        [TestMethod]
        public void Queue_CountsEveryLoss()
        {
            var queue = new PrioritizedLogQueue(capacity: 4);
            const int total = 500;

            for (var index = 0; index < total; index++)
                queue.TryEnqueue(Entry(index % 3 == 0 ? LogLevel.Error : LogLevel.Info, "запись " + index));

            Assert.AreEqual(total, queue.Count + (int)queue.DroppedCount,
                "Каждая запись должна быть либо сохранена, либо учтена как потерянная.");
            Assert.AreEqual(queue.DroppedImportantCount + queue.DroppedDiagnosticCount, queue.DroppedCount);
        }

        // ---------- Неблокирующая запись ----------

        [TestMethod]
        public void Writer_EnqueueDoesNotBlockCaller()
        {
            using (var scope = new TestLogDirectory())
            {
                using (var writer = NewWriter(scope, queueCapacity: 64))
                {
                    const int total = 50000;
                    var stopwatch = Stopwatch.StartNew();

                    for (var index = 0; index < total; index++)
                        writer.TryEnqueue(Entry(LogLevel.Info, "строка " + index, 32));

                    stopwatch.Stop();

                    Assert.IsTrue(stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                        "Добавление в очередь не должно ждать освобождения места. Затрачено: " +
                        stopwatch.ElapsedMilliseconds + " мс.");
                    Assert.IsTrue(writer.PendingCount <= 64, "Очередь не должна превышать заданную ёмкость.");

                    Assert.IsTrue(writer.Flush(TimeSpan.FromSeconds(30)), "Сброс должен завершиться.");

                    // Учёт потерь: каждая запись либо попала в файл, либо посчитана потерянной.
                    Assert.AreEqual((long)total, writer.WrittenCount + writer.DroppedCount,
                        "Счётчики потерь должны отражать фактические потери.");
                }
            }
        }

        [TestMethod]
        public void Writer_ConcurrentEmergencyAndQueuedWritesRemainIntact()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = scope.File("prototype.log");
                using (var writer = NewWriter(scope, queueCapacity: 1024))
                {
                    Parallel.For(0, 100, index =>
                    {
                        writer.TryEnqueue(Entry(LogLevel.Info, "обычная-" + index));
                        writer.WriteEmergency("аварийная-" + index);
                    });

                    Assert.IsTrue(writer.Flush(TimeSpan.FromSeconds(10)),
                        "Обычная очередь должна сброситься после конкурентных аварийных записей.");

                    var text = TestLogDirectory.ReadAllTextShared(path);
                    for (var index = 0; index < 100; index++)
                    {
                        StringAssert.Contains(text, "аварийная-" + index);
                        StringAssert.Contains(text, "обычная-" + index);
                    }
                }
            }
        }

        // ---------- Завершение писателя ----------

        [TestMethod]
        public void Writer_DisposeCompletesWhenWorkerFinishes()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = scope.File("prototype.log");
                var writer = NewWriter(scope, queueCapacity: 4096);

                for (var index = 0; index < 200; index++)
                    writer.TryEnqueue(Entry(LogLevel.Info, "строка " + index));

                writer.Dispose();

                Assert.IsTrue(writer.IsShutdownCompleted, "При достаточном тайм-ауте поток должен завершиться.");
                Assert.IsFalse(writer.WorkerAbandoned);
                Assert.AreEqual(200, TestLogDirectory.ReadAllLinesShared(path).Length);
            }
        }

        [TestMethod]
        public void Writer_DisposeAbandonsWorkerAfterTimeoutWithoutRaces()
        {
            using (var scope = new TestLogDirectory())
            {
                var writer = new RotatingLogFileWriter(
                    scope.File("prototype.log"),
                    maxBytes: 64L * 1024 * 1024,
                    maxRotatedFiles: 1,
                    queueCapacity: 8192,
                    flushInterval: TimeSpan.FromMilliseconds(50),
                    shutdownTimeout: TimeSpan.FromMilliseconds(1));

                var payload = new string('x', 1024);
                for (var index = 0; index < 20000; index++)
                    writer.TryEnqueue(Entry(LogLevel.Info, payload, 0));

                var stopwatch = Stopwatch.StartNew();
                writer.Dispose();
                stopwatch.Stop();

                Assert.IsTrue(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                    "Закрытие не должно блокировать вызывающий поток дольше тайм-аута. Затрачено: " +
                    stopwatch.ElapsedMilliseconds + " мс.");
                Assert.IsTrue(writer.WorkerAbandoned, "При нехватке времени поток должен быть помечен оставленным.");
                Assert.IsFalse(writer.IsShutdownCompleted, "Писатель не должен считаться закрытым, пока поток работает.");

                // После оставления объекта обращения к нему должны быть безопасными.
                Assert.IsFalse(writer.TryEnqueue(Entry(LogLevel.Error, "после закрытия")));
                Assert.IsFalse(writer.Flush(TimeSpan.FromMilliseconds(50)));

                Assert.IsTrue(
                    WaitFor(() => writer.IsShutdownCompleted, TimeSpan.FromSeconds(20)),
                    "Оставленный поток должен доработать очередь и закрыться самостоятельно.");
            }
        }

        // ---------- Политика обработки необработанных исключений ----------

        [TestMethod]
        public void FatalPolicy_WritesErrorAndRequestsShutdownOnce()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = scope.File("prototype.log");
                using (var pipeline = new LogPipeline(LogSettings.CreateDefault(), path))
                {
                    var shutdowns = 0;
                    var notifications = 0;
                    var policy = new FatalExceptionPolicy(
                        pipeline,
                        () => shutdowns++,
                        _ => notifications++);

                    var first = policy.Handle("UI", "Необработанное исключение", new InvalidOperationException("сбой-1"));

                    Assert.IsTrue(first, "Первый вызов должен запросить завершение.");
                    Assert.AreEqual(1, shutdowns);
                    Assert.AreEqual(1, notifications);
                    Assert.IsTrue(policy.ShutdownRequested);
                    Assert.AreEqual(1, policy.HandledCount);

                    var text = TestLogDirectory.ReadAllTextShared(path);
                    StringAssert.Contains(text, "сбой-1");
                    StringAssert.Contains(text, "[ERR]");
                }
            }
        }

        [TestMethod]
        public void FatalPolicy_RegistersRepeatedErrorsWithoutSecondShutdown()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = scope.File("prototype.log");
                using (var pipeline = new LogPipeline(LogSettings.CreateDefault(), path))
                {
                    var shutdowns = 0;
                    var policy = new FatalExceptionPolicy(pipeline, () => shutdowns++, _ => { });

                    policy.Handle("UI", "первое", new InvalidOperationException("сбой-1"));
                    policy.Handle("UI", "второе", new InvalidOperationException("сбой-2"));

                    Assert.AreEqual(1, shutdowns, "Завершение запрашивается однократно.");
                    Assert.AreEqual(2, policy.HandledCount, "Каждое исключение должно быть зарегистрировано.");

                    var text = TestLogDirectory.ReadAllTextShared(path);
                    StringAssert.Contains(text, "сбой-1");
                    StringAssert.Contains(text, "сбой-2");
                }
            }
        }

        [TestMethod]
        public void FatalPolicy_SurvivesNotificationAndShutdownFailures()
        {
            using (var scope = new TestLogDirectory())
            {
                using (var pipeline = new LogPipeline(LogSettings.CreateDefault(), scope.File("prototype.log")))
                {
                    var policy = new FatalExceptionPolicy(
                        pipeline,
                        () => throw new InvalidOperationException("сбой завершения"),
                        _ => throw new InvalidOperationException("сбой уведомления"));

                    var requested = policy.Handle("UI", "критическая ошибка", new InvalidOperationException("исходная"));

                    Assert.IsTrue(requested, "Сбой уведомления или завершения не должен отменять политику.");
                    Assert.IsTrue(policy.ShutdownRequested);
                }
            }
        }

        [TestMethod]
        public void FatalPolicy_LogEmergencyDoesNotRequestShutdown()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = scope.File("prototype.log");
                using (var pipeline = new LogPipeline(LogSettings.CreateDefault(), path))
                {
                    var shutdowns = 0;
                    var policy = new FatalExceptionPolicy(pipeline, () => shutdowns++, _ => { });

                    policy.LogEmergency("AppDomain", "процесс завершается", new InvalidOperationException("авария"));

                    Assert.AreEqual(0, shutdowns, "Аварийная запись не управляет завершением процесса.");
                    Assert.IsFalse(policy.ShutdownRequested);
                    StringAssert.Contains(TestLogDirectory.ReadAllTextShared(path), "авария");
                }
            }
        }

        [TestMethod]
        public void FatalPolicy_WorksAfterPipelineDisposed()
        {
            var scope = new TestLogDirectory();
            var pipeline = new LogPipeline(LogSettings.CreateDefault(), scope.File("prototype.log"));
            pipeline.Dispose();

            try
            {
                var shutdowns = 0;
                var policy = new FatalExceptionPolicy(pipeline, () => shutdowns++, _ => { });

                policy.Handle("UI", "после закрытия журнала", new InvalidOperationException("сбой"));

                Assert.AreEqual(1, shutdowns, "Завершение должно запрашиваться даже без доступного журнала.");
            }
            finally
            {
                scope.Dispose();
            }
        }

        [TestMethod]
        public void FatalPolicy_SuppressesFrameworkDialogOnlyToShutDown()
        {
            using (var scope = new TestLogDirectory())
            {
                using (var pipeline = new LogPipeline(LogSettings.CreateDefault(), scope.File("prototype.log")))
                {
                    var shutdowns = 0;
                    var policy = new FatalExceptionPolicy(pipeline, () => shutdowns++, _ => { });

                    Assert.IsTrue(policy.ShouldSuppressFrameworkDialog);
                    Assert.IsFalse(policy.ShutdownRequested, "До ошибки завершение не запрошено.");

                    policy.Handle("UI", "критическая ошибка", new InvalidOperationException("сбой"));

                    Assert.IsTrue(policy.ShutdownRequested,
                        "Подавление диалога WPF допустимо только вместе с управляемым завершением, а не с продолжением работы.");
                    Assert.AreEqual(1, shutdowns);
                }
            }
        }

        // ---------- Помощники ----------

        private static RotatingLogFileWriter NewWriter(TestLogDirectory scope, int queueCapacity)
        {
            return new RotatingLogFileWriter(
                scope.File("prototype.log"),
                maxBytes: 4 * 1024 * 1024,
                maxRotatedFiles: 3,
                queueCapacity: queueCapacity,
                flushInterval: TimeSpan.FromMilliseconds(50),
                shutdownTimeout: TimeSpan.FromSeconds(10));
        }

        private static LogEntry Entry(LogLevel level, string message, int padding = 0)
        {
            var text = padding > 0 ? message + new string('.', padding) : message;
            return new LogEntry(
                new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero),
                level,
                "test",
                text);
        }

        private static List<LogEntry> Drain(PrioritizedLogQueue queue)
        {
            var result = new List<LogEntry>();
            LogEntry? entry;
            while (queue.TryDequeue(out entry))
            {
                if (entry != null)
                    result.Add(entry);
            }

            return result;
        }

        private static bool WaitFor(Func<bool> condition, TimeSpan timeout)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed < timeout)
            {
                if (condition())
                    return true;

                Thread.Sleep(25);
            }

            return condition();
        }
    }
}
