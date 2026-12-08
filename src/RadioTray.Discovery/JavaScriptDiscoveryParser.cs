using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Извлекает адреса эфира из подключённых JavaScript-файлов и известных конфигураций плееров.
    /// JavaScript не исполняется: анализируются только явные значения и шаблоны конфигурации.
    /// </summary>
    public sealed class JavaScriptDiscoveryParser
    {
        private static readonly Regex UrlAssignmentRegex = new Regex(
            @"(?is)(?<key>[A-Za-z_$][\w$]*)\s*[:=]\s*[""'](?<url>https?:\\?/\\?/[^""'\s<>]+)[""']",
            RegexOptions.Compiled);

        private static readonly Regex TritonStationRegex = new Regex(
            @"(?is)station\s*:\s*[""'](?<station>[A-Z0-9_]{3,80})[""']",
            RegexOptions.Compiled);

        public IList<StationCandidate> Parse(
            string script,
            Uri scriptUri,
            Uri websiteUri,
            string stationName)
        {
            if (script == null) throw new ArgumentNullException(nameof(script));
            if (scriptUri == null) throw new ArgumentNullException(nameof(scriptUri));
            if (websiteUri == null) throw new ArgumentNullException(nameof(websiteUri));

            var results = new List<StationCandidate>();
            var candidate = new StationCandidate
            {
                Name = string.IsNullOrWhiteSpace(stationName) ? websiteUri.Host : stationName,
                WebsiteUrl = websiteUri.AbsoluteUri
            };

            foreach (Match match in UrlAssignmentRegex.Matches(script))
            {
                var key = match.Groups["key"].Value;
                if (!IsStreamConfigurationKey(key))
                    continue;

                var raw = match.Groups["url"].Value
                    .Replace(@"\/", "/")
                    .TrimEnd(',', ';', ')', ']', '}', '.');

                if (!HtmlDiscoveryParser.TryResolveHttpUrl(raw, scriptUri, out var streamUri))
                    continue;

                var label = key.IndexOf("radio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            key.IndexOf("stream", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "Основной поток"
                    : key;
                AddStream(candidate, streamUri, label, websiteUri, 0.88);
            }

            if (candidate.Streams.Count > 0)
                results.Add(candidate);

            // Triton Digital отдаёт идентификатор станции в конфигурации SDK, а не URL аудио.
            if (script.IndexOf("TDSdk", StringComparison.OrdinalIgnoreCase) >= 0 ||
                script.IndexOf("listenlive.co", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var match = TritonStationRegex.Match(script);
                if (match.Success)
                {
                    var stationId = match.Groups["station"].Value;
                    var tritonCandidate = new StationCandidate
                    {
                        Name = string.IsNullOrWhiteSpace(stationName) ? stationId : stationName,
                        WebsiteUrl = websiteUri.AbsoluteUri
                    };

                    AddStream(tritonCandidate,
                        new Uri("https://playerservices.streamtheworld.com/api/livestream-redirect/" + stationId + ".mp3"),
                        "Triton MP3", websiteUri, 0.78);
                    AddStream(tritonCandidate,
                        new Uri("https://playerservices.streamtheworld.com/api/livestream-redirect/" + stationId + "AAC.aac"),
                        "Triton AAC+", websiteUri, 0.72);

                    results.Add(tritonCandidate);
                }
            }

            return results;
        }

        private static bool IsStreamConfigurationKey(string key)
        {
            var value = key.ToLowerInvariant();
            return value.Contains("radio") || value.Contains("stream") ||
                   value.Contains("audio") || value.Contains("source") ||
                   value == "file" || value == "mp3" || value == "aac" ||
                   value == "src" || value == "url";
        }

        private static void AddStream(
            StationCandidate candidate,
            Uri streamUri,
            string label,
            Uri websiteUri,
            double confidence)
        {
            if (candidate.Streams.Any(item =>
                string.Equals(item.Url, streamUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                return;

            candidate.Streams.Add(new StreamCandidate
            {
                Url = streamUri.AbsoluteUri,
                Label = label,
                Format = HtmlDiscoveryParser.DetectFormat(streamUri, "audio/mpeg"),
                MimeType = null,
                FoundOnPageUrl = websiteUri.AbsoluteUri,
                Method = DiscoveryMethod.PlayerConfiguration,
                Confidence = confidence
            });
            candidate.Evidence.Add(new DiscoveryEvidence
            {
                SourceUrl = websiteUri.AbsoluteUri,
                Method = DiscoveryMethod.PlayerConfiguration,
                Explanation = "Адрес потока извлечён из конфигурации JavaScript-плеера.",
                Confidence = confidence
            });
        }
    }
}
