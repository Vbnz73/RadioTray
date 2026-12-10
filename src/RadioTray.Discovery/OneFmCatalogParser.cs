using System;
using System.Collections.Generic;
using System.Text.Json;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery
{
    /// <summary>Разбирает публичный каталог каналов 1.FM из API 1cloud.fm.</summary>
    internal static class OneFmCatalogParser
    {
        public static IList<StationCandidate> Parse(string json, Uri sourcePage)
        {
            var result = new List<StationCandidate>();
            using (var document = JsonDocument.Parse(json ?? string.Empty))
            {
                if (!document.RootElement.TryGetProperty("data", out var data) ||
                    data.ValueKind != JsonValueKind.Array)
                    return result;

                foreach (var item in data.EnumerateArray())
                {
                    var name = ReadString(item, "display_name");
                    if (string.IsNullOrWhiteSpace(name))
                        name = ReadString(item, "channel_title");
                    // В каталоге у отдельных ссылок встречается лишняя точка в конце query string.
                    var streamUrl = ReadString(item, "broadcast_mp3_link").Trim().TrimEnd('.', ',', ';');

                    if (string.IsNullOrWhiteSpace(name) ||
                        string.IsNullOrWhiteSpace(streamUrl) ||
                        !Uri.TryCreate(streamUrl, UriKind.Absolute, out var streamUri) ||
                        (streamUri.Scheme != Uri.UriSchemeHttp && streamUri.Scheme != Uri.UriSchemeHttps))
                        continue;

                    var candidate = new StationCandidate
                    {
                        Name = name.Trim(),
                        Description = ReadString(item, "description"),
                        WebsiteUrl = sourcePage.GetLeftPart(UriPartial.Authority) +
                            (string.IsNullOrEmpty(ReadString(item, "legacy_id"))
                                ? string.Empty
                                : "/channel/" + Uri.EscapeDataString(ReadString(item, "legacy_id"))),
                        LogoUrl = ReadString(item, "cover_art")
                    };

                    candidate.Streams.Add(new StreamCandidate
                    {
                        Url = streamUri.AbsoluteUri,
                        Label = "Прямой эфир",
                        Format = StreamFormat.DirectAudio,
                        FoundOnPageUrl = sourcePage.AbsoluteUri,
                        Method = DiscoveryMethod.PlayerConfiguration,
                        Confidence = 0.99
                    });

                    candidate.Evidence.Add(new DiscoveryEvidence
                    {
                        SourceUrl = "https://api.1cloud.fm/api/channels?optimized=true",
                        Method = DiscoveryMethod.PlayerConfiguration,
                        Explanation = "Канал и адрес прямого эфира получены из публичного каталога 1.FM.",
                        Confidence = 0.99
                    });

                    result.Add(candidate);
                }
            }

            return result;
        }

        private static string ReadString(JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(propertyName, out var value) ||
                value.ValueKind != JsonValueKind.String)
                return string.Empty;
            return value.GetString() ?? string.Empty;
        }
    }
}
