using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Локальный профиль слушателя без обязательной регистрации или облачной учётной записи.</summary>
    public sealed class ListenerProfile
    {
        public ListenerProfile()
        {
            Id = Guid.NewGuid();
            Name = string.Empty;
            CreatedAtUtc = DateTime.UtcNow;
        }

        public Guid Id { get; set; }
        public string Name { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime? LastUsedAtUtc { get; set; }
    }
}