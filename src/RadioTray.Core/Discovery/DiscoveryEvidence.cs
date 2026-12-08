using System;
using RadioTray.Core.Entities;

namespace RadioTray.Core.Discovery
{
    /// <summary>Объясняет, где и каким способом анализатор нашёл станцию или поток.</summary>
    public sealed class DiscoveryEvidence
    {
        public DiscoveryEvidence()
        {
            Id = Guid.NewGuid();
            SourceUrl = string.Empty;
            Method = DiscoveryMethod.Unknown;
        }

        public Guid Id { get; set; }
        public string SourceUrl { get; set; }
        public DiscoveryMethod Method { get; set; }
        public string? Explanation { get; set; }
        public double? Confidence { get; set; }
    }
}