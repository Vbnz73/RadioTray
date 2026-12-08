using LibVLCSharp.Shared;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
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
        private bool _allowExit;
        private bool _initialized;
        private string _logPath;
        private readonly object _logSync = new object();

        public MainWindow()
        {
            InitializeComponent();
            _logPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RadioTray", "prototype.log");
            InitializeTray();

        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // Окно уже показано: нативный движок загружаем в фоне, не блокируя интерфейс.
            WriteLog("Окно RadioTray открыто. Запускаю LibVLC в фоновом режиме...");
            SetStatus("Загрузка аудиодвижка…");
            await InitializePlayerAsync();
        }

        private async Task InitializePlayerAsync()
        {
            try
            {
                // Core.Initialize и загрузка нативных модулей могут занять время.
                var initializedLibVlc = await Task.Run(() =>
                {
                    Core.Initialize();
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
            menu.Items.Add("Слушать / продолжить", null, (s, e) => PlayCurrent());
            menu.Items.Add("Пауза / продолжить", null, (s, e) => TogglePause());
            menu.Items.Add("Стоп", null, (s, e) => StopPlayback());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Выход", null, (s, e) => ExitApplication());

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = System.Drawing.SystemIcons.Application,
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

        private void PlayCurrent()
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

            try
            {
                StopCurrentMedia();
                _currentMedia = new Media(_libVlc, uri);
                _currentMedia.AddOption(":network-caching=1000");

                SetStatus("Подключение к потоку…");
                WriteLog("Подключение: " + uri);
                if (!_mediaPlayer.Play(_currentMedia))
                {
                    SetStatus("LibVLC не смог начать воспроизведение");
                    WriteLog("MediaPlayer.Play вернул false.");
                }
            }
            catch (Exception ex)
            {
                SetStatus("Ошибка запуска потока");
                WriteLog("Ошибка Play: " + ex);
            }
        }

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            StopPlayback();
        }

        private void StopPlayback()
        {
            if (_mediaPlayer == null)
                return;

            try
            {
                _mediaPlayer.Stop();
                StopCurrentMedia();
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

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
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