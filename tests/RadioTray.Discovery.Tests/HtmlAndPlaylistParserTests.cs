using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Entities;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class HtmlAndPlaylistParserTests
    {
        [TestMethod]
        public void HtmlParserGroupsSeveralStreamsUnderStationHeading()
        {
            const string html = @"<!doctype html>
<html><head><title>Radio Directory</title></head>
<body>
  <section class='station'>
    <h2>Deep House One</h2>
    <audio controls><source src='/stream/deep-128.mp3' type='audio/mpeg'></audio>
    <a href='/stream/deep-320.aac'>High quality</a>
    <a href='javascript:alert(1)'>Not a stream</a>
    <a href='file:///C:/private.mp3'>Not allowed</a>
  </section>
</body></html>";

            var parser = new HtmlDiscoveryParser();
            var results = parser.Parse(html, new Uri("https://radio.example.test/channels"));

            Assert.AreEqual(1, results.Count);
            Assert.AreEqual("Deep House One", results[0].Name);
            Assert.AreEqual(2, results[0].Streams.Count);
            Assert.IsTrue(results[0].Streams.Any(stream => stream.Url.EndsWith("/stream/deep-128.mp3", StringComparison.Ordinal)));
            Assert.IsTrue(results[0].Streams.Any(stream => stream.Url.EndsWith("/stream/deep-320.aac", StringComparison.Ordinal)));
            Assert.IsTrue(results[0].Streams.Any(stream => stream.Method == DiscoveryMethod.HtmlAudioElement));
        }

        [TestMethod]
        public void HtmlParserDoesNotTreatGenericRadioPagesAsAudioStreams()
        {
            const string html = @"<html><body>
<a href='/radio'>Radio section</a>
<a href='/radio-shows/'>Shows</a>
<a href='/radio-cork-city'>City page</a>
<a href='/listen'>Listen page</a>
<a href='/stream/channel-1'>Stream endpoint</a>
</body></html>";

            var results = new HtmlDiscoveryParser().Parse(html, new Uri("https://radio.example.test/"));

            Assert.AreEqual(1, results.Count);
            Assert.AreEqual("Stream endpoint", results[0].Name);
            Assert.AreEqual("https://radio.example.test/stream/channel-1", results[0].Streams[0].Url);
        }

        [TestMethod]
        public void HtmlParserIgnores101RuPlayerControlAttributesAsStreamUrls()
        {
            const string html = @"<html><body>
<a href=""/radio/channel/448"">Comedy Radio. Женский Стендап</a>
<audio data-player=""main-player""
       data-playlist=""/api/channel/getListServersChannel/448""
       data-prefixchannel=""channelchannel""
       data-idstation=""448""
       data-source=""websockets""
       data-pause=""true""></audio>
</body></html>";

            var results = new HtmlDiscoveryParser().Parse(html, new Uri("https://101.ru/radio/channel/448"));

            Assert.AreEqual(0, results.Count);
        }

        [TestMethod]
        public void HtmlParserUsesDescriptiveLinkTextAsStationName()
        {
            const string html = @"<html><head><title>Radio Directory</title></head><body>
<div><a href='/deep-house.m3u'>Deep House</a></div>
<div><a href='/rock.mp3'>Listen live</a></div>
</body></html>";

            var parser = new HtmlDiscoveryParser();
            var results = parser.Parse(html, new Uri("https://radio.example.test/"));

            Assert.AreEqual(2, results.Count);
            Assert.AreEqual("Deep House", results[0].Name);
            Assert.AreEqual("Radio Directory", results[1].Name);
        }

        [TestMethod]
        public void HtmlParserDoesNotDuplicateSameStreamUrl()
        {
            const string html = @"<html><body>
<div><h2>Station</h2>
<a href='https://cdn.example.test/live.mp3'>Listen</a>
<a href='https://cdn.example.test/live.mp3'>Backup link</a>
</div></body></html>";

            var parser = new HtmlDiscoveryParser();
            var results = parser.Parse(html, new Uri("https://radio.example.test/"));

            Assert.AreEqual(1, results.Count);
            Assert.AreEqual(1, results[0].Streams.Count);
            Assert.IsTrue(results[0].Evidence.Count >= 2);
        }

        [TestMethod]
        public void HtmlParserFindsIframeUrisButIgnoresUnsafeSchemes()
        {
            const string html = @"<html><body>
<iframe src='/player/one'></iframe>
<iframe src='https://player.example.test/two'></iframe>
<iframe src='javascript:alert(1)'></iframe>
</body></html>";

            var parser = new HtmlDiscoveryParser();
            var frames = parser.GetFrameUris(html, new Uri("https://radio.example.test/station"));

            Assert.AreEqual(2, frames.Count);
            Assert.IsTrue(frames.Any(uri => uri.AbsoluteUri == "https://radio.example.test/player/one"));
            Assert.IsTrue(frames.Any(uri => uri.AbsoluteUri == "https://player.example.test/two"));
        }

        [TestMethod]
        public void M3uParserResolvesRelativeStreamUrlsAndNames()
        {
            const string playlist = "#EXTM3U\n#EXTINF:-1,Deep House\nstreams/deep-128.mp3\n";
            var parser = new PlaylistParser();
            var results = parser.Parse(playlist, new Uri("https://radio.example.test/lists/main.m3u"));

            Assert.AreEqual(1, results.Count);
            Assert.AreEqual("Deep House", results[0].Name);
            Assert.AreEqual("https://radio.example.test/lists/streams/deep-128.mp3", results[0].Streams[0].Url);
            Assert.AreEqual(StreamFormat.DirectAudio, results[0].Streams[0].Format);
            Assert.AreEqual(DiscoveryMethod.Playlist, results[0].Streams[0].Method);
        }

        [TestMethod]
        public void PlsParserReadsFileAndTitlePairs()
        {
            const string playlist = "[playlist]\nNumberOfEntries=1\nFile1=../live/rock.mp3\nTitle1=Classic Rock\n";
            var parser = new PlaylistParser();
            var results = parser.Parse(playlist, new Uri("https://radio.example.test/lists/stations.pls"));

            Assert.AreEqual(1, results.Count);
            Assert.AreEqual("Classic Rock", results[0].Name);
            Assert.AreEqual("https://radio.example.test/live/rock.mp3", results[0].Streams[0].Url);
        }

        [TestMethod]
        public void HlsPlaylistIsKeptAsSinglePlayableEndpoint()
        {
            const string playlist = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nsegment.ts\n";
            var parser = new PlaylistParser();
            var results = parser.Parse(playlist, new Uri("https://cdn.example.test/live/index.m3u8"));

            Assert.AreEqual(1, results.Count);
            Assert.AreEqual(StreamFormat.HLS, results[0].Streams[0].Format);
            Assert.AreEqual("https://cdn.example.test/live/index.m3u8", results[0].Streams[0].Url);
        }

        [TestMethod]
        public void XspfParserReadsTrackTitlesAndRelativeLocations()
        {
            const string playlist = @"<?xml version='1.0' encoding='UTF-8'?>
<playlist version='1' xmlns='http://xspf.org/ns/0/'>
  <title>My Radio List</title>
  <trackList>
    <track><title>Deep House</title><location>streams/deep.mp3</location></track>
    <track><title>Classic Rock</title><location>../rock/live.aac</location></track>
  </trackList>
</playlist>";

            var results = new PlaylistParser().Parse(playlist, new Uri("https://radio.example.test/lists/main.xspf"));

            Assert.AreEqual(2, results.Count);
            Assert.AreEqual("Deep House", results[0].Name);
            Assert.AreEqual("https://radio.example.test/lists/streams/deep.mp3", results[0].Streams[0].Url);
            Assert.AreEqual("Classic Rock", results[1].Name);
            Assert.AreEqual("https://radio.example.test/rock/live.aac", results[1].Streams[0].Url);
        }

        [TestMethod]
        public void WplParserReadsMediaSources()
        {
            const string playlist = @"<smil><head><title>Deep Nova</title></head><body><seq>
<media src='https://cdn.example.test/deep.mp3' />
<media src='https://cdn.example.test/afro.mp3' />
</seq></body></smil>";

            var results = new PlaylistParser().Parse(playlist, new Uri("https://radio.example.test/deepnova.wpl"));

            Assert.AreEqual(2, results.Count);
            Assert.AreEqual("Deep Nova", results[0].Name);
            Assert.AreEqual("https://cdn.example.test/deep.mp3", results[0].Streams[0].Url);
            Assert.AreEqual("https://cdn.example.test/afro.mp3", results[1].Streams[0].Url);
        }

        [TestMethod]
        public void AsxParserReadsEntryTitlesAndReferences()
        {
            const string playlist = @"<asx version='3.0'>
<entry><title>Classic Rock</title><ref href='https://cdn.example.test/rock.mp3' /></entry>
</asx>";

            var results = new PlaylistParser().Parse(playlist, new Uri("https://radio.example.test/rock.asx"));

            Assert.AreEqual(1, results.Count);
            Assert.AreEqual("Classic Rock", results[0].Name);
            Assert.AreEqual("https://cdn.example.test/rock.mp3", results[0].Streams[0].Url);
        }

        [TestMethod]
        public void XmlPlaylistParserRejectsDtdAndExternalEntities()
        {
            const string playlist = @"<!DOCTYPE playlist [<!ENTITY x SYSTEM 'file:///C:/Windows/win.ini'>]>
<playlist><trackList><track><title>&x;</title><location>https://cdn.example.test/live.mp3</location></track></trackList></playlist>";

            var results = new PlaylistParser().Parse(playlist, new Uri("https://radio.example.test/list.xspf"));

            Assert.AreEqual(0, results.Count);
        }

        [TestMethod]
        public void PlaylistParserIgnoresUnsupportedAndUnsafeEntries()
        {
            const string playlist = "#EXTM3U\nfile:///C:/private.mp3\njavascript:alert(1)\n";
            var parser = new PlaylistParser();
            var results = parser.Parse(playlist, new Uri("https://radio.example.test/list.m3u"));

            Assert.AreEqual(0, results.Count);
        }
    }
}