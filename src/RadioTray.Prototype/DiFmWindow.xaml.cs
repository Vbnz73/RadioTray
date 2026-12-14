using Microsoft.Web.WebView2.Core;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace RadioTray.Prototype
{
    /// <summary>
    /// Официальный веб-плеер DI.FM внутри RadioTray.
    /// Сайт сам управляет доступом, бесплатным периодом, авторизацией и аудиопотоком.
    /// RadioTray не извлекает и не сохраняет защищённые URL или cookies.
    /// </summary>
    public partial class DiFmWindow : Window
    {
        private const string HomeUrl = "https://www.di.fm/";
        private bool _initialized;

        public DiFmWindow()
        {
            InitializeComponent();
            Browser.CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RadioTray", "WebView2", "DI.FM")
            };
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (_initialized)
                return;

            try
            {
                StatusText.Text = "Запуск Microsoft Edge WebView2…";
                await Browser.EnsureCoreWebView2Async();
                Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
                Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
                Browser.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
                Browser.NavigationCompleted += OnNavigationCompleted;
                Browser.CoreWebView2.Navigate(HomeUrl);
                _initialized = true;
            }
            catch (Exception ex)
            {
                StatusText.Text = "Не удалось запустить веб-плеер DI.FM: " + ex.Message;
            }
        }

        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            // Открываем ссылки в том же окне, чтобы вход и переходы не терялись.
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps)
                Browser.CoreWebView2.Navigate(uri.AbsoluteUri);
        }

        private void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            StatusText.Text = e.IsSuccess
                ? "DI.FM открыт. Выбирай канал и слушай в веб-плеере сайта."
                : "Страница не загрузилась: " + e.WebErrorStatus;
        }

        private void Home_Click(object sender, RoutedEventArgs e)
        {
            if (Browser.CoreWebView2 != null)
                Browser.CoreWebView2.Navigate(HomeUrl);
        }
    }
}