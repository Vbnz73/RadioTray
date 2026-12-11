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
            if (!context.Budget.TryVisit(apiUri.AbsoluteUri))
                return new List<StationCandidate>();

            // Единый общий бюджет MaxRequests действует и на этот адаптер.
            if (!context.Budget.TryBeginRequest())
            {
                const string limitWarning =
                    "Достигнут лимит количества страниц и плейлистов для одного анализа.";
                if (!context.Warnings.Contains(limitWarning))
                    context.Warnings.Add(limitWarning);
                return new List<StationCandidate>();
            }

            try
            {
                var document = await context.Http.GetAsync(apiUri, context.Options.MaxPageBytes,
                    cancellationToken, context.Budget.TryBeginRequest).ConfigureAwait(false);
                context.Budget.TryVisit(document.FinalUri.AbsoluteUri);
                var candidates = OneFmCatalogParser.Parse(document.GetText(), context.PageUri);
                if (candidates.Count == 0)
                    context.Warnings.Add("API 1.FM ответил, но в каталоге не найдено ни одного канала с адресом потока.");
                return candidates;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Timeout запроса каталога 1.FM — предупреждение, а не отмена сеанса.
                context.Warnings.Add("Не удалось получить каталог 1.FM: " + ex.Message);
                return new List<StationCandidate>();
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
