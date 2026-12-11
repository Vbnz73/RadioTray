using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Discovery.Tests
{
    /// <summary>
    /// In-memory HTTP-клиент для синтетических фикстур Discovery:
    /// CI не зависит от доступности сторонних радиосайтов.
    /// Поддерживает имитацию переходов редиректов (каждый hop запрашивает слот бюджета),
    /// отмену во время запроса (OnRequest) и ошибок запроса, включая timeout (FailureFactory).
    /// </summary>
    public sealed class FakeDiscoveryHttpClient : IDiscoveryHttpClient
    {
        private readonly Dictionary<string, DiscoveryHttpDocument> _documents =
            new Dictionary<string, DiscoveryHttpDocument>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Все фактически запрошенные адреса — для проверок лимитов и запретов.</summary>
        public IList<string> RequestedUris { get; } = new List<string>();

        /// <summary>
        /// Вызывается в начале каждого запроса (после регистрации адреса, до проверки токена) —
        /// моделирует отмену, пришедшую во время выполняющегося сетевого запроса.
        /// </summary>
        public Action<Uri>? OnRequest { get; set; }

        /// <summary>
        /// Возвращает ошибку запроса для конкретного адреса (например TimeoutException) —
        /// моделирует внутренний HTTP timeout отдельного запроса.
        /// </summary>
        public Func<Uri, Exception?>? FailureFactory { get; set; }

        public void Add(Uri uri, string contentType, string content)
        {
            Add(uri, uri, contentType, content);
        }

        /// <summary>Фикстура с отдельным итоговым адресом — моделирует переходы редиректа.</summary>
        public void Add(Uri uri, Uri finalUri, string contentType, string content)
        {
            Add(uri, finalUri, contentType, content, uri.Equals(finalUri) ? 0 : 1);
        }

        /// <summary>Фикстура с указанным числом redirect-хопов (каждый hop тратит слот бюджета).</summary>
        public void Add(Uri uri, Uri finalUri, string contentType, string content, int redirectHops)
        {
            var document = new DiscoveryHttpDocument(
                finalUri, contentType, Encoding.UTF8.GetBytes(content))
            {
                RedirectCount = Math.Max(0, redirectHops)
            };
            _documents[uri.AbsoluteUri] = document;
        }

        public Task<DiscoveryHttpDocument> GetAsync(
            Uri uri,
            int maxBytes,
            CancellationToken cancellationToken,
            Func<bool>? tryAcquireRequestSlot = null,
            Func<Uri, bool>? isHopAllowed = null)
        {
            RequestedUris.Add(uri.AbsoluteUri);
            OnRequest?.Invoke(uri);

            if (FailureFactory != null)
            {
                var failure = FailureFactory(uri);
                if (failure != null)
                    throw failure;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (!_documents.TryGetValue(uri.AbsoluteUri, out var document))
                throw new InvalidOperationException("Fixture not found: " + uri);

            // Имитация редиректов клиента: первый ход оплачен вызывающим кодом,
            // каждый последующий hop: сначала политика допустимости (ДО сетевого
            // обращения — запрещённый hop не попадает в лог запросов), затем слот
            // бюджета, затем факт «выполнения» hop-запроса.
            for (var hop = 1; hop <= document.RedirectCount; hop++)
            {
                if (isHopAllowed != null && !isHopAllowed(document.FinalUri))
                    throw new InvalidOperationException(
                        "Политика безопасности: редирект на другой origin запрещён до сетевого обращения: " +
                        document.FinalUri);

                if (tryAcquireRequestSlot != null && !tryAcquireRequestSlot())
                    throw new InvalidOperationException(
                        "Достигнут лимит количества страниц и плейлистов для одного анализа.");

                // Фактический сетевой hop: адрес фиксируется в логе запросов.
                if (!RequestedUris.Contains(document.FinalUri.AbsoluteUri))
                    RequestedUris.Add(document.FinalUri.AbsoluteUri);
            }

            return Task.FromResult(document);
        }
    }
}
