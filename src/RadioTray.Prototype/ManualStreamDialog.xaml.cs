using System;
using System.Windows;
namespace RadioTray.Prototype
{
    public partial class ManualStreamDialog : Window
    {
        public ManualStreamDialog(string streamUrl)
        {
            InitializeComponent(); StreamUrlTextBox.Text = streamUrl ?? string.Empty;
            if (Uri.TryCreate(streamUrl, UriKind.Absolute, out var uri)) StationNameTextBox.Text = uri.Host.Replace("www.", string.Empty);
            StationNameTextBox.Focus(); StationNameTextBox.SelectAll();
        }
        public string StationName => StationNameTextBox.Text.Trim();
        public string StreamUrl => StreamUrlTextBox.Text.Trim();
        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(StationName)) { MessageBox.Show("Укажите название станции.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information); StationNameTextBox.Focus(); return; }
            if (!Uri.TryCreate(StreamUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) { MessageBox.Show("Укажите корректный адрес потока HTTP или HTTPS.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information); StreamUrlTextBox.Focus(); return; }
            DialogResult = true;
        }
    }
}
