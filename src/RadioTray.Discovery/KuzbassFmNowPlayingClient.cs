using AngleSharp.Html.Parser;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Получает текущую композицию из официального блока эфира Kuzbass FM.
    /// Это один из адаптеров общего механизма Now Playing; для остальных станций
    /// используются метаданные самого потока или отдельные адаптеры.
    /// </summary>
    public sealed class KuzbassFmNowPlayingClient
    {
        private static readonly Uri Endpoint = new Uri("https://kuzbassfm.ru/includes/_air.php");
        private static readonly Regex TimePrefix = new Regex(@"^\s*\d{1,2}:\d{2}\s*", RegexOptions.Compiled);
        private readonly HttpClient _http;

        public KuzbassFmNowPlayingClient(HttpClient httpClient)
        {
            _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        public async Task<StreamNowPlaying?> GetCurrentAsync(CancellationToken cancellationToken)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, Endpoint))
            {
                // Сайт отдаёт этот служебный блок так же, как обычному браузеру.
                // Явные заголовки помогают избежать отказа на некоторых конфигурациях HTTP-клиента .NET Framework.
                request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                request.Headers.Referrer = new Uri("https://kuzbassfm.ru/");

                using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                    var html = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return ParseCurrent(html);
                }
            }
        }

        public static StreamNowPlaying? ParseCurrent(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
                return null;

            var document = new HtmlParser().ParseDocument(html);
            var current = document.QuerySelector("li.now");
            if (current == null)
                return null;

            string Read(params string[] selectors)
            {
                foreach (var selector in selectors)
                {
                    var node = current.QuerySelector(selector);
                    var value = Clean(node?.TextContent);
                    if (!string.IsNullOrWhiteSpace(value))
                        return value;
                }
                return null;
            }

            var artist = Read(".artist", ".performer", "[class*='artist']");
            var title = Read(".song", ".track", ".title", "[class*='song']", "[class*='track']");

            // Реальная разметка Kuzbass FM: внутри div исполнитель и композиция
            // разделены тегом <br>, отдельных CSS-классов у них нет.
            if (string.IsNullOrWhiteSpace(artist) && string.IsNullOrWhiteSpace(title))
            {
                var detailsHtml = current.QuerySelector("div")?.InnerHtml ?? string.Empty;
                var parts = Regex.Split(detailsHtml, @"<br\s*/?>", RegexOptions.IgnoreCase)
                    .Select(CleanHtmlFragment)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .ToArray();

                if (parts.Length >= 2)
                {
                    artist = parts[0];
                    title = parts[1];
                }
                else if (parts.Length == 1)
                {
                    title = parts[0];
                }
            }

            var explicitText = Read(".name", ".text", "[class*='name']");
            var combined = Clean(current.TextContent);
            combined = TimePrefix.Replace(combined ?? string.Empty, string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(title))
                title = explicitText;

            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist))
                title = combined;

            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist))
                return null;

            return new StreamNowPlaying
            {
                Station = "Кузбасс FM",
                Artist = artist,
                Title = title,
                Source = "Kuzbass FM air page"
            };
        }

        private static string CleanHtmlFragment(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var withoutTags = Regex.Replace(value, @"<[^>]+>", " ");
            return Clean(WebUtility.HtmlDecode(withoutTags));
        }

        private static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            return Regex.Replace(value, @"\s+", " ").Trim();
        }
    }

    /// <summary>Единая модель для музыки, передач и произвольного названия эфира.</summary>
    public sealed class StreamNowPlaying
    {
        public string Station { get; set; }
        public string Artist { get; set; }
        public string Title { get; set; }
        public string Source { get; set; }

        public string DisplayText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Artist) && !string.IsNullOrWhiteSpace(Title))
                    return Artist.Trim() + " — " + Title.Trim();
                if (!string.IsNullOrWhiteSpace(Title))
                    return Title.Trim();
                if (!string.IsNullOrWhiteSpace(Artist))
                    return Artist.Trim();
                return null;
            }
        }
    }
}
