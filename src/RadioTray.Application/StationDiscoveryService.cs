using System;
using System.Threading;
using System.Threading.Tasks;
using RadioTray.Core.Discovery;
using RadioTray.Discovery;

namespace RadioTray.Application
{
    /// <summary>Тонкий прикладной фасад для анализа страницы радиостанции.</summary>
    public sealed class StationDiscoveryService
    {
        private readonly RadioDiscoveryEngine _engine;

        public StationDiscoveryService(RadioDiscoveryEngine engine)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        }

        public Task<DiscoveryRunResult> DiscoverAsync(string pageUrl, CancellationToken cancellationToken)
        {
            return _engine.DiscoverAsync(pageUrl, cancellationToken);
        }
    }
}