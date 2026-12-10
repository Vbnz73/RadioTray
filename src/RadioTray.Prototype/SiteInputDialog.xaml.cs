using System;
using System.Windows;

namespace RadioTray.Prototype
{
    public partial class SiteInputDialog : Window
    {
        public SiteInputDialog()
        {
            InitializeComponent();
            SiteNameTextBox.Focus();
        }

        public string SiteName => SiteNameTextBox.Text.Trim();
        public string SiteUrl => SiteUrlTextBox.Text.Trim();

        private void AddButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(SiteName))
            {
                MessageBox.Show("Укажите название сайта.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                SiteNameTextBox.Focus();
                return;
            }
            if (!Uri.TryCreate(SiteUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                MessageBox.Show("Укажите полный адрес сайта HTTP или HTTPS.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                SiteUrlTextBox.Focus();
                return;
            }
            DialogResult = true;
        }
    }
}