using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace RadioTray.Application.Tests
{
    /// <summary>Временный каталог для файлов журнала: создаётся и удаляется тестом.</summary>
    internal sealed class TestLogDirectory : IDisposable
    {
        public TestLogDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "radiotray-log-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string File(string fileName)
        {
            return System.IO.Path.Combine(Path, fileName);
        }

        /// <summary>
        /// Читает журнал, пока фоновый писатель ещё держит его открытым.
        /// FileShare.ReadWrite разрешает совместное чтение и запись на Windows.
        /// </summary>
        public static string ReadAllTextShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        public static string[] ReadAllLinesShared(string path)
        {
            var lines = new List<string>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
            {
                string? line;
                while ((line = reader.ReadLine()) != null)
                    lines.Add(line);
            }

            return lines.ToArray();
        }

        public void Dispose()
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (Directory.Exists(Path))
                        Directory.Delete(Path, true);
                    return;
                }
                catch (IOException)
                {
                    Thread.Sleep(50);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
    }
}
