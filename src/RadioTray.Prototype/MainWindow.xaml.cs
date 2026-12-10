using LibVLCSharp.Shared;
using RadioTray.Application;
using RadioTray.Application.Logging;
using RadioTray.Application.Playback;
using RadioTray.Discovery;
using RadioTray.Persistence;
using System;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;
using AppLogLevel = RadioTray.Application.Logging.LogLevel;

namespace RadioTray.Prototype
{
    public partial class MainWindow : Window
    {
        private LibVLC _libVlc;
        private MediaPlayer _mediaPlayer;
        private Media _currentMedia;
        private VisualizerWindow _visualizerWindow;
        private Forms.NotifyIcon _trayIcon;
        private System.Drawing.Icon _trayAppIcon;
        private bool _ownsTrayAppIcon;
        private bool _allowExit;
        private bool _initialized;
        private RadioLibraryService _libraryService;
        private StationDiscoveryService _discoveryService;
        private SafeHttpDiscoveryClient _discoveryHttpClient;
        // Журнал: запись не блокирует поток интерфейса, окно обновляется пакетами по таймеру.
        private readonly LogPipeline _log;
        private readonly LogSettings _logSettings;
        private DispatcherTimer _logTimer;
        // Все операции LibVLC (Play/Stop/Pause/Volume и освобождение ресурсов)
        // сериализуются единым координатором жизненного цикла.
        private readonly PlaybackLifecycle _lifecycle = new PlaybackLifecycle();
        // Признаки завершения работы. Изменяются и читаются только на UI-потоке.
        private bool _shutdownStarted;
        private bool _shutdownComplete;
        // Последнее запрошенное значение громкости: применяется под gate,
        // поэтому быстрые движения ползунка не теряют финальное значение.
        private int _pendingVolume;

        public MainWindow(LogPipeline logPipeline)
        {
            _log = logPipeline ?? throw new ArgumentNullException(nameof(logPipeline));
            _logSettings = logPipeline.Settings;
            InitializeComponent();
            InitializeLogTimer();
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

                if (_allowExit || _lifecycle.IsShutdownRequested)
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
                WriteLog(AppLogLevel.Error, "Library", "Не удалось инициализировать библиотеку: " + ex);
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

            var profile = _libraryService.GetOrCreateDefaultProfile();
            var window = new FavoritesWindow(_libraryService, profile.Id, PlayStreamFromWindow) { Owner = this };
            window.Show();
        }

        private void DiscoverButton_Click(object sender, RoutedEventArgs e)
        {
            if (_libraryService == null || _discoveryService == null)
                return;

            var profile = _libraryService.GetOrCreateDefaultProfile();
            var window = new SitesWindow(_libraryService, _discoveryService, profile.Id, PlayStreamFromWindow)
            {
                Owner = this
            };
            window.Show();
        }

        private void PlayStreamFromWindow(string url)
        {
            if (_allowExit || _lifecycle.IsShutdownRequested || string.IsNullOrWhiteSpace(url))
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
                    // Подробный журнал LibVLC включается только в диагностическом режиме:
                    // иначе на длинном воспроизведении поток сообщений перегружает интерфейс.
                    return new LibVLC(_logSettings.DiagnosticsEnabled, "--no-video");
                });

                // Если пользователь успел завершить приложение во время загрузки,
                // не оставляем нативный экземпляр висеть в памяти.
                if (_allowExit || _lifecycle.IsShutdownRequested)
                {
                    initializedLibVlc.Dispose();
                    return;
                }

                // Значение громкости читается на UI-потоке до любого ожидания gate:
                // элемент интерфейса недоступен из фонового потока.
                var initialVolume = (int)VolumeSlider.Value;

