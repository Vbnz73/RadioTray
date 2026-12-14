using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class RadioRecordNowPlayingClientTests
    {
        [TestMethod]
        public async Task GetStationsAsync_ParsesWebPlayerResultAndTrackFields()
        {
            const string json = """{"result":[{"id":12,"artist":"Audiophysical","song":"He Who Wanders","title":"Deep","icon":"https://cdn.example/logo.png","stream_96":"https://radiorecord.hostingradio.ru/deep96.aacp"}]}""";
            using (var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            })))
            {
                var stations = await new RadioRecordNowPlayingClient(http).GetStationsAsync(CancellationToken.None);
                Assert.AreEqual(1, stations.Count);
                Assert.AreEqual("Audiophysical — He Who Wanders", stations[0].DisplayText);
                Assert.AreEqual("Deep", stations[0].Title);
                Assert.AreEqual("https://radiorecord.hostingradio.ru/deep96.aacp",
                    stations[0].StreamUris[0].AbsoluteUri);
            }
        }

        [TestMethod]
        public async Task FindForStreamAsync_MatchesExactStreamAndDoesNotReturnOtherStation()
        {
            const string json = """{"result":[{"id":1,"artist":"Artist A","song":"Song A","stream_96":"https://radiorecord.hostingradio.ru/deep96.aacp"},{"id":2,"artist":"Artist B","song":"Song B","stream_96":"https://radiorecord.hostingradio.ru/rock96.aacp"}]}""";
            using (var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            })))
            {
                var client = new RadioRecordNowPlayingClient(http);
                var match = await client.FindForStreamAsync(
                    new Uri("https://radiorecord.hostingradio.ru/deep96.aacp"), CancellationToken.None);
                var missing = await client.FindForStreamAsync(
                    new Uri("https://unknown.example/live"), CancellationToken.None);

                Assert.IsNotNull(match);
                Assert.AreEqual("Artist A — Song A", match!.DisplayText);
                Assert.IsNull(missing);
            }
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _factory;
            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> factory) { _factory = factory; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
                => Task.FromResult(_factory(request));
        }
    }
}
