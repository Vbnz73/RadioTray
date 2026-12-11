using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RadioTray.Core.Discovery;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Точка расширения Discovery: особый источник кандидатов для конкретного сайта или провайдера
    /// (например, публичный каталог 1.FM). Позволяет добавлять адаптеры без изменения ядра движка.
    /// </summary>
    public interface IStreamResolver
    {
        /// <summary>Человекочитаемое имя адаптера для диагностики.</summary>
        string Name { get; }

        /// <summary>
        /// true — адаптер полностью заменяет обход внешних JavaScript-файлов этой страницы
        /// (модель 1.FM: весь каталог приходит из одного API).
        /// </summary>
        bool ReplacesScriptAnalysis { get; }

        /// <summary>Подходит ли адаптер для данной страницы.</summary>
        bool CanResolve(Uri pageUri);

        /// <summary>Возвращает кандидатов; диагностические сообщения — в context.Warnings.</summary>
        Task<IList<StationCandidate>> ResolveAsync(StreamResolverContext context, CancellationToken cancellationToken);
    }

    /// <summary>Контекст безопасного запроса источника кандидатов.</summary>
    public sealed class StreamResolverContext
    {
        public StreamResolverContext(
            Uri pageUri,
            string html,
            IDiscoveryHttpClient http,
            DiscoveryOptions options,
            IList<string> warnings,
            CrawlBudget budget,
            IList<Uri> apiEndpoints)
        {
            PageUri = pageUri ?? throw new ArgumentNullException(nameof(pageUri));
            Html = html ?? string.Empty;
            Http = http ?? throw new ArgumentNullException(nameof(http));
            Options = options ?? throw new ArgumentNullException(nameof(options));
            Warnings = warnings ?? throw new ArgumentNullException(nameof(warnings));
            Budget = budget ?? throw new ArgumentNullException(nameof(budget));
            ApiEndpoints = apiEndpoints ?? new List<Uri>();
        }

        /// <summary>Страница, для которой запрашивается источник (после редиректов).</summary>
        public Uri PageUri { get; }

        /// <summary>Текст страницы или JavaScript-модуля.</summary>
        public string Html { get; }

        public IDiscoveryHttpClient Http { get; }

        public DiscoveryOptions Options { get; }

        public IList<string> Warnings { get; }

        public CrawlBudget Budget { get; }

        /// <summary>GET-эндпоинты, обнаруженные в HTML и JavaScript этой страницы.</summary>
        public IList<Uri> ApiEndpoints { get; }
    }
}
