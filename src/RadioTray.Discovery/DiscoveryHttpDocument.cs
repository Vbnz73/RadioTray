using System;

namespace RadioTray.Discovery
{
    /// <summary>Загруженное содержимое страницы или плейлиста.</summary>
    public sealed class DiscoveryHttpDocument
    {
        public DiscoveryHttpDocument(Uri finalUri, string contentType, byte[] content)
        {
            FinalUri = finalUri ?? throw new ArgumentNullException(nameof(finalUri));
            ContentType = contentType ?? string.Empty;
            Content = content ?? Array.Empty<byte>();
        }

        public Uri FinalUri { get; }
        public string ContentType { get; }
        public byte[] Content { get; }
        public string GetText() => System.Text.Encoding.UTF8.GetString(Content);
    }
}
