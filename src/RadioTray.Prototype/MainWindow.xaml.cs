using LibVLCSharp.Shared;
using RadioTray.Application;
using RadioTray.Application.Logging;
using RadioTray.Discovery;
using RadioTray.Persistence;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RadioTray.Core.Entities;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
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
        private NowPlayingWindow _nowPlayingWindow;
        private string _currentStationName;
        private string _currentStreamFallback;
        private EventHandler<MediaMetaChangedEventArgs> _currentMediaMetaHandler;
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
        // Все операции LibVLC над текущим Media выполняются последовательно в фоне.
        private readonly SemaphoreSlim _playbackGate = new SemaphoreSlim(1, 1);
        // Общий опрос внешних источников Now Playing; потоковые метаданные LibVLC обрабатываются отдельно.
        private static readonly HttpClient _metadataHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        // ICY-соединение долго живёт и не должно обрываться общим коротким тайм-аутом API-запросов.
        private static readonly HttpClient _icyHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        private readonly IcyMetadataReader _icyMetadataReader = new IcyMetadataReader(_icyHttp);
        private CancellationTokenSource _icyMetadataCts;
        private readonly KuzbassFmNowPlayingClient _kuzbassNowPlayingClient = new KuzbassFmNowPlayingClient(_metadataHttp);
        private readonly OneOhOneRuNowPlayingClient _oneOhOneRuNowPlayingClient = new OneOhOneRuNowPlayingClient(_metadataHttp);
        private readonly DispatcherTimer _metadataTimer = new DispatcherTimer();
        private Uri _activeStreamUri;
        private StreamEndpoint _requestedStreamEndpoint;
        private StreamEndpoint _activeStreamEndpoint;
        private string _activeStationWebsiteUrl;
        private int _metadataRequestId;
        private int _playbackRequestId;
        // Повторное нажатие кнопки активирует уже открытое окно, а не создаёт копию.
        private DiFmWindow _diFmWindow;
        private LibraryWindow _libraryWindow;
        private FavoritesWindow _favoritesWindow;
        private SitesWindow _sitesWindow;
        private readonly Dictionary<Guid, DiscoveryWindow> _siteWindows = new Dictionary<Guid, DiscoveryWindow>();

        public MainWindow(LogPipeline logPipeline)
        {
            _log = logPipeline ?? throw new ArgumentNullException(nameof(logPipeline));
            _logSettings = logPipeline.Settings;
            InitializeComponent();
            WindowLayoutManager.Attach(this, "Main");
            InitializeLogTimer();
            _metadataTimer.Interval = TimeSpan.FromSeconds(15);
            _metadataTimer.Tick += async (sender, args) => await RefreshProviderMetadataAsync();
            InitializeTray();
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            ThemeButton.Content = ThemeManager.IsDark ? "Светлая тема" : "Deep Moss";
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
                WriteLog(AppLogLevel.Error, "Library", "Не удалось инициализировать библиотеку: " + ex);
                SetStatus("Плеер работает, библиотека недоступна");
            }
        }

        private void LibraryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_libraryService == null)
                return;

            if (_libraryWindow != null)
            {
                ActivateChildWindow(_libraryWindow);
                return;
            }

            _libraryWindow = new LibraryWindow(_libraryService, PlayStreamFromWindow) { Owner = this };
            _libraryWindow.Closed += (s, args) => _libraryWindow = null;
            _libraryWindow.Show();
        }

        private void DiFmButton_Click(object sender, RoutedEventArgs e)
        {
            if (_diFmWindow != null)
            {
                ActivateChildWindow(_diFmWindow);
                return;
            }

            _diFmWindow = new DiFmWindow { Owner = this };
            _diFmWindow.Closed += (s, args) => _diFmWindow = null;
            _diFmWindow.Show();
        }

        private void ThemeButton_Click(object sender, RoutedEventArgs e)
        {
            ThemeManager.Toggle();
            ThemeButton.Content = ThemeManager.IsDark ? "Светлая тема" : "Deep Moss";
        }

        private void FavoritesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_libraryService == null)
                return;

            if (_favoritesWindow != null)
            {
                ActivateChildWindow(_favoritesWindow);
                return;
            }

            var profile = _libraryService.GetOrCreateDefaultProfile();
            _favoritesWindow = new FavoritesWindow(
                _libraryService, profile.Id, PlayStreamFromWindow,
                OpenStationInLibrary, OpenSiteWindow) { Owner = this };
            _favoritesWindow.Closed += (s, args) => _favoritesWindow = null;
            _favoritesWindow.Show();
        }

        private void DiscoverButton_Click(object sender, RoutedEventArgs e)
        {
            if (_libraryService == null || _discoveryService == null)
                return;

            if (_sitesWindow != null)
            {
                ActivateChildWindow(_sitesWindow);
                return;
            }

            var profile = _libraryService.GetOrCreateDefaultProfile();
            _sitesWindow = new SitesWindow(
                _libraryService, profile.Id, OpenSiteWindow)
            {
                Owner = this
            };
            _sitesWindow.Closed += (s, args) => _sitesWindow = null;
            _sitesWindow.Show();
        }

        private static void ActivateChildWindow(Window window)
        {
            if (window == null)
                return;

            if (!window.IsVisible)
                window.Show();

            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;

            window.Activate();
        }

        private void OpenStationInLibrary(Guid stationId)
        {
            if (_libraryService == null)
                return;

            if (_libraryWindow == null)
            {
                _libraryWindow = new LibraryWindow(_libraryService, PlayStreamFromWindow) { Owner = this };
                _libraryWindow.Closed += (s, args) => _libraryWindow = null;
                _libraryWindow.Show();
            }
            else
            {
                ActivateChildWindow(_libraryWindow);
            }

            _libraryWindow.SelectStation(stationId);
        }

        private void OpenSiteWindow(Site site, bool startSearch = false)
        {
            if (site == null || _discoveryService == null || _libraryService == null)
                return;

            if (_siteWindows.TryGetValue(site.Id, out var existing))
            {
                ActivateChildWindow(existing);
                if (startSearch)
                    existing.StartSearch();
                return;
            }

            var profile = _libraryService.GetOrCreateDefaultProfile();
            var window = new DiscoveryWindow(
                _discoveryService, _libraryService, profile.Id, PlayStreamFromWindow, site.CanonicalUrl, site.Id)
            {
                Owner = this,
                Title = "Окно сайта — RadioTray"
            };
            _siteWindows[site.Id] = window;
            window.Closed += (s, args) => _siteWindows.Remove(site.Id);
            window.Show();
            if (startSearch)
                window.StartSearch();
        }

        private void PlayStreamFromWindow(StreamEndpoint stream)
        {
            if (_allowExit || stream == null || string.IsNullOrWhiteSpace(stream.Url))
                return;

            // Передаём в плеер всю библиотечную запись, а не теряем её до запуска.
            _requestedStreamEndpoint = stream;
            ShowMainWindow();
            StreamUrlTextBox.Text = stream.Url;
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
                if (_allowExit)
                {
                    initializedLibVlc.Dispose();
                    return;
                }

                _libVlc = initializedLibVlc;
                _mediaPlayer = new MediaPlayer(_libVlc);

                _libVlc.Log += OnLibVlcLog;

                _mediaPlayer.Playing += (sender, args) => { SetStatus("Воспроизведение"); Dispatcher.BeginInvoke(new Action(() => { ShowNowPlayingPopup(); if (_currentMedia != null) CurrentMedia_MetaChanged(_currentMedia, null); })); };
                _mediaPlayer.Paused += (sender, args) => SetStatus("Пауза");
                _mediaPlayer.Stopped += (sender, args) => { SetStatus("Остановлено"); Dispatcher.BeginInvoke(new Action(HideNowPlayingPopup)); };
                _mediaPlayer.EndReached += (sender, args) => SetStatus("Поток завершился");
                _mediaPlayer.EncounteredError += (sender, args) =>
                {
                    SetStatus("Ошибка воспроизведения — см. диагностику");
                    WriteLog(AppLogLevel.Warning, "LibVLC", "LibVLC сообщил об ошибке воспроизведения.");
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

        private void AddCurrentStreamToFavorites_Click(object sender, RoutedEventArgs e)
        {
            if (_libraryService == null) { MessageBox.Show("\u0411\u0438\u0431\u043b\u0438\u043e\u0442\u0435\u043a\u0430 \u0435\u0449\u0451 \u043d\u0435 \u0433\u043e\u0442\u043e\u0432\u0430.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            var dialog = new ManualStreamDialog(StreamUrlTextBox.Text) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var profile = _libraryService.GetOrCreateDefaultProfile();
                var station = _libraryService.SaveManualStream(profile.Id, dialog.StreamUrl, dialog.StationName);
                SetStatus("\u041f\u043e\u0442\u043e\u043a \u0441\u0442\u0430\u043d\u0446\u0438\u0438 \u00ab" + station.Name + "\u00bb \u0441\u043e\u0445\u0440\u0430\u043d\u0451\u043d \u0432 \u0438\u0437\u0431\u0440\u0430\u043d\u043d\u043e\u043c.");
                WriteLog("\u041f\u043e\u0442\u043e\u043a \u0434\u043e\u0431\u0430\u0432\u043b\u0435\u043d \u0432 \u0438\u0437\u0431\u0440\u0430\u043d\u043d\u043e\u0435: " + dialog.StreamUrl);
            }
            catch (Exception ex) { MessageBox.Show("\u041d\u0435 \u0443\u0434\u0430\u043b\u043e\u0441\u044c \u0441\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u044c \u043f\u043e\u0442\u043e\u043a.\n\n" + ex.Message, "RadioTray", MessageBoxButton.OK, MessageBoxImage.Error); }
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
            var requestedStream = _requestedStreamEndpoint;
            _requestedStreamEndpoint = null;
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
                        _currentMediaMetaHandler = (sender, args) => CurrentMedia_MetaChanged(media, args);
                        media.MetaChanged += _currentMediaMetaHandler;
                        _currentMedia = media;
                        _activeStreamEndpoint = requestedStream != null && string.Equals(requestedStream.Url, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)
                            ? requestedStream : null;
                        var stationRecord = _activeStreamEndpoint == null ? null : _libraryService.GetAllStations().FirstOrDefault(s => s.Id == _activeStreamEndpoint.StationId);
                        _activeStationWebsiteUrl = stationRecord?.Sources
                            .Select(source => source.PageUrl)
                            .FirstOrDefault(url => IsOneOhOneRuChannelPage(TryCreateUri(url))) ??
                            stationRecord?.WebsiteUrl;
                        _currentStationName = stationRecord != null && !string.IsNullOrWhiteSpace(stationRecord.Name)
                            ? stationRecord.Name : FirstNonEmpty(_activeStreamEndpoint?.DisplayName, _activeStreamEndpoint?.SourceName, GuessStationName(uri));
                        _activeStreamUri = uri;
                        _currentStreamFallback = "Эфир: " + _currentStationName;
                        Dispatcher.BeginInvoke(new Action(() => UpdateNowPlaying(_currentStationName, "Получение информации о потоке…")));
                        Dispatcher.BeginInvoke(new Action(() => StartMetadataLookup(uri)));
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
                WriteLog(AppLogLevel.Error, "Playback", "Ошибка Play: " + ex);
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
                WriteLog(AppLogLevel.Error, "Playback", "Ошибка остановки: " + ex);
            }
        }

        private void StopCurrentMedia()
        {
            if (_mediaPlayer != null)
                _mediaPlayer.Stop();
            if (_currentMedia != null)
            {
                if (_currentMediaMetaHandler != null)
                    _currentMedia.MetaChanged -= _currentMediaMetaHandler;
                _currentMediaMetaHandler = null;
                _currentMedia.Dispose();
                _currentMedia = null;
            }
            _currentStationName = null;
            _currentStreamFallback = null;
            _activeStreamUri = null;
            _activeStreamEndpoint = null;
            _activeStationWebsiteUrl = null;
            Interlocked.Increment(ref _metadataRequestId);
            if (_icyMetadataCts != null)
            {
                _icyMetadataCts.Cancel();
                _icyMetadataCts.Dispose();
                _icyMetadataCts = null;
            }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _metadataTimer.Stop();
                UpdateNowPlaying("Интернет-радио", "Воспроизведение остановлено");
            }));
            Dispatcher.BeginInvoke(new Action(HideNowPlayingPopup));
        }

        // Источники без стандартных метаданных потока подключаются отдельными адаптерами.
        // Сейчас здесь используется проверенный HTML-блок текущего эфира Kuzbass FM.
        private void StartMetadataLookup(Uri streamUri)
        {
            _metadataTimer.Stop();
            Interlocked.Increment(ref _metadataRequestId);

            // Отменяем читатель предыдущего потока до запуска нового.
            if (_icyMetadataCts != null)
            {
                _icyMetadataCts.Cancel();
                _icyMetadataCts.Dispose();
                _icyMetadataCts = null;
            }

            // Универсальный источник: ICY StreamTitle. Он работает для любых станций,
            // если сервер действительно публикует ICY metadata.
            _icyMetadataCts = new CancellationTokenSource();
            _ = ReadIcyMetadataAsync(streamUri, _icyMetadataCts.Token);

            // Дополнительные API/HTML-источники для станций, где ICY не содержит названия передачи.
            if (IsSupportedProvider(streamUri, _activeStationWebsiteUrl))
            {
                _ = RefreshProviderMetadataAsync();
                _metadataTimer.Start();
            }
        }

        private async Task ReadIcyMetadataAsync(Uri streamUri, CancellationToken cancellationToken)
        {
            try
            {
                await _icyMetadataReader.ReadAsync(streamUri, metadata =>
                {
                    if (cancellationToken.IsCancellationRequested ||
                        !ReferenceEquals(streamUri, _activeStreamUri))
                        return;

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (cancellationToken.IsCancellationRequested ||
                            !ReferenceEquals(streamUri, _activeStreamUri))
                            return;

                        UpdateNowPlaying(
                            _currentStationName,
                            metadata.DisplayText);
                        WriteLog(AppLogLevel.Info, "Metadata/ICY",
                            "Получены потоковые метаданные: " + metadata.DisplayText);
                    }));
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ожидаемая ситуация при переключении или остановке потока.
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested &&
                    ReferenceEquals(streamUri, _activeStreamUri))
                    WriteLog(AppLogLevel.Warning, "Metadata/ICY",
                        "Не удалось прочитать ICY metadata: " + ex.Message);
            }
        }

        private async Task RefreshProviderMetadataAsync()
        {
            var streamUri = _activeStreamUri;
            var stationWebsiteUrl = _activeStationWebsiteUrl;
            if (!IsSupportedProvider(streamUri, stationWebsiteUrl))
                return;

            var requestId = Interlocked.CompareExchange(ref _metadataRequestId, 0, 0);
            var providerName = IsKuzbassProvider(streamUri, stationWebsiteUrl) ? "KuzbassFM" : "101.ru";
            try
            {
                var nowPlaying = providerName == "KuzbassFM"
                    ? await _kuzbassNowPlayingClient.GetCurrentAsync(CancellationToken.None)
                    : await _oneOhOneRuNowPlayingClient.GetCurrentAsync(streamUri, TryCreateUri(stationWebsiteUrl), CancellationToken.None);

                if (nowPlaying == null || string.IsNullOrWhiteSpace(nowPlaying.DisplayText) ||
                    requestId != Interlocked.CompareExchange(ref _metadataRequestId, 0, 0) ||
                    !ReferenceEquals(streamUri, _activeStreamUri))
                    return;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (requestId == Interlocked.CompareExchange(ref _metadataRequestId, 0, 0) &&
                        ReferenceEquals(streamUri, _activeStreamUri))
                    {
                        UpdateNowPlaying(
                            FirstNonEmpty(nowPlaying.Station, _currentStationName),
                            nowPlaying.DisplayText);
                        WriteLog(AppLogLevel.Info, "Metadata/" + providerName,
                            "Получены данные эфира: " + nowPlaying.DisplayText);
                    }
                }));
            }
            catch (Exception ex)
            {
                if (requestId == Interlocked.CompareExchange(ref _metadataRequestId, 0, 0) &&
                    ReferenceEquals(streamUri, _activeStreamUri))
                    WriteLog(AppLogLevel.Warning, "Metadata/" + providerName,
                        "Не удалось получить данные текущего эфира: " + ex.Message);
            }
        }

        private static Uri TryCreateUri(string value)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri : null;
        }

        private static bool IsOneOhOneRuChannelPage(Uri uri)
        {
            if (uri == null) return false;
            var hostIs101 = uri.Host.Equals("101.ru", StringComparison.OrdinalIgnoreCase) ||
                            uri.Host.EndsWith(".101.ru", StringComparison.OrdinalIgnoreCase);
            return hostIs101 && System.Text.RegularExpressions.Regex.IsMatch(
                uri.AbsolutePath, @"/radio/channel/\\d+(?:/|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        private static bool IsKuzbassProvider(Uri streamUri, string stationWebsiteUrl)
        {
            var website = TryCreateUri(stationWebsiteUrl);
            return (streamUri != null && string.Equals(streamUri.Host, "kuzbassfm.ru", StringComparison.OrdinalIgnoreCase)) ||
                   (website != null && string.Equals(website.Host, "kuzbassfm.ru", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsSupportedProvider(Uri streamUri, string stationWebsiteUrl)
        {
            if (streamUri == null) return false;
            return IsKuzbassProvider(streamUri, stationWebsiteUrl) ||
                   OneOhOneRuNowPlayingClient.GetChannelId(streamUri, TryCreateUri(stationWebsiteUrl)) != null;
        }

        // LibVLC выдаёт событие при изменении метаданных эфира (например ICY).
        private void CurrentMedia_MetaChanged(Media media, MediaMetaChangedEventArgs e)
        {
            if (media == null || !ReferenceEquals(media, _currentMedia)) return;

            string nowPlaying = null;
            string mediaTitle = null;
            string artist = null;
            try
            {
                // NowPlaying — композиция/передача. Title обычно описывает саму радиостанцию.
                // Не смешиваем эти поля: иначе Silver Rain показывается как название песни.
                nowPlaying = media.Meta(MetadataType.NowPlaying);
                mediaTitle = media.Meta(MetadataType.Title);
                artist = media.Meta(MetadataType.Artist);
            }
            catch (Exception ex)
            {
                WriteLog(AppLogLevel.Warning, "Metadata", "Не удалось прочитать метаданные: " + ex.Message);
            }

            var streamUri = _activeStreamUri;
            if (IsTechnicalStreamMetadata(nowPlaying, streamUri))
                nowPlaying = null;

            var station = FirstNonEmpty(mediaTitle, _currentStationName);
            var track = !string.IsNullOrWhiteSpace(nowPlaying)
                ? (!string.IsNullOrWhiteSpace(artist)
                    ? artist.Trim() + " — " + nowPlaying.Trim()
                    : nowPlaying.Trim())
                : !string.IsNullOrWhiteSpace(artist)
                    ? artist.Trim()
                    : FirstNonEmpty(_currentStreamFallback, "Название композиции пока не предоставлено");

            if (!string.IsNullOrWhiteSpace(nowPlaying) || !string.IsNullOrWhiteSpace(mediaTitle) ||
                !string.IsNullOrWhiteSpace(artist))
                WriteLog(AppLogLevel.Info, "Metadata/LibVLC",
                    "Метаданные потока (" + (e == null ? "Playing" : e.MetadataType.ToString()) + "): " +
                    "станция=" + FirstNonEmpty(mediaTitle, _currentStationName) + "; эфир=" + track);

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(media, _currentMedia))
                    UpdateNowPlaying(station, track);
            }));
        }

        private static bool IsTechnicalStreamMetadata(string value, Uri streamUri)
        {
            if (string.IsNullOrWhiteSpace(value))
                return true;

            var candidate = value.Trim().Trim('\0');
            if (candidate.Length == 0 || candidate.StartsWith("{", StringComparison.Ordinal) ||
                candidate.StartsWith("[", StringComparison.Ordinal))
                return true;

            if (streamUri != null)
            {
                var lastSegment = streamUri.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault();
                if (!string.IsNullOrWhiteSpace(lastSegment) &&
                    (candidate.Equals(lastSegment, StringComparison.OrdinalIgnoreCase) ||
                     candidate.Equals(Uri.UnescapeDataString(lastSegment), StringComparison.OrdinalIgnoreCase)))
                    return true;
            }

            var lower = candidate.ToLowerInvariant();
            return lower.EndsWith(".m3u8", StringComparison.Ordinal) ||
                   lower.EndsWith(".m3u", StringComparison.Ordinal) ||
                   lower.EndsWith(".aacp", StringComparison.Ordinal) ||
                   lower.EndsWith(".mp3", StringComparison.Ordinal) ||
                   lower.EndsWith(".aac", StringComparison.Ordinal) ||
                   lower.EndsWith(".ogg", StringComparison.Ordinal) ||
                   lower.EndsWith(".opus", StringComparison.Ordinal) ||
                   lower.EndsWith(".pls", StringComparison.Ordinal);
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (var value in values)
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            return null;
        }

        private static bool IsRadioRecordHost(Uri uri)
        {
            if (uri == null)
                return false;

            var host = uri.Host ?? string.Empty;
            // hostingradio.ru обслуживает множество чужих радиостанций.
            // Только собственные домены Radio Record могут запускать этот API-адаптер.
            return host.Equals("radiorecord.ru", StringComparison.OrdinalIgnoreCase) ||
                   host.Equals("www.radiorecord.ru", StringComparison.OrdinalIgnoreCase) ||
                   host.Equals("radiorecord.hostingradio.ru", StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith(".radiorecord.ru", StringComparison.OrdinalIgnoreCase);
        }

        private static string GuessStationName(Uri uri)
        {
            if (uri == null) return "Интернет-радио";

            var host = uri.Host ?? string.Empty;
            var path = uri.AbsolutePath ?? string.Empty;

            // Radio Record использует отдельные адреса для тематических каналов.
            if (IsRadioRecordHost(uri))
            {
                if (path.IndexOf("deep", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "Radio Record — Deep";
                if (path.IndexOf("chill", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "Radio Record — Chill";
                if (path.IndexOf("dance", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "Radio Record — Dance";
                return "Radio Record";
            }

            return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host.Substring(4) : host;
        }

        private void UpdateNowPlaying(string station, string track)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => UpdateNowPlaying(station, track)));
                return;
            }
            var safeStation = FirstNonEmpty(station, "Интернет-радио");
            var safeTrack = FirstNonEmpty(track, "Название потока недоступно");
            CurrentStationText.Text = safeStation;
            CurrentTrackText.Text = safeTrack;
            if (_nowPlayingWindow != null) _nowPlayingWindow.UpdateInfo(safeStation, safeTrack);
        }

        private void ShowNowPlayingPopup()
        {
            if (_nowPlayingWindow == null) _nowPlayingWindow = new NowPlayingWindow();
            _nowPlayingWindow.UpdateInfo(
                FirstNonEmpty(_currentStationName, "Интернет-радио"),
                FirstNonEmpty(CurrentTrackText.Text, "Получение информации о потоке…"));
            _nowPlayingWindow.ShowNearTray();
        }

        private void HideNowPlayingPopup()
        {
            if (_nowPlayingWindow != null) _nowPlayingWindow.Hide();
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
            // Если окно было скрыто в трей, возвращаем его. Не сбрасываем
            // Maximized в Normal: выбор потока из дочернего окна не должен
            // менять сохранённый пользователем размер главного окна.
            if (!IsVisible)
                Show();

            // После сворачивания в трей состояние остаётся Minimized.
            // Восстанавливаем только действительно свёрнутое окно.
            if (WindowState == WindowState.Minimized)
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
            // 1. Останавливаем обновление окна и отписываемся от журнала LibVLC,
            //    чтобы при освобождении нативного движка не пришли новые записи.
            try
            {
                if (_diFmWindow != null)
                {
                    _diFmWindow.Close();
                    _diFmWindow = null;
                }
                if (_visualizerWindow != null)
                {
                    _visualizerWindow.Close();
                    _visualizerWindow = null;
                }
                if (_nowPlayingWindow != null)
                {
                    _nowPlayingWindow.Close();
                    _nowPlayingWindow = null;
                }
                _metadataTimer.Stop();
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

            try
            {
                if (_libVlc != null)
                    _libVlc.Log -= OnLibVlcLog;
            }
            catch
            {
                // Отписка не должна мешать освобождению ресурсов.
            }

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
                WriteLog(AppLogLevel.Error, "Playback", "Ошибка освобождения ресурсов: " + ex.Message);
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

            WriteLog("Журнал: окно закрывается, последние записи сбрасываются на диск.");

            // 2. Дописываем накопленное в окно и на диск: фоновая очередь не должна
            //    потерять последние строки при выходе.
            try
            {
                PumpLog();
            }
            catch
            {
                // Окно уже может быть недоступно.
            }

            try
            {
                _log.Flush(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Сброс не критичен: фоновая запись отключится сама.
            }
        }

        private void SetStatus(string value)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                StatusText.Text = value;
                if (_trayIcon != null)
                {
                    // Ограничение NotifyIcon.Text относится ко всей строке вместе с префиксом.
                    var trayText = "RadioTray — " + (value ?? string.Empty);
                    _trayIcon.Text = trayText.Length > 63
                        ? trayText.Substring(0, 60) + "..."
                        : trayText;
                }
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