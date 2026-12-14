using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System;
using System.IO;
using System.Windows;

namespace RadioTray.Prototype
{
    /// <summary>
    /// Русскоязычный мастер подключения DI.FM.
    /// Учётная запись, подписка и ввод платёжных данных остаются на официальном сайте.
    /// </summary>
    public partial class DiFmWindow : Window
    {
        private const string HomeUrl = "https://www.di.fm/";
        private const string PremiumUrl = "https://www.di.fm/premium";
        private const string LoginUrl = "https://www.di.fm/login";
        private bool _initialized;
        private int _step = 1;

        public DiFmWindow()
        {
            InitializeComponent();
            Browser.CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RadioTray", "WebView2", "DI.FM")
            };
            ShowStep();
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (_initialized)
                return;

            try
            {
                StatusText.Text = "Запуск защищённого окна DI.FM…";
                await Browser.EnsureCoreWebView2Async();
                Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
                Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
                Browser.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
                Browser.NavigationCompleted += OnNavigationCompleted;
                Browser.CoreWebView2.Navigate(PremiumUrl);
                _initialized = true;
            }
            catch (Exception ex)
            {
                StatusText.Text = "Не удалось запустить окно DI.FM: " + ex.Message;
                BrowserLoadingPanel.Visibility = Visibility.Visible;
            }
        }

        private void ShowStep()
        {
            StepProgress.Value = _step;
            StepCounter.Text = "Шаг " + _step + " из 4";
            BackButton.IsEnabled = _step > 1;
            NextButton.Content = _step == 4 ? "Завершить" : "Далее";

            switch (_step)
            {
                case 1:
                    StepTitle.Text = "Шаг 1. Что потребуется";
                    StepDescription.Text =
                        "DI.FM — интернет-радио электронной музыки. Для прослушивания через внешний плеер, такой как RadioTray, нужна действующая Premium-подписка.";
                    StepHint.Text =
                        "Сначала откроем официальную страницу подписки. RadioTray не принимает оплату и не запрашивает данные банковской карты.";
                    ActionButton.Content = "Открыть страницу Premium";
                    break;
                case 2:
                    StepTitle.Text = "Шаг 2. Оформление Premium";
                    StepDescription.Text =
                        "На официальной странице DI.FM выбери подходящий тариф и заверши оформление. Цену и доступные варианты показывает сам DI.FM — они могут зависеть от страны и периода подписки.";
                    StepHint.Text =
                        "Если подписка уже есть, повторно покупать её не нужно. Нажми «Далее», чтобы перейти ко входу.";
                    ActionButton.Content = "Открыть страницу Premium";
                    break;
                case 3:
                    StepTitle.Text = "Шаг 3. Вход в аккаунт";
                    StepDescription.Text =
                        "Войди в тот аккаунт DI.FM, на котором оформлена Premium-подписка. Если аккаунта ещё нет, сначала зарегистрируйся на официальном сайте.";
                    StepHint.Text =
                        "Вводи пароль только на странице DI.FM. RadioTray не записывает пароль в журнал и не сохраняет платёжные данные.";
                    ActionButton.Content = "Открыть вход DI.FM";
                    break;
                default:
                    StepTitle.Text = "Шаг 4. Открой музыкальные каналы";
                    StepDescription.Text =
                        "После входа открой каталог DI.FM и проверь, что сайт разрешает воспроизведение. Это подготовительный этап подключения.";
                    StepHint.Text =
                        "Важно: эта версия мастера пока использует официальный веб-плеер сайта. Управление каналами через общий плеер RadioTray и нативное воспроизведение будут отдельным следующим этапом.";
                    ActionButton.Content = "Открыть каталог DI.FM";
                    break;
            }
        }

        private void Action_Click(object sender, RoutedEventArgs e)
        {
            if (Browser.CoreWebView2 == null)
            {
                StatusText.Text = "Окно DI.FM ещё не готово. Подожди немного и повтори.";
                return;
            }

            var target = _step == 3 ? LoginUrl : (_step == 4 ? HomeUrl : PremiumUrl);
            Browser.CoreWebView2.Navigate(target);
        }

        private void Next_Click(object sender, RoutedEventArgs e)
        {
            if (_step < 4)
            {
                _step++;
                ShowStep();
                return;
            }

            StatusText.Text = "Мастер завершён. Для прослушивания используй открытый официальный веб-плеер.";
            Close();
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            if (_step > 1)
            {
                _step--;
                ShowStep();
            }
        }

        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            // Сохраняем переходы и вход внутри одного профиля WebView2.
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps)
                Browser.CoreWebView2.Navigate(uri.AbsoluteUri);
        }

        private void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            BrowserLoadingPanel.Visibility = Visibility.Collapsed;
            StatusText.Text = e.IsSuccess
                ? "Страница DI.FM загружена. Инструкции и кнопки мастера — на русском."
                : "Страница не загрузилась: " + e.WebErrorStatus + ". Проверь подключение к интернету.";
        }
    }
}