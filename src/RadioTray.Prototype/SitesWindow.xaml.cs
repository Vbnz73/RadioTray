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
        private readonly Action<Site, bool> _openSite;

        public SitesWindow(RadioLibraryService libraryService, StationDiscoveryService discoveryService,
            Guid profileId, Action<string> playStream, Action<Site, bool> openSite)
        {
            _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
            _discoveryService = discoveryService ?? throw new ArgumentNullException(nameof(discoveryService));
            _profileId = profileId;
            _playStream = playStream ?? throw new ArgumentNullException(nameof(playStream));
            _openSite = openSite ?? throw new ArgumentNullException(nameof(openSite));
            InitializeComponent();
            var menu = new System.Windows.Controls.ContextMenu();
            var favoriteItem = new System.Windows.Controls.MenuItem { Header = "\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c \u0441\u0430\u0439\u0442 \u0432 \u0438\u0437\u0431\u0440\u0430\u043d\u043d\u043e\u0435" };
            favoriteItem.Click += (sender, args) => ToggleSiteFavorite();
            menu.Items.Add(favoriteItem); SitesGrid.ContextMenu = menu;
            SitesGrid.ContextMenuOpening += (sender, args) =>
            {
                favoriteItem.Header = SelectedSite != null && SelectedSite.IsFavorite
                    ? "\u0423\u0431\u0440\u0430\u0442\u044c \u0441\u0430\u0439\u0442 \u0438\u0437 \u0438\u0437\u0431\u0440\u0430\u043d\u043d\u043e\u0433\u043e"
                    : "\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c \u0441\u0430\u0439\u0442 \u0432 \u0438\u0437\u0431\u0440\u0430\u043d\u043d\u043e\u0435";
            };
            RefreshSites();
        }

        private SiteRow SelectedSite => SitesGrid.SelectedItem as SiteRow;

        private void RefreshSites()
        {
            var previouslySelectedId = SelectedSite?.Site.Id;
            var stations = _libraryService.GetAllStations();
            var rows = _libraryService.GetSites().Select(site => new SiteRow
            {
                Site = site,
                Name = site.Name,
                CanonicalUrl = site.CanonicalUrl,
                IsFavorite = _libraryService.IsSiteFavorite(_profileId, site.Id),
                FavoriteMark = _libraryService.IsSiteFavorite(_profileId, site.Id) ? "★" : string.Empty,
                StationCount = stations.Count(station =>
                    station.Sources.Any(source => Uri.TryCreate(source.PageUrl, UriKind.Absolute, out var page) &&
                        Uri.TryCreate(site.CanonicalUrl, UriKind.Absolute, out var root) &&
                        string.Equals(page.Host, root.Host, StringComparison.OrdinalIgnoreCase)) ||
                    (Uri.TryCreate(station.WebsiteUrl, UriKind.Absolute, out var website) &&
                     Uri.TryCreate(site.CanonicalUrl, UriKind.Absolute, out var siteUri) &&
                     string.Equals(website.Host, siteUri.Host, StringComparison.OrdinalIgnoreCase)))
            }).ToList();
            SitesGrid.ItemsSource = rows;
            SitesGrid.SelectedItem = rows.FirstOrDefault(row => previouslySelectedId.HasValue && row.Site.Id == previouslySelectedId.Value);
            InfoText.Text = "Сайтов: " + rows.Count;
            UpdateFavoriteButtonText();
        }

        private void SitesGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            UpdateFavoriteButtonText();
        }

        private void UpdateFavoriteButtonText()
        {
            if (FavoriteSiteButton != null)
                FavoriteSiteButton.Content = SelectedSite?.IsFavorite == true
                    ? "Удалить из избранного"
                    : "Добавить в избранное";
        }

        private void SitesGrid_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = System.Windows.Controls.ItemsControl.ContainerFromElement(SitesGrid, e.OriginalSource as System.Windows.DependencyObject) as System.Windows.Controls.DataGridRow;
            if (row != null) SitesGrid.SelectedItem = row.Item;
        }

        private void AddSiteFavoriteButton_Click(object sender, RoutedEventArgs e)
        {
            ToggleSiteFavorite();
        }
        private void ToggleFavoriteButton_Click(object sender, RoutedEventArgs e) => ToggleSiteFavorite();
        private void ToggleSiteFavorite()
        {
            var selected = SelectedSite;
            if (selected == null) return;
            _libraryService.SetSiteFavorite(_profileId, selected.Site.Id, !selected.IsFavorite);
            RefreshSites();
            InfoText.Text = selected.IsFavorite ? "Сайт убран из избранного." : "Сайт добавлен в избранное.";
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

        private void OpenSiteButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = SelectedSite;
            if (selected == null)
            {
                MessageBox.Show("Сначала выберите сайт.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _openSite(selected.Site, false);
        }

        private sealed class SiteRow
        {
            public Site Site { get; set; }
            public string Name { get; set; }
            public string CanonicalUrl { get; set; }
            public bool IsFavorite { get; set; }
            public string FavoriteMark { get; set; }
            public int StationCount { get; set; }
        }
    }
}