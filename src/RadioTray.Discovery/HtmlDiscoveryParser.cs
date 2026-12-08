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
        private static readonly Regex ScriptUrlRegex =
            new Regex(@"https?:\\?/\\?/[^""'\s<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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

            foreach (var element in document.QuerySelectorAll("audio[src], audio source[src], video source[src], a[href], link[href], [data-stream], [data-src], [data-url]"))
            {
                var rawUrl = FirstNonEmpty(
                    element.GetAttribute("src"),
                    element.GetAttribute("href"),
                    element.GetAttribute("data-stream"),
                    element.GetAttribute("data-src"),
                    element.GetAttribute("data-url"));

                if (!TryResolveHttpUrl(rawUrl, pageUri, out var streamUri))
                    continue;

                var isAudioElement = element.LocalName.Equals("audio", StringComparison.OrdinalIgnoreCase) ||
                    element.ParentElement?.LocalName.Equals("audio", StringComparison.OrdinalIgnoreCase) == true;
                var type = element.GetAttribute("type") ?? string.Empty;
                var isLikelyStream = isAudioElement || IsLikelyStreamUrl(streamUri, type);
                if (!isLikelyStream)
                    continue;

                var stationName = FindStationName(element, defaultName);
                var method = isAudioElement ? DiscoveryMethod.HtmlAudioElement : DiscoveryMethod.HtmlLink;
                var confidence = isAudioElement ? 0.95 : (IsPlaylistUrl(streamUri) ? 0.85 : 0.75);
                var label = FirstNonEmpty(
                    element.GetAttribute("title"),
                    element.GetAttribute("aria-label"),
                    CleanText(element.TextContent),
                    streamUri.Segments.LastOrDefault()?.Trim('/'),
                    streamUri.Host);

                AddStream(candidates, stationName, pageUri, streamUri, label, type, method, confidence);
            }

            // Конфигурации плееров часто содержат URL в JSON или JavaScript.
            foreach (var script in document.QuerySelectorAll("script"))
            {
                var scriptText = script.TextContent ?? string.Empty;
                foreach (Match match in ScriptUrlRegex.Matches(scriptText))
                {
                    var raw = match.Value.Replace("\\/", "/").TrimEnd(',', ';', ')', ']', '}', '.');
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

            return candidates.Values.Where(candidate => candidate.Streams.Count > 0).ToList();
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
            // Общие URL-разделы /radio, /listen и /live часто ведут на HTML-страницы,
            // а не на аудиопоток. Без MIME-типа оставляем только более точные признаки.
            return hint.Contains("/stream") ||
                   hint.Contains("audio=") || hint.Contains("format=mp3") ||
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
