using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class OneOhOneRuNowPlayingClientTests
    {
        [TestMethod]
        public void GetChannelId_ExtractsNumericChannelFromStreamUrl()
        {
            Assert.AreEqual("448", OneOhOneRuNowPlayingClient.GetChannelId(
                new Uri("https://pub0102.101.ru:8443/stream/pro/aac/64/448")));
            Assert.IsNull(OneOhOneRuNowPlayingClient.GetChannelId(
                new Uri("https://example.com/stream/448")));
            Assert.IsNull(OneOhOneRuNowPlayingClient.GetChannelId(
                new Uri("https://pub0102.101.ru:8443/stream/live")));
        }

        [TestMethod]
        public void GetChannelId_UsesStationWebsiteWhenAudioHostIsDifferent()
        {
            var stream = new Uri("https://audio.example.net/live/channel-aac");
            var stationWebsite = new Uri("https://101.ru/channel/448");

            Assert.AreEqual("448", OneOhOneRuNowPlayingClient.GetChannelId(stream, stationWebsite));
        }

        [TestMethod]
        public void ParseCurrent_UsesFirstHistoryItemAndReadsTalkShowHost()
        {
            const string html = @"<ul>
<li class=""grid__item"">
  <a class=""grid__title""><span itemprop=""name"">Про занятия по вождению</span></a>
  <div class=""grid__desc""><span itemprop=""name"">Надя Джабраилова</span></div>
</li>
<li class=""grid__item"">
  <a class=""grid__title""><span itemprop=""name"">Старый выпуск</span></a>
  <div class=""grid__desc""><span itemprop=""name"">Другой ведущий</span></div>
</li>
</ul>";

            var result = OneOhOneRuNowPlayingClient.ParseCurrent(html);

            Assert.IsNotNull(result);
            Assert.AreEqual("101.ru", result!.Station);
            Assert.AreEqual("Надя Джабраилова — Про занятия по вождению", result.DisplayText);
        }
    }
}