                // Публикация нового плеера выполняется под тем же gate, что и
                // освобождение ресурсов: закрытие окна либо дождётся публикации,
                // либо мы увидим установленный флаг и освободим экземпляр сами.
                var published = await _lifecycle.RunIfActiveAsync(() =>
                {
                    _libVlc = initializedLibVlc;
                    _mediaPlayer = new MediaPlayer(_libVlc);

                    _libVlc.Log += OnLibVlcLog;

                    // Обработчики событий не обращаются к объектам LibVLC; после
                    // начала завершения работы они не обновляют интерфейс.
                    _mediaPlayer.Playing += (sender, args) =>
                    {
                        if (!_lifecycle.IsShutdownRequested)
                            SetStatus("Воспроизведение");
                    };
                    _mediaPlayer.Paused += (sender, args) =>
                    {
                        if (!_lifecycle.IsShutdownRequested)
                            SetStatus("Пауза");
                    };
                    _mediaPlayer.Stopped += (sender, args) =>
                    {
                        if (!_lifecycle.IsShutdownRequested)
                            SetStatus("Остановлено");
                    };
                    _mediaPlayer.EndReached += (sender, args) =>
                    {
                        if (!_lifecycle.IsShutdownRequested)
                            SetStatus("Поток завершился");
                    };
                    _mediaPlayer.EncounteredError += (sender, args) =>
                    {
                        if (_lifecycle.IsShutdownRequested)
                            return;
                        SetStatus("Ошибка воспроизведения — см. диагностику");
                        WriteLog(AppLogLevel.Warning, "LibVLC", "LibVLC сообщил об ошибке воспроизведения.");
                    };

                    _mediaPlayer.Volume = initialVolume;
                    _initialized = true;
                });

                if (!published)
                {
                    // Завершение работы уже началось: свежесозданный экземпляр
                    // освобождаем здесь, публикация под gate не состоялась.
                    initializedLibVlc.Dispose();
                    return;
                }

