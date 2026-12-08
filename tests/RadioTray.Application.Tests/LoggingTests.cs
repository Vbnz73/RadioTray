using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Application.Logging;

namespace RadioTray.Application.Tests
{
    /// <summary>
    /// Проверки журналирования Этапа 0: ограниченная память, пакетная выдача в окно,
    /// фоновая запись файла с ротацией и отсутствие исключений из журнала.
    /// </summary>
    [TestClass]
    [DoNotParallelize]
    public sealed class LoggingTests
    {
        [TestMethod]
        public void Buffer_KeepsOnlyCapacityAndDropsOldest()
        {
            var buffer = new BoundedLogBuffer(3);

            for (var index = 1; index <= 5; index++)
                buffer.TryEnqueue(Entry(index));

            Assert.AreEqual(3, buffer.Count);
            Assert.AreEqual(2L, buffer.DroppedCount);

            var batch = buffer.Drain();
            CollectionAssert.AreEqual(new[] { "3", "4", "5" }, batch.Select(item => item.Message).ToArray());
        }

        [TestMethod]
        public void Buffer_TakeBatchRespectsLimitAndKeepsOrder()
        {
            var buffer = new BoundedLogBuffer(10);
            for (var index = 1; index <= 6; index++)
                buffer.TryEnqueue(Entry(index));

            var first = buffer.TakeBatch(4);
            Assert.AreEqual(4, first.Count);
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "4" }, first.Select(item => item.Message).ToArray());
            Assert.AreEqual(2, buffer.Count);

