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
    /// HTML, iframe, подключённые JavaScript-файлы, прямые аудиоресурсы и плейлисты.
    /// JavaScript не исполняется: анализируются только конфигурации и известные шаблоны плееров.
    /// </summary>
    public sealed class RadioDiscoveryEngine
    {
        private readonly IDiscoveryHttpClient _http;
        private readonly DiscoveryOptions _options;
        private readonly HtmlDiscoveryParser _htmlParser;
        private readonly PlaylistParser _playlistParser;
        private readonly JavaScriptDiscoveryParser _javascriptParser;

        public RadioDiscoveryEngine(
            IDiscoveryHttpClient http,
            DiscoveryOptions? options = null,
            HtmlDiscoveryParser? htmlParser = null,
            PlaylistParser? playlistParser = null,
            JavaScriptDiscoveryParser? javascriptParser = null)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _options = options ?? new DiscoveryOptions();
            _htmlParser = htmlParser ?? new HtmlDiscoveryParser();
            _playlistParser = playlistParser ?? new PlaylistParser();
            _javascriptParser = javascriptParser ?? new JavaScriptDiscoveryParser();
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
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                await DiscoverUriAsync(startUri, session, warnings, visited, 0, 0, cancellationToken).ConfigureAwait(false);
                if (session.Candidates.Count == 0 && warnings.Count == 0)
                    warnings.Add("Не удалось обнаружить ни одной станции или потока.");
                session.Status = warnings.Count == 0
                    ? DiscoverySessionStatus.Completed
                    : DiscoverySessionStatus.CompletedWithWarnings;
            }
            catch (OperationCanceledException)
            {
                session.Status = DiscoverySessionStatus.Cancelled;
                warnings.Add("Анализ отменён.");
            }
            catch (Exception ex)
            {
                session.Status = DiscoverySessionStatus.Failed;
                warnings.Add("Не удалось завершить анализ: " + ex.Message);
            }

            session.CompletedAtUtc = DateTime.UtcNow;
            return new DiscoveryRunResult(session, warnings);
        }

        private async Task DiscoverUriAsync(
            Uri uri,
            DiscoverySession session,
            IList<string> warnings,
            ISet<string> visited,
            int iframeDepth,
            int playlistDepth,
            CancellationToken cancellationToken)
        {
            if (!visited.Add(uri.AbsoluteUri))
                return;

            // Ограничиваем число уникальных сетевых запросов за один сеанс.
            if (visited.Count > Math.Max(1, _options.MaxRequests))
            {
                const string warning = "Достигнут лимит количества страниц и плейлистов для одного анализа.";
                if (!warnings.Contains(warning)) warnings.Add(warning);
                return;
            }

            DiscoveryHttpDocument document;
            try
            {
                var limit = IsPlaylistUri(uri) ? _options.MaxPlaylistBytes : _options.MaxPageBytes;
                document = await _http.GetAsync(uri, limit, cancellationToken).ConfigureAwait(false);
                visited.Add(document.FinalUri.AbsoluteUri);
            }
            catch (Exception ex)
            {
                warnings.Add(uri.Host + ": " + ex.Message);
                return;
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
                    await ProcessCandidatesAsync(parsed, session, warnings, visited, iframeDepth,
                        playlistDepth, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (IsAudioContent(document.ContentType, document.FinalUri))
            {
                MergeCandidate(session, CreateDirectCandidate(document), warnings);
                return;
            }

            if (IsHtmlContent(text, document.ContentType))
            {
                var candidatesBeforePage = session.Candidates.Count;
                var candidates = _htmlParser.Parse(text, document.FinalUri);
                if (candidates.Count > 0)
                    await ProcessCandidatesAsync(candidates, session, warnings, visited, iframeDepth,
                        playlistDepth, cancellationToken).ConfigureAwait(false);

                // 1.FM загружает весь каталог из отдельного публичного API.
                // Для этого сайта API надёжнее и быстрее полного обхода его JS-чанков.
                if (IsOneFmHost(document.FinalUri.Host))
                    await DiscoverOneFmCatalogAsync(document.FinalUri, session, warnings, visited,
                        iframeDepth, playlistDepth, cancellationToken).ConfigureAwait(false);
                else
                    await DiscoverScriptsAsync(text, document.FinalUri, session, warnings, visited,
                        iframeDepth, playlistDepth, cancellationToken).ConfigureAwait(false);

                if (session.Candidates.Count == candidatesBeforePage)
                    warnings.Add("На странице " + document.FinalUri.Host + " не удалось обнаружить поток. Проверены HTML и подключённые JavaScript-файлы; возможно, плеер загружает эфир через API или требует исполнения JavaScript.");

                if (iframeDepth < _options.MaxIframeDepth)
                {
                    foreach (var frameUri in _htmlParser.GetFrameUris(text, document.FinalUri))
                        await DiscoverUriAsync(frameUri, session, warnings, visited, iframeDepth + 1,
                            playlistDepth, cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            warnings.Add("Получен неизвестный тип содержимого от " + document.FinalUri.Host +
                " (" + (string.IsNullOrWhiteSpace(document.ContentType) ? "тип не указан" : document.ContentType) + ").");
        }

        private static bool IsOneFmHost(string host)
        {
            return string.Equals(host, "1.fm", StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith(".1.fm", StringComparison.OrdinalIgnoreCase);
        }

        private async Task DiscoverOneFmCatalogAsync(
            Uri pageUri,
            DiscoverySession session,
            IList<string> warnings,
            ISet<string> visited,
            int iframeDepth,
            int playlistDepth,
            CancellationToken cancellationToken)
        {
            var apiUri = new Uri("https://api.1cloud.fm/api/channels?optimized=true");
            if (visited.Contains(apiUri.AbsoluteUri))
                return;

            if (visited.Count >= Math.Max(1, _options.MaxRequests))
            {
                warnings.Add("Не удалось запросить каталог 1.FM: достигнут лимит HTTP-запросов.");
                return;
            }

            visited.Add(apiUri.AbsoluteUri);
            try
            {
                var document = await _http.GetAsync(apiUri, _options.MaxPageBytes, cancellationToken)
                    .ConfigureAwait(false);
                var candidates = OneFmCatalogParser.Parse(document.GetText(), pageUri);
                await ProcessCandidatesAsync(candidates, session, warnings, visited,
                    iframeDepth, playlistDepth, cancellationToken).ConfigureAwait(false);

                if (candidates.Count == 0)
                    warnings.Add("API 1.FM ответил, но в каталоге не найдено ни одного канала с адресом потока.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                warnings.Add("Не удалось получить каталог 1.FM: " + ex.Message);
            }
        }

        private async Task DiscoverScriptsAsync(
            string html,
            Uri pageUri,
            DiscoverySession session,
            IList<string> warnings,
            ISet<string> visited,
            int iframeDepth,
            int playlistDepth,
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

                if (visited.Contains(scriptUri.AbsoluteUri))
                    continue;

                if (visited.Count >= Math.Max(1, _options.MaxRequests))
                {
                    const string warning = "Достигнут общий лимит запросов при обходе JavaScript-модулей.";
                    if (!warnings.Contains(warning)) warnings.Add(warning);
                    break;
                }

                visited.Add(scriptUri.AbsoluteUri);
                processed++;
                try
                {
                    var document = await _http.GetAsync(scriptUri, _options.MaxScriptBytes, cancellationToken)
                        .ConfigureAwait(false);
                    visited.Add(document.FinalUri.AbsoluteUri);
                    var scriptText = document.GetText();

                    var scriptCandidates = _javascriptParser.Parse(
                        scriptText, document.FinalUri, pageUri, _htmlParser.GetPageTitle(html, pageUri));

                    if (scriptCandidates.Count > 0)
                        await ProcessCandidatesAsync(scriptCandidates, session, warnings, visited,
                            iframeDepth, playlistDepth, cancellationToken).ConfigureAwait(false);

                    if (depth < maxDepth)
                    {
                        foreach (var nestedUri in _htmlParser.GetReferencedScriptUris(scriptText, document.FinalUri))
                        {
                            if (!visited.Contains(nestedUri.AbsoluteUri))
                                queue.Enqueue(Tuple.Create(nestedUri, depth + 1));
                        }
                    }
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

        private async Task ProcessCandidatesAsync(
            IList<StationCandidate> candidates,
            DiscoverySession session,
            IList<string> warnings,
            ISet<string> visited,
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
                    if (IsExpandablePlaylist(stream.Format) && playlistDepth < _options.MaxPlaylistDepth)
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
                        await DiscoverUriAsync(nestedUri, session, warnings, visited, iframeDepth,
                            playlistDepth + 1, cancellationToken).ConfigureAwait(false);
                }
            }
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
