using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Личный тег, принадлежащий конкретному профилю, а не глобальному справочнику жанров.</summary>
    public sealed class ProfileTag
    {
        public ProfileTag()
        {
            Id = Guid.NewGuid();
            Name = string.Empty;
        }

        public Guid Id { get; set; }
        public Guid ProfileId { get; set; }
        public string Name { get; set; }
    }
}