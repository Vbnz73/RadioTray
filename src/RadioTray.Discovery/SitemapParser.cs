using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace RadioTray.Discovery
{
    /// <summary>Результат разбора одного файла sitemap.</summary>
    public sealed class SitemapDocument
    {
        public SitemapDocument()
        {
            PageUrls = new List<Uri>();
            SitemapUrls = new List<Uri>();
        }

        /// <summary>URL-страниц из urlset.</summary>
        public IList<Uri> PageUrls { get; }

        /// <summary>URL дочерних sitemap из sitemap index.</summary>
        public IList<Uri> SitemapUrls { get; }
    }

    /// <summary>
    /// Разбирает robots.txt (строки Sitemap:) и XML sitemap (urlset и sitemap index).
    /// XML обрабатывается безопасно: DTD и внешние сущности запрещены.
    /// </summary>
    public sealed class SitemapParser
    {
        private const int MaxXmlCharacters = 4 * 1024 * 1024;

        /// <summary>Извлекает адреса sitemap из текста robots.txt.</summary>
        public IList<Uri> ParseRobotsSitemaps(string robotsText, Uri baseUri)
        {
            var result = new List<Uri>();
            if (string.IsNullOrWhiteSpace(robotsText) || baseUri == null)
                return result;

            foreach (var rawLine in robotsText.Replace("\r", string.Empty).Split('\n'))
            {
                var line = rawLine.Trim();
                if (!line.StartsWith("sitemap:", StringComparison.OrdinalIgnoreCase))
                    continue;

                var value = line.Substring("sitemap:".Length).Trim();
                if (HtmlDiscoveryParser.TryResolveHttpUrl(value, baseUri, out var sitemapUri) &&
                    !result.Any(existing => string.Equals(existing.AbsoluteUri, sitemapUri.AbsoluteUri,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(sitemapUri);
                }
            }

            return result;
        }

        /// <summary>Разбирает XML sitemap: urlset с страницами либо sitemap index с дочерними файлами.</summary>
        public SitemapDocument Parse(string xml, Uri sitemapUri)
        {
            var result = new SitemapDocument();
            if (string.IsNullOrWhiteSpace(xml) || sitemapUri == null)
                return result;

            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreComments = true,
                    IgnoreWhitespace = true,
                    MaxCharactersInDocument = MaxXmlCharacters
                };

                XDocument document;
                using (var input = new StringReader(xml))
                using (var reader = XmlReader.Create(input, settings))
                    document = XDocument.Load(reader);

                var root = document.Root;
                if (root == null)
                    return result;

                var rootName = root.Name.LocalName.ToLowerInvariant();
                if (rootName != "urlset" && rootName != "sitemapindex")
                    return result;

                var target = rootName == "sitemapindex" ? result.SitemapUrls : result.PageUrls;
                foreach (var location in root.Descendants().Where(element =>
                    element.Name.LocalName.Equals("loc", StringComparison.OrdinalIgnoreCase)))
                {
                    if (HtmlDiscoveryParser.TryResolveHttpUrl(location.Value.Trim(), sitemapUri, out var pageUri) &&
                        !target.Any(existing => string.Equals(existing.AbsoluteUri, pageUri.AbsoluteUri,
                            StringComparison.OrdinalIgnoreCase)))
                    {
                        target.Add(pageUri);
                    }
                }

                return result;
            }
            catch (XmlException)
            {
                // Повреждённый или неподдерживаемый XML не должен останавливать весь анализ.
                return new SitemapDocument();
            }
        }
    }
}
