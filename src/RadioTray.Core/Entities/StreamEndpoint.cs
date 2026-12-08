using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Конкретный технический адрес, по которому можно получить эфир станции.</summary>
    public sealed class StreamEndpoint
    {
        public StreamEndpoint()
        {
            Id = Guid.NewGuid();
            Url = string.Empty;
            Format = StreamFormat.Unknown;
            Role = StreamRole.Unknown;
            LastCheckStatus = StreamCheckStatus.Unknown;
        }

        public Guid Id { get; set; }
        public Guid StationId { get; set; }
        public string Url { get; set; }
        public StreamFormat Format { get; set; }
        public StreamRole Role { get; set; }
        public StreamCheckStatus LastCheckStatus { get; set; }
        public string? MimeType { get; set; }
        public string? Codec { get; set; }
        public int? BitrateKbps { get; set; }
        public int? SampleRateHz { get; set; }
        public int? ChannelCount { get; set; }
        public DateTime? LastCheckedUtc { get; set; }
        public string? LastCheckMessage { get; set; }
    }
}