                SetStatus("Готов к воспроизведению");
                WriteLog("LibVLC успешно инициализирован.");
            }
            catch (Exception ex)
            {
                if (_allowExit || _lifecycle.IsShutdownRequested)
                    return;

                SetStatus("Не удалось запустить LibVLC");
                WriteLog(AppLogLevel.Error, "LibVLC", "Ошибка инициализации: " + ex);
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
                    WriteLog(AppLogLevel.Warning, "UI", "Не удалось установить значок окна: " + ex.Message);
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

        private void VisualizerButton_Click(object sender, RoutedEventArgs e)
        {
            if (_visualizerWindow != null)
            {
                _visualizerWindow.Activate();
                return;
            }

            _visualizerWindow = new VisualizerWindow { Owner = this };
            _visualizerWindow.Closed += (s, args) => _visualizerWindow = null;
            _visualizerWindow.Show();
        }

        private async void TogglePause()
        {
            if (_lifecycle.IsShutdownRequested)
                return;

            if (_mediaPlayer == null || _currentMedia == null)
            {
                SetStatus("Сначала запустите поток");
                return;
            }

            try
            {
                // Пауза сериализована с Play/Stop/громкостью и с освобождением ресурсов:
                // во время завершения работы обращения к MediaPlayer не выполняются.
                var applied = await _lifecycle.RunIfActiveAsync(() =>
                {
                    if (_mediaPlayer == null || _currentMedia == null)
                        return;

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
                });

                if (!applied)
                    WriteLog("Пауза не выполнена: приложение завершает работу.");
            }
            catch (Exception ex)
            {
                WriteLog(AppLogLevel.Error, "Playback", "Ошибка паузы: " + ex);
            }
        }

        private async void PlayCurrent()
        {
            // Новые команды после начала завершения работы не выполняются.
            if (_lifecycle.IsShutdownRequested)
                return;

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
            var requestId = _lifecycle.NewRequestId();
            SetStatus("Подключение к потоку…");
            WriteLog("Подключение: " + uri);

            try
            {
                // Stop/Dispose/Play не блокируют поток интерфейса и не выполняются
                // одновременно: операция и завершение работы делят один gate.
                await Task.Run(() => _lifecycle.RunPlaybackRequestAsync(requestId, () =>
                {
                    StopCurrentMedia();

                    // Повторная проверка внутри gate: запрос мог быть вытеснен
                    // более новой командой или начавшимся завершением работы.
                    if (!_lifecycle.IsCurrentRequest(requestId) || _lifecycle.IsShutdownRequested)
                        return;

                    if (_libVlc == null || _mediaPlayer == null)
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
                }));
            }
            catch (Exception ex)
            {
                if (_lifecycle.IsCurrentRequest(requestId))
                    SetStatus("Ошибка запуска потока");
                WriteLog(AppLogLevel.Error, "Playback", "Ошибка Play: " + ex);
            }
        }

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            StopPlayback();
        }

        private async void StopPlayback()
        {
            // Новые команды после начала завершения работы не выполняются.
            if (_lifecycle.IsShutdownRequested)
                return;

            if (_mediaPlayer == null)
                return;

            // Отменяем ожидающий запуск и ставим остановку в ту же очередь LibVLC.
            var stopRequestId = _lifecycle.NewRequestId();
            SetStatus("Остановка…");
            try
            {
                var stopped = await Task.Run(() =>
                    _lifecycle.RunPlaybackRequestAsync(stopRequestId, StopCurrentMedia));

                // false — остановка отклонена (устаревший запрос или завершение работы).
                if (!stopped)
                    return;

                if (_lifecycle.IsCurrentRequest(stopRequestId))
                    SetStatus("Остановлено");
                WriteLog("Воспроизведение остановлено пользователем.");
            }
            catch (Exception ex)
            {
                WriteLog(AppLogLevel.Error, "Playback", "Ошибка остановки: " + ex);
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

            Volatile.Write(ref _pendingVolume, volume);
            if (_mediaPlayer == null || _lifecycle.IsShutdownRequested)
                return;

            // Громкость применяется под тем же gate, что и остальные операции плеера:
            // во время завершения работы обращения к MediaPlayer не выполняются.
            _ = ApplyVolumeAsync();
        }

        private async Task ApplyVolumeAsync()
        {
            try
            {
                // Берётся последнее запрошенное значение: порядок быстрых движений
                // ползунка не влияет на финальную громкость.
                await _lifecycle.RunIfActiveAsync(() =>
                {
                    if (_mediaPlayer != null)
                        _mediaPlayer.Volume = Volatile.Read(ref _pendingVolume);
                });
            }
            catch (Exception ex)
            {
                WriteLog(AppLogLevel.Warning, "Playback", "Не удалось изменить громкость: " + ex.Message);
            }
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
                return;
            }

            // Окончательное закрытие разрешается только после освобождения ресурсов
            // (см. FinishShutdown): до этого каждый запрос закрытия отменяется.
            if (_shutdownComplete)
                return;

            // Первый и все повторные запросы: закрытие откладывается, а ровно одна
            // процедура завершения работы запускается в RequestShutdown.
            e.Cancel = true;
            RequestShutdown();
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
            // Запуск завершения выполняется в Window_Closing: он единственный
            // перехватывает запрос закрытия и запускает процедуру очистки.
            _allowExit = true;
            Close();
        }

        /// <summary>
        /// Первый запрос завершения работы: устанавливает единый флаг, инвалидирует
        /// отложенные запросы воспроизведения и запускает единственную процедуру
        /// очистки. Повторные запросы закрытия к ней просто присоединяются.
        /// </summary>
        private void RequestShutdown()
        {
            _lifecycle.RequestShutdown();

            if (_shutdownStarted)
                return;

            _shutdownStarted = true;
            StartShutdown();
        }

        /// <summary>
        /// Процедура завершения работы. Порядок: UI-шаги (визуализатор, таймер журнала,
        /// значок трея), затем асинхронное ожидание gate — UI-поток не блокируется, —
        /// освобождение LibVLC строго под gate, сброс журнала и только после этого
        /// окончательное закрытие окна через Dispatcher.
        /// </summary>
        private async void StartShutdown()
        {
            try
            {
                // UI-привязанные шаги выполняются синхронно, до первого await.
                try
                {
                    if (_visualizerWindow != null)
                    {
                        _visualizerWindow.Close();
                        _visualizerWindow = null;
                    }
                }
                catch (Exception ex)
                {
                    WriteLog(AppLogLevel.Warning, "Shutdown", "Не удалось закрыть визуализатор: " + ex.Message);
                }

                try
                {
                    if (_logTimer != null)
                    {
                        _logTimer.Stop();
                        _logTimer = null;
                    }
                }
                catch
                {
                    // Таймер мог быть уже остановлен.
                }

                DisposeTrayIcon();

                WriteLog("Завершение: жду текущую операцию воспроизведения, чтобы безопасно освободить LibVLC…");

                // Ожидание gate выполняется асинхронно и вне UI-потока: операции,
                // уже держащие gate, успевают завершиться до освобождения ресурсов.
                var shutdownTask = Task.Run(() => _lifecycle.RunShutdownAsync(BuildReleaseSteps()));

                // Диагностика долгого ожидания: таймаут не отменяет ожидание и не
                // запускает параллельный Dispose — только пишет предупреждение в журнал.
                var finished = await Task.WhenAny(shutdownTask, Task.Delay(TimeSpan.FromSeconds(10)))
                    .ConfigureAwait(false);
                if (finished != shutdownTask)
                {
                    WriteLog(AppLogLevel.Warning, "Shutdown",
                        "Операция воспроизведения не завершается дольше 10 секунд; " +
                        "продолжаю ждать перед освобождением LibVLC.");
                }

                await shutdownTask;
                WriteLog("Завершение: ресурсы освобождены, окно закрывается.");
            }
            catch (Exception ex)
            {
                WriteLog(AppLogLevel.Error, "Shutdown", "Ошибка при освобождении ресурсов: " + ex);
            }
            finally
            {
                FinishShutdown();
            }
        }

        /// <summary>
        /// Финальный шаг завершения: дописывает журнал и закрывает окно ровно один раз
        /// через UI Dispatcher. Выполняется после освобождения ресурсов (в том числе
        /// если освобождение завершилось с ошибками).
        /// </summary>
        private void FinishShutdown()
        {
            WriteLog("Журнал: окно закрывается, последние записи сбрасываются на диск.");

            // Последний пакет записей в окно: окно ещё открыто, поэтому обращение
            // к элементам интерфейса выполняется через Dispatcher.
            try
            {
                Dispatcher.Invoke((Action)PumpLog);
            }
            catch
            {
                // Диспетчер мог уже остановиться.
            }

            try
            {
                _log.Flush(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Сброс не критичен: фоновая запись отключится сама.
            }

            try
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                {
                    _shutdownComplete = true;
                    Close();
                }));
            }
            catch
            {
                // Диспетчер недоступен: приложение завершается штатным для WPF способом.
            }
        }

        /// <summary>
        /// Освобождает значок системного трея на UI-потоке: новые команды из меню
        /// трея после начала завершения работы не приходят.
        /// </summary>
        private void DisposeTrayIcon()
        {
            try
            {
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
            catch (Exception ex)
            {
                WriteLog(AppLogLevel.Warning, "Shutdown", "Не удалось освободить значок трея: " + ex.Message);
            }
        }

        /// <summary>
        /// Шаги освобождения LibVLC и связанных ресурсов. Выполняются последовательно
        /// под gate; каждый шаг в отдельной попытке, поэтому исключение одного из них
        /// не оставляет остальные ресурсы неосвобождёнными.
        /// </summary>
        private PlaybackReleaseStep[] BuildReleaseSteps()
        {
            return new[]
            {
                // 1. Отписка от журнала LibVLC — при освобождении нативного движка
                //    новые записи не должны приходить.
                new PlaybackReleaseStep("Отписка от журнала LibVLC", () =>
                {
                    var libVlc = _libVlc;
                    if (libVlc != null)
                        libVlc.Log -= OnLibVlcLog;
                }),

                // 2. Остановка воспроизведения до освобождения объектов.
                new PlaybackReleaseStep("Остановка воспроизведения", () =>
                {
                    var player = _mediaPlayer;
                    if (player != null)
                        player.Stop();
                }),

                new PlaybackReleaseStep("Освобождение Media", () =>
                {
                    var media = _currentMedia;
                    _currentMedia = null;
                    if (media != null)
                        media.Dispose();
                }),

                new PlaybackReleaseStep("Освобождение MediaPlayer", () =>
                {
                    var player = _mediaPlayer;
                    _mediaPlayer = null;
                    if (player != null)
                        player.Dispose();
                }),

                new PlaybackReleaseStep("Освобождение LibVLC", () =>
                {
                    var libVlc = _libVlc;
                    _libVlc = null;
                    if (libVlc != null)
                        libVlc.Dispose();
                }),

                new PlaybackReleaseStep("Остановка HTTP-клиента discovery", () =>
                {
                    var httpClient = _discoveryHttpClient;
                    _discoveryHttpClient = null;
                    if (httpClient != null)
                        httpClient.Dispose();
                }),

                new PlaybackReleaseStep("Завершение работы плеера", () => { _initialized = false; })
            };
        }

        private void SetStatus(string value)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // После окончательного закрытия окна элементы интерфейса не трогаем.
                if (_shutdownComplete)
                    return;

                StatusText.Text = value;
                if (_trayIcon != null)
                    _trayIcon.Text = value.Length > 63 ? value.Substring(0, 60) + "..." : "RadioTray — " + value;
            }), DispatcherPriority.Background);
        }

        private void InitializeLogTimer()
        {
            // Пакетная перерисовка журнала: один таймер вместо Dispatcher-вызова на каждую строку.
            _logTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _logTimer.Tick += (sender, args) => PumpLog();
            _logTimer.Start();
        }

        /// <summary>
        /// Колбэк LibVLC. Выполняется в нативном потоке: только фильтрация и постановка
        /// в очередь, без обращения к элементам интерфейса.
        /// </summary>
        private void OnLibVlcLog(object sender, LogEventArgs args)
        {
            try
            {
                if (!LibVlcLogBridge.ShouldWrite(args.Level, _logSettings.LibVlcMinimumLevel))
                    return;

                _log.Write(LibVlcLogBridge.Map(args.Level), args.Module, args.Message);
            }
            catch
            {
                // Ошибка журналирования не должна влиять на воспроизведение.
            }
        }

        /// <summary>Переносит накопленные записи в окно одной пачкой и ограничивает число строк.</summary>
        private void PumpLog()
        {
            try
            {
                if (LogTextBox == null || _log == null)
                    return;

                var batch = _log.TakeBatch(_logSettings.VisualBatchSize);
                if (batch.Count == 0)
                    return;

                var builder = new StringBuilder(batch.Count * 96);
                foreach (var entry in batch)
                    builder.Append(entry.ToDisplayString()).Append(Environment.NewLine);

                LogTextBox.AppendText(builder.ToString());
                TrimVisualLog();
                LogTextBox.ScrollToEnd();
            }
            catch
            {
                // Ошибка отображения журнала не должна останавливать воспроизведение.
            }
        }

        /// <summary>
        /// Обрезает визуальный журнал по смещению строки, а не по её длине:
        /// число строк ограничено, стоимость обрезки не растёт с объёмом текста.
        /// </summary>
        private void TrimVisualLog()
        {
            var limit = Math.Max(50, _logSettings.MaxVisualLines);
            var lineCount = LogTextBox.LineCount;
            if (lineCount <= limit + 100)
                return;

            var firstLineToKeep = lineCount - limit;
            if (firstLineToKeep <= 0 || firstLineToKeep >= lineCount)
                return;

            var startIndex = LogTextBox.GetCharacterIndexFromLineIndex(firstLineToKeep);
            if (startIndex <= 0)
                return;

            var text = LogTextBox.Text;
            if (startIndex >= text.Length)
                return;

            LogTextBox.Text = text.Substring(startIndex);
        }

        private void WriteLog(string value)
        {
            WriteLog(AppLogLevel.Info, null, value);
        }

        private void WriteLog(AppLogLevel level, string source, string value)
        {
            try
            {
                _log.Write(level, source, value);
            }
            catch
            {
                // Журналирование не должно останавливать воспроизведение.
            }
        }
    }
}