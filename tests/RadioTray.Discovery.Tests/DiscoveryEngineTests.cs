using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Entities;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class DiscoveryEngineTests
    {
        [TestMethod]
        public void HtmlParser_FindsSeparateStationsAndSeveralStreams()
        {
            var html = @"<!doctype html><html><head><title>Radio directory</title></head><body>
                <article data-station-name='Deep One'><audio><source src='/deep-128.mp3' type='audio/mpeg'>
                <source src='/deep-320.mp3' type='audio/mpeg'></audio></article>
                <article data-station-name='Rock Two'><a href='/rock/live.aac'>Listen</a></article>
                </body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://example.test/radios"));

            Assert.AreEqual(2, result.Count);
            Assert.AreEqual("Deep One", result[0].Name);
            Assert.AreEqual(2, result[0].Streams.Count);
            Assert.AreEqual("Rock Two", result[1].Name);
            Assert.AreEqual(StreamFormat.DirectAudio, result[1].Streams[0].Format);
        }

        [TestMethod]
        public void HtmlParser_ExtractsRadioVibeStationUrlAttributes()
        {
            var html = @"<html><head><title>Radio Vibe</title></head><body>
                <button data-station-id='67065'
                    data-station-url='https://h.getradio.me/spdeep/hls.m3u8'
                    data-station-url-fallback='https://h.getradio.me/spdeep/hls.m3u8'
                    data-station-name='SOUNDPARK DEEP'></button>
                </body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://radio-vibe.example/"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("SOUNDPARK DEEP", result[0].Name);
            Assert.AreEqual(1, result[0].Streams.Count);
            Assert.AreEqual("https://h.getradio.me/spdeep/hls.m3u8", result[0].Streams[0].Url);
            Assert.AreEqual(StreamFormat.HLS, result[0].Streams[0].Format);
        }

        [TestMethod]
        public void HtmlParser_ExtractsEveryRadioOnlineTrackQuality()
        {
            var html = @"<html><head><title>Radio Online</title></head><body>
                <div class='radio-card' data-station-title='Ретро FM'
                    data-track='https://hls.example/retro/playlist.m3u8'
                    data-track256='https://cdn.example/retro256.mp3'
                    data-track128='https://cdn.example/retro128'
                    data-track64='https://cdn.example/retro64'></div>
                </body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://radio-online.example/"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("Ретро FM", result[0].Name);
            Assert.AreEqual(4, result[0].Streams.Count);
            Assert.IsTrue(result[0].Streams.Any(stream => stream.Url.EndsWith("/retro/playlist.m3u8")));
            Assert.IsTrue(result[0].Streams.Any(stream => stream.Url.EndsWith("/retro256.mp3")));
            Assert.IsTrue(result[0].Streams.Any(stream => stream.Url.EndsWith("/retro128")));
            Assert.IsTrue(result[0].Streams.Any(stream => stream.Url.EndsWith("/retro64")));
        }

        [TestMethod]
        public void HtmlParser_ExtractsPlayerConfigurationUrls()
        {
            var html = @"<html><head><title>Player</title></head><body>
                <script>window.player = { url: ""https:\/\/cdn.example.test\/live.mp3"" };</script>
                </body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://example.test/"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("https://cdn.example.test/live.mp3", result[0].Streams[0].Url);
            Assert.AreEqual(DiscoveryMethod.PlayerConfiguration, result[0].Streams[0].Method);
        }

        [TestMethod]
        public async Task Engine_UsesOneFmPublicApiToFindAllMusicChannels()
        {
            var root = new Uri("https://www.1.fm/");
            var api = new Uri("https://api.1cloud.fm/api/channels?optimized=true");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><head><title>1.FM</title></head><body></body></html>");
            fake.Add(api, "application/json",
                "{\"data\":[" +
                "{\"id\":1,\"display_name\":\"Deep House\",\"channel_title\":\"Deep House\",\"description\":\"Deep house music\",\"legacy_id\":\"deephouse\",\"broadcast_mp3_link\":\"https://strm112.1.fm/deephouse_mobile_mp3?aw_0_req.gdpr=true\",\"cover_art\":\"https://images.example/deep.png\"}," +
                "{\"id\":2,\"display_name\":\"Chillout Lounge\",\"channel_title\":\"Chillout Lounge\",\"broadcast_mp3_link\":\"https://strm112.1.fm/chilloutlounge_mobile_mp3?aw_0_req.gdpr=true\"}" +
                "]}");

            var result = await new RadioDiscoveryEngine(fake).DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count);
            Assert.AreEqual("Deep House", result.Session.Candidates[0].Name);
            Assert.AreEqual("https://strm112.1.fm/deephouse_mobile_mp3?aw_0_req.gdpr=true",
                result.Session.Candidates[0].Streams[0].Url);
            Assert.AreEqual("Прямой эфир", result.Session.Candidates[0].Streams[0].Label);
            Assert.AreEqual("Chillout Lounge", result.Session.Candidates[1].Name);
            Assert.AreEqual(DiscoveryMethod.PlayerConfiguration, result.Session.Candidates[1].Streams[0].Method);
        }

        [TestMethod]
        public void PlaylistParser_ExpandsM3uIntoSeparateStationCandidates()
        {
            var playlist = "#EXTM3U\n#EXTINF:-1,Deep House\nhttps://streams.example.test/deep.mp3\n#EXTINF:-1,Classic Rock\nhttps://streams.example.test/rock.aac\n";

            var result = new PlaylistParser().Parse(playlist, new Uri("https://example.test/list.m3u"));

            Assert.AreEqual(2, result.Count);
            Assert.AreEqual("Deep House", result[0].Name);
            Assert.AreEqual("Classic Rock", result[1].Name);
        }

        [TestMethod]
        public void PlaylistParser_RecognizesHlsAsOneStreamNotManyStations()
        {
            var playlist = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-STREAM-INF:BANDWIDTH=128000\nlow/index.m3u8\n";

            var result = new PlaylistParser().Parse(playlist, new Uri("https://example.test/live/master.m3u8"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual(StreamFormat.HLS, result[0].Streams[0].Format);
            Assert.AreEqual("https://example.test/live/master.m3u8", result[0].Streams[0].Url);
        }

        [TestMethod]
        public void PlaylistParser_ExpandsPlsEntries()
        {
            var playlist = "[playlist]\nNumberOfEntries=2\nFile1=https://streams.example.test/one.mp3\nTitle1=One\nFile2=https://streams.example.test/two.mp3\nTitle2=Two\n";

            var result = new PlaylistParser().Parse(playlist, new Uri("https://example.test/radio.pls"));

            Assert.AreEqual(2, result.Count);
            Assert.AreEqual("One", result[0].Name);
            Assert.AreEqual("Two", result[1].Name);
            Assert.AreEqual(StreamFormat.DirectAudio, result[0].Streams[0].Format);
        }

        [TestMethod]
        public async Task Engine_FollowsIframeAndFindsItsAudio()
        {
            var root = new Uri("https://example.test/");
            var frame = new Uri("https://example.test/embed");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><head><title>Directory</title></head><body><iframe src='/embed'></iframe></body></html>");
            fake.Add(frame, "text/html", "<html><body><article data-station-name='Frame Radio'><audio src='/stream.mp3'></audio></article></body></html>");

            var result = await new RadioDiscoveryEngine(fake).DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual("Frame Radio", result.Session.Candidates[0].Name);
            Assert.AreEqual("https://example.test/stream.mp3", result.Session.Candidates[0].Streams[0].Url);
        }

        [TestMethod]
        public async Task SafeHttpClient_RejectsNonHttpSchemes()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                var rejected = false;
                try
                {
                    await client.GetAsync(new Uri("file:///C:/Windows/win.ini"), 1024, CancellationToken.None);
                }
                catch (InvalidOperationException)
                {
                    rejected = true;
                }
                Assert.IsTrue(rejected, "file:// URL must be rejected before any request is sent.");
            }
        }

        [TestMethod]
        [TestCategory("LiveDiscovery")]
        public async Task LiveSites_DeepRadioAndKuzbassFmExposeTheirConfiguredStreams()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("RUN_LIVE_DISCOVERY"), "1", StringComparison.Ordinal))
                return;

            var options = new DiscoveryOptions
            {
                MaxPageBytes = 3 * 1024 * 1024,
                MaxScriptBytes = 2 * 1024 * 1024,
                MaxScriptsPerPage = 10,
                MaxRequests = 24,
                TimeoutSeconds = 12
            };

            using (var http = new SafeHttpDiscoveryClient(options))
            {
                var engine = new RadioDiscoveryEngine(http, options);

                var kuzbassUri = new Uri("https://kuzbassfm.ru/");
                var kuzbassPage = await http.GetAsync(kuzbassUri, options.MaxPageBytes, CancellationToken.None);
                var scriptUris = new HtmlDiscoveryParser().GetScriptUris(kuzbassPage.GetText(), kuzbassPage.FinalUri);
                Assert.IsTrue(scriptUris.Any(uri => uri.AbsoluteUri.IndexOf("/js/js.js", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Kuzbass FM: внешний js.js не найден среди script[src]. Найдено: " + string.Join(" | ", scriptUris));

                var playerScriptUri = scriptUris.First(uri => uri.AbsoluteUri.IndexOf("/js/js.js", StringComparison.OrdinalIgnoreCase) >= 0);
                var playerScript = await http.GetAsync(playerScriptUri, options.MaxScriptBytes, CancellationToken.None);
                var parsedScript = new JavaScriptDiscoveryParser().Parse(
                    playerScript.GetText(), playerScript.FinalUri, kuzbassPage.FinalUri, "Kuzbass FM");
                Assert.IsTrue(parsedScript.SelectMany(item => item.Streams)
                    .Any(stream => stream.Url.IndexOf("kuzbassfm.ru:8443/kuzbassfm", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Kuzbass FM: js.js получен, но radio_url не извлечён.");

                var kuzbass = await engine.DiscoverAsync("https://kuzbassfm.ru/", CancellationToken.None);
                Assert.IsTrue(kuzbass.Session.Candidates.SelectMany(item => item.Streams)
                    .Any(stream => stream.Url.IndexOf("kuzbassfm.ru:8443/kuzbassfm", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Kuzbass FM: основной поток из radio_url не обнаружен. Предупреждения: " + string.Join(" | ", kuzbass.Warnings));

                var deep = await engine.DiscoverAsync("https://deep.radio/", CancellationToken.None);
                Assert.IsTrue(deep.Session.Candidates.SelectMany(item => item.Streams)
                    .Any(stream => stream.Url.IndexOf("DEEP_RADIO.mp3", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Deep Radio: Triton Digital station ID не преобразован в адрес потока.");
            }
        }

        [TestMethod]
        [TestCategory("LiveDiscovery")]
        public async Task LiveSites_RadioRecordRadioVibeAndRadioOnlineExposeTheirStreams()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("RUN_LIVE_DISCOVERY"), "1", StringComparison.Ordinal))
                return;

            // Проверяем реальные сайты с теми же настройками, которые использует приложение.
            var options = new DiscoveryOptions();

            using (var http = new SafeHttpDiscoveryClient(options))
            {
                var engine = new RadioDiscoveryEngine(http, options);

                var record = await engine.DiscoverAsync("https://www.radiorecord.ru/", CancellationToken.None);
                var recordStreams = record.Session.Candidates.SelectMany(item => item.Streams).ToList();
                Assert.IsTrue(recordStreams.Any(stream =>
                    stream.Url.IndexOf("rr_main96.aacp", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Radio Record: AAC+ поток не найден. Найдено: " + string.Join(" | ", recordStreams.Select(stream => stream.Url).Take(20)) +
                    ". Предупреждения: " + string.Join(" | ", record.Warnings));

                var vibe = await engine.DiscoverAsync("https://radio-vibe.com/", CancellationToken.None);
                var vibeStreams = vibe.Session.Candidates.SelectMany(item => item.Streams).ToList();
                Assert.IsTrue(vibeStreams.Any(stream =>
                    stream.Url.IndexOf("h.getradio.me/spdeep/hls.m3u8", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Radio Vibe: data-station-url не извлечён. Предупреждения: " + string.Join(" | ", vibe.Warnings));

                var online = await engine.DiscoverAsync("https://radio-online.ru/", CancellationToken.None);
                var onlineStreams = online.Session.Candidates.SelectMany(item => item.Streams).ToList();
                Assert.IsTrue(onlineStreams.Any(stream =>
                    stream.Url.IndexOf("hls-01-retro.emgsound.ru/12/playlist.m3u8", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Radio-Online: data-track не извлечён. Предупреждения: " + string.Join(" | ", online.Warnings));
                Assert.IsTrue(onlineStreams.Any(stream =>
                    stream.Url.IndexOf("retro256.mp3", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Radio-Online: вариант качества data-track256 не извлечён.");
            }
        }

        [TestMethod]
        [TestCategory("LiveDiscovery")]
        public async Task LiveSites_ProduceDiscoveryDiagnostics()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("RUN_LIVE_DISCOVERY"), "1", StringComparison.Ordinal))
                return;

            var urls = new[]
            {
                "https://deep.radio/",
                "https://kuzbassfm.ru/",
                "https://deephouse-radio.com/",
                "https://www.radio.net/s/deephouse",
                "https://deephouse.fm/",
                "https://www.di.fm/deephouse",
                "https://deepnovaradio.com/",
                "https://www.radiorecord.ru/",
                "https://radio-vibe.com/",
                "https://radio-online.ru/"
            };

            var options = new DiscoveryOptions
            {
                MaxPageBytes = 3 * 1024 * 1024,
                MaxPlaylistBytes = 1024 * 1024,
                MaxIframeDepth = 1,
                MaxPlaylistDepth = 1,
                TimeoutSeconds = 12
            };

            using (var http = new SafeHttpDiscoveryClient(options))
            {
                var engine = new RadioDiscoveryEngine(http, options);
                foreach (var url in urls)
                {
                    var result = await engine.DiscoverAsync(url, CancellationToken.None);
                    Console.WriteLine("LIVE " + url + " => " + result.Session.Status +
                        "; stations=" + result.Session.Candidates.Count +
                        "; streams=" + CountStreams(result));
                    foreach (var station in result.Session.Candidates)
                        Console.WriteLine("  STATION " + station.Name + " | " + station.Streams.Count + " stream(s)");
                    foreach (var warning in result.Warnings)
                        Console.WriteLine("  WARNING " + warning);
                }
            }
        }

        private static int CountStreams(DiscoveryRunResult result)
        {
            var count = 0;
            foreach (var candidate in result.Session.Candidates)
                count += candidate.Streams.Count;
            return count;
        }

        [TestMethod]
        public async Task Engine_ExpandsXspfPlaylistInsteadOfShowingPlaylistFileAsStation()
        {
            var root = new Uri("https://example.test/");
            var playlistUri = new Uri("https://example.test/stations.xspf");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><body><a href='/stations.xspf'>Station list</a></body></html>");
            fake.Add(playlistUri, "application/xspf+xml",
                "<playlist><trackList><track><title>Deep House</title><location>https://cdn.example.test/deep.mp3</location></track></trackList></playlist>");

            var result = await new RadioDiscoveryEngine(fake).DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual("Deep House", result.Session.Candidates[0].Name);
            Assert.AreEqual("https://cdn.example.test/deep.mp3", result.Session.Candidates[0].Streams[0].Url);
        }

        [TestMethod]
        public async Task Engine_StopsAfterMaximumRequestCount()
        {
            var root = new Uri("https://example.test/");
            var firstFrame = new Uri("https://example.test/one");
            var secondFrame = new Uri("https://example.test/two");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><body><iframe src='/one'></iframe><iframe src='/two'></iframe></body></html>");
            fake.Add(firstFrame, "text/html", "<html><body><article data-station-name='One'><audio src='/one.mp3'></audio></article></body></html>");
            fake.Add(secondFrame, "text/html", "<html><body><article data-station-name='Two'><audio src='/two.mp3'></audio></article></body></html>");

            var options = new DiscoveryOptions { MaxRequests = 2 };
            var result = await new RadioDiscoveryEngine(fake, options).DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("лимит количества страниц")));
        }

        [TestMethod]
        public async Task Engine_StopsAfterMaximumCandidateCount()
        {
            var root = new Uri("https://example.test/");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", @"<html><body>
                <article data-station-name='One'><audio src='/one.mp3'></audio></article>
                <article data-station-name='Two'><audio src='/two.mp3'></audio></article>
                <article data-station-name='Three'><audio src='/three.mp3'></audio></article>
                </body></html>");

            var options = new DiscoveryOptions { MaxCandidates = 2 };
            var result = await new RadioDiscoveryEngine(fake, options).DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count);
            Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("лимит количества найденных станций")));
        }

        [TestMethod]
        public async Task Engine_DoesNotMergeDifferentStationsOnlyByMatchingName()
        {
            var root = new Uri("https://example.test/");
            var firstFrame = new Uri("https://example.test/one");
            var secondFrame = new Uri("https://example.test/two");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><body><iframe src='/one'></iframe><iframe src='/two'></iframe></body></html>");
            fake.Add(firstFrame, "text/html", "<html><body><article data-station-name='Radio'><audio src='/one.mp3'></audio></article></body></html>");
            fake.Add(secondFrame, "text/html", "<html><body><article data-station-name='Radio'><audio src='/two.mp3'></audio></article></body></html>");

            var result = await new RadioDiscoveryEngine(fake).DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(2, result.Session.Candidates.Count);
            Assert.AreEqual("Radio", result.Session.Candidates[0].Name);
            Assert.AreEqual("Radio", result.Session.Candidates[1].Name);
            Assert.AreNotEqual(result.Session.Candidates[0].Streams[0].Url, result.Session.Candidates[1].Streams[0].Url);
        }

        [TestMethod]
        public async Task Engine_FollowsExternalScriptAndFindsConfiguredRadioUrl()
        {
            var root = new Uri("https://kuzbassfm.example/");
            var script = new Uri("https://kuzbassfm.example/js/player.js");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><head><title>Kuzbass FM</title><script src='/js/player.js'></script></head><body><div id='player'></div></body></html>");
            fake.Add(script, "application/javascript", "var radio_url = \"https://kuzbassfm.example:8443/kuzbassfm\";");

            var result = await new RadioDiscoveryEngine(fake).DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual("Kuzbass FM", result.Session.Candidates[0].Name);
            Assert.AreEqual("https://kuzbassfm.example:8443/kuzbassfm", result.Session.Candidates[0].Streams[0].Url);
            Assert.AreEqual(DiscoveryMethod.PlayerConfiguration, result.Session.Candidates[0].Streams[0].Method);
        }

        [TestMethod]
        public async Task Engine_FollowsPreloadedAndDynamicPlayerModules()
        {
            var root = new Uri("https://deep.example/");
            var entry = new Uri("https://deep.example/assets/index.js");
            var player = new Uri("https://deep.example/assets/ReliableStreamPlayer.js");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><head><title>Deep House Radio</title>" +
                "<link rel='modulepreload' href='/assets/index.js'></head><body></body></html>");
            fake.Add(entry, "application/javascript",
                "const chunks = [\"assets/ReliableStreamPlayer.js\"]; import(\"./unused.js\");");
            fake.Add(player, "application/javascript",
                "const config = { streamUrl: \"https://stream.example/live\" };");

            var result = await new RadioDiscoveryEngine(fake).DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual("https://stream.example/live", result.Session.Candidates[0].Streams[0].Url);
        }

        [TestMethod]
        public void JavaScriptParser_UsesNearbyNameForStreamUrl()
        {
            var parser = new JavaScriptDiscoveryParser();
            var script = "const config = { home: { name: \"DHR Live Stream\", color: \"#f97316\", streamUrl: \"https://stream.example/live\" } };";
            var result = parser.Parse(script,
                new Uri("https://deep.example/assets/player.js"),
                new Uri("https://deep.example/"), "Deep House Radio");

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("DHR Live Stream", result[0].Streams[0].Label);
        }

        [TestMethod]
        public void HtmlParser_FindsViteLazyChunkReferences()
        {
            var parser = new HtmlDiscoveryParser();
            var source = "const chunk = \"assets/Player-abc123.js\"; const home = \"https://example.com/\";";
            var found = parser.GetReferencedScriptUris(source, new Uri("https://deep.example/assets/index.js"));

            Assert.AreEqual(1, found.Count);
            Assert.AreEqual("https://deep.example/assets/Player-abc123.js", found[0].AbsoluteUri);
        }

        [TestMethod]
        public async Task Engine_RecognizesTritonDigitalStationConfiguration()
        {
            var root = new Uri("https://deep.example/");
            var script = new Uri("https://deep.example/js/player-triton.js");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(root, "text/html", "<html><head><title>Deep Radio</title><script src='/js/player-triton.js'></script></head></html>");
            fake.Add(script, "application/javascript", "player = new TDSdk({}); player.play({station: \"DEEP_RADIO\"});");

            var result = await new RadioDiscoveryEngine(fake).DiscoverAsync(root.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual("Deep Radio", result.Session.Candidates[0].Name);
            Assert.AreEqual(2, result.Session.Candidates[0].Streams.Count);
            Assert.IsTrue(result.Session.Candidates[0].Streams.Any(stream =>
                stream.Url == "https://playerservices.streamtheworld.com/api/livestream-redirect/DEEP_RADIO.mp3"));
        }

        private sealed class FakeDiscoveryHttpClient : IDiscoveryHttpClient
        {
            private readonly Dictionary<string, DiscoveryHttpDocument> _documents =
                new Dictionary<string, DiscoveryHttpDocument>(StringComparer.OrdinalIgnoreCase);

            public void Add(Uri uri, string contentType, string content)
            {
                _documents[uri.AbsoluteUri] = new DiscoveryHttpDocument(uri, contentType, Encoding.UTF8.GetBytes(content));
            }

            public Task<DiscoveryHttpDocument> GetAsync(Uri uri, int maxBytes, CancellationToken cancellationToken)
            {
                if (!_documents.TryGetValue(uri.AbsoluteUri, out var document))
                    throw new InvalidOperationException("Fixture not found: " + uri);
                return Task.FromResult(document);
            }
        }
    }
}
