using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Entities;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class TheRadioStreamResolverTests
    {
        [TestMethod]
        public async Task Engine_ExtractsAllBase64StreamsFromTheRadioStationPage()
        {
            var page = new Uri("https://the-radio.ru/radio/staroe-radio-r1181");
            var fake = new FakeDiscoveryHttpClient();

            var payload = JsonSerializer.Serialize(new
            {
                id = 1181,
                name = "Старое радио",
                streams = new[]
                {
                    new { url = EncodeTwice("http://195.91.237.50:8000/ices32"), bitrate = 32, type = 0 },
                    new { url = EncodeTwice("http://195.91.237.50:8000/ices64"), bitrate = 64, type = 0 },
                    new { url = EncodeTwice("http://195.91.237.50:8000/ices128"), bitrate = 128, type = 0 },
                    new { url = EncodeTwice("javascript:alert(1)"), bitrate = 999, type = 0 }
                }
            });

            var html = "<!doctype html><html><head><title>Старое радио</title></head><body>" +
                       "<script>var CURRENT_RADIO_DATA = " + payload +
                       "; var CURRENT_RADIO_TRACK = null;</script></body></html>";
            fake.Add(page, "text/html", html);

            // Один запрос: тест проверяет, что потоки берутся из HTML,
            // а внешние app/vendor JS для этого не загружаются.
            var options = new DiscoveryOptions { MaxRequests = 1 };
            var result = await new RadioDiscoveryEngine(fake, options)
                .DiscoverAsync(page.AbsoluteUri, CancellationToken.None);

            Assert.AreEqual(1, result.Session.Candidates.Count);
            var station = result.Session.Candidates[0];
            Assert.AreEqual("Старое радио", station.Name);
            Assert.AreEqual(3, station.Streams.Count, string.Join(" | ", station.Streams.Select(stream => stream.Url)));
            Assert.AreEqual(1, fake.RequestedUris.Count);

            Assert.IsTrue(station.Streams.Any(stream =>
                stream.Url == "http://195.91.237.50:8000/ices32" &&
                stream.BitrateKbps == 32 && stream.Label == "32 kbps"));
            Assert.IsTrue(station.Streams.Any(stream =>
                stream.Url == "http://195.91.237.50:8000/ices64" &&
                stream.BitrateKbps == 64 && stream.Label == "64 kbps"));
            Assert.IsTrue(station.Streams.Any(stream =>
                stream.Url == "http://195.91.237.50:8000/ices128" &&
                stream.BitrateKbps == 128 && stream.Label == "128 kbps"));

            Assert.IsTrue(station.Streams.All(stream =>
                stream.Format == StreamFormat.DirectAudio &&
                stream.Method == DiscoveryMethod.SiteAdapter));
        }

        [TestMethod]
        public void Resolver_MatchesTheRadioAndItsSubdomainsOnly()
        {
            var resolver = new TheRadioStreamResolver();

            Assert.IsTrue(resolver.CanResolve(new Uri("https://the-radio.ru/")));
            Assert.IsTrue(resolver.CanResolve(new Uri("https://m.the-radio.ru/radio/test")));
            Assert.IsTrue(resolver.CanResolve(new Uri("https://www.the-radio.ru/")));
            Assert.IsFalse(resolver.CanResolve(new Uri("https://not-the-radio.ru/")));
            Assert.IsFalse(resolver.CanResolve(new Uri("https://radio.example/")));
        }

        private static string EncodeTwice(string value)
        {
            var once = Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(once));
        }
    }
}
