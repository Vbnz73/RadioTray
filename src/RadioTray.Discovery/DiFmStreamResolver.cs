using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery
{
    /// <summary>Адаптер каталога DI.FM: один JSON-запрос возвращает каналы и их PLS-плейлисты.</summary>
    public sealed class DiFmStreamResolver : IStreamResolver
    {
        private static readonly Uri CatalogUri = new Uri("https://listen.di.fm/public3");

        public string Name => "DI.FM public channel catalog";
        public bool ReplacesScriptAnalysis => true;

        public bool CanResolve(Uri pageUri)
        {
            if (pageUri == null) return false;
            return string.Equals(pageUri.Host, "di.fm", StringComparison.OrdinalIgnoreCase) ||
                   pageUri.Host.EndsWith(".di.fm", StringComparison.OrdinalIgnoreCase);
        }

        public async Task<IList<StationCandidate>> ResolveAsync(
            StreamResolverContext context, CancellationToken cancellationToken)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));

            if (!context.Budget.TryVisit(CatalogUri.AbsoluteUri))
                return new List<StationCandidate>();

            if (!context.Budget.TryBeginRequest())
            {
                AddWarning(context.Warnings,
                    "Достигнут лимит количества страниц и плейлистов для одного анализа.");
                return new List<StationCandidate>();
            }

            try
            {
                var document = await context.Http.GetAsync(CatalogUri, context.Options.MaxPageBytes,
                    cancellationToken, context.Budget.TryBeginRequest).ConfigureAwait(false);
                context.Budget.TryVisit(document.FinalUri.AbsoluteUri);

                var candidates = ParseCatalog(document.GetText(), context.PageUri, context.Warnings);
                if (candidates.Count == 0)
                    AddWarning(context.Warnings, "DI.FM: API ответил, но не вернул каналов с корректными PLS-плейлистами.");

                // Каталог доступен отдельно от аудиодоступа: внешнему проигрывателю DI.FM
                // может потребоваться действующая подписка/ключ прослушивания.
                AddWarning(context.Warnings,
                    "DI.FM: список каналов получен. Воспроизведение внешним проигрывателем может требовать подписку и ключ прослушивания DI.FM.");
                return candidates;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                AddWarning(context.Warnings, "Не удалось получить каталог DI.FM: " + ex.Message);
                return new List<StationCandidate>();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AddWarning(context.Warnings, "Не удалось получить каталог DI.FM: " + ex.Message);
                return new List<StationCandidate>();
            }
        }

        /// <summary>Разбирает публичный JSON-каталог без сетевых обращений; доступен для тестов.</summary>
        public static IList<StationCandidate> ParseCatalog(
            string json, Uri sourcePage, IList<string>? warnings = null)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            if (sourcePage == null) throw new ArgumentNullException(nameof(sourcePage));

            var result = new List<StationCandidate>();
            using (var document = JsonDocument.Parse(json))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                    return result;

                var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        continue;

                    var key = ReadString(item, "key");
                    var name = ReadString(item, "name");
                    var playlistText = ReadString(item, "playlist");
                    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(name) ||
                        !seenKeys.Add(key))
                        continue;

                    if (!Uri.TryCreate(playlistText, UriKind.Absolute, out var playlistUri) ||
                        (playlistUri.Scheme != Uri.UriSchemeHttp && playlistUri.Scheme != Uri.UriSchemeHttps) ||
                        !string.Equals(playlistUri.Host, "listen.di.fm", StringComparison.OrdinalIgnoreCase) ||
                        !string.IsNullOrEmpty(playlistUri.UserInfo))
                    {
                        AddWarning(warnings, "DI.FM: пропущен канал с некорректным адресом плейлиста: " + name);
                        continue;
                    }

                    // Каталог пока отдаёт HTTP-ссылки; используем тот же проверенный host по HTTPS.
                    var builder = new UriBuilder(playlistUri) { Scheme = Uri.UriSchemeHttps, Port = -1 };
                    var securePlaylist = builder.Uri;
                    var candidate = new StationCandidate
                    {
                        Name = name.Trim(),
                        Description = ReadString(item, "description"),
                        SuggestedBroadcasterName = "DI.FM",
                        WebsiteUrl = "https://www.di.fm/"
                    };

                    var stream = new StreamCandidate
                    {
                        Url = securePlaylist.AbsoluteUri,
                        Label = name.Trim(),
                        Format = StreamFormat.PLS,
                        CheckStatus = StreamCheckStatus.Unknown,
                        FoundOnPageUrl = sourcePage.AbsoluteUri,
                        Method = DiscoveryMethod.SiteAdapter,
                        Confidence = 0.99,
                        ExpandPlaylist = false
                    };

                    foreach (var genre in ReadGenres(item))
                        stream.GenreNames.Add(genre);

                    candidate.Streams.Add(stream);
                    candidate.Evidence.Add(new DiscoveryEvidence
                    {
                        SourceUrl = CatalogUri.AbsoluteUri,
                        Method = DiscoveryMethod.SiteAdapter,
                        Explanation = "Канал и адрес его PLS-плейлиста получены из публичного каталога DI.FM.",
                        Confidence = 0.99
                    });
                    result.Add(candidate);
                }
            }

            return result;
        }

        private static IEnumerable<string> ReadGenres(JsonElement item)
        {
            foreach (var name in new[] { "genre", "genre_name", "genre_names", "genres", "tags" })
            {
                if (!item.TryGetProperty(name, out var value))
                    continue;

                if (value.ValueKind == JsonValueKind.String)
                {
                    var text = value.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                        yield return text.Trim();
                }
                else if (value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in value.EnumerateArray())
                    {
                        var text = entry.ValueKind == JsonValueKind.String
                            ? entry.GetString()
                            : entry.ValueKind == JsonValueKind.Object ? ReadString(entry, "name") : null;
                        if (!string.IsNullOrWhiteSpace(text))
                            yield return text.Trim();
                    }
                }
            }
        }

        private static string ReadString(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out var value) ||
                value.ValueKind != JsonValueKind.String)
                return string.Empty;
            return value.GetString() ?? string.Empty;
        }

        private static void AddWarning(IList<string>? warnings, string warning)
        {
            if (warnings == null)
                return;
            if (!warnings.Contains(warning))
                warnings.Add(warning);
        }
    }
}
