using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RadioTray.Application;
using RadioTray.Core.Entities;

namespace RadioTray.Prototype
{
    public partial class FavoritesWindow : Window
    {
        private readonly RadioLibraryService _service;
        private readonly Guid _profileId;
        private readonly Action<StreamEndpoint> _playStream;
        private readonly Action<Guid> _openStationInLibrary;
        private readonly Action<Site, bool> _openSite;
        private List<FavoriteRow> _allRows = new List<FavoriteRow>();
        private List<StationFavoriteRow> _stationRows = new List<StationFavoriteRow>();
        private List<SiteFavoriteRow> _siteRows = new List<SiteFavoriteRow>();

        public FavoritesWindow(RadioLibraryService service, Guid profileId, Action<StreamEndpoint> playStream, Action<Guid> openStationInLibrary, Action<Site, bool> openSite)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _profileId = profileId;
            _playStream = playStream ?? throw new ArgumentNullException(nameof(playStream));
            _openStationInLibrary = openStationInLibrary ?? throw new ArgumentNullException(nameof(openStationInLibrary));
            _openSite = openSite ?? throw new ArgumentNullException(nameof(openSite));
            InitializeComponent();
            WindowLayoutManager.Attach(this, "Favorites");
            LoadFavorites();
        }

        private FavoriteRow SelectedFavorite => FavoritesGrid.SelectedItem as FavoriteRow;

        private void LoadFavorites()
        {
            var stations = _service.GetAllStations();
            var stationNames = stations.ToDictionary(station => station.Id, station => station.Name);
            _allRows = _service.GetFavoriteStreams(_profileId).Select(stream => new FavoriteRow
            {
                Stream = stream,
                DisplayName = string.IsNullOrWhiteSpace(stream.DisplayName)
                    ? (string.IsNullOrWhiteSpace(stream.SourceName) ? stream.Url : stream.SourceName)
                    : stream.DisplayName,
                StationName = stationNames.ContainsKey(stream.StationId) ? stationNames[stream.StationId] : "Неизвестная станция",
                ContentTypeText = ContentTypeName(stream.ContentType),
                BitrateText = stream.BitrateKbps.HasValue ? stream.BitrateKbps.Value + " кбит/с" : "—"
            }).ToList();
            _stationRows = _service.GetFavoriteStations(_profileId).Select(station => new StationFavoriteRow
            {
                Station = station, Name = station.Name, WebsiteUrl = station.WebsiteUrl ?? string.Empty, StreamCount = station.Streams.Count
            }).ToList();
            _siteRows = _service.GetFavoriteSites(_profileId).Select(site => new SiteFavoriteRow { Site = site, Name = site.Name, CanonicalUrl = site.CanonicalUrl }).ToList();
            ApplyFilter();
        }

        private static string ContentTypeName(StreamContentType type)
        {
            switch (type)
            {
                case StreamContentType.Live: return "Прямой эфир";
                case StreamContentType.RecordedProgram: return "Запись передачи";
                case StreamContentType.MusicChannel: return "Музыкальный канал";
                case StreamContentType.NewsChannel: return "Новости";
                case StreamContentType.Podcast: return "Подкаст";
                case StreamContentType.Other: return "Другое";
                default: return "Не определён";
            }
        }

        private void ApplyFilter()
        {
            var query = (SearchTextBox.Text ?? string.Empty).Trim();

            var streamRows = string.IsNullOrEmpty(query) ? _allRows : _allRows.Where(row =>
                row.DisplayName.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                row.StationName.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            var stationRows = string.IsNullOrEmpty(query) ? _stationRows : _stationRows.Where(row =>
                row.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                row.WebsiteUrl.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            var siteRows = string.IsNullOrEmpty(query) ? _siteRows : _siteRows.Where(row =>
                row.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                row.CanonicalUrl.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();

            FavoritesGrid.ItemsSource = streamRows;
            FavoriteStationsGrid.ItemsSource = stationRows;
            FavoriteSitesGrid.ItemsSource = siteRows;

            InfoText.Text = "Потоков: " + streamRows.Count +
                "; станций: " + stationRows.Count +
                "; сайтов: " + siteRows.Count + ".";
        }

        private void Window_Activated(object sender, EventArgs e) => LoadFavorites();
        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        private void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedFavorite == null)
            {
                MessageBox.Show("Выберите поток.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _playStream(SelectedFavorite.Stream);
        }

        private void FavoritesGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = ItemsControl.ContainerFromElement(FavoritesGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (row?.Item is FavoriteRow favorite)
            {
                FavoritesGrid.SelectedItem = favorite;
                _playStream(favorite.Stream);
            }
        }

        private void RemoveButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedFavorite == null)
            {
                MessageBox.Show("Выберите поток.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var answer = MessageBox.Show(
                "Убрать поток «" + SelectedFavorite.DisplayName + "» из избранного? Сам поток останется в библиотеке.",
                "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;

            _service.SetStreamFavorite(_profileId, SelectedFavorite.Stream.Id, false);
            LoadFavorites();
        }

        private StationFavoriteRow SelectedStation => FavoriteStationsGrid.SelectedItem as StationFavoriteRow;
        private SiteFavoriteRow SelectedSite => FavoriteSitesGrid.SelectedItem as SiteFavoriteRow;

        private void OpenStationButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedStation == null)
            {
                MessageBox.Show("Выберите станцию.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _openStationInLibrary(SelectedStation.Station.Id);
        }

        private void FavoriteStationsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = ItemsControl.ContainerFromElement(
                FavoriteStationsGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (row == null)
                return;

            FavoriteStationsGrid.SelectedItem = row.Item;
            OpenStationButton_Click(sender, e);
        }

        private void RemoveStationButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedStation == null) return;
            _service.SetFavorite(_profileId, SelectedStation.Station.Id, false);
            LoadFavorites();
        }

        private void OpenSiteButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedSite == null)
            {
                MessageBox.Show("Выберите сайт.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _openSite(SelectedSite.Site, false);
        }

        private void FindSiteButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedSite == null)
            {
                MessageBox.Show("Выберите сайт.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _openSite(SelectedSite.Site, true);
        }

        private void FavoriteSitesGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = ItemsControl.ContainerFromElement(
                FavoriteSitesGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (row == null)
                return;

            FavoriteSitesGrid.SelectedItem = row.Item;
            OpenSiteButton_Click(sender, e);
        }

        private void RemoveSiteButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedSite == null) return;
            _service.SetSiteFavorite(_profileId, SelectedSite.Site.Id, false);
            LoadFavorites();
        }

        private sealed class FavoriteRow
        {
            public StreamEndpoint Stream { get; set; }
            public string DisplayName { get; set; }
            public string StationName { get; set; }
            public string ContentTypeText { get; set; }
            public string BitrateText { get; set; }
        }

        private sealed class StationFavoriteRow
        {
            public Station Station { get; set; }
            public string Name { get; set; }
            public string WebsiteUrl { get; set; }
            public int StreamCount { get; set; }
        }

        private sealed class SiteFavoriteRow
        {
            public Site Site { get; set; }
            public string Name { get; set; }
            public string CanonicalUrl { get; set; }
        }
    }
}