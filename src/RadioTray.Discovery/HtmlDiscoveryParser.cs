using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery
{
    /// <summary>Извлекает потоковые адреса из статического HTML без запуска JavaScript.</summary>
    public sealed class HtmlDiscoveryParser
    {
        // Абсолютные (https://...) и protocol-relative (//cdn.example/...) адреса,
        // включая экранированный вид JSON (https:\/\/...).
        private static readonly Regex ScriptUrlRegex =
            new Regex(@"(?:(?:https?:)?\\?/\\?/)[^""'\s<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public IList<Uri> GetFrameUris(string html, Uri pageUri)
        {
            if (html == null) throw new ArgumentNullException(nameof(html));
            if (pageUri == null) throw new ArgumentNullException(nameof(pageUri));

            var document = new HtmlParser().ParseDocument(html);
            var frames = new List<Uri>();
            foreach (var frame in document.QuerySelectorAll("iframe[src]"))
            {
                if (TryResolveHttpUrl(frame.GetAttribute("src"), pageUri, out var frameUri) &&
                    !frames.Any(existing => string.Equals(existing.AbsoluteUri, frameUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                    frames.Add(frameUri);
            }
            return frames;
        }

        public string GetPageTitle(string html, Uri pageUri)
        {
            if (html == null) throw new ArgumentNullException(nameof(html));
            if (pageUri == null) throw new ArgumentNullException(nameof(pageUri));

            var document = new HtmlParser().ParseDocument(html);
            return FirstNonEmpty(
                document.QuerySelector("meta[property='og:site_name']")?.GetAttribute("content"),
                document.QuerySelector("meta[property='og:title']")?.GetAttribute("content"),
                document.Title,
                pageUri.Host);
        }

        /// <summary>Возвращает адреса подключённых внешних JavaScript-файлов.</summary>
        public IList<Uri> GetScriptUris(string html, Uri pageUri)
        {
            if (html == null) throw new ArgumentNullException(nameof(html));
            if (pageUri == null) throw new ArgumentNullException(nameof(pageUri));

            var document = new HtmlParser().ParseDocument(html);
            var scripts = new List<Uri>();
            // Учитываем не только script src, но и preload-модули современных SPA (Vite/Webpack).
            foreach (var script in document.QuerySelectorAll(
                "script[src], link[rel='modulepreload'][href], link[rel='preload'][as='script'][href]"))
            {
                var raw = script.GetAttribute("src") ?? script.GetAttribute("href");
                if (TryResolveHttpUrl(raw, pageUri, out var scriptUri) &&
                    !scripts.Any(existing => string.Equals(existing.AbsoluteUri, scriptUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                    scripts.Add(scriptUri);
            }
            return scripts;
        }

        /// <summary>Находит связанные JS-модули и чанки, загружаемые динамическим импортом.</summary>
        public IList<Uri> GetReferencedScriptUris(string script, Uri scriptUri)
        {
            if (script == null) throw new ArgumentNullException(nameof(script));
            if (scriptUri == null) throw new ArgumentNullException(nameof(scriptUri));

            var result = new List<Uri>();
            // Сборки Vite часто хранят пути к lazy chunks строками вида assets/Player-xxxx.js.
            var pattern = new Regex(@"(?<path>(?:https?://[^""'\s<>]+\.js(?:\?[^""'\s<>]*)?|(?:\./|\.\./|/)?(?:assets/)?[A-Za-z0-9_@./-]+\.js(?:\?[^""'\s<>]*)?))",
                RegexOptions.IgnoreCase | RegexOptions.Compiled);
            foreach (Match match in pattern.Matches(script))
            {
                var raw = match.Groups["path"].Value.Replace(@"\/", "/");
                Uri resolved;
                if (raw.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
                    resolved = new Uri(scriptUri.GetLeftPart(UriPartial.Authority) + "/" + raw);
                else if (!TryResolveHttpUrl(raw, scriptUri, out resolved))
                    continue;

                if (!result.Any(existing => string.Equals(existing.AbsoluteUri, resolved.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                    result.Add(resolved);
            }
            // Плеерные чанки важнее административных страниц и блогов: проверяем их первыми.
            return result
                .OrderByDescending(uri => Regex.IsMatch(uri.AbsolutePath,
                    @"(player|stream|audio)", RegexOptions.IgnoreCase))
                .ThenByDescending(uri => Regex.IsMatch(uri.AbsolutePath,
                    @"(radio|listen|station)", RegexOptions.IgnoreCase))
                .ToList();
        }

        public IList<StationCandidate> Parse(string html, Uri pageUri)
        {
            if (html == null) throw new ArgumentNullException(nameof(html));
            if (pageUri == null) throw new ArgumentNullException(nameof(pageUri));

            var parser = new HtmlParser();
            var document = parser.ParseDocument(html);
            var defaultName = FirstNonEmpty(
                document.QuerySelector("meta[property='og:site_name']")?.GetAttribute("content"),
                document.QuerySelector("meta[property='og:title']")?.GetAttribute("content"),
                document.Title,
                pageUri.Host);

            var candidates = new Dictionary<string, StationCandidate>(StringComparer.OrdinalIgnoreCase);

            // Каталоги и сайты-плееры часто прячут потоки не в href/src, а в data-track,
            // data-station-url и родственных атрибутах. Один элемент может содержать
            // несколько качеств — извлекаем каждое, а не только первое попавшееся.
            foreach (var element in document.QuerySelectorAll(
                "audio[src], audio source[src], video source[src], a[href], link[href], " +
                "[data-stream], [data-src], [data-url], [data-station-url], [data-station-url-fallback]"))
            {
                ProcessElement(element, pageUri, defaultName, candidates, onlyDataAttributes: false);
            }

            // data-track160 и другие нестандартные quality-переключатели не перечисляются поимённо:
            // обходим все data-* атрибуты и оставляем только те, что похожи на адрес потока.
            foreach (var element in document.QuerySelectorAll("*"))
            {
                ProcessElement(element, pageUri, defaultName, candidates, onlyDataAttributes: true);
            }

            // JSON-конфигурации страницы: <script type="application/json"> и подобные блоки.
            // Извлекаем строковые значения, похожие на адреса потоков, с обычной фильтрацией.
            foreach (var script in document.QuerySelectorAll("script"))
            {
                var scriptType = script.GetAttribute("type") ?? string.Empty;
                if (scriptType.IndexOf("json", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                ParseJsonConfiguration(script.TextContent ?? string.Empty, pageUri, defaultName, candidates);
            }

            // Конфигурации плееров часто содержат URL в JSON или JavaScript.
            foreach (var script in document.QuerySelectorAll("script"))
            {
                var scriptText = script.TextContent ?? string.Empty;
                foreach (Match match in ScriptUrlRegex.Matches(scriptText))
                {
                    var raw = match.Value.Replace("\\/", "/").TrimEnd(',', ';', ')', ']', '}', '.', '\\');
                    if (!TryResolveHttpUrl(raw, pageUri, out var streamUri) || !IsLikelyStreamUrl(streamUri, string.Empty))
                        continue;

                    var stationName = FirstNonEmpty(
                        script.GetAttribute("data-station"),
                        script.GetAttribute("data-title"),
                        defaultName);
                    AddStream(candidates, stationName, pageUri, streamUri,
                        streamUri.Segments.LastOrDefault()?.Trim('/') ?? streamUri.Host,
                        string.Empty, DiscoveryMethod.PlayerConfiguration, 0.55);
                }
            }

            // Некоторые современные сайты (например, Next.js) сериализуют каталог
            // в потоковых фрагментах HTML, которые HTML-парсер может разделить на
            // несколько узлов script. Дополнительно просматриваем исходный документ целиком.
            foreach (Match match in ScriptUrlRegex.Matches(html))
            {
                var raw = match.Value.Replace("\\/", "/").TrimEnd(',', ';', ')', ']', '}', '.', '\\');
                if (!TryResolveHttpUrl(raw, pageUri, out var streamUri) ||
                    !IsLikelyStreamUrl(streamUri, string.Empty))
                    continue;

                var normalizedUrl = streamUri.GetLeftPart(UriPartial.Path) + streamUri.Query;
                if (candidates.Values.SelectMany(candidate => candidate.Streams)
                    .Any(stream => string.Equals(stream.Url, normalizedUrl, StringComparison.OrdinalIgnoreCase)))
                    continue;

                AddStream(candidates, defaultName, pageUri, streamUri,
                    streamUri.Segments.LastOrDefault()?.Trim('/') ?? streamUri.Host,
                    string.Empty, DiscoveryMethod.PlayerConfiguration, 0.6);
            }

            return candidates.Values.Where(candidate => candidate.Streams.Count > 0).ToList();
        }

        /// <summary>
        /// Извлекает обычные ссылки страницы для ограниченного обхода каталога:
        /// абсолютные HTTP(S)-адреса, без фрагментов, без дублей. Фильтр origin
        /// применяется вызывающей стороной (CatalogUrlPolicy).
        /// </summary>
        public IList<Uri> GetLinkUris(string html, Uri pageUri)
        {
            if (html == null) throw new ArgumentNullException(nameof(html));
            if (pageUri == null) throw new ArgumentNullException(nameof(pageUri));

            var document = new HtmlParser().ParseDocument(html);
            var links = new List<Uri>();
            foreach (var anchor in document.QuerySelectorAll("a[href]"))
            {
                if (!TryResolveHttpUrl(anchor.GetAttribute("href"), pageUri, out var linkUri))
                    continue;

                var normalized = CatalogUrlPolicy.Normalize(linkUri);
                if (!links.Any(existing => string.Equals(existing.AbsoluteUri, normalized.AbsoluteUri,
                    StringComparison.OrdinalIgnoreCase)))
                {
                    links.Add(normalized);
                }
            }

            return links;
        }

        private static void ProcessElement(
            AngleSharp.Dom.IElement element,
            Uri pageUri,
            string defaultName,
            IDictionary<string, StationCandidate> candidates,
            bool onlyDataAttributes)
        {
            var isAudioElement = element.LocalName.Equals("audio", StringComparison.OrdinalIgnoreCase) ||
                element.ParentElement?.LocalName.Equals("audio", StringComparison.OrdinalIgnoreCase) == true;
            var type = element.GetAttribute("type") ?? string.Empty;
            var stationName = FindStationName(element, defaultName);
            var method = isAudioElement ? DiscoveryMethod.HtmlAudioElement : DiscoveryMethod.HtmlLink;
            var labelBase = FirstNonEmpty(
                element.GetAttribute("data-station-title"),
                element.GetAttribute("data-title"),
                element.GetAttribute("title"),
                element.GetAttribute("aria-label"),
                CleanText(element.TextContent));

            foreach (var attribute in element.Attributes)
            {
                var attributeName = attribute.Name.ToLowerInvariant();
                if (onlyDataAttributes && !attributeName.StartsWith("data-", StringComparison.Ordinal))
                    continue;

                var isStreamAttribute =
                    attributeName == "src" || attributeName == "href" ||
                    attributeName == "data-stream" || attributeName == "data-src" ||
                    attributeName == "data-url" || attributeName == "data-station-url" ||
                    attributeName == "data-station-url-fallback" ||
                    attributeName.StartsWith("data-track", StringComparison.Ordinal) ||
                    attributeName.StartsWith("data-", StringComparison.Ordinal);

                if (!isStreamAttribute || !TryResolveHttpUrl(attribute.Value, pageUri, out var streamUri))
                    continue;

                // Значение data-track* само по себе является явной настройкой плеера,
                // даже если URL не имеет расширения (.mp3/.aac), например /radio128.
                // Прочие data-* атрибуты проходят обычную фильтрацию: не каждый URL — поток.
                var isTrackAttribute = attributeName.StartsWith("data-track", StringComparison.Ordinal);
                var isLikelyStream = isAudioElement || isTrackAttribute ||
                    IsLikelyStreamUrl(streamUri, type);
                if (!isLikelyStream)
                    continue;

                var quality = attributeName == "data-track"
                    ? "Основной поток"
                    : attributeName.StartsWith("data-track", StringComparison.Ordinal)
                        ? attributeName.Substring("data-track".Length)
                        : string.Empty;
                var label = FirstNonEmpty(
                    string.IsNullOrWhiteSpace(quality) ? null : labelBase + " (" + quality + ")",
                    labelBase,
                    streamUri.Segments.LastOrDefault()?.Trim('/'),
                    streamUri.Host);

                var confidence = isAudioElement ? 0.95 :
                    (isTrackAttribute || attributeName.StartsWith("data-station-url", StringComparison.Ordinal)
                        ? 0.9 : (IsPlaylistUrl(streamUri) ? 0.85 : 0.75));

                AddStream(candidates, stationName, pageUri, streamUri, label, type, method, confidence);
            }
        }

        private static void ParseJsonConfiguration(
            string json,
            Uri pageUri,
            string defaultName,
            IDictionary<string, StationCandidate> candidates)
        {
            if (string.IsNullOrWhiteSpace(json))
                return;

            try
            {
                using (var document = System.Text.Json.JsonDocument.Parse(json))
                    WalkJsonStrings(document.RootElement, defaultName, pageUri, candidates, 0);
            }
            catch (System.Text.Json.JsonException)
            {
                // Блок не является корректным JSON — не ошибка анализа.
            }
        }

        private static void WalkJsonStrings(
            System.Text.Json.JsonElement element,
            string stationName,
            Uri pageUri,
            IDictionary<string, StationCandidate> candidates,
            int depth)
        {
            if (depth > 24)
                return;

            switch (element.ValueKind)
            {
                case System.Text.Json.JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                        WalkJsonStrings(property.Value, stationName, pageUri, candidates, depth + 1);
                    break;

                case System.Text.Json.JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                        WalkJsonStrings(item, stationName, pageUri, candidates, depth + 1);
                    break;

                case System.Text.Json.JsonValueKind.String:
                    var raw = element.GetString();
                    if (string.IsNullOrWhiteSpace(raw) ||
                        !TryResolveHttpUrl(raw, pageUri, out var streamUri) ||
                        !IsLikelyStreamUrl(streamUri, string.Empty))
                        return;

                    AddStream(candidates, stationName, pageUri, streamUri,
                        streamUri.Segments.LastOrDefault()?.Trim('/') ?? streamUri.Host,
                        string.Empty, DiscoveryMethod.PlayerConfiguration, 0.65);
                    break;
            }
        }

        private static void AddStream(
            IDictionary<string, StationCandidate> candidates,
            string stationName,
            Uri pageUri,
            Uri streamUri,
            string label,
            string mimeType,
            DiscoveryMethod method,
            double confidence)
        {
            var key = string.IsNullOrWhiteSpace(stationName) ? pageUri.Host : stationName.Trim();
            if (!candidates.TryGetValue(key, out var candidate))
            {
                candidate = new StationCandidate
                {
                    Name = key,
                    WebsiteUrl = pageUri.AbsoluteUri
                };
                candidates.Add(key, candidate);
            }

            var normalizedUrl = streamUri.GetLeftPart(UriPartial.Path) + streamUri.Query;
            if (candidate.Streams.Any(stream =>
                string.Equals(stream.Url, normalizedUrl, StringComparison.OrdinalIgnoreCase)))
            {
                var existing = candidate.Streams.First(stream =>
                    string.Equals(stream.Url, normalizedUrl, StringComparison.OrdinalIgnoreCase));
                candidate.Evidence.Add(new DiscoveryEvidence
                {
                    SourceUrl = pageUri.AbsoluteUri,
                    Method = method,
                    Explanation = "Тот же адрес обнаружен дополнительным способом.",
                    Confidence = confidence
                });
                return;
            }

            var format = DetectFormat(streamUri, mimeType);
            candidate.Streams.Add(new StreamCandidate
            {
                Url = normalizedUrl,
                Label = label,
                Format = format,
                MimeType = string.IsNullOrWhiteSpace(mimeType) ? null : mimeType,
                FoundOnPageUrl = pageUri.AbsoluteUri,
                Method = method,
                Confidence = confidence
            });
            candidate.Evidence.Add(new DiscoveryEvidence
            {
                SourceUrl = pageUri.AbsoluteUri,
                Method = method,
                Explanation = "Адрес найден в HTML страницы.",
                Confidence = confidence
            });
        }

        internal static bool TryResolveHttpUrl(string? value, Uri baseUri, out Uri result)
        {
            result = null!;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var cleaned = value!.Trim().Trim('"', '\'', ' ');
            if (!Uri.TryCreate(baseUri, cleaned, out var uri) || !uri.IsAbsoluteUri ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(uri.UserInfo))
                return false;

            result = uri;
            return true;
        }

        internal static bool IsLikelyStreamUrl(Uri uri, string mimeType)
        {
            if (mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ||
                mimeType.IndexOf("mpegurl", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mimeType.IndexOf("scpls", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            var path = uri.AbsolutePath.ToLowerInvariant();
            string[] extensions = { ".mp3", ".aac", ".aacp", ".m4a", ".ogg", ".oga", ".opus", ".flac", ".m3u", ".m3u8", ".pls", ".xspf", ".wpl", ".asx" };
            if (extensions.Any(path.EndsWith))
                return true;

            var hint = (path + uri.Query).ToLowerInvariant();
            // SEO-страницы /radio и /listen не считаем аудиопотоками без явного stream-признака.
            return hint.Contains("/stream") ||
                   hint.Contains("/live/") || hint.EndsWith("/live") ||
                   hint.Contains("icecast") ||
                   hint.Contains("shoutcast") ||
                   hint.Contains("audio=") ||
                   hint.Contains("format=mp3") ||
                   hint.Contains("format=aac");
        }

        internal static bool IsPlaylistUrl(Uri uri)
        {
            var path = uri.AbsolutePath.ToLowerInvariant();
            return path.EndsWith(".m3u") || path.EndsWith(".m3u8") ||
                   path.EndsWith(".pls") || path.EndsWith(".xspf") ||
                   path.EndsWith(".wpl") || path.EndsWith(".asx");
        }

        internal static StreamFormat DetectFormat(Uri uri, string mimeType)
        {
            var path = uri.AbsolutePath.ToLowerInvariant();
            if (path.EndsWith(".m3u8") || mimeType.IndexOf("mpegurl", StringComparison.OrdinalIgnoreCase) >= 0)
                return StreamFormat.HLS;
            if (path.EndsWith(".m3u")) return StreamFormat.M3U;
            if (path.EndsWith(".pls") || mimeType.IndexOf("scpls", StringComparison.OrdinalIgnoreCase) >= 0)
                return StreamFormat.PLS;
            if (path.EndsWith(".xspf")) return StreamFormat.XSPF;
            if (path.EndsWith(".wpl") || path.EndsWith(".asx")) return StreamFormat.WPL;
            return StreamFormat.DirectAudio;
        }

        private static string FindStationName(AngleSharp.Dom.IElement element, string fallback)
        {
            var current = element;
            for (var depth = 0; current != null && depth < 5; depth++, current = current.ParentElement)
            {
                var explicitName = FirstNonEmpty(
                    current.GetAttribute("data-station-name"),
                    current.GetAttribute("data-station-title"),
                    current.GetAttribute("data-name"),
                    current.GetAttribute("data-title"),
                    current.GetAttribute("aria-label"));
                if (!string.IsNullOrWhiteSpace(explicitName))
                    return CleanText(explicitName);

                var heading = current.QuerySelector("h1, h2, h3, h4, [itemprop='name']");
                if (heading != null && !string.IsNullOrWhiteSpace(heading.TextContent))
                    return CleanText(heading.TextContent);
            }

            // На страницах-каталогах подпись ссылки часто и есть название станции.
            // Кнопки с общими словами «Listen/Play» названием станции не считаем.
            if (element.LocalName.Equals("a", StringComparison.OrdinalIgnoreCase))
            {
                var linkText = CleanText(element.TextContent);
                if (IsUsefulStationLabel(linkText))
                    return linkText;
            }

            return fallback;
        }

        private static bool IsUsefulStationLabel(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var normalized = value.Trim().TrimEnd('.', '!', ':').ToLowerInvariant();
            string[] genericLabels =
            {
                "listen", "listen live", "listen now", "play", "play now", "stream", "live", "radio",
                "open", "website", "слушать", "слушать эфир", "послушать", "играть", "воспроизвести", "эфир"
            };

            if (genericLabels.Contains(normalized))
                return false;

            return !Regex.IsMatch(normalized, @"^\d+\s*(kbps|kbit/?s|mbps)\b", RegexOptions.IgnoreCase);
        }

        private static string CleanText(string? value)
        {
            return Regex.Replace(value ?? string.Empty, @"\s+", " ").Trim();
        }

        private static string FirstNonEmpty(params string?[] values)
        {
            return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;
        }
    }
}
