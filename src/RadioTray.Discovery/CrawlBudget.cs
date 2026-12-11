using System;
using System.Collections.Generic;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Единый бюджет одного запуска анализа: посещённые адреса (дедупликация и анти-циклы)
    /// и фактические сетевые ходы (общий лимит MaxRequests). Каждый вызов IDiscoveryHttpClient.GetAsync
    /// занимает ровно один слот через <see cref="TryBeginRequest"/>; внутренние переходы редиректов
    /// дозачитываются через <see cref="RecordRedirects"/> по данным ответа.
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

        /// <summary>Фактически начатые сетевые ходы (вызовы GetAsync + переходы редиректов).</summary>
        public int RequestsUsed { get; private set; }

        /// <summary>Использовано страниц каталога.</summary>
        public int CatalogPagesUsed { get; set; }

        /// <summary>Использовано файлов sitemap.</summary>
        public int SitemapsUsed { get; set; }

        /// <summary>Использовано URL-страниц, извлечённых из sitemap.</summary>
        public int SitemapUrlsUsed { get; set; }

        /// <summary>Использовано запросов к обнаруженным API-эндпоинтам.</summary>
        public int ApiRequestsUsed { get; set; }

        /// <summary>
        /// Дедупликация адреса: true — адрес новый и поставлен в очередь запроса.
        /// Повторный URL не создаёт новый сетевой ход и не расходует бюджет.
        /// </summary>
        public bool TryVisit(string normalizedUrl)
        {
            return normalizedUrl != null && Visited.Add(normalizedUrl);
        }

        /// <summary>
        /// Единая проверка и занятие одного слота общего бюджета непосредственно перед вызовом GetAsync.
        /// false — лимит исчерпан, сетевой запрос выполнять нельзя.
        /// </summary>
        public bool TryBeginRequest()
        {
            if (RequestsUsed >= MaxRequests)
                return false;

            RequestsUsed++;
            return true;
        }

        /// <summary>
        /// Дозачисляет переходы редиректов, выполненные HTTP-клиентом внутри одного вызова GetAsync,
        /// чтобы бюджет отражал фактическое число сетевых ходов, а не число начальных URL.
        /// </summary>
        public void RecordRedirects(int redirectCount)
        {
            if (redirectCount > 0)
                RequestsUsed += redirectCount;
        }

        public bool IsExhausted()
        {
            return RequestsUsed >= MaxRequests;
        }
    }
}
