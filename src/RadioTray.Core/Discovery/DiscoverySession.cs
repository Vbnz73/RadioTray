using System;
using System.Collections.Generic;
using RadioTray.Core.Entities;

namespace RadioTray.Core.Discovery
{
    /// <summary>Один запуск анализа страницы. Его кандидаты не попадают в библиотеку автоматически.</summary>
    public sealed class DiscoverySession
    {
        public DiscoverySession()
        {
            Id = Guid.NewGuid();
            InputUrl = string.Empty;
            StartedAtUtc = DateTime.UtcNow;
            Status = DiscoverySessionStatus.Running;
            Candidates = new List<StationCandidate>();
        }

        public Guid Id { get; set; }
        public string InputUrl { get; set; }
        public DateTime StartedAtUtc { get; set; }
        public DateTime? CompletedAtUtc { get; set; }
        public DiscoverySessionStatus Status { get; set; }
        public IList<StationCandidate> Candidates { get; }
    }
}