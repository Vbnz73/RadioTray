using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace RadioTray.Prototype
{
    /// <summary>Единая палитра и системное оформление заголовков всех окон.</summary>
    internal static class ThemeManager
    {
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RadioTray", "theme.txt");

        private static bool _windowHookInstalled;
        public static bool IsDark { get; private set; } = true;
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaUseImmersiveDarkModeLegacy = 19;

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd, int attribute, ref int value, int valueSize);

        public static void LoadSavedTheme()
        {
            try
            {
                IsDark = !File.Exists(SettingsPath) ||
                    !string.Equals(File.ReadAllText(SettingsPath).Trim(), "light",
                        StringComparison.OrdinalIgnoreCase);
            }
            catch { IsDark = true; }

            if (!_windowHookInstalled)
            {
                // Подхватываем также дочерние окна, созданные после запуска.
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(Window_Loaded), true);
                _windowHookInstalled = true;
            }

            Apply();
            ApplyToOpenWindows();
        }

        public static void Toggle()
        {
            IsDark = !IsDark;
            Apply();
            ApplyToOpenWindows();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, IsDark ? "moss" : "light");
            }
            catch { /* Ошибка записи темы не должна мешать работе плеера. */ }
        }

        private static void Window_Loaded(object sender, RoutedEventArgs e)
        {
            var window = sender as Window;
            if (window != null) ApplyWindowTitleBar(window);
        }

        private static void ApplyToOpenWindows()
        {
            var app = System.Windows.Application.Current;
            if (app == null) return;
            foreach (Window window in app.Windows) ApplyWindowTitleBar(window);
        }

        private static void ApplyWindowTitleBar(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                var enabled = IsDark ? 1 : 0;
                var result = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode,
                    ref enabled, sizeof(int));
                if (result != 0)
                    DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy,
                        ref enabled, sizeof(int));
            }
            catch
            {
                // На неподдерживаемой Windows остаётся штатный заголовок.
            }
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
            System.Windows.Application.Current.Resources[key] =
                new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        }
    }
}