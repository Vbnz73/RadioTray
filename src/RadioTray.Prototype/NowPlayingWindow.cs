using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace RadioTray.Prototype
{
    /// <summary>Компактное уведомление о текущем эфире над системным треем.</summary>
    internal sealed class NowPlayingWindow : Window
    {
        private readonly TextBlock _station;
        private readonly TextBlock _track;
        private readonly DispatcherTimer _autoCloseTimer;
        private bool _hasBeenShown;

        public NowPlayingWindow()
        {
            Title = "RadioTray — Сейчас играет";
            Width = 360;
            Height = 112;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            var panel = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(23, 35, 29)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(73, 99, 81)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16)
            };
            var stack = new StackPanel();
            var header = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = "RADIOTRAY  •  СЕЙЧАС ИГРАЕТ",
                Foreground = new SolidColorBrush(Color.FromRgb(151, 185, 157)),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            var closeButton = new Button
            {
                Content = "×",
                Width = 24,
                Height = 22,
                Padding = new Thickness(0),
                FontSize = 17,
                Foreground = new SolidColorBrush(Color.FromRgb(210, 220, 213)),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Закрыть уведомление"
            };
            closeButton.Click += (sender, args) => HideNotification();
            Grid.SetColumn(closeButton, 1);
            header.Children.Add(closeButton);
            stack.Children.Add(header);
            _station = new TextBlock
            {
                Text = "Интернет-радио",
                Foreground = new SolidColorBrush(Color.FromRgb(239, 244, 239)),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _track = new TextBlock
            {
                Text = "Получение информации о потоке…",
                Foreground = new SolidColorBrush(Color.FromRgb(184, 201, 188)),
                FontSize = 13,
                Margin = new Thickness(0, 4, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            stack.Children.Add(_station);
            stack.Children.Add(_track);
            panel.Child = stack;
            Content = panel;

            _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _autoCloseTimer.Tick += (sender, args) => HideNotification();
        }

        public void UpdateInfo(string station, string track)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => UpdateInfo(station, track)));
                return;
            }
            var nextStation = string.IsNullOrWhiteSpace(station) ? "Интернет-радио" : station;
            var nextTrack = string.IsNullOrWhiteSpace(track) ? "Название потока недоступно" : track;
            var changed = !string.Equals(_station.Text, nextStation, StringComparison.Ordinal) ||
                          !string.Equals(_track.Text, nextTrack, StringComparison.Ordinal);
            _station.Text = nextStation;
            _track.Text = nextTrack;

            // Новая композиция снова показывает уведомление; повтор того же текста — нет.
            if (changed && _hasBeenShown)
                ShowNearTray();
            else if (IsVisible)
                RestartAutoCloseTimer();
        }

        public void ShowNearTray()
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Max(area.Left, area.Right - Width - 12);
            Top = Math.Max(area.Top, area.Bottom - Height - 12);
            if (!IsVisible) Show();
            _hasBeenShown = true;
            RestartAutoCloseTimer();
        }

        private void RestartAutoCloseTimer()
        {
            _autoCloseTimer.Stop();
            _autoCloseTimer.Start();
        }

        private void HideNotification()
        {
            _autoCloseTimer.Stop();
            Hide();
        }

        protected override void OnClosed(EventArgs e)
        {
            _autoCloseTimer.Stop();
            base.OnClosed(e);
        }
    }
}