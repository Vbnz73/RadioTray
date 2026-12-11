using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Обнаружение GET-эндпоинтов, явно указанных в HTML или JavaScript (fetch, getJSON, axios.get),
    /// и ограниченное чтение их JSON-ответов без исполнения JavaScript.
    /// Запросы — только GET, только same-origin, только через IDiscoveryHttpClient, в пределах лимитов.
    /// </summary>
    public sealed class JsonApiResolver : IStreamResolver
    {
        // Статические строковые литералы вызовов, подтверждённые анализом распространённых плееров.
        private static readonly Regex EndpointLiteralRegex = new Regex(
            @"(?is)\b(?:fetch|getJSON|axios\.get)\s*\(\s*[""'](?<url>[^""'\s<>]+)[""']",
            RegexOptions.Compiled);

        // Вызовы, где адрес задан не строковым литералом (шаблонная строка, переменная):
        // безопасно определить допустимость нельзя — пропускаем с предупреждением.
        private static readonly Regex UnsafeCallRegex = new Regex(
            @"(?is)\b(?:fetch|getJSON|axios\.get)\s*\(\s*(?![""'])",
            RegexOptions.Compiled);

        private static readonly string[] NameKeys = { "name", "title", "display_name", "station", "radio", "channel" };

        public string Name => "Static JSON API endpoints";

        public bool ReplacesScriptAnalysis => false;

        public bool CanResolve(Uri pageUri) => pageUri != null;

        public async Task<IList<StationCandidate>> ResolveAsync(
            StreamResolverContext context, CancellationToken cancellationToken)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));

            var results = new List<StationCandidate>();
            foreach (var endpoint in context.ApiEndpoints)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Правило безопасности: только origin страницы, если не предусмотрен отдельный адаптер.
                if (!CatalogUrlPolicy.IsSameOrigin(endpoint, context.PageUri))
                {
                    AddWarning(context.Warnings, "API пропущен по соображениям безопасности (другой origin): " +
                        endpoint.GetLeftPart(UriPartial.Authority));
                    continue;
                }

                if (!context.Budget.TryVisit(endpoint.AbsoluteUri))
                    continue;

                if (context.Budget.ApiRequestsUsed >= Math.Max(0, context.Options.MaxApiRequests))
                {
                    AddWarning(context.Warnings,
                        "Достигнут лимит запросов к обнаруженным API (" + context.Options.MaxApiRequests + ").");
                    break;
                }

                context.Budget.ApiRequestsUsed++;
                try
                {
                    var document = await context.Http
                        .GetAsync(endpoint, context.Options.MaxPageBytes, cancellationToken)
                        .ConfigureAwait(false);

                    // Каждый редирект уже проверен клиентом; итоговый адрес дополнительно
                    // должен остаться в origin страницы.
                    if (!CatalogUrlPolicy.IsSameOrigin(document.FinalUri, context.PageUri))
                    {
                        AddWarning(context.Warnings, "API пропущен по соображениям безопасности (редирект на другой origin): " +
                            endpoint.GetLeftPart(UriPartial.Authority));
                        continue;
                    }

                    if (!LooksLikeJson(document))
                        continue;

                    var parsed = ParseJsonStreams(document.GetText(), context.PageUri, endpoint);
                    results.AddRange(parsed);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AddWarning(context.Warnings, "Не удалось получить обнаруженный API (" + endpoint.Host + "): " + ex.Message);
                }
            }

            return results;
        }

        /// <summary>Ищет GET-эндпоинты в тексте HTML или JavaScript. Небезопасные вызовы пропускаются с предупреждением.</summary>
        public static IList<Uri> FindEndpoints(string text, Uri baseUri, IList<string> warnings)
        {
            var result = new List<Uri>();
            if (string.IsNullOrEmpty(text) || baseUri == null)
                return result;

            foreach (Match match in EndpointLiteralRegex.Matches(text))
            {
                var raw = match.Groups["url"].Value.Trim();
                if (raw.IndexOf("${", StringComparison.Ordinal) >= 0 ||
                    raw.IndexOf("{{", StringComparison.Ordinal) >= 0)
                    continue;

                if (!HtmlDiscoveryParser.TryResolveHttpUrl(raw, baseUri, out var endpoint))
                    continue;

                if (!result.Any(existing => string.Equals(existing.AbsoluteUri, endpoint.AbsoluteUri,
                    StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(endpoint);
                }
            }

            // fetch(`/api/${id}`) и подобные: допустимость запроса определить нельзя.
            if (UnsafeCallRegex.IsMatch(text))
                AddWarning(warnings, "Обнаружен API-вызов с вычисляемым адресом — пропущен как небезопасный.");

            return result;
        }

        private static bool LooksLikeJson(DiscoveryHttpDocument document)
        {
            var contentType = document.ContentType ?? string.Empty;
            if (contentType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            var trimmed = document.GetText().TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            return trimmed.StartsWith("{", StringComparison.Ordinal) ||
                   trimmed.StartsWith("[", StringComparison.Ordinal);
        }

        private static IList<StationCandidate> ParseJsonStreams(string json, Uri pageUri, Uri sourceEndpoint)
        {
            var results = new List<StationCandidate>();
            try
            {
                using (var document = JsonDocument.Parse(json))
                    Walk(document.RootElement, null, pageUri, sourceEndpoint, results, 0);
            }
            catch (JsonException)
            {
                // Ответ не является корректным JSON — просто игнорируем.
            }

            return results;
        }

        private static void Walk(
            JsonElement element,
            string? inheritedName,
            Uri pageUri,
            Uri sourceEndpoint,
            IList<StationCandidate> results,
            int depth)
        {
            if (depth > 24 || results.Count > 100)
                return;

            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var name = inheritedName;
                    foreach (var property in element.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.String &&
                            NameKeys.Contains(property.Name, StringComparer.OrdinalIgnoreCase) &&
                            string.IsNullOrWhiteSpace(name))
                        {
                            name = property.Value.GetString();
                        }
                    }

                    foreach (var property in element.EnumerateObject())
                        Walk(property.Value, name, pageUri, sourceEndpoint, results, depth + 1);
                    break;

                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                        Walk(item, inheritedName, pageUri, sourceEndpoint, results, depth + 1);
                    break;

                case JsonValueKind.String:
                    var raw = element.GetString();
                    if (string.IsNullOrWhiteSpace(raw))
                        return;
                    if (!HtmlDiscoveryParser.TryResolveHttpUrl(raw, pageUri, out var streamUri) ||
                        !HtmlDiscoveryParser.IsLikelyStreamUrl(streamUri, string.Empty))
                        return;

                    var stationName = string.IsNullOrWhiteSpace(inheritedName)
                        ? pageUri.Host
                        : inheritedName!.Trim();

                    var candidate = new StationCandidate
                    {
                        Name = stationName,
                        WebsiteUrl = pageUri.AbsoluteUri
                    };
                    candidate.Streams.Add(new StreamCandidate
                    {
                        Url = streamUri.GetLeftPart(UriPartial.Path) + streamUri.Query,
                        Label = "Прямой эфир",
                        Format = HtmlDiscoveryParser.DetectFormat(streamUri, string.Empty),
                        FoundOnPageUrl = pageUri.AbsoluteUri,
                        Method = DiscoveryMethod.SiteAdapter,
                        Confidence = 0.8
                    });
                    candidate.Evidence.Add(new DiscoveryEvidence
                    {
                        SourceUrl = sourceEndpoint.AbsoluteUri,
                        Method = DiscoveryMethod.SiteAdapter,
                        Explanation = "Адрес потока извлечён из JSON-ответа обнаруженного API.",
                        Confidence = 0.8
                    });
                    results.Add(candidate);
                    break;
            }
        }

        private static void AddWarning(IList<string> warnings, string warning)
        {
            if (warnings == null || warnings.Contains(warning))
                return;
            warnings.Add(warning);
        }
    }
}
