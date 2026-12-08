using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery
{
    /// <summary>Разбирает распространённые текстовые каталоги M3U и PLS.</summary>
    public sealed class PlaylistParser
    {
        public IList<StationCandidate> Parse(string text, Uri playlistUri)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            if (playlistUri == null) throw new ArgumentNullException(nameof(playlistUri));

            var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (trimmed.StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase))
                return ParsePls(trimmed, playlistUri);
            if (trimmed.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
                return ParseM3u(trimmed, playlistUri);
            if (trimmed.StartsWith("<", StringComparison.Ordinal))
                return ParseXmlPlaylist(trimmed, playlistUri);

            return new List<StationCandidate>();
        }

        private static IList<StationCandidate> ParseXmlPlaylist(string text, Uri playlistUri)
        {
            var results = new List<StationCandidate>();

            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreComments = true,
                    IgnoreWhitespace = true,
                    MaxCharactersInDocument = 512 * 1024
                };

                XDocument document;
                using (var input = new StringReader(text))
                using (var reader = XmlReader.Create(input, settings))
                    document = XDocument.Load(reader);

                var root = document.Root;
                if (root == null)
                    return results;

                var rootName = root.Name.LocalName.ToLowerInvariant();
                if (rootName == "playlist")
                {
                    // XSPF: playlist/trackList/track/title + location.
                    var playlistTitle = root.Elements().FirstOrDefault(element =>
                        element.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase))?.Value;

                    foreach (var track in root.Descendants().Where(element =>
                        element.Name.LocalName.Equals("track", StringComparison.OrdinalIgnoreCase)))
                    {
                        var title = FirstNonEmpty(
                            track.Elements().FirstOrDefault(element =>
                                element.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase))?.Value,
                            playlistTitle);

                        foreach (var location in track.Elements().Where(element =>
                            element.Name.LocalName.Equals("location", StringComparison.OrdinalIgnoreCase)))
                            AddXmlEntry(results, location.Value, title, playlistUri);
                    }
                }
                else if (rootName == "smil")
                {
                    // WPL/SMIL: media src.
                    var playlistTitle = root.Descendants().FirstOrDefault(element =>
                        element.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase))?.Value;

                    foreach (var media in root.Descendants().Where(element =>
                        element.Name.LocalName.Equals("media", StringComparison.OrdinalIgnoreCase)))
                    {
                        var title = FirstNonEmpty(
                            (string?)media.Attribute("title"),
                            playlistTitle);
                        AddXmlEntry(results, (string?)media.Attribute("src"), title, playlistUri);
                    }
                }
                else if (rootName == "asx")
                {
                    // ASX: entry/ref href and optional entryref href.
                    foreach (var entry in root.Descendants().Where(element =>
                        element.Name.LocalName.Equals("entry", StringComparison.OrdinalIgnoreCase)))
                    {
                        var title = entry.Elements().FirstOrDefault(element =>
                            element.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase))?.Value;

                        foreach (var reference in entry.Descendants().Where(element =>
                            element.Name.LocalName.Equals("ref", StringComparison.OrdinalIgnoreCase)))
                            AddXmlEntry(results, (string?)reference.Attribute("href"), title, playlistUri);
                    }

                    foreach (var entryReference in root.Descendants().Where(element =>
                        element.Name.LocalName.Equals("entryref", StringComparison.OrdinalIgnoreCase)))
                        AddXmlEntry(results, (string?)entryReference.Attribute("href"), null, playlistUri);
                }

                return Deduplicate(results);
            }
            catch (XmlException)
            {
                // Неизвестный или повреждённый XML не должен останавливать весь поиск.
                return results;
            }
        }

        private static void AddXmlEntry(IList<StationCandidate> results, string? rawUrl, string? title, Uri playlistUri)
        {
            if (!HtmlDiscoveryParser.TryResolveHttpUrl(rawUrl, playlistUri, out var streamUri))
                return;

            var name = FirstNonEmpty(title, GetFriendlyName(streamUri));
            var candidate = CreateCandidate(name, playlistUri);
            candidate.Streams.Add(CreateStream(
                streamUri,
                name,
                HtmlDiscoveryParser.DetectFormat(streamUri, string.Empty),
                playlistUri,
                DiscoveryMethod.Playlist,
                string.IsNullOrWhiteSpace(title) ? 0.7 : 0.9));
            results.Add(candidate);
        }

        private static IList<StationCandidate> ParseM3u(string text, Uri playlistUri)
        {
            var results = new List<StationCandidate>();
            var lines = text.Replace("\r", string.Empty).Split('\n');
            var isHls = lines.Any(line =>
                line.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("#EXT-X-TARGETDURATION", StringComparison.OrdinalIgnoreCase));

            if (isHls)
            {
                var hls = CreateCandidate(playlistUri.Host, playlistUri);
                hls.Streams.Add(CreateStream(playlistUri, playlistUri.Host, StreamFormat.HLS, playlistUri, DiscoveryMethod.Playlist, 0.95));
                results.Add(hls);
                return results;
            }

            string? pendingTitle = null;
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0)
                    continue;

                if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
                {
                    var comma = line.IndexOf(',');
                    pendingTitle = comma >= 0 && comma < line.Length - 1
                        ? line.Substring(comma + 1).Trim()
                        : null;
                    continue;
                }

                if (line.StartsWith("#", StringComparison.Ordinal))
                    continue;

                if (!HtmlDiscoveryParser.TryResolveHttpUrl(line, playlistUri, out var streamUri))
                {
                    pendingTitle = null;
                    continue;
                }

                var name = string.IsNullOrWhiteSpace(pendingTitle)
                    ? GetFriendlyName(streamUri)
                    : pendingTitle!;
                var candidate = CreateCandidate(name, playlistUri);
                candidate.Streams.Add(CreateStream(streamUri, name, HtmlDiscoveryParser.DetectFormat(streamUri, string.Empty),
                    playlistUri, DiscoveryMethod.Playlist, pendingTitle == null ? 0.7 : 0.9));
                results.Add(candidate);
                pendingTitle = null;
            }

            return Deduplicate(results);
        }

        private static IList<StationCandidate> ParsePls(string text, Uri playlistUri)
        {
            var files = new SortedDictionary<int, string>();
            var titles = new Dictionary<int, string>();
            var results = new List<StationCandidate>();

            foreach (var rawLine in text.Replace("\r", string.Empty).Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(";", StringComparison.Ordinal) ||
                    line.StartsWith("[", StringComparison.Ordinal))
                    continue;

                var equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;

                var key = line.Substring(0, equals).Trim();
                var value = line.Substring(equals + 1).Trim();
                var match = Regex.Match(key, @"^(File|Title)(\d+)$", RegexOptions.IgnoreCase);
                if (!match.Success || !int.TryParse(match.Groups[2].Value, out var index))
                    continue;

                if (match.Groups[1].Value.Equals("File", StringComparison.OrdinalIgnoreCase))
                    files[index] = value;
                else
                    titles[index] = value;
            }

            foreach (var entry in files)
            {
                if (!HtmlDiscoveryParser.TryResolveHttpUrl(entry.Value, playlistUri, out var streamUri))
                    continue;

                var name = titles.TryGetValue(entry.Key, out var title) && !string.IsNullOrWhiteSpace(title)
                    ? title
                    : GetFriendlyName(streamUri);
                var candidate = CreateCandidate(name, playlistUri);
                candidate.Streams.Add(CreateStream(streamUri, name, HtmlDiscoveryParser.DetectFormat(streamUri, string.Empty),
                    playlistUri, DiscoveryMethod.Playlist, titles.ContainsKey(entry.Key) ? 0.9 : 0.7));
                results.Add(candidate);
            }

            return Deduplicate(results);
        }

        private static IList<StationCandidate> Deduplicate(IList<StationCandidate> input)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return input.Where(candidate => candidate.Streams.Any(stream => seen.Add(stream.Url))).ToList();
        }

        private static StationCandidate CreateCandidate(string name, Uri source)
        {
            var candidate = new StationCandidate
            {
                Name = string.IsNullOrWhiteSpace(name) ? source.Host : name.Trim(),
                WebsiteUrl = source.AbsoluteUri
            };
            candidate.Evidence.Add(new DiscoveryEvidence
            {
                SourceUrl = source.AbsoluteUri,
                Method = DiscoveryMethod.Playlist,
                Explanation = "Кандидат получен из плейлиста.",
                Confidence = 0.9
            });
            return candidate;
        }

        private static StreamCandidate CreateStream(
            Uri streamUri, string label, StreamFormat format, Uri source, DiscoveryMethod method, double confidence)
        {
            return new StreamCandidate
            {
                Url = streamUri.AbsoluteUri,
                Label = label,
                Format = format,
                FoundOnPageUrl = source.AbsoluteUri,
                Method = method,
                Confidence = confidence
            };
        }

        private static string FirstNonEmpty(params string?[] values)
        {
            return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;
        }

        private static string GetFriendlyName(Uri uri)
        {
            var name = uri.Segments.LastOrDefault()?.Trim('/');
            return string.IsNullOrWhiteSpace(name) ? uri.Host : Uri.UnescapeDataString(name);
        }
    }
}
