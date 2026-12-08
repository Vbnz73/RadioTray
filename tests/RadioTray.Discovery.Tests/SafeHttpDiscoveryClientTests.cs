using System;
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
    }
}