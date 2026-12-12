using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace RadioTray.Prototype
{
    /// <summary>Единая палитра и системное оформление заголовков всех окон.</summary>
    internal static class ThemeManager
    {
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RadioTray", "theme.txt");

        private static bool _windowHookInstalled;
        private static readonly HashSet<Window> HookedWindows = new HashSet<Window>();
        public static bool IsDark { get; private set; } = true;
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaUseImmersiveDarkModeLegacy = 19;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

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
                // Initialized происходит до создания HWND. Здесь успеваем подписаться
                // на SourceInitialized и задать цвет заголовка до первого показа окна.
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.InitializedEvent,
                    new RoutedEventHandler(Window_Initialized), true);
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

        private static void Window_Initialized(object sender, EventArgs e)
        {
            var window = sender as Window;
            if (window == null) return;
            // SourceInitialized — самый ранний надёжный момент, когда HWND уже существует.
            window.SourceInitialized -= Window_SourceInitialized;
            window.SourceInitialized += Window_SourceInitialized;
            HookWindow(window);
        }

        private static void Window_SourceInitialized(object sender, EventArgs e)
        {
            var window = sender as Window;
            if (window != null) ApplyWindowTitleBar(window);
        }

        private static void Window_Loaded(object sender, RoutedEventArgs e)
        {
            var window = sender as Window;
            if (window == null) return;
            HookWindow(window);
            // На некоторых версиях Windows DWM окончательно оформляет non-client area
            // после Loaded. Повторяем применение без изменения активации и Z-порядка.
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => ApplyWindowTitleBar(window)));
        }

        private static void ApplyToOpenWindows()
        {
            var app = System.Windows.Application.Current;
            if (app == null) return;
            foreach (Window window in app.Windows) HookWindow(window);
        }

        private static void HookWindow(Window window)
        {
            if (window == null) return;
            if (HookedWindows.Add(window))
            {
                // Windows 10 может обновить системный заголовок только при смене фокуса.
                // Повторно применяем режим при активации и деактивации каждого окна.
                window.Activated += Window_FocusChanged;
                window.Deactivated += Window_FocusChanged;
                window.Closed += Window_Closed;
                window.SourceInitialized += Window_SourceInitialized;
            }
            ApplyWindowTitleBar(window);
        }

        private static void Window_FocusChanged(object sender, EventArgs e)
        {
            var window = sender as Window;
            if (window != null) ApplyWindowTitleBar(window);
        }

        private static void Window_Closed(object sender, EventArgs e)
        {
            var window = sender as Window;
            if (window == null) return;
            window.Activated -= Window_FocusChanged;
            window.Deactivated -= Window_FocusChanged;
            window.Closed -= Window_Closed;
            window.SourceInitialized -= Window_SourceInitialized;
            HookedWindows.Remove(window);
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

                // Просим DWM немедленно пересобрать non-client area, не меняя
                // положение, размер и Z-порядок окна.
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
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

            // Стандартные шаблоны WPF читают системные кисти напрямую.
            // Переопределяем их палитрой приложения, чтобы не появлялся системный синий.
            var resources = System.Windows.Application.Current.Resources;
            resources[SystemColors.HighlightBrushKey] = resources["SelectionSurface"];
            resources[SystemColors.HighlightTextBrushKey] = resources["TextPrimary"];
            resources[SystemColors.HotTrackBrushKey] = resources["Accent"];
            resources[SystemColors.ControlBrushKey] = resources["MutedSurface"];
            resources[SystemColors.ControlLightBrushKey] = resources["MutedSurface"];
            resources[SystemColors.ControlTextBrushKey] = resources["TextPrimary"];
            resources[SystemColors.WindowBrushKey] = resources["SurfaceBackground"];
            resources[SystemColors.WindowTextBrushKey] = resources["TextPrimary"];
            resources[SystemColors.InactiveSelectionHighlightBrushKey] = resources["SelectionSurface"];
            resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = resources["TextPrimary"];
        }

        private static void Set(string key, string value)
        {
            System.Windows.Application.Current.Resources[key] =
                new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        }
    }
}