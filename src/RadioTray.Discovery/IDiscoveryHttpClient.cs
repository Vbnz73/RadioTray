using System;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Discovery
{
    /// <summary>Транспорт отделён от парсеров: его можно подменять в тестах.</summary>
    public interface IDiscoveryHttpClient
    {
        /// <summary>
        /// Загружает документ. Первый сетевой ход оплачивается вызывающим кодом до вызова;
        /// каждый переход редиректа дополнительно запрашивает слот бюджета через
        /// <paramref name="tryAcquireRequestSlot"/> (null — без ограничения, например в живых тестах).
        /// Каждый redirect-hop проверяется через <paramref name="isHopAllowed"/> ДО сетевого
        /// обращения и ДО расходования слота: false — переход блокируется без запроса
        /// (null — origin-политика не задана, например для страниц).
        /// </summary>
        Task<DiscoveryHttpDocument> GetAsync(
            Uri uri,
            int maxBytes,
            CancellationToken cancellationToken,
            Func<bool>? tryAcquireRequestSlot = null,
            Func<Uri, bool>? isHopAllowed = null);
    }
}
