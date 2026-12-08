using System.Collections.Generic;
using RadioTray.Core.Discovery;

namespace RadioTray.Discovery
{
    /// <summary>Результат анализа и диагностические замечания; библиотека не изменяется.</summary>
    public sealed class DiscoveryRunResult
    {
        public DiscoveryRunResult(DiscoverySession session, IList<string> warnings)
        {
            Session = session;
            Warnings = warnings;
        }

        public DiscoverySession Session { get; }
        public IList<string> Warnings { get; }
    }
}
