using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Жанр из расширяемого справочника. Иерархия необязательна.</summary>
    public sealed class Genre
    {
        public Genre()
        {
            Id = Guid.NewGuid();
            Name = string.Empty;
        }

        public Guid Id { get; set; }
        public string Name { get; set; }
        public Guid? ParentGenreId { get; set; }
        public bool IsSystemGenre { get; set; }
    }
}