namespace RadioTray.Core.Entities
{
    public enum StreamFormat
    {
        Unknown = 0,
        DirectAudio = 1,
        M3U = 2,
        PLS = 3,
        HLS = 4,
        XSPF = 5,
        WPL = 6
    }

    /// <summary>Назначение потока: прямой эфир, архив/запись или другой тип.</summary>
    public enum StreamContentType
    {
        Unknown = 0,
        Live = 1,
        RecordedProgram = 2,
        MusicChannel = 3,
        NewsChannel = 4,
        Podcast = 5,
        Other = 6
    }

    public enum StreamRole
    {
        Unknown = 0,
        Primary = 1,
        Alternate = 2,
        Backup = 3
    }

    public enum StreamCheckStatus
    {
        Unknown = 0,
        Available = 1,
        Unavailable = 2,
        RequiresAuthentication = 3,
        Unsupported = 4
    }

    public enum DiscoveryMethod
    {
        Unknown = 0,
        DirectUrl = 1,
        HtmlLink = 2,
        HtmlAudioElement = 3,
        Playlist = 4,
        PlayerConfiguration = 5,
        SiteAdapter = 6,
        Manual = 7
    }

    public enum DiscoverySessionStatus
    {
        Running = 0,
        Completed = 1,
        CompletedWithWarnings = 2,
        Failed = 3,
        Cancelled = 4
    }

    public enum GenrePreferenceLevel
    {
        Neutral = 0,
        Preferred = 1,
        Hidden = 2
    }
}