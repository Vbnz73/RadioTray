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
    /// Запросы — только GET, только same-origin, только через IDiscoveryHttpClient, в пределах
    /// локальных лимитов API и общего бюджета запросов CrawlBudget.
    /// </summary>
    public sealed class JsonApiResolver : IStreamResolver
    {
        // Статические строковые литералы вызовов, подтверждённые анализом распространённых плееров.
        private static readonly Regex EndpointLiteralRegex = new Regex(
            @"(?is)\b(?<fn>fetch|getJSON|axios\.get)\s*\(\s*[""'](?<url>[^""'\s<>]+)[""']",
            RegexOptions.Compiled);

        // Вызовы, где адрес задан не строковым литералом (шаблонная строка, переменная):
        // безопасно определить допустимость нельзя — пропускаем с предупреждением.
        private static readonly Regex UnsafeCallRegex = new Regex(
            @"(?is)\b(?:fetch|getJSON|axios\.get)\s*\(\s*(?![""'])",
            RegexOptions.Compiled);

        // Метод HTTP внутри объекта options второго аргумента fetch(...): литерал вида method: 'POST'.
        private static readonly Regex MethodLiteralRegex = new Regex(
            @"(?is)\bmethod\s*:\s*[""'](?<m>[^""']*)[""']",
            RegexOptions.Compiled);

        // Наличие method с не-литеральным значением: вычисляемый метод запроса.
        private static readonly Regex MethodPresentRegex = new Regex(
            @"(?is)\bmethod\s*:",
            RegexOptions.Compiled);

        private static readonly string[] NameKeys = { "name", "title", "display_name", "station", "radio", "channel" };
        private static readonly string[] IdKeys = { "id", "station_id", "stationId", "channel_id", "channelId", "uuid" };
        private static readonly string[] LabelKeys = { "quality", "label", "bitrate", "bitrate_kbps", "br" };

        /// <summary>Ограничения разбора больших JSON-ответов.</summary>
        private const int MaxJsonDepth = 24;
        private const int MaxStationGroups = 100;
        private const int MaxStreamsPerStation = 32;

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

                // Дедупликация: повторный endpoint не расходует бюджет повторно.
                if (!context.Budget.TryVisit(endpoint.AbsoluteUri))
                    continue;

                if (context.Budget.ApiRequestsUsed >= Math.Max(0, context.Options.MaxApiRequests))
                {
                    AddWarning(context.Warnings,
                        "Достигнут лимит запросов к обнаруженным API (" + context.Options.MaxApiRequests + ").");
                    break;
                }

                // Общий бюджет MaxRequests действует и на резолверы: обход лимита через API невозможен.
                if (!context.Budget.TryBeginRequest())
                {
                    AddWarning(context.Warnings,
                        "Достигнут лимит количества страниц и плейлистов для одного анализа.");
                    break;
                }

                context.Budget.ApiRequestsUsed++;
                try
                {
                    // Политика same-origin применяется КАЖДОМУ redirect-hop до сетевого
                    // обращения: цепочка редиректов не может увести запрос на чужой origin.
                    var document = await context.Http
                        .GetAsync(endpoint, context.Options.MaxPageBytes, cancellationToken,
                            context.Budget.TryBeginRequest,
                            hopUri => CatalogUrlPolicy.IsSameOrigin(hopUri, context.PageUri))
                        .ConfigureAwait(false);
                    context.Budget.TryVisit(document.FinalUri.AbsoluteUri);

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
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // Timeout отдельного запроса к API — предупреждение, а не отмена сеанса.
                    AddWarning(context.Warnings, "Не удалось получить обнаруженный API (" + endpoint.Host + "): " + ex.Message);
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

        /// <summary>
        /// Ищет GET-эндпоинты в тексте HTML или JavaScript. Небезопасные вызовы пропускаются
        /// с предупреждением: вычисляемые адреса, явно заданные не-GET методы fetch,
        /// динамические методы и второй аргумент, из которого метод определить нельзя.
        /// </summary>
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

                // fetch() дополнительно проверяется по HTTP-методу второго аргумента.
                if (string.Equals(match.Groups["fn"].Value, "fetch", StringComparison.OrdinalIgnoreCase) &&
                    !IsSafeGetFetch(text, match, out var methodWarning))
                {
                    AddWarning(warnings, methodWarning);
                    continue;
                }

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

        /// <summary>
        /// Разбирает вызов fetch(), начиная с позиции после URL-литерала:
        /// без второго аргумента — GET; объект options без method — GET по умолчанию;
        /// method: 'GET' — разрешён; любой другой литеральный метод, вычисляемый метод
        /// или необъектный второй аргумент — пропуск с предупреждением.
        /// </summary>
        private static bool IsSafeGetFetch(string text, Match match, out string warning)
        {
            warning = string.Empty;
            var position = match.Index + match.Length;

            while (position < text.Length && char.IsWhiteSpace(text[position]))
                position++;

            // Второго аргумента нет — метод по умолчанию GET.
            if (position >= text.Length || text[position] != ',')
                return true;

            position++;
            while (position < text.Length && char.IsWhiteSpace(text[position]))
                position++;

            // Второй аргумент должен быть объектом options: только так метод можно определить безопасно.
            if (position >= text.Length || text[position] != '{')
            {
                warning = "Обнаружен fetch() с необъектным вторым аргументом — метод запроса определить нельзя, вызов пропущен.";
                return false;
            }

            // Извлекаем объект options с учётом вложенных скобок и строк; заодно фиксируем
            // spread-оператор вне строк (может переопределить метод) и вычисляемые имена
            // свойств (['method'] и подобные — метод недостоверен в принципе).
            var depth = 0;
            var spread = false;
            var computedKey = false;
            var expectKey = true;
            var start = position;
            var limit = Math.Min(text.Length, start + 800);
            var quote = '\0';
            var index = start;
            for (; index < limit; index++)
            {
                var character = text[index];
                if (quote != '\0')
                {
                    if (character == quote && text[index - 1] != '\\')
                        quote = '\0';
                    continue;
                }

                if (character == '\'' || character == '"' || character == '`')
                {
                    quote = character;
                }
                else if (character == '{')
                {
                    depth++;
                    expectKey = true;
                }
                else if (character == '}')
                {
                    depth--;
                    if (depth == 0)
                        break;
                }
                else if (character == ',')
                {
                    expectKey = true;
                }
                else if (character == ':')
                {
                    expectKey = false;
                }
                else if (character == '[' && expectKey)
                {
                    // Квадратная скобка в позиции ключа: вычисляемое имя свойства
                    // (['method']: 'POST') — метод запроса статически недостоверен.
                    computedKey = true;
                }
                else if (character == '.' && index + 2 < limit &&
                         text[index + 1] == '.' && text[index + 2] == '.')
                {
                    spread = true;
                    index += 2;
                }
            }

            if (depth != 0 || index >= limit)
            {
                warning = "Обнаружен fetch() с нераспознанным объектом options — метод запроса определить нельзя, вызов пропущен.";
                return false;
            }

            var options = text.Substring(start, index - start + 1);

            // Spread (в т.ч. после method:'GET' или перед ним) может содержать или переопределить
            // method — гарантировать безопасность нельзя, вызов пропускается.
            if (spread)
            {
                warning = "Обнаружен fetch() с оператором spread — метод запроса определить нельзя, вызов пропущен.";
                return false;
            }

            // Вычисляемое имя свойства (['method'] и подобные): даже литерал значения
            // не гарантирует GET, поскольку ключ не является идентификатором method.
            if (computedKey)
            {
                warning = "Обнаружен fetch() с вычисляемым именем свойства options — вызов пропущен как небезопасный.";
                return false;
            }

            var literal = MethodLiteralRegex.Match(options);
            if (literal.Success)
            {
                var method = literal.Groups["m"].Value.Trim();
                if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                    return true;

                warning = "Обнаружен fetch() с методом " +
                    (string.IsNullOrEmpty(method) ? "пустой строкой" : method.ToUpperInvariant()) +
                    " — разрешены только GET, вызов пропущен.";
                return false;
            }

            if (MethodPresentRegex.IsMatch(options))
            {
                warning = "Обнаружен fetch() с вычисляемым методом запроса — пропущен как небезопасный.";
                return false;
            }

            // Объект options без метода — запрос выполняется GET по умолчанию.
            return true;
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

        /// <summary>Группа потоков одной станции, найденная в JSON-ответе.</summary>
        private sealed class StationGroup
        {
            public string? StationId { get; set; }
            public string? Name { get; set; }
            public List<StreamEntry> Streams { get; } = new List<StreamEntry>();
        }

        /// <summary>Один URL потока с меткой качества (если была указана в JSON).</summary>
        private sealed class StreamEntry
        {
            public string Url { get; set; } = string.Empty;
            public string? Label { get; set; }
        }

        private sealed class WalkContext
        {
            public Uri PageUri { get; set; } = null!;
            public Uri SourceEndpoint { get; set; } = null!;
            public List<StationGroup> Groups { get; } = new List<StationGroup>();
            public int TotalStreams { get; set; }
        }

        /// <summary>
        /// Разбирает JSON: потоки одной станции группируются в один StationCandidate по
        /// идентификатору или названию объекта станции (не по совпадению URL);
        /// разные станции с одинаковыми названиями не объединяются.
        /// </summary>
        private static IList<StationCandidate> ParseJsonStreams(string json, Uri pageUri, Uri sourceEndpoint)
        {
            var context = new WalkContext { PageUri = pageUri, SourceEndpoint = sourceEndpoint };
            try
            {
                using (var document = JsonDocument.Parse(json))
                {
                    var root = new StationGroup();
                    context.Groups.Add(root);
                    Walk(document.RootElement, root, false, context, 0);
                }
            }
            catch (JsonException)
            {
                // Ответ не является корректным JSON — просто игнорируем.
            }

            var results = new List<StationCandidate>();
            foreach (var group in context.Groups)
            {
                if (group.Streams.Count > 0)
                    results.Add(CreateCandidate(group, context));
            }

            return results;
        }

        // Свойства-коллекции потоков: объекты внутри них — потоки станции,
        // даже если у них есть собственные id и name (метки качества).
        private static readonly string[] StreamCollectionKeys =
        {
            "streams", "stream_list", "streamList", "streamUrls", "stream_urls",
            "urls", "formats", "qualities", "variants", "sources", "endpoints",
            "bitrates", "resolutions", "files"
        };

        private static bool IsStreamCollectionProperty(string propertyName)
        {
            return StreamCollectionKeys.Contains(propertyName, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Есть ли в объекте прямая строка-URL, похожая на поток.</summary>
        private static bool HasDirectStreamUrl(JsonElement element, WalkContext context)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                    continue;

                var raw = property.Value.GetString();
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                if (HtmlDiscoveryParser.TryResolveHttpUrl(raw, context.PageUri, out var uri) &&
                    HtmlDiscoveryParser.IsLikelyStreamUrl(uri, string.Empty))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Рекурсивный разбор JSON с различением трёх ролей объектов:
        /// объект станции (id/name вне потокового контекста — образует группу),
        /// объект потока (прямой URL внутри потокового контекста — попадает в группу-владелец,
        /// даже при собственных id и name) и обычный контейнер (URL — в наследованную группу).
        /// </summary>
        private static void Walk(
            JsonElement element,
            StationGroup inherited,
            bool streamContext,
            WalkContext context,
            int depth)
        {
            if (depth > MaxJsonDepth || context.TotalStreams >= MaxStreamsPerStation * MaxStationGroups)
                return;

            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                {
                    var stationId = GetStationId(element);
                    var name = GetStringProperty(element, NameKeys);
                    var hasDirectStream = HasDirectStreamUrl(element, context);

                    if (streamContext && hasDirectStream)
                    {
                        // Объект потока: его id и name — метки качества, а не новая станция.
                        var streamLabel = GetStringProperty(element, LabelKeys) ?? name;
                        foreach (var property in element.EnumerateObject())
                        {
                            if (property.Value.ValueKind == JsonValueKind.String)
                                TryAddStream(context, inherited, property.Value.GetString(), streamLabel);
                            else if (property.Value.ValueKind == JsonValueKind.Object ||
                                     property.Value.ValueKind == JsonValueKind.Array)
                                Walk(property.Value, inherited, true, context, depth + 1);
                        }

                        break;
                    }

                    if (!streamContext && (stationId != null || name != null))
                    {
                        // Объект станции: глобальная группа по id, либо отдельный контейнер по
                        // названию (две разные станции с одинаковым названием не сливаются).
                        StationGroup? group;
                        if (stationId != null)
                        {
                            group = context.Groups.FirstOrDefault(existing =>
                                        existing.StationId != null &&
                                        string.Equals(existing.StationId, stationId, StringComparison.Ordinal))
                                    ?? CreateGroup(context, stationId, name);
                            if (group != null && group.Name == null && name != null)
                                group.Name = name;
                        }
                        else
                        {
                            group = CreateGroup(context, null, name);
                        }

                        if (group == null)
                            return;

                        foreach (var property in element.EnumerateObject())
                        {
                            if (property.Value.ValueKind == JsonValueKind.String)
                                TryAddStream(context, group, property.Value.GetString(), null);
                            else if (property.Value.ValueKind == JsonValueKind.Object ||
                                     property.Value.ValueKind == JsonValueKind.Array)
                            {
                                Walk(property.Value, group,
                                    IsStreamCollectionProperty(property.Name), context, depth + 1);
                            }
                        }

                        break;
                    }

                    // Обычный контейнер (или контейнер в потоковом контексте без прямого URL):
                    // не создаёт станцию, URL попадают в наследованную группу.
                    var containerLabel = GetStringProperty(element, LabelKeys);
                    foreach (var property in element.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.String)
                            TryAddStream(context, inherited, property.Value.GetString(), containerLabel);
                        else if (property.Value.ValueKind == JsonValueKind.Object ||
                                 property.Value.ValueKind == JsonValueKind.Array)
                        {
                            Walk(property.Value, inherited,
                                streamContext || IsStreamCollectionProperty(property.Name),
                                context, depth + 1);
                        }
                    }

                    break;
                }

                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                        Walk(item, inherited, streamContext, context, depth + 1);
                    break;

                case JsonValueKind.String:
                    TryAddStream(context, inherited, element.GetString(), null);
                    break;
            }
        }

        private static StationGroup? CreateGroup(WalkContext context, string? stationId, string? name)
        {
            if (context.Groups.Count >= MaxStationGroups)
                return null;

            var group = new StationGroup { StationId = stationId, Name = name };
            context.Groups.Add(group);
            return group;
        }

        private static void TryAddStream(WalkContext context, StationGroup group, string? raw, string? label)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return;

            if (!HtmlDiscoveryParser.TryResolveHttpUrl(raw, context.PageUri, out var streamUri) ||
                !HtmlDiscoveryParser.IsLikelyStreamUrl(streamUri, string.Empty))
                return;

            if (group.Streams.Count >= MaxStreamsPerStation)
                return;

            var url = streamUri.GetLeftPart(UriPartial.Path) + streamUri.Query;
            if (group.Streams.Any(existing => string.Equals(existing.Url, url, StringComparison.OrdinalIgnoreCase)))
                return;

            group.Streams.Add(new StreamEntry
            {
                Url = url,
                Label = string.IsNullOrWhiteSpace(label) ? null : label!.Trim()
            });
            context.TotalStreams++;
        }

        /// <summary>Идентификатор станции: строковое или числовое свойство из IdKeys.</summary>
        private static string? GetStationId(JsonElement element)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (!IdKeys.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                    continue;

                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    var value = property.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                        return value.Trim();
                }
                else if (property.Value.ValueKind == JsonValueKind.Number)
                {
                    return property.Value.GetRawText();
                }
            }

            return null;
        }

        private static string? GetStringProperty(JsonElement element, string[] keys)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String ||
                    !keys.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                    continue;

                var value = property.Value.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }

            return null;
        }

        private static StationCandidate CreateCandidate(StationGroup group, WalkContext context)
        {
            var candidate = new StationCandidate
            {
                Name = string.IsNullOrWhiteSpace(group.Name)
                    ? context.PageUri.Host
                    : group.Name!.Trim(),
                WebsiteUrl = context.PageUri.AbsoluteUri
            };

            foreach (var entry in group.Streams)
            {
                candidate.Streams.Add(new StreamCandidate
                {
                    Url = entry.Url,
                    Label = string.IsNullOrWhiteSpace(entry.Label) ? "Прямой эфир" : entry.Label!,
                    Format = HtmlDiscoveryParser.DetectFormat(new Uri(entry.Url), string.Empty),
                    FoundOnPageUrl = context.PageUri.AbsoluteUri,
                    Method = DiscoveryMethod.SiteAdapter,
                    Confidence = 0.8
                });
            }

            candidate.Evidence.Add(new DiscoveryEvidence
            {
                SourceUrl = context.SourceEndpoint.AbsoluteUri,
                Method = DiscoveryMethod.SiteAdapter,
                Explanation = "Адрес потока извлечён из JSON-ответа обнаруженного API.",
                Confidence = 0.8
            });

            return candidate;
        }

        private static void AddWarning(IList<string> warnings, string warning)
        {
            if (warnings == null || warnings.Contains(warning))
                return;
            warnings.Add(warning);
        }
    }
}
