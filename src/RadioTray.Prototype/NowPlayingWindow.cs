using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RadioTray.Prototype
{
    /// <summary>Компактное уведомление о текущем эфире над системным треем.</summary>
    internal sealed class NowPlayingWindow : Window
    {
        private readonly TextBlock _station;
        private readonly TextBlock _track;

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
            stack.Children.Add(new TextBlock
            {
                Text = "RADIOTRAY  •  СЕЙЧАС ИГРАЕТ",
                Foreground = new SolidColorBrush(Color.FromRgb(151, 185, 157)),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 7)
            });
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
        }

        public void UpdateInfo(string station, string track)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => UpdateInfo(station, track)));
                return;
            }
            _station.Text = string.IsNullOrWhiteSpace(station) ? "Интернет-радио" : station;
            _track.Text = string.IsNullOrWhiteSpace(track) ? "Название потока недоступно" : track;
        }

        public void ShowNearTray()
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Max(area.Left, area.Right - Width - 12);
            Top = Math.Max(area.Top, area.Bottom - Height - 12);
            if (!IsVisible) Show();
        }
    }
}