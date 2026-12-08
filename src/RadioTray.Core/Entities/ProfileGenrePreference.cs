using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Персональное отношение профиля к жанру: обычный, предпочитаемый или скрытый.</summary>
    public sealed class ProfileGenrePreference
    {
        public Guid ProfileId { get; set; }
        public Guid GenreId { get; set; }
        public GenrePreferenceLevel PreferenceLevel { get; set; }
        public int SortOrder { get; set; }
    }
}