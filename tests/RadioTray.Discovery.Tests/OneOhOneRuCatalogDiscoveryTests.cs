using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class OneOhOneRuCatalogDiscoveryTests
    {
        [TestMethod]
        public async Task DiscoverAsync_FindsChannelFrom101HomePage()
        {
            const string home = @"<html><head><title>101.ru</title></head><body>
<a href=""/radio/channel/448"">Comedy Radio. Женский Стендап</a>
</body></html>";
            const string channel = @"<html><head><title>Comedy Radio. Женский Стендап</title></head><body>
<h1>Comedy Radio. Женский Стендап</h1>
<audio data-player=""main-player""
       data-playlist=""/api/channel/getListServersChannel/448""
       data-prefixchannel=""channelchannel""
       data-idstation=""448""
       data-source=""websockets""
       data-pause=""true""></audio>
</body></html>";
            const string api = @"{""status"":1,""result"":[
{""titleChannel"":""Comedy Radio. Женский Стендап"",""titleServer"":""pub0101"",""urlStream"":""https://pub0101.101.ru/stream/pro/aac/64/448?token=temp"",""quality"":64},
{""titleChannel"":""Comedy Radio. Женский Стендап"",""titleServer"":""pub0102"",""urlStream"":""https://pub0102.101.ru:8443/stream/pro/aac/64/448?token=temp"",""quality"":64}
],""errorCode"":0}";

            var http = new FakeDiscoveryHttpClient();
            http.Add(new Uri("https://101.ru/"), "text/html", home);
            http.Add(new Uri("https://101.ru/robots.txt"), "text/plain", "User-agent: *\nDisallow:\n");
            http.Add(new Uri("https://101.ru/sitemap.xml"), "application/xml",
                @"<urlset xmlns=""http://www.sitemaps.org/schemas/sitemap/0.9""></urlset>");
            http.Add(new Uri("https://101.ru/radio/channel/448"), "text/html", channel);
            http.Add(new Uri("https://101.ru/api/channel/getListServersChannel/448"), "application/json", api);

            var options = new DiscoveryOptions
            {
                MaxRequests = 20,
                MaxCatalogPages = 5,
                MaxCatalogDepth = 1,
                MaxSitemaps = 1,
                MaxApiRequests = 5,
                MaxScriptsPerPage = 0
            };
            var engine = new RadioDiscoveryEngine(http, options);

            var result = await engine.DiscoverAsync("https://101.ru/", CancellationToken.None);

            Assert.IsTrue(result.Session.Candidates.Count > 0,
                "The 101.ru home page should lead to at least one playable channel.");
            Assert.IsTrue(result.Session.Candidates.Any(candidate =>
                candidate.Name == "Comedy Radio. Женский Стендап" &&
                candidate.Streams.Any(stream =>
                    stream.Url == "https://pub0102.101.ru:8443/stream/pro/aac/64/448")));
        }
    }
}
