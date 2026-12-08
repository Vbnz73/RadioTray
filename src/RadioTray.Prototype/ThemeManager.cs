using System;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace RadioTray.Prototype
{
    /// <summary>
    /// Единая палитра окон RadioTray. DynamicResource обновляет уже открытые окна.
    /// </summary>
    internal static class ThemeManager
    {
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RadioTray", "theme.txt");

        public static bool IsDark { get; private set; }

        public static void LoadSavedTheme()
        {
            try
            {
                IsDark = File.Exists(SettingsPath) &&
                    string.Equals(File.ReadAllText(SettingsPath).Trim(), "dark", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                IsDark = false;
            }

            Apply();
        }

        public static void Toggle()
        {
            IsDark = !IsDark;
            Apply();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, IsDark ? "dark" : "light");
            }
            catch
            {
                // Ошибка сохранения настройки не должна мешать работе плеера.
            }
        }

        private static void Apply()
        {
            Set("WindowBackground", IsDark ? "#171A21" : "#F2F4F7");
            Set("SurfaceBackground", IsDark ? "#242936" : "#FFFFFF");
            Set("TextPrimary", IsDark ? "#F2F4F7" : "#172033");
            Set("TextSecondary", IsDark ? "#D0D5DD" : "#344054");
            Set("TextMuted", IsDark ? "#AAB3C2" : "#667085");
            Set("Accent", IsDark ? "#8BAAFF" : "#2457D6");
            Set("AccentForeground", "#FFFFFF");
            Set("MutedSurface", IsDark ? "#343B4A" : "#EAECF0");
            Set("BorderDefault", IsDark ? "#596273" : "#D0D5DD");
            Set("GridAlternate", IsDark ? "#2B3140" : "#F9FAFB");
            Set("LogBackground", IsDark ? "#0D1117" : "#101828");
            Set("LogForeground", "#D0D5DD");
        }

        private static void Set(string key, string value)
        {
            System.Windows.Application.Current.Resources[key] =
                new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        }
    }
}