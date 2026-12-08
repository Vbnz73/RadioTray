using System;
using System.Collections.Generic;

namespace RadioTray.Core.Discovery
{
    /// <summary>Предлагаемая станция из результатов анализа; ещё не сохранённая в библиотеку.</summary>
    public sealed class StationCandidate
    {
        public StationCandidate()
        {
            Id = Guid.NewGuid();
            Name = string.Empty;
            GenreNames = new List<string>();
            Streams = new List<StreamCandidate>();
            Evidence = new List<DiscoveryEvidence>();
        }

        public Guid Id { get; set; }
        public string Name { get; set; }
        public string? Description { get; set; }
        public string? SuggestedBroadcasterName { get; set; }
        public string? CountryCode { get; set; }
        public string? LanguageCode { get; set; }
        public string? WebsiteUrl { get; set; }
        public string? LogoUrl { get; set; }
        public IList<string> GenreNames { get; }
        public IList<StreamCandidate> Streams { get; }
        public IList<DiscoveryEvidence> Evidence { get; }
    }
}