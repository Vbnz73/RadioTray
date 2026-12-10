using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Сайт-каталог, на котором RadioTray обнаруживает радиостанции.</summary>
    public sealed class Site
    {
        public Site()
        {
            Id = Guid.NewGuid();
            Name = string.Empty;
            CanonicalUrl = string.Empty;
            CreatedAtUtc = DateTime.UtcNow;
        }

        public Guid Id { get; set; }
        public string Name { get; set; }
        public string CanonicalUrl { get; set; }
        public DateTime CreatedAtUtc { get; set; }
    }
}
