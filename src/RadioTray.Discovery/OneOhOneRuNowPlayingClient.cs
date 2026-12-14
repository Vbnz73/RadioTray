using AngleSharp.Html.Parser;
using System;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Получает последний элемент истории эфира 101.ru для ID канала из URL потока.
    /// На 101.ru один элемент может быть музыкальной композицией или разговорным фрагментом.
    /// </summary>
    public sealed class OneOhOneRuNowPlayingClient
    {
        private readonly HttpClient _http;

        public OneOhOneRuNowPlayingClient(HttpClient httpClient)
        {
            _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        public async Task<StreamNowPlaying?> GetCurrentAsync(Uri streamUri, CancellationToken cancellationToken)
        {
            return await GetCurrentAsync(streamUri, null, cancellationToken).ConfigureAwait(false);
        }

        public async Task<StreamNowPlaying?> GetCurrentAsync(Uri streamUri, Uri stationWebsiteUri, CancellationToken cancellationToken)
        {
            var channelId = GetChannelId(streamUri, stationWebsiteUri);
            if (channelId == null)
                return null;

            var endpoint = new Uri("https://101.ru/radio-history/id/" + channelId + "/type/channel/count/20");
            using (var request = new HttpRequestMessage(HttpMethod.Get, endpoint))
            using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var html = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return ParseCurrent(html);
            }
        }

        public static string GetChannelId(Uri streamUri)
        {
            return GetChannelId(streamUri, null);
        }

        public static string GetChannelId(Uri streamUri, Uri stationWebsiteUri)
        {
            if (streamUri == null)
                return null;

            var streamIs101 = streamUri.Host.Equals("101.ru", StringComparison.OrdinalIgnoreCase) ||
                              streamUri.Host.EndsWith(".101.ru", StringComparison.OrdinalIgnoreCase);
            var websiteIs101 = stationWebsiteUri != null &&
                               (stationWebsiteUri.Host.Equals("101.ru", StringComparison.OrdinalIgnoreCase) ||
                                stationWebsiteUri.Host.EndsWith(".101.ru", StringComparison.OrdinalIgnoreCase));

            // Сначала пробуем ID из технического URL самого потока.
            if (streamIs101)
            {
                var streamLast = streamUri.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault();
                if (!string.IsNullOrWhiteSpace(streamLast) && Regex.IsMatch(streamLast, @"^\d+$"))
                    return streamLast;
            }

            // Адрес аудиосервера может быть на другом домене. Тогда ID берём с сайта станции.
            if (websiteIs101)
            {
                var websiteLast = stationWebsiteUri.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault();
                if (!string.IsNullOrWhiteSpace(websiteLast) && Regex.IsMatch(websiteLast, @"^\d+$"))
                    return websiteLast;
            }

            return null;
        }

        public static StreamNowPlaying? ParseCurrent(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
                return null;

            var document = new HtmlParser().ParseDocument(html);
            var firstItem = document.QuerySelector("li.grid__item");
            if (firstItem == null)
                return null;

            var title = Clean(firstItem.QuerySelector(".grid__title [itemprop='name']")?.TextContent)
                ?? Clean(firstItem.QuerySelector(".grid__title")?.TextContent);
            var artist = Clean(firstItem.QuerySelector(".grid__desc [itemprop='name']")?.TextContent)
                ?? Clean(firstItem.QuerySelector(".grid__desc")?.TextContent);

            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist))
                return null;

            return new StreamNowPlaying
            {
                Station = "101.ru",
                Artist = artist,
                Title = title,
                Source = "101.ru radio history"
            };
        }

        private static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            return Regex.Replace(value, @"\s+", " ").Trim();
        }
    }
}
