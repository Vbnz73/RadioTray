using System;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Discovery
{
    /// <summary>Транспорт отделён от парсеров: его можно подменять в тестах.</summary>
    public interface IDiscoveryHttpClient
    {
        Task<DiscoveryHttpDocument> GetAsync(Uri uri, int maxBytes, CancellationToken cancellationToken);
    }
}
