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
        private readonly Action<string> _playStream;
        private readonly StationDiscoveryService _discoveryService;
        private List<FavoriteRow> _allRows = new List<FavoriteRow>();
        private List<StationFavoriteRow> _stationRows = new List<StationFavoriteRow>();
        private List<SiteFavoriteRow> _siteRows = new List<SiteFavoriteRow>();

        public FavoritesWindow(RadioLibraryService service, Guid profileId, Action<string> playStream, StationDiscoveryService discoveryService)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _profileId = profileId;
            _playStream = playStream ?? throw new ArgumentNullException(nameof(playStream));
            _discoveryService = discoveryService ?? throw new ArgumentNullException(nameof(discoveryService));
            InitializeComponent();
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
            var rows = string.IsNullOrEmpty(query) ? _allRows : _allRows.Where(row =>
                row.DisplayName.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                row.StationName.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            FavoritesGrid.ItemsSource = rows;
            InfoText.Text = "Потоков: " + rows.Count + " (всего в избранном: " + _allRows.Count + ")";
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
            _playStream(SelectedFavorite.Stream.Url);
        }

        private void FavoritesGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = ItemsControl.ContainerFromElement(FavoritesGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (row?.Item is FavoriteRow favorite)
            {
                FavoritesGrid.SelectedItem = favorite;
                _playStream(favorite.Stream.Url);
            }
        }

        private void RemoveButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedFavorite == null)
            {
                MessageBox.Show("Выберите поток.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _service.SetStreamFavorite(_profileId, SelectedFavorite.Stream.Id, false);
            LoadFavorites();
        }

        private StationFavoriteRow SelectedStation => FavoriteStationsGrid.SelectedItem as StationFavoriteRow;
        private SiteFavoriteRow SelectedSite => FavoriteSitesGrid.SelectedItem as SiteFavoriteRow;

        private void PlayStationButton_Click(object sender, RoutedEventArgs e)
        {
            var stream = SelectedStation?.Station.Streams.FirstOrDefault();
            if (stream == null) { MessageBox.Show("У станции нет доступных потоков.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            _playStream(stream.Url);
        }

        private void FavoriteStationsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => PlayStationButton_Click(sender, e);

        private void RemoveStationButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedStation == null) return;
            _service.SetFavorite(_profileId, SelectedStation.Station.Id, false);
            LoadFavorites();
        }

        private void FindSiteButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedSite == null) { MessageBox.Show("Выберите сайт.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            var window = new DiscoveryWindow(_discoveryService, _service, _profileId, _playStream, SelectedSite.CanonicalUrl) { Owner = this };
            window.Show();
        }

        private void FavoriteSitesGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => FindSiteButton_Click(sender, e);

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