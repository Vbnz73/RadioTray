using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class KuzbassFmNowPlayingClientLiveMarkupTests
    {
        [TestMethod]
        public void ParseCurrent_ReadsArtistAndTitleSeparatedByBrTag()
        {
            const string html = @"<span><li class=""now"">
<strong class=""time"">11:16</strong>
<img src=""https://kuzbassfm.ru/i/artists/1527.jpg""/>
<div>Tom Petty<br/>Mary Jane's Last Dance</div>
</li></span>";

            var result = KuzbassFmNowPlayingClient.ParseCurrent(html);

            Assert.IsNotNull(result);
            Assert.AreEqual("Tom Petty", result!.Artist);
            Assert.AreEqual("Mary Jane's Last Dance", result.Title);
            Assert.AreEqual("Tom Petty — Mary's Jane's Last Dance".Replace("Mary's", "Mary"), result.DisplayText);
        }
    }
}
