using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Извлекает встроенную конфигурацию станции The-Radio.
    /// На страницах /radio/... сайт помещает CURRENT_RADIO_DATA прямо в HTML;
    /// URL каждого потока закодирован Base64 (иногда в два слоя).
    /// Внешний JavaScript для получения этих адресов не требуется.
    /// </summary>
    public sealed class TheRadioStreamResolver : IStreamResolver
    {
        private const int MaxEncodedUrlLength = 4096;
        private const int MaxDecodeLayers = 4;
        private const int MaxStreamsPerStation = 32;

        public string Name => "The-Radio embedded station data";

        // Потоки уже находятся в CURRENT_RADIO_DATA внутри HTML.
        // Загрузка vendor/app.js не добавляет данных о потоках, но тратит общий бюджет.
        public bool ReplacesScriptAnalysis => true;

        public bool CanResolve(Uri pageUri)
        {
            if (pageUri == null)
                return false;

            var host = pageUri.Host;
            return string.Equals(host, "the-radio.ru", StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith(".the-radio.ru", StringComparison.OrdinalIgnoreCase);
        }

        public Task<IList<StationCandidate>> ResolveAsync(
            StreamResolverContext context,
            CancellationToken cancellationToken)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));

            cancellationToken.ThrowIfCancellationRequested();

            IList<StationCandidate> result = ParsePage(context.Html, context.PageUri, context.Warnings);
            return Task.FromResult(result);
        }

        /// <summary>
        /// Разбирает CURRENT_RADIO_DATA без исполнения JavaScript и без сетевых запросов.
        /// Метод public, чтобы формат сайта можно было проверять отдельными тестами.
        /// </summary>
        public static IList<StationCandidate> ParsePage(
            string html,
            Uri pageUri,
            IList<string>? warnings = null)
        {
            if (html == null)
                throw new ArgumentNullException(nameof(html));
            if (pageUri == null)
                throw new ArgumentNullException(nameof(pageUri));

            var candidates = new List<StationCandidate>();
            var marker = html.IndexOf("CURRENT_RADIO_DATA", StringComparison.Ordinal);
            if (marker < 0)
                return candidates;

            var equals = html.IndexOf('=', marker + "CURRENT_RADIO_DATA".Length);
            if (equals < 0)
                return candidates;

            var objectStart = html.IndexOf('{', equals + 1);
            if (objectStart < 0)
                return candidates;

            var json = ExtractJsonObject(html, objectStart);
            if (json == null)
            {
                AddWarning(warnings, "The-Radio: не удалось разобрать встроенную конфигурацию CURRENT_RADIO_DATA.");
                return candidates;
            }

            try
            {
                using (var document = JsonDocument.Parse(json))
                {
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                        return candidates;

                    var stationName = GetString(root, "name");
                    var streamsElement = GetProperty(root, "streams");
                    if (streamsElement.ValueKind != JsonValueKind.Array)
                        return candidates;

                    var candidate = new StationCandidate
                    {
                        Name = string.IsNullOrWhiteSpace(stationName)
                            ? "Радиостанция The-Radio"
                            : stationName!.Trim(),
                        WebsiteUrl = pageUri.AbsoluteUri
                    };

                    foreach (var streamElement in streamsElement.EnumerateArray().Take(MaxStreamsPerStation))
                    {
                        if (streamElement.ValueKind != JsonValueKind.Object)
                            continue;

                        var encodedUrl = GetString(streamElement, "url");
                        if (!TryDecodeStreamUrl(encodedUrl, pageUri, out var streamUri))
                            continue;

                        var normalizedUrl = streamUri.GetLeftPart(UriPartial.Path) + streamUri.Query;
                        if (candidate.Streams.Any(existing =>
                            string.Equals(existing.Url, normalizedUrl, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        var bitrate = GetPositiveInt(streamElement, "bitrate");
                        candidate.Streams.Add(new StreamCandidate
                        {
                            Url = normalizedUrl,
                            Label = bitrate.HasValue ? bitrate.Value + " kbps" : "Прямой эфир",
                            Format = HtmlDiscoveryParser.DetectFormat(streamUri, string.Empty),
                            BitrateKbps = bitrate,
                            FoundOnPageUrl = pageUri.AbsoluteUri,
                            Method = DiscoveryMethod.SiteAdapter,
                            Confidence = 0.98
                        });
                    }

                    if (candidate.Streams.Count == 0)
                    {
                        AddWarning(warnings, "The-Radio: CURRENT_RADIO_DATA найден, но в нём нет распознанных HTTP(S)-потоков.");
                        return candidates;
                    }

                    candidate.Evidence.Add(new DiscoveryEvidence
                    {
                        SourceUrl = pageUri.AbsoluteUri,
                        Method = DiscoveryMethod.SiteAdapter,
                        Explanation = "Потоки извлечены из CURRENT_RADIO_DATA в HTML; поле url декодировано из Base64.",
                        Confidence = 0.98
                    });

                    candidates.Add(candidate);
                }
            }
            catch (JsonException)
            {
                AddWarning(warnings, "The-Radio: встроенная конфигурация CURRENT_RADIO_DATA содержит некорректный JSON.");
            }

            return candidates;
        }

        private static string? ExtractJsonObject(string source, int start)
        {
            var depth = 0;
            var inString = false;
            var escaped = false;

            for (var index = start; index < source.Length; index++)
            {
                var ch = source[index];

                if (inString)
                {
                    if (escaped)
                        escaped = false;
                    else if (ch == '\\')
                        escaped = true;
                    else if (ch == '"')
                        inString = false;

                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                }
                else if (ch == '{')
                {
                    depth++;
                }
                else if (ch == '}')
                {
                    depth--;
                    if (depth == 0)
                        return source.Substring(start, index - start + 1);
                }
            }

            return null;
        }

        private static bool TryDecodeStreamUrl(string? value, Uri pageUri, out Uri result)
        {
            result = null!;
            if (string.IsNullOrWhiteSpace(value) || value!.Length > MaxEncodedUrlLength)
                return false;

            var current = value!.Trim();
            for (var layer = 0; layer <= MaxDecodeLayers; layer++)
            {
                // Не считаем Base64-строку относительным путём от страницы:
                // сначала принимаем только готовый абсолютный HTTP(S)-URL.
                if (Uri.TryCreate(current, UriKind.Absolute, out var resolved) &&
                    (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps) &&
                    string.IsNullOrEmpty(resolved.UserInfo))
                {
                    result = resolved;
                    return true;
                }

                // На случай protocol-relative URL после декодирования.
                if (current.StartsWith("//", StringComparison.Ordinal) &&
                    HtmlDiscoveryParser.TryResolveHttpUrl(current, pageUri, out resolved) &&
                    string.IsNullOrEmpty(resolved.UserInfo))
                {
                    result = resolved;
                    return true;
                }

                if (layer == MaxDecodeLayers)
                    break;

                try
                {
                    // Поддерживаем обычный Base64 и Base64URL.
                    var base64 = current.Replace('-', '+').Replace('_', '/');
                    var remainder = base64.Length % 4;
                    if (remainder != 0)
                        base64 = base64.PadRight(base64.Length + (4 - remainder), '=');

                    var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Trim();
                    if (string.IsNullOrWhiteSpace(decoded) ||
                        string.Equals(decoded, current, StringComparison.Ordinal))
                        break;

                    current = decoded;
                }
                catch (FormatException)
                {
                    break;
                }
            }

            return false;
        }

        private static JsonElement GetProperty(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out var value) ? value : default;
        }

        private static string? GetString(JsonElement element, string name)
        {
            var value = GetProperty(element, name);
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        private static int? GetPositiveInt(JsonElement element, string name)
        {
            var value = GetProperty(element, name);
            if (value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out var number) && number > 0 && number <= 10000)
                return number;

            if (value.ValueKind == JsonValueKind.String &&
                int.TryParse(value.GetString(), out number) && number > 0 && number <= 10000)
                return number;

            return null;
        }

        private static void AddWarning(IList<string>? warnings, string warning)
        {
            if (warnings != null && !warnings.Contains(warning))
                warnings.Add(warning);
        }

    }
}
