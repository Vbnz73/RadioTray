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

        // Этап A: ограниченный обход каталога и sitemap.
        // Значения подобраны так, чтобы уложиться в общий MaxRequests
        // и не превращать анализ в неуправляемый веб-краулинг.
        /// <summary>Максимум страниц каталога (включая страницы из sitemap) за один анализ.</summary>
        public int MaxCatalogPages { get; set; } = 30;
        /// <summary>Максимальная глубина переходов от стартовой страницы (0 — только стартовая).</summary>
        public int MaxCatalogDepth { get; set; } = 2;
        /// <summary>Максимум файлов sitemap (включая вложенные sitemap index) за один анализ.</summary>
        public int MaxSitemaps { get; set; } = 3;
        /// <summary>Максимум URL-страниц, извлечённых из sitemap.</summary>
        public int MaxSitemapUrls { get; set; } = 200;

        // Этап C: ограниченные GET-запросы к обнаруженным JSON-эндпоинтам.
        /// <summary>Максимум запросов к обнаруженным API-эндпоинтам за один анализ.</summary>
        public int MaxApiRequests { get; set; } = 24;
    }
}
