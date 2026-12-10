namespace RadioTray.Discovery
{
    public sealed class DiscoveryOptions
    {
        // Крупные каталоги (Radio Vibe / Radio-Online) могут отдавать несколько
        // мегабайт HTML и подключать десятки скриптов до конфигурации плеера.
        public int MaxPageBytes { get; set; } = 4 * 1024 * 1024;
        public int MaxPlaylistBytes { get; set; } = 1024 * 1024;
        public int MaxScriptBytes { get; set; } = 2 * 1024 * 1024;
        public int MaxScriptsPerPage { get; set; } = 24;
        public int MaxScriptDepth { get; set; } = 2;
        public int MaxRedirects { get; set; } = 5;
        public int MaxIframeDepth { get; set; } = 2;
        public int MaxPlaylistDepth { get; set; } = 3;
        public int TimeoutSeconds { get; set; } = 20;
        public int MaxRequests { get; set; } = 60;
        public int MaxCandidates { get; set; } = 500;
    }
}
