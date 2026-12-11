using System;
using System.Collections.Generic;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Бюджет одного запуска анализа: посещённые адреса и счётчики ограниченных механизмов
    /// (каталог, sitemap, запросы к API). Общий лимит HTTP-запросов — MaxRequests через посещённые адреса.
    /// </summary>
    public sealed class CrawlBudget
    {
        public CrawlBudget(int maxRequests)
        {
            MaxRequests = Math.Max(1, maxRequests);
            Visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Нормализованные адреса, уже запрошенные или поставленные в очередь запроса.</summary>
        public ISet<string> Visited { get; }

        public int MaxRequests { get; }

        /// <summary>Использовано страниц каталога.</summary>
        public int CatalogPagesUsed { get; set; }

        /// <summary>Использовано файлов sitemap.</summary>
        public int SitemapsUsed { get; set; }

        /// <summary>Использовано URL-страниц, извлечённых из sitemap.</summary>
        public int SitemapUrlsUsed { get; set; }

        /// <summary>Использовано запросов к обнаруженным API-эндпоинтам.</summary>
        public int ApiRequestsUsed { get; set; }

        public bool TryVisit(string normalizedUrl)
        {
            return normalizedUrl != null && Visited.Add(normalizedUrl);
        }

        public bool IsExhausted()
        {
            return Visited.Count > MaxRequests;
        }
    }
}
