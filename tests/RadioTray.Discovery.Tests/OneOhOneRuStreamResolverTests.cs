using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class OneOhOneRuStreamResolverTests
    {
        [TestMethod]
        public void CanResolve_Recognizes101ChannelPagesButNotHomePage()
        {
            var resolver = new OneOhOneRuStreamResolver();

            Assert.IsTrue(resolver.CanResolve(new Uri("https://101.ru/radio/channel/448")));
            Assert.IsTrue(resolver.CanResolve(new Uri("https://www.101.ru/radio/channel/448")));
            Assert.IsFalse(resolver.CanResolve(new Uri("https://101.ru/")));
        }

        [TestMethod]
        public void ExtractChannelId_ReadsChannelPathAndPlayerDataAttribute()
        {
            Assert.AreEqual("448", OneOhOneRuStreamResolver.ExtractChannelId(
                new Uri("https://101.ru/radio/channel/448"), string.Empty));

            Assert.AreEqual("448", OneOhOneRuStreamResolver.ExtractChannelId(
                new Uri("https://101.ru/"), @"<audio data-idstation=""448""></audio>"));
        }

        [TestMethod]
        public void ParseServerList_CreatesStableDirectStreamsWithoutTemporaryTokens()
        {
            const string json = @"{
  ""status"": 1,
  ""result"": [
    {
      ""titleChannel"": ""Comedy Radio. Женский Стендап"",
      ""titleServer"": ""pub0101 (25)"",
      ""urlStream"": ""https://pub0101.101.ru:443/stream/pro/aac/64/448?token=temporary-one"",
      ""quality"": 64
    },
    {
      ""titleChannel"": ""Comedy Radio. Женский Стендап"",
      ""titleServer"": ""Москва, Россия"",
      ""urlStream"": ""https://pub0102.101.ru:8443/stream/pro/aac/64/448?token=temporary-two"",
      ""quality"": 64
    }
  ],
  ""errorCode"": 0
}";

            var page = new Uri("https://101.ru/radio/channel/448");
            var result = OneOhOneRuStreamResolver.ParseServerList(json, page, "448");

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("Comedy Radio. Женский Стендап", result[0].Name);
            Assert.AreEqual(2, result[0].Streams.Count);
            Assert.AreEqual("https://pub0101.101.ru/stream/pro/aac/64/448", result[0].Streams[0].Url);
            Assert.AreEqual("https://pub0102.101.ru:8443/stream/pro/aac/64/448", result[0].Streams[1].Url);
            Assert.IsTrue(result[0].Streams[0].Url.IndexOf("token=", StringComparison.OrdinalIgnoreCase) < 0);
        }
    }
}
