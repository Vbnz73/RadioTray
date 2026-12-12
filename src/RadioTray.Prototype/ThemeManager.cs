using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
namespace RadioTray.Prototype
{
    /// <summary>Единая тёплая тёмно-зелёная палитра Deep Moss.</summary>
    internal static class ThemeManager
    {
        private static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RadioTray", "theme.txt");
        public static bool IsDark { get; private set; } = true;
        public static void LoadSavedTheme()
        {
            try { IsDark = !File.Exists(SettingsPath) || !string.Equals(File.ReadAllText(SettingsPath).Trim(), "light", StringComparison.OrdinalIgnoreCase); }
            catch { IsDark = true; }
            Apply();
        }
        public static void Toggle()
        {
            IsDark = !IsDark; Apply();
            try { Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)); File.WriteAllText(SettingsPath, IsDark ? "moss" : "light"); }
            catch { /* Ошибка записи темы не должна мешать работе плеера. */ }
        }
        private static void Apply()
        {
            Set("WindowBackground", IsDark ? "#111A16" : "#F1F4EF");
            Set("SurfaceBackground", IsDark ? "#1B2921" : "#FFFFFF");
            Set("TextPrimary", IsDark ? "#E8F0E8" : "#17251D");
            Set("TextSecondary", IsDark ? "#C5D3C7" : "#34483A");
            Set("TextMuted", IsDark ? "#91A497" : "#68796D");
            Set("Accent", IsDark ? "#A8C98D" : "#496F45");
            Set("AccentForeground", IsDark ? "#172318" : "#FFFFFF");
            Set("MutedSurface", IsDark ? "#293A30" : "#E5EBE3");
            Set("BorderDefault", IsDark ? "#405548" : "#C7D2C5");
            Set("GridAlternate", IsDark ? "#223229" : "#F4F7F2");
            Set("SelectionSurface", IsDark ? "#38513F" : "#DCE9D7");
            Set("ControlHover", IsDark ? "#344A3A" : "#DCE8D8");
            Set("LogBackground", IsDark ? "#0B120E" : "#17251D");
            Set("LogForeground", "#DCE8DC");
        }
        private static void Set(string key, string value)
        {
            System.Windows.Application.Current.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        }
    }
}