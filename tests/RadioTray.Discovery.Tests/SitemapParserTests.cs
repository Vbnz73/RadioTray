using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace RadioTray.Discovery.Tests
{
    [TestClass]
    public sealed class SitemapParserTests
    {
        [TestMethod]
        public void SitemapParser_ReadsUrlSetEntriesIncludingRelativeOnes()
        {
            var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<url><loc>https://catalog.test/radio/europa-plus</loc></url>" +
                "<url><loc>/radio/russkoe</loc></url>" +
                "</urlset>";

            var result = new SitemapParser().Parse(xml, new Uri("https://catalog.test/sitemap.xml"));

            Assert.AreEqual(2, result.PageUrls.Count);
            Assert.AreEqual(0, result.SitemapUrls.Count);
            Assert.IsTrue(result.PageUrls.Any(uri =>
                uri.AbsoluteUri == "https://catalog.test/radio/europa-plus"));
            Assert.IsTrue(result.PageUrls.Any(uri =>
                uri.AbsoluteUri == "https://catalog.test/radio/russkoe"));
        }

        [TestMethod]
        public void SitemapParser_ReadsSitemapIndexChildren()
        {
            var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<sitemapindex xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">" +
                "<sitemap><loc>https://catalog.test/sitemap-1.xml</loc></sitemap>" +
                "<sitemap><loc>https://catalog.test/sitemap-2.xml</loc></sitemap>" +
                "</sitemapindex>";

            var result = new SitemapParser().Parse(xml, new Uri("https://catalog.test/sitemap.xml"));

            Assert.AreEqual(0, result.PageUrls.Count);
            Assert.AreEqual(2, result.SitemapUrls.Count);
            Assert.IsTrue(result.SitemapUrls.Any(uri =>
                uri.AbsoluteUri == "https://catalog.test/sitemap-1.xml"));
        }

        [TestMethod]
        public void SitemapParser_RejectsDtdAndExternalEntities()
        {
            var xml = "<?xml version=\"1.0\"?>" +
                "<!DOCTYPE urlset [<!ENTITY xxe SYSTEM \"file:///C:/Windows/win.ini\">]>" +
                "<urlset><url><loc>https://catalog.test/&xxe;</loc></url></urlset>";

            var result = new SitemapParser().Parse(xml, new Uri("https://catalog.test/sitemap.xml"));

            Assert.AreEqual(0, result.PageUrls.Count, "DTD и внешние сущности должны быть запрещены.");
            Assert.AreEqual(0, result.SitemapUrls.Count);
        }

        [TestMethod]
        public void SitemapParser_IgnoresBrokenXmlWithoutThrowing()
        {
            var result = new SitemapParser().Parse(
                "<urlset><url><loc>https://catalog.test/broken",
                new Uri("https://catalog.test/sitemap.xml"));

            Assert.AreEqual(0, result.PageUrls.Count);
            Assert.AreEqual(0, result.SitemapUrls.Count);
        }

        [TestMethod]
        public void SitemapParser_ReadsRobotsTxtSitemapLines()
        {
            var robots = "User-agent: *\nDisallow: /myfav\n" +
                "Sitemap: https://catalog.test/sitemap.xml\n" +
                "sitemap: /sitemap-2.xml\n";

            var result = new SitemapParser().ParseRobotsSitemaps(robots, new Uri("https://catalog.test/"));

            Assert.AreEqual(2, result.Count);
            Assert.IsTrue(result.Any(uri => uri.AbsoluteUri == "https://catalog.test/sitemap.xml"));
            Assert.IsTrue(result.Any(uri => uri.AbsoluteUri == "https://catalog.test/sitemap-2.xml"));
        }
    }
}
