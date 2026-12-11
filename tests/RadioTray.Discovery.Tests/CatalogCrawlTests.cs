using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class CatalogCrawlTests
    {
        [TestMethod]
        public async Task Engine_FollowsCatalogLinksAndFindsStreamOnStationPage()
        {
            var root = new Uri("https://catalog.test/");
            var station = new Uri("https://catalog.test/radio/europa-plus");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<a href='/genre/chill'>Chill</a>" +
                "<a href='https://other.test/page'>External</a>" +
                "<a href='/radio/europa-plus'>Европа Плюс</a>" +
                "</body></html>");
            fake.Add(station, "text/html",
                "<html><head><title>Европа Плюс</title></head><body>" +
                "<article data-station-name='Европа Плюс'>" +
                "<audio src='https://hls-01-regions.emgsound.ru/11_msk/playlist.m3u8'></audio>" +
                "</article></body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            var stream = result.Session.Candidates[0].Streams[0];
            Assert.AreEqual("https://hls-01-regions.emgsound.ru/11_msk/playlist.m3u8", stream.Url);
            Assert.AreEqual(StreamFormat.HLS, stream.Format);
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == station.AbsoluteUri),
                "Страница станции из ссылки каталога должна быть запрошена.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.Contains("/genre/chill")),
                "Раздел жанров не должен обходиться.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.Contains("other.test")),
                "Внешние ссылки не должны обходиться.");
        }

        [TestMethod]
        public async Task Engine_CatalogCrawlRespectsPageLimitAndWarns()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<a href='/radio/one'>One</a><a href='/radio/two'>Two</a><a href='/radio/three'>Three</a>" +
                "</body></html>");
            fake.Add(new Uri("https://catalog.test/radio/one"), "text/html",
                "<html><body><article data-station-name='One'>" +
                "<audio src='https://cdn.test/one.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/two"), "text/html",
                "<html><body><p>нет потоков</p></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/three"), "text/html",
                "<html><body><p>нет потоков</p></body></html>");

            var options = new DiscoveryOptions { MaxCatalogPages = 1 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("лимит обхода каталога")),
                "Должно быть предупреждение о лимите страниц каталога. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_CatalogCrawlHandlesCyclesAndDuplicates()
        {
            var root = new Uri("https://catalog.test/");
            var one = new Uri("https://catalog.test/radio/one");
            var two = new Uri("https://catalog.test/radio/two");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body><a href='/radio/one'>One</a></body></html>");
            fake.Add(one, "text/html",
                "<html><body><a href='/radio/one'>цикл</a><a href='/'>на главную</a>" +
                "<a href='/radio/two'>Two</a></body></html>");
            fake.Add(two, "text/html",
                "<html><body><article data-station-name='Two'>" +
                "<audio src='https://cdn.test/two.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://catalog.test/sitemap.xml"), "application/xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<url><loc>https://catalog.test/genre/chill</loc></url>" +
                "</urlset>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual(1, fake.RequestedUris.Count(uri => uri == one.AbsoluteUri),
                "Страница с циклической ссылкой должна запрашиваться только один раз.");
            Assert.AreEqual(1, fake.RequestedUris.Count(uri => uri == two.AbsoluteUri));
            Assert.AreEqual(DiscoverySessionStatus.Completed, result.Session.Status,
                "Циклические ссылки не должны приводить к ошибке анализа.");
        }

        [TestMethod]
        public async Task Engine_CatalogCrawlResolvesRelativeLinks()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<a href='radio/nashe'>Наше радио</a></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/nashe"), "text/html",
                "<html><body><article data-station-name='Наше радио'>" +
                "<audio src='https://cdn.test/nashe.mp3'></audio></article></body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.IsTrue(fake.RequestedUris.Any(uri =>
                uri == "https://catalog.test/radio/nashe"));
        }

        [TestMethod]
        public async Task Engine_CatalogCrawlSkipsExcludedSections()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<a href='/genre/chill'>Chill</a>" +
                "<a href='/artist/someone'>Artist</a>" +
                "<a href='/tag/hits'>Hits</a>" +
                "</body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.Contains("/genre/")),
                "Раздел жанров не должен обходиться.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.Contains("/artist/")),
                "Раздел авторов не должен обходиться.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.Contains("/tag/")),
                "Раздел тегов не должен обходиться.");
            Assert.AreEqual(0, result.Session.Candidates.Count);
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("Не удалось обнаружить ни одной станции")),
                "Должна быть понятная диагностика при отсутствии станций.");
        }

        [TestMethod]
        public async Task Engine_CatalogCrawlStaysOnSameOrigin()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<a href='https://other.test/radio'>Other</a></body></html>");
            fake.Add(new Uri("https://other.test/radio"), "text/html",
                "<html><body><article data-station-name='Foreign'>" +
                "<audio src='https://other.test/stream.mp3'></audio></article></body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.Contains("other.test")),
                "Обход не должен переходить на чужие домены.");
            Assert.AreEqual(0, result.Session.Candidates.Count);
        }

        [TestMethod]
        public async Task Engine_CancelledTokenReturnsCancelledStatus()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><head><title>Catalog</title></head><body></body></html>");

            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                var result = await new RadioDiscoveryEngine(fake)
                    .DiscoverAsync(root.AbsoluteUri, cancellation.Token);

                Assert.AreEqual(DiscoverySessionStatus.Cancelled, result.Session.Status);
                Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("Анализ отменён")));
            }
        }

        [TestMethod]
        public async Task Engine_CatalogSitemapCrawlFindsStationStream()
        {
            var root = new Uri("https://catalog.test/");
            var station = new Uri("https://catalog.test/radio/europa-plus-r363");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>The-Radio стиль каталога</title></head><body>" +
                "<p>Страница без прямых ссылок на потоки.</p></body></html>");
            fake.Add(new Uri("https://catalog.test/robots.txt"), "text/plain",
                "User-agent: *\nSitemap: https://catalog.test/sitemap.xml\n");
            fake.Add(new Uri("https://catalog.test/sitemap.xml"), "application/xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<url><loc>https://catalog.test/genre/chill</loc></url>" +
                "<url><loc>https://catalog.test/radio/europa-plus-r363</loc></url>" +
                "</urlset>");
            fake.Add(station, "text/html",
                "<html><head><title>Европа Плюс</title></head><body>" +
                "<article data-station-name='Европа Плюс'>" +
                "<audio src='https://hls-01-regions.emgsound.ru/11_msk/playlist.m3u8'></audio>" +
                "</article></body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual("Европа Плюс", result.Session.Candidates[0].Name);
            Assert.AreEqual("https://hls-01-regions.emgsound.ru/11_msk/playlist.m3u8",
                result.Session.Candidates[0].Streams[0].Url);
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == station.AbsoluteUri),
                "Страница станции из sitemap должна быть запрошена.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.Contains("/genre/chill")),
                "Служебные разделы из sitemap не должны обходиться.");
        }

        [TestMethod]
        public async Task Engine_SitemapUrlLimitWarns()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body></body></html>");
            fake.Add(new Uri("https://catalog.test/sitemap.xml"), "application/xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<url><loc>https://catalog.test/radio/one</loc></url>" +
                "<url><loc>https://catalog.test/radio/two</loc></url>" +
                "</urlset>");
            fake.Add(new Uri("https://catalog.test/radio/one"), "text/html",
                "<html><body><article data-station-name='One'>" +
                "<audio src='https://cdn.test/one.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/two"), "text/html",
                "<html><body><article data-station-name='Two'>" +
                "<audio src='https://cdn.test/two.mp3'></audio></article></body></html>");

            var options = new DiscoveryOptions { MaxSitemapUrls = 1 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("лимит URL из sitemap")),
                "Должно быть предупреждение о лимите URL sitemap. Предупреждения: " +
                string.Join(" | ", result.Warnings));
            Assert.AreEqual(1, result.Session.Candidates.Count,
                "Обрабатывается только первый URL в пределах лимита.");
        }

        [TestMethod]
        public async Task Engine_NoCandidatesProducesClearDiagnostics()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Empty</title></head><body><p>ничего нет</p></body></html>");
            fake.Add(new Uri("https://catalog.test/sitemap.xml"), "application/xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\"></urlset>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(0, result.Session.Candidates.Count);
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("не удалось обнаружить поток")),
                "Нужно предупреждение о странице без потока. Предупреждения: " +
                string.Join(" | ", result.Warnings));
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("Не удалось обнаружить ни одной станции")),
                "Нужна итоговая диагностика отсутствия станций.");
        }

        [TestMethod]
        public async Task Engine_ExpandsCatalogWhenStartPageAlreadyHasStream()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<article data-station-name='Main'>" +
                "<audio src='https://cdn.test/main.mp3'></audio></article>" +
                "<a href='/radio/one'>One</a>" +
                "<a href='/radio/two'>Two</a>" +
                "</body></html>");
            fake.Add(new Uri("https://catalog.test/radio/one"), "text/html",
                "<html><body><article data-station-name='One'>" +
                "<audio src='https://cdn.test/one.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/two"), "text/html",
                "<html><body><article data-station-name='Two'>" +
                "<audio src='https://cdn.test/two.mp3'></audio></article></body></html>");
            // Sitemap обходится и при частичных результатах; URL те же — дедупликация без warning.
            fake.Add(new Uri("https://catalog.test/robots.txt"), "text/plain",
                "User-agent: *\nSitemap: https://catalog.test/sitemap.xml\n");
            fake.Add(new Uri("https://catalog.test/sitemap.xml"), "application/xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<url><loc>https://catalog.test/radio/one</loc></url>" +
                "<url><loc>https://catalog.test/radio/two</loc></url>" +
                "</urlset>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(3, result.Session.Candidates.Count,
                "Нужны все три результата: поток со стартовой страницы и две дочерние станции. " +
                "Найдено: " + string.Join(", ", result.Session.Candidates.Select(item => item.Name)));
            Assert.IsTrue(result.Session.Candidates.Any(item =>
                    item.Streams.Any(stream => stream.Url == "https://cdn.test/main.mp3")),
                "Поток стартовой страницы должен сохраниться.");
            Assert.IsTrue(fake.RequestedUris.Any(uri =>
                    uri == "https://catalog.test/radio/one"),
                "Дочерняя страница должна быть обойдена при наличии потока на стартовой.");
            Assert.IsTrue(fake.RequestedUris.Any(uri =>
                    uri == "https://catalog.test/radio/two"));
            Assert.AreEqual(DiscoverySessionStatus.Completed, result.Session.Status,
                "Частичные результаты не должны превращаться в предупреждения. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_RepeatedCatalogLinksDoNotCreateDuplicateRequests()
        {
            var root = new Uri("https://catalog.test/");
            var station = new Uri("https://catalog.test/radio/x");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<article data-station-name='Main'>" +
                "<audio src='https://cdn.test/main.mp3'></audio></article>" +
                "<a href='/radio/x'>X</a>" +
                "<a href='/radio/x'>X повторно</a>" +
                "</body></html>");
            fake.Add(station, "text/html",
                "<html><body><article data-station-name='X'>" +
                "<audio src='https://cdn.test/x.mp3'></audio></article></body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count,
                "Найдены две станции без дубликатов.");
            Assert.AreEqual(1, fake.RequestedUris.Count(uri => uri == station.AbsoluteUri),
                "Повторная ссылка на ту же страницу не создаёт повторного запроса.");
            Assert.AreEqual(fake.RequestedUris.Count, fake.RequestedUris.Distinct().Count(),
                "Никакой URL не запрашивается повторно (robots/sitemap не задваиваются). Запрошено: " +
                string.Join(", ", fake.RequestedUris));
        }

        [TestMethod]
        public async Task Engine_CatalogPageLimitStillAppliesWithPartialResults()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<article data-station-name='Main'>" +
                "<audio src='https://cdn.test/main.mp3'></audio></article>" +
                "<a href='/radio/a'>A</a><a href='/radio/b'>B</a><a href='/radio/c'>C</a>" +
                "</body></html>");
            fake.Add(new Uri("https://catalog.test/radio/a"), "text/html",
                "<html><body><article data-station-name='A'>" +
                "<audio src='https://cdn.test/a.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/b"), "text/html",
                "<html><body><article data-station-name='B'>" +
                "<audio src='https://cdn.test/b.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/c"), "text/html",
                "<html><body><article data-station-name='C'>" +
                "<audio src='https://cdn.test/c.mp3'></audio></article></body></html>");

            var options = new DiscoveryOptions { MaxCatalogPages = 1 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count,
                "Стартовая станция и только первая страница в пределах лимита.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит обхода каталога")),
                "Лимит страниц каталога должен фиксироваться предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/b", StringComparison.Ordinal)),
                "Страницы за пределами лимита не запрашиваются.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/c", StringComparison.Ordinal)));
        }

        [TestMethod]
        public async Task Engine_StationPageWithStreamAndLinksContinuesCrawl()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<a href='/radio/a'>A</a></body></html>");
            // Страница A содержит и поток, и ссылку на следующую станцию:
            // поведение определено — и поток сохраняется, и ссылка продолжает обход.
            fake.Add(new Uri("https://catalog.test/radio/a"), "text/html",
                "<html><body><article data-station-name='A'>" +
                "<audio src='https://cdn.test/a.mp3'></audio></article>" +
                "<a href='/radio/b'>B</a></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/b"), "text/html",
                "<html><body><article data-station-name='B'>" +
                "<audio src='https://cdn.test/b.mp3'></audio></article></body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count,
                "Найдены обе станции: поток страницы A сохранён, ссылка с A продолжила обход.");
            Assert.IsTrue(fake.RequestedUris.Any(uri =>
                    uri == "https://catalog.test/radio/b"),
                "Страница B должна быть запрошена со страницы A, содержащей поток.");
        }

        [TestMethod]
        public async Task Engine_SitemapFindsStationsWhenStartPageHasStream()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<article data-station-name='Main'>" +
                "<audio src='https://cdn.test/main.mp3'></audio></article>" +
                "</body></html>");
            fake.Add(new Uri("https://catalog.test/robots.txt"), "text/plain",
                "User-agent: *\nSitemap: https://catalog.test/sitemap.xml\n");
            fake.Add(new Uri("https://catalog.test/sitemap.xml"), "application/xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<url><loc>https://catalog.test/radio/one</loc></url>" +
                "<url><loc>https://catalog.test/radio/two</loc></url>" +
                "</urlset>");
            fake.Add(new Uri("https://catalog.test/radio/one"), "text/html",
                "<html><body><article data-station-name='One'>" +
                "<audio src='https://cdn.test/one.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/two"), "text/html",
                "<html><body><article data-station-name='Two'>" +
                "<audio src='https://cdn.test/two.mp3'></audio></article></body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(3, result.Session.Candidates.Count,
                "Стартовый поток и две станции из sitemap должны быть найдены все три. Найдено: " +
                string.Join(", ", result.Session.Candidates.Select(item => item.Name)));
            Assert.IsTrue(fake.RequestedUris.Any(uri =>
                    uri == "https://catalog.test/radio/one"),
                "Страница станции из sitemap запрашивается при частичных результатах.");
            Assert.IsTrue(fake.RequestedUris.Any(uri =>
                    uri == "https://catalog.test/radio/two"));
        }

        [TestMethod]
        public async Task Engine_SitemapUnavailableKeepsPartialResultWithoutError()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<article data-station-name='Main'>" +
                "<audio src='https://cdn.test/main.mp3'></audio></article>" +
                "</body></html>");
            // robots.txt и sitemap.xml недоступны (фикстур нет).

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count,
                "Найденный на стартовой странице поток сохраняется.");
            Assert.AreNotEqual(DiscoverySessionStatus.Failed, result.Session.Status,
                "Недоступный sitemap не должен завершать анализ ошибкой. Статус: " +
                result.Session.Status + "; предупреждения: " + string.Join(" | ", result.Warnings));
            Assert.AreNotEqual(DiscoverySessionStatus.Cancelled, result.Session.Status);
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("Не удалось получить Sitemap")),
                "Недоступный sitemap фиксируется предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_SitemapUrlLimitStillAppliesWithPartialResults()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<article data-station-name='Main'>" +
                "<audio src='https://cdn.test/main.mp3'></audio></article>" +
                "</body></html>");
            fake.Add(new Uri("https://catalog.test/robots.txt"), "text/plain",
                "User-agent: *\nSitemap: https://catalog.test/sitemap.xml\n");
            fake.Add(new Uri("https://catalog.test/sitemap.xml"), "application/xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<url><loc>https://catalog.test/radio/one</loc></url>" +
                "<url><loc>https://catalog.test/radio/two</loc></url>" +
                "</urlset>");
            fake.Add(new Uri("https://catalog.test/radio/one"), "text/html",
                "<html><body><article data-station-name='One'>" +
                "<audio src='https://cdn.test/one.mp3'></audio></article></body></html>");
            fake.Add(new Uri("https://catalog.test/radio/two"), "text/html",
                "<html><body><article data-station-name='Two'>" +
                "<audio src='https://cdn.test/two.mp3'></audio></article></body></html>");

            var options = new DiscoveryOptions { MaxSitemapUrls = 1 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит URL из sitemap")),
                "Лимит sitemap действует и при частичных результатах. Предупреждения: " +
                string.Join(" | ", result.Warnings));
            Assert.AreEqual(2, result.Session.Candidates.Count,
                "Стартовый поток и только первый URL sitemap в пределах лимита.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/radio/two", StringComparison.Ordinal)),
                "Второй URL sitemap за пределами лимита не запрашивается.");
        }

        [TestMethod]
        public async Task Engine_SitemapStationUrlIsNotRequestedTwice()
        {
            var root = new Uri("https://catalog.test/");
            var station = new Uri("https://catalog.test/radio/x");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Catalog</title></head><body>" +
                "<article data-station-name='Main'>" +
                "<audio src='https://cdn.test/main.mp3'></audio></article>" +
                "<a href='/radio/x'>X</a></body></html>");
            fake.Add(new Uri("https://catalog.test/robots.txt"), "text/plain",
                "User-agent: *\nSitemap: https://catalog.test/sitemap.xml\n");
            fake.Add(new Uri("https://catalog.test/sitemap.xml"), "application/xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<url><loc>https://catalog.test/radio/x</loc></url>" +
                "</urlset>");
            fake.Add(station, "text/html",
                "<html><body><article data-station-name='X'>" +
                "<audio src='https://cdn.test/x.mp3'></audio></article></body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count);
            Assert.AreEqual(1, fake.RequestedUris.Count(uri => uri == station.AbsoluteUri),
                "Страница, указанная и в ссылке, и в sitemap, запрашивается только один раз.");
            Assert.AreEqual(fake.RequestedUris.Count, fake.RequestedUris.Distinct().Count(),
                "Нет повторных сетевых ходов. Запрошено: " + string.Join(", ", fake.RequestedUris));
        }
    }
}
