using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery
{
    /// <summary>
    /// HTML, iframe, подключённые JavaScript-файлы, прямые аудиоресурсы и плейлисты,
    /// ограниченный обход каталога по sitemap и внутренним ссылкам, безопасные GET-эндпоинты
    /// и адаптеры провайдеров. JavaScript не исполняется: анализируются только конфигурации,
    /// известные шаблоны плееров и явно указанные GET-эндпоинты.
    /// </summary>
    public sealed class RadioDiscoveryEngine
    {
        private readonly IDiscoveryHttpClient _http;
        private readonly DiscoveryOptions _options;
        private readonly HtmlDiscoveryParser _htmlParser;
        private readonly PlaylistParser _playlistParser;
        private readonly JavaScriptDiscoveryParser _javascriptParser;
        private readonly SitemapParser _sitemapParser;
        private readonly IList<IStreamResolver> _resolvers;

        private const int MaxRobotsBytes = 64 * 1024;
        private const string NoStreamOnPageWarning =
            "не удалось обнаружить поток";
        private const string NoStationsWarning =
            "Не удалось обнаружить ни одной станции или потока.";

        /// <summary>Единый текст предупреждения при исчерпании общего бюджета MaxRequests.</summary>
        private const string RequestsLimitWarning =
            "Достигнут лимит количества страниц и плейлистов для одного анализа.";

        public RadioDiscoveryEngine(
            IDiscoveryHttpClient http,
            DiscoveryOptions? options = null,
            HtmlDiscoveryParser? htmlParser = null,
            PlaylistParser? playlistParser = null,
            JavaScriptDiscoveryParser? javascriptParser = null,
            IList<IStreamResolver>? resolvers = null)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _options = options ?? new DiscoveryOptions();
            _htmlParser = htmlParser ?? new HtmlDiscoveryParser();
            _playlistParser = playlistParser ?? new PlaylistParser();
            _javascriptParser = javascriptParser ?? new JavaScriptDiscoveryParser();
            _sitemapParser = new SitemapParser();
            _resolvers = resolvers ?? new List<IStreamResolver>
            {
                new OneOhOneRuStreamResolver(),
                new OneFmStreamResolver(),
                new DiFmStreamResolver(),
                new TheRadioStreamResolver(),
                new JsonApiResolver()
            };
        }

        public async Task<DiscoveryRunResult> DiscoverAsync(string inputUrl, CancellationToken cancellationToken)
        {
            var session = new DiscoverySession { InputUrl = inputUrl ?? string.Empty };
            var warnings = new List<string>();

            if (!Uri.TryCreate(inputUrl, UriKind.Absolute, out var startUri) ||
                (startUri.Scheme != Uri.UriSchemeHttp && startUri.Scheme != Uri.UriSchemeHttps))
            {
                session.Status = DiscoverySessionStatus.Failed;
                session.CompletedAtUtc = DateTime.UtcNow;
                warnings.Add("Введите полный адрес сайта или потока, начинающийся с http:// или https://.");
                return new DiscoveryRunResult(session, warnings);
            }

            try
            {
                var budget = new CrawlBudget(_options.MaxRequests);

                // DI.FM: сначала читаем публичный каталог каналов напрямую.
                // Главная страница DI.FM может быть динамической или недоступной для
                // простого HTML-анализатора; обнаружение каналов не должно зависеть от неё.
                var diFmResolver = _resolvers.OfType<DiFmStreamResolver>()
                    .FirstOrDefault(resolver => resolver.CanResolve(startUri));
                if (diFmResolver != null)
                {
                    var diFmContext = new StreamResolverContext(startUri, string.Empty, _http,
                        _options, warnings, budget, new List<Uri>());
                    var diFmCandidates = await diFmResolver.ResolveAsync(diFmContext, cancellationToken)
                        .ConfigureAwait(false);
                    if (diFmCandidates.Count > 0)
                    {
                        await ProcessCandidatesAsync(diFmCandidates, session, warnings, budget, 0, 0,
                            cancellationToken).ConfigureAwait(false);
                    }
                }

                var startResult = await DiscoverUriAsync(startUri, session, warnings, budget, 0, 0,
                    suppressNoStreamWarning: true, cancellationToken).ConfigureAwait(false);

                // Этап A: ограниченный обход каталога — внутренние ссылки и sitemap выполняются
                // всегда при HTML-стартовой странице, в том числе при частичных результатах:
                // другие станции могут быть указаны только в sitemap.
                if (startResult != null && startResult.Html != null)
                    await DiscoverCatalogAsync(startUri, startResult, session, warnings, budget,
                        cancellationToken).ConfigureAwait(false);

                if (session.Candidates.Count == 0)
                {
                    if (!warnings.Any(warning =>
                        warning.IndexOf(NoStreamOnPageWarning, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        warnings.Add("На странице " + startUri.Host + " не удалось обнаружить поток. " +
                            "Проверены HTML, подключённые JavaScript-файлы, sitemap и ссылки каталога; " +
                            "возможно, плеер загружает эфир через API или требует исполнения JavaScript.");
                    }

                    if (!warnings.Contains(NoStationsWarning))
                        warnings.Add(NoStationsWarning);
                }

                session.Status = warnings.Count == 0
                    ? DiscoverySessionStatus.Completed
                    : DiscoverySessionStatus.CompletedWithWarnings;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                session.Status = DiscoverySessionStatus.Cancelled;
                warnings.Add("Анализ отменён.");
            }
            catch (OperationCanceledException ex)
            {
                // OCE при неотменённом пользовательском токене — внутренняя отмена (HTTP timeout),
                // а не отмена пользователя: сеанс не получает статус Cancelled.
                session.Status = DiscoverySessionStatus.Failed;
                warnings.Add("Не удалось завершить анализ (внутренний тайм-аут запроса): " + ex.Message);
            }
            catch (Exception ex)
            {
                session.Status = DiscoverySessionStatus.Failed;
                warnings.Add("Не удалось завершить анализ: " + ex.Message);
            }

            session.CompletedAtUtc = DateTime.UtcNow;
            return new DiscoveryRunResult(session, warnings);
        }

        /// <summary>Результат загрузки страницы: итоговый адрес и HTML (только для HTML-страниц).</summary>
        private sealed class PageLoadResult
        {
            public Uri FinalUri { get; set; } = null!;
            public string? Html { get; set; }
        }

        private async Task<PageLoadResult?> DiscoverUriAsync(
            Uri uri,
            DiscoverySession session,
            IList<string> warnings,
            CrawlBudget budget,
            int iframeDepth,
            int playlistDepth,
            bool suppressNoStreamWarning,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Дедупликация: повторный URL не расходует бюджет и не выполняет новый запрос.
            if (!budget.TryVisit(uri.AbsoluteUri))
                return null;

            // Единый общий бюджет: ровно один слот на один вызов GetAsync, без off-by-one.
            if (!budget.TryBeginRequest())
            {
                AddWarning(warnings, RequestsLimitWarning);
                return null;
            }

            DiscoveryHttpDocument document;
            try
            {
                var limit = IsPlaylistUri(uri) ? _options.MaxPlaylistBytes : _options.MaxPageBytes;
                // Первый сетевой ход оплачивается здесь; redirect-хопы клиент запрашивает сам.
                document = await _http.GetAsync(uri, limit, cancellationToken, budget.TryBeginRequest)
                    .ConfigureAwait(false);
                budget.TryVisit(document.FinalUri.AbsoluteUri);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Внутренняя отмена при неотменённом пользовательском токене (HTTP timeout) —
                // ошибка этого запроса, а не отмена всего анализа.
                warnings.Add(uri.Host + ": " + ex.Message);
                return null;
            }
            catch (OperationCanceledException)
            {
                // Пользовательская отмена: пробрасывается наверх, статус сеанса становится Cancelled.
                throw;
            }
            catch (Exception ex)
            {
                warnings.Add(uri.Host + ": " + ex.Message);
                return null;
            }

            var text = document.GetText();
            var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            var isPlaylist = IsPlaylistContent(trimmed, document.ContentType, document.FinalUri);
            if (isPlaylist)
            {
                var parsed = _playlistParser.Parse(trimmed, document.FinalUri);
                if (parsed.Count == 0)
                    warnings.Add("Плейлист " + document.FinalUri + " не содержит распознанных HTTP-потоков.");
                else
                    await ProcessCandidatesAsync(parsed, session, warnings, budget, iframeDepth,
                        playlistDepth, cancellationToken).ConfigureAwait(false);
                return new PageLoadResult { FinalUri = document.FinalUri };
            }

            if (IsAudioContent(document.ContentType, document.FinalUri))
            {
                MergeCandidate(session, CreateDirectCandidate(document), warnings);
                return new PageLoadResult { FinalUri = document.FinalUri };
            }

            if (IsHtmlContent(text, document.ContentType))
            {
                var candidatesBeforePage = session.Candidates.Count;
                var candidates = _htmlParser.Parse(text, document.FinalUri);
                if (candidates.Count > 0)
                    await ProcessCandidatesAsync(candidates, session, warnings, budget, iframeDepth,
                        playlistDepth, cancellationToken).ConfigureAwait(false);

                // Этап C: GET-эндпоинты, явно указанные в HTML этой страницы (включая inline JavaScript).
                var apiEndpoints = JsonApiResolver.FindEndpoints(text, document.FinalUri, warnings);

                // Этап D: адаптеры провайдеров. Адаптер с ReplacesScriptAnalysis заменяет
                // обход внешних JavaScript-файлов (модель 1.FM).
                var replacesScripts = _resolvers.Any(resolver =>
                    resolver.CanResolve(document.FinalUri) && resolver.ReplacesScriptAnalysis);

                if (!replacesScripts)
                    await DiscoverScriptsAsync(text, document.FinalUri, session, warnings, budget,
                        iframeDepth, playlistDepth, apiEndpoints, cancellationToken).ConfigureAwait(false);

                var resolverContext = new StreamResolverContext(document.FinalUri, text, _http, _options,
                    warnings, budget, apiEndpoints);
                foreach (var resolver in _resolvers)
                {
                    if (!resolver.CanResolve(document.FinalUri))
                        continue;

                    var resolved = await resolver.ResolveAsync(resolverContext, cancellationToken)
                        .ConfigureAwait(false);
                    if (resolved.Count > 0)
                        await ProcessCandidatesAsync(resolved, session, warnings, budget, iframeDepth,
                            playlistDepth, cancellationToken).ConfigureAwait(false);
                }

                if (!suppressNoStreamWarning && session.Candidates.Count == candidatesBeforePage)
                    warnings.Add("На странице " + document.FinalUri.Host + " не удалось обнаружить поток. " +
                        "Проверены HTML и подключённые JavaScript-файлы; возможно, плеер загружает эфир через API или требует исполнения JavaScript.");

                if (iframeDepth < _options.MaxIframeDepth)
                {
                    foreach (var frameUri in _htmlParser.GetFrameUris(text, document.FinalUri))
                        await DiscoverUriAsync(frameUri, session, warnings, budget, iframeDepth + 1,
                            playlistDepth, suppressNoStreamWarning: false, cancellationToken)
                            .ConfigureAwait(false);
                }

                return new PageLoadResult { FinalUri = document.FinalUri, Html = text };
            }

            warnings.Add("Получен неизвестный тип содержимого от " + document.FinalUri.Host +
                " (" + (string.IsNullOrWhiteSpace(document.ContentType) ? "тип не указан" : document.ContentType) + ").");
            return new PageLoadResult { FinalUri = document.FinalUri };
        }

        private async Task DiscoverScriptsAsync(
            string html,
            Uri pageUri,
            DiscoverySession session,
            IList<string> warnings,
            CrawlBudget budget,
            int iframeDepth,
            int playlistDepth,
            IList<Uri> apiEndpoints,
            CancellationToken cancellationToken)
        {
            // Обходим preload-модули и ограниченное число динамически подключаемых JS-чанков.
            var queue = new Queue<Tuple<Uri, int>>();
            foreach (var uri in _htmlParser.GetScriptUris(html, pageUri))
                queue.Enqueue(Tuple.Create(uri, 0));

            var processed = 0;
            var maxScripts = Math.Max(0, _options.MaxScriptsPerPage);
            var maxDepth = Math.Max(0, _options.MaxScriptDepth);

            while (queue.Count > 0 && processed < maxScripts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = queue.Dequeue();
                var scriptUri = item.Item1;
                var depth = item.Item2;

                if (!budget.TryVisit(scriptUri.AbsoluteUri))
                    continue;

                if (!budget.TryBeginRequest())
                {
                    AddWarning(warnings, RequestsLimitWarning);
                    break;
                }

                processed++;
                try
                {
                    var document = await _http.GetAsync(scriptUri, _options.MaxScriptBytes,
                        cancellationToken, budget.TryBeginRequest).ConfigureAwait(false);
                    budget.TryVisit(document.FinalUri.AbsoluteUri);
                    var scriptText = document.GetText();

                    // Этап C: GET-эндпоинты, указанные во внешнем JavaScript-файле.
                    foreach (var endpoint in JsonApiResolver.FindEndpoints(scriptText, document.FinalUri, warnings))
                    {
                        if (!apiEndpoints.Any(existing => string.Equals(existing.AbsoluteUri,
                            endpoint.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                        {
                            apiEndpoints.Add(endpoint);
                        }
                    }

                    var scriptCandidates = _javascriptParser.Parse(
                        scriptText, document.FinalUri, pageUri, _htmlParser.GetPageTitle(html, pageUri));

                    if (scriptCandidates.Count > 0)
                        await ProcessCandidatesAsync(scriptCandidates, session, warnings, budget,
                            iframeDepth, playlistDepth, cancellationToken).ConfigureAwait(false);

                    if (depth < maxDepth)
                    {
                        foreach (var nestedUri in _htmlParser.GetReferencedScriptUris(scriptText, document.FinalUri))
                        {
                            if (!budget.Visited.Contains(nestedUri.AbsoluteUri))
                                queue.Enqueue(Tuple.Create(nestedUri, depth + 1));
                        }
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Timeout отдельного модуля не должен останавливать поиск по остальным файлам.
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Ошибка отдельного модуля не должна останавливать поиск по остальным файлам сайта.
                }
            }
        }

        /// <summary>
        /// Этап A: ограниченный обход каталога. Сначала — ссылки карточек стартовой страницы,
        /// затем URL из sitemap; только исходный origin, с лимитами и защитой от циклов.
        /// </summary>
        private async Task DiscoverCatalogAsync(
            Uri startUri,
            PageLoadResult startResult,
            DiscoverySession session,
            IList<string> warnings,
            CrawlBudget budget,
            CancellationToken cancellationToken)
        {
            if (budget.IsExhausted())
            {
                AddWarning(warnings, RequestsLimitWarning);
                return;
            }

            var links = startResult.Html != null
                ? _htmlParser.GetLinkUris(startResult.Html, startResult.FinalUri)
                : new List<Uri>();

            // Sitemap обходится и при частичных результатах: другие станции могут быть
            // указаны только в sitemap (лимиты и общий бюджет действуют как обычно).
            var sitemapUrls = await CollectSitemapUrisAsync(startUri, budget, warnings, cancellationToken)
                .ConfigureAwait(false);

            var queue = new Queue<Tuple<Uri, int>>();
            var enqueued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Enqueue(IEnumerable<Uri> uris, int depth)
            {
                foreach (var candidate in CatalogUrlPolicy.SortStationFirst(uris))
                {
                    if (!CatalogUrlPolicy.IsSameOrigin(candidate, startUri))
                        continue;
                    if (CatalogUrlPolicy.IsExcludedPath(candidate))
                        continue;

                    var normalized = CatalogUrlPolicy.Normalize(candidate);
                    if (enqueued.Add(normalized.AbsoluteUri))
                        queue.Enqueue(Tuple.Create(normalized, depth));
                }
            }

            Enqueue(links, 1);
            Enqueue(sitemapUrls, 1);

            var limitReached = false;
            while (queue.Count > 0 && !limitReached)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (budget.IsExhausted())
                {
                    AddWarning(warnings, RequestsLimitWarning);
                    break;
                }

                if (budget.CatalogPagesUsed >= Math.Max(1, _options.MaxCatalogPages))
                {
                    limitReached = true;
                    break;
                }

                var item = queue.Dequeue();
                var pageUri = item.Item1;
                var depth = item.Item2;

                if (budget.Visited.Contains(pageUri.AbsoluteUri))
                    continue;

                budget.CatalogPagesUsed++;
                var loaded = await DiscoverUriAsync(pageUri, session, warnings, budget, 0, 0,
                    suppressNoStreamWarning: true, cancellationToken).ConfigureAwait(false);

                // Ссылки добавляем и со страниц, где поток уже найден: страница станции может
                // вести к другим станциям каталога. Расширение ограничено лимитами глубины,
                // страниц каталога и общего бюджета запросов — обход не становится бесконтрольным.
                if (loaded != null && loaded.Html != null &&
                    depth < Math.Max(0, _options.MaxCatalogDepth))
                {
                    Enqueue(_htmlParser.GetLinkUris(loaded.Html, loaded.FinalUri), depth + 1);
                }
            }

            if (limitReached)
            {
                var warning = "Достигнут лимит обхода каталога (" +
                    Math.Max(1, _options.MaxCatalogPages) + " страниц). Часть ссылок не была проверена.";
                if (!warnings.Contains(warning))
                    warnings.Add(warning);
            }
        }

        /// <summary>Собирает URL-страниц из robots.txt и sitemap (включая sitemap index) в пределах лимитов.</summary>
        private async Task<IList<Uri>> CollectSitemapUrisAsync(
            Uri startUri,
            CrawlBudget budget,
            IList<string> warnings,
            CancellationToken cancellationToken)
        {
            var discovered = new List<Uri>();
            var authority = startUri.GetLeftPart(UriPartial.Authority);

            // robots.txt опционален: его отсутствие — норма, а не ошибка анализа.
            // Запрос robots учитывается в общем бюджете наравне со страницами.
            try
            {
                var robotsUri = new Uri(authority + "/robots.txt");
                if (budget.TryVisit(robotsUri.AbsoluteUri))
                {
                    if (!budget.TryBeginRequest())
                    {
                        AddWarning(warnings, RequestsLimitWarning);
                    }
                    else
                    {
                        var robots = await _http.GetAsync(robotsUri, MaxRobotsBytes,
                            cancellationToken, budget.TryBeginRequest).ConfigureAwait(false);
                        foreach (var sitemapUri in _sitemapParser.ParseRobotsSitemaps(robots.GetText(), robots.FinalUri))
                            discovered.Add(sitemapUri);
                    }
                }
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Timeout robots.txt — предупреждение: robots опционален, обход продолжается.
                AddWarning(warnings, "robots.txt не получен: " + ex.Message);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (TimeoutException ex)
            {
                AddWarning(warnings, "robots.txt не получен: " + ex.Message);
            }
            catch
            {
                // robots.txt недоступен — используем стандартный адрес sitemap.xml.
            }

            if (discovered.Count == 0)
                discovered.Add(new Uri(authority + "/sitemap.xml"));

            var pending = new Queue<Uri>(discovered);
            var pages = new List<Uri>();
            var seenSitemaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sitemapUrlLimitReached = false;

            while (pending.Count > 0 && !sitemapUrlLimitReached &&
                   budget.SitemapsUsed < Math.Max(1, _options.MaxSitemaps))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (budget.IsExhausted())
                {
                    AddWarning(warnings, RequestsLimitWarning);
                    break;
                }

                var sitemapUri = CatalogUrlPolicy.Normalize(pending.Dequeue());
                if (!seenSitemaps.Add(sitemapUri.AbsoluteUri))
                    continue;

                if (!CatalogUrlPolicy.IsSameOrigin(sitemapUri, startUri))
                {
                    var warning = "Sitemap пропущен (другой origin): " +
                        sitemapUri.GetLeftPart(UriPartial.Authority);
                    if (!warnings.Contains(warning)) warnings.Add(warning);
                    continue;
                }

                if (!budget.TryVisit(sitemapUri.AbsoluteUri))
                    continue;

                if (!budget.TryBeginRequest())
                {
                    AddWarning(warnings, RequestsLimitWarning);
                    break;
                }

                budget.SitemapsUsed++;
                SitemapDocument parsed;
                try
                {
                    var document = await _http.GetAsync(sitemapUri, _options.MaxPageBytes,
                        cancellationToken, budget.TryBeginRequest).ConfigureAwait(false);
                    budget.TryVisit(document.FinalUri.AbsoluteUri);
                    parsed = _sitemapParser.Parse(document.GetText(), document.FinalUri);
                }
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // Timeout sitemap — предупреждение, обход продолжается.
                    var warning = "Не удалось получить Sitemap (" + sitemapUri.Host + "): " + ex.Message;
                    if (!warnings.Contains(warning)) warnings.Add(warning);
                    continue;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var warning = "Не удалось получить Sitemap (" + sitemapUri.Host + "): " + ex.Message;
                    if (!warnings.Contains(warning)) warnings.Add(warning);
                    continue;
                }

                if (parsed.PageUrls.Count == 0 && parsed.SitemapUrls.Count == 0)
                {
                    var warning = "Sitemap не содержит URL: " + sitemapUri.AbsoluteUri;
                    if (!warnings.Contains(warning)) warnings.Add(warning);
                }

                foreach (var child in parsed.SitemapUrls)
                    pending.Enqueue(child);

                foreach (var page in parsed.PageUrls)
                {
                    if (budget.SitemapUrlsUsed >= Math.Max(1, _options.MaxSitemapUrls))
                    {
                        sitemapUrlLimitReached = true;
                        break;
                    }

                    budget.SitemapUrlsUsed++;
                    pages.Add(page);
                }
            }

            if (sitemapUrlLimitReached)
            {
                var warning = "Достигнут лимит URL из sitemap (" +
                    Math.Max(1, _options.MaxSitemapUrls) + ").";
                if (!warnings.Contains(warning)) warnings.Add(warning);
            }

            if (pending.Count > 0 && budget.SitemapsUsed >= Math.Max(1, _options.MaxSitemaps))
            {
                var warning = "Достигнут лимит количества sitemap (" +
                    Math.Max(1, _options.MaxSitemaps) + ").";
                if (!warnings.Contains(warning)) warnings.Add(warning);
            }

            return pages;
        }

        private async Task ProcessCandidatesAsync(
            IList<StationCandidate> candidates,
            DiscoverySession session,
            IList<string> warnings,
            CrawlBudget budget,
            int iframeDepth,
            int playlistDepth,
            CancellationToken cancellationToken)
        {
            foreach (var candidate in candidates)
            {
                var playable = new StationCandidate
                {
                    Id = candidate.Id,
                    Name = candidate.Name,
                    Description = candidate.Description,
                    SuggestedBroadcasterName = candidate.SuggestedBroadcasterName,
                    CountryCode = candidate.CountryCode,
                    LanguageCode = candidate.LanguageCode,
                    WebsiteUrl = candidate.WebsiteUrl,
                    LogoUrl = candidate.LogoUrl
                };

                foreach (var genreName in candidate.GenreNames)
                    playable.GenreNames.Add(genreName);
                foreach (var evidence in candidate.Evidence)
                    playable.Evidence.Add(evidence);

                var nestedPlaylists = new List<StreamCandidate>();
                foreach (var stream in candidate.Streams)
                {
                    if (stream.ExpandPlaylist && IsExpandablePlaylist(stream.Format) && playlistDepth < _options.MaxPlaylistDepth)
                        nestedPlaylists.Add(stream);
                    else
                        playable.Streams.Add(stream);
                }

                // Файлы-каталоги не выдаём за отдельные радиостанции, если удалось раскрыть их содержимое.
                if (playable.Streams.Count > 0)
                    MergeCandidate(session, playable, warnings);

                foreach (var stream in nestedPlaylists)
                {
                    if (Uri.TryCreate(stream.Url, UriKind.Absolute, out var nestedUri))
                        await DiscoverUriAsync(nestedUri, session, warnings, budget, iframeDepth,
                            playlistDepth + 1, suppressNoStreamWarning: false, cancellationToken)
                            .ConfigureAwait(false);
                }
            }
        }

        /// <summary>Добавляет предупреждение один раз (дедупликация диагностических сообщений).</summary>
        private static void AddWarning(IList<string> warnings, string warning)
        {
            if (!warnings.Contains(warning))
                warnings.Add(warning);
        }

        private static bool IsExpandablePlaylist(StreamFormat format)
        {
            return format == StreamFormat.M3U || format == StreamFormat.PLS ||
                   format == StreamFormat.XSPF || format == StreamFormat.WPL;
        }

        private static bool IsPlaylistUri(Uri uri)
        {
            var path = uri.AbsolutePath.ToLowerInvariant();
            return path.EndsWith(".m3u") || path.EndsWith(".m3u8") || path.EndsWith(".pls") ||
                   path.EndsWith(".xspf") || path.EndsWith(".wpl") || path.EndsWith(".asx");
        }

        private static bool IsPlaylistContent(string text, string contentType, Uri uri)
        {
            if (text.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase))
                return true;

            var type = contentType ?? string.Empty;
            if (type.IndexOf("mpegurl", StringComparison.OrdinalIgnoreCase) >= 0 ||
                type.IndexOf("scpls", StringComparison.OrdinalIgnoreCase) >= 0 ||
                type.IndexOf("xspf", StringComparison.OrdinalIgnoreCase) >= 0 ||
                type.IndexOf("asx", StringComparison.OrdinalIgnoreCase) >= 0 ||
                type.IndexOf("smil", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            var path = uri.AbsolutePath.ToLowerInvariant();
            return path.EndsWith(".m3u") || path.EndsWith(".m3u8") || path.EndsWith(".pls") ||
                   path.EndsWith(".xspf") || path.EndsWith(".wpl") || path.EndsWith(".asx");
        }

        private static bool IsAudioContent(string contentType, Uri uri)
        {
            if ((contentType ?? string.Empty).StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                return true;

            var path = uri.AbsolutePath.ToLowerInvariant();
            return path.EndsWith(".mp3") || path.EndsWith(".aac") || path.EndsWith(".aacp") ||
                   path.EndsWith(".m4a") || path.EndsWith(".ogg") || path.EndsWith(".oga") ||
                   path.EndsWith(".opus") || path.EndsWith(".flac");
        }

        private static bool IsHtmlContent(string text, string contentType)
        {
            if ((contentType ?? string.Empty).IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            var trimmed = (text ?? string.Empty).TrimStart();
            return trimmed.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("<head", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("<body", StringComparison.OrdinalIgnoreCase);
        }

        private static StationCandidate CreateDirectCandidate(DiscoveryHttpDocument document)
        {
            var uri = document.FinalUri;
            var fileName = uri.Segments.LastOrDefault()?.Trim('/');
            var name = string.IsNullOrWhiteSpace(fileName) ? uri.Host : Uri.UnescapeDataString(fileName);
            var candidate = new StationCandidate
            {
                Name = name,
                WebsiteUrl = uri.GetLeftPart(UriPartial.Authority)
            };
            candidate.Streams.Add(new StreamCandidate
            {
                Url = uri.AbsoluteUri,
                Label = name,
                Format = HtmlDiscoveryParser.DetectFormat(uri, document.ContentType),
                MimeType = string.IsNullOrWhiteSpace(document.ContentType) ? null : document.ContentType,
                FoundOnPageUrl = uri.AbsoluteUri,
                Method = DiscoveryMethod.DirectUrl,
                Confidence = 0.9
            });
            candidate.Evidence.Add(new DiscoveryEvidence
            {
                SourceUrl = uri.AbsoluteUri,
                Method = DiscoveryMethod.DirectUrl,
                Explanation = "Пользователь указал прямой аудиоресурс.",
                Confidence = 0.9
            });
            return candidate;
        }

        private void MergeCandidate(DiscoverySession session, StationCandidate incoming, IList<string> warnings)
        {
            // Не объединяем разные станции только потому, что у них совпали названия.
            // Надёжный признак совпадения на этом этапе — общий адрес потока.
            var existing = session.Candidates.FirstOrDefault(candidate =>
                candidate.Streams.Any(existingStream => incoming.Streams.Any(incomingStream =>
                    string.Equals(existingStream.Url, incomingStream.Url, StringComparison.OrdinalIgnoreCase))));

            if (existing == null)
            {
                if (session.Candidates.Count >= Math.Max(1, _options.MaxCandidates))
                {
                    const string warning = "Достигнут лимит количества найденных станций для одного анализа.";
                    if (!warnings.Contains(warning)) warnings.Add(warning);
                    return;
                }

                session.Candidates.Add(incoming);
                return;
            }

            foreach (var stream in incoming.Streams)
            {
                if (!existing.Streams.Any(item =>
                    string.Equals(item.Url, stream.Url, StringComparison.OrdinalIgnoreCase)))
                    existing.Streams.Add(stream);
            }

            foreach (var evidence in incoming.Evidence)
                existing.Evidence.Add(evidence);

            if (string.IsNullOrWhiteSpace(existing.WebsiteUrl))
                existing.WebsiteUrl = incoming.WebsiteUrl;
        }
    }
}
