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
        private List<FavoriteRow> _allRows = new List<FavoriteRow>();

        public FavoritesWindow(RadioLibraryService service, Guid profileId, Action<string> playStream)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _profileId = profileId;
            _playStream = playStream ?? throw new ArgumentNullException(nameof(playStream));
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

        private sealed class FavoriteRow
        {
            public StreamEndpoint Stream { get; set; }
            public string DisplayName { get; set; }
            public string StationName { get; set; }
            public string ContentTypeText { get; set; }
            public string BitrateText { get; set; }
        }
    }
}