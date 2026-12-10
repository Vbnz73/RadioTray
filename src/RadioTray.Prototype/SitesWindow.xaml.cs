using System;
using System.Linq;
using System.Windows;
using RadioTray.Application;
using RadioTray.Core.Entities;

namespace RadioTray.Prototype
{
    public partial class SitesWindow : Window
    {
        private readonly RadioLibraryService _libraryService;
        private readonly StationDiscoveryService _discoveryService;
        private readonly Guid _profileId;
        private readonly Action<string> _playStream;

        public SitesWindow(RadioLibraryService libraryService, StationDiscoveryService discoveryService,
            Guid profileId, Action<string> playStream)
        {
            _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
            _discoveryService = discoveryService ?? throw new ArgumentNullException(nameof(discoveryService));
            _profileId = profileId;
            _playStream = playStream ?? throw new ArgumentNullException(nameof(playStream));
            InitializeComponent();
            RefreshSites();
        }

        private SiteRow SelectedSite => SitesGrid.SelectedItem as SiteRow;

        private void RefreshSites()
        {
            var stations = _libraryService.GetAllStations();
            var rows = _libraryService.GetSites().Select(site => new SiteRow
            {
                Site = site,
                Name = site.Name,
                CanonicalUrl = site.CanonicalUrl,
                StationCount = stations.Count(station =>
                    station.Sources.Any(source => Uri.TryCreate(source.PageUrl, UriKind.Absolute, out var page) &&
                        Uri.TryCreate(site.CanonicalUrl, UriKind.Absolute, out var root) &&
                        string.Equals(page.Host, root.Host, StringComparison.OrdinalIgnoreCase)) ||
                    (Uri.TryCreate(station.WebsiteUrl, UriKind.Absolute, out var website) &&
                     Uri.TryCreate(site.CanonicalUrl, UriKind.Absolute, out var siteUri) &&
                     string.Equals(website.Host, siteUri.Host, StringComparison.OrdinalIgnoreCase)))
            }).ToList();
            SitesGrid.ItemsSource = rows;
            InfoText.Text = "Сайтов: " + rows.Count;
        }

        private void AddSiteButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SiteInputDialog { Owner = this };
            if (dialog.ShowDialog() != true) return;
            try
            {
                _libraryService.SaveSite(new Site { Name = dialog.SiteName, CanonicalUrl = dialog.SiteUrl });
                RefreshSites();
                InfoText.Text = "Сайт добавлен. Теперь можно найти на нём станции.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "RadioTray", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void DeleteSiteButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = SelectedSite;
            if (selected == null)
            {
                MessageBox.Show("Сначала выберите сайт.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var answer = MessageBox.Show("Удалить сайт «" + selected.Name + "» из списка? Сами станции и потоки останутся в библиотеке.",
                "RadioTray", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
            try
            {
                // Удаляем именно выбранную запись по её ID, затем перечитываем список из БД.
                _libraryService.DeleteSite(selected.Site.Id);
                var remaining = _libraryService.GetSites();
                if (remaining.Any(site => site.Id == selected.Site.Id))
                {
                    MessageBox.Show("Сайт остался в базе данных после удаления. Проверьте подключение к базе.",
                        "RadioTray", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                RefreshSites();
                InfoText.Text = "Сайт удалён. Станции и потоки библиотеки сохранены.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось удалить сайт:\n\n" + ex.Message,
                    "RadioTray", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void FindStationsButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = SelectedSite;
            if (selected == null)
            {
                MessageBox.Show("Сначала выберите сайт.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var window = new DiscoveryWindow(_discoveryService, _libraryService, _profileId, _playStream, selected.CanonicalUrl)
            {
                Owner = this
            };
            window.Show();
        }

        private sealed class SiteRow
        {
            public Site Site { get; set; }
            public string Name { get; set; }
            public string CanonicalUrl { get; set; }
            public int StationCount { get; set; }
        }
    }
}