using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class SafeHttpDiscoveryClientTests
    {
        [TestMethod]
        public async Task RejectsFileScheme()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("file:///C:/Windows/win.ini"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsFtpScheme()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("ftp://example.com/radio"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsLocalhostName()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("http://localhost/"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsLoopbackAddress()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("http://127.0.0.1/"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsPrivateIpv4Address()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("http://192.168.1.1/"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsCloudMetadataLinkLocalAddress()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("http://169.254.169.254/latest/meta-data/"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsIpv4MappedLoopbackAddress()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("http://[::ffff:127.0.0.1]/"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsUniqueLocalIpv6Address()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("http://[fc00::1]/"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsSixToFourIpv6Address()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("http://[2002:0808:0808::1]/"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsNat64Ipv6Address()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("http://[64:ff9b::a00:1]/"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task RejectsUriWithEmbeddedCredentials()
        {
            using (var client = new SafeHttpDiscoveryClient(new DiscoveryOptions()))
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => client.GetAsync(new Uri("https://user:password@example.com/"), 1024, CancellationToken.None));
            }
        }

        [TestMethod]
        public void UsesCatalogFriendlyDefaultLimits()
        {
            var options = new DiscoveryOptions();

            Assert.AreEqual(4 * 1024 * 1024, options.MaxPageBytes);
            Assert.AreEqual(1024 * 1024, options.MaxPlaylistBytes);
            Assert.AreEqual(2 * 1024 * 1024, options.MaxScriptBytes);
            Assert.AreEqual(24, options.MaxScriptsPerPage);
            Assert.AreEqual(5, options.MaxRedirects);
            Assert.AreEqual(2, options.MaxIframeDepth);
            Assert.AreEqual(3, options.MaxPlaylistDepth);
            Assert.AreEqual(20, options.TimeoutSeconds);
            Assert.AreEqual(60, options.MaxRequests);
            Assert.AreEqual(500, options.MaxCandidates);
        }

        // --- RT-DISCOVERY-001-R11: проверка redirect-hop до сетевого обращения ---

        /// <summary>
        /// Скриптованный HTTP-обработчик: фиксирует фактический список запросов
        /// и отвечает согласно переданному функционалу (например302 на заданный Location).
        /// </summary>
        private sealed class ScriptedHandler : HttpMessageHandler
        {
            private readonly Func<Uri, HttpResponseMessage> _responder;

            public ScriptedHandler(Func<Uri, HttpResponseMessage> responder)
            {
                _responder = responder;
            }

            public List<string> RequestedUris { get; } = new List<string>();

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestedUris.Add(request.RequestUri!.AbsoluteUri);
                return Task.FromResult(_responder(request.RequestUri!));
            }
        }

        private static HttpResponseMessage Redirect(Uri location)
        {
            return new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers = { Location = location }
            };
        }

        private static HttpResponseMessage JsonOk()
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"stream\":\"https://cdn.example/live.mp3\"}")
            };
        }

        [TestMethod]
        public async Task SameOriginRedirectHopIsAllowedAndExecuted()
        {
            var start = new Uri("https://api.example/data.json");
            var next = new Uri("https://api.example/data2.json");
            var handler = new ScriptedHandler(uri =>
                uri == start ? Redirect(next) : JsonOk());

            using var http = new HttpClient(handler, false);
            using var client = new SafeHttpDiscoveryClient(new DiscoveryOptions(), http);

            var document = await client.GetAsync(
                start, 1024, CancellationToken.None,
                isHopAllowed: uri => uri.Host == "api.example");

            Assert.AreEqual(1, document.RedirectCount);
            Assert.AreEqual(next.AbsoluteUri, document.FinalUri.AbsoluteUri);
            CollectionAssert.AreEqual(
                new[] { start.AbsoluteUri, next.AbsoluteUri },
                handler.RequestedUris.ToArray(),
                "Same-origin hop выполняется: оба запроса в фактическом логе. Лог: " +
                string.Join(", ", handler.RequestedUris));
        }

        [TestMethod]
        public async Task CrossOriginRedirectHopIsBlockedBeforeHttpRequest()
        {
            var start = new Uri("https://api.example/data.json");
            var evil = new Uri("https://evil.test/steal");
            var handler = new ScriptedHandler(_ => Redirect(evil));

            using var http = new HttpClient(handler, false);
            using var client = new SafeHttpDiscoveryClient(new DiscoveryOptions(), http);

            var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                client.GetAsync(start, 1024, CancellationToken.None,
                    isHopAllowed: uri => uri.Host == "api.example"));

            StringAssert.Contains(exception.Message, "редирект на другой origin");
            Assert.AreEqual(1, handler.RequestedUris.Count,
                "Запрос на чужой origin не выполняется — в логе только исходный адрес. Лог: " +
                string.Join(", ", handler.RequestedUris));
            Assert.AreEqual(start.AbsoluteUri, handler.RequestedUris[0]);
            Assert.IsFalse(handler.RequestedUris.Any(uri => uri.Contains("evil.test")),
                "Адрес чужого origin отсутствует в фактическом списке запросов.");
        }

        [TestMethod]
        public async Task RedirectHopToPrivateAddressIsBlockedBeforeHttpRequest()
        {
            var start = new Uri("https://api.example/data.json");
            var handler = new ScriptedHandler(_ => Redirect(new Uri("http://127.0.0.1/steal")));

            using var http = new HttpClient(handler, false);
            using var client = new SafeHttpDiscoveryClient(new DiscoveryOptions(), http);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                client.GetAsync(start, 1024, CancellationToken.None));

            Assert.AreEqual(1, handler.RequestedUris.Count,
                "SSRF-фильтр срабатывает до отправки hop-запроса. Лог: " +
                string.Join(", ", handler.RequestedUris));
            Assert.IsFalse(handler.RequestedUris.Any(uri => uri.Contains("127.0.0.1")),
                "Запрос на loopback-адрес не выполняется.");
        }
    }
}