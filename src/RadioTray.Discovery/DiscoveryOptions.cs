namespace RadioTray.Discovery
{
    public sealed class DiscoveryOptions
    {
        public int MaxPageBytes { get; set; } = 2 * 1024 * 1024;
        public int MaxPlaylistBytes { get; set; } = 512 * 1024;
        public int MaxRedirects { get; set; } = 5;
        public int MaxIframeDepth { get; set; } = 1;
        public int MaxPlaylistDepth { get; set; } = 2;
        public int TimeoutSeconds { get; set; } = 15;
        public int MaxRequests { get; set; } = 30;
        public int MaxCandidates { get; set; } = 200;
    }
}
