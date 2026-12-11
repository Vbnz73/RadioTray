using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class JsonApiDiscoveryTests
    {
        [TestMethod]
        public async Task Engine_FetchesSameOriginJsonApiAndExtractsStreams()
        {
            var root = new Uri("https://catalog.test/");
            var api = new Uri("https://catalog.test/api/stations.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/stations.json');</script>" +
                "</body></html>");
            fake.Add(api, "application/json",
                "{\"stations\":[" +
                "{\"name\":\"Европа Плюс\",\"stream\":\"https://hls-01-regions.emgsound.ru/11_msk/playlist.m3u8\"}," +
                "{\"name\":\"Ретро ФМ\",\"streamUrl\":\"https://cdn.test/retro/playlist.m3u8\"}" +
                "]}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count);
            Assert.AreEqual("Европа Плюс", result.Session.Candidates[0].Name);
            Assert.AreEqual("https://hls-01-regions.emgsound.ru/11_msk/playlist.m3u8",
                result.Session.Candidates[0].Streams[0].Url);
            Assert.AreEqual(DiscoveryMethod.SiteAdapter, result.Session.Candidates[0].Streams[0].Method);
            Assert.AreEqual("Ретро ФМ", result.Session.Candidates[1].Name);
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == api.AbsoluteUri),
                "Обнаруженный same-origin GET-эндпоинт должен быть запрошен.");
        }

        [TestMethod]
        public async Task Engine_JsonApiWithoutStreamFieldsYieldsNoCandidates()
        {
            var root = new Uri("https://catalog.test/");
            var api = new Uri("https://catalog.test/api/config.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/config.json');</script>" +
                "</body></html>");
            fake.Add(api, "application/json",
                "{\"theme\":\"dark\",\"site\":\"https://catalog.test/about\"}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == api.AbsoluteUri),
                "Запрос к API выполняется, но кандидатов не появляется.");
            Assert.AreEqual(0, result.Session.Candidates.Count,
                "JSON без потоковых полей не должен давать ложных кандидатов.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("Не удалось обнаружить ни одной станции")));
        }

        [TestMethod]
        public async Task Engine_SkipsExternalApiEndpointWithWarning()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('https://api.other.test/data.json');</script>" +
                "</body></html>");
            fake.Add(new Uri("https://api.other.test/data.json"), "application/json",
                "{\"stream\":\"https://api.other.test/live.mp3\"}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.Contains("api.other.test")),
                "API чужого origin не должен запрашиваться без отдельного адаптера.");
            Assert.AreEqual(0, result.Session.Candidates.Count);
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("API пропущен по соображениям безопасности")),
                "Пропуск внешнего API должен сопровождаться предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_SkipsApiRedirectToAnotherOriginWithWarning()
        {
            var root = new Uri("https://catalog.test/");
            var api = new Uri("https://catalog.test/api/go.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/go.json');</script>" +
                "</body></html>");
            fake.Add(api, new Uri("https://evil.test/steal"), "application/json",
                "{\"stream\":\"https://evil.test/live.mp3\"}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(0, result.Session.Candidates.Count,
                "Ответ редиректа на чужой origin не должен использоваться.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("редирект на другой origin")),
                "Редирект на чужой origin должен фиксироваться в предупреждении. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_SkipsComputedApiEndpointWithWarning()
        {
            var root = new Uri("https://catalog.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch(`/api/${stationId}/stream.json`);</script>" +
                "</body></html>");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.Contains("/api/")),
                "Вызов с вычисляемым адресом не должен приводить к запросу.");
            Assert.IsTrue(result.Warnings.Any(warning =>
                warning.Contains("вычисляемым адресом")),
                "Небезопасный API-вызов должен фиксироваться в предупреждении. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public void JsonApiResolver_FindsOnlyLiteralGetEndpoints()
        {
            var text = "fetch('/api/a.json'); " +
                "jQuery.getJSON(\"/api/b.json\"); " +
                "axios.get('/api/c.json'); " +
                "fetch(` /api/${id}/d.json `); " +
                "const x = fetch(someVariable);";

            var warnings = new System.Collections.Generic.List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(text, new Uri("https://catalog.test/"), warnings);

            Assert.AreEqual(3, endpoints.Count,
                "Должны найтись только строковые литералы. Найдено: " +
                string.Join(", ", endpoints.Select(uri => uri.AbsoluteUri)));
            Assert.IsTrue(warnings.Any(warning => warning.Contains("вычисляемым адресом")));
        }
    }
}
