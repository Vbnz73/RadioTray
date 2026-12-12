using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace RadioTray.Prototype
{
    /// <summary>Сохраняет геометрию окон и пропорции разделённых панелей.</summary>
    internal static class WindowLayoutManager
    {
        private static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RadioTray", "window-layout.ini");

        public static void Attach(Window window, string key, ColumnDefinition left = null, ColumnDefinition right = null, GridSplitter splitter = null)
        {
            if (window == null || string.IsNullOrWhiteSpace(key)) return;
            window.Loaded += (s, e) => window.Dispatcher.BeginInvoke(new Action(() => Restore(window, key, left, right)), DispatcherPriority.Loaded);
            window.Closing += (s, e) => Save(window, key, left, right);
            if (splitter != null) splitter.DragCompleted += (s, e) => Save(window, key, left, right);
        }

        private static void Restore(Window w, string key, ColumnDefinition left, ColumnDefinition right)
        {
            try
            {
                var line = ReadAll().FirstOrDefault(x => x.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
                if (line == null) return;
                var p = line.Substring(key.Length + 1).Split(',');
                if (p.Length < 5) return;
                double x, y, width, height;
                if (!Num(p[0], out x) || !Num(p[1], out y) || !Num(p[2], out width) || !Num(p[3], out height)) return;
                var area = SystemParameters.WorkArea;
                width = Math.Max(w.MinWidth, Math.Min(width, area.Width));
                height = Math.Max(w.MinHeight, Math.Min(height, area.Height));
                x = Math.Max(area.Left, Math.Min(x, area.Right - width));
                y = Math.Max(area.Top, Math.Min(y, area.Bottom - height));
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = x; w.Top = y; w.Width = width; w.Height = height;
                if (p.Length > 5 && p[5] == "M") w.WindowState = WindowState.Maximized;
                double ratio;
                if (left != null && right != null && Num(p[4], out ratio) && ratio >= 0.2 && ratio <= 0.8)
                {
                    left.Width = new GridLength(ratio, GridUnitType.Star);
                    right.Width = new GridLength(1.0 - ratio, GridUnitType.Star);
                }
            }
            catch { /* Некорректная запись настроек не мешает открытию окна. */ }
        }

        private static void Save(Window w, string key, ColumnDefinition left, ColumnDefinition right)
        {
            try
            {
                var r = w.WindowState == WindowState.Normal ? new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight) : w.RestoreBounds;
                var ratio = 0.0;
                if (left != null && right != null)
                {
                    var total = left.ActualWidth + right.ActualWidth;
                    if (total > 0) ratio = left.ActualWidth / total;
                }
                var value = key + "=" + F(r.Left) + "," + F(r.Top) + "," + F(r.Width) + "," + F(r.Height) + "," + F(ratio) + "," + (w.WindowState == WindowState.Maximized ? "M" : "N");
                var lines = ReadAll().Where(x => !x.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)).ToList();
                lines.Add(value);
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllLines(SettingsPath, lines);
            }
            catch { /* Сбой записи расположения не должен блокировать закрытие окна. */ }
        }

        private static string[] ReadAll() => File.Exists(SettingsPath) ? File.ReadAllLines(SettingsPath) : new string[0];
        private static bool Num(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v);
        private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    }
}