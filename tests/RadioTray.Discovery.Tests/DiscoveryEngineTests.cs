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
                "https://deepnovaradio.com/"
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
