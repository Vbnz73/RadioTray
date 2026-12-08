using LibVLCSharp.Shared;
using RadioTray.Application;
using RadioTray.Discovery;
using RadioTray.Persistence;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace RadioTray.Prototype
{
    public partial class MainWindow : Window
    {
        private LibVLC _libVlc;
        private MediaPlayer _mediaPlayer;
        private Media _currentMedia;
        private Forms.NotifyIcon _trayIcon;
        private System.Drawing.Icon _trayAppIcon;
        private bool _ownsTrayAppIcon;
        private bool _allowExit;
        private bool _initialized;
        private string _logPath;
        private RadioLibraryService _libraryService;
        private StationDiscoveryService _discoveryService;
        private SafeHttpDiscoveryClient _discoveryHttpClient;
        private readonly object _logSync = new object();
        // Все операции LibVLC над текущим Media выполняются последовательно в фоне.
        private readonly SemaphoreSlim _playbackGate = new SemaphoreSlim(1, 1);
        private int _playbackRequestId;

        public MainWindow()
        {
            InitializeComponent();
            _logPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RadioTray", "prototype.log");
            InitializeTray();

        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            ThemeButton.Content = ThemeManager.IsDark ? "Светлая тема" : "Тёмная тема";
            // Окно уже показано: нативный движок загружаем в фоне, не блокируя интерфейс.
            WriteLog("Окно RadioTray открыто. Запускаю LibVLC в фоновом режиме...");
            SetStatus("Загрузка аудиодвижка…");
            var playerTask = InitializePlayerAsync();
            var servicesTask = InitializeServicesAsync();
            await Task.WhenAll(playerTask, servicesTask);
        }

        private async Task InitializeServicesAsync()
        {
            try
            {
                var bootstrap = await Task.Run(() =>
                {
                    var database = new RadioTrayDatabase(RadioTrayDatabase.GetDefaultDatabasePath());
                    database.Initialize();
                    var service = new RadioLibraryService(new RadioLibraryRepository(database));
                    var profile = service.GetOrCreateDefaultProfile();
                    return new Tuple<RadioLibraryService, string>(service, profile.Name);
                });

                if (_allowExit)
                    return;

                _libraryService = bootstrap.Item1;
                var options = new DiscoveryOptions();
                _discoveryHttpClient = new SafeHttpDiscoveryClient(options);
                _discoveryService = new StationDiscoveryService(new RadioDiscoveryEngine(_discoveryHttpClient, options));

                LibraryButton.IsEnabled = true;
                FavoritesButton.IsEnabled = true;
                DiscoverButton.IsEnabled = true;
                WriteLog("Локальная библиотека готова. Активный профиль: " + bootstrap.Item2);
            }
            catch (Exception ex)
            {
                WriteLog("Не удалось инициализировать библиотеку: " + ex);
                SetStatus("Плеер работает, библиотека недоступна");
            }
        }

        private void LibraryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_libraryService == null)
                return;

            var window = new LibraryWindow(_libraryService, PlayStreamFromWindow) { Owner = this };
            window.Show();
        }

        private void ThemeButton_Click(object sender, RoutedEventArgs e)
        {
            ThemeManager.Toggle();
            ThemeButton.Content = ThemeManager.IsDark ? "Светлая тема" : "Тёмная тема";
        }

        private void FavoritesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_libraryService == null)
                return;

            var window = new LibraryWindow(_libraryService, PlayStreamFromWindow, true) { Owner = this };
            window.Title = "Избранное — RadioTray";
            window.Show();
        }

        private void DiscoverButton_Click(object sender, RoutedEventArgs e)
        {
            if (_libraryService == null || _discoveryService == null)
                return;

            var profile = _libraryService.GetOrCreateDefaultProfile();
            var window = new DiscoveryWindow(_discoveryService, _libraryService, profile.Id, PlayStreamFromWindow)
            {
                Owner = this
            };
            window.Show();
        }

        private void PlayStreamFromWindow(string url)
        {
            if (_allowExit || string.IsNullOrWhiteSpace(url))
                return;

            ShowMainWindow();
            StreamUrlTextBox.Text = url;
            PlayCurrent();
        }

        private async Task InitializePlayerAsync()
        {
            try
            {
                // Core.Initialize и загрузка нативных модулей могут занять время.
                var initializedLibVlc = await Task.Run(() =>
                {
                    LibVLCSharp.Shared.Core.Initialize();
                    return new LibVLC(true, "--no-video");
                });

                // Если пользователь успел завершить приложение во время загрузки,
                // не оставляем нативный экземпляр висеть в памяти.
                if (_allowExit)
                {
                    initializedLibVlc.Dispose();
                    return;
                }

                _libVlc = initializedLibVlc;
                _mediaPlayer = new MediaPlayer(_libVlc);

                _libVlc.Log += (sender, args) =>
                {
                    WriteLog(string.Format("[{0}] {1}: {2}", args.Level, args.Module, args.Message));
                };

                _mediaPlayer.Playing += (sender, args) => SetStatus("Воспроизведение");
                _mediaPlayer.Paused += (sender, args) => SetStatus("Пауза");
                _mediaPlayer.Stopped += (sender, args) => SetStatus("Остановлено");
                _mediaPlayer.EndReached += (sender, args) => SetStatus("Поток завершился");
                _mediaPlayer.EncounteredError += (sender, args) =>
                {
                    SetStatus("Ошибка воспроизведения — см. диагностику");
                    WriteLog("LibVLC сообщил об ошибке воспроизведения.");
                };

                _mediaPlayer.Volume = (int)VolumeSlider.Value;
                _initialized = true;
                SetStatus("Готов к воспроизведению");
                WriteLog("LibVLC успешно инициализирован.");
            }
            catch (Exception ex)
            {
                if (_allowExit)
                    return;

                SetStatus("Не удалось запустить LibVLC");
                WriteLog("Ошибка инициализации: " + ex);
                MessageBox.Show("Не удалось загрузить аудиодвижок LibVLC.\n\n" + ex.Message,
                    "RadioTray — ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void InitializeTray()
        {
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Открыть RadioTray", null, (s, e) => ShowMainWindow());
            menu.Items.Add("Слушать", null, (s, e) => PlayCurrent());
            menu.Items.Add("Пауза", null, (s, e) => TogglePause());
            menu.Items.Add("Стоп", null, (s, e) => StopPlayback());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Выход", null, (s, e) => ExitApplication());

            // Для заголовка окна используем обычную крупную иконку приложения.
            var windowIconPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "RadioTray.ico");
            if (System.IO.File.Exists(windowIconPath))
            {
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(windowIconPath, UriKind.Absolute);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    Icon = bitmap;
                }
                catch (Exception ex)
                {
                    WriteLog("Не удалось установить значок окна: " + ex.Message);
                }
            }

            // Для системного трея загружаем отдельный упрощённый ICO с кадрами 16/24/32/48 px.
            var trayIconPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "RadioTray.Tray.ico");
            if (System.IO.File.Exists(trayIconPath))
            {
                _trayAppIcon = new System.Drawing.Icon(trayIconPath);
                _ownsTrayAppIcon = true;
            }
            else
            {
                _trayAppIcon = System.Drawing.SystemIcons.Application;
                WriteLog("Отдельный значок трея не найден: " + trayIconPath);
            }

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = _trayAppIcon,
                Text = "RadioTray — готов",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => ShowMainWindow();
            WriteLog("Значок системного трея создан.");
        }

        private void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            PlayCurrent();
        }

        private void PauseButton_Click(object sender, RoutedEventArgs e)
        {
            TogglePause();
        }

        private void TogglePause()
        {
            if (_mediaPlayer == null || _currentMedia == null)
            {
                SetStatus("Сначала запустите поток");
                return;
            }

            if (_mediaPlayer.State == VLCState.Paused)
            {
                _mediaPlayer.SetPause(false);
                SetStatus("Воспроизведение");
                WriteLog("Пауза снята.");
            }
            else if (_mediaPlayer.IsPlaying)
            {
                _mediaPlayer.SetPause(true);
                SetStatus("Пауза");
                WriteLog("Воспроизведение приостановлено.");
            }
            else
            {
                SetStatus("Поток ещё не готов к паузе");
            }
        }

        private async void PlayCurrent()
        {
            if (!_initialized || _mediaPlayer == null)
            {
                SetStatus("Аудиодвижок не готов");
                return;
            }

            var address = StreamUrlTextBox.Text.Trim();
            Uri uri;
            if (!Uri.TryCreate(address, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                MessageBox.Show("Укажите корректный адрес потока HTTP или HTTPS.",
                    "RadioTray", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Новая команда вытесняет ожидающее переключение на предыдущий адрес.
            var requestId = Interlocked.Increment(ref _playbackRequestId);
            SetStatus("Подключение к потоку…");
            WriteLog("Подключение: " + uri);

            try
            {
                await Task.Run(() =>
                {
                    _playbackGate.Wait();
                    try
                    {
                        if (requestId != Interlocked.CompareExchange(ref _playbackRequestId, 0, 0))
                            return;

                        // Stop/Dispose/Play не блокируют поток интерфейса и не выполняются одновременно.
                        StopCurrentMedia();
                        if (requestId != Interlocked.CompareExchange(ref _playbackRequestId, 0, 0))
                            return;

                        var media = new Media(_libVlc, uri);
                        media.AddOption(":network-caching=1000");
                        _currentMedia = media;
                        if (!_mediaPlayer.Play(media))
                        {
                            _currentMedia = null;
                            media.Dispose();
                            throw new InvalidOperationException("LibVLC не смог начать воспроизведение.");
                        }
                    }
                    finally
                    {
                        _playbackGate.Release();
                    }
                });
            }
            catch (Exception ex)
            {
                if (requestId == Interlocked.CompareExchange(ref _playbackRequestId, 0, 0))
                    SetStatus("Ошибка запуска потока");
                WriteLog("Ошибка Play: " + ex);
            }
        }

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            StopPlayback();
        }

        private async void StopPlayback()
        {
            if (_mediaPlayer == null)
                return;

            // Отменяем ожидающий запуск и ставим остановку в ту же очередь LibVLC.
            var stopRequestId = Interlocked.Increment(ref _playbackRequestId);
            SetStatus("Остановка…");
            try
            {
                await Task.Run(() =>
                {
                    _playbackGate.Wait();
                    try
                    {
                        StopCurrentMedia();
                    }
                    finally
                    {
                        _playbackGate.Release();
                    }
                });
                if (stopRequestId == Interlocked.CompareExchange(ref _playbackRequestId, 0, 0))
                    SetStatus("Остановлено");
                WriteLog("Воспроизведение остановлено пользователем.");
            }
            catch (Exception ex)
            {
                WriteLog("Ошибка остановки: " + ex);
            }
        }

        private void StopCurrentMedia()
        {
            if (_mediaPlayer != null)
                _mediaPlayer.Stop();

            if (_currentMedia != null)
            {
                _currentMedia.Dispose();
                _currentMedia = null;
            }
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            var volume = (int)Math.Round(VolumeSlider.Value);
            if (VolumeValueText != null)
                VolumeValueText.Text = volume + "%";
            if (_mediaPlayer != null)
                _mediaPlayer.Volume = volume;
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized)
                HideToTray();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_allowExit)
            {
                e.Cancel = true;
                HideToTray();
            }
            else
            {
                Cleanup();
            }
        }

        private void HideToTray()
        {
            Hide();
            if (_trayIcon != null)
                _trayIcon.Text = "RadioTray — работает в системном трее";
        }

        private void ShowMainWindow()
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }

        private void ExitApplication()
        {
            _allowExit = true;
            Close();
        }

        private void Cleanup()
        {
            try
            {
                if (_mediaPlayer != null)
                    _mediaPlayer.Stop();

                if (_currentMedia != null)
                {
                    _currentMedia.Dispose();
                    _currentMedia = null;
                }
                if (_mediaPlayer != null)
                {
                    _mediaPlayer.Dispose();
                    _mediaPlayer = null;
                }
                if (_libVlc != null)
                {
                    _libVlc.Dispose();
                    _libVlc = null;
                }
            }
            catch (Exception ex)
            {
                WriteLog("Ошибка освобождения ресурсов: " + ex.Message);
            }

            if (_discoveryHttpClient != null)
            {
                _discoveryHttpClient.Dispose();
                _discoveryHttpClient = null;
            }

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            if (_ownsTrayAppIcon && _trayAppIcon != null)
            {
                _trayAppIcon.Dispose();
                _trayAppIcon = null;
                _ownsTrayAppIcon = false;
            }
        }

        private void SetStatus(string value)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                StatusText.Text = value;
                if (_trayIcon != null)
                    _trayIcon.Text = value.Length > 63 ? value.Substring(0, 60) + "..." : "RadioTray — " + value;
            }), DispatcherPriority.Background);
        }

        private void WriteLog(string value)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => WriteLog(value)));
                return;
            }

            if (LogTextBox == null)
                return;

            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + value + Environment.NewLine;
            LogTextBox.AppendText(line);
            try
            {
                lock (_logSync)
                {
                    var folder = System.IO.Path.GetDirectoryName(_logPath);
                    System.IO.Directory.CreateDirectory(folder);
                    System.IO.File.AppendAllText(_logPath, line);
                }
            }
            catch
            {
                // Ошибка записи журнала не должна останавливать воспроизведение.
            }

            var lines = LogTextBox.LineCount;
            if (lines > 350)
            {
                var firstLine = LogTextBox.GetLineText(lines - 300);
                LogTextBox.Text = LogTextBox.Text.Substring(Math.Min(firstLine.Length, LogTextBox.Text.Length));
            }
            LogTextBox.ScrollToEnd();
        }
    }
}