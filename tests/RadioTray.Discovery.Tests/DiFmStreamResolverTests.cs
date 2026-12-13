using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Entities;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class DiFmStreamResolverTests
    {
        [TestMethod]
        public void Resolver_MatchesDiFmAndSubdomainsOnly()
        {
            var resolver = new DiFmStreamResolver();
            Assert.IsTrue(resolver.CanResolve(new Uri("https://www.di.fm/")));
            Assert.IsTrue(resolver.CanResolve(new Uri("https://di.fm/channels")));
            Assert.IsTrue(resolver.CanResolve(new Uri("https://m.di.fm/")));
            Assert.IsFalse(resolver.CanResolve(new Uri("https://notdi.fm/")));
            Assert.IsFalse(resolver.CanResolve(new Uri("https://di.fm.example.org/")));
        }

        [TestMethod]
        public void ParseCatalog_CreatesOneStationPerChannelAndKeepsPlsUrls()
        {
            var json = JsonSerializer.Serialize(new[]
            {
                new { id = 1, key = "ambient", name = "Ambient", playlist = "http://listen.di.fm/public3/ambient.pls" },
                new { id = 2, key = "trance", name = "Trance", playlist = "http://listen.di.fm/public3/trance.pls" },
                new { id = 3, key = "evil", name = "Evil", playlist = "https://evil.example/playlist.pls" }
            });

            var result = DiFmStreamResolver.ParseCatalog(json, new Uri("https://www.di.fm/"));

            Assert.AreEqual(2, result.Count);
            Assert.AreEqual("Ambient", result[0].Name);
            Assert.AreEqual("DI.FM", result[0].SuggestedBroadcasterName);
            Assert.AreEqual("https://listen.di.fm/public3/ambient.pls", result[0].Streams.Single().Url);
            Assert.AreEqual(StreamFormat.PLS, result[0].Streams.Single().Format);
            Assert.IsFalse(result[0].Streams.Single().ExpandPlaylist);
            Assert.AreEqual("Trance", result[1].Name);
        }

        [TestMethod]
        public async Task Engine_UsesPublicCatalogAndDoesNotCrawlChannelPlaylists()
        {
            var page = new Uri("https://www.di.fm/");
            var catalog = new Uri("https://listen.di.fm/public3");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(page, "text/html", "<!doctype html><html><body>DI.FM</body></html>");
            fake.Add(catalog, "application/json", "[{\"id\":1,\"key\":\"ambient\",\"name\":\"Ambient\",\"playlist\":\"http://listen.di.fm/public3/ambient.pls\"}]");

            var result = await new RadioDiscoveryEngine(fake, new DiscoveryOptions { MaxRequests = 2 })
                .DiscoverAsync(page.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual("Ambient", result.Session.Candidates[0].Name);
            Assert.AreEqual("https://listen.di.fm/public3/ambient.pls", result.Session.Candidates[0].Streams.Single().Url);
            Assert.IsTrue(fake.RequestedUris.Contains(catalog.AbsoluteUri));
            Assert.IsFalse(fake.RequestedUris.Any(url => url.Contains("ambient.pls")));
        }

        [TestMethod]
        public async Task Engine_FindsChannelsEvenWhenHomepageCannotBeFetched()
        {
            var page = new Uri("https://www.di.fm/");
            var catalog = new Uri("https://listen.di.fm/public3");
            var fake = new FakeDiscoveryHttpClient();
            fake.Add(catalog, "application/json",
                "[{\\"id\\":1,\\"key\\":\\"ambient\\",\\"name\\":\\"Ambient\\",\\"playlist\\":\\"http://listen.di.fm/public3/ambient.pls\\"}]");
            fake.FailureFactory = uri => uri == page
                ? new InvalidOperationException("Homepage is unavailable")
                : null;

            var result = await new RadioDiscoveryEngine(fake, new DiscoveryOptions { MaxRequests = 2 })
                .DiscoverAsync(page.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            Assert.AreEqual("Ambient", result.Session.Candidates[0].Name);
            Assert.AreEqual(catalog.AbsoluteUri, fake.RequestedUris[0]);
            Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("Homepage is unavailable")));
        }
    }
}
