using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class KuzbassFmNowPlayingClientTests
    {
        [TestMethod]
        public void ParseCurrent_ReadsCurrentArtistAndSongOnly()
        {
            const string html = @"<ul>
<li class=""old""><span class=""artist"">Depeche Mode</span><span class=""song"">Dream On</span></li>
<li class=""now""><span class=""time"">09:58</span><span class=""artist"">Audiophysical</span><span class=""song"">He Who Wanders</span></li>
<li class=""soon""><span class=""artist"">Jamiroquai</span><span class=""song"">Too Young To Die</span></li>
</ul>";

            var result = KuzbassFmNowPlayingClient.ParseCurrent(html);

            Assert.IsNotNull(result);
            Assert.AreEqual("Кузбасс FM", result!.Station);
            Assert.AreEqual("Audiophysical", result.Artist);
            Assert.AreEqual("He Who Wanders", result.Title);
            Assert.AreEqual("Audiophysical — He Who Wanders", result.DisplayText);
        }

        [TestMethod]
        public void ParseCurrent_UsesCurrentItemTextWhenNoArtistAndSongClassesExist()
        {
            const string html = @"<ul><li class=""now"">09:58 Новости Кузбасса</li></ul>";

            var result = KuzbassFmNowPlayingClient.ParseCurrent(html);

            Assert.IsNotNull(result);
            Assert.AreEqual("Новости Кузбасса", result!.DisplayText);
        }

        [TestMethod]
        public void ParseCurrent_ReturnsNullWhenThereIsNoCurrentItem()
        {
            Assert.IsNull(KuzbassFmNowPlayingClient.ParseCurrent(
                @"<ul><li class=""old"">Previous song</li></ul>"));
        }
    }
}
