using System;

namespace RadioTray.Core.Entities
{
    /// <summary>Персональные отношения одного профиля с одной станцией.</summary>
    public sealed class ProfileStationPreference
    {
        private int? _rating;

        public Guid ProfileId { get; set; }
        public Guid StationId { get; set; }
        public bool IsFavorite { get; set; }
        public bool IsHidden { get; set; }
        public int? Rating
        {
            get => _rating;
            set
            {
                if (value.HasValue && (value.Value < 1 || value.Value > 5))
                    throw new ArgumentOutOfRangeException(nameof(value), "Оценка должна быть от 1 до 5.");

                _rating = value;
            }
        }

        public string? Notes { get; set; }
        public Guid? PreferredStreamId { get; set; }
    }
}