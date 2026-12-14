using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class DiFmApiClientTests
    {
        [TestMethod]
        public void Models_ReadAudioAddictSnakeCaseAndSignedAssetUrl()
        {
            const string json = "{\"id\":41,\"display_artist\":\"Artist\",\"display_title\":\"Track\",\"content\":{\"assets\":[{\"url\":\"//cdn.example.net/live.mp4?token=temporary\"}]}}";
            var track = JsonSerializer.Deserialize<DiFmTrack>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            Assert.IsNotNull(track);
            Assert.AreEqual("Artist — Track", track.GetDisplayName());
            Assert.AreEqual("https://cdn.example.net/live.mp4?token=temporary", track.GetAudioUri()?.AbsoluteUri);
        }

        [TestMethod]
        public async Task CreateSessionAsync_PostsCredentialsAndBuildsSessionWithoutLoggingSecrets()
        {
            HttpMethod? capturedMethod = null;
            string? capturedUri = null;
            string? capturedAuthorization = null;
            string? capturedUserAgent = null;
            string? capturedBody = null;
            var handler = new AsyncStubHandler(async request =>
            {
                capturedMethod = request.Method;
                capturedUri = request.RequestUri!.AbsoluteUri;
                capturedAuthorization = request.Headers.Authorization?.ToString();
                capturedUserAgent = request.Headers.UserAgent.ToString();
                capturedBody = await request.Content!.ReadAsStringAsync().ConfigureAwait(false);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"key":"session-from-api","member":{"id":7654},"audio_token":"not-needed-by-routine"}""",
                        Encoding.UTF8, "application/json")
                };
            });

            using (var http = new HttpClient(handler))
            {
                var session = await new DiFmApiClient(http).CreateSessionAsync(
                    "listener@example.com", "local-test-password", "RadioTray-Test/1.0", CancellationToken.None);

                Assert.AreEqual(7654L, session.MemberId);
                Assert.AreEqual("session-from-api", session.SessionKey);
                Assert.AreEqual("RadioTray-Test/1.0", session.UserAgent);
                Assert.AreEqual(HttpMethod.Post, capturedMethod);
                Assert.AreEqual("https://api.audioaddict.com/v1/di/member_sessions", capturedUri);
                Assert.IsFalse(string.IsNullOrWhiteSpace(capturedAuthorization));
                Assert.AreEqual("RadioTray-Test/1.0", capturedUserAgent);
                using (var payload = JsonDocument.Parse(capturedBody!))
                {
                    var credentials = payload.RootElement.GetProperty("member_session");
                    Assert.AreEqual("listener@example.com", credentials.GetProperty("username").GetString());
                    Assert.AreEqual("local-test-password", credentials.GetProperty("password").GetString());
                }
            }
        }

        [TestMethod]
        public async Task CreateSessionAsync_RejectsMissingEmailBeforeNetworkRequest()
        {
            var handler = new StubHandler(_ => throw new InvalidOperationException("No request should be sent."));
            using (var http = new HttpClient(handler))
            {
                await AssertThrowsAsync<ArgumentException>(() =>
                    new DiFmApiClient(http).CreateSessionAsync(
                        " ", "password", "RadioTray-Test/1.0", CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task CreateSessionAsync_MapsUnprocessableEntityToAuthenticationError()
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
            using (var http = new HttpClient(handler))
            {
                await AssertThrowsAsync<DiFmAuthenticationException>(() =>
                    new DiFmApiClient(http).CreateSessionAsync(
                        "wrong@example.com", "wrong", "RadioTray-Test/1.0", CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task GetChannelCatalogAsync_AssignsGenresToIndividualChannels()
        {
            var handler = new StubHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                var json = path.EndsWith("/channel_filters/key/default", StringComparison.Ordinal)
                    ? """{"channels":[{"id":123,"key":"ambient","name":"Ambient"},{"id":456,"key":"trance","name":"Trance"}]}"""
                    : """[{"id":1,"key":"ambient","name":"Ambient","display":true,"genre":true,"channel_ids":[123]},{"id":2,"key":"not-displayed","name":"Hidden","display":false,"genre":true,"channel_ids":[456]}]""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            });

            using (var http = new HttpClient(handler))
            {
                var channels = await new DiFmApiClient(http).GetChannelCatalogAsync(CancellationToken.None);
                Assert.AreEqual(2, channels.Count);
                CollectionAssert.AreEqual(new[] { "Ambient" }, channels[0].GenreNames);
                Assert.AreEqual(0, channels[1].GenreNames.Count);
            }
        }

        [TestMethod]
        public void Models_RejectNonHttpsAndCredentialsInAudioUrl()
        {
            var httpTrack = JsonSerializer.Deserialize<DiFmTrack>(
                "{\"id\":1,\"content\":{\"assets\":[{\"url\":\"http://cdn.example.net/a.mp4\"}]}}");
            var userInfoTrack = JsonSerializer.Deserialize<DiFmTrack>(
                "{\"id\":2,\"content\":{\"assets\":[{\"url\":\"https://user:pass@cdn.example.net/a.mp4\"}]}}");

            Assert.IsNull(httpTrack!.GetAudioUri());
            Assert.IsNull(userInfoTrack!.GetAudioUri());
        }

        [TestMethod]
        public async Task GetChannelRoutineAsync_SendsSessionHeadersAndTuneInFlag()
        {
            HttpRequestMessage? captured = null;
            var handler = new StubHandler(request =>
            {
                captured = request;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"tracks\":[{\"id\":99,\"display_artist\":\"A\",\"display_title\":\"B\",\"content\":{\"assets\":[{\"url\":\"https://cdn.example.net/99.mp4\"}]}}]}",
                        Encoding.UTF8, "application/json")
                };
            });

            using (var http = new HttpClient(handler))
            {
                var client = new DiFmApiClient(http);
                var session = new DiFmSession(7, "session-secret", "RadioTray-Test/1.0");
                var tracks = await client.GetChannelRoutineAsync(session, 123, true, CancellationToken.None);

                Assert.AreEqual(1, tracks.Count);
                Assert.AreEqual(99L, tracks[0].Id);
                Assert.AreEqual("https://api.audioaddict.com/v1/di/routines/channel/123?tune_in=1",
                    captured!.RequestUri!.AbsoluteUri);
                Assert.AreEqual("session-secret", string.Join("", captured.Headers.GetValues("X-Session-Key")));
                Assert.AreEqual("RadioTray-Test", captured.Headers.UserAgent.ToString().Split('/')[0]);
            }
        }

        private static async Task AssertThrowsAsync<TException>(Func<Task> action)
            where TException : Exception
        {
            try
            {
                await action();
            }
            catch (TException)
            {
                return;
            }

            Assert.Fail($"Expected exception {typeof(TException).Name} was not thrown.");
        }

        private sealed class AsyncStubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _responseFactory;

            public AsyncStubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responseFactory)
            {
                _responseFactory = responseFactory;
            }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return _responseFactory(request);
            }
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _responseFactory;

            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
            {
                _responseFactory = responseFactory;
            }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(_responseFactory(request));
            }
        }
    }
}
