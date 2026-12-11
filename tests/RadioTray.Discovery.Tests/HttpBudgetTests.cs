using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace RadioTray.Discovery.Tests
{
    /// <summary>
    /// RT-DISCOVERY-001-R2: единый общий бюджет HTTP-запросов. Каждый вызов GetAsync
    /// занимает ровно один слот MaxRequests; robots, sitemap, страницы каталога, HTML/JS,
    /// iframe и обнаруженные API используют один и тот же бюджет.
    /// </summary>
    [TestClass]
    public sealed class HttpBudgetTests
    {
        [TestMethod]
        public async Task Engine_AllowsExactlyMaxRequests()
        {
            var root = new Uri("https://budget.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><body><iframe src='/a'></iframe></body></html>");
            fake.Add(new Uri("https://budget.test/a"), "text/html",
                "<html><body><iframe src='/b'></iframe></body></html>");
            fake.Add(new Uri("https://budget.test/b"), "text/html",
                "<html><body><iframe src='/c'></iframe></body></html>");
            fake.Add(new Uri("https://budget.test/c"), "text/html",
                "<html><body><p>fourth</p></body></html>");

            var options = new DiscoveryOptions { MaxRequests = 3, MaxIframeDepth = 5 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(3, fake.RequestedUris.Count,
                "Должно быть разрешено ровно MaxRequests запросов. Запрошено: " +
                string.Join(", ", fake.RequestedUris));
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == "https://budget.test/b"));
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == "https://budget.test/c"),
                "Четвёртый запрос при MaxRequests=3 выполняться не должен.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Исход должен сопровождаться предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_BlocksWithWarningOnNextRequestAfterBudgetIsExhausted()
        {
            var root = new Uri("https://budget.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><body><iframe src='/a'></iframe><iframe src='/b'></iframe></body></html>");
            fake.Add(new Uri("https://budget.test/a"), "text/html",
                "<html><body><p>first</p></body></html>");
            fake.Add(new Uri("https://budget.test/b"), "text/html",
                "<html><body><p>second</p></body></html>");

            var options = new DiscoveryOptions { MaxRequests = 2, MaxIframeDepth = 5 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, fake.RequestedUris.Count);
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == "https://budget.test/b"),
                "Следующий запрос после исчерпания бюджета блокируется.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Блокировка должна сопровождаться понятным предупреждением.");
        }

        [TestMethod]
        public async Task Engine_RobotsTxtCountsAgainstGlobalBudget()
        {
            var root = new Uri("https://budget.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><body><p>no streams</p></body></html>");
            fake.Add(new Uri("https://budget.test/robots.txt"), "text/plain", "User-agent: *\n");

            var options = new DiscoveryOptions { MaxRequests = 2 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsTrue(fake.RequestedUris.Any(uri => uri.EndsWith("/robots.txt", StringComparison.Ordinal)),
                "robots.txt должен быть запрошен и учтён в бюджете.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/sitemap.xml", StringComparison.Ordinal)),
                "После исчерпания бюджета fallback sitemap.xml не должен запрашиваться.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Исчерпание бюджета на robots.txt должно фиксироваться предупреждением.");
        }

        [TestMethod]
        public async Task Engine_ApiCannotExceedGlobalBudget()
        {
            var root = new Uri("https://budget.test/");
            var api = new Uri("https://budget.test/api/data.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"name\":\"Station\",\"stream\":\"https://cdn.test/live.mp3\"}");

            var options = new DiscoveryOptions { MaxRequests = 1 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, fake.RequestedUris.Count,
                "Занят только слот стартовой страницы.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == api.AbsoluteUri),
                "Обнаруженный API не может обойти общий лимит запросов.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Пропуск API по бюджету должен фиксироваться предупреждением.");
        }

        [TestMethod]
        public async Task Engine_SitemapAndCatalogPagesShareGlobalBudget()
        {
            var root = new Uri("https://budget.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><body><p>no streams</p></body></html>");
            fake.Add(new Uri("https://budget.test/robots.txt"), "text/plain",
                "User-agent: *\nSitemap: https://budget.test/sitemap.xml\n");
            fake.Add(new Uri("https://budget.test/sitemap.xml"), "application/xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<url><loc>https://budget.test/radio/one</loc></url>" +
                "<url><loc>https://budget.test/radio/two</loc></url>" +
                "</urlset>");
            fake.Add(new Uri("https://budget.test/radio/one"), "text/html",
                "<html><body><article data-station-name='One'>" +
                "<audio src='https://cdn.test/one.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://budget.test/radio/two"), "text/html",
                "<html><body><article data-station-name='Two'>" +
                "<audio src='https://cdn.test/two.mp3'></audio></article></body></html>");

            // 1: стартовая, 2: robots.txt, 3: sitemap.xml, 4: страница каталога /radio/one.
            var options = new DiscoveryOptions { MaxRequests = 4 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(4, fake.RequestedUris.Count,
                "Ровно MaxRequests ходов: стартовая + robots + sitemap + страница каталога. Запрошено: " +
                string.Join(", ", fake.RequestedUris));
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/one", StringComparison.Ordinal)));
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/two", StringComparison.Ordinal)),
                "Вторая страница каталога блокируется общим бюджетом.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Исчерпание бюджета в обходе каталога должно фиксироваться предупреждением.");
        }

        [TestMethod]
        public async Task Engine_RepeatedUrlsDoNotConsumeBudgetTwice()
        {
            var root = new Uri("https://budget.test/");
            var station = new Uri("https://budget.test/radio/x");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<article data-station-name='Main'>" +
                "<audio src='https://cdn.test/main.mp3'></audio></article>" +
                "<a href='/radio/x'>X</a>" +
                "<a href='/radio/x'>X повторно</a>" +
                "<a href='/radio/x'>X ещё раз</a>" +
                "</body></html>");
            fake.Add(station, "text/html",
                "<html><body><article data-station-name='X'>" +
                "<audio src='https://cdn.test/x.mp3'></audio></article>" +
                "<a href='/'>на главную</a><a href='/radio/x'>себя же</a>" +
                "</body></html>");

            var options = new DiscoveryOptions { MaxRequests = 10 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, fake.RequestedUris.Count(uri => uri == station.AbsoluteUri),
                "Страница с повторными ссылками запрашивается только один раз.");
            Assert.AreEqual(fake.RequestedUris.Count, fake.RequestedUris.Distinct().Count(),
                "Повторные ссылки и циклические переходы не создают повторных сетевых ходов. Запрошено: " +
                string.Join(", ", fake.RequestedUris));
            Assert.AreEqual(2, result.Session.Candidates.Count);
            Assert.IsFalse(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Бюджет не должен исчерпываться из-за повторных URL.");
        }

        [TestMethod]
        public async Task Engine_RedirectHopsCountAgainstGlobalBudget()
        {
            var root = new Uri("https://budget.test/");
            var go = new Uri("https://budget.test/go");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><body><iframe src='/go'></iframe></body></html>");
            // /go отвечает редиректом на /final; итоговая страница содержит iframe на /next.
            fake.Add(go, new Uri("https://budget.test/final"), "text/html",
                "<html><body><iframe src='/next'></iframe></body></html>");
            fake.Add(new Uri("https://budget.test/next"), "text/html",
                "<html><body><p>next</p></body></html>");

            // 1: стартовая, 2: /go + 1 переход редиректа внутри клиента = 3 хода.
            var options = new DiscoveryOptions { MaxRequests = 3, MaxIframeDepth = 5 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == go.AbsoluteUri));
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == "https://budget.test/next"),
                "Переходы редиректа дозачитываются: следующий запрос блокируется.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Блокировка после редиректов должна фиксироваться предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_RequestWithoutRedirectConsumesExactlyOneSlot()
        {
            var root = new Uri("https://budget.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><body><iframe src='/a'></iframe></body></html>");
            fake.Add(new Uri("https://budget.test/a"), "text/html",
                "<html><body><iframe src='/b'></iframe></body></html>");
            fake.Add(new Uri("https://budget.test/b"), "text/html",
                "<html><body><p>third</p></body></html>");

            var options = new DiscoveryOptions { MaxRequests = 2, MaxIframeDepth = 5 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, fake.RequestedUris.Count,
                "Каждый запрос без редиректа расходует ровно один слот. Запрошено: " +
                string.Join(", ", fake.RequestedUris));
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == "https://budget.test/b"),
                "Третий запрос при MaxRequests=2 блокируется.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("лимит количества страниц и плейлистов")));
        }

        [TestMethod]
        public async Task Engine_TwoRedirectHopsConsumeThreeSlots()
        {
            var root = new Uri("https://budget.test/");
            var go = new Uri("https://budget.test/go");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><body><iframe src='/go'></iframe></body></html>");
            // Запрос /go: первый ход (слот вызывающего) + два redirect-хопа = три слота.
            fake.Add(go, new Uri("https://budget.test/final"), "text/html",
                "<html><body><iframe src='/next'></iframe></body></html>", 2);
            fake.Add(new Uri("https://budget.test/next"), "text/html",
                "<html><body><p>next</p></body></html>");

            // 1: стартовая; 2+3+4: /go (hop0 + два хопа); дальше — исчерпано.
            var options = new DiscoveryOptions { MaxRequests = 4, MaxIframeDepth = 5 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == go.AbsoluteUri));
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == "https://budget.test/next"),
                "Два redirect-хопа расходуют три слота вместе с первым ходом — следующий запрос блокируется.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Исход должен фиксироваться предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_RedirectHopIsSkippedWhenBudgetExhausted()
        {
            var root = new Uri("https://budget.test/");
            var go = new Uri("https://budget.test/go");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><body><iframe src='/go'></iframe></body></html>");
            // Первый ход /go занимает последний слот; redirect-хоп выполняться не должен.
            fake.Add(go, new Uri("https://budget.test/final"), "text/html",
                "<html><body><iframe src='/next'></iframe></body></html>", 1);
            fake.Add(new Uri("https://budget.test/next"), "text/html",
                "<html><body><p>next</p></body></html>");

            var options = new DiscoveryOptions { MaxRequests = 2, MaxIframeDepth = 5 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == "https://budget.test/next"),
                "Redirect-хоп не выполняется, когда свободных слотов нет.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Пропуск redirect-хопа должен фиксироваться предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_RedirectResultIsNotUsedWhenHopIsBlocked()
        {
            var root = new Uri("https://budget.test/");
            var go = new Uri("https://budget.test/go");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><body><iframe src='/go'></iframe></body></html>");
            // Итоговая страница редиректа содержит поток, но хоп заблокирован бюджетом:
            // результат не должен использоваться как полноценный документ.
            fake.Add(go, new Uri("https://budget.test/final"), "text/html",
                "<html><body><article data-station-name='Redirected'>" +
                "<audio src='https://cdn.test/redirected.mp3'></audio></article></body></html>", 1);

            var options = new DiscoveryOptions { MaxRequests = 2, MaxIframeDepth = 5 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(0, result.Session.Candidates.Count,
                "Документ незавершённого редиректа не используется: кандидаты не появляются.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("лимит количества страниц и плейлистов")));
        }

        [TestMethod]
        public async Task Engine_RedirectToAnotherOriginStillBlocked()
        {
            var root = new Uri("https://budget.test/");
            var api = new Uri("https://budget.test/api/data.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            // Редирект API на чужой origin (redirect-хоп оплачен в бюджете, но результат
            // по-прежнему блокируется проверкой итогового адреса).
            fake.Add(api, new Uri("https://evil.test/steal"), "application/json",
                "{\"stream\":\"https://evil.test/live.mp3\"}", 1);

            var options = new DiscoveryOptions { MaxRequests = 10 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(0, result.Session.Candidates.Count,
                "Redirect на другой origin по-прежнему блокируется.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("редирект на другой origin")),
                "Блокировка чужого origin фиксируется предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == api.AbsoluteUri));
        }

        [TestMethod]
        public async Task Engine_RedirectHopsShareBudgetWithOtherDiscoveryStages()
        {
            var root = new Uri("https://budget.test/");
            var go = new Uri("https://budget.test/go");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><body><iframe src='/go'></iframe></body></html>");
            // 1: стартовая; 2: /go hop0; 3: redirect-хоп. Больше слотов нет.
            fake.Add(go, new Uri("https://budget.test/final"), "text/html",
                "<html><body><p>redirected</p></body></html>", 1);

            var options = new DiscoveryOptions { MaxRequests = 3, MaxIframeDepth = 5 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/robots.txt", StringComparison.Ordinal)),
                "robots.txt не может получить слот: redirect-хопы делят общий бюджет со всеми этапами.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/sitemap.xml", StringComparison.Ordinal)),
                "sitemap.xml тоже блокируется общим бюджетом.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("лимит количества страниц и плейлистов")));
        }
    }
}
