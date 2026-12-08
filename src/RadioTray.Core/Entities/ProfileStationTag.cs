using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Связь личного тега профиля с конкретной станцией.</summary>
    public sealed class ProfileStationTag
    {
        public Guid ProfileId { get; set; }
        public Guid StationId { get; set; }
        public Guid TagId { get; set; }
    }
}