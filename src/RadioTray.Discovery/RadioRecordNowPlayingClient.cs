using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Публичный источник Now Playing для сайта Radio Record.
    /// Контракт radioapi/stations/ используется самим веб-плеером Radio Record:
    /// ответ содержит result[] с полями artist, song, title и URL потоков.
    /// </summary>
    public sealed class RadioRecordNowPlayingClient
    {
        private static readonly Uri Endpoint = new Uri("https://www.radiorecord.ru/radioapi/stations/");
        private readonly HttpClient _http;

        public RadioRecordNowPlayingClient(HttpClient httpClient)
        {
            _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        public async Task<IReadOnlyList<RadioRecordStationNowPlaying>> GetStationsAsync(
            CancellationToken cancellationToken)
        {
            using (var response = await _http.GetAsync(Endpoint, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return ParseStations(json);
            }
        }

        public async Task<RadioRecordStationNowPlaying?> FindForStreamAsync(
            Uri streamUri, CancellationToken cancellationToken)
        {
            if (streamUri == null) throw new ArgumentNullException(nameof(streamUri));

            var stations = await GetStationsAsync(cancellationToken).ConfigureAwait(false);
            var requested = NormalizeStreamUri(streamUri);

            // Сначала точное совпадение адреса потока из каталога, затем — совпадение
            // пути/имени канала. Не подменяем текущий трек данными другой станции.
            var exact = stations.FirstOrDefault(item =>
                item.StreamUris.Any(uri => NormalizeStreamUri(uri) == requested));
            if (exact != null) return exact;

            var requestedPath = streamUri.AbsolutePath.TrimEnd('/');
            if (requestedPath.Length == 0) return null;

            return stations.FirstOrDefault(item =>
                item.StreamUris.Any(uri =>
                    string.Equals(uri.AbsolutePath.TrimEnd('/'), requestedPath,
                        StringComparison.OrdinalIgnoreCase)));
        }

        internal static IReadOnlyList<RadioRecordStationNowPlaying> ParseStations(string json)
        {
            using (var document = JsonDocument.Parse(json))
            {
                var root = document.RootElement;
                JsonElement items;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("result", out var result))
                    items = result;
                else
                    items = root;

                if (items.ValueKind != JsonValueKind.Array)
                    throw new JsonException("Radio Record response does not contain a station array.");

                var stations = new List<RadioRecordStationNowPlaying>();
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    var model = new RadioRecordStationNowPlaying
                    {
                        Id = ReadString(item, "id"),
                        Name = First(ReadString(item, "name"), ReadString(item, "station")),
                        Artist = ReadString(item, "artist"),
                        Song = First(ReadString(item, "song"), ReadString(item, "track")),
                        Title = ReadString(item, "title"),
                        IconUrl = First(ReadString(item, "icon"), ReadString(item, "image"))
                    };

                    foreach (var property in item.EnumerateObject())
                    {
                        if (property.Name.IndexOf("stream", StringComparison.OrdinalIgnoreCase) < 0 ||
                            property.Value.ValueKind != JsonValueKind.String)
                            continue;

                        var raw = property.Value.GetString();
                        if (Uri.TryCreate(raw, UriKind.Absolute, out var stream) &&
                            (stream.Scheme == Uri.UriSchemeHttps || stream.Scheme == Uri.UriSchemeHttp))
                            model.StreamUris.Add(stream);
                    }

                    if (!string.IsNullOrWhiteSpace(model.Artist) ||
                        !string.IsNullOrWhiteSpace(model.Song) ||
                        !string.IsNullOrWhiteSpace(model.Title))
                        stations.Add(model);
                }

                return stations;
            }
        }

        private static string? ReadString(JsonElement element, string property)
        {
            return element.TryGetProperty(property, out var value) &&
                   value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }

        private static string? First(params string?[] values)
        {
            return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
        }

        private static string NormalizeStreamUri(Uri uri)
        {
            return uri.GetLeftPart(UriPartial.Path).TrimEnd('/').ToLowerInvariant();
        }
    }

    public sealed class RadioRecordStationNowPlaying
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Artist { get; set; }
        public string? Song { get; set; }
        public string? Title { get; set; }
        public string? IconUrl { get; set; }
        public List<Uri> StreamUris { get; } = new List<Uri>();

        public string DisplayText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Artist) && !string.IsNullOrWhiteSpace(Song))
                    return Artist.Trim() + " — " + Song.Trim();
                if (!string.IsNullOrWhiteSpace(Song)) return Song.Trim();
                if (!string.IsNullOrWhiteSpace(Title)) return Title.Trim();
                return "Информация о композиции недоступна";
            }
        }
    }
}
