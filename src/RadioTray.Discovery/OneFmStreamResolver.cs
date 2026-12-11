using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RadioTray.Core.Discovery;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Адаптер 1.FM: весь каталог станций отдаётся одним публичным GET-эндпоинтом.
    /// Повторяет прежнюю логику движка; внешние JavaScript-файлы этого сайта не обходятся.
    /// </summary>
    public sealed class OneFmStreamResolver : IStreamResolver
    {
        public string Name => "1.FM public API";

        public bool ReplacesScriptAnalysis => true;

        public bool CanResolve(Uri pageUri)
        {
            if (pageUri == null) return false;
            return string.Equals(pageUri.Host, "1.fm", StringComparison.OrdinalIgnoreCase) ||
                   pageUri.Host.EndsWith(".1.fm", StringComparison.OrdinalIgnoreCase);
        }

        public async Task<IList<StationCandidate>> ResolveAsync(
            StreamResolverContext context, CancellationToken cancellationToken)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));

            var apiUri = new Uri("https://api.1cloud.fm/api/channels?optimized=true");
            if (context.Budget.Visited.Contains(apiUri.AbsoluteUri))
                return new List<StationCandidate>();

            if (context.Budget.Visited.Count >= Math.Max(1, context.Options.MaxRequests))
            {
                context.Warnings.Add("Не удалось запросить каталог 1.FM: достигнут лимит HTTP-запросов.");
                return new List<StationCandidate>();
            }

            context.Budget.Visited.Add(apiUri.AbsoluteUri);
            try
            {
                var document = await context.Http.GetAsync(apiUri, context.Options.MaxPageBytes, cancellationToken)
                    .ConfigureAwait(false);
                var candidates = OneFmCatalogParser.Parse(document.GetText(), context.PageUri);
                if (candidates.Count == 0)
                    context.Warnings.Add("API 1.FM ответил, но в каталоге не найдено ни одного канала с адресом потока.");
                return candidates;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                context.Warnings.Add("Не удалось получить каталог 1.FM: " + ex.Message);
                return new List<StationCandidate>();
            }
        }
    }
}
