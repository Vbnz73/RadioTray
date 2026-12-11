using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery.Tests
{
    /// <summary>
    /// RT-DISCOVERY-001-R1: корректная отмена. Отмена во время выполняющейся операции
    /// не должна превращаться в обычное предупреждение или ошибку анализа.
    /// </summary>
    [TestClass]
    public sealed class CancellationBehaviourTests
    {
        [TestMethod]
        public async Task Engine_CancelledTokenBeforeStartReturnsCancelledStatus()
        {
            var root = new Uri("https://cancel.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><body><p>page</p></body></html>");

            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                var result = await new RadioDiscoveryEngine(fake)
                    .DiscoverAsync(root.AbsoluteUri, cancellation.Token);

                Assert.AreEqual(DiscoverySessionStatus.Cancelled, result.Session.Status);
                Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("Анализ отменён")));
                Assert.AreEqual(0, fake.RequestedUris.Count,
                    "При заранее отменённом токене сетевые запросы не выполняются.");
            }
        }

        [TestMethod]
        public async Task Engine_CancellationDuringHttpRequestIsNotReportedAsError()
        {
            var root = new Uri("https://cancel.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><body><p>page</p></body></html>");

            using (var cancellation = new CancellationTokenSource())
            {
                // Отмена приходит, пока HTTP-запрос уже выполняется.
                fake.OnRequest = uri => cancellation.Cancel();

                var result = await new RadioDiscoveryEngine(fake)
                    .DiscoverAsync(root.AbsoluteUri, cancellation.Token);

                Assert.AreEqual(DiscoverySessionStatus.Cancelled, result.Session.Status,
                    "Отмена во время запроса должна давать статус Cancelled, а не ошибку.");
                Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("Анализ отменён")));
                Assert.IsFalse(result.Warnings.Any(warning =>
                        warning.Contains("Не удалось завершить анализ")),
                    "Отмена не должна превращаться в обычную ошибку анализа.");
                Assert.IsFalse(result.Warnings.Any(warning => warning.StartsWith(root.Host + ":")),
                    "Отмена не должна превращаться в предупреждение о сбое запроса. Предупреждения: " +
                    string.Join(" | ", result.Warnings));
                Assert.IsTrue(fake.RequestedUris.Any(uri => uri == root.AbsoluteUri),
                    "Запрос был начат до отмены — это нормальный ход операции.");
            }
        }

        [TestMethod]
        public async Task Engine_CancellationDuringCatalogCrawlStopsFurtherRequests()
        {
            var root = new Uri("https://cancel.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<a href='/radio/one'>One</a>" +
                "<a href='/radio/two'>Two</a>" +
                "<a href='/radio/three'>Three</a>" +
                "</body></html>");
            fake.Add(new Uri("https://cancel.test/radio/one"), "text/html",
                "<html><body><article data-station-name='One'>" +
                "<audio src='https://cdn.test/one.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://cancel.test/radio/two"), "text/html",
                "<html><body><article data-station-name='Two'>" +
                "<audio src='https://cdn.test/two.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://cancel.test/radio/three"), "text/html",
                "<html><body><article data-station-name='Three'>" +
                "<audio src='https://cdn.test/three.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://cancel.test/robots.txt"), "text/plain", "User-agent: *\n");

            using (var cancellation = new CancellationTokenSource())
            {
                // Отмена приходит во время загрузки второй страницы каталога.
                fake.OnRequest = uri =>
                {
                    if (uri.AbsoluteUri.EndsWith("/radio/two", StringComparison.Ordinal))
                        cancellation.Cancel();
                };

                var result = await new RadioDiscoveryEngine(fake)
                    .DiscoverAsync(root.AbsoluteUri, cancellation.Token);

                Assert.AreEqual(DiscoverySessionStatus.Cancelled, result.Session.Status);
                Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("Анализ отменён")));
                Assert.IsFalse(result.Warnings.Any(warning =>
                        warning.Contains("Не удалось завершить анализ")),
                    "Отмена в каталоге не должна превращаться в ошибку.");
                Assert.IsTrue(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/one", StringComparison.Ordinal)),
                    "Первая страница каталога была запрошена до отмены.");
                Assert.IsTrue(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/two", StringComparison.Ordinal)),
                    "Запрос второй страницы был начат до отмены.");
                Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/three", StringComparison.Ordinal)),
                    "После отмены новые запросы не начинаются.");
            }
        }

        [TestMethod]
        public async Task Engine_CancellationDuringApiRequestPropagatesAsCancelled()
        {
            var root = new Uri("https://cancel.test/");
            var api = new Uri("https://cancel.test/api/live.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/live.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"name\":\"Live\",\"stream\":\"https://cdn.test/live.mp3\"}");

            using (var cancellation = new CancellationTokenSource())
            {
                // Отмена приходит, пока выполняется запрос к обнаруженному API.
                fake.OnRequest = uri =>
                {
                    if (uri.AbsoluteUri.EndsWith("/api/live.json", StringComparison.Ordinal))
                        cancellation.Cancel();
                };

                var result = await new RadioDiscoveryEngine(fake)
                    .DiscoverAsync(root.AbsoluteUri, cancellation.Token);

                Assert.AreEqual(DiscoverySessionStatus.Cancelled, result.Session.Status,
                    "Отмена во время запроса к API должна пробрасываться как Cancelled.");
                Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("Анализ отменён")));
                Assert.IsFalse(result.Warnings.Any(warning =>
                        warning.Contains("Не удалось получить обнаруженный API")),
                    "Отмена запроса к API не должна превращаться в предупреждение о сбое.");
                Assert.IsTrue(fake.RequestedUris.Any(uri => uri == api.AbsoluteUri),
                    "Запрос к API был начат до отмены.");
            }
        }

        [TestMethod]
        public async Task Engine_HttpTimeoutIsReportedAsRequestErrorNotCancellation()
        {
            var root = new Uri("https://cancel.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<a href='/radio/one'>One</a>" +
                "<a href='/radio/two'>Two</a>" +
                "<a href='/radio/three'>Three</a>" +
                "</body></html>");
            fake.Add(new Uri("https://cancel.test/radio/one"), "text/html",
                "<html><body><article data-station-name='One'>" +
                "<audio src='https://cdn.test/one.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://cancel.test/radio/two"), "text/html",
                "<html><body><article data-station-name='Two'>" +
                "<audio src='https://cdn.test/two.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://cancel.test/radio/three"), "text/html",
                "<html><body><article data-station-name='Three'>" +
                "<audio src='https://cdn.test/three.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://cancel.test/robots.txt"), "text/plain", "User-agent: *\n");

            // Внутренний HTTP timeout отдельного запроса (не отмена пользователя).
            fake.FailureFactory = uri => uri.AbsoluteUri.EndsWith("/radio/two", StringComparison.Ordinal)
                ? new TimeoutException("HTTP-запрос превысил лимит времени ожидания.")
                : null;

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreNotEqual(DiscoverySessionStatus.Cancelled, result.Session.Status,
                "HTTP timeout не должен давать статус Cancelled.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит времени ожидания")),
                "Timeout должен стать предупреждением запроса. Предупреждения: " +
                string.Join(" | ", result.Warnings));
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/three", StringComparison.Ordinal)),
                "Timeout одной страницы не мешает продолжению допустимого обхода других страниц.");
            Assert.IsTrue(result.Session.Candidates.Any(item => item.Name == "One"));
            Assert.IsTrue(result.Session.Candidates.Any(item => item.Name == "Three"));
        }

        [TestMethod]
        public async Task Engine_UntranslatedInternalCancellationIsNotTreatedAsUserCancellation()
        {
            var root = new Uri("https://cancel.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<a href='/radio/one'>One</a>" +
                "<a href='/radio/two'>Two</a>" +
                "<a href='/radio/three'>Three</a>" +
                "</body></html>");
            fake.Add(new Uri("https://cancel.test/radio/one"), "text/html",
                "<html><body><article data-station-name='One'>" +
                "<audio src='https://cdn.test/one.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://cancel.test/radio/two"), "text/html",
                "<html><body><article data-station-name='Two'>" +
                "<audio src='https://cdn.test/two.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://cancel.test/radio/three"), "text/html",
                "<html><body><article data-station-name='Three'>" +
                "<audio src='https://cdn.test/three.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://cancel.test/robots.txt"), "text/plain", "User-agent: *\n");

            // Внутренняя отмена при НЕотменённом пользовательском токене (имитация timeout,
            // не транслированного клиентом): не должна маскироваться под отмену пользователя.
            fake.FailureFactory = uri => uri.AbsoluteUri.EndsWith("/radio/two", StringComparison.Ordinal)
                ? new OperationCanceledException()
                : null;

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreNotEqual(DiscoverySessionStatus.Cancelled, result.Session.Status,
                "OCE при неотменённом пользовательском токене — не пользовательская отмена.");
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/three", StringComparison.Ordinal)),
                "Обход продолжается после внутренней отмены отдельного запроса.");
            Assert.IsTrue(result.Session.Candidates.Any(item => item.Name == "One"));
            Assert.IsTrue(result.Session.Candidates.Any(item => item.Name == "Three"));
        }

        [TestMethod]
        public void SafeClientTranslateCancellationDistinguishesUserCancelAndTimeout()
        {
            var exception = new OperationCanceledException();

            // Пользовательская отмена (в т.ч. одновременно с истёкшим timeout) остаётся отменой.
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                var translated = SafeHttpDiscoveryClient.TranslateCancellation(exception, cancelled.Token);
                Assert.AreSame(exception, translated,
                    "Пользовательская отмена должна распознаваться как отмена, а не как timeout.");
            }

            // Внутренний timeout при живом пользовательском токене — ошибка запроса.
            using (var active = new CancellationTokenSource())
            {
                var translated = SafeHttpDiscoveryClient.TranslateCancellation(exception, active.Token);
                Assert.IsTrue(translated is TimeoutException,
                    "Внутренний timeout должен стать TimeoutException, а не отменой сеанса. Фактически: " +
                    translated.GetType().Name);
            }
        }
    }
}
