using System;
using System.Collections.Generic;

namespace RadioTray.Core.Entities
{
    /// <summary>Отдельный эфир/канал, который пользователь может слушать и сохранять.</summary>
    public sealed class Station
    {
        private readonly List<StreamEndpoint> _streams;
        private readonly List<StationSource> _sources;

        public Station()
        {
            Id = Guid.NewGuid();
            Name = string.Empty;
            GenreIds = new HashSet<Guid>();
            _streams = new List<StreamEndpoint>();
            _sources = new List<StationSource>();
            AlternateNames = new List<string>();
        }

        public Guid Id { get; set; }
        public Guid? BroadcasterId { get; set; }
        public string Name { get; set; }
        public string? Description { get; set; }
        public string? CountryCode { get; set; }
        public string? LanguageCode { get; set; }
        public string? WebsiteUrl { get; set; }
        public string? LogoUrl { get; set; }

        /// <summary>Одна станция может относиться к нескольким жанрам.</summary>
        public ISet<Guid> GenreIds { get; }

        /// <summary>Варианты качества, формата и резервные адреса одной станции.</summary>
        public IReadOnlyList<StreamEndpoint> Streams => _streams.AsReadOnly();

        /// <summary>Страницы, на которых обнаружена эта станция.</summary>
        public IReadOnlyList<StationSource> Sources => _sources.AsReadOnly();

        public IList<string> AlternateNames { get; }

        public void AddStream(StreamEndpoint stream)
        {
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));

            // Связь со станцией задаётся здесь, чтобы не оставить поток без владельца.
            stream.StationId = Id;
            _streams.Add(stream);
        }

        public void AddSource(StationSource source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));

            source.StationId = Id;
            _sources.Add(source);
        }
    }
}