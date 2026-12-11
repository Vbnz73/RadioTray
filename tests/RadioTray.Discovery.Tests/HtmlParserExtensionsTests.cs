using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class HtmlParserExtensionsTests
    {
        [TestMethod]
        public void HtmlParser_FindsDataTrack160WithoutOtherTrackAttributes()
        {
            var html = "<html><head><title>Mobile player</title></head><body>" +
                "<button data-station-title='Маруся ФМ' data-track160='https://cdn.test/160/live.mp3'>160</button>" +
                "</body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://m.example/"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("Маруся ФМ", result[0].Name);
            Assert.AreEqual(1, result[0].Streams.Count);
            Assert.AreEqual("https://cdn.test/160/live.mp3", result[0].Streams[0].Url);
        }

        [TestMethod]
        public void HtmlParser_FindsArbitraryDataAttributeWithStreamUrl()
        {
            var html = "<html><head><title>Player</title></head><body>" +
                "<div data-audio='https://cdn.test/live/playlist.m3u8'>Play</div>" +
                "</body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://player.example/"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("https://cdn.test/live/playlist.m3u8", result[0].Streams[0].Url);
            Assert.AreEqual(StreamFormat.HLS, result[0].Streams[0].Format);
        }

        [TestMethod]
        public void HtmlParser_DoesNotTreatArbitraryDataAttributesAsStreams()
        {
            var html = "<html><head><title>Plain page</title></head><body>" +
                "<div data-id='12345' data-city='Moscow' data-url-path='/radio/europa-plus-r363'>x</div>" +
                "</body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://plain.example/"));

            Assert.AreEqual(0, result.Count,
                "Обычные data-атрибуты не должны становиться кандидатами потоков.");
        }

        [TestMethod]
        public void HtmlParser_ResolvesProtocolRelativeUrlsInInlineScripts()
        {
            var html = "<html><head><title>Player</title></head><body>" +
                "<script>window.config = { streamUrl: '//cdn.example.org/live.m3u8' };</script>" +
                "</body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://site.example/"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("https://cdn.example.org/live.m3u8", result[0].Streams[0].Url);
        }

        [TestMethod]
        public void HtmlParser_ResolvesProtocolRelativeUrlsInDataAttributes()
        {
            var html = "<html><head><title>Player</title></head><body>" +
                "<audio src='//cdn.example.org/live.mp3'></audio>" +
                "</body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://site.example/"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("https://cdn.example.org/live.mp3", result[0].Streams[0].Url);
        }

        [TestMethod]
        public void HtmlParser_ExtractsRelativeStreamUrlFromInlineJsonConfig()
        {
            var html = "<html><head><title>JSON player</title></head><body>" +
                "<script type='application/json'>" +
                "{\"player\":{\"stream\":\"/live/playlist.m3u8\",\"quality\":128}}" +
                "</script></body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://json.example/"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("https://json.example/live/playlist.m3u8", result[0].Streams[0].Url);
            Assert.AreEqual(DiscoveryMethod.PlayerConfiguration, result[0].Streams[0].Method);
        }

        [TestMethod]
        public void HtmlParser_InlineJsonWithoutStreamLikeValuesYieldsNoCandidates()
        {
            var html = "<html><head><title>JSON page</title></head><body>" +
                "<script type='application/json'>" +
                "{\"title\":\"Home\",\"page\":\"https://json.example/about\"}" +
                "</script></body></html>";

            var result = new HtmlDiscoveryParser().Parse(html, new Uri("https://json.example/"));

            Assert.AreEqual(0, result.Count,
                "Не каждый URL в JSON — адрес радиостанции.");
        }

        [TestMethod]
        public void HtmlParser_GetLinkUrisReturnsNormalizedHttpLinks()
        {
            var html = "<html><body>" +
                "<a href='/radio/one'>One</a>" +
                "<a href='radio/two#section'>Two</a>" +
                "<a href='mailto:someone@example.com'>Mail</a>" +
                "<a href='https://other.test/three'>Three</a>" +
                "</body></html>";

            var links = new HtmlDiscoveryParser().GetLinkUris(html, new Uri("https://catalog.test/"));

            Assert.AreEqual(3, links.Count, "mailto-ссылки не должны попадать в список обхода.");
            Assert.IsTrue(links.Any(uri => uri.AbsoluteUri == "https://catalog.test/radio/one"));
            Assert.IsTrue(links.Any(uri => uri.AbsoluteUri == "https://catalog.test/radio/two"),
                "Фрагменты должны удаляться при нормализации.");
            Assert.IsTrue(links.Any(uri => uri.AbsoluteUri == "https://other.test/three"),
                "Фильтр origin применяется вызывающей стороной.");
            Assert.IsFalse(links.Any(uri => uri.Fragment.Length > 0));
        }
    }
}
