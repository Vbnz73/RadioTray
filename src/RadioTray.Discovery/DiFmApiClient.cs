using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Независимая модель ответов AudioAddict DI.FM API.
    /// Реализована по наблюдаемому JSON-контракту; код сторонних плееров не копируется.
    /// </summary>
    public sealed class DiFmChannel
    {
        public long Id { get; set; }
        public string Key { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        [JsonPropertyName("description_short")]
        public string DescriptionShort { get; set; } = string.Empty;
        public JsonElement Images { get; set; }
        [JsonIgnore]
        public List<string> GenreNames { get; } = new List<string>();
    }

    public sealed class DiFmChannelFilter
    {
        public long Id { get; set; }
        public string Key { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Display { get; set; }
        public bool Genre { get; set; }
        [JsonPropertyName("channel_ids")]
        public List<long> ChannelIds { get; set; } = new List<long>();
    }

    public sealed class DiFmTrack
    {
        public long Id { get; set; }
        [JsonPropertyName("display_artist")]
        public string? DisplayArtist { get; set; }
        [JsonPropertyName("display_title")]
        public string? DisplayTitle { get; set; }
        public string? Track { get; set; }
        public DiFmTrackContent? Content { get; set; }

        /// <summary>Возвращает только HTTPS URL; временные подписанные URL нельзя сохранять в библиотеке.</summary>
        public Uri? GetAudioUri()
        {
            var raw = Content?.Assets != null && Content.Assets.Count > 0
                ? Content.Assets[0].Url
                : null;
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            if (raw.StartsWith("//", StringComparison.Ordinal))
                raw = "https:" + raw;

            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host) ||
                !string.IsNullOrEmpty(uri.UserInfo))
                return null;

            return uri;
        }

        public string GetDisplayName()
        {
            if (!string.IsNullOrWhiteSpace(DisplayArtist) && !string.IsNullOrWhiteSpace(DisplayTitle))
                return DisplayArtist + " — " + DisplayTitle;
            if (!string.IsNullOrWhiteSpace(DisplayTitle))
                return DisplayTitle!;
            if (!string.IsNullOrWhiteSpace(Track))
                return Track!;
            return "Track #" + Id;
        }
    }

    public sealed class DiFmTrackContent
    {
        public List<DiFmTrackAsset> Assets { get; set; } = new List<DiFmTrackAsset>();
    }

    public sealed class DiFmTrackAsset
    {
        public string Url { get; set; } = string.Empty;
    }

    public sealed class DiFmRoutine
    {
        public List<DiFmTrack> Tracks { get; set; } = new List<DiFmTrack>();
    }

    /// <summary>
    /// Сессионные данные в памяти. Секреты не выводятся в ToString и не должны попадать в журнал.
    /// Постоянное хранение будет добавлено отдельно через защищённое хранилище Windows.
    /// </summary>
    public sealed class DiFmSession
    {
        public DiFmSession(long memberId, string sessionKey, string userAgent)
        {
            if (memberId <= 0) throw new ArgumentOutOfRangeException(nameof(memberId));
            if (string.IsNullOrWhiteSpace(sessionKey)) throw new ArgumentException("Session key is required.", nameof(sessionKey));
            if (string.IsNullOrWhiteSpace(userAgent)) throw new ArgumentException("User-Agent is required.", nameof(userAgent));
            MemberId = memberId;
            SessionKey = sessionKey;
            UserAgent = userAgent;
        }

        public long MemberId { get; }
        public string SessionKey { get; }
        public string UserAgent { get; }
    }

    /// <summary>
    /// Минимальный HTTP-клиент DI.FM: каталог, жанровые фильтры и очередь live-трека.
    /// Аутентификация выполняется сессией, полученной отдельным безопасным login-flow.
    /// </summary>
    public sealed class DiFmApiClient
    {
        private static readonly Uri ApiRoot = new Uri("https://api.audioaddict.com/v1/di/");
        private readonly HttpClient _http;

        public DiFmApiClient(HttpClient httpClient)
        {
            _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        /// <summary>
        /// Создаёт пользовательскую сессию через AudioAddict member_sessions.
        /// Пароль передаётся только по HTTPS и не сохраняется; вызывающий код не должен
        /// записывать его или ответ API в журнал.
        /// </summary>
        public async Task<DiFmSession> CreateSessionAsync(
            string email, string password, string userAgent, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(email))
                throw new ArgumentException("DI.FM email is required.", nameof(email));
            if (string.IsNullOrEmpty(password))
                throw new ArgumentException("DI.FM password is required.", nameof(password));
            if (string.IsNullOrWhiteSpace(userAgent))
                throw new ArgumentException("User-Agent is required.", nameof(userAgent));

            // Это публичные идентификаторы приложения-клиента AudioAddict, а не учётные
            // данные пользователя. Они нужны только для создания member-сессии.
            const string clientId = "ephemeron";
            const string clientSecret = "dayeiph0ne@pp";
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + clientSecret));
            var payload = JsonSerializer.Serialize(new
            {
                member_session = new { username = email.Trim(), password }
            });

            using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri(ApiRoot, "member_sessions")))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
                request.Headers.UserAgent.ParseAdd(userAgent);
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

                using (var response = await _http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    if (response.StatusCode == (System.Net.HttpStatusCode)422)
                        throw new DiFmAuthenticationException("DI.FM не принял логин или пароль.");

                    response.EnsureSuccessStatusCode();
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var document = await JsonDocument.ParseAsync(
                        stream, cancellationToken: cancellationToken).ConfigureAwait(false))
                    {
                        var root = document.RootElement;
                        if (!root.TryGetProperty("key", out var keyElement) ||
                            keyElement.ValueKind != JsonValueKind.String ||
                            string.IsNullOrWhiteSpace(keyElement.GetString()))
                            throw new JsonException("DI.FM login response has no session key.");

                        if (!root.TryGetProperty("member", out var member) ||
                            !member.TryGetProperty("id", out var idElement) ||
                            !idElement.TryGetInt64(out var memberId) || memberId <= 0)
                            throw new JsonException("DI.FM login response has no valid member id.");

                        return new DiFmSession(memberId, keyElement.GetString()!, userAgent);
                    }
                }
            }
        }

        public async Task<IReadOnlyList<DiFmChannel>> GetChannelsAsync(CancellationToken cancellationToken)
        {
            using (var response = await _http.GetAsync(
                new Uri(ApiRoot, "channel_filters/key/default?shallow=0"), cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false))
                {
                    if (!document.RootElement.TryGetProperty("channels", out var channels) ||
                        channels.ValueKind != JsonValueKind.Array)
                        throw new JsonException("DI.FM channel catalogue has no channels array.");

                    return JsonSerializer.Deserialize<List<DiFmChannel>>(channels.GetRawText(),
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                        ?? new List<DiFmChannel>();
                }
            }
        }

        /// <summary>Загружает каналы и назначает жанры каждому каналу, а не станции целиком.</summary>
        public async Task<IReadOnlyList<DiFmChannel>> GetChannelCatalogAsync(CancellationToken cancellationToken)
        {
            var channelsTask = GetChannelsAsync(cancellationToken);
            var filtersTask = GetGenreFiltersAsync(cancellationToken);
            await Task.WhenAll(channelsTask, filtersTask).ConfigureAwait(false);

            var channels = new List<DiFmChannel>(channelsTask.Result);
            var byId = new Dictionary<long, DiFmChannel>();
            foreach (var channel in channels)
                byId[channel.Id] = channel;

            foreach (var filter in filtersTask.Result)
            {
                foreach (var channelId in filter.ChannelIds)
                {
                    if (!byId.TryGetValue(channelId, out var channel) || string.IsNullOrWhiteSpace(filter.Name))
                        continue;
                    if (!channel.GenreNames.Exists(name => string.Equals(name, filter.Name, StringComparison.OrdinalIgnoreCase)))
                        channel.GenreNames.Add(filter.Name.Trim());
                }
            }
            return channels;
        }

        public async Task<IReadOnlyList<DiFmChannelFilter>> GetGenreFiltersAsync(CancellationToken cancellationToken)
        {
            using (var response = await _http.GetAsync(
                new Uri(ApiRoot, "channel_filters?shallow=1"), cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    var all = await JsonSerializer.DeserializeAsync<List<DiFmChannelFilter>>(
                        stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
                        cancellationToken).ConfigureAwait(false) ?? new List<DiFmChannelFilter>();

                    return all.FindAll(filter => filter.Display && filter.Genre);
                }
            }
        }

        public async Task<IReadOnlyList<DiFmTrack>> GetChannelRoutineAsync(
            DiFmSession session, long channelId, bool tuneIn, CancellationToken cancellationToken)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (channelId <= 0) throw new ArgumentOutOfRangeException(nameof(channelId));

            var uri = new Uri(ApiRoot,
                "routines/channel/" + channelId + "?tune_in=" + (tuneIn ? "1" : "0"));
            using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                request.Headers.TryAddWithoutValidation("X-Session-Key", session.SessionKey);
                request.Headers.UserAgent.ParseAdd(session.UserAgent);

                using (var response = await _http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    {
                        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (string.Equals(body.Trim(), "Invalid Session", StringComparison.OrdinalIgnoreCase))
                            throw new DiFmSessionExpiredException();
                    }

                    response.EnsureSuccessStatusCode();
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    {
                        var routine = await JsonSerializer.DeserializeAsync<DiFmRoutine>(
                            stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
                            cancellationToken).ConfigureAwait(false);
                        return routine?.Tracks ?? new List<DiFmTrack>();
                    }
                }
            }
        }
    }

    public sealed class DiFmAuthenticationException : Exception
    {
        public DiFmAuthenticationException(string message) : base(message) { }
    }

    public sealed class DiFmSessionExpiredException : Exception
    {
        public DiFmSessionExpiredException()
            : base("Сессия DI.FM больше не действительна. Требуется повторная авторизация.")
        {
        }
    }
}
