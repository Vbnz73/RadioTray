using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Организация или бренд, объединяющий несколько самостоятельных станций.</summary>
    public sealed class Broadcaster
    {
        public Broadcaster()
        {
            Id = Guid.NewGuid();
            Name = string.Empty;
        }

        public Guid Id { get; set; }
        public string Name { get; set; }
        public string? Description { get; set; }
        public string? WebsiteUrl { get; set; }
        public string? LogoUrl { get; set; }
    }
}