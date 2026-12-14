using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class IcyMetadataReaderTests
    {
        [TestMethod]
        public void ParseMetaInterval_RequiresPositiveInteger()
        {
            Assert.AreEqual(16000, IcyMetadataReader.ParseMetaInterval("16000"));
            Assert.IsNull(IcyMetadataReader.ParseMetaInterval("0"));
            Assert.IsNull(IcyMetadataReader.ParseMetaInterval("-1"));
            Assert.IsNull(IcyMetadataReader.ParseMetaInterval("not-a-number"));
        }

        [TestMethod]
        public void ParseMetadataBlock_ParsesArtistAndTrack()
        {
            var result = IcyMetadataReader.ParseMetadataBlock("StreamTitle='Audiophysical - He Who Wanders';StreamUrl='';");

            Assert.IsNotNull(result);
            Assert.AreEqual("Audiophysical", result!.Artist);
            Assert.AreEqual("He Who Wanders", result.Title);
            Assert.AreEqual("Audiophysical — He Who Wanders", result.DisplayText);
            Assert.AreEqual("ICY", result.Source);
        }

        [TestMethod]
        public void ParseMetadataBlock_PreservesTalkProgramWithoutArtist()
        {
            var result = IcyMetadataReader.ParseMetadataBlock("StreamTitle='Про низкий рейтинг в такси';");

            Assert.IsNotNull(result);
            Assert.IsNull(result!.Artist);
            Assert.AreEqual("Про низкий рейтинг в такси", result.Title);
        }

        [TestMethod]
        public void ParseMetadataBlock_IgnoresServiceJsonInsteadOfShowingItAsTrack()
        {
            var result = IcyMetadataReader.ParseMetadataBlock("StreamTitle='{\\"status\\":1,\\"message\\":\\"Ok\\"}';");

            Assert.IsNull(result);
        }

        [TestMethod]
        public void ParseMetadataBlock_IgnoresTechnicalStreamFileNames()
        {
            Assert.IsNull(IcyMetadataReader.ParseMetadataBlock("StreamTitle='playlist.m3u8';"));
            Assert.IsNull(IcyMetadataReader.ParseMetadataBlock("StreamTitle='deep96.aacp';"));
        }

        [TestMethod]
        public void ParseMetadataBlock_TrimsNullPaddingAndIgnoresEmptyTitle()
        {
            var result = IcyMetadataReader.ParseMetadataBlock("StreamTitle='Jazz FM';\0\0\0");

            Assert.IsNotNull(result);
            Assert.AreEqual("Jazz FM", result!.Title);
            Assert.IsNull(IcyMetadataReader.ParseMetadataBlock("StreamTitle='';"));
            Assert.IsNull(IcyMetadataReader.ParseMetadataBlock("StreamUrl='https://example.com';"));
        }
    }
}
