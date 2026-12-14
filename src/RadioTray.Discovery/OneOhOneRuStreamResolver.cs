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
    /// Получает прямые аудиопотоки 101.ru со страницы канала.
    /// На страницах канала плеер хранит ID и API playlist endpoint в data-атрибутах,
    /// а не сам аудио-URL. API возвращает список серверов вещания.
    /// </summary>
    public sealed class OneOhOneRuStreamResolver : IStreamResolver
    {
        private static readonly Regex ChannelPath = new Regex(
            @"/radio/channel/(?<id>\d+)(?:/|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public string Name => "101.ru channel catalog";
        public bool ReplacesScriptAnalysis => true;

        public bool CanResolve(Uri pageUri)
        {
            if (pageUri == null || !Is101Host(pageUri.Host))
                return false;

            return ChannelPath.IsMatch(pageUri.AbsolutePath);
        }

        public async Task<IList<StationCandidate>> ResolveAsync(
            StreamResolverContext context,
            CancellationToken cancellationToken)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            var channelId = ExtractChannelId(context.PageUri, context.Html);
            if (channelId == null)
                return new List<StationCandidate>();

            var apiUri = new Uri("https://101.ru/api/channel/getListServersChannel/" + channelId);
            if (context.Budget.ApiRequestsUsed >= Math.Max(1, context.Options.MaxApiRequests) ||
                !context.Budget.TryBeginRequest())
            {
                context.Warnings.Add("101.ru: достигнут лимит запросов к API каналов.");
                return new List<StationCandidate>();
            }

            context.Budget.ApiRequestsUsed++;
            var document = await context.Http.GetAsync(
                apiUri,
                context.Options.MaxPageBytes,
                cancellationToken,
                context.Budget.TryBeginRequest,
                hopUri => Is101Host(hopUri.Host)).ConfigureAwait(false);

            return ParseServerList(document.GetText(), context.PageUri, channelId);
        }

        public static string ExtractChannelId(Uri pageUri, string html)
        {
            if (pageUri != null)
            {
                var match = ChannelPath.Match(pageUri.AbsolutePath);
                if (match.Success)
                    return match.Groups["id"].Value;
            }

            if (!string.IsNullOrWhiteSpace(html))
            {
                var match = Regex.Match(html, @"data-idstation\s*=\s*[""'](?<id>\d+)[""']",
                    RegexOptions.IgnoreCase);
                if (match.Success)
                    return match.Groups["id"].Value;
            }

            return null;
        }

        public static IList<StationCandidate> ParseServerList(string json, Uri pageUri, string channelId)
        {
            var candidates = new List<StationCandidate>();
            if (string.IsNullOrWhiteSpace(json) || pageUri == null || string.IsNullOrWhiteSpace(channelId))
                return candidates;

            using (var document = JsonDocument.Parse(json))
            {
                var root = document.RootElement;
                if (!root.TryGetProperty("result", out var servers) ||
                    servers.ValueKind != JsonValueKind.Array)
                    return candidates;

                string stationName = null;
                var streams = new List<StreamCandidate>();
                foreach (var server in servers.EnumerateArray())
                {
                    var title = ReadString(server, "titleChannel");
                    if (stationName == null && !string.IsNullOrWhiteSpace(title))
                        stationName = title.Trim();

                    var rawUrl = ReadString(server, "urlStream");
                    if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var streamUri) ||
                        (streamUri.Scheme != Uri.UriSchemeHttp && streamUri.Scheme != Uri.UriSchemeHttps) ||
                        !IsAllowedStreamHost(streamUri.Host))
                        continue;

                    // API выдаёт короткоживущий IP/UA token. Для каталога сохраняем стабильный
                    // адрес потока без токена: такой же публичный адрес уже используется
                    // в RadioTray и не привязывает библиотеку к временному ключу.
                    var stable = new UriBuilder(streamUri) { Query = string.Empty, Fragment = string.Empty }.Uri;
                    var normalized = stable.AbsoluteUri;
                    if (streams.Any(item => string.Equals(item.Url, normalized, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    streams.Add(new StreamCandidate
                    {
                        Url = normalized,
                        Label = FirstNonEmpty(ReadString(server, "titleServer"), "101.ru · " + channelId),
                        Format = StreamFormat.DirectAudio,
                        MimeType = "audio/aac",
                        BitrateKbps = ReadInt(server, "quality") ?? 64,
                        FoundOnPageUrl = pageUri.AbsoluteUri,
                        Method = DiscoveryMethod.PlayerConfiguration,
                        Confidence = 0.95
                    });
                }

                if (streams.Count == 0)
                    return candidates;

                var candidate = new StationCandidate
                {
                    Name = FirstNonEmpty(stationName, "101.ru · канал " + channelId),
                    WebsiteUrl = pageUri.AbsoluteUri
                };
                foreach (var stream in streams)
                    candidate.Streams.Add(stream);

                candidate.Evidence.Add(new DiscoveryEvidence
                {
                    SourceUrl = pageUri.AbsoluteUri,
                    Method = DiscoveryMethod.PlayerConfiguration,
                    Explanation = "Адреса серверов вещания получены из API плеера 101.ru для канала " + channelId + ".",
                    Confidence = 0.95
                });
                candidates.Add(candidate);
            }

            return candidates;
        }

        private static string ReadString(JsonElement element, string property)
        {
            return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }

        private static int? ReadInt(JsonElement element, string property)
        {
            return element.TryGetProperty(property, out var value) && value.TryGetInt32(out var number)
                ? number
                : (int?)null;
        }

        private static string FirstNonEmpty(params string[] values)
        {
            return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        }

        private static bool Is101Host(string host)
        {
            return host.Equals("101.ru", StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith(".101.ru", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAllowedStreamHost(string host)
        {
            return Is101Host(host) ||
                   host.Equals("gpmradio.ru", StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith(".gpmradio.ru", StringComparison.OrdinalIgnoreCase);
        }
    }
}
