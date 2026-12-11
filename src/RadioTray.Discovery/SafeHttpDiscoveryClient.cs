using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Discovery
{
    /// <summary>
    /// HTTP-транспорт с ручной обработкой редиректов, лимитом размера и предварительной фильтрацией SSRF-адресов.
    /// Каждый адрес и каждый переход проверяются до отправки запроса.
    /// В .NET Framework HttpClient повторно разрешает DNS при соединении: защита от DNS rebinding не полная.
    /// </summary>
    public sealed class SafeHttpDiscoveryClient : IDiscoveryHttpClient, IDisposable
    {
        private readonly HttpClient _client;
        private readonly bool _ownsClient;
        private readonly int _maxRedirects;
        private readonly int _timeoutSeconds;
        // Резолвер DNS выделен для детерминированных тестов: тесты подменяют его и не
        // зависят от внешнего DNS/сети. В бою — системный Dns.GetHostAddressesAsync.
        private readonly Func<string, Task<IPAddress[]>> _resolveDns;

        public SafeHttpDiscoveryClient(DiscoveryOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            _maxRedirects = Math.Max(0, options.MaxRedirects);
            _timeoutSeconds = Math.Max(1, options.TimeoutSeconds);

            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };

            _client = new HttpClient(handler, true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            _ownsClient = true;
            _resolveDns = host => Dns.GetHostAddressesAsync(host);
            // Некоторые радиосайты блокируют неизвестные User-Agent. Используем обычный браузерный заголовок.
            _client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            _client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/json,application/vnd.apple.mpegurl,application/x-mpegURL,audio/x-mpegurl,audio/*,text/plain;q=0.8,*/*;q=0.2");
        }

        /// <summary>
        /// Конструктор с подменённым HttpClient и DNS-резолвером (используется в тестах
        /// для проверки порядка сетевых обращений без обращения к внешнему DNS и сети).
        /// Клиентом не владеет и не освобождается; <paramref name="resolveDns"/> = null —
        /// системный резолвер.
        /// </summary>
        public SafeHttpDiscoveryClient(
            DiscoveryOptions options,
            HttpClient client,
            Func<string, Task<IPAddress[]>>? resolveDns = null)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _maxRedirects = Math.Max(0, options.MaxRedirects);
            _timeoutSeconds = Math.Max(1, options.TimeoutSeconds);
            _ownsClient = false;
            _resolveDns = resolveDns ?? (host => Dns.GetHostAddressesAsync(host));
        }

        /// <summary>
        /// Различает пользовательскую отмену и внутренний HTTP timeout:
        /// если пользовательский токен отменён — исходная OperationCanceledException (отмена
        /// пользователя пробрасывается как отмена сеанса), иначе — TimeoutException (ошибка
        /// отдельного запроса, а не отмена всей сессии).
        /// </summary>
        public static Exception TranslateCancellation(
            OperationCanceledException exception, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
                return exception;
            return new TimeoutException("HTTP-запрос превысил лимит времени ожидания.");
        }

        public async Task<DiscoveryHttpDocument> GetAsync(
            Uri uri,
            int maxBytes,
            CancellationToken cancellationToken,
            Func<bool>? tryAcquireRequestSlot = null,
            Func<Uri, bool>? isHopAllowed = null)
        {
            if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));

            var current = uri ?? throw new ArgumentNullException(nameof(uri));
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));

                try
                {
                    for (var redirect = 0; ; redirect++)
                    {
                        // Политика допустимости перехода (например, same-origin для API)
                        // проверяется ДО сетевого обращения и ДО расходования бюджетного слота:
                        // запрещённый hop не получает ни запроса, ни слота.
                        if (redirect > 0 && isHopAllowed != null && !isHopAllowed(current))
                            throw new InvalidOperationException(
                                "Политика безопасности: редирект на другой origin запрещён до сетевого обращения: " + current);

                        // SSRF-проверка адреса и публичности IP — до списания слота:
                        // запрещённый адрес не расходует бюджет на несуществующий запрос.
                        await ValidatePublicHttpUriAsync(current, timeout.Token).ConfigureAwait(false);

                        // Первый ход оплачен вызывающим кодом (проверка не списывает повторно);
                        // каждый разрешённый redirect-hop — отдельный сетевой ход: слот
                        // запрашивается только после политики и SSRF, до отправки.
                        if (redirect > 0 && tryAcquireRequestSlot != null && !tryAcquireRequestSlot())
                            throw new InvalidOperationException(
                                "Достигнут лимит количества страниц и плейлистов для одного анализа.");

                    using (var request = new HttpRequestMessage(HttpMethod.Get, current))
                    using (var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                    {
                        if (IsRedirect(response.StatusCode))
                        {
                            if (redirect >= _maxRedirects)
                                throw new InvalidOperationException("Превышено допустимое число перенаправлений.");

                            var location = response.Headers.Location;
                            if (location == null)
                                throw new InvalidOperationException("Сервер вернул перенаправление без адреса Location.");

                            current = location.IsAbsoluteUri ? location : new Uri(current, location);
                            continue;
                        }

                        if (!response.IsSuccessStatusCode)
                            throw new HttpRequestException("Сервер вернул HTTP " + (int)response.StatusCode + " (" + response.ReasonPhrase + ").");

                        if (response.Content.Headers.ContentLength.HasValue &&
                            response.Content.Headers.ContentLength.Value > maxBytes)
                            throw new InvalidOperationException("Ответ превышает установленный лимит размера.");

                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = new MemoryStream())
                        {
                            var buffer = new byte[81920];
                            int read;
                            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
                            {
                                if (output.Length + read > maxBytes)
                                    throw new InvalidOperationException("Ответ превышает установленный лимит размера.");
                                output.Write(buffer, 0, read);
                            }

                            var contentType = response.Content.Headers.ContentType == null
                                ? string.Empty
                                : response.Content.Headers.ContentType.MediaType ?? string.Empty;

                            // redirect — число выполненных переходов редиректов этого вызова GetAsync.
                            return new DiscoveryHttpDocument(current, contentType, output.ToArray())
                            {
                                RedirectCount = redirect
                            };
                        }
                    }
                }
                }
                catch (OperationCanceledException ex)
                {
                    // Пользовательская отмена остаётся отменой; внутренний timeout (CancelAfter)
                    // превращается в ошибку отдельного запроса, а не в отмену сеанса.
                    throw TranslateCancellation(ex, cancellationToken);
                }
            }
        }

        private static bool IsRedirect(HttpStatusCode status)
        {
            var code = (int)status;
            return code == 301 || code == 302 || code == 303 || code == 307 || code == 308;
        }

        private async Task ValidatePublicHttpUriAsync(Uri uri, CancellationToken cancellationToken)
        {
            if (uri == null || !uri.IsAbsoluteUri ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(uri.UserInfo))
                throw new InvalidOperationException("Разрешены только абсолютные HTTP/HTTPS-адреса без учётных данных.");

            var host = uri.DnsSafeHost.TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0 || host == "localhost" ||
                host.EndsWith(".localhost", StringComparison.Ordinal) ||
                host.EndsWith(".local", StringComparison.Ordinal) ||
                host.EndsWith(".internal", StringComparison.Ordinal))
                throw new InvalidOperationException("Локальные и внутренние адреса запрещены.");

            IPAddress[] addresses;
            IPAddress literal;
            if (IPAddress.TryParse(host, out literal))
                addresses = new[] { literal };
            else
            {
                // Резолвер (системный или подменённый в тестах) не принимает CancellationToken:
                // ограничиваем ожидание тайм-аутом сеанса.
                var lookup = _resolveDns(host);
                using (var dnsWait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    var cancelled = Task.Delay(Timeout.Infinite, dnsWait.Token);
                    var completed = await Task.WhenAny(lookup, cancelled).ConfigureAwait(false);
                    if (completed != lookup)
                    {
                        // DNS-запрос продолжит работу в фоне; наблюдаем возможную ошибку после отмены.
                        _ = lookup.ContinueWith(task => { var ignored = task.Exception; },
                            TaskContinuationOptions.OnlyOnFaulted);
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    dnsWait.Cancel();
                    addresses = await lookup.ConfigureAwait(false);
                }
            }

            if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address)))
                throw new InvalidOperationException("Адрес разрешается в локальную, служебную или непубличную сеть; запрос заблокирован.");
        }

        private static bool IsPublicAddress(IPAddress address)
        {
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) ||
                address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None))
                return false;

            if (address.IsIPv4MappedToIPv6)
                return IsPublicAddress(address.MapToIPv4());

            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var bytes6 = address.GetAddressBytes();
                if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
                    return false;
                // Unique-local fc00::/7 и документационный диапазон 2001:db8::/32.
                if ((bytes6[0] & 0xFE) == 0xFC)
                    return false;
                // Блокируем переходные/служебные IPv6-диапазоны с встраиваемым IPv4.
                if (bytes6[0] == 0x20 && bytes6[1] == 0x01 && bytes6[2] <= 0x01)
                    return false; // 2001:0000::/23 (включая Teredo)
                if (bytes6[0] == 0x20 && bytes6[1] == 0x02)
                    return false; // 2002::/16 (6to4)
                if (bytes6[0] == 0x00 && bytes6[1] == 0x64 && bytes6[2] == 0xFF && bytes6[3] == 0x9B)
                    return false; // NAT64 well-known/local-use prefixes
                if (bytes6[0] == 0x20 && bytes6[1] == 0x01 && bytes6[2] == 0x0D && bytes6[3] == 0xB8)
                    return false; // 2001:db8::/32 documentation range
                return true;
            }

            if (address.AddressFamily != AddressFamily.InterNetwork)
                return false;

            var b = address.GetAddressBytes();
            if (b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224)
                return false;
            if (b[0] == 169 && b[1] == 254)
                return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                return false;
            if (b[0] == 192 && b[1] == 168)
                return false;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                return false;
            if (b[0] == 192 && b[1] == 0 && b[2] == 0)
                return false;
            if (b[0] == 192 && b[1] == 0 && b[2] == 2)
                return false;
            if (b[0] == 192 && b[1] == 88 && b[2] == 99)
                return false;
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19))
                return false;
            if (b[0] == 198 && b[1] == 51 && b[2] == 100)
                return false;
            if (b[0] == 203 && b[1] == 0 && b[2] == 113)
                return false;
            return true;
        }

        public void Dispose()
        {
            // Подменённый HttpClient (тестовый конструктор) принадлежит вызывающему коду.
            if (_ownsClient)
                _client.Dispose();
        }
    }
}
