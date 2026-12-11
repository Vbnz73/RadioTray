using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RadioTray.Core.Entities;
using RadioTray.Discovery;

namespace RadioTray.Discovery.Tests
{
    /// <summary>
    /// Одноразовый диагностический харнесс для живой проверки the-radio.ru.
    /// НЕ коммитить: файл создаётся локально, запускается, затем удаляется.
    /// Логика движка не меняется — только декоратор HTTP-клиента для лога.
    /// Assert здесь намеренно НЕТ: "Passed" означает лишь, что тест отработал,
    /// а не то, что потоки найдены — судить по строкам CONTROL/RAW/TOTAL.
    /// </summary>
    [TestClass]
    public sealed class LiveTheRadioCheck
    {
        // Контрольные адреса — только для СРАВНЕНИЯ результата, в логику не входят.
        private static readonly string[] ControlStreams =
        {
            "http://staroeradio.ru:8000/ices128",
            "http://live02.rfi.fr/rfirusse-96k.mp3"
        };

        private sealed class LoggingHttpClient : IDiscoveryHttpClient, IDisposable
        {
            private readonly SafeHttpDiscoveryClient _inner;
            private readonly string _rawDir;
            private int _seq;

            public LoggingHttpClient(DiscoveryOptions options, string rawDir)
            {
                _inner = new SafeHttpDiscoveryClient(options);
                _rawDir = rawDir;
                Directory.CreateDirectory(rawDir);
            }

            public async Task<DiscoveryHttpDocument> GetAsync(
                Uri uri, int maxBytes, CancellationToken cancellationToken,
                Func<bool>? tryAcquireRequestSlot = null, Func<Uri, bool>? isHopAllowed = null)
            {
                var n = Interlocked.Increment(ref _seq);
                Console.WriteLine($"[HTTP] #{n} GET {uri}");
                try
                {
                    // Те же параметры, что передал бы движок — логика не меняется.
                    var doc = await _inner.GetAsync(uri, maxBytes, cancellationToken,
                        tryAcquireRequestSlot, isHopAllowed).ConfigureAwait(false);
                    Console.WriteLine($"[HTTP] #{n} <- {doc.ContentType}; hops={doc.RedirectCount}; final={doc.FinalUri}");

                    // Сырой ответ сохраняем для анализа. Имя файла короткое и безопасное
                    // для Windows: номер запроса + хост (полные URL в имена не кладём).
                    var text = doc.GetText();
                    var safeHost = string.Join("_", uri.Host.Split(Path.GetInvalidFileNameChars()));
                    File.WriteAllText(Path.Combine(_rawDir, $"{n:D3}_{safeHost}.dat"), text);
                    return doc;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[HTTP] #{n} !! {ex.GetType().Name}: {ex.Message}");
                    throw;
                }
            }

            public void Dispose() => _inner.Dispose();
        }

        private static async Task RunAsync(string label, string url)
        {
            Console.WriteLine($"===== [{label}] {url} =====");
            var rawDir = Path.Combine("live-the-radio-raw", label);
            var options = new DiscoveryOptions(); // дефолтные настройки, как в приложении

            using var http = new LoggingHttpClient(options, rawDir);
            var engine = new RadioDiscoveryEngine(http, options);

            var sw = Stopwatch.StartNew();
            var result = await engine.DiscoverAsync(url, CancellationToken.None);
            sw.Stop();

            Console.WriteLine($"STATUS: {result.Session.Status}; elapsed={sw.Elapsed.TotalSeconds:F1}s");
            var allStreams = result.Session.Candidates.SelectMany(c => c.Streams).ToList();
            Console.WriteLine($"TOTAL: stations={result.Session.Candidates.Count}; streams={allStreams.Count}");
            foreach (var st in result.Session.Candidates)
            {
                Console.WriteLine($"  STATION: {st.Name} | streams={st.Streams.Count}");
                foreach (var s in st.Streams)
                    Console.WriteLine($"    STREAM: {s.Url} | label={s.Label} | method={s.Method} | foundOn={s.FoundOnPageUrl}");
            }
            foreach (var w in result.Warnings)
                Console.WriteLine($"  WARNING: {w}");

            foreach (var c in ControlStreams)
            {
                var found = allStreams.Any(s => string.Equals(s.Url, c, StringComparison.OrdinalIgnoreCase));
                Console.WriteLine($"  CONTROL {c}: {(found ? "FOUND" : "NOT FOUND")}");

                // "absent" = адрес не встретился в СОХРАНЁННЫХ ответах. Это НЕ доказательство,
                // что источник — JS/XHR: возможно, скрипт/API вообще не запрашивались.
                var hit = Directory.GetFiles(rawDir, "*.dat")
                    .FirstOrDefault(f => File.ReadAllText(f).IndexOf(c, StringComparison.OrdinalIgnoreCase) >= 0);
                Console.WriteLine($"  RAW-HTML {c}: {(hit != null ? "PRESENT in " + Path.GetFileName(hit) : "absent in saved responses")}");
            }
        }

        [TestMethod, TestCategory("LiveDiscovery")]
        public async Task LiveTheRadio_StationPage_StaroeRadio()
        {
            if (Environment.GetEnvironmentVariable("RUN_LIVE_DISCOVERY") != "1") return;
            await RunAsync("staroe", "https://the-radio.ru/radio/staroe-radio-r1181");
        }

        [TestMethod, TestCategory("LiveDiscovery")]
        public async Task LiveTheRadio_StationPage_RfiRussian()
        {
            if (Environment.GetEnvironmentVariable("RUN_LIVE_DISCOVERY") != "1") return;
            await RunAsync("rfi", "https://the-radio.ru/radio/rfi-na-russkom-r2937");
        }

        [TestMethod, TestCategory("LiveDiscovery")]
        public async Task LiveTheRadio_CatalogHome()
        {
            if (Environment.GetEnvironmentVariable("RUN_LIVE_DISCOVERY") != "1") return;
            await RunAsync("home", "https://the-radio.ru/");
        }
    }
}