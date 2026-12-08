using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Происхождение сведений о станции — страница и способ обнаружения.</summary>
    public sealed class StationSource
    {
        public StationSource()
        {
            Id = Guid.NewGuid();
            PageUrl = string.Empty;
            DiscoveredAtUtc = DateTime.UtcNow;
            Method = DiscoveryMethod.Unknown;
        }

        public Guid Id { get; set; }
        public Guid StationId { get; set; }
        public string PageUrl { get; set; }
        public DiscoveryMethod Method { get; set; }
        public DateTime DiscoveredAtUtc { get; set; }
    }
}