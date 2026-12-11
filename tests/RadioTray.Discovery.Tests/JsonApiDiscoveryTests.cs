using System;
using System.Collections.Generic;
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

        // --- RT-DISCOVERY-001-R4: группировка потоков одной станции из JSON API ---

        [TestMethod]
        public async Task JsonApi_GroupsStreamQualitiesOfOneStation()
        {
            var root = new Uri("https://catalog.test/");
            var api = new Uri("https://catalog.test/api/stations.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/stations.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"stations\":[{\"id\":1,\"name\":\"FM One\",\"streams\":[" +
                "{\"quality\":\"128 kbps\",\"url\":\"https://cdn.test/one128.mp3\"}," +
                "{\"quality\":\"160 kbps\",\"url\":\"https://cdn.test/one160.mp3\"}]}]}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count,
                "Два качества одной станции должны сгруппироваться в один кандидат.");
            var station = result.Session.Candidates[0];
            Assert.AreEqual("FM One", station.Name);
            Assert.AreEqual(2, station.Streams.Count);
            Assert.AreEqual("https://cdn.test/one128.mp3", station.Streams[0].Url);
            Assert.AreEqual("128 kbps", station.Streams[0].Label);
            Assert.AreEqual("https://cdn.test/one160.mp3", station.Streams[1].Url);
            Assert.AreEqual("160 kbps", station.Streams[1].Label);
        }

        [TestMethod]
        public async Task JsonApi_GroupsDifferentFormatsOfOneStation()
        {
            var root = new Uri("https://catalog.test/");
            var api = new Uri("https://catalog.test/api/config.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/config.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"id\":7,\"name\":\"Mixed\"," +
                "\"stream\":\"https://cdn.test/mix.mp3\"," +
                "\"hls\":\"https://cdn.test/mix.m3u8\"}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count,
                "MP3 и HLS одной станции — один кандидат.");
            var station = result.Session.Candidates[0];
            Assert.AreEqual(2, station.Streams.Count);
            Assert.IsTrue(station.Streams.Any(stream =>
                    stream.Url == "https://cdn.test/mix.mp3" && stream.Format == StreamFormat.DirectAudio));
            Assert.IsTrue(station.Streams.Any(stream =>
                    stream.Url == "https://cdn.test/mix.m3u8" && stream.Format == StreamFormat.HLS));
        }

        [TestMethod]
        public async Task JsonApi_KeepsDifferentStationIdsSeparate()
        {
            var root = new Uri("https://catalog.test/");
            var api = new Uri("https://catalog.test/api/stations.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/stations.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"stations\":[" +
                "{\"id\":1,\"name\":\"Alpha\",\"stream\":\"https://cdn.test/a.mp3\"}," +
                "{\"id\":2,\"name\":\"Beta\",\"stream\":\"https://cdn.test/b.mp3\"}]}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count,
                "Станции с разными идентификаторами не объединяются.");
            Assert.AreEqual("Alpha", result.Session.Candidates[0].Name);
            Assert.AreEqual("Beta", result.Session.Candidates[1].Name);
        }

        [TestMethod]
        public async Task JsonApi_DoesNotMergeStationsWithSameName()
        {
            var root = new Uri("https://catalog.test/");
            var api = new Uri("https://catalog.test/api/stations.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/stations.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"stations\":[" +
                "{\"id\":1,\"name\":\"Same\",\"stream\":\"https://cdn.test/s1.mp3\"}," +
                "{\"id\":2,\"name\":\"Same\",\"stream\":\"https://cdn.test/s2.mp3\"}]}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count,
                "Разные станции с одинаковыми названиями не объединяются.");
            Assert.IsTrue(result.Session.Candidates.All(item => item.Name == "Same"));
            Assert.AreNotEqual(result.Session.Candidates[0].Streams[0].Url,
                result.Session.Candidates[1].Streams[0].Url);

            // Тот же принцип без идентификаторов: отдельные объекты — отдельные станции.
            var api2 = new Uri("https://catalog.test/api/list.json");
            fake.Add(new Uri("https://catalog.test/second"), "text/html",
                "<html><body><script>fetch('/api/list.json');</script></body></html>");
            fake.Add(api2, "application/json",
                "{\"list\":[" +
                "{\"name\":\"Same\",\"stream\":\"https://cdn.test/t1.mp3\"}," +
                "{\"name\":\"Same\",\"stream\":\"https://cdn.test/t2.mp3\"}]}");

            var result2 = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(new Uri("https://catalog.test/second").AbsoluteUri,
                    CancellationToken.None);

            Assert.AreEqual(2, result2.Session.Candidates.Count,
                "Станции без id с одинаковыми названиями не объединяются.");
            Assert.IsTrue(result2.Session.Candidates.All(item => item.Name == "Same"));
        }

        [TestMethod]
        public async Task JsonApi_DeduplicatesSameUrlWithinStation()
        {
            var root = new Uri("https://catalog.test/");
            var api = new Uri("https://catalog.test/api/station.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/station.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"name\":\"Dup\"," +
                "\"stream\":\"https://cdn.test/x.mp3\"," +
                "\"streamAlt\":\"https://CDN.test/x.mp3\"," +
                "\"also\":\"https://cdn.test/x.mp3\"}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual(1, result.Session.Candidates[0].Streams.Count,
                "Повторяющиеся URL внутри одной станции дедуплицируются.");
            Assert.AreEqual("https://cdn.test/x.mp3", result.Session.Candidates[0].Streams[0].Url);
        }

        [TestMethod]
        public async Task JsonApi_HandlesJsonWithoutStationIdentifiers()
        {
            var root = new Uri("https://catalog.test/");
            var api = new Uri("https://catalog.test/api/streams.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/streams.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"stream1\":\"https://cdn.test/p1.mp3\"," +
                "\"stream2\":\"https://cdn.test/p2.mp3\"}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count,
                "JSON без идентификаторов станции: потоки объединяются в группу корня.");
            Assert.AreEqual("catalog.test", result.Session.Candidates[0].Name);
            Assert.AreEqual(2, result.Session.Candidates[0].Streams.Count);
        }

        // --- RT-DISCOVERY-001-R5: проверка HTTP-метода для обнаруживаемых API ---

        [TestMethod]
        public void FindEndpoints_FetchWithoutOptionsIsAllowed()
        {
            var warnings = new System.Collections.Generic.List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/stations');", new Uri("https://catalog.test/"), warnings);

            Assert.AreEqual(1, endpoints.Count);
            Assert.AreEqual("https://catalog.test/api/stations", endpoints[0].AbsoluteUri);
            Assert.AreEqual(0, warnings.Count);
        }

        [TestMethod]
        public void FindEndpoints_FetchWithExplicitGetIsAllowed()
        {
            var warnings = new System.Collections.Generic.List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/stations', { method: 'GET' });",
                new Uri("https://catalog.test/"), warnings);

            Assert.AreEqual(1, endpoints.Count,
                "Явный GET разрешён. Найдено: " +
                string.Join(", ", endpoints.Select(uri => uri.AbsoluteUri)));
            Assert.IsFalse(warnings.Any(warning => warning.Contains("метод")),
                "Предупреждений о методе быть не должно.");
        }

        [TestMethod]
        public void FindEndpoints_FetchWithPostIsSkipped()
        {
            var warnings = new System.Collections.Generic.List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/stations', { method: 'POST' });",
                new Uri("https://catalog.test/"), warnings);

            Assert.AreEqual(0, endpoints.Count,
                "POST-вызов не должен считаться подтверждённым GET-эндпоинтом.");
            Assert.IsTrue(warnings.Any(warning => warning.Contains("с методом POST")),
                "Пропуск POST должен фиксироваться предупреждением. Предупреждения: " +
                string.Join(" | ", warnings));
        }

        [TestMethod]
        public void FindEndpoints_FetchWithPutIsSkipped()
        {
            var warnings = new System.Collections.Generic.List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/stations', { method: 'PUT' });",
                new Uri("https://catalog.test/"), warnings);

            Assert.AreEqual(0, endpoints.Count);
            Assert.IsTrue(warnings.Any(warning => warning.Contains("с методом PUT")));
        }

        [TestMethod]
        public void FindEndpoints_FetchWithDynamicMethodIsSkipped()
        {
            var warnings = new System.Collections.Generic.List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/stations', { method: someMethod });",
                new Uri("https://catalog.test/"), warnings);

            Assert.AreEqual(0, endpoints.Count,
                "Вычисляемый метод запроса нельзя определить безопасно.");
            Assert.IsTrue(warnings.Any(warning => warning.Contains("вычисляемым методом")),
                "Динамический метод должен фиксироваться предупреждением. Предупреждения: " +
                string.Join(" | ", warnings));
        }

        [TestMethod]
        public void FindEndpoints_GetJsonIsSupported()
        {
            var warnings = new System.Collections.Generic.List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "jQuery.getJSON('/api/stations');", new Uri("https://catalog.test/"), warnings);

            Assert.AreEqual(1, endpoints.Count);
            Assert.AreEqual("https://catalog.test/api/stations", endpoints[0].AbsoluteUri);
        }

        [TestMethod]
        public void FindEndpoints_AxiosGetIsSupported()
        {
            var warnings = new System.Collections.Generic.List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "axios.get('/api/stations');", new Uri("https://catalog.test/"), warnings);

            Assert.AreEqual(1, endpoints.Count);
            Assert.AreEqual("https://catalog.test/api/stations", endpoints[0].AbsoluteUri);
        }

        [TestMethod]
        public void FindEndpoints_PostDoesNotBlockOtherGetEndpoints()
        {
            var warnings = new System.Collections.Generic.List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/save', { method: 'POST' }); fetch('/api/list');",
                new Uri("https://catalog.test/"), warnings);

            Assert.AreEqual(1, endpoints.Count,
                "POST-вызов не должен блокировать обнаружение других GET-эндпоинтов. Найдено: " +
                string.Join(", ", endpoints.Select(uri => uri.AbsoluteUri)));
            Assert.AreEqual("https://catalog.test/api/list", endpoints[0].AbsoluteUri);
            Assert.IsTrue(warnings.Any(warning => warning.Contains("с методом POST")));
        }

        [TestMethod]
        public async Task Engine_PostFetchIsSkippedButGetFetchWorks()
        {
            var root = new Uri("https://catalog.test/");
            var getApi = new Uri("https://catalog.test/api/list");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/save', { method: 'POST' });</script>" +
                "<script>fetch('/api/list');</script></body></html>");
            fake.Add(getApi, "application/json",
                "{\"name\":\"Station\",\"stream\":\"https://cdn.test/live.mp3\"}");
            fake.Add(new Uri("https://catalog.test/api/save"), "application/json",
                "{\"ok\":true}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == getApi.AbsoluteUri),
                "GET-эндпоинт должен быть запрошен.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/api/save", StringComparison.Ordinal)),
                "POST-эндпоинт не должен запрашиваться через наш GET-клиент.");
            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("с методом POST")),
                "Пропуск POST должен фиксироваться предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        // R9: объекты станций и объекты потоков различаются.

        [TestMethod]
        public async Task JsonApi_StreamObjectsWithOwnIdsAndNamesStayInOneStation()
        {
            var root = new Uri("https://json.test/");
            var api = new Uri("https://json.test/api/data.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"stations\":[{\"id\":1,\"name\":\"Radio One\",\"streams\":[" +
                "{\"id\":101,\"name\":\"128 kbps\",\"url\":\"http://one.example/live.mp3\"}," +
                "{\"id\":102,\"name\":\"160 kbps\",\"url\":\"https://one.example/high.mp3\"}]}]}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count,
                "Вложенные потоки со своими id/name не должны раскалывать станцию. " +
                "Найдено: " + string.Join(", ", result.Session.Candidates.Select(item => item.Name)));
            var station = result.Session.Candidates[0];
            Assert.AreEqual("Radio One", station.Name, "Станция сохраняет своё название.");
            Assert.AreEqual(2, station.Streams.Count, "Оба потока принадлежат станции.");
            Assert.IsTrue(station.Streams.Any(stream =>
                    stream.Url == "http://one.example/live.mp3" && stream.Label == "128 kbps"),
                "name вложенного потока становится меткой качества. Потоки: " +
                string.Join(", ", station.Streams.Select(stream => stream.Url + " [" + stream.Label + "]")));
            Assert.IsTrue(station.Streams.Any(stream =>
                    stream.Url == "https://one.example/high.mp3" && stream.Label == "160 kbps"));
        }

        [TestMethod]
        public async Task JsonApi_DifferentStationIdsWithNestedStreamsRemainSeparate()
        {
            var root = new Uri("https://json.test/");
            var api = new Uri("https://json.test/api/data.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"stations\":[" +
                "{\"id\":1,\"name\":\"Radio One\",\"streams\":[{\"id\":10,\"name\":\"128 kbps\",\"url\":\"http://a.example/1.mp3\"}]}," +
                "{\"id\":2,\"name\":\"Radio Two\",\"streams\":[{\"id\":20,\"name\":\"128 kbps\",\"url\":\"http://b.example/2.mp3\"}]}]}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count,
                "Разные id станций остаются раздельными даже с вложенными потоками. " +
                "Найдено: " + string.Join(", ", result.Session.Candidates.Select(item => item.Name)));
            Assert.IsTrue(result.Session.Candidates.Any(item =>
                item.Name == "Radio One" && item.Streams.Count == 1));
            Assert.IsTrue(result.Session.Candidates.Any(item =>
                item.Name == "Radio Two" && item.Streams.Count == 1));
        }

        [TestMethod]
        public async Task JsonApi_SameNameStationsWithNestedStreamsNotMerged()
        {
            var root = new Uri("https://json.test/");
            var api = new Uri("https://json.test/api/data.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"stations\":[" +
                "{\"name\":\"Same\",\"streams\":[{\"url\":\"http://a.example/1.mp3\"}]}," +
                "{\"name\":\"Same\",\"streams\":[{\"url\":\"http://b.example/2.mp3\"}]}]}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count,
                "Две станции с одинаковым названием и вложенными потоками не сливаются.");
        }

        [TestMethod]
        public async Task JsonApi_MultipleStreamsWithoutIdsGroupUnderStation()
        {
            var root = new Uri("https://json.test/");
            var api = new Uri("https://json.test/api/data.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, "application/json",
                "{\"name\":\"Radio S\",\"streams\":[" +
                "{\"url\":\"http://s.example/1.mp3\"},{\"url\":\"http://s.example/2.mp3\"}]}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count,
                "Станция с потоками без id остаётся одной группой.");
            Assert.AreEqual(2, result.Session.Candidates[0].Streams.Count);
        }

        // R10: spread и неизвестные параметры fetch.

        [TestMethod]
        public void FindEndpoints_FetchWithEmptyOptionsAllowed()
        {
            var warnings = new List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/a', {});", new Uri("https://json.test/app.js"), warnings);

            Assert.AreEqual(1, endpoints.Count, "fetch с пустым объектом options — безопасный GET.");
        }

        [TestMethod]
        public void FindEndpoints_FetchPostPutPatchDeleteAreBlocked()
        {
            var warnings = new List<string>();
            var script =
                "fetch('/api/post', { method: 'POST' });\n" +
                "fetch('/api/put', { method: 'PUT' });\n" +
                "fetch('/api/patch', { method: 'PATCH' });\n" +
                "fetch('/api/delete', { method: 'DELETE' });";
            var endpoints = JsonApiResolver.FindEndpoints(
                script, new Uri("https://json.test/app.js"), warnings);

            Assert.AreEqual(0, endpoints.Count, "POST/PUT/PATCH/DELETE блокируются.");
            Assert.IsTrue(warnings.Any(warning => warning.Contains("с методом POST")),
                "Предупреждения: " + string.Join(" | ", warnings));
            Assert.IsTrue(warnings.Any(warning => warning.Contains("с методом PUT")));
            Assert.IsTrue(warnings.Any(warning => warning.Contains("с методом PATCH")));
            Assert.IsTrue(warnings.Any(warning => warning.Contains("с методом DELETE")));
        }

        [TestMethod]
        public void FindEndpoints_SpreadWithoutMethodIsBlocked()
        {
            var warnings = new List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/a', { ...requestOptions });",
                new Uri("https://json.test/app.js"), warnings);

            Assert.AreEqual(0, endpoints.Count,
                "Spread без явного метода может содержать небезопасные параметры.");
            Assert.IsTrue(warnings.Any(warning => warning.Contains("spread")),
                "Пропуск из-за spread фиксируется предупреждением. Предупреждения: " +
                string.Join(" | ", warnings));
        }

        [TestMethod]
        public void FindEndpoints_SpreadAfterGetIsBlocked()
        {
            var warnings = new List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/a', { method: 'GET', ...requestOptions });",
                new Uri("https://json.test/app.js"), warnings);

            Assert.AreEqual(0, endpoints.Count,
                "Spread после method:'GET' может переопределить метод — не разрешается.");
            Assert.IsTrue(warnings.Any(warning => warning.Contains("spread")),
                "Предупреждения: " + string.Join(" | ", warnings));
        }

        [TestMethod]
        public void FindEndpoints_SpreadBeforeGetIsBlocked()
        {
            var warnings = new List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/a', { ...requestOptions, method: 'GET' });",
                new Uri("https://json.test/app.js"), warnings);

            Assert.AreEqual(0, endpoints.Count,
                "Spread до method:'GET' может добавить небезопасные параметры — не разрешается.");
            Assert.IsTrue(warnings.Any(warning => warning.Contains("spread")),
                "Предупреждения: " + string.Join(" | ", warnings));
        }

        [TestMethod]
        public void FindEndpoints_SafeGetNotBlockedByUnsafeSpreadEndpoint()
        {
            var warnings = new List<string>();
            var script =
                "fetch('/api/safe');\n" +
                "fetch('/api/other', { ...opts });";
            var endpoints = JsonApiResolver.FindEndpoints(
                script, new Uri("https://json.test/app.js"), warnings);

            Assert.AreEqual(1, endpoints.Count,
                "Безопасный GET не блокируется из-за другого небезопасного вызова.");
            Assert.IsTrue(endpoints.Any(endpoint =>
                    endpoint == new Uri("https://json.test/api/safe")),
                "Найденный безопасный эндпоинт: " + string.Join(", ", endpoints));
            Assert.IsTrue(warnings.Any(warning => warning.Contains("spread")),
                "Небезопасный вызов с spread фиксируется предупреждением. Предупреждения: " +
                string.Join(" | ", warnings));
        }

        [TestMethod]
        public async Task Engine_SpreadFetchIsSkippedButSafeFetchWorks()
        {
            var root = new Uri("https://json.test/");
            var safe = new Uri("https://json.test/api/safe.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/safe.json');</script>" +
                "<script>fetch('/api/bad.json', { ...opts });</script></body></html>");
            fake.Add(safe, "application/json",
                "{\"stream\":\"https://cdn.test/live.mp3\"}");

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == safe.AbsoluteUri),
                "Безопасный fetch выполняется.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri.EndsWith("/api/bad.json", StringComparison.Ordinal)),
                "Fetch со spread не выполняется через наш GET-клиент.");
            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("spread")),
                "Пропуск spread-вызова фиксируется предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        // --- RT-DISCOVERY-001-R11: проверка redirect-hop до сетевого обращения ---

        [TestMethod]
        public async Task Engine_SameOriginApiRedirectIsAllowedAndLogged()
        {
            var root = new Uri("https://json.test/");
            var api = new Uri("https://json.test/api/data.json");
            var final = new Uri("https://json.test/api/data2.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, final, "application/json",
                "{\"stream\":\"https://cdn.test/live.mp3\"}", 1);

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count,
                "Same-origin редирект разрешён: поток найден. Предупреждения: " +
                string.Join(" | ", result.Warnings));
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == api.AbsoluteUri));
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == final.AbsoluteUri),
                "Разрешённый hop-запрос присутствует в фактическом списке запросов. Лог: " +
                string.Join(", ", fake.RequestedUris));
            Assert.IsFalse(result.Warnings.Any(warning => warning.Contains("редирект на другой origin")));
        }

        [TestMethod]
        public async Task Engine_CrossOriginApiRedirectBlockedBeforeHttpRequest()
        {
            var root = new Uri("https://json.test/");
            var api = new Uri("https://json.test/api/data.json");
            var evil = new Uri("https://evil.test/steal");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, evil, "application/json",
                "{\"stream\":\"https://evil.test/live.mp3\"}", 1);

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(0, result.Session.Candidates.Count,
                "Чужой origin не используется как результат.");
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == api.AbsoluteUri),
                "Исходный запрос к API выполнен.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == evil.AbsoluteUri),
                "Hop на чужой origin блокируется ДО сетевого обращения: адрес отсутствует " +
                "в фактическом списке запросов. Лог: " + string.Join(", ", fake.RequestedUris));
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("редирект на другой origin")),
                "Блокировка фиксируется предупреждением. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_BlockedCrossOriginDoesNotAffectSafeEndpoint()
        {
            var root = new Uri("https://json.test/");
            var safe = new Uri("https://json.test/api/safe.json");
            var safeFinal = new Uri("https://json.test/api/safe2.json");
            var bad = new Uri("https://json.test/api/bad.json");
            var evil = new Uri("https://evil.test/steal");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/safe.json');</script>" +
                "<script>fetch('/api/bad.json');</script></body></html>");
            fake.Add(safe, safeFinal, "application/json",
                "{\"stream\":\"https://cdn.test/safe.mp3\"}", 1);
            fake.Add(bad, evil, "application/json",
                "{\"stream\":\"https://evil.test/live.mp3\"}", 1);

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count,
                "Безопасный endpoint с same-origin редиректом находит поток, несмотря " +
                "на заблокированный редирект другого endpoint.");
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == safeFinal.AbsoluteUri),
                "Разрешённый hop безопасного endpoint выполняется.");
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == evil.AbsoluteUri),
                "Заблокированный чужой origin отсутствует в фактическом списке запросов. Лог: " +
                string.Join(", ", fake.RequestedUris));
        }

        [TestMethod]
        public async Task Engine_MultipleSameOriginRedirectsWithinBudget()
        {
            var root = new Uri("https://json.test/");
            var api = new Uri("https://json.test/api/data.json");
            var final = new Uri("https://json.test/api/data-final.json");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, final, "application/json",
                "{\"stream\":\"https://cdn.test/live.mp3\"}", 3);

            // 1: стартовая; 2: api; 3-5: три same-origin hop-перехода; 6: robots.txt; 7: sitemap.xml.
            var options = new DiscoveryOptions { MaxRequests = 7 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count,
                "Цепочка из нескольких разрешённых редиректов работает в пределах бюджета. " +
                "Предупреждения: " + string.Join(" | ", result.Warnings));
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == final.AbsoluteUri),
                "Итоговый адрес цепочки присутствует в фактическом списке запросов.");
            Assert.IsFalse(result.Warnings.Any(warning =>
                    warning.Contains("лимит количества страниц и плейлистов")),
                "Бюджет не исчерпан: 5 из 6 слотов. Предупреждения: " +
                string.Join(" | ", result.Warnings));
        }

        [TestMethod]
        public async Task Engine_UserCancellationDuringApiRedirectDoesNotLeakProtectedHop()
        {
            var root = new Uri("https://json.test/");
            var api = new Uri("https://json.test/api/data.json");
            var evil = new Uri("https://evil.test/steal");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, evil, "application/json",
                "{\"stream\":\"https://evil.test/live.mp3\"}", 1);

            using var cancellation = new CancellationTokenSource();
            fake.OnRequest = uri =>
            {
                if (uri == api)
                    cancellation.Cancel();
            };

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, cancellation.Token);

            Assert.AreEqual(DiscoverySessionStatus.Cancelled, result.Session.Status,
                "Пользовательская отмена во время API-запроса остаётся отменой (R6).");
            Assert.IsTrue(fake.RequestedUris.Any(uri => uri == api.AbsoluteUri));
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == evil.AbsoluteUri),
                "Отмена не «протекает» через защиту: hop на чужой origin не выполняется. Лог: " +
                string.Join(", ", fake.RequestedUris));
        }

        [TestMethod]
        public async Task Engine_ApiTimeoutIsNotUserCancellationWithHopProtection()
        {
            var root = new Uri("https://json.test/");
            var api = new Uri("https://json.test/api/data.json");
            var evil = new Uri("https://evil.test/steal");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html",
                "<html><head><title>Portal</title></head><body>" +
                "<script>fetch('/api/data.json');</script></body></html>");
            fake.Add(api, evil, "application/json",
                "{\"stream\":\"https://evil.test/live.mp3\"}", 1);
            fake.FailureFactory = uri => uri == api
                ? new TimeoutException("HTTP-запрос превысил лимит времени ожидания.")
                : null;

            var result = await new RadioDiscoveryEngine(fake)
                .DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreNotEqual(DiscoverySessionStatus.Cancelled, result.Session.Status,
                "Timeout API-запроса не является пользовательской отменой (R6).");
            Assert.IsTrue(result.Warnings.Any(warning =>
                    warning.Contains("лимит времени ожидания")),
                "Предупреждения: " + string.Join(" | ", result.Warnings));
            Assert.IsFalse(fake.RequestedUris.Any(uri => uri == evil.AbsoluteUri),
                "Защитная логика не нарушена: чужой origin не запрошен. Лог: " +
                string.Join(", ", fake.RequestedUris));
        }

        // --- RT-DISCOVERY-001-R12: вычисляемые имена свойств в fetch ---

        [TestMethod]
        public void FindEndpoints_ComputedPropertyNamePostIsBlocked()
        {
            var warnings = new List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/data', { ['method']: 'POST' });",
                new Uri("https://json.test/app.js"), warnings);

            Assert.AreEqual(0, endpoints.Count,
                "Вычисляемое имя свойства ['method'] блокируется независимо от значения.");
            Assert.IsTrue(warnings.Any(warning => warning.Contains("вычисляемым именем свойства")),
                "Предупреждения: " + string.Join(" | ", warnings));
        }

        [TestMethod]
        public void FindEndpoints_ComputedPropertyNameGetIsBlocked()
        {
            var warnings = new List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/data', { ['method']: 'GET' });",
                new Uri("https://json.test/app.js"), warnings);

            Assert.AreEqual(0, endpoints.Count,
                "['method']: 'GET' тоже блокируется: имя свойства вычисляемое, " +
                "гарантировать GET нельзя.");
            Assert.IsTrue(warnings.Any(warning => warning.Contains("вычисляемым именем свойства")),
                "Предупреждения: " + string.Join(" | ", warnings));
        }

        [TestMethod]
        public void FindEndpoints_ComputedPropertyNameWithDynamicValueIsBlocked()
        {
            var warnings = new List<string>();
            var endpoints = JsonApiResolver.FindEndpoints(
                "fetch('/api/data', { ['method']: dynamicMethod });",
                new Uri("https://json.test/app.js"), warnings);

            Assert.AreEqual(0, endpoints.Count,
                "Вычисляемый ключ с динамическим значением блокируется.");
            Assert.IsTrue(warnings.Any(warning => warning.Contains("вычисляемым именем свойства")),
                "Предупреждения: " + string.Join(" | ", warnings));
        }

        [TestMethod]
        public void FindEndpoints_AmbiguousOptionsVariantsAreSkipped()
        {
            // Несколько вариантов неоднозначных options — каждый пропускается с предупреждением.
            var nonObjectWarnings = new List<string>();
            var nonObject = JsonApiResolver.FindEndpoints(
                "fetch('/api/a', someOptions);",
                new Uri("https://json.test/app.js"), nonObjectWarnings);
            Assert.AreEqual(0, nonObject.Count, "Необъектный options блокируется.");
            Assert.IsTrue(nonObjectWarnings.Any(warning => warning.Contains("необъектным")),
                "Предупреждения: " + string.Join(" | ", nonObjectWarnings));

            var unrecognizedWarnings = new List<string>();
            var unrecognized = JsonApiResolver.FindEndpoints(
                "fetch('/api/b', { timeout: 5000);",
                new Uri("https://json.test/app.js"), unrecognizedWarnings);
            Assert.AreEqual(0, unrecognized.Count,
                "Нераспознаваемый объект options (скобки не закрыты — граница не определена) блокируется.");
            Assert.IsTrue(unrecognizedWarnings.Any(warning => warning.Contains("нераспознанным")),
                "Предупреждения: " + string.Join(" | ", unrecognizedWarnings));

            var computedWarnings = new List<string>();
            var computed = JsonApiResolver.FindEndpoints(
                "fetch('/api/c', { ['m']: 'GET' });",
                new Uri("https://json.test/app.js"), computedWarnings);
            Assert.AreEqual(0, computed.Count,
                "Вычисляемое имя свойства в любом виде блокируется.");
            Assert.IsTrue(computedWarnings.Any(warning => warning.Contains("вычисляемым именем свойства")),
                "Предупреждения: " + string.Join(" | ", computedWarnings));
        }
    }
}
