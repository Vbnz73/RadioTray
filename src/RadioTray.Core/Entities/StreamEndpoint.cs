using System;
using System.Collections.Generic;

namespace RadioTray.Core.Entities
{
    /// <summary>Конкретный технический адрес и вариант вещания внутри радиостанции.</summary>
    public sealed class StreamEndpoint
    {
        public StreamEndpoint()
        {
            Id = Guid.NewGuid();
            Url = string.Empty;
            DisplayName = string.Empty;
            Format = StreamFormat.Unknown;
            Role = StreamRole.Unknown;
            ContentType = StreamContentType.Unknown;
            LastCheckStatus = StreamCheckStatus.Unknown;
            GenreIds = new HashSet<Guid>();
        }

        public Guid Id { get; set; }
        public Guid StationId { get; set; }
        public string Url { get; set; }
        /// <summary>Название, которое показываем пользователю; может быть задано вручную.</summary>
        public string DisplayName { get; set; }
        /// <summary>Исходное имя, полученное с сайта или из метаданных сервера.</summary>
        public string? SourceName { get; set; }
        public StreamContentType ContentType { get; set; }
        public ISet<Guid> GenreIds { get; }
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
