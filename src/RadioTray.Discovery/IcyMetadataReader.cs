using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Читает ICY metadata из отдельного HTTP-подключения.
    /// Аудиоданные используются только для перехода между блоками; в декодер они не передаются.
    /// </summary>
    public sealed class IcyMetadataReader
    {
        private static readonly Regex StreamTitlePattern = new Regex(
            @"(?:^|;)\s*StreamTitle\s*=\s*'(?<value>(?:\\'|[^'])*)'",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly HttpClient _http;

        public IcyMetadataReader(HttpClient httpClient)
        {
            _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        public static int? ParseMetaInterval(string value)
        {
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var interval) && interval > 0)
                return interval;
            return null;
        }

        /// <summary>Разбирает StreamTitle из одного блока ICY. Поддерживает музыку и разговорный эфир.</summary>
        public static StreamNowPlaying ParseMetadataBlock(string block)
        {
            if (string.IsNullOrWhiteSpace(block))
                return null;

            var match = StreamTitlePattern.Match(block);
            if (!match.Success)
                return null;

            var value = match.Groups["value"].Value
                .Replace("\\'", "'")
                .Trim('\0', ' ', '\r', '\n', '\t');

            if (value.Length == 0 || IsTechnicalValue(value))
                return null;

            // Обычно музыка передаётся как "Исполнитель - Название".
            // Если разделителя нет, сохраняем строку целиком: это может быть название передачи.
            var separator = value.IndexOf(" - ", StringComparison.Ordinal);
            if (separator < 0)
                separator = value.IndexOf(" — ", StringComparison.Ordinal);

            if (separator > 0 && separator + 3 < value.Length)
            {
                return new StreamNowPlaying
                {
                    Artist = value.Substring(0, separator).Trim(),
                    Title = value.Substring(separator + 3).Trim(),
                    Source = "ICY"
                };
            }

            return new StreamNowPlaying
            {
                Title = value,
                Source = "ICY"
            };
        }

        private static bool IsTechnicalValue(string value)
        {
            var candidate = value.Trim();
            if (candidate.StartsWith("{", StringComparison.Ordinal) ||
                candidate.StartsWith("[", StringComparison.Ordinal))
                return true;

            var lower = candidate.ToLowerInvariant();
            return lower.EndsWith(".m3u8", StringComparison.Ordinal) ||
                   lower.EndsWith(".m3u", StringComparison.Ordinal) ||
                   lower.EndsWith(".aacp", StringComparison.Ordinal) ||
                   lower.EndsWith(".mp3", StringComparison.Ordinal) ||
                   lower.EndsWith(".aac", StringComparison.Ordinal) ||
                   lower.EndsWith(".ogg", StringComparison.Ordinal) ||
                   lower.EndsWith(".opus", StringComparison.Ordinal) ||
                   lower.EndsWith(".pls", StringComparison.Ordinal);
        }

        /// <summary>
        /// Подключается к потоку с Icy-MetaData: 1 и сообщает только изменившиеся названия.
        /// Метод работает до отмены токена или завершения/ошибки соединения.
        /// </summary>
        public async Task ReadAsync(Uri streamUri, Action<StreamNowPlaying> onMetadata, CancellationToken cancellationToken)
        {
            if (streamUri == null) throw new ArgumentNullException(nameof(streamUri));
            if (onMetadata == null) throw new ArgumentNullException(nameof(onMetadata));

            using (var request = new HttpRequestMessage(HttpMethod.Get, streamUri))
            {
                request.Headers.TryAddWithoutValidation("Icy-MetaData", "1");
                request.Headers.TryAddWithoutValidation("User-Agent", "RadioTray/1.0");

                using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    var intervalText = response.Headers.TryGetValues("icy-metaint", out var values)
                        ? values.FirstOrDefault()
                        : null;
                    var interval = ParseMetaInterval(intervalText);
                    if (!interval.HasValue)
                        return;

                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    {
                        var audioBuffer = new byte[8192];
                        string previous = null;

                        while (!cancellationToken.IsCancellationRequested)
                        {
                            if (!await SkipBytesAsync(stream, interval.Value, audioBuffer, cancellationToken).ConfigureAwait(false))
                                return;

                            var lengthByte = new byte[1];
                            if (!await ReadExactlyAsync(stream, lengthByte, 1, cancellationToken).ConfigureAwait(false))
                                return;

                            var metadataLength = lengthByte[0] * 16;
                            if (metadataLength == 0)
                                continue;

                            var metadataBytes = new byte[metadataLength];
                            if (!await ReadExactlyAsync(stream, metadataBytes, metadataLength, cancellationToken).ConfigureAwait(false))
                                return;

                            var block = Encoding.GetEncoding(28591).GetString(metadataBytes);
                            var metadata = ParseMetadataBlock(block);
                            if (metadata == null || string.Equals(previous, metadata.DisplayText, StringComparison.Ordinal))
                                continue;

                            previous = metadata.DisplayText;
                            onMetadata(metadata);
                        }
                    }
                }
            }
        }

        private static async Task<bool> SkipBytesAsync(Stream stream, int count, byte[] buffer, CancellationToken token)
        {
            var remaining = count;
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(buffer, 0, Math.Min(buffer.Length, remaining), token).ConfigureAwait(false);
                if (read <= 0) return false;
                remaining -= read;
            }
            return true;
        }

        private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, int count, CancellationToken token)
        {
            var offset = 0;
            while (offset < count)
            {
                var read = await stream.ReadAsync(buffer, offset, count - offset, token).ConfigureAwait(false);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }
    }
}
