using System;
using RadioTray.Core.Entities;

namespace RadioTray.Core.Discovery
{
    /// <summary>Найденный адрес потока с происхождением и только подтверждёнными параметрами.</summary>
    public sealed class StreamCandidate
    {
        public StreamCandidate()
        {
            Id = Guid.NewGuid();
            Url = string.Empty;
            Label = string.Empty;
            Format = StreamFormat.Unknown;
            CheckStatus = StreamCheckStatus.Unknown;
        }

        public Guid Id { get; set; }
        public string Url { get; set; }
        public string Label { get; set; }
        public StreamFormat Format { get; set; }
        public StreamCheckStatus CheckStatus { get; set; }
        public string? MimeType { get; set; }
        public string? Codec { get; set; }
        public int? BitrateKbps { get; set; }
        public string? FoundOnPageUrl { get; set; }
        public DiscoveryMethod Method { get; set; }
        public double? Confidence { get; set; }
    }
}