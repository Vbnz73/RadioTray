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

        public void Add(Uri uri, string contentType, string content)
        {
            Add(uri, uri, contentType, content);
        }

        /// <summary>Фикстура с отдельным итоговым адресом — моделирует один переход редиректа.</summary>
        public void Add(Uri uri, Uri finalUri, string contentType, string content)
        {
            var document = new DiscoveryHttpDocument(
                finalUri, contentType, Encoding.UTF8.GetBytes(content))
            {
                RedirectCount = uri.Equals(finalUri) ? 0 : 1
            };
            _documents[uri.AbsoluteUri] = document;
        }

        public Task<DiscoveryHttpDocument> GetAsync(Uri uri, int maxBytes, CancellationToken cancellationToken)
        {
            RequestedUris.Add(uri.AbsoluteUri);
            OnRequest?.Invoke(uri);
            cancellationToken.ThrowIfCancellationRequested();

            if (!_documents.TryGetValue(uri.AbsoluteUri, out var document))
                throw new InvalidOperationException("Fixture not found: " + uri);

            return Task.FromResult(document);
        }
    }
}