            var second = buffer.TakeBatch(100);
            CollectionAssert.AreEqual(new[] { "5", "6" }, second.Select(item => item.Message).ToArray());
            Assert.AreEqual(0, buffer.TakeBatch(10).Count);
        }

        [TestMethod]
        public void Buffer_ConcurrentWritersNeverExceedCapacity()
        {
            const int capacity = 256;
            var buffer = new BoundedLogBuffer(capacity);

            Parallel.For(0, 8, worker =>
            {
                for (var index = 0; index < 5000; index++)
                    buffer.TryEnqueue(Entry(index));
            });

            Assert.IsTrue(buffer.Count <= capacity, "Буфер не должен превышать заданную ёмкость.");
            Assert.AreEqual(8 * 5000, (int)(buffer.Count + buffer.DroppedCount),
                "Каждая запись должна быть либо сохранена, либо учтена как вытесненная.");
        }

        [TestMethod]
        public void Settings_DefaultModeIsQuiet()
        {
            var settings = LogSettings.CreateDefault();

            Assert.IsFalse(settings.DiagnosticsEnabled, "По умолчанию подробный журнал LibVLC выключен.");
            Assert.AreEqual(LogLevel.Info, settings.MinimumLevel);
            Assert.AreEqual(LogLevel.Warning, settings.LibVlcMinimumLevel,
                "В обычном режиме от LibVLC проходят только предупреждения и ошибки.");
            Assert.AreEqual(300, settings.MaxVisualLines);
        }

        [TestMethod]
        public void Settings_ParsesDiagnosticsFile()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = Path.Combine(scope.Path, "diagnostics.txt");
                File.WriteAllLines(path, new[]
                {
                    "# комментарий",
                    string.Empty,
                    "diagnostics=on",
                    "level=debug",
                    "maxvisuallines=500",
                    "maxfilemb=2",
                    "maxrotatedfiles=5",
                    "flushseconds=2",
                    "неизвестный ключ=значение"
                });

                using (new EnvironmentScope(null))
                {
                    var settings = LogSettings.Load(path);

                    Assert.IsTrue(settings.DiagnosticsEnabled);
                    Assert.AreEqual(LogLevel.Debug, settings.MinimumLevel);
                    Assert.AreEqual(LogLevel.Trace, settings.LibVlcMinimumLevel);
                    Assert.AreEqual(500, settings.MaxVisualLines);
                    Assert.AreEqual(2L * 1024 * 1024, settings.MaxFileBytes);
                    Assert.AreEqual(5, settings.MaxRotatedFiles);
                    Assert.AreEqual(TimeSpan.FromSeconds(2), settings.FlushInterval);
                }
            }
        }

        [TestMethod]
        public void Settings_EnvironmentVariableEnablesDiagnostics()
        {
            using (new EnvironmentScope(null))
            {
                var settings = LogSettings.CreateDefault();
                LogSettings.ApplyEnvironment(settings, "1");
                settings.Normalize();

                Assert.IsTrue(settings.DiagnosticsEnabled);
                Assert.AreEqual(LogLevel.Debug, settings.MinimumLevel);
                Assert.AreEqual(LogLevel.Trace, settings.LibVlcMinimumLevel);
            }
        }

        [TestMethod]
        public void Settings_BrokenValuesFallBackToDefaults()
        {
            var settings = LogSettings.CreateDefault();
            LogSettings.ApplyLines(settings, new[]
            {
                "maxvisuallines=не число",
                "maxfilemb=-5",
                "maxrotatedfiles=999",
                "level=неизвестный",
                "flushseconds=0"
            });
            settings.Normalize();

            Assert.AreEqual(300, settings.MaxVisualLines, "Некорректное число не должно менять значение по умолчанию.");
            Assert.IsTrue(settings.MaxFileBytes >= 64 * 1024);
            Assert.AreEqual(20, settings.MaxRotatedFiles, "Значение должно ограничиваться безопасным пределом.");
            Assert.AreEqual(LogLevel.Info, settings.MinimumLevel);
            Assert.IsTrue(settings.FlushInterval >= TimeSpan.FromMilliseconds(100));
        }

        [TestMethod]
        public void Settings_ShutdownTimeoutIsParsedAndBounded()
        {
            var settings = LogSettings.CreateDefault();
            Assert.AreEqual(TimeSpan.FromSeconds(2), settings.ShutdownTimeout,
                "По умолчанию ожидание остановки писателя ограничено двумя секундами.");

            LogSettings.ApplyLines(settings, new[] { "shutdowntimeoutseconds=5" });
            settings.Normalize();
            Assert.AreEqual(TimeSpan.FromSeconds(5), settings.ShutdownTimeout);

            LogSettings.ApplyLines(settings, new[] { "shutdowntimeoutseconds=0.001" });
            settings.Normalize();
            Assert.AreEqual(TimeSpan.FromMilliseconds(100), settings.ShutdownTimeout,
                "Слишком малое значение поднимается до нижней границы.");

            LogSettings.ApplyLines(settings, new[] { "shutdowntimeoutseconds=600" });
            settings.Normalize();
            Assert.AreEqual(TimeSpan.FromSeconds(10), settings.ShutdownTimeout,
                "Слишком большое значение снижается до верхней границы, иначе выход мог бы зависнуть.");
        }

        [TestMethod]
        public void Entry_FormatContainsLevelSourceAndMessage()
        {
            var entry = new LogEntry(
                new DateTimeOffset(2026, 12, 8, 19, 4, 12, 123, TimeSpan.Zero),
                LogLevel.Warning,
                "http",
                "поток не ответил");

            var text = entry.ToDisplayString();

            StringAssert.Contains(text, "2026-12-08 19:04:12.123");
            StringAssert.Contains(text, "[WRN]");
            StringAssert.Contains(text, "http: поток не ответил");
        }

        [TestMethod]
        public void Writer_WritesEntriesToFile()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = Path.Combine(scope.Path, "prototype.log");
                using (var writer = NewWriter(path))
                {
                    for (var index = 1; index <= 25; index++)
                        Assert.IsTrue(writer.TryEnqueue(Entry(index)));

                    Assert.IsTrue(writer.Flush(TimeSpan.FromSeconds(5)), "Сброс журнала должен завершиться.");
                }

                var lines = TestLogDirectory.ReadAllLinesShared(path);
                Assert.AreEqual(25, lines.Length);
                StringAssert.Contains(lines[0], "[INF]");
                StringAssert.Contains(lines[24], "25");
            }
        }

        [TestMethod]
        public void Writer_RotatesAndLimitsFileCount()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = Path.Combine(scope.Path, "prototype.log");
                var message = new string('x', 1000);

                using (var writer = new RotatingLogFileWriter(
                    path,
                    maxBytes: 64 * 1024,
                    maxRotatedFiles: 2,
                    queueCapacity: 4096,
                    flushInterval: TimeSpan.FromMilliseconds(50)))
                {
                    for (var index = 0; index < 200; index++)
                        writer.TryEnqueue(new LogEntry(DateTimeOffset.Now, LogLevel.Info, "load", message));

                    Assert.IsTrue(writer.Flush(TimeSpan.FromSeconds(10)));
                }

                var files = Directory.GetFiles(scope.Path, "prototype*.log");
                Assert.IsTrue(files.Length <= 3, "Число файлов ограничено: текущий плюс MaxRotatedFiles. Найдено: " + files.Length);
                Assert.IsTrue(files.Length >= 2, "При превышении размера должна произойти ротация.");

                var totalBytes = files.Sum(file => new FileInfo(file).Length);
                Assert.IsTrue(totalBytes < 4 * 64 * 1024, "Суммарный объём журнала должен оставаться ограниченным.");
            }
        }

        [TestMethod]
        public void Writer_FlushWaitsForPendingEntries()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = Path.Combine(scope.Path, "prototype.log");
                using (var writer = NewWriter(path))
                {
                    for (var index = 0; index < 120; index++)
                        writer.TryEnqueue(Entry(index));

                    Assert.IsTrue(writer.Flush(TimeSpan.FromSeconds(10)));
                    Assert.AreEqual(120, TestLogDirectory.ReadAllLinesShared(path).Length);
                }
            }
        }

        [TestMethod]
        public void Writer_DisposeFlushesRemainingEntries()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = Path.Combine(scope.Path, "prototype.log");
                var writer = NewWriter(path);

                for (var index = 0; index < 40; index++)
                    writer.TryEnqueue(Entry(index));

                writer.Dispose();

                Assert.AreEqual(40, TestLogDirectory.ReadAllLinesShared(path).Length,
                    "При остановке журнала накопленные записи должны попасть в файл.");
            }
        }

        [TestMethod]
        public void Writer_DisabledOnUnavailablePathWithoutExceptions()
        {
            using (var scope = new TestLogDirectory())
            {
                var blocker = Path.Combine(scope.Path, "blocker");
                File.WriteAllText(blocker, "этот файл мешает создать каталог");
                var path = Path.Combine(blocker, "prototype.log");

                RotatingLogFileWriter writer = null!;
                try
                {
                    writer = NewWriter(path);

                    Assert.IsFalse(writer.IsEnabled, "При недоступном пути запись в файл должна отключиться.");
                    Assert.IsFalse(string.IsNullOrEmpty(writer.Failure));
                    Assert.IsFalse(writer.TryEnqueue(Entry(1)));
                    Assert.IsFalse(writer.Flush(TimeSpan.FromSeconds(1)));
                }
                finally
                {
                    writer?.Dispose();
                }
            }
        }

        [TestMethod]
        public void Pipeline_FiltersEntriesBelowMinimumLevel()
        {
            using (var scope = new TestLogDirectory())
            {
                var settings = LogSettings.CreateDefault();
                settings.MinimumLevel = LogLevel.Info;

                using (var pipeline = new LogPipeline(settings, Path.Combine(scope.Path, "prototype.log")))
                {
                    pipeline.Write(LogLevel.Debug, "test", "отладка");
                    pipeline.Write(LogLevel.Trace, "test", "трассировка");
                    pipeline.Write(LogLevel.Info, "test", "сведения");
                    pipeline.Write(LogLevel.Error, "test", "ошибка");

                    var batch = pipeline.TakeBatch(100);
                    CollectionAssert.AreEqual(
                        new[] { "сведения", "ошибка" },
                        batch.Select(item => item.Message).ToArray());
                }
            }
        }

        [TestMethod]
        public void Pipeline_TakeBatchIsBounded()
        {
            using (var scope = new TestLogDirectory())
            {
                var settings = LogSettings.CreateDefault();
                settings.VisualBatchSize = 5;

                using (var pipeline = new LogPipeline(settings, Path.Combine(scope.Path, "prototype.log")))
                {
                    for (var index = 0; index < 20; index++)
                        pipeline.Write(LogLevel.Info, "test", index.ToString());

                    Assert.AreEqual(5, pipeline.TakeBatch(settings.VisualBatchSize).Count,
                        "Один тик окна не должен разбирать весь накопленный буфер.");
                }
            }
        }

        [TestMethod]
        public void Pipeline_WriteNeverThrowsAfterDispose()
        {
            using (var scope = new TestLogDirectory())
            {
                var pipeline = new LogPipeline(LogSettings.CreateDefault(), Path.Combine(scope.Path, "prototype.log"));
                pipeline.Dispose();

                pipeline.Write(LogLevel.Error, "test", "после остановки");
                pipeline.WriteException("test", "контекст", new InvalidOperationException("сбой"));

                Assert.AreEqual(0, pipeline.TakeBatch(10).Count);
                Assert.IsFalse(pipeline.Flush(TimeSpan.FromMilliseconds(100)));
            }
        }

        [TestMethod]
        public void Pipeline_EmergencyWriteReachesFile()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = Path.Combine(scope.Path, "prototype.log");

                using (var pipeline = new LogPipeline(LogSettings.CreateDefault(), path))
                {
                    pipeline.WriteEmergency(LogLevel.Error, "AppDomain", "аварийное завершение", null);

                    // Читаем до Dispose: аварийная запись должна пройти через уже открытый StreamWriter.
                    var text = TestLogDirectory.ReadAllTextShared(path);
                    StringAssert.Contains(text, "[ERR]");
                    StringAssert.Contains(text, "аварийное завершение");
                }
            }
        }

        [TestMethod]
        public void Pipeline_EmergencyWriteWorksAfterDispose()
        {
            using (var scope = new TestLogDirectory())
            {
                var path = scope.File("prototype.log");
                var pipeline = new LogPipeline(LogSettings.CreateDefault(), path);
                pipeline.Dispose();

                pipeline.WriteEmergency(LogLevel.Error, "AppDomain", "ошибка после закрытия", null);

                var text = TestLogDirectory.ReadAllTextShared(path);
                StringAssert.Contains(text, "[ERR]");
                StringAssert.Contains(text, "ошибка после закрытия");
            }
        }

        [TestMethod]
        public void Pipeline_ReportsDroppedCountFromBoundedBuffer()
        {
            using (var scope = new TestLogDirectory())
            {
                var settings = LogSettings.CreateDefault();
                settings.VisualCapacity = 256;

                using (var pipeline = new LogPipeline(settings, Path.Combine(scope.Path, "prototype.log")))
                {
                    for (var index = 0; index < 1000; index++)
                        pipeline.Write(LogLevel.Info, "test", "строка " + index);

                    Assert.IsTrue(pipeline.DroppedCount > 0, "Переполнение буфера должно учитываться.");
                }
            }
        }

        private static RotatingLogFileWriter NewWriter(string path)
        {
            return new RotatingLogFileWriter(
                path,
                maxBytes: 4 * 1024 * 1024,
                maxRotatedFiles: 3,
                queueCapacity: 4096,
                flushInterval: TimeSpan.FromMilliseconds(50),
                shutdownTimeout: TimeSpan.FromSeconds(5));
        }

        private static LogEntry Entry(int index)
        {
            return new LogEntry(
                new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero),
                LogLevel.Info,
                "test",
                index.ToString());
        }

        /// <summary>Временно задаёт (или очищает) переменную среды диагностического режима.</summary>
        private sealed class EnvironmentScope : IDisposable
        {
            private readonly string? _previous;

            public EnvironmentScope(string? value)
            {
                _previous = Environment.GetEnvironmentVariable(LogSettings.DiagnosticsEnvironmentVariable);
                Environment.SetEnvironmentVariable(LogSettings.DiagnosticsEnvironmentVariable, value);
            }

            public void Dispose()
            {
                Environment.SetEnvironmentVariable(LogSettings.DiagnosticsEnvironmentVariable, _previous);
            }
        }
    }
}
